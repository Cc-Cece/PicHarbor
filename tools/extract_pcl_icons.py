#!/usr/bin/env python3
"""Extract PCL2 vector icons from PclTheme.xaml into a single SVG sprite.

Usage:
  python tools/extract_pcl_icons.py          # generate wwwroot/icons/pcl-icons.svg
  python tools/extract_pcl_icons.py --check  # fail if generated sprite differs
"""

from __future__ import annotations

import argparse
import math
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

NS = {
    "xaml": "http://schemas.microsoft.com/winfx/2006/xaml/presentation",
    "x": "http://schemas.microsoft.com/winfx/2006/xaml",
}

# Explicit viewBoxes for known PCL2 geometries (auto-fallback computes bbox).
KNOWN_VIEWBOX = {
    "PclIconPairing": "0 0 24 24",
    "PclIconLaunch": "0 0 200 200",
    "PclIconGallery": "0 0 1024 1024",
    "PclIconCloud": "0 0 1024 1024",
    "PclIconSettings": "0 0 1024 1024",
    "PclIconClose": "0 0 20 20",
    "PclIconMinimize": "0 -6 15 14",
    "PclIconSearch": "0 0 1024 1024",
    "PclIconTop": "0 0 1024 1024",
    "PclLogoTitle": "0 0 90 32",
    "PclIconArrowLeft": "0 0 24 24",
    "PclIconDownload": "0 0 24 24",
    "PclIconFolder": "0 0 1024 1024",
    "PclIconStorage": "0 0 1024 1024",
    "PclIconPhone": "0 0 1024 1024",
    "PclIconAndroid": "0 0 1024 1024",
    "PclIconVideo": "0 0 200 200",
    "PclIconStar": "0 0 1024 1024",
    "PclIconLock": "0 0 1024 1024",
    "PclIconList": "0 0 1024 1024",
    "PclIconCheck": "0 0 1024 1024",
    "PclIconCalendar": "0 0 1024 1024",
    "PclIconGlobe": "0 0 1024 1024",
    "PclIconRefresh": "0 0 1024 1024",
    "PclIconSetup": "0 0 1024 1024",
}

# Inline control paths from PclTheme.xaml + cross-platform SVG equivalents for Segoe MDL2 glyphs.
EXTRA_SYMBOLS: list[tuple[str, str, str]] = [
    ("pcl-chevron-down", "0 0 20 16", '<path d="M2,4 l-2,2 10,10 10,-10 -2,-2 -8,8 -8,-8 z" fill="currentColor"/>'),
    ("pcl-check-mark", "0 0 12 12", '<path d="M0,6L1.5,4.5 4.5,7.5 10.5,1.5 12,3 4.5,10.5 0,6z" fill="currentColor"/>'),
    ("pcl-combo-arrow", "0 0 9 6", '<path d="M1,1L4.5,4.5L8,1" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/>'),
    ("pcl-info", "0 0 24 24", '<circle cx="12" cy="12" r="9.5" fill="none" stroke="currentColor" stroke-width="2"/><path d="M12 10.5v6M12 7.2h.01" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>'),
    ("pcl-edit", "0 0 24 24", '<path d="M4 20h4l10.5-10.5a2.1 2.1 0 0 0-3-3L5 17v3z" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"/>'),
    ("pcl-play", "0 0 24 24", '<path d="M8 5.5v13l11-6.5-11-6.5z" fill="currentColor"/>'),
    ("pcl-pause", "0 0 24 24", '<rect x="6" y="5" width="4.2" height="14" rx="1" fill="currentColor"/><rect x="13.8" y="5" width="4.2" height="14" rx="1" fill="currentColor"/>'),
    ("pcl-mute", "0 0 24 24", '<path d="M11 5L6 9H3v6h3l5 4V5z" fill="currentColor"/><path d="M16 9l5 6M21 9l-5 6" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>'),
    ("pcl-volume", "0 0 24 24", '<path d="M11 5L6 9H3v6h3l5 4V5z" fill="currentColor"/><path d="M15.5 8.5a5 5 0 0 1 0 7M18.5 5.5a9 9 0 0 1 0 13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>'),
    ("pcl-rotate-l", "0 0 24 24", '<path d="M9 7H4V2M4.5 7.5A8 8 0 1 1 5 15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>'),
    ("pcl-rotate-r", "0 0 24 24", '<path d="M15 7h5V2M19.5 7.5A8 8 0 1 0 19 15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>'),
    ("pcl-zoom-out", "0 0 24 24", '<circle cx="10.5" cy="10.5" r="7" fill="none" stroke="currentColor" stroke-width="2"/><path d="M16 16l5 5M7.5 10.5h6" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>'),
    ("pcl-zoom-in", "0 0 24 24", '<circle cx="10.5" cy="10.5" r="7" fill="none" stroke="currentColor" stroke-width="2"/><path d="M16 16l5 5M7.5 10.5h6M10.5 7.5v6" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>'),
    ("pcl-open-ext", "0 0 24 24", '<path d="M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>'),
    ("pcl-chevron-l", "0 0 24 24", '<path d="M15 5l-7 7 7 7" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>'),
    ("pcl-chevron-r", "0 0 24 24", '<path d="M9 5l7 7-7 7" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>'),
]


