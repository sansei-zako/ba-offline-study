"""Patch the local Android client's event-season dates (byte-length preserving).

The stock server's EventScheduleService cannot parse the 1.96 season rows, so this
writes a self-contained multi-week rotation directly into the local encrypted DB.
Only local private-server data is changed; no network or account data is touched.
"""
import argparse
import datetime as dt
import hashlib
import json
import os
import random
import re
import shutil
import struct
import sys

import sqlcipher3

# Supply the key through the environment; never commit game data keys.
KEY = os.environ.get("EXCELDB_KEY", "")

# Ordinary event-stage campaigns. Excludes WorldRaid, Field, DiceRace, Treasure,
# Concentration, mini-games, and other special-mechanic events.
POOL = [801, 803, 805, 806, 808, 810, 812, 813, 816, 817, 819, 820, 822, 824,
        826, 829, 830, 831, 832, 834, 835, 838, 839, 841, 842, 844, 845,
        847, 848, 850, 851, 853, 855, 856, 859, 860, 861, 862]


def slots(blob):
    b = bytearray(blob)
    pos = struct.unpack_from("<I", b, 0)[0]
    vt = pos - struct.unpack_from("<i", b, pos)[0]
    vlen, olen = struct.unpack_from("<HH", b, vt)
    out = {}
    for slot in (16, 17, 19, 20):
        off = struct.unpack_from("<H", b, vt + 4 + 2 * slot)[0]
        if not off or off + 4 > olen:
            raise ValueError(f"missing slot {slot}")
        q = pos + off
        tq = q + struct.unpack_from("<I", b, q)[0]
        ln = struct.unpack_from("<I", b, tq)[0]
        if ln != 19 or tq + 4 + ln > len(b):
            raise ValueError(f"unexpected slot {slot} length {ln}")
        text = bytes(b[tq + 4:tq + 4 + ln]).decode("ascii")
        if not re.fullmatch(r"\d{4}-\d\d-\d\d \d\d:\d\d:\d\d", text):
            raise ValueError(f"slot {slot} is not a date: {text!r}")
        out[slot] = tq + 4
    return b, out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", required=True, help="path to the extracted local ExcelDB.db")
    ap.add_argument("--plan", required=True, help="path for the rotation plan JSON")
    ap.add_argument("--weeks", type=int, default=24)
    ap.add_argument("--start", default="2026-12-25 00:00:00")
    ap.add_argument("--plan-only", action="store_true")
    ap.add_argument("--first", type=int, default=801, help="known-good launch event; remaining weeks are random")
    args = ap.parse_args()
    if not KEY:
        raise SystemExit("set EXCELDB_KEY in the environment (never store it in this repository)")
    if args.weeks > len(POOL):
        raise SystemExit(f"weeks cannot exceed pool size {len(POOL)}")
    base = dt.datetime.strptime(args.start, "%Y-%m-%d %H:%M:%S")
    rng = random.SystemRandom()
    if args.first not in POOL or args.weeks < 1:
        raise SystemExit("first must be a normal-stage event and weeks must be positive")
    rest = [e for e in POOL if e != args.first]
    picks = [args.first] + rng.sample(rest, args.weeks - 1)
    event_days, gap_days, shop_days = 7, 2, 11
    cycle_days = event_days + gap_days
    plan = {
        "created": dt.datetime.now().isoformat(timespec="seconds"),
        "event_days": event_days,
        "gap_days": gap_days,
        "shop_open_days_from_event_start": shop_days,
        "cycle_days": cycle_days,
        "timezone": "UTC+8",
        "note": "Random ordinary-event rotation. Event closes after 7 days; its shop's extension stays open through day 11; next event begins after a 2-day gap. The phone computes the active window from its own clock, so PC downtime does not shift the calendar.",
        "weeks": [
            {"week": i + 1, "event_id": eid,
             "open": (base + dt.timedelta(days=cycle_days * i)).strftime("%Y-%m-%d %H:%M:%S"),
             "close": (base + dt.timedelta(days=cycle_days * i + event_days)).strftime("%Y-%m-%d %H:%M:%S"),
             "shop_close": (base + dt.timedelta(days=cycle_days * i + shop_days)).strftime("%Y-%m-%d %H:%M:%S")}
            for i, eid in enumerate(picks)
        ],
    }
    if args.plan_only:
        print(json.dumps(plan, ensure_ascii=False, indent=2))
        return
    tmp = args.plan + ".new"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(plan, f, ensure_ascii=False, indent=2)
    windows = {w["event_id"]: (w["open"], w["close"], w["shop_close"]) for w in plan["weeks"]}
    old_open, old_close = "2000-01-01 00:00:00", "2000-01-01 00:00:01"
    con = sqlcipher3.connect(args.db)
    con.execute('PRAGMA key = "x\'' + KEY + '\'"')
    rows = con.execute("SELECT rowid, EventContentId, Bytes FROM EventContentSeasonDBSchema ORDER BY rowid").fetchall()
    updates = []
    changed = 0
    for rid, eid, blob in rows:
        b, at = slots(blob)
        op, cl, shop_cl = windows.get(eid, (old_open, old_close, old_close))
        for slot in (16, 17):
            b[at[slot]:at[slot] + 19] = op.encode("ascii")
        # slot 19 is EventContentCloseTime; slot 20 is ExtensionTime.
        b[at[19]:at[19] + 19] = cl.encode("ascii")
        b[at[20]:at[20] + 19] = shop_cl.encode("ascii")
        b = bytes(b)
        if b != bytes(blob):
            updates.append((sqlcipher3.Binary(b), rid))
            changed += 1
    con.execute("BEGIN IMMEDIATE")
    try:
        con.executemany("UPDATE EventContentSeasonDBSchema SET Bytes=? WHERE rowid=?", updates)
        con.commit()
    except Exception:
        con.rollback()
        raise
    print(f"updated_rows={changed} configured_weeks={len(plan['weeks'])}")
    # Read-back validation.
    bad = 0
    for rid, eid, blob in con.execute("SELECT rowid, EventContentId, Bytes FROM EventContentSeasonDBSchema ORDER BY rowid"):
        b, at = slots(blob)
        op, cl, shop_cl = windows.get(eid, (old_open, old_close, old_close))
        for slot, want in ((16, op), (17, op), (19, cl), (20, shop_cl)):
            if bytes(b[at[slot]:at[slot] + 19]).decode("ascii") != want:
                bad += 1
    print(f"readback_bad_fields={bad}")
    con.close()
    if bad:
        raise SystemExit("readback failed")
    os.replace(tmp, args.plan)
    h = hashlib.md5(open(args.db, "rb").read()).hexdigest()
    plan["patched_db_md5"] = h
    with open(args.plan, "w", encoding="utf-8") as f:
        json.dump(plan, f, ensure_ascii=False, indent=2)
    print("db_md5=" + h)
    for w in plan["weeks"]:
        print(f"week {w['week']:02d} open {w['open']} event-close {w['close']} shop-close {w['shop_close']} event {w['event_id']}")


if __name__ == "__main__":
    main()
