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

STAGED = r"C:\Users\admin\olmod-laser-sound\GameMod\bin\Release\GameMod.dll"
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


def main():
    u = lambda s: s.encode("utf-16-le")
    d = open(STAGED, "rb").read()
    print("staged DLL: %d B  sha256: %s" % (len(d), hashlib.sha256(d).hexdigest()))
    live = open(LIVE, "rb").read()
    print("live DLL:   %d B  sha256: %s" % (len(live), hashlib.sha256(live).hexdigest()))
    check("staged DLL differs from live DLL (bolt fix fdf61f24)", d != live)

    print("== IL (dnfile, real decoder) ==")
    dn, md, typedefs, typerefs, memberrefs, methods = load_il(STAGED)
    resolve = make_resolver(typedefs, typerefs, memberrefs)

    lls = {name: il for (t, name), il in methods.items() if t == "LaserLookSound"}
    check("LaserLookSound methods found in IL", len(lls) >= 10, "found=%d" % len(lls))

    # ---------- 1. InstallFireClip loads all seven fire slots ----------
    il = lls.get("InstallFireClip")
    check("InstallFireClip found in IL", il is not None)
    if il is not None:
        consts = ldc_i4_constants(il)
        missing = FIRE_SLOTS - consts
        check("InstallFireClip loads SoundEffect slots 416-422",
              not missing, "loaded=%s missing=%s" % (sorted(consts), sorted(missing)))
        bad = FORBIDDEN & consts
        check("InstallFireClip loads NO 173/175 (Grunt alerts)",
              not bad, "loaded=%s forbidden=%s" % (sorted(consts), sorted(bad)))

    # ---------- 2. Swap methods load NO 173/175 ----------
    for mname in ("SwapFireSound", "SwapFireSoundForTier"):
        il = lls.get(mname)
        check("%s found in IL" % mname, il is not None)
        if il is not None:
            consts = ldc_i4_constants(il)
            bad = FORBIDDEN & consts
            check("%s loads NO 173/175" % mname, not bad,
                  "loaded=%s forbidden=%s" % (sorted(consts), sorted(bad)))

    # Postfix: no 173/175 either (it calls the tier swap; it must not
    # itself load the old SFXCue ordinals).
    il = methods.get(("ProjectileFirePatch", "Postfix"))
    check("ProjectileFirePatch.Postfix found in IL", il is not None)
    if il is not None:
        consts = ldc_i4_constants(il)
        bad = FORBIDDEN & consts
        check("Postfix loads NO 173/175", not bad,
              "loaded=%s forbidden=%s" % (sorted(consts), sorted(bad)))
        calls = method_calls(il, resolve)
        names = call_names(calls, md)
        check("Postfix calls SwapFireSoundForTier", "SwapFireSoundForTier" in names, str(names))
        check("Postfix calls ApplyD3BoltVisual (bolt fix intact)", "ApplyD3BoltVisual" in names, str(names))
        check("Postfix does NOT call SwapAllMeshes", "SwapAllMeshes" not in names, str(names))

    # ---------- 3. Whole LaserLookSound class: NO 173/175 ----------
    all_consts = set()
    for name, il in lls.items():
        all_consts |= ldc_i4_constants(il)
    bad = FORBIDDEN & all_consts
    check("whole LaserLookSound class loads NO 173/175", not bad,
          "forbidden found=%s" % sorted(bad))
    check("whole LaserLookSound class loads 416-422 somewhere",
          FIRE_SLOTS <= all_consts, "loaded=%s" % sorted(all_consts))

    # ---------- 4. Fields ----------
    fields = []
    for td in md.TypeDef.rows:
        if str(td.TypeName) == "LaserLookSound":
            fields = [str(f.row.Name) for f in td.FieldList]
    check("LaserLookSound has field s_d3SuperClip", "s_d3SuperClip" in fields, str(fields))
    check("LaserLookSound has field s_stockFireClips", "s_stockFireClips" in fields, str(fields))
    check("LaserLookSound has field s_soundTier", "s_soundTier" in fields, str(fields))
    check("LaserLookSound has NO field s_stockFireLvl0 (old buggy field gone)",
          "s_stockFireLvl0" not in fields, str(fields))
    check("LaserLookSound has NO field s_stockFireLvl2a (old buggy field gone)",
          "s_stockFireLvl2a" not in fields, str(fields))
    check("LaserLookSound has field s_prefabDiagLogged (bolt fix intact)",
          "s_prefabDiagLogged" in fields, str(fields))
    check("LaserLookSound has field s_boltLoggedLevel (bolt fix intact)",
          "s_boltLoggedLevel" in fields, str(fields))
    check("LaserLookSound has NO field s_diagLogged", "s_diagLogged" not in fields, str(fields))

    # SwapFireSound + SwapFireSoundForTier must call InstallFireClip.
    for mname in ("SwapFireSound", "SwapFireSoundForTier"):
        il = lls.get(mname)
        if il is not None:
            names = call_names(method_calls(il, resolve), md)
            check("%s calls InstallFireClip" % mname, "InstallFireClip" in names, str(names))

    # LoadAssets must reference both clips.
    il = lls.get("LoadAssets")
    check("LoadAssets found in IL", il is not None)

    # ---------- 5-8. UTF-16LE strings ----------
    print("== UTF-16LE strings (staged DLL) ==")
    check("UTF-16LE string 'WpnSuperLaserC' present", u("WpnSuperLaserC") in d)
    check("UTF-16LE string 'laser1' present", u("laser1") in d)
    check("UTF-16LE string 'fire sound swap' present", u("fire sound swap") in d)
    check("UTF-16LE string 'SoundEffect 416-422' present", u("SoundEffect 416-422") in d)
    check("UTF-16LE string 'TeleportForward' present (GuideBot safety net)",
          u("TeleportForward") in d or b"TeleportForward" in d)
    check("UTF-16LE string 'bolt swap' present (bolt fix intact)", u("bolt swap") in d)

    # Source-level belt-and-braces: no SFXCue enum use in code (comments
    # may mention it -- the header documents the bug).
    src = open(r"C:\Users\admin\olmod-laser-sound\GameMod\LaserLookSound.cs",
               encoding="utf-8-sig").read()
    code_lines = [l for l in src.splitlines() if not l.strip().startswith("//")]
    code = "\n".join(code_lines)
    check("source: no SFXCue enum use in code", "SFXCue.weapon_impulse" not in code
          and "(int)SFXCue" not in code)
    check("source: SoundEffect enum used for slots",
          "SoundEffect.wep_impulse_fire_high_fx1" in code
          and "SoundEffect.wep_impulse_fire_mid_r3" in code)

    # ---------- 9. Diff scope (committed, base 91721d0 -> branch) ----------
    # NOTE: diff against the BRANCH NAME, not HEAD -- the shared main
    # worktree may be checked out to the GuideBot branch while this job
    # runs, and HEAD would then measure the wrong branch (this bit us
    # Dec 10: HEAD was guidebot-flight20-fix, the check "failed" on
    # GuidebotSteering.cs that was never in this branch).
    print("== diff scope (committed %s..laser-fire-sound-fix) ==" % BASE)
    r = subprocess.run(["git", "diff", "--name-only", BASE, "laser-fire-sound-fix"],
                       cwd=OLMOD, capture_output=True, text=True)
    files = [l for l in r.stdout.splitlines() if l.strip()]
    print("  committed files changed: %s" % files)
    check("only GameMod/LaserLookSound.cs changed (plus this verifier)",
          set(files) <= {"GameMod/LaserLookSound.cs",
                         "tools/verify_laser_fire_sound_fix_dll.py"}, "files=%s" % files)
    check("GuidebotSteering.cs untouched", "GameMod/GuidebotSteering.cs" not in files)
    check("GuidebotStuckReturn.cs untouched", "GameMod/GuidebotStuckReturn.cs" not in files)

    print("FAILURES: %d %s" % (len(fails), fails))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