def to_symbol_id(key: str) -> str:
    if key.startswith("PclIcon"):
        name = key[len("PclIcon"):]
        kebab = re.sub(r"(?<!^)([A-Z])", r"-\1", name).lower()
        return f"pcl-{kebab}"
    if key == "PclLogoTitle":
        return "pcl-logo-title"
    return re.sub(r"(?<!^)([A-Z])", r"-\1", key).lower()


def clean_path_data(raw: str) -> tuple[str, str | None]:
    text = " ".join(raw.strip().split())
    fill_rule = None
    if text.startswith("F0 "):
        fill_rule = "evenodd"
        text = text[3:].strip()
    elif text.startswith("F1 "):
        fill_rule = "nonzero"
        text = text[3:].strip()
    return text, fill_rule


def fallback_viewbox(path_d: str) -> str:
    nums = [float(x) for x in re.findall(r"-?\d+(?:\.\d+)?", path_d)]
    if not nums:
        return "0 0 24 24"
    mx = max(abs(n) for n in nums)
    if mx <= 26:
        return "0 0 24 24"
    if mx <= 210:
        return "0 0 200 200"
    size = int(math.ceil(mx / 16.0) * 16)
    return f"0 0 {size} {size}"


def build_sprite(xaml_path: pathlib.Path) -> str:
    tree = ET.parse(xaml_path)
    root = tree.getroot()
    lines = [
        '<!-- Auto-generated from src/PicHarbor.Gui/Themes/PclTheme.xaml by tools/extract_pcl_icons.py -->',
        '<svg xmlns="http://www.w3.org/2000/svg" style="display:none">',
    ]
    count = 0
    for elem in root.findall("xaml:Geometry", NS):
        key = elem.attrib.get(f"{{{NS['x']}}}Key", "")
        if not key or not (key.startswith("PclIcon") or key == "PclLogoTitle"):
            continue
        raw = elem.text or ""
        path_d, fill_rule = clean_path_data(raw)
        sym_id = to_symbol_id(key)
        vb = KNOWN_VIEWBOX.get(key) or fallback_viewbox(path_d)
        fr_attr = f' fill-rule="{fill_rule}"' if fill_rule else ""
        lines.append(f'  <symbol id="{sym_id}" viewBox="{vb}">')
        lines.append(f'    <path d="{path_d}" fill="currentColor"{fr_attr}/>')
        lines.append("  </symbol>")
        count += 1

    for sym_id, vb, inner in EXTRA_SYMBOLS:
        lines.append(f'  <symbol id="{sym_id}" viewBox="{vb}">')
        lines.append(f"    {inner}")
        lines.append("  </symbol>")

    lines.append("</svg>")
    lines.append("")
    if count < 20:
        raise RuntimeError(f"Expected >= 20 PclIcon* geometries in {xaml_path}, found {count}")
    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true", help="Verify sprite is up to date without writing.")
    args = parser.parse_args()

    repo_root = pathlib.Path(__file__).resolve().parent.parent
    xaml_path = repo_root / "src" / "PicHarbor.Gui" / "Themes" / "PclTheme.xaml"
    out_path = repo_root / "src" / "PicHarbor.Server" / "wwwroot" / "icons" / "pcl-icons.svg"

    sprite = build_sprite(xaml_path)
    if args.check:
        if not out_path.exists() or out_path.read_text("utf-8") != sprite:
            print(f"ERROR: {out_path} is out of date. Run: python tools/extract_pcl_icons.py", file=sys.stderr)
            return 1
        print(f"OK: {out_path.relative_to(repo_root)} matches PclTheme.xaml")
        return 0

    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(sprite, "utf-8", newline="\n")
    print(f"Generated {out_path.relative_to(repo_root)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
