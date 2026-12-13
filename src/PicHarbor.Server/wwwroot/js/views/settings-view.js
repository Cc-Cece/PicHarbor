import { authApi, fsApi, remoteApi, runCommand, settingsApi, taskApi, toolsApi, vaultApi, wirelessApi } from "../api.js";
import { getLocale, loadLocale, onLocaleChange, t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { taskRegistry } from "../task-registry.js";
import { openFolderBrowserModal } from "../components/folder-browser-modal.js";
import { pushModal, showToast } from "../components/modal-stack.js";
import { createLoadingOverlay } from "../components/loading-indicator.js";
import { createRemoteMoreController } from "../components/remote-more.js";
import { createServerUpdateController } from "../components/server-update-card.js";
import { openSetupWizard } from "../components/setup-wizard.js";
import { getPwaInstallState, isAppWindowClient, promptPwaInstall } from "../components/pwa-install.js";
import { initServerSettingsPanel } from "./server-settings-panel.js";
import { initModulesPanel } from "./modules-panel.js";
import {
  getVaultStatus,
  lockVaultNow,
  onVaultStatusChange,
  openVaultUnlockOverlay,
  refreshVaultStatus
} from "../components/vault-overlay.js";

function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return "—";
  const units = ["B", "KB", "MB", "GB", "TB"];
  let val = bytes;
  let i = 0;
  while (val >= 1024 && i < units.length - 1) {
    val /= 1024;
    i += 1;
  }
  return `${val.toFixed(val >= 100 ? 0 : 1)} ${units[i]}`;
}

function setInlineStatus(el, text, kind = "") {
  if (!el) return;
  el.textContent = text || "";
  el.className = kind ? `inline-status ${kind}` : "inline-status";
  el.classList.toggle("hidden", !text);
}

