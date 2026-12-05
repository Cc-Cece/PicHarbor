import { deviceApi, deviceIdentityApi, fsApi, libraryApi, runCommand, taskApi, wirelessApi } from "../api.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { icon } from "../components/icons.js";
import { openManualModal } from "../components/manual-modal.js";
import { openTaskDetailModal, setDrawerOpen } from "../components/task-dock.js";
import { taskRegistry } from "../task-registry.js";
import { getVaultStatus, openVaultUnlockOverlay } from "../components/vault-overlay.js";
import { verifyOrBindDeviceIdentity } from "../components/device-identity-modal.js";
import { createLoadingOverlay, scheduleInlineLoading } from "../components/loading-indicator.js";
import { pushModal, showToast } from "../components/modal-stack.js";

const IPHONE_POLL_MS = 3000;
const WIRELESS_POLL_MS = 3000;

let pollTimer = null;
let wirelessPollTimer = null;
let probingIPhone = false;
let wirelessStatus = {
  running: false,
  port: 0,
  code: null,
  qrText: null,
  qrSvgDataUri: null,
  addresses: [],
  fingerprint: null,
  statusText: null,
  peers: [],
  offers: [],
  recentLogs: []
};
const promptedOfferIds = new Set();
let lastWirelessStatusText = "";
let iphoneProbe = {
  connected: false,
  deviceName: null,
  udid: null,
  productType: null,
  statusCode: "not_connected",
  message: null
};

let statsData = null;
let statsErrorCode = null;
let statsLoading = false;
let statsLastFetchAt = 0;
let statsLastFingerprint = "";
const STATS_MIN_REFRESH_MS = 15000;
let activeLibraryCheckTask = null;
let heroError = "";

const iphoneScopeState = {
  scopeMode: "all", // "all" | "date" | "folder" | "manual"
  dateFrom: "",
  dateTo: "",
  selectedSubfolders: [],
  includeUndated: true
};

const androidState = {
  host: "",
  port: 2121,
  username: "anonymous",
  password: "",
  deviceModel: "Android",
  scopeMode: "default", // "default" | "all" | "date" | "advanced" | "manual"
  albums: [],
  selectedAlbumPaths: ["/DCIM/Camera"],
  customAlbumPaths: [],
  albumsScanned: false,
  discoveredHosts: [],
  includePhotos: true,
  includeVideos: true,
  includeScreenshots: true,
  includeHeic: true,
  ignoreSmallImages: true,
  minImageKb: 100,
  includeUndated: true,
  groupByDevice: true,
  dateFrom: "",
  dateTo: ""
};

let selectedWirelessPeerId = null;
const wirelessScopeState = {
  mode: "default", // "default" | "all" | "date" | "advanced"
  albums: [],
  dateEnabled: false,
  from: "",
  to: "",
  photos: true,
  videos: true,
  ignoreSmallImages: true,
  minImageKb: 100,
  filterCache: true,
  catalog: null
};

function computeDatePreset(preset) {
  const now = new Date();
  const fmt = (d) => d.toISOString().slice(0, 10);
  const to = fmt(now);
  if (preset === "30d") {
    const d = new Date(now);
    d.setDate(d.getDate() - 30);
    return { from: fmt(d), to };
  }
  if (preset === "90d") {
    const d = new Date(now);
    d.setDate(d.getDate() - 90);
    return { from: fmt(d), to };
  }
  if (preset === "1y") {
    const d = new Date(now);
    d.setFullYear(d.getFullYear() - 1);
    return { from: fmt(d), to };
  }
  if (preset === "thisYear") {
    return { from: `${now.getFullYear()}-01-01`, to };
  }
  return { from: "", to: "" };
}

function pendingRelativePathsForBackup() {
  return (store.pendingItems || [])
    .map((it) => it.relativePath || it.selectionKey || it.key)
    .filter(Boolean);
}

function formatIPhoneScopeSummary() {
  if (iphoneScopeState.scopeMode === "date") {
    const range = `${iphoneScopeState.dateFrom || "—"} ~ ${iphoneScopeState.dateTo || "—"}`;
    const undated = iphoneScopeState.includeUndated ? t("ScopeUndatedInclude") : t("ScopeUndatedSkip");
    return `${t("ScopeModalDateRange")}: ${range} · ${undated}`;
  }
  if (iphoneScopeState.scopeMode === "folder") {
    const list = iphoneScopeState.selectedSubfolders;
    return list.length > 0
      ? `${t("LabelSubfolderFilter")}: ${list.join(", ")}`
      : t("ScopeModalFull");
  }
  if (iphoneScopeState.scopeMode === "manual") {
    return `${t("ScopeGoogleManual")} (${(store.pendingItems || []).length})`;
  }
  return t("ScopeModalFull");
}

function formatAndroidScopeSummary() {
  const modeLabel = {
    default: t("ScopeModalDefaultMode"),
    all: t("ScopeModalAllMode"),
    date: t("ScopeModalDateRange"),
    advanced: t("ScopeModalAdvanced"),
    manual: `${t("ScopeGoogleManual")} (${(store.pendingItems || []).length})`
  }[androidState.scopeMode] || t("ScopeModalDefaultMode");
  const parts = [modeLabel];
  if (androidState.scopeMode === "date" && (androidState.dateFrom || androidState.dateTo)) {
    parts.push(`${androidState.dateFrom || "—"} ~ ${androidState.dateTo || "—"}`);
  }
  if (androidState.scopeMode !== "manual") {
    parts.push(`${androidState.selectedAlbumPaths.length} ${t("FieldAlbums")}`);
  }
  if (androidState.ignoreSmallImages) {
    parts.push(`≥${androidState.minImageKb} KB`);
  }
  return parts.join(" · ");
}

function formatWirelessScopeSummary() {
  const modeLabel = {
    default: t("PairDefault"),
    all: t("ScopeModalAllMode"),
    date: t("ScopeModalDateRange"),
    advanced: t("PairAdvanced")
  }[wirelessScopeState.mode] || t("PairDefault");
  const parts = [modeLabel];
  if (wirelessScopeState.dateEnabled && (wirelessScopeState.from || wirelessScopeState.to)) {
    parts.push(`${wirelessScopeState.from || "—"} ~ ${wirelessScopeState.to || "—"}`);
  }
  if (wirelessScopeState.catalog && !wirelessScopeState.catalog.error) {
    const mb = ((wirelessScopeState.catalog.bytes || 0) / 1048576).toFixed(1);
    parts.push(`${wirelessScopeState.catalog.count ?? 0} · ${mb} MB`);
  }
  return parts.join(" · ");
}

let lastCompletedBackupIds = new Set();

function formatDateTime(iso) {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return String(iso);
  return d.toLocaleString();
}

function formatNumber(n) {
  return (Number(n) || 0).toLocaleString();
}

function syncAndroidDefaultsFromPrefs() {
  const p = store.preferences || {};
  if (!androidState.host && p.androidFtpHost) androidState.host = p.androidFtpHost;
  if (p.androidFtpPort) androidState.port = p.androidFtpPort;
  if (p.androidFtpUser) androidState.username = p.androidFtpUser;
  if (typeof p.groupMediaByDevice === "boolean") androidState.groupByDevice = p.groupMediaByDevice;
}

async function probeIPhone() {
  if (!store.authenticated || probingIPhone) return;
  probingIPhone = true;
  try {
    const res = await deviceApi.probeIPhone();
    iphoneProbe = {
      connected: Boolean(res?.connected),
      deviceName: res?.deviceName || null,
      udid: res?.udid || null,
      productType: res?.productType || null,
      statusCode: res?.statusCode || "not_connected",
      message: res?.message || null
    };
  } catch (_) {
    iphoneProbe = {
      connected: false,
      deviceName: null,
      udid: null,
      productType: null,
      statusCode: "not_connected",
      message: null
    };
  } finally {
    probingIPhone = false;
    renderHero();
  }
}

function updateIPhonePolling() {
  const shouldPoll =
    store.authenticated &&
    store.tab === "backup" &&
    store.deviceMode === "iphone" &&
    !document.hidden;

  if (shouldPoll && !pollTimer) {
    probeIPhone();
    pollTimer = setInterval(probeIPhone, IPHONE_POLL_MS);
  } else if (!shouldPoll && pollTimer) {
    clearInterval(pollTimer);
    pollTimer = null;
  }

  // Q3: Poll wireless globally while authenticated so incoming phone offers surface on any tab.
  const shouldPollWireless = store.authenticated && !document.hidden;

  if (shouldPollWireless && !wirelessPollTimer) {
    refreshWirelessStatus();
    wirelessPollTimer = setInterval(refreshWirelessStatus, WIRELESS_POLL_MS);
  } else if (!shouldPollWireless && wirelessPollTimer) {
    clearInterval(wirelessPollTimer);
    wirelessPollTimer = null;
  }
}

async function refreshWirelessStatus() {
  if (!store.authenticated) return;
  try {
    const res = await wirelessApi.status();
    if (res) {
      wirelessStatus = res;
      if (res.statusText && res.statusText !== lastWirelessStatusText) {
        lastWirelessStatusText = res.statusText;
        if (store.tab !== "backup" || store.deviceMode !== "pairing") {
          showToast(res.statusText, "info");
        }
      }
      if (res.running && Array.isArray(res.offers)) {
        for (const offer of res.offers) {
          if (!offer.accepted && !promptedOfferIds.has(offer.id)) {
            promptedOfferIds.add(offer.id);
            openIncomingOfferModal(offer);
            break;
          }
        }
      }
      if (store.tab === "backup" && store.deviceMode === "pairing") renderHero();
    }
  } catch (_) {}
}

function openIncomingOfferModal(offer) {
  const peer = (wirelessStatus.peers || []).find((p) => p.pairingId === offer.pairingId);
  const peerLabel = peer?.name || offer.pairingId.slice(0, 8);
  const body = document.createElement("div");
  body.className = "stack";
  body.innerHTML = `<p>${escapeHtml(t("WirelessOfferReceive", offer.count, peerLabel))}</p>`;

  const acceptBtn = document.createElement("button");
  acceptBtn.type = "button";
  acceptBtn.className = "tool-btn primary";
  acceptBtn.textContent = t("WirelessAccept");

  const rejectBtn = document.createElement("button");
  rejectBtn.type = "button";
  rejectBtn.className = "tool-btn danger";
  rejectBtn.textContent = t("WirelessReject");

  const modal = pushModal({
    title: t("OfferTitle") || t("WirelessCardTitle"),
    body,
    footer: [rejectBtn, acceptBtn]
  });

  acceptBtn.addEventListener("click", () => {
    runCommand(acceptBtn, async () => {
      const ok = await verifyWirelessOfferIdentity(offer);
      if (!ok) return;
      wirelessStatus = await wirelessApi.acceptOffer(offer.id, offer.pairingId);
      showToast(t("WirelessListening"), "ok");
      modal.close();
      if (store.tab === "backup" && store.deviceMode === "pairing") renderHero();
    });
  });
  rejectBtn.addEventListener("click", () => {
    runCommand(rejectBtn, async () => {
      wirelessStatus = await wirelessApi.rejectOffer(offer.id, offer.pairingId);
      modal.close();
      if (store.tab === "backup" && store.deviceMode === "pairing") renderHero();
    });
  });
}

function openWirelessConnectionModal() {
  const w = wirelessStatus;
  const body = document.createElement("div");
  body.className = "stack";
  if (w.running && w.qrSvgDataUri) {
    const qrWrap = document.createElement("div");
    qrWrap.className = "wireless-qr";
    qrWrap.innerHTML = `<img src="${w.qrSvgDataUri}" alt="QR" />`;
    body.appendChild(qrWrap);
  }
  const meta = document.createElement("div");
  meta.className = "stack";
  meta.innerHTML = `
    <div class="mono"><strong>${escapeHtml(t("WirelessCodeLabel"))}:</strong> ${escapeHtml(w.code || "—")}</div>
    <div class="muted-text mono">${escapeHtml(w.addresses?.length ? `${w.addresses[0]}:${w.port}` : "—")}</div>
    ${w.fingerprint ? `<div class="muted-text mono">${escapeHtml(w.fingerprint)}</div>` : ""}
  `;
  body.appendChild(meta);

  const refreshCodeBtn = document.createElement("button");
  refreshCodeBtn.type = "button";
  refreshCodeBtn.className = "tool-btn";
  refreshCodeBtn.textContent = t("PairNewCode") || t("BtnWirelessRefreshCode");
  refreshCodeBtn.disabled = !w.running;

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "tool-btn primary";
  closeBtn.textContent = t("CloseBtn");

  const modal = pushModal({
    title: t("PairConnectionInfo"),
    body,
    footer: [refreshCodeBtn, closeBtn]
  });
  refreshCodeBtn.addEventListener("click", () => {
    runCommand(refreshCodeBtn, async () => {
      wirelessStatus = await wirelessApi.refreshCode();
      modal.close();
      openWirelessConnectionModal();
      if (store.tab === "backup" && store.deviceMode === "pairing") renderHero();
    });
  });
  closeBtn.addEventListener("click", () => modal.close());
}

function openWirelessLogModal() {
  const logs = wirelessStatus.recentLogs || [];
  const body = document.createElement("div");
  body.className = "recycled-scroll-box mono";
  body.style.fontSize = "12px";
  body.textContent = logs.length > 0 ? logs.join("\n") : t("TaskManagerEmpty");

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "tool-btn primary";
  closeBtn.textContent = t("CloseBtn");

  const modal = pushModal({
    title: t("HeroTransferLog"),
    body,
    footer: [closeBtn]
  });
  closeBtn.addEventListener("click", () => modal.close());
}

