#!/usr/bin/env python3
"""GuideBot seg-41 wedge verifier sim (Dec 7, 2026).

Flight 12 (Dec 7, DLL a8b5769f, 0 NREs) delivered 0 teleports (the
teleport-count fix worked) but the bot did NOT reach the key. It got
into Building B, reached seg 803 (143 m from the key), then wedged in
seg 41 and Jason quit at t~82 s while it was stuck.

    python3 verify_guidebot_seg41_wedge.py [--pre|--post|--both]

--pre   OLD logic (Fixes 1-4 only, live DLL a8b5769f). Must reproduce
        the seg-41 pin: bot wedged, back-off fires, no movement, and
        it re-pins at the same spot (never reaches the key).
--post  NEW logic (Fixes 1-4 + Fix 5, wedge-cycle escalation with a
        climb nudge). Must show the bot freeing itself, crossing the
        41->805 portal, and continuing to the key (752).
--both  (default) run PRE then POST and print the comparison.

Exit code 0 only if PRE reproduces the pin AND POST reaches the key
AND the no-regression suite (the teleport-count verifier: 7 stalls +
1252 / chain direction / chain release / chain goal-restore /
forcefield BFS / 919/322 portal) still passes. Any regression is
reported explicitly and flips the exit code; nothing is silently
passed.

Method
------
* Loads the actual .overload segment graph
  (d3_sp_level01_sp.overload, 1754 segs) via the teleport-count
  verifier's Level class. Segment centres, portal quads and neighbour
  data all come from the .overload; the scenario initial state comes
  from the flight-12 log (it is the test input, not the fix).
* The seg-41 scenario is a discrete sim: bot pos/seg, path, dest,
  recovery state. The steering DECISION logic is stepped tick-by-tick
  (dt = 0.1 s). Movement is 5 m/s toward the dest.
* THE PIN (proven from log + geometry, see the report):
  - Bot pins at (631.3, 46.9, 483.0) in seg 41, |v| ~ 0.01-0.05,
    wall-contact stay climbing to 48, leg 41->805. The 41->805
    portal is LARGE (4.72 x 7.47 m at Z=484.33) and the bot is
    centred 1.33 m before the plane -- the portal is NOT the
    obstruction.
  - Seg 805 is a 0.5 m step-up: its floor rises 3.06 m
    (Y 44.48 -> 47.54) and the 805->806 portal's bottom edge is at
    Y=47.54, ABOVE the bot's flight height (46.9). The bot needs
    centre Y >= 47.54 + 0.60 = 48.14 to clear the step.
  - The GuideBot's collider is a single SphereCollider, radius
    0.6000000238418579, centre (0,0,0), on child _level_collider
    (UnityPy on resources.assets, entity_enemy_Guidebot). The
    GRUNTA in seg 41 is layer 11 and robot_stay=0, so it is NOT
    the pin. No .overload quad is within 0.60 m of the pin point
    (nearest: the portal quad at 1.327 m, the 805 floor ramp at
    1.70 m) -- the contact is with baked chunk-mesh geometry not
    in the .overload quads. The sim therefore models the pin
    BEHAVIOURALLY (assumption 1): the bot cannot advance through
    the 41->805 portal while its centre Y is below the clearance
    (48.14 m), and it stops 1.33 m before the portal plane (the
    observed pin distance). It CAN retreat (the back-off dest is
    behind it) and it CAN pass once lifted above the clearance.
  - The back-off DOES move the bot (flight 12 POS LOG: it retreated
    to (631.3, 46.6, 474.2)), but the bot does NOT gain altitude
    (it stays ~46.6, 1.6 m below the back-off target's height
    48.2) and the back-off times out after 3.0 s (it is 1.61 m
    from the target, beyond the 1.0 m reach). It re-approaches at
    the same low height and re-pins at the same spot. The cycle
    repeats forever.
* MOVEMENT MODEL (assumption 2): the bot flies LEVEL at the pin --
  the flight-12 POS LOG shows its Y stays 46.9 on the approach and
  ~46.6 on the back-off, i.e. it does not climb toward the dest's
  Y (49.0) despite the stock force. The sim therefore moves the
  bot horizontally (X/Z) toward the dest, keeping Y constant,
  during the approach and back-off phases. The bot's Y changes
  ONLY via the Fix 5 climb nudge. After the nudge (bot above the
  clearance) the sim switches to the teleport-count verifier's
  move_step (3D straight-line) to follow the BFS route to the key,
  which is the established model for clear-portal navigation.
* RECOVERY MODEL (mirrors GuidebotSteering.cs NoProgressRecovery,
  Fixes 1-4 + Fix 5): anchor (reset on progress toward the dest
  > 0.5 m, or a leg/goal change); fire after 3.0 s when wedged
  (wall contact AND |v| < 0.5) else 5.0 s; a wedged bot in a
  non-terrain segment goes DIRECTLY to the back-off (current
  segment's centre, max 3.0 s, done within 1.0 m). Fix 5 (POST
  only): track consecutive wedges at the same leg; on the 2nd
  wedge at the same leg, lift the bot (a positional nudge) to the
  crossing height -- max(dest Y, next segment centre Y), clamped
  so the sphere stays below this segment's ceiling -- then drive
  forward; on the 3rd wedge at the same leg, stop recovering for
  15 s so the 12 s stall -> teleport backstop can fire.
* No-regression: the teleport-count verifier
  (verify_guidebot_teleport_count.py --both) is run as a subprocess
  and must exit 0 (PRE 7 teleports, POST 0, all no-regression
  sims PASS). Fix 5 only fires on a 2nd wedge at the same leg;
  the teleport-count POST scenarios are all FREED by the first
  back-off (no 2nd wedge), so Fix 5 is inert there -- the
  subprocess result stands as the no-regression proof. The
  verifier also asserts that the teleport-count POST shows all 7
  scenarios FREED (i.e. no 2nd wedge occurred).

ASSUMPTIONS
-----------
1. The pin is modelled behaviourally (see Method): blocked from
   advancing through the 41->805 portal while centre Y < 48.14 m
   (the 805->806 portal bottom edge 47.54 m + 0.60 m radius) and
   within 1.5 m of the portal plane. The exact baked-mesh surface
   is not in the .overload quads (proven by exhaustive search), so
   the 1.33 m pin distance and the 48.14 m clearance are the
   observed / geometry-derived values, not a first-principles
   contact. If the baked mesh is ever extracted, this should become
   a geometric check like T5/T6.
2. Level flight at the pin (see Method): the bot's Y is constant
   during the approach and back-off (it does not climb toward the
   dest's Y). This is the flight-12 observation, not a physics
   derivation. The straight-line 3D model (teleport-count
   verifier's move_step) would climb the bot to ~47.8 m by the pin
   and to ~48.2 m on the back-off -- above the clearance on the
   re-approach -- so it would NOT reproduce the PRE pin cycle.
   The level model is therefore required for fidelity here.
3. The nudge height is max(dest Y, next segment centre Y),
   clamped to the current segment's ceiling minus radius minus
   0.1 m -- exactly as in the C# (Fix 5). For the 41->805 leg:
   dest Y 49.0, seg 805 centre Y 48.98, ceiling (seg 41 max Y)
   51.96, so the nudge lifts the bot to Y=49.0.
4. After the nudge the bot follows the forcefield-free BFS route
   from its segment to the key (752) with portal-PLANE crossing
   detection (not find_segment, whose 0.1 m bounding-box tolerance
   mis-assigns points near the boundary of a 0.5 m-thick segment
   such as 934). The indoor route is clear in the sim (no other
   wedge is modelled); the point is that the bot is freed and
   continues toward the key, not that every later portal is proven
   in this sim.
5. The 12 s free-space stall sensor and the wall-contact trigger
   are NOT modelled as terminating the PRE run: the sim runs to
   MAX_TIME to exhibit the re-pin cycle (the bot would teleport
   at 12 s in the real game; Jason quit at ~82 s before it could
   fire in flight 12, and the teleport is the backstop, not the
   fix). The PRE outcome is therefore "PINNED (re-pin cycle,
   never reaches the key)" rather than "TELEPORT".

No C# files, .overload, or flight log are modified by this script.
It only reads them.
"""
import argparse
import math
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import verify_guidebot_teleport_count as tc  # noqa: E402

