import { runCommand, syncApi } from "../api.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { pushModal, showToast } from "./modal-stack.js";

/**
 * Runs sync preflight and, if missing Live/AAE/RAW pairs are found, shows the WPF-aligned 4-option modal:
 *   Cancel | Go Settings | Ignore Risk & Proceed | Auto-Fix & Proceed
 * Resolves to `{ proceed: boolean, paths: string[] }`.
 */
export async function runSyncPreflightGate({ libraryId, target, scopeMode, targetRelativePaths }) {
  if (scopeMode !== "manual" || !Array.isArray(targetRelativePaths) || targetRelativePaths.length === 0) {
    return { proceed: true, paths: targetRelativePaths || [] };
  }

  let res;
  try {
    res = await syncApi.preflight({
      libraryId,
      target,
      scopeMode,
      targetRelativePaths
    });
  } catch (_) {
    return { proceed: true, paths: targetRelativePaths };
  }

  if (!res?.hasIssues || !Array.isArray(res.missingPaths) || res.missingPaths.length === 0) {
    return { proceed: true, paths: targetRelativePaths };
  }

  return new Promise((resolve) => {
    let settled = false;
    const finish = (val) => {
      if (settled) return;
      settled = true;
      resolve(val);
    };

    const body = document.createElement("div");
    body.className = "stack";

    const lead = document.createElement("div");
    lead.textContent = t(
      "SyncPreflightSummary",
      res.missingLivePairsCount || 0,
      res.missingSidecarsCount || 0,
      res.missingRawPairsCount || 0
    );
    body.appendChild(lead);

    const previewList = document.createElement("div");
    previewList.className = "folder-browser-list";
    for (const p of res.missingPaths.slice(0, 30)) {
      const row = document.createElement("div");
      row.className = "mono";
      row.style.fontSize = "12px";
      row.textContent = p;
      previewList.appendChild(row);
    }
    if (res.missingPaths.length > 30) {
      const more = document.createElement("div");
      more.className = "muted";
      more.textContent = `… +${res.missingPaths.length - 30}`;
      previewList.appendChild(more);
    }
    body.appendChild(previewList);

    const cancelBtn = document.createElement("button");
    cancelBtn.type = "button";
    cancelBtn.className = "tool-btn";
    cancelBtn.textContent = t("BtnCancel");

    const settingsBtn = document.createElement("button");
    settingsBtn.type = "button";
    settingsBtn.className = "tool-btn";
    settingsBtn.textContent = t("SyncPreflightGoSettings");

    const ignoreBtn = document.createElement("button");
    ignoreBtn.type = "button";
    ignoreBtn.className = "tool-btn";
    ignoreBtn.textContent = t("SyncPreflightIgnoreProceed");

    const autofixBtn = document.createElement("button");
    autofixBtn.type = "button";
    autofixBtn.className = "tool-btn primary";
    autofixBtn.textContent = t("SyncPreflightAutoFixProceed");

    const modal = pushModal({
      id: "sync-preflight",
      title: t("SyncPreflightTitle"),
      body,
      footer: [cancelBtn, settingsBtn, ignoreBtn, autofixBtn],
      wide: true,
      onClose: () => finish({ proceed: false, paths: targetRelativePaths })
    });

    cancelBtn.addEventListener("click", () => modal.close());
    settingsBtn.addEventListener("click", () => {
      finish({ proceed: false, paths: targetRelativePaths });
      modal.close();
      store.navigate("settings", "gallery");
    });
    ignoreBtn.addEventListener("click", () => {
      finish({ proceed: true, paths: targetRelativePaths });
      modal.close();
    });
    autofixBtn.addEventListener("click", async () => {
      const merged = Array.from(new Set([...targetRelativePaths, ...res.missingPaths]));
      try {
        await store.addPending(res.missingPaths, libraryId);
      } catch (_) {}
      finish({ proceed: true, paths: merged });
      modal.close();
    });
  });
}

/**
 * WPF Modal 3b + 3c equivalent when switching iPhone sync folder:
 * Risk warning + mandatory acknowledgement checkbox + optional merge of old folder into new folder.
 */
export function openIPhoneFolderSwitchModal({ oldFolder, newFolder, onConfirmed }) {
  const body = document.createElement("div");
  body.className = "stack";

  const warn = document.createElement("div");
  warn.className = "inline-status err";
  warn.textContent = t("IPhoneFolderSwitchWarning");
  body.appendChild(warn);

  const kv = document.createElement("table");
  kv.className = "kv-table";
  kv.innerHTML = `
    <tr><th>${t("IPhoneFolderOld")}</th><td class="mono"></td></tr>
    <tr><th>${t("IPhoneFolderNew")}</th><td class="mono"></td></tr>
  `;
  kv.querySelectorAll("td")[0].textContent = oldFolder || "—";
  kv.querySelectorAll("td")[1].textContent = newFolder;
  body.appendChild(kv);

  const ackRow = document.createElement("label");
  ackRow.className = "check-row";
  const ackCheck = document.createElement("input");
  ackCheck.type = "checkbox";
  const ackSpan = document.createElement("span");
  ackSpan.textContent = t("IPhoneFolderSwitchAck");
  ackRow.append(ackCheck, ackSpan);
  body.appendChild(ackRow);

  const mergeRow = document.createElement("label");
  mergeRow.className = "check-row";
  const mergeCheck = document.createElement("input");
  mergeCheck.type = "checkbox";
  mergeCheck.checked = Boolean(oldFolder);
  mergeCheck.disabled = !oldFolder;
  const mergeSpan = document.createElement("span");
  mergeSpan.textContent = t("IPhoneFolderMergeOldNow");
  mergeRow.append(mergeCheck, mergeSpan);
  body.appendChild(mergeRow);

  const statusEl = document.createElement("div");
  statusEl.className = "inline-status hidden";
  body.appendChild(statusEl);

  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.className = "tool-btn";
  cancelBtn.textContent = t("BtnCancel");

  const confirmBtn = document.createElement("button");
  confirmBtn.type = "button";
  confirmBtn.className = "tool-btn primary";
  confirmBtn.disabled = true;
  confirmBtn.textContent = t("IPhoneFolderSwitchConfirm");

  ackCheck.addEventListener("change", () => {
    confirmBtn.disabled = !ackCheck.checked;
  });

  const modal = pushModal({
    id: "iphone-folder-switch",
    title: t("IPhoneFolderSwitchTitle"),
    body,
    footer: [cancelBtn, confirmBtn]
  });

  cancelBtn.addEventListener("click", () => modal.close());
  confirmBtn.addEventListener("click", () => {
    runCommand(
      confirmBtn,
      async () => {
        if (mergeCheck.checked && oldFolder) {
          statusEl.className = "inline-status";
          statusEl.textContent = t("IPhoneFolderMerging");
          const res = await syncApi.mergeIPhoneFolder(oldFolder, newFolder);
          showToast(t("IPhoneFolderMergedToast", res.moved ?? 0, res.skipped ?? 0), "ok");
        }
        modal.close();
        if (typeof onConfirmed === "function") onConfirmed(newFolder);
      },
      (err) => {
        statusEl.className = "inline-status err";
        statusEl.textContent = err.message || tError(err.code);
      }
    );
  });
}
