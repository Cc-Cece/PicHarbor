import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, "..", "..");
const wwwroot = path.join(repoRoot, "src", "PicHarbor.Server", "wwwroot");

/**
 * Minimal browser DOM shim sufficient to execute the real PicHarbor Web UI
 * `modules-panel.js` + `i18n.js` + `api.js` end-to-end inside Node.js without a browser binary.
 */
class MiniElement {
  constructor(tagName = "div") {
    this.tagName = tagName.toUpperCase();
    this.children = [];
    this.parentNode = null;
    this.attributes = new Map();
    this.dataset = new Proxy({}, {
      set: (target, prop, value) => {
        target[prop] = String(value);
        const attrName = "data-" + String(prop).replace(/[A-Z]/g, (m) => "-" + m.toLowerCase());
        this.attributes.set(attrName, String(value));
        return true;
      },
      get: (target, prop) => target[prop]
    });
    this.listeners = new Map();
    this.style = {};
    this._className = "";
    this._textContent = "";
    this._innerHTML = "";
    this.id = "";
    this.type = "";
    this.value = "";
    this.checked = false;
    this.disabled = false;
    this.required = false;
    this.selected = false;
    this.files = [];
    this.classList = {
      add: (...cls) => {
        const set = new Set(this._className.split(/\s+/).filter(Boolean));
        for (const c of cls) set.add(c);
        this._className = Array.from(set).join(" ");
      },
      remove: (...cls) => {
        const set = new Set(this._className.split(/\s+/).filter(Boolean));
        for (const c of cls) set.delete(c);
        this._className = Array.from(set).join(" ");
      },
      toggle: (c, force) => {
        const has = this.classList.contains(c);
        const want = force === undefined ? !has : Boolean(force);
        if (want) this.classList.add(c);
        else this.classList.remove(c);
        return want;
      },
      contains: (c) => this._className.split(/\s+/).includes(c)
    };
  }

  get className() { return this._className; }
  set className(v) { this._className = String(v || ""); }

  get textContent() {
    if (this.children.length === 0) return this._textContent;
    return this._textContent + this.children.map((c) => c.textContent).join("");
  }
  set textContent(v) {
    this.children = [];
    this._innerHTML = "";
    this._textContent = String(v ?? "");
  }

  get innerHTML() { return this._innerHTML; }
  set innerHTML(html) {
    this._innerHTML = String(html ?? "");
    this._textContent = "";
    this.children = [];
    if (this._innerHTML.trim()) {
      parseMiniHtmlInto(this, this._innerHTML);
    }
  }

  appendChild(child) {
    child.parentNode = this;
    this.children.push(child);
    return child;
  }

  append(...nodes) {
    for (const n of nodes) {
      if (typeof n === "string") {
        const span = new MiniElement("span");
        span.textContent = n;
        this.appendChild(span);
      } else if (n) {
        this.appendChild(n);
      }
    }
  }

  remove() {
    if (!this.parentNode) return;
    this.parentNode.children = this.parentNode.children.filter((c) => c !== this);
    this.parentNode = null;
  }

  setAttribute(k, v) {
    this.attributes.set(k, String(v));
    if (k === "id") this.id = String(v);
    if (k === "class") this._className = String(v);
    if (k === "type") this.type = String(v);
    if (k === "value") this.value = String(v);
    if (k.startsWith("data-")) {
      const camel = k.slice(5).replace(/-([a-z])/g, (_, ch) => ch.toUpperCase());
      this.dataset[camel] = String(v);
    }
  }

  getAttribute(k) {
    if (k === "id") return this.id || null;
    return this.attributes.has(k) ? this.attributes.get(k) : null;
  }

  addEventListener(type, fn) {
    if (!this.listeners.has(type)) this.listeners.set(type, []);
    this.listeners.get(type).push(fn);
  }

  dispatchEvent(ev) {
    const list = this.listeners.get(ev.type) || [];
    for (const fn of list) fn(ev);
  }