async function loadStats({ force = false } = {}) {
  if (!store.authenticated) return;
  const rootId = store.primaryRootId;
  if (!rootId) {
    if (statsData !== null) {
      statsData = null;
      statsLastFingerprint = "";
      renderCanvas();
    }
    return;
  }

  const now = Date.now();
  if (!force && statsLastFetchAt > 0 && now - statsLastFetchAt < STATS_MIN_REFRESH_MS) {
    return;
  }
  if (statsLoading) return;

  statsLoading = true;
  statsLastFetchAt = now;
  statsErrorCode = null;
  try {
    const nextData = await libraryApi.stats(rootId);
    const nextFp = JSON.stringify(nextData);
    if (nextFp !== statsLastFingerprint) {
      statsData = nextData;
      statsLastFingerprint = nextFp;
      renderCanvas();
    }
  } catch (err) {
    const nextCode = err?.code || null;
    if (statsData !== null || statsErrorCode !== nextCode) {
      statsData = null;
      statsLastFingerprint = "";
      statsErrorCode = nextCode;
      renderCanvas();
    }
  } finally {
    statsLoading = false;
  }
}

function openStorageStatsHelpModal(highlightKey = null) {
  const s = statsData;
  const mediaTotal = s ? (s.itemCount ?? 0) : 0;
  const totalFiles = s ? (s.totalFiles ?? 0) : 0;
  const photos = s ? (s.standalonePhotosCount ?? 0) : 0;
  const livePhotos = s ? (s.livePhotosCount ?? 0) : 0;
  const videos = s ? (s.standaloneVideosCount ?? 0) : 0;
  const screenshots = s ? (s.screenshotsCount ?? 0) : 0;
  const liveMotion = s ? (s.liveMotionVideosCount ?? 0) : 0;
  const auxiliary = s ? (s.auxiliaryFilesCount ?? s.otherCount ?? 0) : 0;
  const totalSize = s ? (s.totalSizeText || "0 B") : "—";
  const freeSpace = s ? (s.availableFreeText || "—") : "—";

  const body = document.createElement("div");
  body.className = "stats-help-dialog";

  const intro = document.createElement("p");
  intro.className = "muted-text";
  intro.style.margin = "0 0 12px";
  intro.textContent = t("StorageStatsHelpIntro");
  body.appendChild(intro);

  const formulaBox = document.createElement("div");
  formulaBox.className = "stats-help-formula";
  formulaBox.innerHTML = `
    <div class="stats-help-formula-title">${escapeHtml(t("StorageStatsHelpFormulaHeading"))}</div>
    <div class="stats-help-formula-label">${escapeHtml(t("StorageStatsHelpFormulaMedia"))}</div>
    <div class="stats-help-formula-nums mono">${formatNumber(mediaTotal)} = ${formatNumber(photos)} + ${formatNumber(livePhotos)} + ${formatNumber(videos)} + ${formatNumber(screenshots)}</div>
    <div class="stats-help-formula-label">${escapeHtml(t("StorageStatsHelpFormulaFiles"))}</div>
    <div class="stats-help-formula-nums mono">${formatNumber(totalFiles)} = ${formatNumber(mediaTotal)} + ${formatNumber(liveMotion)} + ${formatNumber(auxiliary)}</div>
  `;
  body.appendChild(formulaBox);

  const items = [
    { key: "media", label: t("StatMediaItems"), value: `${formatNumber(mediaTotal)} ${t("UnitItem")}`, desc: t("TipStatMediaTotal") },
    { key: "files", label: t("StatTotalFiles"), value: formatNumber(totalFiles), desc: t("TipStatFileTotal") },
    { key: "photos", label: t("StatStandalonePhotos"), value: formatNumber(photos), desc: t("TipStatStandalonePhotos") },
    { key: "livePhotos", label: t("StatLivePhotos"), value: formatNumber(livePhotos), desc: t("TipStatLivePhotos") },
    { key: "videos", label: t("StatStandaloneVideos"), value: formatNumber(videos), desc: t("TipStatStandaloneVideos") },
    { key: "screenshots", label: t("StatScreenshots"), value: formatNumber(screenshots), desc: t("TipStatScreenshots") },
    { key: "auxiliary", label: t("StatAuxiliaryFiles"), value: formatNumber(auxiliary), desc: t("TipStatAuxiliaryFiles") },
    { key: "totalSize", label: t("ArchivedTotalSize"), value: totalSize, desc: t("TipStatTotalSize") },
    { key: "freeSpace", label: t("DiskFreeSpace"), value: freeSpace, desc: t("TipStatFreeSpace") },
  ];

  const list = document.createElement("div");
  list.className = "stats-help-list";
  let targetRow = null;
  for (const item of items) {
    const row = document.createElement("div");
    const isTarget = Boolean(highlightKey && highlightKey === item.key);
    row.className = `stats-help-row${isTarget ? " highlight" : ""}`;
    row.dataset.statKey = item.key;
    row.innerHTML = `
      <div class="stats-help-row-top">
        <span class="stats-help-row-label">${escapeHtml(item.label)}</span>
        <span class="stats-help-row-val mono">${escapeHtml(item.value)}</span>
      </div>
      <div class="stats-help-row-desc">${escapeHtml(item.desc)}</div>
    `;
    list.appendChild(row);
    if (isTarget) targetRow = row;
  }
  body.appendChild(list);

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "tool-btn";
  closeBtn.textContent = t("StorageStatsHelpClose");

  const modal = pushModal({
    title: t("StorageStatsHelpTitle"),
    body,
    footer: [closeBtn],
  });
  closeBtn.addEventListener("click", () => modal.close());

  if (targetRow) {
    requestAnimationFrame(() => {
      targetRow.scrollIntoView({ behavior: "smooth", block: "center" });
    });
  }
}

function iphoneStatusInfo() {
  switch (iphoneProbe.statusCode) {
    case "connected":
      return { cls: "ok", text: t("AndroidPillConnected") };
    case "trust_required":
      return { cls: "warn", text: t("DeviceStatusTrustRequired") };
    case "driver_unavailable":
      return { cls: "err", text: t("MsgDriverUnavailable") };
    default:
      return { cls: "idle", text: t("DeviceDisconnected") };
  }
}

