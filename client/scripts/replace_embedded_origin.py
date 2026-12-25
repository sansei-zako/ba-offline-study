from pathlib import Path
import copy
import sys
import time
import zipfile

if len(sys.argv) != 4:
    raise SystemExit("usage: replace_embedded_origin.py <baseline-outer.apk> <signed-origin.apk> <output.apk>")
baseline = Path(sys.argv[1])
new_origin = Path(sys.argv[2])
output = Path(sys.argv[3])
embedded = "assets/lspatch/origin.apk"
sig_ext = (".RSA", ".DSA", ".EC", ".SF", ".MF")
payload = new_origin.read_bytes()
print(f"new embedded origin: {len(payload)} bytes sha256={__import__('hashlib').sha256(payload).hexdigest()}")
started = time.time()
with zipfile.ZipFile(baseline, "r") as zin, zipfile.ZipFile(output, "w", allowZip64=True) as zout:
    for info in zin.infolist():
        if info.filename.startswith("META-INF/") and info.filename.upper().endswith(sig_ext):
            continue
        if info.filename == embedded:
            data = payload
            zi = zipfile.ZipInfo(embedded, info.date_time)
            zi.compress_type = info.compress_type
            zi.external_attr = info.external_attr
            zi.internal_attr = info.internal_attr
            zi.create_system = info.create_system
            zout.writestr(zi, data)
        else:
            with zin.open(info, "r") as src, zout.open(info, "w") as dst:
                while True:
                    chunk = src.read(1024 * 1024)
                    if not chunk:
                        break
                    dst.write(chunk)
    print(f"wrote {len(zout.infolist())} entries in {time.time()-started:.1f}s")
print(f"output bytes={output.stat().st_size}")
