import { getLocale, loadLocale, onLocaleChange, t } from "./i18n.js";
import { store } from "./shell-store.js";
import { isActiveState, taskRegistry } from "./task-registry.js";
import { pushModal } from "./components/modal-stack.js";
import { isTaskDrawerOpen, setDrawerOpen } from "./components/task-dock.js";

const MOBILE_MQ = "(max-width: 768px)";
const LOCALE_CYCLE = ["zh-CN", "en-US", "zh-HK"];
const LOCALE_LABELS = {
  "zh-CN": "简体中文",
  "en-US": "English",
  "zh-HK": "繁體中文（香港）"
};

const SETTINGS_ITEMS = [
  { id: "backup", icon: "pcl-storage", labelKey: "TabBackup" },
  { id: "gallery", icon: "pcl-gallery", labelKey: "SettingsNavGallery" },
  { id: "sync", icon: "pcl-cloud", labelKey: "TabSync" },
  { id: "tools", icon: "pcl-setup", labelKey: "SettingsNavTools" },
  { id: "security", icon: "pcl-lock", labelKey: "SettingsNavSecurity" },
  { id: "server", icon: "pcl-cloud", labelKey: "SettingsNavServer" },
  { id: "modules", icon: "pcl-setup", labelKey: "SettingsNavModules" },
  { id: "other", icon: "pcl-settings", labelKey: "SettingsNavOther" },
  { id: "more", icon: "pcl-setup", labelKey: "SettingsNavMore" }
];

let settingsDetailOpen = false;

export function isMobileViewport() {
  return Boolean(window.matchMedia?.(MOBILE_MQ)?.matches);
}

