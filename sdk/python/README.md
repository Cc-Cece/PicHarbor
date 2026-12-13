# PicHarbor Module Python SDK (v1)

Zero-dependency Python 3 standard-library SDK for authoring language-agnostic PicHarbor v1 modules (`native_process` execution layer over NDJSON JSON-RPC 2.0 stdio).

## Files

- `picharbor_module/sdk.py` — `PicHarborModule` host client & lifecycle/command dispatcher (`module.initialize`, `module.start`, `module.stop`, `module.health`, `module.command.invoke`, `module.settings.changed`, `module.event`, `host.log`, `host.settings.get`, `host.settings.set`, `host.status.report`, `host.events.subscribe`, `host.events.unsubscribe`, `host.commands.register`).
- `picharbor_module/signing.py` — Pure-Python NIST P-256 strict-DER ECDSA dev keypair generator, package signer, and `.zip` bundler matching `harbor_remote.py` and `ModuleSignatureVerifier`.

## Minimal Example

```python
from picharbor_module import PicHarborModule

module = PicHarborModule()

@module.on_start
def on_start():
    settings = module.get_settings()
    module.register_commands(["echo"])
    module.log("info", "Module started", {"settings": settings})
    module.report_status("healthy", "Running")

@module.command("echo")
def echo(args):
    return {"echo": args.get("text", "")}

if __name__ == "__main__":
    raise SystemExit(module.run())
```

See `docs/module-framework-protocol.md` for the full protocol specification and `samples/modules/picharbor.sample.echo/` for a complete reference module.
