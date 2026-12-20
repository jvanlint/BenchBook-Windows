# BenchBook for Firefox, Edge and Chrome

The Windows counterpart of BenchBook's Safari extension
(behaviour.md › Browser extension). Its web part is a copy of the Mac's
`WebExtension/` (as of Mac `6acc0d4`), in English only. BenchBook.exe is its
native messaging helper (`src\BenchBook.App\Browser\BrowserHost.cs`).

`manifest.json` is Firefox's. `build\Extension.ps1` makes the Edge and Chrome
one from it: a service worker (`chromium\service-worker.js`) loads the same
background scripts, and the Firefox settings are left out.

## Trying it before it's published

First run a BenchBook that isn't the development package, such as a release
zip or one made with `build\Release.ps1`, once. It registers the helper with
Firefox, Edge and Chrome for your Windows account.

- **Firefox:** open `about:debugging`, choose This Firefox, then Load
  Temporary Add-on…, and pick `extension\manifest.json`. It stays until
  Firefox closes.
- **Edge or Chrome:** run `build\Extension.ps1`. Open `edge://extensions` or
  `chrome://extensions`, turn on Developer mode, choose Load unpacked, and
  pick `artifacts\BenchBook-Chromium-test`. Its manifest has the public key
  in `chromium\test-key.txt`, so its id is
  `dgfhafdhlhjcjelmfhppkpoahcmniinm`, which BenchBook allows. There's no
  private key: it isn't needed to load an unpacked extension.

## Tests

    node --test extension/tests/capture.test.js extension/tests/messages.test.js extension/tests/chromium.test.js

## Releasing it

`build\Extension.ps1` makes, in `artifacts\`:

- `BenchBook-Firefox-<version>.xpi`. Firefox only installs extensions Mozilla
  has signed, so upload it to addons.mozilla.org as an unlisted add-on with
  your own developer account, and offer the signed copy it gives back.
- `BenchBook-Chromium-<version>.zip`, for the Edge Add-ons store and the
  Chrome Web Store. Each store gives the extension its own id, shown once the
  zip is uploaded as a draft. BenchBook must list that id
  (`BrowserHost.ChromiumExtensionIds`) in a release before the browser lets
  the extension talk to it.
