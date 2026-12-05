import { remoteApi, runCommand } from "../api.js";
import { t, tError } from "../i18n.js";
import { pushModal, showToast } from "./modal-stack.js";

const MAX_SCREENSHOTS = 3;
const MAX_DIAGNOSTICS = 1;
const MAX_RAW_SCREENSHOT_BYTES = 10 * 1024 * 1024;
const MAX_UPLOAD_BYTES = 5 * 1024 * 1024;
const MAX_SCREENSHOT_EDGE = 2048;

async function downscaleScreenshotToJpeg(file) {
  if (file.size > MAX_RAW_SCREENSHOT_BYTES) {
    throw new Error(t("MoreAttachmentTooLarge"));
  }
  const bitmap = await createImageBitmap(file);
  try {
    const scale = Math.min(1, MAX_SCREENSHOT_EDGE / Math.max(bitmap.width, bitmap.height));
    const w = Math.max(1, Math.round(bitmap.width * scale));
    const h = Math.max(1, Math.round(bitmap.height * scale));
    const canvas = document.createElement("canvas");
    canvas.width = w;
    canvas.height = h;
    const ctx = canvas.getContext("2d");
    ctx.drawImage(bitmap, 0, 0, w, h);

    const blob = await new Promise((resolve) => canvas.toBlob(resolve, "image/jpeg", 0.85));
    if (!blob || blob.size > MAX_UPLOAD_BYTES) {
      throw new Error(t("MoreAttachmentTooLarge"));
    }
    const baseName = (file.name || "screenshot").replace(/\.[^.]+$/, "");
    const outFile = new File([blob], `${baseName}.jpg`, { type: "image/jpeg" });
    const previewUrl = URL.createObjectURL(blob);
    return { kind: "screenshot", file: outFile, name: outFile.name, previewUrl };
  } finally {
    bitmap.close?.();
  }
}

export async function showRemoteDialog(descriptor) {
  if (!descriptor || typeof descriptor !== "object") return;
  let prepared;
  try {
    prepared = await remoteApi.dialogPrepare(descriptor);
  } catch (err) {
    showToast(err.message || tError(err.code), "err");
    return;
  }

  if (!prepared?.ok || prepared.status === "already_seen") return;
  const dlg = prepared.dialog || descriptor;

  const body = document.createElement("div");
  body.className = "stack";
  if (dlg.message) {
    const p = document.createElement("div");
    p.style.whiteSpace = "pre-wrap";
    p.textContent = dlg.message;
    body.appendChild(p);
  }

  const buttons = Array.isArray(dlg.buttons) && dlg.buttons.length > 0
    ? dlg.buttons
    : [{ id: "ok", title: t("BtnConfirm"), role: "confirm" }];

  const footerBtns = [];
  let modal = null;
  for (const b of buttons) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = b.role === "cancel" ? "tool-btn" : "tool-btn primary";
    btn.textContent = b.title || b.id;
    btn.addEventListener("click", () => {
      runCommand(btn, async () => {
        await remoteApi.dialogComplete(dlg, b.id).catch(() => {});
        if (typeof b.url === "string" && b.url.startsWith("https://")) {
          window.open(b.url, "_blank", "noopener,noreferrer");
        }
        modal?.close();
      });
    });
    footerBtns.push(btn);
  }

  modal = pushModal({
    id: `remote-dialog-${dlg.id || "dlg"}`,
    title: dlg.title || t("SettingsNavMore"),
    body,
    footer: footerBtns
  });
}

