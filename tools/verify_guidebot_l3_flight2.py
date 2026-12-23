#!/usr/bin/env python3
"""Verifier: GuideBot L3 flight 2 (Dec 22 2026, bundle 330ece86,
session 18:44-19:14 CT, output_log 50,568 lines).

Independent check -- leg selection, Y-clamp and motion are
reimplemented here from the deployed L3 sidecar + logged bot
position, not shared with the C# under test.

Root cause proven from the log:
  Sidecar leg r81_n0_n1_rev (non_monotonic, reach 2.0) waypoint 1
  is (191.19, 33.55, 137.65); traversing segs 3087->3088 span
  Y -12.2..19.7. The Dec 22 Y-clamp aims dest Y at leg centre
  3.8, and the bot sat at (191.2, 3.8, 137.6) -- the clamped
  destination WAS the bot. EvalSidecarLegPure's reach test uses
  the raw waypoint (29.8 m away), so the index never advanced;
  the leg frame-final re-asserted a self-destination for ~17k
  dest lines (log 16195-40356) until stock deactivated the bot
  ("cannot get to player", log 40352). Every stall sensor gated
  on dest > 1 m away was blind to a self-destination.
  Fix: a waypoint whose CLAMPED dest is within reach is reached
  in clamped space -- advance past it / hand back to stock.
  Legs the clamp does not touch (L1 hand legs) are unchanged.

Secondary: multi-item destroyed-item switch fired for a dallas
goal (Acquire the Data Cartridge, 54x) -- gate to destroy /
player_weapon comp modes, same gate as ResolveLiveTargetPos.

Bad control: --base-ref live (8631333, bundle source) MUST FAIL
the source checks.
"""
import argparse, json, math, subprocess, sys
from pathlib import Path

FAILS = []; CHECKS = [0]
def check(label, ok, detail=""):
    CHECKS[0] += 1
    print(("PASS " if ok else "FAIL ") + label +
          ((" -- " + detail) if detail else ""))
    if not ok: FAILS.append(label)

def clamp_y(dest, lo, hi, bot_y):
    if bot_y < lo or bot_y > hi: return list(dest), False
    if lo - 1 <= dest[1] <= hi + 1: return list(dest), False
    d = list(dest); d[1] = (lo + hi) / 2
    return d, True

def select_dest(leg, bot, lo, hi, fixed, start_idx=1):
    """Non-monotonic selection + Y-clamp, old vs fixed."""
    wps = leg["waypoints"]; reach = leg.get("reach_m") or 2.0
    idx = start_idx
    for _ in range(len(wps) + 1):
        while idx < len(wps) and math.dist(bot, wps[idx]) < reach:
            idx += 1
        if idx >= len(wps):
            return None, idx
        dest, clamped = clamp_y(wps[idx], lo, hi, bot[1])
        if fixed and clamped and math.dist(bot, dest) < reach:
            idx += 1
            continue
        return dest, idx
    return None, idx

