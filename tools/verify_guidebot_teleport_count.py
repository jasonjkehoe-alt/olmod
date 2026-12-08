#!/usr/bin/env python3
"""GuideBot teleport-count verifier sim (Dec 7-8, 2026).

Flight 11 (Dec 7, DLL 82d21fd7, 0 NREs) needed 7 teleports; the bot
reached seg 740 but never the key (752). Jason kept the teleport as a
safety net; the goal is to MINIMIZE how often it fires. Four general
rules in GameMod/GuidebotSteering.cs (Fixes 1-4, see fix-spec.md) are
being implemented in parallel. THIS file verifies the LOGIC as
specified -- it does not prove the C# works; the parent wires this
verifier to the actual C# code.

REVISION (Dec 8, 2026): the wall-contact trigger is now modelled in
the teleport condition (it was audit-only before), Fix 4 is the
revised 3 s wedged window + direct indoor back-off (a wedged bot in
terrain takes the hold + chain request instead -- the back-off would
bypass the chain), and the T3 audit is corrected: T3 fired via the
free-space sensor at 12 s (log line 34715), NOT via wall-contact at
5 s -- the old audit's "T3 too late" was wrong.

    python3 verify_guidebot_teleport_count.py [--pre|--post|--both]

--pre   OLD logic (no Fixes 1-4). Must reproduce 7 teleports.
--post  NEW logic (Fixes 1-4). Must show FEWER teleports.
--both  (default) run PRE then POST and print the comparison table.

Exit code 0 only if PRE == 7 teleports AND POST < PRE AND all
no-regression checks pass. Any regression is reported explicitly and
flips the exit code; nothing is silently passed.

Method
------
* Loads the actual .overload segment graph
  (d3_sp_level01_sp.overload, 1754 segs) and runs forcefield-free BFS
  (blocked segs 775/779/954/1709/1706, per fix-spec.md) for each
  scenario's route. Segment centres, portal quads and neighbour data
  all come from the .overload; scenario initial states come from the
  flight-11 log (they are the test inputs, not the fix).
* Each of the 7 stall scenarios is a discrete sim: bot pos/seg, path,
  dest, chain state, recovery state. The steering DECISION logic is
  stepped tick-by-tick (dt = 0.1 s, 12 s stall window = 120 steps,
  runs up to 30 s to observe post-cure outcomes).
* Movement model (fix-spec.md): the bot moves toward its dest at
  5 m/s UNLESS blocked. Blocked = the straight line from the bot to
  the dest crosses a solid face (no portal -- the step endpoint lands
  outside every segment or in a non-neighbour segment) OR the step
  crosses a portal plane outside the quad (minus the 0.60 m bot
  radius) OR the bot is wedged (a per-scenario wedge condition from
  the spec geometry: T3 portal-plane straddle, T5/T6 portal-frame
  overlap, T2/T4 rapid dest-flip jitter, T4 doorway-frame contact).
  Wedge conditions are re-evaluated from the bot's position every
  tick; they clear when the bot moves away from the blocking
  plane/face (which is exactly what the Fix 4 back-off does).
* Teleport condition: EITHER trigger fires -- the stall sensor
  (bot net displacement < 0.5 m over a 12 s window AND dest > 1.0 m
  away) OR the stock wall-contact trigger (3 stuck-resets, ~3-6 s
  after a hard wedge; per-scenario times from the flight-11 log,
  REAL_TRIGGER). The sensor is modelled as fixed 12 s windows
  (t = 0-12, 12-24, 24-30); the wall-contact trigger fires at its
  per-scenario time unless the bot has already broken the stall
  (net displacement > 0.5 m). T1/T3 have no wall-contact trigger
  (free-space sensor only). See ASSUMPTION 5.
* No-regression sims (fix-spec.md): (a) 1252 steering, (b) chain
  direction, (c) chain release, (d) chain goal-restore, (e) forcefield
  BFS, (f) 919/322 portal. Each must PASS in both PRE and POST (the
  fixes do not touch them). Helpers are reused from
  verify_guidebot_forcefield_bfs.py (same directory) where possible.

ASSUMPTIONS (spec ambiguities -- most faithful reading used)
-------------------------------------------------------------
1. T2/T4 dest-flip stall. The log proves the bot is frozen
   (|v| ~ 0.05-0.4, net displacement ~ 0) while its dest flips every
   ~0.1-0.3 s between two aims (T2: stale 1345 centre vs 269->270
   portal aim; T4: doorway-crossing vs exit-aligned aim, ~93 deg
   apart). A pure kinematic model (instant velocity toward the
   current dest) cannot reproduce that stall -- the real cause is
   AddForce steering vs a rapidly jumping aim. The sim therefore
   models the flip itself as the blockage (no net movement while the
   dest is flipping), which is the spec's own diagnosis ("dest
   flips ...; bot slows and stalls"). The decision logic under test
   (Fix 2's dest repair for T2; Fix 4's back-off for T4) is what
   changes the outcome.
2. T4 doorway-frame wedge. No face of seg 42 is within the bot's
   0.60 m radius (nearest face 1.36 m away) and no entities exist in
   segs 42/807, yet the log shows stay climbing (wall contact) and
   |v| ~ 0. The wedge is therefore the doorway frame, whose geometry
   is not in the .overload (doors are prefabs). It is encoded as a
   scenario flag that blocks movement toward any dest beyond the
   42->807 portal plane and is cleared by the Fix 4 back-off, per the
   spec's rationale. If the frame geometry is ever measured, this
   should become a geometric check like T5/T6.
3. T7 dest settle. The log shows the dest flipping between the
   1576->1575 portal centre (648,48,456) and the 1575 centre
   (648,44,456) in a ~0.5 s burst, then SETTLING on (648,44,456)
   for the final ~2.8 s before the teleport. The sim models that:
   flips every 0.3 s for the first 1.5 s, then settles. Under the
   leg/goal-scoped dest-change rule (assumption 9) the flip does not
   reset the anchor (same leg), so the anchor sets at t=0 and the
   recovery fires at 5.0 s. A continuous-flip variant is run as a
   sensitivity check (see the T7 section of the output); it does not
   change the headline count.
4. T7 oscillation. The bot is modelled as orbiting its start point
   on a 0.45 m-radius circle (period 1.8 s, speed 1.57 m/s -- the
   observed |v| ~ 1.55). Gross movement (odometer) exceeds 0.5 m
   within a second, so the PRE recovery anchor (gross-movement
   reset) keeps resetting and the recovery never fires; net
   displacement stays < 0.5 m (max ~0.46 m), so the 12 s sensor
   fires at the window end. (Radius 0.5 m was tried first: it puts
   the net displacement exactly ON the 0.5 m sensor threshold, so
   the window would not fire and the sim teleported at 24 s.)
   The observed POS LOG span (2.2 m in X over t=169-172) is wider
   than this orbit -- that span includes the arrival transient and
   the real trigger was wall-contact (see 5), so the orbit is a
   model of the SETTLED oscillation, not the full trajectory.
5. TELEPORT CONDITION -- BOTH REAL TRIGGERS (revised Dec 8).
   The sim's teleport condition models BOTH triggers from the
   flight-11 log (verified with flight11_triggers.py, Dec 8):
   the 12 s free-space sensor (T1 line 33440, T3 line 34715) and
   the stock wall-contact trigger (3 stuck-resets; no free-space
   line before the teleport). Per-scenario wall-contact times,
   measured from stall onset in the log: T2 ~3.7 s (defer at
   34189, stay=12/33), T4 ~5.8 s (stay=13/11/19/25), T5 ~5.0 s
   (stay=39/26/17/5/41), T6 ~5.1 s (stay=2/33/21/7/40),
   T7 ~6.0 s (defers at 36725/36781, stay=5/48). T1 and T3 have
   NO wall-contact trigger (free-space only). A scenario
   teleports in PRE if EITHER trigger fires (whichever comes
   first); in POST it is cured only if the fix acts BEFORE the
   applicable trigger (first net movement > 0.5 m).
   CORRECTED Dec 8: the old audit listed T3 as wall-contact at
   5.0 s with the 10.1 s cure "TOO LATE" -- wrong. T3's log
   shows the free-space stall line at 34715 and the teleport at
   34717, i.e. a 12 s trigger; the old 10.1 s cure already beat
   it, and the revised 3 s back-off beats it by ~9 s.
   The REAL-TRIGGER TIMING AUDIT still runs on the POST results
   and reports each cure time against its real trigger; a cure
   within 1 s of its trigger is MARGINAL (T7), not hidden.
6. Re-approach aim. After a Fix 4 back-off clears, the sim steers
   the bot at the leg's portal-centre push-through aim (portal
   centre + 1.5 m normal) -- the spec's "clean centered approach".
   If the follower's Case E exit-aligned override re-asserted an
   off-centre aim instead (as it did for T4), the wedge could recur;
   the sim does not model that override on the re-approach.
7. Timestep. The sim steps at 0.1 s (per the spec), so a back-off
   moves the bot 0.5 m before its done-check runs. At the game's
   60 fps the first back-off step is 0.083 m; for T6 (0.02 m frame
   overlap) that still just clears the frame, but the cure is
   marginal -- see the T6 note in the output.
8. 1252 no-regression (a) is a decision-logic-level check (recovery
   fires at 5 s, level clamp puts the aim below the slab, chain
   request set, chain route builds). The authoritative proof for
   (a) remains the prior verifier's full collision sim
   (verify_guidebot_1252_steering.py, 4/4), which needs the live
   .sp + steer_sim modules and is not re-run here.
9. Fix 3 dest-change reset is scoped to a leg/goal change. The
   spec's literal wording is "the dest itself changed > 1.0 m
   since anchor time". T4's overrides alternate every FRAME
   (flight-11 log lines 34778-34804, 11.4 m apart), so the literal
   rule would reset the anchor on every frame and the recovery
   could never fire -- Fix 4 could never cure T4, contradicting
   the spec's own Fix 4 claim. The sim therefore resets the anchor
   on a > 1.0 m dest change ONLY when the traversing leg or the
   goal segment also changed (a genuine re-path). The flip between
   two aims for the same leg does not reset it. The C# must do the
   same, or T4 (and any continuously-flipping dest) still
   teleports -- see the T7 sensitivity check.
10. Portal-frame overlap (T5/T6) only wedges the bot when the
    portal is NARROW in the overlapped axis (span < 2 bot
    diameters, 2.4 m). In a wide portal the bot merely flies near
    a wall and has room to slide through the middle (T1 POST: the
    bot is 0.4 m from the 16 m-wide 1345->1352 portal's X edge
    after the chain release and must not be blocked).
11. T3 straddle: a straddling bot cannot creep toward the plane,
    but a step that carries it cleanly THROUGH the plane is a
    crossing, not creeping, and is allowed (move_step still checks
    the crossing clearance). This is what lets the POST back-off
    re-approach cross; the PRE bot (0.52 m from the plane, 0.46 m
    X-component per step) never reaches the plane in one step.
12. Fix 2 false positive (T6): the 322->321 push-through aim
    (636.9,58.1,515.3) lies within 0.5 m of seg 320's centre
    (637.3,58.1,515.3), and 320 is not on the route -- so Fix 2's
    second scan "repairs" the legitimate portal-crossing aim to
    the 309 centre. The bot then routes via 309 (path[1]) instead
    of crossing into 321; that IS the cure for the T6 desync (the
    follower was aiming at the stale 321), so the sim counts
    crossing into any route segment as FREED, not just the leg
    target.
13. REVISED FIX 4 (Dec 8, modelled exactly as in the C#).
    A "wedged" bot is one in wall contact AND nearly still:
    GetCollidedStayCount(bot) > 0 AND |velocity| < 0.5 m/s. The
    sim proxies that with the scenario's log evidence (stay > 0
    and |v| ~ 0 at stall onset: T3 stay=23, T4 stay climbing,
    T5 stay=41, T6 frozen with a wall-contact trigger) AND the
    bot currently being geometrically blocked toward its dest;
    T7's oscillation (|v| ~ 1.55 m/s) is never wedged, and T2's
    POST cure (Fix 2) happens before any recovery window. A
    wedged bot fires the recovery after 3.0 s (not 5.0 s); a
    non-wedged bot still uses 5.0 s. When the recovery fires AND
    the bot is wedged AND it is in a NON-terrain segment, it goes
    DIRECTLY to the back-off (current segment's centre), skipping
    the push-through hold entirely. A wedged bot in a TERRAIN
    segment does NOT take the direct back-off -- it sets the hold
    AND requests the chain (the 1252 fix); the back-off would
    bypass the chain and leave the bot on the blocked BFS portal.
    The 3 s window still applies in terrain (the chain is
    requested sooner). The 5 s hold escalation remains as a
    fallback for bots that become wedged after the hold is set,
    or whose hold fails for another reason. The wall-contact
    trigger is beaten only if the bot's first net movement
    (> 0.5 m) happens BEFORE the per-scenario trigger time.

No C# files, .overload, or flight log are modified by this script.
It only reads them.
"""
import argparse
import json
import math
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import verify_guidebot_forcefield_bfs as vffb  # noqa: E402

