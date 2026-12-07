#!/usr/bin/env python
# verify_guidebot_reentry_grace.py -- one named verifier for the GuideBot
# bnodes re-entry grace (Dec 6 2026). Holds every check:
#   pre  phase: runs the build (MSBuild Restore + Rebuild via the job
#        build .bat), build log shows rc=0 / 0 errors and only the 2
#        known warnings, built DLL exists + differs from the live base
#        (60fab0bc), the new grace code in the built DLL (markers),
#        all prior markers still present (Case D, Case E, scaffolding,
#        fixes #1/#2, fire zone, purple fix, MaybeFire, 9 probes),
#        source shape (constants, grace log strings, no hardcoded
#        segments/chains in the added lines), git state (branch live,
#        HEAD descends from ecf7817, diff confined to the grace files
#        and to the bnodes handoff region), the OLD-RULE bug
#        reproduction (flight-3 log: both seg-850 re-entries hand back
#        at tick 0 with dot 0.53/0.56 < 0.7, wp 0, seg == mouth -- no
#        motion condition met), the NEW-RULE proof (same log replayed
#        through the grace rule: handoff delayed ~70 ticks / ~0.6 s
#        until the bot is deeper AND aligned, turn model calibrated
#        on the two chain-steered episodes predicts dot >= 0.90 at
#        tick 70, wp 0 is passed eventually on the trace), the SECOND
#        CASE (Dec 5 room-46 re-entry at seg 40: entry already
#        aligned dot 0.93 and wp 3 past 0, grace releases at ~70
#        ticks, bot keeps advancing -- no indefinite delay), sidecar
#        valid at BOTH level locations, .sp/.zip unchanged, live DLL
#        still the base build, game not running.
#   post phase: backup present with the pre-deploy DLL hash, deployed
#        DLL == built DLL (hash + size), new + old markers in the
#        DEPLOYED DLL, .sp/.zip unchanged, sidecar still valid, game
#        not running, git state still confined to the grace files.
# The replay measures the bot's MOTION (positions, velocities,
# segments, waypoint dots) from the flight logs -- never the fix's
# own counter. Wall times come from the POS LOG 1 s samples, with
# line-number interpolation between them; tick counts use the
# measured tick rate (~100-120/s, central 110/s).
# Read-only except for running the build (pre phase only): never
# edits, deploys, or pushes anything.
# Usage: C:\Python314\python.exe tools\verify_guidebot_reentry_grace.py --phase pre|post
# Exit code 0 = all checks PASS; 1 = any FAIL.

import argparse
import bisect
import hashlib
import json
import math
import os
import re
import subprocess
import sys

OLMOD = r"C:\Users\admin\olmod"
GAMEMOD = os.path.join(OLMOD, "GameMod")
BUILT_DLL = os.path.join(GAMEMOD, "bin", "Release", "GameMod.dll")
BUILD_BAT = os.path.join(OLMOD, "tools", "build-guidebot-reentry-grace.bat")
BUILD_LOG = os.path.join(OLMOD, "tools", "build-guidebot-reentry-grace.log")
STEERING = os.path.join(GAMEMOD, "GuidebotSteering.cs")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
SP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
ZIP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
ZIP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
SIDECAR_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01-bnodes.json"
SIDECAR_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json"
BACKUP = r"D:\covertd-prop-door-deploy-backup\guidebot-reentry-grace-2026-12-06"
FLIGHT3 = r"D:\flight-logs\output_log-2026-12-06-guidebot-flight3.txt"
FLIGHT5 = r"D:\flight-logs\output_log-2026-12-05-guidebot-flight.txt"

BASE_DLL_SHA256 = "60fab0bc87f5b2dcf78536f891f23f793687d0e7d34813f1d9c8764f4d864a49"
BASE_DLL_SIZE = 2112000
PRE_HEAD = "ecf7817"
LIVE_SP_SHA256 = "c528cc22850a76342dc35f50b0b4a6325b0271c0619fb5266bd2a049cab1547e"
LIVE_ZIP_SHA256 = "67a0a421a1f7173cd9195f6b0f8b123fa5756caeaf7df80162d48c66eb31ad7c"
SIDECAR_SHA256 = "3aa2c27a212a4e4c13462113fd42bf5ba400c83bbf842c4161d7eac9cc7bb1c7"
FLIGHT3_SHA256 = "9c127a6ce6f544e18c83204cdd45c08fc9ce502136076fd41fa3a6e8d0b22c4f"
FLIGHT5_SHA256 = "0bd6f15f56f116796e11f026e4c3f3ff79fa0efceb5f62857112ba135cc42f79"

