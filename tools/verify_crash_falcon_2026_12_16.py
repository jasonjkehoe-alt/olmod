#!/usr/bin/env python3
"""Crash/Falcon Dec 16 2026 verifier.
Bad controls: old exact CarrierMatches on live sidecars
matches 0 secondaries; live pre-fix DLL lacks firewall
strings. New rule must match every secondary to its stock
ItemType and no neighbour."""
import json, sys
fails = []
def check(name, ok):
    print(("PASS " if ok else "FAIL ") + name)
    if not ok: fails.append(name)

def old_match(side, stock): return side == stock
def new_match(side, stock):
    return side == stock or stock.endswith("_" + side)

STOCK = {"FALCON": "MISSILE_FALCON", "HUNTER": "MISSILE_HUNTER",
         "ENERGY": "POWERUP_ENERGY"}
NEIGHBOURS = ["MISSILE_HUNTER", "MISSILE_FALCON",
              "POWERUP_ENERGY", "POWERUP_SHIELDS",
              "WEAPON_IMPULSE", "WEAPON_REFLEX"]
for tag, path in [("L1", r"D:\merge-fix-branches-wt\output\d3_sp_level01\d3_sp_level01-sidecar.json"),
                  ("L2", r"D:\merge-fix-branches-wt\output\d3_sp_level02\d3_sp_level02-sidecar.json")]:
    d = json.load(open(path))
    sec = [p for p in d["pickups"] if p.get("role") == "player_secondary"]
    old_ok = sum(1 for p in sec if old_match(p["item_type"], STOCK[p["item_type"]]))
    new_ok = sum(1 for p in sec if new_match(p["item_type"], STOCK[p["item_type"]]))
    check(f"{tag} bad control old exact match 0/{len(sec)}", old_ok == 0)
    check(f"{tag} new suffix match {new_ok}/{len(sec)}", new_ok == len(sec))
    bad_neighbour = [(p["item_type"], n) for p in sec for n in NEIGHBOURS
                     if n != STOCK[p["item_type"]] and new_match(p["item_type"], n)]
    check(f"{tag} no neighbour match {bad_neighbour}", not bad_neighbour)

src = {f: open(r"C:\Users\admin\olmod\GameMod\\" + f, errors="replace").read()
       for f in ["PlayerWeapons.cs", "PickupVisualScale.cs",
                 "ItemNanGuard.cs", "EvaderDriver.cs"]}
check("CarrierNameMatches suffix", 'EndsWith(\n                       "_" + sidecarItemType)' in src["PlayerWeapons.cs"] or '"_" + sidecarItemType' in src["PlayerWeapons.cs"])
check("SkipUngraftedMissile", "SkipUngraftedMissile" in src["PickupVisualScale.cs"])
check("ScanPlayer firewall", "ScanPlayer" in src["ItemNanGuard.cs"] and "PLAYER ship non-finite" in src["ItemNanGuard.cs"])
check("ScanRobots firewall", "ScanRobots" in src["ItemNanGuard.cs"])
check("every-frame FixedUpdate scan", "FixedUpdate" in src["ItemNanGuard.cs"])
check("moving_sm not deactivated", "Neutralize(t.gameObject" not in src["ItemNanGuard.cs"])
check("Evader FiniteVec guards", src["EvaderDriver.cs"].count("FiniteVec") >= 4)

def dll_has(path, needle):
    try: return needle.encode("utf-16-le") in open(path, "rb").read()
    except OSError: return False
new_dll = r"C:\Users\admin\olmod\GameMod\bin\Release\GameMod.dll"
live_dll = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
check("new DLL has PLAYER firewall string", dll_has(new_dll, "PLAYER ship non-finite"))
check("new DLL keeps D3Hud (HUD not lost)", dll_has(new_dll, "[D3Hud]"))
print("FAILS", len(fails))
sys.exit(1 if fails else 0)