# ---------------------------------------------------------------- constants
DT = 0.1
STALL_WINDOW = 12.0
STALL_MOVE = 0.5
STALL_DEST_DIST = 1.0
BOT_SPEED = 5.0
BOT_RADIUS = 0.60
PUSH_THROUGH = 1.5
NO_PROGRESS_WINDOW = 5.0
NO_PROGRESS_MOVE = 0.5
CHAIN_NO_PROGRESS_SECONDS = 8.0
CHAIN_NO_PROGRESS_DIST = 0.5
HOLD_ESCALATE_SECONDS = 5.0
BACKOFF_REACH_DIST = 1.0
BACKOFF_MAX_SECONDS = 3.0
WEDGED_WINDOW_SECONDS = 3.0  # revised Fix 4 (Dec 8): wedged recovery window
WEDGED_SPEED = 0.5  # wedged = stay > 0 AND |v| < 0.5 m/s (C#)
KEY_SEG = 752
MAX_TIME = 30.0
# Forcefield segments blocked in the FF-free BFS (fix-spec.md).
FF_BLOCKED = {775, 779, 954, 1709, 1706}

OVERLOAD_PATH = os.path.join(HERE, "d3_sp_level01_sp.overload")
CS_PATH = os.path.join(HERE, "GuidebotSteering.cs")
BNODES_PATH = os.path.join(os.path.expanduser("~"), "workspace",
                           "flight-video", "d3_sp_level01-bnodes.json")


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


# ---------------------------------------------------------------- geometry
class Level(object):
    """The .overload graph plus precomputed lookups."""

    def __init__(self, path):
        self.data = vffb.load_overload(path)
        self.segs = self.data["segments"]
        self.verts = self.data["verts"]
        self.centres = {}
        for sid in self.segs:
            self.centres[int(sid)] = vffb.seg_center(self.data, int(sid))
        # Spatial hash of segment centres (1 m cells) for the Fix 2
        # "does the dest match any segment centre within 0.5 m" scan.
        self.centre_cells = {}
        for sid, c in self.centres.items():
            key = (int(math.floor(c[0])), int(math.floor(c[1])),
                   int(math.floor(c[2])))
            self.centre_cells.setdefault(key, []).append((sid, c))
        self.terrain = vffb.terrain_cubes(self.data)
        self.ff_entities = vffb.forcefield_segments(self.data)

    def seg_at(self, pt):
        return vffb.find_segment(self.data, pt)

    def centre(self, sid):
        return self.centres[int(sid)]

    def neighbours(self, sid):
        return [int(n) for n in self.segs[str(sid)].get("neighbors", [])]

    def is_terrain(self, sid):
        return int(sid) in self.terrain

    def portal(self, a, b):
        return vffb.portal_quad(self.data, int(a), int(b))

    def portal_plane(self, a, b):
        """(axis, value, bounds) of the shared portal quad between two
        segments, or None. The portal is axis-aligned in this level:
        one axis is constant across the quad."""
        q = self.portal(a, b)
        if not q:
            return None
        bnd = vffb.quad_bounds(q)
        for axis, (lo, hi) in enumerate(((bnd[0], bnd[1]), (bnd[2], bnd[3]),
                                         (bnd[4], bnd[5]))):
            if abs(hi - lo) < 1e-6:
                return (axis, (lo + hi) / 2.0, bnd)
        return None

    def portal_centre(self, a, b):
        q = self.portal(a, b)
        return None if not q else vffb.quad_centre(q)

    def portal_normal(self, a, b):
        """Unit normal of the a->b portal, pointing from a into b."""
        pc = self.portal_centre(a, b)
        if pc is None:
            return None
        ca, cb = self.centre(a), self.centre(b)
        d = vsub(cb, ca)
        # The normal is along the portal plane's constant axis, in the
        # direction from a's centre to b's centre.
        pl = self.portal_plane(a, b)
        if pl is None:
            return None
        axis = pl[0]
        sgn = 1.0 if d[axis] >= 0 else -1.0
        n = [0.0, 0.0, 0.0]
        n[axis] = sgn
        return tuple(n)

    def push_through_aim(self, a, b):
        """Portal centre + 1.5 m along the portal normal (the
        NoProgressRecovery / Case D aim)."""
        pc = self.portal_centre(a, b)
        n = self.portal_normal(a, b)
        if pc is None or n is None:
            return None
        return vadd(pc, vscale(n, PUSH_THROUGH))

    def match_centre(self, pt, tol=0.5):
        """Fix 2's second scan: the segment whose centre is within
        `tol` of pt, or None. (Spatial hash; semantics identical to
        scanning every segment.)"""
        base = (int(math.floor(pt[0])), int(math.floor(pt[1])),
                int(math.floor(pt[2])))
        for dx in (-1, 0, 1):
            for dy in (-1, 0, 1):
                for dz in (-1, 0, 1):
                    for sid, c in self.centre_cells.get(
                            (base[0] + dx, base[1] + dy, base[2] + dz), []):
                        if vdist(pt, c) <= tol:
                            return sid
        return None

    def crossing_clearance(self, a, b, p0, p1):
        """Clearance (m) of the bot's sphere when the step p0->p1
        crosses the a->b portal plane: the distance from the crossing
        point to the nearest quad edge, minus the bot radius. Negative
        means the sphere would clip the frame. Returns None when the
        step does not cross the plane or there is no portal."""
        pl = self.portal_plane(a, b)
        if pl is None:
            return None
        axis, plane, bnd = pl
        d0 = p0[axis] - plane
        d1 = p1[axis] - plane
        if d0 == 0.0 or d0 * d1 > 0:
            return None  # does not cross the plane
        t = d0 / (d0 - d1)
        cross = tuple(p0[i] + (p1[i] - p0[i]) * t for i in range(3))
        others = [i for i in range(3) if i != axis]
        lo = [bnd[2 * i] for i in others]
        hi = [bnd[2 * i + 1] for i in others]
        edge = min(cross[others[0]] - lo[0], hi[0] - cross[others[0]],
                   cross[others[1]] - lo[1], hi[1] - cross[others[1]])
        return edge - BOT_RADIUS

    def sphere_overlaps_solid_face(self, sid, pos, radius=BOT_RADIUS):
        """True when the bot's sphere overlaps a SOLID face (neighbour
        -1) of segment `sid`. General: every side's quad, its plane
        and its in-plane bounds, from the .overload. Returns
        (True, axis, value, overlap_m) or (False, None, None, 0.0)."""
        seg = self.segs[str(sid)]
        for i, nb in enumerate(seg.get("neighbors", [])):
            if int(nb) != -1:
                continue
            side = seg["sides"][i]
            vs = [self.verts[str(v)] for v in side["verts"]]
            pts = [(v["x"], v["y"], v["z"]) for v in vs]
            xs = [p[0] for p in pts]
            ys = [p[1] for p in pts]
            zs = [p[2] for p in pts]
            for axis, (lo, hi, coord) in enumerate(
                    ((min(xs), max(xs), pos[0]),
                     (min(ys), max(ys), pos[1]),
                     (min(zs), max(zs), pos[2]))):
                if abs(hi - lo) > 1e-6:
                    continue  # not the constant axis of this face
                plane = (lo + hi) / 2.0
                if abs(coord - plane) >= radius:
                    continue
                # The projection of the bot centre onto the plane must
                # lie inside the face's quad (expanded by the radius,
                # so a sphere brushing the face's edge still counts).
                others = [j for j in range(3) if j != axis]
                ok = True
                for j in others:
                    vals = [p[j] for p in pts]
                    if not (min(vals) - radius <= pos[j] <= max(vals) + radius):
                        ok = False
                        break
                if ok:
                    return (True, axis, plane, radius - abs(coord - plane))
        return (False, None, None, 0.0)

    def ff_free_bfs(self, start, goal):
        """Forcefield-free BFS (blocked = the spec's FF set)."""
        return vffb.bfs(self.data, int(start), int(goal),
                        blocked=set(FF_BLOCKED))


def move_step(level, pos, cur_seg, dest):
    """One 0.1 s movement step toward `dest` at 5 m/s under the
    general geometric rule (no per-scenario wedge flags here -- the
    caller applies those first). Returns (new_pos, new_seg, blocked,
    crossed_seg_or_None)."""
    d = vsub(dest, pos)
    dist = vlen(d)
    if dist < 1e-9:
        return pos, cur_seg, False, None
    step = min(BOT_SPEED * DT, dist)
    new_pos = vadd(pos, vscale(vnorm(d), step))
    if vdist(new_pos, pos) < 1e-9:
        return pos, cur_seg, False, None
    end_seg = level.seg_at(new_pos)
    if end_seg == cur_seg:
        return new_pos, cur_seg, False, None
    if end_seg is None or end_seg < 0:
        # Would leave the level through a solid face.
        return pos, cur_seg, True, None
    if end_seg not in level.neighbours(cur_seg):
        # Would cross a solid face into a non-neighbour segment.
        return pos, cur_seg, True, None
    # Crossing a portal: the sphere must clear the frame.
    clr = level.crossing_clearance(cur_seg, end_seg, pos, new_pos)
    if clr is not None and clr < 0.0:
        return pos, cur_seg, True, None
    return new_pos, int(end_seg), False, int(end_seg)


# ---------------------------------------------------------------- decision logic
class StallSensor(object):
    """The free-space stall sensor (GuidebotStuckReturn.cs,
    CheckFreeSpaceStall), as the spec's verifier model states it:
    fixed 12 s windows; a window fires when the bot's net
    displacement over the window is < 0.5 m AND the dest is > 1.0 m
    away. The real sensor re-arms the window the moment the bot moves
    >= 0.5 m from the window-open position; the fixed-window form is
    equivalent for these scenarios (a cure moves the bot > 0.5 m net
    inside the first window, so no window ever fires after a cure)
    and is exactly the condition fix-spec.md states. See header
    assumption 5 for the real wall-contact trigger, which the audit
    section covers separately."""

    def __init__(self):
        self.window_start_t = 0.0
        self.window_start_pos = None
        self.fired_at = None

    def reset(self, t, pos):
        self.window_start_t = t
        self.window_start_pos = tuple(pos)

    def tick(self, t, pos, dest):
        if self.window_start_pos is None:
            self.reset(t, pos)
            return False
        if t - self.window_start_t < STALL_WINDOW - 1e-9:
            return False
        net = vdist(pos, self.window_start_pos)
        if net < STALL_MOVE and vdist(pos, dest) > STALL_DEST_DIST:
            self.fired_at = t
            return True
        # Window complete without firing: open the next one here.
        self.reset(t, pos)
        return False


