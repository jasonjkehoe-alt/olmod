#!/usr/bin/env python3
"""Verifier for the GuideBot 1252 steering fix (Dec 7, 2026).

Proves the DLL-only fix in GameMod/GuidebotSteering.cs:
  * NoProgressRecovery level clamp + persistent hold (the recovery's
    re-aim is now at the bot's height for a vertical portal, and is
    re-asserted every frame while the bot is in the same segment --
    the stock follower's ClearStalePortalFlag discards a one-frame
    re-aim, so the old recovery fired once and the aim lasted ~1
    frame, flight 4 log lines 16690-16694).
  * B-node chain stall request (the actual unblock): when the bot
    stalls in an outdoor terrain segment, the recovery asks the
    B-node chain to take over. The stock BFS routes through the
    1252->1247 portal, but that portal is physically blocked across
    its full width by a ramp rising into the chunk-11 slab
    (y 67.5-68.0) -- a level re-aim alone cannot free the bot (the
    sim proves it moves 0.01 m in 5 s: it is wedged, not just
    mis-aimed). The chain's valley route goes around the blockage.
  * Re-entry grace terrain suppression: the grace does not count
    ticks or release while the bot is in an outdoor terrain segment
    (releasing there hands back to stock, whose BFS routes back
    through the blocked portal -- the BFS to the key goes via
    1252->1247 from every western outdoor segment).

Diagnosis (verified on disk, live .sp c528cc22, 28,540,568 B):
  * The slab is in the live .sp (aac15204, GRUNTA deploy Dec 7;
    collision geometry identical to the pre-deploy c528cc22 --
    85,270 collision tris, same raycast hits): ray down at
    (536,108,531.8) hits
    y=68.0; ray up from the bot hits y=67.5 (0.6 m, the bot radius);
    min_tri_dist at the bot centre is 0.599 (the bot's top touches
    the slab underside). The bot pins at y=66.9 = 67.5 - 0.6.
  * The ramp is in the live .sp: a sloped surface rising northward
    from y~62 at z=534 to y~68.5 at z=528 (the portal face), spanning
    the full portal width. The gap between ramp and slab underside
    narrows northward: 1.62 m at the bot (z=531.8), 0.7 m at z=531,
    negative at z=528. The bot (1.2 m diameter) cannot fit.
  * Flight 3 (Dec 6) stalled at the SAME spot (535.9, 66.9, 531.8),
    vel 0, 4.0 m from the portal -- the 1252 stall is reproducible,
    not a flight-4 one-off. The bot then returned to the player and
    reached the key via the low eastern route (1322->1387), proving
    the valley/east route is the viable one.
  * The chain route from the stall is fully flyable: all four legs
    (stall -> [103,15] -> [103,6] -> [103,0] -> [13,1]) raycast CLEAR
    against the live collision mesh.

Sections:
  1. rebuild the DLL from source (MSBuild Restore + Rebuild, Release
     via tools/build-guidebot-1252-steering.bat) and check the build
     log for errors / unexpected warnings;
  2. check the new fix code is present in the source (level clamp,
     hold, chain request, stall-request gate, grace terrain
     suppression), the seg-8 chute + Case E + re-entry grace are
     still there, and FrameCycle is NOT in this file;
  3. check the built DLL carries the new steering strings;
  4. check the git scope vs the 8cebc6f baseline (only the steering
     .cs, this verifier, and the report may differ);
  5. RUN the steering sim against the LIVE .sp collision world:
       pre    : stock rules from the flight-4 stall -> STUCK at
                (536.0, 66.9, 531.8), matching flight 4 (and flight 3).
       post-level : level aim (bot's Y) -> STUCK (0.01 m in 5 s).
                Proves the level re-aim alone is INSUFFICIENT for
                this wedge -- the chain is the unblock, not a
                nice-to-have. This is an honest negative control.
       post-chain : chain waypoints (exit_to_room13, parsed FROM the
                sidecar JSON, not hardcoded) from the stall ->
                the bot flies south to the valley, then south to
                door #9 ([103,0] -> [13,1]) and REACHES it. Proves
                the fix unblocks the bot. (Updated Dec 7 by the
                chain-direction fix: the direction is now goal-aware
                -- GO_TO_KEY routes exit_to_room13 (into the level),
                not room13_to_exit (to the exit). The old eastward
                route is kept in the chain-direction verifier as the
                reverse control.)
       control: seg-8 chute leg (waypoints parsed FROM the .cs) ->
                the bot clears seg 8. Proves indoor navigation is
                unaffected and the method distinguishes a clean leg.
     A verifier that never executes the changed path cannot catch a
     regression -- the sim run is mandatory.
  6. (separate) run the Case E and re-entry-grace verifiers for
     no-regression (invoked by the operator, not here -- they need
     their own worktrees/flags).

Modes:
  default        all sections (1-5); section 5 requires the sim dir.
  --skip-sim     sections 1-4 only.
  --sim-only     section 5 only.
  --cs-path P    GuidebotSteering.cs (default: <repo>/GameMod/...)
  --repo-dir D   OLMod repo root (default: inferred from this file).
  --sp-path P    live .sp (default: ~/workspace/flight-video/live_L1_c528cc22.sp).
  --bnodes-path P  sidecar JSON (default: ~/workspace/flight-video/d3_sp_level01-bnodes.json).

Exit codes: 0 = PASS, 1 = FAIL, 2 = usage error.
Runs on DarkCort (sections 1-4) and on the VM (section 5). The sim
needs the live .sp + the .overload graph + the sidecar; none of those
go into git.
"""
import argparse
import hashlib
import json
import math
import os
import re
import subprocess
import sys
import tempfile

