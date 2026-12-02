import { deviceApi, fsApi, googleApi, runCommand, taskApi } from "../api.js";
import { openFolderBrowserModal } from "../components/folder-browser-modal.js";
import { openManualModal } from "../components/manual-modal.js";
import { showToast } from "../components/modal-stack.js";
import { renderScopeTree } from "../components/scope-tree.js";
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

function buildBookmarkletHref() {
  const copiedMsg = JSON.stringify(t("BookmarkletCopied"));
  const promptMsg = JSON.stringify(t("BookmarkletPrompt"));
  const httpOnlyMsg = JSON.stringify(t("BookmarkletHttpOnly"));
  const code = `(function(){var m=document.cookie.match(/(?:^|;\\s*)oauth_token=([^;]+)/);if(m&&m[1]){var v=decodeURIComponent(m[1]);if(navigator.clipboard&&navigator.clipboard.writeText){navigator.clipboard.writeText(v).then(function(){alert(${copiedMsg});},function(){prompt(${promptMsg},v);});}else{prompt(${promptMsg},v);}}else{alert(${httpOnlyMsg});}})();`;
  return `javascript:${encodeURIComponent(code)}`;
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
  const sizeText = formatBytes(estimate.totalBytes ?? 0);
  if (itemCount !== totalFiles) {
    el.textContent = t("GoogleEstimateWithFilesFormat", itemCount, totalFiles, sizeText);
  } else {
    el.textContent = t("GoogleEstimateFormat", itemCount, sizeText);
  }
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

  const linkRow = document.createElement("div");
  linkRow.className = "action-row";

  const openLink = document.createElement("a");
  openLink.className = "tool-btn";
  openLink.href = authStatus.authUrl || "https://accounts.google.com/EmbeddedSetup";
  openLink.target = "_blank";
  openLink.rel = "noopener noreferrer";
  openLink.textContent = t("BtnOpenGoogleAuth");

  const bmLink = document.createElement("a");
  bmLink.className = "tool-btn";
  bmLink.href = buildBookmarkletHref();
  bmLink.textContent = t("BtnBookmarklet");
  bmLink.addEventListener("click", (e) => {
    e.preventDefault();
  });

  linkRow.append(openLink, bmLink);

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
  wrap.append(linkRow, form);
  return wrap;
}

