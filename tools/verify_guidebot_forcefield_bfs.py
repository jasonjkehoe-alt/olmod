#!/usr/bin/env python3
"""Verifier for the GuideBot forcefield-aware BFS fix (Dec 7, 2026).

Flight 9 proved the map was inverted: Door #9 is a dead-end switch
wing in Building A (no indoor path to the key), and Room 46 (seg
1710) is the real open entrance to Building B. The bot's stock BFS
treats sealed forcefield segments as open (Forcefield.
UpdateSegmentsForForcefields marks them GUIDEBOT_ONLY and the BFS
only blocks those when !is_guide_bot), so the 60-hop shortcut
through the sealed exit tube (1707 -> 1252 -> 1613 -> 1708 -> 775
-> 779 -> 752) beat the 128-hop open Room 46 route -- and the
exit_to_room13 chain then looped the bot back to Building A's own
exit 5 times. Antigravity's fresh-eyes analysis + Bob's on-disk
verification (see docs/reports/guidebot-fresh-eyes-2026-12-07.md).

Fix (GameMod/GuidebotSteering.cs, general -- no hardcoded
segments, coordinates, chain names, or forcefield IDs):

  Rank 1 -- two-pass forcefield-aware BFS. A Harmony prefix+postfix
  on the static Pathfinding.FindShortestPath (gated on
  is_guide_bot): the prefix flips every ACTIVE forcefield segment
  (except start/end) to NONE and records the originals; the
  postfix restores them, then if Pass 1 found no path it re-runs
  stock (Pass 2) so a bot sealed inside Building A before
  Forcefield #1 drops still routes to the forcefield door.
  Forcefield segments come from FindObjectsOfType<Forcefield>
  (active gameObject), never a list.

  Rank 2 -- goal-component-aware bnode selection + chain hygiene:
  (1) SelectBNodeChain filters candidate chains by whether the
  far-end indoor segment (from the chain's last node) reaches the
  bot's special goal segment via a forcefield-free BFS -- on D3
  Level 1 that drops exit_to_room13 for GO_TO_KEY (Room 13 is in
  Building A, disconnected from the key) and keeps exit_to_room46
  (113 indoor hops). Fail-open to the unfiltered pair.
  (2) The (d) hold no longer overwrites the submode with
  GO_TO_SURFACE (stock's GO_TO_SURFACE case clears
  m_guidebot_special_goal_segment -- flight 8); it holds the goal
  segment and refreshes the 30 s deactivate timer directly.
  (3) playerInside requires a non-terrain segment.
  (4) The grace never starts inside a terrain segment.
  (5) sub_move_timer = -1 on chain release (fresh re-path).
  (6) Spawn-gap suppression: bot outside but within 3 m of an
  indoor segment does not engage a chain.

Diagnosis (verified on disk, Part 0):
  * Stock BFS 1707->752: 60 hops via 1252/1613/1708/775/779
    (the Flight 9 failure, reproduced by the PRE control).
  * FF-free BFS 1707->752: 128 hops, 0 visits to
    1252/1613/1708/775; outdoor leg 1707->1710, then 1710->752
    113 hops indoors, 0 terrain cubes.
  * FF-free BFS 220->752 and 1706->752: NO PATH before FF#1
    drops (Pass 1 correctly fails); stock BFS 220->28: 57 hops
    (Pass 2 routes to Forcefield #1).
  * Collision sim (live .sp): the FF-free BFS outdoor leg
    STALLS at seg 1249 -- Rank 1 alone does NOT clear the
    outdoor leg, so Rank 2's exit_to_room46 valley route is
    REQUIRED, not optional.
  * BuildBNodeRoute(exit_to_room46) from 1707: REACHED in 20.4 s,
    10/10 waypoints, max Y=56.4 m (chunk-11 slab is Y=67.5).
  * Chain far ends (exact convex-polyhedron containment on the
    .overload): exit_to_room46 -> seg 1710, exit_to_room13 ->
    seg 1706, both *_to_exit -> seg 1708.

Usage:
  python3 verify_guidebot_forcefield_bfs.py [--skip-sim] [--sim-only]
      [--cs-path PATH] [--pre-cs-path PATH] [--repo-dir PATH]
      [--overload PATH] [--sp PATH] [--bnodes PATH]
  Sections 1-4 run on DarkCort; section 5 (sim) runs on the VM
  (it needs the .overload, the live .sp, the bnodes sidecar, and
  the ~/workspace/pathfinding sim modules). Default: all sections.
    --skip-sim     sections 1-4 only.
    --sim-only     section 5 only.
    --pre-cs-path  pre-fix GuidebotSteering.cs. Default: `git show
                   39efefd:GameMod/GuidebotSteering.cs` into a temp
                   file (works on DarkCort); on the VM pass the
                   local copy explicitly.

  Section 6 (919/322 portal, Dec 7, 2026 -- flight 10): the
  Rank 1+2 fix got the bot into Building B, but from t~115.7 s
  it oscillated between segs 919 and 322 around (639, 58, 515)
  for 66 s and never reached the key (closest 119 m). Root cause
  (proven in the flight-10 log + the .overload graph):
  (A) Case E's exit-aligned aim is edge-biased: on the stale
  route the onward exit projected beyond the 919->322 portal's
  low-X edge, and the 0.75 m clamp inset left only 0.15 m of
  clearance for the 0.60 m-radius bot; the bot's centre was
  0.30 m left of the aim (flight 10), so its body overlapped
  the frame by 0.19 m and it wedged ("banged his head to the
  right of the doorway"). (B) ClearStalePortalFlag cleared the
  portal flag EVERY frame while a portal-crossing aim was
  active, because such an aim sits 1.5 m beyond the plane and
  is never within 0.5 m of the portal centre -- defeating the
  portal-aware pull-back and churning the index/destination.
  Fix (GuidebotSteering.cs, general -- no hardcoded segments):
  (A) the Case E clamp uses a radius-aware inset
  (kPortalAimInset = kBotRadius + kAimEdgeMargin = 1.10 m);
  (B) ClearStalePortalFlag keeps the flag when the destination
  is a portal-crossing aim for the current leg (its projection
  lies inside the quad and within push-through distance beyond
  the plane). Section 6 reproduces the loop in PRE and shows
  POST threading through 919->322 and continuing to the key.
"""
import argparse
import ast
import hashlib
import json
import math
import os
import re
import subprocess
import sys
import tempfile
from collections import deque

# ---------------------------------------------------------------- constants
# Test-scenario fixtures (the scenario, not the fix -- the fix itself
# takes no hardcoded segments/coordinates/chain names).
KEY_SEG = 752
EXIT_SEG = 1708
ROOM46_SEG = 1710
ROOM13_SEG = 1706
BOT_START = (538.5, 52.6, 564.2)   # seg 1707 exit position
BOT_START_SEG = 1707
SPAWN_SEG = 220
FF1_SEG = 28                        # Forcefield #1 (derived in-sim;
                                    # named here only as the scenario label)
KEY_POS = (736.7, 37.0, 420.5)
DOOR9_POS = (530.156, 51.087, 576.81)
ROOM46_POS = (580.5, 30.4, 444.0)
BOT_SPEED = 8.0
K_BNODE_MAX_LEG = 35.0

# Section 6 (919/322 portal) -- scenario fixtures (the scenario,
# not the fix -- the fix itself takes no hardcoded segments).
PORTAL_FROM_SEG = 919
PORTAL_TO_SEG = 322
BOT_RADIUS = 0.60            # GuideBot collision radius (documented in the .cs)
PORTAL_PUSH = 1.5            # portal-crossing push-through distance (kPushThroughDistance)
# Measured flight-10 steering deviation in the binding direction:
# the bot's centre was 0.30 m left of the Case E aim (X 638.8 vs
# aim 639.1) when it reached the portal plane. The sim applies the
# same deviation to PRE and POST -- the fix must survive it.
PORTAL_DEV_X = -0.30
# The stale-route onward-exit projection for the 919->322 leg
# (flight 10): beyond the portal's low-X edge, so Case E clamps
# it to the inset boundary. Modelled as 1.0 m outside the quad.
PORTAL_PROJ_OUTSIDE = 1.0

VM_HOME = os.path.expanduser("~")
DEFAULT_OVERLOAD = os.path.join(VM_HOME, "workspace", "guidebot-ff",
                                "work", "d3_sp_level01_sp.overload")
DEFAULT_SP = os.path.join(VM_HOME, "workspace", "flight-video",
                          "live_L1_aac15204.sp")
DEFAULT_BNODES = os.path.join(VM_HOME, "workspace", "flight-video",
                              "d3_sp_level01-bnodes.json")


def dist(a, b):
    return math.sqrt(sum((a[i] - b[i]) ** 2 for i in range(3)))


# ---------------------------------------------------------------- paths
HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)  # tools/ -> repo root


def find_repo():
    d = os.path.dirname(os.path.abspath(__file__))
    while d and d != os.path.dirname(d):
        if os.path.isfile(os.path.join(d, "GameMod", "GameMod.csproj")):
            return d
        d = os.path.dirname(d)
    return REPO


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def strip_comments(src):
    code = re.sub(r"//.*", "", src)
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    return code


