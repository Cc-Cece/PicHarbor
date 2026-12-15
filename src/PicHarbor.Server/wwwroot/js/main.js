import { authApi, remoteApi, runCommand, serverApi, setUnauthorizedHandler } from "./api.js";
import { detectDefaultLocale, getLocale, loadLocale, onLocaleChange, t, tError } from "./i18n.js";
import { store } from "./shell-store.js";
import { taskRegistry } from "./task-registry.js";
import { pushModal, showToast } from "./components/modal-stack.js";
import { initTaskDock } from "./components/task-dock.js";
import { createLoadingOverlay } from "./components/loading-indicator.js";
import { clearAllGalleryCache } from "./components/gallery-cache.js";
import { initPwaInstallGuide, isAppWindowClient } from "./components/pwa-install.js";
import { showRemoteDialog } from "./components/remote-more.js";
import { openSetupWizard } from "./components/setup-wizard.js";
import { hideVaultUnlockOverlay, initVaultController, refreshVaultStatus } from "./components/vault-overlay.js";
import { initBackupView } from "./views/backup-view.js";
import { initGalleryView } from "./views/gallery-view.js";
import { initSyncView } from "./views/sync-view.js";
import { initSettingsView } from "./views/settings-view.js";
import { initMobileShell } from "./mobile-shell.js";

function renderShellNav() {
  const { tab, deviceMode, syncSubTab, showTaskBall } = store.navState();

  document.querySelectorAll(".nav-tab[data-tab]").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.tab === tab);
  });

  document.querySelectorAll(".screen[data-screen]").forEach((sec) => {
    sec.classList.toggle("hidden", sec.dataset.screen !== tab);
  });

  // Backup Hero device switcher (mounted in Round 1 shell skeleton)
  document.querySelectorAll("[data-device-mode]").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.deviceMode === deviceMode);
  });

  // Sync sub-nav (mounted in Round 1 shell skeleton)
  document.querySelectorAll("[data-sync-sub]").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.syncSub === syncSubTab);
  });

  const taskDock = document.getElementById("taskDock");
  if (taskDock) {
    taskDock.classList.toggle("hidden", !showTaskBall);
  }

  document.body.classList.remove("sidebar-open");
}

const LOCALE_CYCLE = ["zh-CN", "en-US", "zh-HK"];
const LOCALE_LABELS = {
  "zh-CN": "简体中文",
  "en-US": "English",
  "zh-HK": "繁體中文（香港）"
};

function renderLanguageButton() {
  const btn = document.getElementById("langToggleBtn");
  if (!btn) return;
  const cur = getLocale();
  const label = LOCALE_LABELS[cur] || cur;
  btn.title = `${t("LanguageToggle")}: ${label}`;
}

function renderThemeButton() {
  const btn = document.getElementById("themeToggleBtn");
  if (!btn) return;
  const labelKey =
    store.theme === "dark" ? "ThemeDark" : store.theme === "light" ? "ThemeLight" : "ThemeSystem";
  const iconId =
    store.theme === "dark"
      ? "pcl-tb-theme-dark"
      : store.theme === "light"
        ? "pcl-tb-theme-light"
        : "pcl-tb-theme-system";
  btn.title = `${t("ThemeToggle")}: ${t(labelKey)}`;
  btn.innerHTML = `<svg class="pcl-icon sm" aria-hidden="true"><use href="/icons/pcl-icons.svg#${iconId}"></use></svg>`;
}

function renderAuthOverlay() {
  const overlay = document.getElementById("loginOverlay");
  const loginForm = document.getElementById("loginForm");
  const setupForm = document.getElementById("setupForm");

  if (store.authenticated) {
    overlay.classList.add("hidden");
    return;
  }

  overlay.classList.remove("hidden");
  loginForm.classList.toggle("hidden", store.setupRequired);
  setupForm.classList.toggle("hidden", !store.setupRequired);
}

async function checkPendingRemoteStartupUi() {
  try {
    const res = await remoteApi.startupUi();
    if (res?.ui) {
      await showRemoteDialog(res.ui);
      await remoteApi.ackStartupUi().catch(() => {});
    }
  } catch {
    // Remote startup dialog is best-effort.
  }
}

