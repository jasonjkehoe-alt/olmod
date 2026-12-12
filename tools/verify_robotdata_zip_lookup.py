#!/usr/bin/env python3
"""Verifier for universal B2: robotdata/projdata bare-name zip tries
(Dec 11, 2026).

Runs on DarkCort (dnfile installed there). Checks the STAGED DLL built
from branch universal-b2-robotdata-zip in D:\\universal-b2-robotdata-wt
at the IL level -- measures differently from the fix (decoded IL call
order + exact-name lookup against the real deployed mission zip, not a
re-read of the source).

THE bug: GetRobotData/GetProjData tried only full Windows paths.
Mission.LoadAddonData does an exact-name zip lookup, so a bare zip
entry (d3_sp_level01-robotdata.txt) never matched a full path; a
zip-only install silently got stock robotdata. The fix appends
bare-filename tries AFTER the full-path tries, exactly as
GetTextureMotionData already did. Loose installs hit the full-path try
first and are identical by construction; only zip-only installs change.

Checks (staged mode, default):
  1. Build log: 0 errors; 17 distinct pre-existing warnings, none in
     PresetData.cs; staged DLL newer than edited source; staged != live.
  2. IL (dnfile, real decoder): DataReader.GetRobotData and
     GetProjData each call Mission.LoadAddonData exactly twice; the
     three Path.Combine calls (the full-path array) precede the FIRST
     LoadAddonData call and NONE occur between the first and second --
     i.e. the second loop's candidates are built without Path.Combine
     (bare names), appended after the full-path loop. Known-good
     control in the same DLL: GetTextureMotionData shows the same
     shape (2 calls, Combine only before the first).
  3. Real deployed zip (C:\\ProgramData\\Revival\\Overload\\
     d3_sp_level01.zip), exact-name lookup as DotNetZip does it:
     full Windows path candidate NOT an entry (pre-fix zip-only lookup
     misses -> stock), bare d3_sp_level01-robotdata.txt IS an entry and
     carries the GRUNTA overrides (m_burst_fire_min;4 / max;4,
     proj_enemy_vulcan); no projdata entry exists (converter emits
     none -- the projdata half only restores upstream behaviour for
     other addons); loose robotdata next to the zip is byte-identical
     to the zip entry.
  4. Resolution model (old order vs new order) over loose/zip
     combinations: loose-only, loose+zip differing, generic-loose +
     level-zip, and neither all resolve IDENTICALLY old vs new;
     zip-only flips miss->hit. The model proves the logic; check 2
     proves the shipped DLL carries that order; check 3 proves the
     zip facts the order acts on.
  5. Diff scope vs live: only GameMod/PresetData.cs (+ this verifier);
     GameMod/GuidebotSteering.cs diff vs live EMPTY (GuideBot
     untouched -- perfect-run regression control preserved).
  6. Regression markers present (TeleportForward, laser WpnSuperLaserC).

Control mode (--mode control --dll <live>): IL checks only, against the
live DLL a7eadc84. GetRobotData/GetProjData must FAIL the two-call /
bare-appended checks (1 LoadAddonData call each = the bug), while
GetTextureMotionData PASSES (known-good control). Exit non-zero by
design; confirm the failing set is exactly the robot/proj checks.

Usage:
  python verify_robotdata_zip_lookup.py [--mode staged|control] [--dll PATH]
Requires dnfile.
"""
import argparse
import hashlib
import os
import re
import struct
import subprocess
import sys
import zipfile

import dnfile

STAGED = r"D:\universal-b2-robotdata-wt\GameMod\bin\Release\GameMod.dll"
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
WORKTREE = r"D:\universal-b2-robotdata-wt"
SRC = os.path.join(WORKTREE, r"GameMod\PresetData.cs")
BUILD_LOG = os.path.join(WORKTREE, r"tools\build-b2-robotdata.log")
ZIP = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
LOOSE = r"C:\ProgramData\Revival\Overload\d3_sp_level01-robotdata.txt"

