import { deviceIdentityApi, runCommand } from "../api.js";
import { t, tError } from "../i18n.js";
import { store } from "../shell-store.js";
import { pushModal, showToast } from "./modal-stack.js";

/**
 * Verifies device identity before transfer.
 * - If matched: resolves immediately with `{ ok: true, mode: "bound", deviceCode, udid, archiveFolder }`.
 * - If missing / unknown / legacy PH: opens the explicit 2-choice modal:
 *     (1) Enter phone number (Android) / Apple serial (iPhone) to derive 6-char device code & bind
 *     (2) Explicitly choose "Use Temporary Device" (no code generated, no file written to phone)
 * - If cancelled: resolves with `{ ok: false, cancelled: true }`.
 */
export async function verifyOrBindDeviceIdentity({
  libraryId = store.primaryRootId,
  platform = "android",
  model = "UNKNOWN",
  host = "",
  port = 2121,
  username = "anonymous",
  password = "",
  writeToFtp = false,
  deviceCodeHint = "",
  udidHint = "",
  forceBindModal = false,
  tempUdid = "",
  legacyUdid = "",
  legacyPhCode = ""
}) {
  let verifyResult = null;
  if (!forceBindModal) {
    try {
      verifyResult = await deviceIdentityApi.verify({
        libraryId,
        platform,
        model,
        host: host || null,
        port,
        username: username || null,
        password: password || null,
        deviceCodeHint: deviceCodeHint || null,
        udidHint: udidHint || null
      });
      if (verifyResult?.state === "matched" && verifyResult.matchedDevice) {
        return {
          ok: true,
          mode: "bound",
          deviceCode: verifyResult.deviceCode,
          udid: verifyResult.matchedDevice.udid,
          archiveFolder: verifyResult.matchedDevice.archiveFolder
        };
      }
    } catch (_) {
      verifyResult = { state: "code_missing", normalizedModel: model };
    }
  }

  return new Promise((resolve) => {
    let settled = false;
    const finish = (val) => {
      if (settled) return;
      settled = true;
      resolve(val);
    };

    const isIPhone = platform.toLowerCase() === "iphone";
    const resolvedModel = verifyResult?.normalizedModel || model || "UNKNOWN";
    const resolvedLegacyPh = legacyPhCode || verifyResult?.legacyPhCode || "";
    const resolvedLegacyUdid = legacyUdid || verifyResult?.matchedDevice?.udid || "";

    const body = document.createElement("div");
    body.className = "stack";

    const isLegacyUpdate = verifyResult?.state === "legacy_migration_required" || Boolean(resolvedLegacyPh) || Boolean(resolvedLegacyUdid);
    const intro = document.createElement("div");
    intro.className = "muted";
    intro.textContent = isLegacyUpdate
      ? t("DeviceIdentityLegacyUpdatePrompt")
      : (isIPhone ? t("DeviceIdentityIPhoneHint") : t("DeviceIdentityAndroidHint"));
    body.appendChild(intro);

    const modelRow = document.createElement("div");
    modelRow.className = "field-group";
    const modelLbl = document.createElement("label");
    modelLbl.textContent = t("DeviceIdentityModelLabel");
    const modelInput = document.createElement("input");
    modelInput.type = "text";
    modelInput.className = "field-input mono";
    modelInput.value = resolvedModel;
    modelRow.append(modelLbl, modelInput);
    body.appendChild(modelRow);

    const inputRow = document.createElement("div");
    inputRow.className = "field-group";
    const inputLbl = document.createElement("label");
    inputLbl.textContent = isIPhone ? t("DeviceIdentitySerialLabel") : t("DeviceIdentityPhoneLabel");
    const secretInput = document.createElement("input");
    secretInput.type = "text";
    secretInput.className = "field-input mono";
    secretInput.placeholder = isIPhone ? t("DeviceIdentitySerialPlaceholder") : t("DeviceIdentityPhonePlaceholder");
    inputRow.append(inputLbl, secretInput);
    body.appendChild(inputRow);

    const warnBox = document.createElement("div");
    warnBox.className = "inline-status err hidden";
    body.appendChild(warnBox);

    const confirmSameModelRow = document.createElement("label");
    confirmSameModelRow.className = "check-row hidden";
    const confirmSameModelCheck = document.createElement("input");
    confirmSameModelCheck.type = "checkbox";
    const confirmSameModelSpan = document.createElement("span");
    confirmSameModelSpan.textContent = t("DeviceIdentityConfirmNewOnSameModel");
    confirmSameModelRow.append(confirmSameModelCheck, confirmSameModelSpan);
    body.appendChild(confirmSameModelRow);

    const stepsBox = document.createElement("div");
    stepsBox.className = "inline-status hidden";
    body.appendChild(stepsBox);

    const cancelBtn = document.createElement("button");
    cancelBtn.type = "button";
    cancelBtn.className = "tool-btn";
    cancelBtn.textContent = t("BtnCancel");

    const tempBtn = document.createElement("button");
    tempBtn.type = "button";
    tempBtn.className = "tool-btn";
    tempBtn.textContent = isLegacyUpdate ? t("BtnUseTempTransfer") : t("BtnUseTemporaryDevice");

    const bindBtn = document.createElement("button");
    bindBtn.type = "button";
    bindBtn.className = "tool-btn primary";
    bindBtn.textContent = isLegacyUpdate ? t("BtnUpdateNow") : t("BtnBindDeviceIdentity");

    const footerButtons = forceBindModal ? [cancelBtn, bindBtn] : [cancelBtn, tempBtn, bindBtn];

    const modal = pushModal({
      id: "device-identity-modal",
      title: t("DeviceIdentityModalTitle"),
      body,
      footer: footerButtons,
      onClose: () => finish({ ok: false, cancelled: true })
    });

    cancelBtn.addEventListener("click", () => modal.close());

    tempBtn.addEventListener("click", () => {
      runCommand(
        tempBtn,
        async () => {
          const res = await deviceIdentityApi.useTemporary({
            libraryId,
            platform,
            model: modelInput.value.trim() || resolvedModel
          });
          showToast(t("DeviceIdentityTempSelectedToast"), "info");
          finish({
            ok: true,
            mode: "temporary",
            deviceCode: null,
            udid: res?.device?.udid || "",
            archiveFolder: res?.device?.archiveFolder || ""
          });
          modal.close();
        },
        (err) => {
          warnBox.className = "inline-status err";
          warnBox.textContent = err.message || tError(err.code);
        }
      );
    });

    bindBtn.addEventListener("click", () => {
      warnBox.className = "inline-status hidden";
      warnBox.textContent = "";
      const val = secretInput.value.trim();
      if (!val) {
        warnBox.className = "inline-status err";
        warnBox.textContent = isIPhone ? t("DeviceIdentitySerialRequired") : t("DeviceIdentityPhoneRequired");
        return;
      }

      runCommand(
        bindBtn,
        async () => {
          const targetModel = modelInput.value.trim() || resolvedModel;
          if (isLegacyUpdate && !isIPhone) {
            const prev = await deviceIdentityApi.preview({
              platform,
              model: targetModel,
              phoneNumber: val
            });
            const confirmed = await openLegacyConfirmModal(prev.normalizedModel || targetModel, prev.phoneLast4 || "", prev.deviceCode || "");
            if (!confirmed) {
              return;
            }
          }

          stepsBox.className = "inline-status";
          stepsBox.textContent = t("DeviceIdentityBindingProgress");
          const res = await deviceIdentityApi.bind({
            libraryId,
            platform,
            model: targetModel,
            phoneNumber: isIPhone ? null : val,
            appleSerial: isIPhone ? val : null,
            confirmNewOnSameModel: confirmSameModelCheck.checked,
            legacyUdid: resolvedLegacyUdid || null,
            legacyPhCode: resolvedLegacyPh || null,
            tempUdid: tempUdid || null,
            writeToFtp: Boolean(writeToFtp && host),
            host: host || null,
            port,
            username: username || null,
            password: password || null
          });

          if (res?.sameModelWarning) {
            stepsBox.className = "inline-status hidden";
            warnBox.className = "inline-status err";
            warnBox.textContent = t("DeviceIdentitySameModelWarning");
            confirmSameModelRow.classList.remove("hidden");
            return;
          }

          showToast(t("DeviceIdentityBoundToast", res.deviceCode), "ok");
          finish({
            ok: true,
            mode: "bound",
            deviceCode: res.deviceCode,
            udid: res.udid,
            archiveFolder: res.archiveFolder,
            mergedFromTemporary: Boolean(res.mergedFromTemporary)
          });
          modal.close();
        },
        (err) => {
          stepsBox.className = "inline-status hidden";
          warnBox.className = "inline-status err";
          warnBox.textContent = err.message || tError(err.code);
        }
      );
    });

    setTimeout(() => secretInput.focus(), 30);
  });
}

function openLegacyConfirmModal(model, phoneLast4, deviceCode) {
  return new Promise((resolve) => {
    let settled = false;
    const finish = (v) => {
      if (settled) return;
      settled = true;
      resolve(v);
    };

    const body = document.createElement("div");
    body.className = "stack";
    const text = document.createElement("div");
    text.style.whiteSpace = "pre-line";
    text.textContent = t("FmtDeviceIdentityConfirmUpdateBody", model, phoneLast4, deviceCode);
    body.appendChild(text);

    const cancelBtn = document.createElement("button");
    cancelBtn.type = "button";
    cancelBtn.className = "tool-btn";
    cancelBtn.textContent = t("BtnCancel");

    const okBtn = document.createElement("button");
    okBtn.type = "button";
    okBtn.className = "tool-btn primary";
    okBtn.textContent = t("BtnConfirmWriteCode");

    const modal = pushModal({
      id: "device-identity-confirm-update",
      title: t("DeviceIdentityConfirmUpdateTitle"),
      body,
      footer: [cancelBtn, okBtn],
      onClose: () => finish(false)
    });

    cancelBtn.addEventListener("click", () => modal.close());
    okBtn.addEventListener("click", () => {
      finish(true);
      modal.close();
    });
  });
}
