# PC sync: an iPhone or iPad with BenchBook for Windows (draft)

Draft for `spec/`, written from the Windows side on 2026-12-29. Nothing here
is built yet. It's meant to become the contract between BenchBook for Windows
and BenchBook for iPhone and iPad, as `library-format.md` is for project files.

## Decisions so far

Decided with the user on 2026-12-29:

- The iOS app is built on the Mac side, on `BenchBookKit`.
- An iOS library syncs one of two ways, chosen by the user: **iCloud** (with
  Macs, as #109) or **a PC** (this document). Never both. Projects still move
  between the two as project files.
- The Mac stays iCloud only.
- The first version is a **companion**: the PC holds the library, and the
  iPhone or iPad carries it to the bench and captures new things. It isn't a
  second full copy that can change anything.
- Windows serves it with Kestrel (ASP.NET Core, part of .NET).

## What the user sees

**On the PC:** Settings › iPhone and iPad.

- **Sync with iPhone and iPad**, off at first. While it's on, BenchBook
  listens on the local network, and only while it's running.
- **Pair a Device…** shows a QR code for 5 minutes, with "Open BenchBook on
  your iPhone or iPad, choose Sync with a PC, and scan this code."
- **Paired devices**: each device's name and when it last synced, with
  Remove. Removing one stops it syncing straight away.

**On the iPhone or iPad:** choosing Sync with a PC asks for the camera,
scans the code, and asks for local network access ("BenchBook finds your PC
on your network to sync your library.").

- The whole library's records come across: projects, references, build
  photos, checklists, kits, aftermarket parts, paints, tags and entry sheets.
  They're read-only on the device, except for the changes listed under
  [What the device can change](#what-the-device-can-change).
- Files (photos, PDFs, pictures) come across for the projects the user marks
  **Keep on This Device**, and otherwise when they're opened, if the PC can
  be reached.
- Changes made on the device wait in an outbox until the PC can be reached.
  The device shows "N changes waiting for <PC name>".
- Syncing happens while BenchBook is open on the device, and when it opens.
  iOS doesn't let it keep a connection in the background.

## Roles

- **Host**: BenchBook for Windows. It holds the library and decides what's in
  it. Several devices can pair with one host.
- **Device**: BenchBook for iPhone or iPad in PC mode. It pairs with one
  host. Its records are a copy of the host's, replaced at each sync, plus its
  outbox.

The device never sends records. It sends **operations**: small, named
changes such as "add this photo to these build photos" or "tick this
checklist item". The host applies each one to the library as it is then,
the same way it would if the user had made that change on the PC. So there
are no conflicting copies to merge, and the two apps don't need the same
schema version (see [Versions](#versions)).

## Finding the PC

- The host advertises `_benchbook-sync._tcp` with Bonjour (DNS-SD) while
  sync is on, on a port the system picks. Windows has this built in
  (`DnsServiceRegister`, Windows 10 1809 and later).
- TXT record: `v=1` (protocol version) and `host=<host id>`. The service
  name is the PC's name, as Windows shows it.
- The device remembers the host's last address and port, and tries that
  first, then browses for the host id. Networks that block multicast still
  work while the address is the same.
- iOS needs `NSLocalNetworkUsageDescription` and `NSBonjourServices`
  (`_benchbook-sync._tcp`) in its Info.plist.

## Pairing and security

Everything goes over TLS 1.2 or later. There are no accounts and no
certificate authority: the device pins the host's certificate.

- **Certificate**: the host makes a self-signed ECDSA P-256 certificate when
  sync is first turned on. It's kept in
  `%LOCALAPPDATA%\BenchBook\Sync\`, with the private key protected by
  Windows (DPAPI, current user). It isn't in backups or project files.
- **The QR code** holds
  `benchbook-pair:?host=<host id>&addr=<ip>:<port>&fp=<SHA-256 of the certificate, base64url>&code=<pairing code>`.
  The pairing code is 128 random bits, base64url, valid for one pairing and
  5 minutes.
- **Pairing**: the device connects to `addr`, checks that the certificate's
  SHA-256 is `fp`, and sends `POST /v1/pair` with the code, its device id
  (a UUID it makes once) and its name ("Sam's iPhone"). The host answers
  with a **device token**: 256 random bits, base64url. The host keeps only
  the token's SHA-256. The device keeps the token in its Keychain.
- **Every later request** has `Authorization: Bearer <token>`, on a
  connection whose certificate matches `fp`. A wrong or removed token gets
  401, and the device says "This iPhone was removed from <PC name>. Pair it
  again to keep syncing."
- **Local addresses only**: the host refuses connections from anything but
  private and link-local addresses (10/8, 172.16/12, 192.168/16, 169.254/16,
  fc00::/7, fe80::/10). Five wrong pairing codes close pairing until Pair a
  Device… is chosen again.
- The first time it listens, Windows Firewall asks the user. BenchBook asks
  for private networks only.

## Requests

All JSON is UTF-8. Dates are ISO 8601 with milliseconds, as in
`library-format.md`. Every path starts `/v1/`.

| Request | What it does |
|---|---|
| `GET /v1/info` | No token needed. `{ "protocol": 1, "host": "<host id>", "name": "<PC name>", "app": "2.1.0", "schemaVersion": "13.0.0" }` |
| `POST /v1/pair` | Pairing, as above. |
| `GET /v1/library` | The whole library's records, as described below. Sends an `ETag`; with `If-None-Match` and nothing changed, 304. |
| `GET /v1/files/<asset id>` | An asset's file, as stored. `Content-Length`, an `ETag` of its SHA-256, and ranges, so a long download can carry on. |
| `GET /v1/posters/<reference id>` | A video link's or webpage's poster JPEG, or 404. |
| `PUT /v1/uploads/<upload id>` | A file for an operation, with its SHA-256 in `X-BenchBook-SHA256`. The upload id is a UUID the device makes. Kept for 24 hours, or until an operation uses it. |
| `POST /v1/operations` | Operations from the outbox, in order. See below. |
| `DELETE /v1/pairing` | The device stops syncing; the host forgets its token. |

### The library

`GET /v1/library` answers with the same `library.json` as a format 2 backup
(`library-format.md`): every table, every record, with personal details,
because the device is the user's own. It's written fresh for each request
that changes; the `ETag` is its SHA-256.

It adds one field at the top level: `"library": "<library id>"`. That's a
UUID the host makes for its library, and makes again when the library is
restored or deleted. When it changes, the device sends its outbox, then
drops its copy and every cached file and starts again.

Records are small next to files, so the whole set is sent each time. Even a
large library is a few megabytes. If that becomes too slow, a later version
can add changes since a revision. That will need deleted-record markers in
the store, which nothing has yet.

### Files on the device

- The device fetches the files of projects marked Keep on This Device after
  each sync. Others are fetched when opened, and kept in a cache of up to
  2 GB (least recently used go first), as the Mac's iCloud cache is.
- Each file is checked against its asset's `sha256` before it's used.
- Thumbnails are made on the device. Posters are fetched with their project's
  files.

## What the device can change

Each operation has an `id` (a UUID made on the device, so sending it twice
applies it once), a `kind`, the time it was made (`at`), and its own fields.
New records carry ids made on the device, which the host keeps unless one is
already taken.

| Kind | Fields | The host… |
|---|---|---|
| `addReferences` | `project`, `items`: files (an upload id and original name), links (with an optional title) or text (with an optional source page) | Adds them as a capture would, with the same rules for duplicates, video moments and checks on files. |
| `addBuildPhotos` | `project`, `photos`: an upload id, original name, and optionally `takenAt`, `stage`, `notes` | Adds them as Add Photos… does. EXIF dates are read on the host, as usual. |
| `addChecklistItem` | `project`, `item` (id), `text` | Adds it at the end of the list. |
| `setChecklistItemTicked` | `item`, `ticked` | Ticks or unticks it. |
| `setProjectStatus` | `project`, `status` | Sets the status, with the usual effect on the project's kits. |
| `markBought` | `paint`, `kit` or `part` | Marks it owned, as Mark as Bought does on the Shopping List. |
| `addNote` | `project`, `text`, optional `title` | Adds a text reference. |

The host answers with one result per operation, in order:

```json
{ "results": [
  { "id": "…", "result": "applied" },
  { "id": "…", "result": "alreadyApplied" },
  { "id": "…", "result": "failed", "message": "“F-16C Viper” is no longer in your library." }
] }
```

- An operation on a record that's gone fails with a message saying so. The
  device shows failures once, then drops them from the outbox.
- The host remembers operation ids it has applied for 30 days, in
  `Sync\Applied.json`, not in the library.
- A request holds at most 100 operations and 1 MB of JSON. Uploaded files
  follow the usual limits (200 MB, 300 megapixels, the accepted kinds).
- After `POST /v1/operations`, the device fetches `GET /v1/library` again,
  so what it shows is what the host made of its changes. Until then, it shows
  waiting changes in place, marked as waiting.

Anything not in the table (editing a reference's details, box notes, PDF
markup, kits, paints, deleting) is done on the PC in the first version.

## Versions

- The device checks `protocol` in `/v1/info`. If it's newer than the device
  knows: "<PC name> has a newer version of BenchBook. Update BenchBook on this
  iPhone to keep syncing." If it's older, the device says the PC needs
  updating.
- `schemaVersion` can differ. The device reads `library.json` as it reads a
  backup: unknown fields are ignored, and an older schema is upgraded as it's
  read. As the device never sends records back, nothing it doesn't know is lost.
- A new kind of operation needs a newer protocol version, or the host
  answers `failed` with "Update BenchBook on your PC to sync this change."

## Not in the first version

- Changing anything outside the table above on the device.
- Syncing in the background on iOS, or without BenchBook open on the PC.
- Reaching the PC from outside the local network.
- Changes since a revision instead of the whole library each time.

## Windows work

- Kestrel in the app process, started and stopped with the setting, with
  the certificate, token checks and the local-address rule.
- Bonjour advertising through `DnsServiceRegister`.
- Settings › iPhone and iPad: the switch, Pair a Device… with the QR code
  (drawn by BenchBook from the QR spec; a library for it would be a new
  dependency to discuss), and the device list.
- `/v1/library` from the backup writer's `library.json`, `/v1/files` from
  `Originals`, uploads into a staging folder in `Sync\`, and operations
  applied through the services the UI already uses, with their results.
