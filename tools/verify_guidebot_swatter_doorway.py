#!/usr/bin/env python3
"""GuideBot Swatter-doorway fix verifier (Dec 8, 2026).

Flight 13: the bot stalls ~8 s at (575.6, 31.3, 445.0), seg 1345,
dest (580.5, 30.4, 443.9) -- the Room 46 doorway node, chain
exit_to_room46 wp 8/9 holding-final -- vel exactly 0.00, then the
8 s chain no-progress release fires and stock routes the bot north
through 1345->1352 and into Building B first try.

CORRECTED DIAGNOSIS (this job; the flight-13 report's mechanism #1
was wrong): the destination is STABLE during the chain stall --
1,814 dest lines at (580.5, 30.4, 443.9), only 1 override line.
The "portal-crossing exit-aligned aim" (574.9, 28.0, 449.5) and the
"terrain-lift" (574.9, 30.9, 449.5) appear only AFTER the release
(log ~21150+), as the sequential Case E -> lift pair within one
frame, not a per-tick alternation. The bot is physically blocked,
not aim-flipped: it flew in at |v|=15.35, its velocity reversed
sharply ((13.1,-7.9,-1.2) -> (-3.0,-3.8,7.1), a collision bounce),
and it came to rest pressed against the building wall beside the
doorway. The chain's final node (580.5, 30.4, 443.9) is seg 1710's
centre; there is NO portal 1345->1710/1711 (1711's neighbours are
only 1710 and 1414; 1710's only 1711 and 263), and the straight
line bot->node crosses the solid west face of seg 1711 (x=576,
z 444.1-448.0, y 24.0-32.9) 0.9 m north of the doorway
(1710 z 443.6-444.1) -- exactly Jason's "smacks the right side of
that structure right by the door". The grace-hold tick stays 0/70
because segs 1345/1346/1252 are terrain cubes and the grace only
starts/counts in non-terrain segments, so the ONLY release that can
fire is the 8 s no-progress one. The stock route from 1345
(FF-free BFS: 1345->1352->1414->1711->1710->263->...) is valid and
proven by the flight.

THE FIX (GameMod/GuidebotSteering.cs, TryBNodeOutsideDestination):
when the chain is holding-final (all waypoints passed) AND the bot
is inside a terrain segment, hand back to stock immediately (same
goal restore + re-path as the other releases). The chain has
delivered the bot to the doorway area; the bot is inside the
segment graph, so stock BFS can route from here. This does NOT
contradict the (e2) terrain suppression: (e2) is about a MID-chain
bot in western terrain (releasing hands back to stock, whose BFS
routes back through the blocked 1252->1247 portal); holding-final
means the bot is already at the chain's end by the goal building,
where stock routes FORWARD. While the bot is outside (botSeg < 0)
the holding-final push still fires. Teleport untouched.

HOW THIS VERIFIER MEASURES (differently from the fix): the fix is
a chain-release RULE (holding-final + terrain -> release). The
verifier measures the BOT, not the rule: it steps the bot's
position through the .overload segment graph under a wall model
derived from the .overload (1711's solid west face -- see
wall_from_overload), and reports (a) the STALL TIME -- the time
from the stall start until the bot ENTERS seg 1352 (a segment
change, read off the position trace, independent of the chain
state), (b) whether the 8 s no-progress release fired, and (c)
whether a teleport fired (12 s free-space stall sensor). PRE
models the old logic (chain pins the bot; release at 8 s); POST
models the fix (immediate release when holding-final in terrain).
The wall is the environment, identical in both modes; only the
chain-release rule changes. A POST pass requires the stall time to
drop from >= 8 s to < 3 s with no release and no teleport.

The verifier also runs the no-regression suite: the teleport-count
verifier's 7 stall scenarios + its six no-regression checks (1252
steering, chain direction, chain release, chain goal-restore,
forcefield BFS, 919/322 portal) in POST mode, in-process, against
the DECOMPILER .overload (as calibrated), and the seg-41 wedge
verifier as a subprocess (--post).

IMPORTANT -- TWO .overload FILES: the CONVERTER .overload
(d3_sp_level01.overload, 1846 segments) is the authoritative
graph -- it matches the .sp the game loads. The DECOMPILER
.overload (d3_sp_level01_sp.overload, 1754 segments) DROPS 92
segments, including 1407, and replaces their neighbour refs with
-1 (so 1345's +X face reads solid there, but it is a portal to
1407 in the real graph). This verifier's main sim uses the
CONVERTER file (--overload); the teleport-count no-regression
uses the DECOMPILER file (as calibrated) via --decompiler-overload.

Usage:
  python3 verify_guidebot_swatter_doorway.py [--overload PATH]
      [--decompiler-overload PATH] [--cs-path PATH]
      [--pre-cs-path PATH] [--bnodes-path PATH] [--seg41 PATH]
      [--verbose]
Exit 0 only if every check passes.
"""
import argparse
import json
import math
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import verify_guidebot_teleport_count as vgtc  # noqa: E402
import verify_guidebot_forcefield_bfs as vffb  # noqa: E402

