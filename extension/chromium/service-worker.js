// Edge and Chrome run an extension's background part as a service worker,
// which loads its scripts this way. Firefox lists them in its manifest.
"use strict";
importScripts("capture.js", "background.js");
