#!/usr/bin/env python3
"""Bolt load-timing verifier (Dec 14, 2026).

Cause: ApplyBoltVisual loaded mesh_laser_blue lazily at the first
driven shot, after PostLoadCleanup unloaded the poc bundle, so
LoadBoltAssets found nothing (log: "bolt assets missing
(mesh=False mats=False)") and the tinted stock core stood.
Fix: LoadBoltAssets in OnLevelLoad alongside LoadClips, inside
the bundle-still-loaded PostLoadCleanup Prefix window; ClearAll
resets the cache like the clips.

Independent checks: source structure (new vs live failing
control), deployed poc mesh/material bytes, stock proj_beam
core material control, deployed sidecar bolt recipes, built
DLL markers. Run on DarkCort (UnityPy available there).
"""
import argparse, json, pathlib, re, sys

FAIL = []
def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + (" | " + detail if detail else ""))
    if not ok:
        FAIL.append(name)

def body(src, sig):
    i = src.index(sig)
    j = src.index("{", i)
    depth = 0
    for k in range(j, len(src)):
        if src[k] == "{":
            depth += 1
        elif src[k] == "}":
            depth -= 1
            if depth == 0:
                return src[j:k + 1]
    raise ValueError(sig)

def source_checks(label, src, expect_fixed):
    onload = body(src, "private static void OnLevelLoad")
    clear = body(src, "private static void ClearAll")
    applyb = body(src, "private static void ApplyBoltVisual")
    load_at_latch = "LoadClips();" in onload and "LoadBoltAssets();" in onload \
        and onload.index("LoadClips();") < onload.rindex("LoadBoltAssets();")
    check(f"{label}: LoadBoltAssets in OnLevelLoad after LoadClips",
          load_at_latch == expect_fixed, f"found={load_at_latch}")
    resets = all(x in clear for x in
                 ("s_boltMesh = null", "s_boltMats = null",
                  "s_boltLogged = false", "s_boltMissingLogged = false"))
    check(f"{label}: ClearAll resets bolt cache", resets == expect_fixed,
          f"found={resets}")
    # Retained behaviour in both: lazy fallback, hide after load guard.
    check(f"{label}: ApplyBoltVisual lazy fallback retained",
          "if (!LoadBoltAssets())" in applyb)
    check(f"{label}: HideStockMesh after load guard",
          applyb.index("LoadBoltAssets") < applyb.index("HideStockMesh"))
    check(f"{label}: SuppressTrails retained", "SuppressTrails" in src)
    if expect_fixed:
        check(f"{label}: bolt-assets-loaded log present",
              "bolt assets loaded mesh=" in src)
        check(f"{label}: same-state reload retries load",
              onload.count("LoadBoltAssets();") >= 2,
              f"calls={onload.count('LoadBoltAssets();')}")

