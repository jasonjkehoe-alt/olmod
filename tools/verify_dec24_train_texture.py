#!/usr/bin/env python3
"""Dec 24 2026 train-texture verifier.

Entry: fresh L4 train spawn material census. Bad control =
deployed 6960430F resolution (poc census + old MaterialFor
donor-inherit): train submeshes 188 newtrainside + 20
trainwindows missing in poc -> donor caution stripe, 68
warning1 -> hazard; hazard-family 276/276 tris = Jason's
"hazard texture across all of it". Staged: embedded real
D3 textures in DLL resources, distinct per submodel;
MaterialFor clears donor texture on MISSING; cars second
case; L5 MatcenD3Bot poc-bundle snapshot merge (entity_
enemy_RecoilB in poc, absent from level-ref snapshot).
Harmony targets + smoke L1-L6 staged DLL vs live sidecars.
ASCII only. No destructive work dirs.
"""
import hashlib
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
STAGED = Path(r"D:\dec24-train-texture-staged\GameMod.dll")
ROLLBACK = Path(
    r"D:\dec24-train-texture-staged\GameMod-rollback-6960430f.dll")
LIVE = Path(r"C:\Program Files (x86)\Steam\steamapps\common"
            r"\Overload\olmod-0.5.14\GameMod.dll")
POC = Path(r"C:\ProgramData\Revival\Overload\poc\windows\poc")
CONV = Path(r"D:\dec24-traintex-conv-wt")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
FAILS = []


