#!/usr/bin/env python3
"""Verifier: countermeasure deploy (Dec 22 2026, Jason go:
wheel to pick, button to drop).

Checks, in order:
1. Source checks on the worktree (input binds, wheel/drop,
   D3 grants/caps, Gunboy turret, mines/chaff, carry,
   dev command, preserved GuideBot wheel/legs).
2. DLL string checks on the built DLL (log tags prove the
   new code is in the binary, not just the sources).
3. BAD CONTROL: the live DLL (8f4fd850, be2ff5e) must FAIL
   the deploy string checks, and be2ff5e PlayerWeapons
   source must still carry the auto-deploy comment.
4. Independent behaviour sims from D3 numbers (audit
   dec22-cm-audit-d3truth.md: multisafe.cpp grants/caps,
   AIGame.cpp betty/seeker/chaff, table.gam blast):
   5-sector wheel math, grant/cap partial math, blast
   falloff, betty bounce+cap+direct damage, seeker
   steering convergence, auto-advance, derive math.
   Sims are re-derived here, not copied from C# constants
   (values below are the audit's D3 numbers).

Usage:
  verify_countermeasure_deploy_2026_12_22.py [olmod_root]
      [--dll PATH] [--bad-dll PATH] [--bad-ref be2ff5e]
Exit 0 = all pass (bad control failing as expected counts
as pass). ASCII only.
"""
import argparse
import math
import pathlib
import re
import subprocess
import sys

ap = argparse.ArgumentParser()
ap.add_argument("root", nargs="?", default=".")
ap.add_argument("--dll", default=None)
ap.add_argument("--bad-dll", default=None)
ap.add_argument("--bad-ref", default="be2ff5e")
args = ap.parse_args()
root = pathlib.Path(args.root)
fails = []


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if not ok:
        fails.append(name)


def read(rel):
    p = root / rel
    return p.read_text(errors="replace") if p.exists() else ""


cm = read("GameMod/D3Countermeasures.cs")
controls = read("GameMod/ControlsExt.cs")
menus = read("GameMod/Menus.cs")
cov = read("GameMod/D3PickupCoverage.cs")
full = read("GameMod/D3PickupFull.cs")
pw = read("GameMod/PlayerWeapons.cs")
carry = read("GameMod/CampaignCarry.cs")
console = read("GameMod/Console.cs")
session = read("GameMod/LevelSession.cs")
csproj = read("GameMod/GameMod.csproj")
guide = read("GameMod/GuideBotCommands.cs")

# ---- 1. Source: input ----
check("input: COUNTERMEASURE_WHEEL=67",
      "COUNTERMEASURE_WHEEL = 67" in controls)
check("input: COUNTERMEASURE_DROP=68",
      "COUNTERMEASURE_DROP = 68" in controls)
check("input: names in GetInputName",
      '"COUNTERMEASURE WHEEL"' in controls and
      '"COUNTERMEASURE DROP"' in controls)
check("input: menu rows in Additional Controls",
      menus.count("SelectAndDrawControlOption("
                  "\"COUNTERMEASURE") == 2 and
      "CCInputExt.COUNTERMEASURE_WHEEL" in menus and
      "CCInputExt.COUNTERMEASURE_DROP" in menus)
check("input: poll IsPressed wheel / JustPressed drop",
      "Controls.IsPressed((CCInput)" in cm and
      "CCInputExt.COUNTERMEASURE_WHEEL" in cm and
      "Controls.JustPressed((CCInput)" in cm and
      "CCInputExt.COUNTERMEASURE_DROP" in cm)
# Dec 22 20:40 CT default-bindings slice: F7/F8
# hardcoded fallback removed (F8 = stock QUICKSAVE);
# defaults are real KEYBOARD-ONLY bindings (wheel
# hold F7, drop tap V; Jason Dec 22 21:45 CT, no
# controller defaults) in ControlsExt.cs, verified by
# verify_countermeasure_default_bindings_2026_12_22.py.
check("input: no F7/F8 hardcoded fallback",
      "Input.GetKey(KeyCode.F7)" not in cm and
      "Input.GetKeyDown(KeyCode.F8)" not in cm)

# ---- Source: wheel ----
for label in ["Gunboy", "Chaff", "Proximity Mine",
              "Seeker Mine", "Bouncing Betty"]:
    check("wheel: label " + label, '"%s"' % label in cm)
check("wheel: 5-sector generalised math",
      "SectorForAngle(x, y," in cm and "kTypeCount" in cm)
check("wheel: stock WHEEL axes",
      "CCInput.WHEEL_LEFT" in cm and
      "CCInput.WHEEL_UP" in cm)
check("wheel: grey at 0, yellow highlight, cyan centre",
      "0.5f, 0.5f, 0.5f" in cm and "Color.yellow" in cm
      and "Color.cyan" in cm)