export function initSettingsView() {
  const screen = document.getElementById("screen-settings");
  if (!screen) return;

  const navBtns = screen.querySelectorAll("[data-settings-sub]");
  const sections = screen.querySelectorAll(".settings-section");

  // Roots elements
  const rootsBody = document.getElementById("settingsRootsBody");
  const rootsCards = document.getElementById("settingsRootsCards");
  const rootsStatus = document.getElementById("settingsRootsStatus");
  const addRootForm = document.getElementById("addRootForm");
  const addRootPath = document.getElementById("addRootPath");
  const addRootBrowseBtn = document.getElementById("addRootBrowseBtn");
  const addRootName = document.getElementById("addRootName");
  const addRootBtn = document.getElementById("addRootBtn");

  // Backup prefs
  const prefWirelessReceive = document.getElementById("prefWirelessReceiveEnabled");
  const settingsWriteIphoneIdentityBtn = document.getElementById("settingsWriteIphoneIdentityBtn");
  const settingsWirelessStatus = document.getElementById("settingsWirelessStatus");
  const settingsOpenPrimaryRootBtn = document.getElementById("settingsOpenPrimaryRootBtn");
  const settingsCrossDriveSummary = document.getElementById("settingsCrossDriveSummary");
  const settingsIncludeLibraryPath = document.getElementById("settingsIncludeLibraryPath");
  const settingsIncludeLibraryBrowseBtn = document.getElementById("settingsIncludeLibraryBrowseBtn");
  const settingsIncludeLibraryBtn = document.getElementById("settingsIncludeLibraryBtn");
  const settingsIncludeLibraryStatus = document.getElementById("settingsIncludeLibraryStatus");
  const prefGroupByDevice = document.getElementById("prefGroupByDevice");
  const prefOrganizeScheme = document.getElementById("prefOrganizeScheme");
  const prefRebackupDeleted = document.getElementById("prefRebackupDeleted");
  const prefVerificationRadios = screen.querySelectorAll('input[name="prefVerificationMode"]');
  const backupPrefStatus = document.getElementById("settingsBackupPrefStatus");

  // Gallery codecs & EXIF prefs
  const settingsCodecRecheckBtn = document.getElementById("settingsCodecRecheckBtn");
  const settingsCodecHeifStatus = document.getElementById("settingsCodecHeifStatus");
  const settingsCodecFfmpegStatus = document.getElementById("settingsCodecFfmpegStatus");
  const prefSyncExifMtime = document.getElementById("prefSyncExifMtime");
  const prefSyncExifCtime = document.getElementById("prefSyncExifCtime");

  // Sync timeout & sleep prefs
  const prefReadTimeout = document.getElementById("prefReadTimeout");
  const prefReadTimeoutVal = document.getElementById("prefReadTimeoutVal");
  const prefPreventSleep = document.getElementById("prefPreventSleep");

  // Tools extras
  const toolReorgCurrentScheme = document.getElementById("toolReorgCurrentScheme");
  const toolSyncFoldersScanBtn = document.getElementById("toolSyncFoldersScanBtn");
  const toolSyncFoldersStatus = document.getElementById("toolSyncFoldersStatus");
  const toolSyncFoldersList = document.getElementById("toolSyncFoldersList");

  // About links
  const aboutGithubLink = document.getElementById("aboutGithubLink");
  const aboutWebsiteLink = document.getElementById("aboutWebsiteLink");
  const aboutLicenseLink = document.getElementById("aboutLicenseLink");
  const aboutAckLink = document.getElementById("aboutAckLink");
  if (aboutGithubLink) aboutGithubLink.href = "https://github.com/Cc-Cece/PicHarbor";
  if (aboutWebsiteLink) aboutWebsiteLink.href = "https://picharbor.akihito.dpdns.org/";
  if (aboutLicenseLink) aboutLicenseLink.href = "https://github.com/Cc-Cece/PicHarbor/blob/main/LICENSE";
  if (aboutAckLink) aboutAckLink.href = "https://github.com/Cc-Cece/PicHarbor#acknowledgements";

  const serverUpdateController = createServerUpdateController(document.getElementById("settingsServerUpdateCard"));
  const moreController = createRemoteMoreController(document.getElementById("settingsMoreContainer"));
  const serverPanel = initServerSettingsPanel();
  const modulesPanel = initModulesPanel();

  // Gallery prefs
  const prefLivePair = document.getElementById("prefAutoCompleteLivePair");
  const prefAaeSidecar = document.getElementById("prefAutoCompleteAaeSidecar");
  const prefRawJpg = document.getElementById("prefAutoCompleteRawJpg");
  const galleryPrefStatus = document.getElementById("settingsGalleryPrefStatus");

  // Cloud sync prefs
  const proxyForm = document.getElementById("settingsProxyForm");
  const prefProxy = document.getElementById("prefGoogleProxy");
  const proxyTestBtn = document.getElementById("prefProxyTestBtn");
  const proxyStatus = document.getElementById("settingsProxyStatus");

  const prefGpQuality = document.getElementById("prefGpQuality");
  const prefGpLiveStrategy = document.getElementById("prefGpLiveStrategy");
  const prefGpSkipExisting = document.getElementById("prefGpSkipExisting");
  const prefGpThreads = document.getElementById("prefGpThreads");
  const prefGpThreadsVal = document.getElementById("prefGpThreadsVal");
  const prefGpTimeout = document.getElementById("prefGpTimeout");
  const prefGpTimeoutVal = document.getElementById("prefGpTimeoutVal");
  const prefGpRetry = document.getElementById("prefGpRetry");
  const prefGpRetryVal = document.getElementById("prefGpRetryVal");
  const gpPrefStatus = document.getElementById("settingsGpPrefStatus");

  // Android FTP defaults
  const ftpForm = document.getElementById("settingsFtpForm");
  const prefFtpHost = document.getElementById("prefFtpHost");
  const prefFtpPort = document.getElementById("prefFtpPort");
  const prefFtpUser = document.getElementById("prefFtpUser");
  const prefFtpPass = document.getElementById("prefFtpPass");
  const ftpSaveBtn = document.getElementById("prefFtpSaveBtn");
  const ftpStatus = document.getElementById("settingsFtpStatus");

  // Built-in Tools
  const toolReorgScheme = document.getElementById("toolReorgScheme");
  const toolReorgPreviewBtn = document.getElementById("toolReorgPreviewBtn");
  const toolReorgExecuteBtn = document.getElementById("toolReorgExecuteBtn");
  const toolReorgStatus = document.getElementById("toolReorgStatus");
  const toolReorgPreviewWrap = document.getElementById("toolReorgPreviewWrap");
  const toolReorgPreviewBody = document.getElementById("toolReorgPreviewBody");
  const toolLibraryCheckBtn = document.getElementById("toolLibraryCheckBtn");
  const toolLibraryDeepCheckBtn = document.getElementById("toolLibraryDeepCheckBtn");
  const toolMaintStatus = document.getElementById("toolMaintStatus");
  const toolRecycledList = document.getElementById("toolRecycledList");
  const toolDbMetricsRefreshBtn = document.getElementById("toolDbMetricsRefreshBtn");
  const toolDbSize = document.getElementById("toolDbSize");
  const toolDbWal = document.getElementById("toolDbWal");
  const toolDbCore = document.getElementById("toolDbCore");
  const toolDbHistory = document.getElementById("toolDbHistory");
  const toolDbSessions = document.getElementById("toolDbSessions");
  const toolDbStatus = document.getElementById("toolDbStatus");
  const toolDbPruneDays = document.getElementById("toolDbPruneDays");
  const toolDbPruneBtn = document.getElementById("toolDbPruneBtn");
  const toolDbRepairBtn = document.getElementById("toolDbRepairBtn");
  const toolReclaimWriterBtn = document.getElementById("toolReclaimWriterBtn");
  const toolExifSyncMtime = document.getElementById("toolExifSyncMtime");
  const toolExifSyncCtime = document.getElementById("toolExifSyncCtime");
  const toolExifSyncBtn = document.getElementById("toolExifSyncBtn");
  const toolExifSyncStatus = document.getElementById("toolExifSyncStatus");
  const toolNearDupScanBtn = document.getElementById("toolNearDupScanBtn");
  const toolNearDupApplyAllBtn = document.getElementById("toolNearDupApplyAllBtn");
  const toolNearDupSummary = document.getElementById("toolNearDupSummary");
  const toolNearDupStatus = document.getElementById("toolNearDupStatus");
  const toolNearDupGroups = document.getElementById("toolNearDupGroups");
  let nearDupGroupsState = [];

  // Security
  const changePwdForm = document.getElementById("changePasswordForm");
  const curPwdInput = document.getElementById("curPassword");
  const newPwdInput = document.getElementById("newPassword");
  const confirmPwdInput = document.getElementById("confirmNewPassword");
  const changePwdBtn = document.getElementById("changePasswordBtn");
  const changePwdStatus = document.getElementById("changePasswordStatus");
  const securitySignOutBtn = document.getElementById("securitySignOutBtn");
  const vaultSecurityCard = document.getElementById("vaultSecurityCard");
  const vaultSecurityBody = document.getElementById("vaultSecurityBody");

  // Other (Language, Theme, About)
  const langBtns = screen.querySelectorAll("[data-set-lang]");
  const themeBtns = screen.querySelectorAll("[data-set-theme]");
  const aboutBindMode = document.getElementById("aboutBindMode");
  const aboutPort = document.getElementById("aboutPort");
  const aboutReleasesLink = document.getElementById("aboutReleasesLink");
  if (aboutReleasesLink) {
    aboutReleasesLink.href = "https://github.com/Cc-Cece/PicHarbor/releases";
  }

  function renderSubNav() {
    const active = store.settingsSubTab;
    navBtns.forEach((btn) => {
      btn.classList.toggle("active", btn.dataset.settingsSub === active);
    });
    sections.forEach((sec) => {
      sec.classList.toggle("hidden", sec.id !== `settings-sec-${active}`);
    });
  }

  function renderRoots() {
    const { roots, bindMode, port, platform } = store.settings;
    aboutBindMode.textContent = bindMode || "—";
    aboutPort.textContent = port ? String(port) : "—";

    const pathExample = platform === "macos"
      ? "/Volumes/Photos"
      : platform === "linux"
        ? "/mnt/photos"
        : platform === "windows"
          ? "D:\\Photos"
          : "";
    addRootPath.placeholder = pathExample ? `${t("FieldRootPath")} (${pathExample})` : t("FieldRootPath");

    rootsBody.innerHTML = "";
    if (rootsCards) rootsCards.innerHTML = "";
    let anyInaccessible = false;
    for (const root of roots) {
      const tr = document.createElement("tr");

      const tdName = document.createElement("td");
      tdName.textContent = root.name || root.driveLetter || root.id;
      if (root.isPrimary) {
        const badge = document.createElement("span");
        badge.className = "pill ok";
        badge.textContent = t("BadgePrimary");
        tdName.appendChild(document.createTextNode(" "));
        tdName.appendChild(badge);
      }
      tr.appendChild(tdName);

      const tdPath = document.createElement("td");
      tdPath.className = "mono";
      tdPath.textContent = root.rootPath || root.storageRootPath || "";
      tr.appendChild(tdPath);

      const tdFree = document.createElement("td");
      tdFree.className = "mono num";
      tdFree.textContent = formatBytes(root.availableFreeBytes);
      tr.appendChild(tdFree);

      const tdStatus = document.createElement("td");
      if (root.isInaccessible || root.accessState === "inaccessible") {
        anyInaccessible = true;
        const lockPill = document.createElement("span");
        lockPill.className = "pill warn";
        lockPill.textContent = t("RootInaccessible");
        tdStatus.appendChild(lockPill);
      } else {
        tdStatus.textContent = root.hasArchive ? t("RootHasArchive") : t("RootEmpty");
      }
      tr.appendChild(tdStatus);

      const tdActions = document.createElement("td");
      tdActions.className = "actions-cell";
      if (!root.isPrimary) {
        const btnPrimary = document.createElement("button");
        btnPrimary.type = "button";
        btnPrimary.className = "tool-btn";
        btnPrimary.textContent = t("BtnSetPrimary");
        btnPrimary.addEventListener("click", () =>
          runCommand(
            btnPrimary,
            async () => {
              await store.setPrimaryRoot(root.id);
              setInlineStatus(rootsStatus, t("ToastSaved"), "ok");
            },
            (err) => setInlineStatus(rootsStatus, tError(err.code), "err")
          )
        );
        tdActions.appendChild(btnPrimary);
      }

      if (root.isUserAdded) {
        const btnRemove = document.createElement("button");
        btnRemove.type = "button";
        btnRemove.className = "tool-btn danger";
        btnRemove.textContent = t("BtnRemove");
        btnRemove.addEventListener("click", () =>
          runCommand(
            btnRemove,
            async () => {
              await store.removeRoot(root.id);
              setInlineStatus(rootsStatus, t("ToastSaved"), "ok");
            },
            (err) => setInlineStatus(rootsStatus, tError(err.code), "err")
          )
        );
        tdActions.appendChild(btnRemove);
      }
      tr.appendChild(tdActions);
      rootsBody.appendChild(tr);

      // Wave 3 mobile storage root card (visible only <=768px)
      if (rootsCards) {
        const card = document.createElement("div");
        card.className = "mobile-root-card";

        const head = document.createElement("div");
        head.className = "mobile-root-card-head";
        const nameSpan = document.createElement("span");
        nameSpan.textContent = root.name || root.driveLetter || root.id;
        head.appendChild(nameSpan);
        if (root.isPrimary) {
          const badge = document.createElement("span");
          badge.className = "pill ok";
          badge.textContent = t("BadgePrimary");
          head.appendChild(badge);
        }
        card.appendChild(head);

        const pathDiv = document.createElement("div");
        pathDiv.className = "mobile-root-card-path mono";
        pathDiv.textContent = root.rootPath || root.storageRootPath || "";
        card.appendChild(pathDiv);

        const total = Number(root.totalBytes) || 0;
        const free = Number(root.availableFreeBytes) || 0;
        if (total > 0) {
          const usedPct = Math.min(100, Math.max(0, Math.round(((total - free) / total) * 100)));
          const bar = document.createElement("div");
          bar.className = "mobile-root-space-bar";
          const fill = document.createElement("div");
          fill.className = "mobile-root-space-fill";
          fill.style.width = `${usedPct}%`;
          bar.appendChild(fill);
          card.appendChild(bar);
        }

        const meta = document.createElement("div");
        meta.className = "mobile-root-card-meta";
        const spaceSpan = document.createElement("span");
        spaceSpan.className = "mono";
        spaceSpan.textContent = total > 0
          ? t("MobileStorageUsedFormat", formatBytes(free), formatBytes(total))
          : `${t("FieldFreeSpace")}: ${formatBytes(free)}`;
        const stateSpan = document.createElement("span");
        stateSpan.textContent = (root.isInaccessible || root.accessState === "inaccessible")
          ? t("RootInaccessible")
          : (root.hasArchive ? t("RootHasArchive") : t("RootEmpty"));
        meta.append(spaceSpan, stateSpan);
        card.appendChild(meta);

        if (!root.isPrimary || root.isUserAdded) {
          const act = document.createElement("div");
          act.className = "mobile-root-card-actions";
          if (!root.isPrimary) {
            const btnP = document.createElement("button");
            btnP.type = "button";
            btnP.className = "tool-btn";
            btnP.textContent = t("BtnSetPrimary");
            btnP.addEventListener("click", () =>
              runCommand(
                btnP,
                async () => {
                  await store.setPrimaryRoot(root.id);
                  setInlineStatus(rootsStatus, t("ToastSaved"), "ok");
                },
                (err) => setInlineStatus(rootsStatus, tError(err.code), "err")
              )
            );
            act.appendChild(btnP);
          }
          if (root.isUserAdded) {
            const btnR = document.createElement("button");
            btnR.type = "button";
            btnR.className = "tool-btn danger";
            btnR.textContent = t("BtnRemove");
            btnR.addEventListener("click", () =>
              runCommand(
                btnR,
                async () => {
                  await store.removeRoot(root.id);
                  setInlineStatus(rootsStatus, t("ToastSaved"), "ok");
                },
                (err) => setInlineStatus(rootsStatus, tError(err.code), "err")
              )
            );
            act.appendChild(btnR);
          }
          card.appendChild(act);
        }

        rootsCards.appendChild(card);
      }
    }

    if (anyInaccessible) {
      setInlineStatus(rootsStatus, t("ArchiveInaccessibleBanner"), "err");
    }
  }

  function renderRangeReadouts() {
    prefGpThreadsVal.textContent = `${prefGpThreads.value} ${t("UnitThreads")}`;
    prefGpTimeoutVal.textContent = `${prefGpTimeout.value} ${t("UnitSeconds")}`;
    prefGpRetryVal.textContent = `${prefGpRetry.value} ${t("UnitTimes")}`;
  }

  function renderPreferences() {
    const p = store.preferences;

    prefGroupByDevice.checked = Boolean(p.groupMediaByDevice);
    prefOrganizeScheme.value = p.organizeScheme || "month";
    if (prefWirelessReceive) prefWirelessReceive.checked = p.wirelessReceiveEnabled !== false;
    prefRebackupDeleted.checked = Boolean(p.rebackupDeletedPhotos);
    prefVerificationRadios.forEach((r) => {
      r.checked = r.value === (p.verificationMode || "normal");
    });

    prefLivePair.checked = Boolean(p.autoCompleteLivePair);
    prefAaeSidecar.checked = Boolean(p.autoCompleteAaeSidecar);
    prefRawJpg.checked = Boolean(p.autoCompleteRawJpg);
    if (prefSyncExifMtime) prefSyncExifMtime.checked = p.syncExifToLastWriteTime !== false;
    if (prefSyncExifCtime) prefSyncExifCtime.checked = Boolean(p.syncExifToCreationTime);
    if (toolExifSyncMtime) toolExifSyncMtime.checked = p.syncExifToLastWriteTime !== false;
    if (toolExifSyncCtime) toolExifSyncCtime.checked = Boolean(p.syncExifToCreationTime);

    prefProxy.value = p.googlePhotosProxy || "";
    prefGpQuality.value = p.googlePhotosQuality || "unlimited";
    prefGpLiveStrategy.value = p.googlePhotosLiveStrategy || "automatic";
    prefGpSkipExisting.checked = Boolean(p.googlePhotosSkipExistingFilenames);
    prefGpThreads.value = String(p.googlePhotosThreads ?? 3);
    prefGpTimeout.value = String(p.googlePhotosTimeoutSeconds ?? 60);
    prefGpRetry.value = String(p.googlePhotosAutoRetryAttempts ?? 3);
    if (prefReadTimeout) prefReadTimeout.value = String(p.readTimeoutSeconds ?? 30);
    if (prefReadTimeoutVal) prefReadTimeoutVal.textContent = `${p.readTimeoutSeconds ?? 30}s`;
    if (prefPreventSleep) prefPreventSleep.checked = p.preventSleepDuringTransfer !== false;
    renderRangeReadouts();
  }

  function renderLangAndTheme() {
    const curLang = getLocale();
    langBtns.forEach((btn) => {
      btn.classList.toggle("primary", btn.dataset.setLang === curLang);
    });
    const curTheme = store.theme;
    themeBtns.forEach((btn) => {
      btn.classList.toggle("primary", btn.dataset.setTheme === curTheme);
    });
  }

  async function savePref(patch, statusEl) {
    try {
      await store.updatePreferences(patch);
      setInlineStatus(statusEl, t("ToastSaved"), "ok");
    } catch (err) {
      setInlineStatus(statusEl, tError(err.code), "err");
      renderPreferences();
    }
  }

  // Sub-nav clicks
  navBtns.forEach((btn) => {
    btn.addEventListener("click", () => store.navigate("settings", btn.dataset.settingsSub));
  });

  // Add storage root
  addRootForm.addEventListener("submit", (e) => {
    e.preventDefault();
    const rawPath = addRootPath.value.trim();
    if (!rawPath) return;
    runCommand(
      addRootBtn,
      async () => {
        await store.addRoot(rawPath, addRootName.value.trim());
        addRootPath.value = "";
        addRootName.value = "";
        setInlineStatus(rootsStatus, t("ToastSaved"), "ok");
      },
      (err) => setInlineStatus(rootsStatus, tError(err.code), "err")
    );
  });

  // Backup preference bindings
  prefGroupByDevice.addEventListener("change", () =>
    savePref({ groupMediaByDevice: prefGroupByDevice.checked }, backupPrefStatus)
  );
  prefOrganizeScheme.addEventListener("change", () =>
    savePref({ organizeScheme: prefOrganizeScheme.value }, backupPrefStatus)
  );
  prefRebackupDeleted.addEventListener("change", () =>
    savePref({ rebackupDeletedPhotos: prefRebackupDeleted.checked }, backupPrefStatus)
  );
  prefVerificationRadios.forEach((r) => {
    r.addEventListener("change", () => {
      if (r.checked) savePref({ verificationMode: r.value }, backupPrefStatus);
    });
  });

  // Gallery preference bindings
  prefLivePair.addEventListener("change", () =>
    savePref({ autoCompleteLivePair: prefLivePair.checked }, galleryPrefStatus)
  );
  prefAaeSidecar.addEventListener("change", () =>
    savePref({ autoCompleteAaeSidecar: prefAaeSidecar.checked }, galleryPrefStatus)
  );
  prefRawJpg.addEventListener("change", () =>
    savePref({ autoCompleteRawJpg: prefRawJpg.checked }, galleryPrefStatus)
  );

  // Proxy save on change + test & save on submit
  prefProxy.addEventListener("change", () => {
    savePref({ googlePhotosProxy: prefProxy.value.trim() }, proxyStatus);
  });

  proxyForm.addEventListener("submit", (e) => {
    e.preventDefault();
    runCommand(
      proxyTestBtn,
      async () => {
        setInlineStatus(proxyStatus, "", "");
        const res = await settingsApi.testSaveProxy(prefProxy.value.trim());
        store.setProxyValue(res.proxy || "");
        setInlineStatus(proxyStatus, t("ToastSaved"), "ok");
      },
      (err) => setInlineStatus(proxyStatus, tError(err.code), "err")
    );
  });

  // Google Photos upload params
  prefGpQuality.addEventListener("change", () =>
    savePref({ googlePhotosQuality: prefGpQuality.value }, gpPrefStatus)
  );
  prefGpLiveStrategy.addEventListener("change", () =>
    savePref({ googlePhotosLiveStrategy: prefGpLiveStrategy.value }, gpPrefStatus)
  );
  prefGpSkipExisting.addEventListener("change", () =>
    savePref({ googlePhotosSkipExistingFilenames: prefGpSkipExisting.checked }, gpPrefStatus)
  );

  prefGpThreads.addEventListener("input", renderRangeReadouts);
  prefGpThreads.addEventListener("change", () =>
    savePref({ googlePhotosThreads: Number(prefGpThreads.value) }, gpPrefStatus)
  );
  prefGpTimeout.addEventListener("input", renderRangeReadouts);
  prefGpTimeout.addEventListener("change", () =>
    savePref({ googlePhotosTimeoutSeconds: Number(prefGpTimeout.value) }, gpPrefStatus)
  );
  prefGpRetry.addEventListener("input", renderRangeReadouts);
  prefGpRetry.addEventListener("change", () =>
    savePref({ googlePhotosAutoRetryAttempts: Number(prefGpRetry.value) }, gpPrefStatus)
  );

  // Android FTP card was removed from Settings (aligned with WPF; params live on Sync/Backup).
  if (ftpForm) {
    ftpForm.addEventListener("submit", (e) => e.preventDefault());
  }

  // Security: change password
  changePwdForm.addEventListener("submit", (e) => {
    e.preventDefault();
    const cur = curPwdInput.value;
    const next = newPwdInput.value;
    const confirm = confirmPwdInput.value;
    if (next.length < 8) {
      setInlineStatus(changePwdStatus, tError("PASSWORD_TOO_SHORT"), "err");
      return;
    }
    if (next !== confirm) {
      setInlineStatus(changePwdStatus, tError("PASSWORD_MISMATCH"), "err");
      return;
    }

    runCommand(
      changePwdBtn,
      async () => {
        await authApi.changePassword(cur, next);
        curPwdInput.value = "";
        newPwdInput.value = "";
        confirmPwdInput.value = "";
        setInlineStatus(changePwdStatus, t("SecurityMsgPasswordChanged"), "ok");
      },
      (err) => setInlineStatus(changePwdStatus, tError(err.code), "err")
    );
  });

  securitySignOutBtn.addEventListener("click", () => {
    runCommand(securitySignOutBtn, async () => {
      await authApi.logout();
      store.setAuthState({ authenticated: false, setupRequired: false });
    });
  });

  // Language & Theme buttons
  langBtns.forEach((btn) => {
    btn.addEventListener("click", async () => {
      await loadLocale(btn.dataset.setLang);
      store.emit("lang", getLocale());
    });
  });

  themeBtns.forEach((btn) => {
    btn.addEventListener("click", () => store.setTheme(btn.dataset.setTheme));
  });

  // Built-in Tools handlers
  function renderRecycledItems(items) {
    if (!toolRecycledList) return;
    toolRecycledList.innerHTML = "";
    if (!Array.isArray(items) || items.length === 0) {
      const empty = document.createElement("div");
      empty.className = "muted-text";
      empty.textContent = t("RecycledEmpty");
      toolRecycledList.appendChild(empty);
      return;
    }

    const wrap = document.createElement("div");
    wrap.className = "table-wrap";
    const table = document.createElement("table");
    table.className = "data-table";
    const tbody = document.createElement("tbody");
    for (const item of items) {
      const tr = document.createElement("tr");
      const tdPath = document.createElement("td");
      tdPath.className = "mono";
      tdPath.textContent = item.sourcePath || "";
      const tdAction = document.createElement("td");
      tdAction.className = "actions-cell";
      const restoreBtn = document.createElement("button");
      restoreBtn.type = "button";
      restoreBtn.className = "tool-btn";
      restoreBtn.textContent = t("LibraryRestoreCopy");
      restoreBtn.addEventListener("click", () => {
        runCommand(
          restoreBtn,
          async () => {
            await toolsApi.restoreRecycled(store.primaryRootId, item.operationId);
            await loadRecycledCopies();
            setInlineStatus(toolMaintStatus, t("ToastSaved"), "ok");
          },
          (err) => setInlineStatus(toolMaintStatus, err.message || tError(err.code), "err")
        );
      });
      tdAction.appendChild(restoreBtn);
      tr.append(tdPath, tdAction);
      tbody.appendChild(tr);
    }
    table.appendChild(tbody);
    wrap.appendChild(table);
    toolRecycledList.appendChild(wrap);
  }

  async function loadRecycledCopies() {
    if (!store.authenticated || !store.primaryRootId) {
      renderRecycledItems([]);
      return;
    }
    try {
      const res = await toolsApi.listRecycled(store.primaryRootId);
      renderRecycledItems(res?.items || []);
    } catch (_) {
      renderRecycledItems([]);
    }
  }

  async function refreshDbMetrics() {
    if (!store.authenticated || !store.primaryRootId) return;
    setInlineStatus(toolDbStatus, "", "");
    try {
      const m = await toolsApi.dbMetrics(store.primaryRootId);
      toolDbSize.textContent = m.databaseSizeText || "—";
      toolDbWal.textContent = m.walSizeText || "—";
      toolDbCore.textContent = (m.coreFilesCount ?? 0).toLocaleString();
      toolDbHistory.textContent = (m.historyRecordsCount ?? 0).toLocaleString();
      toolDbSessions.textContent = (m.backupSessionsCount ?? 0).toLocaleString();
    } catch (err) {
      toolDbSize.textContent = "—";
      toolDbWal.textContent = "—";
      toolDbCore.textContent = "—";
      toolDbHistory.textContent = "—";
      toolDbSessions.textContent = "—";
      setInlineStatus(toolDbStatus, err.code ? tError(err.code) : (err.message || tError("UNKNOWN")), "err");
    }
  }

  if (toolReorgPreviewBtn) {
    toolReorgPreviewBtn.addEventListener("click", () => {
      const reorgLoader = createLoadingOverlay(toolReorgPreviewWrap, { defaultTextKey: "Loading" });
      runCommand(
        toolReorgPreviewBtn,
        async () => {
          setInlineStatus(toolReorgStatus, "", "");
          reorgLoader.show(t("Loading"));
          try {
            const res = await toolsApi.reorganizePreview(store.primaryRootId, toolReorgScheme.value);
            setInlineStatus(
              toolReorgStatus,
              t("ReorgSummaryFormat", res.moveCount ?? 0, res.alreadyPlaced ?? 0, res.collisions ?? 0),
              "ok"
            );
            toolReorgPreviewBody.innerHTML = "";
            const items = Array.isArray(res.items) ? res.items : [];
            toolReorgPreviewWrap.scrollTop = 0;
            for (const it of items) {
              const tr = document.createElement("tr");
              const tdSrc = document.createElement("td");
              tdSrc.className = "mono";
              tdSrc.textContent = it.sourcePath || "";
              const tdDst = document.createElement("td");
              tdDst.className = "mono";
              tdDst.textContent = it.targetPath || "";
              tr.append(tdSrc, tdDst);
              toolReorgPreviewBody.appendChild(tr);
            }
          } finally {
            reorgLoader.hide();
          }
        },
        (err) => setInlineStatus(toolReorgStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (toolReorgExecuteBtn) {
    toolReorgExecuteBtn.addEventListener("click", () => {
      runCommand(
        toolReorgExecuteBtn,
        async () => {
          setInlineStatus(toolReorgStatus, "", "");
          const res = await toolsApi.reorganizeExecute(store.primaryRootId, toolReorgScheme.value);
          toolReorgPreviewBody.innerHTML = "";
          setInlineStatus(
            toolReorgStatus,
            t("ReorgDoneFormat", res.moved ?? 0, res.failed ?? 0, res.directoriesRemoved ?? 0),
            res.failed > 0 ? "err" : "ok"
          );
        },
        (err) => setInlineStatus(toolReorgStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (toolLibraryCheckBtn) {
    toolLibraryCheckBtn.addEventListener("click", () => {
      runCommand(
        toolLibraryCheckBtn,
        async () => {
          setInlineStatus(toolMaintStatus, "", "");
          const task = await taskApi.startLibraryCheck(store.primaryRootId, false);
          taskRegistry.upsertTask(task, true);
          showToast(t("TaskStartedToast"), "info");
        },
        (err) => setInlineStatus(toolMaintStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (toolLibraryDeepCheckBtn) {
    toolLibraryDeepCheckBtn.addEventListener("click", () => {
      runCommand(
        toolLibraryDeepCheckBtn,
        async () => {
          setInlineStatus(toolMaintStatus, "", "");
          const task = await taskApi.startLibraryCheck(store.primaryRootId, true);
          taskRegistry.upsertTask(task, true);
          showToast(t("TaskStartedToast"), "info");
        },
        (err) => setInlineStatus(toolMaintStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (addRootBrowseBtn) {
    addRootBrowseBtn.addEventListener("click", () => {
      openFolderBrowserModal({
        initialPath: addRootPath?.value?.trim() || "",
        title: t("SettingsAddRootTitle"),
        onSelect: (chosen) => {
          if (addRootPath) addRootPath.value = chosen;
        }
      });
    });
  }

  if (toolDbMetricsRefreshBtn) {
    toolDbMetricsRefreshBtn.addEventListener("click", () => {
      runCommand(toolDbMetricsRefreshBtn, refreshDbMetrics);
    });
  }

  if (toolDbPruneBtn) {
    toolDbPruneBtn.addEventListener("click", () => {
      runCommand(
        toolDbPruneBtn,
        async () => {
          setInlineStatus(toolDbStatus, "", "");
          const days = Number(toolDbPruneDays?.value) || 90;
          const res = await toolsApi.dbPrune(store.primaryRootId, days);
          setInlineStatus(toolDbStatus, t("DbPruneDoneFormat", res.prunedSessions ?? 0, res.prunedRecords ?? 0), "ok");
          await refreshDbMetrics();
        },
        (err) => setInlineStatus(toolDbStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (toolDbRepairBtn) {
    toolDbRepairBtn.addEventListener("click", () => {
      runCommand(
        toolDbRepairBtn,
        async () => {
          setInlineStatus(toolDbStatus, "", "");
          const task = await taskApi.startDbRepair(store.primaryRootId);
          taskRegistry.upsertTask(task, true);
          showToast(t("TaskStartedToast"), "info");
        },
        (err) => setInlineStatus(toolDbStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (toolReclaimWriterBtn) {
    toolReclaimWriterBtn.addEventListener("click", () => {
      runCommand(
        toolReclaimWriterBtn,
        async () => {
          setInlineStatus(toolDbStatus, "", "");
          const res = await toolsApi.reclaimWriter(store.primaryRootId);
          setInlineStatus(toolDbStatus, res.reclaimed ? t("ReclaimWriterDone") : t("ReclaimWriterNone"), "ok");
        },
        (err) => setInlineStatus(toolDbStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (toolExifSyncBtn) {
    toolExifSyncBtn.addEventListener("click", () => {
      runCommand(
        toolExifSyncBtn,
        async () => {
          setInlineStatus(toolExifSyncStatus, "", "");
          const syncM = Boolean(toolExifSyncMtime?.checked);
          const syncC = Boolean(toolExifSyncCtime?.checked);
          await store.updatePreferences({ syncExifToLastWriteTime: syncM, syncExifToCreationTime: syncC }).catch(() => {});
          const task = await taskApi.startExifSync(store.primaryRootId, syncM, syncC);
          taskRegistry.upsertTask(task, true);
          showToast(t("TaskStartedToast"), "info");
        },
        (err) => setInlineStatus(toolExifSyncStatus, err.message || tError(err.code), "err")
      );
    });
  }

  // New Settings Controls Wiring
  if (prefWirelessReceive) {
    prefWirelessReceive.addEventListener("change", async () => {
      const enabled = prefWirelessReceive.checked;
      await savePref({ wirelessReceiveEnabled: enabled }, settingsWirelessStatus);
      try {
        if (enabled) await wirelessApi.start();
        else await wirelessApi.stop();
        setInlineStatus(settingsWirelessStatus, enabled ? t("WirelessListening") : t("WirelessStopped"), "ok");
      } catch (err) {
        setInlineStatus(settingsWirelessStatus, err?.message || tError(err?.code), "err");
      }
    });
  }

  if (settingsWriteIphoneIdentityBtn) {
    settingsWriteIphoneIdentityBtn.addEventListener("click", () => {
      runCommand(
        settingsWriteIphoneIdentityBtn,
        async () => {
          const res = await wirelessApi.writeIphoneIdentity();
          setInlineStatus(settingsWirelessStatus, t("WriteIphoneIdentityDone", res.deviceName || res.udid), "ok");
        },
        (err) => setInlineStatus(settingsWirelessStatus, err.message || tError(err.code), "err")
      );
    });
  }

  if (settingsOpenPrimaryRootBtn) {
    settingsOpenPrimaryRootBtn.addEventListener("click", () => {
      const root = store.primaryRoot;
      if (!root?.rootPath) return;
      fsApi.reveal(root.rootPath).catch((err) => showToast(err.message || tError(err.code), "err"));
    });
  }

  if (settingsIncludeLibraryBrowseBtn) {
    settingsIncludeLibraryBrowseBtn.addEventListener("click", () => {
      openFolderBrowserModal({
        initialPath: settingsIncludeLibraryPath?.value?.trim() || "",
        title: t("LibraryIncludeButton"),
        onSelect: (chosen) => {
          if (settingsIncludeLibraryPath) settingsIncludeLibraryPath.value = chosen;
        }
      });
    });
  }

  if (settingsIncludeLibraryBtn) {
    settingsIncludeLibraryBtn.addEventListener("click", () => {
      const target = settingsIncludeLibraryPath?.value?.trim() || "";
      if (!target) return;
      runCommand(
        settingsIncludeLibraryBtn,
        async () => {
          setInlineStatus(settingsIncludeLibraryStatus, "", "");
          await toolsApi.includeLibrary(store.primaryRootId, target);
          if (settingsIncludeLibraryPath) settingsIncludeLibraryPath.value = "";
          await store.loadSettings();
          setInlineStatus(settingsIncludeLibraryStatus, t("IncludeLibraryDone"), "ok");
        },
        (err) => setInlineStatus(settingsIncludeLibraryStatus, err.message || tError(err.code), "err")
      );
    });
  }

  function renderCodecStatus() {
    const caps = store.settings?.capabilities;
    if (settingsCodecHeifStatus) {
      settingsCodecHeifStatus.textContent = caps?.libheif ? t("CodecAvailable") : t("DecoderMissingLibHeif");
    }
    if (settingsCodecFfmpegStatus) {
      settingsCodecFfmpegStatus.textContent = caps?.ffmpeg ? t("CodecAvailable") : t("DecoderMissingFfmpeg");
    }
  }

  if (settingsCodecRecheckBtn) {
    settingsCodecRecheckBtn.addEventListener("click", () => {
      runCommand(settingsCodecRecheckBtn, async () => {
        await store.loadSettings();
        renderCodecStatus();
      });
    });
  }

  if (prefSyncExifMtime) {
    prefSyncExifMtime.addEventListener("change", () =>
      savePref({ syncExifToLastWriteTime: prefSyncExifMtime.checked }, galleryPrefStatus)
    );
  }
  if (prefSyncExifCtime) {
    prefSyncExifCtime.addEventListener("change", () =>
      savePref({ syncExifToCreationTime: prefSyncExifCtime.checked }, galleryPrefStatus)
    );
  }
  if (toolExifSyncMtime) {
    toolExifSyncMtime.addEventListener("change", () =>
      savePref({ syncExifToLastWriteTime: toolExifSyncMtime.checked }, toolExifSyncStatus)
    );
  }
  if (toolExifSyncCtime) {
    toolExifSyncCtime.addEventListener("change", () =>
      savePref({ syncExifToCreationTime: toolExifSyncCtime.checked }, toolExifSyncStatus)
    );
  }

  if (prefReadTimeout) {
    prefReadTimeout.addEventListener("input", () => {
      if (prefReadTimeoutVal) prefReadTimeoutVal.textContent = `${prefReadTimeout.value}s`;
    });
    prefReadTimeout.addEventListener("change", () =>
      savePref({ readTimeoutSeconds: Number(prefReadTimeout.value) || 30 }, gpPrefStatus)
    );
  }
  if (prefPreventSleep) {
    prefPreventSleep.addEventListener("change", () =>
      savePref({ preventSleepDuringTransfer: prefPreventSleep.checked }, gpPrefStatus)
    );
  }

  async function refreshOrganizeScheme() {
    if (!toolReorgCurrentScheme || !store.primaryRootId) return;
    try {
      const res = await toolsApi.organizeScheme(store.primaryRootId);
      toolReorgCurrentScheme.textContent = res?.currentScheme || "month";
    } catch (_) {
      toolReorgCurrentScheme.textContent = "—";
    }
  }

  function renderSyncFolderItems(items) {
    if (!toolSyncFoldersList) return;
    toolSyncFoldersList.innerHTML = "";
    if (!Array.isArray(items) || items.length === 0) {
      toolSyncFoldersList.innerHTML = `<div class="muted">${t("SyncFoldersEmpty")}</div>`;
      return;
    }
    const primaryFolder = items.find((i) => i.isCurrent)?.folder || items[0]?.folder || "";
    for (const item of items) {
      const row = document.createElement("div");
      row.className = "wireless-offer-row";
      const info = document.createElement("div");
      info.className = "stack";
      info.style.gap = "2px";

      const statusKey = item.isCurrent
        ? "SyncFolderStatusCurrent"
        : (item.fileCount ?? 0) === 0
          ? "SyncFolderStatusEmpty"
          : (item.missingCount ?? 0) === 0
            ? "SyncFolderStatusMerged"
            : "SyncFolderStatusMergeable";
      const header = document.createElement("div");
      header.innerHTML = `<strong style="color:${item.isCurrent ? "var(--ok)" : "var(--warn)"}">${t(statusKey)}</strong> <span class="muted-text" style="margin-left:8px">${item.deviceName || "-"}</span>`;

      const pathLine = document.createElement("div");
      pathLine.className = "mono";
      pathLine.style.fontSize = "12px";
      pathLine.textContent = item.folder || "";

      const summaryLine = document.createElement("div");
      summaryLine.className = "muted-text";
      summaryLine.style.fontSize = "12px";
      const countPart = `${Number(item.fileCount ?? 0).toLocaleString()} · ${formatBytes(item.totalSize ?? 0)}`;
      const mergePart = item.isCurrent
        ? ""
        : `  ${t("FmtSyncItemMergeInfo", item.equivalentCount ?? 0, item.fileCount ?? 0, item.missingCount ?? 0)}`;
      summaryLine.textContent = countPart + mergePart;

      info.append(header, pathLine, summaryLine);
      const btns = document.createElement("div");
      btns.className = "action-row";

      if (!item.isCurrent && primaryFolder && primaryFolder !== item.folder && (item.missingCount ?? 0) > 0) {
        const mergeBtn = document.createElement("button");
        mergeBtn.type = "button";
        mergeBtn.className = "tool-btn primary";
        mergeBtn.textContent = t("SettingsBtnSyncMerge");
        mergeBtn.addEventListener("click", () => {
          runCommand(mergeBtn, async () => {
            await toolsApi.mergeSyncFolder(item.folder, primaryFolder);
            setInlineStatus(toolSyncFoldersStatus, t("SyncFolderMergedDone"), "ok");
            toolSyncFoldersScanBtn?.click();
          }, (err) => setInlineStatus(toolSyncFoldersStatus, err.message || tError(err.code), "err"));
        });
        btns.appendChild(mergeBtn);
      }

      if (!item.isCurrent) {
        const cleanBtn = document.createElement("button");
        cleanBtn.type = "button";
        cleanBtn.className = "tool-btn danger";
        cleanBtn.textContent = t("SettingsBtnSyncCleanup");
        cleanBtn.addEventListener("click", () => {
          runCommand(cleanBtn, async () => {
            await toolsApi.cleanupSyncFolder(item.folder);
            setInlineStatus(toolSyncFoldersStatus, t("SyncFolderCleanedDone"), "ok");
            toolSyncFoldersScanBtn?.click();
          }, (err) => setInlineStatus(toolSyncFoldersStatus, err.message || tError(err.code), "err"));
        });

        const ignoreBtn = document.createElement("button");
        ignoreBtn.type = "button";
        ignoreBtn.className = "tool-btn";
        ignoreBtn.textContent = t("SettingsBtnSyncIgnore");
        ignoreBtn.addEventListener("click", () => {
          runCommand(ignoreBtn, async () => {
            await toolsApi.ignoreSyncFolder(store.primaryRootId, item.folder);
            setInlineStatus(toolSyncFoldersStatus, t("SyncFolderIgnoredDone"), "ok");
            toolSyncFoldersScanBtn?.click();
          }, (err) => setInlineStatus(toolSyncFoldersStatus, err.message || tError(err.code), "err"));
        });

        btns.append(cleanBtn, ignoreBtn);
      }

      row.append(info, btns);
      toolSyncFoldersList.appendChild(row);
    }
  }

  if (toolSyncFoldersScanBtn) {
    toolSyncFoldersScanBtn.addEventListener("click", () => {
      runCommand(
        toolSyncFoldersScanBtn,
        async () => {
          setInlineStatus(toolSyncFoldersStatus, "", "");
          const res = await toolsApi.scanSyncFolders(store.primaryRootId);
          renderSyncFolderItems(res?.items || []);
        },
        (err) => setInlineStatus(toolSyncFoldersStatus, err.message || tError(err.code), "err")
      );
    });
  }

  const aboutRerunWizardBtn = document.getElementById("aboutRerunWizardBtn");
  if (aboutRerunWizardBtn) {
    aboutRerunWizardBtn.addEventListener("click", () => {
      openSetupWizard({
        mode: "rerun",
        onComplete: async () => {
          await store.loadSettings();
          await serverPanel.reload();
        }
      });
    });
  }

  const aboutInstallAppBtn = document.getElementById("aboutInstallAppBtn");
  function renderPwaInstallButton() {
    if (!aboutInstallAppBtn) return;
    if (isAppWindowClient()) {
      aboutInstallAppBtn.classList.add("hidden");
      return;
    }
    aboutInstallAppBtn.classList.remove("hidden");
    const state = getPwaInstallState();
    const installed = state === "standalone";
    aboutInstallAppBtn.disabled = installed;
    aboutInstallAppBtn.title = t(installed ? "PwaStatusInstalled" : "PwaBtnInstall");
  }
  if (aboutInstallAppBtn) {
    renderPwaInstallButton();
    onLocaleChange(() => renderPwaInstallButton());
    aboutInstallAppBtn.addEventListener("click", async () => {
      const result = await promptPwaInstall();
      if (result === "accepted") {
        aboutInstallAppBtn.disabled = true;
        aboutInstallAppBtn.title = t("PwaStatusInstalled");
        showToast(t("PwaStatusInstalled"), "ok");
      } else if (result === "dismissed") {
        renderPwaInstallButton();
      } else {
        showToast(t(result), "info");
      }
    });
  }

  function renderVaultSecurityCard() {
    if (!vaultSecurityCard || !vaultSecurityBody) return;
    const vs = getVaultStatus();
    if (!vs.supported) {
      vaultSecurityCard.classList.add("hidden");
      return;
    }

    vaultSecurityCard.classList.remove("hidden");
    vaultSecurityBody.innerHTML = "";

    const kv = document.createElement("table");
    kv.className = "kv-table";
    const statusText = !vs.serviceAvailable
      ? t("VaultStateUnavailable")
      : !vs.hasPassword
        ? t("VaultStateNotEnabled")
        : vs.isUnlocked
          ? t("VaultStateUnlocked")
          : t("VaultStateLocked");

    const rows = [
      [t("ColDetailStatus"), statusText],
      [t("VaultProtectedRootsLabel"), vs.protectedRoots?.length ? vs.protectedRoots.join(", ") : "—"]
    ];
    for (const [k, v] of rows) {
      const tr = document.createElement("tr");
      const th = document.createElement("th");
      th.textContent = k;
      const td = document.createElement("td");
      td.className = "mono";
      td.textContent = v;
      tr.append(th, td);
      kv.appendChild(tr);
    }
    const summaryHint = document.createElement("div");
    summaryHint.className = "muted-text";
    summaryHint.style.fontSize = "12.5px";
    summaryHint.textContent = vs.hasPassword ? t("AppLockSummaryEnabled") : t("AppLockSummaryDisabled");
    vaultSecurityBody.appendChild(summaryHint);
    vaultSecurityBody.appendChild(kv);

    if (vs.serviceAvailable && vs.hasPassword) {
      const idleRow = document.createElement("div");
      idleRow.className = "form-row";
      const idleLbl = document.createElement("span");
      idleLbl.className = "row-label";
      idleLbl.textContent = t("AppWizardIdleLockLabel");
      const idleSel = document.createElement("select");
      idleSel.className = "field-input";
      idleSel.style.maxWidth = "200px";
      const opts = [
        [0, t("SecurityIdleLockOff")],
        [5, t("VaultIdleMinutes", 5)],
        [10, t("VaultIdleMinutes", 10)],
        [15, t("VaultIdleMinutes", 15)],
        [30, t("VaultIdleMinutes", 30)],
        [60, t("VaultIdleMinutes", 60)]
      ];
      const curIdle = Number(vs.idleTimeoutMinutes || 0);
      const isPreset = opts.some(([v]) => v === curIdle);
      for (const [val, label] of opts) {
        const o = document.createElement("option");
        o.value = String(val);
        o.textContent = label;
        o.selected = curIdle === val;
        idleSel.appendChild(o);
      }
      const customOpt = document.createElement("option");
      customOpt.value = "custom";
      customOpt.textContent = t("SecurityIdleLockCustom");
      customOpt.selected = !isPreset;
      idleSel.appendChild(customOpt);

      const customInput = document.createElement("input");
      customInput.type = "number";
      customInput.min = "1";
      customInput.max = "1440";
      customInput.className = "field-input mono";
      customInput.style.maxWidth = "100px";
      customInput.value = String(isPreset ? 10 : curIdle);
      customInput.classList.toggle("hidden", isPreset);

      const customSaveBtn = document.createElement("button");
      customSaveBtn.type = "button";
      customSaveBtn.className = "tool-btn";
      customSaveBtn.textContent = t("BtnSave");
      customSaveBtn.classList.toggle("hidden", isPreset);

      idleSel.addEventListener("change", () => {
        if (idleSel.value === "custom") {
          customInput.classList.remove("hidden");
          customSaveBtn.classList.remove("hidden");
          customInput.focus();
          return;
        }
        customInput.classList.add("hidden");
        customSaveBtn.classList.add("hidden");
        runCommand(idleSel, async () => {
          await vaultApi.setIdleTimeout(Number(idleSel.value) || 0);
          await refreshVaultStatus({ promptIfLocked: false });
        });
      });
      customSaveBtn.addEventListener("click", () => {
        const mins = Math.max(1, Math.min(1440, Number(customInput.value) || 10));
        runCommand(customSaveBtn, async () => {
          await vaultApi.setIdleTimeout(mins);
          await refreshVaultStatus({ promptIfLocked: false });
          showToast(t("ToastSaved"), "ok");
        });
      });
      idleRow.append(idleLbl, idleSel, customInput, customSaveBtn);
      vaultSecurityBody.appendChild(idleRow);
      const idleHint = document.createElement("div");
      idleHint.className = "muted-text";
      idleHint.style.fontSize = "12px";
      idleHint.textContent = t("AppWizardIdleLockHint");
      vaultSecurityBody.appendChild(idleHint);

      const actionRow = document.createElement("div");
      actionRow.className = "action-row";
      const toggleBtn = document.createElement("button");
      toggleBtn.type = "button";
      toggleBtn.className = vs.isUnlocked ? "tool-btn" : "tool-btn primary";
      toggleBtn.textContent = vs.isUnlocked ? t("AppLockBtnLockNow") : t("AppLockBtnUnlock");
      toggleBtn.addEventListener("click", () => {
        if (vs.isUnlocked) {
          runCommand(toggleBtn, async () => {
            await lockVaultNow();
          });
        } else {
          openVaultUnlockOverlay();
        }
      });
      actionRow.appendChild(toggleBtn);
      vaultSecurityBody.appendChild(actionRow);
    }
  }

  // Remote policy lock & hint enforcement
  let remotePolicyLocked = new Set();
  let remotePolicyHints = {};

  function getPolicyControlBindings() {
    return [
      { keys: ["GroupMediaByDevice"], elements: [prefGroupByDevice] },
      { keys: ["SyncExifToLastWriteTime"], elements: [prefSyncExifMtime] },
      { keys: ["SyncExifToCreationTime"], elements: [prefSyncExifCtime] },
      { keys: ["AutoCompleteLivePhotoPair"], elements: [prefLivePair] },
      { keys: ["AutoCompleteAaeSidecar"], elements: [prefAaeSidecar] },
      { keys: ["AutoCompleteRawJpg"], elements: [prefRawJpg] },
      { keys: ["ReadTimeoutSeconds"], elements: [prefReadTimeout] },
      { keys: ["GooglePhotosThreads"], elements: [prefGpThreads] },
      { keys: ["GooglePhotosUnlimitedQuality", "GooglePhotosStorageSaver"], elements: [prefGpQuality] },
      { keys: ["GooglePhotosLiveStrategy"], elements: [prefGpLiveStrategy] },
      { keys: ["GooglePhotosSkipExistingFilenames"], elements: [prefGpSkipExisting] },
      { keys: ["GooglePhotosTimeoutSeconds"], elements: [prefGpTimeout] },
      { keys: ["GooglePhotosAutoRetryAttempts"], elements: [prefGpRetry] },
      { keys: ["CurrentLanguage"], elements: Array.from(langBtns) }
    ];
  }

  function applyRemotePolicyLocks() {
    for (const binding of getPolicyControlBindings()) {
      const matchedKey = binding.keys.find((k) => remotePolicyLocked.has(k)) || "";
      const locked = Boolean(matchedKey);
      for (const el of binding.elements) {
        if (!el) continue;
        el.disabled = locked;
        const container = el.closest(".toggle-row, .field-row, label") || el.parentElement;
        if (locked) {
          el.dataset.policyLockedKey = matchedKey;
          if (container) container.dataset.policyLockedKey = matchedKey;
        } else {
          delete el.dataset.policyLockedKey;
          if (container && container.dataset.policyLockedKey && binding.keys.includes(container.dataset.policyLockedKey)) {
            delete container.dataset.policyLockedKey;
          }
        }
      }
    }
  }

  async function showPolicyLockedHint(policyKey) {
    if (!policyKey) return;
    let message = remotePolicyHints[policyKey]?.message || t("RemoteSettingLockedHint");
    try {
      const res = await remoteApi.consumeHint(policyKey);
      if (res?.message) message = res.message;
      delete remotePolicyHints[policyKey];
    } catch {
      // Best-effort receipt.
    }

    const okBtn = document.createElement("button");
    okBtn.type = "button";
    okBtn.className = "tool-btn primary";
    okBtn.textContent = t("BtnOk") || "OK";

    const modal = pushModal({
      id: "remote-policy-hint",
      title: t("RemoteSettingLockedTitle"),
      body: message,
      footer: [okBtn]
    });
    okBtn.addEventListener("click", () => modal.close());
  }

  screen.addEventListener("click", (e) => {
    const target = e.target?.closest?.("[data-policy-locked-key]");
    const key = target?.dataset?.policyLockedKey;
    if (!key) return;
    e.preventDefault();
    e.stopPropagation();
    showPolicyLockedHint(key);
  }, true);

  async function refreshRemotePolicy() {
    if (!store.authenticated) return;
    try {
      const state = await remoteApi.policy();
      remotePolicyLocked = new Set(Array.isArray(state?.lockedKeys) ? state.lockedKeys : []);
      remotePolicyHints = state?.hints && typeof state.hints === "object" ? { ...state.hints } : {};
      applyRemotePolicyLocks();
    } catch {
      // Policy lookup is best-effort.
    }
  }

  function renderNearDupSummary(summary) {
    if (!toolNearDupSummary) return;
    if (!summary) {
      toolNearDupSummary.textContent = t("NearDupNoSummary");
      return;
    }
    const when = summary.scannedAtUtc ? new Date(summary.scannedAtUtc).toLocaleString() : "—";
    toolNearDupSummary.textContent = t("NearDupLastSummary")
      .replace("{0}", when)
      .replace("{1}", String(summary.groupCount ?? 0))
      .replace("{2}", summary.reclaimableText || "0 B");
  }

  async function loadNearDupSummary() {
    if (!toolNearDupSummary) return;
    try {
      const res = await toolsApi.nearDuplicateSummary(store.primaryRootId);
      renderNearDupSummary(res?.hasSummary ? res.summary : null);
    } catch {
      renderNearDupSummary(null);
    }
  }

  function renderNearDupGroups() {
    if (!toolNearDupGroups) return;
    toolNearDupGroups.innerHTML = "";
    if (toolNearDupApplyAllBtn) {
      toolNearDupApplyAllBtn.classList.toggle("hidden", nearDupGroupsState.length === 0);
    }
    if (nearDupGroupsState.length === 0) return;

    for (const group of nearDupGroupsState) {
      const card = document.createElement("div");
      card.className = "near-dup-group";

      const head = document.createElement("div");
      head.className = "near-dup-group-head";
      const title = document.createElement("span");
      title.className = "small";
      title.style.fontWeight = "600";
      title.textContent = `${t("NearDupGroupLabel").replace("{0}", group.groupId)} (${group.items.length})`;
      const confirmBtn = document.createElement("button");
      confirmBtn.type = "button";
      confirmBtn.className = "tool-btn";
      confirmBtn.textContent = t("BtnNearDupConfirmGroup");
      confirmBtn.addEventListener("click", () => {
        const keeper = group.items[group.selectedKeeperIndex] || group.items[0];
        const toRecycle = group.items.filter((_, idx) => idx !== group.selectedKeeperIndex);
        if (toRecycle.length === 0) return;
        const msg = t("NearDupConfirmRecyclePrompt").replace("{0}", String(toRecycle.length));
        if (!window.confirm(msg)) return;
        runCommand(confirmBtn, async () => {
          const payload = toRecycle.map((it) => ({
            root: it.root,
            relativePath: it.relativePath,
            keeperRoot: keeper.root,
            keeperRelativePath: keeper.relativePath,
            pairedMotionRelativePath: it.pairedMotionRelativePath || null
          }));
          const res = await toolsApi.recycleNearDuplicates(store.primaryRootId, payload);
          nearDupGroupsState = nearDupGroupsState.filter((g) => g.groupId !== group.groupId);
          renderNearDupGroups();
          await loadRecycledCopies();
          if (toolNearDupStatus) {
            setStatus(
              toolNearDupStatus,
              t("NearDupRecycledDone").replace("{0}", String(res.recycledCount ?? 0)),
              "ok"
            );
          }
        });
      });
      head.append(title, confirmBtn);

      const grid = document.createElement("div");
      grid.className = "near-dup-items";
      group.items.forEach((it, idx) => {
        const isKeep = idx === group.selectedKeeperIndex;
        const tile = document.createElement("label");
        tile.className = `near-dup-item${isKeep ? " is-keeper" : ""}`;

        const img = document.createElement("img");
        img.className = "near-dup-thumb";
        img.loading = "lazy";
        img.src = it.thumbUrl || "";
        img.alt = it.fileName || it.relativePath;

        const radioRow = document.createElement("div");
        radioRow.style.display = "flex";
        radioRow.style.alignItems = "center";
        radioRow.style.gap = "6px";
        const radio = document.createElement("input");
        radio.type = "radio";
        radio.name = `neardup-${group.groupId}`;
        radio.checked = isKeep;
        radio.addEventListener("change", () => {
          group.selectedKeeperIndex = idx;
          renderNearDupGroups();
        });
        const keepLbl = document.createElement("span");
        keepLbl.className = "small";
        keepLbl.style.fontWeight = "600";
        keepLbl.textContent = isKeep ? t("NearDupKeepLabel") : t("NearDupRecycleLabel");
        radioRow.append(radio, keepLbl);
        if (it.isRecommendedKeep) {
          const badge = document.createElement("span");
          badge.className = "near-dup-badge";
          badge.textContent = t("NearDupRecommendedBadge");
          radioRow.appendChild(badge);
        }

        const meta = document.createElement("div");
        meta.className = "near-dup-meta";
        const resText = it.width && it.height ? `${it.width}×${it.height}` : "—";
        const takenText = it.takenAt ? new Date(it.takenAt).toLocaleString() : "—";
        const liveTag = it.hasLiveMotionClip ? " · Live" : "";
        meta.innerHTML = `
          <div><strong>${it.format || "—"}${liveTag}</strong> · ${it.sizeText || "—"} · ${resText}</div>
          <div>${it.deviceName || "—"}</div>
          <div>${takenText}</div>
          <div class="mono">${it.fileName || it.relativePath}</div>
        `;

        tile.append(img, radioRow, meta);
        grid.appendChild(tile);
      });

      card.append(head, grid);
      toolNearDupGroups.appendChild(card);
    }
  }

  if (toolNearDupScanBtn) {
    toolNearDupScanBtn.addEventListener("click", () => {
      runCommand(
        toolNearDupScanBtn,
        async () => {
          if (toolNearDupStatus) setStatus(toolNearDupStatus, t("NearDupScanning"), "info");
          const res = await toolsApi.scanNearDuplicates(store.primaryRootId);
          renderNearDupSummary(res?.summary || null);
          nearDupGroupsState = (res?.groups || []).map((g) => {
            const recIdx = Math.max(0, (g.items || []).findIndex((x) => x.isRecommendedKeep));
            return { ...g, selectedKeeperIndex: recIdx };
          });
          renderNearDupGroups();
          if (toolNearDupStatus) {
            const msg = nearDupGroupsState.length > 0
              ? t("NearDupScanFound").replace("{0}", String(nearDupGroupsState.length))
              : t("NearDupScanNone");
            setStatus(toolNearDupStatus, msg, "ok");
          }
        },
        {
          onError: (err) => {
            if (toolNearDupStatus) setStatus(toolNearDupStatus, tError(err), "err");
          }
        }
      );
    });
  }

  if (toolNearDupApplyAllBtn) {
    toolNearDupApplyAllBtn.addEventListener("click", () => {
      const payload = [];
      for (const group of nearDupGroupsState) {
        const keeper = group.items[group.selectedKeeperIndex] || group.items[0];
        group.items.forEach((it, idx) => {
          if (idx !== group.selectedKeeperIndex) {
            payload.push({
              root: it.root,
              relativePath: it.relativePath,
              keeperRoot: keeper.root,
              keeperRelativePath: keeper.relativePath,
              pairedMotionRelativePath: it.pairedMotionRelativePath || null
            });
          }
        });
      }
      if (payload.length === 0) return;
      if (!window.confirm(t("NearDupConfirmRecyclePrompt").replace("{0}", String(payload.length)))) return;
      runCommand(toolNearDupApplyAllBtn, async () => {
        const res = await toolsApi.recycleNearDuplicates(store.primaryRootId, payload);
        nearDupGroupsState = [];
        renderNearDupGroups();
        await loadRecycledCopies();
        if (toolNearDupStatus) {
          setStatus(
            toolNearDupStatus,
            t("NearDupRecycledDone").replace("{0}", String(res.recycledCount ?? 0)),
            "ok"
          );
        }
      });
    });
  }

  function refreshActiveSubTabData() {
    if (!store.authenticated || store.tab !== "settings") return;
    refreshRemotePolicy();
    if (store.settingsSubTab === "tools") {
      loadRecycledCopies();
      loadNearDupSummary();
      refreshDbMetrics();
      refreshOrganizeScheme();
    } else if (store.settingsSubTab === "security") {
      refreshVaultStatus({ promptIfLocked: false }).catch(() => {});
    } else if (store.settingsSubTab === "other") {
      serverUpdateController.refreshStatus();
    } else if (store.settingsSubTab === "more") {
      moreController.ensureLoaded();
    } else if (store.settingsSubTab === "server") {
      serverPanel.reload();
    } else if (store.settingsSubTab === "modules") {
      modulesPanel.reload();
    }
  }

  // Subscriptions
  store.on("nav", () => {
    renderSubNav();
    refreshActiveSubTabData();
  });
  store.on("auth", () => {
    renderSubNav();
    refreshActiveSubTabData();
    if (store.authenticated) {
      refreshRemotePolicy();
      serverUpdateController.refreshStatus();
      setTimeout(() => {
        if (store.authenticated) serverUpdateController.refreshStatus();
      }, 4500);
    }
  });
  let lastVaultUnlocked = null;
  onVaultStatusChange((vs) => {
    renderVaultSecurityCard();
    const isUnlocked = Boolean(vs?.isUnlocked);
    const transitioned = lastVaultUnlocked !== null && lastVaultUnlocked !== isUnlocked;
    lastVaultUnlocked = isUnlocked;
    if (transitioned && store.authenticated) {
      store.loadSettings().catch(() => {});
      if (store.tab === "settings" && store.settingsSubTab === "tools") {
        loadRecycledCopies();
        loadNearDupSummary();
        refreshDbMetrics();
        refreshOrganizeScheme();
      }
    }
  });
  store.on("root", () => {
    if (store.authenticated && store.tab === "settings" && store.settingsSubTab === "tools") {
      loadRecycledCopies();
      loadNearDupSummary();
      refreshDbMetrics();
      refreshOrganizeScheme();
    }
  });
  store.on("settings", () => {
    renderRoots();
    renderCodecStatus();
    const localFs = Boolean(store.settings?.localFsAvailable);
    if (addRootBrowseBtn) addRootBrowseBtn.classList.toggle("hidden", !localFs);
    if (settingsOpenPrimaryRootBtn) settingsOpenPrimaryRootBtn.classList.toggle("hidden", !localFs || !store.primaryRootId);
    if (settingsIncludeLibraryBrowseBtn) settingsIncludeLibraryBrowseBtn.classList.toggle("hidden", !localFs);
    if (settingsCrossDriveSummary) {
      const archiveCount = (store.settings.roots || []).filter((r) => r.hasArchive).length;
      if (archiveCount > 1) {
        setInlineStatus(settingsCrossDriveSummary, t("CrossDriveSummaryFormat", archiveCount), "ok");
      } else {
        setInlineStatus(settingsCrossDriveSummary, "", "");
      }
    }
  });
  store.on("preferences", renderPreferences);
  store.on("theme", renderLangAndTheme);
  onLocaleChange(() => {
    renderRoots();
    renderPreferences();
    renderLangAndTheme();
    renderVaultSecurityCard();
    serverUpdateController.render();
    modulesPanel.render();
  });

  renderSubNav();
  renderLangAndTheme();
  renderVaultSecurityCard();
}