function renderHero() {
  const slot = document.getElementById("backupHeroSlot");
  if (!slot) return;

  const mode = store.deviceMode;
  const root = store.primaryRoot;
  slot.innerHTML = "";

  if (mode === "iphone") {
    const activeTask = taskRegistry.getActiveByKind("IPhoneBackup");
    const latestTask = taskRegistry.getLatestByKind("IPhoneBackup");
    const status = iphoneStatusInfo();

    const body = document.createElement("div");
    body.className = "hero-center";
    body.innerHTML = `
      <div class="hero-device-frame">
        <div class="hero-device-notch"></div>
        <div class="hero-device-screen">
          ${icon("gallery", "hero-art")}
        </div>
        <div class="hero-device-bar"></div>
      </div>
      <div class="hero-device-name">${escapeHtml(iphoneProbe.deviceName || t("DeviceIPhone"))}</div>
      <div class="hero-status-pill ${status.cls}">
        <span class="status-dot ${status.cls}"></span>
        <span>${escapeHtml(status.text)}</span>
      </div>
    `;

    const miniRow = document.createElement("div");
    miniRow.className = "hero-hover-menu";
    if (iphoneProbe.connected && iphoneProbe.udid) {
      const renameBtn = document.createElement("button");
      renameBtn.type = "button";
      renameBtn.className = "hero-mini-btn";
      renameBtn.innerHTML = `${icon("edit", "sm")}<span>${escapeHtml(t("BtnRenameDevice"))}</span>`;
      renameBtn.addEventListener("click", () => openRenameDeviceModal(iphoneProbe.udid, iphoneProbe.deviceName || "iPhone"));
      miniRow.appendChild(renameBtn);
    }
    const refreshBtn = document.createElement("button");
    refreshBtn.type = "button";
    refreshBtn.className = "hero-mini-btn";
    refreshBtn.innerHTML = `${icon("refresh", "sm")}<span>${escapeHtml(t("PairRefresh"))}</span>`;
    refreshBtn.addEventListener("click", () => runCommand(refreshBtn, probeIPhone));
    miniRow.appendChild(refreshBtn);
    body.appendChild(miniRow);

    const iphoneSummary = document.createElement("div");
    iphoneSummary.className = "muted-text";
    iphoneSummary.style.fontSize = "12px";
    iphoneSummary.style.marginTop = "6px";
    iphoneSummary.textContent = formatIPhoneScopeSummary();
    body.appendChild(iphoneSummary);

    const foot = document.createElement("div");
    foot.className = "hero-actions";

    if (activeTask) {
      const stopBtn = document.createElement("button");
      stopBtn.type = "button";
      stopBtn.className = "hero-main-btn danger";
      stopBtn.innerHTML = `<span class="hero-btn-label">${escapeHtml(t("HeroStopBackup"))}</span>`;
      stopBtn.addEventListener("click", () => {
        runCommand(stopBtn, async () => {
          const updated = await taskApi.cancel(activeTask.taskId);
          taskRegistry.upsertTask(updated, false);
        });
      });
      foot.appendChild(stopBtn);
    } else {
      const startBtn = document.createElement("button");
      startBtn.type = "button";
      startBtn.className = "hero-main-btn primary";
      startBtn.disabled = !iphoneProbe.connected || !root
        || (iphoneScopeState.scopeMode === "manual" && (store.pendingItems || []).length === 0);
      startBtn.innerHTML = `
        <span class="hero-btn-label">${escapeHtml(t("HeroStartBackup"))}</span>
        <span class="hero-btn-sub">${escapeHtml(root ? root.name : "—")}</span>
      `;
      startBtn.addEventListener("click", () => {
        heroError = "";
        runCommand(
          startBtn,
          async () => {
            const task = await taskApi.startIPhoneBackup({
              libraryId: store.primaryRootId,
              organizeScheme: store.preferences.organizeScheme,
              groupByDevice: store.preferences.groupMediaByDevice,
              scopeMode: iphoneScopeState.scopeMode,
              dateFrom: iphoneScopeState.scopeMode === "date" && iphoneScopeState.dateFrom
                ? new Date(iphoneScopeState.dateFrom).toISOString()
                : null,
              dateTo: iphoneScopeState.scopeMode === "date" && iphoneScopeState.dateTo
                ? new Date(iphoneScopeState.dateTo).toISOString()
                : null,
              selectedSubfolders: iphoneScopeState.scopeMode === "folder" && iphoneScopeState.selectedSubfolders.length > 0
                ? iphoneScopeState.selectedSubfolders
                : null,
              targetRelativePaths: iphoneScopeState.scopeMode === "manual"
                ? pendingRelativePathsForBackup()
                : null,
              includeUndated: iphoneScopeState.includeUndated
            });
            taskRegistry.upsertTask(task, true);
          },
          (err) => {
            heroError = err.message || tError(err.code);
            renderHero();
          }
        );
      });
      foot.appendChild(startBtn);
    }

    const secRow = document.createElement("div");
    secRow.className = "hero-sec-row";
    const scopeBtn = document.createElement("button");
    scopeBtn.type = "button";
    scopeBtn.className = "tool-btn";
    scopeBtn.id = "iphoneScopeBtn";
    scopeBtn.textContent = t("HeroBackupScope");
    scopeBtn.addEventListener("click", openIPhoneScopeModal);

    const logBtn = document.createElement("button");
    logBtn.type = "button";
    logBtn.className = "tool-btn";
    logBtn.textContent = t("HeroTransferLog");
    logBtn.addEventListener("click", () => {
      if (latestTask) openTaskDetailModal(latestTask.taskId, "all");
      else setDrawerOpen(true);
    });
    secRow.append(scopeBtn, logBtn);
    foot.appendChild(secRow);

    if (heroError) {
      const errEl = document.createElement("div");
      errEl.className = "inline-status err";
      errEl.textContent = heroError;
      foot.appendChild(errEl);
    }

    slot.append(body, foot);
    return;
  }

  if (mode === "android") {
    const activeTask = taskRegistry.getActiveByKind("AndroidBackup");
    const latestTask = taskRegistry.getLatestByKind("AndroidBackup");
    const hasEndpoint = Boolean(androidState.host.trim());
    const pillText = androidState.albumsScanned
      ? `${androidState.host}:${androidState.port} (${androidState.selectedAlbumPaths.length})`
      : hasEndpoint
        ? `${androidState.host}:${androidState.port}`
        : t("AndroidConnUntested");
    const pillCls = androidState.albumsScanned ? "ok" : hasEndpoint ? "warn" : "idle";

    const body = document.createElement("div");
    body.className = "hero-center";
    body.innerHTML = `
      <div class="hero-device-frame">
        <div class="hero-device-dot"></div>
        <div class="hero-device-screen">
          ${icon("android", "hero-art")}
        </div>
        <div class="hero-device-bar"></div>
      </div>
      <div class="hero-device-name">${escapeHtml(androidState.deviceModel || t("DeviceAndroid"))}</div>
      <div class="hero-status-pill ${pillCls}">
        <span class="status-dot ${pillCls}"></span>
        <span>${escapeHtml(pillText)}</span>
      </div>
    `;

    const stripLeadingIcon = (s) => String(s || "").replace(/^[\p{Extended_Pictographic}\uFE0F\u200D]+\s*/u, "");
    const miniRow = document.createElement("div");
    miniRow.className = "hero-hover-menu";
    const paramsBtn = document.createElement("button");
    paramsBtn.type = "button";
    paramsBtn.className = "hero-mini-btn";
    paramsBtn.innerHTML = `${icon("cloud", "sm")}<span>${escapeHtml(stripLeadingIcon(t("HeroBtnFtpParams")))}</span>`;
    paramsBtn.addEventListener("click", openAndroidFtpModal);

    const scanBtn = document.createElement("button");
    scanBtn.type = "button";
    scanBtn.className = "hero-mini-btn";
    scanBtn.innerHTML = `${icon("refresh", "sm")}<span>${escapeHtml(stripLeadingIcon(t("HeroBtnRescan")))}</span>`;
    scanBtn.disabled = !hasEndpoint;
    scanBtn.addEventListener("click", () => {
      heroError = "";
      runCommand(
        scanBtn,
        async () => {
          await scanAndroidAlbums();
        },
        (err) => {
          heroError = err.message || tError(err.code);
          renderHero();
        }
      );
    });

    const bindBtn = document.createElement("button");
    bindBtn.type = "button";
    bindBtn.className = "hero-mini-btn";
    bindBtn.innerHTML = `${icon("pairing", "sm")}<span>${escapeHtml(t("BtnBindDeviceIdentity"))}</span>`;
    bindBtn.addEventListener("click", async () => {
      await verifyOrBindDeviceIdentity({
        libraryId: store.primaryRootId,
        platform: "android",
        model: androidState.deviceModel || "Android",
        host: androidState.host.trim(),
        port: Number(androidState.port) || 2121,
        username: androidState.username || "anonymous",
        password: androidState.password || "",
        writeToFtp: Boolean(androidState.host.trim()),
        forceBindModal: true
      });
      loadStats();
    });

    miniRow.append(paramsBtn, scanBtn, bindBtn);
    body.appendChild(miniRow);

    const androidSummary = document.createElement("div");
    androidSummary.className = "muted-text";
    androidSummary.style.fontSize = "12px";
    androidSummary.style.marginTop = "6px";
    androidSummary.textContent = formatAndroidScopeSummary();
    body.appendChild(androidSummary);

    const foot = document.createElement("div");
    foot.className = "hero-actions";

    if (activeTask) {
      const stopBtn = document.createElement("button");
      stopBtn.type = "button";
      stopBtn.className = "hero-main-btn danger";
      stopBtn.innerHTML = `<span class="hero-btn-label">${escapeHtml(t("HeroStopBackup"))}</span>`;
      stopBtn.addEventListener("click", () => {
        runCommand(stopBtn, async () => {
          const updated = await taskApi.cancel(activeTask.taskId);
          taskRegistry.upsertTask(updated, false);
        });
      });
      foot.appendChild(stopBtn);
    } else {
      const startBtn = document.createElement("button");
      startBtn.type = "button";
      startBtn.className = "hero-main-btn primary";
      startBtn.disabled = !hasEndpoint || androidState.selectedAlbumPaths.length === 0 || !root;
      startBtn.innerHTML = `
        <span class="hero-btn-label">${escapeHtml(t("HeroStartBackup"))}</span>
        <span class="hero-btn-sub">${escapeHtml(root ? root.name : "—")}</span>
      `;
      startBtn.addEventListener("click", () => {
        heroError = "";
        runCommand(
          startBtn,
          async () => {
            const identity = await verifyOrBindDeviceIdentity({
              libraryId: store.primaryRootId,
              platform: "android",
              model: androidState.deviceModel || "Android",
              host: androidState.host.trim(),
              port: Number(androidState.port) || 2121,
              username: androidState.username || "anonymous",
              password: androidState.password || "",
              writeToFtp: true
            });
            if (!identity?.ok) {
              return;
            }
            const payload = {
              libraryId: store.primaryRootId,
              host: androidState.host.trim(),
              port: Number(androidState.port) || 2121,
              username: androidState.username || "anonymous",
              password: androidState.password || null,
              deviceId: identity.mode === "temporary" ? identity.udid : (identity.deviceCode || null),
              deviceModel: androidState.deviceModel || "Android",
              deviceSubdir: identity.archiveFolder || null,
              selectedAlbumPaths: androidState.selectedAlbumPaths,
              groupByDevice: androidState.groupByDevice,
              organizeScheme: store.preferences.organizeScheme,
              includePhotos: androidState.includePhotos,
              includeVideos: androidState.includeVideos,
              includeScreenshots: androidState.includeScreenshots,
              includeHeic: androidState.includeHeic,
              ignoreSmallImages: androidState.ignoreSmallImages,
              minImageKb: androidState.minImageKb,
              scopeMode: androidState.scopeMode,
              includeUndated: androidState.includeUndated,
              targetRelativePaths: androidState.scopeMode === "manual" ? pendingRelativePathsForBackup() : null,
              dateFrom: androidState.dateFrom ? new Date(androidState.dateFrom).toISOString() : null,
              dateTo: androidState.dateTo ? new Date(androidState.dateTo).toISOString() : null
            };
            const task = await taskApi.startAndroidBackup(payload);
            taskRegistry.upsertTask(task, true);
          },
          (err) => {
            heroError = err.message || tError(err.code);
            renderHero();
          }
        );
      });
      foot.appendChild(startBtn);
    }

    const secRow = document.createElement("div");
    secRow.className = "hero-sec-row";
    const scopeBtn = document.createElement("button");
    scopeBtn.type = "button";
    scopeBtn.className = "tool-btn";
    scopeBtn.textContent = t("HeroBackupScope");
    scopeBtn.addEventListener("click", openAndroidScopeModal);

    const logBtn = document.createElement("button");
    logBtn.type = "button";
    logBtn.className = "tool-btn";
    logBtn.textContent = t("HeroTransferLog");
    logBtn.addEventListener("click", () => {
      if (latestTask) openTaskDetailModal(latestTask.taskId, "all");
      else setDrawerOpen(true);
    });

    secRow.append(scopeBtn, logBtn);
    foot.appendChild(secRow);

    if (heroError) {
      const errEl = document.createElement("div");
      errEl.className = "inline-status err";
      errEl.textContent = heroError;
      foot.appendChild(errEl);
    }

    slot.append(body, foot);
    return;
  }

  // Pairing mode (WirelessLink — aligned with WPF Pairing Hero + Connected Status View + hover menu)
  const body = document.createElement("div");
  body.className = "hero-center";
  const w = wirelessStatus;
  const onlinePeers = w.running ? (w.peers || []).filter((p) => p.online) : [];
  const primaryOnlinePeer = onlinePeers[0] || null;
  const isConnected = Boolean(w.running && primaryOnlinePeer);
  const statusCls = isConnected ? "ok" : "idle";
  const statusLabel = !w.running
    ? t("WirelessStopped")
    : isConnected
      ? t("WirelessStatusConnected")
      : t("WirelessStatusWaiting");

  body.innerHTML = `
    <div class="hero-device-name">${escapeHtml(t("PairDevices") || t("WirelessCardTitle"))}</div>
    <div class="hero-status-pill ${statusCls}">
      <span class="status-dot ${statusCls}"></span>
      <span>${escapeHtml(statusLabel)}</span>
    </div>
  `;

  if (isConnected && primaryOnlinePeer) {
    const platRaw = String(primaryOnlinePeer.platform || "").toLowerCase();
    const platLabel = platRaw === "ios" ? "iOS" : platRaw === "android" ? "Android" : (primaryOnlinePeer.platform || "—");
    const isTemp = Boolean(primaryOnlinePeer.isTemporary || !primaryOnlinePeer.archiveId);
    const idBadge = isTemp
      ? t("WirelessIdentityPendingTemp")
      : primaryOnlinePeer.deviceCode
        ? t("WirelessIdentityBoundCode", primaryOnlinePeer.deviceCode)
        : t("WirelessIdentityBound");

    const connCard = document.createElement("div");
    connCard.className = "wireless-connected-card";
    connCard.style.width = "100%";
    connCard.style.marginTop = "8px";
    connCard.style.padding = "10px 12px";
    connCard.style.borderRadius = "8px";
    connCard.style.border = "1px solid rgba(34, 197, 94, 0.35)";
    connCard.style.background = "rgba(34, 197, 94, 0.08)";
    connCard.style.textAlign = "left";
    connCard.innerHTML = `
      <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap">
        <strong style="font-size:13.5px">${escapeHtml(primaryOnlinePeer.name || primaryOnlinePeer.pairingId.slice(0, 8))}</strong>
        <span class="badge-pill">${escapeHtml(platLabel)}</span>
        <span class="badge-pill ok">${escapeHtml(t("WirelessStatusOnline"))}</span>
      </div>
      <div style="margin-top:4px;font-size:12px;font-weight:600">${escapeHtml(idBadge)}</div>
      ${isTemp ? `<div class="inline-status warn" style="margin-top:6px;font-size:11.5px">${escapeHtml(t("WirelessBindingGuidance"))}</div>` : ""}
    `;
    body.appendChild(connCard);
  }

  if (w.statusText) {
    const liveStatus = document.createElement("div");
    liveStatus.className = "inline-status ok";
    liveStatus.style.marginTop = "6px";
    liveStatus.textContent = w.statusText;
    body.appendChild(liveStatus);
  }

  const pairHoverMenu = document.createElement("div");
  pairHoverMenu.className = "hero-hover-menu";
  const connInfoBtn = document.createElement("button");
  connInfoBtn.type = "button";
  connInfoBtn.className = "hero-mini-btn";
  connInfoBtn.innerHTML = `${icon("info", "sm")}<span>${escapeHtml(t("PairConnectionInfo"))}</span>`;
  connInfoBtn.addEventListener("click", openWirelessConnectionModal);

  const pairRefreshBtn = document.createElement("button");
  pairRefreshBtn.type = "button";
  pairRefreshBtn.className = "hero-mini-btn";
  pairRefreshBtn.innerHTML = `${icon("refresh", "sm")}<span>${escapeHtml(t("PairRefresh") || t("PairRefresh"))}</span>`;
  pairRefreshBtn.addEventListener("click", () => runCommand(pairRefreshBtn, refreshWirelessStatus));
  pairHoverMenu.append(connInfoBtn, pairRefreshBtn);
  body.appendChild(pairHoverMenu);

  if (w.running && w.peers?.length) {
    if (!selectedWirelessPeerId || !w.peers.some((p) => p.pairingId === selectedWirelessPeerId)) {
      selectedWirelessPeerId = (w.peers.find((p) => p.online) || w.peers[0]).pairingId;
    }
    const peerList = document.createElement("div");
    peerList.className = "stack";
    peerList.style.width = "100%";
    peerList.style.marginTop = "8px";
    for (const p of w.peers) {
      const isSelected = p.pairingId === selectedWirelessPeerId;
      const card = document.createElement("div");
      card.className = "wireless-offer-row";
      card.style.cursor = "pointer";
      if (isSelected) card.style.borderColor = "var(--blue)";
      const statusDot = p.online ? "ok" : "idle";
      const transferLine = p.transferStatus
        ? `<div class="inline-status ok" style="margin-top:4px">${escapeHtml(p.transferStatus)}</div>`
        : "";
      const isTemp = Boolean(p.isTemporary || !p.archiveId);
      const idText = isTemp
        ? t("WirelessIdentityPendingTemp")
        : p.deviceCode
          ? t("WirelessIdentityBoundCode", p.deviceCode)
          : (p.archiveId || t("WirelessIdentityBound"));
      card.innerHTML = `
        <div style="display:flex;align-items:center;gap:6px;font-weight:600;font-size:12.5px">
          <span class="status-dot ${statusDot}"></span>
          <span>${escapeHtml(p.name || p.pairingId.slice(0, 8))}</span>
        </div>
        <div class="muted-text mono" style="font-size:11.5px">${escapeHtml(p.platform || "")} · ${escapeHtml(idText)}</div>
        ${transferLine}
      `;
      card.addEventListener("click", () => {
        selectedWirelessPeerId = p.pairingId;
        renderHero();
      });
      peerList.appendChild(card);
    }
    body.appendChild(peerList);
  } else if (w.running) {
    selectedWirelessPeerId = null;
    const emptyPeers = document.createElement("div");
    emptyPeers.className = "muted-text";
    emptyPeers.style.marginTop = "8px";
    emptyPeers.textContent = t("PairNoDevices");
    body.appendChild(emptyPeers);
  }

  const wirelessSummary = document.createElement("div");
  wirelessSummary.className = "muted-text";
  wirelessSummary.style.fontSize = "12px";
  wirelessSummary.style.marginTop = "6px";
  wirelessSummary.textContent = formatWirelessScopeSummary();
  body.appendChild(wirelessSummary);

  if (w.running && w.offers?.length) {
    const offersBox = document.createElement("div");
    offersBox.className = "wireless-offers";
    for (const offer of w.offers) {
      if (offer.accepted) continue;
      const row = document.createElement("div");
      row.className = "wireless-offer-row";
      const label = document.createElement("div");
      label.className = "muted-text";
      label.textContent = t("WirelessOfferReceive", offer.count, offer.pairingId.slice(0, 8));

      const btns = document.createElement("div");
      btns.className = "action-row";
      const acceptBtn = document.createElement("button");
      acceptBtn.type = "button";
      acceptBtn.className = "tool-btn primary";
      acceptBtn.textContent = t("WirelessAccept");
      acceptBtn.addEventListener("click", () => {
        runCommand(acceptBtn, async () => {
          const ok = await verifyWirelessOfferIdentity(offer);
          if (!ok) return;
          wirelessStatus = await wirelessApi.acceptOffer(offer.id, offer.pairingId);
          renderHero();
        });
      });
      const rejectBtn = document.createElement("button");
      rejectBtn.type = "button";
      rejectBtn.className = "tool-btn danger";
      rejectBtn.textContent = t("WirelessReject");
      rejectBtn.addEventListener("click", () => {
        runCommand(rejectBtn, async () => {
          wirelessStatus = await wirelessApi.rejectOffer(offer.id, offer.pairingId);
          renderHero();
        });
      });
      btns.append(acceptBtn, rejectBtn);
      row.append(label, btns);
      offersBox.appendChild(row);
    }
    if (offersBox.childElementCount > 0) body.appendChild(offersBox);
  }

  const foot = document.createElement("div");
  foot.className = "hero-actions";

  if (w.running) {
    const selectedPeer = (w.peers || []).find((p) => p.pairingId === selectedWirelessPeerId);
    if (selectedPeer?.online) {
      const askBtn = document.createElement("button");
      askBtn.type = "button";
      askBtn.className = "hero-main-btn primary";
      askBtn.innerHTML = `
        <span class="hero-btn-label">${escapeHtml(t("HeroStartBackup"))}</span>
        <span class="hero-btn-sub">${escapeHtml(selectedPeer.name || selectedPeer.pairingId.slice(0, 8))}</span>
      `;
      askBtn.addEventListener("click", () => {
        heroError = "";
        runCommand(
          askBtn,
          async () => {
            wirelessStatus = await wirelessApi.askPeer(selectedPeer.pairingId);
            showToast(t("WirelessListening"), "ok");
            renderHero();
          },
          (err) => {
            heroError = err.message || tError(err.code);
            renderHero();
          }
        );
      });
      foot.appendChild(askBtn);
    } else {
      const stopBtn = document.createElement("button");
      stopBtn.type = "button";
      stopBtn.className = "hero-main-btn danger";
      stopBtn.innerHTML = `<span class="hero-btn-label">${escapeHtml(t("BtnWirelessStop"))}</span>`;
      stopBtn.addEventListener("click", () => {
        runCommand(stopBtn, async () => {
          wirelessStatus = await wirelessApi.stop();
          renderHero();
        });
      });
      foot.appendChild(stopBtn);
    }

    const secRow = document.createElement("div");
    secRow.className = "hero-sec-row";
    const scopeBtn = document.createElement("button");
    scopeBtn.type = "button";
    scopeBtn.className = "tool-btn";
    scopeBtn.id = "wirelessScopeBtn";
    scopeBtn.textContent = t("HeroBackupScope");
    scopeBtn.addEventListener("click", openWirelessScopeModal);

    const logBtn = document.createElement("button");
    logBtn.type = "button";
    logBtn.className = "tool-btn";
    logBtn.textContent = t("HeroTransferLog");
    logBtn.addEventListener("click", openWirelessLogModal);
    secRow.append(scopeBtn, logBtn);

    foot.appendChild(secRow);
  } else {
    const startBtn = document.createElement("button");
    startBtn.type = "button";
    startBtn.className = "hero-main-btn primary";
    startBtn.id = "wirelessStartBtn";
    startBtn.innerHTML = `<span class="hero-btn-label">${escapeHtml(t("BtnWirelessStart"))}</span>`;
    startBtn.addEventListener("click", () => {
      heroError = "";
      runCommand(
        startBtn,
        async () => {
          wirelessStatus = await wirelessApi.start();
          renderHero();
        },
        (err) => {
          heroError = err.message || tError(err.code);
          renderHero();
        }
      );
    });
    foot.appendChild(startBtn);
  }

  if (heroError) {
    const errEl = document.createElement("div");
    errEl.className = "inline-status err";
    errEl.textContent = heroError;
    foot.appendChild(errEl);
  }

  slot.append(body, foot);
}