# Grace rule as implemented (must match GuidebotSteering.cs).
K_GRACE_TICKS = 70
K_ALIGN_DOT = 0.7
K_MAX_HOLD = 300
TICK_RATE = 110.0          # central measured rate; range 100-120/s
TICK_RATE_LO = 100.0
TICK_RATE_HI = 120.0
# Turn model: dphi/dt = -k sin(phi), k from the SLOWEST measured
# chain-steered turn rate (flight 3 ep1: 8.2 deg over 11 ticks at
# mean phi ~62 deg). The faster calibration (ep2: 11.0 deg over
# 11 ticks) is the upper band.
K_TURN_SLOW = math.radians(8.2 / 11.0) / math.sin(math.radians(62.0))
K_TURN_FAST = math.radians(11.0 / 11.0) / math.sin(math.radians(62.0))

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
NEW_MARKERS = [
    "re-entry grace", "grace holds", "grace released", "grace hold",
    "grace reset", "kBNodeReentryGraceTicks", "kBNodeReentryAlignDot",
    "kBNodeReentryGraceMaxTicks", "BNodeGraceAlignDot", "ResetBNodeGrace",
    "s_bnodeGraceSeg", "s_bnodeGraceTicks", "s_bnodeGraceEntryDot",
    "re-entry grace released: bot inside seg ",
    "re-entry grace reset: bot outside again",
    "holding for ",
]
CASE_E_MARKERS = [
    "exit-aligned aim", "TryClampPointToPortalQuad", "TryGetPortalQuad",
    "IsPointInsidePortalQuad", "kExitAlignThreshold", "kExitAlignInset",
    "portal-crossing exit-aligned aim",
]
CASE_D_MARKERS = [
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
HOLDPORTAL_MARKERS = [
    "portal-crossing doorway-hold", "portal-crossing doorway-push-through",
    "portal-crossing far-centre clamp",
    "HoldPortalLine",
]
# The 9 diagnostic probe files stay live (cleanup is a separate job):
# their class names must still be present in the built DLL. (The
# list is the files on disk: CombinedProbe, DoorProbe[123],
# LiveLightProbe, MaybeFireProbe, MaybeFireFinalizer, ScreenProbe,
# SkyProbe -- verified present in the live base DLL too.)
PROBE_CLASS_MARKERS = [
    "CombinedProbe", "DoorProbe", "DoorProbe2", "DoorProbe3",
    "LiveLightProbe", "MaybeFireProbe", "MaybeFireFinalizer",
    "ScreenProbe", "SkyProbe", "FireDamage",
]
EXPECTED_CHAINS = {
    "exit_to_room46": (5, 560),
    "room46_to_exit": (5, 560),
    "exit_to_room13": (6, 1195),
    "room13_to_exit": (6, 1195),
}
# The only files the diff from ecf7817 may touch (pre phase: no
# report yet; post phase: + the verifier, report still unwritten --
# the report commit is checked by hand at commit time).
PRE_ALLOW = {
    "GameMod/GuidebotSteering.cs",
    "tools/build-guidebot-reentry-grace.bat",
    "tools/build-guidebot-reentry-grace.log",
}
POST_ALLOW = PRE_ALLOW | {"tools/verify_guidebot_reentry_grace.py"}
# Pre-existing untracked files (leave alone, never count as dirt).
KNOWN_UNTRACKED = {
    "GameMod/HostageBillboard.cs",
    "docs/reports/guidebot-seg87-pindown-2026-11-29.md",
    "docs/reports/guidebot-steering-2026-12-02.md",
    "tools/__pycache__/",
    "tools/verify_reflection_probe_fix.py",
}
# Route endpoints for the IsPassed "beyond" test on wp 0, from the
# sidecar (route[0] = first subdivided point = wp 0 as logged;
# route[last] = the chain's last node). Flight-3 exit_to_room13:
# wp0 (407.7, 48.9, 482.4) as logged, last node 13:1.
ROUTE13_LAST = (539.2939, 52.9111, 569.6523)
ROUTE46_LAST = (676.1762, 69.7632, 451.2065)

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


# ---- vector math (independent of the fix) ----
def _sub(a, b):
    return tuple(a[i] - b[i] for i in range(3))


def _dot(a, b):
    return sum(a[i] * b[i] for i in range(3))


def _norm(a):
    return math.sqrt(sum(x * x for x in a))


def _unit(a):
    n = _norm(a)
    return tuple(x / n for x in a) if n > 1e-9 else (0.0, 0.0, 0.0)


def _dist(a, b):
    return _norm(_sub(a, b))


def _fmt(p):
    return "(%.2f, %.2f, %.2f)" % p


# ---- flight-log parsing (split on "\n" only, to match grep -n) ----
_VEC = r"([\d\.\-, ]+)"
_RE_POS = re.compile(r"\[POS LOG\] t=([\d.]+)s .*? bot pos=\(" + _VEC + r"\) seg=(\d+)")
_RE_BNODE = re.compile(r"\[GuidebotBnodes\] outside=True chain=(\S+) wp=(\d+)/(\d+) bot=\(" + _VEC + r"\) wp=\(" + _VEC + r"\) dist=([\d\.]+)")
_RE_REENTRY = re.compile(r"\[GuidebotBnodes\] re-entry: bot inside seg (\d+) at \(" + _VEC + r"\) -- chain (\S+) done, handing back to stock")
_RE_DEST = re.compile(r"\[GuidebotSteering\] dest \([\d\.\-, ]+\) \(portal=\w+, index=\d+, seg=(\d+)\) from \(" + _VEC + r"\) vel \(" + _VEC + r"\) \|v\|=([\d\.]+)")


def _vec(s):
    return tuple(float(x) for x in s.split(","))


class FlightLog(object):
    """Parsed flight log: POS LOG 1 s samples (bot pos + current
    segment), per-tick bnodes lines, re-entry lines, steering dest
    lines (bot pos + rigidbody velocity + current segment).
    Note: the dest line's seg= is the bot's current segment while
    inside (it trails the fresh containment by ~1 tick at a boundary
    crossing); the re-entry line's seg is the fresh containment by
    construction. POS LOG seg is the same current segment."""

    def __init__(self, path):
        # newline="" disables universal-newline translation: the log
        # contains lone \r bytes that must NOT become line breaks,
        # or the line numbers stop matching grep -n.
        with open(path, "r", encoding="utf-8", errors="replace", newline="") as f:
            self.lines = f.read().split("\n")
        self.poslog = []    # (line, t, pos, seg)
        self.bnodes = []    # (line, chain, wp_idx, n, bot_pos, wp_pos, dist)
        self.reentry = []   # (line, seg, bot_pos, chain)
        self.dest = []      # (line, pos, vel, speed, seg)
        for i, l in enumerate(self.lines):
            ln = i + 1
            m = _RE_POS.match(l)
            if m:
                self.poslog.append((ln, float(m.group(1)), _vec(m.group(2)), int(m.group(3))))
                continue
            m = _RE_BNODE.match(l)
            if m:
                self.bnodes.append((ln, m.group(1), int(m.group(2)), int(m.group(3)),
                                    _vec(m.group(4)), _vec(m.group(5)), float(m.group(6))))
                continue
            m = _RE_REENTRY.match(l)
            if m:
                self.reentry.append((ln, int(m.group(1)), _vec(m.group(2)), m.group(3)))
                continue
            m = _RE_DEST.match(l)
            if m:
                self.dest.append((ln, _vec(m.group(2)), _vec(m.group(3)), float(m.group(4)), int(m.group(1))))

    def time_of(self, line):
        """Wall time of a log line by linear interpolation between
        the bracketing POS LOG 1 s samples (None outside the range)."""
        ls = [p[0] for p in self.poslog]
        j = bisect.bisect_right(ls, line) - 1
        if j < 0 or j + 1 >= len(self.poslog):
            return None
        (l1, t1, _, _), (l2, t2, _, _) = self.poslog[j], self.poslog[j + 1]
        if l2 == l1:
            return t1
        return t1 + (t2 - t1) * (line - l1) / (l2 - l1)


def _align_dot(pos, vel, wp):
    """Cosine between the bot's velocity and the direction to the
    waypoint. -1 when the bot is nearly still."""
    if _norm(vel) < 0.5:
        return -1.0
    to_wp = _sub(wp, pos)
    if _norm(to_wp) < 1e-6:
        return -1.0
    return _dot(_unit(vel), _unit(to_wp))


def _turn_model_dot(phi0_deg, ticks, k):
    """Constant-speed turn model dphi/dt = -k sin(phi): the velocity
    dot to a fixed waypoint after `ticks` of chain steering."""
    phi0 = math.radians(phi0_deg)
    ln = math.log(math.tan(phi0 / 2.0)) - k * ticks
    phi = 2.0 * math.atan(math.exp(ln))
    return math.cos(phi)


class Episode(object):
    """One re-entry episode: the chain, the mouth segment, the entry
    state (bot pos + velocity + current waypoint + index), and the
    post-re-entry trace samples."""

    def __init__(self, log, reentry_line, route_last):
        self.log = log
        self.route_last = route_last
        (ln, seg, pos, chain) = [r for r in log.reentry if r[0] == reentry_line][0]
        self.line = ln
        self.chain = chain
        self.mouth_seg = seg
        self.entry_pos = pos
        self.t_entry = log.time_of(ln)
        # Last bnodes line before re-entry: the current waypoint.
        prev = [b for b in log.bnodes if b[0] < ln and b[1] == chain]
        assert prev, "no bnodes line before re-entry line %d" % ln
        b = prev[-1]
        self.entry_wp_idx = b[2]
        self.entry_wp_n = b[3]
        self.entry_wp = b[5]
        # First steering dest line at/after re-entry: entry velocity.
        nxt = [d for d in log.dest if d[0] >= ln]
        assert nxt, "no dest line at/after re-entry line %d" % ln
        d = nxt[0]
        assert d[0] - ln <= 12, "entry velocity sample too far from re-entry (%d lines)" % (d[0] - ln)
        self.entry_vel = d[2]
        self.entry_speed = d[3]
        self.entry_dot = _align_dot(pos, self.entry_vel, self.entry_wp)
        # Route direction for the IsPassed "beyond" test on the
        # current waypoint: (route[last] - route[0]) normalised.
        # route[0] is the first subdivided point, i.e. the logged
        # wp 0 for the room-13 episodes; for room 46 the route's
        # first point is near the bot at selection, so the beyond
        # test is only evaluated for the room-13 episodes.
        self.route_dir = _unit(_sub(route_last, self.entry_wp)) if self.entry_wp_idx == 0 else None
        # Post-re-entry trace samples in log order: dest lines
        # (pos + vel + seg) and POS LOG samples (pos + seg, vel
        # from the displacement to the previous POS sample).
        self.samples = []
        prev_pos = None
        for (pl, pt, pp, ps) in log.poslog:
            if pl <= ln:
                prev_pos = (pt, pp)
                continue
            vel = None
            if prev_pos is not None and pt > prev_pos[0]:
                dt = pt - prev_pos[0]
                vel = tuple((pp[i] - prev_pos[1][i]) / dt for i in range(3))
            self.samples.append((pl, pt, pp, vel, ps))
            prev_pos = (pt, pp)
        for (dl, dp, dv, ds, dseg) in log.dest:
            if dl <= ln:
                continue
            t = log.time_of(dl)
            if t is None:
                continue
            self.samples.append((dl, t, dp, dv, dseg))
        self.samples.sort(key=lambda s: s[0])

    def ticks_at(self, t):
        return (t - self.t_entry) * TICK_RATE

    def beyond_wp(self, pos):
        """IsPassed 'beyond' test for the entry waypoint along the
        route direction (room-13 episodes only)."""
        if self.route_dir is None:
            return False
        return _dot(_sub(pos, self.entry_wp), self.route_dir) > 0.0

    def replay_new_rule(self):
        """First trace sample where the grace rule would release:
        ticks >= K_GRACE_TICKS AND (deeper OR advanced OR aligned).
        Returns (sample, ticks, deeper, advanced, aligned, dot) or
        None if no sample ever qualifies."""
        for (ln, t, pos, vel, seg) in self.samples:
            ticks = self.ticks_at(t)
            if ticks < K_GRACE_TICKS:
                continue
            deeper = (seg != self.mouth_seg)
            advanced = (self.entry_wp_idx > 0) or self.beyond_wp(pos)
            dot = _align_dot(pos, vel, self.entry_wp) if vel is not None else -1.0
            aligned = (dot >= K_ALIGN_DOT)
            if deeper or advanced or aligned:
                return (ln, t, pos, vel, seg), ticks, deeper, advanced, aligned, dot
        return None


# ---- shared checks ----
def check_build():
    """Run the job build .bat (Restore + Rebuild) and check its log:
    0 errors, only the 2 known warnings (CS0162 unreachable code in
    GuidebotSteering.cs, CS0414 unused field in MPLevelSelect.cs)."""
    try:
        p = subprocess.run(["cmd", "/c", BUILD_BAT], capture_output=True, text=True, timeout=300)
    except Exception as e:
        check("B0 build runs (MSBuild Restore + Rebuild)", False, "could not run build .bat: %s" % e)
        return False
    try:
        log = open(BUILD_LOG, "r", encoding="utf-8", errors="replace").read()
    except Exception as e:
        check("B0 build runs (MSBuild Restore + Rebuild)", False, "build log unreadable: %s" % e)
        return False
    # The log has TWO "Build succeeded" blocks (Restore, then
    # Rebuild): take the LAST warning/error counts, which are the
    # Rebuild's. (Restore reports 0 warnings.)
    ok = ("RESTORE_EXIT=0" in log and "REBUILD_EXIT=0" in log)
    warns = re.findall(r"(\d+) Warning\(s\)", log)
    errs = re.findall(r"(\d+) Error\(s\)", log)
    nwarn = int(warns[-1]) if warns else -1
    nerr = int(errs[-1]) if errs else -1
    ids = sorted(set(re.findall(r"warning (CS\d+):", log)))
    ok = ok and nerr == 0 and nwarn == 2 and ids == ["CS0162", "CS0414"]
    check("B0 build clean: Restore rc=0, Rebuild rc=0, 0 errors, 2 known warnings only (CS0162, CS0414)",
          ok, "RESTORE/REBUILD rc + errors=%s warnings=%s ids=%s" % (nerr, nwarn, ids))
    return ok


def check_dll_markers(path, label, want_new=True):
    try:
        data = file_bytes(path)
    except Exception as e:
        check("D? markers in %s DLL" % label, False, "unreadable: %s" % e)
        return False
    all_ok = True
    for name, markers in (
            ("new grace", NEW_MARKERS if want_new else []),
            ("Case E exit-aligned aim", CASE_E_MARKERS),
            ("Case D own-centre hold + no-progress", CASE_D_MARKERS),
            ("bnodes chain/scaffolding", BNODE_MARKERS),
            ("MaybeFire probe", PREFIX_PROBE_MARKERS),
            ("MaybeFire finalizer", FINALIZER_MARKERS),
            ("live light probe", LIGHT_PROBE_MARKERS),
            ("MaybeFire fix", MAYBEFIRE_FIX_MARKERS),
            ("purple fix / fire zone / reflection-probe", NO_REGRESSION_MARKERS),
            ("HoldPortalLine cases A/B/C", HOLDPORTAL_MARKERS),
            ("diagnostic probes + FireDamage", PROBE_CLASS_MARKERS)):
        if not markers:
            continue
        missing = check_markers(data, markers)
        check("D? %s markers present in %s DLL" % (name, label), not missing,
              "missing: %s" % (", ".join(missing[:6])) if missing else "%d markers" % len(markers))
        all_ok = all_ok and not missing
    return all_ok


def check_source_shape():
    try:
        src = open(STEERING, "r", encoding="utf-8-sig", errors="replace").read()
    except Exception as e:
        check("S0 grace source present", False, "unreadable: %s" % e)
        return
    check("S1 grace constants: N=70 ticks, align dot 0.7, max hold 300",
          ("kBNodeReentryGraceTicks = 70;" in src
           and "kBNodeReentryAlignDot = 0.7f;" in src
           and "kBNodeReentryGraceMaxTicks = 300;" in src),
          "consts must read 70 / 0.7f / 300")
    check("S2 grace log strings: holds / released / hold / reset",
          ("grace holds (wp " in src and "re-entry grace released: bot inside seg " in src
           and "[GuidebotBnodes] grace hold chain=" in src
           and "re-entry grace reset: bot outside again" in src),
          "the four grace log lines must be present")
    check("S3 old instant handoff gone (no 'done, handing back to stock')",
          "done, handing back to stock" not in src,
          "the old re-entry branch must not hand back on the first inside tick")
    check("S4 latched chain stands during grace (no re-selection)",
          "inGrace ? s_bnodeChain : SelectBNodeChain" in src,
          "selection must be skipped while inGrace")
    check("S5 grace state cleared with the chain",
          "ResetBNodeGrace();" in src and "static void ResetBNodeGrace()" in src,
          "ClearBNodeChain must reset the grace state")
    # Added lines must not hardcode segments / chains / coordinates
    # in CODE (comment lines cite the measured evidence and are
    # exempt). The diff is the authority, not a grep of the file.
    out, _, rc = git(["diff", PRE_HEAD, "--", "GameMod/GuidebotSteering.cs"])
    bad = []
    for line in out.split("\n"):
        if not line.startswith("+") or line.startswith("+++"):
            continue
        code = line[1:]
        if code.strip().startswith("//"):
            continue
        if re.search(r"\b(850|213|40|849|104)\b", code):
            bad.append("seg literal: %s" % code.strip()[:80])
        if re.search(r"exit_to_room13|room13_to_exit|exit_to_room46|room46_to_exit", code):
            bad.append("chain literal: %s" % code.strip()[:80])
        if re.search(r"\(\d{3}\.\d", code):
            bad.append("coordinate literal: %s" % code.strip()[:80])
    check("S6 no hardcoded segments / chains / coordinates in added code lines",
          not bad, "; ".join(bad[:4]) if bad else "added code is a general rule")


def check_git(allow, label, extra_allowed=None):
    out, _, _ = git(["branch", "--show-current"])
    check("G1 branch is live (%s)" % label, out == "live", "branch=%r" % out)
    _, _, rc = git(["merge-base", "--is-ancestor", PRE_HEAD, "HEAD"])
    check("G2 HEAD descends from %s (%s)" % (PRE_HEAD, label), rc == 0,
          "HEAD must be built on the Case E commit, every commit preserved")
    out, _, _ = git(["diff", "--name-only", PRE_HEAD + "..HEAD"])
    changed = [l for l in out.split("\n") if l]
    extra = [c for c in changed if c not in allow]
    check("G3 diff from %s touches only the grace files (%s)" % (PRE_HEAD, label),
          not extra, "changed=%s extra=%s" % (changed, extra) if extra else "changed=%s" % changed)
    # Phase-expected dirt: in pre, the verifier itself is still
    # untracked (committed right after pre passes) and the build log
    # was regenerated by the verifier's own build run. In post both
    # are committed, so no extra dirt is allowed.
    allowed_dirt = set(KNOWN_UNTRACKED) | set(extra_allowed or [])
    out, _, _ = git(["status", "--porcelain"])
    dirt = []
    for line in out.split("\n"):
        if not line.strip():
            continue
        path = line[3:].strip()
        if path in allowed_dirt or any(path.startswith(k) for k in allowed_dirt):
            continue
        dirt.append(line)
    check("G4 working tree clean except pre-existing untracked (%s)" % label,
          not dirt, "dirt: %s" % dirt[:4] if dirt else "clean")
    # Diff hunks for GuidebotSteering.cs must sit inside the bnodes
    # handoff region (state fields + TryBNodeOutsideDestination +
    # ClearBNodeChain) -- nothing else in the file moves.
    out, _, _ = git(["diff", "-U0", PRE_HEAD, "--", "GameMod/GuidebotSteering.cs"])
    hunks = re.findall(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", out, re.M)
    bad = []
    for start, count in hunks:
        s = int(start)
        if not ((630 <= s <= 700) or (3380 <= s <= 3750)):
            bad.append("hunk at +%s" % s)
    check("G5 GuidebotSteering.cs diff confined to the bnodes handoff region (%s)" % label,
          not bad, "; ".join(bad) if bad else "%d hunks, all inside [630,700] or [3380,3750]" % len(hunks))


def check_level_files_unchanged():
    for label, path, want in (
            ("SP ProgramData", SP_PD, LIVE_SP_SHA256),
            ("SP Steam DLC", SP_STEAM, LIVE_SP_SHA256),
            ("ZIP ProgramData", ZIP_PD, LIVE_ZIP_SHA256),
            ("ZIP Steam DLC", ZIP_STEAM, LIVE_ZIP_SHA256)):
        try:
            got = sha256(path)
        except Exception as e:
            check("L? %s unchanged" % label, False, "unreadable: %s" % e)
            continue
        check("L? %s unchanged (SHA-256 %s...)" % (label, want[:8]), got == want,
              "got %s" % got if got != want else "matches live")


def check_sidecars():
    for label, path in (("ProgramData", SIDECAR_PD), ("Steam DLC", SIDECAR_STEAM)):
        ok, detail = sidecar_ok(path)
        check("L? sidecar valid at %s" % label, ok, detail)


# ---- replay checks ----
def load_logs():
    try:
        h3 = sha256(FLIGHT3)
        h5 = sha256(FLIGHT5)
    except Exception as e:
        check("R0 flight logs readable", False, "%s" % e)
        return None, None
    check("R0 flight logs are the exact Dec 6 / Dec 5 logs",
          h3 == FLIGHT3_SHA256 and h5 == FLIGHT5_SHA256,
          "flight3=%s flight5=%s" % (h3[:8], h5[:8]))
    return FlightLog(FLIGHT3), FlightLog(FLIGHT5)


def check_old_rule(log3):
    """Bug reproduction: under the OLD rule (hand back at the first
    inside tick) both flight-3 re-entries release with NO motion
    condition met -- dot < 0.7, wp index 0, seg == mouth."""
    for line_no in (14650, 21297):
        ep = Episode(log3, line_no, ROUTE13_LAST)
        ok = (ep.entry_dot < K_ALIGN_DOT and ep.entry_wp_idx == 0
              and ep.entry_speed > 10.0)
        check("R1 old rule reproduces the bug (flight-3 line %d): handoff at tick 0, "
              "dot=%.2f < 0.7, wp %d/%d, |v|=%.1f m/s, seg %d == mouth" % (
                  line_no, ep.entry_dot, ep.entry_wp_idx, ep.entry_wp_n,
                  ep.entry_speed, ep.mouth_seg),
              ok, "chain=%s entry pos %s wp %s" % (ep.chain, _fmt(ep.entry_pos), _fmt(ep.entry_wp)))


def check_new_rule_episode(ep, label):
    """New-rule proof for one flight-3 episode: the replayed handoff
    is delayed ~70 ticks and the bot is deeper AND turned toward the
    chain by then (motion facts from the trace, not the counter)."""
    got = ep.replay_new_rule()
    if got is None:
        check("R2 new rule releases (%s)" % label, False, "no sample ever qualifies -- handoff would hang")
        return
    (sample, ticks, deeper, advanced, aligned, dot) = got
    (ln, t, pos, vel, seg) = sample
    delay = t - ep.t_entry
    ok = (60.0 <= ticks <= 90.0 and 0.55 <= delay <= 0.95 and ticks < K_MAX_HOLD)
    check("R2 new rule releases delayed, not instant (%s): tick %.0f (delay %.2f s), "
          "seg %d, dot=%.2f" % (label, ticks, delay, seg, dot),
          ok, "line %d pos %s (need ticks 60-90, delay 0.55-0.95 s, < max hold 300)" % (ln, _fmt(pos)))
    check("R3 release is a motion handoff (%s): deeper=%s advanced=%s aligned=%s" % (
              label, deeper, advanced, aligned),
          (deeper or advanced or aligned),
          "at release: seg %d vs mouth %d, wp idx %d, dot %.2f" % (seg, ep.mouth_seg, ep.entry_wp_idx, dot))
    # Turn model, calibrated on the two chain-steered episodes:
    # from the entry misalignment, the slowest calibration must
    # still predict dot >= 0.90 by tick 70.
    phi0 = math.degrees(math.acos(max(-1.0, min(1.0, ep.entry_dot))))
    pred_slow = _turn_model_dot(phi0, K_GRACE_TICKS, K_TURN_SLOW)
    pred_fast = _turn_model_dot(phi0, K_GRACE_TICKS, K_TURN_FAST)
    check("R4 turn model: chain steering turns the bot to dot %.2f-%.2f by tick 70 "
          "(slow-fast calibration) from entry %.2f (%s)" % (pred_slow, pred_fast, ep.entry_dot, label),
          pred_slow >= 0.90,
          "entry misalignment %.1f deg; slow k=%.5f -> dot %.3f at tick 70" % (phi0, K_TURN_SLOW, pred_slow))


def check_wp0_eventually(ep, label):
    """Consistency: the bot DOES pass wp 0 (IsPassed beyond test)
    later on the trace -- the chain direction and the bot's path
    converge -- but only well AFTER the grace release, so the
    release path is N + deeper + aligned, not wp advancement."""
    first = None
    for (ln, t, pos, vel, seg) in ep.samples:
        if ep.beyond_wp(pos):
            first = (ln, t, pos)
            break
    if first is None:
        check("R5 bot passes wp 0 eventually on the trace (%s)" % label, False,
              "never beyond wp 0 in the sampled trace")
        return
    ln, t, pos = first
    ticks = ep.ticks_at(t)
    check("R5 bot passes wp 0 eventually on the trace (%s): tick %.0f, line %d" % (label, ticks, ln),
          ticks > K_GRACE_TICKS and 300.0 <= ticks <= 600.0,
          "pos %s (expect ~350-500 ticks, i.e. after the grace release)" % _fmt(pos))


def check_room46(log5):
    """Second case: the Dec 5 room-46 re-entry (seg 40) was already a
    legitimate handoff -- entry dot 0.93, wp 3 past 0 -- so the grace
    must release at ~70 ticks and the bot must keep advancing (no
    indefinite delay, no stall)."""
    eps = [r for r in log5.reentry if r[3] == "room46_to_exit" and r[1] == 40]
    if not eps:
        check("R6 room-46 re-entry found in Dec 5 log", False, "no room46_to_exit re-entry at seg 40")
        return
    line_no = eps[0][0]
    ep = Episode(log5, line_no, ROUTE46_LAST)
    check("R6 room-46 entry was already a good handoff: dot=%.2f >= 0.7, wp %d/%d past 0, |v|=%.1f m/s" % (
              ep.entry_dot, ep.entry_wp_idx, ep.entry_wp_n, ep.entry_speed),
          ep.entry_dot >= K_ALIGN_DOT and ep.entry_wp_idx > 0,
          "line %d chain=%s seg %d pos %s wp %s" % (line_no, ep.chain, ep.mouth_seg, _fmt(ep.entry_pos), _fmt(ep.entry_wp)))
    got = ep.replay_new_rule()
    if got is None:
        check("R7 room-46 grace releases (not indefinitely delayed)", False, "no sample ever qualifies")
        return
    (sample, ticks, deeper, advanced, aligned, dot) = got
    (ln, t, pos, vel, seg) = sample
    delay = t - ep.t_entry
    check("R7 room-46 grace releases at tick %.0f (delay %.2f s), seg %d, dot=%.2f -- "
          "deeper=%s advanced=%s aligned=%s" % (ticks, delay, seg, dot, deeper, advanced, aligned),
          60.0 <= ticks <= 90.0 and 0.55 <= delay <= 0.95 and ticks < K_MAX_HOLD,
          "line %d pos %s (need ticks 60-90, delay 0.55-0.95 s, < max hold 300)" % (ln, _fmt(pos)))
    # The bot keeps advancing after the release: POS LOG displacement
    # over the ~2 s after the release sample must exceed 10 m.
    after = [p for p in log5.poslog if p[1] > t]
    if len(after) < 2:
        check("R8 room-46 bot keeps advancing after release", False, "fewer than 2 POS samples after release")
        return
    p0 = after[0]
    p1 = None
    for p in after[1:]:
        if p[1] - t >= 2.0:
            p1 = p
            break
    if p1 is None:
        p1 = after[-1]
    moved = _dist(p0[2], p1[2])
    check("R8 room-46 bot keeps advancing after release: %.1f m in %.1f s (seg %d -> %d)" % (
              moved, p1[1] - p0[1], p0[3], p1[3]),
          moved > 10.0 and p1[3] != ep.mouth_seg,
          "from %s to %s" % (_fmt(p0[2]), _fmt(p1[2])))


def phase_pre():
    if not check_build():
        return False
    try:
        built = file_bytes(BUILT_DLL)
    except Exception as e:
        check("D0 built DLL exists", False, "%s" % e)
        return False
    check("D0 built DLL exists (%d B) and differs from the live base" % len(built),
          len(built) > 0 and hashlib.sha256(built).hexdigest() != BASE_DLL_SHA256,
          "built=%d B sha=%s" % (len(built), hashlib.sha256(built).hexdigest()[:12]))
    check_dll_markers(BUILT_DLL, "built")
    check_source_shape()
    check_git(PRE_ALLOW, "pre",
              extra_allowed={"tools/verify_guidebot_reentry_grace.py",
                             "tools/build-guidebot-reentry-grace.log"})
    log3, log5 = load_logs()
    if log3 is not None:
        check_old_rule(log3)
        for line_no, label in ((14650, "exit_to_room13"), (21297, "room13_to_exit")):
            ep = Episode(log3, line_no, ROUTE13_LAST)
            check_new_rule_episode(ep, label)
            check_wp0_eventually(ep, label)
    if log5 is not None:
        check_room46(log5)
    check_sidecars()
    check_level_files_unchanged()
    try:
        live = sha256(LIVE_DLL)
        live_size = os.path.getsize(LIVE_DLL)
    except Exception as e:
        check("L? live DLL still the base build", False, "unreadable: %s" % e)
        live, live_size = "", -1
    check("L? live DLL still the base build (pre-deploy)",
          live == BASE_DLL_SHA256 and live_size == BASE_DLL_SIZE,
          "live=%s %d B" % (live[:12], live_size))
    check("L? game not running", not game_running(), "Overload.exe must not be running during the build/deploy")
    return True


def phase_post():
    try:
        built_hash = sha256(BUILT_DLL)
        built_size = os.path.getsize(BUILT_DLL)
    except Exception as e:
        check("Q0 built DLL readable", False, "%s" % e)
        return False
    backup_dll = os.path.join(BACKUP, "GameMod.dll")
    try:
        bhash = sha256(backup_dll)
        bsize = os.path.getsize(backup_dll)
    except Exception as e:
        check("Q1 backup present with the pre-deploy DLL hash", False, "unreadable: %s" % e)
        return False
    check("Q1 backup present: %s == base %s (%d B)" % (bhash[:12], BASE_DLL_SHA256[:12], bsize),
          bhash == BASE_DLL_SHA256 and bsize == BASE_DLL_SIZE,
          "backup=%s %d B" % (bhash, bsize))
    try:
        dhash = sha256(LIVE_DLL)
        dsize = os.path.getsize(LIVE_DLL)
    except Exception as e:
        check("Q2 deployed DLL readable", False, "%s" % e)
        return False
    check("Q2 deployed DLL == built DLL (hash + size)",
          dhash == built_hash and dsize == built_size,
          "deployed=%s %d B, built=%s %d B" % (dhash, dsize, built_hash, built_size))
    check("Q3 deployed DLL differs from the base build",
          dhash != BASE_DLL_SHA256, "deployed must not be the old 60fab0bc build")
    check_dll_markers(LIVE_DLL, "deployed")
    check_level_files_unchanged()
    check_sidecars()
    check("Q? game not running", not game_running(), "Overload.exe must not be running during the deploy")
    check_git(POST_ALLOW, "post")
    return True


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--phase", required=True, choices=["pre", "post"])
    args = ap.parse_args()
    ok = phase_pre() if args.phase == "pre" else phase_post()
    n_pass = sum(1 for _, p, _ in results if p)
    n_fail = sum(1 for _, p, _ in results if not p)
    print("---- %s: %d PASS, %d FAIL ----" % (args.phase.upper(), n_pass, n_fail))
    if n_fail:
        print("STOP: %d check(s) failed -- do not deploy, do not work around." % n_fail)
        sys.exit(1)
    sys.exit(0)


if __name__ == "__main__":
    main()
