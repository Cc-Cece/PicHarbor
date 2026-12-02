import { t } from "../i18n.js";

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

  function renderBanner(message, showInstallBtn) {
    if (document.getElementById("pwaInstallBanner")) return;
    const bar = document.createElement("div");
    bar.id = "pwaInstallBanner";
    bar.className = "pwa-banner";

    const msg = document.createElement("span");
    msg.className = "pwa-banner-text";
    msg.textContent = message;

    const actions = document.createElement("div");
    actions.className = "action-row";

    if (showInstallBtn) {
      const installBtn = document.createElement("button");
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

    bar.append(msg, actions);
    document.body.appendChild(bar);
  }

  if (isHttpRemote) {
    renderBanner(t("PwaHttpsRequiredHint"), false);
    return;
  }

  if (isSafari) {
    renderBanner(t("PwaSafariInstallHint"), false);
    return;
  }

  window.addEventListener("beforeinstallprompt", (e) => {
    e.preventDefault();
    deferredPrompt = e;
    renderBanner(t("PwaInstallBannerText"), true);
  });
}