fails = []


def check(name, ok, detail=""):
    print("  %-72s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok:
        fails.append(name)


# --- IL loading + decoder (same approach as the white-steam verifier) ---

def load_il(path):
    dn = dnfile.dnPE(path)
    md = dn.net.mdtables
    raw = open(path, "rb").read()
    typedefs, typerefs, memberrefs = {}, {}, {}
    for i, td in enumerate(md.TypeDef.rows, start=1):
        typedefs[i] = (str(td.TypeNamespace), str(td.TypeName))
    for i, tr in enumerate(md.TypeRef.rows, start=1):
        typerefs[i] = (str(tr.TypeNamespace), str(tr.TypeName))
    for i, mr in enumerate(md.MemberRef.rows, start=1):
        memberrefs[i] = (mr.Class, str(mr.Name))
    methods = {}
    for i, td in enumerate(md.TypeDef.rows, start=1):
        tname = typedefs[i][1]
        for idx in td.MethodList:
            m = idx.row
            off = None
            for s in dn.sections:
                va, vsz = s.VirtualAddress, max(s.Misc_VirtualSize,
                                                s.SizeOfRawData)
                if va <= m.Rva < va + vsz:
                    off = s.PointerToRawData + (m.Rva - va)
                    break
            if off is None:
                continue
            body = raw[off:off + 16384]
            b0 = body[0]
            if (b0 & 0x03) == 0x02:
                il = body[1:1 + (b0 >> 2)]
            else:
                hdr = (body[1] >> 4) * 4
                size = struct.unpack_from("<I", body, 4)[0]
                il = body[hdr:hdr + size]
            methods[(tname, str(m.Name))] = il
    return typedefs, typerefs, memberrefs, methods


_OP1 = {
    0x00: 0, 0x01: 0, 0x02: 0, 0x03: 0, 0x04: 0, 0x05: 0, 0x06: 0,
    0x07: 0, 0x08: 0, 0x09: 0, 0x0A: 0, 0x0B: 0, 0x0C: 0, 0x0D: 0,
    0x0E: 1, 0x0F: 1, 0x10: 1, 0x11: 1, 0x12: 1, 0x13: 1, 0x14: 0,
    0x15: 0, 0x16: 0, 0x17: 0, 0x18: 0, 0x19: 0, 0x1A: 0, 0x1B: 0,
    0x1C: 0, 0x1D: 0, 0x1E: 0, 0x1F: 1, 0x20: 4, 0x21: 8, 0x22: 4,
    0x23: 8, 0x25: 0, 0x26: 0, 0x27: 4, 0x28: 4, 0x29: 4, 0x2A: 0,
    0x2B: 1, 0x2C: 1, 0x2D: 1, 0x2E: 1, 0x2F: 1, 0x30: 1, 0x31: 1,
    0x32: 1, 0x33: 1, 0x34: 1, 0x35: 1, 0x36: 1, 0x37: 1, 0x38: 4,
    0x39: 4, 0x3A: 4, 0x3B: 4, 0x3C: 4, 0x3D: 4, 0x3E: 4, 0x3F: 4,
    0x40: 4, 0x41: 4, 0x42: 4, 0x43: 4, 0x44: 4, 0x45: -1, 0x46: 0,
    0x47: 0, 0x48: 0, 0x49: 0, 0x4A: 0, 0x4B: 0, 0x4C: 0, 0x4D: 0,
    0x4E: 0, 0x4F: 0, 0x50: 0, 0x51: 0, 0x52: 0, 0x53: 0, 0x54: 0,
    0x55: 0, 0x56: 0, 0x57: 0, 0x58: 0, 0x59: 0, 0x5A: 0, 0x5B: 0,
    0x5C: 0, 0x5D: 0, 0x5E: 0, 0x5F: 0, 0x60: 0, 0x61: 0, 0x62: 0,
    0x63: 0, 0x64: 0, 0x65: 0, 0x66: 0, 0x67: 0, 0x68: 0, 0x69: 0,
    0x6A: 0, 0x6B: 0, 0x6C: 0, 0x6D: 0, 0x6E: 0, 0x6F: 4, 0x70: 4,
    0x71: 4, 0x72: 4, 0x73: 4, 0x74: 4, 0x75: 4, 0x76: 0, 0x79: 4,
    0x7A: 0, 0x7B: 4, 0x7C: 4, 0x7D: 4, 0x7E: 4, 0x7F: 4, 0x80: 4,
    0x81: 4, 0x82: 0, 0x83: 0, 0x84: 0, 0x85: 0, 0x86: 0, 0x87: 0,
    0x88: 0, 0x89: 0, 0x8A: 0, 0x8B: 0, 0x8C: 4, 0x8D: 4, 0x8E: 0,
    0x8F: 4, 0x90: 0, 0x91: 0, 0x92: 0, 0x93: 0, 0x94: 0, 0x95: 0,
    0x96: 0, 0x97: 0, 0x98: 0, 0x99: 0, 0x9A: 0, 0x9B: 0, 0x9C: 0,
    0x9D: 0, 0x9E: 0, 0x9F: 0, 0xA0: 0, 0xA1: 0, 0xA2: 0, 0xA3: 4,
    0xA4: 4, 0xA5: 4, 0xB3: 0, 0xB4: 0, 0xB5: 0, 0xB6: 0, 0xB7: 0,
    0xB8: 0, 0xB9: 0, 0xBA: 0, 0xC2: 4, 0xC3: 0, 0xC6: 4, 0xD0: 4,
    0xD1: 0, 0xD2: 0, 0xD3: 0, 0xD4: 0, 0xD5: 0, 0xD6: 0, 0xD7: 0,
    0xD8: 0, 0xD9: 0, 0xDA: 0, 0xDB: 0, 0xDC: 0, 0xDD: 4, 0xDE: 1,
    0xDF: 0, 0xE0: 0,
}
_OP2 = {
    0x00: 0, 0x01: 0, 0x02: 0, 0x03: 0, 0x04: 0, 0x05: 0, 0x06: 4,
    0x07: 4, 0x09: 2, 0x0A: 2, 0x0B: 2, 0x0C: 2, 0x0D: 2, 0x0E: 2,
    0x0F: 0, 0x11: 0, 0x12: 1, 0x13: 0, 0x14: 0, 0x15: 4, 0x16: 4,
    0x17: 0, 0x18: 0, 0x1A: 0, 0x1C: 4, 0x1D: 0, 0x1E: 0,
}


def decode_il(il):
    i, n = 0, len(il)
    while i < n:
        b = il[i]
        if b == 0xFE:
            b2 = il[i + 1]
            size = _OP2[b2]
            yield (i, 0xFE00 | b2, il[i + 2:i + 2 + size])
            i += 2 + size
            continue
        size = _OP1[b]
        if size == -1:
            cnt = struct.unpack_from("<I", il, i + 1)[0]
            size = 4 + cnt * 4
        yield (i, b, il[i + 1:i + 1 + size])
        i += 1 + size


def call_sequence(il, memberrefs):
    """Resolved names of call/callvirt targets, in IL order."""
    seq = []
    for _off, op, operand in decode_il(il):
        if op in (0x28, 0x6F) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            table, row = (tok >> 24) & 0xFF, tok & 0xFFFFFF
            if table == 0x0A and row in memberrefs:
                seq.append(memberrefs[row][1])
            else:
                seq.append("token:0x%08x" % tok)
    return seq


def il_shape_checks(methods, memberrefs, label):
    for mname in ("GetRobotData", "GetProjData", "GetTextureMotionData"):
        il = methods.get(("DataReader", mname))
        check("%s DataReader.%s found in IL" % (label, mname), il is not None)
        if il is None:
            continue
        seq = call_sequence(il, memberrefs)
        loads = [i for i, s in enumerate(seq) if s == "LoadAddonData"]
        combines = [i for i, s in enumerate(seq) if s == "Combine"]
        check("%s %s calls LoadAddonData exactly twice (full + bare loops)"
              % (label, mname), len(loads) == 2,
              "calls=%d seq=%s" % (len(loads), seq))
        if len(loads) == 2:
            check("%s %s: all Path.Combine before 1st LoadAddonData, "
                  "none between loops (bare names appended after)"
                  % (label, mname),
                  len([c for c in combines if c < loads[0]]) == 3
                  and not any(loads[0] < c < loads[1] for c in combines),
                  "combines=%s loads=%s" % (combines, loads))


def git(args):
    out = subprocess.run(["git"] + args, cwd=WORKTREE,
                         capture_output=True, text=True)
    return out.stdout.strip()


def resolve(candidates, loose, zip_entries):
    """Mission.LoadAddonData semantics, modelled: a full-path candidate
    hits the loose file of that name (FindAddonFile) and never a zip
    entry; a bare candidate hits the exact-name zip entry (and, when
    ZipPath is null, the same loose file -- same content either way).
    Candidates are (kind, name) in try order; first hit wins."""
    for kind, name in candidates:
        if kind == "full" and name in loose:
            return loose[name]
        if kind == "bare" and name in zip_entries:
            return zip_entries[name]
        if kind == "bare" and not zip_entries and name in loose:
            return loose[name]
    return "STOCK"


def model_checks():
    full = [("full", "lvl-robotdata"), ("full", "mission-robotdata"),
            ("full", "robotdata")]
    bare = [("bare", "lvl-robotdata"), ("bare", "mission-robotdata"),
            ("bare", "robotdata")]
    old, new = full, full + bare
    cases = [
        ("loose-only", {"lvl-robotdata": "LOOSE"}, {}, "LOOSE", "LOOSE"),
        ("loose+zip differing (loose wins)",
         {"lvl-robotdata": "LOOSE"}, {"lvl-robotdata": "ZIP"},
         "LOOSE", "LOOSE"),
        ("generic loose + level zip (generic loose wins, unchanged)",
         {"robotdata": "GENERIC"}, {"lvl-robotdata": "ZIP"},
         "GENERIC", "GENERIC"),
        ("neither (stock)", {}, {}, "STOCK", "STOCK"),
        ("zip-only (the bug: stock -> overrides)",
         {}, {"lvl-robotdata": "ZIP"}, "STOCK", "ZIP"),
        ("zip generic-only", {}, {"robotdata": "ZIPGEN"},
         "STOCK", "ZIPGEN"),
    ]
    for name, loose, z, want_old, want_new in cases:
        got_old = resolve(old, loose, z)
        got_new = resolve(new, loose, z)
        check("model %s: old=%s new=%s" % (name, want_old, want_new),
              got_old == want_old and got_new == want_new,
              "got old=%s new=%s" % (got_old, got_new))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--mode", choices=["staged", "control"],
                    default="staged")
    ap.add_argument("--dll", default=None)
    args = ap.parse_args()
    dll = args.dll or (STAGED if args.mode == "staged" else LIVE)
    u = lambda s: s.encode("utf-16-le")

    d = open(dll, "rb").read()
    print("%s DLL: %d B  sha256: %s" % (args.mode, len(d),
                                        hashlib.sha256(d).hexdigest()))
    if args.mode == "staged":
        live = open(LIVE, "rb").read()
        print("live DLL:   %d B  sha256: %s" % (
            len(live), hashlib.sha256(live).hexdigest()))
        check("staged DLL differs from live DLL (a7eadc84)", d != live)
        print("== build log ==")
        log = open(BUILD_LOG, encoding="utf-8", errors="replace").read()
        check("MSBuild Rebuild Release: 0 errors",
              log.count(" error ") == 0,
              "errors=%d" % log.count(" error "))
        warn_keys = sorted(set(m.group(0) for m in re.finditer(
            r"[A-Za-z0-9_]+\.cs\(\d+,\d+\): warning CS\d+", log)))
        check("17 distinct pre-existing warnings, none in PresetData.cs",
              len(warn_keys) == 17
              and not any("PresetData" in k for k in warn_keys),
              "warnings=%d" % len(warn_keys))
        check("staged DLL newer than edited source",
              os.path.getmtime(dll) > os.path.getmtime(SRC))

    print("== IL (dnfile, real decoder) ==")
    _td, _tr, memberrefs, methods = load_il(dll)
    il_shape_checks(methods, memberrefs, args.mode)

    print("== strings (UTF-16LE) ==")
    for s in ("-robotdata", "robotdata", "-projdata", "projdata",
              "TeleportForward", "WpnSuperLaserC"):
        check("string present: %s" % s, u(s) in d or s.encode() in d)

    if args.mode == "staged":
        print("== real deployed zip, exact-name lookup ==")
        z = zipfile.ZipFile(ZIP)
        names = z.namelist()
        full_path = (r"C:\ProgramData\Revival\Overload"
                     r"\d3_sp_level01-robotdata.txt")
        check("full Windows path is NOT a zip entry "
              "(pre-fix zip-only lookup misses)", full_path not in names)
        check("bare d3_sp_level01-robotdata.txt IS a zip entry",
              "d3_sp_level01-robotdata.txt" in names)
        entry = z.read("d3_sp_level01-robotdata.txt").decode(
            "utf-8", "replace")
        entry = entry.replace("\r\n", "\n")
        grunta = entry.split("\nGRUNTA\n", 1)[1][:2000] \
            if "\nGRUNTA\n" in entry else ""
        check("zip robotdata GRUNTA burst 4/4 + proj_enemy_vulcan",
              "m_burst_fire_min;4" in grunta
              and "m_burst_fire_max;4" in grunta
              and "m_fire_projectile;proj_enemy_vulcan" in grunta)
        check("no projdata entry in zip (converter emits none)",
              not any("projdata" in n for n in names),
              str([n for n in names if "projdata" in n]))
        loose = open(LOOSE, "rb").read()
        check("loose robotdata byte-identical to zip entry "
              "(loose precedence changes nothing on this machine)",
              loose == z.read("d3_sp_level01-robotdata.txt"),
              "loose=%d B sha256=%s" % (
                  len(loose), hashlib.sha256(loose).hexdigest()[:12]))

        print("== resolution model (old order vs new order) ==")
        model_checks()

        print("== diff scope vs live ==")
        changed = [x for x in git(["diff", "live", "--name-only"])
                   .splitlines() if x]
        # Verifier joins the diff once committed; nothing else may.
        check("only GameMod/PresetData.cs (+ this verifier) vs live",
              changed in (["GameMod/PresetData.cs"],
                          ["GameMod/PresetData.cs",
                           "tools/verify_robotdata_zip_lookup.py"]),
              str(changed))
        gb = git(["diff", "live", "--", "GameMod/GuidebotSteering.cs"])
        check("GuidebotSteering.cs diff vs live EMPTY (untouched)",
              gb == "", gb[:200])
        status = git(["status", "--porcelain"]).splitlines()
        untracked = [x[3:] for x in status if x.startswith("?? ")]
        # Verifier itself is untracked pre-commit, tracked after;
        # build/output logs under tools/ are expected untracked.
        extra = [x for x in untracked if "__pycache__" not in x
                 and not (x.startswith("tools/") and x.endswith(".log"))
                 and x != "tools/verify_robotdata_zip_lookup.py"]
        check("untracked = tools/*.log (+ verifier pre-commit) only",
              extra == [], str(untracked))

    print()
    if fails:
        print("RESULT: %d FAIL: %s" % (len(fails), fails))
        return 1
    print("RESULT: ALL PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
