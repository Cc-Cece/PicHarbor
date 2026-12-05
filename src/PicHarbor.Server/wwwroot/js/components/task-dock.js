import { runCommand, taskApi } from "../api.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { icon } from "./icons.js";
import { formatSpeed, isActiveState, taskRegistry } from "../task-registry.js";

let isDrawerOpen = false;
let detailModalState = null;

function taskKindTitle(kind) {
  switch (kind) {
    case "IPhoneBackup":
      return t("TaskKindIPhoneBackup");
    case "AndroidBackup":
      return t("TaskKindAndroidBackup");
    case "GooglePhotosSync":
      return t("TaskKindGooglePhotosSync");
    case "IPhoneSync":
      return t("TaskKindIPhoneSync");
    case "AndroidSync":
      return t("TaskKindAndroidSync");
    case "LibraryCheck":
      return t("TaskKindLibraryCheck");
    case "ExifSync":
      return t("TaskKindExifSync");
    case "DbRepair":
      return t("TaskKindDbRepair");
    case "WirelessTransfer":
      return t("TaskWirelessTransfer");
    default:
      return kind || t("TaskGenericRunning");
  }
}

function taskStateLabel(task) {
  switch (task.state) {
    case "Queued":
      return t("TaskStateQueued");
    case "Running":
      if (task.kind === "WirelessTransfer" && task.phase === "resuming") {
        return t("WirelessTaskResuming");
      }
      if (task.kind === "LibraryCheck" && task.phase) {
        if (task.phase === "recycling") return t("LibraryCheckPhaseRecycling");
        if (task.phase === "purging") return t("LibraryCheckPhasePurging");
        return t("LibraryCheckPhaseVerifying");
      }
      return t("TaskStateRunning");
    case "Paused":
      return t("TaskPaused");
    case "Interrupted":
      return t("WirelessTaskInterrupted");
    case "Cancelled":
      return task.kind === "WirelessTransfer" ? t("WirelessTaskStopped") : t("StatusCancelledShort");
    case "Failed":
      return task.kind === "WirelessTransfer" ? t("WirelessTaskFailed") : t("StatusFailed");
    case "Completed":
      if (task.kind === "WirelessTransfer") {
        return t("WirelessTaskCompleted");
      }
      return task.failedCount > 0 ? t("TaskStateEndedFailed") : t("TaskStateEnded");
    default:
      return task.state || "";
  }
}

function computeProgress(task) {
  if (task.kind === "WirelessTransfer" && task.plannedCount > 0) {
    return {
      indeterminate: false,
      percent: Math.min(100, Math.max(0, Math.round((task.completedCount / task.plannedCount) * 100)))
    };
  }
  if (task.totalBytes > 0) {
    return {
      indeterminate: false,
      percent: Math.min(100, Math.max(0, Math.round((task.bytesTransferred / task.totalBytes) * 100)))
    };
  }
  if (task.plannedCount > 0) {
    return {
      indeterminate: false,
      percent: Math.min(100, Math.max(0, Math.round((task.completedCount / task.plannedCount) * 100)))
    };
  }
  return {
    indeterminate: isActiveState(task.state) && task.state !== "Paused",
    percent: task.state === "Completed" ? 100 : 0
  };
}

