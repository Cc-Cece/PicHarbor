import { taskApi } from "./api.js";
import { store } from "./shell-store.js";

const ACTIVE_STATES = new Set(["Queued", "Running", "Paused"]);

export function formatSpeed(bytesPerSecond) {
  const v = Number(bytesPerSecond) || 0;
  if (v <= 0) return "0.0 MB/s";
  const mb = v / 1024 / 1024;
  if (mb >= 0.05) return `${mb.toFixed(1)} MB/s`;
  return `${Math.round(v / 1024)} KB/s`;
}

export function isActiveState(state) {
  return ACTIVE_STATES.has(state);
}

class TaskRegistry extends EventTarget {
  constructor() {
    super();
    this.tasks = new Map();
    this.dismissedIds = new Set();
    this.knownStartedIds = new Set();
    this.ws = null;
    this.wsConnected = false;
    this.shouldConnect = false;
    this.reconnectTimer = null;
    this.reconnectDelayMs = 1000;
  }

  on(type, handler) {
    this.addEventListener(type, handler);
    return () => this.removeEventListener(type, handler);
  }

  emit(type, detail) {
    this.dispatchEvent(new CustomEvent(type, { detail }));
  }

  connect() {
    this.shouldConnect = true;
    this.refresh().catch(() => {});
    this.#openSocket();
  }

  disconnect() {
    this.shouldConnect = false;
    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
    if (this.ws) {
      try {
        this.ws.close();
      } catch (_) {}
      this.ws = null;
    }
    this.wsConnected = false;
    this.tasks.clear();
    this.dismissedIds.clear();
    this.knownStartedIds.clear();
    store.setHasVisibleTaskCard(false);
    this.emit("change", this.getSummary());
  }

  async refresh() {
    const data = await taskApi.list();
    const list = Array.isArray(data?.tasks) ? data.tasks : [];
    for (const item of list) {
      this.#mergeTask(item, /* allowAutoExpand */ false);
    }
    this.#syncAndEmit();
    return this.getSummary();
  }

  upsertTask(task, allowAutoExpand = true) {
    if (!task?.taskId) return;
    const justStarted = this.#mergeTask(task, allowAutoExpand);
    this.#syncAndEmit();
    if (justStarted) {
      this.emit("just-started", this.tasks.get(task.taskId));
    }
  }

  dismiss(taskId) {
    const task = this.tasks.get(taskId);
    if (!task || isActiveState(task.state)) return false;
    this.dismissedIds.add(taskId);
    this.#syncAndEmit();
    return true;
  }

  getActiveByKind(kind) {
    for (const task of this.tasks.values()) {
      if (task.kind === kind && isActiveState(task.state)) {
        return task;
      }
    }
    return null;
  }

  getLatestByKind(kind) {
    let latest = null;
    for (const task of this.tasks.values()) {
      if (task.kind !== kind) continue;
      if (!latest || (task.startedAt || "") > (latest.startedAt || "")) {
        latest = task;
      }
    }
    return latest;
  }

  getSummary() {
    const all = Array.from(this.tasks.values()).sort((a, b) => {
      const aActive = isActiveState(a.state) ? 1 : 0;
      const bActive = isActiveState(b.state) ? 1 : 0;
      if (aActive !== bActive) return bActive - aActive;
      return String(b.startedAt || "").localeCompare(String(a.startedAt || ""));
    });

    let isAnyRunning = false;
    let totalSpeedBytesPerSecond = 0;
    let totalRemainingFiles = 0;
    const cards = [];

    for (const task of all) {
      const active = isActiveState(task.state);
      const shown = active || !this.dismissedIds.has(task.taskId);
      if (!shown) continue;

      if (active) {
        isAnyRunning = true;
        const remaining = Math.max(0, (task.plannedCount || 0) - (task.completedCount || 0));
        totalRemainingFiles += remaining;
        if (task.state === "Running") {
          totalSpeedBytesPerSecond += Number(task.speedBytesPerSecond) || 0;
        }
      }

      cards.push(task);
    }

    const hasVisibleCard = cards.length > 0;
    return {
      wsConnected: this.wsConnected,
      isAnyRunning,
      hasVisibleCard,
      totalSpeedBytesPerSecond,
      totalSpeedText: formatSpeed(totalSpeedBytesPerSecond),
      totalRemainingFiles,
      totalRemainingFilesText: isAnyRunning ? totalRemainingFiles.toLocaleString() : "--",
      cards
    };
  }