async function scanAndroidAlbums() {
  const res = await deviceApi.listAndroidAlbums({
    host: androidState.host.trim(),
    port: Number(androidState.port) || 2121,
    username: androidState.username || "anonymous",
    password: androidState.password || null,
    includePhotos: androidState.includePhotos,
    includeVideos: androidState.includeVideos,
    includeScreenshots: androidState.includeScreenshots,
    includeHeic: androidState.includeHeic
  });
  androidState.albums = Array.isArray(res?.albums) ? res.albums : [];
  androidState.albumsScanned = true;
  if (androidState.albums.length > 0) {
    const defaults = androidState.albums.filter((a) => a.isDefaultSelected).map((a) => a.remotePath);
    androidState.selectedAlbumPaths = defaults.length > 0 ? defaults : [androidState.albums[0].remotePath];
  }
  renderHero();
}

function renderCanvas() {
  const canvas = document.getElementById("backupCanvas");
  if (!canvas) return;

  const sub = store.backupSubTab;
  const root = store.primaryRoot;
  const s = statsData;

  canvas.innerHTML = "";

  // Top sub-tab capsule switcher
  const subBar = document.createElement("div");
  subBar.className = "backup-subtabs";
  const seg = document.createElement("div");
  seg.className = "seg-group inline";
  for (const item of [
    { key: "overview", label: t("SubTabBackupExec"), ico: "launch" },
    { key: "status", label: t("SubTabBackupStatus"), ico: "list" }
  ]) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = `seg-btn${sub === item.key ? " active" : ""}`;
    btn.dataset.backupSub = item.key;
    btn.innerHTML = `${icon(item.ico, "sm")}<span>${escapeHtml(item.label)}</span>`;
    btn.addEventListener("click", () => store.navigate("backup", item.key));
    seg.appendChild(btn);
  }
  subBar.appendChild(seg);
  canvas.appendChild(subBar);

  if (root?.isInaccessible || statsErrorCode === "ARCHIVE_INACCESSIBLE") {
    const banner = document.createElement("div");
    banner.className = "archive-banner";
    const msg = document.createElement("span");
    msg.textContent = t("ArchiveInaccessibleBanner");
    banner.appendChild(msg);
    const vs = getVaultStatus();
    if (vs.supported && vs.serviceAvailable && vs.hasPassword && !vs.isUnlocked) {
      const unlockBtn = document.createElement("button");
      unlockBtn.type = "button";
      unlockBtn.className = "tool-btn primary";
      unlockBtn.style.marginLeft = "10px";
      unlockBtn.textContent = t("AppLockBtnUnlock");
      unlockBtn.addEventListener("click", () => openVaultUnlockOverlay());
      banner.appendChild(unlockBtn);
    }
    canvas.appendChild(banner);
  }

  if (sub === "overview") {
    const card = document.createElement("div");
    card.className = "card";

    const head = document.createElement("div");
    head.className = "card-head card-head-row";
    const headTitle = document.createElement("span");
    headTitle.textContent = t("CardStorageOverview");
    const headActions = document.createElement("div");
    headActions.style.display = "inline-flex";
    headActions.style.alignItems = "center";
    headActions.style.gap = "8px";
    const helpBtn = document.createElement("button");
    helpBtn.type = "button";
    helpBtn.className = "tool-btn stats-help-trigger-btn";
    helpBtn.textContent = t("BtnStorageStatsHelp");
    helpBtn.title = t("StorageStatsHelpTitle");
    helpBtn.addEventListener("click", () => openStorageStatsHelpModal(null));
    const switchBtn = document.createElement("button");
    switchBtn.type = "button";
    switchBtn.className = "tool-btn";
    switchBtn.textContent = t("BtnSwitchPrimaryRoot");
    switchBtn.addEventListener("click", () => store.navigate("settings", "backup"));
    headActions.append(helpBtn, switchBtn);
    head.append(headTitle, headActions);

    const body = document.createElement("div");
    body.className = "card-body stack";

    const pathLine = document.createElement("div");
    pathLine.className = "mono muted-text";
    if (root && root.rootPath) {
      const fullText = `${root.name} · ${root.rootPath}`;
      const isNarrow = window.matchMedia?.("(max-width: 768px)").matches;
      const parts = root.rootPath.split(/[\\/]+/).filter(Boolean);
      const tail = parts.length > 2 ? `…/${parts.slice(-2).join("/")}` : root.rootPath;
      if (isNarrow && root.rootPath.length > 32) {
        let expanded = false;
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "mobile-path-toggle mono";
        btn.textContent = `${root.name} · ${tail}`;
        btn.title = t("MobileExpandPath");
        btn.addEventListener("click", () => {
          expanded = !expanded;
          btn.textContent = expanded ? fullText : `${root.name} · ${tail}`;
          btn.title = t(expanded ? "MobileCollapsePath" : "MobileExpandPath");
        });
        pathLine.appendChild(btn);
      } else {
        pathLine.textContent = fullText;
      }
    } else {
      pathLine.textContent = "—";
    }

    const kpiHelpHtml = (tipKey, statKey) => `
      <span class="kpi-help-wrap">
        <button type="button" class="kpi-help-btn" data-stat-key="${escapeAttr(statKey)}" aria-label="${escapeAttr(t(tipKey))}" title="${escapeAttr(t(tipKey))}">?</button>
        <span class="kpi-help-tip" role="tooltip">${escapeHtml(t(tipKey))}</span>
      </span>`;

    const kpis = document.createElement("div");
    kpis.className = "kpi-grid kpi-4";
    kpis.innerHTML = `
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatMediaItems"))}${kpiHelpHtml("TipStatMediaTotal", "media")}</div>
        <div class="kpi-val">${s ? `${formatNumber(s.itemCount)} <span class="kpi-unit">${escapeHtml(t("UnitItem"))}</span>` : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatTotalFiles"))}${kpiHelpHtml("TipStatFileTotal", "files")}</div>
        <div class="kpi-val">${s ? formatNumber(s.totalFiles) : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("ArchivedTotalSize"))}${kpiHelpHtml("TipStatTotalSize", "totalSize")}</div>
        <div class="kpi-val">${s ? escapeHtml(s.totalSizeText) : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("DiskFreeSpace"))}${kpiHelpHtml("TipStatFreeSpace", "freeSpace")}</div>
        <div class="kpi-val accent-ok">${s ? escapeHtml(s.availableFreeText) : "—"}</div>
      </div>
    `;

    const subKpis = document.createElement("div");
    subKpis.className = "kpi-grid kpi-4 kpi-sub-grid";
    subKpis.innerHTML = `
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatStandalonePhotos"))}${kpiHelpHtml("TipStatStandalonePhotos", "photos")}</div>
        <div class="kpi-val">${s ? formatNumber(s.standalonePhotosCount ?? 0) : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatLivePhotos"))}${kpiHelpHtml("TipStatLivePhotos", "livePhotos")}</div>
        <div class="kpi-val">${s ? formatNumber(s.livePhotosCount ?? 0) : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatStandaloneVideos"))}${kpiHelpHtml("TipStatStandaloneVideos", "videos")}</div>
        <div class="kpi-val accent-warn">${s ? formatNumber(s.standaloneVideosCount ?? 0) : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatScreenshots"))}${kpiHelpHtml("TipStatScreenshots", "screenshots")}</div>
        <div class="kpi-val">${s ? formatNumber(s.screenshotsCount ?? 0) : "—"}</div>
      </div>
    `;

    const wireHelpToggles = (container) => {
      container.querySelectorAll(".kpi-help-btn").forEach((btn) => {
        btn.addEventListener("click", (ev) => {
          ev.stopPropagation();
          const statKey = btn.dataset.statKey || null;
          openStorageStatsHelpModal(statKey);
        });
      });
    };
    wireHelpToggles(kpis);
    wireHelpToggles(subKpis);

    const crossHint = document.createElement("div");
    crossHint.className = "inline-status ok";
    crossHint.textContent = t("CrossDriveReadyHint");

    const plugSub = document.createElement("div");
    plugSub.className = "muted-text";
    plugSub.style.fontSize = "12px";
    plugSub.textContent = t("StoragePlugAndPlay");

    const selfCheckBanner = buildSelfCheckBanner();
    if (selfCheckBanner) canvas.appendChild(selfCheckBanner);

    body.append(plugSub, pathLine, kpis, subKpis, crossHint);
    card.append(head, body);
    canvas.appendChild(card);
    return;
  }

  // Sub-tab: status & device history (StatusViewModel) — duplicate stats card removed; keep DB status & device history
  const selfCheckBanner = buildSelfCheckBanner();
  if (selfCheckBanner) canvas.appendChild(selfCheckBanner);

  const dbCard = document.createElement("div");
  dbCard.className = "card";
  const dbHead = document.createElement("div");
  dbHead.className = "card-head card-head-row";
  const dbTitle = document.createElement("span");
  dbTitle.textContent = t("CardDbStatus");
  const refreshStatsBtn = document.createElement("button");
  refreshStatsBtn.type = "button";
  refreshStatsBtn.className = "tool-btn";
  refreshStatsBtn.textContent = t("PairRefresh");
  refreshStatsBtn.disabled = statsLoading;
  refreshStatsBtn.addEventListener("click", () => runCommand(refreshStatsBtn, () => loadStats({ force: true })));
  dbHead.append(dbTitle, refreshStatsBtn);
  const dbBody = document.createElement("div");
  dbBody.className = "card-body";
  dbBody.innerHTML = `
      <table class="kv-table">
        <tr><th>${escapeHtml(t("LabelSqliteDbPath"))}</th><td class="mono">${escapeHtml(s?.databasePath || "—")}</td></tr>
        <tr><th>${escapeHtml(t("LabelLastBackupTime"))}</th><td>${escapeHtml(formatDateTime(s?.lastBackupTime))}</td></tr>
      </table>
  `;
  dbCard.append(dbHead, dbBody);

  const devCard = document.createElement("div");
  devCard.className = "card";
  const devHead = document.createElement("div");
  devHead.className = "card-head";
  devHead.textContent = t("CardConnectedDevices");
  const devBody = document.createElement("div");
  devBody.className = "card-body stack";

  const hintEl = document.createElement("div");
  hintEl.className = "muted-text";
  hintEl.style.fontSize = "12.5px";
  hintEl.textContent = t("HintDeviceHistoryDoubleClick");
  devBody.appendChild(hintEl);

  const devices = Array.isArray(s?.devices) ? s.devices : [];
  if (devices.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty-state";
    empty.textContent = t("HistEmptySessions");
    devBody.appendChild(empty);
  } else {
    const wrap = document.createElement("div");
    wrap.className = "table-wrap";
    const table = document.createElement("table");
    table.className = "data-table mobile-card-table";
    table.innerHTML = `
      <thead>
        <tr>
          <th>${escapeHtml(t("ColDeviceName"))}</th>
          <th>${escapeHtml(t("ColDeviceModel"))}</th>
          <th>${escapeHtml(t("ColDeviceUdid"))}</th>
          <th>${escapeHtml(t("ColLastSeen"))}</th>
        </tr>
      </thead>
      <tbody></tbody>
    `;
    const tbody = table.querySelector("tbody");
    for (const dev of devices) {
      const tr = document.createElement("tr");
      tr.className = "clickable-row";
      tr.title = t("DeviceHistoryMenuItem");
      let codeCellHtml = `<span class="muted-text">—</span>`;
      if (dev.deviceCode) {
        codeCellHtml = `<span class="mono">${escapeHtml(dev.deviceCode)}</span>`;
      } else if (dev.isTemporary) {
        codeCellHtml = `<span class="hero-status-pill warn">${escapeHtml(t("BadgeTemporaryDevice"))}</span>`;
      } else if (dev.needsIdentityUpdate) {
        codeCellHtml = `
          <div><span class="hero-status-pill warn">${escapeHtml(t("BadgeNeedsUpdate"))}</span></div>
          <div class="muted-text" style="font-size:11px;margin-top:2px">${escapeHtml(t("HintDeviceCodeNeedsUpdate"))}</div>
        `;
      } else if (dev.pendingAutoInherit) {
        codeCellHtml = `<span class="muted-text" style="font-size:12px">${escapeHtml(t("HintIPhoneAutoInherit"))}</span>`;
      }
      tr.innerHTML = `
        <td>${escapeHtml(dev.name || "—")}</td>
        <td>${escapeHtml(dev.model || dev.deviceType || "—")}</td>
        <td>${codeCellHtml}</td>
        <td class="mono">${escapeHtml(formatDateTime(dev.lastSeen))}</td>
      `;
      tr.addEventListener("dblclick", () => openDeviceSessionsModal(dev));
      tbody.appendChild(tr);
    }
    wrap.appendChild(table);
    devBody.appendChild(wrap);
  }

  devCard.append(devHead, devBody);
  canvas.append(dbCard, devCard);
}

