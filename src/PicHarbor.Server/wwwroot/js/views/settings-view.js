import { authApi, runCommand, settingsApi, toolsApi, vaultApi } from "../api.js";
import { getLocale, loadLocale, onLocaleChange, t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { openFolderBrowserModal } from "../components/folder-browser-modal.js";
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
  const rootsStatus = document.getElementById("settingsRootsStatus");
  const addRootForm = document.getElementById("addRootForm");
  const addRootPath = document.getElementById("addRootPath");
  const addRootBrowseBtn = document.getElementById("addRootBrowseBtn");
  const addRootName = document.getElementById("addRootName");
  const addRootBtn = document.getElementById("addRootBtn");

  // Backup prefs
  const prefGroupByDevice = document.getElementById("prefGroupByDevice");
  const prefOrganizeScheme = document.getElementById("prefOrganizeScheme");
  const prefRebackupDeleted = document.getElementById("prefRebackupDeleted");
  const prefVerificationRadios = screen.querySelectorAll('input[name="prefVerificationMode"]');
  const backupPrefStatus = document.getElementById("settingsBackupPrefStatus");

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
  const aboutVersion = document.getElementById("aboutVersion");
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
    const { roots, version, bindMode, port, platform } = store.settings;
    aboutVersion.textContent = version || "—";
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
    prefRebackupDeleted.checked = Boolean(p.rebackupDeletedPhotos);
    prefVerificationRadios.forEach((r) => {
      r.checked = r.value === (p.verificationMode || "normal");
    });

    prefLivePair.checked = Boolean(p.autoCompleteLivePair);
    prefAaeSidecar.checked = Boolean(p.autoCompleteAaeSidecar);
    prefRawJpg.checked = Boolean(p.autoCompleteRawJpg);

    prefProxy.value = p.googlePhotosProxy || "";
    prefGpQuality.value = p.googlePhotosQuality || "unlimited";
    prefGpLiveStrategy.value = p.googlePhotosLiveStrategy || "applePair";
    prefGpSkipExisting.checked = Boolean(p.googlePhotosSkipExistingFilenames);
    prefGpThreads.value = String(p.googlePhotosThreads ?? 3);
    prefGpTimeout.value = String(p.googlePhotosTimeoutSeconds ?? 60);
    prefGpRetry.value = String(p.googlePhotosAutoRetryAttempts ?? 3);
    renderRangeReadouts();

    prefFtpHost.value = p.androidFtpHost || "";
    prefFtpPort.value = String(p.androidFtpPort ?? 2121);
    prefFtpUser.value = p.androidFtpUser || "";
    prefFtpPass.value = "";
    prefFtpPass.placeholder = p.androidFtpHasPassword ? t("PasswordSavedPlaceholder") : "";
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

  // Android FTP defaults
  ftpForm.addEventListener("submit", (e) => {
    e.preventDefault();
    runCommand(
      ftpSaveBtn,
      async () => {
        const patch = {
          androidFtpHost: prefFtpHost.value.trim(),
          androidFtpPort: Number(prefFtpPort.value) || 2121,
          androidFtpUser: prefFtpUser.value.trim()
        };
        if (prefFtpPass.value !== "") {
          patch.androidFtpPassword = prefFtpPass.value;
        }
        await store.updatePreferences(patch);
        setInlineStatus(ftpStatus, t("ToastSaved"), "ok");
      },
      (err) => setInlineStatus(ftpStatus, tError(err.code), "err")
    );
  });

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
      restoreBtn.textContent = t("BtnRestoreCopy");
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
      runCommand(
        toolReorgPreviewBtn,
        async () => {
          setInlineStatus(toolReorgStatus, "", "");
          const res = await toolsApi.reorganizePreview(store.primaryRootId, toolReorgScheme.value);
          setInlineStatus(
            toolReorgStatus,
            t("ReorgSummaryFormat", res.moveCount ?? 0, res.alreadyPlaced ?? 0, res.collisions ?? 0),
            "ok"
          );
          toolReorgPreviewBody.innerHTML = "";
          const items = Array.isArray(res.items) ? res.items : [];
          toolReorgPreviewWrap.classList.toggle("hidden", items.length === 0);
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
          toolReorgPreviewWrap.classList.add("hidden");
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
          const res = await toolsApi.maintenanceCheck(store.primaryRootId);
          setInlineStatus(
            toolMaintStatus,
            t("LibraryCheckDoneFormat", res.checkedCount ?? 0, res.recycledCount ?? 0, res.purgedCount ?? 0),
            res.errors?.length ? "err" : "ok"
          );
          renderRecycledItems(res.recycledItems || []);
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
          const res = await toolsApi.dbRepair(store.primaryRootId);
          setInlineStatus(toolDbStatus, t("DbRepairDoneFormat", res.scannedCount ?? 0, res.removedGhostCount ?? 0), "ok");
          await refreshDbMetrics();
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
          const res = await toolsApi.exifSync(
            store.primaryRootId,
            Boolean(toolExifSyncMtime?.checked),
            Boolean(toolExifSyncCtime?.checked)
          );
          setInlineStatus(toolExifSyncStatus, t("ExifSyncDoneFormat", res.scannedCount ?? 0, res.updatedCount ?? 0), "ok");
        },
        (err) => setInlineStatus(toolExifSyncStatus, err.message || tError(err.code), "err")
      );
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
      [t("PropStatus"), statusText],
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
    vaultSecurityBody.appendChild(kv);

    if (vs.serviceAvailable && vs.hasPassword) {
      const idleRow = document.createElement("div");
      idleRow.className = "form-row";
      const idleLbl = document.createElement("span");
      idleLbl.className = "row-label";
      idleLbl.textContent = t("VaultIdleTimeoutLabel");
      const idleSel = document.createElement("select");
      idleSel.className = "field-input";
      idleSel.style.maxWidth = "200px";
      const opts = [
        [0, t("VaultIdleOff")],
        [5, t("VaultIdleMinutes", 5)],
        [15, t("VaultIdleMinutes", 15)],
        [30, t("VaultIdleMinutes", 30)],
        [60, t("VaultIdleMinutes", 60)]
      ];
      for (const [val, label] of opts) {
        const o = document.createElement("option");
        o.value = String(val);
        o.textContent = label;
        o.selected = Number(vs.idleTimeoutMinutes || 0) === val;
        idleSel.appendChild(o);
      }
      idleSel.addEventListener("change", () => {
        runCommand(idleSel, async () => {
          await vaultApi.setIdleTimeout(Number(idleSel.value) || 0);
          await refreshVaultStatus({ promptIfLocked: false });
        });
      });
      idleRow.append(idleLbl, idleSel);
      vaultSecurityBody.appendChild(idleRow);

      const actionRow = document.createElement("div");
      actionRow.className = "action-row";
      const toggleBtn = document.createElement("button");
      toggleBtn.type = "button";
      toggleBtn.className = vs.isUnlocked ? "tool-btn" : "tool-btn primary";
      toggleBtn.textContent = vs.isUnlocked ? t("VaultLockNow") : t("VaultUnlockBtn");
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

  // Subscriptions
  store.on("nav", () => {
    renderSubNav();
    if (store.authenticated && store.tab === "settings" && store.settingsSubTab === "tools") {
      loadRecycledCopies();
      refreshDbMetrics();
    }
    if (store.authenticated && store.tab === "settings" && store.settingsSubTab === "security") {
      refreshVaultStatus({ promptIfLocked: false }).catch(() => {});
    }
  });
  onVaultStatusChange(renderVaultSecurityCard);
  store.on("root", () => {
    if (store.authenticated && store.tab === "settings" && store.settingsSubTab === "tools") {
      loadRecycledCopies();
      refreshDbMetrics();
    }
  });
  store.on("settings", () => {
    renderRoots();
    if (addRootBrowseBtn) {
      addRootBrowseBtn.classList.toggle("hidden", !store.settings?.localFsAvailable);
    }
  });
  store.on("preferences", renderPreferences);
  store.on("theme", renderLangAndTheme);
  onLocaleChange(() => {
    renderRoots();
    renderPreferences();
    renderLangAndTheme();
    renderVaultSecurityCard();
  });

  renderSubNav();
  renderLangAndTheme();
  renderVaultSecurityCard();
}
