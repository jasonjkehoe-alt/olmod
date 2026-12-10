#!/usr/bin/env python3
"""Verifier for the D3 laser BOLT FIX DLL (Dec 9-10, 2026, Part B).

Runs on DarkCort (dnfile is installed there). Checks the STAGED DLL
(C:\\Users\\admin\\olmod\\GameMod\\bin\\Release\\GameMod.dll) at the IL
level -- measures differently from the fix (not a string-only check,
not a re-read of the source).

Checks:
  1. LaserLookSound references "_quad1", "_quad2", "_mesh"
     (string literals in the metadata).
  2. LaserLookSound calls Quaternion.get_identity, Vector3.get_one,
     GameObject.SetActive, Transform.Find (the transform reset).
  3. LaserLookSound uses the split diagnostic fields
     s_prefabDiagLogged / s_boltLoggedLevel (and NOT the old shared
     s_diagLogged as a field).
  4. ProjectileFirePatch.Postfix calls ApplyD3BoltVisual (not
     SwapAllMeshes) and calls TintTrail.
  5. SwapPrefabAndPooled calls ApplyD3BoltVisual + RestoreStockBoltVisual.
  6. TintTrail reads m_trail_effect_pe and calls
     ParticleElement.SetParticleStartColor.
  7. UTF-16LE strings: Autopilot (ENGAGED/RELEASED funnel) + laser
     rework (D3LaserLook, mesh_laser_blue, mesh_superlaser_item,
     bolt swap) + new fix strings (_quad1, _quad2, _mesh) all present;
     TeleportForward present (GuideBot safety net untouched).
  8. Diff scope: only GameMod/LaserLookSound.cs changed in OLMod
     (GuidebotSteering.cs / GuidebotStuckReturn.cs untouched).
Usage: python verify_laser_bolt_fix_dll.py
Requires dnfile.
"""
import hashlib
import struct
import subprocess
import sys

import dnfile

STAGED = r"C:\Users\admin\olmod\GameMod\bin\Release\GameMod.dll"
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
OLMOD = r"C:\Users\admin\olmod"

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


def scan_tokens(il, opcode):
    i = 0
    while i + 5 <= len(il):
        if il[i] == opcode:
            yield (i, struct.unpack_from("<I", il, i + 1)[0])
            i += 5
        else:
            i += 1


def scan_ldc_i4_s(il):
    i = 0
    while i + 2 <= len(il):
        if il[i] == 0x1F:
            yield (i, il[i + 1])
            i += 2
        else:
            i += 1


