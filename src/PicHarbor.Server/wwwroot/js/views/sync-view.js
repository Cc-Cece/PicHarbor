import { deviceApi, fsApi, googleApi, runCommand, taskApi } from "../api.js";
import { openFolderBrowserModal } from "../components/folder-browser-modal.js";
import { icon } from "../components/icons.js";
import { openManualModal } from "../components/manual-modal.js";
import { showToast } from "../components/modal-stack.js";
import { renderScopeTree } from "../components/scope-tree.js";
import { verifyOrBindDeviceIdentity } from "../components/device-identity-modal.js";
import { openIPhoneFolderSwitchModal, runSyncPreflightGate } from "../components/sync-preflight-modal.js";
import { openTaskDetailModal, setDrawerOpen } from "../components/task-dock.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { taskRegistry } from "../task-registry.js";

const BROWSER_LOGIN_POLL_MS = 1000;
const ESTIMATE_DEBOUNCE_MS = 280;

let authStatus = {
  loaded: false,
  connected: false,
  email: null,
  proxy: "",
  authUrl: "https://accounts.google.com/EmbeddedSetup",
  browserLoginAvailable: false
};

let browserLogin = {
  state: "idle",
  email: null,
  errorCode: null,
  errorMessage: null
};
let browserLoginPollTimer = null;

let subfolders = [];
let estimate = null;
let estimateTimer = null;

const gpState = {
  credentialInput: "",
  authError: "",
  scopeMode: "all",
  customTargetPath: "",
  selectedSubfolders: new Set(),
  dateFrom: "",
  dateTo: "",
  albumMode: "none",
  customAlbumName: "",
  actionError: ""
};

const iphoneState = {
  connected: false,
  deviceModel: "iPhone",
  deviceUdid: "",
  customSyncFolder: "",
  albumMode: "yearMonth",
  scopeMode: "all",
  selectedSubfolders: new Set(),
  dateFrom: "",
  dateTo: "",
  actionError: ""
};

const androidState = {
  host: "",
  port: 2121,
  username: "anonymous",
  password: "",
  remoteTargetDir: "/DCIM/PicHarbor/",
  restoreMode: "default",
  confirmIdentityMismatch: false,
  scopeMode: "all",
  selectedSubfolders: new Set(),
  dateFrom: "",
  dateTo: "",
  discoveredHosts: [],
  actionError: ""
};

function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return "0 B";
  const units = ["B", "KB", "MB", "GB", "TB"];
  let val = bytes;
  let i = 0;
  while (val >= 1024 && i < units.length - 1) {
    val /= 1024;
    i += 1;
  }
  return `${val.toFixed(val >= 100 ? 0 : 1)} ${units[i]}`;
}

