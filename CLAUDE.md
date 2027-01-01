# Start here: building BenchBook for Windows

This is the brief for whoever builds the Windows app, including a Claude Code
session on a Windows PC. Copy it into the Windows project as `CLAUDE.md`, and
keep it up to date there.

## What BenchBook is

A private reference library for scale modellers. Each build is a project, and
the user saves photos, PDFs (kit instructions), links, videos, highlighted text
and notes to it, then uses them at the bench. It also tracks paints (with a
shopping list) and aftermarket parts. Everything stays on the user's computer.

BenchBook for Mac 1.0 is released. Its code is public at
https://github.com/jvanlint/BenchBook. The Windows app is a separate, native app
that imports and exports the same project files. Libraries don't move between
the two (decided in the spec, December 2026): each app backs up and restores
its own library, the Mac in format 1 and Windows in format 2, and someone
moving across exports their projects on one and imports them on the other.

## Read these first, in order

1. `..\BenchBook\spec\README.md`: what the spec covers, and the terms it uses.
2. `..\BenchBook\spec\windows-app.md`: the plan: technology, screens, phases, open decisions.
3. `..\BenchBook\spec\library-format.md`: the library layout, the Windows backup format and
   the project file. The project file is the contract with the Mac app, so follow it exactly.
4. `..\BenchBook\spec\behaviour.md`: the rules. The ones marked **(stored)** must give
   exactly the same results as the Mac.