export function createRemoteMoreController(container) {
  const parents = [];
  let currentPage = null;
  let values = {};
  let attachments = [];
  let loadedOnce = false;

  function clearAttachments() {
    for (const att of attachments) {
      if (att.previewUrl) URL.revokeObjectURL(att.previewUrl);
    }
    attachments = [];
  }

  async function setPage(nextPage, { pushParent = false } = {}) {
    if (!nextPage || typeof nextPage !== "object") return;
    if (nextPage.type === "dialog") {
      await showRemoteDialog(nextPage);
      return;
    }
    if (pushParent && currentPage) {
      parents.push(currentPage);
    }
    currentPage = nextPage;
    values = {};
    clearAttachments();
    render();
  }

  function renderItems(items, hostEl) {
    if (!Array.isArray(items)) return;
    for (const item of items) {
      if (!item || typeof item !== "object") continue;
      const type = String(item.type || "").toLowerCase();

      if (type === "group") {
        const card = document.createElement("div");
        card.className = "card";
        if (item.title) {
          const head = document.createElement("div");
          head.className = "card-head";
          head.textContent = item.title;
          card.appendChild(head);
        }
        const body = document.createElement("div");
        body.className = "card-body stack";
        renderItems(item.items, body);
        card.appendChild(body);
        hostEl.appendChild(card);
        continue;
      }

      if (type === "text" || type === "result") {
        const p = document.createElement("div");
        p.className = type === "result" ? "inline-status ok" : "muted";
        p.style.whiteSpace = "pre-wrap";
        p.textContent = item.text || item.title || "";
        hostEl.appendChild(p);
        continue;
      }

      if (type === "loading") {
        const bar = document.createElement("div");
        bar.className = "progress-bar";
        bar.innerHTML = `<div class="progress-fill" style="width: 45%"></div>`;
        hostEl.appendChild(bar);
        continue;
      }

      if (type === "input" || type === "multiline" || type === "number") {
        const fg = document.createElement("div");
        fg.className = "field-group";
        if (item.title) {
          const lbl = document.createElement("label");
          lbl.textContent = item.title;
          fg.appendChild(lbl);
        }
        const el = type === "multiline" ? document.createElement("textarea") : document.createElement("input");
        el.className = "field-input";
        el.maxLength = 10000;
        if (type === "number") el.type = "number";
        if (type === "multiline") el.rows = 5;
        if (item.id && values[item.id] != null) el.value = values[item.id];
        el.addEventListener("input", () => {
          if (item.id) values[item.id] = el.value;
        });
        fg.appendChild(el);
        hostEl.appendChild(fg);
        continue;
      }

      if (type === "toggle") {
        const row = document.createElement("label");
        row.className = "check-row";
        const cb = document.createElement("input");
        cb.type = "checkbox";
        cb.checked = item.id ? values[item.id] === "true" : false;
        if (item.id && values[item.id] == null) values[item.id] = "false";
        cb.addEventListener("change", () => {
          if (item.id) values[item.id] = cb.checked ? "true" : "false";
        });
        const span = document.createElement("span");
        span.textContent = item.title || "";
        row.append(cb, span);
        hostEl.appendChild(row);
        continue;
      }

      if (type === "select") {
        const fg = document.createElement("div");
        fg.className = "field-group";
        if (item.title) {
          const lbl = document.createElement("label");
          lbl.textContent = item.title;
          fg.appendChild(lbl);
        }
        const sel = document.createElement("select");
        sel.className = "field-select";
        const opts = Array.isArray(item.options) ? item.options : [];
        for (const opt of opts) {
          const o = document.createElement("option");
          o.value = opt.value ?? "";
          o.textContent = opt.title ?? opt.value ?? "";
          sel.appendChild(o);
        }
        if (item.id && opts.length > 0 && values[item.id] == null) {
          values[item.id] = opts[0].value ?? "";
        }
        sel.addEventListener("change", () => {
          if (item.id) values[item.id] = sel.value;
        });
        fg.appendChild(sel);
        hostEl.appendChild(fg);
        continue;
      }

      if (type === "attachments") {
        const fg = document.createElement("div");
        fg.className = "field-group stack";
        if (item.title) {
          const lbl = document.createElement("label");
          lbl.textContent = item.title;
          fg.appendChild(lbl);
        }
        const btnRow = document.createElement("div");
        btnRow.className = "action-row";

        const imgInput = document.createElement("input");
        imgInput.type = "file";
        imgInput.accept = "image/png,image/jpeg";
        imgInput.multiple = true;
        imgInput.className = "hidden";

        const zipInput = document.createElement("input");
        zipInput.type = "file";
        zipInput.accept = ".zip,application/zip";
        zipInput.className = "hidden";

        const addShotBtn = document.createElement("button");
        addShotBtn.type = "button";
        addShotBtn.className = "tool-btn";
        addShotBtn.textContent = t("MoreAddScreenshot");
        addShotBtn.addEventListener("click", () => imgInput.click());

        const addDiagBtn = document.createElement("button");
        addDiagBtn.type = "button";
        addDiagBtn.className = "tool-btn";
        addDiagBtn.textContent = t("MoreAddDiagnostic");
        addDiagBtn.addEventListener("click", () => zipInput.click());

        const listEl = document.createElement("div");
        listEl.className = "stack";

        function renderAttachmentsList() {
          listEl.innerHTML = "";
          attachments.forEach((att, idx) => {
            const row = document.createElement("div");
            row.className = "action-row";
            if (att.kind === "screenshot" && att.previewUrl) {
              const img = document.createElement("img");
              img.src = att.previewUrl;
              img.style.width = "56px";
              img.style.height = "56px";
              img.style.objectFit = "cover";
              img.style.borderRadius = "6px";
              row.appendChild(img);
            }
            const name = document.createElement("span");
            name.className = "mono";
            name.textContent = att.kind === "diagnostic" ? `${t("MoreAddDiagnostic")}: ${att.name}` : att.name;
            const rmBtn = document.createElement("button");
            rmBtn.type = "button";
            rmBtn.className = "tool-btn danger";
            rmBtn.textContent = t("BtnRemove");
            rmBtn.addEventListener("click", () => {
              if (att.previewUrl) URL.revokeObjectURL(att.previewUrl);
              attachments.splice(idx, 1);
              renderAttachmentsList();
            });
            row.append(name, rmBtn);
            listEl.appendChild(row);
          });
        }

        imgInput.addEventListener("change", async () => {
          const picked = Array.from(imgInput.files || []);
          imgInput.value = "";
          for (const f of picked) {
            const count = attachments.filter((a) => a.kind === "screenshot").length;
            if (count >= MAX_SCREENSHOTS) {
              showToast(t("MoreMaxScreenshots"), "warn");
              break;
            }
            try {
              const processed = await downscaleScreenshotToJpeg(f);
              attachments.push(processed);
            } catch (err) {
              showToast(err.message || t("MoreAttachmentTooLarge"), "err");
            }
          }
          renderAttachmentsList();
        });

        zipInput.addEventListener("change", () => {
          const f = zipInput.files?.[0];
          zipInput.value = "";
          if (!f) return;
          const count = attachments.filter((a) => a.kind === "diagnostic").length;
          if (count >= MAX_DIAGNOSTICS) {
            showToast(t("MoreMaxDiagnostics"), "warn");
            return;
          }
          if (f.size > MAX_UPLOAD_BYTES) {
            showToast(t("MoreAttachmentTooLarge"), "err");
            return;
          }
          attachments.push({ kind: "diagnostic", file: f, name: f.name, previewUrl: null });
          renderAttachmentsList();
        });

        renderAttachmentsList();
        btnRow.append(addShotBtn, addDiagBtn, imgInput, zipInput);
        fg.append(btnRow, listEl);
        hostEl.appendChild(fg);
        continue;
      }

      if (type === "dialog") {
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "tool-btn";
        btn.textContent = item.title || t("SettingsNavMore");
        btn.addEventListener("click", () => showRemoteDialog(item));
        hostEl.appendChild(btn);
        continue;
      }

      if (type === "button") {
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = item.capability === "feedback.submit" ? "tool-btn primary" : "tool-btn";
        btn.textContent = item.title || "";
        btn.addEventListener("click", () => {
          if (typeof item.url === "string" && item.url.startsWith("https://")) {
            window.open(item.url, "_blank", "noopener,noreferrer");
            return;
          }
          if (item.capability === "feedback.submit") {
            runCommand(
              btn,
              async () => {
                const res = await remoteApi.submitFeedback(values, attachments);
                if (!res?.ok) {
                  showToast(tError(res?.error) || res?.error || t("MoreActionFailed"), "err");
                  return;
                }
                showToast(res.queued ? t("MoreFeedbackQueued") : t("MoreFeedbackSent"), "ok");
                if (res.page) {
                  await setPage(res.page, { pushParent: false });
                } else {
                  values = {};
                  clearAttachments();
                  render();
                }
              },
              (err) => showToast(err.message || tError(err.code), "err")
            );
            return;
          }
          if (item.action) {
            runCommand(
              btn,
              async () => {
                const res = await remoteApi.runAction(item.action, values);
                if (!res?.ok) {
                  showToast(tError(res?.error) || res?.error || t("MoreActionFailed"), "err");
                  return;
                }
                if (res.page) {
                  await setPage(res.page, { pushParent: true });
                }
              },
              (err) => showToast(err.message || tError(err.code), "err")
            );
          }
        });
        hostEl.appendChild(btn);
      }
    }
  }

  function render() {
    if (!container) return;
    container.innerHTML = "";

    const bar = document.createElement("div");
    bar.className = "action-row";
    if (parents.length > 0) {
      const backBtn = document.createElement("button");
      backBtn.type = "button";
      backBtn.className = "tool-btn";
      backBtn.textContent = t("MoreBack");
      backBtn.addEventListener("click", () => {
        const prev = parents.pop();
        if (prev) setPage(prev, { pushParent: false });
      });
      bar.appendChild(backBtn);
    }
    const refreshBtn = document.createElement("button");
    refreshBtn.type = "button";
    refreshBtn.className = "tool-btn";
    refreshBtn.textContent = t("PairRefresh");
    refreshBtn.addEventListener("click", () => runCommand(refreshBtn, () => load(false)));
    bar.appendChild(refreshBtn);
    container.appendChild(bar);

    if (!currentPage) {
      const empty = document.createElement("div");
      empty.className = "card";
      const errBody = document.createElement("div");
      errBody.className = "card-body stack";
      const msg = document.createElement("div");
      msg.className = "inline-status warn";
      msg.textContent = lastErrorMessage || t("MoreUnavailable");
      const retryRow = document.createElement("div");
      retryRow.className = "action-row";
      const retryBtn = document.createElement("button");
      retryBtn.type = "button";
      retryBtn.className = "tool-btn primary";
      retryBtn.textContent = t("PairRefresh");
      retryBtn.addEventListener("click", () => runCommand(retryBtn, () => load(false)));
      retryRow.appendChild(retryBtn);
      errBody.append(msg, retryRow);
      empty.appendChild(errBody);
      container.appendChild(empty);
      return;
    }

    const items = Array.isArray(currentPage.items) ? currentPage.items : [];
    if (items.length === 0) {
      const empty = document.createElement("div");
      empty.className = "card";
      empty.innerHTML = `<div class="card-body muted">${t("MoreEmpty")}</div>`;
      container.appendChild(empty);
      return;
    }

    const host = document.createElement("div");
    host.className = "stack";
    renderItems(items, host);
    container.appendChild(host);
  }

  let lastErrorMessage = "";

  async function load(cached = false) {
    if (!container) return;
    lastErrorMessage = "";
    container.innerHTML = `<div class="card"><div class="card-body" style="display:flex;align-items:center;gap:10px"><span class="pcl-spinner"></span><span class="muted">${t("Loading")}</span></div></div>`;
    try {
      const res = await remoteApi.getMore(cached);
      if (res?.ok && res.page) {
        loadedOnce = true;
        parents.length = 0;
        await setPage(res.page, { pushParent: false });
      } else {
        currentPage = null;
        lastErrorMessage = res?.error ? `${t("MoreUnavailable")} (${res.error})` : t("MoreUnavailable");
        render();
      }
    } catch (err) {
      currentPage = null;
      lastErrorMessage = err?.message ? `${t("MoreUnavailable")} (${err.message})` : t("MoreUnavailable");
      render();
    }
  }

  return {
    ensureLoaded: () => {
      if (!loadedOnce) return load(false);
    },
    refresh: () => load(false)
  };
}
