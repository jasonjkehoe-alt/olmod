#!/usr/bin/env python3
"""Verifier for the Gyro red-laser VISUAL fix (Dec 11, 2026).

The Dec 11 bot-red-laser build passed a 35/35 IL verifier yet flew as
a big yellowish blob: placed Gyros fire proj_enemy_vulcan, whose
material (laser_projectile5, stock laser shader) takes its visible
colour from _CoreColor (orange-yellow, _CoreStrength 89) + _TintColor,
with _MainTex as the streak shape. RedClone set only _TintColor and
dropped the texture, leaving an untextured orange-yellow quad blob.

This verifier measures differently from the fix: it reads the REAL
prefab/material/shader data (UnityPy over resources.assets + the poc
bundle), decodes RedClone's IL instruction-by-instruction (dnfile
operand walker) to learn which material properties the DLL actually
writes, and computes the resulting bolt colours per material family.
It must FAIL on the pre-fix live DLL (9a904638...) and PASS on the
staged fix, with the player-bolt and Swatter controls passing on both.

Usage: python verify_gyro_red_visual.py <GameMod.dll> [...]
Exit 0 iff every given DLL passes every check.
Requires dnfile + UnityPy (both on DarkCort).
"""
import hashlib
import os
import struct
import sys

import dnfile
import UnityPy

DATA = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data"
POC = r"C:\ProgramData\Revival\Overload\poc\windows\poc"

fails = []


