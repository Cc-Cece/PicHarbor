import { fsApi, libraryApi } from "../api.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { icon } from "./icons.js";
import { createLoadingOverlay, scheduleInlineLoading } from "./loading-indicator.js";
import { showToast } from "./modal-stack.js";

const HEIC_RE = /\.(heic|heif)$/i;
const MUTED_STORAGE_KEY = "picharbor-preview-muted";
const ZOOM_STEP = 1.25;
const MIN_SCALE = 0.2;
const MAX_SCALE = 8;
const FS_IDLE_MS = 2500;

const ICON_PLAY = icon("play", "sm");
const ICON_PAUSE = icon("pause", "sm");
const ICON_MUTED = icon("mute", "sm");
const ICON_UNMUTED = icon("volume", "sm");
const ICON_ROTATE_LEFT = icon("rotate-l", "sm");
const ICON_ROTATE_RIGHT = icon("rotate-r", "sm");
const ICON_ZOOM_OUT = icon("zoom-out", "sm");
const ICON_ZOOM_IN = icon("zoom-in", "sm");
const ICON_FULLSCREEN = icon("fullscreen", "sm");
const ICON_FULLSCREEN_EXIT = icon("fullscreen-exit", "sm");

function getFullscreenElement() {
  return document.fullscreenElement || document.webkitFullscreenElement || document.msFullscreenElement || null;
}

function supportsElementFullscreen(el) {
  if (!el) return false;
  const enabled = document.fullscreenEnabled ?? document.webkitFullscreenEnabled ?? document.msFullscreenEnabled;
  if (enabled === false) return false;
  return typeof (el.requestFullscreen || el.webkitRequestFullscreen || el.msRequestFullscreen) === "function";
}

function requestElementFullscreen(el) {
  const fn = el?.requestFullscreen || el?.webkitRequestFullscreen || el?.msRequestFullscreen;
  if (typeof fn !== "function") return Promise.reject(new Error("Fullscreen API unavailable"));
  try {
    const result = fn.call(el);
    return result && typeof result.then === "function" ? result : Promise.resolve();
  } catch (err) {
    return Promise.reject(err);
  }
}

function exitDocumentFullscreen() {
  const fn = document.exitFullscreen || document.webkitExitFullscreen || document.msExitFullscreen;
  if (typeof fn !== "function") return Promise.resolve();
  try {
    const result = fn.call(document);
    return result && typeof result.then === "function" ? result : Promise.resolve();
  } catch (_) {
    return Promise.resolve();
  }
}

let cachedHevcSupport = null;

function readSavedMuted() {
  try {
    const raw = localStorage.getItem(MUTED_STORAGE_KEY);
    if (raw === "false") return false;
    if (raw === "true") return true;
  } catch (_) {}
  return true;
}

function saveMuted(muted) {
  try {
    localStorage.setItem(MUTED_STORAGE_KEY, muted ? "true" : "false");
  } catch (_) {}
}

