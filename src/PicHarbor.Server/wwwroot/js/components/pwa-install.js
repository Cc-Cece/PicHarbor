import { onLocaleChange, t } from "../i18n.js";

const DISMISS_KEY = "picharbor.pwa.dismissed";

// Module-level install state so the Settings entry can trigger the same
// install flow after the banner was dismissed. The beforeinstallprompt
// listener is always registered; the dismiss flag only gates the banner.
let deferredPrompt = null;
let pwaEnv = null;

export function isAppWindowClient() {
  return /PicHarborApp\//i.test(navigator.userAgent || "");
}

function detectPwaEnv() {
  if (pwaEnv) return pwaEnv;
  const ua = navigator.userAgent || "";
  const isLocalhost = ["localhost", "127.0.0.1", "::1"].includes(location.hostname);
  pwaEnv = {
    isAppWindow: /PicHarborApp\//i.test(ua),
    isStandalone: window.matchMedia?.("(display-mode: standalone)")?.matches || window.navigator.standalone === true,
    isFirefox: /Firefox\//i.test(ua),
    isHttpRemote: location.protocol === "http:" && !isLocalhost,
    isSafari: /Safari/i.test(ua) && !/Chrome|CriOS|Edg|OPR/i.test(ua),
  };
  return pwaEnv;
}

export function getPwaInstallState() {
  const env = detectPwaEnv();
  if (env.isAppWindow) return "app-window";
  if (env.isStandalone) return "standalone";
  if (env.isHttpRemote) return "https-required";
  if (env.isSafari) return "safari";
  if (deferredPrompt) return "prompt-ready";
  return "unavailable";
}

// Returns "accepted" | "dismissed" after showing the native prompt, or a
// hint i18n key ("PwaHttpsRequiredHint" | "PwaSafariInstallHint" |
// "PwaMenuInstallHint" | "PwaStatusInstalled") when no prompt is available.
export async function promptPwaInstall() {
  const state = getPwaInstallState();
  if (state === "standalone") return "PwaStatusInstalled";
  if (state === "https-required") return "PwaHttpsRequiredHint";
  if (state === "safari") return "PwaSafariInstallHint";
  if (!deferredPrompt) return "PwaMenuInstallHint";
  const promptEvent = deferredPrompt;
  deferredPrompt = null;
  promptEvent.prompt();
  try {
    const choice = await promptEvent.userChoice;
    return choice?.outcome === "accepted" ? "accepted" : "dismissed";
  } catch (_) {
    return "dismissed";
  }
}

export function initPwaInstallGuide() {
  if ("serviceWorker" in navigator) {
    navigator.serviceWorker.register("/sw.js").catch(() => {});
  }

  window.addEventListener("beforeinstallprompt", (e) => {
    e.preventDefault();
    deferredPrompt = e;
    maybeRenderInstallBanner();
  });

  const env = detectPwaEnv();
  if (env.isAppWindow || env.isStandalone || env.isFirefox) {
    document.getElementById("pwaInstallBanner")?.classList.add("hidden");
    return;
  }

  let bannerDismissed = false;
  try {
    bannerDismissed = localStorage.getItem(DISMISS_KEY) === "1";
  } catch (_) {}
  // The banner lives outside the view system, so locale switches do not
  // re-render it; keep the message key and element refs to refresh texts.
  let bannerMessageKey = null;
  let bannerRefs = null;

  function refreshBannerTexts() {
    if (!bannerRefs || !bannerMessageKey) return;
    bannerRefs.msg.textContent = t(bannerMessageKey);
    if (bannerRefs.installBtn) bannerRefs.installBtn.textContent = t("PwaBtnInstall");
    bannerRefs.closeBtn.textContent = t("BtnDismiss");
  }

  onLocaleChange(refreshBannerTexts);

  function renderBanner(messageKey, showInstallBtn) {
    if (document.getElementById("pwaInstallBanner")) return;
    bannerMessageKey = messageKey;
    const bar = document.createElement("div");
    bar.id = "pwaInstallBanner";
    bar.className = "pwa-banner";

    const msg = document.createElement("span");
    msg.className = "pwa-banner-text";
    msg.textContent = t(messageKey);

    const actions = document.createElement("div");
    actions.className = "action-row";

    let installBtn = null;
    if (showInstallBtn) {
      installBtn = document.createElement("button");
      installBtn.type = "button";
      installBtn.className = "tool-btn primary";
      installBtn.textContent = t("PwaBtnInstall");
      installBtn.addEventListener("click", async () => {
        await promptPwaInstall();
        bar.remove();
      });
      actions.appendChild(installBtn);
    }

    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "tool-btn";
    closeBtn.textContent = t("BtnDismiss");
    closeBtn.addEventListener("click", () => {
      try {
        localStorage.setItem(DISMISS_KEY, "1");
      } catch (_) {}
      bar.remove();
    });
    actions.appendChild(closeBtn);

    bannerRefs = { msg, installBtn, closeBtn };
    bar.append(msg, actions);
    document.body.appendChild(bar);
  }

  function maybeRenderInstallBanner() {
    if (bannerDismissed) return;
    renderBanner("PwaInstallBannerText", true);
  }

  if (!bannerDismissed) {
    if (env.isHttpRemote) {
      renderBanner("PwaHttpsRequiredHint", false);
    } else if (env.isSafari) {
      renderBanner("PwaSafariInstallHint", false);
    }
  }
}
