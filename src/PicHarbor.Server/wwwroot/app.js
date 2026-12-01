(function () {
  const i18n = window.PicHarborI18n;
  const state = {
    tab: "gallery",
    backupSec: "iphone",
    syncSec: "google",
    settingsSec: "backup",
    libraries: [],
    settings: null,
    libraryId: "",
    category: "all",
    query: "",
    datePreset: "all",
    camera: "",
    sort: localStorage.getItem("picharbor-sort") || "captured",
    desc: true,
    viewMode: localStorage.getItem("picharbor-view") || "grid",
    thumbSize: Number(localStorage.getItem("picharbor-thumb")) || 156,
    page: 1,
    pageSize: 60,
    totalCount: 0,
    hasMore: false,
    items: [],
    cameras: [],
    selectMode: false,
    selected: new Set(),
    pending: loadPendingSet(),
    viewerOpen: false,
    viewerIndex: -1,
    livePlaying: false,
    tasks: new Map(),
    ws: null,
    wsConnected: false,
    gpAuthUrl: "",
    gpConnected: false,
    gpSubfolders: new Set()
  };

  let searchDebounce = null;
  let toastTimer = null;
  let longPressTimer = null;

  function $(id) { return document.getElementById(id); }

  function loadPendingSet() {
    try {
      const raw = JSON.parse(localStorage.getItem("picharbor-pending") || "[]");
      return new Set(Array.isArray(raw) ? raw : []);
    } catch (_) {
      return new Set();
    }
  }

  function savePendingSet() {
    try { localStorage.setItem("picharbor-pending", JSON.stringify(Array.from(state.pending))); } catch (_) {}
    $("pendingCountBadge").textContent = String(state.pending.size);
  }

  function showToast(msg) {
    const el = $("toast");
    el.textContent = msg;
    el.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove("show"), 2200);
  }

  function encodePathSegments(relPath) {
    return relPath.split("/").map(encodeURIComponent).join("/");
  }

  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[c]));
  }

  function formatBytes(bytes) {
    if (!bytes || bytes <= 0) return "0 B";
    const units = ["B", "KB", "MB", "GB", "TB"];
    let v = bytes;
    let u = 0;
    while (v >= 1024 && u < units.length - 1) { v /= 1024; u++; }
    return `${v >= 10 || u === 0 ? v.toFixed(0) : v.toFixed(1)} ${units[u]}`;
  }

  function resolveThumbPreset() {
    const px = state.thumbSize * (window.devicePixelRatio || 1);
    if (px <= 240) return "sm";
    if (px <= 480) return "md";
    return "lg";
  }

  async function apiFetch(url, options = {}) {
    const resp = await fetch(url, { credentials: "same-origin", ...options });
    if (resp.status === 401) {
      showLogin();
      const body = await resp.json().catch(() => null);
      throw { code: body?.error?.code || "AUTH_REQUIRED" };
    }
    if (!resp.ok) {
      const body = await resp.json().catch(() => null);
      throw { code: body?.error?.code || "UNKNOWN" };
    }
    return resp.json();
  }

  /* Theme */
  function getThemeSetting() {
    const saved = localStorage.getItem("picharbor-theme");
    return (saved === "light" || saved === "dark") ? saved : "system";
  }

  function applyTheme(mode) {
    if (mode === "light" || mode === "dark") {
      document.documentElement.setAttribute("data-theme", mode);
      try { localStorage.setItem("picharbor-theme", mode); } catch (_) {}
    } else {
      document.documentElement.removeAttribute("data-theme");
      try { localStorage.removeItem("picharbor-theme"); } catch (_) {}
    }
    $("themeSelect").value = getThemeSetting();
    refreshThemeIcon();
  }

  function isDarkActive() {
    const explicit = document.documentElement.getAttribute("data-theme");
    if (explicit === "dark") return true;
    if (explicit === "light") return false;
    return window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches;
  }

  function refreshThemeIcon() {
    $("themeIcon").textContent = isDarkActive() ? "☀" : "☾";
  }

  function toggleTheme() {
    applyTheme(isDarkActive() ? "light" : "dark");
  }

  /* Auth & First-Run Setup */
  function showLogin() {
    $("loginOverlay").classList.remove("hidden");
    $("setupForm").classList.add("hidden");
    $("loginForm").classList.remove("hidden");
    disconnectWs();
    $("loginPassword").focus();
  }

  function showSetup() {
    $("loginOverlay").classList.remove("hidden");
    $("loginForm").classList.add("hidden");
    $("setupForm").classList.remove("hidden");
    disconnectWs();
    $("setupPassword").focus();
  }

  function hideLogin() {
    $("loginOverlay").classList.add("hidden");
    $("loginError").textContent = "";
    $("loginPassword").value = "";
    $("setupError").textContent = "";
    $("setupPassword").value = "";
    $("setupPasswordConfirm").value = "";
  }

  async function checkSession() {
    const resp = await fetch("/api/auth/status", { credentials: "same-origin" });
    if (!resp.ok) { showLogin(); return; }
    const status = await resp.json();
    if (status.setupRequired) showSetup();
    else if (status.authenticated) { hideLogin(); await initWorkspace(); }
    else showLogin();
  }

  async function handleSetup(ev) {
    ev.preventDefault();
    $("setupError").textContent = "";
    const password = $("setupPassword").value;
    const confirm = $("setupPasswordConfirm").value;
    if (password.length < 8) { $("setupError").textContent = i18n.tError("PASSWORD_TOO_SHORT"); return; }
    if (password !== confirm) { $("setupError").textContent = i18n.tError("PASSWORD_MISMATCH"); return; }
    const resp = await fetch("/api/auth/setup", {
      method: "POST",
      credentials: "same-origin",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ password })
    });
    if (!resp.ok) {
      const body = await resp.json().catch(() => null);
      $("setupError").textContent = i18n.tError(body?.error?.code);
      return;
    }
    hideLogin();
    await initWorkspace();
  }

  async function handleLogin(ev) {
    ev.preventDefault();
    $("loginError").textContent = "";
    const password = $("loginPassword").value;
    const resp = await fetch("/api/auth/login", {
      method: "POST",
      credentials: "same-origin",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ password })
    });
    if (!resp.ok) {
      const body = await resp.json().catch(() => null);
      $("loginError").textContent = i18n.tError(body?.error?.code);
      return;
    }
    hideLogin();
    await initWorkspace();
  }

  async function handleLogout() {
    await fetch("/api/auth/logout", { method: "POST", credentials: "same-origin" });
    closeViewer(false);
    showLogin();
  }

  /* Navigation */
  function switchTab(tab) {
    state.tab = tab;
    document.querySelectorAll("[data-tab]").forEach((b) => b.classList.toggle("active", b.getAttribute("data-tab") === tab));
    document.querySelectorAll(".screen").forEach((s) => s.classList.toggle("active", s.id === `screen-${tab}`));
    document.querySelectorAll(".subnav-group").forEach((g) => g.classList.toggle("hidden", g.id !== `subnav-${tab}`));
    $("leftPane").classList.remove("open");

    if (tab === "backup") { loadSettings(); loadTasks(); }
    else if (tab === "sync") { loadGoogleStatus(); loadGoogleSubfolders(); updateGoogleEstimate(); }
    else if (tab === "settings") { loadSettings(); }
  }

  function switchSubpanel(group, value) {
    const attr = `data-${group}-sec`;
    document.querySelectorAll(`[${attr}]`).forEach((b) => b.classList.toggle("active", b.getAttribute(attr) === value));
    document.querySelectorAll(`[id^="${group}-sec-"]`).forEach((p) => p.classList.toggle("hidden", p.id !== `${group}-sec-${value}`));
    $("leftPane").classList.remove("open");
  }

  /* Workspace Boot */
  async function initWorkspace() {
    savePendingSet();
    applyThumbSize(state.thumbSize);
    $("sortSelect").value = state.sort;
    $("settingsDefaultSort").value = state.sort;
    $("settingsDefaultView").value = state.viewMode;
    refreshViewToggleButton();

    await loadSettings();
    await loadLibraries();
    await loadGallery(true);
    await loadTasks();
    connectWs();
  }

  async function loadSettings() {
    try {
      state.settings = await apiFetch("/api/settings");
      renderStorageOverview();
      renderSettingsRoots();
      $("infoBindMode").textContent = state.settings.bindMode || "—";
      $("infoPort").textContent = String(state.settings.port || "—");
      $("infoVersion").textContent = state.settings.version || "—";
    } catch (_) {}
  }

  async function loadLibraries() {
    const data = await apiFetch("/api/libraries");
    state.libraries = data.libraries || [];
    if (!state.libraryId || !state.libraries.some((l) => l.id === state.libraryId)) {
      const primary = state.libraries.find((l) => l.isPrimary) || state.libraries[0];
      state.libraryId = primary ? primary.id : "";
    }
    renderLibrarySelector();
    renderStorageOverview();
  }

  function renderLibrarySelector() {
    const sel = $("galleryLibrarySelect");
    sel.innerHTML = "";
    state.libraries.forEach((lib) => {
      const opt = document.createElement("option");
      opt.value = lib.id;
      opt.textContent = lib.isPrimary ? `${lib.name} ★` : lib.name;
      sel.appendChild(opt);
    });
    sel.value = state.libraryId;
    const active = state.libraries.find((l) => l.id === state.libraryId);
    $("sbLibrary").textContent = active ? active.name : "—";
  }

  function renderStorageOverview() {
    const roots = state.settings?.roots || state.libraries || [];
    const primary = roots.find((r) => r.isPrimary) || roots[0];
    if (!primary) {
      $("ovArchivePath").textContent = "—";
      $("ovArchivedCount").textContent = "—";
      $("ovFreeSpace").textContent = "—";
      $("ovArchiveStatus").textContent = "—";
      return;
    }
    $("ovArchivePath").textContent = primary.rootPath || "—";
    $("ovArchivedCount").textContent = i18n.t("StatusItems", state.totalCount);
    $("ovFreeSpace").textContent = primary.totalBytes > 0
      ? `${formatBytes(primary.availableFreeBytes)} / ${formatBytes(primary.totalBytes)}`
      : "—";
    $("ovArchiveStatus").textContent = primary.hasArchive ? i18n.t("RootHasArchive") : i18n.t("RootEmpty");
  }

  function renderSettingsRoots() {
    const tbody = $("settingsRootsBody");
    tbody.innerHTML = "";
    const roots = state.settings?.roots || [];
    roots.forEach((r) => {
      const tr = document.createElement("tr");
      const space = r.totalBytes > 0 ? `${formatBytes(r.availableFreeBytes)} / ${formatBytes(r.totalBytes)}` : "—";
      const badges = [];
      if (r.isPrimary) badges.push(`<span class="st-tag ok">${escapeHtml(i18n.t("BadgePrimary"))}</span>`);
      if (r.hasArchive) badges.push(`<span class="st-tag idle">${escapeHtml(i18n.t("RootHasArchive"))}</span>`);
      tr.innerHTML = `
        <td>${escapeHtml(r.name)}</td>
        <td class="mono">${escapeHtml(r.rootPath)}</td>
        <td>${escapeHtml(space)}</td>
        <td>${badges.join(" ") || "—"}</td>
        <td></td>`;
      const actionTd = tr.lastElementChild;
      if (!r.isPrimary) {
        actionTd.appendChild(makeBtn(i18n.t("BtnSetPrimary"), async () => {
          try {
            await apiFetch("/api/settings/primary-root", {
              method: "POST",
              headers: { "Content-Type": "application/json" },
              body: JSON.stringify({ rootId: r.id })
            });
            await loadSettings();
            await loadLibraries();
            showToast(i18n.t("ToastSaved"));
          } catch (err) { showToast(i18n.tError(err.code)); }
        }));
      }
      if (r.isUserAdded) {
        actionTd.appendChild(makeBtn(i18n.t("BtnRemove"), async () => {
          try {
            await apiFetch(`/api/settings/roots/${encodeURIComponent(r.id)}`, { method: "DELETE" });
            await loadSettings();
            await loadLibraries();
            showToast(i18n.t("ToastSaved"));
          } catch (err) { showToast(i18n.tError(err.code)); }
        }, "danger"));
      }
      tbody.appendChild(tr);
    });
  }

  /* Gallery & Year Scrubber */
  function computeDateBounds() {
    const now = new Date();
    const pad = (n) => String(n).padStart(2, "0");
    const fmt = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
    if (state.datePreset === "thisYear") return { from: `${now.getFullYear()}-01-01`, to: fmt(now) };
    if (state.datePreset === "last90") { const d = new Date(now); d.setDate(d.getDate() - 90); return { from: fmt(d), to: fmt(now) }; }
    if (state.datePreset === "last30") { const d = new Date(now); d.setDate(d.getDate() - 30); return { from: fmt(d), to: fmt(now) }; }
    return { from: "", to: "" };
  }

  async function loadGallery(reset) {
    if (!state.libraryId) { renderGallery(); return; }
    if (state.category === "pending") {
      renderPendingView();
      return;
    }
    if (reset) {
      state.page = 1;
      state.items = [];
      state.selected.clear();
    }
    const { from, to } = computeDateBounds();
    const params = new URLSearchParams({
      page: String(state.page),
      pageSize: String(state.pageSize),
      sort: state.sort,
      desc: String(state.desc),
      category: state.category
    });
    if (state.query) params.set("q", state.query);
    if (state.camera) params.set("camera", state.camera);
    if (from) params.set("from", from);
    if (to) params.set("to", to);

    const endpoint = (state.query || state.camera || from || to) ? "search" : "gallery";
    try {
      const data = await apiFetch(`/api/libraries/${encodeURIComponent(state.libraryId)}/${endpoint}?${params}`);
      state.totalCount = data.totalCount || 0;
      state.hasMore = Boolean(data.hasMore);
      state.cameras = data.cameraModels || [];
      state.items = reset ? (data.items || []) : state.items.concat(data.items || []);
    } catch (_) {
      state.totalCount = 0;
      state.hasMore = false;
      state.items = [];
    }

    renderCameraOptions();
    renderGallery();
    renderStorageOverview();
    renderStatusBar();
  }

  function renderCameraOptions() {
    const sel = $("cameraSelect");
    const prev = state.camera;
    sel.innerHTML = "";
    const allOpt = document.createElement("option");
    allOpt.value = "";
    allOpt.textContent = i18n.t("CameraAllModels");
    sel.appendChild(allOpt);
    state.cameras.forEach((c) => {
      const opt = document.createElement("option");
      opt.value = c;
      opt.textContent = c;
      sel.appendChild(opt);
    });
    sel.value = prev;
  }

  function renderPendingView() {
    const wall = $("photoWall");
    wall.innerHTML = "";
    $("yearScrubber").innerHTML = "";
    $("loadMoreWrap").classList.add("hidden");
    const list = Array.from(state.pending);
    if (list.length === 0) {
      const empty = document.createElement("div");
      empty.className = "empty-msg";
      empty.textContent = i18n.t("EmptyPendingList");
      wall.appendChild(empty);
      return;
    }

    const head = document.createElement("div");
    head.className = "date-header";
    head.innerHTML = `<span>${escapeHtml(i18n.t("FilterPendingList"))} (${list.length})</span>`;
    head.appendChild(makeBtn(i18n.t("BtnClearPending"), () => {
      state.pending.clear();
      savePendingSet();
      renderPendingView();
    }, "danger"));
    wall.appendChild(head);

    const table = document.createElement("table");
    table.className = "data-grid";
    table.innerHTML = `<thead><tr><th>${escapeHtml(i18n.t("PropPath"))}</th><th>${escapeHtml(i18n.t("TaskColActions"))}</th></tr></thead><tbody></tbody>`;
    const tbody = table.querySelector("tbody");
    list.forEach((rel) => {
      const tr = document.createElement("tr");
      tr.innerHTML = `<td class="mono">${escapeHtml(rel)}</td><td></td>`;
      tr.lastElementChild.appendChild(makeBtn(i18n.t("BtnRemove"), () => {
        state.pending.delete(rel);
        savePendingSet();
        renderPendingView();
      }));
      tbody.appendChild(tr);
    });
    wall.appendChild(table);
  }

  function renderGallery() {
    const wall = $("photoWall");
    wall.innerHTML = "";
    $("loadMoreWrap").classList.toggle("hidden", !state.hasMore);
    updateSelectionStrip();

    if (state.items.length === 0) {
      $("yearScrubber").innerHTML = "";
      const empty = document.createElement("div");
      empty.className = "empty-msg";
      empty.textContent = i18n.t("EmptyGallery");
      wall.appendChild(empty);
      return;
    }

    if (state.viewMode === "list") {
      renderGalleryList(wall);
      renderYearScrubber([]);
      return;
    }

    const groups = new Map();
    const yearFirstGroupId = new Map();
    state.items.forEach((item, index) => {
      const key = item.capturedAt ? String(item.capturedAt).slice(0, 10) : i18n.t("Undated");
      if (!groups.has(key)) groups.set(key, []);
      groups.get(key).push({ item, index });
      const yr = item.capturedAt ? String(item.capturedAt).slice(0, 4) : "";
      if (yr && !yearFirstGroupId.has(yr)) yearFirstGroupId.set(yr, `grp-${key}`);
    });

    const preset = resolveThumbPreset();
    const lib = encodeURIComponent(state.libraryId);

    groups.forEach((entries, dateKey) => {
      const sec = document.createElement("section");
      sec.className = "date-group";
      sec.id = `grp-${dateKey}`;
      sec.innerHTML = `<div class="date-header"><span>${escapeHtml(dateKey)}</span><span class="date-count">${entries.length}</span></div>`;
      const grid = document.createElement("div");
      grid.className = "photo-grid";
      grid.style.setProperty("--thumb-min", `${state.thumbSize}px`);

      entries.forEach(({ item, index }) => {
        const tile = document.createElement("div");
        tile.className = "photo-tile" + (state.selected.has(item.relativePath) ? " selected" : "");
        tile.dataset.itemIndex = String(index);
        tile.dataset.relPath = item.relativePath;

        const thumbWrap = document.createElement("div");
        thumbWrap.className = "tile-thumb";

        if (item.mediaType === "video") {
          const badge = document.createElement("div");
          badge.className = "tile-video-badge";
          badge.textContent = "▶";
          thumbWrap.appendChild(badge);
        } else {
          const img = document.createElement("img");
          img.loading = "lazy";
          img.alt = item.fileName;
          img.src = `/api/libraries/${lib}/thumbnails/${encodePathSegments(item.relativePath)}?size=${preset}`;
          img.onerror = () => {
            img.remove();
            const fb = document.createElement("div");
            fb.className = "tile-fallback";
            fb.textContent = i18n.t("ThumbUnsupported");
            thumbWrap.appendChild(fb);
          };
          thumbWrap.appendChild(img);
        }

        if (item.isLivePhoto && item.liveVideo) {
          const livePill = document.createElement("span");
          livePill.className = "tile-live-pill";
          livePill.textContent = i18n.t("BadgeLive");
          thumbWrap.appendChild(livePill);
        }

        const chk = document.createElement("button");
        chk.type = "button";
        chk.className = "tile-check";
        chk.textContent = state.selected.has(item.relativePath) ? "✓" : "";
        chk.addEventListener("click", (ev) => {
          ev.stopPropagation();
          toggleSelection(item.relativePath);
        });
        thumbWrap.appendChild(chk);

        const cap = document.createElement("div");
        cap.className = "tile-caption";
        cap.textContent = item.fileName;

        tile.appendChild(thumbWrap);
        tile.appendChild(cap);
        tile.addEventListener("click", () => {
          if (state.selectMode) toggleSelection(item.relativePath);
          else openViewer(index);
        });
        grid.appendChild(tile);
      });

      sec.appendChild(grid);
      wall.appendChild(sec);
    });

    renderYearScrubber(Array.from(yearFirstGroupId.entries()));
  }

  function renderGalleryList(wall) {
    const table = document.createElement("table");
    table.className = "data-grid";
    table.innerHTML = `<thead><tr>
      <th>${escapeHtml(i18n.t("PropFileName"))}</th>
      <th>${escapeHtml(i18n.t("PropCapturedAt"))}</th>
      <th>${escapeHtml(i18n.t("PropSize"))}</th>
      <th>${escapeHtml(i18n.t("PropCamera"))}</th>
      <th>${escapeHtml(i18n.t("PropType"))}</th>
    </tr></thead><tbody></tbody>`;
    const tbody = table.querySelector("tbody");
    state.items.forEach((item, index) => {
      const tr = document.createElement("tr");
      tr.dataset.itemIndex = String(index);
      tr.style.cursor = "pointer";
      tr.innerHTML = `
        <td class="mono">${escapeHtml(item.fileName)}</td>
        <td class="mono">${escapeHtml(item.capturedAt ? String(item.capturedAt).replace("T", " ").slice(0, 19) : "—")}</td>
        <td>${escapeHtml(item.sizeText || "—")}</td>
        <td>${escapeHtml(item.cameraModel || "—")}</td>
        <td>${escapeHtml(item.isLivePhoto ? i18n.t("BadgeLive") : item.mediaType)}</td>`;
      tr.addEventListener("click", () => {
        if (state.selectMode) toggleSelection(item.relativePath);
        else openViewer(index);
      });
      tbody.appendChild(tr);
    });
    wall.appendChild(table);
  }

  function renderYearScrubber(yearEntries) {
    const scrubber = $("yearScrubber");
    scrubber.innerHTML = "";
    yearEntries.forEach(([year, groupId]) => {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "year-btn";
      btn.textContent = year;
      btn.addEventListener("click", () => {
        const el = document.getElementById(groupId);
        if (el) el.scrollIntoView({ behavior: "smooth", block: "start" });
      });
      scrubber.appendChild(btn);
    });
  }

  function toggleSelection(relPath) {
    if (state.selected.has(relPath)) state.selected.delete(relPath);
    else state.selected.add(relPath);
    renderGallery();
  }

  function updateSelectionStrip() {
    const show = state.selectMode || state.selected.size > 0;
    $("selectionStrip").classList.toggle("hidden", !show);
    $("btnSelectMode").classList.toggle("active", state.selectMode);
    $("selCountText").textContent = i18n.t("SelectedCount", state.selected.size);
  }

  function applyThumbSize(size) {
    state.thumbSize = Number(size) || 156;
    try { localStorage.setItem("picharbor-thumb", String(state.thumbSize)); } catch (_) {}
    $("thumbSizeSlider").value = String(state.thumbSize);
    $("settingsThumbSlider").value = String(state.thumbSize);
    document.querySelectorAll(".photo-grid").forEach((g) => g.style.setProperty("--thumb-min", `${state.thumbSize}px`));
  }

  function refreshViewToggleButton() {
    $("viewModeToggle").textContent = state.viewMode === "grid" ? i18n.t("ViewModeList") : i18n.t("ViewModeGrid");
  }

  /* Viewer Overlay & Live Photo Playback */
  function stopLivePlayback() {
    state.livePlaying = false;
    const liveVid = $("vLiveVideo");
    liveVid.pause();
    liveVid.currentTime = 0;
    liveVid.classList.add("hidden");
    $("vMainImg").classList.remove("hidden");
    $("vLiveBadge").classList.remove("playing");
  }

  function startLivePlayback() {
    const item = state.items[state.viewerIndex];
    if (!item || !item.liveVideo) return;
    state.livePlaying = true;
    const liveVid = $("vLiveVideo");
    if (liveVid.dataset.src !== item.liveVideo.streamUrl) {
      liveVid.src = item.liveVideo.streamUrl;
      liveVid.dataset.src = item.liveVideo.streamUrl;
    }
    $("vMainImg").classList.add("hidden");
    liveVid.classList.remove("hidden");
    $("vLiveBadge").classList.add("playing");
    liveVid.currentTime = 0;
    liveVid.play().catch(() => stopLivePlayback());
  }

  async function openViewer(index) {
    if (index < 0 || index >= state.items.length) return;
    state.viewerIndex = index;
    state.viewerOpen = true;
    $("viewerOverlay").classList.remove("hidden");

    const item = state.items[index];
    const lib = encodeURIComponent(state.libraryId);
    const encPath = encodePathSegments(item.relativePath);
    const img = $("vMainImg");
    const vid = $("vMainVideo");
    const liveVid = $("vLiveVideo");
    const liveBadge = $("vLiveBadge");

    stopLivePlayback();
    vid.pause();
    vid.removeAttribute("src");
    liveVid.removeAttribute("src");
    liveVid.dataset.src = "";

    if (item.mediaType === "video") {
      img.classList.add("hidden");
      liveBadge.classList.add("hidden");
      vid.classList.remove("hidden");
      vid.src = `/api/libraries/${lib}/stream/${encPath}`;
    } else {
      vid.classList.add("hidden");
      img.classList.remove("hidden");
      const ext = item.fileName.toLowerCase();
      const useThumb = ext.endsWith(".heic") || ext.endsWith(".heif");
      img.src = useThumb
        ? `/api/libraries/${lib}/thumbnails/${encPath}?size=lg`
        : `/api/libraries/${lib}/files/${encPath}`;
      img.alt = item.fileName;
      img.onload = () => {
        $("vDimensions").textContent = `${img.naturalWidth} × ${img.naturalHeight}`;
      };
      liveBadge.classList.toggle("hidden", !(item.isLivePhoto && item.liveVideo));
    }

    $("vIndexText").textContent = `${index + 1} / ${state.items.length}`;
    $("vMediaTypeTag").textContent = item.isLivePhoto ? i18n.t("BadgeLive") : item.mediaType;
    $("vFilename").textContent = item.fileName;
    $("vTime").textContent = item.capturedAt ? String(item.capturedAt).replace("T", " ").slice(0, 19) : "—";
    $("vSize").textContent = item.sizeText || "—";
    $("vDimensions").textContent = "—";
    $("vPath").textContent = item.relativePath;
    $("vOnline").textContent = item.isOffline ? i18n.t("StatusOffline") : i18n.t("StatusOnline");
    $("vCamera").textContent = item.cameraModel || "—";
    $("vCoords").textContent = item.gpsCoordinates || "—";

    renderFilmstrip();

    try {
      const detail = await apiFetch(`/api/libraries/${lib}/items/${encPath}`);
      if (state.viewerIndex === index) {
        $("vCamera").textContent = [detail.cameraMake, detail.cameraModel].filter(Boolean).join(" ") || "—";
        $("vCoords").textContent = (detail.gpsLatitude != null && detail.gpsLongitude != null)
          ? `${Number(detail.gpsLatitude).toFixed(5)}, ${Number(detail.gpsLongitude).toFixed(5)}`
          : "—";
        if (detail.liveVideo && !item.liveVideo) {
          item.liveVideo = detail.liveVideo;
          item.isLivePhoto = true;
          liveBadge.classList.remove("hidden");
        }
      }
    } catch (_) {}
  }

  function closeViewer(scrollToCurrent = true) {
    if (!state.viewerOpen) return;
    stopLivePlayback();
    $("vMainVideo").pause();
    $("viewerOverlay").classList.add("hidden");
    state.viewerOpen = false;

    if (scrollToCurrent && state.viewerIndex >= 0) {
      const tile = document.querySelector(`[data-item-index="${state.viewerIndex}"]`);
      if (tile) {
        tile.scrollIntoView({ block: "nearest", behavior: "smooth" });
        tile.classList.add("tile-highlight");
        setTimeout(() => tile.classList.remove("tile-highlight"), 1200);
      }
    }
  }

  function renderFilmstrip() {
    const strip = $("vFilmstrip");
    strip.innerHTML = "";
    const lib = encodeURIComponent(state.libraryId);
    const start = Math.max(0, state.viewerIndex - 6);
    const end = Math.min(state.items.length, state.viewerIndex + 7);
    for (let i = start; i < end; i++) {
      const it = state.items[i];
      const b = document.createElement("button");
      b.type = "button";
      b.className = "film-item" + (i === state.viewerIndex ? " active" : "");
      if (it.mediaType === "video") {
        b.textContent = "▶";
      } else {
        const img = document.createElement("img");
        img.src = `/api/libraries/${lib}/thumbnails/${encodePathSegments(it.relativePath)}?size=sm`;
        img.alt = it.fileName;
        b.appendChild(img);
      }
      b.addEventListener("click", () => openViewer(i));
      strip.appendChild(b);
    }
  }

  /* Google Photos Cloud Sync */
  function refreshBookmarklet() {
    const link = $("gpBookmarkletLink");
    if (!link) return;
    const copiedMsg = JSON.stringify(i18n.t("BookmarkletCopied"));
    const promptMsg = JSON.stringify(i18n.t("BookmarkletPrompt"));
    const httpOnlyMsg = JSON.stringify(i18n.t("BookmarkletHttpOnly"));
    const code = `(function(){var m=document.cookie.match(/(?:^|;\\s*)oauth_token=([^;]+)/)||location.href.match(/[?&#]oauth_token=([^&]+)/);if(!m){alert(${httpOnlyMsg});return;}var v=decodeURIComponent(m[1]);if(navigator.clipboard&&navigator.clipboard.writeText){navigator.clipboard.writeText(v).then(function(){alert(${copiedMsg});},function(){prompt(${promptMsg},v);});}else{prompt(${promptMsg},v);}})();`;
    link.setAttribute("href", "javascript:" + code);
  }

  async function loadGoogleStatus() {
    try {
      const st = await apiFetch("/api/google-photos/auth/status");
      state.gpAuthUrl = st.authUrl || "";
      state.gpConnected = Boolean(st.connected);
      $("gpConnBadge").className = "st-tag " + (st.connected ? "ok" : "idle");
      $("gpConnBadge").textContent = st.connected ? i18n.t("StatusConnected") : i18n.t("StatusDisconnected");
      $("gpAccountEmail").textContent = st.email || "—";
      $("gpLogoutBtn").classList.toggle("hidden", !st.connected);
      $("gpProxyInput").value = st.proxy || "";
    } catch (_) {}
  }

  async function loadGoogleSubfolders() {
    try {
      const data = await apiFetch(`/api/google-photos/subfolders?libraryId=${encodeURIComponent(state.libraryId)}`);
      const box = $("gpSubfolderTree");
      box.innerHTML = "";
      state.gpSubfolders.clear();
      const renderNodes = (nodes, depth) => {
        nodes.forEach((n) => {
          const row = document.createElement("label");
          row.className = "sf-item";
          row.style.paddingLeft = `${depth * 14}px`;
          const cb = document.createElement("input");
          cb.type = "checkbox";
          cb.value = n.relativePath;
          cb.addEventListener("change", () => {
            if (cb.checked) state.gpSubfolders.add(n.relativePath);
            else state.gpSubfolders.delete(n.relativePath);
            updateGoogleEstimate();
          });
          row.appendChild(cb);
          row.appendChild(document.createTextNode(n.name));
          box.appendChild(row);
          if (n.children && n.children.length > 0) renderNodes(n.children, depth + 1);
        });
      };
      renderNodes(data.subfolders || [], 0);
    } catch (_) {}
  }

  function getSelectedRadio(name) {
    const el = document.querySelector(`input[name="${name}"]:checked`);
    return el ? el.value : "";
  }

  async function updateGoogleEstimate() {
    const strategy = getSelectedRadio("gpStrategy") || "all";
    const body = {
      libraryId: state.libraryId || null,
      scopeMode: strategy,
      selectedSubfolders: Array.from(state.gpSubfolders),
      dateFrom: $("gpDateFrom").value ? `${$("gpDateFrom").value}T00:00:00Z` : null,
      dateTo: $("gpDateTo").value ? `${$("gpDateTo").value}T23:59:59Z` : null,
      customTargetPath: strategy === "custom" ? $("gpCustomPath").value.trim() : null,
      targetRelativePaths: strategy === "manual" ? Array.from(state.pending) : null
    };
    try {
      const est = await apiFetch("/api/google-photos/estimate", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body)
      });
      $("gpEstimateLine").textContent = i18n.t("GoogleEstimateFormat", est.totalFiles, formatBytes(est.totalBytes));
    } catch (_) {
      $("gpEstimateLine").textContent = "—";
    }
  }

  /* Tasks & WebSocket */
  async function loadTasks() {
    try {
      const data = await apiFetch("/api/tasks");
      state.tasks.clear();
      (data.tasks || []).forEach((t) => state.tasks.set(t.taskId, t));
      renderTasks();
    } catch (_) {}
  }

  function connectWs() {
    if (state.ws && (state.ws.readyState === WebSocket.OPEN || state.ws.readyState === WebSocket.CONNECTING)) return;
    const proto = location.protocol === "https:" ? "wss:" : "ws:";
    const ws = new WebSocket(`${proto}//${location.host}/api/ws/progress`);
    state.ws = ws;
    ws.onopen = () => { state.wsConnected = true; renderStatusBar(); };
    ws.onclose = () => { state.wsConnected = false; renderStatusBar(); };
    ws.onmessage = (ev) => {
      try {
        const msg = JSON.parse(ev.data);
        if (msg && msg.type === "task.progress" && msg.taskId) {
          const prev = state.tasks.get(msg.taskId) || {};
          state.tasks.set(msg.taskId, { ...prev, ...msg });
          renderTasks();
        }
      } catch (_) {}
    };
  }

  function disconnectWs() {
    if (state.ws) { state.ws.close(); state.ws = null; }
    state.wsConnected = false;
    renderStatusBar();
  }

  function taskKindLabel(kind) {
    if (kind === "GooglePhotosSync") return i18n.t("TaskKindGooglePhotosSync");
    if (kind === "IPhoneBackup") return i18n.t("TaskKindIPhoneBackup");
    return i18n.t("TaskKindAndroidBackup");
  }

  function taskStateLabel(s) {
    const map = {
      Queued: "TaskStateQueued", Running: "TaskStateRunning", Paused: "TaskPaused",
      Completed: "TaskStateEnded", Cancelled: "TaskStateCancelled", Failed: "TaskStateFailed"
    };
    return i18n.t(map[s] || "TaskStateEnded");
  }

  function renderTasks() {
    const all = Array.from(state.tasks.values());
    const active = all.find((t) => t.state === "Running" || t.state === "Paused" || t.state === "Queued");
    const controls = $("activeTaskControls");
    const body = $("activeTaskBody");
    controls.innerHTML = "";
    body.innerHTML = "";

    if (!active) {
      $("activeTaskTitle").textContent = i18n.t("TaskActiveTitle");
      body.textContent = i18n.t("TaskNoActive");
    } else {
      $("activeTaskTitle").textContent = `${taskKindLabel(active.kind)} · ${active.libraryId || ""}`;
      const tag = document.createElement("span");
      tag.className = "st-tag " + (active.state === "Paused" ? "warn" : "run");
      tag.textContent = taskStateLabel(active.state);
      controls.appendChild(tag);

      if (active.state === "Running") controls.appendChild(makeBtn(i18n.t("BtnPause"), () => postTaskAction(active.taskId, "pause")));
      else if (active.state === "Paused") controls.appendChild(makeBtn(i18n.t("BtnResume"), () => postTaskAction(active.taskId, "resume")));
      controls.appendChild(makeBtn(i18n.t("BtnCancel"), () => postTaskAction(active.taskId, "cancel"), "danger"));

      const pct = active.plannedCount > 0 ? Math.min(100, Math.round((active.completedCount / active.plannedCount) * 100)) : 0;
      body.innerHTML = `
        <div class="running-metrics">
          <span><b>${active.completedCount} / ${active.plannedCount}</b></span>
          <span>${escapeHtml(i18n.t("TaskCopied"))}: <b>${active.copiedCount}</b></span>
          <span>${escapeHtml(i18n.t("TaskSkipped"))}: <b>${active.skippedCount}</b></span>
          <span>${escapeHtml(i18n.t("TaskFailed"))}: <b>${active.failedCount}</b></span>
          <span class="mono">${escapeHtml(active.currentItem || "")}</span>
        </div>
        <div class="win-progress">
          <div class="win-progress-fill" style="width:${pct}%"></div>
          <div class="win-progress-label">${pct}%</div>
        </div>`;
    }

    const tbody = $("taskHistoryBody");
    tbody.innerHTML = "";
    all.forEach((t) => {
      const tr = document.createElement("tr");
      const pct = t.plannedCount > 0 ? `${Math.round((t.completedCount / t.plannedCount) * 100)}%` : "—";
      const result = `${t.copiedCount} / ${t.skippedCount} / ${t.failedCount}`;
      const started = t.startedAt ? String(t.startedAt).replace("T", " ").slice(0, 19) : "—";
      tr.innerHTML = `
        <td>${escapeHtml(taskKindLabel(t.kind))}</td>
        <td>${escapeHtml(t.libraryId || "—")}</td>
        <td><span class="st-tag ${t.state === "Completed" ? "ok" : t.state === "Running" ? "run" : t.state === "Paused" ? "warn" : "idle"}">${escapeHtml(taskStateLabel(t.state))}</span></td>
        <td>${escapeHtml(pct)}</td>
        <td>${escapeHtml(result)}</td>
        <td class="mono">${escapeHtml(started)}</td>
        <td></td>`;
      const actionTd = tr.lastElementChild;
      if (t.state === "Running") {
        actionTd.appendChild(makeBtn(i18n.t("BtnPause"), () => postTaskAction(t.taskId, "pause")));
        actionTd.appendChild(makeBtn(i18n.t("BtnCancel"), () => postTaskAction(t.taskId, "cancel"), "danger"));
      } else if (t.state === "Paused") {
        actionTd.appendChild(makeBtn(i18n.t("BtnResume"), () => postTaskAction(t.taskId, "resume")));
        actionTd.appendChild(makeBtn(i18n.t("BtnCancel"), () => postTaskAction(t.taskId, "cancel"), "danger"));
      }
      tbody.appendChild(tr);
    });
  }

  function makeBtn(label, onClick, extraClass = "") {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "tool-btn" + (extraClass ? " " + extraClass : "");
    btn.textContent = label;
    btn.addEventListener("click", onClick);
    return btn;
  }

  async function postTaskAction(taskId, action) {
    try {
      const updated = await apiFetch(`/api/tasks/${encodeURIComponent(taskId)}/${action}`, { method: "POST" });
      state.tasks.set(updated.taskId, updated);
      renderTasks();
    } catch (err) {
      showToast(i18n.tError(err.code));
    }
  }

  function renderStatusBar() {
    $("sbCount").textContent = i18n.t("StatusItems", state.totalCount);
    const wsText = state.wsConnected ? i18n.t("WsConnected") : i18n.t("WsDisconnected");
    $("sbWs").textContent = wsText;
    $("wsStatusLabel").textContent = wsText;
    $("sortDirBtn").textContent = state.desc ? i18n.t("SortDescending") : i18n.t("SortAscending");
  }

  /* Wiring */
  async function boot() {
    const defaultLang = i18n.detectDefaultLocale();
    await i18n.loadLocale(defaultLang);
    $("langSelect").value = i18n.getLocale();
    $("themeSelect").value = getThemeSetting();
    refreshThemeIcon();
    refreshBookmarklet();
    renderStatusBar();

    $("sidebarToggleBtn").addEventListener("click", () => $("leftPane").classList.toggle("open"));
    $("themeToggleBtn").addEventListener("click", toggleTheme);
    $("themeSelect").addEventListener("change", (ev) => applyTheme(ev.target.value));
    $("logoutBtn").addEventListener("click", handleLogout);
    $("settingsLogoutBtn").addEventListener("click", handleLogout);
    $("loginForm").addEventListener("submit", handleLogin);
    $("setupForm").addEventListener("submit", handleSetup);

    $("langSelect").addEventListener("change", async (ev) => {
      await i18n.loadLocale(ev.target.value);
      refreshThemeIcon();
      refreshBookmarklet();
      refreshViewToggleButton();
      renderCameraOptions();
      renderGallery();
      renderTasks();
      renderSettingsRoots();
      renderStorageOverview();
      renderStatusBar();
    });

    document.querySelectorAll("[data-tab]").forEach((el) => {
      el.addEventListener("click", () => switchTab(el.getAttribute("data-tab")));
    });
    document.querySelectorAll("[data-backup-sec]").forEach((el) => {
      el.addEventListener("click", () => { state.backupSec = el.getAttribute("data-backup-sec"); switchSubpanel("backup", state.backupSec); });
    });
    document.querySelectorAll("[data-sync-sec]").forEach((el) => {
      el.addEventListener("click", () => { state.syncSec = el.getAttribute("data-sync-sec"); switchSubpanel("sync", state.syncSec); });
    });
    document.querySelectorAll("[data-settings-sec]").forEach((el) => {
      el.addEventListener("click", () => { state.settingsSec = el.getAttribute("data-settings-sec"); switchSubpanel("settings", state.settingsSec); });
    });

    $("goSettingsBackupBtn").addEventListener("click", () => {
      switchTab("settings");
      switchSubpanel("settings", "backup");
    });

    /* Gallery wiring */
    $("galleryLibrarySelect").addEventListener("change", (ev) => {
      state.libraryId = ev.target.value;
      const active = state.libraries.find((l) => l.id === state.libraryId);
      $("sbLibrary").textContent = active ? active.name : "—";
      loadGallery(true);
    });

    document.querySelectorAll("[data-category]").forEach((el) => {
      el.addEventListener("click", () => {
        state.category = el.getAttribute("data-category");
        document.querySelectorAll("[data-category]").forEach((b) => b.classList.toggle("active", b === el));
        $("leftPane").classList.remove("open");
        loadGallery(true);
      });
    });

    $("searchInput").addEventListener("input", (ev) => {
      state.query = ev.target.value.trim();
      clearTimeout(searchDebounce);
      searchDebounce = setTimeout(() => loadGallery(true), 250);
    });

    $("datePresetSelect").addEventListener("change", (ev) => { state.datePreset = ev.target.value; loadGallery(true); });
    $("cameraSelect").addEventListener("change", (ev) => { state.camera = ev.target.value; loadGallery(true); });
    $("sortSelect").addEventListener("change", (ev) => {
      state.sort = ev.target.value;
      try { localStorage.setItem("picharbor-sort", state.sort); } catch (_) {}
      $("settingsDefaultSort").value = state.sort;
      loadGallery(true);
    });
    $("sortDirBtn").addEventListener("click", () => { state.desc = !state.desc; renderStatusBar(); loadGallery(true); });
    $("viewModeToggle").addEventListener("click", () => {
      state.viewMode = state.viewMode === "grid" ? "list" : "grid";
      try { localStorage.setItem("picharbor-view", state.viewMode); } catch (_) {}
      $("settingsDefaultView").value = state.viewMode;
      refreshViewToggleButton();
      renderGallery();
    });

    $("resetFilterBtn").addEventListener("click", () => {
      state.query = "";
      state.datePreset = "all";
      state.camera = "";
      state.category = "all";
      state.sort = "captured";
      state.desc = true;
      $("searchInput").value = "";
      $("datePresetSelect").value = "all";
      $("sortSelect").value = "captured";
      document.querySelectorAll("[data-category]").forEach((b) => b.classList.toggle("active", b.getAttribute("data-category") === "all"));
      loadGallery(true);
    });

    $("btnSelectMode").addEventListener("click", () => { state.selectMode = !state.selectMode; updateSelectionStrip(); });
    $("btnSelectAll").addEventListener("click", () => { state.items.forEach((it) => state.selected.add(it.relativePath)); renderGallery(); });
    $("btnInvertSel").addEventListener("click", () => {
      state.items.forEach((it) => {
        if (state.selected.has(it.relativePath)) state.selected.delete(it.relativePath);
        else state.selected.add(it.relativePath);
      });
      renderGallery();
    });
    $("btnRefresh").addEventListener("click", async () => { await loadGallery(true); showToast(i18n.t("ToastRefreshed")); });
    $("thumbSizeSlider").addEventListener("input", (ev) => applyThumbSize(ev.target.value));
    $("settingsThumbSlider").addEventListener("input", (ev) => applyThumbSize(ev.target.value));
    $("settingsDefaultSort").addEventListener("change", (ev) => {
      state.sort = ev.target.value;
      try { localStorage.setItem("picharbor-sort", state.sort); } catch (_) {}
      $("sortSelect").value = state.sort;
    });
    $("settingsDefaultView").addEventListener("change", (ev) => {
      state.viewMode = ev.target.value;
      try { localStorage.setItem("picharbor-view", state.viewMode); } catch (_) {}
      refreshViewToggleButton();
    });

    $("msAddPending").addEventListener("click", () => {
      state.selected.forEach((rel) => state.pending.add(rel));
      savePendingSet();
      showToast(i18n.t("ToastAddedPending", state.selected.size));
    });
    $("msClear").addEventListener("click", () => { state.selected.clear(); renderGallery(); });
    $("msDownload").addEventListener("click", () => {
      const lib = encodeURIComponent(state.libraryId);
      state.selected.forEach((rel) => window.open(`/api/libraries/${lib}/files/${encodePathSegments(rel)}`, "_blank", "noopener"));
    });
    $("loadMoreBtn").addEventListener("click", () => { state.page += 1; loadGallery(false); });

    /* Viewer Overlay & Live Photo wiring */
    $("vCloseBtn").addEventListener("click", () => closeViewer(true));
    $("vPrev").addEventListener("click", () => openViewer(state.viewerIndex - 1));
    $("vPrevStage").addEventListener("click", () => openViewer(state.viewerIndex - 1));
    $("vNext").addEventListener("click", () => openViewer(state.viewerIndex + 1));
    $("vNextStage").addEventListener("click", () => openViewer(state.viewerIndex + 1));
    $("vDownloadBtn").addEventListener("click", () => {
      const item = state.items[state.viewerIndex];
      if (!item) return;
      window.open(`/api/libraries/${encodeURIComponent(state.libraryId)}/files/${encodePathSegments(item.relativePath)}`, "_blank", "noopener");
    });
    $("vCopyPathBtn").addEventListener("click", async () => {
      const item = state.items[state.viewerIndex];
      if (!item || !navigator.clipboard) return;
      await navigator.clipboard.writeText(item.relativePath);
      showToast(i18n.t("ToastCopiedPath"));
    });

    $("vLiveBadge").addEventListener("click", (ev) => {
      ev.stopPropagation();
      if (state.livePlaying) stopLivePlayback();
      else startLivePlayback();
    });

    const mediaWrap = $("viewerMediaWrap");
    mediaWrap.addEventListener("mouseenter", () => {
      const item = state.items[state.viewerIndex];
      if (item && item.isLivePhoto && item.liveVideo) startLivePlayback();
    });
    mediaWrap.addEventListener("mouseleave", () => {
      if (state.livePlaying) stopLivePlayback();
    });
    mediaWrap.addEventListener("pointerdown", (ev) => {
      if (ev.pointerType !== "touch") return;
      const item = state.items[state.viewerIndex];
      if (!item || !item.isLivePhoto || !item.liveVideo) return;
      clearTimeout(longPressTimer);
      longPressTimer = setTimeout(() => startLivePlayback(), 300);
    });
    const endTouchLive = () => { clearTimeout(longPressTimer); if (state.livePlaying) stopLivePlayback(); };
    mediaWrap.addEventListener("pointerup", endTouchLive);
    mediaWrap.addEventListener("pointercancel", endTouchLive);
    $("vLiveVideo").addEventListener("ended", stopLivePlayback);

    document.addEventListener("keydown", (ev) => {
      if (!state.viewerOpen) return;
      if (ev.key === "ArrowLeft") openViewer(state.viewerIndex - 1);
      else if (ev.key === "ArrowRight") openViewer(state.viewerIndex + 1);
      else if (ev.key === "Escape") closeViewer(true);
    });

    /* Backup forms */
    $("refreshTasksBtn").addEventListener("click", () => { loadSettings(); loadTasks(); });

    $("iphoneBackupForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      try {
        const subdir = $("ipDeviceSubdir").value.trim();
        const created = await apiFetch("/api/tasks/iphone-backup", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ deviceSubdir: subdir || null })
        });
        state.tasks.set(created.taskId, created);
        renderTasks();
        showToast(i18n.t("ToastTaskStarted"));
      } catch (err) { showToast(i18n.tError(err.code)); }
    });

    $("androidBackupForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      const albums = $("abAlbums").value.split(",").map((s) => s.trim()).filter(Boolean);
      try {
        const created = await apiFetch("/api/tasks/android-backup", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            host: $("abHost").value.trim(),
            port: Number($("abPort").value) || 2121,
            username: $("abUser").value,
            password: $("abPass").value,
            deviceModel: $("abDevice").value.trim(),
            selectedAlbumPaths: albums
          })
        });
        $("abPass").value = "";
        state.tasks.set(created.taskId, created);
        renderTasks();
        showToast(i18n.t("ToastTaskStarted"));
      } catch (err) { showToast(i18n.tError(err.code)); }
    });

    /* Google Photos Cloud Sync wiring */
    $("gpAuthToggleBtn").addEventListener("click", () => $("gpLoginForm").classList.toggle("hidden"));
    $("gpOpenAuthUrlBtn").addEventListener("click", () => {
      if (state.gpAuthUrl) window.open(state.gpAuthUrl, "_blank", "noopener");
    });
    $("gpLoginForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      $("gpLoginError").textContent = "";
      const cred = $("gpCredentialInput").value.trim();
      const isAuthData = cred.includes("androidId=") && cred.includes("Token=");
      try {
        await apiFetch("/api/google-photos/auth/login", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            oAuthCookie: isAuthData ? null : cred,
            authData: isAuthData ? cred : null,
            proxy: $("gpProxyInput").value.trim() || null
          })
        });
        $("gpCredentialInput").value = "";
        $("gpLoginForm").classList.add("hidden");
        await loadGoogleStatus();
        showToast(i18n.t("ToastSaved"));
      } catch (err) {
        $("gpLoginError").textContent = i18n.tError(err.code);
      }
    });
    $("gpLogoutBtn").addEventListener("click", async () => {
      await apiFetch("/api/google-photos/auth/logout", { method: "POST" });
      await loadGoogleStatus();
    });
    $("gpProxyForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      try {
        const res = await apiFetch("/api/google-photos/proxy", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ proxy: $("gpProxyInput").value.trim() })
        });
        $("gpProxyInput").value = res.proxy || "";
        showToast(i18n.t("ToastSaved"));
      } catch (err) { showToast(i18n.tError(err.code)); }
    });

    document.querySelectorAll('input[name="gpStrategy"]').forEach((r) => {
      r.addEventListener("change", () => {
        $("gpCustomPath").classList.toggle("hidden", getSelectedRadio("gpStrategy") !== "custom");
        updateGoogleEstimate();
      });
    });
    document.querySelectorAll('input[name="gpAlbumMode"]').forEach((r) => {
      r.addEventListener("change", () => {
        $("gpCustomAlbumName").classList.toggle("hidden", getSelectedRadio("gpAlbumMode") !== "custom");
      });
    });
    $("gpDateFrom").addEventListener("change", updateGoogleEstimate);
    $("gpDateTo").addEventListener("change", updateGoogleEstimate);
    $("gpCustomPath").addEventListener("change", updateGoogleEstimate);

    $("googleSyncForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      const strategy = getSelectedRadio("gpStrategy") || "all";
      const albumMode = getSelectedRadio("gpAlbumMode") || "none";
      try {
        const created = await apiFetch("/api/tasks/google-photos-sync", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            libraryId: state.libraryId || null,
            threads: Number($("settingsGpThreads").value) || 2,
            scopeMode: strategy,
            selectedSubfolders: Array.from(state.gpSubfolders),
            dateFrom: $("gpDateFrom").value ? `${$("gpDateFrom").value}T00:00:00Z` : null,
            dateTo: $("gpDateTo").value ? `${$("gpDateTo").value}T23:59:59Z` : null,
            customTargetPath: strategy === "custom" ? $("gpCustomPath").value.trim() : null,
            targetRelativePaths: strategy === "manual" ? Array.from(state.pending) : null,
            albumMode,
            customAlbumName: albumMode === "custom" ? $("gpCustomAlbumName").value.trim() : null
          })
        });
        state.tasks.set(created.taskId, created);
        renderTasks();
        showToast(i18n.t("ToastTaskStarted"));
        switchTab("backup");
      } catch (err) { showToast(i18n.tError(err.code)); }
    });

    /* Settings forms */
    $("addRootForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      try {
        await apiFetch("/api/settings/roots", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            path: $("newRootPath").value.trim(),
            name: $("newRootName").value.trim() || null
          })
        });
        $("newRootPath").value = "";
        $("newRootName").value = "";
        await loadSettings();
        await loadLibraries();
        showToast(i18n.t("ToastSaved"));
      } catch (err) { showToast(i18n.tError(err.code)); }
    });

    $("changePasswordForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      $("cpError").textContent = "";
      const cur = $("cpCurrent").value;
      const next = $("cpNew").value;
      const confirm = $("cpConfirm").value;
      if (next.length < 8) { $("cpError").textContent = i18n.tError("PASSWORD_TOO_SHORT"); return; }
      if (next !== confirm) { $("cpError").textContent = i18n.tError("PASSWORD_MISMATCH"); return; }
      try {
        await apiFetch("/api/auth/change-password", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ currentPassword: cur, newPassword: next })
        });
        $("cpCurrent").value = "";
        $("cpNew").value = "";
        $("cpConfirm").value = "";
        showToast(i18n.t("ToastSaved"));
      } catch (err) {
        $("cpError").textContent = i18n.tError(err.code);
      }
    });

    await checkSession();
  }

  boot();
})();
