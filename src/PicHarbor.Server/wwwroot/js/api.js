import { tError } from "./i18n.js";

let onUnauthorized = null;

export function setUnauthorizedHandler(fn) {
  onUnauthorized = fn;
}

export class ApiError extends Error {
  constructor(code, message, status) {
    super(message || tError(code));
    this.name = "ApiError";
    this.code = code || "UNKNOWN";
    this.status = status || 0;
  }
}

export async function apiFetch(url, options = {}) {
  const headers = new Headers(options.headers || {});
  const init = {
    credentials: "same-origin",
    ...options,
    headers
  };

  if (init.body !== undefined && typeof init.body === "object" && !(init.body instanceof FormData)) {
    if (!headers.has("Content-Type")) headers.set("Content-Type", "application/json");
    init.body = JSON.stringify(init.body);
  }

  const resp = await fetch(url, init);
  const text = await resp.text();
  let data = null;
  if (text) {
    try {
      data = JSON.parse(text);
    } catch (_) {
      data = null;
    }
  }

  if (!resp.ok) {
    const code = data?.error?.code || "UNKNOWN";
    const msg = data?.error?.message || tError(code);
    if (resp.status === 401 && onUnauthorized && !url.startsWith("/api/auth/")) {
      onUnauthorized();
    }
    throw new ApiError(code, msg, resp.status);
  }

  return data;
}

export async function runCommand(btn, asyncFn, onError) {
  if (btn && btn.disabled) return;
  if (btn) btn.disabled = true;
  try {
    return await asyncFn();
  } catch (err) {
    if (onError) onError(err);
  } finally {
    if (btn) btn.disabled = false;
  }
}

export const authApi = {
  status: () => apiFetch("/api/auth/status"),
  setup: (password) => apiFetch("/api/auth/setup", { method: "POST", body: { password } }),
  login: (password) => apiFetch("/api/auth/login", { method: "POST", body: { password } }),
  logout: () => apiFetch("/api/auth/logout", { method: "POST" }),
  changePassword: (currentPassword, newPassword) =>
    apiFetch("/api/auth/change-password", { method: "POST", body: { currentPassword, newPassword } })
};

export const settingsApi = {
  get: () => apiFetch("/api/settings"),
  setPrimaryRoot: (rootId) => apiFetch("/api/settings/primary-root", { method: "POST", body: { rootId } }),
  addRoot: (path, name) => apiFetch("/api/settings/roots", { method: "POST", body: { path, name: name || null } }),
  removeRoot: (id) => apiFetch(`/api/settings/roots/${encodeURIComponent(id)}`, { method: "DELETE" }),
  getPreferences: () => apiFetch("/api/settings/preferences"),
  updatePreferences: (patch) => apiFetch("/api/settings/preferences", { method: "PUT", body: patch }),
  testSaveProxy: (proxy) => apiFetch("/api/google-photos/proxy", { method: "POST", body: { proxy } })
};

export function encodeRelPath(relPath) {
  return String(relPath || "")
    .replace(/\\/g, "/")
    .replace(/^\/+/, "")
    .split("/")
    .map(encodeURIComponent)
    .join("/");
}

export const libraryApi = {
  list: () => apiFetch("/api/libraries"),
  search: (libraryId, params = {}) => {
    const qs = new URLSearchParams();
    for (const [k, v] of Object.entries(params)) {
      if (v !== undefined && v !== null && v !== "") qs.set(k, String(v));
    }
    return apiFetch(`/api/libraries/${encodeURIComponent(libraryId)}/search?${qs.toString()}`);
  },
  getItem: (libraryId, relPath) =>
    apiFetch(`/api/libraries/${encodeURIComponent(libraryId)}/items/${encodeRelPath(relPath)}`),
  getPending: (libraryId) =>
    apiFetch(`/api/libraries/${encodeURIComponent(libraryId)}/pending`),
  updatePending: (libraryId, payload) =>
    apiFetch(`/api/libraries/${encodeURIComponent(libraryId)}/pending`, { method: "PUT", body: payload }),
  thumbUrl: (libraryId, relPath, size = "md") =>
    `/api/libraries/${encodeURIComponent(libraryId)}/thumbnails/${encodeRelPath(relPath)}?size=${encodeURIComponent(size)}`,
  fileUrl: (libraryId, relPath) =>
    `/api/libraries/${encodeURIComponent(libraryId)}/files/${encodeRelPath(relPath)}`,
  streamUrl: (libraryId, relPath, compat = false) =>
    `/api/libraries/${encodeURIComponent(libraryId)}/stream/${encodeRelPath(relPath)}${compat ? "?compat=h264" : ""}`
};
