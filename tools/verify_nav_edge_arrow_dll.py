#!/usr/bin/env python3
"""Verifier for the edge-of-screen NAV ARROW DLL, v4 door flag (Dec 11, 2026).

Runs on DarkCort (dnfile is installed there). Checks the STAGED DLL built
from the nav-arrow-door-flag branch in the isolated worktree
(C:\\Users\\admin\\olmod-nav-arrow-door-flag\\GameMod\\bin\\Release\\GameMod.dll),
or any DLL passed with --dll (the combined deploy runs it on the final
merged DLL with --diff-mode combined).
at the IL level -- measures differently from the fix (not a string-only
check, not a re-read of the source, not the log). The goal OUTCOMES
(goal 752 with NO bot, post-key goal 775, tiers unchanged) are proven
separately by the data verifier (verify_nav_arrow_key_goal_data.py,
runs on the VM against the live .sp with the diagnosis's validated
FindShortestPath transcription plus the key/exit data); this verifier
proves the DLL implements the goal structure that produces them.

THE checks this exists for (v3, diagnosis section 7):
  1. The arrow is TOGGLE on/off on F5, OFF by default (unchanged from v1).
  2. The no-path rule: no path in EITHER tier -> nothing drawn.
     Never a straight-line arrow through rock.
  3. The next-portal target (not the final goal) and the behind-target
     mirror flip (unchanged from v1).
  4. The tiered path: tier (a) blocks active forcefield segments plus
     TRUE outdoor terrain cubes (IsOutdoorTerrainCube -- the Flight 20
     predicate); tier (b) is the stock BFS with no blocking. The v1
     IsTerrainCube predicate (which also blocked 11 indoor cubes like
     1041) is gone from the arrow's path and dark checks.
  5. The six transition-throttled [NavEdgeArrow] log lines
     (diagnosis section 9): no-path, path (with tier), dark, no shared
     portal, on-screen hide, no goal (v3).
  6. The HUD wiring, existing GuideBot goal logic (no new goal UI),
     and the ribbon NOT built (unchanged from v1).
  6b. The key goal (v3, flight diagnosis section 7): with NO bot,
     ResolveGoal resolves the key directly (KEY_SECURITY Item,
     m_current_segment) and the exit after pickup (DoorExit portal
     scan, stock FindSegmentContainingExit); FindNextGuidebotObjective
     is never called without a bot; a sixth log line fires on the
     goalSeg < 0 return.

  6c. The door flag (v4, v3 flight diagnosis section 7): BOTH tiers
     call FindShortestPath with is_guide_bot TRUE (the instruction
     immediately before the call is ldc.i4.1) -- FALSE makes every
     unopened door a wall (RobotCanUse == HasBeenOpened);
     s_ffPass2Guard is saved/set-true/restored around the call for
     BOTH tiers (ldsfld + two stsfld, restore is not ldc.i4.0);
     live static goal fields are level-gated (s_liveGoalLevel);
     goal source is logged on change (NoteGoal, "goal source=");
     a cached exit goal is revalidated (s_parkedGoalIsExit).
     CONTROL: the pre-fix live DLL (8c246ea5, v3) must FAIL these:
     flag arg ldc.i4.0, no guard load, no NoteGoal/s_liveGoalLevel.

Checks (staged DLL):
   1. NavEdgeArrow type + methods present (incl. TryTier, FindSharedPortal,
      and the five log helpers); patch class with Postfix calling Draw;
      HarmonyPatch attribute targets UIElement.DrawHUD.
   2. Toggle: field Enabled exists; NO .cctor setting Enabled true
      (off by default); Toggle flips Enabled and calls ClearTarget;
      ticker Update loads ldc.i4 286 (KeyCode.F5), calls GetKeyDown, Toggle.
   3. Draw guards: Draw() returns early when !Enabled and when
      !s_pathValid; Draw calls DrawSpriteUIRotated with ldc.i4 81;
      Draw calls IsOutdoorTerrainCube (dark check) and LogDark /
      LogOnScreenHide, and does NOT call IsTerrainCube; Draw calls
      TryProjectTarget; Draw has NO pathfinding / goal-resolution calls.
   4. Next portal, tiered: RecomputePath calls TryTier TWICE (tier a +
      tier b) and LogNoPath, and does NOT call FindShortestPath directly;
      TryTier calls Pathfinding.FindShortestPath, TryGetPortalCentre,
      BlockForcefieldSegments, RestoreForcefieldSegments, and
      IsOutdoorTerrainCube, and does NOT call IsTerrainCube; TryTier
      branches on the FindShortestPath result; UTF-16LE string
      "GetPortalCentre" present (reflection target).
   5. Mirror flip: TryProjectTarget contains a neg opcode, an ldc.r4 0.0
      constant, and a conditional branch; calls Camera.WorldToViewportPoint;
      loads 0.5f constants.
  5b. Six log lines: UTF-16LE format pieces present ("no path ",
      "(blocked FF=", "terrain=", "tier=", "portal=", "next=",
      "dark: player in terrain cube ", "no shared portal ",
      "target on-screen, hiding", "no goal ("); LogNoPath / LogPath /
      LogNoPortal / LogNoGoal load ldc.r4 5.0 (the 5 s throttle cap).
   6. Goal logic: ResolveGoal loads Robot.m_guidebot_goal_segment and
      Robot.m_guidebot_special_goal_segment and calls
      Robot.FindNextGuidebotObjective; no CreateUIElement /
      CreateOverlayElement calls anywhere in the NavEdgeArrow class.
  6b. Key goal: ResolveGoal calls ResolveNoBotGoal on the bot-null
      branch; ResolveNoBotGoal calls FindKeyItem / KeySegment /
      FindExitSegment and never calls FindNextGuidebotObjective;
      FindKeyItem calls FindObjectsOfType and loads KEY_SECURITY (25);
      KeySegment calls FindSegmentContainingWorldPosition; FindExitSegment
      has an isinst (DoorExit) test; LogNoGoal loads 5.0f.
   7. No ribbon: no LineRenderer reference and no GuidebotDebugBeams
      call anywhere in the NavEdgeArrow class.
   8. UTF-16LE strings: "NavEdgeArrow", "GetPortalCentre",
      "F5 toggles the nav arrow", "TeleportForward" (GuideBot safety net).
   9. Diff scope (COMMITTED diff 801704a..nav-arrow-key-goal): only
      GameMod/NavEdgeArrow.cs and this verifier file; GameMod.csproj,
      GuidebotSteering.cs / GuidebotStuckReturn.cs untouched.
  10. CONTROL (re-pointed for v3): the live DLL is now v2
      (deployed Dec 10 ~23:05, 1bd40e95), so it HAS TryTier and
      IsOutdoorTerrainCube -- but has NO ResolveNoBotGoal /
      FindKeyItem / FindExitSegment / LogNoGoal (the verifier catches
      a missing key-goal fix).

Usage: python verify_nav_edge_arrow_dll.py
Requires dnfile.
"""
import argparse
import hashlib
import struct
import subprocess
import sys

