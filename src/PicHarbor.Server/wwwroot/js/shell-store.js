import { libraryApi, settingsApi } from "./api.js";

const THEME_KEY = "picharbor-theme";
const VALID_TABS = new Set(["backup", "gallery", "sync", "settings"]);
const VALID_BACKUP_SUBS = new Set(["overview", "status"]);
const VALID_DEVICES = new Set(["iphone", "android", "pairing"]);
const VALID_SYNC_SUBS = new Set(["google", "iphone", "android"]);
const VALID_GALLERY_CATS = new Set(["all", "photo", "video", "live", "screenshot", "inbox", "pending"]);
const VALID_SETTINGS_SUBS = new Set(["backup", "gallery", "sync", "tools", "security", "server", "modules", "other", "more"]);
const VALID_THEMES = new Set(["system", "light", "dark"]);

const DEFAULT_PREFERENCES = Object.freeze({
  organizeScheme: "month",
  groupMediaByDevice: true,
  rebackupDeletedPhotos: true,
  verificationMode: "normal",
  autoCompleteLivePair: true,
  autoCompleteAaeSidecar: true,
  autoCompleteRawJpg: false,
  googlePhotosProxy: "",
  googlePhotosThreads: 3,
  googlePhotosTimeoutSeconds: 60,
  googlePhotosAutoRetryAttempts: 3,
  googlePhotosQuality: "unlimited",
  googlePhotosSkipExistingFilenames: false,
  googlePhotosLiveStrategy: "automatic",
  androidFtpHost: "",
  androidFtpPort: 2121,
  androidFtpUser: "anonymous",
  androidFtpHasPassword: false
});

