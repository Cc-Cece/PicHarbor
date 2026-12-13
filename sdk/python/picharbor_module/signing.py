"""Pure-Python NIST P-256 strict-DER ECDSA module signing & packaging helper for local dev/testing.

Matches the exact curve parameters and strict ASN.1 DER envelope format verified by
PicHarbor's `ModuleSignatureVerifier` and `harbor_remote.py`.
Production official modules must be countersigned with the official `picharbor-2026` key.
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import secrets
import zipfile
from pathlib import Path
from typing import Any

# NIST P-256 curve constants (identical to src/PicHarbor.Core/Remote/harbor_remote.py)
P = 0xFFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF
N = 0xFFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551
G = (
    0x6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296,
    0x4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5,
)


def _add(a: tuple[int, int] | None, b: tuple[int, int] | None) -> tuple[int, int] | None:
    if a is None:
        return b
    if b is None:
        return a
    x, y = a
    u, v = b
    if x == u and (y + v) % P == 0:
        return None
    m = ((3 * x * x - 3) * pow(2 * y, -1, P) if a == b else (v - y) * pow(u - x, -1, P)) % P
    q = (m * m - x - u) % P
    return q, (m * (x - q) - y) % P


def _mul(k: int, point: tuple[int, int]) -> tuple[int, int] | None:
    res = None
    cur: tuple[int, int] | None = point
    while k:
        if k & 1:
            res = _add(res, cur)
        cur = _add(cur, cur)
        k >>= 1
    return res


def _b64url(raw: bytes) -> str:
    return base64.urlsafe_b64encode(raw).decode("ascii").rstrip("=")


def _encode_der_int(val: int) -> bytes:
    raw = val.to_bytes((val.bit_length() + 7) // 8 or 1, "big")
    if raw[0] & 0x80:
        raw = b"\x00" + raw
    return bytes([0x02, len(raw)]) + raw


def generate_keypair(key_id: str) -> dict[str, Any]:
    """Generates a NIST P-256 dev keypair dictionary."""
    d = secrets.randbelow(N - 1) + 1
    pub = _mul(d, G)
    assert pub is not None
    x_b64 = _b64url(pub[0].to_bytes(32, "big"))
    y_b64 = _b64url(pub[1].to_bytes(32, "big"))
    return {
        "keyId": key_id,
        "dHex": f"{d:064x}",
        "xBase64Url": x_b64,
        "yBase64Url": y_b64,
        "trustTier": "official",
    }


def sign_bytes_der(payload: bytes, d_int: int) -> bytes:
    """Signs raw bytes with ECDSA/SHA-256 and encodes as strict ASN.1 DER sequence."""
    z = int.from_bytes(hashlib.sha256(payload).digest(), "big")
    while True:
        k = secrets.randbelow(N - 1) + 1
        pt = _mul(k, G)
        if pt is None:
            continue
        r = pt[0] % N
        if r == 0:
            continue
        s = (pow(k, -1, N) * (z + r * d_int)) % N
        if s == 0:
            continue
        body = _encode_der_int(r) + _encode_der_int(s)
        return bytes([0x30, len(body)]) + body


def compute_file_hashes(package_dir: Path) -> dict[str, str]:
    hashes: dict[str, str] = {}
    for file_path in sorted(package_dir.rglob("*")):
        if not file_path.is_file():
            continue
        rel = file_path.relative_to(package_dir).as_posix()
        if rel == "signature.json" or "/__pycache__/" in f"/{rel}/" or rel.endswith(".pyc"):
            continue
        hashes[rel] = hashlib.sha256(file_path.read_bytes()).hexdigest()
    return hashes


def sign_directory(package_dir: Path, key_id: str, d_hex: str, trust_tier: str = "official") -> dict[str, str]:
    manifest = json.loads((package_dir / "module.json").read_text(encoding="utf-8"))
    files = compute_file_hashes(package_dir)
    payload_obj = {
        "schema": 1,
        "app": "picharbor",
        "kind": "module",
        "module_id": manifest["id"],
        "version": manifest["version"],
        "trust_tier": trust_tier,
        "files": files,
    }
    payload_bytes = json.dumps(payload_obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    sig_bytes = sign_bytes_der(payload_bytes, int(d_hex, 16))
    envelope = {
        "key_id": key_id,
        "payload": base64.b64encode(payload_bytes).decode("ascii"),
        "signature": base64.b64encode(sig_bytes).decode("ascii"),
    }
    (package_dir / "signature.json").write_text(json.dumps(envelope, indent=2) + "\n", encoding="utf-8")
    return envelope


def pack_zip(package_dir: Path, output_zip: Path) -> None:
    output_zip.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(output_zip, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for file_path in sorted(package_dir.rglob("*")):
            if not file_path.is_file():
                continue
            rel = file_path.relative_to(package_dir).as_posix()
            if "/__pycache__/" in f"/{rel}/" or rel.endswith(".pyc"):
                continue
            zf.write(file_path, arcname=rel)


def main() -> int:
    parser = argparse.ArgumentParser(description="PicHarbor Module Framework dev keygen / signing / zip tool.")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_gen = sub.add_parser("keygen", help="Generate a dev NIST P-256 keypair + public keyring JSON.")
    p_gen.add_argument("--key-id", default="picharbor-dev-local")
    p_gen.add_argument("--private-out", type=Path, required=True)
    p_gen.add_argument("--keyring-out", type=Path, required=True)

    p_sign = sub.add_parser("sign", help="Sign a module directory (and optionally pack to .zip).")
    p_sign.add_argument("--dir", type=Path, required=True)
    p_sign.add_argument("--private-key", type=Path, required=True)
    p_sign.add_argument("--zip-out", type=Path, default=None)

    args = parser.parse_args()
    if args.cmd == "keygen":
        kp = generate_keypair(args.key_id)
        args.private_out.parent.mkdir(parents=True, exist_ok=True)
        args.private_out.write_text(json.dumps(kp, indent=2) + "\n", encoding="utf-8")
        pub_entry = [
            {
                "keyId": kp["keyId"],
                "xBase64Url": kp["xBase64Url"],
                "yBase64Url": kp["yBase64Url"],
                "trustTier": kp["trustTier"],
            }
        ]
        args.keyring_out.parent.mkdir(parents=True, exist_ok=True)
        args.keyring_out.write_text(json.dumps(pub_entry, indent=2) + "\n", encoding="utf-8")
        print(f"Generated dev keypair '{kp['keyId']}'")
        return 0

    if args.cmd == "sign":
        kp = json.loads(args.private_key.read_text(encoding="utf-8"))
        sign_directory(args.dir, kp["keyId"], kp["dHex"], kp.get("trustTier", "official"))
        if args.zip_out is not None:
            pack_zip(args.dir, args.zip_out)
            print(f"Signed {args.dir} and packed {args.zip_out}")
        else:
            print(f"Signed {args.dir}")
        return 0

    return 1


if __name__ == "__main__":
    raise SystemExit(main())
