#!/usr/bin/env python
# verify_guidebot_room13_fix2.py -- one named verifier for the
# GuideBot room 13 chain fix, ROUND 2 DLL job (Dec 5 2026). Holds every check:
#   pre  phase: MSBuild log shows rc=0 / 0 errors, built DLL exists +
#        differs from the live base (a755c87 build 8cb44446), the new
#        room-103 classification + sticky override + no-routed-join
#        code in the built DLL (markers) and the direct-join fallback
#        strings ABSENT from it, the probes + MaybeFire fix + purple
#        fix + fire zone + reflection-probe fix + scaffolding still
#        present, source / branch state (branch live, HEAD descends
#        from a755c87), route-build + sticky-override shape in source,
#        protected files untouched, the room 13 join SIMULATION on the
#        REAL bnodes sidecar (decisive: bot at 438.7/54.8/455.6, target
#        115 m away -- the fix must route through intermediate outside
#        nodes with no single leg over ~40 m) + the re-flight case
#        (bot 387/54.3/452) + the room 46 second case + all-4-chain
#        leg subdivision + the fallback proof (no outside path -> no
#        route, never a direct leg), with the outside set asserted
#        INDEPENDENTLY from the sidecar handoffs (room 103, 23 nodes
#        -- NOT by reusing the fix's own classification, which is how
#        fix #1's verifier passed while the fix failed in flight),
#        sidecar valid at BOTH level locations (390 nodes / 1214
#        edges), .sp/.zip unchanged, live DLL still the base build,
#        game not running.
#   post phase: backup present with the pre-deploy DLL hash, deployed
#        DLL == built DLL (hash + size), .sp/.zip unchanged, new +
#        old markers in the DEPLOYED DLL (direct-join strings absent),
#        sidecar still valid at both locations, game not running.
# Read-only: never edits, builds, or deploys anything.
# Usage: C:\Python314\python.exe tools\verify_guidebot_room13_fix2.py --phase pre|post
# Exit code 0 = all checks PASS; 1 = any FAIL.

import argparse
import hashlib
import heapq
import json
import math
import os
import subprocess
import sys

OLMOD = r"C:\Users\admin\olmod"
GAMEMOD = os.path.join(OLMOD, "GameMod")
BUILT_DLL = os.path.join(GAMEMOD, "bin", "Release", "GameMod.dll")
BUILD_LOG = os.path.join(OLMOD, "tools", "build-guidebot-room13-fix2.log")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
SP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
ZIP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
ZIP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
SIDECAR_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01-bnodes.json"
SIDECAR_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json"
BACKUP = r"D:\covertd-prop-door-deploy-backup\guidebot-room13-fix2-2026-12-05"

BASE_DLL_SHA256 = "8cb444464b9a73a58bc3d0da82e27dfce975d6b9debabcd6421e16fdfd1004b3"
BASE_DLL_SIZE = 2105856
LIVE_SP_SHA256 = "c528cc22850a76342dc35f50b0b4a6325b0271c0619fb5266bd2a049cab1547e"
LIVE_ZIP_SHA256 = "67a0a421a1f7173cd9195f6b0f8b123fa5756caeaf7df80162d48c66eb31ad7c"
SIDECAR_SHA256 = "3aa2c27a212a4e4c13462113fd42bf5ba400c83bbf842c4161d7eac9cc7bb1c7"

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
# Round 2 markers: the room-103 classification (OutdoorRooms read from
# the sidecar handoffs), the sticky destination override, and the
# no-routed-join failure strings. The fix #1 "(direct join" marker is
# deliberately NOT here -- it moved to ABSENT_MARKERS below: the
# direct-join fallback must be GONE from the built DLL.
NEW_MARKERS = [
    "BuildBNodeRoute", "SubdivideBNodeRoute", "TryFindPath",
    "EnsureOutsideNodes", "TryGetChainKeys", "BNodeEdge",
    "GuidebotDebugBeams", "GuidebotDebugBeamsTicker",
    "CmdToggleGuidebotBeams",
    "guidebot_beams", "[GuidebotBeams]", "GuideBot debug beams",
    "Guidebot Destination Beam", "Guidebot Route Beam",
    "Guidebot Debug Beams", "GuidebotBeamMaterial",
    "Sprites/Default", "outside nodes: ", "route build failed",
    "(join ", "selected (playerInside=",
    " wps (", "outside=True chain=",
    "OutdoorRooms", "NodeRooms", "ReassertBNodeDestination",
    "bnode stick", "no routed join", "not flown: no routed join",
    "handoffs", "outdoor rooms: ",
]
# Strings that must NOT be in the DLL: the fix #1 direct-join fallback
# (a subdivided straight leg at a far chain node) is removed in round 2.
ABSENT_MARKERS = [
    "(direct join", "direct join at chain node",
]
BNODE_MARKERS = [
    "GuidebotBnodes", "TryBNodeOutsideDestination", "SelectBNodeChain",
    "LiftBNodeWaypoint", "FindBNodeGoalSegment", "LoadBnodesData",
    "GetGraph", "ParseBnodes", "TryGetChain", "TryGetChainEnd",
    "NearestChainDistance", "ClearBNodeChain",
    "[GuidebotBnodes]", "outside=True chain=", "re-entry: bot inside seg ",
    " selected (playerInside=", "loaded bnodes for level",
    "no bnodes sidecar for level",
    "exit_to_room46", "room46_to_exit", "exit_to_room13", "room13_to_exit",
    "-bnodes.json", "BNODES",
]
PREFIX_PROBE_MARKERS = [
    "[MAYBEFIRE PROBE]", "MaybeFireProbePatch",
    "CheckThrower", "SPAWN matcen=",
]
FINALIZER_MARKERS = [
    "[MAYBEFIRE FINALIZER]", "MaybeFireFinalizerPatch",
    "MaybeFireFinalizer", "CheckThrow", "THROW exc=",
]
LIGHT_PROBE_MARKERS = [
    "[LIVE LIGHT AUDIT]", "LiveLightProbePatch",
    "DumpAudit", "TeleportToExitTube",
]
MAYBEFIRE_FIX_MARKERS = [
    "[MAYBEFIRE FIX]", "MaybeFireIndexFix",
    "NormalizeIndex", "TryNormalizeFirePosIndex", "ResetFirePosIndex",
    "WRAPPED type=",
]
NO_REGRESSION_MARKERS = [
    "HideDoorLights", "ClearRegistry",      # purple fix (DoorSkinFix)
    "ComputeZone", "IsInZone",             # fire zone (FireDamage)
    "ReflectionProbeFix", "DisableContainerProbes",
    "_container_reflection_probes",         # reflection-probe fix
]

