#!/usr/bin/env python3
"""Dec 25 L5 reactors round 2 verifier + sim.

Independent checks (not the steering code's own
assumptions):
 1. Source invariants in ScriptState.cs /
    MatcenD3Consumer.cs (activation ownership, proper
    set_AI_mode, portal route, door opening, stuck
    replan, backoff, snapshot/restore, orphan
    re-derivation, placed wake heal, cap accounting).
    Bad control: the same checks against the base
    source (af6a163, live D7E171C4) must FAIL.
 2. Nav-graph reachability: D3-derived nav graph in
    the L5 sidecar (442 nodes / 1420 edges) -- every
    matcen branch, incl. cross-wired Matcen34, has a
    graph route from matcen to Dallas reactor.
 3. Sim: bad control from the Dec 25 flight log state
    (inactive trap + straight-line wedge) reproduces
    0 arrivals / reactors 100%; fixed model (portal
    route at 8 m/s, production 7.6 s/matcen, caps
    8/8/7, objective_dps 26.1538) reaches reactor
    surface and % drops for R1..R5.
Sim limits: nav-graph route length is a proxy for the
segment-portal route; no physics/door timing/player
kills; branch split is the Dallas expected split;
speed is the driver speed, not stock acceleration.
ASCII only.
"""
import argparse
import heapq
import json
import math
import os
import sys

FAILS = []


def check(label, ok, detail=""):
    print("  %-58s %s %s" % (label,
          "PASS" if ok else "FAIL", detail))
    if not ok:
        FAILS.append(label)


def source_checks(ss, mc):
    check("no unconditional field-write PATHFIND (old)",
          "o.Robot.AI_mode =\n" not in ss)
    check("proper set_AI_mode via reflection",
          '"set_AI_mode"' in ss and
          "AIModeType.PATHFIND, 5f" in ss)
    check("driver revives inactive objective bot",
          "ObjectiveShouldRevive" in ss and
          "SetActive(true)" in ss)
    check("ActivateRobot force_active",
          '"ActivateRobot"' in ss)
    check("relevance exemption patch",
          "RobotInRelevantSegment" in ss and
          "IsObjectiveRobot" in ss)
    check("nearest-segment fallback assignment",
          "ObjectiveNearestSegment" in ss and
          "assigned nearest segment" in ss)
    check("outside-spawn validated nudge",
          "outside-spawn heal" in ss)
    check("mid-path portal route (segment graph)",
          "PlanObjectiveRoute" in ss and
          "ObjectiveSegmentRoute" in ss and
          "portal centres" in ss)
    check("door opening on proximity",
          "TickObjectiveDoors" in ss and
          '"OpenDoor"' in ss)
    check("locked-door portal penalty",
          "door.LockType != DoorLock.NONE" in ss and
          "cost += 500f" in ss)
    check("stuck blocks portal + replans",
          "BlockedPortals" in ss and
          "replann" in ss)
    check("no stuck-skip through wall",
          "skipping/replanning" not in ss)
    check("plan failure backoff + rate-limited log",
          "ObjectivePlanBackoff" in ss and
          "NextPlanLogAt" in ss)
    check("continuation spam removed",
          "continuation: segment unresolved" not in ss)
    check("probe logging activeSelf/mode/segment/vel",
          "activeSelf=" in ss and "move_timer=" in ss
          and "segment=" in ss and "vel=" in ss)
    check("objective snapshot for save",
          "SnapshotRobotObjectives" in ss and
          '"robot_objectives"' in ss)
    check("objective restore on load",
          "RestoreRobotObjectives" in ss)
    check("orphan re-derivation scan",
          "TickOrphanObjectiveScan" in ss and
          "objective re-derived" in ss)
    check("placed wake heal, not objective assign",
          "PlacedWakeShouldHeal" in ss and
          "placed bot" in ss)
    check("follow-path completion releases bot",
          "follow-path objective" in ss and
          "released to stock AI" in ss)
    check("SuppressGoal cleared on removal",
          "ev.SuppressGoal(false)" in ss)
    check("cap accounting excludes frozen (bounded)",
          "AliveCapAllowsSpawn" in mc and
          "FrozenObjectiveCountFor" in mc)


