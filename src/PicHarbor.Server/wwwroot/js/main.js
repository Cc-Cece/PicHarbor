import { authApi, runCommand, setUnauthorizedHandler } from "./api.js";
import { detectDefaultLocale, loadLocale, onLocaleChange, t, tError } from "./i18n.js";
import { store } from "./shell-store.js";
import { taskRegistry } from "./task-registry.js";
import { initTaskDock } from "./components/task-dock.js";
import { initBackupView } from "./views/backup-view.js";
import { initGalleryView } from "./views/gallery-view.js";
import { initSyncView } from "./views/sync-view.js";
import { initSettingsView } from "./views/settings-view.js";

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

function renderThemeButton() {
  const btn = document.getElementById("themeToggleBtn");
  if (!btn) return;
  const labelKey =
    store.theme === "dark" ? "ThemeDark" : store.theme === "light" ? "ThemeLight" : "ThemeSystem";
  btn.title = `${t("ThemeToggle")}: ${t(labelKey)}`;
  btn.textContent = store.theme === "dark" ? "☾" : store.theme === "light" ? "☀" : "◐";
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

async function bootstrapAuthenticatedData() {
  taskRegistry.connect();
  await Promise.all([store.loadSettings(), store.loadPreferences()]);
  await store.loadPending().catch(() => {});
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

  loginForm.addEventListener("submit", (e) => {
    e.preventDefault();
    loginError.textContent = "";
    runCommand(
      loginSubmit,
      async () => {
        await authApi.login(loginPassword.value);
        loginPassword.value = "";
        store.setAuthState({ authenticated: true, setupRequired: false });
        await bootstrapAuthenticatedData();
      },
      (err) => {
        loginError.textContent = tError(err.code);
      }
    );
  });

  setupForm.addEventListener("submit", (e) => {
    e.preventDefault();
    setupError.textContent = "";
    const pwd = setupPassword.value;
    if (pwd.length < 8) {
      setupError.textContent = tError("PASSWORD_TOO_SHORT");
      return;
    }
    if (pwd !== setupConfirm.value) {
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
        setupError.textContent = tError(err.code);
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

  document.getElementById("themeToggleBtn").addEventListener("click", () => store.cycleTheme());

  const logoutBtn = document.getElementById("logoutBtn");
  logoutBtn.addEventListener("click", () => {
    runCommand(logoutBtn, async () => {
      await authApi.logout();
      taskRegistry.disconnect();
      store.setAuthState({ authenticated: false, setupRequired: false });
    });
  });

  document.getElementById("sidebarToggleBtn").addEventListener("click", () => {
    document.body.classList.toggle("sidebar-open");
  });
}

async function boot() {
  store.applyInitialTheme();
  await loadLocale(detectDefaultLocale());

  initTopBar();
  initAuthOverlay();
  initBackupView();
  initGalleryView();
  initSyncView();
  initSettingsView();
  initTaskDock();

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
    renderThemeButton();
    store.emit("lang", lang);
  });

  setUnauthorizedHandler(() => {
    taskRegistry.disconnect();
    store.setAuthState({ authenticated: false, setupRequired: false });
  });

  renderShellNav();
  renderThemeButton();

  const status = await authApi.status();
  store.setAuthState(status);
  if (status.authenticated) {
    await bootstrapAuthenticatedData();
  }
}

boot();
