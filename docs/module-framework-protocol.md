# PicHarbor Module Framework v1 Protocol & Architecture Specification

This document defines the package format, trust & signature gate, capability model, lifecycle state machine, settings schema, local blacklist checkpoints, and JSON-RPC 2.0 protocol for PicHarbor Module Framework v1.

## 1. Architecture & Four Execution Layers

PicHarbor modules are external packages isolated from the backup host. All modules use the same package and manifest model regardless of publisher; trust is separated by **official** vs **third_party** (never built-in vs external).

The manifest `execution` block is intentionally layer-neutral so future hosts and module tiers can share one schema without hardcoding native-process assumptions:

| Execution Layer (`execution.kind`) | Description | v1 Host Support |
| --- | --- | --- |
| `native_process` | Isolated OS child process communicating via JSON-RPC 2.0 over stdio | **Implemented** |
| `declarative` | Declarative UI / workflow specification | Reserved in manifest & handshake |
| `js_sandbox` | Embedded JavaScript sandbox runtime | Reserved in manifest & handshake |
| `remote_server` | Server-driven remote execution layer | Reserved in manifest & handshake |

Packages targeting only unimplemented layers are parsed and validated cleanly, and enabling them on a v1 host fails explicitly with `MODULE_UNSUPPORTED_EXECUTION_LAYER`.

## 2. Package Layout & Manifest (`module.json`)

A module package is either a local directory or a `.zip` archive (with zip-slip path traversal protection, max 512 entries, max 64 MiB uncompressed) containing:

- `module.json` — required manifest (UTF-8 JSON, max 256 KiB)
- `signature.json` — required official ECDSA countersignature envelope
- Entry executable / scripts / assets referenced by `execution`

### Manifest Fields (`schemaVersion: 1`)

- `schemaVersion`: integer, must be `1`.
- `id`: lowercase identifier (`^[a-z][a-z0-9]*(?:[._-][a-z0-9]+)*$`, 3–80 chars), e.g. `picharbor.sample.echo`.
- `name`, `nameKey`: display name and optional localization key.
- `description`, `descriptionKey`: optional description and localization key.
- `version`: semantic version (`major.minor.patch[-pre][+build]`).
- `author`: required publisher/author string.
- `trustTier`: `"official"` or `"third_party"`.
- `minHostApiVersion`: `"major.minor"` string (e.g. `"1.0"`).
- `execution`:
  - `kind`: one of `native_process`, `declarative`, `js_sandbox`, `remote_server`.
  - `supportedLayers`: optional array of supported layer names.
  - `entry` (required for `native_process`): `{ command, args, workingDirectory?, env?, platformOverrides? }`.
    - `@python` resolves the host's Python runtime (`PlatformServices.PythonRuntime` with `python3`/`python` fallback).
    - Relative paths are confined strictly inside the package root.
- `capabilities`: deduplicated list of required capabilities.
- `networkEgress`: optional declaration object (`protocols`, `allowedHosts`, `reasonKey`), allowed only when `network.egress` is declared.
- `contributions`:
  - `settings`: array of setting schema items (`key`, `type`, `default`, `labelKey`, `descriptionKey`, `required`, `secret`, `min`, `max`, `minLength`, `maxLength`, `options`).
  - `commands`: array of `{ id, title?, titleKey?, description?, descriptionKey? }`.
  - `events`: array of event topic strings.
  - `ui`: optional reserved object for future UI contribution surfaces.
- `i18n`: optional inline translation map keyed by locale (`zh-CN`, `en-US`, `zh-HK`).

## 3. Official ECDSA Signature Gate

v1 enforces an official countersignature gate on install (and re-verifies integrity before launch). Third-party approval workflows, catalogs, and marketplaces are intentionally deferred beyond v1.

Signing reuses the exact cryptographic parameters of `src/PicHarbor.Core/Remote/harbor_remote.py`:

- Curve: NIST P-256 (`secp256r1`)
- Hash & Signature Format: SHA-256 + strict ASN.1 DER ECDSA (`Rfc3279DerSequence`, canonical positive `r` and `s`)
- Production Trusted Key ID: `picharbor-2026`
- Production Public Key Coordinates (base64url):
  - `X`: `iuedfHRaV44kApnWvkzd4I8845b5jR3fF-J4ZhT-4d8`
  - `Y`: `VnI6wfaBJwEcODfDuEm8Hw1ck7ucrVV6xfMRma3YH2U`

