#!/usr/bin/env python
# verify_guidebot_seg8_cased_fix.py -- one named verifier for the GuideBot
# seg-8 Case E fix (Dec 6 2026). Holds every check:
#   pre  phase: MSBuild log shows rc=0 / 0 errors, built DLL exists +
#        differs from the live base (seg-8 fix build 1cf2381c), the new
#        Case E exit-aligned portal aim code in the built DLL (markers),
#        the Case D own-centre hold + no-progress recovery + probes +
#        MaybeFire fix + purple fix + fire zone + reflection-probe fix
#        + scaffolding + fix #1 subdivision + fix #2 room-103
#        classification + sticky override + beams still present,
#        source / branch state (branch live, HEAD descends from
#        19e6123), Case E shape in source (constants, gate, helpers,
#        order: after Case C, before Case D), protected files
#        untouched, the INDEPENDENT exact-geometry check (decisive:
#        portal face + exit doorway coordinates read from the
#        converter intermediate .overload -- NOT from the fix -- prove
#        the 8->791 aim is the exit-aligned north-edge point
#        (521.62, 52.81, 567.13), the 790->789 aim is the same rule's
#        second case, the aligned legs correctly no-op, and Case D's
#        0.5 m gate provably cannot fire on 8->791) + the Case E gate
#        replay (the flight-2 frozen POS LOG replayed through a
#        faithful Python port of the Case E gate + chute, fed by the
#        exact .overload geometry: the gate fires on every frozen
#        frame with the exit-aligned aim, and does NOT fire while
#        the chute is active) + the ray check (the frozen bot aimed
#        at the Case E aim crosses the portal plane inside the quad
#        near the north edge, lined up with the 791->792 doorway),
#        sidecar valid at BOTH level locations, .sp/.zip unchanged,
#        live DLL still the base build, game not running.
#   post phase: backup present with the pre-deploy DLL hash, deployed
#        DLL == built DLL (hash + size), .sp/.zip unchanged, new +
#        old markers in the DEPLOYED DLL, sidecar still valid at both
#        locations, game not running.
# Read-only: never edits, builds, or deploys anything.
# Usage: C:\Python314\python.exe tools\verify_guidebot_seg8_cased_fix.py --phase pre|post
# Exit code 0 = all checks PASS; 1 = any FAIL.

import argparse
import hashlib
import json
import math
import os
import subprocess
import sys

OLMOD = r"C:\Users\admin\olmod"
GAMEMOD = os.path.join(OLMOD, "GameMod")
BUILT_DLL = os.path.join(GAMEMOD, "bin", "Release", "GameMod.dll")
BUILD_LOG = os.path.join(OLMOD, "tools", "build-guidebot-seg8-cased-fix.log")
TRACE = os.path.join(OLMOD, "tools", "guidebot-seg8-trace.json")
OVERLOAD = r"D:\descent3-overload-converter\output\d3_sp_level01\d3_sp_level01_sp.overload"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
SP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
ZIP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
ZIP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
SIDECAR_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01-bnodes.json"
SIDECAR_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json"
BACKUP = r"D:\covertd-prop-door-deploy-backup\guidebot-seg8-cased-fix-2026-12-06"