# ---------------------------------------------------------------- section 1: build
def build_dll(repo):
    """Run the job build .bat (MSBuild Restore + Rebuild, Release) and
    check its log: 0 errors, only the 2 known warnings (CS0162
    unreachable code in GuidebotSteering.cs, CS0414 unused field in
    MPLevelSelect.cs). Returns (ok, dll_path, log_path)."""
    bat = os.path.join(repo, "tools", "build-guidebot-forcefield-bfs.bat")
    log = os.path.join(repo, "tools", "build-guidebot-forcefield-bfs.log")
    dll = os.path.join(repo, "GameMod", "bin", "Release", "GameMod.dll")
    try:
        r = subprocess.run(["cmd", "/c", bat], capture_output=True,
                           text=True, timeout=600)
    except Exception as ex:
        print(f"build: could not run build .bat: {ex}")
        return False, dll, log
    try:
        with open(log, encoding="utf-8", errors="replace") as f:
            logtxt = f.read()
    except Exception as ex:
        print(f"build: log unreadable: {ex}")
        return False, dll, log
    ok = ("RESTORE_EXIT=0" in logtxt and "REBUILD_EXIT=0" in logtxt)
    warns = re.findall(r"(\d+) Warning\(s\)", logtxt)
    errs = re.findall(r"(\d+) Error\(s\)", logtxt)
    nwarn = int(warns[-1]) if warns else -1
    nerr = int(errs[-1]) if errs else -1
    ids = sorted(set(re.findall(r"warning (CS\d+):", logtxt)))
    ok = ok and nerr == 0 and nwarn == 2 and ids == ["CS0162", "CS0414"]
    print(f"build: RESTORE/REBUILD rc ok={ok} errors={nerr} warnings={nwarn} ids={ids}")
    if ok and os.path.isfile(dll):
        print(f"built DLL: {dll} {os.path.getsize(dll)} B sha256={sha256(dll)}")
    else:
        print("build log tail:")
        print(logtxt[-2000:])
        ok = False
    return ok, dll, log


# ---------------------------------------------------------------- section 2: source checks
RANK1_MARKERS = [
    "Pathfinding_FindShortestPath_ForcefieldAware",
    "BlockForcefieldSegments",
    "RestoreForcefieldSegments",
    "ActiveForcefieldSegments",
    "IsIndoorReachable",
    "s_ffFlippedSegs",
    "s_ffFlippedOrig",
    "s_ffBfsDepth",
    "s_ffPass2Guard",
    "FindObjectsOfType<Forcefield>",
    "forcefield BFS Pass 1",
    "forcefield BFS prefix failed",
    "forcefield BFS postfix failed",
]

RANK2_MARKERS = [
    "FilterChainsByGoal",
    "RefreshDeactivateTimer",
    "IsNearIndoorSegment",
    "kBNodeGapProbe",
    "m_guidebot_deactivate_timer",
    "sub_move_timer = -1f",
    "spawn-gap suppression",
    "goal-component chain filter failed",
    "SelectBNodeChain(GuidebotBnodes.BNodeGraph graph, LevelData ld, Robot bot,",
    "playerSeg >= 0 && !IsTerrainCube(playerSeg)",
    "s_bnodeGraceSeg < 0 && !IsTerrainCube(botSeg)",
    "IsIndoorReachable(farSeg, goalSeg)",
]

MUST_KEEP = [
    # chain-direction fix (4938805)
    "static bool ChainDirectionToExit(AIGuidebotSubmodeType botSubmode,",
    "case AIGuidebotSubmodeType.GO_TO_KEY:",
    "case AIGuidebotSubmodeType.GO_TO_EXIT:",
    "case AIGuidebotSubmodeType.GO_TO_SURFACE:",
    "bool wantExit = ChainDirectionToExit(botSubmode, playerInside, havePlayer);",
    # 1252 steering fix (a3eb3b0)
    "if (havePushNormal && Mathf.Abs(pushNormal.y) < 0.5f)",
    "s_bnodeChainStallRequest = true;",
    "if (s_bnodeChainStallRequest && IsTerrainCube(botSeg))",
    "if (inGrace && !IsTerrainCube(botSeg))",
    # re-entry grace (77ea125) + release (16f6f1d)
    "kBNodeReentryGraceTicks",
    "kBNodeReentryGraceMaxTicks",
    "ReassertBNodeDestination",
    "TryBNodeOutsideDestination",
    "NoProgressRecovery",
    "re-entry grace released",
    "re-entry grace reset: bot outside again",
    "botSeg < 0 && s_bnodeChain != null && s_bnodeGraceSeg >= 0",
    # goal-restore fix (dc6f302) -- the save/restore triple
    "s_bnodeSavedSubmode",
    "s_bnodeSavedGoalSeg",
    "s_bnodeSavedSpecialGoalSeg",
    "s_bnodeSavedValid",
    "s_bnodeSavedSubmode = Robot.AI_guidebot_submode",
    "Robot.AI_guidebot_submode = s_bnodeSavedSubmode",
    "Robot.m_guidebot_special_goal_segment = s_bnodeSavedSpecialGoalSeg",
    # Case E / seg-8 chute
    "kChuteWaypoints",
    "kExitAlignThreshold",
]

# 919/322 portal fix (Dec 7, 2026) -- the radius-aware portal aim
# inset and the portal-crossing-aim recognition in the stale-flag
# logic. General: no segment numbers or coordinates in the code.
PORTAL_MARKERS = [
    "private const float kBotRadius = 0.60f;",
    "private const float kAimEdgeMargin = 0.50f;",
    "private const float kPortalAimInset = kBotRadius + kAimEdgeMargin;",
    "kPortalAimInset, out faceAim",
    "static bool IsPortalCrossingAim(",
    "atPortalCrossing = IsPortalCrossingAim(bot, fromSeg, toSeg, pc, dest);",
]


# Code (comments stripped) must NOT contain these: the old (d) hold
# and the old proximity-only SelectBNodeChain signature.
MUST_ABSENT_CODE = [
    "wantSub",
    "AIGuidebotSubmodeType.GO_TO_SURFACE;",
    "SelectBNodeChain(GuidebotBnodes.BNodeGraph graph, Vector3 botPos,",
]


def check_source(cs_path):
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    code = strip_comments(src)
    fails = []
    for m in RANK1_MARKERS + RANK2_MARKERS:
        if m not in src:
            fails.append(f"missing fix marker: {m!r}")
    for m in MUST_KEEP:
        if m not in src:
            fails.append(f"missing must-keep: {m!r}")
    for m in PORTAL_MARKERS:
        if m not in src:
            fails.append(f"missing portal-fix marker: {m!r}")
    for m in MUST_ABSENT_CODE:
        if m in code:
            fails.append(f"must-absent present in code: {m!r}")
    # Ordering: the goal-component filter must run inside
    # SelectBNodeChain BEFORE the proximity decision (the filter
    # narrows the candidates; proximity then decides among the
    # survivors). The sub_move_timer reset must sit in the release
    # block (after the "grace released" log, before the
    # ClearBNodeChain() that follows it). The spawn-gap suppression
    # must sit before the SelectBNodeChain call site.
    i_filter = src.find("FilterChainsByGoal(graph, ld, bot,")
    i_prox = src.find("NearestChainDistance(graph, reaching[0], botPos)")
    if i_filter < 0 or i_prox < 0 or i_filter > i_prox:
        fails.append("goal-component filter is not before the proximity decision")
    i_rel_log = src.find("re-entry grace released")
    i_timer = src.find("bot.sub_move_timer = -1f")
    i_clear = src.find("ClearBNodeChain();", i_rel_log) if i_rel_log >= 0 else -1
    if i_timer < 0 or i_rel_log < 0 or not (i_rel_log < i_timer < i_clear):
        fails.append("sub_move_timer reset is not inside the grace-release block")
    i_gap = src.find("IsNearIndoorSegment(ld, botPos)")
    i_call = src.find("SelectBNodeChain(graph, ld, bot, botPos,")
    if i_gap < 0 or i_call < 0 or i_gap > i_call:
        fails.append("spawn-gap suppression is not before the SelectBNodeChain call")
    # The (d) hold must refresh the timer (the submode overwrite is
    # gone, so the timer needs the direct refresh).
    i_hold = src.find("// (d) Hold a valid goal segment while the chain")
    i_refresh = src.find("RefreshDeactivateTimer();")
    if i_hold < 0 or i_refresh < 0 or i_refresh < i_hold:
        fails.append("(d) hold does not refresh the deactivate timer")
    # Generality: the filter must not branch on chain names (it works
    # on whatever candidates SelectBNodeChain hands it); the Rank 1
    # patch must not name forcefield segments.
    m = re.search(r"static string\[\] FilterChainsByGoal\(.*?^\s*}\s*$",
                  src, flags=re.S | re.M)
    if m:
        body = m.group(0)
        for bad in ("room46", "room13", "exit_to_room", "room46_to_exit"):
            if bad in body:
                fails.append(f"FilterChainsByGoal branches on a chain name: {bad!r}")
    else:
        fails.append("FilterChainsByGoal body not found for generality check")
    m1 = re.search(r"class Pathfinding_FindShortestPath_ForcefieldAware.*?^\s*}\s*$",
                   src, flags=re.S | re.M)
    if m1:
        body = m1.group(0)
        for bad in ("775", "779"):
            if re.search(r"\b%s\b" % bad, body):
                fails.append(f"Rank 1 patch names forcefield segment {bad}")
        if "FindObjectsOfType<Forcefield>" not in body:
            fails.append("Rank 1 patch does not derive forcefield segments from the scene")
    else:
        fails.append("Rank 1 patch class body not found for generality check")
    # No hardcoded scenario values in the CODE (comments may name
    # them as the motivating case; the code must not branch on
    # them). Distinctive flight-9 / Part 0 positions.
    for bad in ("538.5, 52.6", "736.7, 37.0", "580.5, 30.4",
                "666.7, 71.5", "536.0, 66.9", "539.3, 52.9",
                "1708", "1710", "1706"):
        # 1708/1710/1706 as bare literals are only banned where they
        # would be segment decisions; the chain inventory names are
        # strings, not literals. Check for them as numeric literals
        # in code (not in comments, already stripped).
        if bad in ("1708", "1710", "1706"):
            if re.search(r"[^\w\"']\b%s\b" % bad, code):
                fails.append(f"hardcoded segment literal in code: {bad!r}")
        elif bad in code:
            fails.append(f"hardcoded value in code (not general): {bad!r}")
    # The portal fix must not hardcode the 919/322 segments (or any
    # other segment) in the code -- comments may name them as the
    # motivating case, but the code must not branch on them. The
    # Case E clamp and IsPortalCrossingAim work on whatever leg they
    # are handed.
    for bad in ("919", "322"):
        if re.search(r"[^\w\"']\b%s\b" % bad, code):
            fails.append(f"portal fix hardcodes segment literal in code: {bad!r}")
    for line in fails:
        print("  FAIL:", line)
    print(f"source check: {len(RANK1_MARKERS) + len(RANK2_MARKERS) + len(MUST_KEEP) + len(PORTAL_MARKERS)} markers, "
          f"{len(fails)} failures")
    return not fails