async function checkOneTimeLaunchHint() {
  try {
    const s = await serverApi.getSettings();
    const inAppWindow = isAppWindowClient();
    if (inAppWindow && !s?.appWindowHintShown) {
      await serverApi.ackLaunchHint("app").catch(() => {});
      showLaunchHintModal(
        t("AppWindowFirstHintTitle"),
        t("AppWindowFirstHintBody")
      );
    } else if (!inAppWindow && s?.fellBackToBrowser && !s?.appWindowFallbackHintShown) {
      await serverApi.ackLaunchHint("fallback").catch(() => {});
      showLaunchHintModal(
        t("AppWindowFallbackHintTitle"),
        t("AppWindowFallbackHintBody")
      );
    }
  } catch {
    // Launch hint is best-effort.
  }
}

function showLaunchHintModal(title, message) {
  const body = document.createElement("div");
  body.className = "stack";
  const p = document.createElement("div");
  p.textContent = message;
  body.appendChild(p);

  const settingsBtn = document.createElement("button");
  settingsBtn.type = "button";
  settingsBtn.className = "tool-btn";
  settingsBtn.textContent = t("AppWindowHintGoSettings");

  const okBtn = document.createElement("button");
  okBtn.type = "button";
  okBtn.className = "tool-btn primary";
  okBtn.textContent = t("BtnOk") || "OK";

  const modal = pushModal({
    id: "server-launch-mode-hint",
    title,
    body,
    footer: [settingsBtn, okBtn]
  });

  settingsBtn.addEventListener("click", () => {
    modal.close();
    store.navigate("settings", "server");
  });
  okBtn.addEventListener("click", () => modal.close());
}

async function bootstrapAuthenticatedData() {
  const shellMain = document.querySelector("main.shell-main");
  const bootLoader = createLoadingOverlay(shellMain, { defaultTextKey: "Loading" });
  bootLoader.show(t("Loading"));
  try {
    taskRegistry.connect();
    await Promise.all([store.loadSettings(), store.loadPreferences()]);
    await store.loadPending().catch(() => {});
    await refreshVaultStatus({ promptIfLocked: true });
  } finally {
    bootLoader.hide();
  }
  checkPendingRemoteStartupUi();
  checkOneTimeLaunchHint();
}

const EYE_OPEN_SVG = `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M1 12s4-7 11-7 11 7 11 7-4 7-11 7S1 12 1 12z"/><circle cx="12" cy="12" r="3"/></svg>`;
const EYE_OFF_SVG = `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M17.94 17.94A10.94 10.94 0 0 1 12 19c-7 0-11-7-11-7a21.77 21.77 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 7 11 7a21.8 21.8 0 0 1-3.16 4.19M1 1l22 22"/></svg>`;

function updatePasswordToggleButton(btn, input) {
  const shown = input.type === "text";
  btn.innerHTML = shown ? EYE_OFF_SVG : EYE_OPEN_SVG;
  const label = shown ? t("HidePassword") : t("ShowPassword");
  btn.title = label;
  btn.setAttribute("aria-label", label);
}

function initPasswordToggles() {
  document.querySelectorAll(".pwd-toggle[data-pwd-target]").forEach((btn) => {
    const input = document.getElementById(btn.dataset.pwdTarget);
    if (!input) return;
    updatePasswordToggleButton(btn, input);
    btn.addEventListener("click", () => {
      input.type = input.type === "password" ? "text" : "password";
      updatePasswordToggleButton(btn, input);
      input.focus();
    });
  });
}

function refreshPasswordToggleLabels() {
  document.querySelectorAll(".pwd-toggle[data-pwd-target]").forEach((btn) => {
    const input = document.getElementById(btn.dataset.pwdTarget);
    if (input) updatePasswordToggleButton(btn, input);
  });
}

function renderLoginLangButtons() {
  const cur = getLocale();
  document.querySelectorAll("[data-login-lang]").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.loginLang === cur);
  });
}