def check(name, ok, detail=""):
    print("  %-72s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok:
        fails.append(name)


# ---------- real material data ----------

def mat_info(mat):
    declared = []
    try:
        declared = [p.m_Name for p in mat.m_Shader.read().m_ParsedForm.m_PropInfo.m_Props]
    except Exception:
        pass
    colors = {}
    for name, col in mat.m_SavedProperties.m_Colors:
        colors[name] = (col.r, col.g, col.b, col.a)
    texes = {}
    for name, texenv in mat.m_SavedProperties.m_TexEnvs:
        try:
            texes[name] = texenv.m_Texture.read().m_Name if texenv.m_Texture.path_id else None
        except Exception:
            texes[name] = "<unresolved>"
    floats = dict(mat.m_SavedProperties.m_Floats)
    return {"name": mat.m_Name, "declared": declared, "colors": colors,
            "texes": texes, "floats": floats}


def load_materials():
    env = UnityPy.load(os.path.join(DATA, "resources.assets"))
    mats = {}
    for obj in env.objects:
        if obj.type.name == "Material":
            m = obj.read()
            if m.m_Name in ("laser_projectile5", "laser_projectile4",
                            "emissive_hdr_lancer"):
                mats[m.m_Name] = mat_info(m)
    penv = UnityPy.load(POC)
    for obj in penv.objects:
        if obj.type.name == "Material":
            m = obj.read()
            if m.m_Name in ("mat_laser_blue_0", "mat_laser_blue_1",
                            "mat_laser_blue_2"):
                mats[m.m_Name] = mat_info(m)
    return mats


# ---------- IL decoding (same walker as verify_bot_red_laser_dll.py) ----------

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
        if size == -1:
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


def load_methods(path):
    dn = dnfile.dnPE(path)
    md = dn.net.mdtables
    raw = open(path, "rb").read()
    memberrefs = {}
    for i, mr in enumerate(md.MemberRef.rows, start=1):
        memberrefs[i] = str(mr.Name)
    methods = {}
    for td in md.TypeDef.rows:
        if str(td.TypeName) != "LaserLookSound":
            continue
        for idx in td.MethodList:
            m = idx.row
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
            methods[str(m.Name)] = il
    return dn, memberrefs, methods


def redclone_writes(dn, memberrefs, il):
    """Ordered [(property, call)] for HasProperty/SetColor/SetTexture
    calls in RedClone, property from the preceding ldstr."""
    seq = []
    last_str = None
    for off, op, operand in decode_il(il):
        if op == 0x72 and len(operand) == 4:  # ldstr
            tok = struct.unpack("<I", operand)[0]
            try:
                last_str = str(dn.net.user_strings.get(tok & 0xFFFFFF))
            except Exception:
                last_str = None
        elif op in (0x28, 0x6F) and len(operand) == 4:  # call/callvirt
            tok = struct.unpack("<I", operand)[0]
            table = (tok >> 24) & 0xFF
            row = tok & 0xFFFFFF
            name = memberrefs.get(row, "?") if table == 0x0A else "?"
            if name in ("HasProperty", "SetColor", "SetTexture"):
                seq.append((last_str, name))
    return seq


def ldc_i4_constants(il):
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


def field_refs(dn, il):
    md = dn.net.mdtables
    names = set()
    for _, op, operand in decode_il(il):
        if op in (0x7B, 0x7E) and len(operand) == 4:  # ldfld/ldsfld
            tok = struct.unpack("<I", operand)[0]
            table = (tok >> 24) & 0xFF
            row = tok & 0xFFFFFF
            if table == 0x0A and row in range(1, len(md.MemberRef.rows) + 1):
                names.add(str(md.MemberRef.rows[row - 1].Name))
            elif table == 0x04 and row in range(1, len(md.Field.rows) + 1):
                names.add(str(md.Field.rows[row - 1].Name))
    return names


def red_dominant(c):
    return c is not None and c[0] > 0.9 and c[1] < 0.2 and c[2] < 0.2


RED = (1.0, 0.08, 0.05, 1.0)


def verify_dll(path, mats):
    raw = open(path, "rb").read()
    print("== %s (%d B, sha256 %s) ==" % (
        path, len(raw), hashlib.sha256(raw).hexdigest()))
    dn, memberrefs, methods = load_methods(path)
    il = methods.get("RedClone")
    check("RedClone present", il is not None)
    if il is None:
        return
    seq = redclone_writes(dn, memberrefs, il)
    print("  RedClone property writes in IL order: %s" % (seq,))
    sets = set(p for p, c in seq if c == "SetColor")
    drops = [i for i, (p, c) in enumerate(seq)
             if c == "SetTexture" and p == "_MainTex"]
    core_at = [i for i, (p, c) in enumerate(seq)
               if c == "HasProperty" and p == "_CoreColor"]
    guarded = bool(drops and core_at and core_at[0] < drops[0])

    # Failing case: Gyro proj_enemy_vulcan / laser_projectile5.
    v = mats["laser_projectile5"]
    core = RED if "_CoreColor" in sets else v["colors"].get("_CoreColor")
    tint = RED if "_TintColor" in sets else v["colors"].get("_TintColor")
    check("gyro vulcan core ends red (stock core %s)" % (v["colors"].get("_CoreColor"),),
          red_dominant(core), "resulting core=%s" % (core,))
    check("gyro vulcan tint ends red", red_dominant(tint),
          "resulting tint=%s" % (tint,))
    check("gyro vulcan streak texture kept (drop guarded by _CoreColor)",
          guarded, "seq=%s" % (seq,))

    # Control: player blue bolt body (Standard shader, albedo family).
    b = mats["mat_laser_blue_1"]
    check("control player body: _Color reddened (declared=%s)" % (
        "_Color" in b["declared"],), "_Color" in sets)
    check("control player body: _EmissionColor reddened",
          "_EmissionColor" in sets)
    check("control player body: texture drop still present for albedo family",
          bool(drops))
    # Control: player blue star (tint-only shader).
    check("control player star: _TintColor reddened", "_TintColor" in sets)

    # Control: Swatter exclusion + gate intact.
    gil = methods.get("IsBotRedLaserShot")
    check("IsBotRedLaserShot present", gil is not None)
    if gil is not None:
        consts = ldc_i4_constants(gil)
        check("gate types beam/vulcan/impulse (14/19/23) + ENEMY (1)",
              {14, 19, 23, 1} <= consts, "loaded=%s" % sorted(consts))
        check("control Swatter excluded (reads AI_robot_no_move)",
              "AI_robot_no_move" in field_refs(dn, gil),
              "fields=%s" % sorted(field_refs(dn, gil)))


def main():
    if len(sys.argv) < 2:
        print("usage: verify_gyro_red_visual.py <GameMod.dll> [...]")
        sys.exit(2)
    mats = load_materials()
    print("== real material data ==")
    for name in ("laser_projectile5", "laser_projectile4",
                 "emissive_hdr_lancer", "mat_laser_blue_0",
                 "mat_laser_blue_1", "mat_laser_blue_2"):
        m = mats.get(name)
        if m is None:
            check("material %s found" % name, False)
            continue
        print("  %s declared=%s colors=%s texes=%s" % (
            name, m["declared"], m["colors"],
            {k: v for k, v in m["texes"].items() if v}))
    v = mats["laser_projectile5"]
    check("premise: vulcan shader declares _CoreColor, not _Color/_EmissionColor",
          "_CoreColor" in v["declared"] and "_Color" not in v["declared"]
          and "_EmissionColor" not in v["declared"], str(v["declared"]))
    check("premise: vulcan stock core is orange-yellow (g>0.4)",
          v["colors"]["_CoreColor"][1] > 0.4, str(v["colors"]["_CoreColor"]))
    for path in sys.argv[1:]:
        verify_dll(path, mats)
    print()
    if fails:
        print("FAILURES: %d" % len(fails))
        for f in fails:
            print("  FAIL:", f)
        sys.exit(1)
    print("ALL CHECKS PASS")


if __name__ == "__main__":
    main()
