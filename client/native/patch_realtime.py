#!/usr/bin/env python3
"""Apply the local-billing real-time parcel sync trampoline to libil2cpp.so.

The patch is deliberately tiny and auditable:
  * three words at the end of the original purchase-response handler are
    replaced by a BL to a code cave followed by NOPs;
  * the cave calls MXAccount.SyncParcelResultDB using the already-patched
    ParcelResultDB carried by the native response.
The input file is never modified. Output contains the patched library plus
a JSON report with hashes, exact offsets and disassembly for review.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from capstone import CS_ARCH_ARM64, CS_MODE_LITTLE_ENDIAN, Cs
from keystone import KS_ARCH_ARM64, KS_MODE_LITTLE_ENDIAN, Ks


SITE = 0x32B4F54
CAVE = 0x365AC58
GET_INSTANCE = 0x2A9A578
SYNC = 0x2A959B4
PROTOCOL_BILLING_CASH_PURCHASE = 0x714B
ORIGINAL_WORDS = bytes.fromhex("a00240f908e040b9480000356d959f97")
NOP_WORD = bytes.fromhex("1f2003d5")


def bl(from_addr: int, to_addr: int) -> bytes:
    delta = to_addr - from_addr
    if delta % 4 or not -(1 << 27) <= delta < (1 << 27):
        raise ValueError(f"BL out of range: {from_addr:#x} -> {to_addr:#x}")
    imm26 = (delta >> 2) & 0x03FFFFFF
    return (0x94000000 | imm26).to_bytes(4, "little")


def assemble_stub() -> bytes:
    # Only x0-x8/x30 are touched. x19 (task) and x20 (response message) are
    # callee-saved and remain intact. We save x29/x30 and one scratch slot.
    src = f"""
        stp x29, x30, [sp, #-0x40]!
        mov x29, sp
        bl #{GET_INSTANCE}
        str x0, [sp, #0x10]
        cbz x0, fail
        ldr x8, [x20, #0x20]
        cbz x8, fail
        ldr x1, [x8, #0x10]
        mov w2, #{PROTOCOL_BILLING_CASH_PURCHASE}
        ldr x3, [x8, #0x58]
        cbz x3, fail
        ldrb w4, [x19, #0x10]
        ldr x5, [x8, #0x60]
        mov w6, #1
        mov x7, xzr
        bl #{SYNC}
        str x0, [sp, #0x18]
        b done
    fail:
        str xzr, [sp, #0x18]
    done:
        ldp x29, x30, [sp], #0x40
        ret
    """
    ks = Ks(KS_ARCH_ARM64, KS_MODE_LITTLE_ENDIAN)
    encoding, _ = ks.asm(src, addr=CAVE)
    return bytes(encoding)


def disasm(words: bytes, addr: int) -> list[str]:
    md = Cs(CS_ARCH_ARM64, CS_MODE_LITTLE_ENDIAN)
    return [f"{i.address:#x}: {i.mnemonic} {i.op_str}".rstrip() for i in md.disasm(words, addr)]


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--input", required=True, type=Path)
    ap.add_argument("--output", required=True, type=Path)
    ap.add_argument("--report", required=True, type=Path)
    args = ap.parse_args()
    original = args.input.read_bytes()
    patched = bytearray(original)

    if original[SITE:SITE + 16] != ORIGINAL_WORDS:
        raise SystemExit("site bytes do not match the audited original library")
    if original[CAVE:CAVE + 0x100] != bytes(0x100):
        raise SystemExit("code cave is not empty; refusing to overwrite live code")

    stub = assemble_stub()
    if len(stub) > 0x1017:
        raise SystemExit("stub too large for cave")
    site_patch = bl(SITE, CAVE) + NOP_WORD * 3
    patched[SITE:SITE + 16] = site_patch
    patched[CAVE:CAVE + len(stub)] = stub

    # Independent structural checks.
    changed = [i for i, (a, b) in enumerate(zip(original, patched)) if a != b]
    if any(not (SITE <= i < SITE + 16 or CAVE <= i < CAVE + len(stub)) for i in changed):
        raise AssertionError("unexpected changed byte")
    if bytes(patched[SITE + 16:SITE + 24]) != original[SITE + 16:SITE + 24]:
        raise AssertionError("instruction following return site changed")

    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes(patched)
    report = {
        "input": str(args.input),
        "output": str(args.output),
        "inputSize": len(original),
        "outputSize": len(patched),
        "inputSha256": sha(original),
        "outputSha256": sha(bytes(patched)),
        "site": hex(SITE),
        "cave": hex(CAVE),
        "stubLength": len(stub),
        "stubHex": stub.hex(),
        "siteBefore": disasm(original[SITE:SITE + 24], SITE),
        "siteAfter": disasm(bytes(patched[SITE:SITE + 24]), SITE),
        "stubDisassembly": disasm(stub, CAVE),
        "followingInstructionAfterPatch": disasm(bytes(patched[SITE + 16:SITE + 24]), SITE + 16),
        "changedByteCount": len(changed),
        "changedFileOffsets": changed,
        "expectedBranch": {
            "siteToCave": bl(SITE, CAVE).hex(),
            "syncTarget": hex(SYNC),
            "getInstanceTarget": hex(GET_INSTANCE),
            "protocol": hex(PROTOCOL_BILLING_CASH_PURCHASE),
        },
    }
    args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({k: report[k] for k in ("inputSize", "outputSize", "inputSha256", "outputSha256", "stubLength", "changedByteCount")}, indent=2))
    print("\n".join(report["stubDisassembly"]))
    print("\n".join(report["siteAfter"]))


if __name__ == "__main__":
    main()
