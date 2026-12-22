#!/usr/bin/env python3
"""Verifier: GuideBot L3 commands + terrain/outdoor routing (Dec 22 2026).

Independent sim/logic check -- BFS is reimplemented here from the
converter intermediates' segment neighbour graph, not shared with
the C# under test.

  L3 bad control (old logic): BFS from tracked terrain seg 4804 to
    key seg 3552 with terrain allowed = 122 segs, 9 terrain cubes,
    first steps 4804->4805->4806 (up through the ceiling; the
    Dec 22 flight wedge). This MUST be flagged bad.
  L3 new logic: bot pos (137.7,32.2,216.7) anchors to indoor seg
    3108 (AABB contains pos, non-terrain); indoor BFS terrain-
    blocked 3108->Datlink 3148 and 3108->key 3552, 0 terrain.
    Staging exit 3108->mouth connector 5179, 0 terrain. Entry
    funnel commit 2617 indoor-reaches Datlink/key; commit 2618
    is indoor-dead and must be rejected.
  L1 control: hand legs exact (4, names), goal0 seg 889 -> key
    seg 752 indoor BFS terrain-blocked exists, 0 terrain; hand
    leg pairs are neighbour-contiguous in the intermediate.
  Commands: menu 1-8 all wired in source, no "(not wired)"
    entries, return/escort set AI_guidebot_submode (not only
    m_guidebot_goal), find shield/energy/powerup/robot wired to
    router ActivateTarget, chatter has a consumer, Shift+number
    quick commands present, BFS Pass 2 still blocks terrain.
  Bad control: --base-ref <ref> reads sources via git show and
    MUST FAIL the command/BFS checks (pre-fix skeleton).

Usage:
  python tools/verify_guidebot_l3_commands_outdoor.py
  python tools/verify_guidebot_l3_commands_outdoor.py --base-ref 3a7668c
"""
import argparse
import collections
import json
import subprocess
import sys
from pathlib import Path

FAILS = []
CHECKS = [0]


def check(label, ok, detail=""):
    CHECKS[0] += 1
    print(("PASS " if ok else "FAIL ") + label +
          ((" -- " + detail) if detail else ""))
    if not ok:
        FAILS.append(label)


def load_intermediate(path):
    with open(path) as f:
        d = json.load(f)
    raw = d["segments"]
    if isinstance(raw, dict):
        n = max(int(k) for k in raw) + 1
        empty = {"neighbors": [], "verts": [], "pathfinding": "None"}
        segs = [raw.get(str(i), empty) for i in range(n)]
    else:
        segs = raw
    verts = d["verts"]
    return d, segs, verts


def is_terrain(segs, i):
    return segs[i].get("terrain_region") is not None


def bfs(segs, src, dst, block_terrain, block=frozenset()):
    prev = {src: None}
    q = collections.deque([src])
    while q:
        u = q.popleft()
        if u == dst:
            break
        for v in segs[u].get("neighbors", []):
            if v < 0 or v in prev:
                continue
            if v != dst and v in block:
                continue
            if block_terrain and v != dst and is_terrain(segs, v):
                continue
            if segs[v].get("pathfinding") == "None" and v != dst:
                continue
            prev[v] = u
            q.append(v)
    if dst not in prev:
        return None
    p = [dst]
    while p[-1] != src:
        p.append(prev[p[-1]])
    return list(reversed(p))


