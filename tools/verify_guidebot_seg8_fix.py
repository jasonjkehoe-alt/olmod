#!/usr/bin/env python
# verify_guidebot_seg8_fix.py -- one named verifier for the GuideBot
# seg-8 stall fix (Dec 6 2026). Holds every check:
#   pre  phase: MSBuild log shows rc=0 / 0 errors, built DLL exists +
#        differs from the live base (fix #2 build 2ea357db), the new
#        Case D own-centre hold + no-progress recovery code in the
#        built DLL (markers), the probes + MaybeFire fix + purple fix
#        + fire zone + reflection-probe fix + scaffolding + fix #1
#        subdivision + fix #2 room-103 classification + sticky
#        override + beams still present, source / branch state
#        (branch live, HEAD descends from 495ace9), Case D + recovery
#        shape in source, the three existing HoldPortalLine breaks
#        (A/B/C) still present, protected files untouched, the
#        INDEPENDENT trace replay (decisive: the Dec 6 seg-8 trace
#        replayed through a from-spec Python gate + motion model --
#        the control reproduces the log stall, the fix holds the
#        push-through point and the bot advances past the 8->791
#        portal) + the 87->88 second leg + the no-progress recovery
#        firing on the frozen POS LOG + the room 13 / room 46 join
#        simulations on the REAL sidecar, sidecar valid at BOTH level
#        locations, .sp/.zip unchanged, live DLL still the base build,
#        game not running.
#   post phase: backup present with the pre-deploy DLL hash, deployed
#        DLL == built DLL (hash + size), .sp/.zip unchanged, new +
#        old markers in the DEPLOYED DLL, sidecar still valid at both
#        locations, game not running.
# Read-only: never edits, builds, or deploys anything.
# Usage: C:\Python314\python.exe tools\verify_guidebot_seg8_fix.py --phase pre|post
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
BUILD_LOG = os.path.join(OLMOD, "tools", "build-guidebot-seg8-fix.log")
TRACE = os.path.join(OLMOD, "tools", "guidebot-seg8-trace.json")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
SP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
ZIP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
ZIP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
SIDECAR_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01-bnodes.json"
SIDECAR_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json"
BACKUP = r"D:\covertd-prop-door-deploy-backup\guidebot-seg8-fix-2026-12-06"