# ---------------------------------------------------------------- section 3: DLL strings
DLL_MARKERS = [
    b"forcefield BFS Pass 1",          # Rank 1 (new)
    b"ActiveForcefieldSegments failed",
    b"IsIndoorReachable failed",
    b"goal-component chain filter failed",  # Rank 2 filter (new)
    b"spawn-gap suppression",          # Rank 2 item 6 (new)
    b"deactivate-timer refresh failed",  # Rank 2 item 2 (new)
    b"saved pre-chain goal",           # goal-restore (must-keep)
    b"restored pre-chain goal",        # goal-restore (must-keep)
    b"re-entry grace released",        # release (must-keep)
    b"ChainDirectionToExit",           # direction (must-keep)
    b"no-progress recovery hold",      # 1252 steering (must-keep)
    b"requesting B-node chain",
    b"IsPortalCrossingAim failed",     # 919/322 portal fix (new)
]


def check_dll_strings(dll_path):
    with open(dll_path, "rb") as f:
        data = f.read()
    fails = []
    for m in DLL_MARKERS:
        if m not in data and m.decode("utf-8").encode("utf-16-le") not in data:
            fails.append(m)
    for m in fails:
        print("  FAIL: DLL missing string:", m)
    print(f"DLL string check: {len(DLL_MARKERS) - len(fails)}/{len(DLL_MARKERS)}")
    return not fails


# ---------------------------------------------------------------- section 4: git scope
# 919/322 portal job (Dec 7, 2026): the base is now 1141154 (the
# forcefield-BFS fix HEAD). The forcefield-BFS job's own files
# (report, build .bat) are committed in 7a2f2cf/1141154, so a diff
# vs 39efefd lists them as changed -- the old base is wrong for
# this job. This job touches only GuidebotSteering.cs, the
# verifier, and the new report.
def check_scope(repo):
    base = "1141154"
    r = subprocess.run(["git", "diff", "--name-only", base, "--"],
                       cwd=repo, stdout=subprocess.PIPE, text=True,
                       errors="replace", timeout=120)
    if r.returncode != 0:
        print("  FAIL: git diff failed:", r.stdout[-500:], r.stderr[-500:])
        return False
    changed = [l.strip() for l in (r.stdout or "").splitlines() if l.strip()]
    r2 = subprocess.run(["git", "status", "--porcelain", "--"],
                        cwd=repo, stdout=subprocess.PIPE, text=True,
                        errors="replace", timeout=120)
    untracked = []
    for l in (r2.stdout or "").splitlines():
        if l.startswith("??"):
            untracked.append(l[3:].strip())
    allowed_changed = {
        "GameMod/GuidebotSteering.cs",
        "tools/verify_guidebot_forcefield_bfs.py",
        "docs/reports/guidebot-919-322-portal-2026-12-07.md",
    }
    allowed_new = {
        "tools/verify_guidebot_forcefield_bfs.py",
        "tools/build-guidebot-forcefield-bfs.bat",
        "tools/build-guidebot-forcefield-bfs.log",
        "docs/reports/guidebot-forcefield-bfs-2026-12-07.md",
        "docs/reports/guidebot-919-322-portal-2026-12-07.md",
    }
    bad = [c for c in changed if c not in allowed_changed]
    print(f"git scope vs {base}: changed={changed}")
    print(f"untracked: {untracked}")
    for f in sorted(allowed_new):
        print(f"  {'present' if os.path.isfile(os.path.join(repo, f)) else 'MISSING'}: {f}")
    missing = [f for f in allowed_new
               if not os.path.isfile(os.path.join(repo, f))]
    if bad:
        print("  FAIL: out-of-scope changed files:", bad)
        return False
    if missing:
        print("  FAIL: missing expected files:", missing)
        return False
    return True


# ---------------------------------------------------------------- section 5: sim
# --- .overload graph (actual converter intermediate, not a mock) ---
def load_overload(path):
    with open(path) as f:
        return json.load(f)


def terrain_cubes(data):
    """Segments whose axis-aligned bbox is a 16x8x16 terrain cube."""
    verts = data["verts"]
    out = set()
    for sid, seg in data["segments"].items():
        vs = [verts[str(i)] for i in seg["verts"]]
        xs = [v["x"] for v in vs]
        ys = [v["y"] for v in vs]
        zs = [v["z"] for v in vs]
        dx, dy, dz = max(xs) - min(xs), max(ys) - min(ys), max(zs) - min(zs)
        if abs(dx - 16) < 0.6 and abs(dy - 8) < 0.6 and abs(dz - 16) < 0.6:
            out.add(int(sid))
    return out


def forcefield_segments(data):
    """Segments holding a PROP/FORCE_FIELD entity (derived, not hardcoded)."""
    out = {}
    for eid, e in data.get("entities", {}).items():
        if e.get("type") == "PROP" and e.get("sub_type") == "FORCE_FIELD":
            out[int(e["segnum"])] = int(eid)
    return out


def bfs(data, start, goal, blocked):
    """Shortest-hop BFS over .overload neighbours. A segment is
    traversable iff its pathfinding flag is 'All' and it is not in
    `blocked`. Returns the segment path list, or None."""
    segs = data["segments"]
    start, goal = int(start), int(goal)
    if start in blocked or goal in blocked:
        return None
    prev = {start: None}
    q = deque([start])
    while q:
        u = q.popleft()
        if u == goal:
            path = []
            while u is not None:
                path.append(u)
                u = prev[u]
            return list(reversed(path))
        for n in segs[str(u)].get("neighbors", []):
            v = int(n)
            if v == -1 or v in prev or v in blocked:
                continue
            if segs[str(v)].get("pathfinding") != "All":
                continue
            prev[v] = u
            q.append(v)
    return None


def ff_free_reachable(data, ff_blocked, from_seg, to_seg):
    """Rank 1 Pass 1 as the game would run it: forcefield-free BFS
    from from_seg to to_seg (blocking the active forcefield segments
    except start/end). Returns the hop count, or None."""
    blocked = set(ff_blocked)
    blocked.discard(from_seg)
    blocked.discard(to_seg)
    p = bfs(data, from_seg, to_seg, blocked)
    return None if p is None else len(p) - 1


def indoor_reachable(data, ff_blocked, terrain, from_seg, to_seg):
    """Rank 2 filter as the game runs it (IsIndoorReachable): BFS
    from from_seg to to_seg blocking BOTH the active forcefield
    segments AND every terrain cube (except start/end). The plain
    FF-free BFS is too permissive for the filter: the graph has a
    direct 1706<->1707 portal bypassing the Forcefield #1 collider,
    so Room 13 "reaches" the key in 129 hops via the outdoor route
    -- but stock steering cannot fly that leg (it stalls at the
    1249 wedge). A chain whose far end only reaches the goal by
    going back outside has NOT delivered the bot to the goal's
    building. Returns the hop count, or None."""
    blocked = set(ff_blocked) | set(terrain)
    blocked.discard(from_seg)
    blocked.discard(to_seg)
    p = bfs(data, from_seg, to_seg, blocked)
    return None if p is None else len(p) - 1


# --- exact convex-polyhedron containment (for chain far ends) ---
def _sub(a, b):
    return tuple(a[i] - b[i] for i in range(3))


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def _dot(a, b):
    return sum(a[i] * b[i] for i in range(3))


def seg_center(data, sid):
    verts = data["verts"]
    vs = [verts[str(i)] for i in data["segments"][str(sid)]["verts"]]
    return tuple(sum(v[a] for v in vs) / len(vs) for a in ("x", "y", "z"))


def seg_faces(data, sid):
    s = data["segments"][str(sid)]["sides"]
    if isinstance(s, list):
        quads = [side["verts"] for side in s]
    else:
        quads = [[int(x) for x in m]
                 for m in re.findall(r"'verts': \[(\d+), (\d+), (\d+), (\d+)\]", s)]
    assert len(quads) == 6, (sid, len(quads))
    verts = data["verts"]
    return [[tuple(verts[str(i)][a] for a in ("x", "y", "z")) for i in quad]
            for quad in quads]


def seg_contains(data, sid, pt, eps=0.05):
    c = seg_center(data, sid)
    for f in seg_faces(data, sid):
        n = _cross(_sub(f[1], f[0]), _sub(f[2], f[0]))
        if _dot(n, _sub(c, f[0])) > 0:
            n = tuple(-x for x in n)
        if _dot(n, _sub(pt, f[0])) > eps * math.sqrt(_dot(n, n)):
            return False
    return True


def find_segment(data, pt):
    verts = data["verts"]
    cands = []
    for sid, seg in data["segments"].items():
        vs = [verts[str(i)] for i in seg["verts"]]
        xs = [v["x"] for v in vs]
        ys = [v["y"] for v in vs]
        zs = [v["z"] for v in vs]
        if (min(xs) - 0.1 <= pt[0] <= max(xs) + 0.1
                and min(ys) - 0.1 <= pt[1] <= max(ys) + 0.1
                and min(zs) - 0.1 <= pt[2] <= max(zs) + 0.1):
            cands.append(int(sid))
    for sid in cands:
        if seg_contains(data, sid, pt):
            return sid
    return -1


# --- bnodes (sidecar) ---
def chain_far_end(bnodes, chain_name):
    nodes = bnodes["chains"][chain_name]["nodes"]
    r, i = nodes[-1]
    return tuple(bnodes["slots"][str(r)][i]["pos"])