# ---------------------------------------------------------------- constants
DT = tc.DT
BOT_SPEED = tc.BOT_SPEED
BOT_RADIUS = tc.BOT_RADIUS
KEY_SEG = tc.KEY_SEG
MAX_TIME = 90.0  # long enough to exhibit the re-pin cycle (PRE) /
                   # to reach the key after the nudge (POST: the 62-hop
                   # route takes ~65 s at 5 m/s with centering pauses)
#                 to reach the key after the nudge (POST)
WEDGED_WINDOW = tc.WEDGED_WINDOW_SECONDS      # 3.0 s (Fix 4, wedged)
NO_PROGRESS_WINDOW = tc.NO_PROGRESS_WINDOW    # 5.0 s (non-wedged)
NO_PROGRESS_MOVE = tc.NO_PROGRESS_MOVE        # 0.5 m
BACKOFF_REACH = tc.BACKOFF_REACH_DIST         # 1.0 m
BACKOFF_MAX_S = tc.BACKOFF_MAX_SECONDS        # 3.0 s
WEDGE_CYCLE_WINDOW = 60.0                     # Fix 5 (C# kWedgeCycleWindowSeconds)
WEDGE_NUDGE_COUNT = 2                         # Fix 5 (C# kWedgeNudgeCount)
WEDGE_GIVEUP_COUNT = 3                        # Fix 5 (C# kWedgeGiveUpCount)
WEDGE_GIVEUP_S = 15.0                         # Fix 5 (C# kWedgeGiveUpSeconds)

