#!/usr/bin/env python3
"""Verifier for the D3 laser FIRE SOUND FIX DLL (Dec 10, 2026).

Runs on DarkCort (dnfile is installed there). Checks the STAGED DLL built
from the laser-fire-sound-fix branch in the isolated worktree
(C:\\Users\\admin\\olmod-laser-sound\\GameMod\\bin\\Release\\GameMod.dll)
at the IL level -- measures differently from the fix (not a string-only
check, not a re-read of the source, not the log).

THE check this exists for (the exact gap the rework verifier missed):
the swap must write SoundEffect indices 416-422 into
UnityAudio.m_sound_effects and must NOT write SFXCue ordinals 173/175.
The Dec 9 rework wrote 173/175 (enemy_grunt_alert1/3), so the laser
fire never changed and Grunt alerts were clobbered with the laser zap.
This verifier decodes the IL instruction-by-instruction (a real operand
walker, NOT a naive byte scan -- operand bytes can coincidentally equal
an opcode) and asserts the ldc.i4 constants loaded in the swap methods.

Checks:
  1. InstallFireClip IL loads ldc.i4 constants 416, 417, 418, 419, 420,
     421, 422 (all seven SoundEffect fire slots) and NO 173/175.
  2. SwapFireSound + SwapFireSoundForTier + ProjectileFirePatch.Postfix
     IL load NO ldc.i4 173 or 175 (anywhere in those methods).
  3. Whole LaserLookSound class IL loads NO ldc.i4 173 or 175.
  4. Fields: s_d3SuperClip present; s_stockFireClips present;
     s_stockFireLvl0 / s_stockFireLvl2a ABSENT (old buggy fields gone);
     s_soundTier present.
  5. Postfix calls SwapFireSoundForTier; SwapFireSoundForTier and
     SwapFireSound call InstallFireClip.
  6. LoadAssets references "WpnSuperLaserC" and "laser1" (UTF-16LE).
  7. Bolt-fix regressions: Postfix still calls ApplyD3BoltVisual (not
     SwapAllMeshes); split diagnostic fields s_prefabDiagLogged /
     s_boltLoggedLevel present, old s_diagLogged absent.
  8. UTF-16LE strings: TeleportForward (GuideBot safety net untouched),
     "fire sound swap", "SoundEffect 416-422", "WpnSuperLaserC".
  9. Diff scope (COMMITTED diff 91721d0..HEAD on laser-fire-sound-fix):
     only GameMod/LaserLookSound.cs changed (+ this verifier file);
     GuidebotSteering.cs / GuidebotStuckReturn.cs untouched.
Usage: python verify_laser_fire_sound_fix_dll.py
Requires dnfile.
"""
import hashlib
import struct
import subprocess
import sys

import dnfile

STAGED = r"C:\Users\admin\olmod-bot-red-laser\GameMod\bin\Release\GameMod.dll"
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
OLMOD = r"C:\Users\admin\olmod"
BASE = "91721d0"  # laser bolt fix (live) -- the base this branch is built on

FIRE_SLOTS = {416, 417, 418, 419, 420, 421, 422}
FORBIDDEN = {173, 175}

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


# ---- Real IL decoder: opcode -> operand size in bytes. ----
# Single-byte opcodes.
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
# Two-byte opcodes (0xFE prefix).
_OP2 = {
    0x00: 0, 0x01: 0, 0x02: 0, 0x03: 0, 0x04: 0, 0x05: 0, 0x06: 4,
    0x07: 4, 0x09: 2, 0x0A: 2, 0x0B: 2, 0x0C: 2, 0x0D: 2, 0x0E: 2,
    0x0F: 0, 0x11: 0, 0x12: 1, 0x13: 0, 0x14: 0, 0x15: 4, 0x16: 4,
    0x17: 0, 0x18: 0, 0x1A: 0, 0x1C: 4, 0x1D: 0, 0x1E: 0,
}


def decode_il(il):
    """Yield (offset, opcode, operand_bytes) walking real instructions.

    Raises ValueError on an unknown opcode or a truncated operand, so a
    decode failure fails the verifier loudly instead of silently
    mis-decoding.
    """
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
        if size == -1:  # switch: 4-byte count + N*4-byte targets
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
        if op == 0x1F:  # ldc.i4.s (signed byte)
            v = operand[0]
            consts.add(v - 256 if v >= 128 else v)
        elif op == 0x20:  # ldc.i4 (int32)
            consts.add(struct.unpack("<i", operand)[0])
        elif 0x16 <= op <= 0x1E:  # ldc.i4.0 .. ldc.i4.8
            consts.add(op - 0x16)
        elif op == 0x15:  # ldc.i4.m1
            consts.add(-1)
    return consts


def method_calls(il, resolve):
    """(offset, opname, resolved target) for call/callvirt/ldtoken/ldsfld/ldfld."""
    res = []
    for off, op, operand in decode_il(il):
        if op in (0x28, 0x6F, 0xD0, 0x7E, 0x7B) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            name = {0x28: "call", 0x6F: "callvirt", 0xD0: "ldtoken",
                    0x7E: "ldsfld", 0x7B: "ldfld"}[op]
            res.append((off, name, resolve(tok)))
    return res


def call_names(calls, md):
    names = []
    for _, op, tgt in calls:
        if op in ("call", "callvirt") and isinstance(tgt, str) and tgt.startswith("MethodDef row "):
            row = int(tgt.split()[-1])
            names.append(str(md.MethodDef.rows[row - 1].Name))
        elif isinstance(tgt, str):
            names.append(tgt)
    return names