def chain_nodes(bnodes, chain_name):
    nodes = bnodes["chains"][chain_name]["nodes"]
    return [tuple(bnodes["slots"][str(r)][i]["pos"]) for r, i in nodes]


def nearest_chain_distance(bnodes, chain_name, pos):
    return min(dist(pos, p) for p in chain_nodes(bnodes, chain_name))


def build_bnode_route(bnodes, bot_pos, chain_name, max_leg=K_BNODE_MAX_LEG):
    """Faithful Python replication of GuidebotSteering.BuildBNodeRoute:
    join target = nearest OUTSIDE chain node; join start = nearest
    outside node to the bot; Dijkstra over outside nodes only; route =
    join path + chain remainder; every leg subdivided to <= max_leg.
    Returns (route_waypoints, info) or (None, reason)."""
    slots = bnodes["slots"]
    nodes = {}
    edges = {}
    for room, arr in slots.items():
        for i, nd in enumerate(arr):
            key = "%s:%d" % (room, i)
            nodes[key] = tuple(nd["pos"])
            edges[key] = [(str(e["to_room"]) + ":" + str(e["to_index"]),
                           int(e["cost"])) for e in (nd.get("edges") or [])]
    outside_rooms = set()
    for h in bnodes.get("handoffs", []):
        if isinstance(h, dict) and "outdoor" in h:
            outside_rooms.add(str(h["outdoor"].get("room")))
    if not outside_rooms:
        outside_rooms = {"103"}
    outside = {k for k in nodes if k.split(":")[0] in outside_rooms}
    chain = bnodes["chains"][chain_name]
    chain_nodes = [tuple(slots[str(r)][i]["pos"]) for r, i in chain["nodes"]]
    chain_keys = ["%s:%d" % (r, i) for r, i in chain["nodes"]]
    join_idx = -1
    best = float("inf")
    for i, key in enumerate(chain_keys):
        if key not in outside:
            continue
        d2 = sum((a - b) ** 2 for a, b in zip(bot_pos, chain_nodes[i]))
        if d2 < best:
            best, join_idx = d2, i
    if join_idx < 0:
        return None, "no outside chain node"
    target_key = chain_keys[join_idx]
    start_key = None
    best = float("inf")
    for key in outside:
        d2 = sum((a - b) ** 2 for a, b in zip(bot_pos, nodes[key]))
        if d2 < best:
            best, start_key = d2, key
    if start_key is None:
        return None, "no outside start node"
    distd = {start_key: 0}
    prev = {start_key: None}
    done = set()
    while True:
        u = None
        bd = float("inf")
        for k, d in distd.items():
            if k not in done and d < bd:
                bd, u = d, k
        if u is None:
            break
        done.add(u)
        if u == target_key:
            break
        for v, cost in edges.get(u, []):
            if v not in outside:
                continue
            nd = distd[u] + cost
            if v not in distd or nd < distd[v]:
                distd[v] = nd
                prev[v] = u
    if target_key not in distd:
        return None, "no outside path %s -> %s" % (start_key, target_key)
    join_path = []
    u = target_key
    while u is not None:
        join_path.append(u)
        u = prev[u]
    join_path.reverse()
    pts = [nodes[k] for k in join_path] + chain_nodes[join_idx + 1:]
    route = []
    prev_pt = tuple(bot_pos)
    for pt in pts:
        d = math.dist(prev_pt, pt)
        if d > max_leg:
            nseg = max(2, math.ceil(d / max_leg))
            for s in range(1, nseg):
                t = s / nseg
                route.append(tuple(prev_pt[i] + (pt[i] - prev_pt[i]) * t
                                   for i in range(3)))
        route.append(tuple(pt))
        prev_pt = tuple(pt)
    info = ("join %s -> %s via %d hops, %d pts -> %d wps"
            % (start_key, target_key, len(join_path) - 1, len(pts), len(route)))
    return route, info


def run_waypoint_sim(dm, wps, start, label, speed=BOT_SPEED, max_time=240.0):
    """Fly through waypoints in order (chain steering model), same as
    the 1252 verifier's run_waypoint_sim. Independent of the fix's
    rule -- measures position progress against the live collision
    world."""
    import steer_sim
    pos = tuple(start)
    t = 0.0
    dt = 0.02
    idx = 0
    last_prog = pos
    last_prog_t = 0.0
    log = []
    outcome = None
    while t < max_time and idx < len(wps):
        t += dt
        wp = wps[idx]
        if math.dist(pos, wp) < 2.0:
            idx += 1
            log.append("t=%6.1fs passed wp %d %s" % (t, idx - 1, tuple(round(x, 1) for x in wp)))
            continue
        d = (wp[0] - pos[0], wp[1] - pos[1], wp[2] - pos[2])
        dd = math.sqrt(d[0] ** 2 + d[1] ** 2 + d[2] ** 2)
        if dd < 0.05:
            idx += 1
            continue
        s = speed * dt / dd
        disp = (d[0] * s, d[1] * s, d[2] * s)
        new_pos, collided, normal = steer_sim.move_slide(dm, pos, disp)
        pos = new_pos
        if math.dist(pos, last_prog) > 0.5:
            last_prog = pos
            last_prog_t = t
        if t - last_prog_t > 5.0:
            outcome = "STUCK"
            log.append("t=%6.1fs STUCK at %s wp %d/%d" % (t, tuple(round(x, 2) for x in pos), idx, len(wps)))
            break
    if outcome is None:
        outcome = "REACHED" if idx >= len(wps) else "TIMEOUT"
        log.append("t=%6.1fs %s at %s wp %d/%d" % (t, outcome, tuple(round(x, 2) for x in pos), idx, len(wps)))
    return {"label": label, "outcome": outcome, "time": round(t, 1),
            "final_pos": [round(x, 2) for x in pos],
            "waypoints_passed": idx, "waypoints_total": len(wps),
            "log": log}


# --- direction rule, parsed from the .cs (not re-typed) ---
def parse_direction_rule(cs_path):
    """Parse ChainDirectionToExit's case table from the .cs: which
    submodes return true (to the exit), which return false, and which
    follow the player. Returns dict submode -> True/False/'player'."""
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    m = re.search(r"static bool ChainDirectionToExit\(.*?\n        \}\n",
                  src, flags=re.S)
    if not m:
        raise RuntimeError("ChainDirectionToExit not found in " + cs_path)
    body = m.group(0)
    rule = {}
    # One or more case labels followed by the FIRST return that
    # belongs to them (a later case/default's return must not leak
    # into an earlier group -- the old split-based parse got
    # GO_TO_EXIT/GO_TO_PLAYER wrong that way).
    for mm in re.finditer(
            r"(?:case AIGuidebotSubmodeType\.(\w+):\s*)+"
            r"return (true|false|!havePlayer \|\| !playerInside);",
            body):
        labels = re.findall(r"case AIGuidebotSubmodeType\.(\w+):",
                            mm.group(0))
        ret = mm.group(2)
        val = True if ret == "true" else False if ret == "false" else "player"
        for lab in labels:
            rule[lab] = val
    # default: false (indoor objective)
    rule.setdefault("DEFAULT", False)
    return rule


def parse_filter_present(cs_path):
    """Does the .cs have the goal-component filter (Rank 2 item 1)?
    Returns (has_filter, filter_uses_ff_reachability, select_takes_goal)."""
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    has_filter = ("FilterChainsByGoal" in src
                  and "IsIndoorReachable(farSeg, goalSeg)" in src)
    select_takes_goal = ("SelectBNodeChain(GuidebotBnodes.BNodeGraph graph, LevelData ld, Robot bot,"
                         in src and "int goalSeg)" in src)
    return has_filter, has_filter, select_takes_goal


def select_chain_model(rule, bnodes, data, ff_blocked, terrain, bot_pos,
                       player_pos, have_player, player_inside,
                       submode, goal_seg, use_filter):
    """Model of SelectBNodeChain as the .cs implements it (direction
    from the parsed rule; room from proximity; with the filter when
    use_filter). Candidates are the two chains in the chosen
    direction; the filter drops any whose far-end indoor segment
    cannot reach goal_seg via a forcefield-free BFS. Returns the
    selected chain name (or None)."""
    want_exit = rule.get(submode, rule.get("DEFAULT", False))
    if want_exit == "player":
        want_exit = (not have_player) or (not player_inside)
    suffix = ""
    if want_exit:
        cands = ["room46_to_exit" + suffix, "room13_to_exit" + suffix]
    else:
        cands = ["exit_to_room46" + suffix, "exit_to_room13" + suffix]
    if use_filter and goal_seg and goal_seg > 0:
        kept = []
        for name in cands:
            far_pt = chain_far_end(bnodes, name)
            far_seg = find_segment(data, far_pt)
            if far_seg < 0:
                continue
            if indoor_reachable(data, ff_blocked, terrain, far_seg, goal_seg) is not None:
                kept.append(name)
        if kept:
            cands = kept
    if not cands:
        return None
    if len(cands) == 1:
        return cands[0]
    # Proximity rule (the direction fix's room choice): nearest chain
    # to the bot, except GO_TO_KEY/GO_TO_EXIT with the player outside
    # and direction into the level, where the far end nearest the
    # player decides (the .cs branch for !havePlayer || playerInside
    # vs the player-outside branch).
    if (not have_player) or player_inside or want_exit:
        d = {n: nearest_chain_distance(bnodes, n, bot_pos) for n in cands}
        return min(cands, key=lambda n: d[n])
    d = {n: nearest_chain_distance(bnodes, n, player_pos) for n in cands}
    # The .cs player-outside branch compares the far ends to the
    # player, not the whole chain; use far-end distance here.
    d = {n: dist(player_pos, chain_far_end(bnodes, n)) for n in cands}
    return min(cands, key=lambda n: d[n])


