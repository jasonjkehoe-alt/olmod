#!/usr/bin/env python3
"""Dec29 museum poc-ensure verifier (independent).
Usage: verify_dec29_museum_poc.py <staged_dll> <live_dll> <harness_exe> <src_dir>
Bad control = live D1EDED57 must FAIL harness (no poc ensure).
Also: poc bundle asset census (UnityPy) for museum-needed
visuals + museum .sp has zero poc-prefab entity refs vs L1
control, and priority ordering 990 rebind > 985 ensure >
960..904 preloads in source."""
import os, re, subprocess, sys
staged, live, harness, src = sys.argv[1:5]
fails = 0
def check(name, ok, detail=""):
    global fails
    print(("PASS " if ok else "FAIL ") + name + " " + detail)
    if not ok: fails += 1
for label, dll in (("staged", staged), ("live-bad", live)):
    r = subprocess.run([harness, dll], capture_output=True, text=True)
    print("== harness", label, dll, "rc", r.returncode)
    print(r.stdout.strip())
    if label == "staged": check("harness staged FAILS0", r.returncode == 0)
    else: check("harness live bad-control FAILS>0", r.returncode != 0)
ll = open(os.path.join(src, "LevelLifecycle.cs"), encoding="utf-8-sig").read()
check("ensure priority 985 between rebind 990 and preload 960",
      "PrioPostLoadPrefixPocEnsure = 985" in ll and
      "PrioPostLoadPrefixRebind = 990" in ll and
      "PrioPostLoadPrefixCustomMaterial = 960" in ll)
check("no museum literal in ensure path",
      "museum" not in ll.split("EnsureBundleLoaded")[1].split("internal static void Preload")[0].lower())
check("fail-open catch on patch",
      "poc ensure failed" in ll)
# .sp entity census: museum stock-only vs L1 poc prefabs
def ents(name):
    b = open(r"C:\ProgramData\Revival\Overload\%s.sp" % name, "rb").read()
    return set(s.decode() for s in re.findall(rb"[ -~]{4,}", b)
               if s.lower().startswith(b"entity_"))
m, l1 = ents("d3_weapon_museum"), ents("d3_sp_level01")
pocish = lambda e: any(k in e.lower() for k in
    ("entity_mine_", "entity_door_", "entity_enemy_", "entity_script_"))
check("museum .sp zero poc-prefab entities", not any(pocish(e) for e in m),
      str(sorted(e for e in m if pocish(e))))
check("L1 control has poc-prefab entities", sum(1 for e in l1 if pocish(e)) > 10,
      str(sum(1 for e in l1 if pocish(e))))
# poc bundle carries the museum visuals the log missed
import UnityPy
env = UnityPy.load(r"C:\ProgramData\Revival\Overload\poc\windows\poc")
names = set()
for obj in env.objects:
    try:
        d = obj.read(); n = getattr(d, "name", None) or getattr(d, "m_Name", None)
        if n: names.add(n.lower())
    except Exception: pass
for probe in ["mat_laser_red_1","mesh_vauss_item_sub0","mesh_microwave_item_sub0",
              "mesh_plasma_item_sub0","mesh_fusion_item_sub0","mesh_massdriver_item_sub0",
              "mesh_napalm_item_sub0","mesh_emd_item_sub0","mesh_omega_item_sub0",
              "mesh_gunboy_item_sub0","mesh_cloak_item_sub0","mesh_invulnerability_item_sub0",
              "mesh_concussion_item","mesh_homing_item","mesh_blackshark_item",
              "tex_concussion_hud","mesh_shield_item_sub0","mesh_afterburner_item",
              "mesh_quadlaser_item"]:
    check("poc asset " + probe, probe in names)
print("FAILS", fails)
sys.exit(0 if fails == 0 else 1)
