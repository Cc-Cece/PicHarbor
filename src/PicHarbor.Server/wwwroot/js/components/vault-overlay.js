import { runCommand, vaultApi } from "../api.js";
import { onLocaleChange, t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { showToast } from "./modal-stack.js";
import { clearAllGalleryCache } from "./gallery-cache.js";
import { createLoadingOverlay } from "./loading-indicator.js";

let vaultStatus = {
  supported: false,
  serviceAvailable: false,
  hasPassword: false,
  isUnlocked: false,
  totpBound: false,
  protectedRoots: [],
  lockoutRemainingSeconds: 0,
  idleTimeoutMinutes: 0,
  operationInProgress: false
};

let overlayEl = null;
let mode = "unlock"; // "unlock" | "totp"
let lockoutTimer = null;
let lockoutRemaining = 0;
let idleTimer = null;
let lastActivityAt = Date.now();
let initialized = false;
const listeners = new Set();

export function getVaultStatus() {
  return vaultStatus;
}

export function onVaultStatusChange(fn) {
  listeners.add(fn);
  return () => listeners.delete(fn);
}

function notifyListeners() {
  for (const fn of listeners) {
    try {
      fn(vaultStatus);
    } catch (_) {}
  }
}

function updateTopbarLockButton() {
  const btn = document.getElementById("vaultLockBtn");
  if (!btn) return;
  const visible = Boolean(
    store.authenticated
    && vaultStatus.supported
    && vaultStatus.serviceAvailable
    && vaultStatus.hasPassword
    && vaultStatus.isUnlocked
  );
  btn.classList.toggle("hidden", !visible);
  btn.title = t("AppLockBtnLockNow");
}

function resetIdleTimer() {
  lastActivityAt = Date.now();
}

function configureIdleMonitor() {
  if (idleTimer) {
    clearInterval(idleTimer);
    idleTimer = null;
  }
  const mins = Number(vaultStatus.idleTimeoutMinutes) || 0;
  if (!vaultStatus.supported || !vaultStatus.hasPassword || !vaultStatus.isUnlocked || mins <= 0) {
    return;
  }
  lastActivityAt = Date.now();
  idleTimer = setInterval(async () => {
    if (!store.authenticated || !vaultStatus.isUnlocked) return;
    const elapsedMs = Date.now() - lastActivityAt;
    if (elapsedMs >= mins * 60 * 1000) {
      clearInterval(idleTimer);
      idleTimer = null;
      try {
        await lockVaultNow();
      } catch (_) {}
    }
  }, 15000);
}

function ensureOverlay() {
  if (overlayEl) return overlayEl;
  overlayEl = document.createElement("div");
  overlayEl.id = "vaultOverlay";
  overlayEl.className = "login-overlay vault-overlay hidden";
  document.body.appendChild(overlayEl);
  return overlayEl;
}

function closeOpenLightboxIfAny() {
  const lb = document.getElementById("lightboxOverlay");
  if (lb && !lb.classList.contains("hidden")) {
    const closeBtn = lb.querySelector(".lb-close");
    if (closeBtn) closeBtn.click();
    else lb.classList.add("hidden");
  }
}

function startLockoutCountdown(seconds, errEl, submitBtn) {
  if (lockoutTimer) {
    clearInterval(lockoutTimer);
    lockoutTimer = null;
  }
  lockoutRemaining = Math.max(0, Number(seconds) || 0);
  if (lockoutRemaining <= 0) return;

  const updateText = () => {
    if (errEl) {
      errEl.textContent = t("VaultLockedOutCountdown", lockoutRemaining);
    }
    if (submitBtn) {
      submitBtn.disabled = lockoutRemaining > 0;
    }
  };
  updateText();
  lockoutTimer = setInterval(() => {
    lockoutRemaining -= 1;
    if (lockoutRemaining <= 0) {
      clearInterval(lockoutTimer);
      lockoutTimer = null;
      if (errEl) errEl.textContent = "";
      if (submitBtn) submitBtn.disabled = false;
    } else {
      updateText();
    }
  }, 1000);
}

function renderOverlay(noticeText = "") {
  const host = ensureOverlay();
  host.innerHTML = "";

  const card = document.createElement("div");
  card.className = "login-card";

  const head = document.createElement("div");
  head.className = "login-head login-head-row";
  const titleSpan = document.createElement("span");
  titleSpan.textContent = mode === "totp" ? t("VaultResetTitle") : t("AppLockUnlockTitle");
  head.appendChild(titleSpan);

  const body = document.createElement("div");
  body.className = "login-body";

  if (!vaultStatus.serviceAvailable) {
    const msg = document.createElement("div");
    msg.className = "inline-status err";
    msg.textContent = t("AppLockServiceUnavailable");

    const retryBtn = document.createElement("button");
    retryBtn.type = "button";
    retryBtn.className = "tool-btn primary full-width";
    retryBtn.textContent = t("PairRefresh");
    retryBtn.addEventListener("click", () => {
      runCommand(retryBtn, async () => {
        await refreshVaultStatus();
      });
    });

    const dismissBtn = document.createElement("button");
    dismissBtn.type = "button";
    dismissBtn.className = "tool-btn full-width";
    dismissBtn.textContent = t("VaultContinueReadOnly");
    dismissBtn.addEventListener("click", () => hideVaultUnlockOverlay());

    body.append(msg, retryBtn, dismissBtn);
    card.append(head, body);
    host.appendChild(card);
    return;
  }

  if (noticeText) {
    const notice = document.createElement("div");
    notice.className = "inline-status ok";
    notice.textContent = noticeText;
    body.appendChild(notice);
  }

  if (mode === "unlock") {
    const form = document.createElement("form");
    form.className = "stack";

    const fg = document.createElement("div");
    fg.className = "field-group";
    const lbl = document.createElement("label");
    lbl.textContent = t("VaultPasswordLabel");
    const pwdInput = document.createElement("input");
    pwdInput.type = "password";
    pwdInput.className = "field-input";
    pwdInput.autocomplete = "current-password";
    pwdInput.required = true;
    fg.append(lbl, pwdInput);

    const durGroup = document.createElement("div");
    durGroup.className = "field-group";
    const durLbl = document.createElement("label");
    durLbl.textContent = t("UnlockDurationLabel");
    const durSelect = document.createElement("select");
    durSelect.className = "field-select";
    const presets = [
      ["5", t("UnlockDuration5m")],
      ["10", t("UnlockDuration10m")],
      ["30", t("UnlockDuration30m")],
      ["60", t("UnlockDuration1h")],
      ["120", t("UnlockDuration2h")],
      ["360", t("UnlockDuration6h")],
      ["custom", t("UnlockDurationCustom")],
      ["0", t("UnlockDurationUnlimited")]
    ];
    for (const [val, label] of presets) {
      const opt = document.createElement("option");
      opt.value = val;
      opt.textContent = label;
      durSelect.appendChild(opt);
    }
    const defMin = Number(vaultStatus.defaultUnlockDurationMinutes ?? 30);
    const customInput = document.createElement("input");
    customInput.type = "number";
    customInput.min = "1";
    customInput.max = "525600";
    customInput.className = "field-input mono hidden";
    customInput.placeholder = t("UnlockDurationCustomPlaceholder");
    if (presets.some(([v]) => v === String(defMin))) {
      durSelect.value = String(defMin);
    } else {
      durSelect.value = "custom";
      customInput.value = String(defMin > 0 ? defMin : 45);
      customInput.classList.remove("hidden");
    }
    durSelect.addEventListener("change", () => {
      customInput.classList.toggle("hidden", durSelect.value !== "custom");
      if (durSelect.value === "custom" && !customInput.value) customInput.value = "45";
    });
    durGroup.append(durLbl, durSelect, customInput);

    const errEl = document.createElement("div");
    errEl.className = "login-error";

    const submitBtn = document.createElement("button");
    submitBtn.type = "submit";
    submitBtn.className = "tool-btn primary full-width";
    submitBtn.textContent = t("AppLockBtnUnlock");

    form.append(fg, durGroup, errEl, submitBtn);

    if (vaultStatus.totpBound) {
      const forgotBtn = document.createElement("button");
      forgotBtn.type = "button";
      forgotBtn.className = "tool-btn full-width";
      forgotBtn.textContent = t("VaultForgotPassword");
      forgotBtn.addEventListener("click", () => {
        mode = "totp";
        renderOverlay();
      });
      form.appendChild(forgotBtn);
    }

    const skipBtn = document.createElement("button");
    skipBtn.type = "button";
    skipBtn.className = "tool-btn full-width";
    skipBtn.textContent = t("VaultContinueReadOnly");
    skipBtn.addEventListener("click", () => hideVaultUnlockOverlay());
    form.appendChild(skipBtn);

    form.addEventListener("submit", (e) => {
      e.preventDefault();
      errEl.textContent = "";
      runCommand(
        submitBtn,
        async () => {
          const durationMinutes = durSelect.value === "custom"
            ? Math.max(1, Number(customInput.value) || 30)
            : Number(durSelect.value);
          const updated = await vaultApi.unlock(pwdInput.value, durationMinutes);
          pwdInput.value = "";
          vaultStatus = { ...vaultStatus, ...updated };
          hideVaultUnlockOverlay();
          updateTopbarLockButton();
          configureIdleMonitor();
          notifyListeners();
          const shellMain = document.querySelector("main.shell-main");
          const unlockLoader = createLoadingOverlay(shellMain, { defaultTextKey: "LoadingArchiveAfterUnlock" });
          unlockLoader.show(t("LoadingArchiveAfterUnlock"));
          try {
            await store.loadSettings();
            store.emit("root", store.primaryRoot);
            await store.loadPending().catch(() => {});
          } finally {
            unlockLoader.hide();
          }
          showToast(t("VaultUnlockedToast"), "ok");
        },
        (err) => {
          const sec = err?.payload?.error?.lockoutSeconds || 0;
          if (sec > 0 || err.code === "VAULT_LOCKED_OUT") {
            startLockoutCountdown(sec || 30, errEl, submitBtn);
          } else {
            errEl.textContent = tError(err.code) || err.message;
          }
        }
      );
    });

    if (vaultStatus.lockoutRemainingSeconds > 0) {
      startLockoutCountdown(vaultStatus.lockoutRemainingSeconds, errEl, submitBtn);
    }

    body.appendChild(form);
    setTimeout(() => pwdInput.focus(), 30);
  } else {
    const form = document.createElement("form");
    form.className = "stack";

    const fgCode = document.createElement("div");
    fgCode.className = "field-group";
    const lblCode = document.createElement("label");
    lblCode.textContent = t("VaultTotpCodeLabel");
    const codeInput = document.createElement("input");
    codeInput.type = "text";
    codeInput.inputMode = "numeric";
    codeInput.maxLength = 6;
    codeInput.className = "field-input mono";
    codeInput.placeholder = "000000";
    codeInput.required = true;
    fgCode.append(lblCode, codeInput);

    const fgNew = document.createElement("div");
    fgNew.className = "field-group";
    const lblNew = document.createElement("label");
    lblNew.textContent = t("AppLockLabelNewPassword");
    const newInput = document.createElement("input");
    newInput.type = "password";
    newInput.className = "field-input";
    newInput.minLength = 4;
    newInput.required = true;
    fgNew.append(lblNew, newInput);

    const fgConfirm = document.createElement("div");
    fgConfirm.className = "field-group";
    const lblConfirm = document.createElement("label");
    lblConfirm.textContent = t("AppLockLabelConfirmPassword");
    const confirmInput = document.createElement("input");
    confirmInput.type = "password";
    confirmInput.className = "field-input";
    confirmInput.minLength = 4;
    confirmInput.required = true;
    fgConfirm.append(lblConfirm, confirmInput);

    const errEl = document.createElement("div");
    errEl.className = "login-error";

    const submitBtn = document.createElement("button");
    submitBtn.type = "submit";
    submitBtn.className = "tool-btn primary full-width";
    submitBtn.textContent = t("AppLockBtnResetPassword");

    const backBtn = document.createElement("button");
    backBtn.type = "button";
    backBtn.className = "tool-btn full-width";
    backBtn.textContent = t("AppLockBtnBackToUnlock");
    backBtn.addEventListener("click", () => {
      mode = "unlock";
      renderOverlay();
    });

    form.append(fgCode, fgNew, fgConfirm, errEl, submitBtn, backBtn);

    form.addEventListener("submit", (e) => {
      e.preventDefault();
      errEl.textContent = "";
      if (newInput.value !== confirmInput.value) {
        errEl.textContent = tError("PASSWORD_MISMATCH");
        return;
      }
      runCommand(
        submitBtn,
        async () => {
          await vaultApi.resetPasswordTotp(codeInput.value.trim(), newInput.value);
          mode = "unlock";
          renderOverlay(t("VaultResetSuccessHint"));
        },
        (err) => {
          errEl.textContent = tError(err.code) || err.message;
        }
      );
    });

    body.appendChild(form);
    setTimeout(() => codeInput.focus(), 30);
  }

  card.append(head, body);
  host.appendChild(card);
}

export function openVaultUnlockOverlay() {
  mode = "unlock";
  const host = ensureOverlay();
  renderOverlay();
  host.classList.remove("hidden");
}

export function hideVaultUnlockOverlay() {
  if (lockoutTimer) {
    clearInterval(lockoutTimer);
    lockoutTimer = null;
  }
  if (overlayEl) {
    overlayEl.classList.add("hidden");
  }
}

export async function lockVaultNow() {
  const updated = await vaultApi.lock();
  vaultStatus = { ...vaultStatus, ...updated };
  clearAllGalleryCache();
  closeOpenLightboxIfAny();
  updateTopbarLockButton();
  configureIdleMonitor();
  notifyListeners();
  await store.loadSettings();
  store.emit("root", store.primaryRoot);
  openVaultUnlockOverlay();
  showToast(t("VaultLockedToast"), "info");
}

export async function refreshVaultStatus({ promptIfLocked = true } = {}) {
  const wasUnlocked = vaultStatus.isUnlocked;
  try {
    const res = await vaultApi.status();
    vaultStatus = { ...vaultStatus, ...res };
  } catch (_) {
    vaultStatus = { ...vaultStatus, supported: false, serviceAvailable: false };
  }
  updateTopbarLockButton();
  configureIdleMonitor();
  notifyListeners();

  if (wasUnlocked && !vaultStatus.isUnlocked) {
    clearAllGalleryCache();
  }

  if (vaultStatus.supported && vaultStatus.hasPassword && !wasUnlocked && vaultStatus.isUnlocked && store.authenticated) {
    // Unlocked outside this page (e.g. in WPF) or via the overlay: refresh
    // library state and force views to reload instead of showing stale banners.
    await store.loadSettings().catch(() => {});
    store.emit("root", store.primaryRoot);
    await store.loadPending().catch(() => {});
  }

  if (promptIfLocked
    && store.authenticated
    && vaultStatus.supported
    && vaultStatus.serviceAvailable
    && vaultStatus.hasPassword
    && !vaultStatus.isUnlocked) {
    openVaultUnlockOverlay();
  } else if (vaultStatus.isUnlocked || !vaultStatus.hasPassword) {
    hideVaultUnlockOverlay();
  }
  return vaultStatus;
}

export function initVaultController() {
  if (initialized) return;
  initialized = true;

  const lockBtn = document.getElementById("vaultLockBtn");
  if (lockBtn) {
    lockBtn.addEventListener("click", () => {
      runCommand(lockBtn, async () => {
        await lockVaultNow();
      }, (err) => {
        showToast(tError(err.code) || err.message, "err");
      });
    });
  }

  ["pointerdown", "keydown", "wheel"].forEach((ev) => {
    window.addEventListener(ev, resetIdleTimer, { passive: true });
  });

  // The archive can be unlocked outside this page (WPF): poll while locked
  // and re-check when the tab becomes visible again.
  setInterval(() => {
    if (store.authenticated && vaultStatus.supported && vaultStatus.hasPassword && !vaultStatus.isUnlocked) {
      refreshVaultStatus({ promptIfLocked: false }).catch(() => {});
    }
  }, 5000);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && store.authenticated) {
      refreshVaultStatus({ promptIfLocked: false }).catch(() => {});
    }
  });

  window.addEventListener("picharbor:vault-event", async (e) => {
    const msg = e.detail;
    if (!msg) return;
    if (msg.type === "vault.locked") {
      clearAllGalleryCache();
      closeOpenLightboxIfAny();
      await refreshVaultStatus({ promptIfLocked: true });
      await store.loadSettings();
    } else if (msg.type === "vault.unlocked") {
      await refreshVaultStatus({ promptIfLocked: false });
      await store.loadSettings();
      await store.loadPending().catch(() => {});
    }
  });

  onLocaleChange(() => {
    updateTopbarLockButton();
    if (overlayEl && !overlayEl.classList.contains("hidden")) {
      renderOverlay();
    }
  });
}