class ShellStore extends EventTarget {
  constructor() {
    super();

    // 5 orthogonal navigation axes (mirroring WPF MainViewModel)
    this.tab = "backup";
    this.backupSubTab = "overview";
    this.deviceMode = "iphone";
    this.galleryCategory = "all";
    this.syncSubTab = "google";
    this.settingsSubTab = "backup";

    // Auth & theme
    this.authenticated = false;
    this.setupRequired = false;
    this.theme = this.#readSavedTheme();

    // Single source of truth data
    this.settings = {
      primaryRootId: null,
      bindMode: "local",
      port: 0,
      version: "",
      platform: "",
      capabilities: { libheif: true, ffmpeg: true },
      roots: []
    };
    this.preferences = { ...DEFAULT_PREFERENCES };

    // Cross-page coordination state (shared with Rounds 2-4)
    this.pendingKeys = new Set();
    this.pendingItems = [];
    this.activeModals = new Set();
    this.hasVisibleTaskCard = false;

    this.#syncFromHash(false);
    window.addEventListener("hashchange", () => this.#syncFromHash(true));
  }

  get primaryRootId() {
    return this.settings.primaryRootId;
  }

  get primaryRoot() {
    return this.settings.roots.find((r) => r.id === this.settings.primaryRootId) || null;
  }

  get isAnyModalOpen() {
    return this.activeModals.size > 0;
  }

  // WPF invariant: gallery is pure browsing, task ball is strictly hidden there.
  get showTaskBall() {
    return this.tab !== "gallery" && (this.tab === "backup" || this.hasVisibleTaskCard);
  }

  emit(type, detail) {
    this.dispatchEvent(new CustomEvent(type, { detail }));
  }

  on(type, handler) {
    this.addEventListener(type, handler);
    return () => this.removeEventListener(type, handler);
  }

  navigate(tab, subTab) {
    if (!VALID_TABS.has(tab)) return;
    let changed = this.tab !== tab;
    this.tab = tab;

    if (subTab) {
      if (tab === "backup" && VALID_BACKUP_SUBS.has(subTab) && this.backupSubTab !== subTab) {
        this.backupSubTab = subTab;
        changed = true;
      } else if (tab === "sync" && VALID_SYNC_SUBS.has(subTab) && this.syncSubTab !== subTab) {
        this.syncSubTab = subTab;
        changed = true;
      } else if (tab === "settings" && VALID_SETTINGS_SUBS.has(subTab) && this.settingsSubTab !== subTab) {
        this.settingsSubTab = subTab;
        changed = true;
      }
    }

    if (changed) {
      this.#writeHash();
      this.emit("nav", this.navState());
    }
  }

  setDeviceMode(mode) {
    if (!VALID_DEVICES.has(mode) || this.deviceMode === mode) return;
    this.deviceMode = mode;
    this.emit("nav", this.navState());
  }

  setGalleryCategory(cat) {
    if (!VALID_GALLERY_CATS.has(cat)) return;
    if (this.galleryCategory === cat) return;
    this.galleryCategory = cat;
    this.emit("gallery-cat", { category: cat });
  }

  navState() {
    return {
      tab: this.tab,
      backupSubTab: this.backupSubTab,
      deviceMode: this.deviceMode,
      galleryCategory: this.galleryCategory,
      syncSubTab: this.syncSubTab,
      settingsSubTab: this.settingsSubTab,
      showTaskBall: this.showTaskBall
    };
  }

  setAuthState({ authenticated, setupRequired }) {
    this.authenticated = Boolean(authenticated);
    this.setupRequired = Boolean(setupRequired);
    this.emit("auth", { authenticated: this.authenticated, setupRequired: this.setupRequired });
  }

  setTheme(theme) {
    const next = VALID_THEMES.has(theme) ? theme : "system";
    this.theme = next;
    this.#applyTheme(next);
    try {
      if (next === "system") localStorage.removeItem(THEME_KEY);
      else localStorage.setItem(THEME_KEY, next);
    } catch (_) {}
    this.emit("theme", next);
  }

  cycleTheme() {
    const order = ["system", "light", "dark"];
    const next = order[(order.indexOf(this.theme) + 1) % order.length];
    this.setTheme(next);
  }

  applyInitialTheme() {
    this.#applyTheme(this.theme);
  }

  async loadSettings() {
    const prevRoot = this.settings.primaryRootId;
    const data = await settingsApi.get();
    this.settings = {
      primaryRootId: data.primaryRootId || null,
      bindMode: data.bindMode || "local",
      port: data.port || 0,
      version: data.version || "",
      platform: data.platform || "",
      capabilities: data.capabilities || { libheif: true, ffmpeg: true },
      roots: Array.isArray(data.roots) ? data.roots : []
    };
    this.emit("settings", this.settings);
    if (this.settings.primaryRootId !== prevRoot) {
      this.emit("root", this.primaryRoot);
    }
    return this.settings;
  }

  async setPrimaryRoot(rootId) {
    const data = await settingsApi.setPrimaryRoot(rootId);
    this.settings = {
      primaryRootId: data.primaryRootId || null,
      bindMode: data.bindMode || "local",
      port: data.port || 0,
      version: data.version || "",
      platform: data.platform || "",
      capabilities: data.capabilities || { libheif: true, ffmpeg: true },
      roots: Array.isArray(data.roots) ? data.roots : []
    };
    this.emit("settings", this.settings);
    this.emit("root", this.primaryRoot);
    return this.settings;
  }

  async addRoot(path, name) {
    await settingsApi.addRoot(path, name);
    return this.loadSettings();
  }

  async removeRoot(id) {
    await settingsApi.removeRoot(id);
    return this.loadSettings();
  }

  async loadPreferences() {
    const data = await settingsApi.getPreferences();
    this.preferences = { ...DEFAULT_PREFERENCES, ...data };
    this.emit("preferences", this.preferences);
    return this.preferences;
  }

  async updatePreferences(patch) {
    const data = await settingsApi.updatePreferences(patch);
    this.preferences = { ...DEFAULT_PREFERENCES, ...data };
    this.emit("preferences", this.preferences);
    return this.preferences;
  }

  setProxyValue(proxy) {
    this.preferences = { ...this.preferences, googlePhotosProxy: proxy || "" };
    this.emit("preferences", this.preferences);
  }

  isPending(itemOrKey) {
    if (!itemOrKey) return false;
    if (typeof itemOrKey === "string") {
      return this.pendingKeys.has(itemOrKey);
    }
    return (
      (itemOrKey.selectionKey && this.pendingKeys.has(itemOrKey.selectionKey)) ||
      (itemOrKey.relativePath && this.pendingKeys.has(itemOrKey.relativePath))
    );
  }

  async loadPending(libraryId = this.primaryRootId) {
    if (!libraryId) {
      this.#applyPendingResponse({ keys: [], items: [] });
      return this.pendingItems;
    }
    const data = await libraryApi.getPending(libraryId);
    this.#applyPendingResponse(data);
    return this.pendingItems;
  }

  async addPending(keys, libraryId = this.primaryRootId) {
    if (!libraryId || !keys?.length) return this.pendingItems;
    const data = await libraryApi.updatePending(libraryId, { add: keys });
    this.#applyPendingResponse(data);
    return this.pendingItems;
  }

  async removePending(keys, libraryId = this.primaryRootId) {
    if (!libraryId || !keys?.length) return this.pendingItems;
    const data = await libraryApi.updatePending(libraryId, { remove: keys });
    this.#applyPendingResponse(data);
    return this.pendingItems;
  }

  async togglePending(itemOrKey, libraryId = this.primaryRootId) {
    if (!libraryId || !itemOrKey) return this.pendingItems;
    const key = typeof itemOrKey === "string" ? itemOrKey : itemOrKey.selectionKey || itemOrKey.relativePath;
    if (!key) return this.pendingItems;
    if (this.isPending(itemOrKey)) {
      const toRemove = typeof itemOrKey === "string"
        ? [key]
        : [itemOrKey.selectionKey, itemOrKey.relativePath].filter(Boolean);
      return this.removePending(toRemove, libraryId);
    }
    return this.addPending([key], libraryId);
  }

  async clearPending(libraryId = this.primaryRootId) {
    if (!libraryId) return this.pendingItems;
    const data = await libraryApi.updatePending(libraryId, { clear: true });
    this.#applyPendingResponse(data);
    return this.pendingItems;
  }

  #applyPendingResponse(data) {
    const keys = Array.isArray(data?.keys) ? data.keys : [];
    const items = Array.isArray(data?.items) ? data.items : [];
    const nextSet = new Set();
    for (const k of keys) nextSet.add(k);
    for (const it of items) {
      if (it.key) nextSet.add(it.key);
      if (it.selectionKey) nextSet.add(it.selectionKey);
      if (it.relativePath) nextSet.add(it.relativePath);
    }
    this.pendingKeys = nextSet;
    this.pendingItems = items;
    this.emit("pending", { count: items.length, keys: this.pendingKeys, items: this.pendingItems });
  }

