import { runCommand, wizardApi } from "../api.js";
import { getLocale, loadLocale, t, tError } from "../i18n.js";
import { openFolderBrowserModal } from "./folder-browser-modal.js";

function escapeHtml(s) {
  return String(s ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

function resolveBrowserUrl(port, bindMode) {
  const proto = window.location.protocol === "https:" ? "https:" : "http:";
  const host = window.location.hostname || "127.0.0.1";
  const isLocalHost = host === "127.0.0.1" || host === "localhost" || host === "::1";
  const targetHost = bindMode === "local" && !isLocalHost ? "127.0.0.1" : host;
  return `${proto}//${targetHost}:${port}/`;
}

/**
 * Opens the 5-step Setup Wizard overlay in either "first-run" or "rerun" mode.
 * Steps: 0=Password, 1=Network, 2=Archive, 3=Autostart, 4=Done.
 */
export async function openSetupWizard({ mode = "first-run", onComplete = null } = {}) {
  const overlay = document.getElementById("setupWizardOverlay");
  const card = document.getElementById("setupWizardCard");
  if (!overlay || !card) return;

  const isRerun = mode === "rerun";
  const status = await wizardApi.status();

  const state = {
    step: !isRerun && status.hasPassword ? 1 : 0,
    error: "",
    // Re-run mode: password & archive steps default collapsed; network & autostart default expanded.
    // First-run mode: password & archive steps default expanded (required).
    passwordExpanded: !isRerun,
    archiveExpanded: !isRerun,
    verifyingFor: null, // "password" | "archive" | null
    verifiedCurrentPassword: "",
    verifyInput: "",
    verifyError: "",
    newPassword: "",
    confirmPassword: "",
    port: Number(status.savedPort ?? status.port ?? 5080),
    bindMode: (status.savedBindMode || (isRerun ? "local" : "server")) === "server" ? "server" : "local",
    archivePath: status.primaryArchivePath || "",
    archiveProbe: null,
    autostartEnabled: Boolean(status.autostartEnabled),
    applyResult: null
  };

  function closeWizard() {
    overlay.classList.add("hidden");
    card.innerHTML = "";
  }

  async function probeArchivePath(pathVal) {
    const trimmed = (pathVal || "").trim();
    if (!trimmed) {
      state.archiveProbe = null;
      return;
    }
    try {
      state.archiveProbe = await wizardApi.probeArchive(trimmed);
    } catch (_) {
      state.archiveProbe = null;
    }
  }

  function renderStepBody(bodyEl) {
    bodyEl.innerHTML = "";
    const step = state.step;

    if (step === 0) {
      // Step 1: Password
      if (!isRerun && status.hasPassword) {
        bodyEl.innerHTML = `<div class="inline-status ok">${escapeHtml(t("WizardPasswordEnvSkipped"))}</div>`;
        return;
      }

      if (isRerun && !state.passwordExpanded) {
        renderCollapsedStep(bodyEl, "password", t("WizardPasswordSummary"));
        return;
      }

      if (isRerun) {
        const warn = document.createElement("div");
        warn.className = "inline-status info";
        warn.id = "wizPasswordConsequence";
        warn.textContent = t("WizardPasswordConsequence");
        bodyEl.appendChild(warn);
      }

      const pwdGroup = document.createElement("div");
      pwdGroup.className = "field-group";
      pwdGroup.innerHTML = `
        <label for="wizNewPassword">${escapeHtml(isRerun ? t("AppLockLabelNewPassword") : t("LoginPassword"))}</label>
        <input id="wizNewPassword" type="password" class="field-input" autocomplete="new-password" minlength="8" value="${escapeHtml(state.newPassword)}" />
      `;
      const confirmGroup = document.createElement("div");
      confirmGroup.className = "field-group";
      confirmGroup.innerHTML = `
        <label for="wizConfirmPassword">${escapeHtml(t("AppLockLabelConfirmPassword"))}</label>
        <input id="wizConfirmPassword" type="password" class="field-input" autocomplete="new-password" minlength="8" value="${escapeHtml(state.confirmPassword)}" />
      `;
      pwdGroup.querySelector("#wizNewPassword").addEventListener("input", (e) => { state.newPassword = e.target.value; });
      confirmGroup.querySelector("#wizConfirmPassword").addEventListener("input", (e) => { state.confirmPassword = e.target.value; });
      bodyEl.append(pwdGroup, confirmGroup);
      return;
    }

    if (step === 1) {
      // Step 2: Network & Listening (default expanded in both modes)
      bodyEl.innerHTML = `
        <div class="form-row">
          <label for="wizNetworkPort">${escapeHtml(t("ServerNetworkPortLabel"))}</label>
          <input id="wizNetworkPort" type="number" min="1" max="65535" class="field-input mono" style="width:120px" value="${state.port}" />
        </div>
        <div class="form-row">
          <label for="wizNetworkBind">${escapeHtml(t("ServerNetworkBindLabel"))}</label>
          <select id="wizNetworkBind" class="field-select">
            <option value="server" ${state.bindMode === "server" ? "selected" : ""}>${escapeHtml(t("ServerNetworkBindLan"))}</option>
            <option value="local" ${state.bindMode === "local" ? "selected" : ""}>${escapeHtml(t("ServerNetworkBindLocal"))}</option>
          </select>
        </div>
        <div class="muted small">${escapeHtml(t("ServerNetworkLanHint"))}</div>
      `;
      bodyEl.querySelector("#wizNetworkPort").addEventListener("input", (e) => { state.port = Number(e.target.value); });
      bodyEl.querySelector("#wizNetworkBind").addEventListener("change", (e) => { state.bindMode = e.target.value; });
      return;
    }

    if (step === 2) {
      // Step 3: Archive Directory
      if (isRerun && !state.archiveExpanded) {
        renderCollapsedStep(bodyEl, "archive", state.archivePath || t("WizardArchiveSummaryEmpty"));
        return;
      }

      if (isRerun) {
        const warn = document.createElement("div");
        warn.className = "inline-status info";
        warn.id = "wizArchiveConsequence";
        warn.textContent = t("WizardArchiveConsequence");
        bodyEl.appendChild(warn);
      }

      const row = document.createElement("div");
      row.className = "inline-form";
      row.innerHTML = `
        <input id="wizArchivePath" type="text" class="field-input mono grow" placeholder="${escapeHtml(t("FieldRootPath"))}" value="${escapeHtml(state.archivePath)}" />
        <button type="button" class="tool-btn" id="wizArchiveBrowseBtn">${escapeHtml(t("BtnBrowseDir"))}</button>
      `;
      const probeBanner = document.createElement("div");
      probeBanner.id = "wizArchiveProbeBanner";
      probeBanner.className = state.archiveProbe?.hasExistingArchive ? "inline-status ok" : "inline-status hidden";
      probeBanner.textContent = state.archiveProbe?.hasExistingArchive ? t("WizardArchiveExistingFound") : "";

      const input = row.querySelector("#wizArchivePath");
      input.addEventListener("input", (e) => {
        state.archivePath = e.target.value;
      });
      input.addEventListener("blur", async () => {
        await probeArchivePath(state.archivePath);
        probeBanner.className = state.archiveProbe?.hasExistingArchive ? "inline-status ok" : "inline-status hidden";
        probeBanner.textContent = state.archiveProbe?.hasExistingArchive ? t("WizardArchiveExistingFound") : "";
      });
      row.querySelector("#wizArchiveBrowseBtn").addEventListener("click", () => {
        openFolderBrowserModal({
          initialPath: state.archivePath || "",
          onSelect: async (selectedPath) => {
            state.archivePath = selectedPath;
            input.value = selectedPath;
            await probeArchivePath(selectedPath);
            probeBanner.className = state.archiveProbe?.hasExistingArchive ? "inline-status ok" : "inline-status hidden";
            probeBanner.textContent = state.archiveProbe?.hasExistingArchive ? t("WizardArchiveExistingFound") : "";
          }
        });
      });

      bodyEl.append(row, probeBanner);
      return;
    }

    if (step === 3) {
      // Step 4: Autostart (default expanded in both modes)
      if (!status.autostartSupported) {
        bodyEl.innerHTML = `<div class="muted">${escapeHtml(t("WizardAutostartUnsupported"))}</div>`;
        return;
      }
      bodyEl.innerHTML = `
        <div class="muted small">${escapeHtml(t("ServerAutostartHint"))}</div>
        <label class="check-row">
          <input type="checkbox" id="wizAutostartCheck" ${state.autostartEnabled ? "checked" : ""} />
          <span>${escapeHtml(t("ServerAutostartEnableLabel"))}</span>
        </label>
      `;
      bodyEl.querySelector("#wizAutostartCheck").addEventListener("change", (e) => {
        state.autostartEnabled = Boolean(e.target.checked);
      });
      return;
    }

    // Step 5: Done
    const res = state.applyResult || {};
    const localUrl = res.localUrl || `http://127.0.0.1:${state.port}/`;
    const lanUrls = Array.isArray(res.lanUrls) ? res.lanUrls : [];
    const targetUrl = resolveBrowserUrl(res.port || state.port, res.bindMode || state.bindMode);

    const sub = document.createElement("div");
    sub.className = "muted";
    sub.textContent = res.restarting ? t("WizardDoneRestartHint") : t("WizardDoneSubtitle");
    bodyEl.appendChild(sub);

    const tbl = document.createElement("table");
    tbl.className = "kv-table";
    const localTr = document.createElement("tr");
    localTr.innerHTML = `<th>${escapeHtml(t("WizardDoneLocalLabel"))}</th><td><a class="mono" href="${escapeHtml(localUrl)}">${escapeHtml(localUrl)}</a></td>`;
    tbl.appendChild(localTr);

    if (lanUrls.length > 0) {
      const lanTr = document.createElement("tr");
      const links = lanUrls.map((u) => `<div><a class="mono" href="${escapeHtml(u)}">${escapeHtml(u)}</a></div>`).join("");
      lanTr.innerHTML = `<th>${escapeHtml(t("WizardDoneLanLabel"))}</th><td>${links}</td>`;
      tbl.appendChild(lanTr);
    }
    bodyEl.appendChild(tbl);

    if (res.restarting) {
      const linkBtn = document.createElement("a");
      linkBtn.className = "tool-btn primary full-width";
      linkBtn.id = "wizDoneNewUrlBtn";
      linkBtn.href = targetUrl;
      linkBtn.textContent = t("ServerNetworkOpenNewUrl");
      bodyEl.appendChild(linkBtn);
    }
  }

  function renderCollapsedStep(bodyEl, kind, summaryText) {
    const box = document.createElement("div");
    box.className = "wizard-collapsed-box";
    box.id = kind === "password" ? "wizCollapsedPassword" : "wizCollapsedArchive";

    const summary = document.createElement("div");
    summary.className = "mono";
    summary.textContent = summaryText;

    const warn = document.createElement("div");
    warn.className = "muted small";
    warn.textContent = t("WizardCollapseWarn");

    const actionRow = document.createElement("div");
    actionRow.className = "action-row";
    const modifyBtn = document.createElement("button");
    modifyBtn.type = "button";
    modifyBtn.className = "tool-btn";
    modifyBtn.id = kind === "password" ? "wizExpandPasswordBtn" : "wizExpandArchiveBtn";
    modifyBtn.textContent = t("WizardBtnModify");
    modifyBtn.addEventListener("click", () => {
      if (state.verifiedCurrentPassword) {
        if (kind === "password") state.passwordExpanded = true;
        else state.archiveExpanded = true;
        render();
      } else {
        state.verifyingFor = kind;
        state.verifyError = "";
        render();
      }
    });
    actionRow.appendChild(modifyBtn);
    box.append(summary, warn, actionRow);

    if (state.verifyingFor === kind) {
      const verifyBox = document.createElement("div");
      verifyBox.className = "stack";
      verifyBox.style.paddingTop = "6px";
      verifyBox.innerHTML = `
        <div class="small">${escapeHtml(t("WizardVerifyCurrentPwdHint"))}</div>
        <div class="inline-form">
          <input id="wizVerifyPwdInput" type="password" class="field-input grow" autocomplete="current-password" value="${escapeHtml(state.verifyInput)}" />
          <button type="button" class="tool-btn primary" id="wizVerifyPwdBtn">${escapeHtml(t("WizardBtnVerifyPwd"))}</button>
        </div>
        ${state.verifyError ? `<div class="inline-status err">${escapeHtml(state.verifyError)}</div>` : ""}
      `;
      const vInput = verifyBox.querySelector("#wizVerifyPwdInput");
      vInput.addEventListener("input", (e) => { state.verifyInput = e.target.value; });
      verifyBox.querySelector("#wizVerifyPwdBtn").addEventListener("click", (e) => {
        runCommand(
          e.currentTarget,
          async () => {
            await wizardApi.verifyPassword(state.verifyInput);
            state.verifiedCurrentPassword = state.verifyInput;
            state.verifyInput = "";
            state.verifyError = "";
            state.verifyingFor = null;
            if (kind === "password") state.passwordExpanded = true;
            else state.archiveExpanded = true;
            render();
          },
          (err) => {
            state.verifyError = tError(err.code) || err.message;
            render();
          }
        );
      });
      box.appendChild(verifyBox);
    }

    bodyEl.appendChild(box);
  }

  function validateCurrentStep() {
    state.error = "";
    if (state.step === 0) {
      if (!isRerun && !status.hasPassword) {
        if (state.newPassword.length < 8) {
          state.error = tError("PASSWORD_TOO_SHORT");
          return false;
        }
        if (state.newPassword !== state.confirmPassword) {
          state.error = tError("PASSWORD_MISMATCH");
          return false;
        }
      } else if (isRerun && state.passwordExpanded && (state.newPassword || state.confirmPassword)) {
        if (state.newPassword.length < 8) {
          state.error = tError("PASSWORD_TOO_SHORT");
          return false;
        }
        if (state.newPassword !== state.confirmPassword) {
          state.error = tError("PASSWORD_MISMATCH");
          return false;
        }
      }
    } else if (state.step === 1) {
      if (!Number.isInteger(state.port) || state.port < 1 || state.port > 65535) {
        state.error = t("ServerNetworkInvalidPort");
        return false;
      }
    } else if (state.step === 2) {
      if (!isRerun && !state.archivePath.trim()) {
        state.error = t("WizardArchiveRequired");
        return false;
      }
    }
    return true;
  }

  async function submitApply(btnEl) {
    state.error = "";
    const payload = {
      port: state.port,
      bindMode: state.bindMode
    };
    if (status.autostartSupported) {
      payload.autostartEnabled = state.autostartEnabled;
    }
    if (!isRerun) {
      if (!status.hasPassword) payload.newPassword = state.newPassword;
      payload.archivePath = state.archivePath.trim();
    } else {
      if (state.passwordExpanded && state.newPassword) {
        payload.currentPassword = state.verifiedCurrentPassword;
        payload.newPassword = state.newPassword;
      }
      if (state.archiveExpanded && state.archivePath.trim()) {
        payload.currentPassword = state.verifiedCurrentPassword;
        payload.archivePath = state.archivePath.trim();
      }
    }

    await runCommand(
      btnEl,
      async () => {
        const res = await wizardApi.apply(payload);
        state.applyResult = res;
        state.step = 4;
        render();
      },
      (err) => {
        state.error = err.code && err.code !== "UNKNOWN" ? tError(err.code) : (err.message || tError("UNKNOWN"));
        render();
      }
    );
  }

  function render() {
    card.innerHTML = "";
    const curLang = getLocale();

    // Header
    const head = document.createElement("div");
    head.className = "login-head login-head-row";
    const titleSpan = document.createElement("span");
    titleSpan.style.display = "inline-flex";
    titleSpan.style.alignItems = "center";
    titleSpan.style.gap = "6px";
    titleSpan.innerHTML = `<svg class="pcl-icon sm" aria-hidden="true"><use href="/icons/pcl-icons.svg#pcl-setup"></use></svg><span>${escapeHtml(t(isRerun ? "WizardTitleRerun" : "WizardTitleFirstRun"))}</span>`;

    const langGroup = document.createElement("div");
    langGroup.className = "login-lang-group";
    for (const [code, label] of [["zh-CN", "简"], ["en-US", "EN"], ["zh-HK", "繁"]]) {
      const b = document.createElement("button");
      b.type = "button";
      b.className = `login-lang-btn${curLang === code ? " active" : ""}`;
      b.textContent = label;
      b.addEventListener("click", async () => {
        await loadLocale(code);
        render();
      });
      langGroup.appendChild(b);
    }
    head.append(titleSpan, langGroup);

    // Step indicator
    const stepsBar = document.createElement("div");
    stepsBar.className = "wizard-steps";
    const stepLabels = [
      t("WizardStepPassword"),
      t("WizardStepNetwork"),
      t("WizardStepArchive"),
      t("WizardStepAutostart"),
      t("WizardStepDone")
    ];
    stepLabels.forEach((lbl, idx) => {
      const pill = document.createElement("span");
      pill.className = `wizard-step-pill${idx === state.step ? " active" : idx < state.step ? " done" : ""}`;
      pill.textContent = `${idx + 1}. ${lbl}`;
      stepsBar.appendChild(pill);
    });

    // Body
    const body = document.createElement("div");
    body.className = "wizard-body";
    renderStepBody(body);

    if (state.error) {
      const errEl = document.createElement("div");
      errEl.className = "inline-status err";
      errEl.textContent = state.error;
      body.appendChild(errEl);
    }

    // Footer
    const footer = document.createElement("div");
    footer.className = "wizard-footer";
    const leftActs = document.createElement("div");
    leftActs.className = "action-row";
    const rightActs = document.createElement("div");
    rightActs.className = "action-row";

    if (isRerun && state.step < 4) {
      const cancelBtn = document.createElement("button");
      cancelBtn.type = "button";
      cancelBtn.className = "tool-btn";
      cancelBtn.id = "wizCancelBtn";
      cancelBtn.textContent = t("BtnCancel");
      cancelBtn.addEventListener("click", () => closeWizard());
      leftActs.appendChild(cancelBtn);
    }

    if (state.step > 0 && state.step < 4) {
      const prevBtn = document.createElement("button");
      prevBtn.type = "button";
      prevBtn.className = "tool-btn";
      prevBtn.textContent = t("WizardBtnPrev");
      prevBtn.addEventListener("click", () => {
        state.error = "";
        state.step = Math.max(0, state.step - 1);
        render();
      });
      leftActs.appendChild(prevBtn);
    }

    if (state.step < 3) {
      const canSkip = isRerun || state.step === 1;
      if (canSkip) {
        const skipBtn = document.createElement("button");
        skipBtn.type = "button";
        skipBtn.className = "tool-btn";
        skipBtn.textContent = t("WizardBtnSkip");
        skipBtn.addEventListener("click", () => {
          state.error = "";
          state.step += 1;
          render();
        });
        rightActs.appendChild(skipBtn);
      }

      const nextBtn = document.createElement("button");
      nextBtn.type = "button";
      nextBtn.className = "tool-btn primary";
      nextBtn.id = "wizNextBtn";
      nextBtn.textContent = t("WizardBtnNext");
      nextBtn.addEventListener("click", () => {
        if (!validateCurrentStep()) {
          render();
          return;
        }
        state.step += 1;
        render();
      });
      rightActs.appendChild(nextBtn);
    } else if (state.step === 3) {
      const finishBtn = document.createElement("button");
      finishBtn.type = "button";
      finishBtn.className = "tool-btn primary";
      finishBtn.id = "wizFinishBtn";
      finishBtn.textContent = t("WizardBtnFinish");
      finishBtn.addEventListener("click", () => submitApply(finishBtn));
      rightActs.appendChild(finishBtn);
    } else {
      // Step 5 (Done)
      if (!state.applyResult?.restarting) {
        const enterBtn = document.createElement("button");
        enterBtn.type = "button";
        enterBtn.className = "tool-btn primary";
        enterBtn.id = "wizEnterAppBtn";
        enterBtn.textContent = t("WizardBtnEnterApp");
        enterBtn.addEventListener("click", async () => {
          closeWizard();
          if (onComplete) await onComplete(state.applyResult);
        });
        rightActs.appendChild(enterBtn);
      }
    }

    footer.append(leftActs, rightActs);
    card.append(head, stepsBar, body, footer);
  }

  overlay.classList.remove("hidden");
  render();
}
