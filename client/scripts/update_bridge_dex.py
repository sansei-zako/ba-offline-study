from pathlib import Path
import os
import sys
import zipfile

if len(sys.argv) != 3:
    raise SystemExit("usage: update_bridge_dex.py <origin-apk> <new-classes.dex>")
apk = Path(sys.argv[1])
dex_path = Path(sys.argv[2])
tmp = apk.with_suffix(".apk.tmp")
dex = dex_path.read_bytes()
print("new bridge dex", len(dex), "sha256", __import__("hashlib").sha256(dex).hexdigest())
with zipfile.ZipFile(apk, "r") as src, zipfile.ZipFile(tmp, "w", allowZip64=True) as dst:
    found = False
    for info in src.infolist():
        data = src.read(info.filename) if info.filename == "classes4.dex" or info.filename == "classes.dex" else None
        if info.filename == "classes4.dex":
            found = True
            zi = zipfile.ZipInfo("classes4.dex", info.date_time)
            zi.compress_type = info.compress_type
            zi.external_attr = info.external_attr
            dst.writestr(zi, dex)
            print("replaced classes4.dex old-crc", hex(info.CRC), "new-crc", hex(zipfile.crc32(dex) & 0xffffffff))
        elif info.filename.endswith(".dex"):
            with src.open(info) as fsrc, dst.open(info, "w") as fdst:
                while True:
                    chunk = fsrc.read(1024 * 1024)
                    if not chunk:
                        break
                    fdst.write(chunk)
            print("kept", info.filename, info.file_size, hex(info.CRC))
        else:
            zi = zipfile.ZipInfo(info.filename, info.date_time)
            zi.compress_type = info.compress_type
            zi.external_attr = info.external_attr
            zi.flag_bits |= info.flag_bits & 0x800
            with src.open(info) as fsrc, dst.open(zi, "w") as fdst:
                while True:
                    chunk = fsrc.read(1024 * 1024)
                    if not chunk:
                        break
                    fdst.write(chunk)
    if not found:
        zi = zipfile.ZipInfo("classes4.dex", src.infolist()[0].date_time)
        zi.compress_type = zipfile.ZIP_DEFLATED
        zi.external_attr = 0o100644 << 16
        dst.writestr(zi, dex)
        found = True
        print("added classes4.dex", len(dex))
if not found:
    tmp.unlink()
    raise SystemExit("classes4.dex missing")
with zipfile.ZipFile(tmp) as z:
    print("testzip", z.testzip(), "dexes", [(n, z.getinfo(n).file_size) for n in z.namelist() if n.endswith(".dex")])
os.replace(tmp, apk)
print("updated", apk, apk.stat().st_size)