  openModal(name) {
    this.activeModals.add(name);
    this.emit("modal", { open: name, isAnyModalOpen: this.isAnyModalOpen });
  }

  closeModal(name) {
    this.activeModals.delete(name);
    this.emit("modal", { closed: name, isAnyModalOpen: this.isAnyModalOpen });
  }

  setHasVisibleTaskCard(flag) {
    const next = Boolean(flag);
    if (this.hasVisibleTaskCard === next) return;
    this.hasVisibleTaskCard = next;
    this.emit("nav", this.navState());
  }

  #readSavedTheme() {
    try {
      const saved = localStorage.getItem(THEME_KEY);
      if (saved === "light" || saved === "dark") return saved;
    } catch (_) {}
    return "system";
  }

  #applyTheme(theme) {
    if (theme === "light" || theme === "dark") {
      document.documentElement.setAttribute("data-theme", theme);
    } else {
      document.documentElement.removeAttribute("data-theme");
    }
  }

  #writeHash() {
    let sub = "";
    if (this.tab === "backup" && this.backupSubTab !== "overview") sub = `/${this.backupSubTab}`;
    else if (this.tab === "sync") sub = `/${this.syncSubTab}`;
    else if (this.tab === "settings") sub = `/${this.settingsSubTab}`;
    const target = `#/${this.tab}${sub}`;
    if (location.hash !== target) {
      history.replaceState(null, "", target);
    }
  }

  #syncFromHash(notify) {
    const raw = (location.hash || "").replace(/^#\/?/, "");
    if (!raw) return;
    const [tab, sub] = raw.split("/");
    if (!VALID_TABS.has(tab)) return;

    this.tab = tab;
    if (tab === "backup" && VALID_BACKUP_SUBS.has(sub)) this.backupSubTab = sub;
    else if (tab === "sync" && VALID_SYNC_SUBS.has(sub)) this.syncSubTab = sub;
    else if (tab === "settings" && VALID_SETTINGS_SUBS.has(sub)) this.settingsSubTab = sub;

    if (notify) this.emit("nav", this.navState());
  }
}

export const store = new ShellStore();
