import { modulesApi, runCommand } from "../api.js";
import { scheduleInlineLoading } from "../components/loading-indicator.js";
import { showToast } from "../components/modal-stack.js";
import { getLocale, t, tError } from "../i18n.js";

function escapeHtml(s) {
  return String(s ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

function resolveModuleText(mod, key, fallback) {
  const locale = getLocale();
  const table = mod?.i18n;
  if (key && table && typeof table === "object") {
    const exact = table[locale]?.[key];
    if (typeof exact === "string" && exact.length > 0) return exact;
  }
  if (key) {
    const hostVal = t(key);
    if (hostVal !== key) return hostVal;
  }
  if (key && table && typeof table === "object") {
    const enVal = table["en-US"]?.[key] || table["zh-CN"]?.[key];
    if (typeof enVal === "string" && enVal.length > 0) return enVal;
  }
  return fallback || key || "";
}

function stateBadgeMeta(state) {
  switch (String(state || "")) {
    case "Running":
      return { cls: "mod-state-running", label: t("ModuleStateRunning") };
    case "Stopped":
      return { cls: "mod-state-stopped", label: t("ModuleStateStopped") };
    case "Crashed":
      return { cls: "mod-state-crashed", label: t("ModuleStateCrashed") };
    case "Disabled":
      return { cls: "mod-state-disabled", label: t("ModuleStateDisabled") };
    case "NotEnabled":
    default:
      return { cls: "mod-state-not-enabled", label: t("ModuleStateNotEnabled") };
  }
}

function trustTierLabel(tier) {
  return tier === "official" ? t("ModuleTrustOfficial") : t("ModuleTrustThirdParty");
}

function capabilityLabel(cap) {
  const map = {
    "logging": "ModuleCapLogging",
    "settings.read": "ModuleCapSettingsRead",
    "settings.write": "ModuleCapSettingsWrite",
    "status.report": "ModuleCapStatusReport",
    "events.subscribe": "ModuleCapEventsSubscribe",
    "commands.register": "ModuleCapCommandsRegister",
    "network.egress": "ModuleCapNetworkEgress"
  };
  return map[cap] ? t(map[cap]) : cap;
}

export function initModulesPanel() {
  const container = document.getElementById("settingsModulesContainer");
  if (!container) return { reload: async () => {}, render: () => {} };

  let hostMeta = {
    hostApiVersion: "1.0",
    protocolVersion: "1.0",
    supportedExecutionLayers: ["native_process"]
  };
  let modules = [];
  let loadedOnce = false;

  async function reload() {
    const cancelLoad = scheduleInlineLoading(container, t("Loading"));
    try {
      const res = await modulesApi.list();
      cancelLoad();
      hostMeta = {
        hostApiVersion: res?.hostApiVersion || "1.0",
        protocolVersion: res?.protocolVersion || "1.0",
        supportedExecutionLayers: Array.isArray(res?.supportedExecutionLayers)
          ? res.supportedExecutionLayers
          : ["native_process"]
      };
      modules = Array.isArray(res?.modules) ? res.modules : [];
      loadedOnce = true;
      render();
    } catch (err) {
      cancelLoad();
      container.innerHTML = `<div class="inline-status err">${escapeHtml(err.message || tError(err.code))}</div>`;
    }
  }

  function formatError(err) {
    if (!err) return tError("UNKNOWN");
    const localized = err.code ? tError(err.code) : "";
    if (err.message && localized && err.message !== localized) {
      return `${localized} (${err.message})`;
    }
    return err.message || localized || tError("UNKNOWN");
  }

  function renderInstallCard() {
    const card = document.createElement("div");
    card.className = "card";
    card.id = "modulesInstallCard";
    card.innerHTML = `
      <div class="card-head card-head-row">
        <span style="display:inline-flex;align-items:center;gap:8px;">
          <span>${escapeHtml(t("ModulesCardTitle"))}</span>
          <span class="mod-meta-pill">API v${escapeHtml(hostMeta.hostApiVersion)}</span>
        </span>
        <button type="button" class="tool-btn" id="modulesRefreshBtn">${escapeHtml(t("ModulesBtnRefresh"))}</button>
      </div>
      <div class="card-body stack">
        <div class="muted small">${escapeHtml(t("ModulesIntroHint"))}</div>
        <form class="inline-form" id="modulesInstallPathForm">
          <input id="modulesInstallPathInput" type="text" class="field-input mono grow" placeholder="${escapeHtml(t("ModulesInstallPathPlaceholder"))}" />
          <label class="check-row small" style="white-space:nowrap;">
            <input type="checkbox" id="modulesInstallOverwrite" />
            <span>${escapeHtml(t("ModulesInstallOverwrite"))}</span>
          </label>
          <button type="submit" class="tool-btn primary" id="modulesInstallPathBtn">${escapeHtml(t("ModulesBtnInstall"))}</button>
        </form>
        <div class="inline-form">
          <input id="modulesInstallZipInput" type="file" accept=".zip" class="field-input grow" />
          <button type="button" class="tool-btn" id="modulesInstallZipBtn">${escapeHtml(t("ModulesBtnUploadZip"))}</button>
        </div>
        <div class="inline-status hidden" id="modulesInstallStatus"></div>
      </div>
    `;

    const refreshBtn = card.querySelector("#modulesRefreshBtn");
    const pathForm = card.querySelector("#modulesInstallPathForm");
    const pathInput = card.querySelector("#modulesInstallPathInput");
    const overwriteChk = card.querySelector("#modulesInstallOverwrite");
    const installPathBtn = card.querySelector("#modulesInstallPathBtn");
    const zipInput = card.querySelector("#modulesInstallZipInput");
    const installZipBtn = card.querySelector("#modulesInstallZipBtn");
    const statusEl = card.querySelector("#modulesInstallStatus");

    const setStatus = (msg, kind = "") => {
      statusEl.textContent = msg || "";
      statusEl.className = kind ? `inline-status ${kind}` : "inline-status";
      statusEl.classList.toggle("hidden", !msg);
    };

    refreshBtn.addEventListener("click", () => runCommand(refreshBtn, reload));

    pathForm.addEventListener("submit", (e) => {
      e.preventDefault();
      const rawPath = pathInput.value.trim();
      if (!rawPath) {
        setStatus(t("ModulesInstallPathRequired"), "err");
        return;
      }
      runCommand(
        installPathBtn,
        async () => {
          setStatus(t("ModulesInstalling"), "info");
          const res = await modulesApi.installPath(rawPath, overwriteChk.checked);
          pathInput.value = "";
          showToast(t("ModulesInstalledToast", res?.module?.id || ""), "ok");
          await reload();
        },
        (err) => setStatus(formatError(err), "err")
      );
    });

    installZipBtn.addEventListener("click", () => {
      const file = zipInput.files?.[0];
      if (!file) {
        setStatus(t("ModulesInstallZipRequired"), "err");
        return;
      }
      runCommand(
        installZipBtn,
        async () => {
          setStatus(t("ModulesInstalling"), "info");
          const res = await modulesApi.installZip(file, overwriteChk.checked);
          zipInput.value = "";
          showToast(t("ModulesInstalledToast", res?.module?.id || ""), "ok");
          await reload();
        },
        (err) => setStatus(formatError(err), "err")
      );
    });

    return card;
  }

  function renderSettingsForm(mod) {
    const schema = Array.isArray(mod.settingsSchema) ? mod.settingsSchema : [];
    if (schema.length === 0) return null;

    const wrap = document.createElement("div");
    wrap.className = "mod-subpanel stack";
    wrap.dataset.moduleSettingsForm = mod.id;

    const title = document.createElement("div");
    title.className = "mod-subpanel-title";
    title.textContent = t("ModulesSettingsHeading");
    wrap.appendChild(title);

    const form = document.createElement("form");
    form.className = "stack";
    const inputsByKey = new Map();
    const values = mod.settings && typeof mod.settings === "object" ? mod.settings : {};

    for (const item of schema) {
      const key = item.key;
      const curVal = values[key] !== undefined ? values[key] : item.default;
      const labelText = resolveModuleText(mod, item.labelKey, item.label || key);
      const descText = item.descriptionKey || item.description
        ? resolveModuleText(mod, item.descriptionKey, item.description || "")
        : "";

      const row = document.createElement("div");
      row.className = "mod-setting-row";

      if (item.type === "boolean") {
        const label = document.createElement("label");
        label.className = "check-row";
        const input = document.createElement("input");
        input.type = "checkbox";
        input.checked = Boolean(curVal);
        input.dataset.modSettingKey = key;
        const span = document.createElement("span");
        span.textContent = labelText;
        label.append(input, span);
        row.appendChild(label);
        if (descText) {
          const hint = document.createElement("div");
          hint.className = "muted small";
          hint.textContent = descText;
          row.appendChild(hint);
        }
        inputsByKey.set(key, { item, input });
      } else {
        const fieldGroup = document.createElement("div");
        fieldGroup.className = "field-group";
        const label = document.createElement("label");
        label.textContent = labelText;
        fieldGroup.appendChild(label);

        let input;
        if (item.type === "select") {
          input = document.createElement("select");
          input.className = "field-select";
          const opts = Array.isArray(item.options) ? item.options : [];
          for (const opt of opts) {
            const optEl = document.createElement("option");
            optEl.value = opt.value;
            optEl.textContent = resolveModuleText(mod, opt.labelKey, opt.label || opt.value);
            if (String(curVal ?? "") === String(opt.value)) optEl.selected = true;
            input.appendChild(optEl);
          }
        } else {
          input = document.createElement("input");
          input.className = "field-input";
          if (item.type === "integer" || item.type === "number") {
            input.type = "number";
            input.step = item.type === "integer" ? "1" : "any";
            if (item.min !== undefined && item.min !== null) input.min = String(item.min);
            if (item.max !== undefined && item.max !== null) input.max = String(item.max);
            input.value = curVal !== undefined && curVal !== null ? String(curVal) : "";
          } else {
            input.type = item.secret ? "password" : "text";
            if (item.maxLength) input.maxLength = Number(item.maxLength);
            input.value = curVal !== undefined && curVal !== null ? String(curVal) : "";
          }
          if (item.required) input.required = true;
        }
        input.dataset.modSettingKey = key;
        fieldGroup.appendChild(input);

        if (descText) {
          const hint = document.createElement("div");
          hint.className = "muted small";
          hint.textContent = descText;
          fieldGroup.appendChild(hint);
        }

        row.appendChild(fieldGroup);
        inputsByKey.set(key, { item, input });
      }

      form.appendChild(row);
    }

    const actionRow = document.createElement("div");
    actionRow.className = "action-row";
    const saveBtn = document.createElement("button");
    saveBtn.type = "submit";
    saveBtn.className = "tool-btn primary";
    saveBtn.dataset.modAction = "save-settings";
    saveBtn.textContent = t("ModulesBtnSaveSettings");
    const statusEl = document.createElement("span");
    statusEl.className = "inline-status hidden";
    actionRow.append(saveBtn, statusEl);
    form.appendChild(actionRow);

    form.addEventListener("submit", (e) => {
      e.preventDefault();
      const patch = {};
      for (const [key, { item, input }] of inputsByKey.entries()) {
        if (item.type === "boolean") {
          patch[key] = Boolean(input.checked);
        } else if (item.type === "integer") {
          patch[key] = Number.parseInt(input.value, 10);
        } else if (item.type === "number") {
          patch[key] = Number.parseFloat(input.value);
        } else {
          patch[key] = input.value;
        }
      }

      runCommand(
        saveBtn,
        async () => {
          statusEl.className = "inline-status info";
          statusEl.textContent = t("ModulesSavingSettings");
          await modulesApi.updateSettings(mod.id, patch);
          statusEl.className = "inline-status ok";
          statusEl.textContent = t("ModulesSettingsSaved");
          showToast(t("ModulesSettingsSaved"), "ok");
          await reload();
        },
        (err) => {
          statusEl.className = "inline-status err";
          statusEl.textContent = formatError(err);
        }
      );
    });

    wrap.appendChild(form);
    return wrap;
  }

  function renderCommandsSection(mod) {
    const cmds = Array.isArray(mod.declaredCommands) ? mod.declaredCommands : [];
    if (cmds.length === 0) return null;

    const details = document.createElement("details");
    details.className = "mod-details";
    const summary = document.createElement("summary");
    summary.textContent = `${t("ModulesCommandsHeading")} (${cmds.length})`;
    details.appendChild(summary);

    const body = document.createElement("div");
    body.className = "stack mod-details-body";

    for (const cmd of cmds) {
      const row = document.createElement("div");
      row.className = "mod-cmd-row stack";
      const cmdTitle = resolveModuleText(mod, cmd.titleKey, cmd.title || cmd.id);
      const cmdDesc = cmd.descriptionKey || cmd.description
        ? resolveModuleText(mod, cmd.descriptionKey, cmd.description || "")
        : "";
      row.innerHTML = `
        <div class="inline-form" style="justify-content:space-between;">
          <div>
            <strong>${escapeHtml(cmdTitle)}</strong>
            <span class="mono muted small" style="margin-left:6px;">${escapeHtml(cmd.id)}</span>
            ${cmdDesc ? `<div class="muted small">${escapeHtml(cmdDesc)}</div>` : ""}
          </div>
        </div>
      `;

      const controls = document.createElement("div");
      controls.className = "inline-form";
      const argsInput = document.createElement("input");
      argsInput.type = "text";
      argsInput.className = "field-input mono grow";
      argsInput.value = "{}";
      argsInput.placeholder = '{"text": "hello"}';
      const runBtn = document.createElement("button");
      runBtn.type = "button";
      runBtn.className = "tool-btn";
      runBtn.disabled = mod.state !== "Running";
      runBtn.textContent = t("ModulesBtnRunCommand");
      controls.append(argsInput, runBtn);

      const outputEl = document.createElement("pre");
      outputEl.className = "mod-cmd-output hidden";

      runBtn.addEventListener("click", () => {
        let parsedArgs = {};
        try {
          parsedArgs = argsInput.value.trim() ? JSON.parse(argsInput.value) : {};
        } catch {
          outputEl.classList.remove("hidden");
          outputEl.textContent = t("ModulesCommandInvalidJson");
          return;
        }
        runCommand(
          runBtn,
          async () => {
            const res = await modulesApi.invokeCommand(mod.id, cmd.id, parsedArgs);
            outputEl.classList.remove("hidden");
            outputEl.textContent = JSON.stringify(res?.result ?? res, null, 2);
          },
          (err) => {
            outputEl.classList.remove("hidden");
            outputEl.textContent = formatError(err);
          }
        );
      });

      row.append(controls, outputEl);
      body.appendChild(row);
    }

    details.appendChild(body);
    return details;
  }

  function renderLogsSection(mod) {
    const logs = Array.isArray(mod.recentLogs) ? mod.recentLogs : [];
    const crashes = Array.isArray(mod.crashHistory) ? mod.crashHistory : [];
    const details = document.createElement("details");
    details.className = "mod-details";
    const summary = document.createElement("summary");
    summary.textContent = `${t("ModulesLogsHeading")} (${logs.length})`;
    details.appendChild(summary);

    const body = document.createElement("div");
    body.className = "stack mod-details-body";

    if (crashes.length > 0) {
      const crashBox = document.createElement("div");
      crashBox.className = "inline-status err";
      crashBox.textContent = t("ModulesCrashHistoryCount", crashes.length);
      body.appendChild(crashBox);
    }

    if (logs.length === 0) {
      const empty = document.createElement("div");
      empty.className = "muted small";
      empty.textContent = t("ModulesLogsEmpty");
      body.appendChild(empty);
    } else {
      const pre = document.createElement("pre");
      pre.className = "mod-log-view";
      pre.textContent = logs
        .slice(-50)
        .map((l) => `[${l.timestampUtc || ""}] [${l.level || "info"}/${l.source || "host"}] ${l.message || ""}`)
        .join("\n");
      body.appendChild(pre);
    }

    details.appendChild(body);
    return details;
  }

  function renderModuleCard(mod) {
    const card = document.createElement("div");
    card.className = "card mod-card";
    card.dataset.moduleId = mod.id;

    const displayName = resolveModuleText(mod, mod.nameKey, mod.name || mod.id);
    const displayDesc = mod.descriptionKey || mod.description
      ? resolveModuleText(mod, mod.descriptionKey, mod.description || "")
      : "";
    const badge = stateBadgeMeta(mod.state);
    const isRunning = mod.state === "Running";
    const isDisabled = mod.state === "Disabled";

    const caps = Array.isArray(mod.declaredCapabilities) ? mod.declaredCapabilities : [];
    const grantedSet = new Set(Array.isArray(mod.grantedCapabilities) ? mod.grantedCapabilities : []);

    const head = document.createElement("div");
    head.className = "card-head card-head-row";
    head.innerHTML = `
      <div class="mod-card-title-group">
        <strong>${escapeHtml(displayName)}</strong>
        <span class="mono muted small">${escapeHtml(mod.id)}</span>
        <span class="mod-meta-pill">v${escapeHtml(mod.version)}</span>
        <span class="mod-state-badge ${badge.cls}" data-module-state="${escapeHtml(mod.state)}">${escapeHtml(badge.label)}</span>
      </div>
      <div class="action-row" data-mod-actions></div>
    `;

    const actionsEl = head.querySelector("[data-mod-actions]");
    if (!isRunning) {
      const enableBtn = document.createElement("button");
      enableBtn.type = "button";
      enableBtn.className = "tool-btn primary";
      enableBtn.dataset.modAction = "enable";
      enableBtn.disabled = isDisabled;
      enableBtn.textContent = t("ModulesBtnEnable");
      enableBtn.addEventListener("click", () => {
        runCommand(
          enableBtn,
          async () => {
            await modulesApi.enable(mod.id);
            showToast(t("ModulesEnabledToast", displayName), "ok");
            await reload();
          },
          (err) => showToast(formatError(err), "err")
        );
      });
      actionsEl.appendChild(enableBtn);
    } else {
      const healthBtn = document.createElement("button");
      healthBtn.type = "button";
      healthBtn.className = "tool-btn";
      healthBtn.dataset.modAction = "health";
      healthBtn.textContent = t("ModulesBtnCheckHealth");
      healthBtn.addEventListener("click", () => {
        runCommand(
          healthBtn,
          async () => {
            await modulesApi.checkHealth(mod.id);
            showToast(t("ModulesHealthOkToast"), "ok");
            await reload();
          },
          (err) => showToast(formatError(err), "err")
        );
      });

      const disableBtn = document.createElement("button");
      disableBtn.type = "button";
      disableBtn.className = "tool-btn";
      disableBtn.dataset.modAction = "disable";
      disableBtn.textContent = t("ModulesBtnDisable");
      disableBtn.addEventListener("click", () => {
        runCommand(
          disableBtn,
          async () => {
            await modulesApi.disable(mod.id);
            showToast(t("ModulesDisabledToast", displayName), "ok");
            await reload();
          },
          (err) => showToast(formatError(err), "err")
        );
      });

      actionsEl.append(healthBtn, disableBtn);
    }

    const uninstallBtn = document.createElement("button");
    uninstallBtn.type = "button";
    uninstallBtn.className = "tool-btn danger";
    uninstallBtn.dataset.modAction = "uninstall";
    uninstallBtn.textContent = t("ModulesBtnUninstall");
    uninstallBtn.addEventListener("click", () => {
      if (!window.confirm(t("ModulesConfirmUninstall", displayName))) return;
      runCommand(
        uninstallBtn,
        async () => {
          await modulesApi.uninstall(mod.id);
          showToast(t("ModulesUninstalledToast", displayName), "ok");
          await reload();
        },
        (err) => showToast(formatError(err), "err")
      );
    });
    actionsEl.appendChild(uninstallBtn);

    const body = document.createElement("div");
    body.className = "card-body stack";

    if (displayDesc) {
      const descEl = document.createElement("div");
      descEl.className = "muted small";
      descEl.textContent = displayDesc;
      body.appendChild(descEl);
    }

    const metaTable = document.createElement("div");
    metaTable.className = "mod-meta-grid";
    metaTable.innerHTML = `
      <div><span class="muted small">${escapeHtml(t("ModulesFieldAuthor"))}:</span> <span>${escapeHtml(mod.author)}</span></div>
      <div><span class="muted small">${escapeHtml(t("ModulesFieldTrust"))}:</span> <span>${escapeHtml(trustTierLabel(mod.trustTier))}</span></div>
      <div><span class="muted small">${escapeHtml(t("ModulesFieldLayer"))}:</span> <span class="mono">${escapeHtml(mod.executionKind)}</span></div>
      <div><span class="muted small">${escapeHtml(t("ModulesFieldRestarts"))}:</span> <span class="mono">${escapeHtml(String(mod.restartCount ?? 0))} / ${escapeHtml(String(mod.maxAutoRestarts ?? 3))}</span></div>
      ${mod.processId ? `<div><span class="muted small">PID:</span> <span class="mono">${escapeHtml(String(mod.processId))}</span></div>` : ""}
      ${mod.signatureKeyId ? `<div><span class="muted small">${escapeHtml(t("ModulesFieldKeyId"))}:</span> <span class="mono">${escapeHtml(mod.signatureKeyId)}</span></div>` : ""}
    `;
    body.appendChild(metaTable);

    if (mod.reportedStatus) {
      const statusBox = document.createElement("div");
      statusBox.className = `inline-status ${mod.reportedStatus.health === "healthy" ? "ok" : "warn"}`;
      statusBox.textContent = `${t("ModulesFieldReportedStatus")}: [${mod.reportedStatus.health}] ${mod.reportedStatus.summary || ""}`;
      body.appendChild(statusBox);
    }

    if (mod.disabledReason) {
      const reasonBox = document.createElement("div");
      reasonBox.className = "inline-status err";
      reasonBox.textContent = `${t("ModulesFieldDisabledReason")}: ${mod.disabledReason}`;
      body.appendChild(reasonBox);
    } else if (mod.lastError) {
      const errBox = document.createElement("div");
      errBox.className = "inline-status err";
      errBox.textContent = `${t("ModulesFieldLastError")}: ${mod.lastError}`;
      body.appendChild(errBox);
    }

    const capsWrap = document.createElement("div");
    capsWrap.className = "mod-caps-row";
    const capHeading = document.createElement("span");
    capHeading.className = "muted small";
    capHeading.textContent = `${t("ModulesFieldCapabilities")}:`;
    capsWrap.appendChild(capHeading);
    if (caps.length === 0) {
      const none = document.createElement("span");
      none.className = "muted small";
      none.textContent = t("ModulesCapabilitiesNone");
      capsWrap.appendChild(none);
    } else {
      for (const cap of caps) {
        const pill = document.createElement("span");
        pill.className = grantedSet.has(cap) ? "mod-cap-pill granted" : "mod-cap-pill";
        pill.textContent = capabilityLabel(cap);
        pill.title = cap;
        capsWrap.appendChild(pill);
      }
    }
    body.appendChild(capsWrap);

    const settingsForm = renderSettingsForm(mod);
    if (settingsForm) body.appendChild(settingsForm);

    const commandsSection = renderCommandsSection(mod);
    if (commandsSection) body.appendChild(commandsSection);

    body.appendChild(renderLogsSection(mod));

    card.append(head, body);
    return card;
  }

  function render() {
    container.innerHTML = "";
    container.appendChild(renderInstallCard());

    if (!loadedOnce) return;

    if (modules.length === 0) {
      const emptyCard = document.createElement("div");
      emptyCard.className = "card";
      emptyCard.id = "modulesEmptyCard";
      emptyCard.innerHTML = `
        <div class="card-body">
          <div class="muted">${escapeHtml(t("ModulesEmpty"))}</div>
        </div>
      `;
      container.appendChild(emptyCard);
      return;
    }

    const listWrap = document.createElement("div");
    listWrap.className = "stack";
    listWrap.id = "modulesList";
    for (const mod of modules) {
      listWrap.appendChild(renderModuleCard(mod));
    }
    container.appendChild(listWrap);
  }

  return { reload, render };
}