EXPECTED_CHAINS = {
    "exit_to_room46": (5, 560),
    "room46_to_exit": (5, 560),
    "exit_to_room13": (6, 1195),
    "room13_to_exit": (6, 1195),
}

# Join-simulation constants (the fix's own rule, re-implemented
# independently in Python over the REAL sidecar data -- NOT by reading
# the C#): max straight leg 35 m, bound enforced 40 m.
SIM_MAX_LEG = 35.0
SIM_BOUND = 40.0
ROOM13_BOT = (438.7, 54.8, 455.6)
ROOM13_REFLIGHT_BOT = (387.0, 54.3, 452.0)
ROOM46_BOT = (619.0, 50.5, 461.3)

results = []


def check(name, ok, detail=""):
    results.append((name, bool(ok), detail))
    print(("PASS " if ok else "FAIL ") + name + ((" -- " + detail) if detail else ""))


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def file_bytes(path):
    with open(path, "rb") as f:
        return f.read()


def marker_present(data, marker):
    return (marker.encode("utf-8") in data) or (marker.encode("utf-16-le") in data)


def git(args):
    p = subprocess.run(["git"] + args, cwd=OLMOD, capture_output=True, text=True)
    # NOTE: strip newlines only, NOT spaces -- git status --short
    # encodes the index/worktree state in the first two columns.
    return p.stdout.strip("\n"), p.stderr.strip(), p.returncode


def game_running():
    p = subprocess.run(["tasklist", "/FI", "IMAGENAME eq Overload.exe"],
                       capture_output=True, text=True)
    return "Overload.exe" in p.stdout


def sidecar_ok(path):
    """Sidecar file: hash matches, JSON parses, counts + chains match
    the investigation (exit->46 5 hops/cost 560, exit->13 6/1195)."""
    try:
        if sha256(path) != SIDECAR_SHA256:
            return False, "hash mismatch"
    except Exception as e:
        return False, "unreadable (%s)" % e
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
    except Exception as e:
        return False, "bad JSON (%s)" % e
    if data.get("format") != "BNODES":
        return False, "format=%r" % data.get("format")
    if data.get("version") != 1:
        return False, "version=%r" % data.get("version")
    if data.get("tag") != "d3_sp_level01":
        return False, "tag=%r" % data.get("tag")
    if data.get("total_nodes") != 390:
        return False, "total_nodes=%r" % data.get("total_nodes")
    if data.get("total_edges") != 1214:
        return False, "total_edges=%r" % data.get("total_edges")
    slots = data.get("slots") or {}
    counted_nodes = sum(len(v) for v in slots.values())
    counted_edges = sum(len(n.get("edges") or []) for v in slots.values() for n in v)
    if counted_nodes != 390 or counted_edges != 1214:
        return False, "recount nodes=%d edges=%d" % (counted_nodes, counted_edges)
    chains = data.get("chains") or {}
    for name, (hops, cost) in EXPECTED_CHAINS.items():
        c = chains.get(name)
        if c is None:
            return False, "missing chain %s" % name
        if c.get("hops") != hops or c.get("cost") != cost:
            return False, "chain %s hops=%r cost=%r" % (name, c.get("hops"), c.get("cost"))
        nodes = c.get("nodes") or []
        if len(nodes) != hops + 1:
            return False, "chain %s node count %d" % (name, len(nodes))
        for room, index in nodes:
            slot = slots.get(str(room))
            if slot is None or index < 0 or index >= len(slot):
                return False, "chain %s node %s:%s unresolved" % (name, room, index)
    return True, "390 nodes / 1214 edges, 4 chains match (exit->46 5/560, exit->13 6/1195)"