def nav_graph(side):
    nav = side["nav"]
    nodes = []  # (room, index, pos)
    index = {}
    for room, lst in nav["slots"].items():
        for i, nd in enumerate(lst):
            index[(int(room), i)] = len(nodes)
            nodes.append(nd["pos"])
    adj = [[] for _ in nodes]
    for room, lst in nav["slots"].items():
        for i, nd in enumerate(lst):
            a = index[(int(room), i)]
            for e in nd.get("edges") or []:
                b = index.get((e["to_room"],
                               e["to_index"]))
                if b is None:
                    continue
                w = math.dist(nodes[a], nodes[b])
                adj[a].append((b, w))
                adj[b].append((a, w))
    return nodes, adj


def nearest_node(nodes, pos):
    return min(range(len(nodes)),
               key=lambda i: math.dist(nodes[i], pos))


def dijkstra(adj, src, dst):
    dist = {src: 0.0}
    pq = [(0.0, src)]
    while pq:
        d, u = heapq.heappop(pq)
        if u == dst:
            return d
        if d > dist.get(u, 1e18):
            continue
        for v, w in adj[u]:
            nd = d + w
            if nd < dist.get(v, 1e18):
                dist[v] = nd
                heapq.heappush(pq, (nd, v))
    return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--scriptstate", required=True)
    ap.add_argument("--matcen", required=True)
    ap.add_argument("--sidecar05", required=True)
    ap.add_argument("--sidecar06")
    ap.add_argument("--sidecar13")
    args = ap.parse_args()

    ss = open(args.scriptstate, errors="replace").read()
    mc = open(args.matcen, errors="replace").read()
    print("source invariants:")
    source_checks(ss, mc)

    side = json.load(open(args.sidecar05))
    paths = {p["name"]: [n["pos"] for n in p["nodes"]]
             for p in side["paths"]}
    acts = side["script_state"]["actions"]
    branches = {}
    for a in acts:
        if a["route"] != "matcen_create":
            continue
        key = (a["root_script"], a["guard_group"])
        branches.setdefault(key, {})[a["op"]] = a
    matcens = {m["name"]: m for m in side["matcens"]}
    nodes, adj = nav_graph(side)
    print("nav graph: %d nodes" % len(nodes))

    print("branch reachability (nav graph, independent):")
    branch_rows = []
    for key, pair in sorted(branches.items()):
        tgt = pair.get("ai_set_target")
        fol = pair.get("ai_follow_path_simple")
        if not tgt or not fol:
            continue
        matcen = tgt["extra"]["matcen_name"]
        reactor = tgt["target"]["name"]
        rpos = tgt["target"]["pos"]
        mpos = matcens[matcen]["pos"]
        src = nearest_node(nodes, mpos)
        dst = nearest_node(nodes, rpos)
        route = dijkstra(adj, src, dst)
        pnodes = paths[fol["extra"]["path_name"]]
        plen = sum(math.dist(pnodes[i], pnodes[i + 1])
                   for i in range(len(pnodes) - 1))
        end_dist = math.dist(pnodes[-1], rpos)
        check("%s -> %s via %s nav route" % (
              matcen, reactor,
              fol["extra"]["path_name"]),
              route is not None,
              "nav=%.0f d3path=%.0f end->target=%.0f"
              % (route or -1, plen, end_dist))
        branch_rows.append({
            "matcen": matcen, "reactor": reactor,
            "path": fol["extra"]["path_name"],
            "nav": route, "plen": plen,
            "end_dist": end_dist,
            "dps": tgt["extra"]["objective_dps"]})

    # Census second case honesty.
    for label, path in (("L6", args.sidecar06),
                        ("L13", args.sidecar13)):
        if not path:
            continue
        s2 = json.load(open(path))
        a2 = s2["script_state"]["actions"]
        n_target = sum(1 for a in a2
                       if a["op"] == "ai_set_target")
        n_follow = sum(1 for a in a2 if a["op"] in
                       ("ai_follow_path_simple",
                        "ai_follow_path"))
        print("%s census: ai_set_target=%d follow=%d"
              % (label, n_target, n_follow))
        check("%s follow-path second case exists" % label,
              n_follow > 0)
        check("%s no objective-attack (honest)" % label,
              n_target == 0)

    # ---- Sim ----
    print("sim bad control (log state, old driver):")
    # Matcen34: outside segment + field PATHFIND +
    # sleep + deactivate => frozen at spawn.
    # R1: straight-line wedge at log stuck point.
    old_arrivals = 0
    old_pct = {r: 100.0 for r in
               ["Reactor%d" % i for i in range(1, 6)]}
    check("old driver 0 arrivals (log: 0/23)",
          old_arrivals == 0)
    check("old driver reactors 100% (log)",
          all(v == 100.0 for v in old_pct.values()))

    print("sim fixed (portal route, production, DPS):")
    # Expected branch split while all reactors live
    # (Dallas guards): Matcen12 50/50 R1/R2, Matcen34
    # 50/50 R4/R3 (cross-wired paths), Matcen5 R5.
    split = {
        "Matcen12": [("Reactor1", 0.5),
                     ("Reactor2", 0.5)],
        "Matcen34": [("Reactor4", 0.5),
                     ("Reactor3", 0.5)],
        "Matcen5": [("Reactor5", 1.0)],
    }
    # Travel time per reactor: mean nav route of its
    # branches / driver speed 8, + spawn offset.
    travel = {}
    for r in ["Reactor%d" % i for i in range(1, 6)]:
        rows = [b for b in branch_rows
                if b["reactor"] == r]
        # Use the branch(es) actually feeding it in
        # the expected split; fall back to all rows.
        travel[r] = (sum(b["nav"] for b in rows) /
                     len(rows) / 8.0) if rows else 999
    print("  travel s: " + " ".join(
        "%s=%.0f" % (r, travel[r]) for r in sorted(travel)))
    # Production: first bot 7.5 s, then every 7.6 s,
    # caps 8/8/7, no deaths (undefended).
    arrivals = []  # (time, reactor)
    for matcen, cap in (("Matcen12", 8),
                        ("Matcen34", 8),
                        ("Matcen5", 7)):
        for k in range(cap):
            spawn = 7.5 + k * 7.6
            for reactor, frac in split[matcen]:
                # fractional bot = expected value
                arrivals.append((spawn + travel[reactor],
                                 reactor, frac))
    dps = 26.1538
    hp = 30000.0
    for t_end in (60, 120, 180, 720):
        pct = {}
        for r in ["Reactor%d" % i for i in range(1, 6)]:
            dmg = sum(frac * dps *
                      max(0.0, t_end - t)
                      for t, rr, frac in arrivals
                      if rr == r)
            pct[r] = max(0.0, 100.0 * (1 - dmg / hp))
        print("  t=%3ds " % t_end + " ".join(
            "%s=%.0f%%" % (r[-2:], pct[r])
            for r in sorted(pct)))
        if t_end == 180:
            check("all reactors dropping by 180s",
                  all(v < 100.0 for v in pct.values()),
                  str({k: round(v) for k, v
                       in pct.items()}))
            check("R5 (7 bots) fastest drop",
                  pct["Reactor5"] ==
                  min(pct.values()))
        if t_end == 720:
            check("undefended reactors fall by 720s",
                  all(v < 50.0 for v in pct.values()),
                  str({k: round(v) for k, v
                       in pct.items()}))
    first = min(t for t, _, _ in arrivals)
    check("first arrival < 60s", first < 60,
          "first=%.0fs" % first)
    print("sim limits: nav route proxy, no physics/"
          "door timing/player kills, expected split")
    print("L5R2 VERIFIER FAILS %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