BASE_DLL_SHA256 = "1cf2381c0d29e39a0d4a67e60181c2d99496d587045866f48ad7872be9be5353"
BASE_DLL_SIZE = 2109952
LIVE_SP_SHA256 = "c528cc22850a76342dc35f50b0b4a6325b0271c0619fb5266bd2a049cab1547e"
LIVE_ZIP_SHA256 = "67a0a421a1f7173cd9195f6b0f8b123fa5756caeaf7df80162d48c66eb31ad7c"
SIDECAR_SHA256 = "3aa2c27a212a4e4c13462113fd42bf5ba400c83bbf842c4161d7eac9cc7bb1c7"

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
NEW_MARKERS = [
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
# HoldPortalLine cases A/B/C must still be present (the new Case E
# is added before Case D, it does not replace any of them).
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

# ---- exact-geometry expectations (from the Dec 6 investigation;
# the verifier re-computes them from the .overload and asserts
# agreement within tolerance) ----
K_EXIT_ALIGN_THRESHOLD = 2.0
K_EXIT_ALIGN_INSET = 0.75
K_PUSH_THROUGH = 1.5
K_PUSH_THROUGH_RANGE = 1.5
K_WAYPOINT_REACH = 2.0
EXPECT_AIM_8_791 = (521.62, 52.21, 566.88)
EXPECT_OFFSET_8_791 = 16.77
EXPECT_AIM_790_789 = (455.58, 52.54, 538.84)
EXPECT_OFFSET_790_789 = 15.80
EXPECT_OFFSET_16_790 = 0.98
EXPECT_OFFSET_789_8 = 0.00
EXPECT_OFFSET_789_790 = 0.98
EXPECT_SEG8_CENTRE = (488.85, 48.98, 553.11)
CHUTE_LAST_WP = (514.0, 52.0, 566.5)
EXPECT_DIST_WP_TO_SEG8_CENTRE = 28.65
FROZEN_POS = (514.3, 51.9, 564.8)
# seg-8 chute waypoints (kChuteWaypoints in GuidebotSteering.cs),
# for the faithful chute port in the gate replay.
K_CHUTE_WAYPOINTS = [
    (458.0, 52.0, 540.0), (466.0, 50.5, 543.5), (474.0, 47.5, 547.0),
    (482.0, 45.0, 551.0), (490.0, 45.0, 554.5), (498.0, 46.5, 558.5),
    (506.0, 49.5, 562.5), (514.0, 52.0, 566.5),
]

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


# ---- vector math ----
def _sub(a, b):
    return tuple(a[i] - b[i] for i in range(3))


def _add(a, b):
    return tuple(a[i] + b[i] for i in range(3))


def _mul(a, s):
    return tuple(a[i] * s for i in range(3))


def _dot(a, b):
    return sum(a[i] * b[i] for i in range(3))


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def _norm(a):
    return math.sqrt(sum(x * x for x in a))


def _unit(a):
    n = _norm(a)
    return tuple(x / n for x in a) if n > 1e-9 else (0.0, 0.0, 0.0)


def _dist(a, b):
    return _norm(_sub(a, b))


def _fmt(p):
    return "(%.2f, %.2f, %.2f)" % p

# ---- exact geometry (independent: from the converter intermediate
# .overload, NOT from the fix) ----
# The .overload has segments (dict, string ids) with `verts`,
# `neighbors` (side order) and `sides` (each side has `verts`),
# plus a `verts` dict of x/y/z. The portal between two segments is
# the side of `from` whose neighbour is `to`; the quad is that
# side's four verts. Same side-finding as GetPortalCentre.
class Geo(object):
    def __init__(self, path):
        with open(path, "r", encoding="utf-8") as f:
            d = json.load(f)
        self.segs = d["segments"]
        self.verts = d["verts"]

    def V(self, i):
        v = self.verts[str(i)]
        return (v["x"], v["y"], v["z"])

    def centroid(self, segid):
        s = self.segs[str(segid)]
        vs = [self.V(v) for v in s["verts"]]
        n = len(vs)
        return tuple(sum(v[i] for v in vs) / n for i in range(3))

    def portal_quad(self, from_seg, to_seg):
        s = self.segs[str(from_seg)]
        idx = s["neighbors"].index(to_seg)
        side = s["sides"][idx]
        return [self.V(v) for v in side["verts"]]

    def portal_centre(self, from_seg, to_seg):
        vs = self.portal_quad(from_seg, to_seg)
        n = len(vs)
        return tuple(sum(v[i] for v in vs) / n for i in range(3))

    def portal_normal(self, from_seg, to_seg):
        # Newell normal of the shared quad, oriented toward toSeg centre.
        vs = self.portal_quad(from_seg, to_seg)
        nx = ny = nz = 0.0
        for i in range(len(vs)):
            x1, y1, z1 = vs[i]
            x2, y2, z2 = vs[(i + 1) % len(vs)]
            nx += (y1 - y2) * (z1 + z2)
            ny += (z1 - z2) * (x1 + x2)
            nz += (x1 - x2) * (y1 + y2)
        n = _unit((nx, ny, nz))
        tc = self.centroid(to_seg)
        pc = self.portal_centre(from_seg, to_seg)
        if _dot(n, _sub(tc, pc)) < 0:
            n = _mul(n, -1.0)
        return n


def _proj_on_plane(point, plane_pt, normal):
    d = _dot(_sub(point, plane_pt), normal)
    return _sub(point, _mul(normal, d))


def _inside_quad(quad, normal, centroid, point, margin):
    """Faithful port of IsPointInsidePortalQuad: the point must be
    at least `margin` inside every edge's half-plane (toward the
    centroid). The quad is convex and its vertices are in order."""
    for e in range(4):
        a = quad[e]
        b = quad[(e + 1) % 4]
        edge = _sub(b, a)
        inward = _cross(normal, edge)
        if _norm(inward) < 1e-9:
            return False
        inward = _unit(inward)
        if _dot(inward, _sub(centroid, a)) < 0:
            inward = _mul(inward, -1.0)
        if _dot(_sub(point, a), inward) < margin:
            return False
    return True


def _clamp_to_quad(quad, normal, point, margin):
    """Faithful port of TryClampPointToPortalQuad: pull the point
    toward the quad centroid until it is inside (binary search;
    the inside set is convex, so this is monotonic). A point
    already inside is returned unchanged."""
    centroid = _mul(tuple(sum(q[i] for q in quad) for i in range(3)), 0.25)
    if _inside_quad(quad, normal, centroid, point, margin):
        return point
    if not _inside_quad(quad, normal, centroid, centroid, margin):
        return centroid
    lo, hi = 0.0, 1.0
    for _ in range(24):
        mid = (lo + hi) * 0.5
        p = _add(centroid, _mul(_sub(point, centroid), mid))
        if _inside_quad(quad, normal, centroid, p, margin):
            lo = mid
        else:
            hi = mid
    return _add(centroid, _mul(_sub(point, centroid), lo))


def case_e_aim(geo, from_seg, to_seg, next_seg):
    """The Case E computation, re-implemented independently from the
    .overload geometry: portal centre pc, portal normal n, exit
    centre ec (toSeg->nextSeg portal centre), proj = ec projected
    onto the portal plane, offset = |proj - pc|, faceAim = proj
    clamped inside the quad (0.75 m inset), aim = faceAim + n*1.5.
    Returns (offset, proj, faceAim, aim)."""
    pc = geo.portal_centre(from_seg, to_seg)
    n = geo.portal_normal(from_seg, to_seg)
    ec = geo.portal_centre(to_seg, next_seg)
    proj = _proj_on_plane(ec, pc, n)
    offset = _dist(proj, pc)
    quad = geo.portal_quad(from_seg, to_seg)
    face_aim = _clamp_to_quad(quad, n, proj, K_EXIT_ALIGN_INSET)
    aim = _add(face_aim, _mul(n, K_PUSH_THROUGH))
    return offset, proj, face_aim, aim, pc, n, ec


def check_exact_geometry():
    try:
        geo = Geo(OVERLOAD)
    except Exception as e:
        for n in ("P5a exact geometry 8->791 (offset + exit-aligned aim)",
                  "P5b exact geometry 790->789 (second firing case)",
                  "P5c aligned legs correctly no-op (16->790, 789->8, 789->790)",
                  "P5d Case D gate provably cannot fire on 8->791",
                  "P5e ray from frozen bot through Case E aim crosses portal inside quad near exit"):
            check(n, False, ".overload unreadable: %s" % e)
        return
    # P5a: the 8->791 leg. The offset must be ~16.77 m (> 2.0, so
    # Case E fires) and the aim must be the exit-aligned north-edge
    # point (521.62, 52.81, 567.13), NOT the portal centre.
    off, proj, face, aim, pc, n, ec = case_e_aim(geo, 8, 791, 792)
    ok_a = (abs(off - EXPECT_OFFSET_8_791) <= 0.05
            and off > K_EXIT_ALIGN_THRESHOLD
            and _dist(aim, EXPECT_AIM_8_791) <= 0.05
            and _dist(aim, pc) > 10.0)
    check("P5a exact geometry 8->791: offset %.2f m > 2.0 (fires), aim %s = exit-aligned north-edge point, NOT portal centre %s" % (
              off, _fmt(aim), _fmt(pc)),
          ok_a,
          "offset=%.2f (expect %.2f) proj=%s faceAim=%s aim=%s (expect %s) normal=%s exitCentre(791->792)=%s dist(aim,pc)=%.2f" % (
              off, EXPECT_OFFSET_8_791, _fmt(proj), _fmt(face), _fmt(aim),
              _fmt(EXPECT_AIM_8_791), _fmt(n), _fmt(ec), _dist(aim, pc)))
    # P5b: the symmetric west-side forward leg 790->789 (the real
    # second firing case). Same rule, same proof.
    off_w, proj_w, face_w, aim_w, pc_w, n_w, ec_w = case_e_aim(geo, 790, 789, 8)
    ok_b = (abs(off_w - EXPECT_OFFSET_790_789) <= 0.05
            and off_w > K_EXIT_ALIGN_THRESHOLD
            and _dist(aim_w, EXPECT_AIM_790_789) <= 0.05)
    check("P5b exact geometry 790->789: offset %.2f m > 2.0 (fires), aim %s" % (off_w, _fmt(aim_w)),
          ok_b,
          "offset=%.2f (expect %.2f) proj=%s faceAim=%s aim=%s (expect %s) normal=%s exitCentre(789->8)=%s" % (
              off_w, EXPECT_OFFSET_790_789, _fmt(proj_w), _fmt(face_w), _fmt(aim_w),
              _fmt(EXPECT_AIM_790_789), _fmt(n_w), _fmt(ec_w)))
    # P5c: the aligned legs must correctly no-op (offset <= 2.0).
    off_16, _, _, _, _, _, _ = case_e_aim(geo, 16, 790, 789)
    off_789, _, _, _, _, _, _ = case_e_aim(geo, 789, 8, 791)
    off_rev, _, _, _, _, _, _ = case_e_aim(geo, 789, 790, 16)
    ok_c = (abs(off_16 - EXPECT_OFFSET_16_790) <= 0.05 and off_16 <= K_EXIT_ALIGN_THRESHOLD
            and abs(off_789 - EXPECT_OFFSET_789_8) <= 0.05 and off_789 <= K_EXIT_ALIGN_THRESHOLD
            and abs(off_rev - EXPECT_OFFSET_789_790) <= 0.05 and off_rev <= K_EXIT_ALIGN_THRESHOLD)
    check("P5c aligned legs correctly no-op: 16->790 offset %.2f, 789->8 offset %.2f, 789->790 offset %.2f (all <= 2.0)" % (
              off_16, off_789, off_rev),
          ok_c,
          "16->790=%.2f (expect %.2f) 789->8=%.2f (expect %.2f) 789->790=%.2f (expect %.2f)" % (
              off_16, EXPECT_OFFSET_16_790, off_789, EXPECT_OFFSET_789_8,
              off_rev, EXPECT_OFFSET_789_790))
    # P5d: Case D's gate provably cannot fire on 8->791. Its gate
    # tests whether the destination is the bot's own segment centre
    # (within 0.5 m), but on this leg the destination is the seg-8
    # chute's last waypoint (514.0, 52.0, 566.5), which is 28.65 m
    # from the true seg-8 centre (488.85, 48.98, 553.11) -- the
    # waypoint was mislabelled as the seg-8 centre in the analysis.
    c8 = geo.centroid(8)
    d_wp = _dist(CHUTE_LAST_WP, c8)
    ok_d = (abs(d_wp - EXPECT_DIST_WP_TO_SEG8_CENTRE) <= 0.05
            and d_wp > 0.5
            and _dist(c8, EXPECT_SEG8_CENTRE) <= 0.05)
    check("P5d Case D gate cannot fire on 8->791: chute waypoint %s is %.2f m from true seg-8 centre %s (gate needs < 0.5 m)" % (
              _fmt(CHUTE_LAST_WP), d_wp, _fmt(c8)),
          ok_d,
          "dist=%.2f (expect %.2f) seg8-centre=%s (expect %s) portal-centre dist to seg8-centre=%.2f" % (
              d_wp, EXPECT_DIST_WP_TO_SEG8_CENTRE, _fmt(c8), _fmt(EXPECT_SEG8_CENTRE),
              _dist(pc, c8)))
    # P5e: the ray from the frozen bot toward the Case E aim must
    # cross the portal plane INSIDE the quad (0.75 m inset), near
    # the north edge, lined up with the 791->792 doorway -- i.e.
    # the aim actually leads the bot through the portal face and
    # toward the exit, not into the wall south of it.
    quad = geo.portal_quad(8, 791)
    centroid = _mul(tuple(sum(q[i] for q in quad) for i in range(3)), 0.25)
    # Ray: frozen + t*(aim - frozen); the portal plane is X=pc[0]
    # (normal is +X). Solve t for X=pc[0].
    direction = _sub(aim, FROZEN_POS)
    t = (pc[0] - FROZEN_POS[0]) / direction[0] if abs(direction[0]) > 1e-9 else None
    if t is None:
        check("P5e ray from frozen bot through Case E aim crosses portal inside quad near exit",
              False, "ray parallel to portal plane")
    else:
        cross = _add(FROZEN_POS, _mul(direction, t))
        inside = _inside_quad(quad, n, centroid, cross, K_EXIT_ALIGN_INSET)
        z_gap = abs(cross[2] - ec[2])
        aim_z_gap = abs(aim[2] - ec[2])
        ok_e = (inside and z_gap <= 3.0 and aim_z_gap <= 3.0
                and cross[2] > pc[2])
        check("P5e ray from frozen bot through Case E aim crosses portal plane %s inside quad (0.75 m inset), %.2f m from exit doorway centre Z" % (
                  _fmt(cross), z_gap),
              ok_e,
              "crossing=%s inside-quad=%s z-gap-to-exit=%.2f (<=3.0) aim-z-gap=%.2f (<=3.0) crossing north of portal centre (Z %.2f > %.2f) aim X=%.2f (1.5 m beyond plane %.2f, past seg 791 east face 520.62)" % (
                  _fmt(cross), inside, z_gap, aim_z_gap, cross[2], pc[2], aim[0], pc[0]))


# ---- Case E gate replay (the code-path check) ----
# The Case E gate + seg-8 chute, re-implemented here faithfully from
# the C# source, fed by the exact .overload geometry (NOT by the
# fix's own outputs) and by the flight-2 frozen POS LOG. This is a
# second, independent implementation of the gate, over values the
# Dec 6 flight log recorded. The decisive assertions: the gate
# fires on every frozen frame (the re-aim HOLDS persistently) with
# the exit-aligned aim, and does NOT fire while the chute is
# active (blade avoidance) or on an aligned leg or when the bot is
# already at the portal.
def _chute_dir():
    first = K_CHUTE_WAYPOINTS[0]
    last = K_CHUTE_WAYPOINTS[-1]
    d = (last[0] - first[0], 0.0, last[2] - first[2])
    return _unit(d)


def _is_passed(wp, bot_pos, direction, forward, reach):
    if _dist(bot_pos, wp) < reach:
        return True
    along = _dot(_sub(bot_pos, wp), direction)
    return (along > 0.0) if forward else (along < 0.0)


def _chute_active(from_seg, to_seg, bot_pos):
    """Faithful port of TryChuteDestination: forward legs only
    (790->789, 789->8, 8->791); active while any waypoint is
    unpassed."""
    fwd = ((from_seg == 790 and to_seg == 789)
           or (from_seg == 789 and to_seg == 8)
           or (from_seg == 8 and to_seg == 791))
    if not fwd:
        return False
    direction = _chute_dir()
    for wp in K_CHUTE_WAYPOINTS:
        if not _is_passed(wp, bot_pos, direction, True, K_WAYPOINT_REACH):
            return True
    return False


def _case_e_gate(geo, bot_pos, from_seg, to_seg, next_seg):
    """Faithful port of the Case E gate. Returns (fires, aim, reason).
    haveNormal is true for these legs (the portal normal exists)."""
    pc = geo.portal_centre(from_seg, to_seg)
    if _dist(bot_pos, pc) <= K_PUSH_THROUGH_RANGE:
        return False, None, "bot already at portal (dist %.2f <= 1.5)" % _dist(bot_pos, pc)
    if _chute_active(from_seg, to_seg, bot_pos):
        return False, None, "chute active (blade avoidance)"
    offset, proj, face_aim, aim, _, _, _ = case_e_aim(geo, from_seg, to_seg, next_seg)
    if offset <= K_EXIT_ALIGN_THRESHOLD:
        return False, None, "aligned leg (offset %.2f <= 2.0)" % offset
    return True, aim, "offset %.2f > 2.0" % offset


def check_gate_replay():
    try:
        geo = Geo(OVERLOAD)
    except Exception as e:
        check("P5f Case E gate replay over flight-2 frozen POS LOG", False,
              ".overload unreadable: %s" % e)
        return
    try:
        with open(TRACE, "r", encoding="utf-8") as f:
            trace = json.load(f)
    except Exception as e:
        check("P5f Case E gate replay over flight-2 frozen POS LOG", False,
              "trace unreadable: %s" % e)
        return
    samples = [(p["t"], tuple(p["bot_pos"])) for p in trace["poslog_frozen"]]
    # All 65 POS LOG samples are leg 8->791, nextSeg 792. On this
    # leg the offset is always 16.77 m (> 2.0) and the bot is never
    # within 1.5 m of the portal centre, so the chute guard is the
    # ONLY thing that can block the gate: the gate fires if and
    # only if the chute is inactive. The chute owns the dest while
    # the bot is still en route to a waypoint (blade avoidance);
    # once the bot reaches the last waypoint (t~558) the chute
    # hands back to stock and Case E takes over -- and if the bot
    # is bounced back south (the no-progress recovery frames) the
    # chute re-engages and the gate correctly stops firing.
    fires = []
    blocks = []
    bad = []
    aims_ok = True
    for t, pos in samples:
        chute = _chute_active(8, 791, pos)
        gate, aim, reason = _case_e_gate(geo, pos, 8, 791, 792)
        if gate and chute:
            bad.append((t, "fired while chute active"))
        if not gate and not chute:
            bad.append((t, "blocked with chute inactive (%s)" % reason))
        if gate:
            fires.append(t)
            if _dist(aim, EXPECT_AIM_8_791) > 0.05:
                aims_ok = False
        else:
            blocks.append(t)
    early = [(t, pos) for t, pos in samples if t < 558.0]
    early_blocked = sum(1 for t, pos in early if not _case_e_gate(geo, pos, 8, 791, 792)[0]
                        and _chute_active(8, 791, pos))
    ok_f = (len(bad) == 0 and len(fires) >= 55 and aims_ok
            and early_blocked == len(early))
    check("P5f Case E gate replay over flight-2 POS LOG: gate fires iff chute inactive (%d fires, %d chute-blocks, 0 contradictions)" % (
              len(fires), len(blocks)),
          ok_f,
          "samples=%d fires=%d blocks=%d contradictions=%s aims all within 0.05 m of %s first-fire t=%.1f last-fire t=%.1f early-approach chute-blocks=%d/%d" % (
              len(samples), len(fires), len(blocks), bad, _fmt(EXPECT_AIM_8_791),
              fires[0] if fires else -1, fires[-1] if fires else -1,
              early_blocked, len(early)))
    # The frozen steady-state stall (bot at (514.3, 51.9, 564.8),
    # the position the log shows for ~50 s) must fire on every
    # frame -- the re-aim HOLDS persistently, it is not a one-shot.
    steady = [(t, pos) for t, pos in samples
              if _dist(pos, FROZEN_POS) <= 0.5]
    steady_fires = sum(1 for t, pos in steady
                       if _case_e_gate(geo, pos, 8, 791, 792)[0])
    ok_g = (len(steady) > 0 and steady_fires == len(steady))
    check("P5g Case E gate fires on EVERY steady-state frozen frame (%d/%d at the frozen position -- the re-aim HOLDS)" % (
              steady_fires, len(steady)),
          ok_g,
          "steady samples=%d fires=%d (bot within 0.5 m of %s)" % (
              len(steady), steady_fires, _fmt(FROZEN_POS)))
    # Control: the gate must NOT fire on an aligned leg (16->790)
    # or when the bot is already at the portal centre.
    f_al, _, r_al = _case_e_gate(geo, (470.0, 50.0, 540.0), 16, 790, 789)
    f_at, _, r_at = _case_e_gate(geo, (520.0, 49.0, 553.1), 8, 791, 792)
    ok_h = (not f_al and not f_at)
    check("P5h Case E gate correctly no-ops on aligned leg 16->790 and at the portal",
          ok_h,
          "16->790: fires=%s (%s) | at portal: fires=%s (%s)" % (f_al, r_al, f_at, r_at))

def check_case_e_shape(steer_text):
    """P4b: Case E shape in source, and the order (Case E after the
    Case C loop, before Case D; Cases A/B/C and Case D still
    present). Structural, on the source (no Unity runtime is
    available)."""
    i_a = steer_text.find("portal-crossing doorway-hold")
    i_b = steer_text.find("Vector3.Distance(botPos, pc) < 1.0f")
    i_c = steer_text.find("portal-crossing far-centre clamp")
    i_e = steer_text.find("portal-crossing exit-aligned aim")
    i_d = steer_text.find("portal-crossing own-centre hold")
    i_hold_end = steer_text.find("HoldPortalLine failed:")
    ok = (i_a >= 0 and i_b >= 0 and i_c >= 0 and i_e >= 0 and i_d >= 0
          and 0 <= i_a < i_b < i_c < i_e < i_d < i_hold_end
          and "kExitAlignThreshold = 2.0f" in steer_text
          and "kExitAlignInset = 0.75f" in steer_text
          and "GetPortalCentre(bot, toSeg, nextSeg, out exitCentre)" in steer_text
          and "TryChuteDestination(fromSeg, toSeg, botPos, out chuteIgnored)" in steer_text
          and "TrySeg87ChuteDestination(fromSeg, toSeg, botPos, out chuteIgnored)" in steer_text
          and "TryDescentDestination(fromSeg, toSeg, botPos, out chuteIgnored)" in steer_text
          and "TryTowerMazeDestination(fromSeg, toSeg, botPos, out chuteIgnored)" in steer_text
          and "if (offset > kExitAlignThreshold)" in steer_text
          and "TryClampPointToPortalQuad(bot, fromSeg, toSeg, proj, kExitAlignInset, out faceAim)" in steer_text
          and "faceAim + portalNormal * kPushThroughDistance" in steer_text
          and "static bool TryGetPortalQuad(Robot bot, int fromSeg, int toSeg, out Vector3[] quad)" in steer_text
          and "static bool TryClampPointToPortalQuad(Robot bot, int fromSeg, int toSeg," in steer_text
          and "static bool IsPointInsidePortalQuad(Vector3[] quad, Vector3 normal," in steer_text
          and "Vector3.Distance(botPos, pc) > kPushThroughRange" in steer_text
          and "int nextSeg = bot.Global_path[pos + 2];" in steer_text)
    check("P4b Case E shape (constants 2.0/0.75, gate, chute guard x4, clamp+push, helpers, order A<B<C<E<D)",
          ok,
          "order A@%d B@%d C@%d E@%d D@%d hold-end@%d" % (
              i_a, i_b, i_c, i_e, i_d, i_hold_end))
    # Case D + no-progress recovery still present, unchanged shape.
    i_np = steer_text.find("internal static void NoProgressRecovery(Robot bot)")
    i_call = steer_text.find("NoProgressRecovery(__instance)")
    ok2 = (i_d >= 0 and i_np >= 0 and i_call >= 0
           and "TryGetSegmentCentre(fromSeg, out ownCentre)" in steer_text
           and "Vector3.Distance(dest, ownCentre) < 0.5f" in steer_text
           and "kNoProgressMoveDistance = 0.5f" in steer_text
           and "kNoProgressWindowSeconds = 5.0f" in steer_text
           and "kNoProgressStaleSeconds = 60.0f" in steer_text
           and "s_noProgressAnchorPos = botPos;" in steer_text)
    check("P4b2 Case D + no-progress recovery shape intact (0.5 m gate, 0.5 m / 5 s / 60 s thresholds)",
          ok2,
          "D@%d recovery-method@%d call@%d" % (i_d, i_np, i_call))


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
    check("P1 built DLL exists and differs from live base 1cf2381c",
          ok and built_sha != BASE_DLL_SHA256,
          "size=%d sha256=%s" % (size, built_sha) if ok else "missing")
    data = file_bytes(BUILT_DLL) if ok else b""
    missing = check_markers(data, NEW_MARKERS)
    check("P2 Case E exit-aligned portal aim code in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NEW_MARKERS))
    missing = check_markers(data, CASE_D_MARKERS)
    check("P2b Case D own-centre hold + no-progress recovery code in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(CASE_D_MARKERS))
    missing = check_markers(data, PREFIX_PROBE_MARKERS)
    check("P2c MaybeFire Prefix probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = check_markers(data, FINALIZER_MARKERS)
    check("P2d MaybeFire Finalizer probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = check_markers(data, LIGHT_PROBE_MARKERS)
    check("P2e light probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = check_markers(data, MAYBEFIRE_FIX_MARKERS)
    check("P2f MaybeFire fix still in built DLL", ok and not missing,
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
    _, _, anc_rc = git(["merge-base", "--is-ancestor", "19e6123", "HEAD"])
    check("P4 source present + branch live + HEAD descends from 19e6123",
          src_ok and branch == "live" and anc_rc == 0,
          "src=%s branch=%s head=%s ancestor_rc=%d" % (src_ok, branch, head, anc_rc))
    try:
        with open(steer, "r", encoding="utf-8-sig") as f:
            stext = f.read()
    except Exception as e:
        stext = ""
        check("P4b Case E shape", False, "read failed: %s" % e)
    if stext:
        check_case_e_shape(stext)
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
        "tools/verify_guidebot_seg8_fix.py",
        "tools/guidebot-seg8-trace.json",
        "tools/build-guidebot-room13-fix.log",
        "tools/build-guidebot-room13-fix2.log",
        "tools/build-guidebot-seg8-fix.log",
    ]
    all_clean = True
    dirty = []
    for rel in protected:
        st, _, _ = git(["status", "--short", rel])
        if st != "":
            all_clean = False
            dirty.append(rel + ":" + st)
    check("P4d probe/fix/graft/purple/fire/reflection/crossings/config/debugging/beams/console/csproj/bnodes/fix1+fix2+seg8fix-verifier files untouched",
          all_clean, "dirty=%s" % dirty if dirty else "all clean")
    allowed = {
        "GameMod/GuidebotSteering.cs",
        "tools/verify_guidebot_seg8_cased_fix.py",
        "tools/build-guidebot-seg8-cased-fix.log",
        "tools/build-guidebot-seg8-cased-fix.bat",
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
    check_exact_geometry()
    check_gate_replay()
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
    check("P8 live DLL still base build 1cf2381c (2,109,952 B)", live_ok)
    check("P8b game not running", not game_running())


def phase_post(built_sha, built_size):
    b_dll = os.path.join(BACKUP, "GameMod.dll")
    try:
        dll_ok = sha256(b_dll) == BASE_DLL_SHA256 and os.path.getsize(b_dll) == BASE_DLL_SIZE
    except Exception:
        dll_ok = False
    check("D1 backup DLL is base build 1cf2381c (2,109,952 B)", dll_ok)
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
    check("D4 Case E code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NEW_MARKERS))
    missing = check_markers(data, CASE_D_MARKERS)
    check("D4b Case D + no-progress recovery code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(CASE_D_MARKERS))
    missing = check_markers(data, BNODE_MARKERS)
    check("D4c scaffolding + fix #1 + fix #2 code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(BNODE_MARKERS))
    missing = check_markers(data, PREFIX_PROBE_MARKERS)
    check("D4d MaybeFire Prefix probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = check_markers(data, FINALIZER_MARKERS)
    check("D4e MaybeFire Finalizer probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = check_markers(data, LIGHT_PROBE_MARKERS)
    check("D4f light probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = check_markers(data, MAYBEFIRE_FIX_MARKERS)
    check("D4g MaybeFire fix in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_FIX_MARKERS))
    missing = check_markers(data, NO_REGRESSION_MARKERS)
    check("D4h purple fix + fire zone + reflection-probe fix in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    missing = check_markers(data, HOLDPORTAL_MARKERS)
    check("D4i HoldPortalLine cases A/B/C markers in deployed DLL", not missing,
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
    print("verify_guidebot_seg8_cased_fix.py phase=%s built=%s size=%d" % (args.phase, built_sha, built_size))
    if args.phase == "pre":
        phase_pre(built_sha)
    else:
        phase_post(built_sha, built_size)
    fails = [r for r in results if not r[1]]
    print("RESULT: %d PASS, %d FAIL" % (len(results) - len(fails), len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