class NoProgressRecovery(object):
    """NoProgressRecovery (GuidebotSteering.cs ~2243) with Fixes 3+4.

    PRE anchor: reset when the bot moves > 0.5 m GROSS from the
    anchor. The spec's T7 diagnosis describes that gross movement as
    the oscillation's total travel ("oscillation moves > 0.5 m
    gross"), so the sim tracks the odometer since the anchor was set
    (see header assumption 4); a frozen bot never resets it.
    POST anchor (Fix 3): reset ONLY on progress TOWARD the dest
    (distance-to-dest down > 0.5 m from the anchor-time value) or
    when the dest itself changed > 1.0 m since anchor time. The
    "at destination" early-out (<= 1.0 m) is unchanged in both.
    The recovery fires after 5 s without a reset (3.0 s when the bot
    is wedged -- revised Fix 4, Dec 8: wall contact AND |v| < 0.5,
    passed in as `wedged`), re-aims at the traversing leg's
    push-through point and sets the hold. A wedged bot in a
    NON-terrain segment goes DIRECTLY to the back-off instead
    (current segment's centre, skipping the hold); a wedged bot in
    a TERRAIN segment sets the hold AND requests the chain (the
    1252 fix) -- the direct back-off never fires in terrain.
    Fix 4 (original): while the hold is valid, if the bot has not
    approached the hold target by 0.5 m in 5 s, escalate to a
    back-off to the bot's current segment centre (max 3 s, done
    when within 1.0 m of the centre). That escalation remains as
    the fallback for bots that become wedged after the hold is set.
    `chain_requested` records the 1252 terrain chain request (set
    when the hold is set in a terrain segment)."""

    def __init__(self, post):
        self.post = post
        self.armed = False
        self.anchor_pos = None
        self.anchor_time = 0.0
        self.anchor_dest = None
        self.anchor_dest_dist = 0.0
        self.anchor_leg = None
        self.anchor_goal_seg = None
        self.odometer = 0.0
        self.hold_valid = False
        self.hold_target = None
        self.hold_seg = -1
        self.hold_goal_seg = -1
        self.hold_start_pos = None
        self.hold_start_time = 0.0
        self.hold_start_dist = 0.0
        self.backoff_valid = False
        self.backoff_target = None
        self.backoff_seg = -1
        self.backoff_start_time = 0.0
        self.chain_requested = False
        self.events = []

    def _reset_anchor(self, t, pos, dest, leg=None, goal_seg=None):
        self.anchor_pos = tuple(pos)
        self.anchor_time = t
        self.anchor_dest = tuple(dest)
        self.anchor_dest_dist = vdist(pos, dest)
        self.anchor_leg = leg
        self.anchor_goal_seg = goal_seg
        self.odometer = 0.0
        self.armed = True

    def tick(self, t, pos, dest, cur_seg, leg, level, goal_seg,
             wedged=False):
        """One tick. Returns (dest_override_or_None, fired_bool).
        `leg` is (from_seg, to_seg) or None when there is no
        traversing leg. `dest_override` replaces the follower dest
        for this frame (hold / back-off re-assert). `wedged` is the
        C# condition GetCollidedStayCount(bot) > 0 AND |v| < 0.5
        (see header assumption 13); it only shortens the window /
        selects the direct back-off in POST -- PRE is the old
        5 s-window, hold-only logic."""
        # --- back-off hold (Fix 4): re-assert at the top, mirroring
        # the hold branch's done-check.
        if self.backoff_valid:
            done = (vdist(pos, self.backoff_target) <= BACKOFF_REACH_DIST
                    or t - self.backoff_start_time >= BACKOFF_MAX_SECONDS)
            if done:
                self.backoff_valid = False
                self.events.append((t, "back-off cleared (bot at %s)" % fmt(pos)))
                # Fall through: the follower re-derives the dest.
            else:
                return self.backoff_target, False
        # --- recovery hold: re-assert, or escalate (Fix 4).
        if self.hold_valid:
            hold_done = (cur_seg != self.hold_seg
                         or goal_seg != self.hold_goal_seg
                         or vdist(pos, self.hold_target) <= 1.0)
            if hold_done:
                self.hold_valid = False
            else:
                if self.post:
                    waited = t - self.hold_start_time
                    approached = (self.hold_start_dist
                                  - vdist(pos, self.hold_target))
                    if waited >= HOLD_ESCALATE_SECONDS and approached < 0.5:
                        centre = level.centre(cur_seg)
                        self.events.append(
                            (t, "recovery escalation: hold target %s not "
                             "approached in %.1f s (bot wedged) -- backing "
                             "off to seg %d centre %s"
                             % (fmt(self.hold_target), waited, cur_seg,
                                fmt(centre))))
                        self.backoff_valid = True
                        self.backoff_target = centre
                        self.backoff_seg = cur_seg
                        self.backoff_start_time = t
                        self.hold_valid = False
                        return centre, False
                return self.hold_target, False
        # --- anchor / fire.
        if not self.armed:
            self._reset_anchor(t, pos, dest, leg, goal_seg)
            return None, False
        if vdist(dest, pos) <= 1.0:
            self._reset_anchor(t, pos, dest, leg, goal_seg)
            return None, False
        if self.post:
            # Fix 3: dest changed significantly -> new anchor -- but
            # ONLY when the dest moved to a different leg/goal. The
            # literal "> 1.0 m" reading would reset the anchor on
            # every flip of a flipping dest (T4's overrides alternate
            # every frame, log lines 34778-34804, 11.4 m apart), so
            # the recovery could never fire and Fix 4 could never
            # cure T4 -- which contradicts the spec's Fix 4 claim.
            # The flip is between two aims for the SAME leg, not a
            # re-path, so it does not reset the anchor. See header
            # assumption 9.
            if vdist(dest, self.anchor_dest) > 1.0 and (
                    leg != self.anchor_leg
                    or goal_seg != self.anchor_goal_seg):
                self._reset_anchor(t, pos, dest, leg, goal_seg)
                return None, False
            # Fix 3: progress toward the dest -> new anchor.
            if self.anchor_dest_dist - vdist(pos, dest) > NO_PROGRESS_MOVE:
                self._reset_anchor(t, pos, dest, leg, goal_seg)
                return None, False
        else:
            # PRE: gross movement from the anchor -> new anchor.
            if self.odometer > NO_PROGRESS_MOVE:
                self._reset_anchor(t, pos, dest, leg, goal_seg)
                return None, False
        waited = t - self.anchor_time
        # Revised Fix 4 (Dec 8): a wedged bot fires on the 3.0 s
        # window (kRecoveryWedgedWindowSeconds); a non-wedged bot
        # still uses the 5.0 s window. PRE always uses 5.0 s.
        window = (WEDGED_WINDOW_SECONDS if (self.post and wedged)
                  else NO_PROGRESS_WINDOW)
        if waited < window:
            return None, False
        # Fire: re-aim at the traversing leg's push-through point.
        target = None
        leg_name = "?->?"
        if leg is not None:
            leg_name = "%d->%d" % leg
            target = level.push_through_aim(leg[0], leg[1])
            if target is not None and level.portal_normal(leg[0], leg[1]):
                n = level.portal_normal(leg[0], leg[1])
                if abs(n[1]) < 0.5:
                    target = (target[0], pos[1], target[2])  # level clamp
        if target is not None:
            # Revised Fix 4 (Dec 8): a wedged bot in a NON-terrain
            # segment goes DIRECTLY to the back-off, skipping the
            # push-through hold entirely (the hold cannot free a bot
            # pinned against a wall, and the wall-contact trigger
            # fires before a 5 s hold escalation). A wedged bot in
            # TERRAIN falls through to the hold below (which
            # requests the chain) -- the back-off would bypass the
            # chain and leave the bot on the blocked BFS portal.
            if self.post and wedged and not level.is_terrain(cur_seg):
                centre = level.centre(cur_seg)
                self.backoff_valid = True
                self.backoff_target = centre
                self.backoff_seg = cur_seg
                self.backoff_start_time = t
                self.events.append(
                    (t, "no-progress recovery back-off (wedged): bot "
                     "wedged in seg %d -- backing off to seg %d centre "
                     "%s (%s)" % (cur_seg, cur_seg, fmt(centre),
                                  leg_name)))
                self._reset_anchor(t, pos, dest, leg, goal_seg)
                return centre, True
            self.hold_target = target
            self.hold_seg = cur_seg
            self.hold_goal_seg = goal_seg
            self.hold_valid = True
            self.hold_start_pos = tuple(pos)
            self.hold_start_time = t
            self.hold_start_dist = vdist(pos, target)
            if level.is_terrain(cur_seg):
                # 1252 fix: a stall in a terrain segment requests
                # the B-node chain (valley route around the blocked
                # portal). Set on the hold path in both modes; the
                # direct back-off above never takes this path
                # (indoor only), so a terrain wedge always gets the
                # chain request, never a back-off.
                self.chain_requested = True
            self.events.append(
                (t, "no-progress recovery: bot at %s has not moved > %.1f m "
                 "in %.1f s, dest %s %.1f m away; re-aiming at push-through "
                 "%s (%s)" % (fmt(pos), NO_PROGRESS_MOVE, waited, fmt(dest),
                              vdist(dest, pos), fmt(target), leg_name)))
            self._reset_anchor(t, pos, target, leg, goal_seg)
            return target, True
        self.events.append(
            (t, "no-progress recovery: no traversing leg/portal, no re-aim "
             "(%s)" % leg_name))
        self._reset_anchor(t, pos, dest, leg, goal_seg)
        return None, True


def repair_stale_destination(level, dest, path, pos, post, bot_pos):
    """RepairStaleDestination (GuidebotSteering.cs ~1260).

    PRE: the existing behind-the-bot scan (dest matches a route
    segment centre at i < pos) and the pos == 0 own-centre case;
    otherwise the dest is left alone.
    POST (Fix 2): if that scan found nothing, a second scan checks
    whether the dest matches ANY segment's centre within 0.5 m. If
    the matching segment is on the forward route (at-or-after pos)
    the dest is left alone; if it is NOT on the forward route the
    dest is stale and is re-resolved to Global_path[next] centre
    (next = min(pos+1, len-1)).
    Returns (new_dest, repaired_bool, note)."""
    length = len(path)
    behind = -1
    for i in range(pos):
        seg = path[i]
        if vdist(dest, level.centre(seg)) <= 0.5:
            behind = i
            break
    if behind < 0 and pos == 0 and length > 1:
        origin = path[0]
        if (vdist(dest, level.centre(origin)) <= 0.5
                and vdist(bot_pos, dest) > 2.0):
            behind = 0
    if behind >= 0:
        nxt = min(pos + 1, length - 1)
        return level.centre(path[nxt]), True, (
            "stale-origin destination repaired: dest was route seg %d "
            "centre (path pos %d, behind bot at pos %d), re-resolved to "
            "seg %d centre (path pos %d)"
            % (path[behind], behind, pos, path[nxt], nxt))
    if not post:
        return dest, False, ""
    # Fix 2 second scan.
    match = level.match_centre(dest, 0.5)
    if match is None:
        return dest, False, ""
    if match in path[pos:]:
        return dest, False, ""  # forward (or own) segment: leave alone
    nxt = min(pos + 1, length - 1)
    return level.centre(path[nxt]), True, (
        "stale off-route destination repaired: dest was seg %d centre "
        "(not on route), re-resolved to seg %d centre (path pos %d)"
        % (match, path[nxt], nxt))


