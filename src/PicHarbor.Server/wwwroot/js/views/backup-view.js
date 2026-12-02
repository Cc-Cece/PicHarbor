import { deviceApi, deviceIdentityApi, libraryApi, runCommand, taskApi, wirelessApi } from "../api.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { openTaskDetailModal, setDrawerOpen } from "../components/task-dock.js";
import { taskRegistry } from "../task-registry.js";
import { getVaultStatus, openVaultUnlockOverlay } from "../components/vault-overlay.js";
import { verifyOrBindDeviceIdentity } from "../components/device-identity-modal.js";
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
  offers: []
};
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
let heroError = "";

const androidState = {
  host: "",
  port: 2121,
  username: "anonymous",
  password: "",
  deviceModel: "Android",
  albums: [],
  selectedAlbumPaths: ["/DCIM/Camera"],
  albumsScanned: false,
  discoveredHosts: [],
  includePhotos: true,
  includeVideos: true,
  includeScreenshots: true,
  includeHeic: true,
  groupByDevice: true,
  dateFrom: "",
  dateTo: ""
};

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

  const shouldPollWireless =
    store.authenticated &&
    store.tab === "backup" &&
    store.deviceMode === "pairing" &&
    !document.hidden;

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
      if (store.deviceMode === "pairing") renderHero();
    }
  } catch (_) {}
}

async function loadStats() {
  if (!store.authenticated) return;
  const rootId = store.primaryRootId;
  if (!rootId) {
    statsData = null;
    renderCanvas();
    return;
  }

  statsLoading = true;
  statsErrorCode = null;
  try {
    statsData = await libraryApi.stats(rootId);
  } catch (err) {
    statsData = null;
    statsErrorCode = err?.code || null;
  } finally {
    statsLoading = false;
    renderCanvas();
  }
}