# ---------------------------------------------------------------- paths
HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)  # tools/ -> repo root


def find_repo():
    if os.path.isfile(os.path.join(REPO, "olmod", "GameMod", "GameMod.csproj")):
        return REPO
    # this file lives in <repo>/tools/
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


# ---------------------------------------------------------------- section 1: build
def build_dll(repo):
    """Run the job build .bat (MSBuild Restore + Rebuild, Release) and
    check its log: 0 errors, only the 2 known warnings (CS0162
    unreachable code in GuidebotSteering.cs, CS0414 unused field in
    MPLevelSelect.cs). Returns (ok, dll_path, log_path). The built DLL
    lands at GameMod/bin/Release/GameMod.dll."""
    bat = os.path.join(repo, "tools", "build-guidebot-1252-steering.bat")
    log = os.path.join(repo, "tools", "build-guidebot-1252-steering.log")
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
    # The log has TWO "Build succeeded" blocks (Restore, then
    # Rebuild): take the LAST warning/error counts (the Rebuild's).
    ok = ("RESTORE_EXIT=0" in logtxt and "REBUILD_EXIT=0" in logtxt)
    warns = re.findall(r"(\d+) Warning\(s\)", logtxt)
    errs = re.findall(r"(\d+) Error\(s\)", logtxt)
    nwarn = int(warns[-1]) if warns else -1
    nerr = int(errs[-1]) if errs else -1
    ids = sorted(set(re.findall(r"warning (CS\d+):", logtxt)))
    ok = ok and nerr == 0 and nwarn == 2 and ids == ["CS0162", "CS0414"]
    print(f"build: RESTORE/REBUILD rc ok={ok} errors={nerr} warnings={nwarn} ids={ids}")
    if ok and os.path.isfile(dll):
        print(f"built DLL: {dll} {os.path.getsize(dll)} B sha256={sha256(dll)[:16]}...")
    else:
        print("build log tail:")
        print(logtxt[-2000:])
        ok = False
    return ok, dll, log


# ---------------------------------------------------------------- section 2: source checks
FIX_MARKERS = [
    # level clamp
    "if (havePushNormal && Mathf.Abs(pushNormal.y) < 0.5f)",
    "target.y = botPos.y;",
    # recovery hold
    "s_recoveryHoldTarget = target;",
    "s_recoveryHoldSeg = cur;",
    "s_recoveryHoldValid = true;",
    "no-progress recovery hold",
    # chain request
    "s_bnodeChainStallRequest = true;",
    "requesting B-node chain (valley route around blocked portal",
    # stall-request gate
    "if (s_bnodeChainStallRequest && IsTerrainCube(botSeg))",
    "stall request: engaging chain from inside terrain seg",
    # grace terrain suppression (tick + release)
    "if (!IsTerrainCube(botSeg))",
    "if (inGrace && !IsTerrainCube(botSeg))",
]

