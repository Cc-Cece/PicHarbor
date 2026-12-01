(function () {
  const SUPPORTED = ["zh-CN", "en-US", "zh-HK"];
  const STORAGE_KEY = "picharbor-lang";
  const cache = {};
  let currentLang = "en-US";
  let dict = {};

  function detectDefaultLocale() {
    try {
      const saved = localStorage.getItem(STORAGE_KEY);
      if (saved && SUPPORTED.includes(saved)) return saved;
    } catch (_) {}

    const nav = (navigator.language || "en-US").toLowerCase();
    if (nav.startsWith("zh-hk") || nav.startsWith("zh-tw") || nav.startsWith("zh-mo") || nav.startsWith("yue")) {
      return "zh-HK";
    }
    if (nav.startsWith("zh")) {
      return "zh-CN";
    }
    return "en-US";
  }

  async function loadLocale(lang) {
    const target = SUPPORTED.includes(lang) ? lang : "en-US";
    if (!cache[target]) {
      const resp = await fetch(`/locales/${target}.json`, { credentials: "same-origin" });
      if (!resp.ok) throw new Error(`Failed to load locale ${target}`);
      cache[target] = await resp.json();
    }
    currentLang = target;
    dict = cache[target];
    document.documentElement.lang = target;
    try {
      localStorage.setItem(STORAGE_KEY, target);
    } catch (_) {}
    applyDom();
    return target;
  }

  function t(key, ...args) {
    let val = dict[key];
    if (val === undefined) val = key;
    if (args.length > 0 && typeof val === "string") {
      val = val.replace(/\{(\d+)\}/g, (_, i) => (args[Number(i)] !== undefined ? String(args[Number(i)]) : ""));
    }
    return val;
  }

  function tError(code) {
    const errors = dict.errors || {};
    return errors[code] || errors.UNKNOWN || code || "Error";
  }

  function applyDom(root = document) {
    root.querySelectorAll("[data-i18n]").forEach((el) => {
      el.textContent = t(el.getAttribute("data-i18n"));
    });
    root.querySelectorAll("[data-i18n-placeholder]").forEach((el) => {
      el.setAttribute("placeholder", t(el.getAttribute("data-i18n-placeholder")));
    });
    root.querySelectorAll("[data-i18n-title]").forEach((el) => {
      el.setAttribute("title", t(el.getAttribute("data-i18n-title")));
    });
  }

  window.PicHarborI18n = {
    SUPPORTED,
    detectDefaultLocale,
    loadLocale,
    getLocale: () => currentLang,
    t,
    tError,
    applyDom
  };
})();