function initAuthOverlay() {
  const loginForm = document.getElementById("loginForm");
  const loginPassword = document.getElementById("loginPassword");
  const loginError = document.getElementById("loginError");
  const loginSubmit = loginForm.querySelector('button[type="submit"]');

  const setupForm = document.getElementById("setupForm");
  const setupPassword = document.getElementById("setupPassword");
  const setupConfirm = document.getElementById("setupPasswordConfirm");
  const setupError = document.getElementById("setupError");
  const setupSubmit = setupForm.querySelector('button[type="submit"]');

  document.querySelectorAll("[data-login-lang]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      await loadLocale(btn.dataset.loginLang);
      renderLoginLangButtons();
    });
  });
  renderLoginLangButtons();

  loginForm.addEventListener("submit", (e) => {
    e.preventDefault();
    loginError.textContent = "";
    delete loginError.dataset.errCode;
    runCommand(
      loginSubmit,
      async () => {
        await authApi.login(loginPassword.value);
        loginPassword.value = "";
        store.setAuthState({ authenticated: true, setupRequired: false });
        await bootstrapAuthenticatedData();
      },
      (err) => {
        loginError.dataset.errCode = err.code || "UNKNOWN";
        loginError.textContent = tError(err.code);
      }
    );
  });

  setupForm.addEventListener("submit", (e) => {
    e.preventDefault();
    setupError.textContent = "";
    delete setupError.dataset.errCode;
    const pwd = setupPassword.value;
    if (pwd.length < 8) {
      setupError.dataset.errCode = "PASSWORD_TOO_SHORT";
      setupError.textContent = tError("PASSWORD_TOO_SHORT");
      return;
    }
    if (pwd !== setupConfirm.value) {
      setupError.dataset.errCode = "PASSWORD_MISMATCH";
      setupError.textContent = tError("PASSWORD_MISMATCH");
      return;
    }

    runCommand(
      setupSubmit,
      async () => {
        await authApi.setup(pwd);
        setupPassword.value = "";
        setupConfirm.value = "";
        store.setAuthState({ authenticated: true, setupRequired: false });
        await bootstrapAuthenticatedData();
      },
      (err) => {
        setupError.dataset.errCode = err.code || "UNKNOWN";
        setupError.textContent = tError(err.code);
      }
    );
  });
}

function showServerStoppedOverlay(restarting = false) {
  taskRegistry.disconnect();
  hideVaultUnlockOverlay();
  document.getElementById("loginOverlay")?.classList.add("hidden");
  const titleEl = document.getElementById("serverStoppedTitle");
  const bodyEl = document.getElementById("serverStoppedBody");
  const reloadBtn = document.getElementById("serverStoppedReloadBtn");
  if (titleEl) titleEl.textContent = t(restarting ? "ServerRestartingTitle" : "ServerStoppedTitle");
  if (bodyEl) bodyEl.textContent = t(restarting ? "ServerRestartingBody" : "ServerStoppedBody");
  if (reloadBtn) reloadBtn.textContent = t("ServerStoppedReload");
  document.getElementById("serverStoppedOverlay")?.classList.remove("hidden");
}

function pollServerReconnect() {
  let attempts = 0;
  const maxAttempts = 60;
  const tick = async () => {
    attempts += 1;
    try {
      const resp = await fetch("/api/auth/status", { credentials: "same-origin", cache: "no-store" });
      if (resp.ok) {
        location.reload();
        return;
      }
    } catch {
      // Server still restarting
    }
    if (attempts < maxAttempts) {
      setTimeout(tick, 1200);
    }
  };
  setTimeout(tick, 1200);
}

function openRestartServerConfirmModal() {
  const body = document.createElement("div");
  body.className = "stack";
  const msg = document.createElement("div");
  msg.textContent = t("ServerRestartConfirmBody");
  body.appendChild(msg);

  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.className = "tool-btn";
  cancelBtn.textContent = t("BtnCancel");

  const confirmBtn = document.createElement("button");
  confirmBtn.type = "button";
  confirmBtn.className = "tool-btn primary";
  confirmBtn.textContent = t("ServerRestartConfirmAction");

  const modal = pushModal({
    id: "server-restart-confirm",
    title: t("ServerRestartConfirmTitle"),
    body,
    footer: [cancelBtn, confirmBtn]
  });

  cancelBtn.addEventListener("click", () => modal.close());
  confirmBtn.addEventListener("click", () => {
    runCommand(
      confirmBtn,
      async () => {
        const res = await serverApi.restartServer();
        modal.close();
        showServerStoppedOverlay(true);
        if (res?.restarting !== false) {
          pollServerReconnect();
        }
      },
      (err) => {
        showToast(err.message || tError(err.code), "err");
      }
    );
  });
}