DT = 0.1
BOT_SPEED = 5.0
BOT_RADIUS = 0.60
KEY_SEG = 752
MAX_TIME = 60.0
CHAIN_NO_PROGRESS_SECONDS = 8.0
CHAIN_NO_PROGRESS_DIST = 0.5
STALL_SENSOR_SECONDS = 12.0
STALL_SENSOR_MOVE = 0.5

# Flight-13 stall inputs (test inputs, from the flight log).
BOT_START = (575.6, 31.3, 445.0)
BOT_START_SEG = 1345
FINAL_NODE = (580.5, 30.4, 443.9)   # chain [46,0], seg 1710 centre
CHAIN_NAME = "exit_to_room46"
WALL_SEG = 1711          # building west wall beside the doorway
DOOR_SEG = 1710          # Room 46 doorway (the chain's goal segment)

# Fix markers in GuidebotSteering.cs (POST must contain them).
FIX_COND = "holdingFinal && botSeg >= 0 && IsTerrainCube(botSeg)"
FIX_LOG = "holding-final in terrain seg"
FIX_COMMENT = "Swatter-doorway stall"


def vsub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def vadd(a, b):
    return (a[0] + b[0], a[1] + b[1], a[2] + b[2])


def vscale(a, s):
    return (a[0] * s, a[1] * s, a[2] * s)


def vlen(a):
    return math.sqrt(a[0] ** 2 + a[1] ** 2 + a[2] ** 2)


def vdist(a, b):
    return vlen(vsub(a, b))


def vnorm(a):
    d = vlen(a)
    return (0.0, 0.0, 0.0) if d < 1e-9 else vscale(a, 1.0 / d)


def fmt(p):
    return "(%.1f, %.1f, %.1f)" % (p[0], p[1], p[2])


# ---------------------------------------------------------------- wall model
def wall_from_overload(level):
    """The building west wall beside the Room 46 doorway, derived
    from the .overload (not hardcoded coordinates): the solid
    (-1) face of seg 1711 on its minimum-x side. Returns a dict
    with the plane x, the face's z/y bounds, and the face verts.
    The real wall is a slanted quad (x 576.0 at z=448 to x 577.77
    at z=444.1); the plane x=576 is its westernmost extent, so a
    sphere blocked at x=576 is conservatively blocked (the real
    wall is at x >= 576)."""
    seg = level.segs[str(WALL_SEG)]
    best = None
    for i, nb in enumerate(seg.get("neighbors", [])):
        if int(nb) != -1:
            continue
        vs = [level.verts[str(v)] for v in seg["sides"][i]["verts"]]
        pts = [(v["x"], v["y"], v["z"]) for v in vs]
        xs = [p[0] for p in pts]
        if min(xs) < 577.0 and max(xs) - min(xs) < 2.0:
            # A near-vertical face on the west side of the segment.
            best = (i, pts)
            break
    if best is None:
        return None
    i, pts = best
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    zs = [p[2] for p in pts]
    return {
        "side": i,
        "plane_x": min(xs),
        "x_max": max(xs),
        "y_lo": min(ys), "y_hi": max(ys),
        "z_lo": min(zs), "z_hi": max(zs),
        "verts": pts,
    }