def mat_props(env, name):
    for o in env.objects:
        if o.type.name != "Material":
            continue
        d = o.read()
        if getattr(d, "m_Name", "") == name:
            sp = d.m_SavedProperties
            floats = dict(sp.m_Floats) if not isinstance(sp.m_Floats, dict) else sp.m_Floats
            colors = dict(sp.m_Colors) if not isinstance(sp.m_Colors, dict) else sp.m_Colors
            return d, floats, colors
    return None, {}, {}

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=r"D:\bolt-loadtiming-olmod-wt\GameMod\BotWeapons.cs")
    ap.add_argument("--live-src", default=r"C:\Users\admin\olmod\GameMod\BotWeapons.cs")
    ap.add_argument("--poc", default=r"C:\ProgramData\Revival\Overload\poc\windows\poc")
    ap.add_argument("--resources", default=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\resources.assets")
    ap.add_argument("--sidecar", default=r"C:\ProgramData\Revival\Overload\d3_sp_level01-sidecar.json")
    ap.add_argument("--dll", default=r"D:\bolt-loadtiming-olmod-wt\GameMod\bin\Release\GameMod.dll")
    a = ap.parse_args()

    source_checks("new", pathlib.Path(a.src).read_text(encoding="utf-8-sig"), True)
    # Failing control: live (deployed 3b545a1f source) must NOT load at latch.
    source_checks("live-control", pathlib.Path(a.live_src).read_text(encoding="utf-8-sig"), False)

    import UnityPy
    poc = UnityPy.load(a.poc)
    body_mat, bf, bc = mat_props(poc, "mat_laser_blue_1")
    check("poc body mat present", body_mat is not None)
    if body_mat is not None:
        check("poc body opaque (_Mode 0, _ZWrite 1, queue -1)",
              bf.get("_Mode") == 0 and bf.get("_ZWrite") == 1
              and body_mat.m_CustomRenderQueue == -1,
              f"_Mode={bf.get('_Mode')} _ZWrite={bf.get('_ZWrite')} q={body_mat.m_CustomRenderQueue}")
        check("poc body colour alpha 1, emission > 1",
              bc["_Color"].a == 1.0 and bc["_EmissionColor"].r > 1.0,
              f"_Color={bc['_Color']} _EmissionColor={bc['_EmissionColor']}")
        # Known-opaque control: a prop material on the same shader.
        ctrl, cf, _ = mat_props(poc, "mat_prop_door1sean_top_0")
        check("poc body shader == known opaque prop shader",
              ctrl is not None and ctrl.m_Shader.path_id == body_mat.m_Shader.path_id
              and cf.get("_Mode") == 0)
    for i in (0, 2):
        m, f, c = mat_props(poc, f"mat_laser_blue_{i}")
        check(f"poc star/blob mat_{i} queue 3000 tint alpha 1",
              m is not None and m.m_CustomRenderQueue == 3000
              and c["_TintColor"].a == 1.0)
    mesh = None
    for o in poc.objects:
        if o.type.name == "Mesh":
            d = o.read()
            if getattr(d, "m_Name", "") == "mesh_laser_blue":
                mesh = d
    check("poc mesh_laser_blue present, 3 submeshes",
          mesh is not None and len(mesh.m_SubMeshes) == 3)
    if mesh is not None:
        e = mesh.m_LocalAABB.m_Extent
        check("poc mesh bounds 1.871 x 0.144 m, Z-long",
              abs(2 * e.z - 1.871) < 0.01 and abs(2 * e.x - 0.144) < 0.01,
              f"extent=({e.x:.3f},{e.y:.3f},{e.z:.3f})")

    # Stock control: the formless core Jason actually saw.
    res = UnityPy.load(a.resources)
    core, kf, kc = mat_props(res, "emissive_hdr_lancer")
    check("stock emissive_hdr_lancer alpha 0.5 strength 1 queue 3000",
          core is not None and kc["_CoreColor"].a == 0.5
          and kf.get("_CoreStrength") == 1.0
          and core.m_CustomRenderQueue == 3000,
          f"_CoreColor={kc.get('_CoreColor')}")

    sidecar = json.loads(pathlib.Path(a.sidecar).read_text(encoding="utf-8"))
    bolts, rings = [], 0
    for rec in sidecar["bot_weapons"]:
        for bat in rec["batteries"]:
            v = bat["overload"].get("visual")
            if v and v["kind"] == "bolt":
                bolts.append(v)
            elif v and v["kind"] == "planar_ring":
                rings += 1
    check("sidecar bolt recipes x5 alpha 1 len 1.871 hide_stock",
          len(bolts) == 5 and all(v["alpha"] == 1.0 and v["length_m"] == 1.871
                                  and v["hide_stock_mesh"] for v in bolts),
          f"bolts={len(bolts)} rings={rings}")

    dll = pathlib.Path(a.dll)
    if dll.exists():
        raw = dll.read_bytes()
        for marker in (b"bolt assets loaded", b"mesh_laser_blue",
                       b"ApplyBoltVisual", b"SuppressTrails",
                       b"bolt assets missing"):
            # .NET metadata strings are UTF-16LE; check both encodings.
            ok = marker in raw or marker.decode().encode("utf-16le") in raw
            check(f"dll marker {marker.decode()}", ok)
    else:
        check("dll exists", False, str(dll))

    print("\nFAILURES:", FAIL if FAIL else "none")
    return 1 if FAIL else 0

if __name__ == "__main__":
    sys.exit(main())