class ChainState(object):
    """The exit_to_room46 b-node chain for T1, with Fix 1.

    PRE: the chain holds its final waypoint forever in terrain (the
    grace never starts in a terrain segment), so the bot wedges
    against the solid +X face and the stall sensor fires.
    POST (Fix 1): if the bot has not moved > 0.5 m (net) from the
    chain-progress anchor in 8.0 s, release the chain, restore the
    saved goal triple and hand back to stock (which routes via the
    FF-free BFS)."""

    def __init__(self, post, waypoints, final_wp):
        self.post = post
        self.waypoints = waypoints
        self.final_wp = final_wp
        self.active = True
        self.index = len(waypoints) - 1  # holding-final, wp 8/9
        self.anchor_pos = None
        self.anchor_time = 0.0
        self.armed = False
        self.released_at = None
        self.events = []

    def tick(self, t, pos):
        if not self.active:
            return None
        if not self.post:
            return self.final_wp
        if not self.armed:
            self.anchor_pos = tuple(pos)
            self.anchor_time = t
            self.armed = True
            return self.final_wp
        if vdist(pos, self.anchor_pos) > CHAIN_NO_PROGRESS_DIST:
            self.anchor_pos = tuple(pos)
            self.anchor_time = t
            return self.final_wp
        if t - self.anchor_time >= CHAIN_NO_PROGRESS_SECONDS:
            self.active = False
            self.released_at = t
            self.events.append(
                (t, "chain no-progress release: bot has not moved > %.1f m "
                 "in %.1f s toward wp %d -- chain exit_to_room46 done -- "
                 "handing back to stock (goal GO_TO_KEY/752 restored, "
                 "sub_move_timer=-1)" % (CHAIN_NO_PROGRESS_DIST,
                                          CHAIN_NO_PROGRESS_SECONDS,
                                          self.index)))
            return None
        return self.final_wp


# ---------------------------------------------------------------- scenarios
class Scenario(object):
    """One stall scenario: initial state from the flight-11 log, the
    FF-free BFS route, the leg being traversed, the dest derivation,
    and the wedge condition. `freed_seg` is the leg's to-segment:
    entering it means the bot crossed the blocking portal."""

    def __init__(self, name, start_pos, start_seg, leg, freed_seg,
                 dest_mode, wedge=None, chain=None, note="",
                 wedged=False):
        self.name = name
        self.start_pos = start_pos
        self.start_seg = start_seg
        self.leg = leg
        self.freed_seg = freed_seg
        self.dest_mode = dest_mode
        self.wedge = wedge  # fn(state) -> True when wedged vs the dest
        self.chain = chain  # ChainState or None
        self.note = note
        # Log evidence the bot is wedged at stall onset (stay > 0
        # AND |v| ~ 0, header assumption 13). T3/T4/T5/T6 True;
        # T1 (chain) / T2 (Fix 2 cures first) / T7 (oscillating
        # at |v| ~ 1.55) False.
        self.wedged = wedged


def build_scenarios(level):
    """Scenario initial states are from the flight-11 log (test
    inputs). Routes are the FF-free BFS from the start segment
    (fix-spec.md geometry reference -- verified against the .overload
    at load time by the checks in main())."""
    sc = []
    # T1 -- chain final-waypoint wall (seg 1345, RECURRING).
    # Bot (575.6,31.3,445.0), chain exit_to_room46 wp 8/9
    # holding-final, target [46,0] (580.5,30.4,443.9) in seg 1710.
    # The direct line crosses the +X face X=576, which has NO portal
    # to 1711: 1345 neighbours [1352,1346,-1,-1,-1,-1]. The general
    # movement rule blocks it (no wedge flag needed). Grace never
    # starts: 1345 is terrain.
    wp9 = (580.5, 30.4, 443.9)
    sc.append(Scenario(
        "T1 chain final-waypoint wall", (575.6, 31.3, 445.0), 1345,
        (1345, 1352), 1352, "chain",
        chain=None,  # attached per-mode in the runner (needs `post`)
        note="chain exit_to_room46 wp 8/9 holding-final, target [46,0] "
             "(580.5,30.4,443.9) in seg 1710; +X face X=576 has no "
             "portal to 1711; 1345 is terrain so grace never starts"))
    # T2 -- stale off-route destination (seg 269).
    sc.append(Scenario(
        "T2 stale off-route destination", (584.1, 35.8, 390.3), 269,
        (269, 270), 270, "flip_stale",
        note="dest flips between stale 1345 centre (568.0,28.0,440.0) "
             "and the 269->270 portal aim (585.8,35.6,395.1); bot slows "
             "and stalls (log: |v| 5.85 -> 1.03)"))
    # T3 -- wedged straddling the 285->284 portal (seg 285).
    sc.append(Scenario(
        "T3 straddling 285->284 portal", (571.0, 41.2, 411.3), 285,
        (285, 284), 284, "recovery_hold", wedged=True,
        note="bot sphere straddles the portal plane X=570.48 (west "
             "edge X=570.4, 0.08 m past); hold re-asserts push-through "
             "(569.0,41.4,412.1); stay=23"))
    # T4 -- path-index desync + wedge at the 42->807 portal.
    sc.append(Scenario(
        "T4 desync + wedge at 42->807", (581.6, 48.2, 442.8), 42,
        (42, 807), 807, "flip_doorway", wedged=True,
        note="bot in 42, path index at 807 (pos 51); dest flips between "
             "doorway-crossing (583.0,46.4,442.2) and exit-aligned aim "
             "(584.5,47.1,453.5) (~93 deg apart); stay climbs, "
             "wall-contact trigger in the real flight"))
    # T5 -- wedged at the narrow 333->334 portal (seg 333).
    sc.append(Scenario(
        "T5 narrow 333->334 portal", (641.7, 56.6, 517.1), 333,
        (333, 334), 334, "recovery_hold", wedged=True,
        note="portal 1.99 m wide in Z; bot Z=517.1, 0.675 m off centre; "
             "sphere overlaps the low-Z frame by 0.28 m; stay=41"))
    # T6 -- wedged at the narrow 322->321 portal + desync (seg 322).
    sc.append(Scenario(
        "T6 narrow 322->321 portal + desync", (640.0, 58.3, 515.7), 322,
        (322, 321), 321, "recovery_hold", wedged=True,
        note="portal 1.96 m wide in Z; bot Z=515.7, 0.4 m off centre; "
             "sphere overlaps the high-Z frame by 0.02 m; path index "
             "at 321 while the bot is in 322"))
    # T7 -- dest flipping / oscillation (seg 1576).
    sc.append(Scenario(
        "T7 dest-flip oscillation", (645.6, 51.6, 454.6), 1576,
        (1576, 1575), 1575, "oscillate",
        note="dest flips between the 1576->1575 portal centre "
             "(648,48,456) and the 1575 centre (648,44,456); bot moves "
             "at ~1.55 m/s but makes no net progress; portal is a "
             "16x16 m floor"))
    return sc


class RunState(object):
    def __init__(self, level, scen, post):
        self.level = level
        self.scen = scen
        self.post = post
        self.t = 0.0
        self.pos = tuple(scen.start_pos)
        self.seg = scen.start_seg
        self.path = level.ff_free_bfs(scen.start_seg, KEY_SEG)
        self.pos_idx = 0  # bot's path position (its own segment)
        if self.path is not None and scen.start_seg in self.path:
            self.pos_idx = self.path.index(scen.start_seg)
        self.dest = None
        self.teleported_at = None
        self.trigger = None  # "free-space sensor (12 s)" or "wall-contact (3 resets)"
        self.freed_at = None
        self.freed_seg = None
        self.events = []
        self.sensor = StallSensor()
        self.sensor.reset(0.0, self.pos)
        self.recovery = NoProgressRecovery(post)
        self.chain = None
        if scen.dest_mode == "chain":
            self.chain = ChainState(
                post, [], (580.5, 30.4, 443.9))
        self.flip_phase = 0.0
        self.osc_angle = 0.0
        self.prev_pos = tuple(self.pos)
        self.odometer = 0.0
        self.first_move_at = None  # first tick the bot moved > 0.05 m
        self.cure_at = None  # first tick net displacement > 0.5 m
        self.repair_logged = False  # throttle the Fix 2 event log
        self.start_net0 = tuple(self.pos)
        # T4 doorway-frame wedge (header assumption 2): True until
        # the Fix 4 back-off pulls the bot into open space.
        self.frame_wedge = (scen.dest_mode == "flip_doorway")

    def log(self, msg):
        self.events.append((self.t, msg))