def wall_blocks_step(wall, pos, new_pos):
    """True when the step pos->new_pos would push the bot's sphere
    (r=0.60) into the wall: the step increases x past the wall
    plane while the bot is already within one radius of it, and
    the crossing point (y,z) lies within the wall face's bounds
    (expanded by the radius). North/south/west steps never block."""
    if wall is None:
        return False
    if new_pos[0] <= pos[0]:
        return False  # not moving east into the wall
    if pos[0] < wall["plane_x"] - BOT_RADIUS:
        return False  # not yet at the wall
    # Where does the step cross the wall plane?
    dx = new_pos[0] - pos[0]
    if dx < 1e-9:
        return False
    t = (wall["plane_x"] - pos[0]) / dx
    if t < 0.0 or t > 1.0:
        return False
    cy = pos[1] + (new_pos[1] - pos[1]) * t
    cz = pos[2] + (new_pos[2] - pos[2]) * t
    return (wall["z_lo"] - BOT_RADIUS <= cz <= wall["z_hi"] + BOT_RADIUS and
            wall["y_lo"] - BOT_RADIUS <= cy <= wall["y_hi"] + BOT_RADIUS)


def move_step_wall(level, wall, pos, cur_seg, dest):
    """One 0.1 s movement step toward `dest` at 5 m/s: the general
    geometric rule (vgtc.move_step -- segment neighbours + portal
    frame clearance) PLUS the building-wall block. Returns
    (new_pos, new_seg, blocked, crossed_seg_or_None)."""
    d = vsub(dest, pos)
    dist = vlen(d)
    if dist < 1e-9:
        return pos, cur_seg, False, None
    step = min(BOT_SPEED * DT, dist)
    new_pos = vadd(pos, vscale(vnorm(d), step))
    if vdist(new_pos, pos) < 1e-9:
        return pos, cur_seg, False, None
    if wall_blocks_step(wall, pos, new_pos):
        return pos, cur_seg, True, None
    # Delegate the segment-graph rule to the shared implementation.
    return vgtc.move_step(level, pos, cur_seg, dest)


# ---------------------------------------------------------------- main sim
def stock_dest_after_release(level, cur_seg):
    """The stock portal-crossing aim after the chain releases:
    the next leg's portal centre + 1.5 m push-through (the C#
    Case D / NoProgressRecovery aim, derived from the .overload).
    From 1345 the FF-free BFS route's first leg is 1345->1352."""
    route = level.ff_free_bfs(cur_seg, KEY_SEG)
    if not route or len(route) < 2:
        return None, None
    nxt = route[1]
    pc = level.portal_centre(cur_seg, nxt)
    n = level.portal_normal(cur_seg, nxt)
    if pc is None or n is None:
        return None, None
    return vadd(pc, vscale(n, 1.5)), nxt