function buildSelfCheckBanner() {
  if (!activeLibraryCheckTask) return null;
  const el = document.createElement("div");
  el.className = "self-check-banner";
  const phase = activeLibraryCheckTask.phase || "verifying";
  const phaseLabel = phase === "recycling"
    ? t("LibraryCheckPhaseRecycling")
    : phase === "purging"
      ? t("LibraryCheckPhasePurging")
      : t("LibraryCheckPhaseVerifying");
  const totalBytes = activeLibraryCheckTask.totalBytes || 0;
  const doneBytes = activeLibraryCheckTask.bytesTransferred || 0;
  const planned = activeLibraryCheckTask.plannedCount || 0;
  const done = activeLibraryCheckTask.completedCount || 0;
  let pct = 0;
  if (totalBytes > 0) {
    pct = Math.min(100, Math.max(0, Math.round((doneBytes / totalBytes) * 100)));
  } else if (planned > 0) {
    pct = Math.min(100, Math.max(0, Math.round((done / planned) * 100)));
  }
  const text = `${t("LibraryCheckInProgress")} · ${phaseLabel} ${pct}%`;
  el.textContent = `⟳ ${text}`;
  return el;
}

function openHostModal(name, buildFn) {
  const host = document.getElementById("modalHost");
  if (!host) return;

  const close = () => {
    host.classList.add("hidden");
    host.innerHTML = "";
    host.removeEventListener("click", onBackdrop);
    window.removeEventListener("keydown", onKey);
    store.closeModal(name);
  };
  const onBackdrop = (e) => {
    if (e.target === host) close();
  };
  const onKey = (e) => {
    if (e.key === "Escape") {
      e.preventDefault();
      close();
    }
  };

  host.innerHTML = "";
  host.classList.remove("hidden");
  host.addEventListener("click", onBackdrop);
  window.addEventListener("keydown", onKey);
  store.openModal(name);
  buildFn(host, close);
}

function openAndroidFtpModal() {
  openHostModal("android-ftp", (host, close) => {
    const card = document.createElement("div");
    card.className = "modal-card";

    const head = document.createElement("div");
    head.className = "modal-head";
    const title = document.createElement("span");
    title.className = "modal-title";
    title.textContent = t("FtpModalTitle");
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "tool-btn";
    closeBtn.textContent = t("CloseBtn");
    closeBtn.addEventListener("click", close);
    head.append(title, closeBtn);

    const body = document.createElement("div");
    body.className = "modal-body stack";

    const ftpHint = document.createElement("div");
    ftpHint.className = "muted-text";
    ftpHint.style.fontSize = "12.5px";
    ftpHint.textContent = t("FtpModalHint");
    body.appendChild(ftpHint);

    const form = document.createElement("form");
    form.className = "stack";
    form.innerHTML = `
      <div class="grid-2">
        <div class="field-group">
          <label>${escapeHtml(t("FieldHost"))}</label>
          <input name="host" type="text" class="field-input mono" value="${escapeAttr(androidState.host)}" placeholder="192.168.1.100" required />
        </div>
        <div class="field-group">
          <label>${escapeHtml(t("FieldPort"))}</label>
          <input name="port" type="number" class="field-input mono" min="1" max="65535" value="${escapeAttr(String(androidState.port))}" required />
        </div>
        <div class="field-group">
          <label>${escapeHtml(t("FieldUsername"))}</label>
          <input name="username" type="text" class="field-input" value="${escapeAttr(androidState.username)}" />
        </div>
        <div class="field-group">
          <label>${escapeHtml(t("FieldPassword"))}</label>
          <input name="password" type="password" class="field-input" value="${escapeAttr(androidState.password)}" placeholder="${escapeAttr(store.preferences.androidFtpHasPassword ? t("PasswordSavedPlaceholder") : "")}" />
        </div>
        <div class="field-group">
          <label>${escapeHtml(t("FieldDeviceModel"))}</label>
          <input name="deviceModel" type="text" class="field-input" value="${escapeAttr(androidState.deviceModel)}" />
        </div>
      </div>
      <div class="discover-row">
        <button type="button" class="tool-btn" data-role="discover">${escapeHtml(t("BtnDiscoverLan"))}</button>
        <div class="discover-chips" data-role="chips"></div>
      </div>
      <div class="inline-status hidden" data-role="status"></div>
    `;

    const statusEl = form.querySelector('[data-role="status"]');
    const chipsEl = form.querySelector('[data-role="chips"]');
    const discoverBtn = form.querySelector('[data-role="discover"]');

    function renderChips() {
      chipsEl.innerHTML = "";
      for (const dev of androidState.discoveredHosts) {
        const chip = document.createElement("button");
        chip.type = "button";
        chip.className = "tool-btn mono";
        chip.textContent = `${dev.host}:${dev.port}`;
        chip.addEventListener("click", () => {
          form.elements.host.value = dev.host;
          form.elements.port.value = String(dev.port);
        });
        chipsEl.appendChild(chip);
      }
    }
    renderChips();

    discoverBtn.addEventListener("click", () => {
      statusEl.className = "inline-status hidden";
      runCommand(
        discoverBtn,
        async () => {
          const port = Number(form.elements.port.value) || 2121;
          const res = await deviceApi.discoverAndroid(port);
          androidState.discoveredHosts = Array.isArray(res?.devices) ? res.devices : [];
          renderChips();
          if (androidState.discoveredHosts.length === 0) {
            statusEl.textContent = t("DiscoverNoDevices");
            statusEl.className = "inline-status";
          }
        },
        (err) => {
          statusEl.textContent = err.message || tError(err.code);
          statusEl.className = "inline-status err";
        }
      );
    });

    const foot = document.createElement("div");
    foot.className = "modal-foot";
    const testBtn = document.createElement("button");
    testBtn.type = "button";
    testBtn.className = "tool-btn";
    testBtn.textContent = t("BtnTestFtpConn");

    const saveBtn = document.createElement("button");
    saveBtn.type = "submit";
    saveBtn.className = "tool-btn primary";
    saveBtn.textContent = t("BtnDone");

    function applyFormToState() {
      androidState.host = form.elements.host.value.trim();
      androidState.port = Number(form.elements.port.value) || 2121;
      androidState.username = form.elements.username.value.trim() || "anonymous";
      androidState.password = form.elements.password.value;
      androidState.deviceModel = form.elements.deviceModel.value.trim() || "Android";
    }

    testBtn.addEventListener("click", () => {
      applyFormToState();
      statusEl.className = "inline-status hidden";
      runCommand(
        testBtn,
        async () => {
          await scanAndroidAlbums();
          statusEl.textContent = t("AndroidFtpTestOk");
          statusEl.className = "inline-status ok";
        },
        (err) => {
          statusEl.textContent = err.message || tError(err.code);
          statusEl.className = "inline-status err";
        }
      );
    });

    form.addEventListener("submit", (e) => {
      e.preventDefault();
      applyFormToState();
      runCommand(
        saveBtn,
        async () => {
          await store.updatePreferences({
            androidFtpHost: androidState.host,
            androidFtpPort: androidState.port,
            androidFtpUser: androidState.username,
            ...(androidState.password ? { androidFtpPassword: androidState.password } : {})
          });
          renderHero();
          close();
        },
        (err) => {
          statusEl.textContent = err.message || tError(err.code);
          statusEl.className = "inline-status err";
        }
      );
    });

    foot.append(testBtn, saveBtn);
    form.appendChild(foot);
    body.appendChild(form);
    card.append(head, body);
    host.appendChild(card);
  });
}

function buildDatePresetBar(onPreset) {
  const row = document.createElement("div");
  row.className = "action-row";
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
    btn.addEventListener("click", () => onPreset(computeDatePreset(p.key), p.key));
    row.appendChild(btn);
  }
  return row;
}

function openIPhoneScopeModal() {
  openHostModal("iphone-scope", (host, close) => {
    const card = document.createElement("div");
    card.className = "modal-card";

    const head = document.createElement("div");
    head.className = "modal-head";
    const title = document.createElement("span");
    title.className = "modal-title";
    title.textContent = t("ScopeModalTitle");
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "tool-btn";
    closeBtn.textContent = t("CloseBtn");
    closeBtn.addEventListener("click", close);
    head.append(title, closeBtn);

    const draft = {
      scopeMode: iphoneScopeState.scopeMode,
      dateFrom: iphoneScopeState.dateFrom,
      dateTo: iphoneScopeState.dateTo,
      selectedSubfolders: [...iphoneScopeState.selectedSubfolders],
      includeUndated: iphoneScopeState.includeUndated
    };

    const body = document.createElement("div");
    body.className = "modal-body stack";

    const renderBody = () => {
      body.innerHTML = "";
      const pendingCount = (store.pendingItems || []).length;

      const modeStack = document.createElement("div");
      modeStack.className = "radio-stack";
      for (const opt of [
        { val: "all", label: t("ScopeModalFull") },
        { val: "date", label: t("ScopeModalDateRange") },
        { val: "folder", label: t("LabelSubfolderFilter") },
        { val: "manual", label: `${t("ScopeGoogleManual")} (${pendingCount})` }
      ]) {
        const row = document.createElement("label");
        row.className = "check-row";
        const r = document.createElement("input");
        r.type = "radio";
        r.name = "iphoneScopeMode";
        r.value = opt.val;
        r.checked = draft.scopeMode === opt.val;
        r.addEventListener("change", () => {
          if (!r.checked) return;
          draft.scopeMode = opt.val;
          renderBody();
        });
        const span = document.createElement("span");
        span.textContent = opt.label;
        row.append(r, span);
        if (opt.val === "manual") {
          const btn = document.createElement("button");
          btn.type = "button";
          btn.className = "tool-btn";
          btn.textContent = t("BtnViewEditPendingList");
          btn.addEventListener("click", (e) => {
            e.preventDefault();
            openManualModal();
          });
          row.appendChild(btn);
        }
        modeStack.appendChild(row);
      }
      body.appendChild(modeStack);

      if (draft.scopeMode === "date") {
        const grid = document.createElement("div");
        grid.className = "grid-2";
        grid.innerHTML = `
          <div class="field-group">
            <label>${escapeHtml(t("LabelDateFrom"))}</label>
            <input type="date" class="field-input mono" data-role="from" value="${escapeAttr(draft.dateFrom)}" />
          </div>
          <div class="field-group">
            <label>${escapeHtml(t("LabelDateTo"))}</label>
            <input type="date" class="field-input mono" data-role="to" value="${escapeAttr(draft.dateTo)}" />
          </div>
        `;
        const fromIn = grid.querySelector('[data-role="from"]');
        const toIn = grid.querySelector('[data-role="to"]');
        fromIn.addEventListener("change", () => { draft.dateFrom = fromIn.value; renderSummary(); });
        toIn.addEventListener("change", () => { draft.dateTo = toIn.value; renderSummary(); });
        body.appendChild(grid);

        body.appendChild(buildDatePresetBar(({ from, to }) => {
          draft.dateFrom = from;
          draft.dateTo = to;
          fromIn.value = from;
          toIn.value = to;
          renderSummary();
        }));

        const undatedRow = document.createElement("div");
        undatedRow.className = "action-row";
        for (const u of [
          { val: true, label: t("ScopeUndatedInclude") },
          { val: false, label: t("ScopeUndatedSkip") }
        ]) {
          const lbl = document.createElement("label");
          lbl.className = "check-row";
          const cb = document.createElement("input");
          cb.type = "radio";
          cb.name = "iphoneUndated";
          cb.checked = draft.includeUndated === u.val;
          cb.addEventListener("change", () => { draft.includeUndated = u.val; renderSummary(); });
          lbl.append(cb, document.createTextNode(u.label));
          undatedRow.appendChild(lbl);
        }
        body.appendChild(undatedRow);
      }

      if (draft.scopeMode === "folder") {
        const fg = document.createElement("div");
        fg.className = "field-group";
        const lbl = document.createElement("label");
        lbl.textContent = t("LabelSubfolderFilter");
        const inp = document.createElement("input");
        inp.type = "text";
        inp.className = "field-input mono";
        inp.placeholder = "100APPLE, 101APPLE";
        inp.value = draft.selectedSubfolders.join(", ");
        inp.addEventListener("input", () => {
          draft.selectedSubfolders = inp.value.split(",").map((s) => s.trim()).filter(Boolean);
          renderSummary();
        });
        fg.append(lbl, inp);
        body.appendChild(fg);
      }

      const sumBox = document.createElement("div");
      sumBox.className = "inline-status ok";
      sumBox.dataset.role = "summary";
      body.appendChild(sumBox);
      renderSummary();
    };

    const renderSummary = () => {
      const box = body.querySelector('[data-role="summary"]');
      if (!box) return;
      if (draft.scopeMode === "date") {
        box.textContent = `${t("ScopeModalDateRange")}: ${draft.dateFrom || "—"} ~ ${draft.dateTo || "—"} · ${draft.includeUndated ? t("ScopeUndatedInclude") : t("ScopeUndatedSkip")}`;
      } else if (draft.scopeMode === "folder") {
        box.textContent = draft.selectedSubfolders.length > 0
          ? `${t("LabelSubfolderFilter")}: ${draft.selectedSubfolders.join(", ")}`
          : t("ScopeSubfolderFilterOffHint");
      } else if (draft.scopeMode === "manual") {
        box.textContent = `${t("ScopeGoogleManual")} (${(store.pendingItems || []).length})`;
      } else {
        box.textContent = t("ScopeModalFull");
      }
    };

    renderBody();

    const foot = document.createElement("div");
    foot.className = "modal-foot";
    const okBtn = document.createElement("button");
    okBtn.type = "button";
    okBtn.className = "tool-btn primary";
    okBtn.textContent = t("BtnConfirm");
    okBtn.addEventListener("click", () => {
      Object.assign(iphoneScopeState, draft);
      renderHero();
      close();
    });
    foot.appendChild(okBtn);

    card.append(head, body, foot);
    host.appendChild(card);
  });
}

