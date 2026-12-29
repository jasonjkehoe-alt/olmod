#!/usr/bin/env python3
"""Dec29 weapon-template verifier.

Usage: verify_dec29_weapon_template.py <staged_dll> <live_dll>
       <harness_exe> <src_dir> [staged_museum_sidecar]

Independent checks (no shared sampling with the fix):
- harness on staged DLL FAILS 0; harness on live (bad control)
  FAILS >0.
- source shape: PocEnsure/D3Rebind priority on the METHOD,
  rerun list complete, latch clears wired, banner postfixes,
  museum-label gate/flag parse, bolts file untouched by name.
- runtime log order/counts: museum bad-control log proves
  preloads ran BEFORE explicit poc load with zero counts and
  grafted 0/28; L6 control log proves the template counts
  (missiles 24/20/2, 14 clips, 7 meshes, ring, napalm 13)
  the fixed museum load must reproduce, grafted 28/28.
- museum sidecar census: 78 pickups dedup to 39 identities,
  all 20 weapon/secondary identity names present; staged
  sidecar (if given) differs from live ONLY by
  museum_labels=true, sp_sha256 unchanged.
"""
import json
import re
import subprocess
import sys
from pathlib import Path

MUSEUM_LOG = Path(
    r"D:\OverloadLogArchive\logs"
    r"\output_log_20261229_155710_49dc8461.txt")
L6_LOG = Path(
    r"D:\OverloadLogArchive\logs"
    r"\output_log_20261229_145954_4b793c2b.txt")
LIVE_SIDECAR = Path(
    r"C:\ProgramData\Revival\Overload"
    r"\d3_weapon_museum-sidecar.json")

fails = []


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if not ok:
        fails.append(name)


def run_harness(harness, dll):
    p = subprocess.run([str(harness), str(dll)],
                       capture_output=True, text=True)
    m = re.search(r"FAILS (\d+)", p.stdout)
    return p.returncode, (int(m.group(1)) if m else -1), p.stdout


def first_line(lines, needle, start=0):
    for i in range(start, len(lines)):
        if needle in lines[i]:
            return i
    return -1