def run_doorway_sim(level, wall, post, verbose=False):
    """Step the flight-13 stall. Returns a dict:
    stall_time (s until the bot ENTERS seg 1352, from the position
    trace), release_fired (the 8 s no-progress release), released_at,
    teleported, outcome, and an event log. `post` selects the fix:
    True = the holding-final-in-terrain release fires at once;
    False = the old logic (chain pins the bot; the 8 s no-progress
    release is the only way out)."""
    pos = BOT_START
    seg = BOT_START_SEG
    chain_active = True
    anchor_pos = tuple(pos)
    anchor_time = 0.0
    anchor_armed = False
    release_fired = False
    released_at = None
    stock_dest = None
    stall_anchor_pos = tuple(pos)
    stall_anchor_time = 0.0
    teleported = False
    teleported_at = None
    crossed_at = None
    events = []
    t = 0.0
    steps = int(MAX_TIME / DT)
    for tick in range(steps):
        t = round(tick * DT, 6)
        if chain_active:
            if post:
                # THE FIX: holding-final (all waypoints passed) in
                # a terrain segment -> hand back to stock at once.
                # The bot is in seg 1345 (terrain); the chain is
                # holding-final, so this fires on the first tick.
                if level.is_terrain(seg):
                    chain_active = False
                    released_at = t
                    events.append((t, "FIX release: holding-final in "
                                   "terrain seg %d -- chain %s done -- "
                                   "handing back to stock (goal "
                                   "GO_TO_KEY/752 restored, "
                                   "sub_move_timer=-1)" % (seg, CHAIN_NAME)))
                    stock_dest, _ = stock_dest_after_release(level, seg)
            else:
                # PRE: the chain pins the bot on the final node.
                # The 8 s no-progress release (T1 fix) is the only
                # way out: the anchor resets on any net movement
                # > 0.5 m; the bot never moves, so it fires at 8 s.
                if not anchor_armed:
                    anchor_pos = tuple(pos)
                    anchor_time = t
                    anchor_armed = True
                elif vdist(pos, anchor_pos) > CHAIN_NO_PROGRESS_DIST:
                    anchor_pos = tuple(pos)
                    anchor_time = t
                elif t - anchor_time >= CHAIN_NO_PROGRESS_SECONDS:
                    chain_active = False
                    release_fired = True
                    released_at = t
                    events.append((t, "chain no-progress release: bot "
                                   "has not moved > %.1f m in %.1f s "
                                   "toward wp 8/9 -- chain %s done -- "
                                   "handing back to stock (goal "
                                   "GO_TO_KEY/752 restored, "
                                   "sub_move_timer=-1)"
                                   % (CHAIN_NO_PROGRESS_DIST,
                                      CHAIN_NO_PROGRESS_SECONDS,
                                      CHAIN_NAME)))
                    stock_dest, _ = stock_dest_after_release(level, seg)
            dest = FINAL_NODE if chain_active else stock_dest
        else:
            dest = stock_dest
        if dest is None:
            events.append((t, "NO DEST -- sim stuck"))
            break
        # Stall sensor (12 s free-space): net movement < 0.5 m
        # over the window with the dest > 1.0 m away teleports.
        if vdist(pos, stall_anchor_pos) > STALL_SENSOR_MOVE:
            stall_anchor_pos = tuple(pos)
            stall_anchor_time = t
        elif t - stall_anchor_time >= STALL_SENSOR_SECONDS:
            if vdist(dest, pos) > 1.0:
                teleported = True
                teleported_at = t
                events.append((t, "TELEPORT (12 s free-space stall "
                               "sensor)"))
                break
        new_pos, new_seg, blocked, crossed = move_step_wall(
            level, wall, pos, seg, dest)
        if verbose and tick % 50 == 0:
            events.append((t, "pos %s seg %d dest %s blocked=%s" %
                           (fmt(pos), seg, fmt(dest), blocked)))
        pos, seg = new_pos, new_seg
        if crossed is not None and crossed == 1352:
            crossed_at = t
            events.append((t, "CROSSED 1345->1352 at %s (bot in seg "
                           "1352)" % fmt(pos)))
            break
        if seg == 1352 and crossed_at is None:
            crossed_at = t
            events.append((t, "bot in seg 1352 at %s" % fmt(pos)))
            break
    stall_time = crossed_at if crossed_at is not None else None
    outcome = ("CROSSED" if crossed_at is not None else
               ("TELEPORT" if teleported else "STILL STUCK"))
    return {
        "post": post,
        "stall_time": stall_time,
        "release_fired": release_fired,
        "released_at": released_at,
        "teleported": teleported,
        "teleported_at": teleported_at,
        "outcome": outcome,
        "events": events,
        "final_pos": pos,
        "final_seg": seg,
    }


