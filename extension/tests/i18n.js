// A stand-in for the browser's i18n API that reads the extension's own
// message files, so the tests see the text people do.
"use strict";

const fs = require("node:fs");
const path = require("node:path");

const LOCALES = path.join(__dirname, "..", "_locales");

function messages(language) {
  return JSON.parse(fs.readFileSync(path.join(LOCALES, language, "messages.json"), "utf8"));
}

// As browsers do: each $NAME$ becomes its placeholder's content, in which
// $1, $2… are the substitutions. An unknown name gives "".
function getMessage(language, name, substitutions = []) {
  const entry = messages(language)[name];
  if (!entry) return "";
  return entry.message.replace(/\$([A-Za-z0-9_@]+)\$/g, (_, key) => {
    const placeholder = (entry.placeholders || {})[key.toLowerCase()];
    if (!placeholder) return "";
    return placeholder.content.replace(/\$(\d)/g, (_, n) => String(substitutions[Number(n) - 1] ?? ""));
  });
}

function install(language = "en") {
  globalThis.browser = { i18n: { getMessage: (name, substitutions) => getMessage(language, name, substitutions) } };
}

module.exports = { LOCALES, messages, getMessage, install };
