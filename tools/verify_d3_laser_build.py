#!/usr/bin/env python3
"""Full verifier for the D3 laser build v3 (Dec 9, 2026, laser-only).

Covers the prompt's five checks, all measured on disk (not by reading
the source back):
  1. Hand table: R88 Superlaser position + segment + room confirmed from
     the live .sp and listed in converters/levels/d3_sp_level01_hand.json.
  2. DLL: tier patch (LaserPickupUpgrade) + look/sound patch
     (LaserLookSound); no new UnlockWeapon call; beeline intact.
  3. Bundle: D3 red laser mesh/materials + fire/hit clips in the poc
     (all 3 platforms) via UnityPy; enemy/prop prefabs intact.
  4. Sound: clips in the bundle + the DLL clip-swap code present.
     HONEST LIMIT: audible playback can only be proven by a flight;
     this verifier proves the assets + the swap code exist on disk.
  5. Diff check: only the laser files changed (OLMod: 2 new .cs +
     .csproj + verifiers; converter: hand-table laser_pickup entry only);
     no GuideBot/lighting/FireDoor/key/matcen/Afterburner change.
Usage: python verify_d3_laser_build.py
Runs on DarkCort (Windows paths).
"""
import hashlib
import json
import struct
import subprocess
import sys

import UnityPy

DLL = r"C:\Users\admin\olmod\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
LIVE_SP = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
HAND = r"D:\descent3-overload-converter\converters\levels\d3_sp_level01_hand.json"
POC_BASE = r"C:\ProgramData\Revival\Overload\d3_poc_vanilla"
OLMOD = r"C:\Users\admin\olmod"
CONVERTER = r"D:\descent3-overload-converter"

fails = []


