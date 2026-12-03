import { fsApi, libraryApi, runCommand } from "../api.js";
import { applyDom, getLocale, t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { icon } from "../components/icons.js";
import { clearAllGalleryCache, getGalleryCache, putGalleryCache } from "../components/gallery-cache.js";
import { createLoadingOverlay } from "../components/loading-indicator.js";
import { bindVideoCompatFallback, openLightbox } from "../components/lightbox.js";
import { openManualModal } from "../components/manual-modal.js";
import { pushModal, showToast } from "../components/modal-stack.js";
import { getVaultStatus, openVaultUnlockOverlay } from "../components/vault-overlay.js";

const PAGE_SIZE = 200;

let SweetAlbumCtor = null;
let sweetCssLoaded = false;

async function ensureSweetAlbum() {
  if (!sweetCssLoaded) {
    sweetCssLoaded = true;
    const link = document.createElement("link");
    link.rel = "stylesheet";
    link.href = "/gallery-assets/sweet-album.css";
    document.head.appendChild(link);
  }
  if (!SweetAlbumCtor) {
    const mod = await import("/gallery-assets/sweet-album.js");
    SweetAlbumCtor = mod.SweetAlbum;
  }
  return SweetAlbumCtor;
}

function toSweetLocale(lang) {
  if (!lang) return "zh-CN";
  if (lang.startsWith("en")) return "en";
  if (lang === "zh-HK") return "zh-HK";
  return "zh-CN";
}

function resolveEffectiveTheme() {
  if (store.theme === "dark" || store.theme === "light") return store.theme;
  return window.matchMedia?.("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

function computeDateRange(preset, customFrom, customTo) {
  const now = new Date();
  const fmt = (d) => d.toISOString().slice(0, 10);
  if (preset === "thisYear") {
    return { from: `${now.getFullYear()}-01-01`, to: fmt(now) };
  }
  if (preset === "lastYear") {
    const y = now.getFullYear() - 1;
    return { from: `${y}-01-01`, to: `${y}-12-31` };
  }
  if (preset === "last90") {
    const d = new Date(now);
    d.setDate(d.getDate() - 90);
    return { from: fmt(d), to: fmt(now) };
  }
  if (preset === "last30") {
    const d = new Date(now);
    d.setDate(d.getDate() - 30);
    return { from: fmt(d), to: fmt(now) };
  }
  if (preset === "custom") {
    return { from: customFrom || "", to: customTo || "" };
  }
  return { from: "", to: "" };
}

function albumSortOptions(sort, desc) {
  const flat = sort !== "captured";
  return {
    order: flat ? "keep" : desc ? "desc" : "asc",
    headerHeight: flat ? 0 : 40,
    groupSpacing: flat ? 8 : 18
  };
}

function defaultDimensionsForItem(item) {
  if (item.pixelWidth > 0 && item.pixelHeight > 0) {
    return { width: item.pixelWidth, height: item.pixelHeight };
  }
  if (item.mediaType === "screenshot") return { width: 1179, height: 2556 };
  if (item.mediaType === "video") return { width: 1920, height: 1080 };
  return { width: 4032, height: 3024 };
}

function mapApiItemToAlbumPhoto(libraryId, item) {
  const ext = (item.fileName || item.relativePath || "").split(".").pop()?.toUpperCase() || "IMG";
  const dims = defaultDimensionsForItem(item);
  const itemRootId = item.rootId || libraryId;
  const offline = Boolean(item.isOffline);
  return {
    id: item.selectionKey || item.relativePath,
    rootId: itemRootId,
    archiveRoot: item.archiveRoot || "",
    selectionKey: item.selectionKey || item.relativePath,
    relativePath: item.relativePath,
    fileName: item.fileName,
    mediaType: item.mediaType,
    capturedAt: item.capturedAt,
    takenAt: item.capturedAt || "1970-01-01T00:00:00Z",
    sizeBytes: item.sizeBytes,
    sizeText: item.sizeText,
    cameraModel: item.cameraModel || "",
    deviceName: item.deviceName || "",
    gpsCoordinates: item.gpsCoordinates || "",
    isLivePhoto: Boolean(item.isLivePhoto),
    liveVideo: offline ? null : (item.liveVideo || null),
    isVideo: item.mediaType === "video",
    isOffline: offline,
    availability: item.availability || (offline ? "offline" : "available"),
    format: offline ? `${ext} · ${t("LibraryOffline")}` : ext,
    width: dims.width,
    height: dims.height,
    thumbUrl: offline ? "" : libraryApi.thumbUrl(itemRootId, item.relativePath, "md"),
    url: offline ? "" : libraryApi.thumbUrl(itemRootId, item.relativePath, "xl"),
    isPending: store.isPending(item)
  };
}

export function initGalleryView() {
  const sidebar = document.getElementById("gallerySidebar");
  const canvas = document.getElementById("galleryCanvas");
  if (!sidebar || !canvas) return;

  const state = {
    libraryId: null,
    loadedForRoot: null,
    category: "all",
    q: "",
    type: "",
    datePreset: "all",
    fromDate: "",
    toDate: "",
    camera: "",
    hasGps: false,
    includeHeic: true,
    selectedLibraryId: null,
    sort: "captured",
    desc: true,
    viewMode: "grid",
    page: 1,
    totalCount: 0,
    hasMore: false,
    loading: false,
    bgLoading: false,
    bgLoadedCount: 0,
    bgTotalCount: 0,
    bgError: "",
    catalogVersion: "",
    renderedTableCount: 0,
    cameraModels: [],
    items: [],
    savedGridScroll: 0,
    savedTableScroll: 0,
    wasActive: false,
    querySeq: 0
  };

  let album = null;
  let searchTimer = null;
  let bgAbortController = null;
  let livePreviewEl = null;
  let livePreviewCleanup = null;
  let activeLiveTileEl = null;
  let liveLongPressTimer = null;
  let archiveBannerKey = "";
  let offlineRoots = [];

  // Build Sidebar DOM
  sidebar.innerHTML = `
    <div class="side-head" data-i18n="GalleryNavHeader"></div>
    <button type="button" class="side-item active" data-gallery-cat="all">${icon("gallery", "sm")}<span data-i18n="CatAll"></span></button>
    <button type="button" class="side-item" data-gallery-cat="photo">${icon("gallery", "sm")}<span data-i18n="CatPhotos"></span></button>
    <button type="button" class="side-item" data-gallery-cat="video">${icon("video", "sm")}<span data-i18n="CatVideos"></span></button>
    <button type="button" class="side-item" data-gallery-cat="live">${icon("play", "sm")}<span data-i18n="CatLivePhotos"></span></button>
    <button type="button" class="side-item" data-gallery-cat="screenshot">${icon("phone", "sm")}<span data-i18n="CatScreenshots"></span></button>
    <button type="button" class="side-item" data-gallery-cat="inbox">${icon("folder", "sm")}<span data-i18n="CatWatchFolder"></span></button>
    <button type="button" class="side-item" data-gallery-cat="pending" id="galCatPendingBtn"></button>
    <div class="side-spacer"></div>
    <div class="side-foot stack">
      <div class="field-group hidden" id="galLibSwitcherWrap">
        <label for="galLibSelect" data-i18n="GallerySwitchLibrary"></label>
        <select class="field-select" id="galLibSelect"></select>
      </div>
      <button type="button" class="tool-btn full-width" id="galOpenPendingModalBtn"></button>
    </div>
  `;

  // Build Canvas DOM
  canvas.innerHTML = `
    <div class="gal-shell">
      <div class="gal-mobile-cats" id="galMobileCats">
        <button type="button" class="mobile-pill active" data-gal-m-cat="all" data-i18n="CatAll"></button>
        <button type="button" class="mobile-pill" data-gal-m-cat="photo" data-i18n="CatPhotos"></button>
        <button type="button" class="mobile-pill" data-gal-m-cat="video" data-i18n="CatVideos"></button>
        <button type="button" class="mobile-pill" data-gal-m-cat="live" data-i18n="CatLivePhotos"></button>
        <button type="button" class="mobile-pill" data-gal-m-cat="screenshot" data-i18n="CatScreenshots"></button>
        <button type="button" class="mobile-pill" data-gal-m-cat="inbox" data-i18n="CatWatchFolder"></button>
        <button type="button" class="mobile-pill" data-gal-m-cat="pending" data-i18n="PendingList"></button>
      </div>
      <div class="gal-mobile-bar" id="galMobileBar">
        <input type="search" class="field-input" id="galMobileSearchInput" data-i18n-placeholder="SearchBoxHint" />
        <button type="button" class="tool-btn" id="galMobileFilterBtn" data-i18n="MobileFilterBtn"></button>
      </div>
      <div class="gal-toolbar">
        <div class="gal-row">
          <input type="search" class="field-input gal-search" id="galSearchInput" data-i18n-placeholder="SearchBoxHint" />
          <span class="gal-summary mono" id="galSummary"></span>
          <button type="button" class="tool-btn gal-retry-btn hidden" id="galRetryBgBtn" data-i18n="GalleryBtnRetryLoad"></button>
          <select class="field-select" id="galSortSelect">
            <option value="captured" data-i18n="SortByCaptured"></option>
            <option value="name" data-i18n="SortByName"></option>
            <option value="size" data-i18n="SortBySize"></option>
            <option value="type" data-i18n="SortByType"></option>
            <option value="camera" data-i18n="SortByCamera"></option>
          </select>
          <button type="button" class="tool-btn" id="galSortDirBtn"></button>
          <div class="btn-group">
            <button type="button" class="tool-btn active" data-gal-view="grid" data-i18n="TabGalleryView"></button>
            <button type="button" class="tool-btn" data-gal-view="table" data-i18n="TabTableView"></button>
          </div>
          <button type="button" class="tool-btn" id="galRefreshBtn" data-i18n="PairRefresh"></button>
        </div>
        <div class="gal-row gal-filters">
          <label class="gal-filter-item">
            <span data-i18n="FilterDateLabelShort"></span>
            <select class="field-select" id="galDatePresetSelect">
              <option value="all" data-i18n="DatePresetAll"></option>
              <option value="thisYear" data-i18n="DatePresetThisYear"></option>
              <option value="lastYear" data-i18n="DatePresetLastYear"></option>
              <option value="last90" data-i18n="DatePreset90"></option>
              <option value="last30" data-i18n="DatePreset30"></option>
              <option value="custom" data-i18n="DatePresetCustom"></option>
            </select>
          </label>
          <div class="gal-custom-dates hidden" id="galCustomDates">
            <input type="date" class="field-input" id="galFromDate" />
            <span>–</span>
            <input type="date" class="field-input" id="galToDate" />
          </div>
          <label class="gal-filter-item">
            <span data-i18n="FilterDeviceLabelShort"></span>
            <select class="field-select" id="galCameraSelect">
              <option value="" data-i18n="CameraAllModels"></option>
            </select>
          </label>
          <label class="gal-filter-item check-row">
            <input type="checkbox" id="galHasGpsCheck" />
            <span data-i18n="FilterHasGps"></span>
          </label>
          <label class="gal-filter-item check-row">
            <input type="checkbox" id="galIncludeHeicCheck" checked />
            <span data-i18n="FilterIncludeHeic"></span>
          </label>
          <button type="button" class="tool-btn" id="galResetBtn" data-i18n="BtnResetFilters"></button>
        </div>
      </div>

      <div class="gal-stage">
        <div class="archive-banner hidden" id="galArchiveBanner"></div>
        <div class="gal-status hidden" id="galStatus"></div>
        <div class="gal-album-host" id="galleryAlbumHost"></div>
        <div class="gal-mobile-grid" id="galMobileGrid"></div>
        <div class="gal-mobile-select-bar hidden" id="galMobileSelectBar">
          <span class="mono small" id="galMobileSelectCount"></span>
          <div class="action-row">
            <button type="button" class="tool-btn primary" id="galMobileSelectAddBtn" data-i18n="MobileSelectAddPending"></button>
            <button type="button" class="tool-btn" id="galMobileSelectCancelBtn" data-i18n="MobileSelectCancel"></button>
          </div>
        </div>
        <div class="gal-table-wrap hidden" id="galTableWrap">
          <table class="data-table gal-table">
            <thead>
              <tr>
                <th></th>
                <th data-i18n="ColDetailFileName"></th>
                <th data-i18n="SortByCaptured"></th>
                <th class="num" data-i18n="ColDetailSize"></th>
                <th data-i18n="PropCamera"></th>
                <th></th>
              </tr>
            </thead>
            <tbody id="galTableBody"></tbody>
          </table>
        </div>
      </div>
    </div>
  `;

  applyDom(sidebar);
  applyDom(canvas);

  const els = {
    pendingCatBtn: document.getElementById("galCatPendingBtn"),
    openPendingModalBtn: document.getElementById("galOpenPendingModalBtn"),
    searchInput: document.getElementById("galSearchInput"),
    summary: document.getElementById("galSummary"),
    retryBgBtn: document.getElementById("galRetryBgBtn"),
    sortSelect: document.getElementById("galSortSelect"),
    sortDirBtn: document.getElementById("galSortDirBtn"),
    refreshBtn: document.getElementById("galRefreshBtn"),
    datePresetSelect: document.getElementById("galDatePresetSelect"),
    customDates: document.getElementById("galCustomDates"),
    fromDate: document.getElementById("galFromDate"),
    toDate: document.getElementById("galToDate"),
    cameraSelect: document.getElementById("galCameraSelect"),
    hasGpsCheck: document.getElementById("galHasGpsCheck"),
    includeHeicCheck: document.getElementById("galIncludeHeicCheck"),
    libSwitcherWrap: document.getElementById("galLibSwitcherWrap"),
    libSelect: document.getElementById("galLibSelect"),
    resetBtn: document.getElementById("galResetBtn"),
    archiveBanner: document.getElementById("galArchiveBanner"),
    status: document.getElementById("galStatus"),
    stage: canvas.querySelector(".gal-stage"),
    albumHost: document.getElementById("galleryAlbumHost"),
    mobileCats: document.getElementById("galMobileCats"),
    mobileSearchInput: document.getElementById("galMobileSearchInput"),
    mobileFilterBtn: document.getElementById("galMobileFilterBtn"),
    mobileGrid: document.getElementById("galMobileGrid"),
    mobileSelectBar: document.getElementById("galMobileSelectBar"),
    mobileSelectCount: document.getElementById("galMobileSelectCount"),
    mobileSelectAddBtn: document.getElementById("galMobileSelectAddBtn"),
    mobileSelectCancelBtn: document.getElementById("galMobileSelectCancelBtn"),
    tableWrap: document.getElementById("galTableWrap"),
    tableBody: document.getElementById("galTableBody")
  };

  let mobileSelectMode = false;
  const mobileSelectedIds = new Set();

  function updateMobileSelectBar() {
    if (!els.mobileSelectBar) return;
    const show = mobileSelectMode && mobileSelectedIds.size > 0;
    els.mobileSelectBar.classList.toggle("hidden", !show);
    if (els.mobileSelectCount) {
      els.mobileSelectCount.textContent = t("MobileSelectCountFormat", mobileSelectedIds.size);
    }
  }

  function exitMobileSelectMode() {
    mobileSelectMode = false;
    mobileSelectedIds.clear();
    updateMobileSelectBar();
    els.mobileGrid?.querySelectorAll(".gal-m-tile.selected").forEach((n) => n.classList.remove("selected"));
  }

  function renderMobileGrid() {
    if (!els.mobileGrid) return;
    els.mobileCats?.querySelectorAll("[data-gal-m-cat]").forEach((btn) => {
      btn.classList.toggle("active", btn.dataset.galMCat === state.category);
    });
    els.mobileGrid.innerHTML = "";
    if (!state.items.length) return;
    const frag = document.createDocumentFragment();
    state.items.forEach((item, idx) => {
      const tile = document.createElement("div");
      tile.className = "gal-m-tile";
      if (mobileSelectedIds.has(item.id)) tile.classList.add("selected");
      const img = document.createElement("img");
      img.loading = "lazy";
      img.decoding = "async";
      img.draggable = false;
      img.alt = item.fileName || "";
      img.src = item.thumbUrl || "";
      tile.appendChild(img);
      tile.addEventListener("contextmenu", (e) => e.preventDefault());

      if (item.isLivePhoto) {
        const b = document.createElement("span");
        b.className = "gal-m-badge";
        b.textContent = "LIVE";
        tile.appendChild(b);
      } else if (item.isVideo) {
        const b = document.createElement("span");
        b.className = "gal-m-badge";
        b.textContent = "VIDEO";
        tile.appendChild(b);
      }

      if (store.isPending(item)) {
        const c = document.createElement("span");
        c.className = "gal-m-check";
        c.textContent = "✓";
        tile.appendChild(c);
      }

      let pressTimer = null;
      let longPressed = false;
      tile.addEventListener("touchstart", () => {
        longPressed = false;
        pressTimer = setTimeout(() => {
          longPressed = true;
          mobileSelectMode = true;
          mobileSelectedIds.add(item.id);
          tile.classList.add("selected");
          updateMobileSelectBar();
        }, 450);
      }, { passive: true });
      const cancelPress = () => {
        if (pressTimer) { clearTimeout(pressTimer); pressTimer = null; }
      };
      tile.addEventListener("touchmove", cancelPress, { passive: true });
      tile.addEventListener("touchend", cancelPress, { passive: true });
      tile.addEventListener("touchcancel", cancelPress, { passive: true });

      tile.addEventListener("click", () => {
        if (longPressed) { longPressed = false; return; }
        if (mobileSelectMode) {
          if (mobileSelectedIds.has(item.id)) {
            mobileSelectedIds.delete(item.id);
            tile.classList.remove("selected");
          } else {
            mobileSelectedIds.add(item.id);
            tile.classList.add("selected");
          }
          if (mobileSelectedIds.size === 0) mobileSelectMode = false;
          updateMobileSelectBar();
          return;
        }
        openLightbox({ libraryId: state.libraryId, items: state.items, index: idx });
      });

      frag.appendChild(tile);
    });
    els.mobileGrid.appendChild(frag);
  }

  els.mobileCats?.querySelectorAll("[data-gal-m-cat]").forEach((btn) => {
    btn.addEventListener("click", () => {
      exitMobileSelectMode();
      store.setGalleryCategory(btn.dataset.galMCat);
    });
  });

  els.mobileSearchInput?.addEventListener("input", () => {
    els.searchInput.value = els.mobileSearchInput.value;
    els.searchInput.dispatchEvent(new Event("input", { bubbles: true }));
  });

  els.mobileSelectCancelBtn?.addEventListener("click", () => exitMobileSelectMode());
  els.mobileSelectAddBtn?.addEventListener("click", () => {
    let added = 0;
    for (const item of state.items) {
      if (mobileSelectedIds.has(item.id) && !store.isPending(item)) {
        store.togglePending(item, state.libraryId);
        added += 1;
      }
    }
    exitMobileSelectMode();
    renderMobileGrid();
    if (added > 0) showToast(t("ToastSaved"), "ok");
  });

  els.mobileFilterBtn?.addEventListener("click", () => {
    const body = document.createElement("div");
    body.className = "stack";
    body.innerHTML = `
      <div class="form-row">
        <label>${t("SortByCaptured")}</label>
        <select class="field-select" id="mGalSort">
          <option value="captured">${t("SortByCaptured")}</option>
          <option value="name">${t("SortByName")}</option>
          <option value="size">${t("SortBySize")}</option>
          <option value="type">${t("SortByType")}</option>
          <option value="camera">${t("SortByCamera")}</option>
        </select>
      </div>
      <div class="form-row">
        <label>${t("FilterDateLabelShort")}</label>
        <select class="field-select" id="mGalDate">
          <option value="all">${t("DatePresetAll")}</option>
          <option value="thisYear">${t("DatePresetThisYear")}</option>
          <option value="lastYear">${t("DatePresetLastYear")}</option>
          <option value="last90">${t("DatePreset90")}</option>
          <option value="last30">${t("DatePreset30")}</option>
        </select>
      </div>
      <label class="check-row"><input type="checkbox" id="mGalGps" /><span>${t("FilterHasGps")}</span></label>
      <label class="check-row"><input type="checkbox" id="mGalHeic" /><span>${t("FilterIncludeHeic")}</span></label>
    `;
    const mSort = body.querySelector("#mGalSort");
    const mDate = body.querySelector("#mGalDate");
    const mGps = body.querySelector("#mGalGps");
    const mHeic = body.querySelector("#mGalHeic");
    mSort.value = state.sort;
    mDate.value = state.datePreset === "custom" ? "all" : state.datePreset;
    mGps.checked = state.hasGps;
    mHeic.checked = state.includeHeic;

    const resetBtn = document.createElement("button");
    resetBtn.type = "button";
    resetBtn.className = "tool-btn";
    resetBtn.textContent = t("BtnResetFilters");

    const applyBtn = document.createElement("button");
    applyBtn.type = "button";
    applyBtn.className = "tool-btn primary";
    applyBtn.textContent = t("BtnSave") || "OK";

    const modal = pushModal({
      id: "mobile-gallery-filters",
      title: t("MobileFilterTitle"),
      body,
      footer: [resetBtn, applyBtn]
    });

    resetBtn.addEventListener("click", () => {
      modal.close();
      els.resetBtn?.click();
    });
    applyBtn.addEventListener("click", () => {
      els.sortSelect.value = mSort.value;
      els.sortSelect.dispatchEvent(new Event("change", { bubbles: true }));
      els.datePresetSelect.value = mDate.value;
      els.datePresetSelect.dispatchEvent(new Event("change", { bubbles: true }));
      if (els.hasGpsCheck.checked !== mGps.checked) {
        els.hasGpsCheck.checked = mGps.checked;
        els.hasGpsCheck.dispatchEvent(new Event("change", { bubbles: true }));
      }
      if (els.includeHeicCheck.checked !== mHeic.checked) {
        els.includeHeicCheck.checked = mHeic.checked;
        els.includeHeicCheck.dispatchEvent(new Event("change", { bubbles: true }));
      }
      modal.close();
    });
  });
  const stageLoader = createLoadingOverlay(els.stage, { defaultTextKey: "SearchLoadingText" });

  function formatSummaryCount(count) {
    if (!count || count <= 0) return "";
    const formatted = Number(count).toLocaleString();
    if (state.category === "video") return t("StatusVideos", formatted);
    if (state.category === "screenshot") return t("StatusScreenshots", formatted);
    if (state.category === "live") return t("StatusLivePhotos", formatted);
    if (state.category === "photo") return t("StatusPhotos", formatted);
    return t("StatusItems", formatted);
  }

  function renderSummary() {
    if (!els.summary) return;
    if (state.bgLoading) {
      const loadedNum = state.bgLoadedCount > 0 ? state.bgLoadedCount : state.items.length;
      const totalNum = Math.max(state.bgTotalCount || state.totalCount, loadedNum);
      const loadedStr = loadedNum.toLocaleString();
      const totalStr = totalNum.toLocaleString();
      els.summary.innerHTML = `<span class="pcl-spinner sm" aria-hidden="true"></span><span>${t("GalleryLoadingProgress", loadedStr, totalStr)}</span>`;
      els.summary.title = "";
      els.retryBgBtn?.classList.add("hidden");
    } else if (state.bgError) {
      const loadedNum = state.bgLoadedCount > 0 ? state.bgLoadedCount : state.items.length;
      const totalNum = Math.max(state.bgTotalCount || state.totalCount, loadedNum);
      const loadedStr = loadedNum.toLocaleString();
      const totalStr = totalNum.toLocaleString();
      els.summary.textContent = t("GalleryBgLoadFailed", loadedStr, totalStr);
      els.summary.title = state.bgError;
      els.retryBgBtn?.classList.remove("hidden");
    } else {
      els.summary.textContent = formatSummaryCount(state.totalCount);
      els.summary.title = "";
      els.retryBgBtn?.classList.add("hidden");
    }
  }

  function isDefaultAllView() {
    return (
      state.category === "all" &&
      !state.q.trim() &&
      state.datePreset === "all" &&
      !state.camera &&
      !state.hasGps &&
      state.includeHeic === true
    );
  }

  function persistFullCacheIfEligible(libId) {
    if (!libId || !isDefaultAllView() || state.hasMore || state.bgError || !state.catalogVersion) return;
    putGalleryCache(libId, state.sort, state.desc, {
      catalogVersion: state.catalogVersion,
      totalCount: state.totalCount,
      cameraModels: state.cameraModels,
      offlineRoots,
      archiveInaccessible: Boolean(archiveBannerKey),
      fromCachedCatalog: Boolean(archiveBannerKey),
      items: state.items
    });
  }

  function cancelActiveLoad() {
    if (bgAbortController) {
      bgAbortController.abort();
      bgAbortController = null;
    }
    state.bgLoading = false;
  }

  function yieldToMain() {
    if (typeof document !== "undefined" && document.visibilityState === "visible" && typeof requestAnimationFrame === "function") {
      return new Promise((resolve) => requestAnimationFrame(() => resolve()));
    }
    return new Promise((resolve) => setTimeout(resolve, 16));
  }

  function renderLibrarySwitcher() {
    if (!els.libSwitcherWrap || !els.libSelect) return;
    const roots = store.settings.roots || [];
    // Q4: Group roots by logical LibraryId; hide switcher when all roots belong to 1 library.
    const byGroup = new Map();
    for (const r of roots) {
      const gid = r.libraryGroupId || r.id;
      if (!byGroup.has(gid)) {
        byGroup.set(gid, r);
      } else if (r.isPrimary) {
        byGroup.set(gid, r);
      }
    }
    const groups = Array.from(byGroup.values());
    if (groups.length <= 1) {
      els.libSwitcherWrap.classList.add("hidden");
      state.selectedLibraryId = null;
      return;
    }
    els.libSwitcherWrap.classList.remove("hidden");
    const activeId = state.selectedLibraryId || store.primaryRootId || groups[0]?.id || "";
    els.libSelect.innerHTML = "";
    for (const r of groups) {
      const opt = document.createElement("option");
      opt.value = r.id;
      opt.textContent = r.name || r.rootPath;
      opt.selected = r.id === activeId;
      els.libSelect.appendChild(opt);
    }
  }

  function renderArchiveBanner() {
    if (!els.archiveBanner) return;
    els.archiveBanner.innerHTML = "";
    const caps = store.settings?.capabilities;
    const missingDecoder = caps && (caps.libheif === false || caps.ffmpeg === false);

    if (!archiveBannerKey && offlineRoots.length === 0 && !missingDecoder) {
      els.archiveBanner.classList.add("hidden");
      return;
    }

    if (archiveBannerKey) {
      const msg = document.createElement("span");
      msg.textContent = t(archiveBannerKey);
      els.archiveBanner.appendChild(msg);
      const vs = getVaultStatus();
      if (vs.supported && vs.serviceAvailable && vs.hasPassword && !vs.isUnlocked) {
        const unlockBtn = document.createElement("button");
        unlockBtn.type = "button";
        unlockBtn.className = "tool-btn primary";
        unlockBtn.style.marginLeft = "10px";
        unlockBtn.textContent = t("AppLockBtnUnlock");
        unlockBtn.addEventListener("click", () => openVaultUnlockOverlay());
        els.archiveBanner.appendChild(unlockBtn);
      }
    } else if (offlineRoots.length > 0) {
      const msg = document.createElement("span");
      msg.textContent = `${t("LibraryOffline")}: ${offlineRoots.join(", ")}`;
      els.archiveBanner.appendChild(msg);
    } else if (missingDecoder) {
      const parts = [];
      if (caps.libheif === false) parts.push(t("DecoderMissingLibHeif"));
      if (caps.ffmpeg === false) parts.push(t("DecoderMissingFfmpeg"));
      const msg = document.createElement("span");
      msg.textContent = parts.join(" · ");
      const setupBtn = document.createElement("button");
      setupBtn.type = "button";
      setupBtn.className = "tool-btn";
      setupBtn.style.marginLeft = "10px";
      setupBtn.textContent = t("BtnCodecSetup");
      setupBtn.addEventListener("click", () => store.navigate("settings", "gallery"));
      els.archiveBanner.append(msg, setupBtn);
    }
    els.archiveBanner.classList.remove("hidden");
  }

  function renderStaticTexts() {
    applyDom(sidebar);
    applyDom(canvas);
    const pendingCount = store.pendingItems.length;
    els.pendingCatBtn.textContent = `${t("PendingList")} (${pendingCount})`;
    els.openPendingModalBtn.textContent = `${t("BtnViewTransferQueue")} (${pendingCount})`;
    els.sortDirBtn.textContent = state.desc ? t("SortDescending") : t("SortAscending");
    renderSummary();
    renderArchiveBanner();
    renderCameraOptions();
    renderLibrarySwitcher();
  }

  function renderCameraOptions() {
    const current = state.camera;
    els.cameraSelect.innerHTML = "";
    const allOpt = document.createElement("option");
    allOpt.value = "";
    allOpt.textContent = t("CameraAllModels");
    els.cameraSelect.appendChild(allOpt);
    for (const cam of state.cameraModels) {
      const opt = document.createElement("option");
      opt.value = cam;
      opt.textContent = cam;
      els.cameraSelect.appendChild(opt);
    }
    els.cameraSelect.value = current;
  }

  function setStatusMessage(msg) {
    if (!msg) {
      els.status.classList.add("hidden");
      els.status.textContent = "";
      return;
    }
    els.status.textContent = msg;
    els.status.classList.remove("hidden");
  }

  function stopInlineLivePreview() {
    if (liveLongPressTimer) {
      clearTimeout(liveLongPressTimer);
      liveLongPressTimer = null;
    }
    if (livePreviewCleanup) {
      livePreviewCleanup();
      livePreviewCleanup = null;
    }
    if (livePreviewEl) {
      livePreviewEl.pause();
      livePreviewEl.remove();
      livePreviewEl = null;
    }
    activeLiveTileEl = null;
  }

  function startInlineLivePreview(tileEl, item) {
    if (!tileEl || !item?.liveVideo?.streamUrl) return;
    if (activeLiveTileEl === tileEl && livePreviewEl) return;
    stopInlineLivePreview();
    activeLiveTileEl = tileEl;
    const v = document.createElement("video");
    v.className = "gal-tile-live-video";
    v.muted = true;
    v.loop = true;
    v.playsInline = true;
    v.preload = "auto";
    livePreviewCleanup = bindVideoCompatFallback(v, item.liveVideo.streamUrl);
    tileEl.appendChild(v);
    livePreviewEl = v;
    v.play().catch(() => {});
  }

  function buildBadges(item) {
    const list = [];
    if (store.isPending(item)) {
      list.push({
        id: "badge-pending",
        corner: "topRight",
        className: "gal-badge gal-badge-pending",
        content: t("PendingBadgeText"),
        onClick: (it) => store.togglePending(it, state.libraryId)
      });
    }
    if (item.isOffline) {
      list.push({
        id: "badge-offline",
        corner: "topLeft",
        className: "gal-badge gal-badge-meta",
        content: t("LibraryOffline")
      });
    }
    if (item.isLivePhoto) {
      list.push({
        id: "badge-live",
        corner: "bottomLeft",
        className: "gal-badge gal-badge-live",
        content: t("BadgeLive")
      });
    } else if (item.isVideo) {
      list.push({
        id: "badge-video",
        corner: "bottomLeft",
        className: "gal-badge gal-badge-meta",
        content: item.format || "VIDEO"
      });
    }
    return list;
  }

  function buildContextMenu({ item, selected }) {
    if (!item) return false;
    const targets = selected?.some((p) => p.id === item.id) && selected.length > 1 ? selected : [item];
    const keys = targets.map((x) => x.selectionKey || x.relativePath);
    return [
      {
        id: "ctx-add-pending",
        label: `${t("BtnAddPending")} (${targets.length})`,
        onClick: () => store.addPending(keys, state.libraryId)
      },
      {
        id: "ctx-rm-pending",
        label: `${t("BtnRemove")} (${targets.length})`,
        onClick: () => store.removePending(keys, state.libraryId)
      },
      { id: "ctx-sep", divider: true },
      {
        id: "ctx-download",
        label: t("BtnDownloadOriginal"),
        onClick: () => {
          if (item.isOffline) {
            showToast(t("LibraryOffline"), "warn");
            return;
          }
          const a = document.createElement("a");
          a.href = libraryApi.fileUrl(item.rootId || state.libraryId, item.relativePath);
          a.download = item.fileName || "";
          a.click();
        }
      },
      {
        id: "ctx-copy-path",
        label: t("BtnCopyPath"),
        onClick: () => navigator.clipboard?.writeText(item.relativePath).catch(() => {})
      },
      ...(store.settings?.localFsAvailable ? [{
        id: "ctx-reveal",
        label: t("BtnRevealInExplorer"),
        onClick: () => {
          const itemRootPath = item.archiveRoot
            || (store.settings.roots || []).find((r) => r.id === (item.rootId || state.libraryId))?.rootPath
            || store.primaryRoot?.rootPath;
          if (!itemRootPath) return;
          const sep = itemRootPath.includes("\\") ? "\\" : "/";
          const full = `${itemRootPath.replace(/[\\/]+$/, "")}${sep}${item.relativePath.replace(/[\\/]/g, sep)}`;
          fsApi.reveal(full).catch((err) => showToast(tError(err.code) || err.message, "err"));
        }
      }] : [])
    ];
  }

  function buildSelectionActions(selected) {
    return [
      {
        id: "batch-add",
        label: `${t("BtnAddPending")} (${selected.length})`,
        onClick: ({ selected: sel, clearSelection }) => {
          store.addPending(sel.map((s) => s.selectionKey || s.relativePath), state.libraryId);
          clearSelection();
        }
      },
      {
        id: "batch-remove",
        label: `${t("BtnRemove")} (${selected.length})`,
        danger: true,
        onClick: ({ selected: sel, clearSelection }) => {
          store.removePending(sel.map((s) => s.selectionKey || s.relativePath), state.libraryId);
          clearSelection();
        }
      }
    ];
  }

  async function syncAlbum(resetScroll) {
    renderMobileGrid();
    const Ctor = await ensureSweetAlbum();
    const sortOpts = albumSortOptions(state.sort, state.desc);
    const sweetLocale = toSweetLocale(getLocale());
    const theme = resolveEffectiveTheme();

    if (!album) {
      album = new Ctor(els.albumHost, {
        data: state.items,
        order: sortOpts.order,
        locale: sweetLocale,
        theme,
        gap: 6,
        targetRowHeight: 200,
        headerHeight: sortOpts.headerHeight,
        groupSpacing: sortOpts.groupSpacing,
        favorite: false,
        viewer: false,
        badges: buildBadges,
        contextMenu: buildContextMenu,
        selectionActions: buildSelectionActions,
        onItemClick: (rawItem, idx, ev) => {
          if (ev) ev.preventDefault();
          stopInlineLivePreview();
          if (album?.scroller) state.savedGridScroll = album.scroller.scrollTop;
          const itemIdx = state.items.findIndex((x) => x.id === rawItem.id);
          openLightbox({
            libraryId: state.libraryId,
            items: state.items,
            index: itemIdx >= 0 ? itemIdx : idx
          });
        }
      });

      // Surface missing native decoder hints on failed thumbnails rather than silent placeholders.
      els.albumHost.addEventListener(
        "error",
        (e) => {
          const img = e.target;
          if (!img || img.tagName !== "IMG") return;
          const tileEl = img.closest(".sp-tile");
          if (!tileEl || tileEl.querySelector(".gal-tile-decoder-hint")) return;
          const item = findItemByTile(tileEl);
          if (!item) return;
          const caps = store.settings?.capabilities || {};
          const isHeic = /\.(heic|heif)$/i.test(item.relativePath || "");
          let hintText = "";
          if (isHeic && caps.libheif === false) {
            hintText = t("DecoderMissingLibHeif");
          } else if (item.isVideo && caps.ffmpeg === false) {
            hintText = t("DecoderMissingFfmpeg");
          }
          if (hintText) {
            const hint = document.createElement("div");
            hint.className = "gal-tile-decoder-hint";
            hint.textContent = hintText;
            tileEl.appendChild(hint);
          }
        },
        true
      );

      const scroller = album.scroller;
      if (scroller) {
        scroller.addEventListener(
          "scroll",
          () => {
            if (!store.isAnyModalOpen) {
              state.savedGridScroll = scroller.scrollTop;
            }
          },
          { passive: true }
        );

        // Live Photo hover & long-press preview across the entire gallery card (.sp-tile)
        scroller.addEventListener("pointerover", (e) => {
          if (e.pointerType !== "mouse") return;
          const tileEl = e.target?.closest(".sp-tile");
          if (!tileEl || tileEl === activeLiveTileEl) return;
          const item = findItemByTile(tileEl);
          if (item?.isLivePhoto && item.liveVideo?.streamUrl) {
            startInlineLivePreview(tileEl, item);
          }
        });
        scroller.addEventListener("pointerout", (e) => {
          if (!activeLiveTileEl) return;
          const related = e.relatedTarget;
          if (related && activeLiveTileEl.contains(related)) return;
          if (e.target?.closest(".sp-tile") === activeLiveTileEl) {
            stopInlineLivePreview();
          }
        });
        scroller.addEventListener("pointerdown", (e) => {
          if (e.pointerType === "mouse") return;
          const tileEl = e.target?.closest(".sp-tile");
          if (!tileEl) return;
          const item = findItemByTile(tileEl);
          if (!item?.isLivePhoto || !item.liveVideo?.streamUrl) return;
          clearTimeout(liveLongPressTimer);
          liveLongPressTimer = setTimeout(() => startInlineLivePreview(tileEl, item), 220);
        });
        scroller.addEventListener("pointerup", stopInlineLivePreview);
        scroller.addEventListener("pointercancel", stopInlineLivePreview);
      }
      return;
    }

    const prevScroll = album.scroller ? album.scroller.scrollTop : 0;
    let anchor = null;
    if (!resetScroll && prevScroll > 0 && Array.isArray(album.layout?.tiles)) {
      const topTile = album.layout.tiles.find((tile) => tile.y + (tile.height ?? tile.h ?? 0) > prevScroll);
      if (topTile) {
        anchor = { key: topTile.key, offset: prevScroll - topTile.y };
      }
    }
    album.setOptions({
      order: sortOpts.order,
      headerHeight: sortOpts.headerHeight,
      groupSpacing: sortOpts.groupSpacing,
      locale: sweetLocale,
      theme
    });
    await album.setData(state.items);
    if (album.scroller) {
      if (resetScroll) {
        album.scroller.scrollTop = 0;
      } else {
        let nextScroll = prevScroll;
        if (anchor && Array.isArray(album.layout?.tiles)) {
          const matched = album.layout.tiles.find((tile) => tile.key === anchor.key);
          if (matched) nextScroll = Math.max(0, matched.y + anchor.offset);
        }
        album.scroller.scrollTop = nextScroll;
      }
      state.savedGridScroll = album.scroller.scrollTop;
      if (typeof album.paint === "function") album.paint();
    }
  }

  function appendToAlbum(newItems) {
    if (!album || !Array.isArray(newItems) || newItems.length === 0) return;
    if (typeof album.appendData === "function") {
      album.appendData(newItems);
      if (album.scroller) {
        state.savedGridScroll = album.scroller.scrollTop;
      }
      return;
    }
    syncAlbum(false);
  }

  function findItemByTile(tileEl) {
    if (!album || !tileEl) return null;
    for (const tile of album.renderer.mountedTiles.values()) {
      if (tile.root === tileEl) return tile.photo?.raw || null;
    }
    return null;
  }

  function renderTable(reset = true) {
    if (reset) {
      els.tableBody.innerHTML = "";
      state.renderedTableCount = 0;
    }
    const startIdx = state.renderedTableCount;
    if (startIdx >= state.items.length) return;
    const frag = document.createDocumentFragment();
    for (let idx = startIdx; idx < state.items.length; idx += 1) {
      const item = state.items[idx];
      const tr = document.createElement("tr");
      tr.className = "gal-tr";

      const tdThumb = document.createElement("td");
      if (!item.isOffline) {
        const img = document.createElement("img");
        img.className = "gal-table-thumb";
        img.loading = "lazy";
        img.src = libraryApi.thumbUrl(item.rootId || state.libraryId, item.relativePath, "sm");
        img.alt = "";
        tdThumb.appendChild(img);
      } else {
        tdThumb.innerHTML = icon("gallery", "md");
      }

      const tdName = document.createElement("td");
      tdName.className = "mono";
      tdName.textContent = item.isOffline
        ? `${item.fileName || item.relativePath} (${t("LibraryOffline")})`
        : (item.fileName || item.relativePath);

      const tdDate = document.createElement("td");
      tdDate.className = "mono";
      tdDate.textContent = item.capturedAt ? new Date(item.capturedAt).toLocaleString() : t("Undated");

      const tdSize = document.createElement("td");
      tdSize.className = "num mono";
      tdSize.textContent = item.sizeText || "—";

      const tdCam = document.createElement("td");
      tdCam.textContent = item.cameraModel || item.deviceName || "—";

      const tdAct = document.createElement("td");
      const pendBtn = document.createElement("button");
      pendBtn.type = "button";
      const inPend = store.isPending(item);
      pendBtn.className = `tool-btn${inPend ? " primary" : ""}`;
      pendBtn.textContent = inPend ? t("PendingBadgeText") : t("BtnAddPending");
      pendBtn.addEventListener("click", (e) => {
        e.stopPropagation();
        store.togglePending(item, state.libraryId);
      });
      tdAct.appendChild(pendBtn);

      tr.addEventListener("click", () => {
        openLightbox({ libraryId: state.libraryId, items: state.items, index: idx });
      });

      tr.append(tdThumb, tdName, tdDate, tdSize, tdCam, tdAct);
      frag.appendChild(tr);
    }
    els.tableBody.appendChild(frag);
    state.renderedTableCount = state.items.length;
  }

  function applyViewMode() {
    renderMobileGrid();
    const isGrid = state.viewMode === "grid";
    els.albumHost.classList.toggle("hidden", !isGrid || state.items.length === 0);
    els.tableWrap.classList.toggle("hidden", isGrid || state.items.length === 0);
    canvas.querySelectorAll("[data-gal-view]").forEach((btn) => {
      btn.classList.toggle("active", btn.dataset.galView === state.viewMode);
    });
    if (isGrid && album) {
      if ((album.store?.photos?.length ?? 0) !== state.items.length) {
        syncAlbum(false).then(() => {
          if (album?.scroller) album.scroller.scrollTop = state.savedGridScroll;
        });
      } else {
        album.refresh();
        if (album.scroller) album.scroller.scrollTop = state.savedGridScroll;
      }
    } else if (!isGrid) {
      renderTable(state.renderedTableCount !== state.items.length && state.renderedTableCount === 0);
      els.tableWrap.scrollTop = state.savedTableScroll;
    }
  }

  function buildSearchParams(page) {
    const { from, to } = computeDateRange(state.datePreset, state.fromDate, state.toDate);
    return {
      q: state.q.trim(),
      category: state.category,
      from,
      to,
      camera: state.camera,
      hasGps: state.hasGps ? "true" : "",
      includeHeic: state.includeHeic ? "" : "false",
      sort: state.sort,
      desc: state.desc,
      page,
      pageSize: PAGE_SIZE
    };
  }

  async function loadRemainingPages(seq, controller) {
    const libId = state.libraryId;
    if (!libId || !state.hasMore || seq !== state.querySeq || controller.signal.aborted) return;

    state.bgLoading = true;
    state.bgLoadedCount = state.items.length;
    state.bgTotalCount = state.totalCount;
    state.bgError = "";
    renderSummary();

    let pagesSinceGridFlush = 0;
    const pendingGridItems = [];
    try {
      while (state.hasMore && seq === state.querySeq && !controller.signal.aborted) {
        await yieldToMain();
        if (seq !== state.querySeq || controller.signal.aborted) return;

        const nextPage = state.page + 1;
        const data = await libraryApi.search(libId, buildSearchParams(nextPage), {
          signal: controller.signal
        });
        if (seq !== state.querySeq || controller.signal.aborted) return;

        const rawItems = data.items || [];
        const mapped = rawItems.map((it) => mapApiItemToAlbumPhoto(libId, it));
        state.page = nextPage;
        if (mapped.length > 0) {
          state.items = state.items.concat(mapped);
          pendingGridItems.push(...mapped);
        }
        state.totalCount = data.totalCount ?? state.items.length;
        state.bgLoadedCount = state.items.length;
        state.bgTotalCount = state.totalCount;
        if (data.catalogVersion) state.catalogVersion = data.catalogVersion;
        state.hasMore = Boolean(data.hasMore) && mapped.length > 0;
        pagesSinceGridFlush += 1;

        renderSummary();

        // Keep UI smooth on huge libraries: flush grid every page up to 2,000 items, then every 3 pages, and always on completion.
        const flushEvery = state.items.length <= 2000 ? 1 : 3;
        const shouldFlushGrid = !state.hasMore || pagesSinceGridFlush >= flushEvery;
        if (shouldFlushGrid && pendingGridItems.length > 0) {
          pagesSinceGridFlush = 0;
          if (state.viewMode === "grid") {
            appendToAlbum(pendingGridItems.splice(0, pendingGridItems.length));
          } else {
            pendingGridItems.length = 0;
          }
        }
        if (state.viewMode === "table" && mapped.length > 0) {
          renderTable(false);
        }
      }
      if (seq === state.querySeq) {
        if (pendingGridItems.length > 0 && state.viewMode === "grid") {
          appendToAlbum(pendingGridItems.splice(0, pendingGridItems.length));
        }
        state.bgLoading = false;
        state.bgLoadedCount = 0;
        state.bgTotalCount = 0;
        state.bgError = "";
        renderSummary();
        persistFullCacheIfEligible(libId);
      }
    } catch (err) {
      if (err?.name === "AbortError" || seq !== state.querySeq || controller.signal.aborted) return;
      // Preserve all already-loaded items and offer non-blocking retry.
      if (pendingGridItems.length > 0 && state.viewMode === "grid") {
        appendToAlbum(pendingGridItems.splice(0, pendingGridItems.length));
      }
      state.bgLoading = false;
      state.bgError = tError(err?.code);
      renderSummary();
    }
  }

  async function refreshStaleCacheInBackground(seq, controller, libId) {
    state.bgLoading = true;
    state.bgLoadedCount = 0;
    state.bgTotalCount = state.totalCount;
    state.bgError = "";
    renderSummary();

    const stagedItems = [];
    let nextPage = 1;
    let hasMore = true;
    let latestVersion = "";
    let latestTotal = 0;
    let latestCameras = null;
    let latestOfflineRoots = [];
    let latestBannerKey = "";

    try {
      while (hasMore && seq === state.querySeq && !controller.signal.aborted) {
        if (nextPage > 1) {
          await yieldToMain();
          if (seq !== state.querySeq || controller.signal.aborted) return;
        }
        const data = await libraryApi.search(libId, buildSearchParams(nextPage), {
          signal: controller.signal
        });
        if (seq !== state.querySeq || controller.signal.aborted) return;

        const mapped = (data.items || []).map((it) => mapApiItemToAlbumPhoto(libId, it));
        if (mapped.length > 0) stagedItems.push(...mapped);
        latestTotal = data.totalCount ?? stagedItems.length;
        if (data.catalogVersion) latestVersion = data.catalogVersion;
        if (Array.isArray(data.cameraModels)) latestCameras = data.cameraModels;
        if (nextPage === 1) {
          latestOfflineRoots = Array.isArray(data.offlineRoots) ? data.offlineRoots : [];
          latestBannerKey = (data.archiveInaccessible || data.fromCachedCatalog)
            ? "ArchiveCachedOutdatedBanner"
            : "";
        }
        hasMore = Boolean(data.hasMore) && mapped.length > 0;
        state.bgLoadedCount = stagedItems.length;
        state.bgTotalCount = latestTotal;
        renderSummary();
        nextPage += 1;
      }

      if (seq !== state.querySeq || controller.signal.aborted) return;

      state.items = stagedItems;
      state.page = Math.max(1, nextPage - 1);
      state.totalCount = latestTotal;
      state.hasMore = false;
      if (latestVersion) state.catalogVersion = latestVersion;
      if (latestCameras) {
        state.cameraModels = latestCameras;
        renderCameraOptions();
      }
      offlineRoots = latestOfflineRoots;
      archiveBannerKey = latestBannerKey;
      renderArchiveBanner();

      state.bgLoading = false;
      state.bgLoadedCount = 0;
      state.bgTotalCount = 0;
      state.bgError = "";

      if (state.items.length === 0) {
        els.albumHost.classList.add("hidden");
        els.tableWrap.classList.add("hidden");
        setStatusMessage(t("EmptyGallery"));
      } else {
        setStatusMessage("");
        els.albumHost.classList.toggle("hidden", state.viewMode !== "grid");
        els.tableWrap.classList.toggle("hidden", state.viewMode !== "table");
        await syncAlbum(false);
        if (state.viewMode === "table") {
          const prevTableScroll = els.tableWrap.scrollTop;
          renderTable(true);
          els.tableWrap.scrollTop = prevTableScroll;
        }
      }
      renderSummary();
      persistFullCacheIfEligible(libId);
    } catch (err) {
      if (err?.name === "AbortError" || seq !== state.querySeq || controller.signal.aborted) return;
      state.bgLoading = false;
      state.bgError = tError(err?.code);
      renderSummary();
    }
  }

  async function verifyCachedVersion(seq, controller, libId, cached) {
    try {
      const ver = await libraryApi.version(libId, { signal: controller.signal });
      if (seq !== state.querySeq || controller.signal.aborted) return;
      const sameVersion = Boolean(ver?.catalogVersion) && ver.catalogVersion === cached.catalogVersion;
      const sameAccess = Boolean(ver?.archiveInaccessible) === Boolean(cached.archiveInaccessible);
      if (sameVersion && sameAccess) {
        // Cache is fresh: no reload needed!
        return;
      }
      await refreshStaleCacheInBackground(seq, controller, libId);
    } catch (err) {
      if (err?.name === "AbortError" || seq !== state.querySeq || controller.signal.aborted) return;
      if (err?.code === "ARCHIVE_INACCESSIBLE") {
        clearAllGalleryCache();
        state.items = [];
        state.totalCount = 0;
        state.hasMore = false;
        state.catalogVersion = "";
        els.albumHost.classList.add("hidden");
        els.tableWrap.classList.add("hidden");
        archiveBannerKey = "";
        renderArchiveBanner();
        setStatusMessage(t("ArchiveInaccessibleBanner"));
        renderSummary();
      }
      // For other transient version-check failures, keep cached view visible silently.
    }
  }

  async function executeQuery(reset = true, { bypassCache = false } = {}) {
    cancelActiveLoad();
    const libId = state.selectedLibraryId || store.primaryRootId;
    if (!libId) {
      state.items = [];
      state.totalCount = 0;
      state.hasMore = false;
      state.bgLoadedCount = 0;
      state.bgTotalCount = 0;
      state.bgError = "";
      state.catalogVersion = "";
      state.renderedTableCount = 0;
      els.albumHost.classList.add("hidden");
      els.tableWrap.classList.add("hidden");
      setStatusMessage(t("EmptyGallery"));
      renderStaticTexts();
      return;
    }

    const seq = ++state.querySeq;
    const controller = new AbortController();
    bgAbortController = controller;
    state.libraryId = libId;
    state.loadedForRoot = libId;

    // Fast path: default "all" view checks IndexedDB metadata cache first.
    if (reset && !bypassCache && isDefaultAllView()) {
      const cached = await getGalleryCache(libId, state.sort, state.desc);
      if (seq !== state.querySeq || controller.signal.aborted) return;
      if (cached) {
        const hydrated = cached.items.map((it) => ({ ...it, isPending: store.isPending(it) }));
        state.page = 1;
        state.items = hydrated;
        state.totalCount = cached.totalCount ?? hydrated.length;
        state.hasMore = false;
        state.bgLoading = false;
        state.bgLoadedCount = 0;
        state.bgTotalCount = 0;
        state.bgError = "";
        state.catalogVersion = cached.catalogVersion;
        state.renderedTableCount = 0;
        if (Array.isArray(cached.cameraModels)) {
          state.cameraModels = cached.cameraModels;
          renderCameraOptions();
        }
        offlineRoots = Array.isArray(cached.offlineRoots) ? cached.offlineRoots : [];
        archiveBannerKey = (cached.archiveInaccessible || cached.fromCachedCatalog)
          ? "ArchiveCachedOutdatedBanner"
          : "";
        renderArchiveBanner();

        if (state.items.length === 0) {
          els.albumHost.classList.add("hidden");
          els.tableWrap.classList.add("hidden");
          setStatusMessage(t("EmptyGallery"));
        } else {
          setStatusMessage("");
          els.albumHost.classList.toggle("hidden", state.viewMode !== "grid");
          els.tableWrap.classList.toggle("hidden", state.viewMode !== "table");
          await syncAlbum(true);
          if (state.viewMode === "table") renderTable(true);
        }
        renderSummary();
        verifyCachedVersion(seq, controller, libId, cached);
        return;
      }
    }

    if (reset) {
      state.page = 1;
      state.items = [];
      state.hasMore = false;
      state.bgLoadedCount = 0;
      state.bgTotalCount = 0;
      state.bgError = "";
      state.catalogVersion = "";
      state.renderedTableCount = 0;
    }
    state.loading = true;
    stageLoader.show(t("SearchLoadingText"));

    let startBackground = false;
    try {
      const data = await libraryApi.search(libId, buildSearchParams(state.page), {
        signal: controller.signal
      });
      if (seq !== state.querySeq || controller.signal.aborted) return;

      const mapped = (data.items || []).map((it) => mapApiItemToAlbumPhoto(libId, it));
      state.items = reset ? mapped : state.items.concat(mapped);
      state.totalCount = data.totalCount ?? state.items.length;
      if (data.catalogVersion) state.catalogVersion = data.catalogVersion;
      state.hasMore = Boolean(data.hasMore) && mapped.length > 0;
      if (Array.isArray(data.cameraModels)) {
        state.cameraModels = data.cameraModels;
        renderCameraOptions();
      }

      offlineRoots = Array.isArray(data.offlineRoots) ? data.offlineRoots : [];
      archiveBannerKey = (data.archiveInaccessible || data.fromCachedCatalog)
        ? "ArchiveCachedOutdatedBanner"
        : "";
      renderArchiveBanner();

      if (state.items.length === 0) {
        els.albumHost.classList.add("hidden");
        els.tableWrap.classList.add("hidden");
        setStatusMessage(state.category === "pending" ? t("EmptyPendingList") : t("EmptyGallery"));
      } else {
        setStatusMessage("");
        els.albumHost.classList.toggle("hidden", state.viewMode !== "grid");
        els.tableWrap.classList.toggle("hidden", state.viewMode !== "table");
        await syncAlbum(reset);
        if (state.viewMode === "table") renderTable(true);
        startBackground = state.hasMore;
      }
      renderSummary();
      if (!startBackground) {
        persistFullCacheIfEligible(libId);
      }
    } catch (err) {
      if (err?.name === "AbortError" || seq !== state.querySeq || controller.signal.aborted) return;
      els.albumHost.classList.add("hidden");
      els.tableWrap.classList.add("hidden");
      archiveBannerKey = "";
      renderArchiveBanner();
      if (err.code === "ARCHIVE_INACCESSIBLE") {
        setStatusMessage(t("ArchiveInaccessibleBanner"));
      } else {
        setStatusMessage(err.code === "DATABASE_NOT_FOUND" ? t("SearchNoDatabase") : tError(err.code));
      }
      renderSummary();
    } finally {
      if (seq === state.querySeq) {
        state.loading = false;
        stageLoader.hide();
      }
    }

    if (startBackground && seq === state.querySeq && !controller.signal.aborted) {
      loadRemainingPages(seq, controller);
    }
  }

  function applyCategory(cat) {
    if (!cat || state.category === cat) return;
    state.category = cat;
    sidebar.querySelectorAll("[data-gallery-cat]").forEach((b) => {
      b.classList.toggle("active", b.dataset.galleryCat === cat);
    });
    executeQuery(true);
  }

  // Event wiring: Sidebar categories
  sidebar.querySelectorAll("[data-gallery-cat]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const cat = btn.dataset.galleryCat;
      store.setGalleryCategory(cat);
      applyCategory(cat);
    });
  });

  store.on("gallery-cat", (e) => {
    applyCategory(e.detail?.category);
  });

  els.openPendingModalBtn.addEventListener("click", openManualModal);

  // Event wiring: Search & Filters
  els.searchInput.addEventListener("input", () => {
    state.q = els.searchInput.value;
    clearTimeout(searchTimer);
    searchTimer = setTimeout(() => executeQuery(true), 250);
  });

  els.datePresetSelect.addEventListener("change", () => {
    state.datePreset = els.datePresetSelect.value;
    els.customDates.classList.toggle("hidden", state.datePreset !== "custom");
    if (state.datePreset !== "custom") executeQuery(true);
  });

  els.fromDate.addEventListener("change", () => {
    state.fromDate = els.fromDate.value;
    if (state.datePreset === "custom") executeQuery(true);
  });

  els.toDate.addEventListener("change", () => {
    state.toDate = els.toDate.value;
    if (state.datePreset === "custom") executeQuery(true);
  });

  els.cameraSelect.addEventListener("change", () => {
    state.camera = els.cameraSelect.value;
    executeQuery(true);
  });

  if (els.hasGpsCheck) {
    els.hasGpsCheck.addEventListener("change", () => {
      state.hasGps = els.hasGpsCheck.checked;
      executeQuery(true);
    });
  }

  if (els.includeHeicCheck) {
    els.includeHeicCheck.addEventListener("change", () => {
      state.includeHeic = els.includeHeicCheck.checked;
      executeQuery(true);
    });
  }

  if (els.libSelect) {
    els.libSelect.addEventListener("change", () => {
      state.selectedLibraryId = els.libSelect.value || null;
      executeQuery(true);
    });
  }

  els.sortSelect.addEventListener("change", () => {
    state.sort = els.sortSelect.value;
    executeQuery(true);
  });

  els.sortDirBtn.addEventListener("click", () => {
    state.desc = !state.desc;
    els.sortDirBtn.textContent = state.desc ? t("SortDescending") : t("SortAscending");
    executeQuery(true);
  });

  canvas.querySelectorAll("[data-gal-view]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const next = btn.dataset.galView;
      if (state.viewMode === next) return;
      if (state.viewMode === "grid" && album?.scroller) {
        state.savedGridScroll = album.scroller.scrollTop;
      } else if (state.viewMode === "table") {
        state.savedTableScroll = els.tableWrap.scrollTop;
      }
      state.viewMode = next;
      applyViewMode();
    });
  });

  els.resetBtn.addEventListener("click", () => {
    state.q = "";
    state.datePreset = "all";
    state.fromDate = "";
    state.toDate = "";
    state.camera = "";
    state.hasGps = false;
    state.includeHeic = true;
    els.searchInput.value = "";
    els.datePresetSelect.value = "all";
    els.customDates.classList.add("hidden");
    els.fromDate.value = "";
    els.toDate.value = "";
    els.cameraSelect.value = "";
    if (els.hasGpsCheck) els.hasGpsCheck.checked = false;
    if (els.includeHeicCheck) els.includeHeicCheck.checked = true;
    executeQuery(true);
  });

  els.refreshBtn.addEventListener("click", () => {
    runCommand(els.refreshBtn, async () => {
      await store.loadPending();
      await executeQuery(true, { bypassCache: true });
    });
  });

  els.retryBgBtn?.addEventListener("click", () => {
    if (state.bgLoading || state.loading) return;
    if (state.hasMore) {
      const controller = new AbortController();
      bgAbortController = controller;
      loadRemainingPages(state.querySeq, controller);
    } else if (state.bgError && state.libraryId) {
      const controller = new AbortController();
      bgAbortController = controller;
      refreshStaleCacheInBackground(state.querySeq, controller, state.libraryId);
    }
  });

  els.tableWrap.addEventListener(
    "scroll",
    () => {
      state.savedTableScroll = els.tableWrap.scrollTop;
    },
    { passive: true }
  );

  // ShellStore subscriptions: nav, root, lang, pending, theme
  store.on("nav", () => {
    const isActive = store.tab === "gallery";
    if (state.wasActive && !isActive) {
      // Leaving gallery: preserve exact scroll positions
      stopInlineLivePreview();
      if (album?.scroller) state.savedGridScroll = album.scroller.scrollTop;
      state.savedTableScroll = els.tableWrap.scrollTop;
    }
    state.wasActive = isActive;

    if (isActive && store.authenticated) {
      const targetRootId = state.selectedLibraryId || store.primaryRootId;
      if (targetRootId && state.loadedForRoot !== targetRootId) {
        executeQuery(true);
      } else if (state.viewMode === "grid" && album) {
        requestAnimationFrame(() => {
          if (album.pendingLayout) album.refresh();
          if (album.scroller) album.scroller.scrollTop = state.savedGridScroll;
        });
      } else if (state.viewMode === "table") {
        els.tableWrap.scrollTop = state.savedTableScroll;
      }
    }
  });

  store.on("root", () => {
    state.loadedForRoot = null;
    if (store.authenticated && store.tab === "gallery") {
      executeQuery(true);
    }
  });

  store.on("auth", () => {
    if (!store.authenticated) {
      cancelActiveLoad();
      state.loadedForRoot = null;
      state.items = [];
      state.totalCount = 0;
      state.hasMore = false;
      state.catalogVersion = "";
      state.renderedTableCount = 0;
      clearAllGalleryCache();
    }
  });

  store.on("modal", ({ detail }) => {
    if (detail?.closed === "lightbox" && store.tab === "gallery") {
      const target = state.savedGridScroll;
      requestAnimationFrame(() => {
        if (state.viewMode === "grid" && album?.scroller) {
          album.scroller.scrollTop = target;
        } else if (state.viewMode === "table") {
          els.tableWrap.scrollTop = state.savedTableScroll;
        }
      });
    }
  });

  store.on("pending", () => {
    renderStaticTexts();
    if (state.category === "pending" && store.tab === "gallery") {
      executeQuery(true);
      return;
    }
    for (const item of state.items) {
      item.isPending = store.isPending(item);
    }
    if (album) album.renderer.refresh();
    if (state.viewMode === "table") renderTable();
  });

  store.on("lang", () => {
    renderStaticTexts();
    if (album) {
      album.setLocale(toSweetLocale(getLocale()));
      album.renderer.refresh();
    }
    if (state.viewMode === "table") renderTable();
  });

  store.on("theme", () => {
    if (album) album.setTheme(resolveEffectiveTheme());
  });

  renderStaticTexts();
}