function escapeHtml(str) {
  return String(str ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function syncAndroidPrefs() {
  const p = store.preferences || {};
  if (!androidState.host && p.androidFtpHost) androidState.host = p.androidFtpHost;
  if (p.androidFtpPort) androidState.port = p.androidFtpPort;
  if (p.androidFtpUser) androidState.username = p.androidFtpUser;
}

function pendingRelativePaths() {
  return (store.pendingItems || [])
    .map((it) => it.selectionKey || it.relativePath || it.key)
    .filter(Boolean);
}

function isBrowserLoginActive() {
  return browserLogin.state === "launching"
    || browserLogin.state === "waiting"
    || browserLogin.state === "exchanging";
}

function stopBrowserLoginPolling() {
  if (browserLoginPollTimer) {
    clearInterval(browserLoginPollTimer);
    browserLoginPollTimer = null;
  }
}

function startBrowserLoginPolling() {
  stopBrowserLoginPolling();
  browserLoginPollTimer = setInterval(async () => {
    if (!store.authenticated) {
      stopBrowserLoginPolling();
      return;
    }
    try {
      const snap = await googleApi.browserLoginStatus();
      browserLogin = {
        state: snap?.state || "idle",
        email: snap?.email || null,
        errorCode: snap?.errorCode || null,
        errorMessage: snap?.errorMessage || null
      };
      if (!isBrowserLoginActive()) {
        stopBrowserLoginPolling();
        if (browserLogin.state === "succeeded") {
          gpState.authError = "";
          await loadAuthStatus();
        } else if (browserLogin.state === "failed") {
          gpState.authError = browserLogin.errorCode ? tError(browserLogin.errorCode) : (browserLogin.errorMessage || tError("BROWSER_LOGIN_FAILED"));
        }
      }
      render();
    } catch (_) {
      stopBrowserLoginPolling();
    }
  }, BROWSER_LOGIN_POLL_MS);
}

async function loadAuthStatus() {
  if (!store.authenticated) return;
  try {
    const res = await googleApi.authStatus();
    authStatus = {
      loaded: true,
      connected: Boolean(res?.connected),
      email: res?.email || null,
      proxy: res?.proxy || "",
      authUrl: res?.authUrl || "https://accounts.google.com/EmbeddedSetup",
      browserLoginAvailable: Boolean(res?.browserLoginAvailable)
    };
    if (authStatus.proxy && !store.preferences.googlePhotosProxy) {
      store.setProxyValue(authStatus.proxy);
    }
  } catch (_) {
    authStatus.loaded = true;
  }
  render();
}

async function loadSubfolders() {
  if (!store.authenticated || !store.primaryRootId) {
    subfolders = [];
    render();
    return;
  }
  try {
    const res = await googleApi.subfolders(store.primaryRootId);
    subfolders = Array.isArray(res?.subfolders) ? res.subfolders : [];
  } catch (_) {
    subfolders = [];
  }
  render();
  scheduleEstimate();
}

function scheduleEstimate() {
  if (estimateTimer) clearTimeout(estimateTimer);
  estimateTimer = setTimeout(runEstimate, ESTIMATE_DEBOUNCE_MS);
}

async function runEstimate() {
  if (!store.authenticated || store.tab !== "sync" || store.syncSubTab !== "google" || !store.primaryRootId) {
    return;
  }

  if (gpState.scopeMode === "custom" && !gpState.customTargetPath.trim()) {
    estimate = null;
    updateEstimateEl();
    return;
  }

  try {
    const payload = {
      libraryId: store.primaryRootId,
      scopeMode: gpState.scopeMode,
      selectedSubfolders: gpState.selectedSubfolders.size > 0 ? Array.from(gpState.selectedSubfolders) : null,
      dateFrom: gpState.dateFrom ? new Date(gpState.dateFrom).toISOString() : null,
      dateTo: gpState.dateTo ? new Date(gpState.dateTo).toISOString() : null,
      customTargetPath: gpState.scopeMode === "custom" ? gpState.customTargetPath.trim() : null,
      targetRelativePaths: gpState.scopeMode === "manual" ? pendingRelativePaths() : null
    };
    estimate = await googleApi.estimate(payload);
  } catch (_) {
    estimate = null;
  }
  updateEstimateEl();
}

function updateEstimateEl() {
  const el = document.getElementById("gpEstimateText");
  if (!el) return;
  if (!estimate) {
    el.textContent = "";
    el.classList.add("hidden");
    return;
  }
  el.classList.remove("hidden");
  const totalFiles = estimate.totalFiles ?? 0;
  const itemCount = estimate.itemCount ?? totalFiles;
  const photoCount = estimate.photoCount ?? 0;
  const videoCount = estimate.videoCount ?? 0;
  const sizeText = formatBytes(estimate.totalBytes ?? 0);
  el.textContent = t("FmtGoogleScopeUpload", itemCount, photoCount, videoCount, sizeText);
}

async function probeIPhoneForSync() {
  if (!store.authenticated) return;
  try {
    const res = await deviceApi.probeIPhone();
    iphoneState.connected = Boolean(res?.connected);
    if (res?.connected) {
      if (res.deviceName) iphoneState.deviceModel = res.deviceName;
      if (res.udid) iphoneState.deviceUdid = res.udid;
    }
    render();
  } catch (_) {
    iphoneState.connected = false;
    render();
  }
}

function buildManualFallbackBlock() {
  const wrap = document.createElement("div");
  wrap.className = "stack";
  wrap.id = "loginHelperDownloadSection";

  const helperRow = document.createElement("div");
  helperRow.className = "action-row";
  for (const item of [
    { platform: "windows", label: "Windows", fileName: "picharbor-login-helper.exe" },
    { platform: "macos", label: "macOS", fileName: "PicHarborLoginHelper-macos.zip" },
    { platform: "linux", label: "Linux", fileName: "picharbor-login-helper" }
  ]) {
    const a = document.createElement("a");
    a.className = "tool-btn";
    a.href = `/api/google-photos/login-helper/${item.platform}`;
    // Extensionless binaries (Linux helper) must save as files, not open as
    // pages: the download attribute plus the server's attachment disposition
    // keep every browser on the save path.
    a.download = item.fileName;
    a.innerHTML = `${icon("download", "sm")}<span>${escapeHtml(item.label)}</span>`;
    helperRow.appendChild(a);
  }

  const stepsEl = document.createElement("div");
  stepsEl.className = "muted-text";
  stepsEl.style.fontSize = "12.5px";
  stepsEl.textContent = t("WebLoginHelperSteps");

  const form = document.createElement("form");
  form.className = "inline-form";

  const input = document.createElement("input");
  input.type = "password";
  input.className = "field-input mono grow";
  input.placeholder = t("FieldGoogleCredential");
  input.value = gpState.credentialInput;
  input.autocomplete = "off";
  input.addEventListener("input", () => {
    gpState.credentialInput = input.value;
  });

  const saveBtn = document.createElement("button");
  saveBtn.type = "submit";
  saveBtn.className = "tool-btn primary";
  saveBtn.textContent = t("BtnVerifyAndSave");

  form.addEventListener("submit", (e) => {
    e.preventDefault();
    const raw = input.value.trim();
    if (!raw) return;
    gpState.authError = "";
    runCommand(
      saveBtn,
      async () => {
        const isAuthData = raw.includes("Token=") || raw.includes("Email=") || raw.includes("&");
        const payload = isAuthData
          ? { authData: raw, proxy: store.preferences.googlePhotosProxy || null }
          : { oAuthCookie: raw, proxy: store.preferences.googlePhotosProxy || null };
        await googleApi.login(payload);
        gpState.credentialInput = "";
        await loadAuthStatus();
      },
      (err) => {
        gpState.authError = err.message || tError(err.code);
        render();
      }
    );
  });

  form.append(input, saveBtn);
  wrap.append(helperRow, stepsEl, form);
  return wrap;
}

function applyDatePresetToState(stateObj, preset) {
  const now = new Date();
  const fmt = (d) => d.toISOString().slice(0, 10);
  const to = fmt(now);
  if (preset === "30d") {
    const d = new Date(now);
    d.setDate(d.getDate() - 30);
    stateObj.dateFrom = fmt(d);
    stateObj.dateTo = to;
  } else if (preset === "90d") {
    const d = new Date(now);
    d.setDate(d.getDate() - 90);
    stateObj.dateFrom = fmt(d);
    stateObj.dateTo = to;
  } else if (preset === "1y") {
    const d = new Date(now);
    d.setFullYear(d.getFullYear() - 1);
    stateObj.dateFrom = fmt(d);
    stateObj.dateTo = to;
  } else if (preset === "thisYear") {
    stateObj.dateFrom = `${now.getFullYear()}-01-01`;
    stateObj.dateTo = to;
  } else {
    stateObj.dateFrom = "";
    stateObj.dateTo = "";
  }
}

function buildOverlayFilterBlock(stateObj, onChanged) {
  const wrap = document.createElement("div");
  wrap.className = "stack";

  const secTitle = document.createElement("div");
  secTitle.className = "muted-text";
  secTitle.style.fontWeight = "600";
  secTitle.style.fontSize = "12.5px";
  secTitle.textContent = t("LabelFilterSection");
  wrap.appendChild(secTitle);

  // Collapsible subfolder filter (default collapsed, matching WPF Expander IsExpanded=False)
  const subDetails = document.createElement("details");
  subDetails.className = "pcl-expander";
  if (stateObj.selectedSubfolders?.size > 0) subDetails.open = true;
  const subSum = document.createElement("summary");
  subSum.innerHTML = `<span>${escapeHtml(t("LabelSubfolderFilter"))}</span>${icon("chevron-down", "sm pcl-chevron")}`;
  const subBody = document.createElement("div");
  subBody.className = "expander-body stack";
  if (subfolders.length > 0) {
    const treeWrap = document.createElement("div");
    treeWrap.className = "scope-tree-box";
    renderScopeTree(treeWrap, subfolders, stateObj.selectedSubfolders, onChanged);
    subBody.appendChild(treeWrap);
  }
  if (!stateObj.selectedSubfolders || stateObj.selectedSubfolders.size === 0) {
    const hint = document.createElement("div");
    hint.className = "muted-text";
    hint.style.fontSize = "12px";
    hint.textContent = t("ScopeSubfolderFilterOffHint");
    subBody.appendChild(hint);
  }
  subDetails.append(subSum, subBody);
  wrap.appendChild(subDetails);

  // Collapsible date range filter (default collapsed, matching WPF Expander IsExpanded=False)
  const dateDetails = document.createElement("details");
  dateDetails.className = "pcl-expander";
  if (stateObj.dateFrom || stateObj.dateTo) dateDetails.open = true;
  const dateSum = document.createElement("summary");
  dateSum.innerHTML = `<span>${escapeHtml(t("LabelDateRangeFilter"))}</span>${icon("chevron-down", "sm pcl-chevron")}`;
  const dateBody = document.createElement("div");
  dateBody.className = "expander-body stack";

  const dateRow = document.createElement("div");
  dateRow.className = "grid-2";

  const fromGroup = document.createElement("div");
  fromGroup.className = "field-group";
  const fromLabel = document.createElement("label");
  fromLabel.textContent = t("LabelDateFrom");
  const fromInput = document.createElement("input");
  fromInput.type = "date";
  fromInput.className = "field-input mono";
  fromInput.value = stateObj.dateFrom;
  fromInput.addEventListener("change", () => {
    stateObj.dateFrom = fromInput.value;
    onChanged();
  });
  fromGroup.append(fromLabel, fromInput);

  const toGroup = document.createElement("div");
  toGroup.className = "field-group";
  const toLabel = document.createElement("label");
  toLabel.textContent = t("LabelDateTo");
  const toInput = document.createElement("input");
  toInput.type = "date";
  toInput.className = "field-input mono";
  toInput.value = stateObj.dateTo;
  toInput.addEventListener("change", () => {
    stateObj.dateTo = toInput.value;
    onChanged();
  });
  toGroup.append(toLabel, toInput);

  dateRow.append(fromGroup, toGroup);

  const presetRow = document.createElement("div");
  presetRow.className = "action-row";
  for (const p of [
    { key: "30d", label: t("BtnPresetLast30Days") },
    { key: "90d", label: t("BtnPresetLast90Days") },
    { key: "1y", label: t("BtnPresetLast1Year") },
    { key: "thisYear", label: t("BtnPresetThisYear") },
    { key: "clear", label: t("BtnClear") }
  ]) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "tool-btn";
    btn.textContent = p.label;
    btn.addEventListener("click", () => {
      applyDatePresetToState(stateObj, p.key);
      fromInput.value = stateObj.dateFrom;
      toInput.value = stateObj.dateTo;
      onChanged();
    });
    presetRow.appendChild(btn);
  }

  dateBody.append(dateRow, presetRow);
  dateDetails.append(dateSum, dateBody);
  wrap.appendChild(dateDetails);

  return wrap;
}

function renderGoogleTab(canvas) {
  const activeTask = taskRegistry.getActiveByKind("GooglePhotosSync");
  const latestTask = taskRegistry.getLatestByKind("GooglePhotosSync");
  const pendingCount = (store.pendingItems || []).length;
  const proxyVal = store.preferences.googlePhotosProxy || authStatus.proxy || "";

  // 1. Account Card
  const accCard = document.createElement("div");
  accCard.className = "card";

  const accHead = document.createElement("div");
  accHead.className = "card-head card-head-row";
  const accTitle = document.createElement("span");
  accTitle.textContent = t("CardGoogleAccount");
  const proxyLinkBtn = document.createElement("button");
  proxyLinkBtn.type = "button";
  proxyLinkBtn.className = "tool-btn";
  proxyLinkBtn.textContent = proxyVal ? `${t("SettingsCardProxy")}: ${proxyVal}` : t("ProxyDirect");
  proxyLinkBtn.addEventListener("click", () => store.navigate("settings", "sync"));
  accHead.append(accTitle, proxyLinkBtn);

  const accBody = document.createElement("div");
  accBody.className = "card-body stack";

  const statusRow = document.createElement("div");
  statusRow.className = "action-row";
  const pill = document.createElement("span");
  pill.className = `pill ${authStatus.connected ? "ok" : ""}`;
  pill.textContent = authStatus.connected
    ? (authStatus.email || t("AndroidPillConnected"))
    : t("GoogleSignedOut");
  statusRow.appendChild(pill);

  if (authStatus.connected) {
    const logoutBtn = document.createElement("button");
    logoutBtn.type = "button";
    logoutBtn.className = "tool-btn danger";
    logoutBtn.textContent = t("BtnLogoutAccount");
    logoutBtn.addEventListener("click", () => {
      runCommand(logoutBtn, async () => {
        await googleApi.logout();
        await loadAuthStatus();
      });
    });
    statusRow.appendChild(logoutBtn);
  }
  accBody.appendChild(statusRow);

  // Windows desktop local mode: one-click embedded WebView2 login + collapsible manual fallback
  if (authStatus.browserLoginAvailable) {
    const browserRow = document.createElement("div");
    browserRow.className = "action-row";

    if (isBrowserLoginActive()) {
      const stateText = document.createElement("span");
      stateText.className = "muted-text";
      stateText.textContent =
        browserLogin.state === "launching"
          ? t("GoogleBrowserLoginLaunching")
          : browserLogin.state === "exchanging"
            ? t("GoogleBrowserLoginExchanging")
            : t("GoogleLoginWindowWaiting");

      const cancelBtn = document.createElement("button");
      cancelBtn.type = "button";
      cancelBtn.className = "tool-btn danger";
      cancelBtn.textContent = t("BtnCancel");
      cancelBtn.addEventListener("click", () => {
        runCommand(cancelBtn, async () => {
          stopBrowserLoginPolling();
          await googleApi.cancelBrowserLogin();
          browserLogin = { state: "idle", email: null, errorCode: null, errorMessage: null };
          render();
        });
      });

      browserRow.append(stateText, cancelBtn);
    } else {
      const loginBtn = document.createElement("button");
      loginBtn.type = "button";
      loginBtn.className = "tool-btn primary";
      loginBtn.id = "gpBrowserLoginBtn";
      loginBtn.textContent = t("BtnGoogleBrowserLogin");
      loginBtn.addEventListener("click", () => {
        gpState.authError = "";
        runCommand(
          loginBtn,
          async () => {
            const snap = await googleApi.startBrowserLogin(store.preferences.googlePhotosProxy || undefined);
            browserLogin = {
              state: snap?.state || "launching",
              email: snap?.email || null,
              errorCode: null,
              errorMessage: null
            };
            startBrowserLoginPolling();
            render();
          },
          (err) => {
            gpState.authError = err.code ? tError(err.code) : (err.message || tError("BROWSER_LOGIN_FAILED"));
            render();
          }
        );
      });
      browserRow.appendChild(loginBtn);
    }
    accBody.appendChild(browserRow);

    const details = document.createElement("details");
    details.className = "compact-details";
    if (gpState.authError || browserLogin.state === "failed") {
      details.open = true;
    }
    const summary = document.createElement("summary");
    summary.textContent = t("GoogleManualFallbackTitle");
    details.append(summary, buildManualFallbackBlock());
    accBody.appendChild(details);
  } else {
    // Non-Windows / Headless / NAS / Docker / remote: show login helper guide + paste fallback directly
    const helperHint = document.createElement("div");
    helperHint.className = "inline-status";
    helperHint.textContent = t("GoogleHeadlessHelperHint");
    accBody.append(helperHint, buildManualFallbackBlock());
  }

  if (gpState.authError) {
    const errEl = document.createElement("div");
    errEl.className = "inline-status err";
    errEl.textContent = gpState.authError;
    accBody.appendChild(errEl);
  }

  accCard.append(accHead, accBody);
  canvas.appendChild(accCard);

  // 2. Sync Options Card
  const optCard = document.createElement("div");
  optCard.className = "card";
  const optHead = document.createElement("div");
  optHead.className = "card-head";
  optHead.textContent = t("CardGoogleScope");

  const optBody = document.createElement("div");
  optBody.className = "card-body stack";

  // Scope radios
  const scopeStack = document.createElement("div");
  scopeStack.className = "radio-stack";
  for (const def of [
    { val: "all", label: t("ScopeGoogleAll") },
    { val: "manual", label: `${t("ScopeGoogleManual")} (${pendingCount})` },
    { val: "custom", label: t("ScopeGoogleCustomTarget") }
  ]) {
    const row = document.createElement("label");
    row.className = "check-row";
    const radio = document.createElement("input");
    radio.type = "radio";
    radio.name = "gpScopeMode";
    radio.value = def.val;
    radio.checked = gpState.scopeMode === def.val;
    radio.addEventListener("change", () => {
      if (!radio.checked) return;
      gpState.scopeMode = def.val;
      render();
      scheduleEstimate();
    });
    const span = document.createElement("span");
    span.textContent = def.label;
    row.append(radio, span);

    if (def.val === "manual") {
      const viewBtn = document.createElement("button");
      viewBtn.type = "button";
      viewBtn.className = "tool-btn";
      viewBtn.textContent = t("ManualModalTitle");
      viewBtn.addEventListener("click", (e) => {
        e.preventDefault();
        openManualModal();
      });
      row.appendChild(viewBtn);
    }

    scopeStack.appendChild(row);
  }
  optBody.appendChild(scopeStack);

  if (gpState.scopeMode === "custom") {
    const customInput = document.createElement("input");
    customInput.type = "text";
    customInput.className = "field-input mono";
    customInput.placeholder = t("FieldCustomTargetPath");
    customInput.value = gpState.customTargetPath;
    customInput.addEventListener("input", () => {
      gpState.customTargetPath = customInput.value;
      scheduleEstimate();
    });
    optBody.appendChild(customInput);
  } else {
    optBody.appendChild(buildOverlayFilterBlock(gpState, scheduleEstimate));
  }

  // Stage 2 Estimate line (always below filters, matching WPF)
  const estLine = document.createElement("div");
  estLine.className = "mono muted-text";
  estLine.id = "gpEstimateText";
  optBody.appendChild(estLine);

  // Stage 3: Google Photos Archive Mode (3 radios matching WPF AlbumModeNone/Auto/Custom)
  const albumTitle = document.createElement("div");
  albumTitle.className = "muted-text";
  albumTitle.style.fontWeight = "600";
  albumTitle.style.fontSize = "12.5px";
  albumTitle.textContent = t("LabelGoogleAlbumMode");
  optBody.appendChild(albumTitle);

  const albumStack = document.createElement("div");
  albumStack.className = "radio-stack";
  for (const opt of [
    { val: "none", label: t("AlbumModeNone") },
    { val: "yearMonth", label: t("AlbumModeAuto") },
    { val: "custom", label: t("AlbumModeCustom") }
  ]) {
    const row = document.createElement("label");
    row.className = "check-row";
    const radio = document.createElement("input");
    radio.type = "radio";
    radio.name = "gpAlbumMode";
    radio.value = opt.val;
    radio.checked = gpState.albumMode === opt.val;
    radio.addEventListener("change", () => {
      if (!radio.checked) return;
      gpState.albumMode = opt.val;
      render();
    });
    const span = document.createElement("span");
    span.textContent = opt.label;
    row.append(radio, span);
    albumStack.appendChild(row);
  }
  optBody.appendChild(albumStack);

  if (gpState.albumMode === "custom") {
    const albumNameInput = document.createElement("input");
    albumNameInput.type = "text";
    albumNameInput.className = "field-input";
    albumNameInput.placeholder = t("LabelTargetAlbumName");
    albumNameInput.value = gpState.customAlbumName;
    albumNameInput.addEventListener("input", () => {
      gpState.customAlbumName = albumNameInput.value;
    });
    optBody.appendChild(albumNameInput);
  }

  const actionRow = document.createElement("div");
  actionRow.className = "action-row";

  if (activeTask) {
    const stopBtn = document.createElement("button");
    stopBtn.type = "button";
    stopBtn.className = "tool-btn danger";
    stopBtn.textContent = t("BtnStop");
    stopBtn.addEventListener("click", () => {
      runCommand(stopBtn, async () => {
        const updated = await taskApi.cancel(activeTask.taskId);
        taskRegistry.upsertTask(updated, false);
      });
    });
    actionRow.appendChild(stopBtn);
  } else {
    const startBtn = document.createElement("button");
    startBtn.type = "button";
    startBtn.className = "tool-btn primary";
    startBtn.id = "gpStartSyncBtn";
    startBtn.disabled = !authStatus.connected || !store.primaryRootId || Boolean(store.primaryRoot?.isInaccessible)
      || (gpState.scopeMode === "manual" && pendingCount === 0);
    startBtn.textContent = t("BtnStartGoogleSync");
    startBtn.addEventListener("click", () => {
      gpState.actionError = "";
      runCommand(
        startBtn,
        async () => {
          const p = store.preferences || {};
          const payload = {
            libraryId: store.primaryRootId,
            proxy: p.googlePhotosProxy || null,
            threads: p.googlePhotosThreads ?? 3,
            timeoutSeconds: p.googlePhotosTimeoutSeconds ?? 60,
            unlimitedQuality: (p.googlePhotosQuality || "unlimited") === "unlimited",
            storageSaver: p.googlePhotosQuality === "storageSaver",
            skipExistingFilenames: Boolean(p.googlePhotosSkipExistingFilenames),
            scopeMode: gpState.scopeMode,
            targetRelativePaths: gpState.scopeMode === "manual" ? pendingRelativePaths() : null,
            selectedSubfolders: gpState.scopeMode !== "custom" && gpState.selectedSubfolders.size > 0
              ? Array.from(gpState.selectedSubfolders)
              : null,
            dateFrom: gpState.scopeMode !== "custom" && gpState.dateFrom ? new Date(gpState.dateFrom).toISOString() : null,
            dateTo: gpState.scopeMode !== "custom" && gpState.dateTo ? new Date(gpState.dateTo).toISOString() : null,
            customTargetPath: gpState.scopeMode === "custom" ? gpState.customTargetPath.trim() : null,
            albumMode: gpState.albumMode,
            customAlbumName: gpState.albumMode === "custom" ? gpState.customAlbumName.trim() : null
          };
          const task = await taskApi.startGooglePhotosSync(payload);
          taskRegistry.upsertTask(task, true);
        },
        (err) => {
          gpState.actionError = err.message || tError(err.code);
          render();
        }
      );
    });
    actionRow.appendChild(startBtn);
  }

  if (!activeTask && latestTask && latestTask.failedCount > 0) {
    const retryBtn = document.createElement("button");
    retryBtn.type = "button";
    retryBtn.className = "tool-btn";
    retryBtn.id = "gpRetryFailedBtn";
    retryBtn.textContent = `${t("BtnRetryFailed")} (${latestTask.failedCount})`;
    retryBtn.addEventListener("click", () => {
      gpState.actionError = "";
      runCommand(
        retryBtn,
        async () => {
          const failedData = await taskApi.items(latestTask.taskId, "failed");
          const paths = (failedData?.items || [])
            .map((it) => it.targetPath || it.sourcePath)
            .filter(Boolean);
          if (paths.length === 0) return;
          const p = store.preferences || {};
          const task = await taskApi.startGooglePhotosSync({
            libraryId: store.primaryRootId,
            proxy: p.googlePhotosProxy || null,
            threads: p.googlePhotosThreads ?? 3,
            timeoutSeconds: p.googlePhotosTimeoutSeconds ?? 60,
            unlimitedQuality: (p.googlePhotosQuality || "unlimited") === "unlimited",
            storageSaver: p.googlePhotosQuality === "storageSaver",
            skipExistingFilenames: Boolean(p.googlePhotosSkipExistingFilenames),
            scopeMode: "manual",
            targetRelativePaths: paths
          });
          taskRegistry.upsertTask(task, true);
        },
        (err) => {
          gpState.actionError = err.message || tError(err.code);
          render();
        }
      );
    });
    actionRow.appendChild(retryBtn);
  }

  const logBtn = document.createElement("button");
  logBtn.type = "button";
  logBtn.className = "tool-btn";
  logBtn.textContent = t("HeroTransferLog");
  logBtn.addEventListener("click", () => {
    if (latestTask) openTaskDetailModal(latestTask.taskId, "all");
    else setDrawerOpen(true);
  });
  actionRow.appendChild(logBtn);

  optBody.appendChild(actionRow);

  if (gpState.actionError) {
    const errEl = document.createElement("div");
    errEl.className = "inline-status err";
    errEl.textContent = gpState.actionError;
    optBody.appendChild(errEl);
  }

  optCard.append(optHead, optBody);
  canvas.appendChild(optCard);
  updateEstimateEl();
}

function renderIPhoneSyncTab(canvas) {
  const activeTask = taskRegistry.getActiveByKind("IPhoneSync");
  const latestTask = taskRegistry.getLatestByKind("IPhoneSync");
  const pendingCount = (store.pendingItems || []).length;

  // Top green guide banner (WPF BannerIPhoneSyncGuide)
  const guideBanner = document.createElement("div");
  guideBanner.className = "inline-status ok";
  guideBanner.textContent = t("BannerIPhoneSyncGuide");
  canvas.appendChild(guideBanner);

  // Card 1: Restore Media Scope (WPF CardIPhoneRestoreScope)
  const scopeCard = document.createElement("div");
  scopeCard.className = "card";
  const scopeHead = document.createElement("div");
  scopeHead.className = "card-head";
  scopeHead.textContent = t("CardIPhoneRestoreScope");
  const scopeBody = document.createElement("div");
  scopeBody.className = "card-body stack";

  const baseTitle = document.createElement("div");
  baseTitle.className = "muted-text";
  baseTitle.style.fontWeight = "600";
  baseTitle.style.fontSize = "12.5px";
  baseTitle.textContent = t("LabelBaseScope");
  scopeBody.appendChild(baseTitle);

  const scopeStack = document.createElement("div");
  scopeStack.className = "radio-stack";
  for (const def of [
    { val: "all", label: t("ScopeRestoreAll") },
    { val: "manual", label: `${t("ScopeRestoreManual")} (${pendingCount})` }
  ]) {
    const row = document.createElement("label");
    row.className = "check-row";
    const radio = document.createElement("input");
    radio.type = "radio";
    radio.name = "iphoneScopeMode";
    radio.value = def.val;
    radio.checked = iphoneState.scopeMode === def.val;
    radio.addEventListener("change", () => {
      if (!radio.checked) return;
      iphoneState.scopeMode = def.val;
      render();
    });
    const span = document.createElement("span");
    span.textContent = def.label;
    row.append(radio, span);
    if (def.val === "manual") {
      const viewBtn = document.createElement("button");
      viewBtn.type = "button";
      viewBtn.className = "tool-btn";
      viewBtn.textContent = t("BtnViewEditPendingList");
      viewBtn.addEventListener("click", (e) => {
        e.preventDefault();
        openManualModal();
      });
      row.appendChild(viewBtn);
    }
    scopeStack.appendChild(row);
  }
  scopeBody.appendChild(scopeStack);
  scopeBody.appendChild(buildOverlayFilterBlock(iphoneState, () => {}));
  scopeCard.append(scopeHead, scopeBody);
  canvas.appendChild(scopeCard);

  // Card 2: Target Album & Restore Options (WPF CardIPhoneTargetAlbum)
  const targetCard = document.createElement("div");
  targetCard.className = "card";
  const targetHead = document.createElement("div");
  targetHead.className = "card-head";
  targetHead.textContent = t("CardIPhoneTargetAlbum");
  const body = document.createElement("div");
  body.className = "card-body stack";

  const folderModeStack = document.createElement("div");
  folderModeStack.className = "radio-stack";
  for (const opt of [
    { val: "yearMonth", label: t("FolderModeYearMonth") },
    { val: "flat", label: t("FolderModeFlat") }
  ]) {
    const row = document.createElement("label");
    row.className = "check-row";
    const radio = document.createElement("input");
    radio.type = "radio";
    radio.name = "iphoneAlbumMode";
    radio.value = opt.val;
    radio.checked = iphoneState.albumMode === opt.val;
    radio.addEventListener("change", () => {
      if (!radio.checked) return;
      iphoneState.albumMode = opt.val;
    });
    const span = document.createElement("span");
    span.textContent = opt.label;
    row.append(radio, span);
    folderModeStack.appendChild(row);
  }
  body.appendChild(folderModeStack);

  const folderGroup = document.createElement("div");
  folderGroup.className = "field-group";
  const folderLabel = document.createElement("label");
  folderLabel.textContent = t("LabelAppleDevicesDir");
  const folderRow = document.createElement("div");
  folderRow.className = "folder-browser-bar";
  const folderInput = document.createElement("input");
  folderInput.type = "text";
  folderInput.className = "field-input mono";
  folderInput.value = iphoneState.customSyncFolder;
  folderInput.addEventListener("input", () => {
    iphoneState.customSyncFolder = folderInput.value;
  });
  folderRow.appendChild(folderInput);
  if (store.settings?.localFsAvailable) {
    const browseBtn = document.createElement("button");
    browseBtn.type = "button";
    browseBtn.className = "tool-btn";
    browseBtn.textContent = t("BtnBrowseDir");
    browseBtn.addEventListener("click", () => {
      openFolderBrowserModal({
        initialPath: iphoneState.customSyncFolder || "",
        title: t("LabelAppleDevicesDir"),
        onSelect: (chosen) => {
          const prev = iphoneState.customSyncFolder.trim();
          if (prev && prev.toLowerCase() !== chosen.toLowerCase()) {
            openIPhoneFolderSwitchModal({
              oldFolder: prev,
              newFolder: chosen,
              onConfirmed: (finalPath) => {
                iphoneState.customSyncFolder = finalPath;
                render();
              }
            });
          } else {
            iphoneState.customSyncFolder = chosen;
            render();
          }
        }
      });
    });
    folderRow.appendChild(browseBtn);
  }
  folderGroup.append(folderLabel, folderRow);
  body.appendChild(folderGroup);

  const actionRow = document.createElement("div");
  actionRow.className = "action-row";

  if (activeTask) {
    const stopBtn = document.createElement("button");
    stopBtn.type = "button";
    stopBtn.className = "tool-btn danger";
    stopBtn.textContent = t("BtnStopIPhoneSync");
    stopBtn.addEventListener("click", () => {
      runCommand(stopBtn, async () => {
        const updated = await taskApi.cancel(activeTask.taskId);
        taskRegistry.upsertTask(updated, false);
      });
    });
    actionRow.appendChild(stopBtn);
  } else {
    const startBtn = document.createElement("button");
    startBtn.type = "button";
    startBtn.className = "tool-btn primary";
    startBtn.id = "iphoneSyncStartBtn";
    startBtn.disabled = !store.primaryRootId || Boolean(store.primaryRoot?.isInaccessible) || !iphoneState.connected || (iphoneState.scopeMode === "manual" && pendingCount === 0);
    startBtn.textContent = t("BtnStartIPhoneSync");
    startBtn.addEventListener("click", () => {
      iphoneState.actionError = "";
      runCommand(
        startBtn,
        async () => {
          const preflight = await runSyncPreflightGate({
            libraryId: store.primaryRootId,
            target: "iphone",
            scopeMode: iphoneState.scopeMode,
            targetRelativePaths: iphoneState.scopeMode === "manual" ? pendingRelativePaths() : null
          });
          if (!preflight.proceed) return;
          const task = await taskApi.startIPhoneSync({
            libraryId: store.primaryRootId,
            deviceModel: iphoneState.deviceModel.trim() || "iPhone",
            deviceUdid: iphoneState.deviceUdid || null,
            customSyncFolder: iphoneState.customSyncFolder.trim() || null,
            albumMode: iphoneState.albumMode,
            scopeMode: iphoneState.scopeMode,
            targetRelativePaths: iphoneState.scopeMode === "manual" ? preflight.paths : null,
            selectedSubfolders: iphoneState.selectedSubfolders.size > 0
              ? Array.from(iphoneState.selectedSubfolders)
              : null,
            dateFrom: iphoneState.dateFrom ? new Date(iphoneState.dateFrom).toISOString() : null,
            dateTo: iphoneState.dateTo ? new Date(iphoneState.dateTo).toISOString() : null
          });
          taskRegistry.upsertTask(task, true);
        },
        (err) => {
          iphoneState.actionError = err.message || tError(err.code);
          render();
        }
      );
    });
    actionRow.appendChild(startBtn);
  }

  const logBtn = document.createElement("button");
  logBtn.type = "button";
  logBtn.className = "tool-btn";
  logBtn.textContent = t("HeroTransferLog");
  logBtn.addEventListener("click", () => {
    if (latestTask) openTaskDetailModal(latestTask.taskId, "all");
    else setDrawerOpen(true);
  });
  actionRow.appendChild(logBtn);
  body.appendChild(actionRow);

  if (iphoneState.actionError) {
    const errEl = document.createElement("div");
    errEl.className = "inline-status err";
    errEl.textContent = iphoneState.actionError;
    body.appendChild(errEl);
  }

  if (latestTask && latestTask.state === "Completed") {
    const step2 = document.createElement("div");
    step2.className = "inline-status ok stack";
    const step2Title = document.createElement("strong");
    step2Title.textContent = t("IPhoneStep2CardTitle");
    const step2Text = document.createElement("div");
    step2Text.textContent = t("IPhoneStep2ReadyBanner");
    const h1 = document.createElement("div");
    h1.textContent = t("IPhoneStep2HintSelectPhotos");
    const h2 = document.createElement("div");
    h2.textContent = t("IPhoneStep2HintClickSync");
    step2.append(step2Title, step2Text, h1, h2);
    const folderToOpen = iphoneState.customSyncFolder.trim();
    if (folderToOpen && store.settings?.localFsAvailable) {
      const openBtn = document.createElement("button");
      openBtn.type = "button";
      openBtn.className = "tool-btn";
      openBtn.style.marginLeft = "10px";
      openBtn.textContent = t("IPhoneStep2OpenFolder");
      openBtn.addEventListener("click", () => {
        fsApi.reveal(folderToOpen).catch((err) => showToast(tError(err.code) || err.message, "err"));
      });
      step2.appendChild(openBtn);
    }
    body.appendChild(step2);
  }

  targetCard.append(targetHead, body);
  canvas.appendChild(targetCard);
}

function renderAndroidSyncTab(canvas) {
  syncAndroidPrefs();
  const activeTask = taskRegistry.getActiveByKind("AndroidSync");
  const latestTask = taskRegistry.getLatestByKind("AndroidSync");
  const pendingCount = (store.pendingItems || []).length;

  // Top green guide banner (WPF BannerAndroidSyncGuide)
  const guideBanner = document.createElement("div");
  guideBanner.className = "inline-status ok";
  guideBanner.textContent = t("BannerAndroidSyncGuide");
  canvas.appendChild(guideBanner);

  // Card 1: Android Device FTP Connection Parameters (WPF CardAndroidFtpConn)
  const ftpCard = document.createElement("div");
  ftpCard.className = "card";
  const head = document.createElement("div");
  head.className = "card-head card-head-row";
  const title = document.createElement("span");
  title.textContent = t("CardAndroidFtpConn");
  const discoverBtn = document.createElement("button");
  discoverBtn.type = "button";
  discoverBtn.className = "tool-btn";
  discoverBtn.textContent = t("BtnDiscoverLan");
  discoverBtn.addEventListener("click", () => {
    androidState.actionError = "";
    runCommand(
      discoverBtn,
      async () => {
        const res = await deviceApi.discoverAndroid(Number(androidState.port) || 2121);
        androidState.discoveredHosts = Array.isArray(res?.devices)
          ? res.devices
          : (Array.isArray(res?.hosts) ? res.hosts : []);
        if (androidState.discoveredHosts.length > 0) {
          androidState.host = androidState.discoveredHosts[0].host || androidState.discoveredHosts[0];
        } else {
          androidState.actionError = t("DiscoverNoDevices");
        }
        render();
      },
      (err) => {
        androidState.actionError = err.message || tError(err.code);
        render();
      }
    );
  });
  head.append(title, discoverBtn);

  const ftpBody = document.createElement("div");
  ftpBody.className = "card-body stack";

  const grid = document.createElement("div");
  grid.className = "grid-2";

  const fields = [
    { label: t("LabelPhoneIp"), type: "text", cls: "field-input mono", val: androidState.host, onInput: (v) => { androidState.host = v; } },
    { label: t("LabelFtpPort"), type: "number", cls: "field-input mono", val: String(androidState.port), onInput: (v) => { androidState.port = Number(v) || 2121; } },
    { label: t("LabelFtpUsername"), type: "text", cls: "field-input", val: androidState.username, onInput: (v) => { androidState.username = v; } },
    { label: t("LabelFtpPassword"), type: "password", cls: "field-input", val: androidState.password, placeholder: store.preferences.androidFtpHasPassword ? t("PasswordSavedPlaceholder") : "", onInput: (v) => { androidState.password = v; } }
  ];
  for (const f of fields) {
    const fg = document.createElement("div");
    fg.className = "field-group";
    const lbl = document.createElement("label");
    lbl.textContent = f.label;
    const inp = document.createElement("input");
    inp.type = f.type;
    inp.className = f.cls;
    inp.value = f.val;
    if (f.placeholder) inp.placeholder = f.placeholder;
    inp.addEventListener("input", () => f.onInput(inp.value));
    fg.append(lbl, inp);
    grid.appendChild(fg);
  }
  ftpBody.appendChild(grid);

  const dirRow = document.createElement("div");
  dirRow.className = "action-row";
  const dirLabel = document.createElement("label");
  dirLabel.textContent = t("AndroidTargetDirLabel");
  const dirInput = document.createElement("input");
  dirInput.type = "text";
  dirInput.className = "field-input mono grow";
  dirInput.value = androidState.remoteTargetDir || "/DCIM/PicHarbor/";
  dirInput.readOnly = true;
  dirInput.title = t("AndroidTargetDirFixedHint");
  const testConnBtn = document.createElement("button");
  testConnBtn.type = "button";
  testConnBtn.className = "tool-btn";
  testConnBtn.textContent = t("BtnTestConnection");
  const testStatusEl = document.createElement("span");
  testStatusEl.className = "inline-status hidden";
  testConnBtn.addEventListener("click", () => {
    runCommand(
      testConnBtn,
      async () => {
        testStatusEl.className = "inline-status";
        testStatusEl.textContent = t("AndroidFtpTestRunning");
        await deviceApi.listAndroidAlbums({
          host: androidState.host.trim(),
          port: Number(androidState.port) || 2121,
          username: androidState.username.trim() || "anonymous",
          password: androidState.password || null
        });
        testStatusEl.className = "inline-status ok";
        testStatusEl.textContent = t("AndroidFtpTestOk");
      },
      (err) => {
        testStatusEl.className = "inline-status err";
        testStatusEl.textContent = err.message || tError(err.code) || t("AndroidFtpTestFailPlain");
      }
    );
  });
  dirRow.append(dirLabel, dirInput, testConnBtn);
  ftpBody.append(dirRow, testStatusEl);
  ftpCard.append(head, ftpBody);
  canvas.appendChild(ftpCard);

  // Card 2: Restore Scope & Filtering (WPF CardAndroidRestoreScope)
  const card = document.createElement("div");
  card.className = "card";
  const scopeHead = document.createElement("div");
  scopeHead.className = "card-head";
  scopeHead.textContent = t("CardAndroidRestoreScope");
  const body = document.createElement("div");
  body.className = "card-body stack";

  const baseTitle = document.createElement("div");
  baseTitle.className = "muted-text";
  baseTitle.style.fontWeight = "600";
  baseTitle.style.fontSize = "12.5px";
  baseTitle.textContent = t("LabelBaseScope");
  body.appendChild(baseTitle);

  const scopeStack = document.createElement("div");
  scopeStack.className = "radio-stack";
  for (const def of [
    { val: "all", label: t("ScopeAndroidRestoreAll") },
    { val: "manual", label: `${t("ScopeAndroidRestoreManual")} (${pendingCount})` }
  ]) {
    const row = document.createElement("label");
    row.className = "check-row";
    const radio = document.createElement("input");
    radio.type = "radio";
    radio.name = "androidScopeMode";
    radio.value = def.val;
    radio.checked = androidState.scopeMode === def.val;
    radio.addEventListener("change", () => {
      if (!radio.checked) return;
      androidState.scopeMode = def.val;
      render();
    });
    const span = document.createElement("span");
    span.textContent = def.label;
    row.append(radio, span);
    if (def.val === "manual") {
      const viewBtn = document.createElement("button");
      viewBtn.type = "button";
      viewBtn.className = "tool-btn";
      viewBtn.textContent = t("BtnViewEditPendingList");
      viewBtn.addEventListener("click", (e) => {
        e.preventDefault();
        openManualModal();
      });
      row.appendChild(viewBtn);
    }
    scopeStack.appendChild(row);
  }
  body.appendChild(scopeStack);
  body.appendChild(buildOverlayFilterBlock(androidState, () => {}));

  const actionRow = document.createElement("div");
  actionRow.className = "action-row";

  if (activeTask) {
    const stopBtn = document.createElement("button");
    stopBtn.type = "button";
    stopBtn.className = "tool-btn danger";
    stopBtn.textContent = t("BtnStopAndroidSync");
    stopBtn.addEventListener("click", () => {
      runCommand(stopBtn, async () => {
        const updated = await taskApi.cancel(activeTask.taskId);
        taskRegistry.upsertTask(updated, false);
      });
    });
    actionRow.appendChild(stopBtn);
  } else {
    const primaryRoot = store.primaryRoot;
    const startBtn = document.createElement("button");
    startBtn.type = "button";
    startBtn.className = "tool-btn primary";
    startBtn.id = "androidSyncStartBtn";
    startBtn.disabled = !store.primaryRootId || primaryRoot?.isInaccessible || !androidState.host.trim()
      || (androidState.scopeMode === "manual" && pendingCount === 0);
    startBtn.textContent = t("BtnStartAndroidSync");
    startBtn.addEventListener("click", () => {
      androidState.actionError = "";
      runCommand(
        startBtn,
        async () => {
          const identity = await verifyOrBindDeviceIdentity({
            libraryId: store.primaryRootId,
            platform: "android",
            model: androidState.deviceModel || "Android",
            host: androidState.host.trim(),
            port: Number(androidState.port) || 2121,
            username: androidState.username.trim() || "anonymous",
            password: androidState.password || "",
            writeToFtp: true
          });
          if (!identity?.ok) return;
          const preflight = await runSyncPreflightGate({
            libraryId: store.primaryRootId,
            target: "android",
            scopeMode: androidState.scopeMode,
            targetRelativePaths: androidState.scopeMode === "manual" ? pendingRelativePaths() : null
          });
          if (!preflight.proceed) return;
          const task = await taskApi.startAndroidSync({
            libraryId: store.primaryRootId,
            host: androidState.host.trim(),
            port: Number(androidState.port) || 2121,
            username: androidState.username.trim() || "anonymous",
            password: androidState.password || null,
            remoteTargetDir: androidState.remoteTargetDir,
            deviceId: identity.mode === "temporary" ? identity.udid : (identity.deviceCode || null),
            restoreMode: androidState.restoreMode,
            confirmIdentityMismatch: androidState.confirmIdentityMismatch,
            scopeMode: androidState.scopeMode,
            targetRelativePaths: androidState.scopeMode === "manual" ? preflight.paths : null,
            selectedSubfolders: androidState.selectedSubfolders.size > 0
              ? Array.from(androidState.selectedSubfolders)
              : null,
            dateFrom: androidState.dateFrom ? new Date(androidState.dateFrom).toISOString() : null,
            dateTo: androidState.dateTo ? new Date(androidState.dateTo).toISOString() : null
          });
          taskRegistry.upsertTask(task, true);
        },
        (err) => {
          androidState.actionError = err.message || tError(err.code);
          render();
        }
      );
    });
    actionRow.appendChild(startBtn);
  }

  const logBtn = document.createElement("button");
  logBtn.type = "button";
  logBtn.className = "tool-btn";
  logBtn.textContent = t("HeroTransferLog");
  logBtn.addEventListener("click", () => {
    if (latestTask) openTaskDetailModal(latestTask.taskId, "all");
    else setDrawerOpen(true);
  });
  actionRow.appendChild(logBtn);
  body.appendChild(actionRow);

  if (androidState.actionError) {
    const errEl = document.createElement("div");
    errEl.className = "inline-status err";
    errEl.textContent = androidState.actionError;
    body.appendChild(errEl);
  }

  card.append(scopeHead, body);
  canvas.appendChild(card);
}

function render() {
  const canvas = document.getElementById("syncCanvas");
  if (!canvas) return;

  canvas.innerHTML = "";
  const sub = store.syncSubTab;
  if (sub === "iphone") {
    renderIPhoneSyncTab(canvas);
  } else if (sub === "android") {
    renderAndroidSyncTab(canvas);
  } else {
    renderGoogleTab(canvas);
  }
}

export function initSyncView() {
  store.on("nav", () => {
    render();
    if (store.authenticated && store.tab === "sync") {
      if (store.syncSubTab === "google") {
        loadAuthStatus();
        scheduleEstimate();
      } else if (store.syncSubTab === "iphone") {
        probeIPhoneForSync();
      }
    }
  });

  store.on("auth", () => {
    if (!store.authenticated) {
      stopBrowserLoginPolling();
      authStatus.loaded = false;
      subfolders = [];
      estimate = null;
      return;
    }
    loadAuthStatus();
    loadSubfolders();
  });

  store.on("root", () => {
    gpState.selectedSubfolders.clear();
    iphoneState.selectedSubfolders.clear();
    androidState.selectedSubfolders.clear();
    loadSubfolders();
  });

  store.on("pending", () => {
    render();
    scheduleEstimate();
  });

  store.on("preferences", () => {
    syncAndroidPrefs();
    render();
  });

  store.on("lang", render);
  taskRegistry.on("change", () => {
    if (store.tab === "sync") render();
  });

  render();
}