function openStopServerConfirmModal() {
  const body = document.createElement("div");
  body.className = "stack";
  const msg = document.createElement("div");
  msg.textContent = t("ServerStopConfirmBody");
  body.appendChild(msg);

  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.className = "tool-btn";
  cancelBtn.textContent = t("BtnCancel");

  const confirmBtn = document.createElement("button");
  confirmBtn.type = "button";
  confirmBtn.className = "tool-btn danger";
  confirmBtn.textContent = t("ServerStopConfirmAction");

  const modal = pushModal({
    id: "server-stop-confirm",
    title: t("ServerStopConfirmTitle"),
    body,
    footer: [cancelBtn, confirmBtn]
  });

  cancelBtn.addEventListener("click", () => modal.close());
  confirmBtn.addEventListener("click", () => {
    runCommand(
      confirmBtn,
      async () => {
        await serverApi.stopServer();
        modal.close();
        showServerStoppedOverlay();
      },
      (err) => {
        showToast(err.message || tError(err.code), "err");
      }
    );
  });
}

function initTopBar() {
  document.querySelectorAll(".nav-tab[data-tab]").forEach((btn) => {
    btn.addEventListener("click", () => store.navigate(btn.dataset.tab));
  });

  document.querySelectorAll("[data-device-mode]").forEach((btn) => {
    btn.addEventListener("click", () => store.setDeviceMode(btn.dataset.deviceMode));
  });

  document.querySelectorAll("[data-sync-sub]").forEach((btn) => {
    btn.addEventListener("click", () => store.navigate("sync", btn.dataset.syncSub));
  });

  document.getElementById("langToggleBtn")?.addEventListener("click", async () => {
    const cur = getLocale();
    const idx = LOCALE_CYCLE.indexOf(cur);
    const next = LOCALE_CYCLE[(idx + 1) % LOCALE_CYCLE.length];
    await loadLocale(next);
  });

  document.getElementById("themeToggleBtn").addEventListener("click", () => store.cycleTheme());

  const restartServerBtn = document.getElementById("restartServerBtn");
  restartServerBtn?.addEventListener("click", () => openRestartServerConfirmModal());
  const stopServerBtn = document.getElementById("stopServerBtn");
  stopServerBtn?.addEventListener("click", () => openStopServerConfirmModal());
  document.getElementById("serverStoppedReloadBtn")?.addEventListener("click", () => location.reload());

  const logoutBtn = document.getElementById("logoutBtn");
  logoutBtn.addEventListener("click", () => {
    runCommand(logoutBtn, async () => {
      await authApi.logout();
      taskRegistry.disconnect();
      hideVaultUnlockOverlay();
      clearAllGalleryCache();
      store.setAuthState({ authenticated: false, setupRequired: false });
    });
  });
}

