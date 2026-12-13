"""Minimal official Python sample module for PicHarbor Module Framework v1."""

from __future__ import annotations

import os
from typing import Any

from picharbor_module import PicHarborModule

module = PicHarborModule()
state: dict[str, Any] = {
    "invocations": 0,
    "events_received": [],
    "settings_updates": 0,
}


@module.on_start
def handle_start() -> None:
    current = module.get_settings()
    module.register_commands(["echo", "status"])
    module.subscribe_events(["host.ping"])
    module.log(
        "info",
        "Echo sample module started",
        {"pid": os.getpid(), "greeting": current.get("greeting", "")},
    )
    module.report_status(
        "healthy",
        f"Ready (greeting='{current.get('greeting', '')}')",
        {"pid": os.getpid(), "invocations": state["invocations"]},
    )


@module.on_settings_changed
def handle_settings_changed(settings: dict[str, Any], changed_keys: list[str]) -> None:
    state["settings_updates"] += 1
    module.log(
        "info",
        f"Applied settings update for keys: {', '.join(changed_keys)}",
        {"changedKeys": changed_keys},
    )
    module.report_status(
        "healthy",
        f"Settings updated (greeting='{settings.get('greeting', '')}')",
        {"settingsUpdates": state["settings_updates"], "changedKeys": changed_keys},
    )


@module.on_event
def handle_event(topic: str, payload: dict[str, Any], timestamp_utc: str) -> None:
    state["events_received"].append({"topic": topic, "payload": payload, "timestampUtc": timestamp_utc})
    module.log("info", f"Received host event '{topic}'", {"payload": payload})


@module.on_health
def handle_health() -> dict[str, Any]:
    return {
        "healthy": True,
        "status": "healthy",
        "message": f"Echo module healthy (invocations={state['invocations']})",
        "details": {
            "pid": os.getpid(),
            "invocations": state["invocations"],
            "eventsReceived": len(state["events_received"]),
        },
    }


@module.command("echo")
def cmd_echo(arguments: dict[str, Any]) -> dict[str, Any]:
    state["invocations"] += 1
    settings = module.get_settings()
    greeting = str(settings.get("greeting", "Hello from PicHarbor"))
    repeat = max(1, min(10, int(settings.get("repeatCount", 1))))
    uppercase = bool(settings.get("uppercase", False))
    fmt = str(settings.get("format", "plain"))

    raw_text = str(arguments.get("text", "")).strip()
    combined = f"{greeting}: {raw_text}" if raw_text else greeting
    if uppercase:
        combined = combined.upper()
    if fmt == "bracketed":
        combined = f"[{combined}]"
    lines = [combined for _ in range(repeat)]
    output = " | ".join(lines)

    module.log("info", f"Executed echo command (#{state['invocations']})", {"output": output})
    module.report_status(
        "healthy",
        f"Handled echo #{state['invocations']}",
        {"lastOutput": output, "invocations": state["invocations"]},
    )
    return {
        "ok": True,
        "output": output,
        "lines": lines,
        "invocations": state["invocations"],
    }


@module.command("status")
def cmd_status(_arguments: dict[str, Any]) -> dict[str, Any]:
    return {
        "ok": True,
        "pid": os.getpid(),
        "moduleId": module.module_info.get("id", "picharbor.sample.echo"),
        "settings": dict(module.settings),
        "grantedCapabilities": list(module.granted_capabilities),
        "invocations": state["invocations"],
        "settingsUpdates": state["settings_updates"],
        "eventsReceived": list(state["events_received"]),
    }


@module.on_stop
def handle_stop() -> None:
    try:
        module.log("info", "Echo sample module stopping gracefully")
        module.report_status("stopped", "Gracefully stopped")
    except Exception:
        pass


if __name__ == "__main__":
    raise SystemExit(module.run())