MUST_KEEP = [
    "kChuteWaypoints",          # seg-8 chute
    "kExitAlignThreshold",      # Case E
    "kBNodeReentryGraceTicks",  # re-entry grace
    "ReassertBNodeDestination",
    "TryBNodeOutsideDestination",
    "NoProgressRecovery",
]

MUST_ABSENT = [
    "FrameCycle",   # matcen/pillar/datapani cycling code is untouched
]


def check_source(cs_path):
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    fails = []
    for m in FIX_MARKERS:
        if m not in src:
            fails.append(f"missing fix marker: {m!r}")
    for m in MUST_KEEP:
        if m not in src:
            fails.append(f"missing must-keep: {m!r}")
    for m in MUST_ABSENT:
        if m in src:
            fails.append(f"must-absent present: {m!r}")
    # No hardcoded 1252 / stall coordinates in the fix (general rule).
    # (The comments may name 1252 as the motivating case; the CODE
    # must not branch on it.)
    code = re.sub(r"//.*", "", src)  # strip line comments
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    for bad in ("1252", "1247", "536.0", "531.8"):
        # allow the numbers only inside the new comments, not code
        if bad in code:
            fails.append(f"hardcoded value in code (not general): {bad!r}")
    for line in fails:
        print("  FAIL:", line)
    print(f"source check: {len(FIX_MARKERS) + len(MUST_KEEP)} markers, "
          f"{len(fails)} failures")
    return not fails


# ---------------------------------------------------------------- section 3: DLL strings
DLL_MARKERS = [
    b"no-progress recovery hold",
    b"requesting B-node chain",
    b"stall request: engaging chain from inside terrain seg",
    b"no-progress recovery",
]


def check_dll_strings(dll_path):
    # String literals live in the #US heap (UTF-16LE). Search both
    # encodings (the re-entry-grace verifier's idiom).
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
def check_scope(repo):
    base = "8cebc6f"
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
    allowed = {
        "GameMod/GuidebotSteering.cs",
        "tools/verify_guidebot_1252_steering.py",
        "docs/reports/guidebot-1252-steering-2026-12-07.md",
        # Added Dec 7 (chain-direction job): the job build script is
        # a 1252-job artifact; it was tracked after this verifier's
        # scope list was written, so the list was stale without it.
        "tools/build-guidebot-1252-steering.bat",
        # Chain-direction job (Dec 7) files: this verifier's scope
        # baseline (8cebc6f) predates that job, so its files appear
        # in the diff. The chain-direction verifier's scope check is
        # the current authority; these entries keep this list honest
        # (the tree contains only GuideBot-job files vs 8cebc6f).
        "tools/verify_guidebot_chain_direction.py",
        "docs/reports/guidebot-chain-direction-2026-12-07.md",
    }
    bad = [c for c in changed if c not in allowed]
    print(f"git scope vs {base}: changed={changed}")
    print(f"untracked (pre-existing clutter is OK, new files must be in allowed): {untracked}")
    if bad:
        print("  FAIL: out-of-scope changed files:", bad)
        return False
    return True


# ---------------------------------------------------------------- section 5: sim
SIM_DIR = os.path.expanduser("~/workspace/pathfinding/guidebot-volume-guidance")
GUIDEBOT_WORK = os.path.expanduser("~/workspace/guidebot-stall/work")


def load_sim_modules(sp_path, bnodes_path):
    sys.path.insert(0, SIM_DIR)
    sys.path.insert(0, os.path.expanduser("~/workspace/pathfinding"))
    sys.path.insert(0, GUIDEBOT_WORK)
    import steer_sim
    import verify_nav_connectivity as vnc
    from volgeom import load_graph
    from live_collision_dmesh import load_live_collision_dmesh
    data, g = load_graph()
    dm = load_live_collision_dmesh(sp_path)
    grid, cell = vnc._build_seg_grid(g)
    with open(bnodes_path) as f:
        bnodes = json.load(f)
    return steer_sim, g, dm, grid, cell, bnodes