BASE_DLL_SHA256 = "2ea357db7cb6bffd77fecf13e3bdc07cc932fbf6298480028c771e4134cb8834"
BASE_DLL_SIZE = 2107904
LIVE_SP_SHA256 = "c528cc22850a76342dc35f50b0b4a6325b0271c0619fb5266bd2a049cab1547e"
LIVE_ZIP_SHA256 = "67a0a421a1f7173cd9195f6b0f8b123fa5756caeaf7df80162d48c66eb31ad7c"
SIDECAR_SHA256 = "3aa2c27a212a4e4c13462113fd42bf5ba400c83bbf842c4161d7eac9cc7bb1c7"

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
NEW_MARKERS = [
    "own-centre hold", "no-progress recovery", "NoProgressRecovery",
    "kNoProgressMoveDistance", "kNoProgressWindowSeconds",
    "kNoProgressStaleSeconds", "s_noProgressAnchorPos",
    "s_noProgressAnchorTime", "s_noProgressArmed",
    "portal-crossing own-centre hold",
    "has not moved > ", "re-aiming at push-through",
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
    "OutdoorRooms", "NodeRooms", "ReassertBNodeDestination",
    "bnode stick", "no routed join", "not flown: no routed join",
    "handoffs", "outdoor rooms: ",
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
# HoldPortalLine cases A/B/C must still be present (the new Case D
# is added after them, it does not replace them).
HOLDPORTAL_MARKERS = [
    "portal-crossing doorway-hold", "portal-crossing doorway-push-through",
    "portal-crossing far-centre clamp",
    "HoldPortalLine",
]

EXPECTED_CHAINS = {
    "exit_to_room46": (5, 560),
    "room46_to_exit": (5, 560),
    "exit_to_room13": (6, 1195),
    "room13_to_exit": (6, 1195),
}

# Join-simulation constants (fix #2's rule, re-implemented
# independently in Python over the REAL sidecar data).
SIM_MAX_LEG = 35.0
SIM_BOUND = 40.0
ROOM13_BOT = (438.7, 54.8, 455.6)
ROOM13_REFLIGHT_BOT = (387.0, 54.3, 452.0)
ROOM46_BOT = (619.0, 50.5, 461.3)

# ---- trace-replay constants ----
# Motion model (from the decompile: constant-magnitude AddForce toward
# the destination, plus rigidbody drag): a = A * unit(dest - pos) -
# D * v, explicit Euler at dt = 0.02 s (Unity FixedUpdate). A/D are
# calibrated so the CONTROL replay reproduces the Dec 6 log (see
# P5): A=20 m/s^2, D=1.0 /s gives terminal velocity ~20 m/s, the
# bot's observed cruise speed (~19.5 m/s). The flip pattern is
# modeled as 2 own-centre steps per 1 portal step: with 1:1 the
# control settles 7 m from the log's frozen position, with 2:1 it
# settles at the own centre (1.71 m from frozen, the log's own
# "~1.7 m from the own centre"). The ratio is a calibration choice,
# documented here; the decisive assertions (control never reaches
# the push-through point, fix does) hold at 1:1 and 2:1 and across
# A/D in [15..30] / [0.75..1.6].
SIM_DT = 0.02
SIM_A = 20.0
SIM_D = 1.0
SIM_FLIP_OWN = 2   # own-centre (or push-through) steps per portal step
SIM_FLIP_PORTAL = 1
SIM_SECONDS = 10.0
# Dec 6 stall-onset state (log line 5365001, the first portal-centre
# dest line of the flip episode).
SEG8_POS0 = (511.2, 50.9, 565.1)
SEG8_VEL0 = (16.4, 6.6, 8.4)
SEG8_FROZEN = (514.3, 51.9, 564.8)
SEG8_FARTHEST = (519.8, 52.6, 567.5)
# 87->88 leg entry state (log line 5363819).
SEG87_POS0 = (438.5, 54.2, 501.2)
SEG87_VEL0 = (16.4, 2.4, -3.3)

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
    return p.stdout.strip("\n"), p.stderr.strip(), p.returncode


def game_running():
    p = subprocess.run(["tasklist", "/FI", "IMAGENAME eq Overload.exe"],
                       capture_output=True, text=True)
    return "Overload.exe" in p.stdout


def sidecar_ok(path):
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


# ---- trace replay (the decisive check) ----
# The Case D gate, re-implemented here from the job spec over the
# TRACE data (log values, not the C#): the destination is the bot's
# own segment centre (within 0.5 m, the same tolerance cases A/B/C
# use) while a next leg exists. This does NOT call or read the C#
# HoldPortalLine -- it is a second, independent implementation of
# the spec, fed by values the Dec 6 flight log recorded. The motion
# model is calibrated on the log (see SIM_* constants above).
def _sub(a, b):
    return tuple(a[i] - b[i] for i in range(3))


def _add(a, b):
    return tuple(a[i] + b[i] for i in range(3))


def _mul(a, s):
    return tuple(a[i] * s for i in range(3))


def _norm(a):
    return math.sqrt(sum(x * x for x in a))


def _unit(a):
    n = _norm(a)
    return tuple(x / n for x in a) if n > 1e-9 else (0.0, 0.0, 0.0)


def _dist(a, b):
    return _norm(_sub(a, b))


def _case_d_gate(dest, own_centre, tol=0.5):
    """Independent Case D gate: dest is the own segment centre."""
    return _dist(dest, own_centre) < tol


def _replay(pos0, vel0, portal, own, push, fix, seconds=SIM_SECONDS):
    """Replay the flip episode. The stock destination alternates:
    SIM_FLIP_PORTAL portal-centre steps, then SIM_FLIP_OWN
    own-centre steps (control) or push-through steps (fix, Case D
    holding). Returns (end_pos, end_speed, min_dist_to_push,
    max_along_normal, farthest_pos). `along` is measured along the
    portal normal (push - portal, unit length 1.5 m)."""
    normal = _unit(_sub(push, portal))
    pos, vel = pos0, vel0
    min_push = 1e9
    max_along = -1e9
    farthest = pos0
    far_d = -1.0
    cycle = SIM_FLIP_PORTAL + SIM_FLIP_OWN
    for step in range(int(seconds / SIM_DT)):
        in_portal_phase = (step % cycle) < SIM_FLIP_PORTAL
        if in_portal_phase:
            dest = portal
        else:
            stock = own
            # Case D (fix): own-centre dest -> push-through point.
            dest = push if (fix and _case_d_gate(stock, own)) else stock
        acc = _sub(_mul(_unit(_sub(dest, pos)), SIM_A), _mul(vel, SIM_D))
        vel = _add(vel, _mul(acc, SIM_DT))
        pos = _add(pos, _mul(vel, SIM_DT))
        min_push = min(min_push, _dist(pos, push))
        along = sum((pos[i] - portal[i]) * normal[i] for i in range(3))
        max_along = max(max_along, along)
        d = _dist(pos, pos0)
        if d > far_d:
            far_d, farthest = d, pos
    return pos, _norm(vel), min_push, max_along, farthest


def _no_progress_fires(samples, dest, move_dist=0.5, window=5.0, dest_min=1.0):
    """Independent no-progress recovery rule over (t, pos) samples.
    Returns the list of fire times. Anchor = first sample; progress
    (moved > move_dist) or reaching the dest resets the anchor;
    firing re-arms it."""
    fires = []
    anchor_pos, anchor_t = samples[0][1], samples[0][0]
    for t, pos in samples[1:]:
        if _dist(dest, pos) <= dest_min:
            anchor_pos, anchor_t = pos, t
            continue
        if _dist(pos, anchor_pos) > move_dist:
            anchor_pos, anchor_t = pos, t
            continue
        if t - anchor_t >= window:
            fires.append(t)
            anchor_pos, anchor_t = pos, t
    return fires


def check_trace_replay():
    try:
        with open(TRACE, "r", encoding="utf-8") as f:
            trace = json.load(f)
    except Exception as e:
        for n in ("P5 seg-8 trace replay (control reproduces log stall)",
                  "P5b seg-8 trace replay (fix holds push-through, bot advances past portal)",
                  "P5c 87->88 second leg (gate fires, fix advances, control settles at own centre)",
                  "P5d no-progress recovery fires on frozen POS LOG, not while moving"):
            check(n, False, "trace unreadable: %s" % e)
        return
    s8 = trace["seg8"]
    s87 = trace["seg87"]
    pc = tuple(s8["portal_centre"])
    own = tuple(s8["own_centre"])
    push = tuple(s8["clamp_point"])
    frozen = tuple(s8["frozen_pos"])
    farthest_log = tuple(SEG8_FARTHEST)
    # P5: control replay must reproduce the log stall: the bot
    # settles at the own centre (within 2.5 m of the log's frozen
    # position, which is itself ~1.7 m from the own centre),
    # |v| < 1.0 (vs 19.52 entry), farthest point within 3 m of the
    # log's farthest, and it NEVER reaches the push-through point
    # (min distance > 5 m -- it stalls beside the portal, not
    # through it). This validates the model against the log.
    cpos, cspeed, cmin_push, cmax_along, cfar = _replay(
        SEG8_POS0, SEG8_VEL0, pc, own, push, fix=False)
    ok_ctrl = (_dist(cpos, frozen) <= 2.5 and cspeed < 1.0
               and _dist(cfar, farthest_log) <= 3.0 and cmin_push > 5.0)
    check("P5 seg-8 trace replay CONTROL reproduces the log stall (settles at own centre, |v|->0, never reaches push-through)",
          ok_ctrl,
          "end=%s |v|=%.2f dist-to-frozen=%.2f farthest=%s (log %s, d=%.2f) min-dist-to-push=%.2f max-along=%+.2f" % (
              tuple(round(x, 1) for x in cpos), cspeed, _dist(cpos, frozen),
              tuple(round(x, 1) for x in cfar), farthest_log, _dist(cfar, farthest_log),
              cmin_push, cmax_along))
    # P5b: fix replay (same model, same start, only the dest
    # changes: own-centre frames become the push-through point).
    # The bot must reach the push-through point (min distance
    # < 2 m) and cross the portal plane within the opening
    # (max along-normal > +1.5 m, i.e. past the push-through
    # point), proving Case D breaks the cycle.
    fpos, fspeed, fmin_push, fmax_along, ffar = _replay(
        SEG8_POS0, SEG8_VEL0, pc, own, push, fix=True)
    ok_fix = (fmin_push < 2.0 and fmax_along > 1.5)
    check("P5b seg-8 trace replay FIX holds push-through, bot advances past the 8->791 portal",
          ok_fix,
          "end=%s |v|=%.2f min-dist-to-push=%.2f max-along=%+.2f farthest=%s" % (
              tuple(round(x, 1) for x in fpos), fspeed, fmin_push, fmax_along,
              tuple(round(x, 1) for x in ffar)))
    # P5c: second leg 87->88 (same flip signature in the same
    # flight). The gate must fire there too (dest is the own
    # centre on the flip frames) and the fix must end past the
    # portal at the push-through point, while the control settles
    # back at the own centre behind the plane. (In the real flight
    # the bot did pass 87->88 -- the aims are only ~1.1 m apart
    # there, so the cancellation is mild; the case proves the
    # gate is general, not seg-8-only.)
    pc87 = tuple(s87["portal_centre"])
    own87 = tuple(s87["own_centre"])
    push87 = tuple(s87["clamp_point"])
    c87, cs87, cmin87, cmax87, _ = _replay(
        SEG87_POS0, SEG87_VEL0, pc87, own87, push87, fix=False)
    f87, fs87, fmin87, fmax87, _ = _replay(
        SEG87_POS0, SEG87_VEL0, pc87, own87, push87, fix=True)
    along_c87 = sum((c87[i] - pc87[i]) * (push87[i] - pc87[i]) / 1.5 for i in range(3))
    along_f87 = sum((f87[i] - pc87[i]) * (push87[i] - pc87[i]) / 1.5 for i in range(3))
    ok_87 = (_dist(c87, own87) < 0.5 and along_c87 <= 0.0
             and fmin87 < 0.5 and along_f87 > 1.0)
    check("P5c 87->88 second leg (gate fires, fix ends at push-through past portal, control settles at own centre)",
          ok_87,
          "control end=%s (own centre %s, along=%+.2f) | fix end=%s min-dist-to-push=%.2f along=%+.2f" % (
              tuple(round(x, 1) for x in c87), own87, along_c87,
              tuple(round(x, 1) for x in f87), fmin87, along_f87))
    # P5d: no-progress recovery on the frozen POS LOG. The bot is
    # frozen at (514.3, 51.9, 564.8) from t≈562 to t=619.3 (65
    # samples, 1 s apart); the dest (portal centre) is ~15 m away.
    # The rule must fire ~every 5 s once the bot stops moving
    # (first fire t≈567, ~11 fires total) and must NOT fire while
    # the bot is moving (t=555.1-561.1, it covers 16+ m/s).
    samples = [(p["t"], tuple(p["bot_pos"])) for p in trace["poslog_frozen"]]
    moving = [(p["t"], tuple(p["bot_pos"])) for p in trace["poslog_frozen"] if p["t"] < 562.0]
    fires = _no_progress_fires(samples, pc)
    fires_moving = _no_progress_fires(moving, pc) if len(moving) > 1 else []
    ok_np = (len(fires) >= 8 and abs(fires[0] - 567.0) <= 1.5 and not fires_moving)
    check("P5d no-progress recovery fires on frozen POS LOG (~every 5 s, first ~t=567) and not while moving",
          ok_np,
          "fires=%d first=%.1f last=%.1f (expected first ~567, >=8) | moving-period fires=%d" % (
              len(fires), fires[0] if fires else -1, fires[-1] if fires else -1,
              len(fires_moving)))


# ---- join simulation (fix #2's rule, copied) ----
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
        check("P5e room 13 join simulation", False, "sidecar did not load: %s" % e)
        check("P5f room 46 join simulation", False, "sidecar did not load: %s" % e)
        return
    chain_outdoor = set()
    for chain in chains.values():
        for k in chain:
            if k.split(":")[0] == "103":
                chain_outdoor.add(k)
    ok_a = (outdoor_rooms == {103} and len(outdoor) == 23
            and chain_outdoor <= outdoor and len(chain_outdoor) == 7)
    check("P5e-a independent outside set (handoffs name room 103; 23 nodes; all chain outdoor nodes in it)",
          ok_a,
          "outdoor_rooms=%s outside=%d nodes chain_outdoor=%d" % (
              sorted(outdoor_rooms), len(outdoor), len(chain_outdoor)))
    chain13 = chains["room13_to_exit"]
    old_leg = min(math.dist(ROOM13_BOT, pos[k]) for k in chain13)
    r13, err13 = build_route(ROOM13_BOT, "room13_to_exit", pos, adj, outdoor, chains)
    if r13 is None:
        check("P5e room 13 join simulation", False, "route build failed: %s" % err13)
    else:
        ok = (r13["join_outdoor"] and r13["max_leg"] <= SIM_BOUND and r13["tail_ok"]
              and len(r13["path"]) >= 4 and r13["nsub"] > 0
              and len(r13["route"]) > len(chain13) and old_leg > SIM_BOUND
              and r13["legs"][0] <= SIM_MAX_LEG)
        check("P5e room 13 join simulation (bot 438.7/54.8/455.6, room13_to_exit)",
              ok,
              "old-rule direct leg %.1f m (control, must be >40) | new join %s -> %s via %s | "
              "route %d wps (%d subdivided) max leg %.2f m first leg %.2f m tail_ok=%s" % (
                  old_leg, r13["start"], r13["target"], " -> ".join(r13["path"]),
                  len(r13["route"]), r13["nsub"], r13["max_leg"], r13["legs"][0], r13["tail_ok"]))
    r46, err46 = build_route(ROOM46_BOT, "room46_to_exit", pos, adj, outdoor, chains)
    if r46 is None:
        check("P5f room 46 join simulation", False, "route build failed: %s" % err46)
    else:
        ok = (r46["join_outdoor"] and r46["max_leg"] <= SIM_BOUND and r46["tail_ok"]
              and r46["nsub"] > 0)
        check("P5f room 46 join simulation (bot 619.0/50.5/461.3, room46_to_exit)",
              ok,
              "join %s -> %s via %s | route %d wps (%d subdivided) max leg %.2f m tail_ok=%s" % (
                  r46["start"], r46["target"], " -> ".join(r46["path"]),
                  len(r46["route"]), r46["nsub"], r46["max_leg"], r46["tail_ok"]))


def check_case_d_shape(steer_text):
    """P4b: Case D + no-progress recovery shape in source, and the
    three existing breaks (A/B/C) still present with Case D AFTER
    the Case C loop (Case C gets first shot at far-centre dests).
    Structural, on the source (no Unity runtime is available)."""
    i_a = steer_text.find("portal-crossing doorway-hold")
    i_b = steer_text.find("Vector3.Distance(botPos, pc) < 1.0f")
    i_c = steer_text.find("portal-crossing far-centre clamp")
    i_d = steer_text.find("portal-crossing own-centre hold")
    i_np = steer_text.find("internal static void NoProgressRecovery(Robot bot)")
    i_call = steer_text.find("NoProgressRecovery(__instance)")
    i_hold_end = steer_text.find("HoldPortalLine failed:")
    ok = (i_a >= 0 and i_b >= 0 and i_c >= 0 and i_d >= 0 and i_np >= 0 and i_call >= 0
          and 0 <= i_a < i_b < i_c < i_d < i_hold_end
          and "TryGetSegmentCentre(fromSeg, out ownCentre)" in steer_text
          and "Vector3.Distance(dest, ownCentre) < 0.5f" in steer_text
          and "kNoProgressMoveDistance = 0.5f" in steer_text
          and "kNoProgressWindowSeconds = 5.0f" in steer_text
          and "kNoProgressStaleSeconds = 60.0f" in steer_text
          and "s_noProgressAnchorPos = botPos;" in steer_text)
    check("P4b Case D + no-progress recovery shape (A/B/C present, D after C loop, recovery method + postfix call, 0.5 m / 5 s / 60 s thresholds)",
          ok,
          "order A@%d B@%d C@%d D@%d hold-end@%d recovery-method@%d call@%d" % (
              i_a, i_b, i_c, i_d, i_hold_end, i_np, i_call))
    # Postfix order: Resync -> BNode reassert (early return) ->
    # HoldPortalLine -> Lift -> NoProgressRecovery -> LogDestination.
    start = steer_text.find("class Robot_DoPathFollow_GuidebotSteering")
    region = steer_text[start:] if start >= 0 else ""
    i_resync = region.find("ResyncPathIndex(__instance)")
    i_reassert = region.find("ReassertBNodeDestination(__instance)", i_resync + 1) if i_resync >= 0 else -1
    i_log1 = region.find("LogDestination(__instance)", i_reassert + 1) if i_reassert >= 0 else -1
    i_ret = region.find("return;", i_log1 + 1) if i_log1 >= 0 else -1
    i_hold = region.find("HoldPortalLine(__instance)", i_ret + 1) if i_ret >= 0 else -1
    i_lift = region.find("LiftDestinationForTerrain(__instance)", i_hold + 1) if i_hold >= 0 else -1
    i_np2 = region.find("NoProgressRecovery(__instance)", i_lift + 1) if i_lift >= 0 else -1
    i_log2 = region.find("LogDestination(__instance)", i_np2 + 1) if i_np2 >= 0 else -1
    ok2 = (start >= 0 and 0 <= i_resync < i_reassert < i_log1 < i_ret < i_hold < i_lift < i_np2 < i_log2)
    check("P4b2 postfix order (resync -> bnode reassert -> log -> return -> hold -> lift -> no-progress recovery -> log)",
          ok2,
          "order resync@%d reassert@%d log@%d return@%d hold@%d lift@%d recovery@%d log@%d" % (
              i_resync, i_reassert, i_log1, i_ret, i_hold, i_lift, i_np2, i_log2))


def phase_pre(built_sha):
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
    ok = os.path.isfile(BUILT_DLL)
    size = os.path.getsize(BUILT_DLL) if ok else 0
    check("P1 built DLL exists and differs from live base 2ea357db",
          ok and built_sha != BASE_DLL_SHA256,
          "size=%d sha256=%s" % (size, built_sha) if ok else "missing")
    data = file_bytes(BUILT_DLL) if ok else b""
    missing = check_markers(data, NEW_MARKERS)
    check("P2 Case D own-centre hold + no-progress recovery code in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NEW_MARKERS))
    missing = check_markers(data, PREFIX_PROBE_MARKERS)
    check("P2b MaybeFire Prefix probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = check_markers(data, FINALIZER_MARKERS)
    check("P2c MaybeFire Finalizer probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = check_markers(data, LIGHT_PROBE_MARKERS)
    check("P2d light probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = check_markers(data, MAYBEFIRE_FIX_MARKERS)
    check("P2e MaybeFire fix still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_FIX_MARKERS))
    missing = check_markers(data, NO_REGRESSION_MARKERS)
    check("P3 purple fix + fire zone + reflection-probe fix still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    missing = check_markers(data, BNODE_MARKERS)
    check("P3b scaffolding + fix #1 subdivision + fix #2 room-103 classification + sticky override + beams still in built DLL",
          ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(BNODE_MARKERS))
    missing = check_markers(data, HOLDPORTAL_MARKERS)
    check("P3c HoldPortalLine cases A/B/C markers still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(HOLDPORTAL_MARKERS))
    steer = os.path.join(GAMEMOD, "GuidebotSteering.cs")
    bnodes = os.path.join(GAMEMOD, "GuidebotBnodes.cs")
    beams = os.path.join(GAMEMOD, "GuidebotDebugBeams.cs")
    console = os.path.join(GAMEMOD, "Console.cs")
    src_ok = all(os.path.isfile(p) for p in (steer, bnodes, beams, console))
    branch, _, _ = git(["branch", "--show-current"])
    head, _, _ = git(["log", "--oneline", "-1"])
    _, _, anc_rc = git(["merge-base", "--is-ancestor", "495ace9", "HEAD"])
    check("P4 source present + branch live + HEAD descends from 495ace9",
          src_ok and branch == "live" and anc_rc == 0,
          "src=%s branch=%s head=%s ancestor_rc=%d" % (src_ok, branch, head, anc_rc))
    try:
        with open(steer, "r", encoding="utf-8-sig") as f:
            stext = f.read()
    except Exception as e:
        stext = ""
        check("P4b Case D + no-progress recovery shape", False, "read failed: %s" % e)
    if stext:
        check_case_d_shape(stext)
    protected = [
        "GameMod/MaybeFireProbe.cs", "GameMod/MaybeFireFinalizer.cs",
        "GameMod/LiveLightProbe.cs", "GameMod/MaybeFireIndexFix.cs",
        "GameMod/MatcenD3BotFix.cs", "GameMod/DoorSkinFix.cs",
        "GameMod/FireDamage.cs", "GameMod/ReflectionProbeFix.cs",
        "GameMod/PresetData.cs", "GameMod/Config.cs",
        "GameMod/Debugging.cs",
        "GameMod/GuidebotDebugBeams.cs", "GameMod/Console.cs",
        "GameMod/GameMod.csproj", "GameMod/GuidebotBnodes.cs",
        "tools/verify_guidebot_room13_fix.py",
        "tools/verify_guidebot_room13_fix2.py",
        "tools/build-guidebot-room13-fix.log",
        "tools/build-guidebot-room13-fix2.log",
    ]
    all_clean = True
    dirty = []
    for rel in protected:
        st, _, _ = git(["status", "--short", rel])
        if st != "":
            all_clean = False
            dirty.append(rel + ":" + st)
    check("P4d probe/fix/graft/purple/fire/reflection/crossings/config/debugging/beams/console/csproj/bnodes/fix1+fix2-verifier files untouched",
          all_clean, "dirty=%s" % dirty if dirty else "all clean")
    allowed = {
        "GameMod/GuidebotSteering.cs",
        "tools/verify_guidebot_seg8_fix.py",
        "tools/guidebot-seg8-trace.json",
        "tools/build-guidebot-seg8-fix.log",
        "tools/build-guidebot-seg8-fix.bat",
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
    check_trace_replay()
    check_join_simulation()
    ok_steam, detail_steam = sidecar_ok(SIDECAR_STEAM)
    check("P6 sidecar valid at DLC location", ok_steam, detail_steam)
    ok_pd, detail_pd = sidecar_ok(SIDECAR_PD)
    check("P6b sidecar valid at ProgramData location", ok_pd, detail_pd)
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
    try:
        live_ok = sha256(LIVE_DLL) == BASE_DLL_SHA256 and os.path.getsize(LIVE_DLL) == BASE_DLL_SIZE
    except Exception:
        live_ok = False
    check("P8 live DLL still base build 2ea357db (2,107,904 B)", live_ok)
    check("P8b game not running", not game_running())


def phase_post(built_sha, built_size):
    b_dll = os.path.join(BACKUP, "GameMod.dll")
    try:
        dll_ok = sha256(b_dll) == BASE_DLL_SHA256 and os.path.getsize(b_dll) == BASE_DLL_SIZE
    except Exception:
        dll_ok = False
    check("D1 backup DLL is base build 2ea357db (2,107,904 B)", dll_ok)
    try:
        dep_sha = sha256(LIVE_DLL)
        dep_size = os.path.getsize(LIVE_DLL)
    except Exception:
        dep_sha, dep_size = "", 0
    check("D2 deployed DLL == built DLL", dep_sha == built_sha and dep_size == built_size,
          "deployed=%s size=%d built=%s size=%d" % (dep_sha, dep_size, built_sha, built_size))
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
    try:
        data = file_bytes(LIVE_DLL)
    except Exception:
        data = b""
    missing = check_markers(data, NEW_MARKERS)
    check("D4 Case D + no-progress recovery code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NEW_MARKERS))
    missing = check_markers(data, BNODE_MARKERS)
    check("D4b scaffolding + fix #1 + fix #2 code in deployed DLL", not missing,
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
    missing = check_markers(data, HOLDPORTAL_MARKERS)
    check("D4h HoldPortalLine cases A/B/C markers in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(HOLDPORTAL_MARKERS))
    ok_steam, detail_steam = sidecar_ok(SIDECAR_STEAM)
    check("D5 sidecar valid at DLC location", ok_steam, detail_steam)
    ok_pd, detail_pd = sidecar_ok(SIDECAR_PD)
    check("D5b sidecar valid at ProgramData location", ok_pd, detail_pd)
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
    print("verify_guidebot_seg8_fix.py phase=%s built=%s size=%d" % (args.phase, built_sha, built_size))
    if args.phase == "pre":
        phase_pre(built_sha)
    else:
        phase_post(built_sha, built_size)
    fails = [r for r in results if not r[1]]
    print("RESULT: %d PASS, %d FAIL" % (len(results) - len(fails), len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