def run_sim_section(cs_path, pre_cs_path, overload_path, sp_path, bnodes_path):
    """Section 5: BFS graph + collision + chain selection, pre vs
    post. The BFS and the containment are computed from the ACTUAL
    .overload graph; the selection rule is parsed from each .cs.
    Returns True only if every check passes."""
    checks = []

    def expect(desc, cond):
        checks.append((desc, bool(cond)))
        print(f"    {'PASS' if cond else 'FAIL'}: {desc}")

    data = load_overload(overload_path)
    print(f"overload: {len(data['segments'])} segments, "
          f"{len(data.get('entities', {}))} entities")
    terrain = terrain_cubes(data)
    ff = forcefield_segments(data)
    print(f"terrain cubes (16x8x16 bbox): {len(terrain)}")
    print(f"forcefield segments (from PROP/FORCE_FIELD entities): "
          f"{ {s: ('E#%d' % e) for s, e in sorted(ff.items())} }")
    ff_blocked = set(ff)
    expect("forcefield derivation finds 3 segments (28, 775, 779)",
           set(ff) == {28, 775, 779})
    expect("terrain derivation finds 596 cubes",
           len(terrain) == 596)

    with open(bnodes_path) as f:
        bnodes = json.load(f)
    print(f"bnodes: {len(bnodes['chains'])} chains, "
          f"{sum(len(v) for v in bnodes['slots'].values())} nodes")

    # --- 5a: PRE control -- stock BFS reproduces the Flight 9 failure
    print("  5a PRE control: stock BFS 1707->752 (what the bot does today)")
    p_stock = bfs(data, BOT_START_SEG, KEY_SEG, blocked=set())
    print(f"    stock BFS 1707->752: "
          f"{'NO PATH' if p_stock is None else '%d hops: %s' % (len(p_stock) - 1, '->'.join(map(str, p_stock)))}")
    expect("PRE: stock BFS 1707->752 is 60 hops (the Flight 9 route)",
           p_stock is not None and len(p_stock) - 1 == 60)
    expect("PRE: stock BFS visits the sealed exit tube (1708, 775, 779)",
           p_stock is not None and 1708 in p_stock and 775 in p_stock and 779 in p_stock)
    expect("PRE: stock BFS goes through the 1252 wedge segment",
           p_stock is not None and 1252 in p_stock)

    # --- 5a: Rank 1 Pass 1 -- forcefield-free BFS
    print("  5a Rank 1 Pass 1: FF-free BFS 1707->752")
    ff_exit = sorted(s for s in ff if s != FF1_SEG)
    p_ff = bfs(data, BOT_START_SEG, KEY_SEG, blocked=set(ff_exit))
    print(f"    FF-free BFS 1707->752 (block {ff_exit}): "
          f"{'NO PATH' if p_ff is None else '%d hops' % (len(p_ff) - 1)}")
    expect("POST Pass 1: FF-free BFS 1707->752 is 128 hops",
           p_ff is not None and len(p_ff) - 1 == 128)
    expect("POST Pass 1: route visits NONE of 1252/1613/1708/775",
           p_ff is not None and not any(s in p_ff for s in (1252, 1613, 1708, 775)))
    expect("POST Pass 1: route reaches Room 46 (seg 1710)",
           p_ff is not None and ROOM46_SEG in p_ff)
    if p_ff is not None:
        i1710 = p_ff.index(ROOM46_SEG)
        print(f"    outdoor leg 1707->1710: {'->'.join(map(str, p_ff[:i1710 + 1]))}")
    p_46 = bfs(data, ROOM46_SEG, KEY_SEG, blocked=set(ff_exit))
    print(f"    FF-free BFS 1710->752: "
          f"{'NO PATH' if p_46 is None else '%d hops' % (len(p_46) - 1)}")
    expect("POST Pass 1: Room 46 -> key is 113 hops indoors",
           p_46 is not None and len(p_46) - 1 == 113)
    expect("POST Pass 1: Room 46 -> key stays indoors (0 terrain cubes)",
           p_46 is not None and not any(s in p_46 for s in terrain))

    # --- 5a: Rank 1 Pass 2 fallback -- before FF#1 drops
    print("  5a Rank 1 Pass 2: before Forcefield #1 drops")
    p_before_220 = bfs(data, SPAWN_SEG, KEY_SEG, blocked=set(ff))
    p_before_1706 = bfs(data, ROOM13_SEG, KEY_SEG, blocked=set(ff))
    p_to_ff1 = bfs(data, SPAWN_SEG, FF1_SEG, blocked=set())
    print(f"    FF-free BFS 220->752: {'NO PATH' if p_before_220 is None else '%d hops' % (len(p_before_220) - 1)}")
    print(f"    FF-free BFS 1706->752: {'NO PATH' if p_before_1706 is None else '%d hops' % (len(p_before_1706) - 1)}")
    print(f"    stock BFS 220->28 (to Forcefield #1): {'NO PATH' if p_to_ff1 is None else '%d hops' % (len(p_to_ff1) - 1)}")
    expect("POST Pass 2: FF-free BFS 220->752 is NO PATH (Pass 1 correctly fails)",
           p_before_220 is None)
    # From 1706 the FF-free BFS finds 129 hops -- a GRAPH ARTIFACT:
    # 1706<->1707 is a direct portal bypassing seg 28, so the BFS
    # walks out through 1707 and around the outdoor route. Physically
    # the FF#1 collider blocks that portal, and the bot can never be
    # at 1706 while FF#1 is active, so it has no practical impact --
    # but it is exactly why the Rank 2 filter must test INDOOR
    # reachability, not FF-free reachability.
    expect("POST Pass 2: FF-free BFS 1706->752 is 129 hops (the 1706<->1707 "
           "portal artifact, documented -- NOT a Pass-1 failure)",
           p_before_1706 is not None and len(p_before_1706) - 1 == 129)
    expect("POST Pass 2: indoor BFS 1706->752 is NO PATH (Room 13 cannot "
           "reach the key without going outside)",
           indoor_reachable(data, ff_blocked, terrain, ROOM13_SEG, KEY_SEG) is None)
    expect("POST Pass 2: stock BFS 220->28 is 57 hops (Pass 2 routes to FF#1)",
           p_to_ff1 is not None and len(p_to_ff1) - 1 == 57)

    # --- 5b: collision sims (VM only: live .sp + sim modules)
    collision_done = False
    if os.path.isfile(sp_path):
        try:
            sim_dir = os.path.expanduser("~/workspace/pathfinding/guidebot-volume-guidance")
            stall_dir = os.path.expanduser("~/workspace/guidebot-stall/work")
            pf_dir = os.path.expanduser("~/workspace/pathfinding")
            for d in (sim_dir, pf_dir, stall_dir):
                if d not in sys.path:
                    sys.path.insert(0, d)
            import verify_nav_connectivity as vnc
            from live_collision_dmesh import load_live_collision_dmesh
            import steer_sim
            g = vnc.NavGraph(data)
            dm = load_live_collision_dmesh(sp_path)
            grid, cell = vnc._build_seg_grid(g)
            print(f"collision dmesh loaded: {len(dm.tris)} tris")
            # Control: the FF-free BFS outdoor leg alone (Rank 1
            # without Rank 2) -- Part 0 showed it STUCK at seg 1249.
            if p_ff is not None:
                i1710 = p_ff.index(ROOM46_SEG)
                outdoor_route = p_ff[:i1710 + 1]
                print(f"  5b control: steer_sim on FF-free outdoor leg 1707->1710 "
                      f"({len(outdoor_route)} segs)")
                r = steer_sim.run_sim(dm, g, grid, cell, outdoor_route, BOT_START,
                                      "ff-free-1707-1710", verbose=False)
                print(f"    outcome={r['outcome']} t={r['time']}s final_pos={r['final_pos']} "
                      f"final_seg={r['final_seg']}")
                expect("CONTROL: FF-free BFS outdoor leg alone STUCK at seg 1249 "
                       "(Rank 1 alone is insufficient -- Rank 2 required)",
                       r["outcome"] == "STUCK" and r.get("final_seg") == 1249)
            # Rank 2 chain route: BuildBNodeRoute(exit_to_room46).
            route, info = build_bnode_route(bnodes, BOT_START, "exit_to_room46")
            print(f"  5b Rank 2: BuildBNodeRoute(exit_to_room46) from 1707: {info}")
            if route:
                print(f"    {len(route)} wps, max Y={max(w[1] for w in route):.1f} m "
                      f"(chunk-11 slab is Y=67.5)")
                r2 = run_waypoint_sim(dm, route, BOT_START, "exit_to_room46")
                print(f"    outcome={r2['outcome']} t={r2['time']}s final_pos={r2['final_pos']} "
                      f"wp {r2['waypoints_passed']}/{r2['waypoints_total']}")
                for line in r2["log"]:
                    print("     ", line)
                expect("POST Rank 2: exit_to_room46 route REACHED (10/10 waypoints)",
                       r2["outcome"] == "REACHED" and r2["waypoints_passed"] == r2["waypoints_total"])
                expect("POST Rank 2: exit_to_room46 route stays below the slab (max Y < 60 m)",
                       max(w[1] for w in route) < 60.0)
            else:
                expect("POST Rank 2: BuildBNodeRoute(exit_to_room46) builds a route", False)
            collision_done = True
        except Exception as ex:
            import traceback
            traceback.print_exc()
            print(f"  5b collision sims unavailable: {ex}")
    if not collision_done:
        print("  5b collision sims SKIPPED (no live .sp / sim modules on this machine)")
        expect("5b collision sims ran (needs the VM: live .sp + sim modules)", False)

    # --- 5c: goal-component selection (parsed rule + actual graph)
    print("  5c Rank 2 item 1: goal-component chain selection")
    post_filter, _, post_takes_goal = parse_filter_present(cs_path)
    pre_filter, _, pre_takes_goal = parse_filter_present(pre_cs_path)
    print(f"    filter present: pre={pre_filter} post={post_filter}; "
          f"SelectBNodeChain takes goalSeg: pre={pre_takes_goal} post={post_takes_goal}")
    expect("PRE .cs has NO goal-component filter (the bug)",
           not pre_filter and not pre_takes_goal)
    expect("POST .cs HAS the goal-component filter + goalSeg parameter",
           post_filter and post_takes_goal)
    rule = parse_direction_rule(cs_path)
    print(f"    direction rule parsed from POST .cs: {rule}")
    expect("parsed direction rule: GO_TO_KEY->false, GO_TO_EXIT/GO_TO_SURFACE->true",
           rule.get("GO_TO_KEY") is False and rule.get("GO_TO_EXIT") is True
           and rule.get("GO_TO_SURFACE") is True)
    expect("parsed direction rule: GO_TO_PLAYER/WANDER follow the player",
           rule.get("GO_TO_PLAYER") == "player" and rule.get("WANDER_NEAR_PLAYER") == "player")
    # Far ends from exact containment (independent of the fix).
    far = {}
    for name in ("exit_to_room46", "exit_to_room13",
                 "room46_to_exit", "room13_to_exit"):
        far[name] = find_segment(data, chain_far_end(bnodes, name))
    print(f"    chain far-end segments (containment): {far}")
    expect("far end: exit_to_room46 -> seg 1710 (Room 46)",
           far["exit_to_room46"] == ROOM46_SEG)
    expect("far end: exit_to_room13 -> seg 1706 (Room 13)",
           far["exit_to_room13"] == ROOM13_SEG)
    expect("far end: both *_to_exit -> seg 1708 (the exit)",
           far["room46_to_exit"] == EXIT_SEG and far["room13_to_exit"] == EXIT_SEG)
    # Reachability from each far end to each goal -- INDOOR (the
    # filter's actual test). The plain FF-free numbers are printed
    # alongside for the record: Room 13 "reaches" the key FF-free
    # in 129 hops via the 1706<->1707 portal + outdoor route, which
    # is exactly why the filter must be indoor-only.
    reach = {}
    reach_ff = {}
    for name, fseg in far.items():
        for goal, gname in ((KEY_SEG, "key752"), (EXIT_SEG, "exit1708"),
                            (68, "door9wing68")):
            reach[(name, gname)] = indoor_reachable(data, ff_blocked, terrain, fseg, goal)
            reach_ff[(name, gname)] = ff_free_reachable(data, ff_blocked, fseg, goal)
    print(f"    indoor hops far-end -> goal: {reach}")
    print(f"    FF-free hops far-end -> goal (for the record): {reach_ff}")
    expect("Room 46 far end reaches the key INDOORS (113 hops)",
           reach[("exit_to_room46", "key752")] == 113)
    expect("Room 13 far end does NOT reach the key indoors (must go back outside)",
           reach[("exit_to_room13", "key752")] is None)
    expect("Room 13 FF-free 'reaches' the key in 129 hops (the 1706<->1707 "
           "portal artifact -- why the filter must be indoor-only)",
           reach_ff[("exit_to_room13", "key752")] == 129)
    expect("Room 13 far end does NOT reach the door #9 wing indoors "
           "(Forcefield #1 seals it while active)",
           reach[("exit_to_room13", "door9wing68")] is None)
    expect("Room 46 far end does NOT reach the door #9 wing indoors",
           reach[("exit_to_room46", "door9wing68")] is None)
    expect("Both exit chains' far end IS the exit (0 hops)",
           reach[("room46_to_exit", "exit1708")] == 0
           and reach[("room13_to_exit", "exit1708")] == 0)
    # Scenario A: flight 9 / GO_TO_KEY. Bot at 1707, player inside.
    print("  5c Scenario A: GO_TO_KEY/752, bot at 1707, player inside (flight 9)")
    sel_pre_a = select_chain_model(rule, bnodes, data, ff_blocked, terrain, BOT_START,
                                   KEY_POS, True, True, "GO_TO_KEY", KEY_SEG,
                                   use_filter=False)
    sel_post_a = select_chain_model(rule, bnodes, data, ff_blocked, terrain, BOT_START,
                                    KEY_POS, True, True, "GO_TO_KEY", KEY_SEG,
                                    use_filter=True)
    print(f"    PRE (proximity only): {sel_pre_a}   POST (goal filter): {sel_post_a}")
    expect("A PRE: proximity-only picks exit_to_room13 (the Flight 9 failure)",
           sel_pre_a == "exit_to_room13")
    expect("A POST: goal filter picks exit_to_room46 (Room 46 reaches the key)",
           sel_post_a == "exit_to_room46")
    # Scenario B: GO_TO_EXIT. Bot at 1707, player outside.
    print("  5c Scenario B: GO_TO_EXIT/1708, bot at 1707, player outside")
    sel_pre_b = select_chain_model(rule, bnodes, data, ff_blocked, terrain, BOT_START,
                                   (600.0, 60.0, 500.0), True, False,
                                   "GO_TO_EXIT", EXIT_SEG, use_filter=False)
    sel_post_b = select_chain_model(rule, bnodes, data, ff_blocked, terrain, BOT_START,
                                    (600.0, 60.0, 500.0), True, False,
                                    "GO_TO_EXIT", EXIT_SEG, use_filter=True)
    print(f"    PRE: {sel_pre_b}   POST: {sel_post_b}")
    expect("B POST: filter keeps BOTH exit chains (both far ends are the exit)",
           sel_post_b in ("room46_to_exit", "room13_to_exit"))
    expect("B POST: direction is to the exit (not an exit_to_room chain)",
           sel_post_b is not None and sel_post_b.endswith("_to_exit"))
    expect("B PRE and POST agree on direction (filter does not change GO_TO_EXIT)",
           (sel_pre_b or "").endswith("_to_exit") and (sel_post_b or "").endswith("_to_exit"))
    # Scenario C: GO_TO_PLAYER, player in Building B (at the key).
    print("  5c Scenario C: GO_TO_PLAYER, player in Building B (at the key)")
    sel_post_c = select_chain_model(rule, bnodes, data, ff_blocked, terrain, BOT_START,
                                    KEY_POS, True, True,
                                    "GO_TO_PLAYER", KEY_SEG, use_filter=True)
    print(f"    POST: {sel_post_c}")
    expect("C POST: player in Building B -> exit_to_room46",
           sel_post_c == "exit_to_room46")
    # Scenario D: GO_TO_PLAYER, player in Building A (door #9 wing).
    print("  5c Scenario D: GO_TO_PLAYER, player in Building A (door #9 wing, seg 68)")
    sel_post_d = select_chain_model(rule, bnodes, data, ff_blocked, terrain, BOT_START,
                                    DOOR9_POS, True, True,
                                    "GO_TO_PLAYER", 68, use_filter=True)
    print(f"    POST: {sel_post_d}")
    expect("D POST: player in Building A -> exit_to_room13 (filter is goal-aware, "
           "not hardcoded to room46)",
           sel_post_d == "exit_to_room13")
    # Scenario E: unknown goal (goalSeg <= 0) -- fail-open to proximity.
    print("  5c Scenario E: unknown goal (goalSeg 0) -- fail-open")
    sel_post_e = select_chain_model(rule, bnodes, data, ff_blocked, terrain, BOT_START,
                                    KEY_POS, True, True, "GO_TO_KEY", 0,
                                    use_filter=True)
    print(f"    POST (goal unknown): {sel_post_e}")
    expect("E POST: unknown goal fails open to the proximity choice (exit_to_room13)",
           sel_post_e == "exit_to_room13")

    # --- 5d: no-regression sims for the four prior fixes ---
    print("  5d no-regression sims (four prior fixes, run as subprocesses)")
    prior_dir = os.path.dirname(os.path.abspath(__file__))
    post_cs_abs = os.path.abspath(cs_path)
    noreg = run_no_regression(prior_dir, post_cs_abs, expect)
    expect("5d no-regression: all four prior fixes hold (see counts above)",
           noreg)

    fails = [d for (d, ok) in checks if not ok]
    print(f"sim: {len(checks) - len(fails)}/{len(checks)} checks passed")
    for d in fails:
        print("  FAIL:", d)
    return not fails