def check_markers(data, markers):
    return [m for m in markers if not marker_present(data, m)]


# ---- join simulation (the decisive check) ----
# The C# join rule, re-implemented here from the job spec over the REAL
# sidecar data: (1) join target = nearest chain node that is OUTSIDE;
# (2) join start = nearest outside node to the bot; (3) cost-shortest
# Dijkstra path start -> target over OUTSIDE nodes only; (4) route =
# join path + chain remainder, every leg subdivided to <= 35 m
# (including the first bot -> first-waypoint leg).
# OUTDOOR here is derived INDEPENDENTLY of the fix's own code: the
# sidecar's handoffs name the outdoor room(s), and the outside set is
# every node in those rooms. That is the check fix #1's verifier
# lacked -- it reused the fix's own (containment-test) classification,
# so it passed while the fix failed in flight (2/390 outside nodes).
# The C# must agree with this set: it reads the same handoffs array.
def load_graph(path):
    with open(path, "r", encoding="utf-8") as f:
        data = json.load(f)
    slots = data["slots"]
    pos = {}
    adj = {}
    for room, nodes in slots.items():
        for i, n in enumerate(nodes):
            k = "%s:%d" % (room, i)
            pos[k] = tuple(n["pos"])
            adj[k] = [("%d:%d" % (e["to_room"], e["to_index"]), e["cost"])
                      for e in (n.get("edges") or [])]
    outdoor_rooms = set()
    for h in (data.get("handoffs") or []):
        outdoor_rooms.add(int(h["outdoor"]["room"]))
    outdoor = set(k for k in pos if int(k.split(":")[0]) in outdoor_rooms)
    chains = {}
    for name, c in data["chains"].items():
        chains[name] = ["%d:%d" % (r, i) for r, i in c["nodes"]]
    return pos, adj, outdoor, chains, outdoor_rooms


def dijkstra(start, goal, allowed, adj):
    dist = {start: 0}
    prev = {}
    pq = [(0, start)]
    while pq:
        c, u = heapq.heappop(pq)
        if c != dist.get(u):
            continue
        if u == goal:
            break
        for v, w in adj.get(u, []):
            if v not in allowed:
                continue
            nc = c + w
            if nc < dist.get(v, float("inf")):
                dist[v] = nc
                prev[v] = u
                heapq.heappush(pq, (nc, v))
    if goal not in dist:
        return None
    path = [goal]
    while path[-1] != start:
        path.append(prev[path[-1]])
    return list(reversed(path))


def subdivide(pts, from_pos):
    route = []
    prev = from_pos
    nsub = 0
    for pt in pts:
        d = math.dist(prev, pt)
        if d > SIM_MAX_LEG:
            segs = math.ceil(d / SIM_MAX_LEG)
            for s in range(1, segs):
                t = s / segs
                route.append(tuple(prev[i] + (pt[i] - prev[i]) * t for i in range(3)))
                nsub += 1
        route.append(pt)
        prev = pt
    return route, nsub


def build_route(bot, chain_name, pos, adj, outdoor, chains):
    chain = chains[chain_name]
    chain_pos = [pos[k] for k in chain]
    cands = [(math.dist(bot, pos[k]), i, k) for i, k in enumerate(chain) if k in outdoor]
    if not cands:
        return None, "no outside chain node"
    _, join_idx, target = min(cands)
    start = min(outdoor, key=lambda k: math.dist(bot, pos[k]))
    path = dijkstra(start, target, outdoor, adj)
    if path is None:
        return None, "no outside path %s -> %s" % (start, target)
    pts = [pos[k] for k in path] + chain_pos[join_idx + 1:]
    route, nsub = subdivide(pts, bot)
    legs = [math.dist(bot, route[0])] + [math.dist(route[i], route[i + 1])
                                         for i in range(len(route) - 1)]
    return {
        "start": start, "target": target, "join_idx": join_idx,
        "path": path, "route": route, "nsub": nsub,
        "max_leg": max(legs), "legs": legs,
        "tail_ok": route[-1] == chain_pos[-1],
        "join_outdoor": all(k.split(":")[0] == "103" for k in path),
    }, ""