5. `..\BenchBook\spec\screens.md` and `..\BenchBook\spec\screens\`: every screen and its wording.

If the spec doesn't answer a question, read the Swift code it points to. If
the code and the spec disagree, the code is right: say so, so the spec gets
fixed. Don't guess.

## Before writing Windows code

Phase 1 happened on the Mac: the shared format fixtures under
`..\BenchBook\spec\fixtures\format\`, which the Windows tests read. The Mac
doesn't write or restore format 2 backups, and won't.

Then decide the open questions in `windows-app.md` with the user, starting with
the PDF library and the repository.

## Decisions

Decided with the user on 2026-11-13, for the open questions in
`..\BenchBook\spec\windows-app.md`:

1. **PDF library**: PDFium's native builds from `bblanchon.PDFium.Win32`
   (x64, Arm64 and x86 DLLs; Apache-2.0 packaging, BSD PDFium), with
   BenchBook's own small P/Invoke layer for the functions it needs. No other
   wrapper. Agreed with the user on 2026-11-13.
2. **Markdown**: Markdig (BSD-2) parses it, and BenchBook draws it with
   WinUI's own RichTextBlock. The Toolkit Markdown control isn't on nuget.org
   for Windows App SDK 2.x, only Labs. Agreed with the user on 2026-11-13.
3. **Mac ZIP writing**: the Mac app gets its own small ZIP reader and writer
   on the Compression framework (option B), not `ditto`. That's Mac work in
   phase 1, and the Mac code is read-only from here. The Windows app uses
   `System.IO.Compression` and writes only what `library-format.md` allows:
   Deflate or Stored entries, ZIP64 only when needed, `/` and UTF-8 names, and
   no extra entries. Write to a seekable file so .NET doesn't add data
   descriptors. If a ZIP from the Mac doesn't open on Windows, or the other
   way round, report it to the user. Don't work around it.
4. **Distribution**: direct download only, from GitHub Releases with an
   `.appinstaller` file. No Store listing. Signing (such as Azure Trusted
   Signing) is set up by the user.
5. **Repository**: this separate repo, public at
   https://github.com/jvanlint/BenchBook-Windows. `gh` is the GitHub CLI.
6. **Demand**: not being gauged.
7. **Library location**: the real `%LOCALAPPDATA%\BenchBook`, as the spec
   proposes. MSIX would otherwise redirect AppData writes into a private
   package folder that's deleted on uninstall. `Package.appxmanifest` declares
   the `unvirtualizedResources` restricted capability, with
   `virtualization:ExcludedDirectories` (Windows 11) and
   `desktop6:FileSystemWriteVirtualization` disabled (Windows 10, which ignores
   the exclusion). Fine for a direct download; the Store would question it.

8. **Sync with iPhone and iPad** (2026-12-29): the user is building an iOS
   app on the Mac side. An iOS library syncs either with iCloud (Macs) or
   with a PC over the local network, never both. The Mac stays iCloud only.
   The first version is a companion: the PC holds the library, the device
   carries it and sends small operations back. Kestrel serves it. The draft
   protocol is `docs\spec-drafts\pc-sync.md`, meant for the Mac repo's `spec\`.

Never change anything in the `..\BenchBook` folder. Read it only. If the spec
there is wrong or out of date, tell the user.

## The project

```text
BenchBook.slnx
src\BenchBook.Core\         no UI: records, store, backup and restore, clean-up, settings (net10.0)
src\BenchBook.Pdf\          PDFium bindings, PDF opening, rendering, Find and marked-up export (net10.0)
src\BenchBook.App\          the WinUI 3 app, packaged as MSIX (x64 and Arm64)
tests\BenchBook.Core.Tests\ xUnit v3 tests, each with its own temporary library
tests\BenchBook.Pdf.Tests\  PDF tests, on PDFs made with PDFium itself
```

- .NET 10 (the LTS), C# 14, Windows App SDK 2.6.4 (self-contained in the
  package), Microsoft.Data.Sqlite 10.0.14, CommunityToolkit.Mvvm 8.4.2, xUnit
  v3 4.0.2. Pick package versions at least two weeks old.
- Build: `dotnet build src\BenchBook.App -p:Platform=x64` (or `ARM64`).
- Test: `dotnet test --project tests\BenchBook.Core.Tests` and
  `dotnet test --project tests\BenchBook.Pdf.Tests` (Microsoft Testing
  Platform, set in `global.json`).
- PDF markups are stored in the page's own PDF coordinates (points, y up),
  as PDFKit gives them on the Mac, with the crop box as the page's bounds.
- Run: open `BenchBook.slnx` in Visual Studio and start `BenchBook.App` (x64).
  Deploying a development package needs Developer Mode.
- A Debug build started with `-BenchBookLibrary <folder>` uses that folder
  for its library and settings instead of `%LOCALAPPDATA%\BenchBook`
  (`App.Location`). Use it to try a change on a new or test library: a
  build with a new migration step would otherwise upgrade the user's real
  library, which older releases then refuse. A new folder starts empty, so
  the welcome shows. `-BenchBookPaintListsURL <address or file>` reads
  another paint lists manifest, as the spec allows for Debug builds.
- The store's tables mirror `library.json`, with camelCase column names taken
  from the record properties (`Store\TableMap.cs`). Schema changes are new
  numbered steps in `Store\Migrations.cs`; never edit a released step.
- The app icons in `Assets\` are made from the Mac icon
  (`..\BenchBook\BenchBook\Assets.xcassets\AppIcon.appiconset\BenchBook-1024.png`)
  at each scale and target size, with its square drawn with rounded corners
  (18% of the side), and `BenchBook.ico` for the windows and the `.exe`. A
  changed manifest needs a higher package version before
  `Add-AppxPackage -Register` accepts it.
- Sharing: choosing BenchBook in the Windows share sheet starts a second
  process that shows only `Share\ShareWindow`. It never opens the store or
  finishes a restore. It reads `Inbox\Projects.json` (published by the running
  app) and commits an envelope folder to `%LOCALAPPDATA%\BenchBook\Inbox\`, as
  the Mac's `CaptureEnvelope` does. The running app (`Share\ShareInbox`) imports
  envelopes at launch and as they arrive.

## Catching up with the Mac

`..\BenchBook\spec\changes.md` lists what the Mac has gained since 1.0. Note
here what's been brought across (the spec asks for it to be noted in the
Windows project, not there). As of Mac `98543ab` (2.0.0), the issues below have been brought across (#35 to #39):

- **Done:** library schema 6.0.0 in the store, backups and restore: build
  photos and their tags and notes, kits, kits in projects (project
  manufacturer, scale and kit number moved into the notes), paint standards
  as a system and a code with match and type, and mixes with recipes.
  Older stores are copied to `BenchBook Before 6.0.0.db` and upgraded by
  migration step 2; older backups are upgraded as they're read
  (`Model\SchemaUpgrades.cs`). Dates round to the millisecond.
- **Done:** paint CSV with Standard, Standard Code, Match and Type columns,
  and re-import updating paints already in the catalogue (#24). The paint
  editor has Type, Standard, Standard Code and Match. The paint picker lists
  paints with the colour's standard first. The project summary comes from
  its kits. A tag only build photos use isn't unused.
- **Done:** the "last updated" rule for every edit (`Store\LibraryStore.Activity.cs`;
  link details pass `userEdit: false`), and sorting projects in the
  sidebar (Name, Date Created, Last Updated, remembered in Settings).
- **Done:** Kits (`Core\Kits\`): the Kits catalogue with its filters, hidden
  columns and CSV import (Scalemates and BenchBook) and export, the kit
  editor (the picture well is shared with the aftermarket editor,
  `Views\PictureWell.cs`), a project's Kits tab (Ctrl+1; References,
  Paint and Aftermarket move to Ctrl+2 to Ctrl+4), Add Kits to…, kits in
  the new-project sheet and New Project from Kit…, status following the
  project, needed kits and mix recipe paints on the Shopping List, and kits
  in Search.
- **Done:** mixes (`Core\Paints\PaintCatalogue.cs` works out a mix's
  ownership and recipe text): Add Mix, the mix editor's recipe with Add
  Paints to Recipe (a flyout, as a dialog can't open over the editor), and
  a mix's Owned box. The Paints screen's Match and Type columns, Type filter
  and Import ▸ menu with Import from Scalemates… (`ScalematesPaints.cs`).
  The picker's Type menu and match labels. The Paint tab's Standard menu,
  Code and Notes columns, and Add Colour with a Standard menu. Clear paints
  drawn as glass (`Views\PaintSwatch.cs`).
- **Done:** Build Photos (`Core\BuildPhotos\`, `Views\BuildPhotosView.cs`):
  the tab (Ctrl+5) grouped as Completed then by day, adding by drop, paste
  and Add Photos… (Ctrl+O there), the date taken from EXIF, stages, details,
  tags, the project photo in the header, box notes, the image viewer and
  comparison (both take a `Viewers\ViewerImage`, a reference or a build
  photo), export with location data removed in the file's own bytes
  (`Capture\PhotoMetadata.cs`: EXIF GPS and XMP GPS blanked, same size, PNG
  checksums redone), and build photos in Search, tag pages and the Tags
  screen ("Used By"). Windows leaves out Import from Photos… and Continuity
  Camera; Space opens the photo in its default app, as there's no Quick Look.
- **Done:** the safety changes (#15): link previews stop reading at their
  limits and follow redirects, and fetch preview images, icons and posters,
  only from public web addresses (`Links\WebAddresses.cs`, `FetchRules`;
  redirects are followed one at a time in `LinkFetcher.Get`). The capture
  inbox skips links and envelopes over 1 MB. Restore already checked manifest
  paths. One link per project (#7): exactly the same address is a duplicate
  (`ReferenceWithLink`), and a file keeps the page it came from (a share's
  `ContentSourceWebLink`, else the HTML format's `SourceURL`). PDF markup
  badges kept on the page (#39, `MarkupGeometry.BadgeCentre(markup, page)`).
- **Done:** project export and import (#12, `Backup\ProjectFile.cs`,
  `Backup\ProjectImporter.cs`, `Views\ProjectTransfer.cs`). Export Project…
  is in a project's right-click menu and the project page's ••• menu; Import
  Project… is in the + menu beside Projects, with New Project, and on the
  Get Started and No Projects screens, as Windows has no File menu (#29; it
  was in the filter menu until then). Every entry is stored, and manifest.json goes last, so each file is
  hashed as it's copied (the Mac writes it first; readers don't mind). Shared
  ZIP checks are in `Backup\ZipChecks.cs`. Restoring a project file as a
  backup is refused. Not tried yet with a file made on a Mac.
- **Done:** importing several projects at once (#26, Mac #104;
  `ProjectImportReport` in `Backup\ProjectImporter.cs`). Each file is its own
  save. A ContentDialog has three buttons, so in the "Already in Your
  Library" question Skip sits under the message, beside "Do this for the
  rest"; Replace, Keep Both and Cancel are the dialog's own. One spinner stays
  up across the files and is hidden while the question shows.
- **Done:** an image reference as the project photo (#27, Mac `3df0e35`;
  `ProjectPhotoEntry` and `LibraryStore.ProjectPhoto`). Set as Project Photo
  or Remove as Project Photo on an image reference with a file, a star on its
  tile, the header and the entry sheet use either kind, deleting or moving it
  clears it, and project files carry it (`ProjectPhotoEntry.Valid`). A copy
  isn't the photo.
- **Done:** project rows in the sidebar (#28, Mac `3df0e35`;
  `MainWindow.ProjectItem`, `Core\Projects\ProjectMonogram.cs`): the project
  photo (40 px, 6 px corners) or the monogram, the name in semibold, the
  status tag (`BenchBookStatus*Brush` theme resources in `App.xaml`, made with
  `XamlReader` so they follow the theme), and the summary. Row photos reload
  on every library change. Status menus have no icons; the project page's
  header keeps its status icon, as the spec doesn't change it. The Mac turns
  the tag white in an accent-filled selected row; Windows' selection is a
  light highlight, so the colours stay.
- **Done:** YouTube playlists (#31, Mac #102; `Core\Links\VideoPlaylist.cs`,
  `Views\PlaylistDialog.cs`). A playlist link that names no video, pasted
  or dropped into a project or onto it in the sidebar, isn't saved: after
  any report, a dialog per link lists the playlist's videos to add as video
  links. The page is read with `AppServices.Fetcher`, and so are the posters
  (public addresses, the honest User-Agent), four at a time. Save Link
  Instead and Select All/None share the dialog's secondary button, as a
  ContentDialog has three. Add Videos from Playlist… is on a video link's or
  webpage's right-click menu when its address has a playlist. The browser's
  result for a saved playlist link says how to add its videos
  (`CaptureResult.PlaylistLinkMessage`). Not tried against YouTube's live
  page from here.
- **Done:** favourite projects, schema 9.0.0 (#32, Mac #106; migration step
  6, `projects.favorite`, null unless true, as the Mac writes it). Add to
  Favourites / Remove from Favourites is in a project's right-click menu, as
  windows-app.md says (not the project page's ••• menu). With a favourite,
  the sidebar starts with a Favourites header (like Library's) and their
  rows; the Projects title, filter and + then move from the pane header into
  the list, in a row that can't be selected. `LibraryStore.SetProjectFavorite`
  changes only that column, so the date stays. `ProjectService.Update` keeps
  the store's favourite, as the page's copy of a project may be older.
  Project files leave it out; an import isn't one, Replace keeps the
  replaced project's. The 9.0.0 fixtures are in the tests.
- **Done:** the status bar (#33, Mac #105; `Views\WorkspaceStatusBar.cs`).
  The project page holds one bar under its tabs, the full width of the page,
  and shows the current tab's `IWorkspaceStatus`: its counts, "· N
  selected", and on References and Build Photos the thumbnail size slider
  (`GalleryTileSize`, kept in `Settings.TileSizes`). The tiles' slot comes
  from the GridView's `ItemsWrapGrid` (columns of at least the size,
  stretched up to 1.45 times), and the picture's height from the size.
  "Fetching N previews…" counts `AppServices.FetchingIds` that are this
  project's. The count rows above the tables are gone; Aftermarket now
  counts only Considering and Ordered, as the Mac does. The Paints to Buy tip
  points at "to buy" in the bar.
- **Done:** ovals on images and build photos (#34, Mac #108;
  `NoteShape` and `NoteShapes` in `Core\Markups\ImageNotes.cs`,
  `Viewers\NoteDrawing.cs`). Kind `ellipse`, no schema change; any other
  kind on an image reads as a box. Box and Oval sit beside Draw in the image
  viewer and Compare (`DrawControls`), kept in `Settings.NoteShape` and
  shown again when a window is activated. Shift keeps a drawn or resized
  shape square, and pressing or letting go of Shift mid-drag reshapes at once
  in the image viewer (Compare only follows the pointer). Change to Oval /
  Change to Box and Delete Note… are on a note's right-click menu, on its
  title in the Notes list (the text field keeps its own menu). The entry
  sheet now prints every note on a picture, in its own shape; before, it took
  only `note`s.
- **Done:** typing 72 for a scale of 1:72 (#35, Mac #117;
  `Core\Kits\ScaleText.cs`, `Views\ScaleField.cs`). Tidied when the field
  is left or Enter is pressed, and on saving, in the kit editor, kit CSV
  import and the aftermarket editor's Scale or Fits (only a scale before the
  first comma). `KitIdentity.ScaleKey` compares scales tidied.
- **Done:** Cross Out on PDFs (#36, Mac #118; `MarkupKinds.Cross`,
  `MarkupGeometry.CrossRect`/`Corner`, `PdfMarkups.AddCross`/`Resize`).
  Kind `cross`, no schema change. The PDF viewer's Cross Out tool (after
  Arrow) drags a box, Shift for a square; a selected cross shows its box and
  corner handles, which resize it from the opposite corner. Clicks hit only
  its lines. Its colour is remembered like the other kinds'. Export draws it
  and lists it in Markup Notes when it has text.
- **Done:** sorting references, schema 11.0.0 (#37, Mac #116; migration
  step 7, `Core\Projects\ReferenceOrder.cs`, `LibraryStore.Sorting.cs`).
  Schema 10.0.0 (Mac #111) changed only the Mac's store, so its files read
  as they are; the 10.0.0 and 11.0.0 fixtures are in the tests. A Sort menu
  at the end of the References filter bar (Name, Date Added, Custom Order,
  Ascending, Descending); Windows has no View menu, so there's no View ›
  Sort By. Tiles dragged within the grid land beside the tile they're
  dropped on, with a line in the gap (`DropLine`), and Move to Start / Move
  to End are on the right-click menu. `TableMap` leaves `referenceSort`,
  `referenceSortAscending` and `sortIndex` alone on update, so a copy read
  earlier can't put back an old order; only their own statements write
  them. Moving a reference clears its place.
- **Done:** the checklist, schema 12.0.0 (#38, Mac #120; migration step 8,
  `checklist_items`, `Core\Projects\Checklist.cs`, `Views\ChecklistPanel.cs`).
  A 280 px pane on the right of the project page, beside the tabs and
  header, shown by the Checklist toggle on the command bar (Ctrl+Shift+K),
  kept in `Settings.ShowsChecklist`; Hide Ticked is
  `Settings.ChecklistHidesTicked`. An AppBarToggleButton can't carry a
  badge, so the count is in its label: "Checklist (3)". Text is a TextBlock
  (struck through when ticked) that becomes a TextBox when clicked; Enter or
  leaving saves, Esc cancels. The list reorders with `CanReorderItems`;
  `Checklist.Arrange` puts the shown items back into their slots, so hidden
  ticked items keep their places. Blank items are dropped when files are
  read. Search lists items last under their project; opening one shows the
  project with the panel open (`AppServices.ShowChecklist`).
- **Done:** the Aftermarket catalogue, schema 13.0.0 (#39, Mac #119;
  migration step 9, `Core\Paints\AftermarketService.cs`,
  `Views\AftermarketPage.cs`, `Views\AftermarketViews.cs`). Parts are a
  catalogue like kits: optional project (`ON DELETE SET NULL`), owned, a kit
  status, rating, prices, scale and fits. Step 9 rebuilds
  `aftermarket_items`, then converts the old statuses in code
  (`AftermarketUpgrade`, also in `SchemaUpgrades` for files below 13.0.0):
  "Ordered" or "Not used for X" go at the end of the notes. Older fixture
  sets are compared after `SchemaUpgrades`, as Windows upgrades them when it
  opens a file. The sidebar's Aftermarket item sits between Kits and Paints;
  the project's tab has Add from Aftermarket… and New Part…, and Delete
  there only removes from the project. Kit CSV import brings in parts too
  (`StashRowKind`), from either screen. Deleting a project keeps its kits
  and parts. The Shopping List has an Aftermarket section after Kits.
  Hidden catalogue columns are `Settings.HiddenPartColumns`.
- **Done:** AVIF images (#41, Mac `e5925c5`, 2.0.1; `Core\Capture\ImageHeaders.cs`).
  Recognised by the `ftyp` brand (`avif`/`avis`, or `mif1`/`msf1` listing
  one among the compatible brands, read from the first
  `ImageHeaders.HeaderLength` bytes), stored as `image/avif`, `.avif`, sized
  from `ispe` like HEIC. No schema change. Pickers, the share target
  (package version 0.1.5.0) and the extension's `capture.js` include it; the
  extension change only adds `.avif` to a nameless upload, so the published
  extensions needn't be re-uploaded for it. Without the AV1 Video Extension,
  tiles and the viewer say so (`ImageViewerWindow.CodecNote`).
- **Done:** Markdown in notes (#43 to #45, Mac #129 to #131, up to Mac
  `b7d80ef`; no schema change). `Core\Library\MarkdownNotes.cs` parses with
  Markdig (pipe tables, task lists, `~~`) into `NoteBlock`s: paragraphs
  (soft breaks kept as new lines), headings, lists (numbers, tasks, nested),
  quotes, code, tables with alignment, and rules; a picture is a link to it.
  Only http, https and mailto links open. `Runs` gives the formatted lines
  for short places (tiles, `Summary` for the Notes column), and `PlainText`
  drops the marks (tooltips, captions, Search rows). `Views\NoteText.cs`
  draws the blocks (`View`), in `NotePalette.Screen` or `Paper` colours; a
  list is one grid so its numbers line up on the right. Editors have a
  `NotesField`; Add Notes… or Edit Notes… opens `NotesEditorWindow`, a modal
  window owned by the window underneath (a dialog can't open over a dialog),
  with `MarkdownEditor`'s toolbar and panes. The Note editor dialog has the
  same, 900 px wide. Edit, Split or Preview is `Settings.NotesEditorMode`; in
  Split the Preview follows the TextBox's own ScrollViewer. Block buttons
  work on `\n` text: the TextBox's `\r` line breaks are swapped one for one.
  Fluent has no strikethrough, numbered list, quote or `</>` icons, so those
  buttons are text in the system font; Heading is a DropDownButton
  (Ctrl+Alt+1 to 3, as in Word). Print… (`Views\NotesPrinter.cs`) uses
  `PrintManagerInterop` and `PrintDocument`: pieces (blocks, list items) are
  measured, laid out by `Core\Library\PrintPagination.cs` (a port with its
  tests), and clipped onto a canvas per page, at least half an inch in.
  Markdig moved from the app to Core. New kits start not owned (Mac #128),
  as 2.0.5 already did.
- **Done:** sorting projects by Status (#46, Mac `ced17f9`): Researching,
  In Progress, Paused, then Completed, each in name order; stored as
  `status`. Sorted by Status or Last Updated, the sidebar reorders its items
  in place after a change (`MainWindow.ReorderProjects`).
- **Done:** update checks (`Core\Updates`, `Services\AppUpdates.cs`), live
  since 1.4.0 on 2026-11-29. See "Updates" under Releasing. The key was made
  on 2026-11-26.
- **Windows only, not in the spec yet:** Move to References (#1,
  `BuildPhotoService.MoveToReferences`). A build photo becomes an image
  reference in the same project, in one save. It keeps its file, tags and box
  notes; the caption becomes the title and the rest of the notes the note; the
  date taken becomes the date captured. The stage is dropped. A photo whose
  file the references already have stays put. There's no move the other way.
- **Schema 7.0.0**, an aftermarket part's type and material (#2,
  BenchBook#50). 1.5.0 shipped it from the issue's proposal before the spec
  had it, and stored "Cockpit and interior" as `cockpit`; the spec's value
  is `interior`. Migration step 4 and `SchemaUpgrades` (for files below
  8.0.0) turn `cockpit` into `interior` (#3). Step 4 keeps schema 7.0.0, so
  a store that 1.5.0 already upgraded keeps its earlier "Before 7.0.0" copy
  and gets no new one.
- **Done:** getting started (#4, BenchBook#51; `Core\Library\Onboarding.cs`,
  `Views\WelcomeDialog.cs`, `Views\TipViews.cs`). The welcome is decided once
  (`Settings.WelcomeOffered`), shows at launch for an empty library and from
  Settings › About. It has Welcome, Which Paints Do You Use?, Already on
  Scalemates? and You're Ready. A dialog can't open over it, so an import's
  Details… and failures show inside the step. Get Started
  replaces No Projects while there are no projects, kits or paints. Tips are
  TeachingTips, recorded in `Settings.TipsSeen` only when the user closes
  them: Add Research and Tag Your References above the References grid, one
  at a time; Describe What You See at Draw Box; Paints to Buy at "N to buy".
  The Safari tip waits for the browser extension.
- **Done:** paint lists (#6, BenchBook#53; `Core\Paints\PaintLists.cs`,
  `Views\PaintListChooser.cs`, `Views\AddPaintListsDialog.cs`). The manifest
  and lists come from the website when needed. Adding uses the paint CSV
  importer with `PaintCsvOptions` (only the ticked ranges; paints already in
  the catalogue left as they are), all lists in one transaction. Add Paint
  Lists… is first in the Paints screen's Import menu and empty state, with
  the Start with a Paint List tip, which the welcome's paint step counts as
  seen.
- **Done:** Delete Library (#5, BenchBook#52; `Core\Backup\LibraryDeletion.cs`,
  Settings › Library). Back Up and Delete… writes a backup, then
  `LibraryRestore.Verify` reads it back and checks every file's size and
  hash without unpacking it. `BenchBook Delete.json` schedules it; at the
  next launch, after a pending restore, the store and `Library` folder move
  into `BenchBook Deleted` and an empty store made in `BenchBook New` moves
  in. Every move is undone if one fails, and an existing `BenchBook Deleted`
  stops it. If the new store won't open, `PutBack` restores the old one and
  moves what was in the way into `BenchBook Not Opened …`. `BenchBook
  Deleted` is removed only after the new store opens at that launch.
  Settings.json, backups and `BenchBook Before Restore …` folders stay.
  Windows' wait for the old process already really waits
  (`Process.WaitForExit`), so the Mac's restore bug doesn't apply here.
- **Done:** files and pages from elsewhere (#8, BenchBook#77).
  `ZipChecks.CheckLayout` reads the ZIP's own directory before `ZipArchive`
  does and applies the spec's limits (entries, directory size, offsets checked
  by subtracting, no overlaps, the Deflate ratio). Reading an entry checks its
  declared size and CRC-32 as well as the manifest's size and SHA-256. .NET's
  entry stream already stops at the declared size, so a longer entry fails its
  CRC. Titles, site names and channel names keep 300 characters. The CSV and
  UTF-8 rules were already as the spec says (`HostileInputTests`).
- **Done:** notes fields (#9, BenchBook#94). Windows editors already put
  each label above its field, so Notes was already full width. The image
  viewer's Info now starts with Build Photo (Stage, Taken, Notes), with the
  notes under their label.
- **Done:** Send Feedback in Settings › About (#10, `Core\Library\FeedbackEmail.cs`).
  A `mailto:` link with the spec's prompts, "BenchBook <version as About
  shows it>" and "Windows 10.0.<build>". With no mail app set up, it gives
  the address instead.
- **Done:** schema 8.0.0, entry sheets in the store, backups, restore and
  project files (#11, BenchBook#56; `Core\EntrySheets\EntrySheetService.cs`,
  `Store\LibraryStore.EntrySheets.cs`, migration step 5). The database
  deletes a sheet with its project, and an item with its photo or reference.
  Moving a reference to another project takes it off the sheet, as the spec
  says items are the sheet's own project's. The Mac leaves it on, so the spec
  and the Mac code disagree there.
- **Done:** the format fixtures (#7): `tests\...\Fixtures\format\` holds
  copies of `spec\fixtures\format`, kept byte for byte (`.gitattributes`).
  `FormatFixtureTests` checks each set's records, imports and restores it,
  and exports the current set again. Add each new set the Mac adds.
- **Done:** the entry sheet window and PDF (#12, `Viewers\EntrySheetWindow.cs`,
  `Core\EntrySheets\EntrySheetContent.cs`, `Pdf\EntrySheetPdf.cs`). The PDF
  is drawn with PDFium in Segoe UI (regular, semibold, bold and italic from
  the Fonts folder), measured by a TextBlock, so it wraps a little
  differently from the Mac, as the spec allows. Pictures go in as JPEGs made
  with WIC (`Services\SheetImages.cs`: EXIF orientation applied, 2,400 px at
  most, transparency on white). The paper is the default printer's
  (`Services\DefaultPaper.cs`, winspool), else A4. Opened from Entry Sheet… in
  a project's right-click menu and the project page's ••• menu
  (Ctrl+Shift+E), the header's Entry Sheet button once there's a sheet, and
  Add to Entry Sheet on build photos and image references. The window
  catches up with changes made elsewhere when it's activated. The splitter
  between the form and the PDF is a small handle of BenchBook's own, as
  WinUI has no GridSplitter outside the Toolkit.
- **Done:** video moments from links (#13, Mac #95). A video link is matched
  to the project's saved videos by site and id (`ReferenceImporter.ExistingVideo`),
  so #7's "exactly the same address" rule now applies to webpages only. A
  timestamp adds a moment (`LibraryStore.InsertVideoMoment`) unless one is
  less than a second away (`VideoMomentService.Tolerance`). The Safari result
  parts don't apply until there's a browser extension.
- **Done:** editing a video's moments (#14, Mac #96; `Capture\VideoMomentService.cs`,
  `Views\ReferenceDetailsDialog`). Every video's details show Moments with
  Add Moment…, and each row's ⋯ menu or right-click has Edit Moment… and
  Delete Moment…. A dialog can't open over the details, so the moment editor
  and the delete question are flyouts. Changes save straight away, so the
  gallery refreshes even after Cancel (`ReferenceDetailsDialog.MomentsChanged`).
- **Done:** chapters as moments (#15, Mac #98; `Capture\VideoChapters.cs`,
  a port of the Mac's parser with its tests). The details' Moments section
  offers Add as Moments in place of the empty hint, and checks again after
  Refresh fetches a new description.
- **Done:** welcome and About wording (#16): Ready for the Show in the
  welcome's first step (the entry sheet's document icon, as Fluent has no
  rosette), and Send Feedback… at the bottom of You're Ready, where a
  missing mail app shows the address with Copy in the step itself. About
  reads like "BenchBook 1.7.0 (132)"; its No Mail App dialog has Copy
  (`Services\Feedback.cs`).
- **Done:** a video's tile shows its moment count, else its channel (#17,
  Mac #100; `ReferenceText.Details`).
- **Windows only, not in the spec yet:** resizable table columns (#19,
  `ColumnLayout` in `Views\TableRows.cs`). In the Kits and Paints screens
  and a project's Kits, Paint and Aftermarket tabs, the edge of each titled
  column in the header can be dragged, as in File Explorer. The widest
  flexible column (Name, Kit, Paint, Part) keeps taking up the space that's
  left, so the table still fits the window; dragging its edge resizes the
  column after it. Widths are kept in `Settings.ColumnWidths` by table and
  column, and right-clicking the header offers Reset Column Widths.
- **Windows only, not in the spec yet:** tables that scroll sideways (#40,
  from a tester). `ColumnLayout.Scroller` puts a table's
  header and list in one horizontal ScrollViewer; the table fills the window
  while it fits, and otherwise keeps `ColumnLayout.MinimumWidth` (fixed and
  dragged columns at their width, flexible ones at 110 px). Only the list
  scrolls up and down, so with a very wide table its vertical scroll bar is
  at the table's right edge. A dragged column can now grow past the window.
  Notes columns now follow the Mac (#42, Mac `104f9bd`): just before Link
  in Kits and Aftermarket, last in Paints, not sorting; the first non-empty
  line with "…" when more follow, and the whole note as the tooltip
  (`TableRows.NotesCell`). Paints' columns can be hidden, except Brand and
  Name (`Settings.HiddenPaintColumns`); their dragged widths stay keyed by
  heading.
- **Done:** the Firefox extension (#21; `extension\`,
  `Browser\BrowserHost.cs`, `Core\Capture\BrowserCapture.cs`). The web part
  is the Mac's `WebExtension/` as of Mac `6acc0d4`, in English only, with a
  Firefox manifest (id `benchbook@jvanlint.github.io`), Ctrl+Return as well
  as ⌘Return, Segoe UI, and a panel button that asks for site access when
  Firefox has had it turned off. It has Save Moment (Mac #97). Copy later
  Mac changes to it by hand, and run its tests with Node (`extension\README.md`).
  - BenchBook.exe is the native messaging helper. `Program.cs` replaces the
    XAML Main (`DISABLE_XAML_GENERATED_MAIN`), so when Firefox starts it with
    the extension's id it answers through its input and output without
    starting WinUI, and exits. It never opens the library: like the share
    window, it reads `Inbox\Projects.json` (now with the library's tags) and
    commits version 2 envelopes with `source: "browser"`, and `amends` for
    Change…. An upload is a staging folder named by its id.
  - The app writes a result for each browser envelope to `Inbox\Results\`,
    which the helper waits up to 5 seconds for, and alerts only for the
    browser's failures. If BenchBook isn't open (it holds a named mutex per
    library), the helper starts it minimised with `--in-background`, outside
    Firefox's job object when Firefox allows it.
  - Each launch of an unpackaged build on the real library writes
    `%LOCALAPPDATA%\BenchBook\Browser\com.jasonvanlint.benchbook.firefox.json`
    and names it under `HKCU\Software\Mozilla\NativeMessagingHosts`. The
    development package can't be started by Firefox, so it doesn't register.
  - Signed by Mozilla as an unlisted add-on (version 1.0, provisionally
    approved on 2026-12-20, in the user's own developer account). The signed
    copy is `build\BenchBook-Firefox.xpi`; `build\Release.ps1` attaches it to
    every release, and Settings › Browser Extension › Get the Firefox
    Extension links to `releases/latest/download/BenchBook-Firefox.xpi` (#22).
  - A new version: raise `version` in `extension\manifest.json` (Mozilla
    takes each once), run `build\Extension.ps1`, and the user uploads the
    `.xpi` to addons.mozilla.org and puts the signed copy in
    `build\BenchBook-Firefox.xpi`. Mozilla reformats `manifest.json` when it
    signs; nothing else changes.
  - Edge and Chrome (#23): the same code. `build\Extension.ps1` makes
    `BenchBook-Chromium-<version>.zip` (for both stores) from Firefox's
    manifest, with `chromium\service-worker.js` loading the background
    scripts, and `BenchBook-Chromium-test\`, unpacked, with the public key in
    `extension\chromium\test-key.txt` for a fixed test id. No private key is
    kept. BenchBook writes `com.jasonvanlint.benchbook.chromium.json`, with
    `allowed_origins` from `BrowserHost.ChromiumExtensionIds`, and names it
    under `HKCU\Software\Microsoft\Edge\NativeMessagingHosts` and
    `HKCU\Software\Google\Chrome\NativeMessagingHosts`.
  - Each store gives the extension its own id, shown once the zip is
    uploaded as a draft. Add each to `ChromiumExtensionIds` and release
    BenchBook before the store listing goes live, then add Get the Edge
    Extension and Get the Chrome Extension to Settings with the store pages.
  - Edge Add-ons (#24): CRX ID `lbofbmlblpmhaffbaeneknlkapablabh`
    (`BrowserHost.EdgeExtensionId`), from the user's Partner Center draft on
    2026-12-20. Live in the store from 2026-12-26. Settings › Browser
    Extension › Get the Edge Extension opens
    `microsoftedge.microsoft.com/addons/detail/<id>`. Partner Center's Store
    ID and Product ID aren't needed.
  - Chrome Web Store: Item ID `gighofjknfcpdgcamokkabidfkgobigk`
    (`BrowserHost.ChromeExtensionId`), from the user's dashboard on
    2026-12-29, allowed from 2.0.4. Submitted without automatic publishing.
    Store art is in `artifacts\chrome-store\`. Once it's live, add Get the
    Chrome Extension to Settings with its store page.
  - Other Chrome-based browsers (Brave, Vivaldi, Opera) would need their own
    registry keys. The Mac would need its own Firefox helper (the extension
    is the same).

## Releasing

Decided with the user on 2026-11-14: releases are direct downloads from GitHub
Releases. There's no Store, and for now no certificate. The user is an
individual in Australia, so Azure Artifact Signing isn't available; signing
would need a paid OV certificate with cloud signing.

- Releases are unpackaged, unsigned zips, one for x64 and one for Arm64, each a
  `BenchBook` folder with `BenchBook.exe`, plus `SHA256SUMS.txt`. Windows warns
  the first time the app runs. Without a package there's no share target.
- `build\Release.ps1 -Version 0.2.0` builds them into `artifacts\`, the same on
  a PC as on GitHub. It publishes with `-p:BenchBookUnpackaged=true` and stamps
  the `.exe` as `0.2.0.<commit count>`. Settings › About shows "BenchBook 0.2.0 (123)".
- `.github\workflows\release.yml` runs on a pushed `v*.*.*` tag: it runs the
  tests, builds the zips and makes a **draft** release, marked as a
  pre-release for 0.x. The user publishes it. Run by hand, it keeps the zips as
  a workflow artifact instead.
- Notes written for a version go in `build\notes\<version>.md`. The
  workflow puts them at the top of Changes, which the update window also
  shows, so they're where to tell existing users what to do.
- Versions follow the Mac's: decided with the user on 2026-11-25, starting
  with 1.3.0, which matches Mac 1.3.0 (0.x releases came before).
- Day-to-day builds stay MSIX (`Package.appxmanifest`, development package).
- `.github\workflows\build.yml` checks every push to any branch (not
  `.md`-only ones): both test projects, then the packaged app for x64 and
  Arm64. It's read-only and makes nothing to download.

### Updates

The spec chose NetSparkleUpdater (`windows-app.md`, "Distribution and
updates"). It's in Core as `NetSparkleUpdater.SparkleUpdater` 3.1.0 (MIT),
added on 2026-11-25. Only its feed reading and writing, version comparison
and Ed25519 checks are used. It has no WinUI window and can't install a zip on
Windows, and its `SparkleUpdater` keeps settings in the registry.

- Feeds: `appcast-windows-x64.xml` and `appcast-windows-arm64.xml` in the
  root of the BenchBook-Site repository (GitHub Pages), each with a
  `.signature` beside it. Each has one item: the release's zip on GitHub
  Releases. The update window shows the item's description, which is the
  Changes list from the release notes.
- Key: a Windows-only Ed25519 pair. The public half is
  `UpdateFeed.PublicKey`. The private
  half is the `BENCHBOOK_UPDATE_PRIVATE_KEY` Actions secret, which only the
  user sets. `dotnet run --project build\UpdateFeed -- keys <file>` makes a
  pair.
- A check sends only `User-Agent: BenchBook/<version>`, as the Mac's does.
  Settings keeps the answer to the second launch's question, the time of the
  last check and the skipped version (`AppSettings`).
- Install Update downloads into `%LOCALAPPDATA%\BenchBook\BenchBook Update`,
  checks the zip's size and signature, unpacks it, and starts the new
  `BenchBook.exe --install-update Plan.json`. That copy waits for the old one
  to close, copies itself beside the app folder, swaps the folders, and opens
  the new version. The old folder is kept as `<name>.old-xxxxxxxx` and removed
  at the next launch. **Every later version must keep accepting a format 1
  plan**, because the version before it hands over this way.
- It refuses a folder it can't write beside, and a folder that holds the
  library or is inside it. Then it offers the download page instead. The MSIX
  development package always offers the download page.
- The release workflow writes and signs the feeds (`build\UpdateFeed`) and
  attaches them to the draft. Without the secret, it warns and makes no feeds.
  `build\GoLive.ps1 -Version x.y.z` publishes the draft, checks the zips
  download, and pushes the feeds to the website. That's when copies are
  offered the update. Then it removes the feeds from the release, so a
  published release lists only the zips and `SHA256SUMS.txt`. Run again on a
  live release, it says so and stops. The user runs it.

## Working rules

These are the user's rules for the Mac app, and they apply here too.

**Git**

- One branch per issue or feature, named `issue-N-short-name`.
- Commit or merge only when asked. "Commit this" means commit on the branch.
  "Commit to main" means: commit on the branch, `git merge --ff-only` into
  main, delete the branch, and push main. No pull requests.
- Commit messages say what changed for the user, and end with "Fixes #N" when
  there's an issue.

**Code**

- Native Windows controls, system fonts, system colours and Fluent icons.
  Nothing custom-drawn where a standard control exists.
- No new dependency (NuGet package, native library or tool) without
  discussing it with the user first, including why the built-in option isn't
  enough.
- Don't add sample records to the user's library. Tests use their own temporary
  libraries.
- Never delete or recreate the user's store or files to recover from an error.
  Report the error and leave the data as it is.
- Keep the user's original files byte-for-byte.
- Write in British English ("colour"), in short, plain sentences, as the Mac
  app does.

**Honesty**

- When a check can't be run, such as a build, a test or trying something on a
  real device, say so plainly. Don't report it as done.
- Report test failures as they are.

**Privacy and the web**

- No telemetry, analytics, accounts or cloud services.
- Web requests only fetch link details, as `behaviour.md` describes. The
  User-Agent stays the honest `BenchBook (link preview)`. Never get around a
  site's bot checks.
- Don't send the user's email address or other personal details to any
  service.
- Signing certificates and Store credentials are handled by the user only.
  Never ask for them, store them, or put them on a command line.

**Testing with the user**

- Run builds and unit tests yourself.
- The user tries the UI themselves. Don't drive the app with synthetic clicks
  or keystrokes.
- Screenshots: capture only BenchBook's own window, never the whole screen.

## When the Mac app changes

The Mac app is the reference. If a change on the Mac affects the format or the
rules, its commit updates `..\BenchBook\spec\`. Check `git -C ..\BenchBook log -- spec/` for
changes since the last time you looked.