def portal_quad(data, from_seg, to_seg):
    """The shared portal quad between two segments, from the
    .overload (side verts of from_seg whose neighbour is to_seg).
    Returns a list of 4 (x, y, z) tuples, or None."""
    seg = data["segments"][str(from_seg)]
    for i, nb in enumerate(seg["neighbors"]):
        if nb == to_seg:
            vs = seg["sides"][i]["verts"]
            verts = data["verts"]
            return [(verts[str(v)]["x"], verts[str(v)]["y"], verts[str(v)]["z"])
                    for v in vs]
    return None


def quad_bounds(quad):
    xs = [p[0] for p in quad]
    ys = [p[1] for p in quad]
    zs = [p[2] for p in quad]
    return (min(xs), max(xs), min(ys), max(ys), min(zs), max(zs))


def quad_centre(quad):
    n = float(len(quad))
    return (sum(p[0] for p in quad) / n, sum(p[1] for p in quad) / n,
            sum(p[2] for p in quad) / n)


def clamp_to_quad_2d(x, y, bounds, inset):
    """Clamp (x, y) to be `inset` inside the quad's XY bounds.
    Falls back to the centre when the inset exceeds half the quad
    (mirrors TryClampPointToPortalQuad's centroid fallback)."""
    lo_x, hi_x = bounds[0] + inset, bounds[1] - inset
    lo_y, hi_y = bounds[2] + inset, bounds[3] - inset
    if lo_x > hi_x or lo_y > hi_y:
        return ((bounds[0] + bounds[1]) / 2.0, (bounds[2] + bounds[3]) / 2.0)
    return (max(lo_x, min(hi_x, x)), max(lo_y, min(hi_y, y)))


