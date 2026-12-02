import { t } from "../i18n.js";

const DEFAULT_DELAY_MS = 150;

/**
 * Creates a flicker-free PCL2-style loading overlay (top 3px indeterminate progress bar
 * + floating center pill with spinner) inside a positioned container.
 * Uses a 150ms delay so fast responses never flash; hides immediately when done.
 */
export function createLoadingOverlay(container, { delayMs = DEFAULT_DELAY_MS, blocking = false, defaultTextKey = "Loading" } = {}) {
  let timer = null;
  let el = null;
  let visible = false;

  function ensureDom() {
    if (el) return el;
    if (container && getComputedStyle(container).position === "static") {
      container.style.position = "relative";
    }
    el = document.createElement("div");
    el.className = `pcl-loading-overlay${blocking ? " blocking" : ""}`;
    el.innerHTML = `
      <div class="pcl-top-bar"><div class="pcl-top-bar-indet"></div></div>
      <div class="pcl-loading-pill">
        <span class="pcl-spinner"></span>
        <span class="pcl-loading-text"></span>
      </div>
    `;
    return el;
  }

  function show(text) {
    if (!container) return;
    const label = text || t(defaultTextKey);
    if (visible && el) {
      const span = el.querySelector(".pcl-loading-text");
      if (span) span.textContent = label;
      return;
    }
    if (timer) clearTimeout(timer);
    timer = setTimeout(() => {
      timer = null;
      const dom = ensureDom();
      const span = dom.querySelector(".pcl-loading-text");
      if (span) span.textContent = label;
      if (!dom.parentNode) container.appendChild(dom);
      visible = true;
    }, delayMs);
  }

  function hide() {
    if (timer) {
      clearTimeout(timer);
      timer = null;
    }
    if (el && el.parentNode) {
      el.parentNode.removeChild(el);
    }
    visible = false;
  }

  return { show, hide };
}

/**
 * Renders an inline PCL spinner + label inside a host element after an anti-flicker delay.
 * Returns a cancel/clear function to invoke when loading finishes.
 */
export function scheduleInlineLoading(host, text, delayMs = DEFAULT_DELAY_MS) {
  if (!host) return () => {};
  let active = true;
  const timer = setTimeout(() => {
    if (!active) return;
    host.innerHTML = "";
    const row = document.createElement("div");
    row.className = "pcl-inline-loading";
    const spin = document.createElement("span");
    spin.className = "pcl-spinner";
    const lbl = document.createElement("span");
    lbl.textContent = text || t("Loading");
    row.append(spin, lbl);
    host.appendChild(row);
  }, delayMs);

  return () => {
    active = false;
    clearTimeout(timer);
  };
}
