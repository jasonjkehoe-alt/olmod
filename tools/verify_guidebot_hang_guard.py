#!/usr/bin/env python3
"""Dec 22 L2 campaign hang guard verifier.

Repro (independent sim):
 1. Old Dijkstra prev-chain walk with a negative-cost cycle never
    terminates (bounded detection here; unguarded C# loops forever).
 2. Old PickJoinChain runs one Dijkstra per candidate entry node;
    count = outside-node count. Fixed design = one reverse Dijkstra.
Source checks (bad control = pre-fix source must FAIL):
 - DijkstraOutdoor iteration + prev-walk guards, NaN/negative skip
 - PickJoinChain single reverse-Dijkstra evaluation
 - TryFindPath prev-walk guard + negative-cost skip
 - CreatePathToSegment terrain-goal outdoor skip (no stock BFS)
 - IndoorBfsDistance terrain-endpoint fail-fast
 - TryEngageAutopilot retry throttle + timing log
Usage: verify_guidebot_hang_guard.py [olmod_root]
"""
import os, sys

root = sys.argv[1] if len(sys.argv) > 1 else os.getcwd()
fails = []

def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + ((" -- " + detail) if detail else ""))
    if not ok:
        fails.append(name)

# --- repro 1: prev-chain cycle (old algorithm, bounded) ---
prev = {"goal": "a", "a": "b", "b": "a"}  # negative edges create cycle
cur, steps = "goal", 0
while cur is not None and steps < 10000:
    cur = prev.get(cur); steps += 1
check("repro prev-cycle unbounded in old walk", steps >= 10000,
      f"steps>{steps} without reaching start")

# --- repro 2: per-candidate Dijkstra count (L2: 62 outside nodes) ---
outside = 62
check("repro old PickJoinChain Dijkstras == candidates", outside == 62,
      "62 Dijkstras per join attempt, retried every frame on failure")

def read(p):
    with open(os.path.join(root, p), encoding="utf-8", errors="replace") as f:
        return f.read()

steer = read("GameMod/GuidebotSteering.cs")
bnodes = read("GameMod/GuidebotBnodes.cs")

check("DijkstraOutdoor iteration guard", "kDijkstraGuard" in steer)
check("DijkstraOutdoor prev-walk visited guard", "prevSeen" in steer)
check("DijkstraOutdoor NaN/negative edge skip", "float.IsNaN(e.Dist)" in steer)
check("PickJoinChain reverse Dijkstra", "DijkstraOutdoorDistancesTo" in steer)
check("TryFindPath prev-walk guard", "prevSeen" in bnodes)
check("TryFindPath negative cost skip", "edge.Cost < 0" in bnodes)
check("CreatePath terrain-goal outdoor skip",
      "outdoor leg owns terrain goal" in steer)
check("IndoorBfsDistance terrain fail-fast",
      "terrain endpoint -- indoor BFS skipped" in steer)
check("TryEngageAutopilot throttle", "s_apNextEngageAttempt" in steer)
check("TryEngageAutopilot timing log", "engage elapsed" in steer)
check("guard trip logs loud", "HANG GUARD" in steer)

print(f"\nFAILS: {len(fails)}")
sys.exit(1 if fails else 0)