### Envelope Format (`signature.json`)

```json
{
  "key_id": "picharbor-2026",
  "payload": "<base64 UTF-8 JSON>",
  "signature": "<base64 strict DER ECDSA/SHA-256 over raw payload bytes>"
}
```

Decoded `payload` JSON:

```json
{
  "schema": 1,
  "app": "picharbor",
  "kind": "module",
  "module_id": "picharbor.sample.echo",
  "version": "1.0.0",
  "trust_tier": "official",
  "files": {
    "module.json": "<lowercase sha256 hex>",
    "main.py": "<lowercase sha256 hex>"
  }
}
```

Verification enforces:
1. `signature.json` exists (`MODULE_SIGNATURE_MISSING` if absent).
2. `key_id` is in the trusted official key ring (`MODULE_SIGNATURE_KEY` if untrusted).
3. `signature` passes strict DER syntax check (`MODULE_SIGNATURE_FORMAT`) and ECDSA/SHA-256 verification (`MODULE_SIGNATURE_INVALID`).
4. Decoded payload metadata matches `module.json` (`MODULE_SIGNATURE_PAYLOAD_MISMATCH`).
5. Every file in the package (excluding `signature.json`) matches the signed SHA-256 inventory with zero missing, modified, or extra unsigned files (`MODULE_PACKAGE_INTEGRITY_FAILED`).

## 4. Transport & Versioning Policy

### Transport Framing
- Bidirectional **JSON-RPC 2.0** over `stdin` (Host -> Module) and `stdout` (Module -> Host).
- Framing: **NDJSON** — one UTF-8 JSON object per `\n`-terminated line (MCP stdio convention).
- `stderr` is strictly reserved for diagnostic output and captured into the module log ring buffer; modules MUST NOT emit non-JSON text to `stdout`.

### Versioning Policy
- Versions follow `major.minor` (current v1: `hostApiVersion = "1.0"`, `protocolVersion = "1.0"`).
- **Compatibility Rule**: A host at `H.major.H.minor` is compatible with a module declaring `minHostApiVersion = M.major.M.minor` if and only if:
  - `H.major == M.major`, AND
  - `H.minor >= M.minor`.
- Minor bumps (`1.0` -> `1.1`) are strictly additive (new optional fields, new capabilities, new RPC methods).
- Breaking changes require a major version bump (`2.0`).
- During `module.initialize`, the module returns its `protocolVersion`; mismatched major versions fail the handshake (`MODULE_HANDSHAKE_FAILED`).

## 5. Capabilities & Least-Privilege Enforcement

The host ONLY grants capabilities declared in `module.json` and active in v1. During `module.initialize`, the module may accept a subset of `grantedCapabilities`; attempting to claim an ungranted capability aborts the handshake. Every incoming `host.*` RPC verifies the negotiated capability set and rejects unauthorized calls with JSON-RPC error `-32003` (`data.errorCode = "MODULE_CAPABILITY_DENIED"`).

| Capability | Host Methods Permitted | v1 Status |
| --- | --- | --- |
| `logging` | `host.log` | Active |
| `settings.read` | `host.settings.get` | Active |
| `settings.write` | `host.settings.set` | Active |
| `status.report` | `host.status.report` | Active |
| `events.subscribe` | `host.events.subscribe`, `host.events.unsubscribe` (enables `module.event`) | Active |
| `commands.register` | `host.commands.register` (enables `module.command.invoke`) | Active |
| `network.egress` | `host.network.egress` | **Interface & declaration only in v1** (returns `-32004` / `MODULE_CAPABILITY_NOT_IMPLEMENTED`) |

## 6. JSON-RPC Method Inventory (v1)

### Host -> Module

| Method | Kind | Params | Result |
| --- | --- | --- | --- |
| `module.initialize` | Request | `{ protocolVersion, hostApiVersion, host, module, grantedCapabilities, declaredCapabilities, settings }` | `{ protocolVersion, moduleApiVersion, acceptedCapabilities, executionLayer }` |
| `module.start` | Request | `{}` | `{ ok: true }` |
| `module.stop` | Request | `{}` | `{ ok: true }` |
| `module.health` | Request | `{}` | `{ healthy: bool, status: string, message?: string, details?: object }` |
| `module.command.invoke` | Request | `{ commandId: string, arguments: object }` | Any JSON value / object |
| `module.settings.changed` | Notification | `{ settings: object, changedKeys: string[] }` | _(none)_ |
| `module.event` | Notification | `{ topic: string, timestampUtc: string, payload: object }` | _(none)_ |