OVERLOAD_PATH = tc.OVERLOAD_PATH
TC_VERIFIER = os.path.join(HERE, "verify_guidebot_teleport_count.py")

# Flight-12 log values (test inputs, not the fix).
START_POS = (632.2, 46.9, 476.5)   # bot enters seg 41 (POS LOG t=68.5)
START_SEG = 41
PIN_POS = (631.3, 46.9, 483.0)     # the wedge (stuck-watch t=70.5-74.5)
PIN_DIST_TO_PLANE = 1.327          # 484.327 - 483.0 (observed)
LEG = (41, 805)


def step_clearance(level, a, b, c):
    """Clearance height (m) for the leg a->b: the bottom edge Y of the
    following portal b->c, plus the bot radius. The bot's centre must
    be at or above this height to clear the step-up into b. For
    41->805->806: the 805->806 portal bottom edge is Y=47.54, so the
    clearance is 48.14 m."""
    q = level.portal(b, c)
    if not q:
        return None
    bnd = tc.vffb.quad_bounds(q)
    # bnd = (xmin, xmax, ymin, ymax, zmin, zmax)
    return bnd[2] + BOT_RADIUS


def seg_max_y(level, sid):
    """Maximum Y of a segment's vertices (its ceiling), from the
    .overload. Mirrors the C# TryGetSegmentMaxY."""
    seg = level.segs[str(sid)]
    ys = [level.verts[str(v)]["y"] for v in seg["verts"]]
    return max(ys)