def check_join_simulation():
    try:
        pos, adj, outdoor, chains, outdoor_rooms = load_graph(SIDECAR_STEAM)
    except Exception as e:
        check("P5a independent outside set (handoffs -> room 103)", False, "load failed: %s" % e)
        check("P5 room 13 join simulation", False, "sidecar did not load")
        check("P5b re-flight join simulation", False, "sidecar did not load")
        check("P5c room 46 join simulation", False, "sidecar did not load")
        check("P5d all-4-chain leg subdivision", False, "sidecar did not load")
        check("P5e fallback proof (no outside path -> no route)", False, "sidecar did not load")
        return
    # P5a: the INDEPENDENT outside-set assertion. Outdoor rooms come
    # from the sidecar's handoffs array alone (no C# code is read
    # here); the outside set must be the ~23 room-103 nodes and must
    # contain every chain's outdoor nodes. Fix #1's flight proved the
    # containment-test set was 2/390 with no chain node in it -- this
    # check would have failed that build.
    chain_outdoor = set()
    for chain in chains.values():
        for k in chain:
            if k.split(":")[0] == "103":
                chain_outdoor.add(k)
    ok_a = (outdoor_rooms == {103} and len(outdoor) == 23
            and chain_outdoor <= outdoor and len(chain_outdoor) == 7)
    check("P5a independent outside set (handoffs name room 103; 23 nodes; all chain outdoor nodes in it)",
          ok_a,
          "outdoor_rooms=%s outside=%d nodes chain_outdoor=%d (%s)" % (
              sorted(outdoor_rooms), len(outdoor), len(chain_outdoor),
              ", ".join(sorted(chain_outdoor))))
    # P5: room 13 failure case (decisive). The OLD rule's direct leg
    # is the control: it must FAIL the bound (115.3 m), proving this
    # check would have caught the Dec 5 stall. The new route must go
    # through intermediate outside nodes (>= 3 hops), with no single
    # leg over 40 m -- including the FIRST bot -> waypoint leg, which
    # the subdivision must also keep under the threshold.
    chain13 = chains["room13_to_exit"]
    old_leg = min(math.dist(ROOM13_BOT, pos[k]) for k in chain13)
    r13, err13 = build_route(ROOM13_BOT, "room13_to_exit", pos, adj, outdoor, chains)
    if r13 is None:
        check("P5 room 13 join simulation", False, "route build failed: %s" % err13)
    else:
        ok = (r13["join_outdoor"] and r13["max_leg"] <= SIM_BOUND and r13["tail_ok"]
              and len(r13["path"]) >= 4 and r13["nsub"] > 0
              and len(r13["route"]) > len(chain13) and old_leg > SIM_BOUND
              and r13["legs"][0] <= SIM_MAX_LEG)
        check("P5 room 13 join simulation (bot 438.7/54.8/455.6, room13_to_exit)",
              ok,
              "old-rule direct leg %.1f m (control, must be >40) | new join %s -> %s via %s | "
              "route %d wps (%d subdivided) max leg %.2f m first leg %.2f m tail_ok=%s" % (
                  old_leg, r13["start"], r13["target"], " -> ".join(r13["path"]),
                  len(r13["route"]), r13["nsub"], r13["max_leg"], r13["legs"][0], r13["tail_ok"]))
    # P5b: the re-flight case -- bot at the start-area mouth
    # (387, 54.3, 452), where the Dec 5 re-flight fell back to the
    # 167 m direct join. Same chain, same rule: it must build a
    # routed join through intermediate outside nodes, never a
    # direct leg at the far chain node.
    rrf, errrf = build_route(ROOM13_REFLIGHT_BOT, "room13_to_exit", pos, adj, outdoor, chains)
    if rrf is None:
        check("P5b re-flight join simulation (bot 387/54.3/452, room13_to_exit)",
              False, "route build failed: %s" % errrf)
    else:
        ok = (rrf["join_outdoor"] and rrf["max_leg"] <= SIM_BOUND and rrf["tail_ok"]
              and len(rrf["path"]) >= 4 and rrf["nsub"] > 0
              and rrf["legs"][0] <= SIM_MAX_LEG)
        check("P5b re-flight join simulation (bot 387/54.3/452, room13_to_exit)",
              ok,
              "join %s -> %s via %s | route %d wps (%d subdivided) max leg %.2f m first leg %.2f m tail_ok=%s" % (
                  rrf["start"], rrf["target"], " -> ".join(rrf["path"]),
                  len(rrf["route"]), rrf["nsub"], rrf["max_leg"], rrf["legs"][0], rrf["tail_ok"]))
    # P5c: room 46 second case (flight-proven chain, bot at the
    # flight's room-46 position).
    r46, err46 = build_route(ROOM46_BOT, "room46_to_exit", pos, adj, outdoor, chains)
    if r46 is None:
        check("P5c room 46 join simulation", False, "route build failed: %s" % err46)
    else:
        ok = (r46["join_outdoor"] and r46["max_leg"] <= SIM_BOUND and r46["tail_ok"]
              and r46["nsub"] > 0)
        check("P5c room 46 join simulation (bot 619.0/50.5/461.3, room46_to_exit)",
              ok,
              "join %s -> %s via %s | route %d wps (%d subdivided) max leg %.2f m tail_ok=%s" % (
                  r46["start"], r46["target"], " -> ".join(r46["path"]),
                  len(r46["route"]), r46["nsub"], r46["max_leg"], r46["tail_ok"]))
    # P5d: every chain leg in all 4 chains is <= 40 m after
    # subdivision (chain-only: no join, first leg is 0 m).
    worst = 0.0
    worst_chain = ""
    detail = []
    for name, chain in chains.items():
        pts = [pos[k] for k in chain]
        route, nsub = subdivide(pts, pts[0])
        legs = [math.dist(route[i], route[i + 1]) for i in range(len(route) - 1)]
        m = max(legs)
        if m > worst:
            worst, worst_chain = m, name
        detail.append("%s %d wps max %.2f" % (name, len(route), m))
    check("P5d all-4-chain leg subdivision (every leg <= 40 m)",
          worst <= SIM_BOUND, "worst %s %.2f m | %s" % (worst_chain, worst, "; ".join(detail)))
    # P5e: fallback proof -- the route builder must produce NO route
    # (never a direct leg) when the outside set cannot serve the
    # join: (i) empty outside set, (ii) outside set with the chain's
    # outdoor nodes removed (no outside chain node). In the C# those
    # cases return null and the caller hands back to stock (P4b
    # checks that shape); here the simulation proves the builder
    # itself never emits a fallback leg.
    r_none1, _ = build_route(ROOM13_BOT, "room13_to_exit", pos, adj, set(), chains)
    outdoor_no_chain = set(k for k in outdoor if k not in chain_outdoor)
    r_none2, _ = build_route(ROOM13_BOT, "room13_to_exit", pos, adj, outdoor_no_chain, chains)
    check("P5e fallback proof (no outside path -> no route, never a direct leg)",
          r_none1 is None and r_none2 is None,
          "empty-outside=%s no-chain-node=%s (both must be None)" % (r_none1 is None, r_none2 is None))


