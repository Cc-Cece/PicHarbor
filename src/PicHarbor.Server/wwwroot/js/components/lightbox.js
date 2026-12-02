import { libraryApi } from "../api.js";
import { t } from "../i18n.js";
import { store } from "../shell-store.js";

const HEIC_RE = /\.(heic|heif)$/i;

let cachedHevcSupport = null;

export function browserSupportsHevc() {
  if (cachedHevcSupport !== null) return cachedHevcSupport;
  const v = document.createElement("video");
  cachedHevcSupport =
    Boolean(v.canPlayType('video/mp4; codecs="hvc1.1.6.L93.B0"')) ||
    Boolean(v.canPlayType('video/mp4; codecs="hev1.1.6.L93.B0"'));
  return cachedHevcSupport;
}

export function withH264Compat(streamUrl) {
  if (!streamUrl) return "";
  if (streamUrl.includes("compat=h264")) return streamUrl;
  return `${streamUrl}${streamUrl.includes("?") ? "&" : "?"}compat=h264`;
}

export function resolvePlayableStreamUrl(streamUrl) {
  if (!streamUrl) return "";
  return browserSupportsHevc() ? streamUrl : withH264Compat(streamUrl);
}

export function bindVideoCompatFallback(videoEl, rawStreamUrl) {
  let retriedCompat = !browserSupportsHevc();
  videoEl.src = resolvePlayableStreamUrl(rawStreamUrl);
  const onError = () => {
    if (retriedCompat) return;
    retriedCompat = true;
    videoEl.src = withH264Compat(rawStreamUrl);
    videoEl.load();
    videoEl.play().catch(() => {});
  };
  videoEl.addEventListener("error", onError);
  return () => videoEl.removeEventListener("error", onError);
}

class LightboxController {
  constructor() {
    this.root = null;
    this.libraryId = null;
    this.items = [];
    this.index = -1;
    this.propsOpen = false;
    this.propsCache = new Map();
    this.livePlaying = false;
    this.cleanupVideo = null;
    this.unsubPending = null;
    this.unsubLang = null;
    this.onKeyDown = (e) => this.#handleKeyDown(e);
  }

  get isOpen() {
    return this.root !== null && !this.root.classList.contains("hidden");
  }

