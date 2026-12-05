#!/usr/bin/env python3
"""
Fetch, SHA-256 verify, and extract a pinned per-RID python-build-standalone runtime
according to python-runtime.manifest.json.

Usage:
  python3 tools/fetch_python_runtime.py --rid linux-x64 --output runtimes
  python3 tools/fetch_python_runtime.py --rid linux-x64 --local-archive /path/to/archive.tar.gz --output runtimes
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile
from pathlib import Path

RID_PIP_PLATFORMS: dict[str, list[str]] = {
    "win-x64": ["win_amd64"],
    "linux-x64": ["manylinux_2_17_x86_64", "manylinux2014_x86_64"],
    "linux-arm64": ["manylinux_2_17_aarch64", "manylinux2014_aarch64"],
    "osx-arm64": ["macosx_11_0_arm64"],
    "osx-x64": ["macosx_10_9_x86_64"],
}


def compute_sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def safe_extract_tar(archive_path: Path, dest_dir: Path) -> None:
    root = dest_dir.resolve()
    with tarfile.open(archive_path, "r:*") as tf:
        for member in tf.getmembers():
            target = (root / member.name).resolve()
            if not str(target).startswith(str(root) + os.sep) and target != root:
                raise ValueError(f"Unsafe tar entry path: {member.name}")
        tf.extractall(root)


def safe_extract_zip(archive_path: Path, dest_dir: Path) -> None:
    root = dest_dir.resolve()
    with zipfile.ZipFile(archive_path, "r") as zf:
        for name in zf.namelist():
            target = (root / name).resolve()
            if not str(target).startswith(str(root) + os.sep) and target != root:
                raise ValueError(f"Unsafe zip entry path: {name}")
        zf.extractall(root)


def install_packages(staging_dir: Path, rid: str, python_version: str, packages: list[str], tmp_dir: Path) -> None:
    platforms = RID_PIP_PLATFORMS.get(rid)
    if not platforms:
        raise ValueError(f"No pip platform tags configured for RID '{rid}'.")

    parts = python_version.split(".")
    py_minor = f"{parts[0]}.{parts[1]}"
    abi = f"cp{parts[0]}{parts[1]}"

    wheel_dir = tmp_dir / "wheels"
    wheel_dir.mkdir(parents=True, exist_ok=True)

    cmd = [
        sys.executable, "-m", "pip", "download",
        *packages,
        "--dest", str(wheel_dir),
        "--python-version", py_minor,
        "--implementation", "cp",
        "--abi", abi,
        "--only-binary=:all:",
        "--no-deps",
    ]
    for plat in platforms:
        cmd.extend(["--platform", plat])

    print(f"Downloading {len(packages)} pinned wheels for {rid} (cp{parts[0]}{parts[1]}) ...")
    subprocess.run(cmd, check=True)

    wheels = sorted(wheel_dir.glob("*.whl"))
    if len(wheels) < len(packages):
        raise RuntimeError(f"Expected {len(packages)} wheels for {rid}, got {len(wheels)}.")

    site_packages = (
        staging_dir / "python" / "Lib" / "site-packages"
        if rid.startswith("win-")
        else staging_dir / "python" / "lib" / f"python{py_minor}" / "site-packages"
    )
    site_packages.mkdir(parents=True, exist_ok=True)

    names: list[str] = []
    for whl in wheels:
        safe_extract_zip(whl, site_packages)
        names.append(whl.stem)

    (staging_dir / "python_packages.txt").write_text("\n".join(names) + "\n", encoding="utf-8")
    print(f"Installed {len(wheels)} wheels into {site_packages}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Fetch and verify a per-RID standalone Python runtime.")
    parser.add_argument("--rid", required=True, help="Target .NET RID (win-x64, linux-x64, linux-arm64, osx-arm64, osx-x64)")
    parser.add_argument("--manifest", default="python-runtime.manifest.json", help="Path to python-runtime.manifest.json")
    parser.add_argument("--output", default="runtimes", help="Output base directory (runtime placed at <output>/<rid>/)")
    parser.add_argument("--local-archive", default=None, help="Verify and extract a pre-placed local archive instead of downloading")
    parser.add_argument("--skip-packages", action="store_true", help="Skip downloading and unpacking third-party wheels")
    args = parser.parse_args()

    manifest_path = Path(args.manifest)
    if not manifest_path.is_file():
        print(f"ERROR: manifest not found: {manifest_path}", file=sys.stderr)
        return 1

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    runtimes = manifest.get("runtimes", {})
    if args.rid not in runtimes:
        print(f"ERROR: unsupported RID '{args.rid}'. Known RIDs: {', '.join(sorted(runtimes))}", file=sys.stderr)
        return 1

    entry = runtimes[args.rid]
    expected_sha = entry["sha256"].strip().lower()
    rel_exe = entry["relativeExecutablePath"]

    with tempfile.TemporaryDirectory(prefix="picharbor-pyfetch-") as tmp:
        tmp_dir = Path(tmp)
        if args.local_archive:
            archive_path = Path(args.local_archive)
            if not archive_path.is_file():
                print(f"ERROR: local archive not found: {archive_path}", file=sys.stderr)
                return 1
        else:
            archive_path = tmp_dir / entry["fileName"]
            print(f"Downloading {entry['url']} ...")
            urllib.request.urlretrieve(entry["url"], archive_path)

        actual_sha = compute_sha256(archive_path)
        if actual_sha != expected_sha:
            print(
                f"ERROR: SHA-256 mismatch for {archive_path.name}\n"
                f"  expected: {expected_sha}\n"
                f"  actual:   {actual_sha}",
                file=sys.stderr,
            )
            return 2

        target_dir = Path(args.output) / args.rid
        staging_dir = tmp_dir / "staging"
        staging_dir.mkdir(parents=True, exist_ok=True)

        if archive_path.suffix == ".zip":
            safe_extract_zip(archive_path, staging_dir)
        else:
            safe_extract_tar(archive_path, staging_dir)

        exe_path = staging_dir / rel_exe
        if not exe_path.is_file():
            print(f"ERROR: expected executable not found after extraction: {rel_exe}", file=sys.stderr)
            return 3

        packages = manifest.get("packages", [])
        if packages and not args.skip_packages:
            install_packages(staging_dir, args.rid, manifest.get("pythonVersion", "3.12"), packages, tmp_dir)

        (staging_dir / "python_runtime_sha256.txt").write_text(actual_sha + "\n", encoding="utf-8")

        if target_dir.exists():
            shutil.rmtree(target_dir)
        target_dir.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(staging_dir), str(target_dir))
        print(f"OK: provisioned {args.rid} runtime at {target_dir} (sha256={actual_sha})")
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