def check_sticky_override(steer_text, bnodes_text):
    """P5f: the sticky destination override, proved by a code-level
    structural check (no Unity runtime is available to the verifier):
    (a) the movement prefix remembers the chain's aim each tick it
    owns (s_bnodeLastDest = target) and clears it with the chain;
    (b) the DoPathFollow postfix -- the last destination writer in
    the frame -- re-asserts that aim AFTER the resync and BEFORE
    the stock destination rewrites (HoldPortalLine, terrain lift),
    then logs and returns, so the frame-final destination is the
    chain's waypoint; (c) the re-assertion skips the stock rewrites
    on chain-active frames (they appear only after the return);
    (d) the node classifier in GuidebotBnodes.cs contains no
    containment test at all -- nodes are classified by room only,
    while the bot/player position tests stay in GuidebotSteering.cs.
    A Unity-free frame-order model: prefix sets bnode dest ->
    stock follower overwrites -> postfix re-asserts bnode dest ->
    frame-final dest == bnode dest. The ordered-index assertions
    below are that model, read off the source."""
    # (a) remember + clear.
    ok_a = ("s_bnodeLastDest = target;" in steer_text
            and "s_bnodeLastDestValid = true;" in steer_text
            and "s_bnodeLastDestValid = false;" in steer_text
            and "bnode stick " in steer_text
            and "internal static bool ReassertBNodeDestination(Robot bot)" in steer_text)
    check("P5f-a sticky override: chain aim remembered per tick + cleared with chain",
          ok_a, "s_bnodeLastDest store/clear + ReassertBNodeDestination present")
    # (b)+(c) postfix order: Resync -> Reassert -> Log -> return ->
    # HoldPortalLine -> LiftDestinationForTerrain.
    start = steer_text.find("class Robot_DoPathFollow_GuidebotSteering")
    region = steer_text[start:] if start >= 0 else ""
    i_resync = region.find("ResyncPathIndex(__instance)")
    i_reassert = region.find("ReassertBNodeDestination(__instance)", i_resync + 1) if i_resync >= 0 else -1
    i_log = region.find("LogDestination(__instance)", i_reassert + 1) if i_reassert >= 0 else -1
    i_ret = region.find("return;", i_log + 1) if i_log >= 0 else -1
    i_hold = region.find("HoldPortalLine(__instance)", i_ret + 1) if i_ret >= 0 else -1
    i_lift = region.find("LiftDestinationForTerrain(__instance)", i_hold + 1) if i_hold >= 0 else -1
    ok_b = (start >= 0 and 0 <= i_resync < i_reassert < i_log < i_ret < i_hold < i_lift)
    check("P5f-b sticky override: postfix re-asserts chain aim after resync, before stock rewrites, then returns",
          ok_b,
          "order resync@%d reassert@%d log@%d return@%d hold@%d lift@%d" % (
              i_resync, i_reassert, i_log, i_ret, i_hold, i_lift))
    # (d) node classification is room-only in GuidebotBnodes.cs.
    ok_d = ("FindSegmentContainingWorldPosition" not in bnodes_text
            and 'root["handoffs"]' in bnodes_text
            and "OutdoorRooms.Contains" in bnodes_text
            and "EnsureOutsideNodes(BNodeGraph graph)" in bnodes_text)
    check("P5f-d node classification is room-only (no containment test in GuidebotBnodes.cs)",
          ok_d,
          "containment-test refs in GuidebotBnodes.cs=%d, handoffs read + OutdoorRooms.Contains + new signature" % (
              bnodes_text.count("FindSegmentContainingWorldPosition"),))
    # (d2) the bot/player containment tests are still where they
    # belong -- in GuidebotSteering.cs only (bot pos, player pos).
    ok_d2 = (steer_text.count("FindSegmentContainingWorldPosition") >= 2
             and "FindSegmentContainingWorldPosition(botPos)" in steer_text
             and "FindSegmentContainingWorldPosition(playerPos)" in steer_text)
    check("P5f-e bot/player containment tests kept (GuidebotSteering.cs only)",
          ok_d2,
          "containment-test refs in GuidebotSteering.cs=%d (bot + player + goal-seg + terrain-lift)" % (
              steer_text.count("FindSegmentContainingWorldPosition"),))


