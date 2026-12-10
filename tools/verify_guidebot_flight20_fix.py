#!/usr/bin/env python3
"""GuideBot Flight 20 fix verifier, part B (DarkCort): source checks +
dnfile IL checks on the staged DLL + live-.sp cross-check.

Run: C:\\Python314\\python.exe D:\\temp\\verify_guidebot_flight20_fix.py
Requires dnfile (already installed for C:\\Python314).

Checks:
  S1  gate condition in source is `apPosSeg >= 0 && IsOutdoorTerrainCube(apPosSeg)`
  S2  no `apPosSeg < 0` engagement path in source (only the initializer `= -1`)
  S3  IsOutdoorTerrainCube + ComputeOutdoorTerrainSegs defined; HashSet cache
  S4  release check unchanged in source (posSeg >= 0 && !IsTerrainCube, before gate)
  S5  ClearAutopilot nulls the outdoor set
  S6  git diff confined to GuidebotSteering.cs (LaserLookSound.cs,
      GuidebotStuckReturn.cs untouched)
  I1  staged DLL: PrefixInner calls IsOutdoorTerrainCube in the gate
  I2  staged DLL: NO IsTerrainCube call between the gate's
      FindSegmentContainingWorldPosition and TryEngageAutopilot
  I3  staged DLL: every conditional branch in the gate window targets
      PAST the TryEngageAutopilot call (the < 0 test SKIPS engagement,
      it cannot enter it) -- the old blt-into-engage pattern is gone
  I4  staged DLL: release check order (FSCWP, IsTerrainCube,
      ReleaseAutopilot) precedes the gate in PrefixInner
  I5  staged DLL: StartLevelPatch.Postfix calls ClearBNodeChain +
      ClearRunState; ClearBNodeChain calls ClearAutopilot
  I6  staged DLL: TeleportForward present; UTF-16LE strings present
      (ENGAGED/RELEASED funnel, "outdoor terrain segs: ",
      StartLevel reset-failed string)
  I7  staged DLL: IsOutdoorTerrainCube + ComputeOutdoorTerrainSegs
      methods exist in metadata
  X1  live .sp cross-check: seg 213/1041/1257 sizes + IsTerrainCube
      match the .overload; 1041 overlap 417.1 m^3 from .sp AABBs;
      .sp-based outdoor classification agrees on key segments

Exit 0 iff every check passes.
"""
import json
import math
import os
import struct
import subprocess
import sys

import dnfile

REPO = r"C:\Users\admin\olmod"
SRC = REPO + r"\GameMod\GuidebotSteering.cs"
DLL = REPO + r"\GameMod\bin\Release\GameMod.dll"
SP = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
BN = r"D:\temp\d3_sp_level01-bnodes.json"

fails = []


def check(name, cond, detail=""):
    print(f"  [{'PASS' if cond else 'FAIL'}] {name} {detail}")
    if not cond:
        fails.append(name)


# ---------------- source checks ----------------
print("== source checks ==")
src = open(SRC, "r", encoding="utf-8-sig").read()
check("S1 gate is `apPosSeg >= 0 && IsOutdoorTerrainCube(apPosSeg)`",
      "if (apPosSeg >= 0 && IsOutdoorTerrainCube(apPosSeg))" in src)
# S2: no `apPosSeg < 0` in CODE (strip // comments first -- the new
# gate comment legitimately discusses the old `< 0` branch in prose).
import re as _re
_src_code = "\n".join(_re.sub(r"//.*", "", ln) for ln in src.split("\n"))
check("S2 no `apPosSeg < 0` engagement path in code (comments stripped)",
      "apPosSeg < 0" not in _src_code,
      "(the string appears only in the gate comment prose)")
check("S3 IsOutdoorTerrainCube + ComputeOutdoorTerrainSegs defined",
      "internal static bool IsOutdoorTerrainCube(int seg)" in src and
      "static HashSet<int> ComputeOutdoorTerrainSegs(" in src and
      "private static HashSet<int> s_apOutdoorTerrainSegs;" in src)
check("S4 release check unchanged (posSeg >= 0 && !IsTerrainCube, ReleaseAutopilot)",
      "posSeg >= 0 && !IsTerrainCube(posSeg))" in src and
      src.index("ReleaseAutopilot(__instance);") < src.index("IsOutdoorTerrainCube(apPosSeg))"))