# ---------------------------------------------------------------- C# check
def check_cs(cs_path):
    """The fix marker must be present in the C# (POST). Returns
    (ok, lines). Also verifies the teleport backstop is untouched
    (the fix file must not mention Teleport, and the teleport
    entry point must still exist in GuidebotStuckReturn.cs)."""
    lines = []
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        lines.append("    %s: %s" % ("PASS" if cond else "FAIL", desc))

    if not cs_path or not os.path.isfile(cs_path):
        lines.append("    FAIL: C# not found (%s)" % cs_path)
        return False, lines
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    expect("fix condition present (%s)" % FIX_COND, FIX_COND in src)
    expect("fix log line present (%s)" % FIX_LOG, FIX_LOG in src)
    expect("fix comment present (%s)" % FIX_COMMENT, FIX_COMMENT in src)
    # The fix's CODE (not its comment, which says "Teleport
    # untouched") must not call the teleport backstop.
    _fi = src.find(FIX_COND)
    _fe = src.find("return false;", _fi) if _fi >= 0 else -1
    _block = src[_fi:_fe] if _fi >= 0 and _fe >= 0 else ""
    expect("fix block does not call the teleport (no TeleportForward "
           "/ GuidebotStuckReturn in the fix code)",
           _block and "TeleportForward" not in _block and
           "GuidebotStuckReturn" not in _block)
    # The no-progress release and the grace release are still there
    # (the fix is additive -- it sits before them, it does not
    # replace them).
    expect("8 s no-progress release still present",
           "chain no-progress release" in src)
    expect("re-entry grace release still present",
           "re-entry grace released" in src)
    # Teleport backstop untouched: GuidebotStuckReturn.cs next to
    # the steering file must still contain TeleportForward.
    stuck = os.path.join(os.path.dirname(cs_path),
                         "GuidebotStuckReturn.cs")
    if os.path.isfile(stuck):
        with open(stuck, encoding="utf-8-sig") as f:
            ssrc = f.read()
        expect("GuidebotStuckReturn.cs still contains TeleportForward",
               "TeleportForward" in ssrc)
    else:
        lines.append("    SKIP: GuidebotStuckReturn.cs not beside the "
                     "steering file (%s)" % stuck)
    return ok, lines


