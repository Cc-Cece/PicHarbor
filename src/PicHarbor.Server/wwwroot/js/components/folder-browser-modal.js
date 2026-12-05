import { fsApi } from "../api.js";
import { t, tError } from "../i18n.js";
import { pushModal } from "./modal-stack.js";
import { scheduleInlineLoading } from "./loading-indicator.js";

export function openFolderBrowserModal({ initialPath = "", title = "", onSelect }) {
  let currentPath = initialPath || "";
  let parentPath = null;

  const wrap = document.createElement("div");
  wrap.className = "stack";

  const pathBar = document.createElement("div");
  pathBar.className = "folder-browser-bar";

  const upBtn = document.createElement("button");
  upBtn.type = "button";
  upBtn.className = "tool-btn";
  upBtn.textContent = "↑";
  upBtn.title = t("FolderBrowserUp");

  const pathInput = document.createElement("input");
  pathInput.type = "text";
  pathInput.className = "field-input mono";
  pathInput.value = currentPath;
  pathInput.placeholder = t("FolderBrowserRoot");

  const goBtn = document.createElement("button");
  goBtn.type = "button";
  goBtn.className = "tool-btn";
  goBtn.textContent = t("FolderBrowserGo");

  pathBar.append(upBtn, pathInput, goBtn);

  const status = document.createElement("div");
  status.className = "inline-status hidden";

  const list = document.createElement("div");
  list.className = "folder-browser-list";

  wrap.append(pathBar, status, list);

  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.className = "tool-btn";
  cancelBtn.textContent = t("BtnCancel");

  const selectBtn = document.createElement("button");
  selectBtn.type = "button";
  selectBtn.className = "tool-btn primary";
  selectBtn.textContent = t("FolderBrowserSelect");

  const modal = pushModal({
    id: "folder-browser",
    title: title || t("FolderBrowserTitle"),
    body: wrap,
    footer: [cancelBtn, selectBtn],
    wide: true
  });

  async function loadDir(targetPath) {
    status.className = "inline-status hidden";
    status.textContent = "";
    const cancelLoad = scheduleInlineLoading(list, t("Loading"));
    try {
      const res = await fsApi.browse(targetPath || "");
      cancelLoad();
      currentPath = res.path || "";
      parentPath = res.parent ?? null;
      pathInput.value = currentPath;
      upBtn.disabled = !currentPath;
      selectBtn.disabled = !currentPath;

      const dirs = Array.isArray(res.directories) ? res.directories : [];
      list.innerHTML = "";
      if (dirs.length === 0) {
        const empty = document.createElement("div");
        empty.className = "muted";
        empty.textContent = t("FolderBrowserEmpty");
        list.appendChild(empty);
        return;
      }

      for (const d of dirs) {
        const row = document.createElement("button");
        row.type = "button";
        row.className = "folder-browser-item";
        row.textContent = `📁 ${d.name}`;
        row.title = d.path;
        row.addEventListener("click", () => loadDir(d.path));
        list.appendChild(row);
      }
    } catch (err) {
      cancelLoad();
      list.innerHTML = "";
      status.className = "inline-status err";
      status.textContent = err.message || tError(err.code);
    }
  }

  upBtn.addEventListener("click", () => loadDir(parentPath || ""));
  goBtn.addEventListener("click", () => loadDir(pathInput.value.trim()));
  pathInput.addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      loadDir(pathInput.value.trim());
    }
  });
  cancelBtn.addEventListener("click", () => modal.close());
  selectBtn.addEventListener("click", () => {
    const chosen = pathInput.value.trim() || currentPath;
    if (!chosen) return;
    modal.close();
    if (typeof onSelect === "function") onSelect(chosen);
  });

  loadDir(currentPath);
  return modal;
}