function formatClock(sec) {
  if (!Number.isFinite(sec) || sec < 0) return "0:00";
  const total = Math.floor(sec);
  const m = Math.floor(total / 60);
  const s = total % 60;
  return `${m}:${String(s).padStart(2, "0")}`;
}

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
    this.previewMuted = readSavedMuted();
    this.mode = "still"; // "still" | "live" | "video"
    this.livePlaying = false;
    this.cleanupVideo = null;
    this.scrubbing = false;
    this.scale = 1;
    this.rotation = 0;
    this.panX = 0;
    this.panY = 0;
    this.panning = false;
    this.panStartX = 0;
    this.panStartY = 0;
    this.panOriginX = 0;
    this.panOriginY = 0;
    this.pseudoFullscreen = false;
    this.nativeVideoFullscreen = false;
    this.fsIdleTimer = null;
    this.unsubPending = null;
    this.unsubLang = null;
    this.onKeyDown = (e) => this.#handleKeyDown(e);
    this.onFullscreenChange = () => this.#handleFullscreenChange();
    this.onFsPointerActivity = (e) => this.#handleFsPointerActivity(e);
  }

  get isOpen() {
    return this.root !== null && !this.root.classList.contains("hidden");
  }

  get isFullscreen() {
    const fsEl = getFullscreenElement();
    return Boolean(
      this.pseudoFullscreen ||
      this.nativeVideoFullscreen ||
      (this.root && fsEl && (fsEl === this.root || this.root.contains(fsEl)))
    );
  }

  open({ libraryId, items, index = 0 }) {
    if (!libraryId || !items?.length) return;
    this.libraryId = libraryId;
    this.items = items;
    this.index = Math.max(0, Math.min(index, items.length - 1));
    this.#ensureDom();
    this.root.classList.remove("hidden", "lb-chrome-hidden");
    store.openModal("lightbox");
    if (window.matchMedia?.("(max-width: 768px)").matches) {
      try { window.history.pushState({ mobileLightbox: true }, ""); } catch (_) {}
    }
    window.addEventListener("keydown", this.onKeyDown);
    document.addEventListener("fullscreenchange", this.onFullscreenChange);
    document.addEventListener("webkitfullscreenchange", this.onFullscreenChange);
    document.addEventListener("MSFullscreenChange", this.onFullscreenChange);
    if (!this.unsubPending) {
      this.unsubPending = store.on("pending", () => this.#updatePendingButton());
    }
    if (!this.unsubLang) {
      this.unsubLang = store.on("lang", () => this.#renderCurrent());
    }
    this.#renderFilmstrip();
    this.#renderCurrent();
    this.#syncFullscreenChrome();
  }

  close() {
    if (!this.isOpen) return;
    if (this.isFullscreen) {
      this.#exitFullscreen();
    }
    this.#clearFsIdleTimer();
    this.#stopMedia();
    this.root.classList.add("hidden");
    this.root.classList.remove("is-fullscreen", "lb-fs-idle");
    window.removeEventListener("keydown", this.onKeyDown);
    document.removeEventListener("fullscreenchange", this.onFullscreenChange);
    document.removeEventListener("webkitfullscreenchange", this.onFullscreenChange);
    document.removeEventListener("MSFullscreenChange", this.onFullscreenChange);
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
          <button type="button" class="tool-btn lb-btn lb-fs-btn" data-lb="fullscreen">${ICON_FULLSCREEN}</button>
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
          <button type="button" class="lb-replay hidden" data-lb="replay" aria-label="Replay">${ICON_PLAY}</button>
          <button type="button" class="lb-nav lb-next" data-lb="next" aria-label="Next">›</button>

          <div class="lb-chrome" data-lb="chrome">
            <div class="lb-bar lb-tools hidden" data-lb="toolsBar">
              <button type="button" class="lb-bar-btn hidden" data-lb="toolsMute"></button>
              <button type="button" class="lb-bar-btn" data-lb="rotateLeft">${ICON_ROTATE_LEFT}</button>
              <button type="button" class="lb-bar-btn" data-lb="rotateRight">${ICON_ROTATE_RIGHT}</button>
              <span class="lb-bar-sep"></span>
              <button type="button" class="lb-bar-btn" data-lb="zoomOut">${ICON_ZOOM_OUT}</button>
              <span class="lb-zoom-text mono" data-lb="zoomText">100%</span>
              <button type="button" class="lb-bar-btn" data-lb="zoomIn">${ICON_ZOOM_IN}</button>
              <span class="lb-bar-sep"></span>
              <button type="button" class="lb-bar-text-btn" data-lb="actualSize">1:1</button>
              <button type="button" class="lb-bar-text-btn" data-lb="fit"></button>
              <span class="lb-bar-sep"></span>
              <button type="button" class="lb-bar-btn" data-lb="toolsFullscreen">${ICON_FULLSCREEN}</button>
            </div>

            <div class="lb-bar lb-transport hidden" data-lb="transportBar">
              <button type="button" class="lb-bar-btn" data-lb="playPause">${ICON_PLAY}</button>
              <button type="button" class="lb-bar-btn" data-lb="transportMute"></button>
              <input type="range" class="lb-scrub" data-lb="scrub" min="0" max="1" step="0.01" value="0" />
              <span class="lb-time mono" data-lb="time">0:00 / 0:00</span>
              <button type="button" class="lb-bar-btn" data-lb="transportFullscreen">${ICON_FULLSCREEN}</button>
            </div>
          </div>
        </div>
        <aside class="lb-props hidden" data-lb="propsPanel"></aside>
      </div>
      <div class="lb-mobile-actions" data-lb="mobileActions">
        <button type="button" class="tool-btn hidden" data-lb="mLive"></button>
        <button type="button" class="tool-btn" data-lb="mPending"></button>
        <a class="tool-btn" data-lb="mDownload" download></a>
        <button type="button" class="tool-btn" data-lb="mCopyPath"></button>
      </div>
      <div class="lb-fs-bottom" data-lb="fsBottom">
        <button type="button" class="tool-btn lb-btn lb-live-btn hidden" data-lb="fsLive"></button>
        <button type="button" class="tool-btn lb-btn" data-lb="fsProps"></button>
      </div>
      <div class="lb-filmstrip" data-lb="filmstrip"></div>
    `;
    document.body.appendChild(el);
    this.root = el;

    const q = (name) => el.querySelector(`[data-lb="${name}"]`);
    this.els = {
      close: q("close"),
      title: q("title"),
      counter: q("counter"),
      live: q("live"),
      pending: q("pending"),
      download: q("download"),
      copyPath: q("copyPath"),
      fullscreen: q("fullscreen"),
      propsToggle: q("propsToggle"),
      stage: q("stage"),
      mediaWrap: q("mediaWrap"),
      prev: q("prev"),
      next: q("next"),
      img: q("img"),
      video: q("video"),
      replay: q("replay"),
      toolsBar: q("toolsBar"),
      toolsMute: q("toolsMute"),
      rotateLeft: q("rotateLeft"),
      rotateRight: q("rotateRight"),
      zoomOut: q("zoomOut"),
      zoomText: q("zoomText"),
      zoomIn: q("zoomIn"),
      actualSize: q("actualSize"),
      fit: q("fit"),
      toolsFullscreen: q("toolsFullscreen"),
      transportBar: q("transportBar"),
      playPause: q("playPause"),
      transportMute: q("transportMute"),
      scrub: q("scrub"),
      time: q("time"),
      transportFullscreen: q("transportFullscreen"),
      propsPanel: q("propsPanel"),
      mobileActions: q("mobileActions"),
      mLive: q("mLive"),
      mPending: q("mPending"),
      mDownload: q("mDownload"),
      mCopyPath: q("mCopyPath"),
      fsBottom: q("fsBottom"),
      fsLive: q("fsLive"),
      fsProps: q("fsProps"),
      filmstrip: q("filmstrip")
    };

    this.stageLoader = createLoadingOverlay(this.els.stage, { defaultTextKey: "Loading" });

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
      navigator.clipboard?.writeText(item.relativePath).then(() => showToast(t("CopiedToast"), "ok")).catch(() => {});
    });
    this.els.mLive?.addEventListener("click", () => this.#playLiveOnce());
    this.els.mPending?.addEventListener("click", () => {
      const item = this.items[this.index];
      if (item) store.togglePending(item, this.libraryId);
    });
    this.els.mCopyPath?.addEventListener("click", () => {
      const item = this.items[this.index];
      if (!item?.relativePath) return;
      navigator.clipboard?.writeText(item.relativePath).then(() => showToast(t("CopiedToast"), "ok")).catch(() => {});
    });
    this.els.fsLive?.addEventListener("click", () => this.#playLiveOnce());
    this.els.fsProps?.addEventListener("click", () => this.#togglePropsPanel());
    this.root.addEventListener("mousemove", this.onFsPointerActivity, { passive: true });
    this.root.addEventListener("pointerdown", (e) => {
      if (this.isFullscreen && e.target?.closest?.("button, a, input, .lb-props")) {
        this.#showFsControls();
      }
    }, { passive: true });

    // Touch gestures: animated swipe left/right to navigate + 2-finger pinch to zoom + single-tap chrome toggle + double-tap zoom
    let touchStartX = 0;
    let touchStartY = 0;
    let swipeAxis = null;
    let swipeOffsetX = 0;
    let pinchStartDist = 0;
    let pinchStartScale = 1;
    let lastTapTime = 0;
    let tapTimer = null;

    const clearSwipeTimer = () => {
      if (this.swipeAnimTimer) {
        clearTimeout(this.swipeAnimTimer);
        this.swipeAnimTimer = null;
      }
    };

    this.els.stage.addEventListener("touchstart", (e) => {
      if (e.touches.length === 2) {
        swipeAxis = null;
        swipeOffsetX = 0;
        this.els.mediaWrap.classList.remove("lb-swiping", "lb-slide-anim");
        const dx = e.touches[0].clientX - e.touches[1].clientX;
        const dy = e.touches[0].clientY - e.touches[1].clientY;
        pinchStartDist = Math.hypot(dx, dy);
        pinchStartScale = this.scale || 1;
      } else if (e.touches.length === 1) {
        clearSwipeTimer();
        touchStartX = e.touches[0].clientX;
        touchStartY = e.touches[0].clientY;
        swipeAxis = null;
        swipeOffsetX = 0;
        pinchStartDist = 0;
        this.els.mediaWrap.classList.remove("lb-slide-anim");
      }
    }, { passive: true });

    this.els.stage.addEventListener("touchmove", (e) => {
      if (e.touches.length === 2 && pinchStartDist > 0) {
        const dx = e.touches[0].clientX - e.touches[1].clientX;
        const dy = e.touches[0].clientY - e.touches[1].clientY;
        const dist = Math.hypot(dx, dy);
        if (dist > 0) {
          this.scale = Math.max(MIN_SCALE, Math.min(MAX_SCALE, pinchStartScale * (dist / pinchStartDist)));
          this.#applyTransform();
        }
        return;
      }
      if (e.touches.length === 1 && (this.scale || 1) <= 1.05 && !e.target?.closest?.("input[type='range']")) {
        const dx = e.touches[0].clientX - touchStartX;
        const dy = e.touches[0].clientY - touchStartY;
        if (!swipeAxis && Math.hypot(dx, dy) > 8) {
          swipeAxis = Math.abs(dx) > Math.abs(dy) * 1.15 ? "x" : "y";
        }
        if (swipeAxis === "x") {
          const atEdge = (dx > 0 && this.index <= 0) || (dx < 0 && this.index >= this.items.length - 1);
          swipeOffsetX = atEdge ? dx * 0.35 : dx;
          this.els.mediaWrap.classList.add("lb-swiping");
          this.els.mediaWrap.style.transform = `translate3d(${swipeOffsetX}px, 0, 0) scale(${this.scale}) rotate(${this.rotation}deg)`;
        }
      }
    }, { passive: true });

    const finishSwipe = (e, cancelled = false) => {
      if (pinchStartDist > 0) {
        if (e.touches.length < 2) pinchStartDist = 0;
        return;
      }
      if (swipeAxis === "x") {
        const mw = this.els.mediaWrap;
        const stageW = this.els.stage.clientWidth || window.innerWidth || 390;
        const threshold = Math.max(44, Math.min(72, stageW * 0.16));
        const rawDx = cancelled ? 0 : (e.changedTouches?.[0]?.clientX ?? touchStartX) - touchStartX;
        const dir = rawDx < 0 ? 1 : -1;
        const nextIdx = this.index + dir;
        const canSwitch = !cancelled && Math.abs(rawDx) >= threshold && nextIdx >= 0 && nextIdx < this.items.length;

        mw.classList.remove("lb-swiping");
        mw.classList.add("lb-slide-anim");
        swipeAxis = null;
        swipeOffsetX = 0;

        if (canSwitch) {
          mw.style.transform = `translate3d(${dir > 0 ? -stageW : stageW}px, 0, 0)`;
          mw.style.opacity = "0.25";
          clearSwipeTimer();
          this.swipeAnimTimer = setTimeout(() => {
            this.swipeAnimTimer = null;
            this.index = nextIdx;
            this.#renderCurrent();
            mw.classList.remove("lb-slide-anim");
            mw.classList.add("lb-swiping");
            mw.style.transform = `translate3d(${dir > 0 ? stageW * 0.38 : -stageW * 0.38}px, 0, 0)`;
            mw.style.opacity = "0.35";
            void mw.offsetWidth;
            mw.classList.remove("lb-swiping");
            mw.classList.add("lb-slide-anim");
            mw.style.transform = "translate3d(0, 0, 0)";
            mw.style.opacity = "1";
            this.swipeAnimTimer = setTimeout(() => {
              this.swipeAnimTimer = null;
              mw.classList.remove("lb-slide-anim");
              mw.style.opacity = "";
              this.#applyTransform();
            }, 230);
          }, 180);
        } else {
          mw.style.transform = `translate3d(0, 0, 0) scale(${this.scale}) rotate(${this.rotation}deg)`;
          clearSwipeTimer();
          this.swipeAnimTimer = setTimeout(() => {
            this.swipeAnimTimer = null;
            mw.classList.remove("lb-slide-anim");
            this.#applyTransform();
          }, 230);
        }
        return;
      }

      if (!cancelled && e.changedTouches.length === 1) {
        const dx = e.changedTouches[0].clientX - touchStartX;
        const dy = e.changedTouches[0].clientY - touchStartY;
        if (Math.abs(dx) < 12 && Math.abs(dy) < 12 && !e.target?.closest?.("button, a, input")) {
          const now = Date.now();
          if (now - lastTapTime < 280) {
            if (tapTimer) { clearTimeout(tapTimer); tapTimer = null; }
            lastTapTime = 0;
            this.#setScale(this.scale > 1.2 ? 1 : 2.2);
          } else {
            lastTapTime = now;
            tapTimer = setTimeout(() => {
              if (this.isFullscreen) {
                if (this.root?.classList.contains("lb-fs-idle")) {
                  this.#showFsControls();
                } else {
                  this.#hideFsControlsNow();
                }
              } else {
                this.root?.classList.toggle("lb-chrome-hidden");
              }
              tapTimer = null;
            }, 260);
          }
        }
      }
    };

    this.els.stage.addEventListener("touchend", (e) => finishSwipe(e, false), { passive: true });
    this.els.stage.addEventListener("touchcancel", (e) => finishSwipe(e, true), { passive: true });
    this.els.propsToggle.addEventListener("click", () => this.#togglePropsPanel());

    // Live Photo replay button (click or hover to play once)
    this.els.live.addEventListener("click", () => this.#playLiveOnce());
    this.els.live.addEventListener("pointerenter", (e) => {
      if (e.pointerType === "mouse" && !this.livePlaying) this.#playLiveOnce();
    });

    // Floating toolbar: Still/Live tools
    this.els.toolsMute.addEventListener("click", () => this.#toggleMute());
    this.els.rotateLeft.addEventListener("click", () => {
      this.rotation = (this.rotation - 90) % 360;
      this.#applyTransform();
    });
    this.els.rotateRight.addEventListener("click", () => {
      this.rotation = (this.rotation + 90) % 360;
      this.#applyTransform();
    });
    this.els.zoomOut.addEventListener("click", () => this.#setScale(this.scale / ZOOM_STEP));
    this.els.zoomIn.addEventListener("click", () => this.#setScale(this.scale * ZOOM_STEP));
    this.els.actualSize.addEventListener("click", () => this.#zoomActualPixels());
    this.els.fit.addEventListener("click", () => this.#resetTransform());
    this.els.fullscreen.addEventListener("click", () => this.#toggleFullscreen());
    this.els.toolsFullscreen.addEventListener("click", () => this.#toggleFullscreen());
    this.els.transportFullscreen.addEventListener("click", () => this.#toggleFullscreen());

    // Wheel zoom & drag-to-pan on stage (Still / Live modes)
    this.els.stage.addEventListener(
      "wheel",
      (e) => {
        if (this.mode === "video") return;
        e.preventDefault();
        const factor = e.deltaY < 0 ? ZOOM_STEP : 1 / ZOOM_STEP;
        this.#setScale(this.scale * factor);
      },
      { passive: false }
    );
    this.els.mediaWrap.addEventListener("pointerdown", (e) => {
      if (this.mode === "video" || this.scale <= 1.01 || e.button !== 0) return;
      this.panning = true;
      this.panStartX = e.clientX;
      this.panStartY = e.clientY;
      this.panOriginX = this.panX;
      this.panOriginY = this.panY;
      this.els.mediaWrap.setPointerCapture?.(e.pointerId);
    });
    this.els.mediaWrap.addEventListener("pointermove", (e) => {
      if (!this.panning) return;
      this.panX = this.panOriginX + (e.clientX - this.panStartX);
      this.panY = this.panOriginY + (e.clientY - this.panStartY);
      this.#applyTransform();
    });
    const endPan = () => {
      this.panning = false;
    };
    this.els.mediaWrap.addEventListener("pointerup", endPan);
    this.els.mediaWrap.addEventListener("pointercancel", endPan);

    // Floating toolbar: Video transport & Replay
    this.els.playPause.addEventListener("click", () => this.#toggleVideoPlayPause());
    this.els.transportMute.addEventListener("click", () => this.#toggleMute());
    this.els.replay.addEventListener("click", () => this.#replayCurrent());

    this.els.scrub.addEventListener("pointerdown", () => {
      this.scrubbing = true;
    });
    this.els.scrub.addEventListener("input", () => {
      const v = this.els.video;
      const val = Number(this.els.scrub.value);
      if (Number.isFinite(val)) {
        v.currentTime = val;
        this.#syncTimeReadout();
      }
    });
    const finishScrub = () => {
      this.scrubbing = false;
      if (this.isFullscreen) this.#scheduleFsAutoHide();
    };
    this.els.scrub.addEventListener("pointerup", finishScrub);
    this.els.scrub.addEventListener("change", finishScrub);

    // Video lifecycle events
    const v = this.els.video;
    v.addEventListener("loadedmetadata", () => {
      if (this.mode === "video") {
        this.els.scrub.max = String(Number.isFinite(v.duration) && v.duration > 0 ? v.duration : 1);
        this.#syncTimeReadout();
      }
    });
    v.addEventListener("timeupdate", () => {
      if (this.mode === "video" && !this.scrubbing) {
        this.els.scrub.value = String(v.currentTime || 0);
        this.#syncTimeReadout();
      }
    });
    v.addEventListener("play", () => {
      if (this.mode === "video") {
        this.els.playPause.innerHTML = ICON_PAUSE;
        this.els.replay.classList.add("hidden");
        if (this.isFullscreen) this.#scheduleFsAutoHide();
      }
    });
    v.addEventListener("pause", () => {
      if (this.mode === "video") {
        this.els.playPause.innerHTML = ICON_PLAY;
        if (this.isFullscreen) this.#showFsControls(false);
      }
    });
    v.addEventListener("ended", () => {
      if (this.mode === "video") {
        this.els.playPause.innerHTML = ICON_PLAY;
        this.els.replay.classList.remove("hidden");
        if (this.isFullscreen) this.#showFsControls(false);
      } else if (this.mode === "live") {
        this.#stopLivePlayback();
      }
    });
    v.addEventListener("webkitbeginfullscreen", () => {
      this.nativeVideoFullscreen = true;
      this.#handleFullscreenChange();
    });
    v.addEventListener("webkitendfullscreen", () => {
      this.nativeVideoFullscreen = false;
      this.#handleFullscreenChange();
    });
  }

  #toggleFullscreen() {
    if (!this.root) return;
    if (this.isFullscreen) {
      this.#exitFullscreen();
      return;
    }

    const v = this.els?.video;
    const isVideoActive = this.mode === "video" || (this.mode === "live" && this.livePlaying);

    if (supportsElementFullscreen(this.root)) {
      requestElementFullscreen(this.root).catch(() => {
        if (isVideoActive && typeof v?.webkitEnterFullscreen === "function") {
          try {
            v.webkitEnterFullscreen();
            return;
          } catch (_) {}
        }
        this.pseudoFullscreen = true;
        this.#handleFullscreenChange();
      });
      return;
    }

    if (isVideoActive && typeof v?.webkitEnterFullscreen === "function") {
      try {
        v.webkitEnterFullscreen();
        return;
      } catch (_) {}
    }

    this.pseudoFullscreen = true;
    this.#handleFullscreenChange();
  }

  #exitFullscreen() {
    this.pseudoFullscreen = false;
    if (getFullscreenElement()) {
      exitDocumentFullscreen().catch(() => {});
    }
    if (this.nativeVideoFullscreen && typeof this.els?.video?.webkitExitFullscreen === "function") {
      try {
        this.els.video.webkitExitFullscreen();
      } catch (_) {}
    }
    this.nativeVideoFullscreen = false;
    this.#handleFullscreenChange();
  }

  #togglePropsPanel(forceState) {
    this.propsOpen = typeof forceState === "boolean" ? forceState : !this.propsOpen;
    this.els.propsPanel.classList.toggle("hidden", !this.propsOpen);
    this.els.propsToggle.classList.toggle("active", this.propsOpen);
    this.els.fsProps?.classList.toggle("active", this.propsOpen);
    if (this.propsOpen) {
      this.#loadProps();
      if (this.isFullscreen) this.#showFsControls(false);
    } else if (this.isFullscreen) {
      this.#scheduleFsAutoHide();
    }
  }

  #clearFsIdleTimer() {
    if (this.fsIdleTimer) {
      clearTimeout(this.fsIdleTimer);
      this.fsIdleTimer = null;
    }
  }

  #canAutoHideFsControls() {
    if (!this.isFullscreen) return false;
    if (this.propsOpen || this.scrubbing) return false;
    if (this.mode === "video" && this.els?.video?.paused) return false;
    return true;
  }

  #scheduleFsAutoHide() {
    this.#clearFsIdleTimer();
    if (!this.#canAutoHideFsControls()) return;
    this.fsIdleTimer = setTimeout(() => {
      this.fsIdleTimer = null;
      if (this.#canAutoHideFsControls()) {
        this.root?.classList.add("lb-fs-idle");
      }
    }, FS_IDLE_MS);
  }

  #showFsControls(autoHide = true) {
    if (!this.root) return;
    this.root.classList.remove("lb-fs-idle");
    if (autoHide) {
      this.#scheduleFsAutoHide();
    } else {
      this.#clearFsIdleTimer();
    }
  }

  #hideFsControlsNow() {
    if (!this.isFullscreen) return;
    this.#clearFsIdleTimer();
    if (this.#canAutoHideFsControls()) {
      this.root?.classList.add("lb-fs-idle");
    }
  }

  #handleFsPointerActivity(e) {
    if (!this.isFullscreen) return;
    if (e.pointerType && e.pointerType !== "mouse") return;
    this.#showFsControls(true);
  }

  #handleFullscreenChange() {
    if (!this.root || !this.els) return;
    const active = this.isFullscreen;
    this.root.classList.toggle("is-fullscreen", active);
    this.root.classList.remove("lb-fs-idle");
    if (active) {
      this.root.classList.remove("lb-chrome-hidden");
      this.#scheduleFsAutoHide();
    } else {
      this.#clearFsIdleTimer();
    }
    this.#syncFullscreenChrome();
    if (this.mode !== "video") {
      this.#resetTransform();
    }
  }

  #syncFullscreenChrome() {
    if (!this.els) return;
    const active = this.isFullscreen;
    const html = active ? ICON_FULLSCREEN_EXIT : ICON_FULLSCREEN;
    const tip = active ? t("PlayerExitFullscreen") : t("PlayerFullscreen");
    for (const btn of [this.els.fullscreen, this.els.toolsFullscreen, this.els.transportFullscreen]) {
      if (!btn) continue;
      btn.innerHTML = html;
      btn.title = tip;
      btn.setAttribute("aria-label", tip);
      btn.setAttribute("aria-pressed", active ? "true" : "false");
      btn.classList.toggle("active", active);
    }
  }

  #resetTransform() {
    this.scale = 1;
    this.rotation = 0;
    this.panX = 0;
    this.panY = 0;
    this.panning = false;
    if (this.els?.mediaWrap) {
      this.els.mediaWrap.classList.remove("lb-swiping", "lb-slide-anim");
      this.els.mediaWrap.style.opacity = "";
    }
    this.#applyTransform();
  }

  #setScale(next) {
    this.scale = Math.max(MIN_SCALE, Math.min(MAX_SCALE, next));
    if (this.scale <= 1.01) {
      this.panX = 0;
      this.panY = 0;
    }
    this.#applyTransform();
  }

  #zoomBy(factor) {
    this.#setScale(this.scale * factor);
  }

  #zoomActualPixels() {
    const img = this.els.img;
    if (!img || !img.naturalWidth || !img.clientWidth) {
      this.#setScale(1);
      return;
    }
    this.panX = 0;
    this.panY = 0;
    this.#setScale(img.naturalWidth / img.clientWidth);
  }

  #applyTransform() {
    if (!this.els) return;
    this.els.mediaWrap.style.transform = `translate(${this.panX}px, ${this.panY}px) scale(${this.scale}) rotate(${this.rotation}deg)`;
    this.els.mediaWrap.style.cursor = this.mode !== "video" && this.scale > 1.01 ? "grab" : "";
    this.els.zoomText.textContent = `${Math.round(this.scale * 100)}%`;
  }

  #applyMuteChrome() {
    if (!this.els) return;
    const icon = this.previewMuted ? ICON_MUTED : ICON_UNMUTED;
    const tip = this.previewMuted ? t("PlayerUnmute") : t("PlayerMute");
    for (const btn of [this.els.toolsMute, this.els.transportMute]) {
      btn.innerHTML = icon;
      btn.title = tip;
      btn.setAttribute("aria-label", tip);
    }
    this.els.video.muted = this.previewMuted;
  }

  #toggleMute() {
    this.previewMuted = !this.previewMuted;
    saveMuted(this.previewMuted);
    this.#applyMuteChrome();
  }

  #toggleVideoPlayPause() {
    if (this.mode !== "video") return;
    const v = this.els.video;
    if (v.ended) {
      this.#replayCurrent();
    } else if (v.paused) {
      v.play().catch(() => {});
    } else {
      v.pause();
    }
  }

  #replayCurrent() {
    if (this.mode === "video") {
      const v = this.els.video;
      v.currentTime = 0;
      v.muted = this.previewMuted;
      this.els.replay.classList.add("hidden");
      v.play().catch(() => {});
    } else if (this.mode === "live") {
      this.#playLiveOnce();
    }
  }

  #syncTimeReadout() {
    const v = this.els.video;
    this.els.time.textContent = `${formatClock(v.currentTime)} / ${formatClock(v.duration)}`;
  }

  #stopMedia() {
    this.livePlaying = false;
    if (this.cleanupVideo) {
      this.cleanupVideo();
      this.cleanupVideo = null;
    }
    if (this.cleanupStageLoad) {
      this.cleanupStageLoad();
      this.cleanupStageLoad = null;
    }
    this.stageLoader?.hide();
    const v = this.els.video;
    v.pause();
    v.removeAttribute("src");
    v.removeAttribute("poster");
    v.load();
    v.classList.add("hidden");
    v.classList.remove("is-live-overlay");
    this.els.replay.classList.add("hidden");
    this.els.live.classList.remove("active");
  }

  #playLiveOnce() {
    const item = this.items[this.index];
    if (!item?.isLivePhoto || !item.liveVideo?.streamUrl) return;
    this.livePlaying = true;
    const v = this.els.video;
    v.controls = false;
    v.loop = false;
    v.muted = this.previewMuted;
    v.preload = "auto";
    v.classList.remove("hidden");
    v.classList.add("is-live-overlay");
    this.els.live.classList.add("active");
    if (this.cleanupVideo) this.cleanupVideo();
    this.cleanupVideo = bindVideoCompatFallback(v, item.liveVideo.streamUrl);
    v.currentTime = 0;
    v.play().catch(() => {
      // Fallback: if browser blocks unmuted autoplay, retry muted once.
      if (!v.muted) {
        v.muted = true;
        v.play().catch(() => this.#stopLivePlayback());
      }
    });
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
    this.#resetTransform();

    this.els.close.textContent = t("BtnBack");
    this.els.title.textContent = item.fileName || item.relativePath;
    this.els.counter.textContent = `${this.index + 1} / ${this.items.length}`;
    const itemRootId = item.rootId || this.libraryId;
    this.els.download.textContent = t("BtnDownloadOriginal");
    this.els.download.href = libraryApi.fileUrl(itemRootId, item.relativePath);
    this.els.download.setAttribute("download", item.fileName || "");
    this.els.copyPath.textContent = t("BtnCopyPath");
    if (this.els.mDownload) {
      this.els.mDownload.textContent = t("BtnDownloadOriginal");
      this.els.mDownload.href = this.els.download.href;
      this.els.mDownload.setAttribute("download", item.fileName || "");
    }
    if (this.els.mCopyPath) {
      this.els.mCopyPath.textContent = t("BtnCopyPath");
    }
    this.els.propsToggle.textContent = t("PropHeader");
    this.els.propsToggle.classList.toggle("active", this.propsOpen);
    if (this.els.fsProps) {
      this.els.fsProps.textContent = t("PropHeader");
      this.els.fsProps.classList.toggle("active", this.propsOpen);
    }
    this.els.propsPanel.classList.toggle("hidden", !this.propsOpen);

    // Localize WPF-aligned bottom toolbar tooltips & labels
    this.els.prev.title = t("PlayerPrevPhoto");
    this.els.next.title = t("PlayerNextPhoto");
    this.els.replay.title = t("PlayerReplay");
    this.els.rotateLeft.title = t("PlayerRotateLeft");
    this.els.rotateRight.title = t("PlayerRotateRight");
    this.els.zoomOut.title = t("PlayerZoomOut");
    this.els.zoomIn.title = t("PlayerZoomIn");
    this.els.actualSize.title = t("PlayerActualPixels");
    this.els.fit.textContent = t("PlayerFit");
    this.els.fit.title = t("PlayerFitTip");
    this.els.playPause.title = t("PlayerPlayPause");

    this.els.prev.disabled = this.index <= 0;
    this.els.next.disabled = this.index >= this.items.length - 1;

    const isVideo = item.mediaType === "video";
    const isLive = !isVideo && Boolean(item.isLivePhoto && item.liveVideo?.streamUrl);
    this.mode = isVideo ? "video" : isLive ? "live" : "still";

    this.els.live.classList.toggle("hidden", !isLive);
    this.els.live.textContent = t("BadgeLive");
    if (this.els.mLive) {
      this.els.mLive.classList.toggle("hidden", !isLive);
      this.els.mLive.textContent = t("BadgeLive");
    }
    if (this.els.fsLive) {
      this.els.fsLive.classList.toggle("hidden", !isLive);
      this.els.fsLive.textContent = t("BadgeLive");
    }
    this.els.fsBottom?.classList.toggle("hidden", isVideo);
    this.els.toolsBar.classList.toggle("hidden", isVideo);
    this.els.toolsMute.classList.toggle("hidden", !isLive);
    this.els.transportBar.classList.toggle("hidden", !isVideo);

    this.#applyMuteChrome();
    this.#syncFullscreenChrome();
    this.#updatePendingButton();

    if (isVideo) {
      this.els.img.classList.add("hidden");
      const v = this.els.video;
      v.classList.remove("hidden", "is-live-overlay");
      v.controls = false;
      v.loop = false;
      v.muted = this.previewMuted;
      v.preload = "auto";
      const itemRootId = item.rootId || this.libraryId;
      v.poster = libraryApi.thumbUrl(itemRootId, item.relativePath, "lg");
      this.els.scrub.value = "0";
      this.els.scrub.max = "1";
      this.els.time.textContent = "0:00 / 0:00";
      this.els.playPause.innerHTML = ICON_PAUSE;
      this.stageLoader?.show(t("Loading"));
      const onVideoReady = () => {
        this.stageLoader?.hide();
      };
      v.addEventListener("canplay", onVideoReady, { once: true });
      v.addEventListener("error", onVideoReady, { once: true });
      this.cleanupStageLoad = () => {
        v.removeEventListener("canplay", onVideoReady);
        v.removeEventListener("error", onVideoReady);
      };
      this.cleanupVideo = bindVideoCompatFallback(v, libraryApi.streamUrl(itemRootId, item.relativePath));
      v.play().catch(() => {
        if (!v.muted) {
          v.muted = true;
          v.play().catch(() => {
            this.els.playPause.innerHTML = ICON_PLAY;
          });
        } else {
          this.els.playPause.innerHTML = ICON_PLAY;
        }
      });
    } else {
      const img = this.els.img;
      img.classList.remove("hidden");
      img.alt = "";
      const isHeic = HEIC_RE.test(item.relativePath);
      const itemRootId = item.rootId || this.libraryId;
      const primarySrc = isHeic
        ? libraryApi.thumbUrl(itemRootId, item.relativePath, "xl")
        : libraryApi.fileUrl(itemRootId, item.relativePath);
      this.stageLoader?.show(t("Loading"));
      img.onload = () => {
        this.stageLoader?.hide();
      };
      img.onerror = () => {
        if (!isHeic && img.src !== libraryApi.thumbUrl(itemRootId, item.relativePath, "xl")) {
          img.src = libraryApi.thumbUrl(itemRootId, item.relativePath, "xl");
          return;
        }
        this.stageLoader?.hide();
        if (isHeic && store.settings?.capabilities && store.settings.capabilities.libheif === false) {
          img.alt = t("DecoderMissingLibHeif");
        }
      };
      img.src = primarySrc;
      if (img.complete && img.naturalWidth > 0) {
        this.stageLoader?.hide();
      }

      if (isLive) {
        this.#playLiveOnce();
      }
    }

    this.#syncFilmstripActive();
    if (this.propsOpen) this.#loadProps();
  }

  #updatePendingButton() {
    const item = this.items[this.index];
    if (!item || !this.els) return;
    const inPending = store.isPending(item);
    const label = inPending ? t("PendingBadgeText") : t("BtnAddPending");
    this.els.pending.classList.toggle("primary", inPending);
    this.els.pending.textContent = label;
    if (this.els.mPending) {
      this.els.mPending.classList.toggle("primary", inPending);
      this.els.mPending.textContent = label;
    }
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
      img.src = item.isOffline ? "" : libraryApi.thumbUrl(item.rootId || this.libraryId, item.relativePath, "sm");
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
    const itemRootId = item.rootId || this.libraryId;
    const cacheKey = `${itemRootId}:${item.relativePath}`;
    let meta = this.propsCache.get(cacheKey);
    if (!meta) {
      const cancelInline = scheduleInlineLoading(this.els.propsPanel, t("Loading"));
      try {
        meta = await libraryApi.getItem(itemRootId, item.relativePath);
        this.propsCache.set(cacheKey, meta);
      } catch (_) {
        meta = item;
      } finally {
        cancelInline();
      }
    }
    if (this.items[this.index]?.relativePath !== item.relativePath) return;

    const rows = [
      [t("ColDetailFileName"), meta.fileName || item.fileName],
      [t("SortByCaptured"), meta.capturedAt ? new Date(meta.capturedAt).toLocaleString() : t("Undated")],
      [t("ColDetailSize"), meta.sizeText || item.sizeText || "—"],
      [t("PropPath"), meta.relativePath || item.relativePath],
      [t("ColDetailStatus"), meta.isOffline ? t("StatusOffline") : t("StatusOnline")]
    ];

    const cam = [meta.cameraMake, meta.cameraModel].filter(Boolean).join(" ") || item.cameraModel || item.deviceName;
    if (cam) rows.push([t("PropCamera"), cam]);
    if (meta.gpsLatitude != null && meta.gpsLongitude != null) {
      rows.push([t("PropCoords"), `${Number(meta.gpsLatitude).toFixed(5)}, ${Number(meta.gpsLongitude).toFixed(5)}`]);
    } else if (item.gpsCoordinates) {
      rows.push([t("PropCoords"), item.gpsCoordinates]);
    }

    const panel = this.els.propsPanel;
    panel.innerHTML = `<div class="lb-props-head"><span>${escapeHtml(t("PropHeader"))}</span><button type="button" class="lb-props-close" data-lb="propsClose" aria-label="${escapeHtml(t("BtnClose") || "Close")}">×</button></div>`;
    panel.querySelector('[data-lb="propsClose"]')?.addEventListener("click", () => this.#togglePropsPanel(false));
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
      if (this.isFullscreen) {
        this.#exitFullscreen();
      } else {
        this.close();
      }
    } else if ((e.key === "f" || e.key === "F") && !e.ctrlKey && !e.metaKey && !e.altKey) {
      e.preventDefault();
      this.#toggleFullscreen();
    } else if (e.key === "ArrowLeft") {
      e.preventDefault();
      this.go(-1);
    } else if (e.key === "ArrowRight") {
      e.preventDefault();
      this.go(1);
    } else if (e.key === " " && (this.mode === "video" || this.mode === "live")) {
      e.preventDefault();
      if (this.mode === "video") this.#toggleVideoPlayPause();
      else this.#playLiveOnce();
    } else if (e.key === "m" || e.key === "M") {
      if (this.mode === "video" || this.mode === "live") {
        e.preventDefault();
        this.#toggleMute();
      }
    } else if (this.mode !== "video" && (e.key === "+" || e.key === "=")) {
      e.preventDefault();
      this.#zoomBy(1.25);
    } else if (this.mode !== "video" && e.key === "-") {
      e.preventDefault();
      this.#zoomBy(0.8);
    } else if (this.mode !== "video" && e.key === "0") {
      e.preventDefault();
      this.#setScale(1);
    } else if (this.mode !== "video" && e.key === "1") {
      e.preventDefault();
      this.#zoomActualPixels();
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
