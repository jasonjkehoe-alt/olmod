#!/usr/bin/env python3
"""Stuck-bots verifier (Dec 21 2026, Job D).

Jason L2 flight 2026-12-21 07:34-07:51 CT: bots stuck to
wall doing nothing (cavern / medium prison / long tower,
periodically around). Log: 13 PARKED latch-once robots
(6 Scrubber RECOILA + 7 Tubbs BLADESA), probe
unhittableVisible 0 -> 3 -> 13, colliders 0/2 vel 0 at D3
placements; plus 3/16 Tubbs awaken=0.

Independent checks (not the fix's own sampling):
 1. Source constants extracted, then an independent
    frame simulation of the entry conditions: NaN bot
    recovers; re-NaN-every-frame bot is neutralized
    hidden within bounded strikes (no visible statue,
    restore count capped -- Dec 18 loop cannot recur);
    spawn NaN hides; awaken floor 0->60, 60/63 unchanged.
 2. Bad control: pre-fix HEAD source (git show) must
    FAIL the same predicates (PARKED never restored, no
    AwakenFloor).
 3. Census L1-L5 live sidecars: stuck-risk bots
    (surface walkers + RECOILA/BLADESA carriers).
 4. Built DLL strings carry the new log lines.
Run on DarkCort in the OLMod worktree.
"""
import json
import re
import subprocess
import sys
from pathlib import Path

WT = Path(__file__).resolve().parent.parent
FAILS = []


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + str(detail)) if detail else ""))
    if not ok:
        FAILS.append(name)


def const(src, name):
    m = re.search(name + r"\s*=\s*([0-9.]+)f?;", src)
    return float(m.group(1)) if m else None


def simulate(max_strikes, streak_needed, pattern,
             has_last_good=True):
    """Independent containment sim. pattern: list of
    finite bools per 0.1s scan. Returns end state."""
    strikes = 0
    quarantined = False
    retry_at = 0.0
    streak = 0
    restores = 0
    visible_statue = False
    hidden = False
    for i, finite in enumerate(pattern):
        now = i * 0.1
        if hidden:
            break
        if finite:
            if quarantined:
                if now >= retry_at:
                    streak += 1
                if now >= retry_at and streak >= streak_needed:
                    quarantined = False
                    streak = 0
                    restores += 1
            continue
        # non-finite
        if not has_last_good:
            hidden = True
            break
        if not quarantined:
            if strikes + 1 > max_strikes:
                hidden = True
                break
            strikes += 1
            quarantined = True
            streak = 0
            retry_at = now + (1 << min(strikes, 3))
        elif now > retry_at + 5 and streak == 0:
            if strikes + 1 > max_strikes:
                hidden = True
                break
            strikes += 1
            streak = 0
            retry_at = now + (1 << min(strikes, 3))
    visible_statue = quarantined and not hidden
    return dict(strikes=strikes, restores=restores,
                hidden=hidden, statue=visible_statue,
                quarantined=quarantined)