def phase_pre(built_sha):
    # P0: the build itself (MSBuild log saved by the job).
    log_ok = False
    log_detail = ""
    try:
        with open(BUILD_LOG, "r", encoding="utf-8", errors="replace") as f:
            log = f.read()
        log_ok = ("Build succeeded." in log) and ("0 Error(s)" in log) \
            and ("RESTORE_EXIT=0" in log) and ("REBUILD_EXIT=0" in log)
        log_detail = "log=%s" % BUILD_LOG
    except Exception as e:
        log_detail = "unreadable (%s)" % e
    check("P0 MSBuild log: Build succeeded, 0 errors, restore+rebuild rc=0", log_ok, log_detail)
    # P1: built DLL exists, changed vs the live base.
    ok = os.path.isfile(BUILT_DLL)
    size = os.path.getsize(BUILT_DLL) if ok else 0
    check("P1 built DLL exists and differs from live base 8cb44446",
          ok and built_sha != BASE_DLL_SHA256,
          "size=%d sha256=%s" % (size, built_sha) if ok else "missing")
    data = file_bytes(BUILT_DLL) if ok else b""
    # P2: new join-route + subdivision + beam markers in the built DLL.
    missing = check_markers(data, NEW_MARKERS)
    check("P2 join-route + subdivision + debug-beam code in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NEW_MARKERS))
    # P2a: the direct-join fallback must be GONE from the built DLL.
    present_absent = [m for m in ABSENT_MARKERS if marker_present(data, m)]
    check("P2a direct-join fallback strings ABSENT from built DLL", ok and not present_absent,
          "present=%s" % present_absent if present_absent else "all %d absent markers gone" % len(ABSENT_MARKERS))
    # P2b-d: probes still present in the built DLL.
    missing = check_markers(data, PREFIX_PROBE_MARKERS)
    check("P2b MaybeFire Prefix probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = check_markers(data, FINALIZER_MARKERS)
    check("P2c MaybeFire Finalizer probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = check_markers(data, LIGHT_PROBE_MARKERS)
    check("P2d light probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    # P2e: MaybeFire fix still present in the built DLL.
    missing = check_markers(data, MAYBEFIRE_FIX_MARKERS)
    check("P2e MaybeFire fix still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_FIX_MARKERS))
    # P3: no-regression markers + scaffolding markers in the built DLL.
    missing = check_markers(data, NO_REGRESSION_MARKERS)
    check("P3 purple fix + fire zone + reflection-probe fix still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    missing = check_markers(data, BNODE_MARKERS)
    check("P3b scaffolding BNode rule + loader still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(BNODE_MARKERS))
    # P4: source + branch state.
    steer = os.path.join(GAMEMOD, "GuidebotSteering.cs")
    bnodes = os.path.join(GAMEMOD, "GuidebotBnodes.cs")
    beams = os.path.join(GAMEMOD, "GuidebotDebugBeams.cs")
    console = os.path.join(GAMEMOD, "Console.cs")
    csproj = os.path.join(GAMEMOD, "GameMod.csproj")
    src_ok = all(os.path.isfile(p) for p in (steer, bnodes, beams, console))
    inc_ok = False
    try:
        with open(csproj, "r", encoding="utf-8-sig") as f:
            inc_ok = '<Compile Include="GuidebotDebugBeams.cs" />' in f.read()
    except Exception:
        inc_ok = False
    branch, _, _ = git(["branch", "--show-current"])
    head, _, _ = git(["log", "--oneline", "-1"])
    _, _, anc_rc = git(["merge-base", "--is-ancestor", "a755c87", "HEAD"])
    check("P4 source present + csproj include + branch live + HEAD descends from a755c87",
          src_ok and inc_ok and branch == "live" and anc_rc == 0,
          "src=%s include=%s branch=%s head=%s ancestor_rc=%d" % (src_ok, inc_ok, branch, head, anc_rc))
    # P4b: route-build shape in source -- threshold const, room-based
    # outside classification (handoffs -> OutdoorRooms, no containment
    # test for nodes), outside-only Dijkstra join, subdivision of every
    # leg incl. the first, stock-handoff fallback (no direct-join
    # return anywhere), beam hooks, sticky-override wiring.
    shape_ok = False
    shape_detail = ""
    try:
        with open(steer, "r", encoding="utf-8-sig") as f:
            stext = f.read()
        with open(bnodes, "r", encoding="utf-8-sig") as f:
            btext = f.read()
        no_route_idx = stext.find("not flown: no routed join")
        ret_after = stext.find("return false;", no_route_idx) if no_route_idx >= 0 else -1
        shape_ok = (
            "kBNodeMaxLeg = 35f" in stext
            and "BuildBNodeRoute(graph, botPos, nodes, keys)" in stext
            and "SubdivideBNodeRoute" in stext
            and "TryFindPath(graph, startKey, targetKey, outside, out joinPath)" in stext
            and "EnsureOutsideNodes(graph)" in stext
            and "GuidebotDebugBeams.Update(botPos, target, s_bnodeNodes, s_bnodeIndex)" in stext
            and "GuidebotDebugBeams.Clear();" in stext
            and '"(direct join' not in stext
            and '"(direct join' not in btext
            and "FindSegmentContainingWorldPosition" not in btext
            and 'root["handoffs"]' in btext
            and "HashSet<int> OutdoorRooms" in btext
            and "Dictionary<string, int> NodeRooms" in btext
            and "OutdoorRooms.Contains" in btext
            and "TryFindPath(BNodeGraph graph, string startKey, string goalKey" in btext
            and "HashSet<string> OutsideNodes" in btext
            and "ChainNodeKeys" in btext
            and "BNodeEdge" in btext
            and "if (route == null || route.Length < 2)" in stext
            and no_route_idx >= 0 and 0 <= ret_after - no_route_idx <= 300
            and "(no routed join: no outside chain node)" in stext
            and "(no routed join: no outside path " in stext
            and "ReassertBNodeDestination(__instance)" in stext
            and "s_bnodeLastDest = target;" in stext
        )
        shape_detail = "steer+bnodes shape (no_route@%d return@%d)" % (no_route_idx, ret_after)
    except Exception as e:
        shape_detail = "read failed: %s" % e
    check("P4b route-build shape (35 m const, room-103 classification, outside-only join, Dijkstra, subdivision, stock-handoff fallback, sticky wiring)",
          shape_ok, shape_detail)
    # P4b2: sticky override + fallback shape (structural, on the
    # source just read).
    check_sticky_override(stext, btext)
    # P4c: debug-beam shape in source -- default OFF, F6 key, console
    # command, LineRenderer + shared material, ticker, segment
    # numbers still on the existing Debugging.cs path.
    beam_ok = False
    beam_detail = ""
    try:
        with open(beams, "r", encoding="utf-8-sig") as f:
            mtext = f.read()
        with open(console, "r", encoding="utf-8-sig") as f:
            ctext = f.read()
        with open(os.path.join(GAMEMOD, "Debugging.cs"), "r", encoding="utf-8-sig") as f:
            dtext = f.read()
        beam_ok = (
            "public static bool Enabled = false;" in mtext
            and "KeyCode.F6" in mtext
            and "LineRenderer" in mtext
            and 'Shader.Find("Sprites/Default")' in mtext
            and "DontDestroyOnLoad" in mtext
            and "GuidebotDebugBeamsTicker" in mtext
            and '"guidebot_beams"' in ctext
            and "CmdToggleGuidebotBeams" in ctext
            and "DrawSegmentNums" in dtext
            and "public static bool Enabled = false;" in dtext
        )
        beam_detail = "beams+console+debugging shape"
    except Exception as e:
        beam_detail = "read failed: %s" % e
    check("P4c beam shape (default OFF, F6 key, guidebot_beams command, LineRenderer, segment nums intact)",
          beam_ok, beam_detail)
    # P4d: protected files untouched.
    protected = [
        "GameMod/MaybeFireProbe.cs", "GameMod/MaybeFireFinalizer.cs",
        "GameMod/LiveLightProbe.cs", "GameMod/MaybeFireIndexFix.cs",
        "GameMod/MatcenD3BotFix.cs", "GameMod/DoorSkinFix.cs",
        "GameMod/FireDamage.cs", "GameMod/ReflectionProbeFix.cs",
        "GameMod/PresetData.cs", "GameMod/Config.cs",
        "GameMod/Debugging.cs",
        "GameMod/GuidebotDebugBeams.cs", "GameMod/Console.cs",
        "GameMod/GameMod.csproj", "tools/verify_guidebot_room13_fix.py",
        "tools/build-guidebot-room13-fix.log",
    ]
    all_clean = True
    dirty = []
    for rel in protected:
        st, _, _ = git(["status", "--short", rel])
        if st != "":
            all_clean = False
            dirty.append(rel + ":" + st)
    check("P4d probe/fix/graft/purple/fire/reflection/crossings/config/debugging/beams/console/csproj/fix1-verifier files untouched",
          all_clean, "dirty=%s" % dirty if dirty else "all clean")
    # P4e: only expected files changed (plus pre-existing untracked).
    allowed = {
        "GameMod/GuidebotSteering.cs", "GameMod/GuidebotBnodes.cs",
        "tools/verify_guidebot_room13_fix2.py",
        "tools/build-guidebot-room13-fix2.log",
        "GameMod/HostageBillboard.cs",
        "docs/reports/guidebot-seg87-pindown-2026-11-29.md",
        "docs/reports/guidebot-steering-2026-12-02.md",
        "tools/__pycache__/", "tools/verify_reflection_probe_fix.py",
    }
    st, _, _ = git(["status", "--short"])
    unexpected = []
    for line in st.splitlines():
        path = line[3:].strip().strip('"')
        if path not in allowed and not path.startswith("tools/__pycache__/"):
            unexpected.append(line)
    check("P4e no unexpected repo changes", not unexpected,
          "unexpected=%s" % unexpected if unexpected else "only expected files")
    # P5: join simulation (decisive) + re-flight case + room 46 +
    # chain subdivision + fallback proof + sticky override.
    check_join_simulation()
    # P6: sidecar present + readable + valid at BOTH level locations.
    ok_steam, detail_steam = sidecar_ok(SIDECAR_STEAM)
    check("P6 sidecar valid at DLC location", ok_steam, detail_steam)
    ok_pd, detail_pd = sidecar_ok(SIDECAR_PD)
    check("P6b sidecar valid at ProgramData location", ok_pd, detail_pd)
    # P7: .sp/.zip unchanged at both locations.
    try:
        sp_ok = sha256(SP_STEAM) == LIVE_SP_SHA256 and sha256(SP_PD) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(ZIP_STEAM) == LIVE_ZIP_SHA256 and sha256(ZIP_PD) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("P7 .sp unchanged at both locations", sp_ok)
    check("P7b .zip unchanged at both locations", zip_ok)
    # P8: live DLL still the base build; game not running.
    try:
        live_ok = sha256(LIVE_DLL) == BASE_DLL_SHA256 and os.path.getsize(LIVE_DLL) == BASE_DLL_SIZE
    except Exception:
        live_ok = False
    check("P8 live DLL still base build 8cb44446 (2,105,856 B)", live_ok)
    check("P8b game not running", not game_running())


def phase_post(built_sha, built_size):
    # D1: backup present with the pre-deploy DLL hash + size.
    b_dll = os.path.join(BACKUP, "GameMod.dll")
    try:
        dll_ok = sha256(b_dll) == BASE_DLL_SHA256 and os.path.getsize(b_dll) == BASE_DLL_SIZE
    except Exception:
        dll_ok = False
    check("D1 backup DLL is base build 8cb44446 (2,105,856 B)", dll_ok)
    # D2: deployed DLL == built DLL (hash + size).
    try:
        dep_sha = sha256(LIVE_DLL)
        dep_size = os.path.getsize(LIVE_DLL)
    except Exception:
        dep_sha, dep_size = "", 0
    check("D2 deployed DLL == built DLL", dep_sha == built_sha and dep_size == built_size,
          "deployed=%s size=%d built=%s size=%d" % (dep_sha, dep_size, built_sha, built_size))
    # D3: .sp/.zip unchanged at both locations.
    try:
        sp_ok = sha256(SP_STEAM) == LIVE_SP_SHA256 and sha256(SP_PD) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(ZIP_STEAM) == LIVE_ZIP_SHA256 and sha256(ZIP_PD) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("D3 .sp unchanged at both locations", sp_ok)
    check("D3b .zip unchanged at both locations", zip_ok)
    # D4: new + old markers in the DEPLOYED DLL.
    try:
        data = file_bytes(LIVE_DLL)
    except Exception:
        data = b""
    missing = check_markers(data, NEW_MARKERS)
    check("D4 join-route + subdivision + debug-beam code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NEW_MARKERS))
    present_absent = [m for m in ABSENT_MARKERS if marker_present(data, m)]
    check("D4a direct-join fallback strings ABSENT from deployed DLL", not present_absent,
          "present=%s" % present_absent if present_absent else "all %d absent markers gone" % len(ABSENT_MARKERS))
    missing = check_markers(data, BNODE_MARKERS)
    check("D4b scaffolding BNode rule + loader in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(BNODE_MARKERS))
    missing = check_markers(data, PREFIX_PROBE_MARKERS)
    check("D4c MaybeFire Prefix probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = check_markers(data, FINALIZER_MARKERS)
    check("D4d MaybeFire Finalizer probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = check_markers(data, LIGHT_PROBE_MARKERS)
    check("D4e light probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = check_markers(data, MAYBEFIRE_FIX_MARKERS)
    check("D4f MaybeFire fix in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_FIX_MARKERS))
    missing = check_markers(data, NO_REGRESSION_MARKERS)
    check("D4g purple fix + fire zone + reflection-probe fix in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    # D5: sidecar still valid at both locations.
    ok_steam, detail_steam = sidecar_ok(SIDECAR_STEAM)
    check("D5 sidecar valid at DLC location", ok_steam, detail_steam)
    ok_pd, detail_pd = sidecar_ok(SIDECAR_PD)
    check("D5b sidecar valid at ProgramData location", ok_pd, detail_pd)
    # D6: game not running (checked at deploy time; re-confirm now).
    check("D6 game not running", not game_running())


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--phase", choices=["pre", "post"], required=True)
    args = ap.parse_args()
    built_sha = ""
    built_size = 0
    if os.path.isfile(BUILT_DLL):
        built_sha = sha256(BUILT_DLL)
        built_size = os.path.getsize(BUILT_DLL)
    print("verify_guidebot_room13_fix2.py phase=%s built=%s size=%d" % (args.phase, built_sha, built_size))
    if args.phase == "pre":
        phase_pre(built_sha)
    else:
        phase_post(built_sha, built_size)
    fails = [r for r in results if not r[1]]
    print("RESULT: %d PASS, %d FAIL" % (len(results) - len(fails), len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