def check_cs_pre(pre_cs_path):
    """The PRE C# (if supplied) must NOT contain the fix marker --
    the PRE sim models the old logic, and the source must agree."""
    lines = []
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        lines.append("    %s: %s" % ("PASS" if cond else "FAIL", desc))

    if not pre_cs_path:
        lines.append("    SKIP: no --pre-cs-path given (PRE is modelled, "
                     "not source-checked)")
        return True, lines
    if not os.path.isfile(pre_cs_path):
        lines.append("    FAIL: pre C# not found (%s)" % pre_cs_path)
        return False, lines
    with open(pre_cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    expect("PRE C# does not contain the fix condition",
           FIX_COND not in src)
    expect("PRE C# does not contain the fix log line",
           FIX_LOG not in src)
    return ok, lines


# ---------------------------------------------------------------- geometry
def check_geometry(level, wall):
    """Verify the diagnosis inputs against the .overload. Returns
    (ok, lines)."""
    lines = []
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        lines.append("    %s: %s" % ("PASS" if cond else "FAIL", desc))

    expect("1345 is a terrain cube (grace never starts there)",
           level.is_terrain(1345))
    expect("1346 is a terrain cube", level.is_terrain(1346))
    expect("1252 is a terrain cube", level.is_terrain(1252))
    expect("1710 is NOT terrain (indoor doorway)", not level.is_terrain(1710))
    expect("1711 is NOT terrain (indoor)", not level.is_terrain(1711))
    expect("bot start is in seg 1345",
           level.seg_at(BOT_START) == BOT_START_SEG)
    expect("final node is seg 1710's centre (within 0.5 m)",
           vdist(FINAL_NODE, level.centre(DOOR_SEG)) < 0.5)
    expect("no portal 1345->1710", level.portal(1345, 1710) is None)
    expect("no portal 1345->1711", level.portal(1345, 1711) is None)
    expect("1711 neighbours are only 1710 and 1414",
           sorted([n for n in level.neighbours(1711) if n != -1]) ==
           [1414, 1710])
    expect("1710 neighbours are only 1711 and 263",
           sorted([n for n in level.neighbours(1710) if n != -1]) ==
           [263, 1711])
    route = level.ff_free_bfs(1345, KEY_SEG)
    expect("FF-free BFS 1345->752 starts 1345->1352->1414->1711->1710",
           route is not None and route[:5] == [1345, 1352, 1414, 1711, 1710])
    if wall is None:
        lines.append("    FAIL: wall (1711 west face) not found in the "
                     ".overload")
        ok = False
    else:
        lines.append("    wall: 1711 side %d plane x=%.2f z[%.1f,%.1f] "
                     "y[%.1f,%.1f]" % (wall["side"], wall["plane_x"],
                                       wall["z_lo"], wall["z_hi"],
                                       wall["y_lo"], wall["y_hi"]))
        expect("wall plane is x=576 (the 1345/1407 boundary)",
               abs(wall["plane_x"] - 576.0) < 0.01)
        expect("wall z-range covers the bot (z=445.0)",
               wall["z_lo"] <= BOT_START[2] <= wall["z_hi"])
        expect("wall z-range starts north of the doorway (z>=444.1, "
               "doorway is z 443.6-444.1)",
               wall["z_lo"] >= 444.0)
        expect("bot and final node are on opposite sides of the wall "
               "plane (x=576)",
               (BOT_START[0] < wall["plane_x"]) !=
               (FINAL_NODE[0] < wall["plane_x"]))
        # The straight line bot->final node crosses the wall plane
        # inside the wall face's bounds.
        d = vsub(FINAL_NODE, BOT_START)
        t = (wall["plane_x"] - BOT_START[0]) / d[0] if d[0] else None
        if t is not None and 0.0 < t < 1.0:
            cy = BOT_START[1] + d[1] * t
            cz = BOT_START[2] + d[2] * t
            expect("line bot->final node crosses the wall plane "
                   "inside the face (y=%.1f, z=%.1f)" % (cy, cz),
                   wall["z_lo"] <= cz <= wall["z_hi"] and
                   wall["y_lo"] <= cy <= wall["y_hi"])
        else:
            expect("line bot->final node crosses the wall plane", False)
    return ok, lines


# ---------------------------------------------------------------- paths
def find_file(candidates):
    for c in candidates:
        if c and os.path.isfile(c):
            return c
    return None


def default_overload():
    return find_file([
        os.path.join(HERE, "d3_sp_level01.overload"),
        os.path.join(os.path.expanduser("~"), "workspace", "flight-video",
                     "d3_sp_level01.overload"),
        r"D:\descent3-overload-converter\output\d3_sp_level01\d3_sp_level01.overload",
        os.path.join(HERE, "..", "d3_sp_level01.overload"),
    ])


def default_decompiler_overload():
    return find_file([
        os.path.join(HERE, "d3_sp_level01_sp.overload"),
        os.path.join(os.path.expanduser("~"), "workspace", "flight-video",
                     "d3_sp_level01_sp.overload"),
        r"D:\descent3-overload-converter\output\d3_sp_level01\d3_sp_level01_sp.overload",
    ])


def default_cs():
    return find_file([
        os.path.join(HERE, "..", "GameMod", "GuidebotSteering.cs"),
        os.path.join(HERE, "GuidebotSteering.cs"),
        os.path.join(os.path.expanduser("~"), "workspace", "flight-video",
                     "GuidebotSteering.cs"),
    ])


def default_bnodes():
    return find_file([
        os.path.join(HERE, "d3_sp_level01-bnodes.json"),
        os.path.join(os.path.expanduser("~"), "workspace", "flight-video",
                     "d3_sp_level01-bnodes.json"),
        r"D:\descent3-overload-converter\output\d3_sp_level01\d3_sp_level01-bnodes.json",
    ])


def default_seg41():
    return find_file([
        os.path.join(HERE, "verify_guidebot_seg41_wedge.py"),
        os.path.join(os.path.expanduser("~"), "workspace", "flight-video",
                     "verify_guidebot_seg41_wedge.py"),
    ])


# ---------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--overload", default=None,
                    help="converter .overload (authoritative, 1846 segs)")
    ap.add_argument("--decompiler-overload", default=None,
                    help="decompiler .overload for the teleport-count "
                         "no-regression (1754 segs, as calibrated)")
    ap.add_argument("--cs-path", default=None,
                    help="POST GuidebotSteering.cs (default: auto-detect)")
    ap.add_argument("--pre-cs-path", default=None,
                    help="PRE GuidebotSteering.cs (optional)")
    ap.add_argument("--bnodes-path", default=None,
                    help="bnodes sidecar (default: auto-detect)")
    ap.add_argument("--seg41", default=None,
                    help="verify_guidebot_seg41_wedge.py path")
    ap.add_argument("--skip-noreg", action="store_true",
                    help="skip the no-regression suite (main sim only)")
    ap.add_argument("--verbose", action="store_true")
    args = ap.parse_args()

    overload = args.overload or default_overload()
    deco = args.decompiler_overload or default_decompiler_overload()
    cs_path = args.cs_path or default_cs()
    bnodes = args.bnodes_path or default_bnodes()
    seg41 = args.seg41 or default_seg41()

    print("GuideBot Swatter-doorway fix verifier (Dec 8, 2026)")
    print("overload (converter, authoritative): %s" % overload)
    print("decompiler overload (noreg): %s" % deco)
    print("cs (POST): %s" % cs_path)
    print("bnodes: %s" % bnodes)

    exit_ok = True

    # --- geometry + wall (converter .overload) ---
    if not overload:
        print("FAIL: converter .overload not found (pass --overload)")
        return 1
    level = vgtc.Level(overload)
    print("loaded: %d segments, %d terrain cubes"
          % (len(level.segs), len(level.terrain)))
    wall = wall_from_overload(level)
    ok_geom, geom_lines = check_geometry(level, wall)
    print("diagnosis geometry vs .overload:")
    for line in geom_lines:
        print(line)
    print("geometry: %s" % ("PASS" if ok_geom else "FAIL"))
    exit_ok = exit_ok and ok_geom

    # --- main sim: PRE vs POST ---
    pre = run_doorway_sim(level, wall, post=False,
                          verbose=args.verbose)
    post = run_doorway_sim(level, wall, post=True,
                           verbose=args.verbose)
    print("")
    print("main sim (flight-13 stall, bot at %s seg 1345, chain %s "
          "holding-final, target %s):" % (fmt(BOT_START), CHAIN_NAME,
                                          fmt(FINAL_NODE)))
    for r in (pre, post):
        print("  %s: outcome=%s stall_time=%s release_fired=%s "
              "(at %s) teleported=%s final=%s seg %d"
              % ("PRE " if not r["post"] else "POST",
                 r["outcome"],
                 ("%.1f s" % r["stall_time"]) if r["stall_time"] is not None
                 else "NONE",
                 r["release_fired"],
                 ("%.1f s" % r["released_at"]) if r["released_at"] is not None
                 else "-",
                 r["teleported"], fmt(r["final_pos"]), r["final_seg"]))
        for t, ev in r["events"]:
            print("      [%.1f s] %s" % (t, ev))
    ok_main = True
    checks = []
    checks.append(("PRE stalls >= 8.0 s (the 8 s release must fire "
                   "before the crossing)",
                   pre["stall_time"] is not None and
                   pre["stall_time"] >= 8.0))
    checks.append(("PRE no-progress release fires",
                   pre["release_fired"] and pre["released_at"] is not None
                   and abs(pre["released_at"] - 8.0) < 0.11))
    checks.append(("PRE no teleport (released at 8 s, before the 12 s "
                   "sensor)", not pre["teleported"]))
    checks.append(("PRE crosses 1345->1352 (stock route works)",
                   pre["outcome"] == "CROSSED"))
    checks.append(("POST crosses promptly (< 3.0 s, no 8 s stall)",
                   post["stall_time"] is not None and
                   post["stall_time"] < 3.0))
    checks.append(("POST no no-progress release (the fix released the "
                   "chain at once)", not post["release_fired"]))
    checks.append(("POST no teleport", not post["teleported"]))
    checks.append(("POST crosses 1345->1352",
                   post["outcome"] == "CROSSED"))
    checks.append(("POST stall time < PRE stall time",
                   post["stall_time"] is not None and
                   pre["stall_time"] is not None and
                   post["stall_time"] < pre["stall_time"]))
    print("  main sim checks:")
    for desc, cond in checks:
        print("    %s: %s" % ("PASS" if cond else "FAIL", desc))
        ok_main = ok_main and bool(cond)
    print("  main sim: %s (PRE %.1f s -> POST %.1f s, improvement "
          "%.1f s)" % ("PASS" if ok_main else "FAIL",
                       pre["stall_time"] if pre["stall_time"] is not None
                       else -1,
                       post["stall_time"] if post["stall_time"] is not None
                       else -1,
                       (pre["stall_time"] - post["stall_time"])
                       if pre["stall_time"] is not None and
                       post["stall_time"] is not None else -1))
    exit_ok = exit_ok and ok_main

    # --- C# source check ---
    print("")
    print("C# source check (POST):")
    ok_cs, cs_lines = check_cs(cs_path)
    for line in cs_lines:
        print(line)
    print("C# (POST): %s" % ("PASS" if ok_cs else "FAIL"))
    exit_ok = exit_ok and ok_cs
    print("C# source check (PRE):")
    ok_pre, pre_lines = check_cs_pre(args.pre_cs_path)
    for line in pre_lines:
        print(line)
    print("C# (PRE): %s" % ("PASS" if ok_pre else "FAIL"))
    exit_ok = exit_ok and ok_pre

    # --- no-regression suite ---
    if not args.skip_noreg:
        print("")
        print("no-regression suite (teleport-count verifier, POST, "
              "in-process, decompiler .overload as calibrated):")
        noreg_ok = True
        if not deco:
            print("  SKIP: decompiler .overload not found "
                  "(pass --decompiler-overload)")
        else:
            # Point the imported module at the explicit paths.
            vgtc.CS_PATH = cs_path or vgtc.CS_PATH
            if bnodes:
                vgtc.BNODES_PATH = bnodes
            dlevel = vgtc.Level(deco)
            print("  loaded decompiler .overload: %d segments, %d "
                  "terrain cubes" % (len(dlevel.segs),
                                     len(dlevel.terrain)))
            results, n_tele = vgtc.run_mode(dlevel, True)
            print("  teleport-count POST: %d/7 teleports (PRE was 7/7)"
                  % n_tele)
            for r in results:
                print("    %-38s %s" % (r["name"][:38], r["outcome"]))
            ok_nr, nr_lines = vgtc.run_noreg(dlevel, True)
            for line in nr_lines:
                print(line)
            print("  teleport-count no-regression [POST]: %s"
                  % ("PASS" if ok_nr else "FAIL"))
            noreg_ok = noreg_ok and ok_nr and (n_tele is not None and
                                               n_tele < 7)
        print("  seg-41 wedge verifier (--post, subprocess):")
        if not seg41:
            print("    SKIP: verify_guidebot_seg41_wedge.py not found")
        else:
            try:
                proc = subprocess.run(
                    [sys.executable, seg41, "--post"],
                    capture_output=True, text=True, timeout=600)
                tail = proc.stdout.strip().splitlines()[-3:]
                for line in tail:
                    print("    %s" % line)
                print("    exit code: %d (%s)" %
                      (proc.returncode,
                       "PASS" if proc.returncode == 0 else "FAIL"))
                noreg_ok = noreg_ok and (proc.returncode == 0)
            except Exception as ex:
                print("    ERROR running seg-41 verifier: %s" % ex)
                noreg_ok = False
        print("no-regression suite: %s" % ("PASS" if noreg_ok else "FAIL"))
        exit_ok = exit_ok and noreg_ok

    print("")
    print("OVERALL: %s" % ("PASS" if exit_ok else "FAIL"))
    return 0 if exit_ok else 1


if __name__ == "__main__":
    sys.exit(main())
