#!/usr/bin/env python3
"""Verifier: Dec 22 2026 evening switches remainder.

Jason L3 flight on bundle 330ece86: RadioDoorSwitch1/2
(lukeleverswitch) + RadioToggle1-4 (handleswitch) stock
again; log grafted 0 of 7, preload 0 textures donor=False
antliteDonor=True.

Independent checks (not the fix's own assumptions):
S1 census live L1-L15 sidecars: stock switches by model,
   every one graftable (model in SwitchGraftData, or
   cooling gname fallback cool00/cool10) -> remainder 0.
S2 poc bundle container reachability: switch textures +
   mat_prop_newswitch_0 are NOT container assets (the
   LoadAsset mechanism that failed), moving_3 IS (control
   that loaded in flight); harvest simulation over all
   poc materials reaches L3 switch textures; missing
   texture earmark list exact.
S3 built DLL strings vs live DLL bad control (live lacks
   harvest/cooling, built has them).
S4 source guards: Preload merge (no cache Clear), donor
   fallback chain, ModelForRecord cooling fallback.
ASCII only. Exit 0 = PASS.
"""
import collections
import json
import re
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
FAILS = []


def check(name, cond, detail=""):
    print("%s %s%s" % ("PASS" if cond else "FAIL", name,
                       (" -- " + detail) if detail else ""))
    if not cond:
        FAILS.append(name)


def main():
    dll = base = None
    if "--dll" in sys.argv:
        dll = sys.argv[sys.argv.index("--dll") + 1]
    if "--base-dll" in sys.argv:
        base = sys.argv[sys.argv.index("--base-dll") + 1]

    data_cs = (REPO / "GameMod" / "SwitchGraftData.cs").read_text()
    graft_models = set(re.findall(r'Name = "([^"]+)"', data_cs))
    print("graft models:", sorted(graft_models))
    check("13 graft models incl cool00/cool10",
          len(graft_models) == 13 and
          "cool00.oof" in graft_models and
          "cool10.oof" in graft_models)

    print("== S1 census L1-L15 ==")
    root = Path(r"C:\Program Files (x86)\Steam\steamapps"
                r"\common\Overload\DLC")
    stock = collections.Counter()
    remainder = []
    total = 0
    per_level = {}
    for n in range(1, 16):
        p = root / ("d3_sp_level%02d-sidecar.json" % n)
        if not p.exists():
            check("sidecar L%d exists" % n, False)
            continue
        sc = json.loads(p.read_text())
        st = [s for s in sc.get("switches", [])
              if s.get("carrier") == "stock"]
        per_level[n] = len(st)
        total += len(st)
        for s in st:
            model = (s.get("model") or "null").lower()
            stock[model] += 1
            graftable = model in graft_models or (
                s.get("gname") == "Cooling Control L6-1") or (
                s.get("gname") == "Cooling Control L6-2")
            if not graftable:
                remainder.append((n, s["name"], s.get("gname"),
                                  s.get("model")))
    print("stock per level:", per_level)
    print("stock by model:", dict(stock), "total", total)
    check("stock total 94", total == 94, str(total))
    check("stock remainder 0", not remainder, str(remainder))
    check("cooling null-model 5 covered by gname fallback",
          stock.get("null") == 5)

    print("== S2 poc container reachability + harvest ==")
    import UnityPy
    env = UnityPy.load(
        r"C:\ProgramData\Revival\Overload\poc\windows\poc")
    objs = {o.path_id: o for o in env.objects}

    def nm(o):
        try:
            return o.read().m_Name
        except Exception:
            return "?"

    container = []
    for o in env.objects:
        if o.type.name == "AssetBundle":
            container = [k for k, v in o.read().m_Container]
    cont = set(k.lower() for k in container)
    for asset in ["assets/textures/prop_tex_warning1.png",
                  "assets/textures/prop_tex_greycap.png",
                  "assets/textures/prop_tex_antlite000.png",
                  "assets/materials/mat_prop_newswitch_0.mat"]:
        check("NOT container (LoadAsset fails): " + asset,
              asset not in cont)
    check("container control mat_prop_newswitch_moving_3",
          "assets/materials/mat_prop_newswitch_moving_3.mat"
          in cont)
    check("container control prop_tex_funkyeffect5",
          "assets/textures/prop_tex_funkyeffect5.png" in cont)

    # Harvest simulation: every material in poc -> textures.
    # Runtime harvests container mats + poc prefab renderer
    # mats + scene renderer mats (subset of all poc mats
    # plus level mats); L3 textures must be in the poc set.
    harvested = set()
    for o in env.objects:
        if o.type.name != "Material":
            continue
        d = o.read()
        try:
            for prop, et in d.m_SavedProperties.m_TexEnvs:
                pid = et.m_Texture.m_PathID
                if pid in objs:
                    harvested.add(nm(objs[pid]).lower())
        except Exception:
            pass
    for tex in ["prop_tex_warning1", "prop_tex_greycap",
                "prop_tex_antlite000", "prop_tex_tugmagnet",
                "prop_tex_switchcautionstripe"]:
        check("harvest reaches " + tex, tex in harvested)
    missing = [t for t in ["blueplasma", "cedlogobiege",
                           "cedlogobiege2", "metalpanel02x",
                           "metalpanel06x", "metalpanel07x",
                           "p-covfloor3"]
               if "prop_tex_" + t not in harvested]
    check("missing texture earmark exact (7)",
          len(missing) == 7, str(missing))

    print("== S3 DLL strings, live = bad control ==")
    if not dll or not base:
        check("dll args given", False,
              "--dll and --base-dll required")
    else:
        built = Path(dll).read_bytes()
        based = Path(base).read_bytes()
        for s in ["cool00.oof", "cool10.oof", "harvested",
                  "scene harvest", "Cooling Control L6-1"]:
            check("built DLL has " + s,
                  s.encode("utf-16le") in built)
            check("BAD live DLL lacks " + s,
                  s.encode("utf-16le") not in based)

    print("== S4 source guards ==")
    src = (REPO / "GameMod" / "SwitchGraft.cs").read_text()
    preload = src[src.index("internal static void Preload()"):]
    preload = preload[:preload.index("private static Material"
                                     " MaterialFor")]
    check("Preload does not clear caches",
          "s_textures.Clear()" not in preload and
          "s_donor = null" not in preload)
    check("prefab harvest present",
          "LoadAllAssets<GameObject>" in src and
          "HarvestGameObject" in src)
    check("scene harvest present", "HarvestScene" in src)
    check("donor fallback carrierDonor",
          "carrierDonor" in src)
    check("cooling gname fallback",
          'ModelFor("cool00.OOF")' in src and
          'ModelFor("cool10.OOF")' in src)
    check("graft does not require s_donor alone",
          "if (s_donor == null)\n                        return false"
          not in src)

    print("FAILS: %d" % len(FAILS))
    for f in FAILS:
        print("  FAIL " + f)
    return 0 if not FAILS else 1


if __name__ == "__main__":
    sys.exit(main())