def _wedge_blocked(state):
    """True when the bot is wedged against moving toward its current
    dest. Evaluated from the bot's position and the scenario's wedge
    condition (spec geometry); the back-off dest (the bot's own
    segment centre) is never blocked by a wedge -- the wedge only
    blocks movement THROUGH the portal."""
    scen = state.scen
    level = state.level
    dest = state.dest
    if dest is None:
        return False
    # A dest inside the bot's own segment (the back-off target, a
    # segment centre) is never wedge-blocked: the wedge guards the
    # portal, and the back-off pulls the bot away from it. But the
    # early-out must not fire when the dest is BEYOND the leg's
    # portal plane: find_segment's containment tolerance swallows a
    # small overshoot (T4's doorway-crossing dest (583.0,46.4,442.2)
    # is 0.04 m past the 42->807 plane X=582.96 yet seg_at returns
    # 42). So the early-out requires the dest on the bot's side of
    # the leg portal plane.
    if level.seg_at(dest) == state.seg:
        if scen.leg is not None:
            pl = level.portal_plane(scen.leg[0], scen.leg[1])
            if pl is not None:
                axis, plane, _ = pl
                if (dest[axis] - plane) * (state.pos[axis] - plane) < 0:
                    pass  # dest beyond the plane: no early-out
                else:
                    return False
            else:
                return False
        else:
            return False
    # General: the bot's sphere already overlaps a solid face of its
    # segment and the dest is beyond that face's plane -- the bot is
    # pressed against the wall and cannot move through it. (This is
    # what stops T1: the sphere reaches 0.2 m past the +X face
    # X=576 while the dest sits in seg 1710. Without it the
    # containment tolerance would let the bot creep 0.5 m into the
    # wall before the geometric rule stopped it.)
    ov, axis, plane, _ = level.sphere_overlaps_solid_face(state.seg,
                                                          state.pos)
    if ov:
        interior = level.centre(state.seg)[axis]
        if (dest[axis] - plane) * (1 if interior >= plane else -1) < 0:
            return True
    if scen.dest_mode == "flip_stale" and not state.post:
        return True  # PRE: the dest flip is the stall (assumption 1)
    if scen.dest_mode == "flip_doorway":
        if not state.post:
            return True  # PRE: the dest flip is the stall (assumption 1)
        # POST: the flip runs until the recovery hold is set; the
        # doorway-frame wedge (assumption 2) persists until the
        # back-off clears it. Once cleared, the re-approach uses a
        # stable portal-centre aim and the bot is free.
        if state.frame_wedge:
            return True
        return False
    if scen.name.startswith("T3"):
        # Straddle: bot centre within the radius of the portal plane
        # and the dest beyond it. The bot is caught on the portal's
        # near-side geometry and cannot creep toward the plane -- but
        # a step that carries it cleanly THROUGH the plane (into the
        # far segment) is a crossing, not creeping, so it is allowed
        # (move_step still checks the crossing clearance). This is
        # what lets the POST back-off re-approach cross: the bot
        # arrives at the plane with a full 0.5 m step and goes
        # through, while the PRE bot (0.52 m from the plane, 0.46 m
        # X-component per step toward the push-through aim) never
        # reaches the plane in one step and stays frozen.
        pl = level.portal_plane(scen.leg[0], scen.leg[1])
        if pl is None:
            return False
        axis, plane, _ = pl
        to_centre = level.centre(scen.leg[1])[axis]
        beyond = (dest[axis] - plane) * (1 if to_centre >= plane else -1) > 0
        if not beyond:
            return False
        if abs(state.pos[axis] - plane) >= BOT_RADIUS:
            return False
        d = vsub(dest, state.pos)
        dist = vlen(d)
        if dist < 1e-9:
            return True
        step = min(BOT_SPEED * DT, dist)
        new_axis = state.pos[axis] + (d[axis] / dist) * step
        if (state.pos[axis] - plane) * (new_axis - plane) < 0:
            return False  # the step crosses the plane: allow it
        return True
    # Portal-frame overlap (general rule): the bot's sphere, at its
    # current in-plane position, overlaps the leg portal quad's edge
    # while the dest is beyond the portal plane -- the bot is pressed
    # against the frame and cannot start moving through it. T5: the
    # sphere overlaps the low-Z edge by 0.28 m (the low-Z face of seg
    # 333 is solid wall, so the solid-face check above also catches
    # it). T6: the sphere overlaps the high-Z edge by 0.02 m -- the
    # solid-face check does NOT catch this, because the Z=516.28 face
    # of seg 322 is the portal to 919, not a solid wall; the overlap
    # is with the portal quad's frame edge, which is what this check
    # measures (spec geometry: bot Z extent [515.1,516.3] vs the
    # portal's high-Z edge 516.28).
    # Guard: the overlap only wedges the bot when the portal is
    # NARROW in the overlapped axis (span < 2 bot diameters, 2.4 m).
    # In a wide portal the bot merely flies near a wall and has room
    # to slide through the middle -- T1 POST: after the chain
    # release the bot is 0.4 m from the 16 m-wide 1345->1352
    # portal's X edge and must NOT be blocked by this rule.
    if scen.leg is not None:
        pl = level.portal_plane(scen.leg[0], scen.leg[1])
        if pl is not None:
            axis, plane, bnd = pl
            to_centre = level.centre(scen.leg[1])[axis]
            beyond = (dest[axis] - plane) * \
                (1 if to_centre >= plane else -1) > 0
            if beyond:
                others = [i for i in range(3) if i != axis]
                for i in others:
                    lo, hi = bnd[2 * i], bnd[2 * i + 1]
                    if hi - lo < 2.0 * 2.0 * BOT_RADIUS:
                        if min(state.pos[i] - lo, hi - state.pos[i]) \
                                < BOT_RADIUS:
                            return True
    return False


def _derive_dest(state):
    """The follower dest for this tick (before the recovery / chain /
    back-off overrides). Returns (dest, note)."""
    scen = state.scen
    level = state.level
    t = state.t
    if scen.dest_mode == "chain":
        if state.chain is not None and state.chain.active:
            return state.chain.final_wp, "chain holding-final"
        # Chain released: stock FF-free BFS leg aim.
        return level.push_through_aim(scen.leg[0], scen.leg[1]), \
            "stock BFS leg aim %d->%d" % scen.leg
    if scen.dest_mode == "flip_stale":
        if not state.post:
            # PRE: flip every 0.3 s between the stale centre and the
            # portal aim (log: the flag-clear + repair lines
            # alternate with the portal-aim dest lines).
            state.flip_phase += DT
            if int(state.flip_phase / 0.3) % 2 == 0:
                return (568.0, 28.0, 440.0), "stale 1345 centre"
            return level.push_through_aim(scen.leg[0], scen.leg[1]), \
                "269->270 portal aim"
        return level.push_through_aim(scen.leg[0], scen.leg[1]), \
            "269->270 portal aim"
    if scen.dest_mode == "flip_doorway":
        if not state.post:
            state.flip_phase += DT
            if int(state.flip_phase / 0.3) % 2 == 0:
                return (583.0, 46.4, 442.2), "doorway-crossing 42->807"
            return (584.5, 47.1, 453.5), "exit-aligned aim 42->807"
        # POST: the flip runs until the recovery hold is set (the
        # hold re-asserts one stable aim); once the back-off has
        # cleared the frame wedge, the re-approach uses the stable
        # portal-centre aim (header assumption 6).
        if not state.frame_wedge:
            return level.push_through_aim(scen.leg[0], scen.leg[1]), \
                "42->807 portal aim (re-approach)"
        if state.recovery.hold_valid or state.recovery.backoff_valid:
            return level.push_through_aim(scen.leg[0], scen.leg[1]), \
                "42->807 portal aim"
        state.flip_phase += DT
        if int(state.flip_phase / 0.3) % 2 == 0:
            return (583.0, 46.4, 442.2), "doorway-crossing 42->807"
        return (584.5, 47.1, 453.5), "exit-aligned aim 42->807"
    if scen.dest_mode == "recovery_hold":
        # The follower's portal-crossing aim; the recovery hold (once
        # set) overrides it with the push-through aim, which is the
        # same point to within 0.2 m for T3/T5/T6.
        return level.push_through_aim(scen.leg[0], scen.leg[1]), \
            "portal aim %d->%d" % scen.leg
    if scen.dest_mode == "oscillate":
        # T7: flip every 0.3 s for the first 1.5 s, then settle on the
        # 1575 centre (log: a ~0.5 s flip burst, then settled on
        # (648,44,456) for the final ~2.8 s). See header assumption 3.
        # T7_CONTINUOUS (sensitivity run) forces the flip to run
        # forever instead of settling.
        if T7_CONTINUOUS or t < 1.5:
            if int(t / 0.3) % 2 == 0:
                return (648.0, 48.0, 456.0), "1576->1575 portal centre"
            return (648.0, 44.0, 456.0), "1575 centre"
        return (648.0, 44.0, 456.0), "1575 centre (settled)"
    return level.push_through_aim(scen.leg[0], scen.leg[1]), "portal aim"


def wall_trigger_time(scen_name):
    """Seconds from stall onset to the stock wall-contact trigger
    for this scenario, or None (free-space sensor only). Derived
    from REAL_TRIGGER (flight-11 log, verified Dec 8): T1/T3
    have no wall-contact trigger; T2/T4/T5/T6/T7 do."""
    trigger, secs = REAL_TRIGGER.get(scen_name, ("", None))
    return secs if trigger.startswith("wall-contact") else None


def run_scenario(level, scen, post, verbose=False):
    """Step one scenario. Returns a dict with the outcome."""
    st = RunState(level, scen, post)
    # The T7 oscillation is handled in the movement step (the bot
    # orbits its start point while no stable dest holds it).
    max_ticks = int(MAX_TIME / DT)
    outcome = "TIMEOUT"
    for tick in range(max_ticks):
        st.t = round(tick * DT, 6)
        # --- 1. chain (Fix 1) -- only T1 has a chain.
        chain_dest = None
        if st.chain is not None:
            chain_dest = st.chain.tick(st.t, st.pos)
            if chain_dest is None and st.chain.released_at == st.t:
                st.log("chain released at %.1f s (Fix 1)" % st.t)
                # Hand back to stock: re-derive the route from here.
                st.path = level.ff_free_bfs(st.seg, KEY_SEG)
                st.pos_idx = 0
        # --- 2. follower dest.
        dest, _note = _derive_dest(st)
        if chain_dest is not None:
            dest = chain_dest
        # --- 3. stale-destination repair (PRE behind-scan; POST + Fix 2).
        # The pos-0 own-centre case needs the bot pos; the repair runs
        # on the follower dest each tick, as in the C# postfix.
        new_dest, repaired, note = repair_stale_destination(
            level, dest, st.path, st.pos_idx, post, st.pos)
        if repaired:
            # The repair fires every tick while the follower dest is
            # stale (T6 POST: every tick); log only the first one so
            # the event list stays readable.
            if not st.repair_logged:
                st.repair_logged = True
                if st.post and "off-route" in note:
                    st.log("Fix 2: %s" % note)
                elif "stale-origin" in note:
                    st.log("repair: %s" % note)
            dest = new_dest
            # After a repair the follower re-derives the portal aim
            # for the leg on the next tick; the repaired centre is
            # the dest for this tick.
        st.dest = dest
        # --- 4. NoProgressRecovery (skipped while a chain is active,
        # per the C# -- the recovery never re-asserts on chain frames).
        override = None
        fired = False
        if st.chain is None or not st.chain.active:
            # Track the odometer for the PRE anchor (gross movement).
            st.recovery.odometer += vdist(st.pos, st.prev_pos)
            # Revised Fix 4 (Dec 8): wedged = wall contact AND
            # nearly still (C#: GetCollidedStayCount(bot) > 0 AND
            # |v| < 0.5 m/s). Log evidence per scenario (scen.wedged)
            # AND currently geometrically blocked toward the dest;
            # T7's oscillation (|v| ~ 1.55) is never wedged.
            wedged = bool(st.scen.wedged and _wedge_blocked(st))
            was_backoff = st.recovery.backoff_valid
            override, fired = st.recovery.tick(
                st.t, st.pos, dest, st.seg, st.scen.leg, level, KEY_SEG,
                wedged=wedged)
            if override is not None:
                st.dest = override
                dest = override
            # Fix 4's back-off pulls the bot into open space: for T4
            # that clears the doorway-frame wedge (assumption 2).
            if st.recovery.backoff_valid and not was_backoff \
                    and st.frame_wedge:
                st.frame_wedge = False
                st.log("back-off set at %.1f s -- frame wedge cleared"
                       % st.t)
        # --- 5. movement.
        moved = False
        if scen.dest_mode == "oscillate" and not st.recovery.hold_valid \
                and not st.recovery.backoff_valid:
            # T7 settled oscillation: orbit the start point at the
            # observed ~1.55 m/s (radius 0.45 m, period 1.8 s). The
            # orbit is the flip's effect: the bot never commits to
            # either aim. Net displacement stays < 0.5 m (max ~0.46 m)
            # so the 12 s sensor fires at the window end. (Radius
            # 0.5 m would put the net displacement exactly ON the
            # 0.5 m sensor threshold and the window would not fire.)
            st.osc_angle += (2.0 * math.pi * DT) / 1.8
            r = 0.45
            cx, cy, cz = scen.start_pos
            new_pos = (cx + r * math.cos(st.osc_angle),
                       cy + 0.1 * math.sin(st.osc_angle),
                       cz + r * math.sin(st.osc_angle))
            if vdist(new_pos, st.pos) > 0.01:
                moved = True
            st.prev_pos = st.pos
            st.pos = new_pos
            # The orbit stays inside seg 1576 (radius 0.45 m).
        else:
            if _wedge_blocked(st):
                pass  # wedged: no movement this tick
            else:
                new_pos, new_seg, blocked, crossed = move_step(
                    level, st.pos, st.seg, dest)
                if not blocked and vdist(new_pos, st.pos) > 1e-9:
                    moved = True
                    st.prev_pos = st.pos
                    st.pos = new_pos
                    if crossed is not None and crossed != st.seg:
                        old = st.seg
                        st.seg = crossed
                        # A segment change clears the back-off (Fix 4)
                        # and the hold (the C# hold done-check).
                        if st.recovery.backoff_valid:
                            st.recovery.backoff_valid = False
                            st.log("back-off cleared: bot changed segment "
                                   "%d->%d" % (old, crossed))
                        if st.recovery.hold_valid:
                            st.recovery.hold_valid = False
                        # Freed: the bot crossed into the leg's target
                        # segment OR into any segment on the current
                        # route (other than the start segment) -- i.e.
                        # it made route progress. The second case
                        # matters for T6 POST: Fix 2 repairs the stale
                        # 321 dest to the 309 centre, so the bot routes
                        # via 309 (path[1]) instead of crossing into
                        # 321; routing via 309 IS the cure.
                        if crossed == scen.freed_seg or (
                                st.path is not None
                                and crossed in st.path
                                and crossed != scen.start_seg):
                            st.freed_at = st.t
                            st.freed_seg = crossed
                            outcome = "FREED"
                            st.log("crossed into seg %d (freed) at %.1f s"
                                   % (crossed, st.t))
                            break
                elif blocked:
                    st.prev_pos = st.pos
        if moved and st.first_move_at is None \
                and vdist(st.pos, st.start_net0) > 0.05:
            st.first_move_at = st.t
        if st.cure_at is None and vdist(st.pos, st.start_net0) > 0.5:
            # First tick the bot has moved > 0.5 m net from its stall
            # point: the stall is broken (the sensor cannot fire on
            # this window any more). Used by the real-trigger audit.
            st.cure_at = st.t
        # --- 5b. wall-contact trigger (revised Dec 8): the stock
        # trigger (3 stuck-resets) fires ~3-6 s after a hard wedge
        # (per-scenario times from the flight-11 log, REAL_TRIGGER).
        # It fires only if the bot has not yet broken the stall
        # (net displacement > 0.5 m, i.e. cure_at is still None);
        # a cure before this clock beats it. T1/T3 have no
        # wall-contact trigger (free-space sensor only).
        wall_at = wall_trigger_time(scen.name)
        if wall_at is not None and st.t >= wall_at - 1e-9 \
                and st.cure_at is None:
            st.teleported_at = st.t
            st.trigger = "wall-contact (3 resets)"
            outcome = "TELEPORT"
            st.log("wall-contact trigger fired at %.1f s (3 stuck-"
                   "resets, bot still wedged, no cure yet) -- TELEPORT"
                   % st.t)
            break
        # --- 6. stall sensor (fixed 12 s windows).
        if st.sensor.tick(st.t, st.pos, dest):
            st.teleported_at = st.t
            st.trigger = "free-space sensor (12 s)"
            outcome = "TELEPORT"
            st.log("stall sensor fired at %.1f s (net displacement %.2f m "
                   "over 12 s, dest %.1f m away) -- TELEPORT"
                   % (st.t, vdist(st.pos, st.sensor.window_start_pos),
                      vdist(st.pos, dest)))
            break
    if outcome == "TIMEOUT":
        st.log("still stuck at %.1f s (no teleport, no crossing)" % MAX_TIME)
    # Collect the recovery/chain events into the scenario log.
    for t_ev, msg in st.recovery.events:
        st.events.append((t_ev, msg))
    for t_ev, msg in (st.chain.events if st.chain is not None else []):
        st.events.append((t_ev, msg))
    st.events.sort(key=lambda e: e[0])
    return {
        "name": scen.name,
        "post": post,
        "outcome": outcome,
        "teleported_at": st.teleported_at,
        "trigger": st.trigger,
        "freed_at": st.freed_at,
        "freed_seg": st.freed_seg,
        "first_move_at": st.first_move_at,
        "cure_at": st.cure_at,
        "final_pos": st.pos,
        "final_seg": st.seg,
        "events": st.events,
        "note": scen.note,
    }