  open({ libraryId, items, index = 0 }) {
    if (!libraryId || !items?.length) return;
    this.libraryId = libraryId;
    this.items = items;
    this.index = Math.max(0, Math.min(index, items.length - 1));
    this.#ensureDom();
    this.root.classList.remove("hidden");
    store.openModal("lightbox");
    window.addEventListener("keydown", this.onKeyDown);
    if (!this.unsubPending) {
      this.unsubPending = store.on("pending", () => this.#updatePendingButton());
    }
    if (!this.unsubLang) {
      this.unsubLang = store.on("lang", () => this.#renderCurrent());
    }
    this.#renderFilmstrip();
    this.#renderCurrent();
  }

  close() {
    if (!this.isOpen) return;
    this.#stopMedia();
    this.root.classList.add("hidden");
    window.removeEventListener("keydown", this.onKeyDown);
    store.closeModal("lightbox");
  }

  go(delta) {
    if (!this.items.length) return;
    const next = this.index + delta;
    if (next < 0 || next >= this.items.length) return;
    this.index = next;
    this.#renderCurrent();
  }

  jump(index) {
    if (index < 0 || index >= this.items.length || index === this.index) return;
    this.index = index;
    this.#renderCurrent();
  }

  #ensureDom() {
    if (this.root) return;
    const el = document.createElement("div");
    el.id = "lightboxOverlay";
    el.className = "lightbox-overlay hidden";
    el.setAttribute("role", "dialog");
    el.setAttribute("aria-modal", "true");
    el.innerHTML = `
      <div class="lb-top">
        <div class="lb-top-left">
          <button type="button" class="tool-btn lb-btn" data-lb="close"></button>
          <span class="lb-title mono" data-lb="title"></span>
          <span class="lb-counter mono" data-lb="counter"></span>
        </div>
        <div class="lb-top-right">
          <button type="button" class="tool-btn lb-btn lb-live-btn hidden" data-lb="live"></button>
          <button type="button" class="tool-btn lb-btn" data-lb="pending"></button>
          <a class="tool-btn lb-btn" data-lb="download" download></a>
          <button type="button" class="tool-btn lb-btn" data-lb="copyPath"></button>
          <button type="button" class="tool-btn lb-btn" data-lb="propsToggle"></button>
        </div>
      </div>
      <div class="lb-body">
        <div class="lb-stage" data-lb="stage">
          <button type="button" class="lb-nav lb-prev" data-lb="prev" aria-label="Previous">‹</button>
          <div class="lb-media-wrap" data-lb="mediaWrap">
            <img class="lb-img hidden" data-lb="img" alt="" draggable="false" />
            <video class="lb-video hidden" data-lb="video" playsinline></video>
          </div>
          <button type="button" class="lb-nav lb-next" data-lb="next" aria-label="Next">›</button>
        </div>
        <aside class="lb-props hidden" data-lb="propsPanel"></aside>
      </div>
      <div class="lb-filmstrip" data-lb="filmstrip"></div>
    `;
    document.body.appendChild(el);
    this.root = el;

    this.els = {
      close: el.querySelector('[data-lb="close"]'),
      title: el.querySelector('[data-lb="title"]'),
      counter: el.querySelector('[data-lb="counter"]'),
      live: el.querySelector('[data-lb="live"]'),
      pending: el.querySelector('[data-lb="pending"]'),
      download: el.querySelector('[data-lb="download"]'),
      copyPath: el.querySelector('[data-lb="copyPath"]'),
      propsToggle: el.querySelector('[data-lb="propsToggle"]'),
      stage: el.querySelector('[data-lb="stage"]'),
      prev: el.querySelector('[data-lb="prev"]'),
      next: el.querySelector('[data-lb="next"]'),
      img: el.querySelector('[data-lb="img"]'),
      video: el.querySelector('[data-lb="video"]'),
      propsPanel: el.querySelector('[data-lb="propsPanel"]'),
      filmstrip: el.querySelector('[data-lb="filmstrip"]')
    };

    this.els.close.addEventListener("click", () => this.close());
    this.els.prev.addEventListener("click", () => this.go(-1));
    this.els.next.addEventListener("click", () => this.go(1));
    this.els.pending.addEventListener("click", () => {
      const item = this.items[this.index];
      if (item) store.togglePending(item, this.libraryId);
    });
    this.els.copyPath.addEventListener("click", () => {
      const item = this.items[this.index];
      if (!item?.relativePath) return;
      navigator.clipboard?.writeText(item.relativePath).catch(() => {});
    });
    this.els.propsToggle.addEventListener("click", () => {
      this.propsOpen = !this.propsOpen;
      this.els.propsPanel.classList.toggle("hidden", !this.propsOpen);
      this.els.propsToggle.classList.toggle("active", this.propsOpen);
      if (this.propsOpen) this.#loadProps();
    });

    // Live Photo hover & press-and-hold playback
    this.els.live.addEventListener("pointerenter", (e) => {
      if (e.pointerType === "mouse") this.#startLivePlayback(true);
    });
    this.els.live.addEventListener("pointerleave", (e) => {
      if (e.pointerType === "mouse") this.#stopLivePlayback();
    });
    this.els.live.addEventListener("pointerdown", () => this.#startLivePlayback(false));
    this.els.live.addEventListener("pointerup", () => this.#stopLivePlayback());
    this.els.live.addEventListener("pointercancel", () => this.#stopLivePlayback());
  }

  #stopMedia() {
    this.livePlaying = false;
    if (this.cleanupVideo) {
      this.cleanupVideo();
      this.cleanupVideo = null;
    }
    const v = this.els.video;
    v.pause();
    v.removeAttribute("src");
    v.removeAttribute("poster");
    v.load();
    v.classList.add("hidden");
  }

  #startLivePlayback(muted) {
    const item = this.items[this.index];
    if (!item?.isLivePhoto || !item.liveVideo?.streamUrl || this.livePlaying) return;
    this.livePlaying = true;
    const v = this.els.video;
    v.controls = false;
    v.loop = true;
    v.muted = muted;
    v.classList.remove("hidden");
    v.classList.add("is-live-overlay");
    this.els.live.classList.add("active");
    if (this.cleanupVideo) this.cleanupVideo();
    this.cleanupVideo = bindVideoCompatFallback(v, item.liveVideo.streamUrl);
    v.play().catch(() => {});
  }

  #stopLivePlayback() {
    if (!this.livePlaying) return;
    this.livePlaying = false;
    this.els.live.classList.remove("active");
    const v = this.els.video;
    v.pause();
    v.classList.add("hidden");
    v.classList.remove("is-live-overlay");
  }

  #renderCurrent() {
    const item = this.items[this.index];
    if (!item) return;

    this.#stopMedia();

    this.els.close.textContent = t("BtnBack");
    this.els.title.textContent = item.fileName || item.relativePath;
    this.els.counter.textContent = `${this.index + 1} / ${this.items.length}`;
    this.els.download.textContent = t("BtnDownloadOriginal");
    this.els.download.href = libraryApi.fileUrl(this.libraryId, item.relativePath);
    this.els.download.setAttribute("download", item.fileName || "");
    this.els.copyPath.textContent = t("BtnCopyPath");
    this.els.propsToggle.textContent = t("PropHeader");
    this.els.propsToggle.classList.toggle("active", this.propsOpen);
    this.els.propsPanel.classList.toggle("hidden", !this.propsOpen);

    this.els.prev.disabled = this.index <= 0;
    this.els.next.disabled = this.index >= this.items.length - 1;

    const isLive = Boolean(item.isLivePhoto && item.liveVideo?.streamUrl);
    this.els.live.classList.toggle("hidden", !isLive);
    this.els.live.textContent = t("BadgeLive");

    this.#updatePendingButton();

    const isVideo = item.mediaType === "video";
    if (isVideo) {
      this.els.img.classList.add("hidden");
      const v = this.els.video;
      v.classList.remove("hidden", "is-live-overlay");
      v.controls = true;
      v.loop = false;
      v.muted = false;
      v.preload = "metadata";
      v.poster = libraryApi.thumbUrl(this.libraryId, item.relativePath, "lg");
      this.cleanupVideo = bindVideoCompatFallback(v, libraryApi.streamUrl(this.libraryId, item.relativePath));
    } else {
      const img = this.els.img;
      img.classList.remove("hidden");
      const isHeic = HEIC_RE.test(item.relativePath);
      const primarySrc = isHeic
        ? libraryApi.thumbUrl(this.libraryId, item.relativePath, "xl")
        : libraryApi.fileUrl(this.libraryId, item.relativePath);
      img.onerror = () => {
        if (!isHeic && img.src !== libraryApi.thumbUrl(this.libraryId, item.relativePath, "xl")) {
          img.src = libraryApi.thumbUrl(this.libraryId, item.relativePath, "xl");
          return;
        }
        if (isHeic && store.settings?.capabilities && store.settings.capabilities.libheif === false) {
          img.alt = t("DecoderMissingLibHeif");
        }
      };
      img.src = primarySrc;
    }

    this.#syncFilmstripActive();
    if (this.propsOpen) this.#loadProps();
  }