  #mergeTask(raw, allowAutoExpand) {
    const prev = this.tasks.get(raw.taskId);
    const merged = {
      taskId: raw.taskId,
      kind: raw.kind ?? prev?.kind ?? "AndroidBackup",
      state: raw.state ?? prev?.state ?? "Running",
      libraryId: raw.libraryId ?? prev?.libraryId ?? "",
      startedAt: raw.startedAt ?? prev?.startedAt ?? raw.timestamp ?? new Date().toISOString(),
      finishedAt: raw.finishedAt ?? prev?.finishedAt ?? null,
      plannedCount: raw.plannedCount ?? prev?.plannedCount ?? 0,
      completedCount: raw.completedCount ?? prev?.completedCount ?? 0,
      copiedCount: raw.copiedCount ?? prev?.copiedCount ?? 0,
      skippedCount: raw.skippedCount ?? prev?.skippedCount ?? 0,
      failedCount: raw.failedCount ?? prev?.failedCount ?? 0,
      totalBytes: raw.totalBytes ?? prev?.totalBytes ?? 0,
      bytesTransferred: raw.bytesTransferred ?? prev?.bytesTransferred ?? 0,
      currentItem: raw.currentItem ?? prev?.currentItem ?? null,
      errorCode: raw.errorCode ?? prev?.errorCode ?? null,
      errorMessage: raw.errorMessage ?? prev?.errorMessage ?? null,
      speedBytesPerSecond: raw.speedBytesPerSecond ?? prev?.speedBytesPerSecond ?? 0,
      supportsPause: raw.supportsPause !== undefined ? raw.supportsPause : (prev?.supportsPause ?? raw.kind !== "GooglePhotosSync")
    };

    const isRunning = merged.state === "Running" || merged.state === "Queued";
    if (isRunning) {
      this.dismissedIds.delete(merged.taskId);
    }

    let justStarted = false;
    if (isRunning && !this.knownStartedIds.has(merged.taskId)) {
      this.knownStartedIds.add(merged.taskId);
      if (allowAutoExpand) {
        justStarted = true;
      }
    }

    this.tasks.set(merged.taskId, merged);
    return justStarted;
  }

  #syncAndEmit() {
    const summary = this.getSummary();
    store.setHasVisibleTaskCard(summary.hasVisibleCard);
    this.emit("change", summary);
  }

  #openSocket() {
    if (!this.shouldConnect || this.ws) return;
    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }

    const proto = location.protocol === "https:" ? "wss:" : "ws:";
    const url = `${proto}//${location.host}/api/ws/progress`;
    let socket;
    try {
      socket = new WebSocket(url);
    } catch (_) {
      this.#scheduleReconnect();
      return;
    }

    this.ws = socket;

    socket.addEventListener("open", () => {
      if (this.ws !== socket) return;
      this.wsConnected = true;
      this.reconnectDelayMs = 1000;
      this.refresh().catch(() => {});
      this.emit("change", this.getSummary());
    });

    socket.addEventListener("message", (evt) => {
      if (this.ws !== socket) return;
      try {
        const msg = JSON.parse(evt.data);
        if (msg && msg.type === "task.progress" && msg.taskId) {
          this.upsertTask(msg, /* allowAutoExpand */ true);
        } else if (msg && (msg.type === "vault.locked" || msg.type === "vault.unlocked")) {
          window.dispatchEvent(new CustomEvent("picharbor:vault-event", { detail: msg }));
        }
      } catch (_) {}
    });

    socket.addEventListener("close", () => {
      if (this.ws !== socket) return;
      this.ws = null;
      this.wsConnected = false;
      this.emit("change", this.getSummary());
      this.#scheduleReconnect();
    });

    socket.addEventListener("error", () => {
      try {
        socket.close();
      } catch (_) {}
    });
  }

  #scheduleReconnect() {
    if (!this.shouldConnect || this.reconnectTimer) return;
    const delay = this.reconnectDelayMs;
    this.reconnectDelayMs = Math.min(this.reconnectDelayMs * 2, 15000);
    this.reconnectTimer = setTimeout(() => {
      this.reconnectTimer = null;
      this.#openSocket();
    }, delay);
  }
}

export const taskRegistry = new TaskRegistry();