def check(label, ok, detail=""):
    print("  %-62s %s %s" % (label, "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(label)


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest().upper()


def graft_models(fn):
    s = (ROOT / "GameMod" / fn).read_text(errors="replace")
    out = {}
    for name, tx in re.findall(
            r'new Model \{ Name = "([^"]+)",\s+'
            r'Textures = new\[\] \{([^}]*)\}', s):
        seg = s[s.index('Name = "%s"' % name):]
        nxt = seg.find("new Model", 10)
        if nxt > 0:
            seg = seg[:nxt]
        parts = []
        for pm in re.finditer(
                r'SubTex = new\[\] \{([^}]*)\},\s+'
                r'SubTriCounts = new\[\] \{([^}]*)\}', seg):
            sub = [int(v) for v in pm.group(1).split(",")
                   if v.strip()]
            cnt = [int(v) for v in pm.group(2).split(",")
                   if v.strip()]
            parts.append((sub, cnt))
        out[name] = (re.findall(r'"([^"]*)"', tx), parts)
    return out


def main():
    print("train texture verifier staged=%s" % STAGED)
    check("staged DLL exists", STAGED.exists())
    check("rollback is deployed 6960430F",
          sha(ROLLBACK).startswith("6960430F"), sha(ROLLBACK))
    check("live DLL untouched 6960430F (stage only)",
          sha(LIVE).startswith("6960430F"), sha(LIVE))
    check("staged DLL differs from live",
          sha(STAGED) != sha(LIVE), sha(STAGED))

    import UnityPy
    env = UnityPy.load(str(POC))
    poc_tex = set()
    poc_gos = set()
    donor_main = None
    id2name = {}
    for obj in env.objects:
        if obj.type.name == "Texture2D":
            try:
                n = obj.read().m_Name
                poc_tex.add(n.lower())
                id2name[obj.path_id] = n
            except Exception:
                pass
        elif obj.type.name == "GameObject":
            try:
                poc_gos.add(obj.read().m_Name)
            except Exception:
                pass
    for obj in env.objects:
        if obj.type.name == "Material":
            try:
                d = obj.read()
                if d.m_Name.lower() == "mat_prop_newswitch_0":
                    for k, v in d.m_SavedProperties.m_TexEnvs:
                        if k == "_MainTex":
                            donor_main = id2name.get(
                                v.m_Texture.m_PathID)
            except Exception:
                pass
    check("donor mat_prop_newswitch_0 main tex is caution "
          "stripe", donor_main ==
          "prop_tex_switchcautionstripe", str(donor_main))

    def present(t):
        k = t.lower().replace(" ", "_")
        return (("prop_tex_" + k) in poc_tex or k in poc_tex
                or t.lower() in poc_tex)

    models = {}
    for fn in ("VehicleGraftData.cs", "DoorGraftData.cs",
               "SwitchGraftData.cs"):
        models.update(graft_models(fn))
    distinct = set()
    for textures, _ in models.values():
        distinct.update(t.lower() for t in textures)
    missing = sorted(t for t in distinct if not present(t))
    check("graft texture census 63 distinct / 45 missing "
          "in poc", len(distinct) == 63 and len(missing) == 45,
          "distinct=%d missing=%d" % (len(distinct),
                                      len(missing)))

    # Bad control census: deployed resolution.
    for model, expect_hazard in (("newsubtrain.oof", 276),
                                 ("car(green).oof", 12)):
        textures, parts = models[model]
        hazard = total = 0
        census = {}
        for sub, cnt in parts:
            for si, c in zip(sub, cnt):
                tris = c // 3
                if tris == 0:
                    continue
                t = textures[si]
                resolved = t if present(t) else \
                    "switchcautionstripe(donor-inherit)"
                census[resolved] = census.get(resolved, 0) + tris
                total += tris
                if resolved.startswith("switchcaution") or \
                        resolved == "warning1":
                    hazard += tris
        print("  BAD %s census %s hazard %d/%d"
              % (model, census, hazard, total))
        check("bad control %s hazard tris" % model,
              hazard == expect_hazard,
              "%d/%d" % (hazard, total))

    # Staged embedded resources via reflection harness.
    tmp = tempfile.mkdtemp(prefix="traintex_")
    harness = os.path.join(tmp, "res.cs")
    Path(harness).write_text(
        "using System;using System.Reflection;\n"
        "class V{static int Main(string[] a){"
        "Assembly g=Assembly.LoadFrom(a[0]);"
        "foreach(string n in g.GetManifestResourceNames())"
        "Console.WriteLine(n);return 0;}}")
    exe = os.path.join(tmp, "res.exe")
    r = subprocess.run([CSC, "/nologo", "/out:" + exe, harness],
                       capture_output=True, text=True)
    check("resource harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-200:])
    resources = []
    if r.returncode == 0:
        for dll, label in ((ROLLBACK, "bad"), (STAGED, "staged")):
            r = subprocess.run([exe, str(dll)],
                               capture_output=True, text=True)
            names = [l.strip() for l in r.stdout.splitlines()
                     if "graft_tex_" in l]
            print("  %s DLL graft_tex resources %d"
                  % (label, len(names)))
            if label == "bad":
                check("bad control DLL has 0 graft_tex "
                      "resources", len(names) == 0)
            else:
                resources = names
    check("staged DLL embeds 45 graft_tex resources",
          len(resources) == 45, str(len(resources)))
    for t in missing:
        key = t.replace(" ", "_")
        check("embedded graft_tex_%s" % key,
              any(n.endswith("graft_tex_%s.png" % key)
                  for n in resources))
    # Fixed census: every graft texture resolves poc|embedded.
    unresolved = [t for t in distinct if not present(t) and
                  not any(n.endswith(
                      "graft_tex_%s.png" % t.replace(" ", "_"))
                      for n in resources)]
    check("fixed: all 63 graft textures resolve "
          "(poc or embedded)", not unresolved, str(unresolved))
    textures, parts = models["newsubtrain.oof"]
    census = {}
    for sub, cnt in parts:
        for si, c in zip(sub, cnt):
            if c:
                census[textures[si]] = census.get(
                    textures[si], 0) + c // 3
    check("fixed train census distinct D3 textures",
          census == {"newtrainside": 188, "trainwindows": 20,
                     "warning1": 68}, str(census))

    # Source mechanism checks.
    sg = (ROOT / "GameMod" / "SwitchGraft.cs").read_text(
        errors="replace")
    check("MaterialFor always assigns mainTexture (null "
          "clears donor)", "mat.mainTexture = tex;" in sg)
    check("MaterialFor embedded loader order",
          "EmbeddedGraftTexture" in sg and
          "graft_tex_" in sg and "source=" in sg)
    check("MaterialFor MISSING loud + cleared",
          "MISSING (not in poc, not embedded)" in sg)
    dg = (ROOT / "GameMod" / "D3Graft.cs").read_text(
        errors="replace")
    check("D3Graft material census log",
          "textures \" + resolved" in dg or
          "resolved [" in dg)
    mb = (ROOT / "GameMod" / "MatcenD3BotFix.cs").read_text(
        errors="replace")
    check("L5 poc has entity_enemy_RecoilB",
          "entity_enemy_RecoilB" in poc_gos)
    check("MatcenD3Bot merges poc bundle prefabs",
          "poc bundle +" in mb and
          "LoadAllAssets<GameObject>" in mb)

    # Harmony targets on staged DLL.
    hh = ROOT / "tools" / "verify_harmony_targets_harness.cs"
    exe2 = os.path.join(tmp, "harmony.exe")
    r = subprocess.run([CSC, "/nologo", "/out:" + exe2, str(hh)],
                       capture_output=True, text=True)
    check("harmony harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-200:])
    if r.returncode == 0:
        r = subprocess.run([exe2, str(STAGED)],
                           capture_output=True, text=True)
        print("  " + r.stdout.strip())
        check("harmony targets FAILS 0",
              "FAILS 0" in r.stdout and r.returncode == 0)

    # Smoke L1-L6 staged DLL vs live sidecars (unchanged).
    gate = CONV / "tools" / "live_sidecar_smoke_gate.py"
    for lvl in range(1, 7):
        tag = "d3_sp_level%02d" % lvl
        r = subprocess.run(
            [sys.executable, str(gate), "--level", tag,
             "--dll", str(STAGED)],
            capture_output=True, text=True, errors="replace")
        tail = [l for l in r.stdout.splitlines()
                if "FAILS" in l or "REFUSED" in l]
        print("  smoke %s rc=%d %s" % (tag, r.returncode, tail))
        check("smoke %s staged FAILS 0" % tag,
              r.returncode == 0 and
              any("FAILS: 0" in l or "FAILS 0" in l
                  for l in tail))

    print("VERIFIER FAILS %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