function buildOverlayFilterBlock(stateObj, onChanged) {
  const wrap = document.createElement("div");
  wrap.className = "stack";

  const dateRow = document.createElement("div");
  dateRow.className = "grid-2";

  const fromGroup = document.createElement("div");
  fromGroup.className = "field-group";
  const fromLabel = document.createElement("label");
  fromLabel.textContent = t("FieldDateFrom");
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
  toLabel.textContent = t("FieldDateTo");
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
  wrap.appendChild(dateRow);

  if (subfolders.length > 0) {
    const treeWrap = document.createElement("div");
    treeWrap.className = "scope-tree-box";
    renderScopeTree(treeWrap, subfolders, stateObj.selectedSubfolders, onChanged);
    wrap.appendChild(treeWrap);
  }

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
  accTitle.textContent = t("GoogleAccountTitle");
  const proxyLinkBtn = document.createElement("button");
  proxyLinkBtn.type = "button";
  proxyLinkBtn.className = "tool-btn";
  proxyLinkBtn.textContent = proxyVal ? `${t("FieldProxy")}: ${proxyVal}` : t("ProxyDirect");
  proxyLinkBtn.addEventListener("click", () => store.navigate("settings", "sync"));
  accHead.append(accTitle, proxyLinkBtn);

  const accBody = document.createElement("div");
  accBody.className = "card-body stack";

  const statusRow = document.createElement("div");
  statusRow.className = "action-row";
  const pill = document.createElement("span");
  pill.className = `pill ${authStatus.connected ? "ok" : ""}`;
  pill.textContent = authStatus.connected
    ? (authStatus.email || t("StatusConnected"))
    : t("GoogleSignedOut");
  statusRow.appendChild(pill);

  if (authStatus.connected) {
    const logoutBtn = document.createElement("button");
    logoutBtn.type = "button";
    logoutBtn.className = "tool-btn danger";
    logoutBtn.textContent = t("SignOut");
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
  optHead.textContent = t("GoogleSyncOptionsTitle");

  const optBody = document.createElement("div");
  optBody.className = "card-body stack";

  // Scope radios
  const scopeStack = document.createElement("div");
  scopeStack.className = "radio-stack";
  for (const def of [
    { val: "all", label: t("GoogleStrategyAll") },
    { val: "manual", label: `${t("GoogleStrategyManual")} (${pendingCount})` },
    { val: "custom", label: t("GoogleStrategyCustom") }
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

  // Album mode
  const albumRow = document.createElement("div");
  albumRow.className = "form-row";
  const albumLabel = document.createElement("label");
  albumLabel.textContent = t("GoogleAlbumModeTitle");
  const albumSelect = document.createElement("select");
  albumSelect.className = "field-select";
  for (const opt of [
    { val: "none", label: t("GoogleAlbumLibrary") },
    { val: "yearMonth", label: t("GoogleAlbumYearMonth") },
    { val: "custom", label: t("GoogleAlbumCustom") }
  ]) {
    const o = document.createElement("option");
    o.value = opt.val;
    o.textContent = opt.label;
    o.selected = gpState.albumMode === opt.val;
    albumSelect.appendChild(o);
  }
  albumSelect.addEventListener("change", () => {
    gpState.albumMode = albumSelect.value;
    render();
  });
  albumRow.append(albumLabel, albumSelect);
  optBody.appendChild(albumRow);

  if (gpState.albumMode === "custom") {
    const albumNameInput = document.createElement("input");
    albumNameInput.type = "text";
    albumNameInput.className = "field-input";
    albumNameInput.placeholder = t("FieldCustomAlbumName");
    albumNameInput.value = gpState.customAlbumName;
    albumNameInput.addEventListener("input", () => {
      gpState.customAlbumName = albumNameInput.value;
    });
    optBody.appendChild(albumNameInput);
  }

  // Estimate + Actions
  const estLine = document.createElement("div");
  estLine.className = "mono muted-text";
  estLine.id = "gpEstimateText";
  optBody.appendChild(estLine);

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
    startBtn.textContent = t("BtnStartSync");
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

  const card = document.createElement("div");
  card.className = "card";
  const head = document.createElement("div");
  head.className = "card-head";
  head.textContent = t("SubSyncToIPhone");

  const body = document.createElement("div");
  body.className = "card-body stack";

  const grid = document.createElement("div");
  grid.className = "grid-2";

  const modelGroup = document.createElement("div");
  modelGroup.className = "field-group";
  const modelLabel = document.createElement("label");
  modelLabel.textContent = t("FieldDeviceModel");
  const modelInput = document.createElement("input");
  modelInput.type = "text";
  modelInput.className = "field-input";
  modelInput.value = iphoneState.deviceModel;
  modelInput.addEventListener("input", () => {
    iphoneState.deviceModel = modelInput.value;
  });
  modelGroup.append(modelLabel, modelInput);

  const albumGroup = document.createElement("div");
  albumGroup.className = "field-group";
  const albumLabel = document.createElement("label");
  albumLabel.textContent = t("IPhoneAlbumModeLabel");
  const albumSelect = document.createElement("select");
  albumSelect.className = "field-select";
  for (const opt of [
    { val: "yearMonth", label: t("IPhoneAlbumYearMonth") },
    { val: "flat", label: t("IPhoneAlbumFlat") }
  ]) {
    const o = document.createElement("option");
    o.value = opt.val;
    o.textContent = opt.label;
    o.selected = iphoneState.albumMode === opt.val;
    albumSelect.appendChild(o);
  }
  albumSelect.addEventListener("change", () => {
    iphoneState.albumMode = albumSelect.value;
  });
  albumGroup.append(albumLabel, albumSelect);

  grid.append(modelGroup, albumGroup);
  body.appendChild(grid);

  const folderGroup = document.createElement("div");
  folderGroup.className = "field-group";
  const folderLabel = document.createElement("label");
  folderLabel.textContent = t("FieldCustomSyncFolder");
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
    browseBtn.textContent = t("BtnBrowse");
    browseBtn.addEventListener("click", () => {
      openFolderBrowserModal({
        initialPath: iphoneState.customSyncFolder || "",
        title: t("FieldCustomSyncFolder"),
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

  const scopeStack = document.createElement("div");
  scopeStack.className = "radio-stack";
  for (const def of [
    { val: "all", label: t("GoogleStrategyAll") },
    { val: "manual", label: `${t("GoogleStrategyManual")} (${pendingCount})` }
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
      viewBtn.textContent = t("ManualModalTitle");
      viewBtn.addEventListener("click", (e) => {
        e.preventDefault();
        openManualModal();
      });
      row.appendChild(viewBtn);
    }
    scopeStack.appendChild(row);
  }
  body.appendChild(scopeStack);
  body.appendChild(buildOverlayFilterBlock(iphoneState, () => {}));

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
    startBtn.id = "iphoneSyncStartBtn";
    startBtn.disabled = !store.primaryRootId || Boolean(store.primaryRoot?.isInaccessible) || !iphoneState.connected || (iphoneState.scopeMode === "manual" && pendingCount === 0);
    startBtn.textContent = t("BtnStartSync");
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
    step2.className = "inline-status ok";
    const step2Text = document.createElement("span");
    step2Text.textContent = t("IPhoneSyncStep2Guide");
    step2.appendChild(step2Text);
    const folderToOpen = iphoneState.customSyncFolder.trim();
    if (folderToOpen && store.settings?.localFsAvailable) {
      const openBtn = document.createElement("button");
      openBtn.type = "button";
      openBtn.className = "tool-btn";
      openBtn.style.marginLeft = "10px";
      openBtn.textContent = t("BtnRevealInExplorer");
      openBtn.addEventListener("click", () => {
        fsApi.reveal(folderToOpen).catch((err) => showToast(tError(err.code) || err.message, "err"));
      });
      step2.appendChild(openBtn);
    }
    body.appendChild(step2);
  }

  card.append(head, body);
  canvas.appendChild(card);
}

function renderAndroidSyncTab(canvas) {
  syncAndroidPrefs();
  const activeTask = taskRegistry.getActiveByKind("AndroidSync");
  const latestTask = taskRegistry.getLatestByKind("AndroidSync");
  const pendingCount = (store.pendingItems || []).length;

  const card = document.createElement("div");
  card.className = "card";
  const head = document.createElement("div");
  head.className = "card-head card-head-row";
  const title = document.createElement("span");
  title.textContent = t("SubSyncToAndroid");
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

  const body = document.createElement("div");
  body.className = "card-body stack";

  const grid = document.createElement("div");
  grid.className = "grid-2";

  const fields = [
    { label: t("FieldHost"), type: "text", cls: "field-input mono", val: androidState.host, onInput: (v) => { androidState.host = v; } },
    { label: t("FieldPort"), type: "number", cls: "field-input mono", val: String(androidState.port), onInput: (v) => { androidState.port = Number(v) || 2121; } },
    { label: t("FieldUsername"), type: "text", cls: "field-input", val: androidState.username, onInput: (v) => { androidState.username = v; } },
    { label: t("FieldPassword"), type: "password", cls: "field-input", val: androidState.password, placeholder: store.preferences.androidFtpHasPassword ? t("PasswordSavedPlaceholder") : "", onInput: (v) => { androidState.password = v; } }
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
  body.appendChild(grid);

  const modeGrid = document.createElement("div");
  modeGrid.className = "grid-2";

  const dirGroup = document.createElement("div");
  dirGroup.className = "field-group";
  const dirLabel = document.createElement("label");
  dirLabel.textContent = t("FieldTargetDir");
  const dirInput = document.createElement("input");
  dirInput.type = "text";
  dirInput.className = "field-input mono";
  dirInput.value = androidState.remoteTargetDir;
  dirInput.readOnly = true;
  dirGroup.append(dirLabel, dirInput);

  const rmGroup = document.createElement("div");
  rmGroup.className = "field-group";
  const rmLabel = document.createElement("label");
  rmLabel.textContent = t("AndroidRestoreModeLabel");
  const rmSelect = document.createElement("select");
  rmSelect.className = "field-select";
  for (const opt of [
    { val: "default", label: t("AndroidRestoreDefault") },
    { val: "historical", label: t("AndroidRestoreHistorical") }
  ]) {
    const o = document.createElement("option");
    o.value = opt.val;
    o.textContent = opt.label;
    o.selected = androidState.restoreMode === opt.val;
    rmSelect.appendChild(o);
  }
  rmSelect.addEventListener("change", () => {
    androidState.restoreMode = rmSelect.value;
  });
  rmGroup.append(rmLabel, rmSelect);
  modeGrid.append(dirGroup, rmGroup);
  body.appendChild(modeGrid);

  const confirmRow = document.createElement("label");
  confirmRow.className = "check-row";
  const confirmCb = document.createElement("input");
  confirmCb.type = "checkbox";
  confirmCb.checked = androidState.confirmIdentityMismatch;
  confirmCb.addEventListener("change", () => {
    androidState.confirmIdentityMismatch = confirmCb.checked;
  });
  const confirmSpan = document.createElement("span");
  confirmSpan.textContent = t("ConfirmIdentityMismatchOption");
  confirmRow.append(confirmCb, confirmSpan);
  body.appendChild(confirmRow);

  const scopeStack = document.createElement("div");
  scopeStack.className = "radio-stack";
  for (const def of [
    { val: "all", label: t("GoogleStrategyAll") },
    { val: "manual", label: `${t("GoogleStrategyManual")} (${pendingCount})` }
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
      viewBtn.textContent = t("ManualModalTitle");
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
    stopBtn.textContent = t("BtnStop");
    stopBtn.addEventListener("click", () => {
      runCommand(stopBtn, async () => {
        const updated = await taskApi.cancel(activeTask.taskId);
        taskRegistry.upsertTask(updated, false);
      });
    });
    actionRow.appendChild(stopBtn);
  } else {
    const primaryRoot = store.getPrimaryRoot();
    const startBtn = document.createElement("button");
    startBtn.type = "button";
    startBtn.className = "tool-btn primary";
    startBtn.id = "androidSyncStartBtn";
    startBtn.disabled = !store.primaryRootId || primaryRoot?.isInaccessible || !androidState.host.trim()
      || (androidState.scopeMode === "manual" && pendingCount === 0);
    startBtn.textContent = t("BtnStartSync");
    startBtn.addEventListener("click", () => {
      androidState.actionError = "";
      runCommand(
        startBtn,
        async () => {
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

  card.append(head, body);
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