check("S5 ClearAutopilot nulls the outdoor set",
      "s_apOutdoorTerrainSegs = null;" in src and
      "s_apOutdoorTerrainLevel = null;" in src)
diffstat = subprocess.run(["git", "diff", "--name-only"], cwd=REPO,
                          capture_output=True, text=True).stdout
check("S6 git diff confined to GuidebotSteering.cs",
      diffstat.strip() == "GameMod/GuidebotSteering.cs",
      f"changed={diffstat.strip()!r}")
check("S6b LaserLookSound.cs untouched",
      "LaserLookSound" not in diffstat)
check("S6c GuidebotStuckReturn.cs untouched",
      "GuidebotStuckReturn" not in diffstat)

# ---------------- dnfile IL ----------------
print("\n== IL checks (staged DLL) ==")
dn = dnfile.dnPE(DLL)
md = dn.net.mdtables
raw = open(DLL, "rb").read()

typedefs = {}
for i, td in enumerate(md.TypeDef.rows, start=1):
    typedefs[i] = (str(td.TypeNamespace), str(td.TypeName))
memberrefs = {}
for i, mr in enumerate(md.MemberRef.rows, start=1):
    memberrefs[i] = (mr.Class, str(mr.Name))


def method_name_from_row(row):
    if 1 <= row <= len(md.MethodDef.rows):
        return str(md.MethodDef.rows[row - 1].Name)
    return None


methods = {}
for i, td in enumerate(md.TypeDef.rows, start=1):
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
        methods[(i, mname)] = il


def calls_named(il, want):
    """(offset, op, name) for calls to methods in `want`, in IL order."""
    out = []
    for op, opcode in (("call", 0x28), ("callvirt", 0x6F)):
        i = 0
        while i + 5 <= len(il):
            if il[i] == opcode:
                tok = struct.unpack_from("<I", il, i + 1)[0]
                table = (tok >> 24) & 0xFF
                row = tok & 0xFFFFFF
                nm = None
                if table == 0x06:
                    nm = method_name_from_row(row)
                elif table == 0x0A:
                    nm = memberrefs.get(row, (0, "?"))[1]
                if nm in want:
                    out.append((i, op, nm))
                i += 5
            else:
                i += 1
    out.sort()
    return out


# find PrefixInner
prefix_il = None
prefix_type = None
for (trow, mname), il in methods.items():
    if mname == "PrefixInner" and "GuidebotSteering" in typedefs[trow][1]:
        prefix_il = il
        prefix_type = typedefs[trow]
        break
check("I0 PrefixInner found in staged DLL", prefix_il is not None,
      f"type={prefix_type} IL={len(prefix_il) if prefix_il else 0} bytes")

WANT = {"FindSegmentContainingWorldPosition", "IsTerrainCube",
        "IsOutdoorTerrainCube", "TryEngageAutopilot", "ReleaseAutopilot"}
calls = calls_named(prefix_il, WANT)
print(f"  PrefixInner calls (in IL order): {calls}")
fscwp = [c for c in calls if c[2] == "FindSegmentContainingWorldPosition"]
tc = [c for c in calls if c[2] == "IsTerrainCube"]
otc = [c for c in calls if c[2] == "IsOutdoorTerrainCube"]
eng = [c for c in calls if c[2] == "TryEngageAutopilot"]
rel = [c for c in calls if c[2] == "ReleaseAutopilot"]
check("I1 IsOutdoorTerrainCube called in PrefixInner", len(otc) == 1,
      f"calls={otc}")
check("I2 no IsTerrainCube between gate FSCWP and TryEngageAutopilot",
      len(fscwp) >= 2 and len(eng) == 1 and
      not [c for c in tc if fscwp[1][0] < c[0] < eng[0][0]],
      f"fscwp={fscwp} tc={tc} eng={eng}")