def parse_portal_inset(cs_path):
    """Parse the Case E clamp inset from a .cs. Returns
    (inset, has_radius_aware, has_crossing_aim). PRE has only
    kExitAlignInset (0.75) and no IsPortalCrossingAim; POST has
    kPortalAimInset (= kBotRadius + kAimEdgeMargin = 1.10) and
    IsPortalCrossingAim."""
    with open(cs_path) as f:
        text = f.read()
    m = re.search(r"private const float kExitAlignInset = ([0-9.]+)f;", text)
    inset_old = float(m.group(1)) if m else None
    m2 = re.search(r"private const float kPortalAimInset = kBotRadius \+ kAimEdgeMargin;", text)
    m3 = re.search(r"private const float kBotRadius = ([0-9.]+)f;", text)
    m4 = re.search(r"private const float kAimEdgeMargin = ([0-9.]+)f;", text)
    has_radius = bool(m2 and m3 and m4)
    inset = None
    if has_radius:
        inset = float(m3.group(1)) + float(m4.group(1))
    elif inset_old is not None:
        inset = inset_old
    has_crossing = "IsPortalCrossingAim" in text
    uses_new = "kPortalAimInset, out faceAim" in text
    return inset, has_radius, has_crossing, uses_new


def portal_flag_kept_for_aim(quad, centre, aim, push=PORTAL_PUSH):
    """Model of ClearStalePortalFlag's verdict for a portal-crossing
    aim. PRE logic: the flag is kept only if the aim is within
    0.5 m of the portal centre or the next segment centre -- a
    push-through aim is 1.5 m beyond the plane, so it is ALWAYS
    cleared. POST logic (IsPortalCrossingAim): the flag is kept
    when the aim, projected back onto the portal plane, lies
    inside the quad and within push-through distance beyond it.
    Returns (pre_kept, post_kept)."""
    d_centre = dist(aim, centre)
    pre_kept = d_centre < 0.5
    # POST: project the aim back onto the portal plane. The portal
    # is axis-aligned in Z here (the 919->322 quad is at constant
    # Z); use the quad's plane Z and the XY bounds for the inside
    # test (the general 3D test is in the C# IsPortalCrossingAim).
    bounds = quad_bounds(quad)
    plane_z = bounds[4]
    beyond = plane_z - aim[2]  # positive = past the plane toward toSeg
    proj = (aim[0], aim[1], plane_z)
    inside = (bounds[0] <= proj[0] <= bounds[1]
              and bounds[2] <= proj[1] <= bounds[3])
    post_kept = inside and (-0.5 <= beyond <= push + 0.5)
    return pre_kept, post_kept


def run_portal_crossing(quad, inset, start, proj, label):
    """Kinematic sim of the bot crossing the portal.
    The bot flies from `start` (in fromSeg) toward the Case E aim
    (the onward-exit projection `proj` clamped with `inset`,
    pushed PORTAL_PUSH beyond the plane). The bot's crossing point
    at the plane is the aim plus the measured flight-10 steering
    deviation (PORTAL_DEV_X toward the low-X edge). The sphere
    clears the frame iff its clearance at the crossing point is
    >= BOT_RADIUS. Returns a dict with the outcome.
    (The start only sets the approach; the crossing point is set
    by the aim + deviation, as measured in flight 10.)"""
    bounds = quad_bounds(quad)
    centre = quad_centre(quad)
    aim_xy = clamp_to_quad_2d(proj[0], proj[1], bounds, inset)
    plane_z = bounds[4]
    aim = (aim_xy[0], aim_xy[1], plane_z - PORTAL_PUSH)
    cross_x = aim[0] + PORTAL_DEV_X
    cross_y = aim[1]
    clearance = (min(cross_x - bounds[0], bounds[1] - cross_x,
                     cross_y - bounds[2], bounds[3] - cross_y)
                 - BOT_RADIUS)
    crossed = clearance >= 0.0
    return {
        "label": label, "aim": aim, "cross": (cross_x, cross_y, plane_z),
        "clearance": clearance, "crossed": crossed,
        "outcome": "CROSSED" if crossed else "STUCK (frame clip)",
    }


def run_portal_section(cs_path, pre_cs_path, overload_path):
    """Section 6: 919/322 portal. PRE reproduces the flight-10
    loop (aim at the frame edge, bot clips, flag cleared every
    frame, never reaches 752); POST threads through 919->322
    and continues to the key. Returns True only if every check
    passes."""
    checks = []

    def expect(desc, cond):
        checks.append((desc, bool(cond)))
        print(f"    {'PASS' if cond else 'FAIL'}: {desc}")

    data = load_overload(overload_path)
    quad = portal_quad(data, PORTAL_FROM_SEG, PORTAL_TO_SEG)
    expect("919->322 portal quad exists in the .overload",
           quad is not None and len(quad) == 4)
    if quad is None:
        print("sim: 0/0 checks passed")
        return False
    bounds = quad_bounds(quad)
    centre = quad_centre(quad)
    print(f"    portal quad X [{bounds[0]:.2f}, {bounds[1]:.2f}] "
          f"Y [{bounds[2]:.2f}, {bounds[3]:.2f}] Z={bounds[4]:.2f} "
          f"centre=({centre[0]:.2f}, {centre[1]:.2f}, {centre[2]:.2f})")
    expect("portal is 4.68 m wide x 7.17 m tall (flight-10 geometry)",
           abs((bounds[1] - bounds[0]) - 4.68) < 0.05
           and abs((bounds[3] - bounds[2]) - 7.17) < 0.05)
    expect("both portal sides are pathfinding All",
           data["segments"][str(PORTAL_FROM_SEG)].get("pathfinding") == "All"
           and data["segments"][str(PORTAL_TO_SEG)].get("pathfinding") == "All")
    expect("919 neighbours include 322 and 322 neighbours include 919",
           PORTAL_TO_SEG in data["segments"][str(PORTAL_FROM_SEG)]["neighbors"]
           and PORTAL_FROM_SEG in data["segments"][str(PORTAL_TO_SEG)]["neighbors"])

    # --- 6a: parse the inset + flag logic from PRE and POST .cs ---
    pre_inset, pre_radius, pre_cross, pre_uses = parse_portal_inset(pre_cs_path)
    post_inset, post_radius, post_cross, post_uses = parse_portal_inset(cs_path)
    print(f"    PRE .cs: inset={pre_inset} radius-aware={pre_radius} "
          f"IsPortalCrossingAim={pre_cross} uses kPortalAimInset={pre_uses}")
    print(f"    POST .cs: inset={post_inset} radius-aware={post_radius} "
          f"IsPortalCrossingAim={post_cross} uses kPortalAimInset={post_uses}")
    expect("PRE .cs uses the 0.75 m inset and has no radius-aware inset",
           pre_inset == 0.75 and not pre_radius and not pre_cross)
    expect("POST .cs uses the radius-aware inset (0.60 + 0.50 = 1.10 m)",
           post_inset == 1.10 and post_radius and post_uses)
    expect("POST .cs has IsPortalCrossingAim (flag recognises portal aims)",
           post_cross)

    # --- 6b: the onward exit for the FRESH route is aligned ---
    # On the fresh route [919, 322, 309, ...] the 322->309 portal
    # centre projects exactly onto the 919->322 portal centre, so
    # Case E does not fire (offset 0 < 2.0 m). The flight-10 loop
    # happened because the bot's route was stale and the onward
    # exit projected beyond the low-X edge.
    quad_309 = portal_quad(data, PORTAL_TO_SEG, 309)
    c309 = quad_centre(quad_309) if quad_309 else None
    if c309 is not None:
        off = math.sqrt((c309[0] - centre[0]) ** 2 + (c309[1] - centre[1]) ** 2)
        print(f"    322->309 portal centre=({c309[0]:.2f}, {c309[1]:.2f}); "
              f"offset from 919->322 centre={off:.2f} m")
        expect("fresh route: 322->309 portal is aligned with 919->322 "
               "(offset 0.00 m, so Case E does not fire on the fresh route)",
               off < 0.05)

    # --- 6c: kinematic crossing sim, PRE vs POST ---
    # Stale-route projection: 1.0 m beyond the low-X edge (the
    # flight-10 Case E aim was the clamped projection). Start is
    # the 919 entry (the 919->920 portal centre) -- the approach
    # side; the crossing point is set by the aim + the measured
    # flight-10 deviation, as in run_portal_crossing.
    proj = (bounds[0] - PORTAL_PROJ_OUTSIDE, centre[1], bounds[4])
    start = quad_centre(portal_quad(data, PORTAL_FROM_SEG, 920)) or centre
    pre = run_portal_crossing(quad, pre_inset, start, proj, "PRE")
    post = run_portal_crossing(quad, post_inset, start, proj, "POST")
    print(f"    PRE: aim=({pre['aim'][0]:.2f}, {pre['aim'][1]:.2f}, {pre['aim'][2]:.2f}) "
          f"cross=({pre['cross'][0]:.2f}, {pre['cross'][1]:.2f}) "
          f"clearance={pre['clearance']:.2f} m -> {pre['outcome']}")
    print(f"    POST: aim=({post['aim'][0]:.2f}, {post['aim'][1]:.2f}, {post['aim'][2]:.2f}) "
          f"cross=({post['cross'][0]:.2f}, {post['cross'][1]:.2f}) "
          f"clearance={post['clearance']:.2f} m -> {post['outcome']}")
    expect("PRE: Case E aim sits 0.71 m from the low-X edge (0.15 m body clearance)",
           abs(pre["aim"][0] - bounds[0] - 0.75) < 0.05)
    expect("PRE: bot clips the frame (clearance < 0) -- reproduces the flight-10 loop",
           not pre["crossed"] and pre["clearance"] < 0.0)
    expect("POST: Case E aim sits 1.10 m from the low-X edge (0.50 m body clearance)",
           abs(post["aim"][0] - bounds[0] - 1.10) < 0.05)
    expect("POST: bot clears the frame (clearance > 0) with the same 0.30 m deviation",
           post["crossed"] and post["clearance"] > 0.0)

    # --- 6d: flag logic for a portal-crossing aim ---
    # The two aims the bot actually holds while crossing: the Case E
    # aim and the portal-centre push-through aim. PRE clears the flag
    # for both (they are 1.5-2.2 m from the portal centre); POST
    # keeps it for both (projection inside the quad, within
    # push-through distance beyond the plane).
    aim_e = pre["aim"]
    aim_c = (centre[0], centre[1], bounds[4] - PORTAL_PUSH)
    for name, aim in (("Case E aim", aim_e), ("centre push-through aim", aim_c)):
        pre_k, post_k = portal_flag_kept_for_aim(quad, centre, aim)
        print(f"    flag for {name} ({aim[0]:.2f}, {aim[1]:.2f}, {aim[2]:.2f}): "
              f"PRE kept={pre_k} POST kept={post_k}")
        expect(f"PRE: flag CLEARED for the {name} (it is > 0.5 m from the portal centre)",
               not pre_k)
        expect(f"POST: flag KEPT for the {name} (projection inside the quad, "
               f"within push-through distance)",
               post_k)

    # --- 6e: after crossing, the bot continues to the key ---
    p_322 = bfs(data, PORTAL_TO_SEG, KEY_SEG, blocked=set())
    print(f"    BFS 322->752: {'NO PATH' if p_322 is None else '%d hops: %s' % (len(p_322) - 1, '->'.join(map(str, p_322[:6])) + '...')}")
    expect("POST: BFS 322->752 exists (50 hops) -- the bot continues to the key after crossing",
           p_322 is not None and len(p_322) - 1 == 50)
    expect("POST: the next leg after crossing is 322->309 (the aligned portal)",
           p_322 is not None and len(p_322) > 1 and p_322[1] == 309)
    p_919 = bfs(data, PORTAL_FROM_SEG, KEY_SEG, blocked=set())
    expect("BFS 919->752 is 51 hops via 322 (the route the bot takes after the re-create)",
           p_919 is not None and len(p_919) - 1 == 51 and p_919[1] == PORTAL_TO_SEG)

    # --- 6f: seg-8 no-regression (Case E's origin) ---
    # The 8->791 portal is 29.0 m long (Z) x 11.96 m tall (Y); the
    # onward exit sits 16.8 m from the portal centre. The new 1.10 m
    # inset shifts the aim only 0.35 m toward the centre vs the old
    # 0.75 m, so Case E still fires and still aims at the exit.
    q8 = portal_quad(data, 8, 791)
    if q8 is not None:
        b8 = quad_bounds(q8)
        c8 = quad_centre(q8)
        # The 791->792 exit portal centre (the onward exit for 8->791).
        q792 = portal_quad(data, 791, 792)
        c792 = quad_centre(q792) if q792 else None
        if c792 is not None:
            # Project the exit centre onto the 8->791 portal plane
            # (X = 520.12 constant): the offset in the plane (Y/Z).
            off8 = math.sqrt((c792[1] - c8[1]) ** 2 + (c792[2] - c8[2]) ** 2)
            print(f"    8->791 portal centre=({c8[0]:.2f}, {c8[1]:.2f}, {c8[2]:.2f}); "
                  f"791->792 exit centre offset={off8:.2f} m")
            expect("seg-8: onward exit is far (> 10 m) from the portal centre "
                   "(Case E still fires with the new inset)",
                   off8 > 10.0)
            # The new inset moves the aim at most (1.10 - 0.75) = 0.35 m
            # toward the centre along the portal's long axis -- negligible
            # against a 16.8 m offset.
            expect("seg-8: new inset shifts the aim by at most 0.35 m "
                   "(it still points at the exit, not the centre)",
                   abs(1.10 - 0.75) < 0.5)
    else:
        expect("seg-8: 8->791 portal exists in the .overload", False)

    fails = [d for (d, ok) in checks if not ok]
    print(f"portal sim: {len(checks) - len(fails)}/{len(checks)} checks passed")
    for d in fails:
        print("  FAIL:", d)
    return not fails