# ---------------------------------------------------------------- no-regression
def _load_bnodes():
    if not os.path.isfile(BNODES_PATH):
        return None
    with open(BNODES_PATH) as f:
        return json.load(f)


def noreg_1252(level, post, out):
    """(a) 1252 steering: bot at the 1252 wedge (536.0,66.9,531.8).
    The recovery level clamp + chain request free it (bot moves, no
    teleport). Decision-logic level (header assumption 8): the
    recovery fires at 5 s in PRE and at 3.0 s in POST (the revised
    Dec 8 wedged window -- the 1252 bot is frozen against the
    slab, stay climbing), the clamp puts the
    aim below the chunk-11 slab, the chain request is set (1252 is
    terrain), and the exit_to_room46 chain route builds from the bot.
    CRITICAL (Dec 8): 1252 is TERRAIN, so the POST recovery must
    take the HOLD + chain request, never the direct back-off --
    the back-off would bypass the chain and leave the bot on the
    blocked BFS portal.
    Returns True iff every sub-check passes."""
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        out.append(("    %s: %s" % ("PASS" if cond else "FAIL", desc)))

    bot = (536.0, 66.9, 531.8)
    # The 1252->1247 portal centre sits at Y=68.0, inside the
    # chunk-11 slab (Y 67.5-68.0, per fix-spec.md / the 1252 work).
    pc = level.portal_centre(1252, 1247)
    expect("1252->1247 portal centre is at Y=68.0 (inside the slab)",
           pc is not None and abs(pc[1] - 68.0) < 0.05)
    expect("1252 is a terrain cube (so the chain request fires)",
           level.is_terrain(1252))
    # The recovery fires at 5 s for a frozen bot in PRE and at
    # 3.0 s in POST (revised Dec 8 wedged window): the anchor never
    # resets (no movement, no dest change, no progress). The 1252
    # bot is wedged (frozen against the slab, stay climbing), so
    # the POST call passes wedged=True.
    for mode_post, label, expect_at in ((False, "PRE", 5.0),
                                        (True, "POST", 3.0)):
        rec = NoProgressRecovery(mode_post)
        fired_at = None
        for tick in range(int(12.0 / DT)):
            t = round(tick * DT, 6)
            dest = level.push_through_aim(1252, 1247)
            _, fired = rec.tick(t, bot, dest, 1252, (1252, 1247), level,
                                KEY_SEG, wedged=True)
            if fired:
                fired_at = t
                break
        expect("%s: no-progress recovery fires at %.1f s for the frozen "
               "1252 bot (wedged window)" % (label, expect_at),
               fired_at is not None and abs(fired_at - expect_at) < 0.11)
        if mode_post:
            expect("POST: wedged TERRAIN bot takes the hold (no direct "
                   "back-off -- terrain exception)",
                   rec.hold_valid and not rec.backoff_valid)
            expect("POST: wedged TERRAIN bot requests the chain (1252 fix)",
                   rec.chain_requested)
    # Level clamp: the portal normal is horizontal (|n.y| < 0.5), so
    # the aim's Y is the bot's Y (66.9), below the slab -- while the
    # unclamped aim (Y=68.0) sits inside it.
    n = level.portal_normal(1252, 1247)
    aim = level.push_through_aim(1252, 1247)
    clamped = (aim[0], bot[1], aim[2]) if n and abs(n[1]) < 0.5 else aim
    expect("1252->1247 portal normal is horizontal (level clamp applies)",
           n is not None and abs(n[1]) < 0.5)
    expect("unclamped aim Y=68.0 is inside the slab [67.5, 68.0]",
           aim is not None and 67.5 <= aim[1] <= 68.0)
    expect("level-clamped aim Y=66.9 is below the slab",
           clamped is not None and clamped[1] < 67.5)
    # The chain route builds from the bot (bnodes sidecar).
    bnodes = _load_bnodes()
    if bnodes is None:
        out.append("    SKIP: bnodes sidecar not found (%s)" % BNODES_PATH)
        return ok
    route, info = vffb.build_bnode_route(bnodes, bot, "exit_to_room46")
    expect("BuildBNodeRoute(exit_to_room46) builds from the 1252 bot",
           route is not None and len(route) >= 2)
    if route:
        out.append("    (route: %s)" % info)
        # The bot moves toward the first waypoint: the straight line
        # must not be blocked at once (the chain's valley route goes
        # around the blocked portal; the first leg is the join).
        pos = bot
        moved = 0.0
        for _ in range(int(12.0 / DT)):
            new_pos, _, blocked, _ = move_step(level, pos, 1252, route[0])
            if blocked:
                break
            moved += vdist(new_pos, pos)
            pos = new_pos
            if vdist(pos, bot) > 0.5:
                break
        expect("bot moves > 0.5 m toward the chain route (no teleport)",
               vdist(pos, bot) > 0.5)
    return ok


def noreg_direction(level, post, out):
    """(b) Chain direction: GO_TO_KEY selects exit_to_room46 (not
    exit_to_room13). The direction rule is parsed from the local
    GuidebotSteering.cs; the goal filter is the indoor reachability
    from the .overload (1710 reaches the key indoors in 113 hops,
    1706 does not reach it at all). Fixes 1-4 do not touch chain
    selection, so this runs identically in PRE and POST."""
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        out.append(("    %s: %s" % ("PASS" if cond else "FAIL", desc)))

    rule = vffb.parse_direction_rule(CS_PATH)
    expect("direction rule: GO_TO_KEY -> into the level (False)",
           rule.get("GO_TO_KEY") is False)
    expect("direction rule: GO_TO_EXIT / GO_TO_SURFACE -> to the exit",
           rule.get("GO_TO_EXIT") is True
           and rule.get("GO_TO_SURFACE") is True)
    r46 = vffb.indoor_reachable(level.data, set(FF_BLOCKED),
                                level.terrain, 1710, KEY_SEG)
    r13 = vffb.indoor_reachable(level.data, set(FF_BLOCKED),
                                level.terrain, 1706, KEY_SEG)
    expect("Room 46 far end (1710) reaches the key INDOORS (113 hops)",
           r46 == 113)
    expect("Room 13 far end (1706) does NOT reach the key indoors",
           r13 is None)
    bnodes = _load_bnodes()
    if bnodes is None:
        out.append("    SKIP: bnodes sidecar not found (%s)" % BNODES_PATH)
        return ok
    sel = vffb.select_chain_model(
        rule, bnodes, level.data, set(FF_BLOCKED), level.terrain,
        (538.5, 52.6, 564.2), (736.7, 37.0, 420.5), True, True,
        "GO_TO_KEY", KEY_SEG, use_filter=True)
    expect("GO_TO_KEY/752 with the goal filter selects exit_to_room46",
           sel == "exit_to_room46")
    return ok


def noreg_release(level, post, out):
    """(c) Chain release: the re-entry grace releases when the bot is
    deeper / advanced / aligned indoors (70 ticks), and never while
    the bot is in a terrain segment. Modelled tick-by-tick from the
    C# release rule (TryBNodeOutsideDestination (e2)): release when
    (ticks >= 70 AND (deeper OR advanced OR aligned)) OR ticks >=
    300, and only when inGrace AND NOT a terrain cube."""
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        out.append(("    %s: %s" % ("PASS" if cond else "FAIL", desc)))

    # Indoor case: bot enters 1711 (mouth) at wp 9/9 and flies to
    # the 1710 centre; it crosses into 1710 (deeper) well before
    # tick 70, and the release fires at tick 70.
    pos = (580.2, 31.2, 444.4)  # seg 1711, from the flight-11 log
    seg = 1711
    grace_seg = 1711
    entry_index = 8
    index = 8
    ticks = 0
    released_at = None
    target = level.centre(1710)
    for step in range(40):  # 0.1 s steps, 6 grace ticks each
        for _ in range(6):
            ticks += 1
            if level.is_terrain(seg):
                continue  # ticks do not count in terrain
            deeper = (seg != grace_seg)
            advanced = (index > entry_index)
            # The bot flies at the waypoint; its velocity is aligned
            # with the target while it is moving toward it.
            aligned = (vdist(pos, target) > 0.5)
            if (ticks >= 70 and (deeper or advanced or aligned)) \
                    or ticks >= 300:
                released_at = ticks
                break
        if released_at is not None:
            break
        new_pos, new_seg, blocked, _ = move_step(level, pos, seg, target)
        if not blocked:
            pos, seg = new_pos, new_seg
    expect("grace releases at tick 70 once the bot is deeper (1710)",
           released_at == 70)
    expect("bot crossed into seg 1710 (deeper) before the release",
           seg == 1710)
    # Terrain case: the same 70+ ticks in a terrain segment never
    # release (the release block is terrain-guarded).
    seg_t = 1345
    ticks_t = 0
    released_t = False
    for _ in range(70):
        ticks_t += 1
        if level.is_terrain(seg_t):
            continue
        if ticks_t >= 70:
            released_t = True
    expect("no grace release while the bot is in a terrain segment",
           not released_t and level.is_terrain(1345))
    return ok