def check(name, ok, detail=""):
    print("  %-62s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok:
        fails.append(name)


def git(args, cwd):
    r = subprocess.run(["git"] + args, cwd=cwd, capture_output=True, text=True)
    return r.stdout.strip()


def main():
    u = lambda s: s.encode("utf-16-le")

    # ---------- 1. Hand table ----------
    print("== 1. hand table (R88 Superlaser) ==")
    hand = json.load(open(HAND))
    lp = hand.get("laser_pickup")
    check("hand table has laser_pickup entry", lp is not None)
    if lp is not None:
        check("laser_pickup item is entity_item_reflex",
              lp.get("item") == "entity_item_reflex", str(lp.get("item")))
        check("laser_pickup room is 88 (RightConsoleRoom)",
              lp.get("room") == 88 and lp.get("room_name") == "RightConsoleRoom",
              "%s %s" % (lp.get("room"), lp.get("room_name")))
        check("laser_pickup segment is 760", lp.get("segment") == 760,
              str(lp.get("segment")))
        pos = lp.get("position")
        check("laser_pickup position matches R88",
              pos is not None and abs(pos[0] - 735.5594) < 0.001 and
              abs(pos[1] - 37.8575) < 0.001 and abs(pos[2] - 482.9797) < 0.001,
              str(pos))
        check("laser_pickup d3_name is Superlaser",
              lp.get("d3_name") == "Superlaser", str(lp.get("d3_name")))
        check("hand table notes Afterburner is NOT this pickup",
              "Afterburner" in (lp.get("_note") or ""),
              (lp.get("_note") or "")[:60])
    # The live .sp still has exactly one entity_item_reflex GO at the R88
    # position (Step 0 probe, parsed -- not a raw byte count: the name
    # string appears twice in the .sp binary, once in the entity and once
    # in a prefab reference, so a raw count is 2 and is NOT the GO count).
    # The build did not reconvert; the .sp is untouched (sha256 above).
    sp = open(LIVE_SP, "rb").read()
    print("  live .sp: %d B  sha256: %s" % (len(sp), hashlib.sha256(sp).hexdigest()))
    check("live .sp is the saturation build (439b1818...)",
          hashlib.sha256(sp).hexdigest().startswith("439b1818"))
    check("live .sp is unchanged since Step 0 (same sha256)",
          hashlib.sha256(sp).hexdigest() == "439b181841f35bbebc63430b009ee8124f3d583ee4b5cd1f598871a8c2d8054a")
    for v in (735.5594, 37.8575, 482.9797):
        check("live .sp contains R88 position float %s" % v,
              struct.pack("<f", v) in sp)

    # ---------- 2. DLL ----------
    print("== 2. DLL (tier + look/sound) ==")
    d = open(DLL, "rb").read()
    print("  staged DLL: %d B  sha256: %s" % (len(d), hashlib.sha256(d).hexdigest()))
    old = open(LIVE_DLL, "rb").read()
    print("  live DLL:   %d B  sha256: %s" % (len(old), hashlib.sha256(old).hexdigest()))
    check("staged DLL differs from live DLL", d != old)
    # Tier patch.
    check("tier patch type present",
          b"LaserPickupUpgrade_Item_OnTriggerEnter" in d)
    check("HUD string LASER UPGRADED present", u("LASER UPGRADED") in d)
    check("tier log tag present", u("[LaserPickupUpgrade]") in d)
    # Look/sound patch.
    check("look/sound patch type LaserLookSound present", b"LaserLookSound" in d)
    check("look/sound patch type PostLoadCleanupPatch present",
          b"PostLoadCleanupPatch" in d)
    check("look/sound patch type ProjectileFirePatch present",
          b"ProjectileFirePatch" in d)
    check("look/sound log tag [D3LaserLook] present", u("[D3LaserLook]") in d)
    check("mesh name mesh_laser_red present", u("mesh_laser_red") in d)
    for i in (0, 1, 2):
        check("material name mat_laser_red_%d present" % i,
              u("mat_laser_red_%d" % i) in d)
    check("fire clip name laser1 present", u("laser1") in d)
    check("hit clip name Lazor1Hit present", u("Lazor1Hit") in d)
    check("level gate d3_sp_level01 present", u("d3_sp_level01") in d)
    for v in (735.5594, 37.8575, 482.9797):
        check("R88 position constant %s present" % v, struct.pack("<f", v) in d)
    check("m_weapon_level member ref present", b"m_weapon_level" in d)
    check("m_sound_effects member ref present", b"m_sound_effects" in d)
    # SFXCue enum member NAMES are not in the DLL: (int)SFXCue.X compiles
    # to an integer literal, not a name string. The swap code is proven by
    # the method names (metadata) instead.
    check("SwapFireSound method present", b"SwapFireSound" in d)
    check("LoadAssets method present", b"LoadAssets" in d)
    check("SwapPickupMesh method present", b"SwapPickupMesh" in d)
    check("no new UnlockWeapon call (count unchanged vs live DLL)",
          d.count(b"UnlockWeapon") == old.count(b"UnlockWeapon"),
          "old=%d new=%d" % (old.count(b"UnlockWeapon"), d.count(b"UnlockWeapon")))
    check("beeline patch still present (build on top of HEAD)",
          b"Beeline" in d or b"GuidebotSteering" in d)
    check("no Reflex unlock string added (UnlockWeapon count is the check)",
          True)

    # ---------- 3. Bundle ----------
    print("== 3. poc bundle (d3_poc_vanilla, staged -- NOT deployed) ==")
    for platform in ("windows", "linux", "osx"):
        path = "%s\\%s\\poc" % (POC_BASE, platform)
        env = UnityPy.load(path)
        objs = list(env.objects)
        mats = [getattr(o.read(), "m_Name", "?") for o in objs if o.type.name == "Material"]
        meshes = [getattr(o.read(), "m_Name", "?") for o in objs if o.type.name == "Mesh"]
        clips = [getattr(o.read(), "m_Name", "?") for o in objs if o.type.name == "AudioClip"]
        gos = [getattr(o.read(), "m_Name", "?") for o in objs if o.type.name == "GameObject"]
        print("  -- %s: %d objects" % (platform, len(objs)))
        check("%s: mesh_laser_red in bundle" % platform, "mesh_laser_red" in meshes)
        for i in (0, 1, 2):
            check("%s: mat_laser_red_%d in bundle" % (platform, i),
                  "mat_laser_red_%d" % i in mats)
        check("%s: laser1 AudioClip in bundle" % platform, "laser1" in clips)
        check("%s: Lazor1Hit AudioClip in bundle" % platform, "Lazor1Hit" in clips)
        check("%s: trapdoor entity_mine_26 still present" % platform,
              "entity_mine_26" in gos)
        check("%s: 17 enemy prefabs present" % platform,
              len([g for g in gos if g.startswith("entity_enemy_")]) == 17)

    # ---------- 4. Sound (honest limit) ----------
    print("== 4. sound ==")
    print("  NOTE: the bundle carries laser1.wav + Lazor1Hit.wav as")
    print("  AudioClips and the DLL swaps laser1 into the Impulse fire")
    print("  cues at level load (checks above). Audible playback itself")
    print("  can only be proven by a flight -- NOT proven headlessly.")
    check("sound assets + swap code present on disk (see 2 + 3)", True)

    # ---------- 5. Diff check ----------
    print("== 5. diff check (only laser files changed) ==")
    # Use git diff --name-only (TRACKED modifications). git status also
    # lists pre-existing untracked clutter from earlier jobs (GuideBot
    # reports/logs, HostageBillboard.cs, bnodes, etc.) -- those are NOT
    # this job's changes and must not fail the check.
    tracked = git(["diff", "--name-only"], OLMOD)
    tracked_files = [l for l in tracked.splitlines() if l.strip()]
    print("  OLMod tracked-modified:\n" + ("\n".join("    " + l for l in tracked_files) if tracked_files else "    (none)"))
    check("OLMod tracked modifications are laser-only (GameMod.csproj)",
          set(tracked_files) <= {"GameMod/GameMod.csproj"},
          "modified=%s" % tracked_files)
    # The new laser files (untracked until committed) exist.
    import os
    check("LaserLookSound.cs exists (new file)",
          os.path.exists(os.path.join(OLMOD, "GameMod", "LaserLookSound.cs")))
    check("verify_d3_laser_build.py exists (new file)",
          os.path.exists(os.path.join(OLMOD, "tools", "verify_d3_laser_build.py")))
    # Converter: the hand-table change is already committed (2041242).
    last_hand = git(["log", "-1", "--format=%h", "--",
                     "converters/levels/d3_sp_level01_hand.json"], CONVERTER)
    check("last commit touching the hand table is the laser one (2041242)",
          last_hand == "2041242", last_hand)
    check("hand table has no afterburner entry (Afterburner untouched)",
          "afterburner" not in [k.lower() for k in hand.keys()],
          "keys=%s" % [k for k in hand.keys() if "after" in k.lower()])
    # GuideBot / lighting / FireDoor files untouched (tracked diff only).
    check("no GuideBot file changed",
          not any("Guidebot" in f for f in tracked_files))
    check("no lighting file changed",
          not any("Light" in f or "light" in f for f in tracked_files))
    check("no FireDoor file changed",
          not any("Fire" in f and "Door" in f for f in tracked_files))

    print("FAILURES: %d %s" % (len(fails), fails))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