### Module -> Host

| Method | Kind | Required Capability | Params | Result |
| --- | --- | --- | --- | --- |
| `host.log` | Request / Notification | `logging` | `{ level: "debug"\|"info"\|"warn"\|"error", message: string, fields?: object }` | `{ ok: true }` |
| `host.settings.get` | Request | `settings.read` | `{ key?: string }` | `{ settings: object }` or `{ key, value }` |
| `host.settings.set` | Request | `settings.write` | `{ values: object }` (validated against schema) | `{ settings: object }` |
| `host.status.report` | Request / Notification | `status.report` | `{ health: string, summary: string, details?: object }` | `{ ok: true }` |
| `host.events.subscribe` | Request | `events.subscribe` | `{ topics: string[] }` | `{ subscribed: string[] }` |
| `host.events.unsubscribe` | Request | `events.subscribe` | `{ topics: string[] }` | `{ subscribed: string[] }` |
| `host.commands.register` | Request | `commands.register` | `{ commands: string[] }` (must be subset of manifest `contributions.commands`) | `{ registered: string[] }` |
| `host.network.egress` | Request | `network.egress` | `{ protocol, host, port }` | Reserved in v1 (`-32004` `MODULE_CAPABILITY_NOT_IMPLEMENTED`) |

### Standard & PicHarbor JSON-RPC Error Codes

| Code | Meaning |
| --- | --- |
| `-32600` | Invalid Request |
| `-32601` | Method Not Found |
| `-32602` | Invalid Params |
| `-32603` | Internal Error |
| `-32003` | Capability Denied (`data.errorCode = "MODULE_CAPABILITY_DENIED"`) |
| `-32004` | Capability Reserved / Not Implemented (`data.errorCode = "MODULE_CAPABILITY_NOT_IMPLEMENTED"`) |
| `-32010` | Domain / Validation Failure (e.g. `MODULE_SETTINGS_INVALID`, `MODULE_COMMAND_FAILED`) |

## 7. Lifecycle State Machine & Crash Supervision

Every installed module exposes one of five queryable states (`ModuleLifecycleState`):

1. `NotEnabled` — freshly installed, never enabled.
2. `Running` — enabled, process active, handshake and `module.start` succeeded.
3. `Stopped` — gracefully stopped via `Disable` (or host shutdown).
4. `Crashed` — exited unexpectedly and exhausted automatic restarts within the crash window (default: max 3 auto-restarts per 5 minutes), or failed startup handshake.
5. `Disabled` — blocked by the local blacklist checkpoint.

Unexpected process exits trigger supervised automatic restarts up to `MaxAutoRestarts`, recording every crash event (`timestampUtc`, `exitCode`, `reason`, `attemptNumber`). Exhausting the limit transitions the module to `Crashed` and disables auto-start without affecting PicHarbor's backup/server host.

## 8. Settings Schema & 3-Language Localization

Supported setting field types: `string` (optional `secret`, `minLength`, `maxLength`), `integer` (`min`, `max`), `number` (`min`, `max`), `boolean`, and `select` (`options`).

- Values are validated by `ModuleSettingsValidator` on both host updates (`PUT /api/modules/{id}/settings`) and module updates (`host.settings.set`).
- Settings persist atomically to `<ModulesRoot>/settings/<moduleId>.json`.
- Host updates immediately push `module.settings.changed` to the running process.
- UI label resolution order across all three supported locales (`zh-CN`, `en-US`, `zh-HK`):
  1. Module inline `manifest.i18n[currentLocale][key]`
  2. Host locale bundle `t(key)`
  3. Module inline fallback `en-US` / `zh-CN`
  4. Manifest `label` / `name` fallback, then raw key.

## 9. Local Blacklist / Takedown Reservation

`IModuleBlacklistStore` (`JsonFileModuleBlacklistStore` backed by `<ModulesRoot>/blacklist.json`) stores entries `{ moduleId, version?, reason, addedAtUtc }` and is enforced at two mandatory checkpoints:

1. **Install**: rejects matching packages with `MODULE_BLACKLISTED`.
2. **Enable / Auto-Start**: transitions matching installed modules to `Disabled` and rejects launch with `MODULE_BLACKLISTED`.

Remote distribution via `harbor_remote` is intentionally deferred to a future round.
