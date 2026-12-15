#!/usr/bin/env python3
"""
Fetch, SHA-256 verify, and stage pinned per-RID native media dependencies
(libheif, libde265, runtime shared libraries, and static ffmpeg) according to
native-deps.manifest.json.

Usage:
  python3 tools/fetch_native_deps.py --rid win-x64 --output native
  python3 tools/fetch_native_deps.py --rid linux-x64 --output native --force
"""

from __future__ import annotations

import argparse
import fnmatch
import hashlib
import json
import os
import shutil
import stat
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

MARKER_FILENAME = ".native_deps_verified.json"


def compute_sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def download_and_verify(url: str, dest_path: Path, expected_sha: str) -> str:
    req = urllib.request.Request(url, headers={"User-Agent": "PicHarbor-NativeDepsFetcher/1.0"})
    print(f"Downloading {url} ...")
    with urllib.request.urlopen(req, timeout=180) as resp, dest_path.open("wb") as out:
        shutil.copyfileobj(resp, out, length=1024 * 1024)

    actual_sha = compute_sha256(dest_path)
    if actual_sha != expected_sha.lower():
        raise RuntimeError(
            f"SHA-256 mismatch for {dest_path.name}\n"
            f"  expected: {expected_sha.lower()}\n"
            f"  actual:   {actual_sha}"
        )
    return actual_sha


def is_already_provisioned(target_dir: Path, entry: dict) -> bool:
    marker_path = target_dir / MARKER_FILENAME
    if not marker_path.is_file():
        return False

    try:
        marker = json.loads(marker_path.read_text(encoding="utf-8"))
    except Exception:
        return False

    if (
        marker.get("heifSha256") != entry["heif"]["sha256"].lower()
        or marker.get("ffmpegSha256") != entry["ffmpeg"]["sha256"].lower()
    ):
        return False

    heif_alias = target_dir / entry["heif"]["heifAliasName"]
    ffmpeg_bin = target_dir / entry["ffmpeg"]["targetName"]
    return heif_alias.is_file() and ffmpeg_bin.is_file()


def extract_heif_libs(wheel_path: Path, heif_cfg: dict, staging_dir: Path) -> None:
    prefix = heif_cfg["extractPrefix"]
    suffix = heif_cfg["extractSuffix"]
    pattern = heif_cfg["heifEntryPattern"]
    alias_name = heif_cfg["heifAliasName"]

    extracted_names: list[str] = []
    with zipfile.ZipFile(wheel_path, "r") as zf:
        for member in zf.infolist():
            if member.is_dir():
                continue
            name = member.filename.replace("\\", "/")
            if not name.startswith(prefix):
                continue
            base = os.path.basename(name)
            if not base or ".." in base:
                continue
            if not (base.endswith(suffix) or f"{suffix}." in base):
                continue

            dest = staging_dir / base
            with zf.open(member, "r") as src, dest.open("wb") as dst:
                shutil.copyfileobj(src, dst)
            extracted_names.append(base)

    if not extracted_names:
        raise RuntimeError(f"No native libraries found under '{prefix}' in {wheel_path.name}")

    heif_matches = [n for n in extracted_names if fnmatch.fnmatch(n, pattern)]
    if not heif_matches:
        raise RuntimeError(
            f"Expected libheif matching '{pattern}' not found in extracted files: {extracted_names}"
        )

    primary_heif = heif_matches[0]
    alias_path = staging_dir / alias_name
    if primary_heif != alias_name:
        shutil.copy2(staging_dir / primary_heif, alias_path)


def main() -> int:
    parser = argparse.ArgumentParser(description="Fetch and verify pinned native media dependencies per RID.")
    parser.add_argument("--rid", required=True, help="Target .NET RID (win-x64, linux-x64, osx-arm64, osx-x64)")
    parser.add_argument(
        "--manifest",
        default=str(Path(__file__).resolve().parent.parent / "native-deps.manifest.json"),
        help="Path to native-deps.manifest.json",
    )
    parser.add_argument("--output", default="native", help="Output base directory (placed at <output>/<rid>/)")
    parser.add_argument("--force", action="store_true", help="Re-download even if verified cache already exists")
    args = parser.parse_args()

    manifest_path = Path(args.manifest)
    if not manifest_path.is_file():
        print(f"ERROR: manifest not found: {manifest_path}", file=sys.stderr)
        return 1

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    rids = manifest.get("rids", {})
    if args.rid not in rids:
        print(f"ERROR: unsupported RID '{args.rid}'. Known RIDs: {', '.join(sorted(rids))}", file=sys.stderr)
        return 1

    entry = rids[args.rid]
    target_dir = Path(args.output) / args.rid

    if not args.force and is_already_provisioned(target_dir, entry):
        print(f"OK: cached native deps for {args.rid} already verified at {target_dir}")
        return 0

    with tempfile.TemporaryDirectory(prefix="picharbor-native-") as tmp:
        tmp_dir = Path(tmp)
        staging_dir = tmp_dir / "staging"
        staging_dir.mkdir(parents=True, exist_ok=True)

        heif_cfg = entry["heif"]
        wheel_path = tmp_dir / heif_cfg["fileName"]
        heif_sha = download_and_verify(heif_cfg["url"], wheel_path, heif_cfg["sha256"])
        extract_heif_libs(wheel_path, heif_cfg, staging_dir)

        ffmpeg_cfg = entry["ffmpeg"]
        ffmpeg_download = tmp_dir / ffmpeg_cfg["fileName"]
        ffmpeg_sha = download_and_verify(ffmpeg_cfg["url"], ffmpeg_download, ffmpeg_cfg["sha256"])
        ffmpeg_dest = staging_dir / ffmpeg_cfg["targetName"]
        shutil.copy2(ffmpeg_download, ffmpeg_dest)

        if not args.rid.startswith("win-"):
            mode = ffmpeg_dest.stat().st_mode
            ffmpeg_dest.chmod(mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)

        marker = {
            "rid": args.rid,
            "heifSha256": heif_sha,
            "ffmpegSha256": ffmpeg_sha,
        }
        (staging_dir / MARKER_FILENAME).write_text(json.dumps(marker, indent=2) + "\n", encoding="utf-8")

        if target_dir.exists():
            shutil.rmtree(target_dir)
        target_dir.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(staging_dir), str(target_dir))
        print(f"OK: provisioned native deps for {args.rid} at {target_dir}")
        return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        raise SystemExit(1)
