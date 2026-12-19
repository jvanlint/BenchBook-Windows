// The toolbar button's panel: saves the current page, or the PDF it shows,
// to a chosen project with optional tags and a note. On a YouTube or Vimeo
// video it can save the moment playing instead, as a link BenchBook turns
// into a moment on the video.
"use strict";

const browserAPI = globalThis.browser || globalThis.chrome;
const { el, text } = BenchBookForm;
const app = document.getElementById("app");
document.head.append(el("style", { text: BenchBookForm.css }));
document.documentElement.lang = browserAPI.i18n.getUILanguage();
document.title = text("saveToBenchBook");
app.querySelector(".message").textContent = text("loading");

function show(...children) {
  app.replaceChildren(...children);
}

function message(content) {
  show(el("h1", { text: text("saveToBenchBook") }), el("p", { className: "message", text: content }));
}

function isWebPage(address) {
  try {
    return ["http:", "https:"].includes(new URL(address).protocol);
  } catch {
    return false;
  }
}

async function start() {
  const [tab] = await browserAPI.tabs.query({ active: true, currentWindow: true });
  if (!tab || !isWebPage(tab.url)) {
    message(text("openAWebPage"));
    return;
  }

  // Firefox lets people turn off an extension's access to websites. Without
  // it, downloads and the notice in the page don't work, so ask first.
  const allowed = await browserAPI.permissions.contains({ origins: ["<all_urls>"] }).catch(() => true);
  if (!allowed) {
    const allow = el("button", { className: "bb-button bb-primary", type: "button", text: text("allowOnWebsites") });
    // The request has to come straight from the click.
    allow.addEventListener("click", () => {
      browserAPI.permissions.request({ origins: ["<all_urls>"] }).then((granted) => {
        if (granted) start().catch(() => message(text("closeAndTryAgain")));
      });
    });
    show(el("h1", { text: text("saveToBenchBook") }), el("p", { className: "message", text: text("allowOnWebsitesWhy") }), allow);
    return;
  }

  let state;
  try {
    state = await browserAPI.runtime.sendMessage({ type: "state" });
  } catch {
    state = null;
  }
  if (!state || state.ok !== true) {
    message((state && state.error) || text("couldNotReachBenchBook"));
    return;
  }
  if (!state.projects.length) {
    message(text("noProjects"));
    return;
  }

  const kind = await browserAPI.runtime.sendMessage({ type: "kind", url: tab.url }).catch(() => ({ pdf: false }));
  const host = new URL(tab.url).hostname;
  // Ticked when a video is playing past its start, since that's most likely
  // what's wanted; the note then goes on the moment.
  const moment = await browserAPI.runtime.sendMessage({ type: "moment", tabId: tab.id, url: tab.url, title: tab.title })
    .catch(() => null);
  const atMoment = moment && moment.item
    ? el("input", { type: "checkbox", id: "benchbook-moment", checked: true })
    : null;
  const form = BenchBookForm.build(state);
  const status = el("div", { className: "status", role: "status" });
  const save = el("button", { className: "bb-button bb-primary", type: "submit", text: text("save") });

  const page = el("form", {}, [
    el("div", { className: "preview" }, [
      el("div", { className: "title", text: tab.title || host, title: tab.url }),
      el("div", { className: "where", text: text(kind && kind.pdf ? "pdfFrom" : "webPageFrom", host) }),
    ]),
    atMoment
      ? el("label", { className: "moment", htmlFor: atMoment.id }, [atMoment, el("span", { text: text("saveMomentAt", moment.time) })])
      : null,
    form.element,
    el("div", { className: "footer" }, [status, save]),
  ]);
  page.style.cssText = "display: grid; gap: 12px;";

  page.addEventListener("submit", async (event) => {
    event.preventDefault();
    save.disabled = true;
    status.className = "status";
    status.textContent = text("saving");
    const result = await browserAPI.runtime.sendMessage({
      type: "save",
      tabId: tab.id,
      item: atMoment && atMoment.checked ? moment.item : { kind: "page", url: tab.url, title: tab.title },
      options: form.values(),
    }).catch(() => ({ status: "failed", message: text("somethingWentWrong") }));

    switch (result.status) {
      case "saved":
        status.textContent = result.message || (result.projectName ? text("savedTo", result.projectName) : text("savedToBenchBook"));
        setTimeout(() => window.close(), result.message ? 1800 : 900);
        break;
      case "sent":
        status.textContent = text("sentToBenchBook");
        setTimeout(() => window.close(), 1200);
        break;
      case "duplicate":
        status.textContent = result.message || (result.projectName ? text("alreadyIn", result.projectName) : text("alreadyInThisProject"));
        save.disabled = false;
        break;
      default:
        status.className = "status failed";
        status.textContent = result.message || text("couldNotSaveTryAgain");
        save.disabled = false;
    }
  });
  page.addEventListener("keydown", (event) => {
    if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) page.requestSubmit();
  });

  show(el("h1", { text: text("saveToBenchBook") }), page);
  form.focus();
}

start().catch(() => message(text("closeAndTryAgain")));
