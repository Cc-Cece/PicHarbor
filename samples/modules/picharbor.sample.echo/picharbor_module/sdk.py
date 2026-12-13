"""Minimal zero-dependency Python SDK for PicHarbor Module Framework v1.

Implements NDJSON JSON-RPC 2.0 over stdio:
- Handshake (`module.initialize`) with protocol version and capability negotiation
- Lifecycle hooks (`module.start`, `module.stop`, `module.health`)
- Command dispatch (`module.command.invoke`)
- Host notifications (`module.settings.changed`, `module.event`)
- Host API client (`host.log`, `host.settings.get`, `host.settings.set`,
  `host.status.report`, `host.events.subscribe`, `host.events.unsubscribe`,
  `host.commands.register`)
"""

from __future__ import annotations

import json
import sys
import threading
from typing import Any, Callable


PROTOCOL_VERSION = "1.0"
MODULE_API_VERSION = "1.0"
EXECUTION_LAYER = "native_process"


class ModuleRpcError(Exception):
    """Raised when a JSON-RPC call to the PicHarbor host returns an error."""

    def __init__(self, code: int, message: str, data: Any = None) -> None:
        super().__init__(f"JSON-RPC error {code}: {message}")
        self.code = code
        self.rpc_message = message
        self.data = data


class PicHarborModule:
    """Minimal language-agnostic runtime helper for Python PicHarbor modules."""

    def __init__(self, stdin=None, stdout=None) -> None:
        self._stdin = stdin or sys.stdin
        self._stdout = stdout or sys.stdout
        if hasattr(self._stdin, "reconfigure"):
            try:
                self._stdin.reconfigure(encoding="utf-8")
            except Exception:
                pass
        if hasattr(self._stdout, "reconfigure"):
            try:
                self._stdout.reconfigure(encoding="utf-8")
            except Exception:
                pass

        self._write_lock = threading.Lock()
        self._pending_lock = threading.Lock()
        self._pending: dict[int, tuple[threading.Event, list[Any]]] = {}
        self._next_id = 0
        self._stop_event = threading.Event()

        self.host_info: dict[str, Any] = {}
        self.module_info: dict[str, Any] = {}
        self.granted_capabilities: list[str] = []
        self.settings: dict[str, Any] = {}

        self._on_start: Callable[[], Any] | None = None
        self._on_stop: Callable[[], Any] | None = None
        self._on_settings_changed: Callable[[dict[str, Any], list[str]], Any] | None = None
        self._on_event: Callable[[str, dict[str, Any], str], Any] | None = None
        self._on_health: Callable[[], dict[str, Any]] | None = None
        self._commands: dict[str, Callable[[dict[str, Any]], Any]] = {}

    def on_start(self, fn: Callable[[], Any]) -> Callable[[], Any]:
        self._on_start = fn
        return fn

    def on_stop(self, fn: Callable[[], Any]) -> Callable[[], Any]:
        self._on_stop = fn
        return fn

    def on_settings_changed(self, fn: Callable[[dict[str, Any], list[str]], Any]) -> Callable[[dict[str, Any], list[str]], Any]:
        self._on_settings_changed = fn
        return fn

    def on_event(self, fn: Callable[[str, dict[str, Any], str], Any]) -> Callable[[str, dict[str, Any], str], Any]:
        self._on_event = fn
        return fn

    def on_health(self, fn: Callable[[], dict[str, Any]]) -> Callable[[], dict[str, Any]]:
        self._on_health = fn
        return fn

    def command(self, command_id: str) -> Callable[[Callable[[dict[str, Any]], Any]], Callable[[dict[str, Any]], Any]]:
        def decorator(fn: Callable[[dict[str, Any]], Any]) -> Callable[[dict[str, Any]], Any]:
            self._commands[command_id] = fn
            return fn

        return decorator

    # ---- Host API methods ----

    def call_host(self, method: str, params: dict[str, Any] | None = None, timeout: float = 10.0) -> Any:
        """Sends a JSON-RPC request to the host and blocks until a response arrives."""
        with self._pending_lock:
            self._next_id += 1
            req_id = self._next_id
            ev = threading.Event()
            box: list[Any] = []
            self._pending[req_id] = (ev, box)

        payload: dict[str, Any] = {
            "jsonrpc": "2.0",
            "id": req_id,
            "method": method,
        }
        if params is not None:
            payload["params"] = params

        self._send_json(payload)
        if not ev.wait(timeout):
            with self._pending_lock:
                self._pending.pop(req_id, None)
            raise TimeoutError(f"Host RPC '{method}' timed out after {timeout}s")

        kind, value = box[0]
        if kind == "error":
            raise ModuleRpcError(
                int(value.get("code", -32603)),
                str(value.get("message", "Unknown host RPC error")),
                value.get("data"),
            )
        return value

    def log(self, level: str, message: str, fields: dict[str, Any] | None = None) -> Any:
        params: dict[str, Any] = {"level": level, "message": message}
        if fields is not None:
            params["fields"] = fields
        return self.call_host("host.log", params)

    def get_settings(self, key: str | None = None) -> Any:
        params = {"key": key} if key is not None else {}
        res = self.call_host("host.settings.get", params)
        if key is not None:
            return res.get("value")
        settings = res.get("settings", {})
        if isinstance(settings, dict):
            self.settings = dict(settings)
        return settings

    def set_settings(self, values: dict[str, Any]) -> dict[str, Any]:
        res = self.call_host("host.settings.set", {"values": values})
        settings = res.get("settings", {})
        if isinstance(settings, dict):
            self.settings = dict(settings)
        return self.settings

    def report_status(self, health: str, summary: str, details: dict[str, Any] | None = None) -> Any:
        params: dict[str, Any] = {"health": health, "summary": summary}
        if details is not None:
            params["details"] = details
        return self.call_host("host.status.report", params)

    def subscribe_events(self, topics: list[str]) -> list[str]:
        res = self.call_host("host.events.subscribe", {"topics": list(topics)})
        return list(res.get("subscribed", []))

    def unsubscribe_events(self, topics: list[str]) -> list[str]:
        res = self.call_host("host.events.unsubscribe", {"topics": list(topics)})
        return list(res.get("subscribed", []))

    def register_commands(self, commands: list[str] | None = None) -> list[str]:
        cmd_list = list(commands) if commands is not None else list(self._commands.keys())
        res = self.call_host("host.commands.register", {"commands": cmd_list})
        return list(res.get("registered", []))

    # ---- Transport & Dispatch Loop ----

    def run(self) -> int:
        """Runs the stdio JSON-RPC message loop until `module.stop` or EOF."""
        try:
            for raw_line in self._stdin:
                line = raw_line.strip()
                if not line:
                    continue
                try:
                    msg = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if not isinstance(msg, dict):
                    continue

                if "method" in msg:
                    worker = threading.Thread(
                        target=self._handle_incoming_message,
                        args=(msg,),
                        daemon=True,
                    )
                    worker.start()
                elif "id" in msg:
                    self._handle_response(msg)

                if self._stop_event.is_set():
                    break
        except KeyboardInterrupt:
            pass
        return 0

    def _handle_response(self, msg: dict[str, Any]) -> None:
        req_id = msg.get("id")
        with self._pending_lock:
            entry = self._pending.pop(req_id, None)
        if entry is None:
            return
        ev, box = entry
        if "error" in msg and msg["error"] is not None:
            box.append(("error", msg["error"]))
        else:
            box.append(("result", msg.get("result")))
        ev.set()

    def _handle_incoming_message(self, msg: dict[str, Any]) -> None:
        method = str(msg.get("method", ""))
        params = msg.get("params") if isinstance(msg.get("params"), dict) else {}
        has_id = "id" in msg and msg["id"] is not None
        req_id = msg.get("id")

        try:
            result = self._dispatch(method, params)
            if has_id:
                self._send_json({"jsonrpc": "2.0", "id": req_id, "result": result})
        except ModuleRpcError as rpc_err:
            if has_id:
                err_obj: dict[str, Any] = {"code": rpc_err.code, "message": rpc_err.rpc_message}
                if rpc_err.data is not None:
                    err_obj["data"] = rpc_err.data
                self._send_json({"jsonrpc": "2.0", "id": req_id, "error": err_obj})
        except Exception as exc:
            if has_id:
                self._send_json(
                    {
                        "jsonrpc": "2.0",
                        "id": req_id,
                        "error": {"code": -32603, "message": str(exc)},
                    }
                )

    def _dispatch(self, method: str, params: dict[str, Any]) -> Any:
        if method == "module.initialize":
            self.host_info = dict(params.get("host", {}))
            self.module_info = dict(params.get("module", {}))
            self.granted_capabilities = list(params.get("grantedCapabilities", []))
            if isinstance(params.get("settings"), dict):
                self.settings = dict(params["settings"])
            return {
                "protocolVersion": PROTOCOL_VERSION,
                "moduleApiVersion": MODULE_API_VERSION,
                "acceptedCapabilities": list(self.granted_capabilities),
                "executionLayer": EXECUTION_LAYER,
            }

        if method == "module.start":
            if self._on_start is not None:
                self._on_start()
            return {"ok": True}

        if method == "module.stop":
            try:
                if self._on_stop is not None:
                    self._on_stop()
            finally:
                self._stop_event.set()
            return {"ok": True}

        if method == "module.health":
            if self._on_health is not None:
                return self._on_health()
            return {"healthy": True, "status": "healthy", "message": "OK"}

        if method == "module.command.invoke":
            cmd_id = str(params.get("commandId", ""))
            args = params.get("arguments") if isinstance(params.get("arguments"), dict) else {}
            handler = self._commands.get(cmd_id)
            if handler is None:
                raise ModuleRpcError(-32601, f"Command '{cmd_id}' is not registered in module.")
            return handler(args)

        if method == "module.settings.changed":
            new_settings = params.get("settings")
            changed_keys = list(params.get("changedKeys", []))
            if isinstance(new_settings, dict):
                self.settings = dict(new_settings)
            if self._on_settings_changed is not None:
                self._on_settings_changed(dict(self.settings), changed_keys)
            return None

        if method == "module.event":
            topic = str(params.get("topic", ""))
            payload = params.get("payload") if isinstance(params.get("payload"), dict) else {}
            ts = str(params.get("timestampUtc", ""))
            if self._on_event is not None:
                self._on_event(topic, payload, ts)
            return None

        raise ModuleRpcError(-32601, f"Unknown module RPC method '{method}'.")

    def _send_json(self, obj: dict[str, Any]) -> None:
        line = json.dumps(obj, ensure_ascii=False, separators=(",", ":"))
        with self._write_lock:
            self._stdout.write(line + "\n")
            self._stdout.flush()