function iphoneStatusInfo() {
  switch (iphoneProbe.statusCode) {
    case "connected":
      return { cls: "ok", text: t("StatusConnected") };
    case "trust_required":
      return { cls: "warn", text: t("DeviceStatusTrustRequired") };
    case "driver_unavailable":
      return { cls: "err", text: t("DeviceStatusDriverUnavailable") };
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
          <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8">
            <rect x="3" y="5" width="18" height="14" rx="2.5" />
            <circle cx="9" cy="10.5" r="1.5" />
            <path d="M21 16l-5.2-5.2a1.5 1.5 0 0 0-2.1 0L6 19" />
          </svg>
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
    miniRow.className = "hero-mini-row";
    if (iphoneProbe.connected && iphoneProbe.udid) {
      const renameBtn = document.createElement("button");
      renameBtn.type = "button";
      renameBtn.className = "tool-btn";
      renameBtn.textContent = t("BtnRenameDevice");
      renameBtn.addEventListener("click", () => openRenameDeviceModal(iphoneProbe.udid, iphoneProbe.deviceName || "iPhone"));
      miniRow.appendChild(renameBtn);
    }
    const refreshBtn = document.createElement("button");
    refreshBtn.type = "button";
    refreshBtn.className = "tool-btn";
    refreshBtn.textContent = t("BtnRefresh");
    refreshBtn.addEventListener("click", () => runCommand(refreshBtn, probeIPhone));
    miniRow.appendChild(refreshBtn);
    body.appendChild(miniRow);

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
      startBtn.disabled = !iphoneProbe.connected || !root;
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
              groupByDevice: store.preferences.groupMediaByDevice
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
    secRow.className = "hero-sec-row single";
    const logBtn = document.createElement("button");
    logBtn.type = "button";
    logBtn.className = "tool-btn";
    logBtn.textContent = t("HeroTransferLog");
    logBtn.addEventListener("click", () => {
      if (latestTask) openTaskDetailModal(latestTask.taskId, "all");
      else setDrawerOpen(true);
    });
    secRow.appendChild(logBtn);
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
          <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8">
            <rect x="6" y="3" width="12" height="18" rx="2.5" />
            <line x1="10" y1="18" x2="14" y2="18" />
          </svg>
        </div>
        <div class="hero-device-bar"></div>
      </div>
      <div class="hero-device-name">${escapeHtml(androidState.deviceModel || t("DeviceAndroid"))}</div>
      <div class="hero-status-pill ${pillCls}">
        <span class="status-dot ${pillCls}"></span>
        <span>${escapeHtml(pillText)}</span>
      </div>
    `;

    const miniRow = document.createElement("div");
    miniRow.className = "hero-mini-row";
    const paramsBtn = document.createElement("button");
    paramsBtn.type = "button";
    paramsBtn.className = "tool-btn";
    paramsBtn.textContent = t("HeroBtnFtpParams");
    paramsBtn.addEventListener("click", openAndroidFtpModal);

    const scanBtn = document.createElement("button");
    scanBtn.type = "button";
    scanBtn.className = "tool-btn";
    scanBtn.textContent = t("HeroBtnRescan");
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
    bindBtn.className = "tool-btn";
    bindBtn.textContent = t("BtnBindDeviceIdentity");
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
              deviceModel: androidState.deviceModel || "Android",
              selectedAlbumPaths: androidState.selectedAlbumPaths,
              groupByDevice: androidState.groupByDevice,
              organizeScheme: store.preferences.organizeScheme,
              includePhotos: androidState.includePhotos,
              includeVideos: androidState.includeVideos,
              includeScreenshots: androidState.includeScreenshots,
              includeHeic: androidState.includeHeic,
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

  // Pairing mode (WirelessLink)
  const body = document.createElement("div");
  body.className = "hero-center";
  const w = wirelessStatus;
  const statusCls = w.running ? "ok" : "idle";
  const statusLabel = w.running ? t("WirelessListening") : t("WirelessStopped");

  const headerHtml = `
    <div class="hero-device-name">${escapeHtml(t("WirelessCardTitle"))}</div>
    <div class="hero-status-pill ${statusCls}">
      <span class="status-dot ${statusCls}"></span>
      <span>${escapeHtml(statusLabel)}</span>
    </div>
  `;
  body.innerHTML = headerHtml;

  if (w.running && w.qrSvgDataUri) {
    const qrWrap = document.createElement("div");
    qrWrap.className = "wireless-qr";
    const img = document.createElement("img");
    img.src = w.qrSvgDataUri;
    img.alt = "QR";
    qrWrap.appendChild(img);
    body.appendChild(qrWrap);

    if (w.code) {
      const codeEl = document.createElement("div");
      codeEl.className = "wireless-code mono";
      codeEl.textContent = `${t("WirelessCodeLabel")}: ${w.code}`;
      body.appendChild(codeEl);
    }

    if (w.addresses?.length) {
      const addrEl = document.createElement("div");
      addrEl.className = "muted-text mono";
      addrEl.textContent = `${w.addresses[0]}:${w.port}`;
      body.appendChild(addrEl);
    }
  }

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

  if (w.running && w.peers?.length) {
    const peerEl = document.createElement("div");
    peerEl.className = "muted-text";
    const onlineCount = w.peers.filter((p) => p.online).length;
    peerEl.textContent = `${t("WirelessOnlineTitle")}: ${onlineCount}/${w.peers.length}`;
    body.appendChild(peerEl);
  }

  const foot = document.createElement("div");
  foot.className = "hero-actions";

  if (w.running) {
    const refreshCodeBtn = document.createElement("button");
    refreshCodeBtn.type = "button";
    refreshCodeBtn.className = "tool-btn full-width";
    refreshCodeBtn.textContent = t("BtnWirelessRefreshCode");
    refreshCodeBtn.addEventListener("click", () => {
      runCommand(refreshCodeBtn, async () => {
        wirelessStatus = await wirelessApi.refreshCode();
        renderHero();
      });
    });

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
    foot.append(refreshCodeBtn, stopBtn);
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
    { key: "overview", label: t("SubTabBackupExec") },
    { key: "status", label: t("SubTabBackupStatus") }
  ]) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = `seg-btn${sub === item.key ? " active" : ""}`;
    btn.dataset.backupSub = item.key;
    btn.textContent = item.label;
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
      unlockBtn.textContent = t("VaultUnlockBtn");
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
    const switchBtn = document.createElement("button");
    switchBtn.type = "button";
    switchBtn.className = "tool-btn";
    switchBtn.textContent = t("BtnSwitchPrimaryRoot");
    switchBtn.addEventListener("click", () => store.navigate("settings", "backup"));
    head.append(headTitle, switchBtn);

    const body = document.createElement("div");
    body.className = "card-body stack";

    const pathLine = document.createElement("div");
    pathLine.className = "mono muted-text";
    pathLine.textContent = root ? `${root.name} · ${root.rootPath}` : "—";

    const kpis = document.createElement("div");
    kpis.className = "kpi-grid kpi-3";
    kpis.innerHTML = `
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("ArchivedMediaCount"))}</div>
        <div class="kpi-val">${s ? `${formatNumber(s.itemCount)} <span class="kpi-unit">${escapeHtml(t("UnitItem"))}</span>` : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("ArchivedTotalSize"))}</div>
        <div class="kpi-val">${s ? escapeHtml(s.totalSizeText) : "—"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("DiskFreeSpace"))}</div>
        <div class="kpi-val accent-ok">${s ? escapeHtml(s.availableFreeText) : "—"}</div>
      </div>
    `;

    body.append(pathLine, kpis);
    card.append(head, body);
    canvas.appendChild(card);

    if (s && s.hasDatabase) {
      const summaryCard = document.createElement("div");
      summaryCard.className = "card";
      summaryCard.innerHTML = `
        <div class="card-head">${escapeHtml(t("CardDbStatus"))}</div>
        <div class="card-body">
          <table class="kv-table">
            <tr><th>${escapeHtml(t("LabelLastBackupTime"))}</th><td>${escapeHtml(formatDateTime(s.lastBackupTime))}</td></tr>
            <tr><th>${escapeHtml(t("StatTotalFiles"))}</th><td class="mono">${formatNumber(s.totalFiles)}</td></tr>
            <tr><th>${escapeHtml(t("CardConnectedDevices"))}</th><td class="mono">${formatNumber((s.devices || []).length)}</td></tr>
          </table>
        </div>
      `;
      canvas.appendChild(summaryCard);
    }
    return;
  }

  // Sub-tab: status & device history (StatusViewModel)
  const statsCard = document.createElement("div");
  statsCard.className = "card";
  const statsHead = document.createElement("div");
  statsHead.className = "card-head card-head-row";
  const statsTitle = document.createElement("span");
  statsTitle.textContent = t("CardStatsOverview");
  const refreshStatsBtn = document.createElement("button");
  refreshStatsBtn.type = "button";
  refreshStatsBtn.className = "tool-btn";
  refreshStatsBtn.textContent = t("BtnRefresh");
  refreshStatsBtn.disabled = statsLoading;
  refreshStatsBtn.addEventListener("click", () => runCommand(refreshStatsBtn, loadStats));
  statsHead.append(statsTitle, refreshStatsBtn);

  const statsBody = document.createElement("div");
  statsBody.className = "card-body";
  const combinedPhotos = s ? ((s.photosCount || 0) + (s.screenshotsCount || 0)) : 0;
  statsBody.innerHTML = `
    <div class="kpi-grid kpi-5">
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatArchivedItems"))}</div>
        <div class="kpi-val">${s ? formatNumber(s.itemCount) : "0"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatTotalFiles"))}</div>
        <div class="kpi-val">${s ? formatNumber(s.totalFiles) : "0"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatTotalSize"))}</div>
        <div class="kpi-val accent-ok">${s ? escapeHtml(s.totalSizeText) : "0 B"}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatPhotosCount"))}</div>
        <div class="kpi-val">${formatNumber(combinedPhotos)}</div>
      </div>
      <div class="kpi-tile">
        <div class="kpi-label">${escapeHtml(t("StatVideosCount"))}</div>
        <div class="kpi-val accent-warn">${s ? formatNumber(s.videosCount) : "0"}</div>
      </div>
    </div>
  `;
  statsCard.append(statsHead, statsBody);

  const dbCard = document.createElement("div");
  dbCard.className = "card";
  dbCard.innerHTML = `
    <div class="card-head">${escapeHtml(t("CardDbStatus"))}</div>
    <div class="card-body">
      <table class="kv-table">
        <tr><th>${escapeHtml(t("LabelSqliteDbPath"))}</th><td class="mono">${escapeHtml(s?.databasePath || "—")}</td></tr>
        <tr><th>${escapeHtml(t("LabelLastBackupTime"))}</th><td>${escapeHtml(formatDateTime(s?.lastBackupTime))}</td></tr>
      </table>
    </div>
  `;

  const devCard = document.createElement("div");
  devCard.className = "card";
  const devHead = document.createElement("div");
  devHead.className = "card-head";
  devHead.textContent = t("CardConnectedDevices");
  const devBody = document.createElement("div");
  devBody.className = "card-body";

  const devices = Array.isArray(s?.devices) ? s.devices : [];
  if (devices.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty-state";
    empty.textContent = "—";
    devBody.appendChild(empty);
  } else {
    const wrap = document.createElement("div");
    wrap.className = "table-wrap";
    const table = document.createElement("table");
    table.className = "data-table";
    table.innerHTML = `
      <thead>
        <tr>
          <th>${escapeHtml(t("ColDeviceName"))}</th>
          <th>${escapeHtml(t("ColDeviceModel"))}</th>
          <th>${escapeHtml(t("ColDeviceUdid"))}</th>
          <th class="num">${escapeHtml(t("StatTotalFiles"))}</th>
          <th class="num">${escapeHtml(t("PropSize"))}</th>
          <th>${escapeHtml(t("ColLastSeen"))}</th>
        </tr>
      </thead>
      <tbody></tbody>
    `;
    const tbody = table.querySelector("tbody");
    for (const dev of devices) {
      const tr = document.createElement("tr");
      tr.className = "clickable-row";
      tr.innerHTML = `
        <td>${escapeHtml(dev.name || "—")}</td>
        <td>${escapeHtml(dev.model || dev.deviceType || "—")}</td>
        <td class="mono">${escapeHtml(dev.udid || "—")}</td>
        <td class="num mono">${formatNumber(dev.totalFiles)}</td>
        <td class="num mono">${escapeHtml(dev.totalSizeText || "0 B")}</td>
        <td class="mono">${escapeHtml(formatDateTime(dev.lastSeen))}</td>
      `;
      tr.addEventListener("click", () => openDeviceSessionsModal(dev));
      tbody.appendChild(tr);
    }
    wrap.appendChild(table);
    devBody.appendChild(wrap);
  }

  devCard.append(devHead, devBody);
  canvas.append(statsCard, dbCard, devCard);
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

function openAndroidScopeModal() {
  openHostModal("android-scope", (host, close) => {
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

    const body = document.createElement("div");
    body.className = "modal-body stack";

    const albumList = document.createElement("div");
    albumList.className = "stack";
    if (androidState.albums.length > 0) {
      const selected = new Set(androidState.selectedAlbumPaths);
      for (const alb of androidState.albums) {
        const label = document.createElement("label");
        label.className = "check-row";
        const cb = document.createElement("input");
        cb.type = "checkbox";
        cb.checked = selected.has(alb.remotePath);
        cb.addEventListener("change", () => {
          if (cb.checked) selected.add(alb.remotePath);
          else selected.delete(alb.remotePath);
          androidState.selectedAlbumPaths = Array.from(selected);
        });
        const span = document.createElement("span");
        span.textContent = `${alb.displayName} (${alb.fileCount} · ${alb.totalSizeText})`;
        label.append(cb, span);
        albumList.appendChild(label);
      }
    } else {
      const grp = document.createElement("div");
      grp.className = "field-group";
      grp.innerHTML = `
        <label>${escapeHtml(t("FieldAlbums"))}</label>
        <input type="text" class="field-input mono" data-role="customAlbums" value="${escapeAttr(androidState.selectedAlbumPaths.join(", "))}" />
      `;
      albumList.appendChild(grp);
    }

    const filters = document.createElement("div");
    filters.className = "stack";
    filters.innerHTML = `
      <label class="check-row"><input type="checkbox" data-filter="includePhotos" ${androidState.includePhotos ? "checked" : ""} /><span>${escapeHtml(t("ScopeIncludePhotos"))}</span></label>
      <label class="check-row"><input type="checkbox" data-filter="includeVideos" ${androidState.includeVideos ? "checked" : ""} /><span>${escapeHtml(t("ScopeIncludeVideos"))}</span></label>
      <label class="check-row"><input type="checkbox" data-filter="includeScreenshots" ${androidState.includeScreenshots ? "checked" : ""} /><span>${escapeHtml(t("FilterScreenshots"))}</span></label>
      <label class="check-row"><input type="checkbox" data-filter="includeHeic" ${androidState.includeHeic ? "checked" : ""} /><span>HEIC / HEIF</span></label>
      <label class="check-row"><input type="checkbox" data-filter="groupByDevice" ${androidState.groupByDevice ? "checked" : ""} /><span>${escapeHtml(t("SettingsSubdirDeviceOption"))}</span></label>
      <div class="grid-2">
        <div class="field-group">
          <label>${escapeHtml(t("FieldDateFrom"))}</label>
          <input type="date" class="field-input" data-filter="dateFrom" value="${escapeAttr(androidState.dateFrom)}" />
        </div>
        <div class="field-group">
          <label>${escapeHtml(t("FieldDateTo"))}</label>
          <input type="date" class="field-input" data-filter="dateTo" value="${escapeAttr(androidState.dateTo)}" />
        </div>
      </div>
    `;

    const foot = document.createElement("div");
    foot.className = "modal-foot";
    const doneBtn = document.createElement("button");
    doneBtn.type = "button";
    doneBtn.className = "tool-btn primary";
    doneBtn.textContent = t("BtnDone");
    doneBtn.addEventListener("click", () => {
      const customInput = albumList.querySelector('[data-role="customAlbums"]');
      if (customInput) {
        androidState.selectedAlbumPaths = customInput.value
          .split(",")
          .map((s) => s.trim())
          .filter(Boolean);
      }
      androidState.includePhotos = filters.querySelector('[data-filter="includePhotos"]').checked;
      androidState.includeVideos = filters.querySelector('[data-filter="includeVideos"]').checked;
      androidState.includeScreenshots = filters.querySelector('[data-filter="includeScreenshots"]').checked;
      androidState.includeHeic = filters.querySelector('[data-filter="includeHeic"]').checked;
      androidState.groupByDevice = filters.querySelector('[data-filter="groupByDevice"]').checked;
      androidState.dateFrom = filters.querySelector('[data-filter="dateFrom"]').value;
      androidState.dateTo = filters.querySelector('[data-filter="dateTo"]').value;
      renderHero();
      close();
    });
    foot.appendChild(doneBtn);

    body.append(albumList, filters);
    card.append(head, body, foot);
    host.appendChild(card);
  });
}

function openRenameDeviceModal(udid, currentName) {
  const wrap = document.createElement("div");
  wrap.className = "stack";
  const fg = document.createElement("div");
  fg.className = "field-group";
  const lbl = document.createElement("label");
  lbl.textContent = t("FieldDeviceName");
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

function openDeviceSessionsModal(dev) {
  const isTemp = String(dev.udid || "").toLowerCase().startsWith("temp:");
  const wrap = document.createElement("div");
  wrap.className = "stack";

  const topActions = document.createElement("div");
  topActions.className = "action-row";
  if (isTemp) {
    const badge = document.createElement("span");
    badge.className = "hero-status-pill warn";
    badge.textContent = t("DeviceIdentityTempBadge");
    topActions.appendChild(badge);
  }

  const renameBtn = document.createElement("button");
  renameBtn.type = "button";
  renameBtn.className = "tool-btn";
  renameBtn.textContent = t("BtnRenameDevice");
  renameBtn.addEventListener("click", () => openRenameDeviceModal(dev.udid, dev.name || dev.udid));

  const bindBtn = document.createElement("button");
  bindBtn.type = "button";
  bindBtn.className = isTemp ? "tool-btn primary" : "tool-btn";
  bindBtn.textContent = t("BtnBindDeviceIdentity");
  bindBtn.addEventListener("click", async () => {
    const res = await verifyOrBindDeviceIdentity({
      libraryId: store.primaryRootId,
      platform: (dev.deviceType || "android").toLowerCase().includes("iphone") ? "iphone" : "android",
      model: dev.model || dev.name || "UNKNOWN",
      forceBindModal: true,
      tempUdid: isTemp ? dev.udid : "",
      legacyUdid: isTemp ? "" : dev.udid,
      legacyPhCode: dev.hardwareSerial || ""
    });
    if (res?.ok) {
      modal.close();
      await loadStats();
    }
  });

  topActions.append(renameBtn, bindBtn);
  wrap.appendChild(topActions);

  const sessions = Array.isArray(dev.recentSessions) ? dev.recentSessions : [];
  if (sessions.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty-state";
    empty.textContent = "—";
    wrap.appendChild(empty);
  } else {
    const split = document.createElement("div");
    split.className = "grid-2";

    const leftPane = document.createElement("div");
    leftPane.className = "table-wrap";
    const table = document.createElement("table");
    table.className = "data-table";
    table.innerHTML = `
      <thead>
        <tr>
          <th>${escapeHtml(t("TaskColStarted"))}</th>
          <th class="num">${escapeHtml(t("StatTotalFiles"))}</th>
          <th class="num">${escapeHtml(t("PropSize"))}</th>
        </tr>
      </thead>
      <tbody></tbody>
    `;
    const tbody = table.querySelector("tbody");

    const rightPane = document.createElement("div");
    rightPane.className = "stack";
    const searchInput = document.createElement("input");
    searchInput.type = "search";
    searchInput.className = "field-input";
    searchInput.placeholder = t("SearchPlaceholder");
    const filesHost = document.createElement("div");
    filesHost.className = "table-wrap";
    filesHost.style.maxHeight = "300px";
    rightPane.append(searchInput, filesHost);

    let selectedSessionId = sessions[0]?.sessionId || sessions[0]?.id || "";

    async function loadSessionFiles() {
      if (!selectedSessionId) {
        filesHost.innerHTML = `<div class="muted">—</div>`;
        return;
      }
      filesHost.innerHTML = `<div class="muted">${escapeHtml(t("Loading"))}</div>`;
      try {
        const res = await deviceIdentityApi.sessionFiles(store.primaryRootId, dev.udid, selectedSessionId, searchInput.value.trim());
        const items = Array.isArray(res?.items) ? res.items : [];
        if (items.length === 0) {
          filesHost.innerHTML = `<div class="muted">—</div>`;
          return;
        }
        const ft = document.createElement("table");
        ft.className = "data-table";
        ft.innerHTML = `<thead><tr><th>${escapeHtml(t("PropFileName"))}</th><th class="num">${escapeHtml(t("PropSize"))}</th></tr></thead><tbody></tbody>`;
        const ftb = ft.querySelector("tbody");
        for (const it of items) {
          const r = document.createElement("tr");
          r.innerHTML = `<td class="mono" title="${escapeAttr(it.relativePath)}">${escapeHtml(it.fileName)}</td><td class="num mono">${escapeHtml(it.sizeText || "—")}</td>`;
          r.addEventListener("click", () => {
            navigator.clipboard?.writeText(it.relativePath).catch(() => {});
            showToast(t("CopiedToast"), "ok", 1800);
          });
          ftb.appendChild(r);
        }
        filesHost.innerHTML = "";
        filesHost.appendChild(ft);
      } catch (err) {
        filesHost.innerHTML = `<div class="inline-status err">${escapeHtml(err.message || tError(err.code))}</div>`;
      }
    }

    searchInput.addEventListener("input", () => loadSessionFiles());

    for (const s of sessions) {
      const sid = s.sessionId || s.id || "";
      const tr = document.createElement("tr");
      tr.style.cursor = "pointer";
      tr.innerHTML = `
        <td class="mono">${escapeHtml(formatDateTime(s.startedAt))}</td>
        <td class="num mono">${formatNumber(s.filesCount)}</td>
        <td class="num mono">${escapeHtml(s.totalSizeText || "0 B")}</td>
      `;
      tr.addEventListener("click", () => {
        selectedSessionId = sid;
        loadSessionFiles();
      });
      tbody.appendChild(tr);
    }
    leftPane.appendChild(table);
    split.append(leftPane, rightPane);
    wrap.appendChild(split);
    loadSessionFiles();
  }

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "tool-btn";
  closeBtn.textContent = t("CloseBtn");

  const modal = pushModal({
    id: "device-sessions",
    title: `${dev.name || dev.udid}`,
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
    renderHero();
    loadStats();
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
      loadStats();
    } else {
      statsData = null;
      renderHero();
      renderCanvas();
    }
  });

  taskRegistry.on("change", (evt) => {
    renderHero();
    const cards = evt?.detail?.cards || [];
    let shouldRefreshStats = false;
    for (const c of cards) {
      if (
        (c.kind === "IPhoneBackup" || c.kind === "AndroidBackup") &&
        c.state === "Completed" &&
        !lastCompletedBackupIds.has(c.taskId)
      ) {
        lastCompletedBackupIds.add(c.taskId);
        shouldRefreshStats = true;
      }
    }
    if (shouldRefreshStats) {
      loadStats();
    }
  });

  document.addEventListener("visibilitychange", updateIPhonePolling);

  syncAndroidDefaultsFromPrefs();
  renderHero();
  renderCanvas();
}