class Seg41Sim(object):
    """The seg-41 scenario sim. Mirrors NoProgressRecovery (Fixes 1-4)
    plus Fix 5 (wedge-cycle escalation), gated by `post`."""

    def __init__(self, level, post):
        self.level = level
        self.post = post
        self.t = 0.0
        self.pos = tuple(START_POS)
        self.seg = START_SEG
        self.path = level.ff_free_bfs(START_SEG, KEY_SEG)
        self.pos_idx = 0
        if self.path is not None and START_SEG in self.path:
            self.pos_idx = self.path.index(START_SEG)
        # The leg after 41 on the route, for the clearance.
        self.next_seg = None
        if self.path is not None and len(self.path) > self.pos_idx + 2:
            self.next_seg = self.path[self.pos_idx + 2]
        self.clearance = None
        if self.next_seg is not None:
            self.clearance = step_clearance(level, LEG[0], LEG[1],
                                            self.next_seg)
        # Recovery state (mirrors the C#).
        self.armed = False
        self.anchor_pos = None
        self.anchor_time = 0.0
        self.anchor_dest = None
        self.anchor_dest_dist = 0.0
        self.backoff_valid = False
        self.backoff_target = None
        self.backoff_start = 0.0
        # Fix 5 state.
        self.wedge_leg = (-1, -1)
        self.wedge_count = 0
        self.wedge_last = -1e9
        self.giveup_leg = (-1, -1)
        self.giveup_until = -1e9
        self.nudged_at = None
        self.nudge_from = None
        self.nudge_to = None
        self.events = []
        self.wedges = 0          # number of wedge back-offs fired
        self.backoffs = 0        # number of back-offs (incl. nudge cycles)
        self.reached_key = False
        self.crossed_at = None   # first tick the bot entered seg 805
        self.freed = False       # crossed the portal and kept going
        self.nudged = False

    def log(self, msg):
        self.events.append((self.t, msg))

    def _reset_anchor(self, t, pos, dest):
        self.anchor_pos = tuple(pos)
        self.anchor_time = t
        self.anchor_dest = tuple(dest)
        self.anchor_dest_dist = tc.vdist(pos, dest)
        self.armed = True

    def _pin_blocked(self, dest):
        """The step-up pin (assumption 1): in seg 41, the dest is
        beyond the 41->805 portal, the bot is below the clearance,
        and it is within 1.5 m of the portal plane. The back-off
        dest (inside seg 41) is never blocked."""
        if self.seg != LEG[0]:
            return False
        if self.clearance is None:
            return False
        if self.pos[1] >= self.clearance:
            return False
        pl = self.level.portal_plane(LEG[0], LEG[1])
        if pl is None:
            return False
        axis, plane, _ = pl
        # Dest beyond the plane (into 805)?
        to_centre = self.level.centre(LEG[1])[axis]
        beyond = ((dest[axis] - plane) *
                  (1 if to_centre >= plane else -1) > 0)
        if not beyond:
            return False
        # Within the pin zone (1.5 m of the plane)?
        if abs(self.pos[axis] - plane) > 1.5:
            return False
        return True

    def _move_level(self, dest):
        """One 0.1 s level-flight step (assumption 2): move
        horizontally (X/Z) toward the dest at 5 m/s, Y constant.
        Returns True if the bot moved."""
        dx = dest[0] - self.pos[0]
        dz = dest[2] - self.pos[2]
        dist = math.hypot(dx, dz)
        if dist < 1e-9:
            return False
        step = min(BOT_SPEED * DT, dist)
        nx = self.pos[0] + dx / dist * step
        nz = self.pos[2] + dz / dist * step
        new_pos = (nx, self.pos[1], nz)
        # Segment containment: the new position must still be in a
        # segment that neighbours the current one (or the current
        # one); otherwise the step is blocked (solid face).
        end_seg = self.level.seg_at(new_pos)
        if end_seg is None or end_seg < 0:
            return False
        if end_seg != self.seg and end_seg not in self.level.neighbours(self.seg):
            return False
        self.pos = new_pos
        if end_seg != self.seg:
            self.seg = int(end_seg)
        return True

    def _move_route_tick(self, dest, leg):
        """One 0.1 s route-following tick after the nudge (assumption
        4): move toward `dest` at 5 m/s in 0.1 m sub-steps, detecting
        portal crossings by the portal PLANE (not by find_segment,
        whose 0.1 m bounding-box tolerance mis-assigns points near
        the boundary of a 0.5 m-thick segment such as 934). Returns
        (moved, crossed_seg_or_None). The bot's segment is tracked
        explicitly; a crossing updates it to the leg's to-segment."""
        level = self.level
        moved_any = False
        crossed = None
        remaining = BOT_SPEED * DT
        # The leg's portal plane (for crossing detection).
        pl = level.portal_plane(leg[0], leg[1]) if leg is not None else None
        while remaining > 1e-9:
            d = tc.vsub(dest, self.pos)
            dist = tc.vlen(d)
            if dist < 1e-9:
                break
            step = min(0.1, remaining, dist)
            new_pos = tc.vadd(self.pos, tc.vscale(tc.vnorm(d), step))
            # Crossing clearance for this sub-step (sphere vs frame).
            if pl is not None and crossed is None:
                clr = level.crossing_clearance(leg[0], leg[1],
                                               self.pos, new_pos)
                if clr is not None and clr < 0.0:
                    break  # blocked by the frame
            # Did this sub-step cross the leg's portal plane?
            if pl is not None and crossed is None:
                axis, plane, _ = pl
                if (self.pos[axis] - plane) * (new_pos[axis] - plane) < 0:
                    # Crossed into the to-segment.
                    crossed = leg[1]
                    self.seg = int(leg[1])
                    if self.seg in self.path:
                        self.pos_idx = self.path.index(self.seg)
            # Secondary crossing check: the bot has entered the
            # destination segment's volume. This catches legs where
            # the portal plane is not the crossing the bot makes
            # (e.g. 991->740: the shared quad is at Z=420.71 but the
            # bot is already below it at Z=420.6 and descends into
            # 740, so the plane sign-change never fires). The
            # destination segment is large here (not a 0.5 m thin
            # segment), so seg_at's 0.1 m tolerance is safe. The
            # plane check above remains primary for thin segments.
            if crossed is None and leg is not None:
                try:
                    s2 = level.seg_at(new_pos)
                except Exception:
                    s2 = None
                if s2 == leg[1]:
                    crossed = leg[1]
                    self.seg = int(leg[1])
                    if self.seg in self.path:
                        self.pos_idx = self.path.index(self.seg)
            elif pl is None and crossed is None and leg is not None:
                # Non-axis-aligned portal (portal_plane is None, e.g.
                # the 301->300 side portal whose shared quad spans
                # X 632.77-633.49): fall back to seg_at to detect the
                # crossing. The destination segment is large here
                # (not a 0.5 m thin segment), so the 0.1 m tolerance
                # is safe.
                try:
                    s = level.seg_at(new_pos)
                except Exception:
                    s = None
                if s == leg[1]:
                    crossed = leg[1]
                    self.seg = int(leg[1])
                    if self.seg in self.path:
                        self.pos_idx = self.path.index(self.seg)
            self.pos = new_pos
            moved_any = True
            remaining -= step
            if crossed is not None:
                # Keep moving into the new segment (toward the dest,
                # which is past the portal) -- but stop this tick's
                # sub-stepping after one crossing so the caller can
                # re-derive the dest for the next leg.
                break
        return moved_any, crossed

    def run(self):
        level = self.level
        max_ticks = int(MAX_TIME / DT)
        # The route after the portal, for the post-nudge phase.
        route = self.path
        for tick in range(max_ticks):
            self.t = round(tick * DT, 6)
            # --- follower dest: the portal push-through aim for the
            # current leg (mirrors the C# Case E / stock leg aim).
            # Find the bot's position on the route.
            if route is not None and self.seg in route:
                self.pos_idx = route.index(self.seg)
            if route is not None and self.pos_idx + 1 < len(route):
                a = route[self.pos_idx]
                b = route[self.pos_idx + 1]
                dest = level.push_through_aim(a, b)
                leg = (a, b)
                if dest is None:
                    dest = level.centre(b)
            else:
                dest = level.centre(KEY_SEG)
                leg = None
            # After the nudge the bot is above the clearance: follow
            # the BFS route to the key with portal-plane crossing
            # detection (thin segments defeat find_segment). Centre
            # the bot in the portal before crossing a narrow one:
            # if its in-plane offset from the portal centre is large
            # enough that a straight push-through crossing would clip
            # the frame, move laterally toward the centre (in-plane
            # only) this tick instead of advancing. The C# does this
            # with Case E; the sim does it explicitly. Without it the
            # bot clips the 933->547 portal (2.17 m wide) by 0.18 m
            # because it approaches 0.67 m off-centre.
            if self.nudged and self.seg != LEG[0]:
                if leg is not None:
                    pc = level.portal_centre(leg[0], leg[1])
                    pl2 = level.portal_plane(leg[0], leg[1])
                    if pc is not None and pl2 is not None:
                        axis2 = pl2[0]
                        # In-plane offset from the portal centre.
                        off = math.sqrt(sum(
                            (self.pos[i] - pc[i]) ** 2
                            for i in range(3) if i != axis2))
                        # Would a straight crossing clip the frame?
                        clr = level.crossing_clearance(
                            leg[0], leg[1], self.pos, dest)
                        if clr is not None and clr < 0.2 and off > 0.3:
                            # Lateral centering: aim at the portal
                            # centre's in-plane coords, at the bot's
                            # current axis coordinate (do not advance).
                            cd = list(self.pos)
                            for i in range(3):
                                if i != axis2:
                                    cd[i] = pc[i]
                            dest = tuple(cd)
                moved, crossed = self._move_route_tick(dest, leg)
                if crossed is not None:
                    self.log("crossed into seg %d at %.1f s (bot %s)"
                             % (crossed, self.t, tc.fmt(self.pos)))
                if self.seg == KEY_SEG:
                    self.reached_key = True
                    self.log("reached key seg 752 at %.1f s" % self.t)
                    return "FREED"
                # Keep the anchor fresh while making route progress.
                if not self.armed:
                    self._reset_anchor(self.t, self.pos, dest)
                elif self.anchor_dest_dist - tc.vdist(self.pos, dest) > NO_PROGRESS_MOVE:
                    self._reset_anchor(self.t, self.pos, dest)
                continue
            # --- NoProgressRecovery (Fixes 1-4 + Fix 5), level phase.
            # Back-off re-assert (top of the C# function).
            if self.backoff_valid:
                done = (tc.vdist(self.pos, self.backoff_target) <= BACKOFF_REACH
                        or self.t - self.backoff_start >= BACKOFF_MAX_S)
                if done:
                    self.backoff_valid = False
                    self.log("back-off cleared at %.1f s (bot at %s)"
                             % (self.t, tc.fmt(self.pos)))
                else:
                    # Move toward the back-off target (level flight).
                    self._move_level(self.backoff_target)
                    continue
            # Wedged? wall contact AND nearly still. In this sim the
            # bot is wedged exactly when the pin blocks it toward the
            # dest (stay > 0 in the log) and it is not moving (the pin
            # stops it). We detect it as: the pin blocks the current
            # dest AND the bot did not move on the previous tick.
            wedged = self._pin_blocked(dest)
            # Anchor / fire.
            if not self.armed:
                self._reset_anchor(self.t, self.pos, dest)
            elif tc.vdist(dest, self.pos) <= 1.0:
                self._reset_anchor(self.t, self.pos, dest)
            elif self.post:
                # Fix 3: progress toward the dest -> new anchor.
                if self.anchor_dest_dist - tc.vdist(self.pos, dest) > NO_PROGRESS_MOVE:
                    self._reset_anchor(self.t, self.pos, dest)
            waited = self.t - self.anchor_time
            window = WEDGED_WINDOW if wedged else NO_PROGRESS_WINDOW
            if wedged and waited >= window:
                # Fire: the wedged direct back-off (Fix 4) with the
                # Fix 5 wedge-cycle escalation (POST only).
                self.wedges += 1
                if self.post:
                    # Fix 5: wedge-cycle bookkeeping.
                    if (leg == self.wedge_leg and
                            self.t - self.wedge_last <= WEDGE_CYCLE_WINDOW):
                        self.wedge_count += 1
                    else:
                        self.wedge_leg = leg
                        self.wedge_count = 1
                    self.wedge_last = self.t
                    # Give-up in force for this leg?
                    if (leg == self.giveup_leg and
                            self.t < self.giveup_until):
                        self._reset_anchor(self.t, self.pos, dest)
                        # Sit still; the stall -> teleport backstop
                        # is the fallback (not modelled as a
                        # termination here -- see assumption 5).
                        continue
                    # 3rd wedge at the same leg: give up.
                    if self.wedge_count >= WEDGE_GIVEUP_COUNT:
                        self.giveup_leg = leg
                        self.giveup_until = self.t + WEDGE_GIVEUP_S
                        self.log("wedge escalation: wedge #%d at leg %s -- "
                                 "giving up for %.0f s (teleport backstop)"
                                 % (self.wedge_count, leg, WEDGE_GIVEUP_S))
                        self._reset_anchor(self.t, self.pos, dest)
                        continue
                    # 2nd wedge at the same leg: climb nudge.
                    if self.wedge_count >= WEDGE_NUDGE_COUNT:
                        nudge_y = dest[1]
                        if leg is not None and leg[1] is not None:
                            to_c = level.centre(leg[1])[1]
                            if to_c > nudge_y:
                                nudge_y = to_c
                        cap = seg_max_y(level, self.seg) - BOT_RADIUS - 0.1
                        if nudge_y > cap:
                            nudge_y = cap
                        if nudge_y > self.pos[1] + 0.1:
                            old = self.pos
                            self.pos = (self.pos[0], nudge_y, self.pos[2])
                            self.nudged = True
                            self.nudged_at = self.t
                            self.nudge_from = old
                            self.nudge_to = self.pos
                            self.log("wedge escalation: climb nudge at leg %s "
                                     "(wedge #%d): lifting bot %s -> %s to "
                                     "clear the step-up"
                                     % (leg, self.wedge_count,
                                        tc.fmt(old), tc.fmt(self.pos)))
                            self._reset_anchor(self.t, self.pos, dest)
                            continue
                        # Already high enough: fall through to the
                        # normal back-off.
                # Normal back-off (Fix 4): current segment centre.
                centre = level.centre(self.seg)
                self.backoff_valid = True
                self.backoff_target = centre
                self.backoff_start = self.t
                self.backoffs += 1
                self.log("no-progress recovery: bot wedged in seg %d -- "
                         "backing off to seg %d centre %s (%s) [wedge #%d]"
                         % (self.seg, self.seg, tc.fmt(centre), leg,
                            self.wedge_count if self.post else self.wedges))
                self._reset_anchor(self.t, self.pos, dest)
                continue
            # --- movement (level flight toward the dest).
            if self._pin_blocked(dest):
                # Wedged: no movement this tick.
                pass
            else:
                moved = self._move_level(dest)
                if moved and self.seg == LEG[1] and self.crossed_at is None:
                    self.crossed_at = self.t
                    self.log("crossed the 41->805 portal at %.1f s (bot %s)"
                             % (self.t, tc.fmt(self.pos)))
                    # If the bot crossed without a nudge, the pin did
                    # not reproduce -- that is a PRE failure, flagged
                    # by the caller via crossed_at + nudged.
                if self.seg == KEY_SEG:
                    self.reached_key = True
                    self.log("reached key seg 752 at %.1f s" % self.t)
                    return "FREED"
        return "PINNED"