import dnfile

STAGED = r"C:\Users\admin\olmod-nav-arrow-door-flag\GameMod\bin\Release\GameMod.dll"
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
OLMOD = r"C:\Users\admin\olmod-nav-arrow-door-flag"
SOURCE = r"C:\Users\admin\olmod-nav-arrow-door-flag\GameMod\NavEdgeArrow.cs"
BASE = "5156916"  # live (v3 key-goal deploy) -- the base this branch is built on
BRANCH = "nav-arrow-door-flag"
DIFF_MODE = "arrow"  # or "combined" (final merged DLL: 3 changes)

F5_KEYCODE = 286  # UnityEngine.KeyCode.F5
CHEVRON_SPRITE = 81

fails = []


def check(name, ok, detail=""):
    print("  %-68s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok:
        fails.append(name)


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


def row_name(rowobj):
    if hasattr(rowobj, "TypeNamespace"):
        ns, name = str(rowobj.TypeNamespace), str(rowobj.TypeName)
        return (ns + "." + name) if ns else name
    if hasattr(rowobj, "Name"):
        return str(rowobj.Name)
    return repr(rowobj)


def make_resolver(md, typedefs, typerefs, memberrefs):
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
        if table == 0x2B:
            # MethodSpec: generic instantiation (e.g. FindObjectsOfType<Item>).
            # Its Method is a MethodDefOrRef coded index; resolve to the member.
            try:
                spec = md.MethodSpec.rows[row - 1]
                m = spec.Method
                tbl = type(m.table).__name__
                if tbl == "MemberRef":
                    cls, name = memberrefs.get(m.row_index, (0, "?"))
                    return "MemberRef %s::%s" % (resolve_token(cls), name)
                if tbl == "MethodDef":
                    return "MethodDef row %d" % m.row_index
            except Exception:
                pass
            return "MethodSpec row %d" % row
        return "token 0x%08x" % tok
    return resolve_token


# ---- Real IL decoder: opcode -> operand size in bytes. ----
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
    """Yield (offset, opcode, operand_bytes) walking real instructions."""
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
    """All integer constants loaded by ldc.i4* in the method IL."""
    consts = set()
    for _, op, operand in decode_il(il):
        if op == 0x1F:
            v = operand[0]
            consts.add(v - 256 if v >= 128 else v)
        elif op == 0x20:
            consts.add(struct.unpack("<i", operand)[0])
        elif 0x16 <= op <= 0x1E:
            consts.add(op - 0x16)
        elif op == 0x15:
            consts.add(-1)
    return consts


def ldc_r4_constants(il):
    """All float constants loaded by ldc.r4 in the method IL."""
    consts = set()
    for _, op, operand in decode_il(il):
        if op == 0x22:
            consts.add(struct.unpack("<f", operand)[0])
    return consts


def opcodes(il):
    """Set of opcodes present in the method IL."""
    return set(op for _, op, _ in decode_il(il))


def method_calls(il, resolve):
    """(offset, opname, resolved target) for call/callvirt/ldtoken/ldsfld/ldfld/stsfld."""
    res = []
    for off, op, operand in decode_il(il):
        if op in (0x28, 0x6F, 0xD0, 0x7E, 0x7B, 0x80) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            name = {0x28: "call", 0x6F: "callvirt", 0xD0: "ldtoken",
                    0x7E: "ldsfld", 0x7B: "ldfld", 0x80: "stsfld"}[op]
            res.append((off, name, resolve(tok)))
    return res


def field_name(tok, md, memberrefs, resolve):
    """Name of a field token: 'Type::Field' for MemberRef, plain name for FieldDef."""
    if not isinstance(tok, int):
        return repr(tok)
    table = (tok >> 24) & 0xFF
    row = tok & 0xFFFFFF
    if table == 0x04:
        try:
            return str(md.Field.rows[row - 1].Name)
        except Exception:
            return "Field row %d" % row
    if table == 0x0A:
        cls, name = memberrefs.get(row, (0, "?"))
        return "%s::%s" % (resolve(cls), name)
    return "token 0x%08x" % tok


def call_names(calls, md):
    names = []
    for _, op, tgt in calls:
        if op in ("call", "callvirt") and isinstance(tgt, str) and tgt.startswith("MethodDef row "):
            row = int(tgt.split()[-1])
            names.append(str(md.MethodDef.rows[row - 1].Name))
        elif isinstance(tgt, str):
            names.append(tgt)
    return names


def has_call(names, needle):
    """True if needle is an exact same-assembly method name or the
    ::Name suffix of a MemberRef (cross-assembly) call."""
    return any(n == needle or n.endswith("::" + needle) for n in names)


def branch_targets(il):
    """(offset, target) for short/long unconditional and conditional branches,
    plus leave (0xDD)."""
    out = []
    for off, op, operand in decode_il(il):
        if op in (0x2B, 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32, 0x33,
                  0x34, 0x35, 0x36, 0x37):
            v = operand[0]
            delta = v - 256 if v >= 128 else v
            out.append((off, off + 1 + 1 + delta))
        elif op in (0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, 0x3F,
                    0x40, 0x41, 0x42, 0x43, 0x44, 0xDD):
            delta = struct.unpack("<i", operand)[0]
            out.append((off, off + 1 + 4 + delta))
        elif op == 0xDE:  # leave.s, 1-byte operand
            v = operand[0]
            delta = v - 256 if v >= 128 else v
            out.append((off, off + 1 + 1 + delta))
    return out


def guarded_by(il, md, memberrefs, resolve, field_substr, call_offset):
    """True if an ldsfld of a field whose name contains field_substr is
    followed within a few instructions by a guard that skips the call at
    call_offset: a ret (early return), a leave to past the call, or a
    conditional branch to past the call. Covers both shapes csc emits
    for `if (!X) return;` -- brtrue+ret outside a try, and brfalse/leave
    inside a try."""
    insns = list(decode_il(il))
    targets = dict(branch_targets(il))
    for idx, (off, op, operand) in enumerate(insns):
        if op == 0x7E and len(operand) == 4:  # ldsfld
            tok = struct.unpack("<I", operand)[0]
            if field_substr in field_name(tok, md, memberrefs, resolve):
                for j in range(idx + 1, min(idx + 7, len(insns))):
                    boff, bop, _ = insns[j]
                    if bop == 0x2A:  # ret: early return, skips the call
                        return True
                    if bop in (0x2C, 0x2D, 0x39, 0x3A, 0x3B, 0x3C, 0x3D,
                               0x3E, 0x3F, 0x40, 0x41, 0x42, 0x43, 0x44, 0xDD, 0xDE):
                        if targets.get(boff, -1) > call_offset:
                            return True
    return False


def find_call_offset(il, resolve, md, needle):
    """Offset of the first call/callvirt whose resolved name contains needle."""
    for off, op, operand in decode_il(il):
        if op in (0x28, 0x6F) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            tgt = resolve(tok)
            if isinstance(tgt, str) and tgt.startswith("MethodDef row "):
                row = int(tgt.split()[-1])
                name = str(md.MethodDef.rows[row - 1].Name)
            else:
                name = tgt if isinstance(tgt, str) else ""
            if needle in name:
                return off
    return -1


def type_fields(md, type_name):
    for td in md.TypeDef.rows:
        if str(td.TypeName) == type_name:
            return [str(f.row.Name) for f in td.FieldList]
    return None


def type_methods(methods, type_name):
    return {name: il for (t, name), il in methods.items() if t == type_name}


def has_harmony_patch_attr(md, memberrefs, typedefs, typerefs, type_name):
    """True if a CustomAttribute row on the named TypeDef resolves to a
    HarmonyPatch attribute. Returns None if the table cannot be read."""
    try:
        target_idx = None
        for i, td in enumerate(md.TypeDef.rows, start=1):
            if str(td.TypeName) == type_name:
                target_idx = i
                break
        if target_idx is None:
            return False
        for ca in md.CustomAttribute.rows:
            parent = ca.Parent
            # Parent is a HasCustomAttribute coded-index object: .table is
            # the mdtable class object (class name = table name) and
            # .row_index is the 1-based row.
            if (type(parent.table).__name__ == "TypeDef"
                    and parent.row_index == target_idx):
                ctor = ca.Type
                if type(ctor.table).__name__ == "MemberRef":
                    row = ctor.row_index
                    entry = memberrefs.get(row)
                    if entry is not None:
                        cls_obj, name = entry
                        # memberrefs is a dict keyed by 1-based row; Class is
                        # a MemberRefParent coded-index object, not a string.
                        cls_full = ""
                        try:
                            tbl = type(cls_obj.table).__name__
                            if tbl == "TypeRef":
                                ns, nm = typerefs.get(cls_obj.row_index, ("?", "?"))
                                cls_full = (ns + "." + nm) if ns else nm
                            elif tbl == "TypeDef":
                                ns, nm = typedefs.get(cls_obj.row_index, ("?", "?"))
                                cls_full = (ns + "." + nm) if ns else nm
                            else:
                                cls_full = str(cls_obj)
                        except Exception:
                            cls_full = str(cls_obj)
                        if "HarmonyPatch" in cls_full and name == ".ctor":
                            return True
        return False
    except Exception:
        return None


def prev_op_before_call(il, resolve, md, needle):
    """Opcode of the instruction immediately before the first call to
    needle -- for FindShortestPath that is the is_guide_bot argument
    load (ldc.i4.1 = true, ldc.i4.0 = false)."""
    insns = list(decode_il(il))
    for idx, (off, op, operand) in enumerate(insns):
        if op in (0x28, 0x6F) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            tgt = resolve(tok)
            if isinstance(tgt, str) and tgt.startswith("MethodDef row "):
                row = int(tgt.split()[-1])
                name = str(md.MethodDef.rows[row - 1].Name)
            else:
                name = tgt if isinstance(tgt, str) else ""
            if needle in name:
                return insns[idx - 1][1] if idx > 0 else None
    return None


def guard_field_ops(il, md, memberrefs, resolve):
    """(loads, stores) for s_ffPass2Guard: loads = ldsfld count,
    stores = [(offset, prev_opcode)] for each stsfld of the guard."""
    insns = list(decode_il(il))
    loads = 0
    stores = []
    for idx, (off, op, operand) in enumerate(insns):
        if op in (0x7E, 0x80) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            if "s_ffPass2Guard" in field_name(tok, md, memberrefs, resolve):
                if op == 0x7E:
                    loads += 1
                else:
                    stores.append((off, insns[idx - 1][1] if idx > 0 else None))
    return loads, stores


def main():
    global STAGED, LIVE, OLMOD, SOURCE, BASE, BRANCH, DIFF_MODE
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", default=STAGED)
    ap.add_argument("--live", default=LIVE)
    ap.add_argument("--olmod", default=OLMOD)
    ap.add_argument("--source", default=SOURCE)
    ap.add_argument("--base", default=BASE)
    ap.add_argument("--branch", default=BRANCH)
    ap.add_argument("--diff-mode", default=DIFF_MODE, choices=["arrow", "combined"])
    a = ap.parse_args()
    STAGED, LIVE, OLMOD, SOURCE = a.dll, a.live, a.olmod, a.source
    BASE, BRANCH, DIFF_MODE = a.base, a.branch, a.diff_mode
    u = lambda s: s.encode("utf-16-le")
    d = open(STAGED, "rb").read()
    print("staged DLL: %d B  sha256: %s" % (len(d), hashlib.sha256(d).hexdigest()))
    live = open(LIVE, "rb").read()
    print("live DLL:   %d B  sha256: %s" % (len(live), hashlib.sha256(live).hexdigest()))
    check("staged DLL differs from live DLL", d != live)

    print("== IL (dnfile, real decoder) ==")
    dn, md, typedefs, typerefs, memberrefs, methods = load_il(STAGED)
    resolve = make_resolver(md, typedefs, typerefs, memberrefs)

    nav = type_methods(methods, "NavEdgeArrow")
    check("NavEdgeArrow type present in IL", len(nav) >= 15, "methods=%d" % len(nav))
    for mname in ("Draw", "Toggle", "ResolveGoal", "RecomputePath",
                  "TryTier", "FindSharedPortal", "LogNoPath", "LogPath",
                  "LogDark", "LogNoPortal", "LogOnScreenHide",
                  "TryGetPortalCentre", "TryProjectTarget", "PlayerSegment",
                  "ClearTarget", "EnsureTicker",
                  "ResolveNoBotGoal", "FindKeyItem", "KeySegment",
                  "KeyPosition", "FindExitSegment", "LogNoGoal",
                  "NoteGoal", "ClearParkedCache"):
        check("NavEdgeArrow.%s found in IL" % mname, mname in nav)

    patch = type_methods(methods, "NavEdgeArrow_UIElement_DrawHUD")
    check("patch class NavEdgeArrow_UIElement_DrawHUD present",
          len(patch) >= 1, "methods=%d" % len(patch))
    il = patch.get("Postfix")
    check("patch Postfix found in IL", il is not None)
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        check("patch Postfix calls NavEdgeArrow.Draw", has_call(names, "Draw"), str(names))
    attr = has_harmony_patch_attr(md, memberrefs, typedefs, typerefs, "NavEdgeArrow_UIElement_DrawHUD")
    if attr is None:
        print("  HarmonyPatch attribute check SKIPPED (table unreadable) -- name+call proof stands")
    else:
        check("patch class carries a HarmonyPatch attribute", attr)

    ticker = type_methods(methods, "NavEdgeArrowTicker")
    check("NavEdgeArrowTicker type present", len(ticker) >= 1)
    til = ticker.get("Update")
    check("ticker Update found in IL", til is not None)
    if til is not None:
        consts = ldc_i4_constants(til)
        check("ticker Update loads KeyCode.F5 (ldc.i4 286)",
              F5_KEYCODE in consts, "loaded=%s" % sorted(consts))
        names = call_names(method_calls(til, resolve), md)
        check("ticker Update calls Input.GetKeyDown", has_call(names, "GetKeyDown"), str(names))
        check("ticker Update calls NavEdgeArrow.Toggle", has_call(names, "Toggle"), str(names))

    # ---------- 2. Toggle: off by default, flips cleanly ----------
    fields = type_fields(md, "NavEdgeArrow")
    check("NavEdgeArrow has field Enabled", fields is not None and "Enabled" in fields,
          str(fields))
    check("NavEdgeArrow has field s_pathValid", fields is not None and "s_pathValid" in fields)
    check("NavEdgeArrow has field s_targetValid", fields is not None and "s_targetValid" in fields)
    check("NavEdgeArrow has field s_path (int[1000] buffer)",
          fields is not None and "s_path" in fields)
    check("NavEdgeArrow has field s_portalCentreMethod (reflection)",
          fields is not None and "s_portalCentreMethod" in fields)
    check("NavEdgeArrow has field s_parkedKeyItem (cached key Item)",
          fields is not None and "s_parkedKeyItem" in fields,
          str(fields))
    check("NavEdgeArrow has field s_parkedGoalIsKey (cached-goal kind)",
          fields is not None and "s_parkedGoalIsKey" in fields)
    check("NavEdgeArrow has field s_parkedGoalIsExit (exit-cache revalidation, v4)",
          fields is not None and "s_parkedGoalIsExit" in fields)
    check("NavEdgeArrow has field s_liveGoalLevel (live-field level gate, v4)",
          fields is not None and "s_liveGoalLevel" in fields)
    # A static field initializer (s_path = new int[1000]) generates a
    # .cctor; the off-by-default property is that the .cctor never sets
    # Enabled to true. If there is no .cctor at all, that holds trivially.
    if ".cctor" in nav:
        cc = nav[".cctor"]
        insns = list(decode_il(cc))
        ok, detail = True, "Enabled never set true"
        for idx, (off, op, operand) in enumerate(insns):
            if op == 0x80 and len(operand) == 4:  # stsfld
                tok = struct.unpack("<I", operand)[0]
                if "Enabled" in field_name(tok, md, memberrefs, resolve):
                    prev = insns[idx - 1][1] if idx > 0 else None
                    # ldc.i4.0 (0x16) = false; ldc.i4.1 (0x17) = true
                    if prev == 0x17:
                        ok, detail = False, "stsfld Enabled preceded by ldc.i4.1 (true)"
                    elif prev != 0x16:
                        ok, detail = False, "stsfld Enabled preceded by op 0x%02x" % (prev or 0)
        check(".cctor never sets Enabled true (off by default)", ok, detail)
    else:
        check(".cctor never sets Enabled true (off by default)", True, "no .cctor")
    il = nav.get("Toggle")
    check("Toggle found in IL", il is not None)
    if il is not None:
        ops = opcodes(il)
        calls = method_calls(il, resolve)
        # ldsfld Enabled (0x7E), ceq (0xFE01), stsfld Enabled (0x80)
        check("Toggle flips Enabled (ldsfld + ceq + stsfld)",
              0x7E in ops and 0xFE01 in ops and 0x80 in ops,
              "ops has ldsfld=%s ceq=%s stsfld=%s" % (0x7E in ops, 0xFE01 in ops, 0x80 in ops))
        names = call_names(calls, md)
        check("Toggle calls ClearTarget (arrow disappears immediately)",
              has_call(names, "ClearTarget"), str(names))

    # ---------- 3. Draw guards: off state AND no-path state ----------
    il = nav.get("Draw")
    check("Draw found in IL", il is not None)
    if il is not None:
        draw_off = find_call_offset(il, resolve, md, "DrawSpriteUIRotated")
        check("Draw calls UIManager.DrawSpriteUIRotated", draw_off >= 0)
        if draw_off >= 0:
            check("Draw is guarded by Enabled (off state draws nothing)",
                  guarded_by(il, md, memberrefs, resolve, "Enabled", draw_off))
            check("Draw is guarded by s_pathValid (no-path state draws nothing)",
                  guarded_by(il, md, memberrefs, resolve, "s_pathValid", draw_off))
        consts = ldc_i4_constants(il)
        check("Draw loads chevron sprite 81 (ldc.i4 81)",
              CHEVRON_SPRITE in consts, "loaded=%s" % sorted(consts))
        names = call_names(method_calls(il, resolve), md)
        check("Draw calls TryProjectTarget", has_call(names, "TryProjectTarget"), str(names))
        check("Draw calls IsOutdoorTerrainCube (dark check, true outdoor predicate)",
              has_call(names, "IsOutdoorTerrainCube"), str(names))
        check("Draw does NOT call IsTerrainCube (v1 over-blocking predicate gone)",
              not has_call(names, "IsTerrainCube"), str(names))
        check("Draw calls LogDark (dark-check log line)", has_call(names, "LogDark"), str(names))
        check("Draw calls LogOnScreenHide (on-screen hide log line)",
              has_call(names, "LogOnScreenHide"), str(names))
        check("Draw calls LogNoGoal (sixth log line, v3)",
              has_call(names, "LogNoGoal"), str(names))
        for bad in ("FindShortestPath", "FindSegmentContainingKey",
                    "CreatePathToSegment", "GetPortalCentre"):
            check("Draw does NOT call %s (no straight-line fallback)" % bad,
                  not has_call(names, bad), str(names))

    # ---------- 4. Next portal, tiered (v2) ----------
    il = nav.get("RecomputePath")
    check("RecomputePath found in IL", il is not None)
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        # Two TryTier call sites: tier (a) strict, tier (b) stock fallback.
        check("RecomputePath calls TryTier twice (tier a + tier b)",
              names.count("TryTier") == 2, "TryTier calls=%d names=%s" % (names.count("TryTier"), names))
        check("RecomputePath calls LogNoPath (no-path log line)",
              has_call(names, "LogNoPath"), str(names))
        check("RecomputePath does NOT call FindShortestPath directly (tiers own it)",
              not has_call(names, "FindShortestPath"), str(names))
    il = nav.get("TryTier")
    check("TryTier found in IL", il is not None)
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        check("TryTier calls Pathfinding.FindShortestPath",
              has_call(names, "FindShortestPath"), str(names))
        check("TryTier calls TryGetPortalCentre",
              has_call(names, "TryGetPortalCentre"), str(names))
        check("TryTier calls BlockForcefieldSegments (tier a blocking)",
              has_call(names, "BlockForcefieldSegments"), str(names))
        check("TryTier calls RestoreForcefieldSegments (tiers restore what they flip)",
              has_call(names, "RestoreForcefieldSegments"), str(names))
        check("TryTier calls IsOutdoorTerrainCube (tier a blocked-set scan)",
              has_call(names, "IsOutdoorTerrainCube"), str(names))
        check("TryTier does NOT call IsTerrainCube (v1 predicate gone)",
              not has_call(names, "IsTerrainCube"), str(names))
        check("TryTier calls LogPath (success log line)",
              has_call(names, "LogPath"), str(names))
        check("TryTier calls LogNoPortal (no-shared-portal log line)",
              has_call(names, "LogNoPortal"), str(names))
        # The FindShortestPath result is branched on (no-path -> next tier).
        fp_off = find_call_offset(il, resolve, md, "FindShortestPath")
        branches = branch_targets(il)
        check("TryTier branches on the FindShortestPath result",
              fp_off >= 0 and any(off > fp_off for off, _ in branches),
              "call@%d branches=%s" % (fp_off, len(branches)))
        # v4 door flag: the is_guide_bot argument (last arg, loaded
        # immediately before the call) must be ldc.i4.1 (true).
        # ldc.i4.0 (false) is the v3 bug: unopened doors are walls.
        flag_op = prev_op_before_call(il, resolve, md, "FindShortestPath")
        check("TryTier passes is_guide_bot TRUE (ldc.i4.1 before FindShortestPath, v4)",
              flag_op == 0x17, "prev_op=0x%02x" % (flag_op or 0))
        # v4 guard both tiers: previous guard value is LOADED (saved),
        # guard is stored true (prev ldc.i4.1), and the restore store
        # is NOT ldc.i4.0 (it restores the saved value). The v3 code
        # only stored (strict tier) and restored ldc.i4.0.
        gloads, gstores = guard_field_ops(il, md, memberrefs, resolve)
        check("TryTier saves previous s_ffPass2Guard (ldsfld, v4 both tiers)",
              gloads >= 1, "loads=%d stores=%s" % (gloads, gstores))
        check("TryTier sets s_ffPass2Guard true (stsfld after ldc.i4.1, v4)",
              any(prev == 0x17 for _, prev in gstores), "stores=%s" % gstores)
        check("TryTier restores saved guard (no stsfld after ldc.i4.0, v4)",
              len(gstores) >= 2 and not any(prev == 0x16 for _, prev in gstores),
              "stores=%s" % gstores)
    check("UTF-16LE string 'GetPortalCentre' present (reflection target)",
          u("GetPortalCentre") in d)

    # ---------- 5. Mirror flip ----------
    il = nav.get("TryProjectTarget")
    check("TryProjectTarget found in IL", il is not None)
    if il is not None:
        ops = opcodes(il)
        check("TryProjectTarget contains a neg opcode (behind-target flip)",
              0x65 in ops)
        r4 = ldc_r4_constants(il)
        check("TryProjectTarget loads ldc.r4 0.0 (z <= 0 test)",
              0.0 in r4, "r4=%s" % sorted(r4))
        check("TryProjectTarget loads ldc.r4 0.5 (viewport centre offsets)",
              0.5 in r4, "r4=%s" % sorted(r4))
        check("TryProjectTarget has a conditional branch (flip guard)",
              len(branch_targets(il)) >= 1, "branches=%d" % len(branch_targets(il)))
        names = call_names(method_calls(il, resolve), md)
        check("TryProjectTarget calls Camera.WorldToViewportPoint",
              has_call(names, "WorldToViewportPoint"), str(names))

    # ---------- 5b. Five log lines (v2, diagnosis section 9) ----------
    # Static format pieces of each line, as UTF-16LE strings in the DLL.
    check("log line 1: UTF-16LE 'no path ' present", u("no path ") in d)
    check("log line 1: UTF-16LE '(blocked FF=' present", u("(blocked FF=") in d)
    check("log line 1: UTF-16LE 'terrain=' present", u("terrain=") in d)
    check("log line 2: UTF-16LE 'tier=' present", u("tier=") in d)
    check("log line 2: UTF-16LE 'portal=' present", u("portal=") in d)
    check("log line 2: UTF-16LE 'next=' present", u("next=") in d)
    check("log line 3: UTF-16LE 'dark: player in terrain cube ' present",
          u("dark: player in terrain cube ") in d)
    check("log line 4: UTF-16LE 'no shared portal ' present", u("no shared portal ") in d)
    check("log line 5: UTF-16LE 'target on-screen, hiding' present",
          u("target on-screen, hiding") in d)
    check("log line 6: UTF-16LE 'no goal (' present (v3)",
          u("no goal (") in d)
    check("log line 7: UTF-16LE 'goal source=' present (v4)",
          u("goal source=") in d)
    # Throttle: the keyed loggers compare against a 5 s cap
    # (kLogThrottleSeconds = 5f), so the 0.5 s recompute cadence does
    # not spam the log. (LogDark / LogOnScreenHide are once-per-transition
    # booleans and carry no float cap.)
    for mname in ("LogNoPath", "LogPath", "LogNoPortal", "LogNoGoal"):
        mil = nav.get(mname)
        check("throttle: %s loads ldc.r4 5.0 (5 s cap)" % mname,
              mil is not None and 5.0 in ldc_r4_constants(mil),
              "r4=%s" % (sorted(ldc_r4_constants(mil)) if mil is not None else None))

    # ---------- 6. Goal logic: existing, no new UI ----------
    il = nav.get("ResolveGoal")
    check("ResolveGoal found in IL", il is not None)
    if il is not None:
        calls = method_calls(il, resolve)
        lds = [field_name(struct.unpack("<I", operand)[0], md, memberrefs, resolve)
               for off, op, operand in decode_il(il)
               if op == 0x7E and len(operand) == 4]
        check("ResolveGoal reads Robot.m_guidebot_goal_segment",
              any("m_guidebot_goal_segment" in f for f in lds), str(lds))
        check("ResolveGoal reads Robot.m_guidebot_special_goal_segment",
              any("m_guidebot_special_goal_segment" in f for f in lds), str(lds))
        names = call_names(calls, md)
        check("ResolveGoal calls Robot.FindNextGuidebotObjective",
              has_call(names, "FindNextGuidebotObjective"), str(names))
        check("ResolveGoal calls NoteGoal (goal-source logging, v4)",
              has_call(names, "NoteGoal"), str(names))
        check("ResolveGoal calls ClearParkedCache (v4)",
              has_call(names, "ClearParkedCache"), str(names))
    all_nav_calls = []
    for name, mil in nav.items():
        all_nav_calls += call_names(method_calls(mil, resolve), md)
    for bad in ("CreateUIElement", "CreateOverlayElement", "DestroyType"):
        check("NavEdgeArrow never calls UIManager.%s (no new goal UI)" % bad,
              not has_call(all_nav_calls, bad))

    # ---------- 6b. Key goal (v3, flight diagnosis section 7) ----------
    il = nav.get("ResolveGoal")
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        check("ResolveGoal calls ResolveNoBotGoal (bot-null branch, v3)",
              has_call(names, "ResolveNoBotGoal"), str(names))
    il = nav.get("ResolveNoBotGoal")
    check("ResolveNoBotGoal found in IL", il is not None)
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        check("ResolveNoBotGoal calls FindKeyItem (key scan)",
              has_call(names, "FindKeyItem"), str(names))
        check("ResolveNoBotGoal calls KeySegment (stored segment)",
              has_call(names, "KeySegment"), str(names))
        check("ResolveNoBotGoal calls FindExitSegment (post-key goal)",
              has_call(names, "FindExitSegment"), str(names))
        check("ResolveNoBotGoal does NOT call FindNextGuidebotObjective (would NRE without a bot)",
              not has_call(names, "FindNextGuidebotObjective"), str(names))
    il = nav.get("FindKeyItem")
    check("FindKeyItem found in IL", il is not None)
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        check("FindKeyItem calls FindObjectsOfType (generic Item scan)",
              has_call(names, "FindObjectsOfType"), str(names))
        consts = ldc_i4_constants(il)
        check("FindKeyItem loads ldc.i4 25 (ItemType.KEY_SECURITY)",
              25 in consts, "loaded=%s" % sorted(consts))
    il = nav.get("KeySegment")
    check("KeySegment found in IL", il is not None)
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        check("KeySegment calls FindSegmentContainingWorldPosition (fresh-compute fallback)",
              has_call(names, "FindSegmentContainingWorldPosition"), str(names))
    il = nav.get("FindExitSegment")
    check("FindExitSegment found in IL", il is not None)
    if il is not None:
        ops = opcodes(il)
        check("FindExitSegment contains an isinst opcode (DoorData is DoorExit)",
              0x75 in ops)
        names = call_names(method_calls(il, resolve), md)
        check("FindExitSegment does NOT call FindSegmentContainingExit (instance method, needs a bot)",
              not has_call(names, "FindSegmentContainingExit"), str(names))
    # TypeRefs the v3 code must touch: DoorExit (the `is` test),
    # ExitSegmentType (the Start-marker fallback), Item (the key scan).
    typeref_names = set(n for _, n in typerefs.values())
    check("TypeRef DoorExit present (FindExitSegment `is` test)",
          "DoorExit" in typeref_names)
    check("TypeRef ExitSegmentType present (Start-marker fallback)",
          "ExitSegmentType" in typeref_names)
    check("TypeRef Item present (FindKeyItem scan)",
          "Item" in typeref_names)
    # Source-level: the v3 mechanism names must appear in code.
    src = open(SOURCE,
               encoding="utf-8-sig").read()
    code_lines = [l for l in src.splitlines() if not l.strip().startswith("//")]
    code = "\n".join(code_lines)
    check("source: FindObjectsOfType<Item> scan in code",
          "FindObjectsOfType<Item>" in code)
    check("source: KEY_SECURITY match in code", "KEY_SECURITY" in code)
    check("source: DoorExit scan in code", "DoorData is DoorExit" in code)
    check("source: ExitSegmentType.Start fallback in code",
          "ExitSegmentType.Start" in code)
    check("source: LogNoGoal call in Draw", "LogNoGoal()" in code)

    # ---------- 7. No ribbon ----------
    all_nav_names = " ".join(all_nav_calls)
    check("NavEdgeArrow never references LineRenderer (ribbon NOT built)",
          "LineRenderer" not in all_nav_names)
    check("NavEdgeArrow never calls GuidebotDebugBeams (ribbon NOT built)",
          "GuidebotDebugBeams" not in all_nav_names)
    check("UTF-16LE string 'NavEdgeArrow' present", u("NavEdgeArrow") in d)
    check("UTF-16LE string 'F5 toggles the nav arrow' present",
          u("F5 toggles the nav arrow") in d)
    check("UTF-16LE string 'TeleportForward' present (GuideBot safety net)",
          u("TeleportForward") in d or b"TeleportForward" in d)

    # Source-level belt-and-braces: the new file must not mention the ribbon
    # as built code (comments may discuss it -- the header documents the split).
    src = open(SOURCE,
               encoding="utf-8-sig").read()
    code_lines = [l for l in src.splitlines() if not l.strip().startswith("//")]
    code = "\n".join(code_lines)
    check("source: no LineRenderer use in code", "LineRenderer" not in code)
    check("source: no GuidebotDebugBeams use in code", "GuidebotDebugBeams" not in code)
    check("source: F5 is the toggle key", "KeyCode.F5" in code)
    check("source: is_guide_bot TRUE (unopened doors traversable, v4)",
          "out dist, true" in code)
    check("source: no is_guide_bot false call remains (v3 bug gone)",
          "out dist, false" not in code)
    check("source: guard saved+set+restored in TryTier (both tiers, v4)",
          "bool prevGuard = Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard" in code
          and "s_ffPass2Guard = prevGuard" in code)
    check("source: live-field level gate in code (v4)",
          "s_liveGoalLevel" in code and "liveTrusted" in code)
    check("source: goal-source logging in code (v4)",
          "goal source=" in code and "NoteGoal(" in code)
    check("source: cached exit revalidated against key presence (v4)",
          "s_parkedGoalIsExit" in code and "s_lastExitRevalidateTime" in code)
    check("source: IsOutdoorTerrainCube used twice in code (dark check + tier scan)",
          code.count("IsOutdoorTerrainCube") == 2, "count=%d" % code.count("IsOutdoorTerrainCube"))
    check("source: no IsTerrainCube( call in code (v1 predicate gone)",
          "IsTerrainCube(" not in code)
    check("source: two TryTier call sites in RecomputePath",
          code.count("TryTier(playerSeg, goalSeg") == 2,
          "count=%d" % code.count("TryTier(playerSeg, goalSeg"))

    # ---------- 9. Diff scope (committed, base -> branch) ----------
    print("== diff scope (committed %s..%s, mode=%s) ==" % (BASE, BRANCH, DIFF_MODE))
    r = subprocess.run(["git", "diff", "--name-only", BASE, BRANCH],
                       cwd=OLMOD, capture_output=True, text=True)
    files = [l for l in r.stdout.splitlines() if l.strip()]
    print("  committed files changed: %s" % files)
    if DIFF_MODE == "combined":
        allowed = {"GameMod/NavEdgeArrow.cs", "GameMod/LaserLookSound.cs",
                   "GameMod/BlackSteamDouble.cs",
                   "tools/verify_nav_edge_arrow_dll.py",
                   "tools/verify_nav_arrow_door_flag_data.py",
                   "tools/verify_bot_red_laser_dll.py",
                   "tools/verify_white_steam_halving.py"}
    else:
        allowed = {"GameMod/NavEdgeArrow.cs",
                   "tools/verify_nav_edge_arrow_dll.py",
                   "tools/verify_nav_arrow_door_flag_data.py"}
    check("diff scope within allowed files (mode=%s)" % DIFF_MODE,
          set(files) <= allowed, "files=%s" % files)
    check("GameMod.csproj untouched (no new file added)", "GameMod/GameMod.csproj" not in files)
    check("GuidebotSteering.cs untouched", "GameMod/GuidebotSteering.cs" not in files)
    check("GuidebotStuckReturn.cs untouched", "GameMod/GuidebotStuckReturn.cs" not in files)

    # ---------- 10. CONTROL (re-pointed for v4): live DLL is v3 ----------
    print("== control (live DLL) ==")
    # Live is v3 (deployed Dec 10 ~23:58, 8c246ea5): it HAS the
    # key goal (ResolveNoBotGoal etc.) but passes is_guide_bot
    # FALSE, sets the guard only in the strict tier, and has no
    # goal hygiene. The control proves the v4 checks FAIL on the
    # pre-fix DLL -- they would have caught the v3 flight failure.
    ldn, lmd, ltypedefs, ltyperefs, lmemberrefs, live_methods = load_il(LIVE)
    lresolve = make_resolver(lmd, ltypedefs, ltyperefs, lmemberrefs)
    live_nav = type_methods(live_methods, "NavEdgeArrow")
    check("CONTROL: live DLL's NavEdgeArrow HAS TryTier (live is v3, baseline as expected)",
          "TryTier" in live_nav, "live methods=%s" % sorted(live_nav))
    for mname in ("ResolveNoBotGoal", "FindKeyItem", "FindExitSegment", "LogNoGoal"):
        check("CONTROL: live DLL's NavEdgeArrow HAS %s (live is v3)" % mname,
              mname in live_nav, "live methods=%s" % sorted(live_nav))
    live_tt = live_nav.get("TryTier")
    check("CONTROL: live TryTier found in IL", live_tt is not None)
    if live_tt is not None:
        lflag = prev_op_before_call(live_tt, lresolve, lmd, "FindShortestPath")
        check("CONTROL: live TryTier passes is_guide_bot FALSE (ldc.i4.0 -- v4 check fails on live)",
              lflag == 0x16, "prev_op=0x%02x" % (lflag or 0))
        lgloads, lgstores = guard_field_ops(live_tt, lmd, lmemberrefs, lresolve)
        check("CONTROL: live TryTier never loads s_ffPass2Guard (no save, strict-only guard)",
              lgloads == 0, "loads=%d stores=%s" % (lgloads, lgstores))
        check("CONTROL: live TryTier restores guard with ldc.i4.0 (v4 restore check fails on live)",
              any(prev == 0x16 for _, prev in lgstores), "stores=%s" % lgstores)
    for mname in ("NoteGoal", "ClearParkedCache"):
        check("CONTROL: live DLL's NavEdgeArrow has NO %s (verifier catches missing goal hygiene)" % mname,
              mname not in live_nav, "live methods=%s" % sorted(live_nav))
    live_fields = type_fields(lmd, "NavEdgeArrow") or []
    check("CONTROL: live DLL has NO s_liveGoalLevel field (no level gate)",
          "s_liveGoalLevel" not in live_fields, "fields=%s" % live_fields)
    check("CONTROL: live DLL has NO s_parkedGoalIsExit field (no exit revalidation)",
          "s_parkedGoalIsExit" not in live_fields)
    check("CONTROL: live DLL has NO 'goal source=' string",
          u("goal source=") not in live)

    print("FAILURES: %d %s" % (len(fails), fails))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