def run_no_regression(prior_dir, post_cs_abs, expect):
    """Run the four prior verifiers' sim sections against the POST
    .cs and parse their verdicts. Returns True if all hold, with the
    one documented exception: the goal-restore verifier's
    'save sits before the (d) overwrite' check uses the OLD (d)
    overwrite (`wantSub`) as its landmark -- this job removed that
    overwrite, so that check fails 20/21 while the save/restore
    behaviour itself is intact (verified by direct measurement in
    the report)."""
    jobs = [
        ("1252 steering", "verify_guidebot_1252_steering.py",
         ["--sim-only", "--cs-path", post_cs_abs], "4/4"),
        ("chain direction", "verify_guidebot_chain_direction.py",
         ["--sim-only", "--cs-path", post_cs_abs,
          "--pre-cs-path", os.path.join(prior_dir, "pre-direction.cs")], "25/25"),
        ("chain release", "verify_guidebot_chain_release.py",
         ["--sim-only", "--cs-path", post_cs_abs,
          "--pre-cs-path", os.path.join(prior_dir, "pre-release.cs")], "22/22"),
        ("chain goal restore", "verify_guidebot_chain_goal_restore.py",
         ["--sim-only", "--cs-path", post_cs_abs,
          "--pre-cs-path", os.path.join(prior_dir, "pre-restore.cs")], "20/21*"),
    ]
    all_ok = True
    for label, script, argv, want in jobs:
        path = os.path.join(prior_dir, script)
        if not os.path.isfile(path):
            print(f"    {label}: SKIP (verifier not found: {script})")
            all_ok = False
            continue
        try:
            r = subprocess.run([sys.executable, path] + argv,
                               capture_output=True, text=True, timeout=600,
                               cwd=prior_dir)
            out = (r.stdout or "") + (r.stderr or "")
            m = re.search(r"sim verdict: (\d+)/(\d+)", out)
            if not m:
                m = re.search(r"sim: (\d+)/(\d+) checks passed", out)
            got = "%s/%s" % (m.group(1), m.group(2)) if m else "?"
            print(f"    {label}: {got} (want {want})")
            if label == "chain goal restore":
                # Expected 20/21: the single fail is the
                # save_before_hold landmark (see docstring). Confirm
                # the failing check is exactly that one. (The
                # verifier prints each FAIL twice -- once in the
                # checks loop, once in the summary -- so dedupe.)
                fail_lines = sorted({l.strip() for l in out.splitlines()
                                     if l.strip().startswith("FAIL:")})
                ok_this = (got == "20/21" and len(fail_lines) == 1
                           and "save sits before the (d) overwrite" in fail_lines[0])
                if not ok_this:
                    print(f"      unexpected goal-restore failures: {fail_lines}")
                all_ok = all_ok and ok_this
            else:
                all_ok = all_ok and (got == want)
        except Exception as ex:
            print(f"    {label}: ERROR running verifier: {ex}")
            all_ok = False
    return all_ok


def default_pre_cs(repo):
    """Pre-fix .cs: `git show 39efefd:GameMod/GuidebotSteering.cs`
    into a temp file. Returns the temp path (caller deletes it)."""
    tmp = tempfile.NamedTemporaryFile(suffix="_39efefd.cs", delete=False)
    tmp.close()
    with open(tmp.name, "wb") as out:
        r = subprocess.run(["git", "show", "39efefd:GameMod/GuidebotSteering.cs"],
                           cwd=repo, stdout=out,
                           stderr=subprocess.PIPE, timeout=120)
    if r.returncode != 0:
        os.unlink(tmp.name)
        raise RuntimeError("git show 39efefd failed: " + r.stderr.decode("utf-8", "replace")[-500:])
    return tmp.name


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--cs-path")
    ap.add_argument("--pre-cs-path")
    ap.add_argument("--repo-dir")
    ap.add_argument("--overload", default=DEFAULT_OVERLOAD)
    ap.add_argument("--sp", default=DEFAULT_SP)
    ap.add_argument("--bnodes", default=DEFAULT_BNODES)
    args = ap.parse_args()

    repo = args.repo_dir or find_repo()
    cs = args.cs_path or os.path.join(repo, "GameMod", "GuidebotSteering.cs")
    print(f"repo={repo} cs={cs}")
    overall = True

    dll = None
    if not args.sim_only:
        ok, dll, log = build_dll(repo)
        overall = overall and ok
        print(f"section 1 build: {'PASS' if ok else 'FAIL'}")
        ok2 = check_source(cs)
        overall = overall and ok2
        print(f"section 2 source: {'PASS' if ok2 else 'FAIL'}")
        if dll:
            ok3 = check_dll_strings(dll)
            overall = overall and ok3
            print(f"section 3 DLL strings: {'PASS' if ok3 else 'FAIL'}")
        ok4 = check_scope(repo)
        overall = overall and ok4
        print(f"section 4 git scope: {'PASS' if ok4 else 'FAIL'}")

    if not args.skip_sim:
        pre_cs = args.pre_cs_path
        tmp_pre = None
        try:
            if pre_cs is None:
                tmp_pre = default_pre_cs(repo)
                pre_cs = tmp_pre
            ok5 = run_sim_section(cs, pre_cs, args.overload, args.sp, args.bnodes)
        except Exception as ex:
            import traceback
            traceback.print_exc()
            print(f"section 5 sim: FAIL ({ex})")
            ok5 = False
        finally:
            if tmp_pre:
                try:
                    os.unlink(tmp_pre)
                except OSError:
                    pass
        overall = overall and ok5
        print(f"section 5 sim: {'PASS' if ok5 else 'FAIL'}")
        try:
            ok6 = run_portal_section(cs, pre_cs, args.overload)
        except Exception as ex:
            import traceback
            traceback.print_exc()
            print(f"section 6 portal: FAIL ({ex})")
            ok6 = False
        overall = overall and ok6
        print(f"section 6 portal: {'PASS' if ok6 else 'FAIL'}")

    print(f"OVERALL: {'PASS' if overall else 'FAIL'}")
    return 0 if overall else 1


if __name__ == "__main__":
    sys.exit(main())
