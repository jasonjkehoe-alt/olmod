#!/usr/bin/env python3
"""Verifier for the WHITE STEAM HALVING DLL (Dec 10, 2026).

Runs on DarkCort (dnfile is installed there). Checks the STAGED DLL built
from the white-steam-halving-v3 branch in the isolated worktree
(C:\\Users\\admin\\olmod-white-steam-v3\\GameMod\\bin\\Release\\GameMod.dll)
at the IL level -- measures differently from the fix (not a string-only
check, not a re-read of the source, not the log).

THE check this exists for: the white-steam gate must ASSIGN rate 2.5/s
and cap 7 particles to the bright (white) mine systems -- the second
halving Jason asked for Dec 9/10 -- and must NOT halve again on the
5-second re-scans (assign, never multiply the current value). A gate
that halved per scan would decay the steam to zero over a session.

Census ground truth (measured on disk, NOT taken from the gate header --
the header's old "6 whites" claim was wrong): the .overload census gives
index 4 (white mine_4) count 2, both room 27 (StartSpewerA/B, beside
the pink fog); index 7 (black) 4; index 3 (flame) 4; index 6 (pink fog)
12. Flight 21/22 runtime logs agree: "halved (white): 2",
"doubled: 4", "skipped (flame): 4", "mismatched: 20". There are NO
fire-room whites: the fire-room spewers are the mine_3 flame jets.

Checks (staged mode, default):
  1. MSBuild log: 0 errors (warnings counted DISTINCT by
     file(line,col):code -- MSBuild lists each warning twice, inline
     plus end-of-build summary; 16 pre-existing expected, none in the
     gate file); staged DLL freshly built after the source edit;
     staged != live.
  2. IL (dnfile, real decoder): ScanAndApply + IsAlreadyAtTarget load
     ldc.r4 2.5 and 20.0, never 5.0; IsAlreadyAtTarget loads ldc.i4 7
     and 62, never 15. For the maxParticles cap, set membership is NOT
     enough in ScanAndApply: the method legitimately loads ldc.i4 15
     twice as a newarr length for string.Concat(object[]) in the
     Debug.Log calls (proven by decoding -- both 15s are followed by
     newarr, never by set_maxParticles). So the cap is proven by
     ARGUMENT POSITION: the int loaded immediately before each
     set_maxParticles call is exactly {62 black, 7 white}, and the
     float loaded before each set_rateOverTime call (via the
     MinMaxCurve op_Implicit) is exactly {20.0 black, 2.5 white}.
     Whole BlackSteamDoubleManager class: no ldc.r4 5.0 anywhere.
  3. Black steam intact (20.0 / 62 still loaded); gate fields present.
  4. Log strings (UTF-16LE): new "rate 10 -> 2.5, maxParticles 31 -> 7"
     present; old "rate 10 -> 5, maxParticles 31 -> 15" absent.
  5. No regressions (UTF-16LE): TeleportForward, GuideBot Autopilot,
     laser WpnSuperLaserC / laser1 / "SoundEffect 416-422" present.
  6. Idempotency, code path: no compound assignment (*=, /=, -=, +=) on
     rateOverTime / maxParticles anywhere in the gate file; the white
     branch assigns the constants; instance-ID registry present.
  7. Idempotency, simulation: a Python model of the gate (ClaimSystemId
     + IsAlreadyAtTarget + ScanAndApply classification) over the measured
     30-system census, run for a first scan + two 5 s re-scans, and for
     a chunk-reload scenario (a white system appearing late with a fresh
     instance ID at poc defaults). Whites stay at (2.5, 7), blacks at
     (20, 62), flames/fog untouched, totals never inflate, nothing is
     processed twice. The model is a re-implementation, so it proves the
     LOGIC; the IL checks prove the BUILT DLL carries the same constants.
  8. Census cross-check: the .overload entity census (index 4 == 2,
     7 == 4, 3 == 4, 6 == 12) re-measured from disk.
  9. Diff scope: only GameMod/BlackSteamDouble.cs modified (tracked) and
     this verifier added (untracked, besides the build log).

Control mode (--mode control --dll <live>): runs only the IL + string
checks against the given DLL. Against live DLL 8c246ea5 they must FAIL
exactly the new-value checks (no 2.5, still 5.0/15, old log string) --
proving the verifier would have caught the un-halved state. Exit code
is non-zero in control mode by design; confirm the failing set matches.

Usage:
  python verify_white_steam_halving.py [--mode staged|control] [--dll PATH]
Requires dnfile.
"""
import argparse
import hashlib
import json
import os
import struct
import subprocess
import sys