async function boot() {
  store.applyInitialTheme();
  await loadLocale(detectDefaultLocale());

  initTopBar();
  initPasswordToggles();
  initAuthOverlay();
  initBackupView();
  initGalleryView();
  initSyncView();
  initSettingsView();
  initTaskDock();
  initVaultController();
  initPwaInstallGuide();
  initMobileNavDrawer();
  initMobileShell({
    onRestartServer: () => openRestartServerConfirmModal(),
    onStopServer: () => openStopServerConfirmModal()
  });

  store.on("nav", renderShellNav);
  store.on("theme", renderThemeButton);
  store.on("auth", () => {
    if (!store.authenticated) taskRegistry.disconnect();
    renderAuthOverlay();
  });
  store.on("root", () => {
    if (store.authenticated) store.loadPending().catch(() => {});
  });
  onLocaleChange((lang) => {
    renderLanguageButton();
    renderThemeButton();
    renderLoginLangButtons();
    refreshPasswordToggleLabels();
    const loginErr = document.getElementById("loginError");
    if (loginErr?.dataset.errCode) loginErr.textContent = tError(loginErr.dataset.errCode);
    const setupErr = document.getElementById("setupError");
    if (setupErr?.dataset.errCode) setupErr.textContent = tError(setupErr.dataset.errCode);
    store.emit("lang", lang);
  });

  setUnauthorizedHandler(() => {
    taskRegistry.disconnect();
    clearAllGalleryCache();
    store.setAuthState({ authenticated: false, setupRequired: false });
  });

  renderShellNav();
  renderLanguageButton();
  renderThemeButton();

  const status = await authApi.status();
  if (status.initialized === false) {
    document.getElementById("loginOverlay")?.classList.add("hidden");
    await openSetupWizard({
      mode: "first-run",
      onComplete: async () => {
        store.setAuthState({ authenticated: true, setupRequired: false });
        await bootstrapAuthenticatedData();
      }
    });
    return;
  }

  store.setAuthState(status);
  if (status.authenticated) {
    await bootstrapAuthenticatedData();
  }
}

