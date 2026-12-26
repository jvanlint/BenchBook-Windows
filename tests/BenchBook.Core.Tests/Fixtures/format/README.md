# Format fixtures

Sample files that both apps' tests read, so the Mac and Windows apps can't
drift apart on the [library format](../../library-format.md) without a test
failing. All the data is made up.

Each schema version has a folder, such as `8.0.0/`, holding:

| File | What it is |
|---|---|
| `project.benchbookproject` | A project file with one project that has every kind of record: image, PDF, webpage, video, note and snippet references; tags; a video moment; note, arrow and highlight markups; a build photo; paints, a mix and a colour with no paint chosen; an aftermarket part; a kit; an entry sheet; and, from 12.0.0, a checklist with one item ticked. Personal details are included. |
| `project.expected.json` | What a correct import of it holds. |
| `backup.benchbookbackup` | A format 2 backup of a library holding that project, plus a kit and an owned paint that no project uses, and, from 13.0.0, an aftermarket part that no project uses and isn't owned. |
| `backup.expected.json` | What a correct restore of it holds. |

The records include the details that are easy to get wrong: names beyond
ASCII (`Sample Jet — “Kestrel” Ⅱ`, `cockpit détail.png`), dates with
milliseconds, uppercase ids, amounts of money, an entry sheet's `workDone`
kept as `""`, and optional fields left out when empty.

## expected.json

```json
{
  "schemaVersion": "8.0.0",
  "counts": { "projects": 1, "references": 6, … },
  "records": { "projects": [ { "id": "…", "name": "…", … } ], … }
}
```

- `counts`: the number of records in every table. A table that isn't listed
  has none.
- `records`: every record, with every field the file has. A field that isn't
  listed must be left out (or `null`) when the app writes the record again.

## What each app's tests do

1. Open each set's project file, check its records against
   `project.expected.json`, and import it into an empty library.
2. Check each set's backup: every file matches the manifest, and its records
   match `backup.expected.json`. The Windows app, which backs up in format 2,
   restores it into an empty library instead. The Mac only checks it: it
   backs up in format 1.
3. For the current schema only: import the project file, export the project
   again and check that the records and files are the same. Only the
   manifest's `createdAt`, `appVersion` and `platform` may differ.

Compare ids without regard to case, dates as instants (to the millisecond)
and amounts of money by value: the Mac writes 42.50 as `"42.5"`.

Older sets keep being read: an app must still open a project file from an
older schema. Their records are checked as the file holds them, before any
upgrade.

## Adding a set

Each schema change adds a new folder in the same commit as the change. Never
change a set once it's committed.

On the Mac, the generator is a test in the shared package that only runs
when asked:

```sh
cd Packages/BenchBookKit
TEST_RUNNER_BENCHBOOK_FORMAT_FIXTURES=/path/to/output \
  xcodebuild test -scheme BenchBookKit-Package -destination 'platform=macOS' \
  -only-testing:'BenchBookKitTests/FormatFixtureTests/writeAFixtureSet()'
```

Ids and dates are new each time, so a set made twice isn't byte-for-byte
the same; its tables, fields and counts are.

It writes `/path/to/output/<schemaVersion>/`. Check the new tables and fields
are filled in (add them to `SampleLibrary` in `FormatFixtureTests.swift` if
not), then copy the folder here.
