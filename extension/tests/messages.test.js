// The extension's text: every message the code uses is in each language,
// and the translations keep their placeholders and each language's typography.
// Run with: node --test extension/tests/
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { LOCALES, messages, getMessage } = require("./i18n.js");

const SOURCE = path.join(__dirname, "..");
const languages = fs.readdirSync(LOCALES).filter((name) => !name.startsWith("."));
const english = messages("en");

// Names read with text("…") in the scripts, and __MSG_…__ in the manifest.
function namesUsed() {
  const used = new Set();
  for (const file of fs.readdirSync(SOURCE).filter((name) => /\.(js|json|html)$/.test(name))) {
    const source = fs.readFileSync(path.join(SOURCE, file), "utf8");
    for (const match of source.matchAll(/\btext\(\s*"([A-Za-z0-9_]+)"/g)) used.add(match[1]);
    for (const match of source.matchAll(/__MSG_([A-Za-z0-9_]+)__/g)) used.add(match[1]);
    // A choice between two names, as in text(isPDF ? "pdfFrom" : "webPageFrom", …).
    for (const line of source.split("\n").filter((line) => line.includes("text("))) {
      for (const match of line.matchAll(/\?\s*"([A-Za-z0-9_]+)"\s*:\s*"([A-Za-z0-9_]+)"/g)) {
        used.add(match[1]);
        used.add(match[2]);
      }
    }
  }
  return used;
}

test("every language is there, and English is the default", () => {
  // BenchBook for Windows is in English only, so its extension is too.
  assert.deepEqual(languages.sort(), ["en"]);
  const manifest = JSON.parse(fs.readFileSync(path.join(SOURCE, "manifest.json"), "utf8"));
  assert.equal(manifest.default_locale, "en");
});

test("every message the code uses is in every language", () => {
  const used = namesUsed();
  assert.ok(used.size > 30, `only found ${used.size} messages in use`);
  for (const language of languages) {
    const missing = [...used].filter((name) => !(name in messages(language)));
    assert.deepEqual(missing, [], `${language} is missing messages`);
  }
});

test("every message is used, and each language has the same ones", () => {
  const used = namesUsed();
  assert.deepEqual(Object.keys(english).filter((name) => !used.has(name)), [], "messages no code uses");
  for (const language of languages) {
    assert.deepEqual(Object.keys(messages(language)).sort(), Object.keys(english).sort(), language);
  }
});

test("translations keep their placeholders, and each has a description", () => {
  const referenced = (message) => [...message.matchAll(/\$([A-Za-z0-9_]+)\$/g)].map((m) => m[1].toLowerCase()).sort();
  for (const language of languages) {
    for (const [name, entry] of Object.entries(messages(language))) {
      assert.ok(entry.message.trim(), `${language} ${name} is empty`);
      assert.ok(entry.description, `${language} ${name} has no description for translators`);
      const declared = Object.keys(entry.placeholders || {}).sort();
      assert.deepEqual(referenced(entry.message), declared, `${language} ${name}`);
      assert.deepEqual(declared, Object.keys(english[name].placeholders || {}).sort(), `${language} ${name}`);
    }
  }
});

test("placeholders are filled in", () => {
  assert.equal(getMessage("en", "savedTo", ["F-16CJ"]), "Saved to F-16CJ");
  assert.equal(getMessage("en", "downloadRefused", [403]), "The website didn't allow the file to be downloaded (error 403).");
});