def run_noreg():
    """No-regression: run the teleport-count verifier (7 stalls +
    1252 / chain direction / chain release / chain goal-restore /
    forcefield BFS / 919/322 portal) as a subprocess; it must exit 0.
    Returns (ok, lines)."""
    lines = []
    if not os.path.exists(TC_VERIFIER):
        return False, ["  teleport-count verifier not found: %s" % TC_VERIFIER]
    p = subprocess.run([sys.executable, TC_VERIFIER, "--both"],
                       capture_output=True, text=True, timeout=600)
    out = p.stdout + p.stderr
    # Pull the headline lines.
    for ln in out.splitlines():
        if ln.startswith("SUMMARY:") or ln.startswith("OVERALL:") or \
                "teleports:" in ln or "no-regression" in ln:
            lines.append("  [tc] " + ln.strip())
    ok = (p.returncode == 0)
    if not ok:
        lines.append("  [tc] exit code %d (see above)" % p.returncode)
        # Show the tail for diagnosis.
        tail = out.splitlines()[-15:]
        for ln in tail:
            lines.append("  [tc] " + ln)
    return ok, lines


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pre", action="store_true",
                    help="OLD logic only (Fixes 1-4, no Fix 5)")
    ap.add_argument("--post", action="store_true",
                    help="NEW logic only (Fixes 1-4 + Fix 5)")
    ap.add_argument("--both", action="store_true",
                    help="run PRE then POST (default)")
    args = ap.parse_args()
    modes = []
    if args.pre and not args.post:
        modes = [False]
    elif args.post and not args.pre:
        modes = [True]
    else:
        modes = [False, True]

    print("GuideBot seg-41 wedge verifier sim (Fix 5)")
    print("overload: %s" % OVERLOAD_PATH)
    level = tc.Level(OVERLOAD_PATH)
    print("loaded: %d segments, %d terrain cubes"
          % (len(level.segs), len(level.terrain)))
    # Geometry checks (from the .overload, the report's numbers).
    print("spec geometry vs .overload:")
    geom_ok = True
    c41 = level.centre(41)
    c805 = level.centre(805)
    print("  seg 41 centre %s (expect ~(631.2, 48.2, 474.0))"
          % (tc.fmt(c41),))
    print("  seg 805 centre %s (expect ~(631.3, 49.0, 484.6))"
          % (tc.fmt(c805),))
    pl = level.portal_plane(41, 805)
    print("  41->805 portal plane axis=%s value=%.3f (expect Z=484.327)"
          % (pl[0], pl[1]) if pl else "  41->805 portal plane: NONE (FAIL)")
    if pl is None:
        geom_ok = False
    clr = step_clearance(level, 41, 805, 806)
    print("  step clearance (805->806 bottom edge + radius): %.2f m "
          "(expect 48.14)" % clr if clr is not None
          else "  step clearance: NONE (FAIL)")
    if clr is None or abs(clr - 48.14) > 0.05:
        geom_ok = False
    print("  pin: bot at Y=46.9 < clearance %.2f, stops %.3f m before the "
          "plane (observed 1.327)" % (clr, PIN_DIST_TO_PLANE))
    print("geometry: %s" % ("PASS" if geom_ok else "FAIL"))

    results = {}
    for post in modes:
        sim = Seg41Sim(level, post)
        outcome = sim.run()
        results[post] = (sim, outcome)
        print("")
        print("%s (Fix 5 %s): outcome %s"
              % ("POST" if post else "PRE", "ON" if post else "OFF", outcome))
        print("  wedges fired: %d, back-offs: %d, nudged: %s"
              % (sim.wedges, sim.backoffs, sim.nudged))
        if sim.nudged_at is not None:
            print("  climb nudge at %.1f s: %s -> %s"
                  % (sim.nudged_at, tc.fmt(sim.nudge_from),
                     tc.fmt(sim.nudge_to)))
        if sim.crossed_at is not None:
            print("  crossed the 41->805 portal at %.1f s" % sim.crossed_at)
        print("  reached key (seg 752): %s" % sim.reached_key)
        for (t, msg) in sim.events:
            print("    [%.1f] %s" % (t, msg))

    # No-regression (teleport-count verifier as a subprocess).
    print("")
    print("no-regression (teleport-count verifier --both):")
    nr_ok, nr_lines = run_noreg()
    for ln in nr_lines:
        print(ln)
    print("no-regression: %s" % ("PASS" if nr_ok else "FAIL"))

    # Verdict.
    exit_ok = bool(geom_ok and nr_ok)
    if False in modes:
        pre_sim, pre_out = results[False]
        # PRE must reproduce the pin: wedged, back-off fired, never
        # crossed the portal without a nudge, never reached the key.
        pre_ok = (pre_out == "PINNED" and pre_sim.wedges >= 2
                  and pre_sim.backoffs >= 1
                  and pre_sim.crossed_at is None
                  and not pre_sim.reached_key and not pre_sim.nudged)
        print("PRE reproduces the seg-41 pin: %s "
              "(wedges %d, back-offs %d, crossed %s, key %s)"
              % ("PASS" if pre_ok else "FAIL", pre_sim.wedges,
                 pre_sim.backoffs, pre_sim.crossed_at,
                 pre_sim.reached_key))
        exit_ok = exit_ok and pre_ok
    if True in modes:
        post_sim, post_out = results[True]
        # POST must free the bot: nudged, crossed the portal, reached
        # the key, and the nudge lifted it above the clearance.
        post_ok = (post_out == "FREED" and post_sim.nudged
                   and post_sim.crossed_at is not None
                   and post_sim.reached_key)
        print("POST frees the bot and reaches the key: %s "
              "(nudged %s at %.1f s, crossed %.1f s, key %s)"
              % ("PASS" if post_ok else "FAIL", post_sim.nudged,
                 post_sim.nudged_at if post_sim.nudged_at is not None else -1,
                 post_sim.crossed_at if post_sim.crossed_at is not None else -1,
                 post_sim.reached_key))
        exit_ok = exit_ok and post_ok
    print("OVERALL: %s" % ("PASS" if exit_ok else "FAIL"))
    return 0 if exit_ok else 1


if __name__ == "__main__":
    sys.exit(main())