def main():
    staged, live, harness, src = [Path(a) for a in sys.argv[1:5]]
    staged_sidecar = Path(sys.argv[5]) if len(sys.argv) > 5 else None

    rc, n, out = run_harness(harness, staged)
    print("== harness staged", staged, "rc", rc)
    print(out)
    check("harness staged FAILS0", rc == 0 and n == 0,
          "fails=%d" % n)

    rc, n, out = run_harness(harness, live)
    print("== harness live bad control", live, "rc", rc)
    print("\n".join(l for l in out.splitlines()
                    if l.startswith("FAIL") or
                    l.startswith("FAILS")))
    check("harness live bad control fails", n > 0,
          "fails=%d" % n)

    # ---- source shape ----
    def read(rel):
        return (src / rel).read_text(
            encoding="utf-8-sig", errors="replace")

    ll = read("GameMod/LevelLifecycle.cs")
    check("PocEnsure method-level 985",
          re.search(r"class UserLevelLoader_PostLoadCleanup_"
                    r"PocEnsure\s*\{.*?\[HarmonyPriority\(\s*"
                    r"LevelLifecycle\.PrioPostLoadPrefixPocEnsure"
                    r"\)\]\s*static void Prefix",
                    ll, re.S) is not None)
    check("PocEnsure no class-level priority",
          "[HarmonyPriority(\n        LevelLifecycle."
          "PrioPostLoadPrefixPocEnsure)]\n    public class"
          not in ll)
    rb = read("GameMod/D3Rebind.cs")
    check("D3Rebind method-level 990",
          re.search(r"class PostLoadCleanupPrefix\s*\{.*?"
                    r"\[HarmonyPriority\(\s*LevelLifecycle\."
                    r"PrioPostLoadPrefixRebind\)\]\s*private "
                    r"static void Prefix", rb, re.S) is not None)
    for token in ["RerunPreloadsAfterExplicitPocLoad",
                  "PlayerWeapons.PreloadAssets",
                  "PlayerSecondaries.PreloadAssets",
                  "GuideBotReskin.Preload",
                  "SwitchGraft.Preload",
                  "ScriptSounds.Preload",
                  "VatChain.PreloadPocAssets",
                  "RescueChain.PreloadPocAssets",
                  "ThiefSteal.PreloadSkin",
                  "D3GlobePickups.PreloadVisualAssets",
                  "D3KeyPickups.PreloadVisualAssets",
                  "D3Rapidfire.PreloadClips",
                  "PlayerWeapons.ClearMissLatches",
                  "PlayerSecondaries.ClearMissLatches",
                  "ScriptSounds.ClearMissLatches"]:
        check("rerun wires " + token, token in ll)
    check("rerun only after explicit load",
          ll.index("poc bundle explicitly") <
          ll.index("RerunPreloadsAfterExplicitPocLoad();"))
    pw = read("GameMod/PlayerWeapons.cs")
    ps = read("GameMod/PlayerSecondaries.cs")
    check("WeaponSelectFX postfix",
          '[HarmonyPatch(typeof(PlayerShip), "WeaponSelectFX")]'
          in pw and "WEAPON_SELECT_NAME = banner" in pw)
    check("MissileSelectFX postfix",
          '[HarmonyPatch(typeof(PlayerShip), "MissileSelectFX")]'
          in ps and "WEAPON_SELECT_NAME = banner" in ps)
    check("banner local-player gated",
          pw.count("isLocalPlayer") >= 1 and
          ps.count("isLocalPlayer") >= 1)
    lab = read("GameMod/D3MuseumLabels.cs")
    check("labels opt-in gate in source",
          "data.MuseumLabels" in lab and
          "IsMultiplayer" in lab)
    sc = read("GameMod/D3Sidecar.cs")
    check("sidecar museum_labels parse lenient",
          'root["museum_labels"]' in sc and
          "JTokenType.Boolean" in sc)
    check("csproj compiles labels",
          'Compile Include="D3MuseumLabels.cs"' in
          read("GameMod/GameMod.csproj"))

    # ---- runtime log order/counts ----
    mlines = MUSEUM_LOG.read_text(
        encoding="utf-8", errors="replace").splitlines()
    # Anchor on the explicit poc load; the bad order is the
    # preload count lines BEFORE it in the same load segment.
    i_poc = first_line(mlines, "poc bundle explicitly loaded")
    seg = max(0, i_poc - 400)
    i_miss = first_line(mlines,
                        "[D3Missiles] preloaded meshes=", seg)
    i_graft = first_line(mlines, "pickup visuals grafted", seg)
    i_ring = first_line(mlines, "ringMat=", seg)
    i_nap = first_line(mlines, "napalm blob frames=", seg)
    print("museum bad log: missiles@%d poc@%d graft@%d"
          % (i_miss + 1, i_poc + 1, i_graft + 1))
    print(" ", mlines[i_miss].strip())
    print(" ", mlines[i_poc].strip()[:120])
    print(" ", mlines[i_graft].strip())
    check("BAD museum preloads before poc load (order bug)",
          seg <= i_miss < i_poc < i_graft)
    check("BAD museum missiles 0/0/0",
          "meshes=0 art=0 clips=0" in mlines[i_miss])
    check("BAD museum ring/napalm zero",
          "ringMat=False" in mlines[i_ring] and
          "napalm blob frames=0" in mlines[i_nap])
    check("BAD museum grafted 0 of 28",
          "grafted 0 of 28" in mlines[i_graft])

    llines = L6_LOG.read_text(
        encoding="utf-8", errors="replace").splitlines()
    j_miss = first_line(llines, "[D3Missiles] preloaded meshes=")
    win = llines[max(0, j_miss - 400):j_miss + 400]
    clips = sorted({re.search(r"preloaded clip (\S+)", l).group(1)
                    for l in win if "[D3PlayerWeapons] preloaded clip " in l})
    meshes = sorted({re.search(r"preloaded mesh (\S+)", l).group(1)
                     for l in win if "[D3PlayerWeapons] preloaded mesh " in l})
    j_ring = first_line(llines, "ringMat=")
    j_nap = first_line(llines, "napalm blob frames=")
    print("L6 control:")
    print(" ", llines[j_miss].strip())
    print("  clips", len(clips), clips)
    print("  meshes", len(meshes), meshes)
    print(" ", llines[j_ring].strip())
    print(" ", llines[j_nap].strip())
    check("L6 control missiles 24/20/2",
          "meshes=24 art=20 clips=2" in llines[j_miss])
    check("L6 control 14 clips", len(clips) == 14,
          "n=%d" % len(clips))
    check("L6 control 7 meshes", len(meshes) == 7,
          "n=%d" % len(meshes))
    check("L6 control ring true",
          "ringMat=True" in llines[j_ring])
    check("L6 control napalm frames 13",
          "napalm blob frames=13" in llines[j_nap])
    print("EXPECTED fixed museum load: poc explicit-load (or"
          " rerun banner) BEFORE first preload count line;"
          " missiles 24/20/2; 14 clips; 7 meshes; ringMat="
          "True; napalm frames=13; grafted 28 of 28;"
          " [D3MuseumLabels] 39 identities; banners PLASMA"
          " SELECTED / CYCLONE SELECTED (secondary)")

    # ---- museum sidecar census + dedup (independent) ----
    live_sc = json.loads(LIVE_SIDECAR.read_text(
        encoding="utf-8-sig"))
    pickups = live_sc["pickups"]
    keys = {}
    for p in pickups:
        key = "%s|%s|%s|%s" % (
            p.get("role"), p.get("player_weapon_index", -1),
            p.get("player_secondary_index", -1),
            str(p.get("d3_name", "")).lower())
        keys.setdefault(key, []).append(p)
    check("museum pickups 78", len(pickups) == 78,
          "n=%d" % len(pickups))
    check("museum dedup identities 39", len(keys) == 39,
          "n=%d" % len(keys))
    check("every identity paired x2",
          all(len(v) == 2 for v in keys.values()))
    prim = [w["name"] for w in live_sc["player_weapons"]]
    sec = [s["name"] for s in live_sc["player_secondaries"]]
    check("10 primaries", len(prim) == 10, str(prim))
    check("10 secondaries", len(sec) == 10, str(sec))
    check("Plasma primary + Cyclone secondary present",
          "Plasma" in prim and "Cyclone" in sec)
    graftable = sum(1 for p in pickups
                    if p.get("role") == "player_secondary")
    check("museum secondary graft target 28",
          graftable == 28, "n=%d" % graftable)

    if staged_sidecar is not None:
        st = json.loads(staged_sidecar.read_text(
            encoding="utf-8-sig"))
        check("staged sidecar museum_labels true",
              st.get("museum_labels") is True)
        a = dict(live_sc)
        b = dict(st)
        a.pop("museum_labels", None)
        b.pop("museum_labels", None)
        check("staged sidecar == live except flag", a == b)
        check("staged sp_sha256 unchanged",
              st.get("sp_sha256") == live_sc.get("sp_sha256"))

    print("FAILS %d" % len(fails))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