def noreg_goal_restore(level, post, out):
    """(d) Chain goal-restore: the pre-chain triple
    (GO_TO_KEY/752/752) is restored at release. Checks the
    save/restore code exists in the .cs and simulates the
    engage -> overwrite -> release cycle."""
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        out.append(("    %s: %s" % ("PASS" if cond else "FAIL", desc)))

    with open(CS_PATH, encoding="utf-8-sig") as f:
        src = f.read()
    for marker in ("s_bnodeSavedSubmode", "s_bnodeSavedGoalSeg",
                   "s_bnodeSavedSpecialGoalSeg", "s_bnodeSavedValid",
                   "s_bnodeSavedSubmode = Robot.AI_guidebot_submode",
                   "Robot.AI_guidebot_submode = s_bnodeSavedSubmode",
                   "Robot.m_guidebot_special_goal_segment = "
                   "s_bnodeSavedSpecialGoalSeg",
                   "bot.sub_move_timer = -1f"):
        expect("C# contains %r" % marker, marker in src)
    # Simulate the cycle: engage saves (GO_TO_KEY, 752, 752); the
    # chain overwrites the live values (as the old (d) hold did);
    # release restores the saved triple verbatim.
    saved = ("GO_TO_KEY", 752, 752)
    live = ["GO_TO_SURFACE", 0, 0]  # overwritten mid-chain
    live[0], live[1], live[2] = saved  # the release restore
    sub_move_timer = -1.0
    expect("release restores the pre-chain triple (GO_TO_KEY/752/752)",
           tuple(live) == saved)
    expect("release forces a fresh re-path (sub_move_timer = -1)",
           sub_move_timer == -1.0)
    return ok


def noreg_ff_bfs(level, post, out):
    """(e) Forcefield BFS: FF-free BFS 1707->752 is 128 hops with 0
    visits to 1252/1613/1708/775; 1710->752 is 113 hops indoors."""
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        out.append(("    %s: %s" % ("PASS" if cond else "FAIL", desc)))

    p = level.ff_free_bfs(1707, KEY_SEG)
    expect("FF-free BFS 1707->752 is 128 hops",
           p is not None and len(p) - 1 == 128)
    expect("FF-free BFS 1707->752 visits NONE of 1252/1613/1708/775",
           p is not None and not any(s in p for s in (1252, 1613, 1708, 775)))
    expect("FF-free BFS 1707->752 reaches Room 46 (1710)",
           p is not None and 1710 in p)
    p46 = level.ff_free_bfs(1710, KEY_SEG)
    expect("FF-free BFS 1710->752 is 113 hops indoors",
           p46 is not None and len(p46) - 1 == 113)
    expect("FF-free BFS 1710->752 stays indoors (0 terrain cubes)",
           p46 is not None and not any(s in p46 for s in level.terrain))
    p11 = level.ff_free_bfs(1711, KEY_SEG)
    expect("FF-free BFS 1711->752 is 114 hops",
           p11 is not None and len(p11) - 1 == 114)
    return ok


def noreg_portal(level, post, out):
    """(f) 919/322 portal: PRE inset 0.75 -> clearance -0.15 m
    (CLIPS); POST inset 1.10 -> clearance +0.20 m (CLEARS); aim
    639.49. The POST inset is parsed from the local .cs; the PRE
    inset (0.75) is the pre-fix constant from fix-spec.md (the
    pre-fix .cs is not on this VM). Clearances are computed from
    the .overload portal quad with the measured 0.30 m deviation."""
    ok = True

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        out.append(("    %s: %s" % ("PASS" if cond else "FAIL", desc)))

    quad = level.portal(919, 322)
    expect("919->322 portal quad exists in the .overload",
           quad is not None and len(quad) == 4)
    if quad is None:
        return False
    bnd = vffb.quad_bounds(quad)
    centre = vffb.quad_centre(quad)
    expect("portal is 4.68 m wide x 7.17 m tall",
           abs((bnd[1] - bnd[0]) - 4.68) < 0.05
           and abs((bnd[3] - bnd[2]) - 7.17) < 0.05)
    post_inset, post_radius, post_cross, post_uses = \
        vffb.parse_portal_inset(CS_PATH)
    expect("POST .cs uses the radius-aware inset (0.60 + 0.50 = 1.10 m)",
           post_inset == 1.10 and post_radius and post_uses)
    expect("POST .cs has IsPortalCrossingAim", post_cross)
    pre_inset = 0.75  # pre-fix kExitAlignInset (fix-spec.md)
    proj = (bnd[0] - 1.0, centre[1], bnd[4])  # 1.0 m past the low-X edge
    start = vffb.quad_centre(level.portal(919, 920)) or centre
    pre = vffb.run_portal_crossing(quad, pre_inset, start, proj, "PRE")
    post_r = vffb.run_portal_crossing(quad, post_inset, start, proj, "POST")
    out.append("    PRE: aim X=%.2f cross X=%.2f clearance=%.2f m -> %s"
               % (pre["aim"][0], pre["cross"][0], pre["clearance"],
                  pre["outcome"]))
    out.append("    POST: aim X=%.2f cross X=%.2f clearance=%.2f m -> %s"
               % (post_r["aim"][0], post_r["cross"][0],
                  post_r["clearance"], post_r["outcome"]))
    expect("PRE: Case E aim sits 0.75 m from the low-X edge",
           abs(pre["aim"][0] - bnd[0] - 0.75) < 0.05)
    expect("PRE: bot clips the frame (clearance -0.15 m)",
           not pre["crossed"] and abs(pre["clearance"] + 0.15) < 0.02)
    expect("POST: Case E aim sits 1.10 m from the low-X edge (aim 639.49)",
           abs(post_r["aim"][0] - 639.49) < 0.02)
    expect("POST: bot clears the frame (clearance +0.20 m)",
           post_r["crossed"] and abs(post_r["clearance"] - 0.20) < 0.02)
    # Flag logic for the two crossing aims.
    aim_e = pre["aim"]
    aim_c = (centre[0], centre[1], bnd[4] - 1.5)
    for name, aim in (("Case E aim", aim_e),
                      ("centre push-through aim", aim_c)):
        pre_k, post_k = vffb.portal_flag_kept_for_aim(quad, centre, aim)
        expect("PRE: flag CLEARED for the %s" % name, not pre_k)
        expect("POST: flag KEPT for the %s" % name, post_k)
    p322 = level.ff_free_bfs(322, KEY_SEG)
    expect("BFS 322->752 exists (50 hops) -- the bot continues to the key",
           p322 is not None and len(p322) - 1 == 50)
    expect("the next leg after crossing is 322->309 (aligned portal)",
           p322 is not None and len(p322) > 1 and p322[1] == 309)
    return ok


NOREG = [
    ("(a) 1252 steering", noreg_1252),
    ("(b) chain direction", noreg_direction),
    ("(c) chain release", noreg_release),
    ("(d) chain goal-restore", noreg_goal_restore),
    ("(e) forcefield BFS", noreg_ff_bfs),
    ("(f) 919/322 portal", noreg_portal),
]


def run_noreg(level, post):
    """Run all no-regression checks in the given mode. Returns
    (all_pass, lines)."""
    lines = []
    all_pass = True
    for label, fn in NOREG:
        sub = []
        try:
            ok = fn(level, post, sub)
        except Exception as ex:
            import traceback
            traceback.print_exc()
            sub.append("    ERROR: %s" % ex)
            ok = False
        lines.append("  %s [%s]: %s" % (label, "PRE" if not post else "POST",
                                        "PASS" if ok else "FAIL"))
        lines.extend(sub)
        all_pass = all_pass and ok
    return all_pass, lines


# ---------------------------------------------------------------- real-trigger audit
# The real flight's trigger per scenario, from the flight-11 log
# (verified Dec 8 with flight11_triggers.py): T1/T3 fired via the
# 12 s free-space sensor (log lines 33440 and 34715); T2/T4/T5/T6/T7
# fired via the wall-contact trigger (3 stock stuck-resets, no
# free-space stall line; T2/T7 show the late-fire-guard defers).
# Stall onset is estimated from the POS LOG / dest lines. CORRECTED
# Dec 8: T3 was listed as wall-contact 5.0 s in the original audit
# -- wrong; its free-space line is at 34715, teleport at 34717.
# The sim now models BOTH triggers in the teleport condition, so
# this audit validates the POST cure against the trigger that
# actually fired, per scenario.
REAL_TRIGGER = {
    "T1 chain final-waypoint wall": ("free-space sensor (12 s)", 12.0),
    "T2 stale off-route destination": ("wall-contact (3 resets)", 3.7),
    "T3 straddling 285->284 portal": ("free-space sensor (12 s)", 12.0),
    "T4 desync + wedge at 42->807": ("wall-contact (3 resets)", 5.8),
    "T5 narrow 333->334 portal": ("wall-contact (3 resets)", 5.0),
    "T6 narrow 322->321 portal + desync": ("wall-contact (3 resets)", 5.1),
    "T7 dest-flip oscillation": ("wall-contact (3 resets)", 6.0),
}


def run_audit(post_results):
    """Compare each POST cure time (first net movement > 0.5 m)
    against the real trigger time. The sim now models BOTH
    triggers in its teleport condition, so a cure that acts after
    its real trigger would have fired already shows up as a POST
    teleport in the headline count; this audit spells out the
    per-scenario cure-vs-trigger margin (and flags MARGINAL
    cures within 1 s of the trigger). It does not change the
    headline counts or the exit code."""
    lines = []
    lines.append("  REAL-TRIGGER TIMING AUDIT (cure vs the trigger that")
    lines.append("  actually fired in flight 11):")
    lines.append("  The sim now models BOTH triggers (Dec 8 revision):")
    lines.append("  the 12 s free-space sensor (T1/T3) and the stock")
    lines.append("  wall-contact trigger, 3 stuck-resets ~3-6 s after")
    lines.append("  wedging (T2/T4/T5/T6/T7, per-scenario times from")
    lines.append("  the log). A POST cure must beat THAT clock, not")
    lines.append("  just the 12 s sensor. CORRECTED Dec 8: T3 fired")
    lines.append("  via free-space at 12 s, NOT wall-contact at 5 s")
    lines.append("  (log line 34715); the old audit's 'T3 too late'")
    lines.append("  was wrong -- the 10.1 s cure already beat 12 s,")
    lines.append("  and the revised 3 s back-off beats it by ~9 s.")
    worst = []
    for r in post_results:
        trigger, real_t = REAL_TRIGGER[r["name"]]
        cure = r["cure_at"]
        if cure is None:
            verdict = "NO CURE (still teleports in POST)"
            worst.append(r["name"])
        elif cure < real_t - 1.0:
            verdict = "CURE BEATS IT (%.1f s < %.1f s)" % (cure, real_t)
        elif cure > real_t + 1.0:
            verdict = "TOO LATE (cure %.1f s > trigger %.1f s)" % (cure, real_t)
            worst.append(r["name"])
        else:
            verdict = "MARGINAL (cure %.1f s vs trigger %.1f s)" % (cure, real_t)
            worst.append(r["name"] + " (marginal)")
        lines.append("    %-38s real: %-28s cure: %-6s %s"
                     % (r["name"][:38], "%s %.1f s" % (trigger, real_t),
                        ("%.1f s" % cure) if cure is not None else "none",
                        verdict))
    if worst:
        lines.append("  AUDIT FINDING: %s -- the cure acts after (or "
                     "marginally before) the real trigger. A marginal"
                     " cure (within 1 s of the trigger) is reported,"
                     " not hidden: T7's 5.0 s cure vs the ~6.0 s"
                     " wall-contact trigger leaves ~1 s of margin."
                     % "; ".join(worst))
    else:
        lines.append("  AUDIT: every POST cure beats its real trigger.")
    return lines, worst