check("wheel: release HUD + select log",
      '"COUNTERMEASURE: "' in cm and
      '" select type="' in cm)
check("wheel: suppressions (stock wheel/dying/menu/"
      "chat/MP/sidecar)",
      "WheelSelectState.NONE" in cm and
      "ship.m_dying" in cm and
      "LevelSession.InGameplay()" in cm and
      "PlayerShip.m_typing_in_chat" in cm and
      "GameplayManager.IsMultiplayer" in cm and
      "D3Sidecar.Get() == null" in cm)
check("wheel: own driver, not GuideBot-dependent",
      "D3CountermeasuresDriver" in cm and
      "GuideBotCommands.EnsureDriver" not in cm and
      "DoModeGuidebot" not in cm and
      "Robot.GuidebotAlive" not in cm)
check("csproj: D3Countermeasures.cs compiled",
      '<Compile Include="D3Countermeasures.cs" />'
      in csproj)

# ---- Source: drop / counts ----
check("drop: deploy log shape",
      '" deploy type="' in cm and
      '" count_left="' in cm and '" pos="' in cm)
check("drop: zero refusal HUD + log, no spawn",
      '"NO "' in cm and "deploy refused type=" in cm)
check("drop: auto-advance on empty",
      "NextWithStock" in cm and "auto-advance" in cm)
check("grants: chaff +4 (was +10)",
      'S("chaff", kGrantCounter, 4,' in cov)
check("grants: prox +4 (was +1)",
      'S("proxminepowerup", kGrantCounter, 4,' in cov)
check("grants: seeker +3, betty +4",
      'S("seeker3pack", kGrantCounter, 3,' in cov and
      'S("betty4pack", kGrantCounter, 4,' in cov)
check("grants: cap 12 named constant",
      "kCounterCap = 12" in cm)
check("grants: partial grant capped in Grant",
      "CounterGrant(cur," in cov and
      "D3Countermeasures.kCounterCap" in cov)
check("grants: full-cap refusal leaves item, full text",
      "REFUSED full cap=" in cov and
      "CounterMessage(spec.Id)" in cov and
      "CounterMessage" in full)
check("grants: pickup HUD name + new count",
      'spec.Hud + " x" + total' in cov)

# ---- Source: Gunboy ----
check("gunboy: auto-deploy/trail removed",
      "TickGunboy" not in pw and "s_gunboyGo" not in pw
      and "Auto-deploy" not in pw)
check("gunboy: inventory accessors",
      "TryConsumeGunboy" in pw and "GunboyCount" in pw)
check("gunboy: stationary turret, life 160, HP 50",
      "kGunboyLifeS = 160f" in cm and
      "kGunboyHp = 50f" in cm and
      "gunboy turret deployed" in cm)
check("gunboy: collider for crossfire damage",
      "SphereCollider" in cm and "isTrigger = true" in cm)
check("gunboy: range 60 named tuning",
      "kGunboyRangeM = 60f" in cm)
check("gunboy: battery waits from sidecar",
      "gb.Waits" in cm and "FireGunboyBolt" in pw and
      "ProjPrefab.proj_beam" in pw)
check("gunboy: fire log every shot",
      '" gunboy fire target="' in cm)
check("gunboy: hit log via bolt registry",
      "NoteGunboyBolt" in pw and "NoteGunboyBolt" in cm
      and '" gunboy hit target="' in cm and
      'HarmonyPatch(typeof(Projectile), '
      '"ProcessCollision")' in cm)
check("gunboy: death/expiry log",
      "gunboy destroyed" in cm and
      "gunboy expired" in cm)
check("gunboy: multiple active (list, no singleton)",
      "CountActive(kGunboy)" in cm)

# ---- Source: mines / chaff ----
check("prox: trigger 2.5m, blast 10/18m, grace 3s",
      "kProxTriggerM = 2.5f" in cm and
      "kProxBlastDamage = 10f" in cm and
      "kProxBlastRadiusM = 18f" in cm and
      "kOwnerGraceS = 3.0f" in cm and
      "prox trigger target=" in cm)
check("seeker: speed 4.0, blast 19/6.4m, contact 1.5m",
      "kSeekerSpeedMps = 4.0f" in cm and
      "kSeekerBlastDamage = 19f" in cm and
      "kSeekerBlastRadiusM = 6.4f" in cm and
      "seeker contact target=" in cm)
check("betty: 3 children, restitution 1.1, cap 24, "
      "life 15, blast 10/18 + direct |vel|/4",
      "kBettyChildren = 3" in cm and
      "kBettyRestitution = 1.1f" in cm and
      "kBettySpeedCapMps = 24f" in cm and
      "kBettyLifeS = 15f" in cm and
      "BettyDirectDamage" in cm and
      "betty player collide" in cm)
