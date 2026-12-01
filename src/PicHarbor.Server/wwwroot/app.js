(function () {
  const i18n = window.PicHarborI18n;
  const state = {
    screen: "gallery",
    libraries: [],
    libraryId: "",
    category: "all",
    query: "",
    camera: "",
    sort: "captured",
    desc: true,
    page: 1,
    pageSize: 60,
    totalCount: 0,
    hasMore: false,
    items: [],
    cameras: [],
    selectMode: false,
    selected: new Set(),
    viewerIndex: -1,
    tasks: new Map(),
    ws: null,
    wsConnected: false
  };

  let searchDebounce = null;
  let toastTimer = null;

  function $(id) { return document.getElementById(id); }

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
  function isDarkActive() {
    const explicit = document.documentElement.getAttribute("data-theme");
    if (explicit === "dark") return true;
    if (explicit === "light") return false;
    return window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches;
  }

  function refreshThemeButton() {
    $("themeLabel").textContent = isDarkActive() ? i18n.t("ThemeDark") : i18n.t("ThemeLight");
  }

  function toggleTheme() {
    const next = isDarkActive() ? "light" : "dark";
    document.documentElement.setAttribute("data-theme", next);
    try { localStorage.setItem("picharbor-theme", next); } catch (_) {}
    refreshThemeButton();
  }

  /* Auth */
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
    if (!resp.ok) {
      showLogin();
      return;
    }
    const status = await resp.json();
    if (status.setupRequired) {
      showSetup();
    } else if (status.authenticated) {
      hideLogin();
      await initWorkspace();
    } else {
      showLogin();
    }
  }

  async function handleSetup(ev) {
    ev.preventDefault();
    $("setupError").textContent = "";
    const password = $("setupPassword").value;
    const confirm = $("setupPasswordConfirm").value;
    if (password.length < 8) {
      $("setupError").textContent = i18n.tError("PASSWORD_TOO_SHORT");
      return;
    }
    if (password !== confirm) {
      $("setupError").textContent = i18n.tError("PASSWORD_MISMATCH");
      return;
    }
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
    showLogin();
  }

  /* Navigation */
  function switchScreen(name) {
    state.screen = name;
    document.querySelectorAll(".screen").forEach((s) => s.classList.toggle("active", s.id === `screen-${name}`));
    document.querySelectorAll("[data-screen]").forEach((btn) => btn.classList.toggle("active", btn.getAttribute("data-screen") === name));
    if (name === "viewer" && state.viewerIndex < 0 && state.items.length > 0) {
      openViewer(0);
    }
    if (name === "backup") {
      loadTasks();
    }
  }

  /* Libraries & Gallery */
  async function initWorkspace() {
    await loadLibraries();
    await loadGallery(true);
    await loadTasks();
    connectWs();
  }

  async function loadLibraries() {
    const data = await apiFetch("/api/libraries");
    state.libraries = data.libraries || [];
    if (!state.libraryId && state.libraries.length > 0) {
      state.libraryId = state.libraries[0].id;
    }
    renderLibraries();
  }

  function renderLibraries() {
    const list = $("libraryList");
    list.innerHTML = "";
    state.libraries.forEach((lib) => {
      const btn = document.createElement("button");
      btn.className = "nav-item" + (lib.id === state.libraryId ? " active" : "");
      btn.textContent = lib.name;
      btn.addEventListener("click", () => {
        state.libraryId = lib.id;
        renderLibraries();
        loadGallery(true);
      });
      list.appendChild(btn);
    });

    ["abLibrary", "gpLibrary", "ipLibrary"].forEach((selectId) => {
      const sel = $(selectId);
      const prev = sel.value;
      sel.innerHTML = "";
      state.libraries.forEach((lib) => {
        const opt = document.createElement("option");
        opt.value = lib.id;
        opt.textContent = lib.name;
        sel.appendChild(opt);
      });
      if (prev) sel.value = prev;
    });

    const activeLib = state.libraries.find((l) => l.id === state.libraryId);
    $("sbLibrary").textContent = activeLib ? activeLib.name : "—";
  }

  async function loadGallery(reset) {
    if (!state.libraryId) return;
    if (reset) {
      state.page = 1;
      state.items = [];
      state.selected.clear();
    }
    const params = new URLSearchParams({
      page: String(state.page),
      pageSize: String(state.pageSize),
      sort: state.sort,
      desc: String(state.desc),
      category: state.category
    });
    if (state.query) params.set("q", state.query);
    if (state.camera) params.set("camera", state.camera);

    const endpoint = state.query || state.camera ? "search" : "gallery";
    const data = await apiFetch(`/api/libraries/${encodeURIComponent(state.libraryId)}/${endpoint}?${params}`);
    state.totalCount = data.totalCount || 0;
    state.hasMore = Boolean(data.hasMore);
    state.cameras = data.cameraModels || [];
    state.items = reset ? (data.items || []) : state.items.concat(data.items || []);

    renderCameraOptions();
    renderGallery();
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

  function renderGallery() {
    const wall = $("photoWall");
    wall.innerHTML = "";
    $("loadMoreWrap").classList.toggle("hidden", !state.hasMore);
    updateSelectionStrip();

    if (state.items.length === 0) {
      const empty = document.createElement("div");
      empty.className = "empty-msg";
      empty.textContent = i18n.t("EmptyGallery");
      wall.appendChild(empty);
      return;
    }

    const groups = new Map();
    state.items.forEach((item, index) => {
      const key = item.capturedAt ? String(item.capturedAt).slice(0, 10) : i18n.t("Undated");
      if (!groups.has(key)) groups.set(key, []);
      groups.get(key).push({ item, index });
    });

    const thumbMin = $("thumbSizeSlider").value + "px";
    groups.forEach((entries, dateKey) => {
      const block = document.createElement("div");
      block.className = "date-block";

      const bar = document.createElement("div");
      bar.className = "date-bar";
      bar.innerHTML = `<span class="date-bar-title">${escapeHtml(dateKey)}</span><span class="date-bar-sub">${entries.length}</span>`;
      block.appendChild(bar);

      const grid = document.createElement("div");
      grid.className = "photo-grid";
      grid.style.setProperty("--thumb-min", thumbMin);

      entries.forEach(({ item, index }) => {
        const tile = document.createElement("div");
        tile.className = "tile" + (state.selected.has(item.relativePath) ? " selected" : "");

        const imgWrap = document.createElement("div");
        imgWrap.className = "tile-img-wrap";

        if (item.mediaType !== "video") {
          const img = document.createElement("img");
          img.loading = "lazy";
          img.alt = item.fileName;
          img.src = `/api/libraries/${encodeURIComponent(state.libraryId)}/thumbnails/${encodePathSegments(item.relativePath)}?size=sm`;
          imgWrap.appendChild(img);
        }

        const cb = document.createElement("button");
        cb.type = "button";
        cb.className = "tile-cb";
        cb.textContent = state.selected.has(item.relativePath) ? "✓" : "";
        cb.addEventListener("click", (ev) => {
          ev.stopPropagation();
          toggleSelection(item.relativePath);
        });
        imgWrap.appendChild(cb);

        const ext = item.fileName.includes(".") ? item.fileName.split(".").pop().toUpperCase() : item.mediaType.toUpperCase();
        const fmt = document.createElement("span");
        fmt.className = "tile-fmt";
        fmt.textContent = item.isLivePhoto ? "LIVE" : ext;
        imgWrap.appendChild(fmt);

        const meta = document.createElement("div");
        meta.className = "tile-meta";
        meta.innerHTML = `<span class="tile-name">${escapeHtml(item.fileName)}</span><span class="tile-size">${escapeHtml(item.sizeText || "")}</span>`;

        tile.appendChild(imgWrap);
        tile.appendChild(meta);
        tile.addEventListener("click", () => {
          if (state.selectMode) {
            toggleSelection(item.relativePath);
          } else {
            openViewer(index);
            switchScreen("viewer");
          }
        });
        grid.appendChild(tile);
      });

      block.appendChild(grid);
      wall.appendChild(block);
    });
  }

  function toggleSelection(relPath) {
    if (state.selected.has(relPath)) state.selected.delete(relPath);
    else state.selected.add(relPath);
    renderGallery();
  }

  function updateSelectionStrip() {
    const count = state.selected.size;
    $("selectionStrip").classList.toggle("hidden", count === 0);
    $("selCountBadge").textContent = i18n.t("SelectedCount", count);
    $("btnSelectMode").classList.toggle("active", state.selectMode);
  }

  /* Viewer */
  async function openViewer(index) {
    if (index < 0 || index >= state.items.length) return;
    state.viewerIndex = index;
    const item = state.items[index];
    $("vIndexText").textContent = `${index + 1} / ${state.items.length}`;

    const img = $("vMainImg");
    const vid = $("vMainVideo");
    const encodedPath = encodePathSegments(item.relativePath);
    const lib = encodeURIComponent(state.libraryId);

    if (item.mediaType === "video") {
      img.classList.add("hidden");
      img.src = "";
      vid.classList.remove("hidden");
      vid.src = `/api/libraries/${lib}/stream/${encodedPath}`;
    } else {
      vid.pause();
      vid.src = "";
      vid.classList.add("hidden");
      img.classList.remove("hidden");
      const isHeic = /\.(heic|heif)$/i.test(item.fileName);
      img.src = isHeic
        ? `/api/libraries/${lib}/thumbnails/${encodedPath}?size=lg`
        : `/api/libraries/${lib}/files/${encodedPath}`;
    }

    renderFilmstrip();

    try {
      const detail = await apiFetch(`/api/libraries/${lib}/items/${encodedPath}`);
      $("vMediaTypeTag").textContent = (detail.mediaType || "").toUpperCase();
      $("vFilename").textContent = detail.fileName || "—";
      $("vTime").textContent = detail.capturedAt ? String(detail.capturedAt).replace("T", " ").slice(0, 19) : "—";
      $("vSize").textContent = detail.sizeText || "—";
      $("vPath").textContent = detail.relativePath || "—";
      $("vOnline").textContent = detail.isOffline ? i18n.t("StatusOffline") : i18n.t("StatusOnline");
      $("vCoords").textContent = detail.gpsLatitude != null && detail.gpsLongitude != null
        ? `${Number(detail.gpsLatitude).toFixed(5)}, ${Number(detail.gpsLongitude).toFixed(5)}`
        : "—";
      $("vCamera").textContent = [detail.cameraMake, detail.cameraModel].filter(Boolean).join(" ") || "—";
    } catch (err) {
      showToast(i18n.tError(err.code));
    }
  }

  function renderFilmstrip() {
    const strip = $("vFilmstrip");
    strip.innerHTML = "";
    const start = Math.max(0, state.viewerIndex - 12);
    const end = Math.min(state.items.length, start + 25);
    const lib = encodeURIComponent(state.libraryId);

    for (let i = start; i < end; i++) {
      const it = state.items[i];
      const cell = document.createElement("button");
      cell.type = "button";
      cell.className = "film-cell" + (i === state.viewerIndex ? " active" : "");
      if (it.mediaType !== "video") {
        const img = document.createElement("img");
        img.loading = "lazy";
        img.src = `/api/libraries/${lib}/thumbnails/${encodePathSegments(it.relativePath)}?size=sm`;
        cell.appendChild(img);
      }
      cell.addEventListener("click", () => openViewer(i));
      strip.appendChild(cell);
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
    disconnectWs();
    const proto = location.protocol === "https:" ? "wss:" : "ws:";
    const ws = new WebSocket(`${proto}//${location.host}/api/ws/progress`);
    state.ws = ws;
    ws.onopen = () => {
      state.wsConnected = true;
      renderStatusBar();
    };
    ws.onclose = () => {
      state.wsConnected = false;
      renderStatusBar();
    };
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
    if (state.ws) {
      state.ws.close();
      state.ws = null;
    }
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
      Queued: "TaskStateQueued",
      Running: "TaskStateRunning",
      Paused: "TaskPaused",
      Completed: "TaskStateEnded",
      Cancelled: "TaskStateCancelled",
      Failed: "TaskStateFailed"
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

      if (active.state === "Running") {
        controls.appendChild(makeTaskActionBtn(i18n.t("BtnPause"), () => postTaskAction(active.taskId, "pause")));
      } else if (active.state === "Paused") {
        controls.appendChild(makeTaskActionBtn(i18n.t("BtnResume"), () => postTaskAction(active.taskId, "resume")));
      }
      controls.appendChild(makeTaskActionBtn(i18n.t("BtnCancel"), () => postTaskAction(active.taskId, "cancel"), "danger"));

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
        actionTd.appendChild(makeTaskActionBtn(i18n.t("BtnPause"), () => postTaskAction(t.taskId, "pause")));
        actionTd.appendChild(makeTaskActionBtn(i18n.t("BtnCancel"), () => postTaskAction(t.taskId, "cancel"), "danger"));
      } else if (t.state === "Paused") {
        actionTd.appendChild(makeTaskActionBtn(i18n.t("BtnResume"), () => postTaskAction(t.taskId, "resume")));
        actionTd.appendChild(makeTaskActionBtn(i18n.t("BtnCancel"), () => postTaskAction(t.taskId, "cancel"), "danger"));
      }
      tbody.appendChild(tr);
    });
  }

  function makeTaskActionBtn(label, onClick, extraClass = "") {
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

  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[c]));
  }

  /* Wiring */
  async function boot() {
    const defaultLang = i18n.detectDefaultLocale();
    await i18n.loadLocale(defaultLang);
    $("langSelect").value = i18n.getLocale();
    refreshThemeButton();
    renderStatusBar();

    $("langSelect").addEventListener("change", async (ev) => {
      await i18n.loadLocale(ev.target.value);
      refreshThemeButton();
      renderCameraOptions();
      renderGallery();
      renderTasks();
      renderStatusBar();
    });

    $("themeToggleBtn").addEventListener("click", toggleTheme);
    $("logoutBtn").addEventListener("click", handleLogout);
    $("loginForm").addEventListener("submit", handleLogin);
    $("setupForm").addEventListener("submit", handleSetup);

    document.querySelectorAll("[data-screen]").forEach((el) => {
      el.addEventListener("click", () => switchScreen(el.getAttribute("data-screen")));
    });

    document.querySelectorAll("[data-category]").forEach((el) => {
      el.addEventListener("click", () => {
        state.category = el.getAttribute("data-category");
        document.querySelectorAll("[data-category]").forEach((b) => b.classList.toggle("active", b === el));
        loadGallery(true);
      });
    });

    $("searchInput").addEventListener("input", (ev) => {
      state.query = ev.target.value.trim();
      clearTimeout(searchDebounce);
      searchDebounce = setTimeout(() => loadGallery(true), 250);
    });

    $("cameraSelect").addEventListener("change", (ev) => {
      state.camera = ev.target.value;
      loadGallery(true);
    });

    $("sortSelect").addEventListener("change", (ev) => {
      state.sort = ev.target.value;
      loadGallery(true);
    });

    $("sortDirBtn").addEventListener("click", () => {
      state.desc = !state.desc;
      renderStatusBar();
      loadGallery(true);
    });

    $("resetFilterBtn").addEventListener("click", () => {
      state.query = "";
      state.camera = "";
      state.category = "all";
      state.sort = "captured";
      state.desc = true;
      $("searchInput").value = "";
      $("sortSelect").value = "captured";
      document.querySelectorAll("[data-category]").forEach((b) => b.classList.toggle("active", b.getAttribute("data-category") === "all"));
      loadGallery(true);
    });

    $("btnSelectMode").addEventListener("click", () => {
      state.selectMode = !state.selectMode;
      updateSelectionStrip();
    });

    $("btnSelectAll").addEventListener("click", () => {
      state.items.forEach((it) => state.selected.add(it.relativePath));
      renderGallery();
    });

    $("btnInvertSel").addEventListener("click", () => {
      state.items.forEach((it) => {
        if (state.selected.has(it.relativePath)) state.selected.delete(it.relativePath);
        else state.selected.add(it.relativePath);
      });
      renderGallery();
    });

    $("btnRefresh").addEventListener("click", async () => {
      await loadGallery(true);
      showToast(i18n.t("ToastRefreshed"));
    });

    $("thumbSizeSlider").addEventListener("input", () => {
      document.querySelectorAll(".photo-grid").forEach((g) => g.style.setProperty("--thumb-min", $("thumbSizeSlider").value + "px"));
    });

    $("msClear").addEventListener("click", () => {
      state.selected.clear();
      renderGallery();
    });

    $("msDownload").addEventListener("click", () => {
      const lib = encodeURIComponent(state.libraryId);
      state.selected.forEach((rel) => {
        window.open(`/api/libraries/${lib}/files/${encodePathSegments(rel)}`, "_blank", "noopener");
      });
    });

    $("loadMoreBtn").addEventListener("click", () => {
      state.page += 1;
      loadGallery(false);
    });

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

    document.addEventListener("keydown", (ev) => {
      if (state.screen !== "viewer") return;
      if (ev.key === "ArrowLeft") openViewer(state.viewerIndex - 1);
      else if (ev.key === "ArrowRight") openViewer(state.viewerIndex + 1);
      else if (ev.key === "Escape") switchScreen("gallery");
    });

    $("refreshTasksBtn").addEventListener("click", loadTasks);

    $("androidBackupForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      const albums = $("abAlbums").value.split(",").map((s) => s.trim()).filter(Boolean);
      try {
        const created = await apiFetch("/api/tasks/android-backup", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            libraryId: $("abLibrary").value,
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
      } catch (err) {
        showToast(i18n.tError(err.code));
      }
    });

    $("googleSyncForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      try {
        const created = await apiFetch("/api/tasks/google-photos-sync", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            libraryId: $("gpLibrary").value,
            authData: $("gpAuthData").value,
            proxy: $("gpProxy").value.trim(),
            threads: Number($("gpThreads").value) || 2
          })
        });
        $("gpAuthData").value = "";
        state.tasks.set(created.taskId, created);
        renderTasks();
        showToast(i18n.t("ToastTaskStarted"));
      } catch (err) {
        showToast(i18n.tError(err.code));
      }
    });

    $("iphoneBackupForm").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      try {
        const subdir = $("ipDeviceSubdir").value.trim();
        const created = await apiFetch("/api/tasks/iphone-backup", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            libraryId: $("ipLibrary").value,
            deviceSubdir: subdir || null
          })
        });
        state.tasks.set(created.taskId, created);
        renderTasks();
        showToast(i18n.t("ToastTaskStarted"));
      } catch (err) {
        showToast(i18n.tError(err.code));
      }
    });

    await checkSession();
  }

  boot();
})();
