#!/usr/bin/env python3
"""Generate or verify PicHarbor.Server web locale JSON files from WPF StringResources XAML.

Single source of truth:
  - WPF strings:  src/PicHarbor.Gui/Resources/StringResources.<locale>.xaml (read-only)
  - Web overlay:  src/PicHarbor.Server/Locales/web-overlay.<locale>.json
  - Output:       src/PicHarbor.Server/wwwroot/locales/<locale>.json

Usage:
  python3 tools/sync_web_locales.py          # regenerate wwwroot/locales/*.json
  python3 tools/sync_web_locales.py --check  # verify generated files are up to date
"""

from __future__ import annotations

import argparse
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

LOCALES = ("zh-CN", "en-US", "zh-HK")
X_KEY_ATTR = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
SYS_STRING_TAG = "{clr-namespace:System;assembly=mscorlib}String"


def parse_xaml_resources(path: Path) -> dict[str, str]:
    if not path.is_file():
        raise FileNotFoundError(f"Missing WPF StringResources file: {path}")

    tree = ET.parse(path)
    root = tree.getroot()
    entries: dict[str, str] = {}

    for elem in root:
        if elem.tag != SYS_STRING_TAG:
            continue
        key = elem.attrib.get(X_KEY_ATTR)
        if not key:
            raise ValueError(f"String element without x:Key in {path}")
        if key in entries:
            raise ValueError(f"Duplicate x:Key '{key}' in {path}")
        entries[key] = elem.text or ""

    return entries


def load_overlay(path: Path) -> dict[str, Any]:
    if not path.is_file():
        raise FileNotFoundError(f"Missing web-overlay file: {path}")
    data = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError(f"Overlay file must be a JSON object: {path}")
    return data


def validate_parity(
    xaml_by_locale: dict[str, dict[str, str]],
    overlay_by_locale: dict[str, dict[str, Any]],
) -> None:
    base_locale = LOCALES[0]
    base_xaml_keys = set(xaml_by_locale[base_locale])
    base_overlay_keys = set(overlay_by_locale[base_locale])
    base_error_keys = set(overlay_by_locale[base_locale].get("errors", {}))

    for locale in LOCALES[1:]:
        xaml_diff = set(xaml_by_locale[locale]) ^ base_xaml_keys
        if xaml_diff:
            raise ValueError(
                f"WPF StringResources key mismatch between {base_locale} and {locale}: "
                f"{sorted(xaml_diff)[:10]}"
            )

        overlay_diff = set(overlay_by_locale[locale]) ^ base_overlay_keys
        if overlay_diff:
            raise ValueError(
                f"web-overlay key mismatch between {base_locale} and {locale}: "
                f"{sorted(overlay_diff)[:10]}"
            )

        error_diff = set(overlay_by_locale[locale].get("errors", {})) ^ base_error_keys
        if error_diff:
            raise ValueError(
                f"web-overlay errors key mismatch between {base_locale} and {locale}: "
                f"{sorted(error_diff)[:10]}"
            )

    for locale in LOCALES:
        overlap = set(xaml_by_locale[locale]) & set(overlay_by_locale[locale])
        if overlap:
            raise ValueError(
                f"web-overlay.{locale}.json shadows WPF StringResources keys: "
                f"{sorted(overlap)}"
            )


def render_locale_json(xaml: dict[str, str], overlay: dict[str, Any]) -> str:
    merged: dict[str, Any] = {}
    merged.update(xaml)
    for key, value in overlay.items():
        if key != "errors":
            merged[key] = value
    if "errors" in overlay:
        merged["errors"] = overlay["errors"]
    return json.dumps(merged, ensure_ascii=False, indent=2) + "\n"


def sync(repo_root: Path, check_only: bool) -> int:
    xaml_dir = repo_root / "src" / "PicHarbor.Gui" / "Resources"
    overlay_dir = repo_root / "src" / "PicHarbor.Server" / "Locales"
    output_dir = repo_root / "src" / "PicHarbor.Server" / "wwwroot" / "locales"

    xaml_by_locale = {
        locale: parse_xaml_resources(xaml_dir / f"StringResources.{locale}.xaml")
        for locale in LOCALES
    }
    overlay_by_locale = {
        locale: load_overlay(overlay_dir / f"web-overlay.{locale}.json")
        for locale in LOCALES
    }

    validate_parity(xaml_by_locale, overlay_by_locale)

    output_dir.mkdir(parents=True, exist_ok=True)
    drifted: list[str] = []

    for locale in LOCALES:
        expected = render_locale_json(xaml_by_locale[locale], overlay_by_locale[locale])
        target = output_dir / f"{locale}.json"
        if check_only:
            if not target.is_file():
                drifted.append(f"{target} (missing)")
                continue
            actual = target.read_text(encoding="utf-8").replace("\r\n", "\n")
            if actual != expected:
                drifted.append(str(target.relative_to(repo_root)))
        else:
            target.write_text(expected, encoding="utf-8", newline="\n")

    if check_only:
        if drifted:
            print(
                "Web locale JSON files are out of sync with WPF StringResources / web-overlay:\n  "
                + "\n  ".join(drifted)
                + "\nRun: python3 tools/sync_web_locales.py",
                file=sys.stderr,
            )
            return 1
        print(
            f"OK: {len(LOCALES)} web locale files match WPF StringResources "
            f"({len(xaml_by_locale[LOCALES[0]])} WPF keys + "
            f"{len(overlay_by_locale[LOCALES[0]])} overlay keys)."
        )
        return 0

    print(
        f"Generated {len(LOCALES)} web locale files in {output_dir.relative_to(repo_root)} "
        f"({len(xaml_by_locale[LOCALES[0]])} WPF keys + "
        f"{len(overlay_by_locale[LOCALES[0]])} overlay keys)."
    )
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Sync PicHarbor web locales from WPF StringResources XAML + web-overlay."
    )
    parser.add_argument(
        "--check",
        action="store_true",
        help="Verify generated locale JSON files are up to date without writing.",
    )
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=Path(__file__).resolve().parent.parent,
        help="Repository root path (defaults to parent of tools/).",
    )
    args = parser.parse_args()
    return sync(args.repo_root, args.check)


if __name__ == "__main__":
    sys.exit(main())
