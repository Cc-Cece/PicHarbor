# picharbor.sample.echo

Minimal official Python sample module demonstrating the full PicHarbor Module Framework v1 lifecycle:

1. Manifest declaration (`module.json`) with execution layer (`native_process`), capabilities, contribution points (commands, events, settings schema), and 3-language `i18n` (`zh-CN`, `en-US`, `zh-HK`).
2. Official ECDSA P-256 signature verification gate (`signature.json`).
3. Process launch, JSON-RPC 2.0 NDJSON stdio handshake (`module.initialize`), capability negotiation, and start (`module.start`).
4. Reading persisted settings (`host.settings.get`), reacting to live settings updates (`module.settings.changed`), structured logging (`host.log`), status reporting (`host.status.report`), event subscription (`host.events.subscribe`), and command invocation (`module.command.invoke`).
5. Graceful stop (`module.stop`).

## Reproducible Local Demo Steps

Production PicHarbor builds trust only the official `picharbor-2026` key. For local development and end-to-end verification, generate a temporary dev keypair, sign a copy of this sample directory into a `.zip`, and point a local test server instance's `ModuleAdditionalTrustedKeysPath` at the generated dev keyring:

```bash
# 1. Generate a temporary dev keypair and public keyring JSON (outside the git repo)
PYTHONPATH=sdk/python python3 -m picharbor_module.signing keygen \
  --key-id picharbor-dev-local \
  --private-out /tmp/ph-mod-demo/dev-private.json \
  --keyring-out /tmp/ph-mod-demo/dev-keyring.json

# 2. Copy the sample package, sign it, and create a .zip archive
cp -r samples/modules/picharbor.sample.echo /tmp/ph-mod-demo/pkg
PYTHONPATH=sdk/python python3 -m picharbor_module.signing sign \
  --dir /tmp/ph-mod-demo/pkg \
  --private-key /tmp/ph-mod-demo/dev-private.json \
  --zip-out /tmp/ph-mod-demo/picharbor.sample.echo.zip

# 3. Install, enable, update settings, invoke echo/status commands, and disable via ModuleManager or /api/modules
```