  click() {
    if (this.disabled) return;
    this.dispatchEvent({ type: "click", target: this, preventDefault() {} });
  }

  querySelectorAll(sel) {
    const out = [];
    const walk = (node) => {
      for (const child of node.children) {
        if (matchesSimpleSelector(child, sel)) out.push(child);
        walk(child);
      }
    };
    walk(this);
    return out;
  }

  querySelector(sel) {
    return this.querySelectorAll(sel)[0] || null;
  }
}

function matchesSimpleSelector(el, sel) {
  if (sel.startsWith("#")) return el.id === sel.slice(1);
  if (sel.startsWith(".")) return el.classList.contains(sel.slice(1));
  const attrEq = sel.match(/^\[([a-zA-Z0-9_-]+)="([^"]*)"\]$/);
  if (attrEq) return el.getAttribute(attrEq[1]) === attrEq[2];
  const attrOnly = sel.match(/^\[([a-zA-Z0-9_-]+)\]$/);
  if (attrOnly) return el.attributes.has(attrOnly[1]);
  const tagAttr = sel.match(/^([a-zA-Z0-9]+)\[([a-zA-Z0-9_-]+)="([^"]*)"\]$/);
  if (tagAttr) return el.tagName === tagAttr[1].toUpperCase() && el.getAttribute(tagAttr[2]) === tagAttr[3];
  return el.tagName === sel.toUpperCase();
}

function parseMiniHtmlInto(parent, html) {
  const stack = [parent];
  const tokenRe = /<(\/?)([a-zA-Z0-9-]+)([^>]*?)(\/?)>|([^<]+)/g;
  const voidTags = new Set(["input", "br", "hr", "img", "meta", "link"]);
  let m;
  while ((m = tokenRe.exec(html)) !== null) {
    const [, closing, tag, rawAttrs, selfClose, text] = m;
    const top = stack[stack.length - 1];
    if (text !== undefined) {
      const cleaned = text.replace(/\s+/g, " ");
      if (cleaned.trim()) {
        top._textContent += (top._textContent ? " " : "") + cleaned.trim();
      }
      continue;
    }
    const lowerTag = tag.toLowerCase();
    if (closing) {
      if (stack.length > 1) stack.pop();
      continue;
    }
    const el = new MiniElement(lowerTag);
    const attrRe = /([a-zA-Z0-9_-]+)(?:="([^"]*)")?/g;
    let am;
    while ((am = attrRe.exec(rawAttrs)) !== null) {
      el.setAttribute(am[1], am[2] ?? "");
    }
    top.appendChild(el);
    if (!selfClose && !voidTags.has(lowerTag)) {
      stack.push(el);
    }
  }
}