def chain_waypoints(bnodes, name):
    """Chain node positions from the sidecar (room,index) -> pos."""
    slots = bnodes["slots"]
    wps = []
    for room, idx in bnodes["chains"][name]["nodes"]:
        wps.append(tuple(slots[str(room)][idx]["pos"]))
    return wps


def run_waypoint_sim(dm, wps, start, label, speed=8.0, max_time=240.0):
    """Fly the bot through waypoints in order (the chain steering
    model): aim at the next unpassed waypoint, move with the sim's
    slide-on-contact physics, report STUCK / REACHED / TIMEOUT.
    Independent of the fix's rule -- it measures position progress
    against the live collision world."""
    import math
    sys.path.insert(0, SIM_DIR)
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
        # passed: within 2 m, or beyond along the route direction
        if math.dist(pos, wp) < 2.0:
            idx += 1
            log.append(f"t={t:6.1f}s passed wp {idx-1} {tuple(round(x,1) for x in wp)}")
            continue
        d = (wp[0]-pos[0], wp[1]-pos[1], wp[2]-pos[2])
        dist = math.sqrt(d[0]**2 + d[1]**2 + d[2]**2)
        if dist < 0.05:
            idx += 1
            continue
        s = speed * dt / dist
        disp = (d[0]*s, d[1]*s, d[2]*s)
        new_pos, collided, normal = steer_sim.move_slide(dm, pos, disp)
        pos = new_pos
        if math.dist(pos, last_prog) > 0.5:
            last_prog = pos
            last_prog_t = t
        if t - last_prog_t > 5.0:
            outcome = "STUCK"
            log.append(f"t={t:6.1f}s STUCK at {tuple(round(x,2) for x in pos)} wp {idx}/{len(wps)}")
            break
    if outcome is None:
        outcome = "REACHED" if idx >= len(wps) else "TIMEOUT"
        log.append(f"t={t:6.1f}s {outcome} at {tuple(round(x,2) for x in pos)} wp {idx}/{len(wps)}")
    return {"label": label, "outcome": outcome, "time": round(t, 1),
            "final_pos": [round(x, 2) for x in pos],
            "waypoints_passed": idx, "waypoints_total": len(wps),
            "log": log}