function renderCard(task) {
  const card = document.createElement("div");
  card.className = "task-card";
  card.dataset.taskId = task.taskId;

  const active = isActiveState(task.state);
  const canPause = task.state === "Running" && task.supportsPause;
  const canResume = task.state === "Paused" && task.supportsPause;

  const head = document.createElement("div");
  head.className = "task-card-head";

  const titleWrap = document.createElement("div");
  titleWrap.className = "task-card-title-wrap";
  const titleEl = document.createElement("span");
  titleEl.className = "task-card-title";
  titleEl.textContent = taskKindTitle(task.kind);
  const stateEl = document.createElement("span");
  stateEl.className = `task-card-state state-${String(task.state || "").toLowerCase()}`;
  stateEl.textContent = taskStateLabel(task);
  titleWrap.append(titleEl, stateEl);

  const actions = document.createElement("div");
  actions.className = "task-card-actions";

  if (canPause) {
    const pauseBtn = document.createElement("button");
    pauseBtn.type = "button";
    pauseBtn.className = "task-link-btn";
    pauseBtn.textContent = t("TaskPause");
    pauseBtn.title = t("TaskPauseHint");
    pauseBtn.addEventListener("click", () => {
      runCommand(pauseBtn, async () => {
        const updated = await taskApi.pause(task.taskId);
        taskRegistry.upsertTask(updated, false);
      });
    });
    actions.appendChild(pauseBtn);
  }

  if (canResume) {
    const resumeBtn = document.createElement("button");
    resumeBtn.type = "button";
    resumeBtn.className = "task-link-btn";
    resumeBtn.textContent = t("TaskResume");
    resumeBtn.addEventListener("click", () => {
      runCommand(resumeBtn, async () => {
        const updated = await taskApi.resume(task.taskId);
        taskRegistry.upsertTask(updated, false);
      });
    });
    actions.appendChild(resumeBtn);
  }

  if (active) {
    const stopBtn = document.createElement("button");
    stopBtn.type = "button";
    stopBtn.className = "task-link-btn danger";
    stopBtn.textContent = t("BtnStop");
    stopBtn.addEventListener("click", () => {
      runCommand(stopBtn, async () => {
        const updated = await taskApi.cancel(task.taskId);
        taskRegistry.upsertTask(updated, false);
      });
    });
    actions.appendChild(stopBtn);
  } else {
    const dismissBtn = document.createElement("button");
    dismissBtn.type = "button";
    dismissBtn.className = "task-link-btn muted";
    dismissBtn.textContent = t("CloseBtn");
    dismissBtn.addEventListener("click", () => {
      taskRegistry.dismiss(task.taskId);
    });
    actions.appendChild(dismissBtn);
  }

  head.append(titleWrap, actions);

  const prog = computeProgress(task);
  const track = document.createElement("div");
  track.className = `task-progress-track${prog.indeterminate ? " indeterminate" : ""}`;
  const fill = document.createElement("div");
  fill.className = "task-progress-fill";
  fill.style.width = `${prog.percent}%`;
  track.appendChild(fill);

  const meta = document.createElement("div");
  meta.className = "task-card-meta";
  const currentText = task.currentItem
    ? `${task.completedCount}/${task.plannedCount || "?"} · ${task.currentItem}`
    : task.plannedCount > 0
      ? `${task.completedCount}/${task.plannedCount} (${prog.percent}%)`
      : task.errorMessage || "";
  if (currentText) {
    const itemLine = document.createElement("div");
    itemLine.className = "task-meta-line mono";
    itemLine.textContent = currentText;
    meta.appendChild(itemLine);
  }

  if (active) {
    const speedLine = document.createElement("div");
    speedLine.className = "task-speed-line mono";
    speedLine.textContent = task.state === "Paused" ? "--" : formatSpeed(task.speedBytesPerSecond);
    meta.appendChild(speedLine);
  } else if (task.errorCode) {
    const errLine = document.createElement("div");
    errLine.className = "task-error-line";
    errLine.textContent = task.errorMessage || tError(task.errorCode);
    meta.appendChild(errLine);
  }

  const copiedLabel = task.kind === "GooglePhotosSync" ? t("TaskUploaded") : t("TaskCopied");
  const skippedLabel = task.kind === "WirelessTransfer" ? t("TaskAlreadyOnComputer") : t("TaskSkipped");
  const resultLine = document.createElement("div");
  resultLine.className = "task-result-line";
  resultLine.textContent = `${copiedLabel} ${task.copiedCount} · ${skippedLabel} ${task.skippedCount} · ${t("TaskFailed")} ${task.failedCount}`;

  card.append(head, track, meta, resultLine);

  const hasDetails = (task.copiedCount + task.skippedCount + task.failedCount) > 0;
  if (hasDetails) {
    const detailRow = document.createElement("div");
    detailRow.className = "task-detail-btns";

    const copiedBtn = document.createElement("button");
    copiedBtn.type = "button";
    copiedBtn.className = "task-pill-btn ok";
    copiedBtn.textContent = `${t("BtnCopiedDetails")} (${task.copiedCount})`;
    copiedBtn.addEventListener("click", () => openTaskDetailModal(task.taskId, "copied"));

    const skippedBtn = document.createElement("button");
    skippedBtn.type = "button";
    skippedBtn.className = "task-pill-btn";
    skippedBtn.textContent = `${t("BtnSkippedDetails")} (${task.skippedCount})`;
    skippedBtn.addEventListener("click", () => openTaskDetailModal(task.taskId, "skipped"));

    const failedBtn = document.createElement("button");
    failedBtn.type = "button";
    failedBtn.className = "task-pill-btn err";
    failedBtn.textContent = `${t("BtnFailedDetails")} (${task.failedCount})`;
    failedBtn.addEventListener("click", () => openTaskDetailModal(task.taskId, "failed"));

    detailRow.append(copiedBtn, skippedBtn, failedBtn);
    card.appendChild(detailRow);
  }

  return card;
}