# release check precedes the gate
check("I4 release check (FSCWP, IsTerrainCube, ReleaseAutopilot) precedes gate",
      len(fscwp) >= 2 and len(tc) >= 1 and len(rel) >= 1 and
      fscwp[0][0] < tc[0][0] < rel[0][0] < fscwp[1][0] < otc[0][0] < eng[0][0],
      f"order fscwp0={fscwp[0][0]} tc0={tc[0][0]} rel={rel[0][0]} "
      f"fscwp1={fscwp[1][0]} otc={otc[0][0]} eng={eng[0][0]}")

# I3: branch targets in the gate window.
# Window: end of 2nd FSCWP call (offset+5) to start of IsOutdoorTerrainCube
# call. Short branches: opcode + 1 signed byte, target = next_instr + byte.
# Long branches: opcode + 4-byte int32, target = next_instr + int32.
SHORT_BR = {0x2B: "br.s", 0x2C: "brfalse.s", 0x2D: "brtrue.s", 0x2E: "beq.s",
            0x2F: "bge.s", 0x30: "bgt.s", 0x31: "ble.s", 0x32: "blt.s",
            0x33: "bne.un.s", 0x34: "bge.un.s", 0x35: "bgt.un.s",
            0x36: "ble.un.s", 0x37: "blt.un.s"}
LONG_BR = {0x38: "br", 0x39: "brfalse", 0x3A: "brtrue", 0x3B: "beq",
           0x3C: "bge", 0x3D: "bgt", 0x3E: "ble", 0x3F: "blt",
           0x40: "bne.un", 0x41: "bge.un", 0x42: "bgt.un",
           0x43: "ble.un", 0x44: "blt.un"}
eng_off = eng[0][0]
win_start = fscwp[1][0] + 5
win_end = otc[0][0]
branches = []
i = win_start
while i < win_end:
    b = prefix_il[i]
    if b in SHORT_BR:
        tgt = i + 2 + struct.unpack_from("<b", prefix_il, i + 1)[0]
        branches.append((i, SHORT_BR[b], tgt))
        i += 2
    elif b in LONG_BR:
        tgt = i + 5 + struct.unpack_from("<i", prefix_il, i + 1)[0]
        branches.append((i, LONG_BR[b], tgt))
        i += 5
    else:
        i += 1
print(f"  gate-window branches (offsets {win_start}..{win_end}): {branches}")
check("I3a gate window has a conditional branch (the >= 0 short-circuit)",
      len(branches) >= 1)
check("I3b every gate-window branch targets PAST TryEngageAutopilot "
      "(< 0 SKIPS engagement; old blt-into-engage pattern gone)",
      all(t > eng_off for (_, _, t) in branches),
      f"engage_call_off={eng_off}")
# brfalse.s right after the IsOutdoorTerrainCube call must also skip past engage
after = otc[0][0] + 5
b = prefix_il[after]
ok_after = False
if b in SHORT_BR:
    tgt = after + 2 + struct.unpack_from("<b", prefix_il, after + 1)[0]
    ok_after = tgt > eng_off
    print(f"  branch after IsOutdoorTerrainCube call: {SHORT_BR[b]} -> {tgt}")
elif b in LONG_BR:
    tgt = after + 5 + struct.unpack_from("<i", prefix_il, after + 1)[0]
    ok_after = tgt > eng_off
    print(f"  branch after IsOutdoorTerrainCube call: {LONG_BR[b]} -> {tgt}")
else:
    print(f"  byte after IsOutdoorTerrainCube call: 0x{b:02X} (not a branch opcode)")
check("I3c branch after IsOutdoorTerrainCube call skips past engagement",
      ok_after)

# I5: StartLevel hook
postfix_il = None
for (trow, mname), il in methods.items():
    if mname == "Postfix" and "StartLevelPatch" in typedefs[trow][1]:
        postfix_il = il
        break
check("I5a StartLevelPatch.Postfix found", postfix_il is not None)
if postfix_il is not None:
    ph = calls_named(postfix_il, {"ClearBNodeChain", "ClearRunState"})
    print(f"  StartLevelPatch.Postfix calls: {ph}")
    check("I5b Postfix calls ClearBNodeChain + ClearRunState",
          {"ClearBNodeChain", "ClearRunState"} <= {c[2] for c in ph})
clear_chain_il = None
for (trow, mname), il in methods.items():
    if mname == "ClearBNodeChain":
        clear_chain_il = il
        break