test("Web UI modules-panel.js renders list, all 5 states, enable/disable, settings form & 3-language i18n", async () => {
  const rootEl = new MiniElement("div");
  const modulesContainer = new MiniElement("div");
  modulesContainer.id = "settingsModulesContainer";
  const toastHost = new MiniElement("div");
  toastHost.id = "toastHost";
  const modalHost = new MiniElement("div");
  modalHost.id = "modalHost";
  rootEl.append(modulesContainer, toastHost, modalHost);

  const sampleManifest = JSON.parse(
    fs.readFileSync(path.join(repoRoot, "samples", "modules", "picharbor.sample.echo", "module.json"), "utf8")
  );

  // Stateful mock backend mirroring PicHarbor.Server ModuleEndpoints contract
  const stateById = new Map([
    [
      sampleManifest.id,
      {
        id: sampleManifest.id,
        name: sampleManifest.name,
        nameKey: sampleManifest.nameKey,
        description: sampleManifest.description,
        descriptionKey: sampleManifest.descriptionKey,
        version: sampleManifest.version,
        author: sampleManifest.author,
        trustTier: sampleManifest.trustTier,
        signatureKeyId: "picharbor-2026",
        minHostApiVersion: sampleManifest.minHostApiVersion,
        executionKind: sampleManifest.execution.kind,
        supportedLayers: sampleManifest.execution.supportedLayers,
        state: "NotEnabled",
        enabled: false,
        declaredCapabilities: sampleManifest.capabilities,
        grantedCapabilities: [],
        declaredCommands: sampleManifest.contributions.commands,
        registeredCommands: [],
        subscribedEvents: [],
        settingsSchema: sampleManifest.contributions.settings,
        settings: { greeting: "Hello from PicHarbor", repeatCount: 1, uppercase: false, format: "plain" },
        i18n: sampleManifest.i18n,
        reportedStatus: null,
        processId: null,
        restartCount: 0,
        maxAutoRestarts: 3,
        lastError: null,
        disabledReason: null,
        crashHistory: [],
        recentLogs: [{ timestampUtc: "2026-12-13T07:00:00Z", level: "info", source: "host", message: "Installed" }]
      }
    ]
  ]);

  const apiCalls = [];
  globalThis.localStorage = { getItem: () => null, setItem() {}, removeItem() {} };
  globalThis.location = { hash: "" };
  globalThis.window = { confirm: () => true, addEventListener() {}, removeEventListener() {}, location: globalThis.location };
  globalThis.document = {
    documentElement: { lang: "zh-CN" },
    createElement: (tag) => new MiniElement(tag),
    getElementById: (id) => rootEl.querySelector(`#${id}`),
    querySelectorAll: (sel) => rootEl.querySelectorAll(sel)
  };
  globalThis.fetch = async (url, init = {}) => {
    const method = (init.method || "GET").toUpperCase();
    apiCalls.push(`${method} ${url}`);
    if (url.startsWith("/locales/")) {
      const file = path.join(wwwroot, url.slice(1));
      const text = fs.readFileSync(file, "utf8");
      return { ok: true, status: 200, text: async () => text, json: async () => JSON.parse(text) };
    }
    if (url === "/api/modules" && method === "GET") {
      const body = JSON.stringify({
        hostApiVersion: "1.0",
        protocolVersion: "1.0",
        supportedExecutionLayers: ["native_process"],
        modules: Array.from(stateById.values())
      });
      return { ok: true, status: 200, text: async () => body };
    }
    if (url === `/api/modules/${encodeURIComponent(sampleManifest.id)}/enable` && method === "POST") {
      const m = stateById.get(sampleManifest.id);
      m.state = "Running";
      m.enabled = true;
      m.processId = 4242;
      m.grantedCapabilities = [...m.declaredCapabilities];
      m.reportedStatus = { health: "healthy", summary: "Ready (greeting='Hello from PicHarbor')" };
      return { ok: true, status: 200, text: async () => JSON.stringify({ module: m }) };
    }
    if (url === `/api/modules/${encodeURIComponent(sampleManifest.id)}/settings` && method === "PUT") {
      const m = stateById.get(sampleManifest.id);
      const parsed = JSON.parse(init.body);
      m.settings = { ...m.settings, ...parsed.values };
      return { ok: true, status: 200, text: async () => JSON.stringify({ id: m.id, values: m.settings, module: m }) };
    }
    if (url === `/api/modules/${encodeURIComponent(sampleManifest.id)}/disable` && method === "POST") {
      const m = stateById.get(sampleManifest.id);
      m.state = "Stopped";
      m.enabled = false;
      m.processId = null;
      return { ok: true, status: 200, text: async () => JSON.stringify({ module: m }) };
    }
    return { ok: false, status: 404, text: async () => JSON.stringify({ error: { code: "NOT_FOUND", message: "Not found" } }) };
  };

  const { loadLocale } = await import("../../src/PicHarbor.Server/wwwroot/js/i18n.js");
  const { initModulesPanel } = await import("../../src/PicHarbor.Server/wwwroot/js/views/modules-panel.js");

  // 1. Load zh-CN locale and render initial module list (NotEnabled)
  await loadLocale("zh-CN");
  const panel = initModulesPanel();
  await panel.reload();

  const card1 = modulesContainer.querySelector(`[data-module-id="${sampleManifest.id}"]`);
  assert.ok(card1, "Module card should render in list");
  assert.match(card1.textContent, /Echo 示例模块/);
  assert.match(card1.textContent, /未启用/);
  assert.match(card1.textContent, /问候前缀/);

  // 2. Click Enable button -> calls POST /enable, state updates to Running ("运行中")
  const enableBtn = card1.querySelector('[data-mod-action="enable"]');
  assert.ok(enableBtn, "Enable button should render when NotEnabled");
  enableBtn.click();
  await new Promise((r) => setTimeout(r, 20));

  const card2 = modulesContainer.querySelector(`[data-module-id="${sampleManifest.id}"]`);
  assert.match(card2.textContent, /运行中/);
  assert.match(card2.textContent, /Ready \(greeting='Hello from PicHarbor'\)/);
  assert.ok(apiCalls.includes(`POST /api/modules/${encodeURIComponent(sampleManifest.id)}/enable`));

  // 3. Edit dynamic settings form & submit -> calls PUT /settings with typed values
  const settingsWrap = card2.querySelector(`[data-module-settings-form="${sampleManifest.id}"]`);
  assert.ok(settingsWrap, "Settings form should render from manifest schema");
  const greetingInput = settingsWrap.querySelector('[data-mod-setting-key="greeting"]');
  const repeatInput = settingsWrap.querySelector('[data-mod-setting-key="repeatCount"]');
  const uppercaseInput = settingsWrap.querySelector('[data-mod-setting-key="uppercase"]');
  const formatSelect = settingsWrap.querySelector('[data-mod-setting-key="format"]');
  greetingInput.value = "Updated Greeting";
  repeatInput.value = "3";
  uppercaseInput.checked = true;
  formatSelect.value = "bracketed";

  const settingsForm = settingsWrap.querySelector("form");
  settingsForm.dispatchEvent({ type: "submit", preventDefault() {} });
  await new Promise((r) => setTimeout(r, 20));

  assert.equal(stateById.get(sampleManifest.id).settings.greeting, "Updated Greeting");
  assert.equal(stateById.get(sampleManifest.id).settings.repeatCount, 3);
  assert.equal(stateById.get(sampleManifest.id).settings.uppercase, true);
  assert.equal(stateById.get(sampleManifest.id).settings.format, "bracketed");

  // 4. Click Disable button -> calls POST /disable, state updates to Stopped ("已停止")
  const card3 = modulesContainer.querySelector(`[data-module-id="${sampleManifest.id}"]`);
  const disableBtn = card3.querySelector('[data-mod-action="disable"]');
  assert.ok(disableBtn, "Disable button should render when Running");
  disableBtn.click();
  await new Promise((r) => setTimeout(r, 20));

  const card4 = modulesContainer.querySelector(`[data-module-id="${sampleManifest.id}"]`);
  assert.match(card4.textContent, /已停止/);

  // 5. Switch to zh-HK and en-US -> verify 3-language live rendering + Crashed/Disabled badges
  stateById.get(sampleManifest.id).state = "Crashed";
  stateById.get(sampleManifest.id).lastError = "Exceeded restart limit";
  await loadLocale("zh-HK");
  await panel.reload();
  assert.match(modulesContainer.textContent, /Echo 示例模組/);
  assert.match(modulesContainer.textContent, /崩潰/);
  assert.match(modulesContainer.textContent, /問候前綴/);

  stateById.get(sampleManifest.id).state = "Disabled";
  stateById.get(sampleManifest.id).disabledReason = "Blacklisted";
  await loadLocale("en-US");
  await panel.reload();
  assert.match(modulesContainer.textContent, /Echo Sample Module/);
  assert.match(modulesContainer.textContent, /Disabled/);
  assert.match(modulesContainer.textContent, /Greeting prefix/);
});