function renderDock() {
  const dock = document.getElementById("taskDock");
  if (!dock) return;

  const { showTaskBall } = store.navState();
  const isMobile = Boolean(window.matchMedia?.("(max-width: 768px)").matches);
  if (!store.authenticated || (!showTaskBall && !(isMobile && isDrawerOpen))) {
    isDrawerOpen = false;
    dock.classList.add("hidden");
    return;
  }

  dock.classList.remove("hidden");
  const summary = taskRegistry.getSummary();
  const activeCount = summary.cards.filter((c) => isActiveState(c.state)).length;

  dock.innerHTML = "";

  if (isDrawerOpen) {
    const backdrop = document.createElement("div");
    backdrop.className = "task-drawer-backdrop";
    backdrop.addEventListener("click", () => setDrawerOpen(false));
    dock.appendChild(backdrop);

    const drawer = document.createElement("div");
    drawer.className = "task-drawer";

    const head = document.createElement("div");
    head.className = "task-drawer-head";
    const title = document.createElement("span");
    title.className = "task-drawer-title";
    title.textContent = t("TaskManagerTitle");
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "task-drawer-close";
    closeBtn.title = t("TaskManagerCloseTooltip");
    closeBtn.innerHTML = icon("close", "sm");
    closeBtn.addEventListener("click", () => setDrawerOpen(false));
    head.append(title, closeBtn);

    const body = document.createElement("div");
    body.className = "task-drawer-body";

    const aside = document.createElement("div");
    aside.className = "task-drawer-summary";
    aside.innerHTML = `
      <div class="task-stat">
        <div class="task-stat-label">${t("TaskManagerSpeed")}</div>
        <div class="task-stat-val mono">${summary.totalSpeedText}</div>
      </div>
      <div class="task-stat">
        <div class="task-stat-label">${t("TaskManagerRemaining")}</div>
        <div class="task-stat-val mono">${summary.totalRemainingFilesText}</div>
      </div>
    `;

    const list = document.createElement("div");
    list.className = "task-drawer-list";

    if (summary.cards.length === 0) {
      const empty = document.createElement("div");
      empty.className = "task-drawer-empty";
      empty.textContent = t("TaskManagerEmpty");
      list.appendChild(empty);
    } else {
      for (const task of summary.cards) {
        list.appendChild(renderCard(task));
      }
    }

    body.append(aside, list);
    drawer.append(head, body);
    dock.appendChild(drawer);
  }

  const ball = document.createElement("button");
  ball.type = "button";
  ball.className = `task-ball${summary.isAnyRunning ? " running" : ""}${isDrawerOpen ? " open" : ""}`;
  ball.title = t("TaskManagerTitle");
  ball.setAttribute("aria-label", t("TaskManagerTitle"));
  ball.innerHTML = icon("list", "lg");
  if (activeCount > 0) {
    const badge = document.createElement("span");
    badge.className = "task-ball-badge";
    badge.textContent = String(activeCount);
    ball.appendChild(badge);
  }
  ball.addEventListener("click", () => setDrawerOpen(!isDrawerOpen));
  dock.appendChild(ball);
}

export function isTaskDrawerOpen() {
  return isDrawerOpen;
}

export function setDrawerOpen(open) {
  isDrawerOpen = Boolean(open);
  const dock = document.getElementById("taskDock");
  if (dock) {
    if (isDrawerOpen) {
      dock.classList.remove("hidden");
    } else if (!store.navState().showTaskBall) {
      dock.classList.add("hidden");
    }
  }
  renderDock();
}

function closeDetailModal() {
  const host = document.getElementById("modalHost");
  if (!host || !detailModalState) return;
  detailModalState = null;
  host.classList.add("hidden");
  host.innerHTML = "";
  host.removeEventListener("click", onDetailBackdropClick);
  window.removeEventListener("keydown", onDetailKeyDown);
  store.closeModal("task-detail");
}

function onDetailBackdropClick(e) {
  const host = document.getElementById("modalHost");
  if (e.target === host) closeDetailModal();
}

function onDetailKeyDown(e) {
  if (e.key === "Escape" && detailModalState) {
    e.preventDefault();
    closeDetailModal();
  }
}