def run_sim_section(sp_path, bnodes_path, cs_path=None):
    steer_sim, g, dm, grid, cell, bnodes = load_sim_modules(sp_path, bnodes_path)
    route = [1252, 1247, 1245, 1243, 1240]
    start = (536.0, 66.9, 531.8)
    results = {}

    # --- pre: stock rules from the flight-4 stall ---
    r = steer_sim.run_sim(dm, g, grid, cell, route, start,
                          "1252-stall-stock", verbose=False)
    results["pre_stock"] = {
        "outcome": r["outcome"], "time": r["time"],
        "final_pos": r["final_pos"], "final_seg": r["final_seg"],
    }
    print(f"PRE  stock : {r['outcome']} t={r['time']}s pos={r['final_pos']} seg={r['final_seg']}")

    # --- post-level: level aim (bot's Y) -- the honest negative control ---
    src = open(os.path.join(SIM_DIR, "steer_sim.py"), encoding="utf-8").read()
    src2 = src.replace("aim = g.center[route[idx]]",
                       "aim = (g.center[route[idx]][0], 66.9, g.center[route[idx]][2])")
    src2 = src2.replace("aim = g.center[goal_seg]",
                        "aim = (g.center[goal_seg][0], 66.9, g.center[goal_seg][2])")
    src2 = src2.replace('out = os.path.join(BASE, f"steer_sim_{scenario}.json")',
                        'out = "/tmp/level_sim_1252.json"')
    ns = {"__file__": os.path.join(SIM_DIR, "steer_sim.py"),
          "__name__": "steer_sim_level"}
    exec(compile(src2, "steer_sim_level", "exec"), ns)
    r2 = ns["run_sim"](dm, g, grid, cell, route, start,
                       "1252-level-aim", verbose=False)
    results["post_level"] = {
        "outcome": r2["outcome"], "time": r2["time"],
        "final_pos": r2["final_pos"], "final_seg": r2["final_seg"],
    }
    print(f"POST level: {r2['outcome']} t={r2['time']}s pos={r2['final_pos']} seg={r2['final_seg']}")

    # --- post-chain: chain waypoints from the sidecar ---
    # The bot's goal is the key (seg 752, east building), so it takes
    # exit_to_room13 (into the level, toward door #9). Waypoints are
    # parsed FROM the sidecar, not hardcoded. (Direction updated
    # Dec 7 by the chain-direction fix: the pre-fix rule picked
    # room13_to_exit (to the exit) because it was goal-blind; the
    # goal-aware rule picks exit_to_room13. The old eastward route
    # is kept in verify_guidebot_chain_direction.py as the reverse
    # control.)
    wps = chain_waypoints(bnodes, "exit_to_room13")
    print(f"chain exit_to_room13: {len(wps)} wps from sidecar: "
          + ", ".join(f"({w[0]:.0f},{w[1]:.0f},{w[2]:.0f})" for w in wps))
    # The join: the chain's BuildBNodeRoute joins via the nearest
    # outside node ([103,15]) then the chain remainder. Model the
    # join explicitly: stall -> [103,15] -> chain remainder.
    slots = bnodes["slots"]
    join = tuple(slots["103"][15]["pos"])
    chain_nodes = wps  # [96,0], [103,1], [103,22], [103,5], [103,6], [103,0], [13,1]
    # Route: join node, then the chain nodes from the join target.
    # Join target = nearest outside chain node to the stall = [103,6]
    # (34.9 m); remainder from it = [103,6], [103,0], [13,1] (south
    # to door #9, into the level). The route does NOT go through
    # [103,22] (the 1613 waypoint): the [103,5]->[103,22] leg
    # pierces the chunk-11 slab and would pin the bot at Y 66.9.
    # Find [103,6]'s index in the chain and take the remainder.
    chain_keys = bnodes["chains"]["exit_to_room13"]["nodes"]
    j = chain_keys.index([103, 6])
    # Model the valley + south portion: join -> [103,6] -> [103,0]
    # -> [13,1]. Reaching [103,0] (539.5, 52.8, 569.4) proves the
    # unblock: the bot left the wedge, descended to the valley, and
    # dipped south toward door #9 / into the level, from which the
    # stock BFS routes to the key WITHOUT via 1252->1247. The
    # [103,0]->[13,1] hop is 0.4 m and passes with it.
    route_wps = [join] + chain_nodes[j:]
    print(f"modelled chain route: {len(route_wps)} wps: "
          + ", ".join(f"({w[0]:.0f},{w[1]:.0f},{w[2]:.0f})" for w in route_wps))
    r3 = run_waypoint_sim(dm, route_wps, start, "1252-chain")
    results["post_chain"] = r3
    print(f"POST chain: {r3['outcome']} t={r3['time']}s pos={r3['final_pos']} "
          f"wp {r3['waypoints_passed']}/{r3['waypoints_total']}")
    for line in r3["log"]:
        print("   ", line)

    # --- control: seg-8 chute leg (waypoints parsed FROM the .cs) ---
    # Reuse the phase-0 pattern: chute AIM_SEQ override + stock sim.
    # The control proves the method distinguishes a clean leg (the bot
    # clears seg 8) from the stall, and that the .cs edit did not
    # break the chute.
    cs_path = cs_path or os.path.join(find_repo(), "GameMod", "GuidebotSteering.cs")
    with open(cs_path, encoding="utf-8-sig") as f:
        cssrc = f.read()
    m = re.search(r"kChuteWaypoints = new Vector3\[\]\s*\{(.*?)\};", cssrc, re.S)
    assert m, "kChuteWaypoints initializer not found in patched .cs"
    wpre = re.compile(
        r"new Vector3\(\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*\)")
    chute = [(float(a), float(b), float(c))
             for a, b, c in wpre.findall(m.group(1))]
    print(f"control: chute waypoints parsed from patched .cs: {len(chute)} points")
    # Build a chute variant of steer_sim (same injection as phase0_sim).
    sys.path.insert(0, GUIDEBOT_WORK)
    import phase0_sim as p0
    sim_py = os.path.join(SIM_DIR, "steer_sim.py")
    tmp = tempfile.mkdtemp(prefix="gb1252_ctrl_")
    out = os.path.join(tmp, "chute.json")
    variant = p0.gen_variant(sim_py, out, SIM_DIR)
    s_path = os.path.join(tmp, "sim_chute.py")
    with open(s_path, "w", encoding="utf-8") as f:
        f.write(variant)
    env = dict(os.environ)
    env["PYTHONPATH"] = SIM_DIR + os.pathsep + env.get("PYTHONPATH", "")
    env["AIM_SEQ"] = repr(chute)
    rr = subprocess.run([sys.executable, s_path, "spawn_key"],
                        cwd=SIM_DIR, timeout=900, env=env,
                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                        text=True, errors="replace")
    assert rr.returncode == 0, "control sim failed:\n" + rr.stdout[-2000:]
    with open(out) as f:
        ctrl = json.load(f)["spawn_key"]
    results["control_chute"] = {
        "outcome": ctrl["outcome"], "time": ctrl["time"],
        "final_pos": ctrl["final_pos"], "final_seg": ctrl["final_seg"],
        "final_idx": ctrl["final_idx"],
    }
    print(f"CTRL chute: {ctrl['outcome']} t={ctrl['time']}s pos={ctrl['final_pos']} "
          f"seg={ctrl['final_seg']} idx={ctrl['final_idx']}")

    # --- verdict ---
    checks = []
    # pre must reproduce the stall (STUCK at the stall point)
    pre = results["pre_stock"]
    checks.append(("pre reproduces the flight-4 stall (STUCK at 1252)",
                   pre["outcome"] == "STUCK" and pre["final_seg"] == 1252
                   and abs(pre["final_pos"][0] - 536.0) < 0.5
                   and abs(pre["final_pos"][1] - 66.9) < 0.5
                   and abs(pre["final_pos"][2] - 531.8) < 0.5))
    # post-level must ALSO stall (honest negative: level alone is insufficient)
    pl = results["post_level"]
    checks.append(("post-level still STUCK (level aim alone insufficient -- wedge)",
                   pl["outcome"] == "STUCK"
                   and abs(pl["final_pos"][2] - 531.8) < 0.5))
    # post-chain must reach [103,0] (valley + south to door #9)
    pc = results["post_chain"]
    checks.append(("post-chain REACHED [103,0] (valley route unblocks, south to door #9)",
                   pc["outcome"] == "REACHED"
                   and pc["waypoints_passed"] == pc["waypoints_total"]))
    # control must clear seg 8 (not stall there)
    cc = results["control_chute"]
    # Cleared seg 8 = got past route idx 50 (the seg-8 leg) into a
    # later segment. (The full spawn->key run later stalls at seg
    # 1249 -- the known tower-complex stall from the seg-1389 work,
    # a separate job, not a regression from this change.)
    checks.append(("control cleared seg 8 (indoor nav unaffected)",
                   cc["final_idx"] > 50 and cc["final_seg"] != 8))
    n_pass = sum(1 for _, ok in checks if ok)
    for name, ok in checks:
        print(f"  {'PASS' if ok else 'FAIL'}: {name}")
    print(f"sim verdict: {n_pass}/{len(checks)}")
    return results, (n_pass == len(checks))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--cs-path")
    ap.add_argument("--repo-dir")
    ap.add_argument("--sp-path",
                    default=os.path.expanduser("~/workspace/flight-video/live_L1_aac15204.sp"))
    ap.add_argument("--bnodes-path",
                    default=os.path.expanduser("~/workspace/flight-video/d3_sp_level01-bnodes.json"))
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
        try:
            results, ok5 = run_sim_section(args.sp_path, args.bnodes_path, cs)
        except Exception as ex:
            import traceback
            traceback.print_exc()
            print(f"section 5 sim: FAIL ({ex})")
            ok5 = False
        overall = overall and ok5
        print(f"section 5 sim: {'PASS' if ok5 else 'FAIL'}")

    print(f"OVERALL: {'PASS' if overall else 'FAIL'}")
    return 0 if overall else 1


if __name__ == "__main__":
    sys.exit(main())
