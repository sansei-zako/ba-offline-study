"""Append the single local-billing bridge DEX to an unsigned apktool APK."""
import sys
import zipfile

raw_apk, bridge_dex, output_apk = sys.argv[1:4]
with zipfile.ZipFile(raw_apk) as zin, zipfile.ZipFile(output_apk, "w") as zout:
    for item in zin.infolist():
        if item.filename == "classes4.dex":
            raise SystemExit("input already contains classes4.dex")
        if item.filename.startswith("META-INF/") and item.filename.endswith((".RSA", ".SF", ".MF")):
            continue
        zout.writestr(item, zin.read(item.filename))
    info = zipfile.ZipInfo("classes4.dex", date_time=(2026, 12, 25, 0, 0, 0))
    info.compress_type = zipfile.ZIP_DEFLATED
    info.external_attr = 0o100644 << 16
    with open(bridge_dex, "rb") as handle:
        zout.writestr(info, handle.read())
with zipfile.ZipFile(output_apk) as check:
    bad = check.testzip()
    if bad:
        raise SystemExit("corrupt APK entry: " + bad)
    print([(i.filename, i.file_size) for i in check.infolist() if i.filename.startswith("classes")])
