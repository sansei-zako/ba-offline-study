#!/usr/bin/env python3
"""Repack the LSPatch outer APK with the verified local-billing payloads.

Only two entry payloads are replaced. Every other ZIP entry is streamed
unchanged (other than dropping the old APK signature files). The final APK
is aligned and signed separately by the normal Android build tools.
"""
from __future__ import annotations

import argparse
import hashlib
import time
import zipfile
from pathlib import Path


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", required=True, type=Path)
    ap.add_argument("--origin", required=True, type=Path)
    ap.add_argument("--lib", required=True, type=Path)
    ap.add_argument("--output", required=True, type=Path)
    args = ap.parse_args()
    payloads = {
        "assets/lspatch/origin.apk": (args.origin.read_bytes(), 0),
        "lib/arm64-v8a/libil2cpp.so": (args.lib.read_bytes(), zipfile.ZIP_DEFLATED),
    }
    for name, (data, compression) in payloads.items():
        print(f"replacement {name}: {len(data)} bytes sha256={hashlib.sha256(data).hexdigest()} expected-compression={compression}")
    sig_ext = (".RSA", ".DSA", ".EC", ".SF", ".MF")
    started = time.time()
    seen = set()
    with zipfile.ZipFile(args.base, "r") as zin, zipfile.ZipFile(args.output, "w", allowZip64=True) as zout:
        for info in zin.infolist():
            if info.filename.startswith("META-INF/") and info.filename.upper().endswith(sig_ext):
                continue
            if info.filename in payloads:
                data, expected_compression = payloads[info.filename]
                if info.compress_type != expected_compression:
                    raise SystemExit(f"unexpected original compression for {info.filename}: {info.compress_type}")
                zi = zipfile.ZipInfo(info.filename, info.date_time)
                zi.compress_type = info.compress_type
                zi.external_attr = info.external_attr
                zi.internal_attr = info.internal_attr
                zi.create_system = info.create_system
                zi.comment = info.comment
                zout.writestr(zi, data)
                seen.add(info.filename)
            else:
                with zin.open(info, "r") as src, zout.open(info, "w") as dst:
                    while True:
                        chunk = src.read(1024 * 1024)
                        if not chunk:
                            break
                        dst.write(chunk)
        print(f"wrote {len(zout.infolist())} entries in {time.time()-started:.1f}s")
    if seen != set(payloads):
        raise SystemExit(f"missing replacements: {set(payloads) - seen}")
    print(f"output bytes={args.output.stat().st_size}")
    # Verify the resulting payload bytes and that old signature files are gone.
    with zipfile.ZipFile(args.output) as check:
        for name, (data, _) in payloads.items():
            if hashlib.sha256(check.read(name)).hexdigest() != hashlib.sha256(data).hexdigest():
                raise SystemExit(f"payload verification failed for {name}")
        if any(n.startswith("META-INF/") and n.upper().endswith(sig_ext) for n in check.namelist()):
            raise SystemExit("old signature file survived repack")
    print("payload verification passed")


if __name__ == "__main__":
    main()
