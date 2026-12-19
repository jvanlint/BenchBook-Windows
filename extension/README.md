# BenchBook for Firefox

The Windows counterpart of BenchBook's Safari extension
(behaviour.md › Browser extension). Its web part is a copy of the Mac's
`WebExtension/` (as of Mac `6acc0d4`), in English only, with a Firefox
manifest. BenchBook.exe is its native messaging helper
(`src\BenchBook.App\Browser\BrowserHost.cs`).

## Trying it before it's signed

1. Run a BenchBook that isn't the development package, such as a release
   zip or one made with `build\Release.ps1`, once. It registers the helper
   with Firefox for your Windows account.
2. In Firefox, open `about:debugging`, choose This Firefox, then Load
   Temporary Add-on…, and pick `extension\manifest.json`. It stays until
   Firefox closes.

## Tests

    node --test extension/tests/capture.test.js extension/tests/messages.test.js

## Releasing it

`build\Extension.ps1` makes `artifacts\BenchBook-Firefox-<version>.xpi`.
Firefox only installs extensions Mozilla has signed, so upload it to
addons.mozilla.org as an unlisted add-on with your own developer account,
and offer the signed copy it gives back.
