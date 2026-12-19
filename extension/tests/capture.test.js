// Tests for WebExtension/capture.js. Run with: node --test extension/tests/
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const capture = require("../capture.js");
require("./i18n.js").install("en");

test("names downloads from the server, then the address", () => {
  assert.equal(capture.filenameFor("https://x.com/a/gear.jpg", null, "image/jpeg"), "gear.jpg");
  assert.equal(capture.filenameFor("https://x.com/a/gear", null, "image/png"), "gear.png");
  assert.equal(capture.filenameFor("https://x.com/dl?id=4", 'attachment; filename="Instructions.pdf"', "application/pdf"), "Instructions.pdf");
  assert.equal(capture.filenameFor("https://x.com/dl", "attachment; filename*=UTF-8''F-16%20Gear.pdf", "application/pdf"), "F-16 Gear.pdf");
  assert.equal(capture.filenameFor("data:image/png;base64,AAAA", null, "image/png"), "Image.png");
  assert.equal(capture.filenameFor("https://x.com/", null, ""), "Download");
  assert.equal(capture.filenameFor("https://x.com/a/..%2F..%2Fsecret.png", null, "image/png"), "secret.png");
});

test("recognises PDF addresses", () => {
  assert.equal(capture.hasPDFPath("https://x.com/manual.PDF?x=1"), true);
  assert.equal(capture.hasPDFPath("https://x.com/manual.html"), false);
  assert.equal(capture.hasPDFPath("not a url"), false);
});

test("base64 matches Node's", () => {
  const bytes = new Uint8Array(100000).map((_, i) => i % 256);
  assert.equal(capture.base64(bytes), Buffer.from(bytes).toString("base64"));
});

function fakeBenchBook() {
  const sent = [];
  const send = async (message) => {
    sent.push(message);
    switch (message.action) {
      case "begin": return { ok: true, upload: "U1" };
      case "chunk": return { ok: true };
      case "save": return { ok: true, status: "saved", projectName: "F-16CJ", referenceIDs: ["R1"] };
      default: return { ok: true };
    }
  };
  return { sent, send };
}

test("uploads an image in chunks, then saves it", async () => {
  const size = 5 * 1024 * 1024;
  globalThis.fetch = async () => new Response(new Uint8Array(size), { headers: { "content-type": "image/jpeg" } });
  const benchBook = fakeBenchBook();
  const result = await capture.create(benchBook.send).save(
    { kind: "image", url: "https://cdn.x.com/gear.jpg", pageURL: "https://x.com/f16" },
    { tags: ["Gear"] }
  );
  assert.equal(result.status, "saved");
  const actions = benchBook.sent.map((m) => m.action);
  assert.deepEqual(actions, ["begin", "chunk", "chunk", "chunk", "save"]);
  const save = benchBook.sent.at(-1);
  assert.equal(save.upload, "U1");
  assert.deepEqual(save.item, { kind: "file", filename: "gear.jpg", url: "https://cdn.x.com/gear.jpg", pageURL: "https://x.com/f16" });
  assert.deepEqual(save.tags, ["Gear"]);
});

test("a page that serves a PDF is saved as the file", async () => {
  globalThis.fetch = async (url, options = {}) =>
    new Response(options.method === "HEAD" ? null : new Uint8Array([37, 80, 68, 70]), { headers: { "content-type": "application/pdf" } });
  const benchBook = fakeBenchBook();
  await capture.create(benchBook.send).save({ kind: "page", url: "https://x.com/view?doc=7", title: "Manual" });
  const save = benchBook.sent.at(-1);
  assert.equal(save.item.kind, "file");
  assert.equal(save.item.filename, "view.pdf");
  assert.equal(save.item.pageURL, "https://x.com/view?doc=7");
});

test("explains a refused download and doesn't contact BenchBook", async () => {
  globalThis.fetch = async () => new Response("no", { status: 403 });
  const benchBook = fakeBenchBook();
  const result = await capture.create(benchBook.send).save({ kind: "image", url: "https://cdn.x.com/a.jpg", pageURL: "https://x.com" });
  assert.equal(result.status, "failed");
  assert.match(result.message, /error 403/);
  assert.deepEqual(benchBook.sent, []);
});

test("passes on BenchBook's error, and copes when it can't be reached", async () => {
  globalThis.fetch = async () => new Response(null, { headers: { "content-type": "text/html" } });
  const refusing = capture.create(async () => ({ ok: false, error: "There are no projects yet." }));
  assert.deepEqual(await refusing.save({ kind: "page", url: "https://x.com/" }), { status: "failed", message: "There are no projects yet." });

  const missing = capture.create(async () => { throw new Error("no host"); });
  const result = await missing.save({ kind: "page", url: "https://x.com/" });
  assert.equal(result.status, "failed");
  assert.match(result.message, /couldn't reach BenchBook/);
});

test("recognises YouTube and Vimeo videos as BenchBook does", () => {
  const youtube = { provider: "youtube", id: "abc_123-X" };
  for (const address of [
    "https://www.youtube.com/watch?v=abc_123-X&list=PL1&t=40s",
    "https://youtube.com/watch?v=abc_123-X",
    "https://m.youtube.com/watch?v=abc_123-X",
    "https://music.youtube.com/watch?v=abc_123-X",
    "https://www.youtube.com/shorts/abc_123-X",
    "https://www.youtube.com/live/abc_123-X?si=x",
    "https://www.youtube-nocookie.com/embed/abc_123-X",
    "https://youtu.be/abc_123-X?t=5",
  ]) {
    assert.deepEqual(capture.videoAddress(address), youtube, address);
  }
  assert.deepEqual(capture.videoAddress("https://vimeo.com/76979871"), { provider: "vimeo", id: "76979871" });
  assert.deepEqual(capture.videoAddress("https://player.vimeo.com/video/76979871?h=1"), { provider: "vimeo", id: "76979871" });
  assert.deepEqual(capture.videoAddress("https://vimeo.com/channels/staffpicks/76979871"), { provider: "vimeo", id: "76979871" });

  for (const address of [
    "https://www.youtube.com/",
    "https://www.youtube.com/@channel",
    "https://www.youtube.com/watch?v=bad%20id",
    "https://www.youtube.com/playlist?list=PL1",
    "https://vimeo.com/channels/staffpicks",
    "https://example.com/watch?v=abc",
    "ftp://youtu.be/abc",
    "not a url",
  ]) {
    assert.equal(capture.videoAddress(address), null, address);
  }
});

test("makes a link to where the video is playing", () => {
  assert.equal(capture.momentURL("https://www.youtube.com/watch?v=abc123&list=PL1&t=9s", 754.9),
    "https://www.youtube.com/watch?v=abc123&t=754s");
  assert.equal(capture.momentURL("https://www.youtube.com/shorts/abc123", 12), "https://www.youtube.com/watch?v=abc123&t=12s");
  assert.equal(capture.momentURL("https://player.vimeo.com/video/76979871", 65), "https://vimeo.com/76979871#t=65s");
  assert.equal(capture.momentURL("https://www.youtube.com/", 10), null);
});

test("shows times as BenchBook does", () => {
  assert.equal(capture.formatTime(0), "0:00");
  assert.equal(capture.formatTime(45.9), "0:45");
  assert.equal(capture.formatTime(723), "12:03");
  assert.equal(capture.formatTime(3723), "1:02:03");
});