check("I5c ClearBNodeChain calls ClearAutopilot",
      clear_chain_il is not None and
      any(c[2] == "ClearAutopilot" for c in calls_named(clear_chain_il, {"ClearAutopilot"})))

# I6: TeleportForward + strings
tp = [k for k in methods if k[1] == "TeleportForward"]
check("I6a TeleportForward present", len(tp) >= 1, f"methods={tp}")
for s in ("[GuidebotAutopilot] ENGAGED funnel ",
          "[GuidebotAutopilot] RELEASED funnel ",
          "[GuidebotAutopilot] outdoor terrain segs: ",
          "[GuidebotSteering] StartLevel reset failed: "):
    check(f"I6b UTF-16LE string present: {s[:40]!r}", s.encode("utf-16-le") in raw)

# I7: new methods exist in metadata
names = {m for (_, m) in methods}
check("I7a IsOutdoorTerrainCube in DLL metadata", "IsOutdoorTerrainCube" in names)
check("I7b ComputeOutdoorTerrainSegs in DLL metadata",
      "ComputeOutdoorTerrainSegs" in names)

# ---------------- .sp cross-check ----------------
print("\n== live .sp cross-check ==")
sys.path.insert(0, r"D:\temp")
import sp_parser

m, v, lt, cmds = sp_parser._sp_read_all_commands(SP)
print(f"  .sp commands: {len(cmds)}")


def v3(b):
    return struct.unpack("<3f", b)


def find_seg_arrays(obj, path=""):
    out = []
    if isinstance(obj, list):
        if obj and all(isinstance(e, list) and len(e) == 14 for e in obj):
            try:
                if all(isinstance(e[1], bytes) and len(e[1]) == 12 and
                       isinstance(e[2], bytes) and len(e[2]) == 12 and
                       isinstance(e[3], bytes) and len(e[3]) == 12 for e in obj):
                    out.append((path, obj))
            except Exception:
                pass
        for i, e in enumerate(obj):
            out.extend(find_seg_arrays(e, f"{path}[{i}]"))
    elif isinstance(obj, tuple):
        for i, e in enumerate(obj):
            out.extend(find_seg_arrays(e, f"{path}({i})"))
    return out


found = []
for ci, c in enumerate(cmds):
    found.extend([(ci, p, arr) for (p, arr) in find_seg_arrays(c)])
ci, p, arr = max(found, key=lambda t: len(t[2]))
print(f"  segment array: cmd {ci}, {len(arr)} segments")
sp_aabb = {}
for sid, e in enumerate(arr):
    b, c = v3(e[2]), v3(e[3])
    mn = tuple(min(b[i], c[i]) for i in range(3))
    mx = tuple(max(b[i], c[i]) for i in range(3))
    sp_aabb[sid] = (mn, mx)


def sp_size(sid):
    mn, mx = sp_aabb[sid]
    return tuple(mx[i] - mn[i] for i in range(3))


def sp_is_tc(sid):
    sz = sp_size(sid)
    return 15 <= sz[0] <= 17 and 7 <= sz[1] <= 9 and 15 <= sz[2] <= 17


# expected from the .overload (diagnosis §1, re-verified by part A)
exp = {213: (4.00, 3.00, 34.69), 1041: (16.00, 8.00, 16.00),
       1257: (16.00, 8.00, 16.00)}
for sid, esz in exp.items():
    sz = sp_size(sid)
    ok = all(abs(sz[i] - esz[i]) < 0.05 for i in range(3))
    print(f"  seg {sid}: .sp size=({sz[0]:.2f},{sz[1]:.2f},{sz[2]:.2f}) "
          f"IsTerrainCube={sp_is_tc(sid)}")
    check(f"X1a seg {sid} .sp size matches .overload", ok)
check("X1b seg 213 IsTerrainCube=False from .sp", sp_is_tc(213) is False)
check("X1c seg 1041 IsTerrainCube=True from .sp", sp_is_tc(1041) is True)
check("X1d seg 1257 IsTerrainCube=True from .sp", sp_is_tc(1257) is True)


