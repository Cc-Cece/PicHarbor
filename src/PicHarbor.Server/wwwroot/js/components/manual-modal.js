import { libraryApi, runCommand } from "../api.js";
import { t } from "../i18n.js";
import { store } from "../shell-store.js";

let isOpen = false;
let unsubPending = null;
let unsubLang = null;

function renderModal() {
  const host = document.getElementById("modalHost");
  if (!host || !isOpen) return;

  const items = store.pendingItems || [];
  const libId = store.primaryRootId;

  host.innerHTML = "";
  const dialog = document.createElement("div");
  dialog.className = "modal-card";

  const head = document.createElement("div");
  head.className = "modal-head";
  const title = document.createElement("span");
  title.className = "modal-title";
  title.textContent = `${t("ManualModalTitle")} (${items.length})`;
  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "tool-btn";
  closeBtn.textContent = t("BtnCancel");
  closeBtn.addEventListener("click", closeManualModal);
  head.append(title, closeBtn);

  const body = document.createElement("div");
  body.className = "modal-body";

  if (items.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty-state";
    empty.textContent = t("EmptyPendingList");
    body.appendChild(empty);
  } else {
    const list = document.createElement("div");
    list.className = "pending-list";

    for (const item of items) {
      const row = document.createElement("div");
      row.className = "pending-row";

      const thumb = document.createElement("img");
      thumb.className = "pending-thumb";
      thumb.loading = "lazy";
      if (libId && item.relativePath) {
        thumb.src = libraryApi.thumbUrl(libId, item.relativePath, "sm");
      }
      thumb.alt = "";

      const info = document.createElement("div");
      info.className = "pending-info";
      const name = document.createElement("div");
      name.className = "pending-name";
      name.textContent = item.fileName || item.relativePath;
      const meta = document.createElement("div");
      meta.className = "pending-meta mono";
      meta.textContent = [item.relativePath, item.sizeText].filter(Boolean).join(" · ");
      info.append(name, meta);

      const rmBtn = document.createElement("button");
      rmBtn.type = "button";
      rmBtn.className = "tool-btn danger";
      rmBtn.textContent = t("BtnRemove");
      rmBtn.addEventListener("click", () => {
        runCommand(rmBtn, () => store.removePending([item.key || item.selectionKey || item.relativePath]));
      });

      row.append(thumb, info, rmBtn);
      list.appendChild(row);
    }
    body.appendChild(list);
  }

  const foot = document.createElement("div");
  foot.className = "modal-foot";
  const clearBtn = document.createElement("button");
  clearBtn.type = "button";
  clearBtn.className = "tool-btn danger";
  clearBtn.textContent = t("BtnClearPendingList");
  clearBtn.disabled = items.length === 0;
  clearBtn.addEventListener("click", () => {
    runCommand(clearBtn, () => store.clearPending());
  });
  foot.appendChild(clearBtn);

  dialog.append(head, body, foot);
  host.appendChild(dialog);
}

function onBackdropClick(e) {
  const host = document.getElementById("modalHost");
  if (e.target === host) closeManualModal();
}

function onKeyDown(e) {
  if (e.key === "Escape" && isOpen) {
    e.preventDefault();
    closeManualModal();
  }
}

export function openManualModal() {
  const host = document.getElementById("modalHost");
  if (!host) return;
  isOpen = true;
  host.classList.remove("hidden");
  host.addEventListener("click", onBackdropClick);
  window.addEventListener("keydown", onKeyDown);
  store.openModal("manual");
  if (!unsubPending) unsubPending = store.on("pending", renderModal);
  if (!unsubLang) unsubLang = store.on("lang", renderModal);
  renderModal();
}

export function closeManualModal() {
  const host = document.getElementById("modalHost");
  if (!host || !isOpen) return;
  isOpen = false;
  host.classList.add("hidden");
  host.innerHTML = "";
  host.removeEventListener("click", onBackdropClick);
  window.removeEventListener("keydown", onKeyDown);
  store.closeModal("manual");
}