def method_calls(il, resolve):
    res = []
    for off, tok in scan_tokens(il, 0x28):
        res.append((off, "call", resolve(tok)))
    for off, tok in scan_tokens(il, 0x6F):
        res.append((off, "callvirt", resolve(tok)))
    for off, tok in scan_tokens(il, 0xD0):
        res.append((off, "ldtoken", resolve(tok)))
    for off, tok in scan_tokens(il, 0x7E):
        res.append((off, "ldsfld", resolve(tok)))
    for off, tok in scan_tokens(il, 0x7B):
        res.append((off, "ldfld", resolve(tok)))
    for off, val in scan_ldc_i4_s(il):
        res.append((off, "ldc.i4.s", val))
    res.sort()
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
    check("staged DLL differs from live DLL", d != live)

    # ---------- 1. string literals (metadata, UTF-8) ----------
    # NOTE: "_quad1"/"_quad2"/"_mesh"/"m_trail_effect_pe" are C# string
    # LITERALS (passed to Transform.Find / GetField), so they live in
    # the #US heap as UTF-16, NOT as UTF-8 metadata -- they are checked
    # in section 7. This section is for method/field TYPE names, which
    # ARE UTF-8 metadata.
    print("== 1. identifiers (metadata, UTF-8) ==")
    for s in ("ApplyD3BoltVisual", "RestoreStockBoltVisual", "TintTrail",
              "SetParticleStartColor", "s_prefabDiagLogged",
              "s_boltLoggedLevel", "TeleportForward"):
        check("metadata identifier %r present" % s, s.encode() in d)

    # ---------- 2-6. IL ----------
    print("== 2-6. IL (dnfile) ==")
    dn, md, typedefs, typerefs, memberrefs, methods = load_il(STAGED)
    resolve = make_resolver(typedefs, typerefs, memberrefs)

    # Collect all LaserLookSound method IL.
    lls = {name: il for (t, name), il in methods.items() if t == "LaserLookSound"}
    check("LaserLookSound methods found in IL", len(lls) >= 10, "found=%d" % len(lls))
    all_calls = []
    for name, il in lls.items():
        all_calls.extend(method_calls(il, resolve))
    all_names = call_names(all_calls, md)
    all_txt = " | ".join(str(x) for x in all_names)
    check("LaserLookSound calls Quaternion.get_identity",
          any("Quaternion::get_identity" in str(t) for _, _, t in all_calls), all_txt[:150])
    check("LaserLookSound calls Vector3.get_one",
          any("Vector3::get_one" in str(t) for _, _, t in all_calls), all_txt[:150])
    check("LaserLookSound calls Vector3.get_zero",
          any("Vector3::get_zero" in str(t) for _, _, t in all_calls), all_txt[:150])
    check("LaserLookSound calls GameObject.SetActive",
          any("GameObject::SetActive" in str(t) for _, _, t in all_calls), all_txt[:150])
    check("LaserLookSound calls Transform.Find",
          any("Transform::Find" in str(t) for _, _, t in all_calls), all_txt[:150])
    check("LaserLookSound calls ParticleElement.SetParticleStartColor",
          any("ParticleElement::SetParticleStartColor" in str(t) for _, _, t in all_calls), all_txt[:150])

    # Postfix must call ApplyD3BoltVisual and TintTrail, NOT SwapAllMeshes.
    il = methods.get(("ProjectileFirePatch", "Postfix"))
    check("ProjectileFirePatch.Postfix found in IL", il is not None)
    if il is not None:
        calls = method_calls(il, resolve)
        names = call_names(calls, md)
        check("Postfix calls ApplyD3BoltVisual", "ApplyD3BoltVisual" in names, str(names))
        check("Postfix calls TintTrail", "TintTrail" in names, str(names))
        check("Postfix does NOT call SwapAllMeshes", "SwapAllMeshes" not in names, str(names))
        check("Postfix calls IsYellow", "IsYellow" in names, str(names))

    # SwapPrefabAndPooled must call Apply + Restore.
    il = lls.get("SwapPrefabAndPooled")
    check("SwapPrefabAndPooled found in IL", il is not None)
    if il is not None:
        names = call_names(method_calls(il, resolve), md)
        check("SwapPrefabAndPooled calls ApplyD3BoltVisual", "ApplyD3BoltVisual" in names, str(names))
        check("SwapPrefabAndPooled calls RestoreStockBoltVisual", "RestoreStockBoltVisual" in names, str(names))
        check("SwapPrefabAndPooled does NOT call SwapAllMeshes", "SwapAllMeshes" not in names, str(names))

    # TintTrail reads m_trail_effect_pe via reflection: typeof(Projectile)
    # + GetField("m_trail_effect_pe", NonPublic|Instance) + GetValue.
    # (NOT a direct ldfld -- the field is private, so it is resolved
    # through FieldInfo.) The IL dump proves the pattern: ldtoken
    # Projectile, ldc.i4.s 36, callvirt GetField, then GetValue.
    il = lls.get("TintTrail")
    check("TintTrail found in IL", il is not None)
    if il is not None:
        calls = method_calls(il, resolve)
        txt = " | ".join("%s %s" % (op, tgt) for _, op, tgt in calls)
        check("TintTrail calls Type.GetField (reflection)",
              any("System.Type::GetField" in str(tgt) for _, _, tgt in calls), txt[:250])
        check("TintTrail passes BindingFlags 36 (NonPublic|Instance)",
              any(op == "ldc.i4.s" and tgt == 36 for _, op, tgt in calls), txt[:250])
        check("TintTrail calls FieldInfo.GetValue",
              any("FieldInfo::GetValue" in str(tgt) for _, _, tgt in calls), txt[:250])
        check("TintTrail calls ParticleElement.SetParticleStartColor",
              any("ParticleElement::SetParticleStartColor" in str(tgt) for _, _, tgt in calls), txt[:250])

    # Split diagnostic fields: the FIELD table must have
    # s_prefabDiagLogged + s_boltLoggedLevel and NOT s_diagLogged.
    fields = []
    for td in md.TypeDef.rows:
        if str(td.TypeName) == "LaserLookSound":
            fields = [str(f.row.Name) for f in td.FieldList]
    check("LaserLookSound has field s_prefabDiagLogged", "s_prefabDiagLogged" in fields, str(fields))
    check("LaserLookSound has field s_boltLoggedLevel", "s_boltLoggedLevel" in fields, str(fields))
    check("LaserLookSound has NO field s_diagLogged", "s_diagLogged" not in fields, str(fields))
    check("LaserLookSound has NO field s_stockBoltMesh", "s_stockBoltMesh" not in fields)
    check("LaserLookSound has NO field s_stockPrefabMeshes", "s_stockPrefabMeshes" not in fields)

    # ---------- 7. UTF-16LE strings ----------
    # String LITERALS live in the #US heap as UTF-16. "TeleportForward"
    # is a METHOD name (UTF-8 metadata), checked in section 1.
    print("== 7. UTF-16LE strings (staged DLL) ==")
    for s in ("ENGAGED funnel", "RELEASED funnel",
              "D3LaserLook", "mesh_laser_blue", "mesh_superlaser_item",
              "bolt swap", "_quad1", "_quad2", "_mesh",
              "m_trail_effect_pe"):
        check("UTF-16LE string %r present" % s, u(s) in d)

    # ---------- 8. diff scope ----------
    print("== 8. diff scope (OLMod) ==")
    r = subprocess.run(["git", "diff", "--name-only"], cwd=OLMOD,
                       capture_output=True, text=True)
    files = [l for l in r.stdout.splitlines() if l.strip()]
    print("  OLMod tracked-modified: %s" % files)
    check("only GameMod/LaserLookSound.cs changed",
          files == ["GameMod/LaserLookSound.cs"], "files=%s" % files)
    check("GuidebotSteering.cs untouched", "GameMod/GuidebotSteering.cs" not in files)
    check("GuidebotStuckReturn.cs untouched", "GameMod/GuidebotStuckReturn.cs" not in files)

    print("FAILURES: %d %s" % (len(fails), fails))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