function openAndroidScopeModal() {
  openHostModal("android-scope", (host, close) => {
    const card = document.createElement("div");
    card.className = "modal-card modal-card-wide";

    const head = document.createElement("div");
    head.className = "modal-head";
    const title = document.createElement("span");
    title.className = "modal-title";
    title.textContent = t("ScopeModalTitle");
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "tool-btn";
    closeBtn.textContent = t("CloseBtn");
    closeBtn.addEventListener("click", close);
    head.append(title, closeBtn);

    const draft = {
      scopeMode: androidState.scopeMode || "default",
      selectedAlbumPaths: [...androidState.selectedAlbumPaths],
      customAlbumPaths: [...(androidState.customAlbumPaths || [])],
      includePhotos: androidState.includePhotos,
      includeVideos: androidState.includeVideos,
      includeScreenshots: androidState.includeScreenshots,
      includeHeic: androidState.includeHeic,
      ignoreSmallImages: androidState.ignoreSmallImages,
      minImageKb: androidState.minImageKb || 100,
      includeUndated: androidState.includeUndated !== false,
      groupByDevice: androidState.groupByDevice,
      dateFrom: androidState.dateFrom,
      dateTo: androidState.dateTo
    };

    const body = document.createElement("div");
    body.className = "modal-body stack";

    const renderBody = () => {
      body.innerHTML = "";
      const pendingCount = (store.pendingItems || []).length;

      // 1. Mode radios (WPF ScopeModalScopeModeHeader)
      const modeHead = document.createElement("div");
      modeHead.style.fontWeight = "600";
      modeHead.textContent = t("ScopeModalScopeModeHeader");
      body.appendChild(modeHead);

      const modeStack = document.createElement("div");
      modeStack.className = "radio-stack";
      for (const opt of [
        { val: "default", label: t("ScopeModalDefaultMode") },
        { val: "all", label: t("ScopeModalAllMode") },
        { val: "date", label: t("ScopeModalDateRange") },
        { val: "advanced", label: t("ScopeModalAdvanced") },
        { val: "manual", label: `${t("ScopeGoogleManual")} (${pendingCount})` }
      ]) {
        const row = document.createElement("label");
        row.className = "check-row";
        const r = document.createElement("input");
        r.type = "radio";
        r.name = "androidScopeMode";
        r.value = opt.val;
        r.checked = draft.scopeMode === opt.val;
        r.addEventListener("change", () => {
          if (!r.checked) return;
          draft.scopeMode = opt.val;
          if (opt.val === "default" && androidState.albums.length > 0) {
            draft.selectedAlbumPaths = androidState.albums.filter((a) => a.isDefaultSelected).map((a) => a.remotePath);
          } else if (opt.val === "all" && androidState.albums.length > 0) {
            draft.selectedAlbumPaths = androidState.albums.map((a) => a.remotePath);
          }
          renderBody();
        });
        const span = document.createElement("span");
        span.textContent = opt.label;
        row.append(r, span);
        if (opt.val === "manual") {
          const btn = document.createElement("button");
          btn.type = "button";
          btn.className = "tool-btn";
          btn.textContent = t("BtnViewEditPendingList");
          btn.addEventListener("click", (e) => {
            e.preventDefault();
            openManualModal();
          });
          row.appendChild(btn);
        }
        modeStack.appendChild(row);
      }
      body.appendChild(modeStack);

      // Date range + presets when date mode
      if (draft.scopeMode === "date") {
        const grid = document.createElement("div");
        grid.className = "grid-2";
        grid.innerHTML = `
          <div class="field-group">
            <label>${escapeHtml(t("LabelDateFrom"))}</label>
            <input type="date" class="field-input mono" data-filter="dateFrom" value="${escapeAttr(draft.dateFrom)}" />
          </div>
          <div class="field-group">
            <label>${escapeHtml(t("LabelDateTo"))}</label>
            <input type="date" class="field-input mono" data-filter="dateTo" value="${escapeAttr(draft.dateTo)}" />
          </div>
        `;
        const fIn = grid.querySelector('[data-filter="dateFrom"]');
        const tIn = grid.querySelector('[data-filter="dateTo"]');
        fIn.addEventListener("change", () => { draft.dateFrom = fIn.value; updateSum(); });
        tIn.addEventListener("change", () => { draft.dateTo = tIn.value; updateSum(); });
        body.appendChild(grid);
        body.appendChild(buildDatePresetBar(({ from, to }) => {
          draft.dateFrom = from;
          draft.dateTo = to;
          fIn.value = from;
          tIn.value = to;
          updateSum();
        }));
      }

      // 2. Albums section (WPF ScopeAlbumHeader + Rescan / Select All / Deselect All + custom path)
      if (draft.scopeMode !== "manual") {
        const albBar = document.createElement("div");
        albBar.className = "action-row";
        const albTitle = document.createElement("strong");
        albTitle.textContent = t("ScopeAlbumHeader");
        const rescanBtn = document.createElement("button");
        rescanBtn.type = "button";
        rescanBtn.className = "tool-btn";
        rescanBtn.textContent = t("BtnRescanAlbums");
        rescanBtn.disabled = !androidState.host.trim();
        rescanBtn.addEventListener("click", () => {
          runCommand(rescanBtn, async () => {
            await scanAndroidAlbums();
            draft.selectedAlbumPaths = [...androidState.selectedAlbumPaths];
            renderBody();
          });
        });
        const selAllBtn = document.createElement("button");
        selAllBtn.type = "button";
        selAllBtn.className = "tool-btn";
        selAllBtn.textContent = t("BtnSelectAllAlbums");
        selAllBtn.addEventListener("click", () => {
          draft.scopeMode = "advanced";
          draft.selectedAlbumPaths = androidState.albums.map((a) => a.remotePath).concat(draft.customAlbumPaths);
          renderBody();
        });
        const deselBtn = document.createElement("button");
        deselBtn.type = "button";
        deselBtn.className = "tool-btn";
        deselBtn.textContent = t("BtnDeselectAllAlbums");
        deselBtn.addEventListener("click", () => {
          draft.scopeMode = "advanced";
          draft.selectedAlbumPaths = [];
          renderBody();
        });
        albBar.append(albTitle, rescanBtn, selAllBtn, deselBtn);
        body.appendChild(albBar);

        const albumList = document.createElement("div");
        albumList.className = "recycled-scroll-box stack";
        const selected = new Set(draft.selectedAlbumPaths);
        const allAlbums = [
          ...androidState.albums,
          ...draft.customAlbumPaths
            .filter((cp) => !androidState.albums.some((a) => a.remotePath === cp))
            .map((cp) => ({ remotePath: cp, displayName: cp, fileCount: null, totalSizeText: "" }))
        ];
        if (allAlbums.length > 0) {
          for (const alb of allAlbums) {
            const label = document.createElement("label");
            label.className = "check-row";
            const cb = document.createElement("input");
            cb.type = "checkbox";
            cb.checked = selected.has(alb.remotePath);
            cb.addEventListener("change", () => {
              draft.scopeMode = "advanced";
              if (cb.checked) selected.add(alb.remotePath);
              else selected.delete(alb.remotePath);
              draft.selectedAlbumPaths = Array.from(selected);
              updateSum();
            });
            const span = document.createElement("span");
            span.textContent = alb.fileCount !== null
              ? `${alb.displayName} (${alb.fileCount} · ${alb.totalSizeText})`
              : alb.displayName;
            label.append(cb, span);
            albumList.appendChild(label);
          }
        } else {
          const empty = document.createElement("div");
          empty.className = "muted-text";
          empty.textContent = draft.selectedAlbumPaths.join(", ") || "/DCIM/Camera";
          albumList.appendChild(empty);
        }
        body.appendChild(albumList);

        const customRow = document.createElement("div");
        customRow.className = "inline-form";
        const customIn = document.createElement("input");
        customIn.type = "text";
        customIn.className = "field-input mono grow";
        customIn.placeholder = "/DCIM/CustomAlbum";
        const addCustomBtn = document.createElement("button");
        addCustomBtn.type = "button";
        addCustomBtn.className = "tool-btn";
        addCustomBtn.textContent = t("BtnAddCustomAlbumPath");
        addCustomBtn.addEventListener("click", () => {
          const val = customIn.value.trim();
          if (!val) return;
          if (!draft.customAlbumPaths.includes(val)) draft.customAlbumPaths.push(val);
          if (!draft.selectedAlbumPaths.includes(val)) draft.selectedAlbumPaths.push(val);
          draft.scopeMode = "advanced";
          renderBody();
        });
        customRow.append(customIn, addCustomBtn);
        body.appendChild(customRow);

        // 3. Filters (WPF ScopeFilterHeader)
        const filtHead = document.createElement("div");
        filtHead.style.fontWeight = "600";
        filtHead.textContent = t("ScopeFilterHeader");
        body.appendChild(filtHead);

        const filters = document.createElement("div");
        filters.className = "stack";
        filters.innerHTML = `
          <label class="check-row"><input type="checkbox" data-filter="ignoreSmallImages" ${draft.ignoreSmallImages ? "checked" : ""} /><span>${escapeHtml(t("ScopeFilterSmallImages"))}</span></label>
          <div class="range-row">
            <input type="range" min="10" max="1024" step="10" data-filter="minImageKb" value="${draft.minImageKb}" />
            <span class="range-val mono" data-role="minKbVal">${draft.minImageKb} KB</span>
          </div>
          <label class="check-row"><input type="checkbox" data-filter="includePhotos" ${draft.includePhotos ? "checked" : ""} /><span>${escapeHtml(t("ScopeIncludePhotos"))}</span></label>
          <label class="check-row"><input type="checkbox" data-filter="includeVideos" ${draft.includeVideos ? "checked" : ""} /><span>${escapeHtml(t("ScopeIncludeVideos"))}</span></label>
        `;
        const smallCb = filters.querySelector('[data-filter="ignoreSmallImages"]');
        const kbSlider = filters.querySelector('[data-filter="minImageKb"]');
        const kbVal = filters.querySelector('[data-role="minKbVal"]');
        const pCb = filters.querySelector('[data-filter="includePhotos"]');
        const vCb = filters.querySelector('[data-filter="includeVideos"]');
        smallCb.addEventListener("change", () => { draft.ignoreSmallImages = smallCb.checked; updateSum(); });
        kbSlider.addEventListener("input", () => { draft.minImageKb = Number(kbSlider.value) || 100; kbVal.textContent = `${draft.minImageKb} KB`; updateSum(); });
        pCb.addEventListener("change", () => { draft.includePhotos = pCb.checked; updateSum(); });
        vCb.addEventListener("change", () => { draft.includeVideos = vCb.checked; updateSum(); });
        body.appendChild(filters);
      }

      const sumBox = document.createElement("div");
      sumBox.className = "inline-status ok";
      sumBox.dataset.role = "summary";
      body.appendChild(sumBox);
      updateSum();
    };

    const updateSum = () => {
      const box = body.querySelector('[data-role="summary"]');
      if (!box) return;
      const parts = [draft.scopeMode];
      if (draft.scopeMode === "date") parts.push(`${draft.dateFrom || "—"} ~ ${draft.dateTo || "—"}`);
      if (draft.scopeMode !== "manual") parts.push(`${draft.selectedAlbumPaths.length} ${t("FieldAlbums")}`);
      if (draft.ignoreSmallImages) parts.push(`≥${draft.minImageKb} KB`);
      box.textContent = parts.join(" · ");
    };

    renderBody();

    const foot = document.createElement("div");
    foot.className = "modal-foot";
    const doneBtn = document.createElement("button");
    doneBtn.type = "button";
    doneBtn.className = "tool-btn primary";
    doneBtn.textContent = t("BtnConfirm");
    doneBtn.addEventListener("click", () => {
      Object.assign(androidState, draft);
      renderHero();
      close();
    });
    foot.appendChild(doneBtn);

    card.append(head, body, foot);
    host.appendChild(card);
  });
}

