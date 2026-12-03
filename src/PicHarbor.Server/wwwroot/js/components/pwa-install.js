import { onLocaleChange, t } from "../i18n.js";

const DISMISS_KEY = "picharbor.pwa.dismissed";

export function initPwaInstallGuide() {
  if ("serviceWorker" in navigator) {
    navigator.serviceWorker.register("/sw.js").catch(() => {});
  }

  try {
    if (localStorage.getItem(DISMISS_KEY) === "1") {
      return;
    }
  } catch (_) {}

  const isStandalone = window.matchMedia?.("(display-mode: standalone)")?.matches || window.navigator.standalone === true;
  if (isStandalone) {
    return;
  }

  const ua = navigator.userAgent || "";
  const isFirefox = /Firefox\//i.test(ua);
  if (isFirefox) {
    return;
  }

  const isLocalhost = ["localhost", "127.0.0.1", "::1"].includes(location.hostname);
  const isHttpRemote = location.protocol === "http:" && !isLocalhost;
  const isSafari = /Safari/i.test(ua) && !/Chrome|CriOS|Edg|OPR/i.test(ua);

  let deferredPrompt = null;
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
        if (!deferredPrompt) return;
        deferredPrompt.prompt();
        try {
          await deferredPrompt.userChoice;
        } catch (_) {}
        deferredPrompt = null;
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

  if (isHttpRemote) {
    renderBanner("PwaHttpsRequiredHint", false);
    return;
  }

  if (isSafari) {
    renderBanner("PwaSafariInstallHint", false);
    return;
  }

  window.addEventListener("beforeinstallprompt", (e) => {
    e.preventDefault();
    deferredPrompt = e;
    renderBanner("PwaInstallBannerText", true);
  });
}
