#!/usr/bin/env python3
"""Pre-release hygiene scan for this offline study repository.

Findings are heuristics, not a guarantee. The scanner deliberately keeps no
real personal values; operators must never add them to this file either.
"""
from __future__ import annotations
import argparse
import re
import sys
from pathlib import Path

SKIP_DIRS = {".git", "dist", "__pycache__", "bin", "obj", "state", "upstream", "server-runtime"}
BIN_EXT = {".apk", ".aab", ".dex", ".so", ".dll", ".exe", ".pdb", ".png", ".jpg", ".jpeg", ".webp", ".zip", ".sqlite", ".sqlite3", ".db", ".keystore", ".jks", ".p12", ".pem", ".key", ".idsig"}
PRIVATE_NAME = re.compile(r"(^id_(rsa|ed25519|ecdsa)$|^\.env(\.|$)|secret|credential|token|password|keystore|\.jks$)", re.I)
RULES = {
    "private-network-address": re.compile(r"(?<![\d.])(?:10\.(?:\d{1,3}\.){2}\d{1,3}|192\.168\.(?:\d{1,3}\.)\d{1,3}|172\.(?:1[6-9]|2\d|3[01])\.(?:\d{1,3}\.)\d{1,3})(?![\d.])"),
    "windows-user-profile": re.compile(r"[A-Za-z]:\\\\?Users\\\\?(?!<|YOUR_)[^\\\s/\"']+", re.I),
    "email-address": re.compile(r"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", re.I),
    "long-hex-may-be-secret": re.compile(r"\b[0-9a-fA-F]{40,}\b"),
}
TOKEN_HINT = re.compile(r"(?:token|secret|password|api[_-]?key)\s*[:=]\s*[\"'][^<\"']{12,}[\"']", re.I)
TEXT_EXT = {".md", ".txt", ".py", ".java", ".cs", ".ps1", ".json", ".yml", ".yaml", ".csv", ".xml", ".csproj", ".props", ""}

def scan(root: Path) -> int:
    bad = 0
    files = 0
    self_path = Path(__file__).resolve()
    for p in sorted(root.rglob("*")):
        if not p.is_file() or any(x in SKIP_DIRS for x in p.relative_to(root).parts):
            continue
        files += 1
        rel = p.relative_to(root).as_posix()
        if p.suffix.lower() in BIN_EXT or p.name.lower() in {".env"} or (p.name.startswith("id_") and p.suffix == ""):
            print(f"[BLOCKED-BINARY-OR-KEY] {rel}")
            bad += 1
            continue
        if PRIVATE_NAME.search(p.name) and p.resolve() != self_path:
            print(f"[REVIEW-FILENAME] {rel}")
            bad += 1
        if p.resolve() == self_path or p.suffix.lower() not in TEXT_EXT:
            continue
        try:
            txt = p.read_text(encoding="utf-8-sig")
        except UnicodeDecodeError:
            print(f"[REVIEW-NONUTF8] {rel}")
            bad += 1
            continue
        for no, line in enumerate(txt.splitlines(), 1):
            for name, rx in RULES.items():
                for m in rx.finditer(line):
                    # Placeholder syntax and pure documentation examples are allowed explicitly.
                    value = m.group(0)
                    if any(x in value for x in ("YOUR_", "your-", "RFC1918", "example.invalid")):
                        continue
                    # Inline code / quoted document examples can be real too: report for human review.
                    print(f"[{name}] {rel}:{no}: {value[:100]}")
                    bad += 1
            if (TOKEN_HINT.search(line) and "CHANGE_ME" not in line
                    and "placeholder" not in line.lower()
                    and ".Append(" not in line):  # variable access, not a hardcoded credential
                print(f"[hardcoded-token-like] {rel}:{no}")
                bad += 1
    print(f"files_scanned={files} findings={bad}")
    return 1 if bad else 0

if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("root", nargs="?", default=".")
    raise SystemExit(scan(Path(ap.parse_args().root).resolve()))