function initMobileNavDrawer() {
  const toggleBtn = document.getElementById("sidebarToggleBtn");
  const drawer = document.getElementById("mobileNavDrawer");
  const backdrop = document.getElementById("mobileDrawerBackdrop");
  if (!toggleBtn || !drawer || !backdrop) return;

  const closeDrawer = () => {
    drawer.classList.add("hidden");
    backdrop.classList.add("hidden");
  };

  const renderDrawer = () => {
    const { tab, deviceMode, galleryCategory, syncSubTab, settingsSubTab } = store.navState();
    drawer.innerHTML = "";

    const primaryTabs = [
      { id: "backup", label: t("TabBackup"), subs: [
        { id: "iphone", active: deviceMode === "iphone", label: t("DeviceIPhone"), onClick: () => { store.navigate("backup"); store.setDeviceMode("iphone"); } },
        { id: "android", active: deviceMode === "android", label: t("BackupFtp"), onClick: () => { store.navigate("backup"); store.setDeviceMode("android"); } },
        { id: "pairing", active: deviceMode === "pairing", label: t("PairingTab"), onClick: () => { store.navigate("backup"); store.setDeviceMode("pairing"); } }
      ]},
      { id: "gallery", label: t("TabGallery"), subs: [
        { id: "all", active: galleryCategory === "all", label: t("CatAll"), onClick: () => { store.navigate("gallery"); store.setGalleryCategory("all"); } },
        { id: "photo", active: galleryCategory === "photo", label: t("CatPhotos"), onClick: () => { store.navigate("gallery"); store.setGalleryCategory("photo"); } },
        { id: "video", active: galleryCategory === "video", label: t("CatVideos"), onClick: () => { store.navigate("gallery"); store.setGalleryCategory("video"); } },
        { id: "live", active: galleryCategory === "live", label: t("CatLivePhotos"), onClick: () => { store.navigate("gallery"); store.setGalleryCategory("live"); } },
        { id: "screenshot", active: galleryCategory === "screenshot", label: t("CatScreenshots"), onClick: () => { store.navigate("gallery"); store.setGalleryCategory("screenshot"); } },
        { id: "inbox", active: galleryCategory === "inbox", label: t("CatWatchFolder"), onClick: () => { store.navigate("gallery"); store.setGalleryCategory("inbox"); } },
        { id: "pending", active: galleryCategory === "pending", label: t("PendingList"), onClick: () => { store.navigate("gallery"); store.setGalleryCategory("pending"); } }
      ]},
      { id: "sync", label: t("TabSync"), subs: [
        { id: "google", active: syncSubTab === "google", label: t("NavGooglePhotosPill"), onClick: () => store.navigate("sync", "google") },
        { id: "iphone", active: syncSubTab === "iphone", label: t("NavIPhoneSyncPill"), onClick: () => store.navigate("sync", "iphone") },
        { id: "android", active: syncSubTab === "android", label: t("NavAndroidSyncPill"), onClick: () => store.navigate("sync", "android") }
      ]},
      { id: "settings", label: t("TabSettings"), subs: [
        { id: "backup", active: settingsSubTab === "backup", label: t("TabBackup"), onClick: () => store.navigate("settings", "backup") },
        { id: "gallery", active: settingsSubTab === "gallery", label: t("SettingsNavGallery"), onClick: () => store.navigate("settings", "gallery") },
        { id: "sync", active: settingsSubTab === "sync", label: t("TabSync"), onClick: () => store.navigate("settings", "sync") },
        { id: "tools", active: settingsSubTab === "tools", label: t("SettingsNavTools"), onClick: () => store.navigate("settings", "tools") },
        { id: "security", active: settingsSubTab === "security", label: t("SettingsNavSecurity"), onClick: () => store.navigate("settings", "security") },
        { id: "server", active: settingsSubTab === "server", label: t("SettingsNavServer"), onClick: () => store.navigate("settings", "server") },
        { id: "other", active: settingsSubTab === "other", label: t("SettingsNavOther"), onClick: () => store.navigate("settings", "other") },
        { id: "more", active: settingsSubTab === "more", label: t("SettingsNavMore"), onClick: () => store.navigate("settings", "more") }
      ]}
    ];

    for (const pt of primaryTabs) {
      const grp = document.createElement("div");
      grp.className = "mobile-drawer-group";
      const mainBtn = document.createElement("button");
      mainBtn.type = "button";
      mainBtn.className = `side-item${tab === pt.id ? " active" : ""}`;
      mainBtn.dataset.drawerTab = pt.id;
      mainBtn.textContent = pt.label;
      mainBtn.addEventListener("click", () => {
        store.navigate(pt.id);
        renderDrawer();
      });
      grp.appendChild(mainBtn);

      if (tab === pt.id) {
        const subBox = document.createElement("div");
        subBox.className = "mobile-drawer-sub";
        for (const s of pt.subs) {
          const sb = document.createElement("button");
          sb.type = "button";
          sb.className = `side-item${s.active ? " active" : ""}`;
          sb.dataset.drawerSub = `${pt.id}:${s.id}`;
          sb.textContent = s.label;
          sb.addEventListener("click", () => {
            s.onClick();
            closeDrawer();
          });
          subBox.appendChild(sb);
        }
        grp.appendChild(subBox);
      }
      drawer.appendChild(grp);
    }

    const foot = document.createElement("div");
    foot.className = "stack";
    foot.style.marginTop = "auto";
    foot.style.paddingTop = "10px";
    foot.style.borderTop = "1px solid var(--border-soft)";

    const themeBtn = document.createElement("button");
    themeBtn.type = "button";
    themeBtn.className = "tool-btn full-width";
    themeBtn.textContent = t("ThemeToggle");
    themeBtn.addEventListener("click", () => {
      document.getElementById("themeToggleBtn")?.click();
      closeDrawer();
    });

    const restartBtn = document.createElement("button");
    restartBtn.type = "button";
    restartBtn.className = "tool-btn full-width";
    restartBtn.textContent = t("ServerBtnRestart");
    restartBtn.addEventListener("click", () => {
      closeDrawer();
      openRestartServerConfirmModal();
    });

    const stopBtn = document.createElement("button");
    stopBtn.type = "button";
    stopBtn.className = "tool-btn danger full-width";
    stopBtn.textContent = t("ServerBtnStop");
    stopBtn.addEventListener("click", () => {
      closeDrawer();
      openStopServerConfirmModal();
    });

    const outBtn = document.createElement("button");
    outBtn.type = "button";
    outBtn.className = "tool-btn danger full-width";
    outBtn.textContent = t("SignOut");
    outBtn.addEventListener("click", () => {
      closeDrawer();
      document.getElementById("logoutBtn")?.click();
    });

    foot.append(themeBtn, restartBtn, stopBtn, outBtn);
    drawer.appendChild(foot);
  };

  toggleBtn.addEventListener("click", () => {
    if (window.innerWidth > 768) return;
    const isHidden = drawer.classList.contains("hidden");
    if (isHidden) {
      renderDrawer();
      drawer.classList.remove("hidden");
      backdrop.classList.remove("hidden");
    } else {
      closeDrawer();
    }
  });
  backdrop.addEventListener("click", closeDrawer);
}

boot();