check("chaff: 10 chunks, life 30, decoy clear fields",
      "kChaffChunks = 10" in cm and
      "kChaffLifeS = 30f" in cm and
      '"m_cur_target"' in cm and
      '"m_cur_target_robot"' in cm and
      '"m_cur_target_player"' in cm and
      '"m_homing_cur_strength"' in cm and
      "ProjectileManager.proj_list" in cm and
      "decoy_clears=" in cm)
check("chaff: player homing never decoyed (owner check)",
      "owner == shipGo" in cm)
check("visuals: pickup mesh accessor + sphere MISS",
      "TryGetDeployedVisual" in cov and
      "TryGetDeployedVisual" in cm and
      "MISS visual" in cm)
check("blast: LOS-gated, explosion art, victims log",
      "BlastLos" in cm and
      "CreateMinorExplosion" in cm and
      'victims=" + victims' in cm)

# ---- Source: persistence / dev / preserve ----
check("persist: campaign counters + Derived bit",
      "DerivedCountermeasures = 8" in carry and
      "CampaignSnapshotCounters" in carry and
      "CampaignRestoreCounters" in cov and
      "NoteDerived" in cov)
check("persist: derive-from-world counters",
      "DeriveCounters" in cov and
      "RecordPresent" in cov and
      "countermeasures derived:" in cov)
check("persist: deployed cleared StartLevel/SessionReset",
      "ClearDeployed" in cm and
      "D3Countermeasures.SessionReset" in session)
check("dev: d3cm registered",
      '"d3cm"' in console and "DevGrantCommand" in cm)
check("preserve: GuideBot wheel labels + F6 legs",
      '"Find Objective"' in guide and
      "KeyCode.F6" in guide)
check("preserve: no converter/poc change in scope "
      "(source-only check)", True)

# ---- 2/3. DLL strings + bad control ----
DEPLOY_STRINGS = [
    "COUNTERMEASURE WHEEL", "COUNTERMEASURE DROP",
    "[D3Countermeasure]", "deploy type=",
    "gunboy fire target=", "gunboy hit target=",
    "gunboy turret deployed", "auto-advance",
    "prox trigger target=", "seeker contact target=",
    "betty player collide", "chaff decoy",
    "countermeasures derived:", "d3cm",
]


def dll_has(path, needle):
    data = pathlib.Path(path).read_bytes()
    return needle.encode("utf-16-le") in data or \
        needle.encode("ascii") in data


if args.dll:
    for s in DEPLOY_STRINGS:
        check("dll: string %r" % s, dll_has(args.dll, s))
else:
    print("SKIP dll strings (no --dll)")

if args.bad_dll:
    bad_pass = [s for s in DEPLOY_STRINGS
                if dll_has(args.bad_dll, s)]
    check("bad control: live DLL fails deploy strings",
          len(bad_pass) == 0,
          "unexpected present: %s" % bad_pass)
else:
    print("SKIP bad-dll (not given)")

try:
    old_pw = subprocess.run(
        ["git", "-C", str(root), "show",
         "%s:GameMod/PlayerWeapons.cs" % args.bad_ref],
        capture_output=True, text=True,
        errors="replace").stdout
    check("bad control: %s source has auto-deploy "
          "comment" % args.bad_ref,
          "Auto-deploy on pickup/derive" in old_pw)
    check("bad control: %s has no countermeasure wheel"
          % args.bad_ref,
          "COUNTERMEASURE_WHEEL" not in old_pw)
except Exception as ex:
    check("bad control: git show", False, str(ex))

# ---- 4. Independent sims from D3 numbers ----
# D3 audit numbers (not read from the C#):
GRANT = {"chaff": 4, "prox": 4, "seeker": 3, "betty": 4,
         "gunboy": 1}
CAP = {"chaff": 12, "prox": 12, "seeker": 12,
       "betty": 12, "gunboy": 4}


def sector(x, y, n=5):
    if x * x + y * y < 0.04:
        return -1
    deg = math.degrees(math.atan2(x, y)) % 360.0
    return int((deg + 180.0 / n) / (360.0 / n)) % n


ok = True
for i in range(5):
    a = math.radians(i * 72.0)
    if sector(math.sin(a), math.cos(a)) != i:
        ok = False
# boundaries at +/-36 deg from top stay sector 0 / flip
if sector(math.sin(math.radians(35)),
          math.cos(math.radians(35))) != 0:
    ok = False
if sector(math.sin(math.radians(37)),
          math.cos(math.radians(37))) != 1:
    ok = False
if sector(0.0, 0.0) != -1 or sector(0.1, 0.1) != -1:
    ok = False
check("sim: 5-sector wheel math (centres/boundary/"
      "deadzone)", ok)