def sim(leg, bot, lo, hi, fixed, steps=600):
    """Accel/drag motion toward the selected dest each step,
    re-selecting as the bot moves (index sticky)."""
    pos = list(bot); vel = [0.0, 0.0, 0.0]; idx = 1
    for step in range(steps):
        dest, idx = select_dest(leg, pos, lo, hi, fixed, idx)
        if dest is None:
            return step, pos, idx, None
        for j in range(3):
            vel[j] += (dest[j] - pos[j]) * 0.02
            vel[j] *= 0.92
            pos[j] += vel[j] * 0.05 * 10
        pos[1] = max(lo + 0.3, min(pos[1], hi - 0.3))
    dest, idx = select_dest(leg, pos, lo, hi, fixed, idx)
    return None, pos, idx, dest

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--live-dir", default=r"C:\ProgramData\Revival\Overload")
    ap.add_argument("--base-ref", default=None)
    args = ap.parse_args()
    repo = Path(__file__).resolve().parent.parent
    if args.base_ref:
        steering = subprocess.check_output(
            ["git", "-C", str(repo), "show",
             "%s:GameMod/GuidebotSteering.cs" % args.base_ref], text=True)
        router = subprocess.check_output(
            ["git", "-C", str(repo), "show",
             "%s:GameMod/GuidebotGoalRouter.cs" % args.base_ref], text=True)
    else:
        steering = (repo / "GameMod" / "GuidebotSteering.cs").read_text(
            encoding="utf-8", errors="replace")
        router = (repo / "GameMod" / "GuidebotGoalRouter.cs").read_text(
            encoding="utf-8", errors="replace")

    # ---- source audit ----
    check("Y-clamp collapse advance present (clamped-space reach)",
          "reached in Y-clamped space" in steering and
          "bool collapsed" in steering)
    check("collapse hand-back: monotonic / exhausted -> stock, no self-aim",
          'matched.Mode != "non_monotonic"' in steering)
    new_code = ""
    if "Y-clamp collapse deadlock" in steering:
        new_code = "\n".join(
            ln for ln in steering.split("Y-clamp collapse deadlock")[1]
            .split("legName = matched.Name")[0].splitlines()
            if not ln.strip().startswith("//"))
    check("no level/seg hardcodes in new code (comments excluded)",
          bool(new_code) and all(x not in new_code
              for x in ("3087", "3088", "r81", "191.2")))
    check("destroyed-item switch gated to destroy/player_weapon",
          'rec.CompMode == "destroy"' in router and
          "current target item destroyed" in router)

    live = Path(args.live_dir)
    sc3 = json.loads((live / "d3_sp_level03-sidecar.json").read_text())
    legs = {l["name"]: l for l in sc3["guidebot_legs"]}
    leg = legs["r81_n0_n1_rev"]
    bot = (191.2, 3.8, 137.6)      # logged frozen position
    lo, hi = -12.2, 19.7           # logged leg Y range 3087->3088
    check("r81 is non_monotonic reach 2.0, wp1 above leg ceiling",
          leg["mode"] == "non_monotonic" and leg["reach_m"] == 2.0 and
          leg["waypoints"][1][1] - hi > 10,
          "wp1=%s" % (leg["waypoints"][1],))
    old_dest, old_idx = select_dest(leg, bot, lo, hi, fixed=False)
    check("BAD CONTROL old clamped dest == bot (self-destination)",
          old_dest is not None and math.dist(bot, old_dest) < 0.1,
          "old_dest=%s idx=%d" % (old_dest, old_idx))
    new_dest, new_idx = select_dest(leg, bot, lo, hi, fixed=True)
    check("fixed selection advances past collapsed wp to a real aim",
          new_dest is not None and new_idx == 2 and
          math.dist(bot, new_dest) > 10,
          "new_dest=%s idx=%d dist=%.1f" % (
              new_dest, new_idx, math.dist(bot, new_dest)))
    # Motion sim: old stays pinned, fixed drives away / progresses.
    _, old_pos, _, _ = sim(leg, bot, lo, hi, fixed=False)
    check("motion sim BAD CONTROL: old self-aim displacement ~0 in 600 steps",
          math.dist(bot, old_pos) < 0.5,
          "end=%s disp=%.2f" % ([round(x, 1) for x in old_pos],
                                math.dist(bot, old_pos)))
    _, new_pos, new_sidx, _ = sim(leg, bot, lo, hi, fixed=True)
    check("motion sim: fixed aim drives bot >10 m (index progresses)",
          math.dist(bot, new_pos) > 10,
          "end=%s disp=%.1f idx=%d" % ([round(x, 1) for x in new_pos],
                                       math.dist(bot, new_pos), new_sidx))
    # Control: a waypoint the clamp does not collapse is untouched.
    bot2 = (191.2, 3.8, 120.0)
    d_old, _ = select_dest(leg, bot2, lo, hi, fixed=False)
    d_new, _ = select_dest(leg, bot2, lo, hi, fixed=True)
    check("control: non-collapsed clamped dest identical old vs fixed",
          d_old == d_new and math.dist(bot2, d_new) > 2.0,
          "dest=%s" % (d_new,))

    # ---- L1 control: hand legs exact, clamp/collapse no-op ----
    sc1 = json.loads((live / "d3_sp_level01-sidecar.json").read_text())
    hand = sc1["guidebot_legs_hand"]
    check("L1 hand legs exact 4 (F6/hand preserved)",
          [l["name"] for l in hand] ==
          ["seg8_chute", "seg87_chute", "tower_maze", "descent"])

    # ---- multi-item gate sim ----
    def switch_fires(comp_mode, n_items, dead, fixed):
        if n_items <= 1 or not dead: return False
        if fixed and comp_mode not in ("destroy", "player_weapon"):
            return False
        return True
    check("BAD CONTROL old gate: dallas multi-item reads destroyed (54x log)",
          switch_fires("dallas", 2, True, fixed=False))
    check("fixed gate: dallas multi-item does not switch, destroy still does",
          not switch_fires("dallas", 2, True, fixed=True) and
          switch_fires("destroy", 5, True, fixed=True) and
          switch_fires("player_weapon", 2, True, fixed=True))
    g2 = [g for g in sc3["goals"] if g["index"] == 2][0]
    check("L3 goal2 is the dallas multi-item case from the log",
          g2["comp_mode"] == "dallas" and len(g2["items"]) == 2,
          "title=%s" % g2["title"])

    print("verify_guidebot_l3_flight2: %d checks, %d FAIL"
          % (CHECKS[0], len(FAILS)))
    if FAILS: print("FAILS: " + ", ".join(FAILS))
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