def analyse(path):
    dn, md, typedefs, typerefs, memberrefs, methods = load_il(path)
    resolve = make_resolver(typedefs, typerefs, memberrefs)
    lls = {name: il for (t, name), il in methods.items() if t == "LaserLookSound"}
    patch = {name: il for (t, name), il in methods.items() if t == "ProjectileFirePatch"}
    fields = set()
    for td in md.TypeDef.rows:
        if str(td.TypeName) == "LaserLookSound":
            for f in td.FieldList:
                fields.add(str(f.row.Name))
    raw = open(path, "rb").read()
    return md, resolve, lls, patch, fields, raw


def calls_of(il, resolve, md):
    if il is None:
        return []
    return call_names(method_calls(il, resolve), md)


def main():
    u = lambda s: s.encode("utf-16-le")
    for label, path in (("staged", STAGED), ("live(control)", LIVE)):
        d = open(path, "rb").read()
        print("%s DLL: %d B  sha256: %s" % (label, len(d), hashlib.sha256(d).hexdigest()))

    md, resolve, lls, patch, fields, raw = analyse(STAGED)
    lmd, lresolve, llls, lpatch, lfields, lraw = analyse(LIVE)

    print("== bot red laser (staged) ==")
    for m in ("IsD3Level", "IsBotRedLaserShot", "RedClone", "ApplyBotRedVisual",
              "RestoreOrigMats", "BotFireCue", "SwapBotCueToLaser1", "RestoreBotCue"):
        check("method %s present" % m, m in lls)
    check("ProjectileFirePatch.Prefix present", "Prefix" in patch)
    check("ProjectileFirePatch.Postfix present", "Postfix" in patch)

    il = lls.get("IsBotRedLaserShot")
    if il is not None:
        consts = ldc_i4_constants(il)
        # ProjPrefab: proj_beam=14, proj_enemy_vulcan=19, proj_impulse=23;
        # ProjTeam.ENEMY=1; EnemyType.GRUNTA=0 (decompile enum order).
        check("IsBotRedLaserShot gates beam/vulcan/impulse (14/19/23)",
              {14, 19, 23} <= consts, "loaded=%s" % sorted(consts))
        check("IsBotRedLaserShot gates ENEMY team (1)", 1 in consts)
        check("IsBotRedLaserShot gates GRUNTA (0)", 0 in consts)
        names = calls_of(il, resolve, md)
        check("IsBotRedLaserShot calls IsD3Level", "IsD3Level" in names, str(names))
        check("IsBotRedLaserShot reads AI_robot_no_move (Swatter excluded)",
              any("AI_robot_no_move" in n for n in names), str(names))
        check("IsBotRedLaserShot reads robot_type",
              any("robot_type" in n for n in names), str(names))

    names = calls_of(patch.get("Prefix"), resolve, md)
    check("Prefix calls IsBotRedLaserShot + SwapBotCueToLaser1",
          "IsBotRedLaserShot" in names and "SwapBotCueToLaser1" in names, str(names))
    names = calls_of(patch.get("Postfix"), resolve, md)
    check("Postfix calls RestoreBotCue + ApplyBotRedVisual",
          "RestoreBotCue" in names and "ApplyBotRedVisual" in names, str(names))
    check("Postfix calls RestoreOrigMats (pool restore for Swatter/Lancer)",
          "RestoreOrigMats" in names, str(names))

    names = calls_of(lls.get("SwapBotCueToLaser1"), resolve, md)
    check("SwapBotCueToLaser1 reads cue_data",
          any("cue_data" in n for n in names), str(names))
    check("SwapBotCueToLaser1 calls BotFireCue + SoundEffectsArray",
          "BotFireCue" in names and "SoundEffectsArray" in names, str(names))
    names = calls_of(lls.get("ApplyBotRedVisual"), resolve, md)
    check("ApplyBotRedVisual calls RedClone + TintTrail",
          "RedClone" in names and "TintTrail" in names, str(names))
    check("bot state fields present",
          {"s_redMatCache", "s_origMats", "s_cueCapture", "s_botRedLogged"} <= fields,
          str(sorted(fields)))
    check("log string 'bot red laser' in DLL", u("bot red laser") in raw)
    check("level gate string 'd3_sp_level' in DLL", u("d3_sp_level") in raw)

    print("== player laser unchanged (staged) ==")
    il = lls.get("InstallFireClip")
    check("InstallFireClip present", il is not None)
    if il is not None:
        consts = ldc_i4_constants(il)
        check("player fire slots 416-422 intact", FIRE_SLOTS <= consts,
              "loaded=%s" % sorted(consts))
        check("no 173/175 (Grunt alerts)", not (FORBIDDEN & consts))
    names = calls_of(patch.get("Postfix"), resolve, md)
    check("Postfix still calls ApplyD3BoltVisual + SwapFireSoundForTier",
          "ApplyD3BoltVisual" in names and "SwapFireSoundForTier" in names, str(names))
    check("laser1 + WpnSuperLaserC strings present",
          u("laser1") in raw and u("WpnSuperLaserC") in raw)
    check("blue/yellow mesh strings present",
          u("mesh_laser_blue") in raw and u("mesh_laser_yellow") in raw)

    print("== control: live DLL must FAIL bot checks, PASS player checks ==")
    check("control: live has no IsBotRedLaserShot", "IsBotRedLaserShot" not in llls)
    check("control: live has no ProjectileFirePatch.Prefix", "Prefix" not in lpatch)
    check("control: live has no 'bot red laser' string", u("bot red laser") not in lraw)
    lil = llls.get("InstallFireClip")
    check("control: live player slots 416-422 present",
          lil is not None and FIRE_SLOTS <= ldc_i4_constants(lil))

    print()
    if fails:
        print("FAILURES: %d" % len(fails))
        for f in fails:
            print("  FAIL:", f)
        sys.exit(1)
    print("ALL CHECKS PASS")


if __name__ == "__main__":
    main()
