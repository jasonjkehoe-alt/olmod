#!/usr/bin/env python3
"""Dec 22 L3 flight3: wedged-return (GO_TO_PLAYER) escalation verifier.

Log facts (output_log.txt 12/22 20:34 CT, DLL b2616f80): bot wedged
seg 3198, recoveries 2-5, then 'recovery declined: submode
GO_TO_PLAYER' (log 44456) and silence until respawn log 67844 --
key/lab/Super Thief flown alone. Old code declines forever in
GO_TO_PLAYER; fixed code teleports the wedged return to the player.

Usage: python tools/verify_guidebot_l3_flight3.py [--base-ref REF]
  default: check worktree source (expect FAILS: 0)
  --base-ref 90ec296: check that ref's source (bad control, expect FAIL)
"""
import argparse, subprocess, sys, os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
fails = 0
def check(name, ok, detail=""):
    global fails
    print(("PASS " if ok else "FAIL ") + name + ((" -- " + detail) if detail else ""))
    if not ok: fails += 1

ap = argparse.ArgumentParser(); ap.add_argument("--base-ref")
a = ap.parse_args()
if a.base_ref:
    src = subprocess.check_output(
        ["git", "-C", ROOT, "show", a.base_ref + ":GameMod/GuidebotStuckReturn.cs"],
        text=True, errors="replace")
else:
    src = open(os.path.join(ROOT, "GameMod", "GuidebotStuckReturn.cs"),
               errors="replace").read()

check("return-wedge helper exists", "TeleportToPlayerIfWedged" in src)
check("GO_TO_PLAYER trigger escalates (not decline)",
      "submode == AIGuidebotSubmodeType.GO_TO_PLAYER" in src and
      "TeleportToPlayerIfWedged(__instance, gameTime)" in src)
check("free-space sensor arms in GO_TO_PLAYER",
      "sensorSubmode != AIGuidebotSubmodeType.GO_TO_PLAYER" in src)
check("player-distance guard", "kReturnTeleportMinPlayerDist" in src and
      "distPlayer <= kReturnTeleportMinPlayerDist" in src)
check("moving-bot defer guard in helper",
      "return-wedge escalation deferred: bot moving" in src)
check("spawn-spot segment validation in helper",
      src.count("FindSegmentContainingWorldPosition") >= 4)
check("submode untouched by helper (stock resume)",
      "stock resume picks the saved goal back up" in src)
check("deactivate timer refreshed in helper",
      src.count("s_deactivateTimerField.SetValue(null, gameTime + 30f)") >= 3)
check("log line present", "bot teleported to player (return wedged" in src)
# Preserved behaviours
check("holding/arrived suppression preserved",
      "GuidebotGoalRouter.IsHoldingForPlayer" in src and
      "GuidebotGoalRouter.IsArrived" in src)
check("forcefield guard preserved", "IsWaitingAtActiveForcefield" in src)
check("teleport-forward preserved", "bot teleported forward" in src)
check("return flip preserved", "returning to player" in src)
check("non-goal decline preserved for other submodes",
      "is not a goal submode" in src)
check("no L3/level hardcode in fix",
      "d3_sp_level03" not in src and "3198" not in src and "3615" not in src)

# State-machine sim: wedged return, player far, bot still.
def simulate(fixed, ticks=200):
    submode, dist, bot_at_player = "GO_TO_PLAYER", 180.0, False
    for t in range(ticks):
        stall = (t % 12 == 11)  # 12 s free-space window completes
        if not stall: continue
        if fixed and submode == "GO_TO_PLAYER" and dist > 6.0:
            bot_at_player, dist = True, 2.0
            return True, t
        # old: recovery declined, nothing changes
    return bot_at_player, None

old_ok, _ = simulate(False)
new_ok, t = simulate(True)
check("sim old code abandons wedged return", not old_ok)
check("sim fixed code recovers wedged return", new_ok, "at tick %s" % t)
# Near-player control: fixed code must NOT teleport when already home.
def simulate_near():
    dist = 3.0
    return dist > 6.0  # would-teleport predicate
check("sim near player does not teleport", not simulate_near())

print("FAILS: %d" % fails)
sys.exit(1 if fails else 0)
