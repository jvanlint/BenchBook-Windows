// Right-click menus, the notice in the page, and messages from the toolbar
// panel and the notice's Change… panel.
"use strict";

const browserAPI = globalThis.browser || globalThis.chrome;
const { text, videoAddress, momentURL, formatTime } = BenchBookCapture;
const capture = BenchBookCapture.create((message) =>
  browserAPI.runtime.sendNativeMessage("com.jasonvanlint.benchbook", message)
);

// Pages Save Moment is offered on. Other YouTube and Vimeo pages, such as a
// channel, say to open a video first.
const VIDEO_PAGES = ["*://*.youtube.com/*", "*://youtube.com/*", "*://vimeo.com/*", "*://*.vimeo.com/*"];

const MENUS = [
  { id: "benchbook-save-page", title: text("menuSavePage"), contexts: ["page"] },
  { id: "benchbook-save-moment", title: text("menuSaveMoment"), contexts: ["page", "video"], documentUrlPatterns: VIDEO_PAGES },
  { id: "benchbook-save-image", title: text("menuSaveImage"), contexts: ["image"] },
  { id: "benchbook-save-selection", title: text("menuSaveSelection"), contexts: ["selection"] },
];

async function createMenus() {
  await browserAPI.contextMenus.removeAll();
  for (const menu of MENUS) browserAPI.contextMenus.create(menu);
}
browserAPI.runtime.onInstalled.addListener(createMenus);
browserAPI.runtime.onStartup.addListener(createMenus);

browserAPI.contextMenus.onClicked.addListener(async (info, tab) => {
  if (!tab || tab.id === undefined) return;
  let item;
  switch (info.menuItemId) {
    case "benchbook-save-image":
      item = { kind: "image", url: info.srcUrl, pageURL: info.pageUrl || tab.url };
      break;
    case "benchbook-save-selection":
      item = { kind: "text", text: (await selectedText(tab.id)) || info.selectionText, pageURL: info.pageUrl || tab.url, title: tab.title };
      break;
    case "benchbook-save-page":
      item = { kind: "page", url: info.pageUrl || tab.url, title: tab.title };
      break;
    case "benchbook-save-moment": {
      const moment = await momentItem(tab.id, info.pageUrl || tab.url, tab.title);
      if (moment.error) {
        await showNotice(tab.id, { status: "failed", message: moment.error, item: { kind: "page", url: tab.url, title: tab.title } });
        return;
      }
      item = moment.item;
      break;
    }
    default:
      return;
  }
  await saveAndShow(tab.id, item, {});
});

// The video at `address` as a link to where it's playing, which BenchBook
// saves as a moment on the video: { item, seconds, time } or { error }.
async function momentItem(tabId, address, title) {
  if (!videoAddress(address)) return { error: text("openAVideo") };
  const position = await playbackPosition(tabId);
  if (!position) return { error: text("noVideoPosition") };
  if (position.ad) return { error: text("waitForTheAd") };
  const seconds = Math.floor(position.seconds);
  if (seconds < 1) return { error: text("playToTheMoment") };
  return { item: { kind: "page", url: momentURL(address, seconds), title }, seconds, time: formatTime(seconds) };
}

// Where the page's video is: the one playing, else the largest, in the page
// or a frame in it (Vimeo's player can be one). Null when there's none.
async function playbackPosition(tabId) {
  let results;
  try {
    results = await browserAPI.scripting.executeScript({
      target: { tabId, allFrames: true },
      func: () => {
        // YouTube plays its adverts in the same player.
        if (document.querySelector(".html5-video-player.ad-showing")) return [{ ad: true, playing: true, area: Infinity }];
        return [...document.querySelectorAll("video")]
          .filter((video) => video.readyState > 0 && Number.isFinite(video.currentTime))
          .map((video) => {
            const box = video.getBoundingClientRect();
            return { seconds: video.currentTime, playing: !video.paused, area: box.width * box.height };
          });
      },
    });
  } catch {
    return null;
  }
  const videos = results.flatMap((frame) => (Array.isArray(frame && frame.result) ? frame.result : []));
  videos.sort((a, b) => Number(b.playing) - Number(a.playing) || b.area - a.area);
  return videos[0] || null;
}

// The selection with its line breaks; the menu's own copy loses them.
async function selectedText(tabId) {
  try {
    const [result] = await browserAPI.scripting.executeScript({
      target: { tabId },
      func: () => String(getSelection() || ""),
    });
    return result && typeof result.result === "string" && result.result.trim() ? result.result : null;
  } catch {
    return null;
  }
}

async function saveAndShow(tabId, item, options) {
  await showNotice(tabId, { status: "saving", item });
  const result = await capture.save(item, options);
  await showNotice(tabId, { ...result, item });
  return result;
}

// Shows the notice in the page. Where the browser doesn't allow that (its own
// pages, PDFs, or websites BenchBook isn't allowed on), the toolbar button's
// badge shows the outcome instead.
async function showNotice(tabId, notice) {
  try {
    await browserAPI.scripting.executeScript({ target: { tabId }, files: ["form.js", "notice.js"] });
    await browserAPI.tabs.sendMessage(tabId, { type: "benchbook-notice", notice });
  } catch {
    showBadge(tabId, notice);
  }
}

const BADGES = { saving: "…", saved: "✓", sent: "✓", duplicate: "=", failed: "!" };
const BADGE_TITLES = {
  saving: text("savingToBenchBook"),
  saved: text("savedToBenchBook"),
  sent: text("sentToBenchBook"),
  duplicate: text("alreadyInThisProject"),
  failed: text("couldNotSaveToBenchBook"),
};
let badgeTimer;

function showBadge(tabId, notice) {
  const title = notice.status === "failed" && notice.message ? text("couldNotSaveBecause", notice.message) : BADGE_TITLES[notice.status];
  browserAPI.action.setBadgeText({ tabId, text: BADGES[notice.status] || "" }).catch(() => {});
  browserAPI.action.setTitle({ tabId, title: title || text("saveToBenchBook") }).catch(() => {});
  clearTimeout(badgeTimer);
  if (notice.status !== "saving") {
    badgeTimer = setTimeout(() => {
      browserAPI.action.setBadgeText({ tabId, text: "" }).catch(() => {});
      browserAPI.action.setTitle({ tabId, title: text("saveToBenchBook") }).catch(() => {});
    }, notice.status === "failed" ? 15000 : 5000);
  }
}

// Messages from the toolbar panel (popup.js) and the notice (notice.js).
browserAPI.runtime.onMessage.addListener((message, sender, sendResponse) => {
  handle(message, sender).then(sendResponse, (error) => sendResponse({ ok: false, error: error.message }));
  return true;
});

async function handle(message, sender) {
  const tabId = (sender.tab && sender.tab.id) ?? message.tabId;
  switch (message && message.type) {
    case "state":
      return capture.state();
    case "kind":
      return { pdf: await capture.looksLikePDF(message.url) };
    case "moment":
      return momentItem(tabId, message.url, message.title);
    case "save":
      return saveAndShow(tabId, message.item, message.options || {});
    case "amend": {
      await showNotice(tabId, { status: "saving", item: message.item });
      const result = await capture.amend(message.referenceIDs, message.options || {});
      await showNotice(tabId, { ...result, item: message.item });
      return result;
    }
    default:
      return { ok: false, error: text("unknownRequest") };
  }
}