import dnfile

STAGED = r"C:\Users\admin\olmod-white-steam-v3\GameMod\bin\Release\GameMod.dll"
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
WORKTREE = r"C:\Users\admin\olmod-white-steam-v3"
GATE_SRC = os.path.join(WORKTREE, r"GameMod\BlackSteamDouble.cs")
BUILD_LOG = os.path.join(WORKTREE, r"tools\build-white-steam.log")
OVERLOAD = r"C:\Users\admin\olmod\tools\d3_sp_level01_sp.overload"

fails = []


def check(name, ok, detail=""):
    print("  %-70s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok:
        fails.append(name)


# ---------------------------------------------------------------------------
# IL loading + real decoder (operand walker; same approach as the laser
# fire-sound verifier -- operand bytes can coincidentally equal an opcode,
# so a naive byte scan is not a proof).
# ---------------------------------------------------------------------------

def load_il(path):
    dn = dnfile.dnPE(path)
    md = dn.net.mdtables
    raw = open(path, "rb").read()
    typedefs = {}
    for i, td in enumerate(md.TypeDef.rows, start=1):
        typedefs[i] = (str(td.TypeNamespace), str(td.TypeName))
    typerefs = {}
    for i, tr in enumerate(md.TypeRef.rows, start=1):
        typerefs[i] = (str(tr.TypeNamespace), str(tr.TypeName))
    memberrefs = {}
    for i, mr in enumerate(md.MemberRef.rows, start=1):
        memberrefs[i] = (mr.Class, str(mr.Name))
    methods = {}
    for i, td in enumerate(md.TypeDef.rows, start=1):
        tname = typedefs[i][1]
        for idx in td.MethodList:
            m = idx.row
            mname = str(m.Name)
            off = None
            for s in dn.sections:
                va = s.VirtualAddress
                vsz = max(s.Misc_VirtualSize, s.SizeOfRawData)
                if va <= m.Rva < va + vsz:
                    off = s.PointerToRawData + (m.Rva - va)
                    break
            if off is None:
                continue
            body = raw[off:off + 8192]
            b0 = body[0]
            if (b0 & 0x03) == 0x02:
                code_size = b0 >> 2
                il = body[1:1 + code_size]
            else:
                hdr_size = (body[1] >> 4) * 4
                code_size = struct.unpack_from("<I", body, 4)[0]
                il = body[hdr_size:hdr_size + code_size]
            methods[(tname, mname)] = il
    return dn, md, typedefs, typerefs, memberrefs, methods


_OP1 = {
    0x00: 0, 0x01: 0, 0x02: 0, 0x03: 0, 0x04: 0, 0x05: 0,
    0x06: 0, 0x07: 0, 0x08: 0, 0x09: 0, 0x0A: 0, 0x0B: 0, 0x0C: 0,
    0x0D: 0, 0x0E: 1, 0x0F: 1, 0x10: 1, 0x11: 1, 0x12: 1, 0x13: 1,
    0x14: 0, 0x15: 0, 0x16: 0, 0x17: 0, 0x18: 0, 0x19: 0, 0x1A: 0,
    0x1B: 0, 0x1C: 0, 0x1D: 0, 0x1E: 0, 0x1F: 1, 0x20: 4, 0x21: 8,
    0x22: 4, 0x23: 8, 0x25: 0, 0x26: 0, 0x27: 4, 0x28: 4, 0x29: 4,
    0x2A: 0, 0x2B: 1, 0x2C: 1, 0x2D: 1, 0x2E: 1, 0x2F: 1, 0x30: 1,
    0x31: 1, 0x32: 1, 0x33: 1, 0x34: 1, 0x35: 1, 0x36: 1, 0x37: 1,
    0x38: 4, 0x39: 4, 0x3A: 4, 0x3B: 4, 0x3C: 4, 0x3D: 4, 0x3E: 4,
    0x3F: 4, 0x40: 4, 0x41: 4, 0x42: 4, 0x43: 4, 0x44: 4, 0x45: -1,
    0x46: 0, 0x47: 0, 0x48: 0, 0x49: 0, 0x4A: 0, 0x4B: 0, 0x4C: 0,
    0x4D: 0, 0x4E: 0, 0x4F: 0, 0x50: 0, 0x51: 0, 0x52: 0, 0x53: 0,
    0x54: 0, 0x55: 0, 0x56: 0, 0x57: 0, 0x58: 0, 0x59: 0, 0x5A: 0,
    0x5B: 0, 0x5C: 0, 0x5D: 0, 0x5E: 0, 0x5F: 0, 0x60: 0, 0x61: 0,
    0x62: 0, 0x63: 0, 0x64: 0, 0x65: 0, 0x66: 0, 0x67: 0, 0x68: 0,
    0x69: 0, 0x6A: 0, 0x6B: 0, 0x6C: 0, 0x6D: 0, 0x6E: 0, 0x6F: 4,
    0x70: 4, 0x71: 4, 0x72: 4, 0x73: 4, 0x74: 4, 0x75: 4, 0x76: 0,
    0x79: 4, 0x7A: 0, 0x7B: 4, 0x7C: 4, 0x7D: 4, 0x7E: 4, 0x7F: 4,
    0x80: 4, 0x81: 4, 0x82: 0, 0x83: 0, 0x84: 0, 0x85: 0, 0x86: 0,
    0x87: 0, 0x88: 0, 0x89: 0, 0x8A: 0, 0x8B: 0, 0x8C: 4, 0x8D: 4,
    0x8E: 0, 0x8F: 4, 0x90: 0, 0x91: 0, 0x92: 0, 0x93: 0, 0x94: 0,
    0x95: 0, 0x96: 0, 0x97: 0, 0x98: 0, 0x99: 0, 0x9A: 0, 0x9B: 0,
    0x9C: 0, 0x9D: 0, 0x9E: 0, 0x9F: 0, 0xA0: 0, 0xA1: 0, 0xA2: 0,
    0xA3: 4, 0xA4: 4, 0xA5: 4, 0xB3: 0, 0xB4: 0, 0xB5: 0, 0xB6: 0,
    0xB7: 0, 0xB8: 0, 0xB9: 0, 0xBA: 0, 0xC2: 4, 0xC3: 0, 0xC6: 4,
    0xD0: 4, 0xD1: 0, 0xD2: 0, 0xD3: 0, 0xD4: 0, 0xD5: 0, 0xD6: 0,
    0xD7: 0, 0xD8: 0, 0xD9: 0, 0xDA: 0, 0xDB: 0, 0xDC: 0, 0xDD: 4,
    0xDE: 1, 0xDF: 0, 0xE0: 0,
}
_OP2 = {
    0x00: 0, 0x01: 0, 0x02: 0, 0x03: 0, 0x04: 0, 0x05: 0, 0x06: 4,
    0x07: 4, 0x09: 2, 0x0A: 2, 0x0B: 2, 0x0C: 2, 0x0D: 2, 0x0E: 2,
    0x0F: 0, 0x11: 0, 0x12: 1, 0x13: 0, 0x14: 0, 0x15: 4, 0x16: 4,
    0x17: 0, 0x18: 0, 0x1A: 0, 0x1C: 4, 0x1D: 0, 0x1E: 0,
}


def decode_il(il):
    i = 0
    n = len(il)
    while i < n:
        b = il[i]
        if b == 0xFE:
            if i + 1 >= n:
                raise ValueError("truncated 0xFE prefix at %d" % i)
            b2 = il[i + 1]
            if b2 not in _OP2:
                raise ValueError("unknown 2-byte opcode 0xFE 0x%02x at %d" % (b2, i))
            size = _OP2[b2]
            if i + 2 + size > n:
                raise ValueError("truncated operand for 0xFE 0x%02x at %d" % (b2, i))
            yield (i, 0xFE00 | b2, il[i + 2:i + 2 + size])
            i += 2 + size
            continue
        if b not in _OP1:
            raise ValueError("unknown opcode 0x%02x at %d" % (b, i))
        size = _OP1[b]
        if size == -1:  # switch
            if i + 5 > n:
                raise ValueError("truncated switch at %d" % i)
            cnt = struct.unpack_from("<I", il, i + 1)[0]
            size = 4 + cnt * 4
            if i + 1 + size > n:
                raise ValueError("truncated switch targets at %d" % i)
            yield (i, b, il[i + 1:i + 1 + size])
            i += 1 + size
            continue
        if i + 1 + size > n:
            raise ValueError("truncated operand for opcode 0x%02x at %d" % (b, i))
        yield (i, b, il[i + 1:i + 1 + size])
        i += 1 + size


def ldc_i4_constants(il):
    consts = set()
    for _, op, operand in decode_il(il):
        if op == 0x1F:  # ldc.i4.s
            v = operand[0]
            consts.add(v - 256 if v >= 128 else v)
        elif op == 0x20:  # ldc.i4
            consts.add(struct.unpack("<i", operand)[0])
        elif 0x16 <= op <= 0x1E:  # ldc.i4.0 .. ldc.i4.8
            consts.add(op - 0x16)
        elif op == 0x15:  # ldc.i4.m1
            consts.add(-1)
    return consts


def ldc_r4_constants(il):
    consts = set()
    for _, op, operand in decode_il(il):
        if op == 0x22:  # ldc.r4
            consts.add(struct.unpack("<f", operand)[0])
    return consts


def row_name(rowobj):
    if hasattr(rowobj, "TypeNamespace"):
        ns, name = str(rowobj.TypeNamespace), str(rowobj.TypeName)
        return (ns + "." + name) if ns else name
    if hasattr(rowobj, "Name"):
        return str(rowobj.Name)
    return repr(rowobj)


def make_resolver(typedefs, typerefs, memberrefs):
    def resolve_token(tok):
        if hasattr(tok, "row"):
            return row_name(tok.row)
        if not isinstance(tok, int):
            return repr(tok)
        table = (tok >> 24) & 0xFF
        row = tok & 0xFFFFFF
        if table == 0x01:
            ns, name = typerefs.get(row, ("?", "?"))
            return "TypeRef %s.%s" % (ns, name) if ns else "TypeRef %s" % name
        if table == 0x02:
            ns, name = typedefs.get(row, ("?", "?"))
            return "TypeDef %s.%s" % (ns, name) if ns else "TypeDef %s" % name
        if table == 0x0A:
            cls, name = memberrefs.get(row, (0, "?"))
            return "MemberRef %s::%s" % (resolve_token(cls), name)
        if table == 0x04:
            return "Field row %d" % row
        if table == 0x06:
            return "MethodDef row %d" % row
        return "token 0x%08x" % tok
    return resolve_token


def setter_args(il, resolve, setter_substr, ldc_kind):
    """Constant values passed as the argument to each call whose resolved
    name contains setter_substr. Walks back from the call to the nearest
    ldc: for set_maxParticles the ldc.i4 sits right before the call; for
    set_rateOverTime the ldc.r4 sits before the MinMaxCurve op_Implicit
    call that precedes the setter. Returns the values in call order."""
    args = []
    insns = list(decode_il(il))
    for idx, (off, op, operand) in enumerate(insns):
        if op in (0x28, 0x6F) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            try:
                name = str(resolve(tok))
            except Exception:
                continue
            if setter_substr not in name:
                continue
            for j in range(idx - 1, max(-1, idx - 4), -1):
                _, op2, operand2 = insns[j]
                if ldc_kind == "i4":
                    if op2 == 0x1F:
                        v = operand2[0]
                        args.append(v - 256 if v >= 128 else v)
                        break
                    if op2 == 0x20:
                        args.append(struct.unpack("<i", operand2)[0])
                        break
                    if 0x16 <= op2 <= 0x1E:
                        args.append(op2 - 0x16)
                        break
                    if op2 == 0x15:
                        args.append(-1)
                        break
                else:  # r4
                    if op2 == 0x22:
                        args.append(struct.unpack("<f", operand2)[0])
                        break
    return args


# ---------------------------------------------------------------------------
# Gate model (idempotency simulation). Re-implements the C# decision logic
# -- ClaimSystemId, IsAlreadyAtTarget, ScanAndApply classification -- in
# Python, fed with the MEASURED census (see module docstring). Proves the
# logic; the IL checks prove the built DLL carries the same constants.
# ---------------------------------------------------------------------------

WHITE_RATE, WHITE_CAP = 2.5, 7
BLACK_RATE, BLACK_CAP = 20.0, 62
POC_RATE, POC_CAP = 10.0, 31


def classify(color):
    r, g, b = color
    mx = max(r, g, b)
    mn = min(r, g, b)
    if mx <= 0.2:
        return "dark"
    if mn >= 0.75:
        return "bright"
    if r >= 0.9 and b <= 0.2:
        return "flame"
    return "mismatch"


def already_at_target(kind, rate, cap):
    if kind == "dark" and rate == BLACK_RATE and cap == BLACK_CAP:
        return True
    if kind == "bright" and rate == WHITE_RATE and cap == WHITE_CAP:
        return True
    return False


def make_census():
    # (kind-label, startColor) x count -- from the .overload census and
    # the Flight 21/22 runtime logs (see module docstring).
    systems = []
    for i in range(2):
        systems.append({"id": 100 + i, "color": (0.85, 0.85, 0.85),
                        "rate": POC_RATE, "cap": POC_CAP, "label": "white-start"})
    for i in range(4):
        systems.append({"id": 200 + i, "color": (0.06, 0.06, 0.06),
                        "rate": POC_RATE, "cap": POC_CAP, "label": "black"})
    for i in range(4):
        systems.append({"id": 300 + i, "color": (1.0, 0.6, 0.1),
                        "rate": POC_RATE, "cap": POC_CAP, "label": "flame"})
    for i in range(12):
        systems.append({"id": 400 + i, "color": (1.0, 0.5, 0.5),
                        "rate": POC_RATE, "cap": POC_CAP, "label": "pink-fog"})
    for i in range(8):
        systems.append({"id": 500 + i, "color": (1.0, 0.7, 0.4),
                        "rate": POC_RATE, "cap": POC_CAP, "label": "orange"})
    return systems


def run_scan(systems, processed, totals):
    """One ScanAndApply pass over the visible systems. Returns per-scan deltas."""
    d = {"doubled": 0, "halved": 0, "flame": 0, "mismatch": 0}
    for s in systems:
        if s["id"] in processed:
            continue
        processed.add(s["id"])
        kind = classify(s["color"])
        if kind in ("dark", "bright") and already_at_target(
                kind, s["rate"], s["cap"]):
            continue
        if kind == "dark":
            s["rate"], s["cap"] = BLACK_RATE, BLACK_CAP
            d["doubled"] += 1
            totals["doubled"] += 1
        elif kind == "bright":
            s["rate"], s["cap"] = WHITE_RATE, WHITE_CAP
            d["halved"] += 1
            totals["halved"] += 1
        elif kind == "flame":
            d["flame"] += 1
            totals["flame"] += 1
        else:
            d["mismatch"] += 1
            totals["mismatch"] += 1
    return d


def simulate_idempotency():
    """Returns (ok, detail). Scenario A: first scan + 2 re-scans, same
    instances. Scenario B: a white system arrives late (chunk reload,
    fresh instance ID at poc defaults) and must get exactly 2.5/7."""
    # --- Scenario A ---
    systems = make_census()
    processed = set()
    totals = {"doubled": 0, "halved": 0, "flame": 0, "mismatch": 0}
    d1 = run_scan(systems, processed, totals)
    if (d1["doubled"], d1["halved"], d1["flame"], d1["mismatch"]) != (4, 2, 4, 20):
        return False, "A scan1 deltas %s != (4,2,4,20)" % (d1,)
    d2 = run_scan(systems, processed, totals)
    d3 = run_scan(systems, processed, totals)
    if (d2, d3) != ({"doubled": 0, "halved": 0, "flame": 0, "mismatch": 0},
                    {"doubled": 0, "halved": 0, "flame": 0, "mismatch": 0}):
        return False, "A re-scans changed totals: %s %s" % (d2, d3)
    if totals != {"doubled": 4, "halved": 2, "flame": 4, "mismatch": 20}:
        return False, "A totals drifted: %s" % (totals,)
    for s in systems:
        if s["label"] == "white-start" and (s["rate"], s["cap"]) != (2.5, 7):
            return False, "A white at %s after 3 scans" % ((s["rate"], s["cap"]),)
        if s["label"] == "black" and (s["rate"], s["cap"]) != (20.0, 62):
            return False, "A black at %s after 3 scans" % ((s["rate"], s["cap"]),)
        if s["label"] in ("flame", "pink-fog", "orange") and \
                (s["rate"], s["cap"]) != (10.0, 31):
            return False, "A %s modified to %s" % (s["label"], (s["rate"], s["cap"]))
    # --- Scenario B: late white, fresh instance ID, poc defaults ---
    systems = make_census()
    late_white = {"id": 999, "color": (0.85, 0.85, 0.85),
                  "rate": POC_RATE, "cap": POC_CAP, "label": "white-late"}
    processed = set()
    totals = {"doubled": 0, "halved": 0, "flame": 0, "mismatch": 0}
    visible = [s for s in systems if s["label"] != "white-start"]
    d1 = run_scan(visible, processed, totals)
    if (d1["doubled"], d1["halved"], d1["flame"], d1["mismatch"]) != (4, 0, 4, 20):
        return False, "B scan1 deltas %s != (4,0,4,20)" % (d1,)
    d2 = run_scan([late_white], processed, totals)
    if (d2["halved"], totals["halved"]) != (1, 1):
        return False, "B late white not halved once: %s totals %s" % (d2, totals)
    if (late_white["rate"], late_white["cap"]) != (2.5, 7):
        return False, "B late white at %s, not (2.5, 7)" % (
            (late_white["rate"], late_white["cap"]),)
    d3 = run_scan([late_white], processed, totals)
    if d3 != {"doubled": 0, "halved": 0, "flame": 0, "mismatch": 0}:
        return False, "B re-scan re-processed late white: %s" % (d3,)
    if (late_white["rate"], late_white["cap"]) != (2.5, 7):
        return False, "B late white decayed to %s" % (
            (late_white["rate"], late_white["cap"]),)
    return True, ("A: scan1 (4,2,4,20), rescans silent, whites (2.5,7); "
                  "B: late white -> (2.5,7) once, no decay")


# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------

def git(args, cwd=WORKTREE):
    out = subprocess.run(["git"] + args, cwd=cwd, capture_output=True,
                         text=True)
    return out.stdout.strip()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--mode", choices=["staged", "control"], default="staged")
    ap.add_argument("--dll", default=None)
    args = ap.parse_args()
    dll = args.dll or (STAGED if args.mode == "staged" else LIVE)
    u = lambda s: s.encode("utf-16-le")

    d = open(dll, "rb").read()
    print("%s DLL: %d B  sha256: %s" % (args.mode, len(d),
                                        hashlib.sha256(d).hexdigest()))
    if args.mode == "staged":
        live = open(LIVE, "rb").read()
        print("live DLL:   %d B  sha256: %s" % (len(live),
                                                hashlib.sha256(live).hexdigest()))
        check("staged DLL differs from live DLL (8c246ea5)", d != live)
        check("staged DLL size == live DLL size (2,159,616 B)",
              len(d) == len(live) == 2159616, "staged=%d live=%d" % (len(d), len(live)))

        print("== build log ==")
        log = open(BUILD_LOG, encoding="utf-8", errors="replace").read()
        n_err = log.count(" error ")
        # MSBuild lists each warning twice (inline + end-of-build
        # summary), so a raw substring count double-counts: 32
        # occurrences for 16 warnings on the v3 base (the original
        # base's log listed each once, hence 16). Count DISTINCT
        # warnings by file(line,col):code instead -- proven on disk:
        # the distinct set is exactly the 16 pre-existing warnings,
        # identical to the original build's log, none in the gate file.
        import re
        warn_keys = sorted(set(m.group(0) for m in re.finditer(
            r"[A-Za-z0-9_]+\.cs\(\d+,\d+\): warning CS\d+", log)))
        n_warn = len(warn_keys)
        check("MSBuild Rebuild: 0 errors", n_err == 0, "errors=%d" % n_err)
        check("MSBuild warnings == 16 pre-existing (distinct), none in BlackSteamDouble.cs",
              n_warn == 16 and not any("BlackSteamDouble" in k
                                       for k in warn_keys),
              "warnings=%d: %s" % (n_warn, warn_keys))
        import os.path
        check("staged DLL newer than edited source",
              os.path.getmtime(dll) > os.path.getmtime(GATE_SRC),
              "dll=%s src=%s" % (os.path.getmtime(dll), os.path.getmtime(GATE_SRC)))

    print("== IL (dnfile, real decoder) ==")
    dn, md, typedefs, typerefs, memberrefs, methods = load_il(dll)
    mgr = {name: il for (t, name), il in methods.items()
           if t == "BlackSteamDoubleManager"}
    check("BlackSteamDoubleManager methods found in IL", len(mgr) >= 6,
          "found=%d: %s" % (len(mgr), sorted(mgr)))
    scan = mgr.get("ScanAndApply")
    check("ScanAndApply found in IL", scan is not None)
    isat = mgr.get("IsAlreadyAtTarget")
    check("IsAlreadyAtTarget found in IL", isat is not None)

    for mname, il in (("ScanAndApply", scan), ("IsAlreadyAtTarget", isat)):
        if il is None:
            continue
        r4 = ldc_r4_constants(il)
        i4 = ldc_i4_constants(il)
        check("%s loads ldc.r4 2.5 (new white rate)" % mname, 2.5 in r4,
              "r4=%s" % sorted(r4))
        check("%s loads ldc.r4 20.0 (black rate intact)" % mname, 20.0 in r4,
              "r4=%s" % sorted(r4))
        check("%s loads NO ldc.r4 5.0 (old white rate gone)" % mname, 5.0 not in r4,
              "r4=%s" % sorted(r4))
        check("%s loads ldc.i4 7 (new white cap)" % mname, 7 in i4,
              "i4=%s" % sorted(i4))
        check("%s loads ldc.i4 62 (black cap intact)" % mname, 62 in i4,
              "i4=%s" % sorted(i4))
        if mname == "IsAlreadyAtTarget":
            # Set membership is valid here only: no string concat, so no
            # newarr lengths pollute the set (i4 == [0, 1, 7, 62]).
            check("%s loads NO ldc.i4 15 (old white cap gone)" % mname,
                  15 not in i4, "i4=%s" % sorted(i4))

    # Argument-position proof for the cap/rate (see module docstring:
    # ldc.i4 15 legitimately appears as a newarr length in ScanAndApply,
    # so set membership cannot prove the old cap is gone there).
    resolve = make_resolver(typedefs, typerefs, memberrefs)
    scan_caps = setter_args(scan, resolve, "set_maxParticles", "i4") \
        if scan is not None else []
    check("ScanAndApply set_maxParticles args == [62 black, 7 white]",
          sorted(scan_caps) == [7, 62], "args=%s" % scan_caps)
    scan_rates = setter_args(scan, resolve, "set_rateOverTime", "r4") \
        if scan is not None else []
    check("ScanAndApply set_rateOverTime args == [2.5 white, 20.0 black]",
          sorted(scan_rates) == [2.5, 20.0], "args=%s" % scan_rates)
    all_caps, all_rates = [], []
    for name, il in mgr.items():
        all_caps += setter_args(il, resolve, "set_maxParticles", "i4")
        all_rates += setter_args(il, resolve, "set_rateOverTime", "r4")
    check("whole BlackSteamDoubleManager set_maxParticles args == {7, 62}",
          sorted(all_caps) == [7, 62], "args=%s" % sorted(all_caps))
    check("whole BlackSteamDoubleManager set_rateOverTime args == {2.5, 20.0}",
          sorted(all_rates) == [2.5, 20.0], "args=%s" % sorted(all_rates))

    all_r4, all_i4 = set(), set()
    for name, il in mgr.items():
        all_r4 |= ldc_r4_constants(il)
        all_i4 |= ldc_i4_constants(il)
    check("whole BlackSteamDoubleManager loads NO ldc.r4 5.0", 5.0 not in all_r4,
          "r4=%s" % sorted(all_r4))
    check("whole BlackSteamDoubleManager loads ldc.r4 20.0 (black)",
          20.0 in all_r4, "r4=%s" % sorted(all_r4))
    check("whole BlackSteamDoubleManager loads ldc.i4 62 (black)",
          62 in all_i4, "i4=%s" % sorted(all_i4))

    fields = []
    for td in md.TypeDef.rows:
        if str(td.TypeName) == "BlackSteamDoubleManager":
            fields = [str(f.row.Name) for f in td.FieldList]
    check("field kWhiteNewRate present", "kWhiteNewRate" in fields, str(fields))
    check("field kWhiteNewMaxParticles present",
          "kWhiteNewMaxParticles" in fields, str(fields))
    check("field kNewRate present (black intact)", "kNewRate" in fields, str(fields))
    check("field kNewMaxParticles present (black intact)",
          "kNewMaxParticles" in fields, str(fields))

    print("== strings (UTF-16LE) ==")
    check("new log string present: rate 10 -> 2.5, maxParticles 31 -> 7",
          u("rate 10 -> 2.5, maxParticles 31 -> 7") in d)
    check("old log string absent: rate 10 -> 5, maxParticles 31 -> 15",
          u("rate 10 -> 5, maxParticles 31 -> 15") not in d)
    check("TeleportForward present (GuideBot safety net untouched)",
          u("TeleportForward") in d or b"TeleportForward" in d)
    check("GuideBot Autopilot marker present",
          u("[GuidebotAutopilot]") in d or u("ENGAGED funnel") in d)
    check("laser WpnSuperLaserC present", u("WpnSuperLaserC") in d)
    check("laser laser1 present", u("laser1") in d)
    check("laser SoundEffect 416-422 marker present",
          u("SoundEffect 416-422") in d)

    if args.mode == "staged":
        print("== idempotency, code path (gate source) ==")
        src = open(GATE_SRC, encoding="utf-8", errors="replace").read()
        import re
        bad = re.findall(r"(rateOverTime|maxParticles)\s*[*\/+-]=", src)
        check("no compound assignment on rateOverTime/maxParticles",
              not bad, "found=%s" % bad)
        check("white branch assigns kWhiteNewRate",
              "emission.rateOverTime = kWhiteNewRate;" in src)
        check("white branch assigns kWhiteNewMaxParticles",
              "mainModule.maxParticles = kWhiteNewMaxParticles;" in src)
        check("instance-ID registry present (s_processedIds / ClaimSystemId)",
              "s_processedIds" in src and "ClaimSystemId" in src)
        check("IsAlreadyAtTarget second idempotency layer present",
              "IsAlreadyAtTarget(isDark, isBright," in src)

        print("== idempotency, simulation (measured 30-system census) ==")
        ok, detail = simulate_idempotency()
        check("two re-scans + chunk reload: values stable, no decay", ok, detail)

        print("== census cross-check (.overload, re-measured) ==")
        ov = json.load(open(OVERLOAD, encoding="utf-8"))
        from collections import Counter
        idx = Counter(str(v.get("properties", {}).get("index"))
                      for v in ov["entities"].values()
                      if v.get("sub_type") == "N0000_MINE")
        check(".overload census: index 4 (white) == 2", idx.get("4") == 2,
              "index4=%s" % idx.get("4"))
        check(".overload census: index 7 (black) == 4", idx.get("7") == 4,
              "index7=%s" % idx.get("7"))
        check(".overload census: index 3 (flame) == 4", idx.get("3") == 4,
              "index3=%s" % idx.get("3"))
        check(".overload census: index 6 (pink fog) == 12", idx.get("6") == 12,
              "index6=%s" % idx.get("6"))

        print("== diff scope (worktree vs HEAD 5156916) ==")
        modified = [x.replace("\\", "/") for x in
                    git(["diff", "--name-only"]).splitlines() if x]
        status = git(["status", "--porcelain"]).splitlines()
        untracked = [x[3:].replace("\\", "/") for x in status
                     if x.startswith("?? ")]
        check("only GameMod/BlackSteamDouble.cs modified (tracked)",
              modified == ["GameMod/BlackSteamDouble.cs"], str(modified))
        check("only this verifier added (untracked, besides build log)",
              [x for x in untracked
               if not x.endswith(".log") and "__pycache__" not in x] ==
              ["tools/verify_white_steam_halving.py"], str(untracked))

    print()
    if fails:
        print("RESULT: %d FAIL: %s" % (len(fails), fails))
        return 1
    print("RESULT: ALL PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