function openWirelessScopeModal() {
  const pairingId = selectedWirelessPeerId || "default";
  openHostModal("wireless-scope", (host, close) => {
    const card = document.createElement("div");
    card.className = "modal-card modal-card-wide";

    const head = document.createElement("div");
    head.className = "modal-head";
    const title = document.createElement("span");
    title.className = "modal-title";
    title.textContent = t("ScopeModalTitle");
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "tool-btn";
    closeBtn.textContent = t("CloseBtn");
    closeBtn.addEventListener("click", close);
    head.append(title, closeBtn);

    const body = document.createElement("div");
    body.className = "modal-body stack";

    const draft = {
      mode: wirelessScopeState.mode || "default",
      albums: [...(wirelessScopeState.albums || [])],
      dateEnabled: Boolean(wirelessScopeState.dateEnabled),
      from: wirelessScopeState.from || "",
      to: wirelessScopeState.to || "",
      photos: wirelessScopeState.photos !== false,
      videos: wirelessScopeState.videos !== false,
      ignoreSmallImages: wirelessScopeState.ignoreSmallImages !== false,
      minImageKb: wirelessScopeState.minImageKb || 100,
      filterCache: wirelessScopeState.filterCache !== false
    };
    let catalog = wirelessScopeState.catalog;

    const pushPreview = async () => {
      try {
        const res = await wirelessApi.saveScope(pairingId, {
          mode: draft.mode,
          albums: draft.albums,
          dateEnabled: draft.dateEnabled,
          from: draft.from || null,
          to: draft.to || null,
          photos: draft.photos,
          videos: draft.videos,
          ignoreSmallImages: draft.ignoreSmallImages,
          minImageKb: draft.minImageKb,
          filterCache: draft.filterCache
        });
        if (res?.catalog) catalog = res.catalog;
        Object.assign(wirelessScopeState, draft, { catalog });
        renderBody();
      } catch (err) {
        showToast(err?.message || tError(err?.code), "err");
      }
    };

    const renderBody = () => {
      body.innerHTML = "";
      const modeRow = document.createElement("div");
      modeRow.className = "form-row";
      const modeLbl = document.createElement("label");
      modeLbl.textContent = t("ScopeModalScopeModeHeader");
      const modeSel = document.createElement("select");
      modeSel.className = "field-select";
      for (const m of [
        { val: "default", label: t("PairDefault") },
        { val: "all", label: t("ScopeModalAllMode") },
        { val: "date", label: t("ScopeModalDateRange") },
        { val: "advanced", label: t("PairAdvanced") }
      ]) {
        const o = document.createElement("option");
        o.value = m.val;
        o.textContent = m.label;
        o.selected = draft.mode === m.val;
        modeSel.appendChild(o);
      }
      modeSel.addEventListener("change", () => {
        draft.mode = modeSel.value;
        if (draft.mode === "date") draft.dateEnabled = true;
        renderBody();
        pushPreview();
      });
      modeRow.append(modeLbl, modeSel);
      body.appendChild(modeRow);

      const dateCbRow = document.createElement("label");
      dateCbRow.className = "check-row";
      const dateCb = document.createElement("input");
      dateCb.type = "checkbox";
      dateCb.checked = draft.dateEnabled;
      dateCb.addEventListener("change", () => {
        draft.dateEnabled = dateCb.checked;
        renderBody();
        pushPreview();
      });
      dateCbRow.append(dateCb, document.createTextNode(t("ScopeModalDateRange")));
      body.appendChild(dateCbRow);

      if (draft.dateEnabled) {
        const grid = document.createElement("div");
        grid.className = "grid-2";
        grid.innerHTML = `
          <div class="field-group">
            <label>${escapeHtml(t("LabelDateFrom"))}</label>
            <input type="date" class="field-input mono" data-role="wFrom" value="${escapeAttr(draft.from)}" />
          </div>
          <div class="field-group">
            <label>${escapeHtml(t("LabelDateTo"))}</label>
            <input type="date" class="field-input mono" data-role="wTo" value="${escapeAttr(draft.to)}" />
          </div>
        `;
        const fIn = grid.querySelector('[data-role="wFrom"]');
        const tIn = grid.querySelector('[data-role="wTo"]');
        fIn.addEventListener("change", () => { draft.from = fIn.value; pushPreview(); });
        tIn.addEventListener("change", () => { draft.to = tIn.value; pushPreview(); });
        body.appendChild(grid);
        body.appendChild(buildDatePresetBar(({ from, to }, key) => {
          draft.from = from;
          draft.to = to;
          if (key === "clear") draft.dateEnabled = false;
          renderBody();
          pushPreview();
        }));
      }

      // Albums from phone catalog
      const albHead = document.createElement("div");
      albHead.className = "action-row";
      const albTitle = document.createElement("strong");
      albTitle.textContent = t("ScopeAlbumHeader");
      const refreshAlbBtn = document.createElement("button");
      refreshAlbBtn.type = "button";
      refreshAlbBtn.className = "tool-btn";
      refreshAlbBtn.textContent = t("PairRefresh");
      refreshAlbBtn.addEventListener("click", () => runCommand(refreshAlbBtn, pushPreview));
      const allBtn = document.createElement("button");
      allBtn.type = "button";
      allBtn.className = "tool-btn";
      allBtn.textContent = t("BtnSelectAllAlbums");
      allBtn.addEventListener("click", () => {
        draft.mode = "advanced";
        draft.albums = (catalog?.albums || []).map((a) => a.id);
        renderBody();
        pushPreview();
      });
      const noneBtn = document.createElement("button");
      noneBtn.type = "button";
      noneBtn.className = "tool-btn";
      noneBtn.textContent = t("BtnDeselectAllAlbums");
      noneBtn.addEventListener("click", () => {
        draft.mode = "advanced";
        draft.albums = [];
        renderBody();
        pushPreview();
      });
      albHead.append(albTitle, refreshAlbBtn, allBtn, noneBtn);
      body.appendChild(albHead);

      const albBox = document.createElement("div");
      albBox.className = "recycled-scroll-box stack";
      const phoneAlbums = catalog?.albums || [];
      if (phoneAlbums.length > 0) {
        const set = new Set(draft.albums);
        for (const a of phoneAlbums) {
          const lbl = document.createElement("label");
          lbl.className = "check-row";
          const cb = document.createElement("input");
          cb.type = "checkbox";
          cb.checked = draft.mode === "default" ? a.isDefault : draft.mode === "advanced" ? set.has(a.id) : true;
          cb.addEventListener("change", () => {
            draft.mode = "advanced";
            if (cb.checked) set.add(a.id);
            else set.delete(a.id);
            draft.albums = Array.from(set);
            pushPreview();
          });
          lbl.append(cb, document.createTextNode(`${a.name} (${a.count})`));
          albBox.appendChild(lbl);
        }
      } else {
        const muted = document.createElement("div");
        muted.className = "muted-text";
        muted.textContent = t("PairNoDevices");
        albBox.appendChild(muted);
      }
      body.appendChild(albBox);

      // Media filters
      const filt = document.createElement("div");
      filt.className = "stack";
      filt.innerHTML = `
        <label class="check-row"><input type="checkbox" data-w="photos" ${draft.photos ? "checked" : ""} /><span>${escapeHtml(t("ScopeIncludePhotos"))}</span></label>
        <label class="check-row"><input type="checkbox" data-w="videos" ${draft.videos ? "checked" : ""} /><span>${escapeHtml(t("ScopeIncludeVideos"))}</span></label>
        <label class="check-row"><input type="checkbox" data-w="small" ${draft.ignoreSmallImages ? "checked" : ""} /><span>${escapeHtml(t("PairSmallImages"))}</span></label>
        <label class="check-row"><input type="checkbox" data-w="cache" ${draft.filterCache ? "checked" : ""} /><span>${escapeHtml(t("PairFilterCache"))}</span></label>
      `;
      filt.querySelector('[data-w="photos"]').addEventListener("change", (e) => { draft.photos = e.target.checked; pushPreview(); });
      filt.querySelector('[data-w="videos"]').addEventListener("change", (e) => { draft.videos = e.target.checked; pushPreview(); });
      filt.querySelector('[data-w="small"]').addEventListener("change", (e) => { draft.ignoreSmallImages = e.target.checked; pushPreview(); });
      filt.querySelector('[data-w="cache"]').addEventListener("change", (e) => { draft.filterCache = e.target.checked; pushPreview(); });
      body.appendChild(filt);

      const sumBox = document.createElement("div");
      sumBox.className = catalog?.error ? "inline-status err" : "inline-status ok";
      sumBox.textContent = catalog?.error || formatWirelessScopeSummary();
      body.appendChild(sumBox);
    };

    renderBody();
    wirelessApi.getScope(pairingId).then((res) => {
      if (res?.scope) Object.assign(draft, res.scope);
      if (res?.catalog) catalog = res.catalog;
      Object.assign(wirelessScopeState, draft, { catalog });
      renderBody();
    }).catch(() => {});

    const foot = document.createElement("div");
    foot.className = "modal-foot";
    const okBtn = document.createElement("button");
    okBtn.type = "button";
    okBtn.className = "tool-btn primary";
    okBtn.textContent = t("BtnConfirm");
    okBtn.addEventListener("click", async () => {
      await pushPreview();
      renderHero();
      close();
    });
    foot.appendChild(okBtn);

    card.append(head, body, foot);
    host.appendChild(card);
  });
}

function openRenameDeviceModal(udid, currentName) {
  const wrap = document.createElement("div");
  wrap.className = "stack";
  const hint = document.createElement("div");
  hint.className = "muted-text";
  hint.style.fontSize = "12.5px";
  hint.textContent = t("RenameModalHint");
  wrap.appendChild(hint);
  const fg = document.createElement("div");
  fg.className = "field-group";
  const lbl = document.createElement("label");
  lbl.textContent = t("ColDeviceName");
  const inp = document.createElement("input");
  inp.type = "text";
  inp.className = "field-input";
  inp.value = currentName || "";
  fg.append(lbl, inp);
  const errEl = document.createElement("div");
  errEl.className = "inline-status err hidden";
  wrap.append(fg, errEl);

  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.className = "tool-btn";
  cancelBtn.textContent = t("BtnCancel");

  const saveBtn = document.createElement("button");
  saveBtn.type = "button";
  saveBtn.className = "tool-btn primary";
  saveBtn.textContent = t("BtnSave");

  const modal = pushModal({
    id: "rename-device",
    title: t("BtnRenameDevice"),
    body: wrap,
    footer: [cancelBtn, saveBtn]
  });

  cancelBtn.addEventListener("click", () => modal.close());
  saveBtn.addEventListener("click", () => {
    const next = inp.value.trim();
    if (!next) return;
    runCommand(
      saveBtn,
      async () => {
        await deviceIdentityApi.renameDevice(store.primaryRootId, udid, next);
        modal.close();
        showToast(t("DeviceRenamedToast"), "ok");
        await loadStats();
      },
      (err) => {
        errEl.className = "inline-status err";
        errEl.textContent = err.message || tError(err.code);
      }
    );
  });
  setTimeout(() => inp.focus(), 30);
}

async function verifyWirelessOfferIdentity(offer) {
  const peer = (wirelessStatus?.peers || []).find((p) => p.pairingId === offer.pairingId) || {};
  if (offer.isTemporary || peer.isTemporary) {
    return true;
  }
  const platform = String(offer.platform || peer.platform || "android").toLowerCase();
  if (platform === "iphone" || platform === "ios") {
    return true;
  }
  const identity = await verifyOrBindDeviceIdentity({
    libraryId: store.primaryRootId,
    platform: "android",
    model: offer.model || peer.model || peer.name || "Android",
    deviceCodeHint: offer.deviceCode || peer.archiveId || peer.deviceCode || "",
    udidHint: offer.udid || peer.udid || ""
  });
  return Boolean(identity?.ok);
}