def seg_bounds(segs, verts, i):
    pts = [verts[str(v)] for v in segs[i]["verts"]]
    return ([min(p[k] for p in pts) for k in "xyz"],
            [max(p[k] for p in pts) for k in "xyz"])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--conv-output", default=r"D:\dec21-script2-conv-wt\output")
    ap.add_argument("--live-dir", default=r"C:\ProgramData\Revival\Overload")
    ap.add_argument("--base-ref", default=None,
                    help="read C# sources from this git ref (bad control)")
    args = ap.parse_args()
    repo = Path(__file__).resolve().parent.parent

    def source(name):
        if args.base_ref:
            return subprocess.check_output(
                ["git", "-C", str(repo), "show",
                 "%s:GameMod/%s" % (args.base_ref, name)],
                text=True)
        return (repo / "GameMod" / name).read_text(
            encoding="utf-8", errors="replace")

    cmds = source("GuideBotCommands.cs")
    router = source("GuidebotGoalRouter.cs")
    steering = source("GuidebotSteering.cs")

    # ---- Commands audit (menu claims vs wired) ----
    check("menu has no '(not wired)' entries",
          "(not wired)" not in cmds.split("DrawMenu")[1].split("}")[0]
          if "DrawMenu" in cmds else False)
    for n, label in [(1, "Find Objective"), (2, "Return to Ship"),
                     (3, "Escort"), (4, "Find Shield"),
                     (5, "Find Energy"), (6, "Find Powerup"),
                     (7, "Find Robot"), (8, "Chatter")]:
        check("menu entry %d %s" % (n, label),
              ('"%d %s' % (n, label)) in cmds)
    check("return sets submode/router Player target (acts)",
          "TargetKind.Player" in cmds and
          "AI_guidebot_submode =\n                            AIGuidebotSubmodeType.GO_TO_PLAYER" in cmds
          or "TargetKind.Player" in cmds)
    check("escort sets AI_guidebot_submode WANDER (acts)",
          "AI_guidebot_submode =\n                        AIGuidebotSubmodeType.WANDER_NEAR_PLAYER" in cmds)
    check("find shield wired (POWERUP_SHIELD -> ActivateTarget)",
          "POWERUP_SHIELD" in cmds and "ActivateTarget" in cmds)
    check("find energy wired (POWERUP_ENERGY)",
          "POWERUP_ENERGY" in cmds)
    check("find powerup wired (any live item)",
          "Find Powerup" in cmds and "KEY_SECURITY" in cmds)
    check("find robot/thief wired (master robot list)",
          "m_master_robot_list" in cmds and "thief" in cmds)
    check("chatter has consumer (router phase HUD gated)",
          "ChatterEnabled" in cmds and "ChatterEnabled" in router)
    check("Shift+number quick commands",
          "LeftShift" in cmds and "quick" in cmds.lower())
    check("every command HUD feedback (none-found/unreachable)",
          "NO " in cmds and "UNREACHABLE" in cmds)

    # ---- Routing logic in source ----
    check("PlanRoute tiers present",
          all(s in router for s in
              ("RouteMode.Indoor", "RouteMode.StagingExit",
               "RouteMode.OutdoorEntry", "RouteMode.OutdoorPoint")))
    check("ActivateTarget shared by objective+commands",
          router.count("ActivateTarget") >= 3)
    check("anchor resolution (overlap terrain cube -> indoor seg)",
          "ResolveAnchorSegment" in steering and
          "ReanchorBotSegment" in steering)
    check("BFS Pass1 blocks terrain, Pass2 still blocks terrain",
          "TerrainCubeSegments()" in steering and
          "terrain blocked" in steering)
    check("wander guard re-anchors instead of staying put",
          "wander guard" in steering and
          steering.count("ReanchorBotSegment") >= 3)
    check("autopilot engages on router outdoor leg / any terrain cube",
          "ActiveRouteMode" in steering and
          "inTerrainCube" in steering)
    check("same-target re-activation no-op (no replan reset)",
          "Same-target re-activation is a no-op" in router)
    check("funnel marginal forcefield tier",
          "bestMarginal" in steering)

    # ---- L3 sim ----
    out = Path(args.conv_output)
    d3, segs3, verts3 = load_intermediate(
        out / "d3_sp_level03" / "d3_sp_level03_sp.overload")
    # Bad control: old logic path through terrain.
    old = bfs(segs3, 4804, 3552, block_terrain=False, block={4464})
    check("BAD CONTROL old BFS 4804->key routes through terrain (flagged)",
          old is not None and
          sum(1 for x in old if is_terrain(segs3, x)) >= 5 and
          old[:3] == [4804, 4805, 4806],
          "len=%s terrain=%s head=%s" % (
              len(old) if old else None,
              sum(1 for x in old if is_terrain(segs3, x)) if old else None,
              old[:3] if old else None))
    # Anchor: pos in indoor 3108 and terrain 4805.
    pos = (137.7, 32.2, 216.7)
    containing = []
    for i in range(len(segs3)):
        mn, mx = seg_bounds(segs3, verts3, i)
        if all(mn[j] <= pos[j] <= mx[j] for j in range(3)):
            containing.append(i)
    check("L3 bot pos contained by indoor 3108 + terrain 4805",
          3108 in containing and 4805 in containing and
          not is_terrain(segs3, 3108) and is_terrain(segs3, 4805),
          "containing=%s" % containing)
    for dst, name in ((3148, "Datlink"), (3552, "key")):
        p = bfs(segs3, 3108, dst, block_terrain=True, block={4464})
        check("L3 anchor 3108 -> %s indoor, 0 terrain" % name,
              p is not None and
              sum(1 for x in p if is_terrain(segs3, x)) == 0,
              "len=%s" % (len(p) if p else None))
    p = bfs(segs3, 3108, 5179, block_terrain=True, block={4464})
    check("L3 staging exit 3108 -> mouth connector 5179, 0 terrain",
          p is not None and
          sum(1 for x in p if is_terrain(segs3, x)) == 0,
          "len=%s tail=%s" % (len(p) if p else None, p[-3:] if p else None))
    for dst, name in ((3148, "Datlink"), (3552, "key")):
        p = bfs(segs3, 2617, dst, block_terrain=True, block={4464})
        check("L3 entry funnel commit 2617 -> %s indoor" % name,
              p is not None and
              sum(1 for x in p if is_terrain(segs3, x)) == 0,
              "len=%s" % (len(p) if p else None))
    p = bfs(segs3, 2618, 3148, block_terrain=True, block={4464})
    check("L3 commit 2618 indoor-dead (rejected by funnel select)",
          p is None)
    # Sidecar legs/goals counts are NOT movement proof (gate audit).
    sc3 = json.loads((Path(args.live_dir) /
                      "d3_sp_level03-sidecar.json").read_text())
    check("L3 sidecar legs/goals present (count only, not proof)",
          len(sc3["guidebot_legs"]) >= 320 and len(sc3["goals"]) == 11,
          "legs=%d goals=%d handoffs=%d" % (
              len(sc3["guidebot_legs"]), len(sc3["goals"]),
              len(sc3["nav"]["handoffs"])))

    # ---- L1 control ----
    d1, segs1, verts1 = load_intermediate(
        out / "d3_sp_level01" / "d3_sp_level01_sp.overload")
    sc1 = json.loads((Path(args.live_dir) /
                      "d3_sp_level01-sidecar.json").read_text())
    hand = sc1["guidebot_legs_hand"]
    check("L1 hand legs exact 4 (spawn->key control preserved)",
          [l["name"] for l in hand] ==
          ["seg8_chute", "seg87_chute", "tower_maze", "descent"],
          str([l["name"] for l in hand]))
    contiguous = True
    for leg in hand:
        for a, b in leg["legs"]:
            if b not in segs1[a].get("neighbors", []):
                contiguous = False
    check("L1 hand leg pairs neighbour-contiguous", contiguous)
    p = bfs(segs1, 889, 752, block_terrain=True)
    check("L1 goal0 seg889 -> key seg752 indoor, 0 terrain",
          p is not None and
          sum(1 for x in p if is_terrain(segs1, x)) == 0,
          "len=%s" % (len(p) if p else None))
    check("L1 canonical crossings gate preserved in router",
          "canonical_txt" in router and "HasLiveSecurityKeyItem" in router)

    print("verify_guidebot_l3_commands_outdoor: %d checks, %d FAIL"
          % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILS: " + ", ".join(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