def sp_overlap(bb1, bb2):
    ox = min(bb1[1][0], bb2[1][0]) - max(bb1[0][0], bb2[0][0])
    if ox <= 0:
        return 0.0
    oy = min(bb1[1][1], bb2[1][1]) - max(bb1[0][1], bb2[0][1])
    if oy <= 0:
        return 0.0
    oz = min(bb1[1][2], bb2[1][2]) - max(bb1[0][2], bb2[0][2])
    if oz <= 0:
        return 0.0
    return ox * oy * oz


# 1041 overlap from .sp AABBs (indoor = non-terrain-sized)
mx1041 = 0.0
for j, bb in sp_aabb.items():
    if j == 1041 or sp_is_tc(j):
        continue
    v = sp_overlap(sp_aabb[1041], bb)
    if v > mx1041:
        mx1041 = v
print(f"  seg 1041 max indoor overlap from .sp: {mx1041:.1f} m^3 (expect 417.1)")
check("X1e seg 1041 overlap ~417 m^3 from .sp", abs(mx1041 - 417.1) < 1.0)
mx1257 = 0.0
for j, bb in sp_aabb.items():
    if j == 1257 or sp_is_tc(j):
        continue
    v = sp_overlap(sp_aabb[1257], bb)
    if v > mx1257:
        mx1257 = v
print(f"  seg 1257 max indoor overlap from .sp: {mx1257:.1f} m^3 (expect 0)")
check("X1f seg 1257 overlap 0 from .sp", mx1257 == 0.0)

# full .sp-based outdoor classification (bnodes JSON uploaded to D:\temp)
bn = json.load(open(BN))
outdoor_rooms = {h["outdoor"]["room"] for h in bn["handoffs"]}
ob = []
for r in outdoor_rooms:
    for nd in bn["slots"].get(str(r), []):
        ob.append(tuple(nd["pos"]))


def sp_contains(p, bb):
    return (bb[0][0] <= p[0] <= bb[1][0] and bb[0][1] <= p[1] <= bb[1][1] and
            bb[0][2] <= p[2] <= bb[1][2])


sp_outdoor = set()
for sid in sp_aabb:
    if not sp_is_tc(sid):
        continue
    bb = sp_aabb[sid]
    if any(sp_contains(p, bb) for p in ob):
        sp_outdoor.add(sid)
        continue
    mx = 0.0
    for j, bb2 in sp_aabb.items():
        if j == sid or sp_is_tc(j):
            continue
        v = sp_overlap(bb, bb2)
        if v > mx:
            mx = v
    if mx <= 1.0:
        sp_outdoor.add(sid)
print(f"  .sp-based outdoor set: {len(sp_outdoor)} of "
      f"{sum(1 for s in sp_aabb if sp_is_tc(s))} terrain cubes")
check("X1g .sp: seg 213 INDOOR", 213 not in sp_outdoor)
check("X1h .sp: seg 1041 INDOOR", 1041 not in sp_outdoor)
check("X1i .sp: seg 1257 OUTDOOR", 1257 in sp_outdoor)
route = [1257, 1315, 1375, 1305, 1301, 1295, 1354, 1415]
check("X1j .sp: flown-route cubes all OUTDOOR",
      all(s in sp_outdoor for s in route), f"route={route}")

# .sp ground truth: terrain cubes containing a room-103 bnode (by .sp
# index -- the runtime's numbering, which diverges from the .overload
# for at least 5 segments). All must be in the .sp outdoor set (FN 0).
gt_sp = set()
for sid, bb in sp_aabb.items():
    if sp_is_tc(sid) and any(sp_contains(p, bb) for p in ob):
        gt_sp.add(sid)
print(f"  .sp ground-truth cubes (contain room-103 bnode): {len(gt_sp)}")
fn_sp = [s for s in gt_sp if s not in sp_outdoor]
print(f"  .sp ground-truth FN: {len(fn_sp)} {sorted(fn_sp)}")
check("X1k .sp ground truth FN 0 (16 cubes)", len(fn_sp) == 0,
      f"gt={sorted(gt_sp)}")

# ---------------- control check: the OLD gate on the live DLL ----------------
print("\n== control check: old gate on the LIVE DLL (fdf61f24, laser fix) ==")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
dn_live = dnfile.dnPE(LIVE_DLL)
md_live = dn_live.net.mdtables
raw_live = open(LIVE_DLL, "rb").read()
memberrefs_live = {}
for i, mr in enumerate(md_live.MemberRef.rows, start=1):
    memberrefs_live[i] = (mr.Class, str(mr.Name))