function openDeviceSessionsModal(dev) {
  const isTemp = Boolean(dev.isTemporary) || String(dev.udid || "").toLowerCase().startsWith("temp:");
  const isIPhone = Boolean(dev.isIPhone) || String(dev.deviceType || "").toLowerCase().includes("iphone");
  const needsUpdate = Boolean(dev.needsIdentityUpdate);
  const pendingAuto = Boolean(dev.pendingAutoInherit);
  const wrap = document.createElement("div");
  wrap.className = "stack";

  // WPF Device Meta Summary Card (DeviceBackupHistoryDialog.xaml Row 1)
  const metaBar = document.createElement("div");
  metaBar.style.display = "flex";
  metaBar.style.justifyContent = "space-between";
  metaBar.style.alignItems = "flex-start";
  metaBar.style.gap = "14px";
  metaBar.style.flexWrap = "wrap";
  metaBar.style.paddingBottom = "10px";
  metaBar.style.borderBottom = "1px solid var(--border-soft)";

  const metaLeft = document.createElement("div");
  metaLeft.className = "stack";
  metaLeft.style.gap = "4px";

  const nameRow = document.createElement("div");
  nameRow.className = "action-row";
  nameRow.innerHTML = `
    <strong style="font-size:15px">${escapeHtml(dev.name || dev.udid || "—")}</strong>
    <span class="pill">${escapeHtml(dev.model || dev.deviceType || "—")}</span>
    ${isTemp ? `<span class="hero-status-pill warn">${escapeHtml(t("BadgeTemporaryDevice"))}</span>` : ""}
    ${needsUpdate ? `<span class="hero-status-pill warn">${escapeHtml(t("BadgeNeedsUpdate"))}</span>` : ""}
  `;

  const serialRow = document.createElement("div");
  serialRow.className = "action-row";
  serialRow.style.fontSize = "12px";
  const serialText = document.createElement("span");
  if (dev.deviceCode) {
    serialText.innerHTML = `<span class="muted-text">${escapeHtml(t("HistSerialLabel"))}</span> <span class="mono">${escapeHtml(dev.deviceCode)}</span>`;
  } else if (needsUpdate) {
    serialText.innerHTML = `<span class="muted-text">${escapeHtml(t("HistSerialLabel"))}</span> <span class="hero-status-pill warn">${escapeHtml(t("BadgeNeedsUpdate"))}</span>`;
  } else if (pendingAuto) {
    serialText.innerHTML = `<span class="muted-text">${escapeHtml(t("HistSerialLabel"))}</span> <span class="muted-text">${escapeHtml(t("HintIPhoneAutoInherit"))}</span>`;
  } else {
    serialText.innerHTML = `<span class="muted-text">${escapeHtml(t("HistSerialLabel"))}</span> <span class="muted-text">—</span>`;
  }

  serialRow.append(serialText);

  if (!isIPhone) {
    const bindBtn = document.createElement("button");
    bindBtn.type = "button";
    bindBtn.className = (isTemp || needsUpdate) ? "tool-btn primary" : "tool-btn";
    bindBtn.textContent = needsUpdate ? t("BtnUpdateNow") : (isTemp ? t("BtnFixIdentity") : t("BtnRebindPhone"));
    bindBtn.title = t("BtnRebindPhoneTip");
    bindBtn.addEventListener("click", async () => {
      const res = await verifyOrBindDeviceIdentity({
        libraryId: store.primaryRootId,
        platform: "android",
        model: dev.model || dev.name || "UNKNOWN",
        host: androidState.host.trim(),
        port: Number(androidState.port) || 2121,
        username: androidState.username || "anonymous",
        password: androidState.password || "",
        writeToFtp: Boolean(androidState.host.trim()),
        forceBindModal: true,
        tempUdid: isTemp ? dev.udid : "",
        legacyUdid: isTemp ? "" : dev.udid,
        legacyPhCode: dev.legacyPhCode || dev.hardwareSerial || ""
      });
      if (res?.ok) {
        modal.close();
        await loadStats();
      }
    });
    serialRow.append(bindBtn);
  }

  const renameBtn = document.createElement("button");
  renameBtn.type = "button";
  renameBtn.className = "tool-btn";
  renameBtn.textContent = t("BtnRenameDevice");
  renameBtn.addEventListener("click", () => openRenameDeviceModal(dev.udid, dev.name || dev.udid));

  const firstSeenSpan = document.createElement("span");
  firstSeenSpan.className = "muted-text";
  firstSeenSpan.innerHTML = `${escapeHtml(t("HistFirstSeenLabel"))} ${escapeHtml(formatDateTime(dev.firstSeen || dev.lastSeen))}`;

  serialRow.append(renameBtn, firstSeenSpan);
  metaLeft.append(nameRow, serialRow);
  if (needsUpdate) {
    const legacyHint = document.createElement("div");
    legacyHint.className = "muted-text";
    legacyHint.style.fontSize = "12px";
    legacyHint.textContent = t("HintDeviceCodeNeedsUpdate");
    metaLeft.appendChild(legacyHint);
  }

  const metaRight = document.createElement("div");
  metaRight.className = "action-row";
  metaRight.innerHTML = `
    <div class="kpi-tile" style="padding:6px 12px;min-width:96px">
      <div class="kpi-label">${escapeHtml(t("HistSessionCountLabel"))}</div>
      <div class="kpi-val" style="font-size:15px">${formatNumber(dev.totalSessions)} ${escapeHtml(t("UnitTimes"))}</div>
    </div>
    <div class="kpi-tile" style="padding:6px 12px;min-width:130px">
      <div class="kpi-label">${escapeHtml(t("HistFileVolumeLabel"))}</div>
      <div class="kpi-val accent-ok" style="font-size:15px">${formatNumber(dev.totalFiles)} ${escapeHtml(t("UnitSheet"))} (${escapeHtml(dev.totalSizeText || "0 B")})</div>
    </div>
  `;

  metaBar.append(metaLeft, metaRight);
  wrap.appendChild(metaBar);

  // WPF Split View: Left Sessions List (260px), Right Files Detail
  const sessions = Array.isArray(dev.recentSessions) ? dev.recentSessions : [];
  const split = document.createElement("div");
  split.style.display = "grid";
  split.style.gridTemplateColumns = "260px 1fr";
  split.style.gap = "12px";
  split.style.minHeight = "320px";

  const leftCol = document.createElement("div");
  leftCol.className = "stack";
  const leftHead = document.createElement("div");
  leftHead.style.fontWeight = "600";
  leftHead.style.fontSize = "12.5px";
  leftHead.textContent = t("HistSessionsHeader");
  const leftList = document.createElement("div");
  leftList.className = "recycled-scroll-box stack";
  leftList.style.maxHeight = "360px";

  const rightCol = document.createElement("div");
  rightCol.className = "stack";
  const rightBar = document.createElement("div");
  rightBar.className = "action-row";
  rightBar.style.justifyContent = "space-between";
  const sessionTitle = document.createElement("span");
  sessionTitle.style.fontWeight = "600";
  sessionTitle.style.fontSize = "12.5px";
  sessionTitle.textContent = t("HistSelectSession");
  const searchInput = document.createElement("input");
  searchInput.type = "search";
  searchInput.className = "field-input";
  searchInput.style.width = "190px";
  searchInput.placeholder = t("HistSearchPlaceholder");
  rightBar.append(sessionTitle, searchInput);

  const filesHost = document.createElement("div");
  filesHost.className = "table-wrap";
  filesHost.style.maxHeight = "330px";
  filesHost.style.overflowY = "auto";
  rightCol.append(rightBar, filesHost);

  let selectedSession = sessions[0] || null;
  const sessionCards = [];

  async function loadSessionFiles() {
    if (!selectedSession) {
      filesHost.innerHTML = `<div class="empty-state">${escapeHtml(t("HistEmptyFiles"))}</div>`;
      return;
    }
    const sid = selectedSession.sessionId || selectedSession.id || "";
    sessionTitle.textContent = `${formatDateTime(selectedSession.startedAt)} · ${t("HistFilesLead")}${formatNumber(selectedSession.filesCount)}${t("HistFilesTail")}`;
    const cancelLoad = scheduleInlineLoading(filesHost, t("Loading"));
    try {
      const res = await deviceIdentityApi.sessionFiles(
        store.primaryRootId,
        dev.udid,
        sid,
        searchInput.value.trim(),
        selectedSession.storageId || ""
      );
      cancelLoad();
      const items = Array.isArray(res?.items) ? res.items : [];
      if (items.length === 0) {
        filesHost.innerHTML = `<div class="empty-state">${escapeHtml(t("HistEmptyFiles"))}</div>`;
        return;
      }
      const ft = document.createElement("table");
      ft.className = "data-table mobile-card-table";
      ft.innerHTML = `
        <thead>
          <tr>
            <th>${escapeHtml(t("ColDetailFileName"))}</th>
            <th>${escapeHtml(t("HistColDevicePath"))}</th>
            <th>${escapeHtml(t("HistColDestPath"))}</th>
            <th class="num">${escapeHtml(t("HistColFileSize"))}</th>
            <th>${escapeHtml(t("HistColTransferredAt"))}</th>
            <th></th>
          </tr>
        </thead>
        <tbody></tbody>
      `;
      const ftb = ft.querySelector("tbody");
      for (const it of items) {
        const dest = it.destPath || it.relativePath || "";
        const r = document.createElement("tr");
        r.className = "clickable-row";
        r.innerHTML = `
          <td class="mono">${escapeHtml(it.fileName)}</td>
          <td class="mono" style="font-size:11.5px">${escapeHtml(it.deviceSourcePath || "—")}</td>
          <td class="mono" style="font-size:11.5px">${escapeHtml(dest || "—")}</td>
          <td class="num mono">${escapeHtml(it.sizeText || "—")}</td>
          <td class="mono" style="font-size:11.5px">${escapeHtml(formatDateTime(it.transferredAt))}</td>
          <td></td>
        `;
        const actCell = r.lastElementChild;
        const copyBtn = document.createElement("button");
        copyBtn.type = "button";
        copyBtn.className = "tool-btn";
        copyBtn.textContent = t("HistCopyDestPath");
        copyBtn.addEventListener("click", (e) => {
          e.stopPropagation();
          navigator.clipboard?.writeText(dest).catch(() => {});
          showToast(t("CopiedToast"), "ok", 1800);
        });
        actCell.appendChild(copyBtn);

        const revealFile = () => {
          const baseRoot = selectedSession.archiveRoot || store.primaryRoot?.rootPath;
          if (baseRoot && dest && store.settings?.localFsAvailable) {
            const sep = baseRoot.includes("\\") ? "\\" : "/";
            const full = `${baseRoot.replace(/[\\/]+$/, "")}${sep}${dest.replace(/[\\/]/g, sep)}`;
            fsApi.reveal(full).catch((err) => showToast(tError(err.code) || err.message, "err"));
          } else if (dest) {
            navigator.clipboard?.writeText(dest).catch(() => {});
            showToast(t("CopiedToast"), "ok", 1800);
          }
        };
        r.addEventListener("dblclick", revealFile);
        if (store.settings?.localFsAvailable) {
          const locBtn = document.createElement("button");
          locBtn.type = "button";
          locBtn.className = "tool-btn";
          locBtn.style.marginLeft = "4px";
          locBtn.textContent = t("HistLocateFile");
          locBtn.addEventListener("click", (e) => {
            e.stopPropagation();
            revealFile();
          });
          actCell.appendChild(locBtn);
        }
        ftb.appendChild(r);
      }
      filesHost.innerHTML = "";
      filesHost.appendChild(ft);
    } catch (err) {
      cancelLoad();
      filesHost.innerHTML = `<div class="inline-status err">${escapeHtml(err.message || tError(err.code))}</div>`;
    }
  }

  searchInput.addEventListener("input", () => loadSessionFiles());

  if (sessions.length === 0) {
    leftList.innerHTML = `<div class="empty-state">${escapeHtml(t("HistEmptySessions"))}</div>`;
    filesHost.innerHTML = `<div class="empty-state">${escapeHtml(t("HistEmptyFiles"))}</div>`;
  } else {
    for (const s of sessions) {
      const card = document.createElement("div");
      card.className = "wireless-offer-row";
      card.style.cursor = "pointer";
      if (s === selectedSession) card.style.borderColor = "var(--blue)";
      card.innerHTML = `
        <div style="font-weight:600;font-size:12.5px">🕒 ${escapeHtml(formatDateTime(s.startedAt))}</div>
        <div class="muted-text" style="font-size:11.5px;margin-top:3px">
          <strong style="color:var(--blue)">${escapeHtml(t("HistFilesLead"))}${formatNumber(s.filesCount)}${escapeHtml(t("HistFilesTail"))}</strong>
          · ${escapeHtml(s.totalSizeText || "0 B")}
          ${s.status ? `· <span style="color:var(--ok)">${escapeHtml(s.status)}</span>` : ""}
        </div>
      `;
      card.addEventListener("click", () => {
        selectedSession = s;
        sessionCards.forEach((c) => { c.style.borderColor = ""; });
        card.style.borderColor = "var(--blue)";
        loadSessionFiles();
      });
      sessionCards.push(card);
      leftList.appendChild(card);
    }
    loadSessionFiles();
  }

  leftCol.append(leftHead, leftList);
  split.append(leftCol, rightCol);
  wrap.appendChild(split);

  const footHint = document.createElement("div");
  footHint.className = "muted-text";
  footHint.style.fontSize = "12px";
  footHint.textContent = t("HistDoubleClickHint");
  wrap.appendChild(footHint);

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "tool-btn primary";
  closeBtn.textContent = t("CloseBtn");

  const modal = pushModal({
    id: "device-sessions",
    title: `${t("HistSubtitle")} · ${dev.name || dev.udid}`,
    body: wrap,
    footer: [closeBtn],
    wide: true
  });
  closeBtn.addEventListener("click", () => modal.close());
}

function escapeHtml(str) {
  return String(str ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function escapeAttr(str) {
  return escapeHtml(str).replace(/'/g, "&#39;");
}

export function initBackupView() {
  store.on("root", () => {
    statsLastFetchAt = 0;
    statsLastFingerprint = "";
    renderHero();
    loadStats({ force: true });
  });

  store.on("nav", () => {
    renderHero();
    renderCanvas();
    updateIPhonePolling();
    if (store.tab === "backup" && store.authenticated && !statsData && !statsLoading) {
      loadStats();
    }
  });

  store.on("lang", () => {
    renderHero();
    renderCanvas();
  });

  store.on("preferences", () => {
    syncAndroidDefaultsFromPrefs();
    renderHero();
  });

  store.on("auth", () => {
    updateIPhonePolling();
    if (store.authenticated) {
      loadStats({ force: true });
    } else {
      statsData = null;
      statsLastFetchAt = 0;
      statsLastFingerprint = "";
      renderHero();
      renderCanvas();
    }
  });

  taskRegistry.on("change", (evt) => {
    renderHero();
    const cards = evt?.detail?.cards || [];
    const prevCheck = activeLibraryCheckTask;
    activeLibraryCheckTask = cards.find(
      (c) => c.kind === "LibraryCheck" && (c.state === "Running" || c.state === "Queued")
    ) || null;
    const checkChanged = (prevCheck?.taskId !== activeLibraryCheckTask?.taskId) ||
      (prevCheck?.completedCount !== activeLibraryCheckTask?.completedCount) ||
      (prevCheck?.plannedCount !== activeLibraryCheckTask?.plannedCount);

    let shouldRefreshStats = Boolean(prevCheck && !activeLibraryCheckTask);
    for (const c of cards) {
      if (
        (c.kind === "IPhoneBackup" || c.kind === "AndroidBackup" || c.kind === "WirelessTransfer") &&
        c.state === "Completed" &&
        !lastCompletedBackupIds.has(c.taskId)
      ) {
        lastCompletedBackupIds.add(c.taskId);
        shouldRefreshStats = true;
      }
    }
    if (checkChanged) {
      renderCanvas();
    }
    if (shouldRefreshStats) {
      loadStats({ force: true });
    }
  });

  document.addEventListener("click", () => {
    document.querySelectorAll(".kpi-help-wrap.open").forEach((el) => el.classList.remove("open"));
  });

  document.addEventListener("visibilitychange", updateIPhonePolling);

  syncAndroidDefaultsFromPrefs();
  renderHero();
  renderCanvas();
}