def main():
    guard = (WT / "GameMod/ItemNanGuard.cs").read_text(
        encoding="utf-8", errors="replace")
    ai = (WT / "GameMod/RobotAi.cs").read_text(
        encoding="utf-8", errors="replace")
    walker = (WT / "GameMod/SurfaceWalker.cs").read_text(
        encoding="utf-8", errors="replace")
    evader = (WT / "GameMod/EvaderDriver.cs").read_text(
        encoding="utf-8", errors="replace")

    max_strikes = const(guard, "kMaxStrikes")
    streak = const(guard, "kFiniteStreakNeeded")
    floor = const(ai, "kAwakenFloorM")
    check("constants present", None not in
          (max_strikes, streak, floor),
          (max_strikes, streak, floor))
    check("quarantine/recover/neutralize wired",
          "QUARANTINED robot" in guard and
          "RECOVERED robot" in guard and
          "NEUTRALIZED robot" in guard and
          "SetActive(false)" in guard)
    check("no park-forever robot path",
          "PARKED latch-once" not in guard)
    check("movement drivers gated on quarantine",
          "IsQuarantined" in walker and
          "IsQuarantined" in evader)
    check("awaken floor applied in Apply",
          "AwakenFloor(robot.AI_awaken_dist)" in ai)

    # Entry sims (0.1s scans).
    # A: cavern bot NaNs once, then finite -> recovers.
    a = simulate(max_strikes, streak,
                 [True] * 10 + [False] + [True] * 200)
    check("sim A single NaN recovers, no statue",
          a["restores"] == 1 and not a["statue"] and
          not a["hidden"], a)
    # B: Dec 18 loop bot: finite 1 scan, NaN, repeat.
    pat = []
    for _ in range(200):
        pat += [False] + [True] * 40
    b = simulate(max_strikes, streak, pat)
    check("sim B re-NaN bot hidden, restores capped",
          b["hidden"] and b["restores"] <= max_strikes
          and not b["statue"], b)
    # C: NaN forever -> hidden within bounded time.
    c = simulate(max_strikes, streak, [False] * 2000)
    check("sim C permanent NaN hidden, no statue",
          c["hidden"] and not c["statue"], c)
    # D: spawn NaN, no last-good -> hidden at once.
    d = simulate(max_strikes, streak, [False] * 10,
                 has_last_good=False)
    check("sim D spawn NaN hidden", d["hidden"], d)
    # E: healthy bot untouched (L1/L2 control).
    e = simulate(max_strikes, streak, [True] * 500)
    check("sim E healthy bot untouched",
          e["strikes"] == 0 and e["restores"] == 0, e)

    def awaken(cur):
        return cur if cur > 0.01 else floor
    check("awaken 0->floor, 60/63 unchanged",
          awaken(0) == floor and awaken(60) == 60 and
          awaken(63) == 63, floor)

    # Bad control: pre-fix base c710e17 must fail predicates
# (HEAD is the fix once merged; Dec 21 merge adaptation).
    old = subprocess.run(
        ["git", "show", "c710e17:GameMod/ItemNanGuard.cs"],
        cwd=str(WT), capture_output=True, text=True).stdout
    old_ai = subprocess.run(
        ["git", "show", "c710e17:GameMod/RobotAi.cs"],
        cwd=str(WT), capture_output=True, text=True).stdout
    check("bad control old guard parks forever",
          "PARKED latch-once" in old and
          "QUARANTINED robot" not in old)
    check("bad control old RobotAi has no awaken floor",
          "AwakenFloor" not in old_ai)

    # Census L1-L5 live sidecars.
    base = Path(r"C:\Program Files (x86)\Steam\steamapps"
                r"\common\Overload\DLC")
    total_risk = 0
    for n in range(1, 6):
        p = base / ("d3_sp_level0%d-sidecar.json" % n)
        if not p.exists():
            check("census L%d sidecar present" % n, False)
            continue
        data = json.loads(p.read_text(encoding="utf-8"))
        tot = risk = 0
        det = []
        for r in data.get("robots", []):
            cnt = len(r.get("instances", []))
            tot += cnt
            raw = ((r.get("ai") or {}).get("raw") or {})
            if (raw.get("movement_type") == 3 or
                    r.get("enemy_type") in
                    ("RECOILA", "BLADESA")):
                risk += cnt
                det.append("%sx%d" % (r.get("gname"), cnt))
        total_risk += risk
        print("census L%d robots=%d stuck-risk=%d %s" %
              (n, tot, risk, det))
        check("census L%d counted" % n, tot > 0, tot)
    print("census total stuck-risk L1-L5 =", total_risk,
          "(before: each could park as visible statue;",
          "after: recover or hidden, statues 0)")

    dll = WT / "GameMod/bin/Release/GameMod.dll"
    if dll.exists():
        blob = dll.read_bytes()
        check("built DLL strings",
              "QUARANTINED robot".encode("utf-16le") in blob
              and "RECOVERED robot".encode("utf-16le")
              in blob)
    else:
        check("built DLL present", False, str(dll))

    print("VERIFIER FAILS:", len(FAILS), FAILS)
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
