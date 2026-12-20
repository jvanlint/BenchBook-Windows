// The Edge and Chrome package: its service worker loads files that exist,
// and the test key gives the id BenchBook allows.
"use strict";
const test = require("node:test");
const assert = require("node:assert");
const crypto = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");

const extension = path.join(__dirname, "..");
const read = (...parts) => fs.readFileSync(path.join(extension, ...parts), "utf8");

// Chrome's id: the first 16 bytes of the key's SHA-256, each hex digit as a letter from a to p.
function extensionId(base64Key) {
  const hash = crypto.createHash("sha256").update(Buffer.from(base64Key, "base64")).digest("hex");
  return [...hash.slice(0, 32)].map((digit) => String.fromCharCode(97 + parseInt(digit, 16))).join("");
}

test("the test key's id is one BenchBook allows", () => {
  const id = extensionId(read("chromium", "test-key.txt").trim());
  const host = fs.readFileSync(path.join(extension, "..", "src", "BenchBook.App", "Browser", "BrowserHost.cs"), "utf8");
  const ids = host.match(/ChromiumExtensionIds\s*=\s*\[([^\]]*)\]/)[1];
  assert.ok(ids.includes(`"${id}"`), `${id} isn't in BrowserHost.ChromiumExtensionIds`);
});

test("the service worker loads the background scripts", () => {
  const worker = read("chromium", "service-worker.js");
  const files = worker.match(/importScripts\(([^)]*)\)/)[1].match(/"[^"]+"/g).map((name) => JSON.parse(name));
  assert.deepStrictEqual(files, ["capture.js", "background.js"]);
  const manifest = JSON.parse(read("manifest.json"));
  assert.deepStrictEqual(manifest.background.scripts, files, "Firefox's background scripts and the service worker's differ");
});