  #updatePendingButton() {
    const item = this.items[this.index];
    if (!item || !this.els) return;
    const inPending = store.isPending(item);
    this.els.pending.classList.toggle("primary", inPending);
    this.els.pending.textContent = inPending ? t("PendingBadgeText") : t("BtnAddPending");
  }

  #renderFilmstrip() {
    const strip = this.els.filmstrip;
    strip.textContent = "";
    const frag = document.createDocumentFragment();
    this.items.forEach((item, idx) => {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "lb-strip-item";
      btn.dataset.idx = String(idx);
      const img = document.createElement("img");
      img.loading = "lazy";
      img.decoding = "async";
      img.src = libraryApi.thumbUrl(this.libraryId, item.relativePath, "sm");
      img.alt = "";
      btn.appendChild(img);
      btn.addEventListener("click", () => this.jump(idx));
      frag.appendChild(btn);
    });
    strip.appendChild(frag);
  }

  #syncFilmstripActive() {
    const strip = this.els.filmstrip;
    strip.querySelectorAll(".lb-strip-item.active").forEach((n) => n.classList.remove("active"));
    const active = strip.querySelector(`.lb-strip-item[data-idx="${this.index}"]`);
    if (active) {
      active.classList.add("active");
      const targetLeft = active.offsetLeft - (strip.clientWidth - active.offsetWidth) / 2;
      strip.scrollTo({ left: Math.max(0, targetLeft), behavior: "smooth" });
    }
  }

  async #loadProps() {
    const item = this.items[this.index];
    if (!item) return;
    const cacheKey = `${this.libraryId}:${item.relativePath}`;
    let meta = this.propsCache.get(cacheKey);
    if (!meta) {
      try {
        meta = await libraryApi.getItem(this.libraryId, item.relativePath);
        this.propsCache.set(cacheKey, meta);
      } catch (_) {
        meta = item;
      }
    }
    if (this.items[this.index]?.relativePath !== item.relativePath) return;

    const rows = [
      [t("PropFileName"), meta.fileName || item.fileName],
      [t("PropCapturedAt"), meta.capturedAt ? new Date(meta.capturedAt).toLocaleString() : t("Undated")],
      [t("PropSize"), meta.sizeText || item.sizeText || "—"],
      [t("PropPath"), meta.relativePath || item.relativePath],
      [t("PropStatus"), meta.isOffline ? t("StatusOffline") : t("StatusOnline")]
    ];

    const cam = [meta.cameraMake, meta.cameraModel].filter(Boolean).join(" ") || item.cameraModel;
    if (cam) rows.push([t("PropCamera"), cam]);
    if (meta.gpsLatitude != null && meta.gpsLongitude != null) {
      rows.push([t("PropCoords"), `${Number(meta.gpsLatitude).toFixed(5)}, ${Number(meta.gpsLongitude).toFixed(5)}`]);
    } else if (item.gpsCoordinates) {
      rows.push([t("PropCoords"), item.gpsCoordinates]);
    }

    const panel = this.els.propsPanel;
    panel.innerHTML = `<div class="lb-props-head">${escapeHtml(t("PropHeader"))}</div>`;
    const tbl = document.createElement("table");
    tbl.className = "kv-table";
    for (const [k, v] of rows) {
      const tr = document.createElement("tr");
      const th = document.createElement("th");
      th.textContent = k;
      const td = document.createElement("td");
      td.className = "mono";
      td.textContent = v || "—";
      tr.append(th, td);
      tbl.appendChild(tr);
    }
    panel.appendChild(tbl);
  }

  #handleKeyDown(e) {
    if (!this.isOpen) return;
    if (e.key === "Escape") {
      e.preventDefault();
      this.close();
    } else if (e.key === "ArrowLeft") {
      e.preventDefault();
      this.go(-1);
    } else if (e.key === "ArrowRight") {
      e.preventDefault();
      this.go(1);
    }
  }
}

function escapeHtml(str) {
  return String(str ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;");
}

const instance = new LightboxController();

export function openLightbox(opts) {
  instance.open(opts);
}

export function closeLightbox() {
  instance.close();
}

export function isLightboxOpen() {
  return instance.isOpen;
}