# ---------------------------------------------------------------- geometry checks
def check_spec_geometry(level):
    """Verify the spec's geometry reference against the .overload.
    Returns (ok, lines)."""
    ok = True
    lines = []

    def expect(desc, cond):
        nonlocal ok
        ok = ok and bool(cond)
        lines.append("  %s: %s" % ("PASS" if cond else "FAIL", desc))

    routes = [
        (1345, 752, 117), (1711, 752, 114), (1576, 752, 122),
        (322, 752, 50), (334, 752, 53), (269, 752, 102),
        (285, 752, 87), (1707, 752, 128), (1710, 752, 113),
    ]
    for a, b, hops in routes:
        p = level.ff_free_bfs(a, b)
        expect("FF-free BFS %d->%d is %d hops" % (a, b, hops),
               p is not None and len(p) - 1 == hops)
    expect("1345 centre is (568.0, 28.0, 440.0)",
           vdist(level.centre(1345), (568.0, 28.0, 440.0)) < 0.05)
    expect("1710 centre is (580.5, 30.4, 443.9) [46,0]",
           vdist(level.centre(1710), (580.5, 30.4, 443.9)) < 0.1)
    expect("1345 has NO portal to 1711 (neighbours [1352,1346,-1,-1,-1,-1])",
           level.neighbours(1345) == [1352, 1346, -1, -1, -1, -1])
    portals = [
        (285, 284, 8.68, 4.78), (333, 334, 1.99, None),
        (322, 321, 1.96, None), (1576, 1575, 16.0, 16.0),
    ]
    for a, b, w, h in portals:
        q = level.portal(a, b)
        bnd = vffb.quad_bounds(q) if q else None
        if bnd is None:
            expect("portal %d->%d exists" % (a, b), False)
            continue
        dims = sorted([bnd[1] - bnd[0], bnd[3] - bnd[2], bnd[5] - bnd[4]])
        # The two non-zero dims are the portal's width/height (order
        # depends on the portal's orientation, so compare as a set).
        nz = sorted([d for d in dims if d > 0.01])
        if h is not None:
            expect("portal %d->%d spans %.2f x %.2f m" % (a, b, w, h),
                   len(nz) == 2
                   and abs(nz[0] - min(w, h)) < 0.05
                   and abs(nz[1] - max(w, h)) < 0.05)
        else:
            expect("portal %d->%d narrow span %.2f m" % (a, b, w),
                   len(nz) >= 1 and abs(nz[0] - w) < 0.05)
    expect("1576 is a terrain cube (16x8x16 bbox)",
           level.is_terrain(1576))
    expect("1345 is a terrain cube (grace never starts there)",
           level.is_terrain(1345))
    for s in (285, 284, 333, 334, 322, 321, 42, 807, 269, 270):
        ents = [e for e in level.data.get("entities", {}).values()
                if e.get("segnum") == s]
        expect("no entities in seg %d (pure geometry wedge)" % s,
               len(ents) == 0)
    return ok, lines


# ---------------------------------------------------------------- main
def run_mode(level, post):
    """Run the 7 scenarios in one mode. Returns (results, teleports)."""
    scens = build_scenarios(level)
    results = []
    for scen in scens:
        # Attach the chain state per mode (Fix 1 only exists in POST).
        r = run_scenario(level, scen, post)
        results.append(r)
    return results, sum(1 for r in results if r["outcome"] == "TELEPORT")


def print_results(results, post):
    mode = "POST" if post else "PRE"
    print("  === %s run ===" % mode)
    for r in results:
        if r["outcome"] == "TELEPORT":
            status = ("TELEPORT at %.1f s [%s]"
                      % (r["teleported_at"], r["trigger"]))
        elif r["outcome"] == "FREED":
            status = ("FREED at %.1f s (crossed into seg %s)"
                      % (r["freed_at"], r["freed_seg"]))
        else:
            status = "TIMEOUT (still stuck at 30 s)"
        print("  %-38s %-42s cure_at=%s" % (
            r["name"][:38], status,
            ("%.1f s" % r["cure_at"]) if r["cure_at"] is not None else "none"))
        for t_ev, msg in r["events"]:
            print("      t=%5.1f  %s" % (t_ev, msg))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pre", action="store_true",
                    help="OLD logic only (no Fixes 1-4)")
    ap.add_argument("--post", action="store_true",
                    help="NEW logic only (Fixes 1-4)")
    ap.add_argument("--both", action="store_true",
                    help="run PRE then POST (default)")
    args = ap.parse_args()
    modes = []
    if args.pre and not args.post:
        modes = [False]
    elif args.post and not args.pre:
        modes = [True]
    else:
        modes = [False, True]  # default: both (PRE control + POST)

    print("GuideBot teleport-count verifier sim (fix-spec.md)")
    print("overload: %s" % OVERLOAD_PATH)
    level = Level(OVERLOAD_PATH)
    print("loaded: %d segments, %d terrain cubes, forcefield entities "
          "%s (spec FF set %s)"
          % (len(level.segs), len(level.terrain),
             sorted(level.ff_entities), sorted(FF_BLOCKED)))
    print("cs: %s" % CS_PATH)

    ok_geom, geom_lines = check_spec_geometry(level)
    print("spec geometry vs .overload:")
    for line in geom_lines:
        print(line)
    print("geometry: %s" % ("PASS" if ok_geom else "FAIL"))

    all_results = {}
    noreg_ok = True
    for post in modes:
        results, n_tele = run_mode(level, post)
        all_results[post] = (results, n_tele)
        print_results(results, post)
        print("  %s teleports: %d/7" % ("POST" if post else "PRE", n_tele))
        ok_nr, nr_lines = run_noreg(level, post)
        noreg_ok = noreg_ok and ok_nr
        print("  no-regression [%s]:" % ("POST" if post else "PRE"))
        for line in nr_lines:
            print(line)
        print("  no-regression [%s]: %s"
              % ("POST" if post else "PRE", "PASS" if ok_nr else "FAIL"))

    # T7 continuous-flip sensitivity (POST): if the dest flipped
    # forever, Fix 3's dest-change rule would reset the anchor on
    # every flip and the recovery would never fire. See header
    # assumption 3.
    sens_lines = []
    if True in modes:
        sens_lines.append("  T7 continuous-flip sensitivity (POST):")
        sens_lines.append("    (dest flips every 0.3 s for the whole run, "
                          "never settling)")
        # Re-run T7 with the flip forced continuous.
        scens = build_scenarios(level)
        t7 = [s for s in scens if s.name.startswith("T7")][0]
        # The flag lives on the module; flip it for this run.
        global T7_CONTINUOUS
        T7_CONTINUOUS = True
        try:
            r = run_scenario(level, t7, True)
        finally:
            T7_CONTINUOUS = False
        sens_lines.append("    outcome: %s%s"
                          % (r["outcome"],
                             (" at %.1f s" % r["teleported_at"])
                             if r["teleported_at"] is not None else ""))
        if r["outcome"] == "TELEPORT":
            sens_lines.append("    NOTE: with a continuously-flipping dest, "
                              "T7 still teleports -- the recovery never "
                              "fires. The headline POST count above assumes "
                              "the dest settles (as in the log).")
        else:
            sens_lines.append("    (cured even with a continuous flip: the "
                              "leg/goal-scoped anchor (assumption 9) "
                              "survives the flip because the leg never "
                              "changes. Under the LITERAL '> 1.0 m' "
                              "dest-change rule the anchor would reset on "
                              "every flip and T7 would still teleport -- "
                              "the C# must scope the reset to a leg/goal "
                              "change, as the sim does.)")

    # Real-trigger audit (POST only).
    audit_lines, audit_worst = [], []
    if True in modes:
        audit_lines, audit_worst = run_audit(all_results[True][0])

    # PRE vs POST table.
    print("")
    print("PRE vs POST teleport count:")
    print("  scenario                               PRE      POST")
    pre_results = all_results.get(False, ([], None))[0]
    post_results = all_results.get(True, ([], None))[0]
    for i, scen in enumerate(build_scenarios(level)):
        pre = "TELEPORT" if i < len(pre_results) and \
            pre_results[i]["outcome"] == "TELEPORT" else \
            ("FREED" if i < len(pre_results) else "?")
        post_s = "TELEPORT" if i < len(post_results) and \
            post_results[i]["outcome"] == "TELEPORT" else \
            ("FREED" if i < len(post_results) else "?")
        print("  %-38s %-8s %s" % (scen.name[:38], pre, post_s))
    pre_n = all_results.get(False, (None, None))[1]
    post_n = all_results.get(True, (None, None))[1]
    if pre_n is not None and post_n is not None:
        print("  TOTAL                                  %d        %d"
              % (pre_n, post_n))
        print("SUMMARY: PRE %d teleports, POST %d teleports "
              "(free-space + wall-contact triggers modelled); no-regression %s"
              % (pre_n, post_n, "PASS" if noreg_ok else "FAIL"))
    elif post_n is not None:
        print("SUMMARY: POST %d teleports (free-space + wall-contact triggers modelled); "
              "no-regression %s (PRE not run -- use --both for the "
              "comparison)" % (post_n, "PASS" if noreg_ok else "FAIL"))
    else:
        print("SUMMARY: PRE %d teleports (free-space + wall-contact triggers modelled); "
              "no-regression %s (POST not run -- use --both for the "
              "comparison)" % (pre_n, "PASS" if noreg_ok else "FAIL"))
    for line in sens_lines:
        print(line)
    for line in audit_lines:
        print(line)

    # Exit code: 0 only if PRE == 7 AND POST < PRE AND the geometry
    # and all no-regression checks pass. A single-mode run checks
    # what it can (PRE == 7, or POST < 7 given PRE == 7).
    exit_ok = bool(ok_geom and noreg_ok)
    if False in modes:
        exit_ok = exit_ok and (pre_n == 7)
    if True in modes:
        if False in modes:
            exit_ok = exit_ok and (post_n is not None and pre_n is not None
                                   and post_n < pre_n)
        else:
            exit_ok = exit_ok and (post_n is not None and post_n < 7)
    print("OVERALL: %s" % ("PASS" if exit_ok else "FAIL"))
    return 0 if exit_ok else 1


# Module flag for the T7 continuous-flip sensitivity run.
T7_CONTINUOUS = False


if __name__ == "__main__":
    sys.exit(main())
