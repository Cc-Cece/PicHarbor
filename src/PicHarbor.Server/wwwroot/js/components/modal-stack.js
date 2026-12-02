import { store } from "../shell-store.js";

const stack = [];
let keyListenerWired = false;
let toastSeq = 0;

function ensureKeyListener() {
  if (keyListenerWired) return;
  keyListenerWired = true;
  document.addEventListener("keydown", (e) => {
    if (e.key !== "Escape") return;

    // Priority 1: top stacked modal
    if (stack.length > 0) {
      const top = stack[stack.length - 1];
      if (top.dismissible !== false) {
        e.preventDefault();
        e.stopPropagation();
        popModal(top.id);
      }
      return;
    }

    // Priority 2: legacy single modalHost
    const legacyHost = document.getElementById("modalHost");
    if (legacyHost && !legacyHost.classList.contains("hidden")) {
      const closeBtn = legacyHost.querySelector(".modal-close, [data-modal-close]");
      if (closeBtn) {
        e.preventDefault();
        closeBtn.click();
      } else {
        legacyHost.classList.add("hidden");
        legacyHost.innerHTML = "";
      }
      return;
    }

    // Priority 3: lightbox handles its own Escape; Priority 4: task dock drawer
    const lightbox = document.getElementById("lightboxOverlay");
    if (lightbox && !lightbox.classList.contains("hidden")) return;

    const drawer = document.querySelector("#taskDock .task-drawer:not(.hidden)");
    if (drawer) {
      const toggle = document.querySelector("#taskDock .task-ball");
      if (toggle) toggle.click();
    }
  });
}

export function hasOpenStackedModal() {
  return stack.length > 0;
}

export function pushModal({
  id,
  title = "",
  body = null,
  footer = null,
  wide = false,
  dismissible = true,
  onClose = null
}) {
  ensureKeyListener();
  const modalId = id || `modal-${Date.now()}-${Math.random().toString(36).slice(2, 6)}`;

  // If a modal with the same id is already open, close it first.
  if (stack.some((m) => m.id === modalId)) {
    popModal(modalId, true);
  }

  const layer = document.createElement("div");
  layer.className = "modal-host modal-stack-layer";
  layer.dataset.modalId = modalId;
  layer.setAttribute("role", "dialog");
  layer.setAttribute("aria-modal", "true");
  layer.style.zIndex = String(1100 + stack.length * 10);

  const card = document.createElement("div");
  card.className = wide ? "modal-card modal-card-wide" : "modal-card";

  const head = document.createElement("div");
  head.className = "modal-head";
  const titleEl = document.createElement("span");
  titleEl.className = "modal-title";
  titleEl.textContent = title;
  head.appendChild(titleEl);

  if (dismissible) {
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "modal-close";
    closeBtn.textContent = "×";
    closeBtn.addEventListener("click", () => popModal(modalId));
    head.appendChild(closeBtn);
  }

  const bodyWrap = document.createElement("div");
  bodyWrap.className = "modal-body";
  if (typeof body === "string") {
    bodyWrap.textContent = body;
  } else if (body instanceof Node) {
    bodyWrap.appendChild(body);
  }

  card.append(head, bodyWrap);

  if (footer) {
    const footWrap = document.createElement("div");
    footWrap.className = "modal-foot";
    if (footer instanceof Node) {
      footWrap.appendChild(footer);
    } else if (Array.isArray(footer)) {
      footer.forEach((node) => node && footWrap.appendChild(node));
    }
    card.appendChild(footWrap);
  }

  layer.appendChild(card);

  if (dismissible) {
    layer.addEventListener("click", (e) => {
      if (e.target === layer) popModal(modalId);
    });
  }

  document.body.appendChild(layer);
  const entry = { id: modalId, layer, dismissible, onClose };
  stack.push(entry);
  store.openModal(modalId);

  return {
    id: modalId,
    layer,
    card,
    body: bodyWrap,
    close: () => popModal(modalId)
  };
}

export function popModal(id, silent = false) {
  const idx = id ? stack.findIndex((m) => m.id === id) : stack.length - 1;
  if (idx < 0) return;
  const [entry] = stack.splice(idx, 1);
  entry.layer.remove();
  store.closeModal(entry.id);
  if (!silent && typeof entry.onClose === "function") {
    try {
      entry.onClose();
    } catch (_) {}
  }
}

export function clearStackedModals() {
  while (stack.length > 0) {
    popModal(stack[stack.length - 1].id, true);
  }
}

export function showToast(message, kind = "info", durationMs = 3200) {
  if (!message) return;
  let host = document.getElementById("toastHost");
  if (!host) {
    host = document.createElement("div");
    host.id = "toastHost";
    host.className = "toast-host";
    document.body.appendChild(host);
  }

  const el = document.createElement("div");
  el.className = `toast-item toast-${kind}`;
  el.dataset.toastId = String(++toastSeq);
  el.textContent = message;
  host.appendChild(el);

  const remove = () => {
    el.classList.add("toast-leaving");
    setTimeout(() => el.remove(), 220);
  };
  el.addEventListener("click", remove);
  setTimeout(remove, durationMs);
}