async function loadAndRenderDetailModal() {
  const host = document.getElementById("modalHost");
  if (!host || !detailModalState) return;

  const { taskId, filter } = detailModalState;
  let data = null;
  let errorText = "";
  try {
    data = await taskApi.items(taskId, filter);
  } catch (err) {
    errorText = err.message || tError(err.code);
  }

  if (!detailModalState || detailModalState.taskId !== taskId) return;

  host.innerHTML = "";
  const card = document.createElement("div");
  card.className = "modal-card modal-wide";

  const head = document.createElement("div");
  head.className = "modal-head";
  const title = document.createElement("span");
  title.className = "modal-title";
  title.textContent = data ? `${taskKindTitle(data.kind)} · ${t("DetailModalTitleFallback")}` : t("DetailModalTitleFallback");
  const headActions = document.createElement("div");
  headActions.className = "action-row";

  if (data && data.kind === "GooglePhotosSync" && (data.counts?.failed || 0) > 0) {
    const retryBtn = document.createElement("button");
    retryBtn.type = "button";
    retryBtn.className = "tool-btn primary";
    retryBtn.textContent = `${t("BtnRetryFailed")} (${data.counts.failed})`;
    retryBtn.addEventListener("click", () => {
      runCommand(retryBtn, async () => {
        const failedData = await taskApi.items(taskId, "failed");
        const paths = (failedData?.items || [])
          .map((it) => it.targetPath || it.sourcePath)
          .filter(Boolean);
        if (paths.length === 0) return;
        const p = store.preferences || {};
        const newTask = await taskApi.startGooglePhotosSync({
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
        taskRegistry.upsertTask(newTask, true);
        closeDetailModal();
      });
    });
    headActions.appendChild(retryBtn);
  }

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "tool-btn";
  closeBtn.textContent = t("CloseBtn");
  closeBtn.addEventListener("click", closeDetailModal);
  headActions.appendChild(closeBtn);
  head.append(title, headActions);

  const tabs = document.createElement("div");
  tabs.className = "modal-tabs";
  const counts = data?.counts || { copied: 0, skipped: 0, failed: 0 };
  const tabDefs = [
    { key: "all", label: `${t("FilterAllTypes")} (${counts.copied + counts.skipped + counts.failed})` },
    { key: "copied", label: `${t("TaskCopied")} (${counts.copied})` },
    { key: "skipped", label: `${t("TaskSkipped")} (${counts.skipped})` },
    { key: "failed", label: `${t("TaskFailed")} (${counts.failed})` }
  ];
  for (const def of tabDefs) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = `seg-btn${filter === def.key ? " active" : ""}`;
    btn.textContent = def.label;
    btn.addEventListener("click", () => {
      if (!detailModalState || detailModalState.filter === def.key) return;
      detailModalState.filter = def.key;
      loadAndRenderDetailModal();
    });
    tabs.appendChild(btn);
  }

  const body = document.createElement("div");
  body.className = "modal-body";

  if (errorText) {
    const errEl = document.createElement("div");
    errEl.className = "inline-status err";
    errEl.textContent = errorText;
    body.appendChild(errEl);
  } else if (!data?.items?.length) {
    const empty = document.createElement("div");
    empty.className = "empty-state";
    empty.textContent = t("TaskManagerEmpty");
    body.appendChild(empty);
  } else {
    const wrap = document.createElement("div");
    wrap.className = "table-wrap";
    const table = document.createElement("table");
    table.className = "data-table";
    table.innerHTML = `
      <thead>
        <tr>
          <th>${t("ColDetailFileName")}</th>
          <th>${t("PropPath")}</th>
          <th class="num">${t("ColDetailSize")}</th>
          <th>${t("ColDetailStatus")}</th>
        </tr>
      </thead>
      <tbody></tbody>
    `;
    const tbody = table.querySelector("tbody");
    for (const item of data.items) {
      const tr = document.createElement("tr");
      const statusText = item.status === "copied"
        ? t("TaskCopied")
        : item.status === "skipped"
          ? t("TaskSkipped")
          : t("TaskFailed");
      const tdName = document.createElement("td");
      tdName.textContent = item.fileName || item.sourcePath;
      const tdPath = document.createElement("td");
      tdPath.className = "mono";
      tdPath.textContent = item.targetPath || item.sourcePath || "";
      const tdSize = document.createElement("td");
      tdSize.className = "num mono";
      tdSize.textContent = item.sizeText || "";
      const tdStatus = document.createElement("td");
      tdStatus.textContent = item.details ? `${statusText} · ${item.details}` : statusText;
      tr.append(tdName, tdPath, tdSize, tdStatus);
      tbody.appendChild(tr);
    }
    wrap.appendChild(table);
    body.appendChild(wrap);
  }

  card.append(head, tabs, body);
  host.appendChild(card);
}

export function openTaskDetailModal(taskId, initialFilter = "all") {
  const host = document.getElementById("modalHost");
  if (!host || !taskId) return;
  detailModalState = { taskId, filter: initialFilter };
  host.classList.remove("hidden");
  host.addEventListener("click", onDetailBackdropClick);
  window.addEventListener("keydown", onDetailKeyDown);
  store.openModal("task-detail");
  loadAndRenderDetailModal();
}

export function initTaskDock() {
  taskRegistry.on("change", renderDock);
  taskRegistry.on("just-started", () => {
    if (store.showTaskBall) {
      setDrawerOpen(true);
    }
  });
  store.on("nav", renderDock);
  store.on("auth", renderDock);
  store.on("lang", () => {
    renderDock();
    if (detailModalState) loadAndRenderDetailModal();
  });

  renderDock();
}