export function initMobileShell({ onRestartServer, onStopServer } = {}) {
  const mq = window.matchMedia(MOBILE_MQ);
  const tabBar = document.getElementById("mobileTabBar");
  const backBtn = document.getElementById("mobileBackBtn");
  const pageTitleEl = document.getElementById("mobilePageTitle");
  const taskBtn = document.getElementById("mobileTaskBtn");
  const taskBadge = document.getElementById("mobileTaskBadge");
  const moreBtn = document.getElementById("mobileMoreBtn");
  const settingsScreen = document.getElementById("screen-settings");
  const settingsMenu = document.getElementById("mobileSettingsMenu");
  const syncSubBar = document.getElementById("mobileSyncSubBar");

  function syncAuthOverlayVisibility() {
    const loginOverlay = document.getElementById("loginOverlay");
    const vaultOverlay = document.getElementById("vaultOverlay");
    const wizardOverlay = document.getElementById("setupWizardOverlay");
    const loginVisible = Boolean(loginOverlay && !loginOverlay.classList.contains("hidden"));
    const vaultVisible = Boolean(vaultOverlay && !vaultOverlay.classList.contains("hidden"));
    const wizardVisible = Boolean(wizardOverlay && !wizardOverlay.classList.contains("hidden"));
    const hideChrome = !store.authenticated || loginVisible || vaultVisible || wizardVisible;
    document.documentElement.classList.toggle("mobile-auth-active", hideChrome);
  }

  function syncViewportClass() {
    document.documentElement.classList.toggle("is-mobile", mq.matches);
    syncAuthOverlayVisibility();
    renderHeader();
    renderSettingsDrillState();
  }

  function currentPageTitle() {
    const { tab, settingsSubTab } = store.navState();
    if (tab === "settings" && settingsDetailOpen) {
      const item = SETTINGS_ITEMS.find((x) => x.id === settingsSubTab);
      return item ? t(item.labelKey) : t("TabSettings");
    }
    if (tab === "backup") return t("TabBackup");
    if (tab === "gallery") return t("TabGallery");
    if (tab === "sync") return t("TabSync");
    if (tab === "settings") return t("TabSettings");
    return t("AppTitle");
  }

  function renderHeader() {
    if (!pageTitleEl || !backBtn) return;
    const { tab } = store.navState();
    const showBack = mq.matches && tab === "settings" && settingsDetailOpen;
    backBtn.classList.toggle("hidden", !showBack);
    const logo = document.querySelector(".tb-logo");
    if (logo && mq.matches) {
      logo.classList.toggle("hidden", showBack);
    } else if (logo) {
      logo.classList.remove("hidden");
    }
    pageTitleEl.textContent = currentPageTitle();
  }

  function renderTabBar() {
    if (!tabBar) return;
    const { tab } = store.navState();
    tabBar.querySelectorAll("[data-mobile-tab]").forEach((btn) => {
      btn.classList.toggle("active", btn.dataset.mobileTab === tab);
    });
  }

  function renderSyncSubBar() {
    if (!syncSubBar) return;
    const { syncSubTab } = store.navState();
    syncSubBar.querySelectorAll("[data-mobile-sync-sub]").forEach((btn) => {
      btn.classList.toggle("active", btn.dataset.mobileSyncSub === syncSubTab);
    });
  }

  function renderSettingsMenu() {
    if (!settingsMenu) return;
    settingsMenu.innerHTML = "";
    for (const item of SETTINGS_ITEMS) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "mobile-settings-row";
      btn.dataset.mobileSettingsItem = item.id;
      btn.innerHTML = `
        <span class="mobile-settings-row-left">
          <svg class="pcl-icon sm" aria-hidden="true"><use href="/icons/pcl-icons.svg#${item.icon}"></use></svg>
          <span>${t(item.labelKey)}</span>
        </span>
        <span class="mobile-settings-chevron" aria-hidden="true">›</span>
      `;
      btn.addEventListener("click", () => {
        settingsDetailOpen = true;
        store.navigate("settings", item.id);
        renderSettingsDrillState();
        renderHeader();
        try {
          window.history.pushState({ mobileSettingsDetail: item.id }, "");
        } catch (_) {}
      });
      settingsMenu.appendChild(btn);
    }
  }

  function renderSettingsDrillState() {
    if (!settingsScreen) return;
    settingsScreen.classList.toggle("mobile-detail-open", mq.matches && settingsDetailOpen);
  }

  function renderTaskBadge() {
    if (!taskBadge) return;
    const tasks = taskRegistry.tasks ? Array.from(taskRegistry.tasks.values()) : [];
    const activeCount = tasks.filter((x) => isActiveState(x.state)).length;
    taskBadge.textContent = activeCount > 99 ? "99+" : String(activeCount);
    taskBadge.classList.toggle("hidden", activeCount <= 0);
  }

  function openMobileMoreSheet() {
    const body = document.createElement("div");
    body.className = "mobile-more-list";

    const curLang = getLocale();
    const langBtn = document.createElement("button");
    langBtn.type = "button";
    langBtn.className = "tool-btn";
    langBtn.id = "mobileMoreLangBtn";
    langBtn.textContent = `${t("LanguageToggle")}: ${LOCALE_LABELS[curLang] || curLang}`;

    const themeLabelKey =
      store.theme === "dark" ? "ThemeDark" : store.theme === "light" ? "ThemeLight" : "ThemeSystem";
    const themeBtn = document.createElement("button");
    themeBtn.type = "button";
    themeBtn.className = "tool-btn";
    themeBtn.id = "mobileMoreThemeBtn";
    themeBtn.textContent = `${t("ThemeToggle")}: ${t(themeLabelKey)}`;

    const restartBtn = document.createElement("button");
    restartBtn.type = "button";
    restartBtn.className = "tool-btn";
    restartBtn.id = "mobileMoreRestartBtn";
    restartBtn.textContent = t("ServerBtnRestart");

    const stopBtn = document.createElement("button");
    stopBtn.type = "button";
    stopBtn.className = "tool-btn danger";
    stopBtn.id = "mobileMoreStopBtn";
    stopBtn.textContent = t("ServerBtnStop");

    const logoutBtn = document.createElement("button");
    logoutBtn.type = "button";
    logoutBtn.className = "tool-btn danger";
    logoutBtn.id = "mobileMoreLogoutBtn";
    logoutBtn.textContent = t("SignOut");

    body.append(langBtn, themeBtn, restartBtn, stopBtn, logoutBtn);

    const modal = pushModal({
      id: "mobile-more-sheet",
      title: t("MobileMoreActions"),
      body
    });

    langBtn.addEventListener("click", async () => {
      const idx = LOCALE_CYCLE.indexOf(getLocale());
      const next = LOCALE_CYCLE[(idx + 1) % LOCALE_CYCLE.length];
      await loadLocale(next);
      modal.close();
    });

    themeBtn.addEventListener("click", () => {
      store.cycleTheme();
      modal.close();
    });

    restartBtn.addEventListener("click", () => {
      modal.close();
      onRestartServer?.();
    });

    stopBtn.addEventListener("click", () => {
      modal.close();
      onStopServer?.();
    });

    logoutBtn.addEventListener("click", () => {
      modal.close();
      document.getElementById("logoutBtn")?.click();
    });
  }

  // Wire bottom 4-tab bar
  tabBar?.querySelectorAll("[data-mobile-tab]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const targetTab = btn.dataset.mobileTab;
      if (targetTab === "settings") {
        // Clicking Settings tab returns to level-1 settings list
        settingsDetailOpen = false;
      }
      store.navigate(targetTab);
      renderSettingsDrillState();
      renderHeader();
    });
  });

  // Wire sync sub-tab pills
  syncSubBar?.querySelectorAll("[data-mobile-sync-sub]").forEach((btn) => {
    btn.addEventListener("click", () => {
      store.navigate("sync", btn.dataset.mobileSyncSub);
    });
  });

  // Wire back button & browser popstate
  backBtn?.addEventListener("click", () => {
    if (store.tab === "settings" && settingsDetailOpen) {
      settingsDetailOpen = false;
      renderSettingsDrillState();
      renderHeader();
    }
  });

  window.addEventListener("popstate", () => {
    const lb = document.getElementById("lightboxOverlay");
    if (lb && !lb.classList.contains("hidden")) {
      lb.querySelector('[data-lb="close"]')?.click();
      return;
    }
    if (mq.matches && store.tab === "settings" && settingsDetailOpen) {
      settingsDetailOpen = false;
      renderSettingsDrillState();
      renderHeader();
    }
  });

  // Wire mobile topbar Task Center & More buttons (Issue #3: force taskDock visible & toggle cleanly)
  taskBtn?.addEventListener("click", () => {
    const dock = document.getElementById("taskDock");
    if (dock) dock.classList.remove("hidden");
    setDrawerOpen(!isTaskDrawerOpen());
  });

  moreBtn?.addEventListener("click", () => {
    openMobileMoreSheet();
  });

  // Subscribe to store, auth, overlays, locale, tasks, and live viewport resize
  store.on("auth", syncAuthOverlayVisibility);
  const overlayObserver = new MutationObserver(syncAuthOverlayVisibility);
  overlayObserver.observe(document.body, {
    childList: true,
    subtree: true,
    attributes: true,
    attributeFilter: ["class"]
  });
  store.on("nav", () => {
    if (store.tab !== "settings") {
      settingsDetailOpen = false;
    }
    renderTabBar();
    renderSyncSubBar();
    renderSettingsDrillState();
    renderHeader();
  });

  onLocaleChange(() => {
    renderSettingsMenu();
    renderHeader();
  });

  taskRegistry.on("change", renderTaskBadge);
  mq.addEventListener("change", syncViewportClass);

  // Initial render
  renderSettingsMenu();
  renderTabBar();
  renderSyncSubBar();
  renderTaskBadge();
  syncViewportClass();

  return {
    openSettingsDetail(subTab) {
      settingsDetailOpen = true;
      if (subTab) store.navigate("settings", subTab);
      renderSettingsDrillState();
      renderHeader();
    }
  };
}