def live_method_name_from_row(row):
    if 1 <= row <= len(md_live.MethodDef.rows):
        return str(md_live.MethodDef.rows[row - 1].Name)
    return None


def live_calls_named(il, want):
    out = []
    for op, opcode in (("call", 0x28), ("callvirt", 0x6F)):
        i = 0
        while i + 5 <= len(il):
            if il[i] == opcode:
                tok = struct.unpack_from("<I", il, i + 1)[0]
                table = (tok >> 24) & 0xFF
                row = tok & 0xFFFFFF
                nm = None
                if table == 0x06:
                    nm = live_method_name_from_row(row)
                elif table == 0x0A:
                    nm = memberrefs_live.get(row, (0, "?"))[1]
                if nm in want:
                    out.append((i, op, nm))
                i += 5
            else:
                i += 1
    out.sort()
    return out
live_methods = {}
for i, td in enumerate(md_live.TypeDef.rows, start=1):
    for idx in td.MethodList:
        m = idx.row
        mname = str(m.Name)
        off = None
        for s in dn_live.sections:
            va = s.VirtualAddress
            vsz = max(s.Misc_VirtualSize, s.SizeOfRawData)
            if va <= m.Rva < va + vsz:
                off = s.PointerToRawData + (m.Rva - va)
                break
        if off is None:
            continue
        body = raw_live[off:off + 8192]
        b0 = body[0]
        if (b0 & 0x03) == 0x02:
            code_size = b0 >> 2
            il = body[1:1 + code_size]
        else:
            hdr_size = (body[1] >> 4) * 4
            code_size = struct.unpack_from("<I", body, 4)[0]
            il = body[hdr_size:hdr_size + code_size]
        live_methods[(i, mname)] = il
live_prefix = None
for (trow, mname), il in live_methods.items():
    if mname == "PrefixInner" and "GuidebotSteering" in str(
            md_live.TypeDef.rows[trow - 1].TypeName):
        live_prefix = il
        break
check("C1 live DLL PrefixInner found", live_prefix is not None)
if live_prefix is not None:
    live_calls = live_calls_named(live_prefix, WANT)
    print(f"  live PrefixInner calls: {live_calls}")
    live_fscwp = [c for c in live_calls if c[2] == "FindSegmentContainingWorldPosition"]
    live_tc = [c for c in live_calls if c[2] == "IsTerrainCube"]
    live_eng = [c for c in live_calls if c[2] == "TryEngageAutopilot"]
    live_otc = [c for c in live_calls if c[2] == "IsOutdoorTerrainCube"]
    check("C2 live DLL gate still calls IsTerrainCube (old gate)",
          len(live_tc) >= 2 and len(live_otc) == 0,
          f"tc={live_tc} otc={live_otc}")
    # old blt.s target: must be AT/BEFORE the engage call (jumps INTO engage)
    win_start = live_fscwp[1][0] + 5
    win_end = live_tc[1][0]
    old_branches = []
    i = win_start
    while i < win_end:
        b = live_prefix[i]
        if b in SHORT_BR:
            tgt = i + 2 + struct.unpack_from("<b", live_prefix, i + 1)[0]
            old_branches.append((i, SHORT_BR[b], tgt))
            i += 2
        elif b in LONG_BR:
            tgt = i + 5 + struct.unpack_from("<i", live_prefix, i + 1)[0]
            old_branches.append((i, LONG_BR[b], tgt))
            i += 5
        else:
            i += 1
    print(f"  live gate-window branches: {old_branches} "
          f"(engage call at {live_eng[0][0]})")
    check("C3 live DLL blt.s targets the engage block (old < 0 opens the gate)",
          len(old_branches) >= 1 and
          any(t <= live_eng[0][0] for (_, _, t) in old_branches),
          "-- control proves the verifier distinguishes old from new")

print()
if fails:
    print(f"RESULT: FAIL ({len(fails)} failed: {fails})")
    sys.exit(1)
print("RESULT: ALL CHECKS PASS")
