import { authApi, runCommand, serverApi } from "../api.js";
import { t, tError } from "../i18n.js";
import { pushModal, showToast } from "./modal-stack.js";

function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return "0 B";
  const units = ["B", "KB", "MB", "GB"];
  let val = bytes;
  let i = 0;
  while (val >= 1024 && i < units.length - 1) {
    val /= 1024;
    i += 1;
  }
  return `${val.toFixed(val >= 100 ? 0 : 1)} ${units[i]}`;
}

export function applyUpdateNavBadge(show) {
  const active = Boolean(show);
  document.body.dataset.serverUpdateBadge = active ? "1" : "0";
  document.querySelectorAll('.nav-tab[data-tab="settings"], [data-settings-sub="more"]').forEach((el) => {
    el.classList.toggle("has-update-badge", active);
  });
}

export function createServerUpdateController(container) {
  let status = null;
  let pollTimer = null;
  let promptOpenedForVersion = null;

  function stopPolling() {
    if (pollTimer) {
      clearInterval(pollTimer);
      pollTimer = null;
    }
  }

  function startDownloadPolling() {
    if (pollTimer) return;
    pollTimer = setInterval(async () => {
      try {
        const next = await serverApi.getUpdateStatus();
        status = next;
        applyUpdateNavBadge(next?.showBadge);
        render();
        if (next.downloadState === "ready") {
          stopPolling();
          if (promptOpenedForVersion !== next.stagedVersion) {
            promptOpenedForVersion = next.stagedVersion;
            openRestartConfirmModal();
          }
        } else if (next.downloadState === "error" || next.downloadState === "idle") {
          stopPolling();
        }
      } catch (_) {
        stopPolling();
      }
    }, 400);
  }

  function openRestartConfirmModal() {
    if (!status || status.downloadState !== "ready") return;
    const body = document.createElement("div");
    body.className = "stack";
    const msg = document.createElement("div");
    msg.textContent = t("ServerUpdateConfirmBody", status.stagedVersion || status.latestVersion || "");
    body.appendChild(msg);

    const cancelBtn = document.createElement("button");
    cancelBtn.type = "button";
    cancelBtn.className = "tool-btn";
    cancelBtn.textContent = t("BtnCancel");

    const confirmBtn = document.createElement("button");
    confirmBtn.type = "button";
    confirmBtn.className = "tool-btn primary";
    confirmBtn.textContent = t("ServerUpdateConfirmAction");

    const modal = pushModal({
      id: "server-update-restart-confirm",
      title: t("ServerUpdateConfirmTitle"),
      body,
      footer: [cancelBtn, confirmBtn]
    });

    cancelBtn.addEventListener("click", () => modal.close());
    confirmBtn.addEventListener("click", () => {
      runCommand(confirmBtn, async () => {
        const res = await serverApi.installUpdate();
        status = res.status || { ...status, downloadState: "restarting" };
        applyUpdateNavBadge(false);
        modal.close();
        render();
        waitForServerReconnect();
      }, (err) => {
        showToast(err.message || tError(err.code), "err");
      });
    });
  }

  function waitForServerReconnect() {
    let attempts = 0;
    const reconnectTimer = setInterval(async () => {
      attempts += 1;
      if (attempts > 60) {
        clearInterval(reconnectTimer);
        return;
      }
      try {
        await authApi.status();
        clearInterval(reconnectTimer);
        location.reload();
      } catch (_) {
        // Still restarting
      }
    }, 1000);
  }

  function resolveStatusText(st) {
    if (!st) return t("ServerUpdateStatusUnchecked");
    if (st.downloadState === "downloading") {
      return t("ServerUpdateStatusDownloading", Math.round(st.downloadPercent || 0), formatBytes(st.downloadedBytes), formatBytes(st.totalBytes));
    }
    if (st.downloadState === "verifying") return t("ServerUpdateStatusVerifying");
    if (st.downloadState === "ready") return t("ServerUpdateStatusReady", st.stagedVersion || st.latestVersion || "");
    if (st.downloadState === "restarting") return t("ServerUpdateStatusRestarting");
    if (st.downloadState === "error") return st.error || tError("UNKNOWN");
    if (st.rateLimited && st.error) return t("ServerUpdateStatusRateLimited");
    if (st.status === "error" && st.error) return st.error;
    if (st.status === "update_available") return t("ServerUpdateStatusAvailable", st.latestVersion || "");
    if (st.status === "skipped") return t("ServerUpdateStatusSkipped", st.latestVersion || "");
    if (st.status === "up_to_date") {
      return st.serverPublished ? t("ServerUpdateStatusUpToDate") : t("ServerUpdateNotPublished");
    }
    return t("ServerUpdateStatusUnchecked");
  }

  function render() {
    if (!container) return;
    container.innerHTML = "";

    const card = document.createElement("div");
    card.className = "card";
    card.id = "serverUpdateCardInner";

    const head = document.createElement("div");
    head.className = "card-head card-head-row";
    const titleSpan = document.createElement("span");
    titleSpan.textContent = t("ServerUpdateCardTitle");
    const checkBtn = document.createElement("button");
    checkBtn.type = "button";
    checkBtn.className = "tool-btn";
    checkBtn.id = "serverUpdateCheckBtn";
    checkBtn.textContent = t("ServerUpdateBtnCheck");
    checkBtn.addEventListener("click", () => {
      runCommand(checkBtn, async () => {
        status = await serverApi.checkUpdate();
        applyUpdateNavBadge(status?.showBadge);
        render();
      }, (err) => {
        showToast(err.message || tError(err.code), "err");
      });
    });
    head.append(titleSpan, checkBtn);

    const body = document.createElement("div");
    body.className = "card-body stack";

    const st = status;
    const tbl = document.createElement("table");
    tbl.className = "kv-table";
    const curVerText = st ? `${st.currentVersion} (${st.currentRid})` : "—";
    const latestVerText = !st
      ? "—"
      : st.latestVersion
        ? `v${st.latestVersion}`
        : (st.status === "up_to_date" && !st.serverPublished ? t("ServerUpdateNotPublished") : "—");
    const rows = [
      [t("FieldVersion"), curVerText],
      [t("ServerUpdateFieldLatest"), latestVerText],
      [t("ServerUpdateFieldStatus"), resolveStatusText(st)]
    ];
    for (const [k, v] of rows) {
      const tr = document.createElement("tr");
      const th = document.createElement("th");
      th.textContent = k;
      const td = document.createElement("td");
      td.className = "mono";
      td.textContent = v;
      tr.append(th, td);
      tbl.appendChild(tr);
    }
    body.appendChild(tbl);

    if (st && (st.downloadState === "downloading" || st.downloadState === "verifying")) {
      const bar = document.createElement("div");
      bar.className = "progress-bar";
      const fill = document.createElement("div");
      fill.className = "progress-fill";
      fill.style.width = `${Math.max(2, Math.min(100, st.downloadPercent || 0))}%`;
      bar.appendChild(fill);
      body.appendChild(bar);
    }

    if (st && !st.isPackaged) {
      const devHint = document.createElement("div");
      devHint.className = "muted small";
      devHint.id = "serverUpdateDevHint";
      devHint.textContent = t("ServerUpdateDevBuildHint");
      body.appendChild(devHint);
    }

    const actions = document.createElement("div");
    actions.className = "action-row";

    if (st?.hasUpdate) {
      const updateBtn = document.createElement("button");
      updateBtn.type = "button";
      updateBtn.className = "tool-btn primary";
      updateBtn.id = "serverUpdateDownloadBtn";
      const isReady = st.downloadState === "ready";
      const isBusy = st.downloadState === "downloading" || st.downloadState === "verifying" || st.downloadState === "restarting";
      updateBtn.textContent = isReady ? t("ServerUpdateBtnRestartInstall") : t("ServerUpdateBtnDownload");
      updateBtn.disabled = !st.isPackaged || isBusy;
      updateBtn.addEventListener("click", () => {
        if (st.downloadState === "ready") {
          openRestartConfirmModal();
          return;
        }
        runCommand(updateBtn, async () => {
          promptOpenedForVersion = null;
          status = await serverApi.downloadUpdate();
          render();
          if (status.downloadState === "downloading" || status.downloadState === "verifying") {
            startDownloadPolling();
          } else if (status.downloadState === "ready") {
            openRestartConfirmModal();
          }
        }, (err) => {
          showToast(err.message || tError(err.code), "err");
        });
      });
      actions.appendChild(updateBtn);

      if (!st.isSkipped) {
        const skipBtn = document.createElement("button");
        skipBtn.type = "button";
        skipBtn.className = "tool-btn";
        skipBtn.id = "serverUpdateSkipBtn";
        skipBtn.textContent = t("ServerUpdateBtnSkip");
        skipBtn.addEventListener("click", () => {
          runCommand(skipBtn, async () => {
            status = await serverApi.skipUpdate(st.latestVersion);
            applyUpdateNavBadge(status?.showBadge);
            showToast(t("ServerUpdateSkippedToast", st.latestVersion || ""), "info");
            render();
          });
        });
        actions.appendChild(skipBtn);
      }
    }

    if (st?.assetDownloadUrl) {
      const copyBtn = document.createElement("button");
      copyBtn.type = "button";
      copyBtn.className = "tool-btn";
      copyBtn.id = "serverUpdateCopyUrlBtn";
      copyBtn.textContent = t("ServerUpdateBtnCopyUrl");
      copyBtn.addEventListener("click", async () => {
        try {
          await navigator.clipboard.writeText(st.assetDownloadUrl);
          showToast(t("ServerUpdateCopiedUrl"), "ok");
        } catch (_) {
          // Fallback copy for non-HTTPS local contexts
          const ta = document.createElement("textarea");
          ta.value = st.assetDownloadUrl;
          ta.style.position = "fixed";
          ta.style.opacity = "0";
          document.body.appendChild(ta);
          ta.select();
          document.execCommand("copy");
          ta.remove();
          showToast(t("ServerUpdateCopiedUrl"), "ok");
        }
      });
      actions.appendChild(copyBtn);
    }

    const releaseLink = document.createElement("a");
    releaseLink.className = "tool-btn";
    releaseLink.id = "serverUpdateReleaseLink";
    releaseLink.href = st?.releaseUrl || "https://github.com/Cc-Cece/PicHarbor/releases";
    releaseLink.target = "_blank";
    releaseLink.rel = "noopener noreferrer";
    releaseLink.textContent = t("ServerUpdateBtnOpenRelease");
    actions.appendChild(releaseLink);

    body.appendChild(actions);
    card.append(head, body);
    container.appendChild(card);
  }

  async function refreshStatus() {
    try {
      status = await serverApi.getUpdateStatus();
      applyUpdateNavBadge(status?.showBadge);
      render();
      if (status?.downloadState === "downloading" || status?.downloadState === "verifying") {
        startDownloadPolling();
      }
    } catch (_) {
      render();
    }
  }

  return {
    refreshStatus,
    render
  };
}