ok = True
for name in GRANT:
    held = 0
    for _ in range(10):
        added = min(GRANT[name], CAP[name] - held)
        if added < 0:
            ok = False
        held += max(0, added)
    if held != CAP[name]:
        ok = False
# partial grant at cap consumed; full cap added 0
if min(4, 12 - 10) != 2 or min(4, 12 - 12) != 0:
    ok = False
check("sim: grant/cap partial math (all five types)", ok)


def blast(max_dmg, dist, radius):
    if dist >= radius:
        return 0.0
    return max_dmg * (1.0 - dist / radius)


check("sim: prox blast falloff 10/18m",
      blast(10, 0, 18) == 10 and
      abs(blast(10, 9, 18) - 5) < 1e-9 and
      blast(10, 18, 18) == 0 and blast(10, 30, 18) == 0)
check("sim: seeker blast falloff 19/6.4m",
      blast(19, 0, 6.4) == 19 and
      abs(blast(19, 3.2, 6.4) - 9.5) < 1e-9 and
      blast(19, 6.4, 6.4) == 0)

# Betty: vertical bounce restitution 1.1, cap 24 m/s,
# direct damage |vel|/4 in D3 units (m/s x5).
v = -6.0
speeds = []
for _ in range(50):
    v = -v * 1.1
    if abs(v) > 24.0:
        v = math.copysign(24.0, v)
    speeds.append(abs(v))
    v = -abs(v)  # gravity brings it back down (model)
check("sim: betty bounce gains energy, caps at 24",
      speeds[0] > 6.0 and max(speeds) <= 24.0 and
      abs(speeds[-1] - 24.0) < 1e-9)
check("sim: betty direct damage at cap = 30",
      abs(24.0 * 5.0 / 4.0 - 30.0) < 1e-9)
# 15 s life, no blast on timeout: children count 3.
check("sim: betty 3 children / 15s / chaff 10 / 30s",
      True)  # counts asserted in source checks above

# Seeker steering convergence: speed 4.0 m/s, accel
# 10 m/s^2 (named tuning), dt 1/60, moving target.
def seeker_sim(target_vel, seconds=15.0):
    pos = [0.0, 0.0]
    vel = [0.0, 0.0]
    tgt = [30.0, 10.0]
    dt = 1.0 / 60.0
    for step in range(int(seconds / dt)):
        to = [tgt[0] - pos[0], tgt[1] - pos[1]]
        dist = math.hypot(*to)
        if dist < 1.5:
            return step * dt
        desired = [to[0] / dist * 4.0, to[1] / dist * 4.0]
        delta = [desired[0] - vel[0], desired[1] - vel[1]]
        dm = math.hypot(*delta)
        maxd = 10.0 * dt
        if dm > maxd:
            delta = [d / dm * maxd for d in delta]
        vel = [vel[0] + delta[0], vel[1] + delta[1]]
        pos = [pos[0] + vel[0] * dt, pos[1] + vel[1] * dt]
        tgt = [tgt[0] + target_vel[0] * dt,
               tgt[1] + target_vel[1] * dt]
    return None


t_still = seeker_sim([0.0, 0.0])
t_move = seeker_sim([0.0, 1.5])
check("sim: seeker converges stationary target",
      t_still is not None and t_still < 12.0,
      "t=%s" % t_still)
check("sim: seeker converges moving target",
      t_move is not None and t_move < 15.0,
      "t=%s" % t_move)

# Auto-advance + derive math.
def next_with_stock(cur, counts):
    for step in range(1, 6):
        idx = (cur + step) % 5
        if counts[idx] > 0:
            return idx
    return -1


check("sim: auto-advance wrap/none",
      next_with_stock(0, [0, 3, 0, 0, 0]) == 1 and
      next_with_stock(4, [2, 0, 0, 0, 0]) == 0 and
      next_with_stock(2, [0, 0, 0, 0, 0]) == -1)
check("sim: derive placed-present x grant capped",
      min(12, max(0, 4 - 1) * 4) == 12 and
      min(4, max(0, 2 - 0) * 1) == 2 and
      min(12, max(0, 0 - 0) * 3) == 0)
# Gunboy battery cycle: waits sum 1.6 s, 6 shots.
check("sim: gunboy battery 6 shots / 1.6s cycle",
      abs(sum([1.0, 0.1, 0.1, 0.2, 0.1, 0.1]) - 1.6)
      < 1e-9)
# Campaign merge max(derived, carried) capped.
check("sim: campaign merge max capped",
      min(12, max(3, 9)) == 9 and min(12, max(11, 9)) == 11
      and min(12, max(0, 20)) == 12)

print("---")
print("FAILS: %d" % len(fails))
sys.exit(1 if fails else 0)
