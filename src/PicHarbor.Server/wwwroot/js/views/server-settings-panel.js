import { libraryApi, runCommand, serverApi } from "../api.js";
import { openFolderBrowserModal } from "../components/folder-browser-modal.js";
import { scheduleInlineLoading } from "../components/loading-indicator.js";
import { pushModal, showToast } from "../components/modal-stack.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";

function escapeHtml(s) {
  return String(s ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

export function initServerSettingsPanel() {
  const container = document.getElementById("settingsServerContainer");
  if (!container) return { reload: async () => {} };

  let current = null;
  let tokens = [];
  let knownDevices = [];

  async function reload() {
    const cancelLoad = scheduleInlineLoading(container, t("Loading"));
    try {
      const [sRes, tRes] = await Promise.all([
        serverApi.getSettings(),
        serverApi.listTokens()
      ]);
      cancelLoad();
      current = sRes;
      tokens = Array.isArray(tRes?.tokens) ? tRes.tokens : [];
      if (store.primaryRootId) {
        try {
          const stats = await libraryApi.stats(store.primaryRootId);
          knownDevices = Array.isArray(stats?.devices) ? stats.devices : [];
        } catch (_) {
          knownDevices = [];
        }
      }
      render();
    } catch (err) {
      cancelLoad();
      container.innerHTML = `<div class="inline-status err">${escapeHtml(err.message || tError(err.code))}</div>`;
    }
  }

  function resolveTargetUrl(port, bindMode) {
    const proto = window.location.protocol === "https:" ? "https:" : "http:";
    const host = window.location.hostname || "127.0.0.1";
    const isLocalHost = host === "127.0.0.1" || host === "localhost" || host === "::1";
    const targetHost = bindMode === "local" && !isLocalHost ? "127.0.0.1" : host;
    return `${proto}//${targetHost}:${port}/`;
  }

  function showRestartRedirectModal(newUrl) {
    const body = document.createElement("div");
    body.className = "stack";
    const msg = document.createElement("div");
    msg.textContent = t("ServerNetworkRestartingBody", newUrl);
    const urlLine = document.createElement("div");
    urlLine.className = "mono";
    urlLine.style.wordBreak = "break-all";
    urlLine.textContent = newUrl;
    body.append(msg, urlLine);

    const openLink = document.createElement("a");
    openLink.className = "tool-btn primary";
    openLink.id = "srvNetworkNewUrlLink";
    openLink.href = newUrl;
    openLink.textContent = t("ServerNetworkOpenNewUrl");

    pushModal({
      id: "server-network-restarting",
      title: t("ServerNetworkRestartingTitle"),
      body,
      footer: [openLink]
    });
  }

  function render() {
    if (!current) return;
    container.innerHTML = "";

    // 0. Network & Listening (Port & BindMode)
    const netCard = document.createElement("div");
    netCard.className = "card";
    netCard.id = "srvNetworkCard";
    const effectivePort = Number(current.savedPort ?? current.port ?? 5080);
    const effectiveBind = (current.savedBindMode || current.bindMode || "local") === "server" ? "server" : "local";
    const hasCliOverride = Boolean(current.cliPortOverride || current.cliBindOverride);
    netCard.innerHTML = `
      <div class="card-head card-head-row">
        <span style="display:inline-flex;align-items:center;gap:6px;">
          <svg class="pcl-icon sm" aria-hidden="true"><use href="/icons/pcl-icons.svg#pcl-globe"></use></svg>
          <span>${escapeHtml(t("ServerCardNetwork"))}</span>
        </span>
      </div>
      <div class="card-body stack">
        <div class="form-row">
          <label for="srvNetworkPort">${escapeHtml(t("ServerNetworkPortLabel"))}</label>
          <input id="srvNetworkPort" type="number" min="1" max="65535" class="field-input mono" style="width:120px" value="${effectivePort}" />
        </div>
        <div class="form-row">
          <label for="srvNetworkBindMode">${escapeHtml(t("ServerNetworkBindLabel"))}</label>
          <select id="srvNetworkBindMode" class="field-select">
            <option value="local" ${effectiveBind === "local" ? "selected" : ""}>${escapeHtml(t("ServerNetworkBindLocal"))}</option>
            <option value="server" ${effectiveBind === "server" ? "selected" : ""}>${escapeHtml(t("ServerNetworkBindLan"))}</option>
          </select>
        </div>
        <div class="muted small" id="srvNetworkLanHint">${escapeHtml(t("ServerNetworkLanHint"))}</div>
        ${hasCliOverride ? `<div class="inline-status info" id="srvNetworkCliHint">${escapeHtml(t("ServerNetworkCliOverrideHint", String(current.port ?? effectivePort)))}</div>` : ""}
        <div class="inline-status hidden" id="srvNetworkStatus"></div>
        <div class="action-row">
          <button type="button" class="tool-btn primary" id="srvNetworkSaveRestartBtn">${escapeHtml(t("ServerNetworkSaveRestartBtn"))}</button>
        </div>
      </div>
    `;
    const portInput = netCard.querySelector("#srvNetworkPort");
    const bindSelect = netCard.querySelector("#srvNetworkBindMode");
    const netStatus = netCard.querySelector("#srvNetworkStatus");
    netCard.querySelector("#srvNetworkSaveRestartBtn").addEventListener("click", (e) => {
      netStatus.className = "inline-status hidden";
      netStatus.textContent = "";
      const port = Number(portInput.value);
      const bindMode = bindSelect.value === "server" ? "server" : "local";
      if (!Number.isInteger(port) || port < 1 || port > 65535) {
        netStatus.className = "inline-status err";
        netStatus.textContent = t("ServerNetworkInvalidPort");
        return;
      }
      runCommand(
        e.currentTarget,
        async () => {
          const res = await serverApi.updateNetwork({ port, bindMode, restart: true });
          current.savedPort = res.port;
          current.savedBindMode = res.bindMode;
          const newUrl = resolveTargetUrl(res.port, res.bindMode);
          if (res.restarting) {
            showRestartRedirectModal(newUrl);
          } else {
            netStatus.className = "inline-status ok";
            netStatus.textContent = t("ServerNetworkSavedNoRestart", newUrl);
            showToast(t("ToastSaved"), "ok");
          }
        },
        (err) => {
          const text = err.code && err.code !== "UNKNOWN" ? tError(err.code) : (err.message || tError("UNKNOWN"));
          netStatus.className = "inline-status err";
          netStatus.textContent = text;
          showToast(text, "err");
        }
      );
    });
    container.appendChild(netCard);

    // 0b. Launch Mode (应用窗口 / 系统浏览器 / 不打开)
    const launchCard = document.createElement("div");
    launchCard.className = "card";
    launchCard.id = "srvLaunchModeCard";
    const savedLaunchMode = ["app", "browser", "none"].includes(current.launchMode) ? current.launchMode : "app";
    const cliLaunchOverride = current.cliLaunchModeOverride || "";
    launchCard.innerHTML = `
      <div class="card-head">${escapeHtml(t("ServerCardLaunchMode"))}</div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ServerLaunchModeHint"))}</div>
        <div class="inline-form">
          <label for="srvLaunchModeSelect">${escapeHtml(t("ServerLaunchModeLabel"))}</label>
          <select id="srvLaunchModeSelect" class="field-select">
            <option value="app" ${savedLaunchMode === "app" ? "selected" : ""}>${escapeHtml(t("ServerLaunchModeApp"))}</option>
            <option value="browser" ${savedLaunchMode === "browser" ? "selected" : ""}>${escapeHtml(t("ServerLaunchModeBrowser"))}</option>
            <option value="none" ${savedLaunchMode === "none" ? "selected" : ""}>${escapeHtml(t("ServerLaunchModeNone"))}</option>
          </select>
          <button type="button" class="tool-btn primary" id="srvLaunchModeSaveBtn">${escapeHtml(t("BtnSave"))}</button>
        </div>
        ${cliLaunchOverride ? `<div class="inline-status info" id="srvLaunchModeCliHint">${escapeHtml(t("ServerLaunchModeCliOverrideHint", cliLaunchOverride))}</div>` : ""}
      </div>
    `;
    const launchSel = launchCard.querySelector("#srvLaunchModeSelect");
    launchCard.querySelector("#srvLaunchModeSaveBtn").addEventListener("click", (e) => {
      runCommand(e.currentTarget, async () => {
        const launchMode = launchSel.value;
        const updated = await serverApi.updateSettings({ launchMode });
        current.launchMode = updated.launchMode || launchMode;
        showToast(t("ToastSaved"), "ok");
      });
    });
    container.appendChild(launchCard);

    // 1. Single Unlock Duration
    const unlockCard = document.createElement("div");
    unlockCard.className = "card";
    unlockCard.innerHTML = `
      <div class="card-head">${escapeHtml(t("ServerCardUnlockDuration"))}</div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ServerUnlockDurationHint"))}</div>
        <div class="inline-form">
          <label for="srvUnlockDurSelect">${escapeHtml(t("UnlockDurationLabel"))}</label>
          <select id="srvUnlockDurSelect" class="field-select">
            <option value="5">${escapeHtml(t("UnlockDuration5m"))}</option>
            <option value="10">${escapeHtml(t("UnlockDuration10m"))}</option>
            <option value="30">${escapeHtml(t("UnlockDuration30m"))}</option>
            <option value="60">${escapeHtml(t("UnlockDuration1h"))}</option>
            <option value="120">${escapeHtml(t("UnlockDuration2h"))}</option>
            <option value="360">${escapeHtml(t("UnlockDuration6h"))}</option>
            <option value="custom">${escapeHtml(t("UnlockDurationCustom"))}</option>
            <option value="0">${escapeHtml(t("UnlockDurationUnlimited"))}</option>
          </select>
          <input id="srvUnlockDurCustom" type="number" min="1" max="525600" class="field-input mono hidden" style="width:96px" />
          <button type="button" class="tool-btn primary" id="srvUnlockDurSave">${escapeHtml(t("BtnSave"))}</button>
        </div>
      </div>
    `;
    const durSel = unlockCard.querySelector("#srvUnlockDurSelect");
    const durCustom = unlockCard.querySelector("#srvUnlockDurCustom");
    const defMin = Number(current.defaultUnlockDurationMinutes ?? 30);
    if (["5", "10", "30", "60", "120", "360", "0"].includes(String(defMin))) {
      durSel.value = String(defMin);
    } else {
      durSel.value = "custom";
      durCustom.value = String(defMin > 0 ? defMin : 45);
      durCustom.classList.remove("hidden");
    }
    durSel.addEventListener("change", () => {
      durCustom.classList.toggle("hidden", durSel.value !== "custom");
      if (durSel.value === "custom" && !durCustom.value) durCustom.value = "45";
    });
    unlockCard.querySelector("#srvUnlockDurSave").addEventListener("click", (e) => {
      runCommand(e.currentTarget, async () => {
        const mins = durSel.value === "custom" ? Math.max(1, Number(durCustom.value) || 30) : Number(durSel.value);
        await serverApi.updateSettings({ defaultUnlockDurationMinutes: mins });
        current.defaultUnlockDurationMinutes = mins;
        showToast(t("ToastSaved"), "ok");
      });
    });
    container.appendChild(unlockCard);

    // 2. Watch Folder (检查目录)
    const wfCard = document.createElement("div");
    wfCard.className = "card";
    wfCard.innerHTML = `
      <div class="card-head card-head-row">
        <span>${escapeHtml(t("ServerCardWatchFolder"))}</span>
        <button type="button" class="tool-btn" id="srvWfTriggerBtn">${escapeHtml(t("ServerBtnScanWatchFolder"))}</button>
      </div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ServerWatchFolderHint"))}</div>
        <label class="check-row">
          <input type="checkbox" id="srvWfEnabled" ${current.watchFolderEnabled ? "checked" : ""} />
          <span>${escapeHtml(t("ServerWatchFolderEnableLabel"))}</span>
        </label>
        <div class="inline-form">
          <input type="text" id="srvWfPath" class="field-input mono grow" value="${escapeHtml(current.watchFolderPath || "")}" placeholder="${escapeHtml(t("ServerWatchFolderPathPlaceholder"))}" />
          <button type="button" class="tool-btn" id="srvWfBrowseBtn">${escapeHtml(t("BtnBrowseDir"))}</button>
        </div>
        <div class="form-row">
          <label for="srvWfSubdirMode">${escapeHtml(t("ServerWatchFolderSubdirLabel"))}</label>
          <select id="srvWfSubdirMode" class="field-select">
            <option value="flatten">${escapeHtml(t("ServerWatchFolderSubdirFlatten"))}</option>
            <option value="mirror">${escapeHtml(t("ServerWatchFolderSubdirMirror"))}</option>
          </select>
        </div>
        <div class="form-row">
          <label for="srvWfPolicy">${escapeHtml(t("ServerWatchFolderPolicyLabel"))}</label>
          <select id="srvWfPolicy" class="field-select">
            <option value="delete">${escapeHtml(t("ServerWatchFolderPolicyDelete"))}</option>
            <option value="keep">${escapeHtml(t("ServerWatchFolderPolicyKeep"))}</option>
            <option value="move">${escapeHtml(t("ServerWatchFolderPolicyMove"))}</option>
          </select>
        </div>
        <div class="action-row">
          <button type="button" class="tool-btn primary" id="srvWfSaveBtn">${escapeHtml(t("BtnSave"))}</button>
        </div>
      </div>
    `;
    wfCard.querySelector("#srvWfSubdirMode").value = current.watchFolderSubdirMode || "flatten";
    wfCard.querySelector("#srvWfPolicy").value = current.watchFolderSourcePolicy || "delete";
    wfCard.querySelector("#srvWfBrowseBtn").addEventListener("click", () => {
      openFolderBrowserModal({
        initialPath: wfCard.querySelector("#srvWfPath").value.trim(),
        onSelect: (chosen) => { wfCard.querySelector("#srvWfPath").value = chosen; }
      });
    });
    wfCard.querySelector("#srvWfSaveBtn").addEventListener("click", (e) => {
      runCommand(e.currentTarget, async () => {
        const updated = await serverApi.updateSettings({
          watchFolderEnabled: wfCard.querySelector("#srvWfEnabled").checked,
          watchFolderPath: wfCard.querySelector("#srvWfPath").value.trim(),
          watchFolderSubdirMode: wfCard.querySelector("#srvWfSubdirMode").value,
          watchFolderSourcePolicy: wfCard.querySelector("#srvWfPolicy").value
        });
        Object.assign(current, updated);
        showToast(t("ToastSaved"), "ok");
      });
    });
    wfCard.querySelector("#srvWfTriggerBtn").addEventListener("click", (e) => {
      runCommand(e.currentTarget, async () => {
        const res = await serverApi.triggerBackup("inbox", store.primaryRootId);
        const added = res?.inbox?.added?.length ?? 0;
        showToast(t("ServerWatchFolderScanDone", added), "ok");
      });
    });
    container.appendChild(wfCard);

    // 3. Auto-Backup per device (including Watch Folder as a device)
    const abCard = document.createElement("div");
    abCard.className = "card";
    const abMap = { ...(current.autoBackupEnabledByDevice || {}) };
    const abRows = [
      { key: "inbox", label: t("CatWatchFolder") },
      ...knownDevices
        .filter((d) => d.udid !== "inbox:watch-folder")
        .map((d) => ({ key: d.deviceCode || d.udid, label: `${d.name || d.model || d.udid}${d.deviceCode ? ` (${d.deviceCode})` : ""}` }))
    ];
    abCard.innerHTML = `
      <div class="card-head">${escapeHtml(t("ServerCardAutoBackup"))}</div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ServerAutoBackupHint"))}</div>
        <div id="srvAbList" class="stack"></div>
      </div>
    `;
    const abList = abCard.querySelector("#srvAbList");
    for (const row of abRows) {
      const lbl = document.createElement("label");
      lbl.className = "check-row";
      const cb = document.createElement("input");
      cb.type = "checkbox";
      cb.checked = Boolean(abMap[row.key]);
      cb.addEventListener("change", async () => {
        abMap[row.key] = cb.checked;
        await serverApi.updateSettings({ autoBackupEnabledByDevice: abMap });
        current.autoBackupEnabledByDevice = { ...abMap };
        showToast(t("ToastSaved"), "ok");
      });
      const sp = document.createElement("span");
      sp.textContent = row.label;
      lbl.append(cb, sp);
      abList.appendChild(lbl);
    }
    container.appendChild(abCard);

    // 4. Scheduled Google Photos Sync
    const gpCard = document.createElement("div");
    gpCard.className = "card";
    gpCard.innerHTML = `
      <div class="card-head card-head-row">
        <span>${escapeHtml(t("ServerCardScheduledGoogleSync"))}</span>
        <button type="button" class="tool-btn" id="srvGpTriggerBtn">${escapeHtml(t("ServerBtnTriggerGoogleSync"))}</button>
      </div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ServerScheduledGoogleSyncHint"))}</div>
        <label class="check-row">
          <input type="checkbox" id="srvGpEnabled" ${current.scheduledGoogleSyncEnabled ? "checked" : ""} />
          <span>${escapeHtml(t("ServerScheduledGoogleSyncEnable"))}</span>
        </label>
        <div class="inline-form">
          <select id="srvGpMode" class="field-select">
            <option value="daily">${escapeHtml(t("ServerScheduleModeDaily"))}</option>
            <option value="interval">${escapeHtml(t("ServerScheduleModeInterval"))}</option>
          </select>
          <input id="srvGpDailyTime" type="time" class="field-input mono" value="${escapeHtml(current.scheduledGoogleSyncDailyTime || "02:00")}" />
          <input id="srvGpIntervalHours" type="number" min="1" max="720" class="field-input mono hidden" style="width:90px" value="${escapeHtml(current.scheduledGoogleSyncIntervalHours ?? 24)}" />
          <button type="button" class="tool-btn primary" id="srvGpSaveBtn">${escapeHtml(t("BtnSave"))}</button>
        </div>
      </div>
    `;
    const gpMode = gpCard.querySelector("#srvGpMode");
    const gpTime = gpCard.querySelector("#srvGpDailyTime");
    const gpHours = gpCard.querySelector("#srvGpIntervalHours");
    gpMode.value = current.scheduledGoogleSyncMode || "daily";
    const syncGpModeUi = () => {
      const isInterval = gpMode.value === "interval";
      gpTime.classList.toggle("hidden", isInterval);
      gpHours.classList.toggle("hidden", !isInterval);
    };
    syncGpModeUi();
    gpMode.addEventListener("change", syncGpModeUi);
    gpCard.querySelector("#srvGpSaveBtn").addEventListener("click", (e) => {
      runCommand(e.currentTarget, async () => {
        const updated = await serverApi.updateSettings({
          scheduledGoogleSyncEnabled: gpCard.querySelector("#srvGpEnabled").checked,
          scheduledGoogleSyncMode: gpMode.value,
          scheduledGoogleSyncDailyTime: gpTime.value || "02:00",
          scheduledGoogleSyncIntervalHours: Math.max(1, Number(gpHours.value) || 24)
        });
        Object.assign(current, updated);
        showToast(t("ToastSaved"), "ok");
      });
    });
    gpCard.querySelector("#srvGpTriggerBtn").addEventListener("click", (e) => {
      runCommand(e.currentTarget, async () => {
        await serverApi.triggerBackup("google_sync", store.primaryRootId);
        showToast(t("TaskStartedToast"), "ok");
      });
    });
    container.appendChild(gpCard);

    // 5. API Tokens
    const tokCard = document.createElement("div");
    tokCard.className = "card";
    tokCard.innerHTML = `
      <div class="card-head">${escapeHtml(t("ServerCardApiTokens"))}</div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ServerApiTokensHint"))}</div>
        <div class="inline-form">
          <input id="srvNewTokenName" type="text" class="field-input grow" placeholder="${escapeHtml(t("ServerApiTokenNamePlaceholder"))}" />
          <button type="button" class="tool-btn primary" id="srvCreateTokenBtn">${escapeHtml(t("ServerBtnCreateToken"))}</button>
        </div>
        <div id="srvNewTokenReveal" class="inline-status ok hidden"></div>
        <div class="table-wrap" id="srvTokensTableWrap"></div>
      </div>
    `;
    const revealBox = tokCard.querySelector("#srvNewTokenReveal");
    tokCard.querySelector("#srvCreateTokenBtn").addEventListener("click", (e) => {
      runCommand(e.currentTarget, async () => {
        const name = tokCard.querySelector("#srvNewTokenName").value.trim() || "API Token";
        const created = await serverApi.createToken(name);
        tokCard.querySelector("#srvNewTokenName").value = "";
        revealBox.classList.remove("hidden");
        revealBox.innerHTML = `${escapeHtml(t("ServerApiTokenOnceHint"))} <code class="mono">${escapeHtml(created.token)}</code>`;
        const listRes = await serverApi.listTokens();
        tokens = listRes.tokens || [];
        renderTokensTable(tokCard.querySelector("#srvTokensTableWrap"));
      });
    });
    renderTokensTable(tokCard.querySelector("#srvTokensTableWrap"));
    container.appendChild(tokCard);

    // 6. Autostart & Rollback
    const auto = current.autostart || {};
    const autoCard = document.createElement("div");
    autoCard.className = "card";
    autoCard.innerHTML = `
      <div class="card-head">${escapeHtml(t("ServerCardAutostart"))}</div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ServerAutostartHint"))}</div>
        <label class="check-row">
          <input type="checkbox" id="srvAutostartCheck" ${auto.enabled ? "checked" : ""} ${auto.supported ? "" : "disabled"} />
          <span>${escapeHtml(t("ServerAutostartEnableLabel"))}</span>
        </label>
        <div class="muted small mono">${escapeHtml(auto.installedCopyPath || "")}</div>
        <div class="action-row">
          ${auto.hasRollbackBackup ? `<button type="button" class="tool-btn" id="srvRollbackBtn">${escapeHtml(t("ServerBtnRollbackVersion"))}</button>` : ""}
        </div>
        ${auto.systemdUnitText ? `<div class="field-group"><label>${escapeHtml(t("ServerSystemdUnitLabel"))}</label><textarea class="field-input mono" rows="8" readonly>${escapeHtml(auto.systemdUnitText)}</textarea></div>` : ""}
      </div>
    `;
    const autoCb = autoCard.querySelector("#srvAutostartCheck");
    autoCb.addEventListener("change", async () => {
      try {
        const res = await serverApi.setAutostart(autoCb.checked);
        current.autostart = res.autostart;
        showToast(t("ToastSaved"), "ok");
        render();
      } catch (err) {
        autoCb.checked = !autoCb.checked;
        showToast(err.message || tError(err.code), "err");
      }
    });
    const rollbackBtn = autoCard.querySelector("#srvRollbackBtn");
    if (rollbackBtn) {
      rollbackBtn.addEventListener("click", (e) => {
        runCommand(e.currentTarget, async () => {
          await serverApi.rollbackAutostart();
          showToast(t("ToastSaved"), "ok");
          await reload();
        });
      });
    }
    container.appendChild(autoCard);
  }

  function renderTokensTable(wrap) {
    if (!tokens.length) {
      wrap.innerHTML = `<div class="muted small">${escapeHtml(t("ServerApiTokensEmpty"))}</div>`;
      return;
    }
    const table = document.createElement("table");
    table.className = "data-table";
    table.innerHTML = `
      <thead>
        <tr>
          <th>${escapeHtml(t("ColDeviceName"))}</th>
          <th>${escapeHtml(t("ServerColTokenPrefix"))}</th>
          <th></th>
        </tr>
      </thead>
      <tbody></tbody>
    `;
    const tbody = table.querySelector("tbody");
    for (const tok of tokens) {
      const tr = document.createElement("tr");
      tr.innerHTML = `
        <td>${escapeHtml(tok.name)}</td>
        <td class="mono">${escapeHtml(tok.prefix)}…</td>
        <td><button type="button" class="tool-btn danger" data-revoke="${escapeHtml(tok.id)}">${escapeHtml(t("ServerBtnRevokeToken"))}</button></td>
      `;
      tr.querySelector("[data-revoke]").addEventListener("click", (e) => {
        runCommand(e.currentTarget, async () => {
          await serverApi.revokeToken(tok.id);
          tokens = tokens.filter((x) => x.id !== tok.id);
          renderTokensTable(wrap);
          showToast(t("ToastSaved"), "ok");
        });
      });
      tbody.appendChild(tr);
    }
    wrap.innerHTML = "";
    wrap.appendChild(table);
  }

  return { reload };
}
