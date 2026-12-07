#!/usr/bin/env python3
"""Verifier for the GuideBot chain-direction fix (Dec 7, 2026).

Flight 6 proved the 1252 steering fix's chain stall request works
(it fired at line 18233 and the chain engaged), but SelectBNodeChain
picked the WRONG direction: room13_to_exit (goalSeg 1708, the
forcefield exit) instead of exit_to_room13 (toward room 13 / the
key). The bot flew to the exit instead of dipping down into the
level through door #9, then stalled at (666.7, 66.9, 451.4) in seg
1613 (waypoint [103,22], 4.6 m above the bot, under the chunk-11
slab).

Root cause (verified on disk, see the report): SelectBNodeChain
decided the direction from the PLAYER's position alone (inside ->
*_to_exit, outside -> exit_to_room*). It took no goal/submode
input, so it could not know the bot's submode was GO_TO_KEY (goal
752, the key, inside the level). In flight 6 the player was inside
near door #9, so branch 1 fired and returned room13_to_exit (the
chain nearest the bot).

Fix (GameMod/GuidebotSteering.cs, general -- no hardcoded
segments/coordinates/chain names):
  * Direction from the bot's submode (its objective): GO_TO_EXIT /
    GO_TO_SURFACE -> toward the exit (*_to_exit); GO_TO_KEY and the
    other indoor objectives -> toward a room/re-entry point
    (exit_to_room*); GO_TO_PLAYER / WANDER_NEAR_PLAYER -> follow
    the player (inside -> into the level, outside -> to the exit).
    New helper ChainDirectionToExit. A 3D-distance rule ("closest
    chain end to the goal") does NOT work: the key (736.7, 37.0,
    420.5) is 75 m from the exit end but 248 m from the room-13
    end, so it would pick the exit end -- the wrong direction.
  * Room (13 vs 46) choice unchanged: nearest chain to the bot
    when there is no player or the player is inside; far-end
    distance to the player when the player is outside and the
    direction is into the level; when the direction is to the exit
    and the player is outside, both chains end at the same exit,
    so the far end cannot discriminate -- nearest chain to the
    bot.
  * Latch: the chain engagement OVERWRITES the submode
    (GO_TO_SURFACE outbound / GO_TO_EXIT on the return), so
    re-selecting every tick would read the overwritten submode and
    flip an outbound chain back to the exit. The call site now
    selects only at fresh engagement (no chain active); while a
    chain is active the latched chain stands.

Diagnosis (verified on disk):
  * Flight-6 log: line 18233 stall request fired; line 18236
    "chain room13_to_exit selected (playerInside=True,
    havePlayer=True) route 10 wps (join 103:15 -> 103:6 via 1
    hops, 6 pts -> 10 wps (4 subdivided)) goalSeg=1708"; POS LOG
    t=55.5s: bot goal=1708, submode=GO_TO_EXIT, special_goal=752
    (the key -- the chain overwrote goal + submode but NOT
    special_goal). Only ONE chain selection line in the log.
  * The 1613 stall is a CONSEQUENCE of the wrong direction: the
    leg [103,5] (553.7, 52.9, 464.2) -> [103,22] (666.7, 71.5,
    451.4) PIERCES the chunk-11 slab (it crosses Y 67.5 at
    (642.4, 67.5, 454.2), inside the slab's X[365,675] Z[368,669]
    box), so a bot following it from the west gets pinned at
    Y 66.9 (67.5 - 0.6 radius) 4.6 m below the waypoint and cannot
    climb to it. On the correct chain (exit_to_room13) the bot
    goes from the join [103,6] SOUTH to [103,0]/[13,1] (door #9)
    and never approaches [103,22] from the west/below. The slab
    leg is a latent geometry issue in the sidecar chain data (do
    NOT modify the sidecar); the direction fix avoids it for the
    GO_TO_KEY case. Flight 3's room13_to_exit completion is
    consistent: the bot joined near the exit and skipped the
    [103,5]->[103,22] leg via the IsPassed advance loop.

Sections:
  1. rebuild the DLL from source (MSBuild Restore + Rebuild,
     Release via tools/build-guidebot-1252-steering.bat -- the job
     build script, same project) and check the build log for
     errors / unexpected warnings;
  2. check the new fix code is present in the source
     (ChainDirectionToExit + its cases, the latch, the wantExit
     branches), the 1252 steering / Case E / re-entry grace
     markers are still there, and FrameCycle is NOT in this file;
     no flight-6-specific segment/coordinate is hardcoded in code;
  3. check the built DLL carries the new method name
     (ChainDirectionToExit, in the metadata #Strings heap);
  4. check the git scope vs the 8cebc6f baseline (only the
     steering .cs, the two GuideBot verifiers, and the two reports
     may differ);
  5. SELECTION SIM (the core -- measures the selection, not the
     flight): parse the direction rule FROM the new .cs
     (ChainDirectionToExit switch: case labels -> return
     expressions), simulate SelectBNodeChain with sidecar-computed
     distances (NearestChainDistance / TryGetChainEnd from the
     sidecar JSON), and verify:
       pre  : the pre-fix rule (branch 1, from the a3eb3b0 .cs)
              returns room13_to_exit for the flight-6 inputs
              (GO_TO_KEY, player inside) -- reproduces the bug.
       post : the post-fix rule returns exit_to_room13 for the
              flight-6 inputs -- into the level, toward door #9.
       reverse control (GO_TO_EXIT + player outside): post
              returns room13_to_exit (to the exit); pre returns
              exit_to_room46 (outbound -- wrong direction). The
              control discriminates the direction rule from the
              room rule: it proves the fix routes by GOAL, not by
              player position alone.
       GO_TO_KEY + player outside: post returns exit_to_room46
              (into the level); pre agrees -- the working path is
              unchanged.
       GO_TO_PLAYER / WANDER_NEAR_PLAYER (player inside and
              outside): post follows the player; pre picks the
              wrong direction in both cases.
       GO_TO_SURFACE + player inside: post returns
              room13_to_exit -- the chain-set submode case, which
              proves the latch is REQUIRED (a re-selection with
              the overwritten submode would flip an outbound
              chain).
       latch (two ticks): tick 1 GO_TO_KEY -> exit_to_room13
              (chain engaged, submode overwritten to
              GO_TO_SURFACE); tick 2 (chain active) -> latched
              exit_to_room13, NOT re-selected to room13_to_exit.
       route endpoint (measures differently from the fix):
              the post-fix route's last node is within 2 m of
              the room-13 chain end (door #9 area, from the
              sidecar) and >100 m from the exit chain end -- the
              route ends in the level, not at the exit.
       [103,22] absence: the post-fix route's chain node keys
              do not contain [103,22] (the 1613 waypoint) -- the
              bot never approaches the slab-piercing leg.
       flight sim: the post-fix chain route (join [103,15] ->
              [103,6] -> [103,0] -> [13,1]) flies REACHED [103,0]
              against the live .sp collision world -- the
              corrected route is flyable (this is also the
              updated expectation for the 1252 steering verifier).
     A verifier that never executes the changed path cannot catch
     a regression -- the selection sim + flight sim are mandatory.
  6. (separate) run the 1252 steering (updated expectation),
     Case E, and re-entry-grace verifiers for no-regression
     (invoked by the operator, not here -- they need their own
     worktrees/flags).

Modes:
  default        all sections (1-5); section 5 requires the sim dir.
  --skip-sim     sections 1-4 only.
  --sim-only     section 5 only.
  --cs-path P    GuidebotSteering.cs (default: <repo>/GameMod/...)
  --pre-cs-path P  pre-fix (a3eb3b0) GuidebotSteering.cs
                   (default: ~/workspace/guidebot-stall/work/GuidebotSteering_1252fix.cs).
  --repo-dir D   OLMod repo root (default: inferred from this file).
  --sp-path P    live .sp (default: ~/workspace/flight-video/live_L1_aac15204.sp).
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

# ---------------------------------------------------------------- paths
HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)  # tools/ -> repo root


def find_repo():
    if os.path.isfile(os.path.join(REPO, "olmod", "GameMod", "GameMod.csproj")):
        return REPO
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
    # direction helper + latch + wantExit branches
    "static bool ChainDirectionToExit(AIGuidebotSubmodeType botSubmode,",
    "case AIGuidebotSubmodeType.GO_TO_EXIT:",
    "case AIGuidebotSubmodeType.GO_TO_SURFACE:",
    "case AIGuidebotSubmodeType.GO_TO_KEY:",
    "case AIGuidebotSubmodeType.GO_TO_PLAYER:",
    "case AIGuidebotSubmodeType.WANDER_NEAR_PLAYER:",
    "return !havePlayer || !playerInside;",
    "bool wantExit = ChainDirectionToExit(botSubmode, playerInside, havePlayer);",
    "(wantExit ? \"room46_to_exit\" : \"exit_to_room46\")",
    "(wantExit ? \"room13_to_exit\" : \"exit_to_room13\")",
    "string want = (inGrace || s_bnodeChain != null) ? s_bnodeChain : SelectBNodeChain(graph, botPos, playerPos, havePlayer, playerInside, Robot.AI_guidebot_submode);",
    # new signature (submode parameter)
    "AIGuidebotSubmodeType botSubmode)",
]

MUST_KEEP = [
    # 1252 steering fix
    "if (havePushNormal && Mathf.Abs(pushNormal.y) < 0.5f)",
    "s_bnodeChainStallRequest = true;",
    "if (s_bnodeChainStallRequest && IsTerrainCube(botSeg))",
    "if (inGrace && !IsTerrainCube(botSeg))",
    # Case E / seg-8 chute
    "kChuteWaypoints",
    "kExitAlignThreshold",
    # re-entry grace
    "kBNodeReentryGraceTicks",
    "ReassertBNodeDestination",
    "TryBNodeOutsideDestination",
    "NoProgressRecovery",
]

MUST_ABSENT = [
    "FrameCycle",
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
    # The old (pre-fix) call site must be gone: the 5-arg call
    # without the submode.
    if "SelectBNodeChain(graph, botPos, playerPos, havePlayer, playerInside);" in src:
        fails.append("old 5-arg SelectBNodeChain call site still present")
    # No hardcoded flight-6 / 1252 / 1613 values in the CODE (the
    # comments may name them as the motivating case; the code must
    # not branch on them). Chain NAME strings ("room13_to_exit",
    # etc.) are the sidecar's chain names, not hardcoded segments --
    # they are the same strings the pre-existing code used.
    code = re.sub(r"//.*", "", src)  # strip line comments
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    for bad in ("1252", "1247", "536.0", "531.8", "1708", "752", "1613", "666.7", "451.4"):
        if bad in code:
            fails.append(f"hardcoded value in code (not general): {bad!r}")
    for line in fails:
        print("  FAIL:", line)
    print(f"source check: {len(FIX_MARKERS) + len(MUST_KEEP)} markers, "
          f"{len(fails)} failures")
    return not fails


# ---------------------------------------------------------------- section 3: DLL strings
DLL_MARKERS = [
    b"ChainDirectionToExit",  # new method name (metadata #Strings heap)
    b"no-progress recovery hold",  # 1252 steering (must-keep)
    b"requesting B-node chain",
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
        "tools/build-guidebot-1252-steering.bat",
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


# ---------------------------------------------------------------- section 5: selection sim
SIM_DIR = os.path.expanduser("~/workspace/pathfinding/guidebot-volume-guidance")
GUIDEBOT_WORK = os.path.expanduser("~/workspace/guidebot-stall/work")

# Flight-6 inputs (from the log, see the report):
BOT_POS = (536.0, 66.9, 531.8)          # stall point, seg 1252
PLAYER_INSIDE_POS = (530.0, 51.0, 577.0)  # player inside near door #9
PLAYER_OUTSIDE_POS = (676.2, 69.8, 451.2)  # player outside at the exit ([96,0])
KEY_POS = (736.7, 37.0, 420.5)           # key, seg 752


def load_bnodes(bnodes_path):
    with open(bnodes_path) as f:
        return json.load(f)


def chain_waypoints(bnodes, name):
    """Chain node positions from the sidecar (room,index) -> pos."""
    slots = bnodes["slots"]
    return [tuple(slots[str(room)][idx]["pos"])
            for room, idx in bnodes["chains"][name]["nodes"]]


def chain_keys(bnodes, name):
    return [tuple(k) for k in bnodes["chains"][name]["nodes"]]


def nearest_chain_distance(bnodes, name, point):
    """GuidebotBnodes.NearestChainDistance: shortest 3D distance from
    a point to any node of the chain, or -1 when the chain is absent."""
    if name not in bnodes["chains"]:
        return -1.0
    best = None
    for p in chain_waypoints(bnodes, name):
        d = math.dist(point, p)
        if best is None or d < best:
            best = d
    return best if best is not None else -1.0


def chain_end(bnodes, name):
    """GuidebotBnodes.TryGetChainEnd: last node (travel order)."""
    if name not in bnodes["chains"]:
        return None
    return chain_waypoints(bnodes, name)[-1]


def parse_direction_rule(cs_path):
    """Parse ChainDirectionToExit FROM the .cs (not a re-type): extract
    the switch's (case label -> return expression) mapping and build
    the direction function. The return expressions are 'true',
    'false', or '!havePlayer || !playerInside' (player-following).
    Returns (rule_fn, parsed_cases) where rule_fn(submode,
    playerInside, havePlayer) -> wantExit (True = toward the exit).
    Raises if the method is missing or unparsable."""
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    m = re.search(r"static bool ChainDirectionToExit\(.*?\)\s*\{(.*?)\n        \}",
                  src, re.S)
    assert m, "ChainDirectionToExit method not found in patched .cs"
    body = m.group(1)
    # Collect case groups: consecutive 'case X:' lines followed by a
    # single 'return <expr>;' -- the C# switch falls through the
    # grouped cases to the shared return.
    cases = {}
    default_expr = None
    for block in re.finditer(
            r"((?:case AIGuidebotSubmodeType\.(\w+):\s*\n\s*)+)"
            r"return\s+([^;]+);", body):
        labels = re.findall(r"case AIGuidebotSubmodeType\.(\w+):", block.group(1))
        expr = block.group(3).strip()
        for lab in labels:
            cases[lab] = expr
    dm = re.search(r"default:\s*\n\s*//[^\n]*\n\s*//[^\n]*\n\s*//[^\n]*\n\s*return\s+([^;]+);",
                   body)
    if dm is None:
        dm = re.search(r"default:\s*(?:\n\s*//[^\n]*)*\n\s*return\s+([^;]+);", body)
    assert dm, "default case not found in ChainDirectionToExit"
    default_expr = dm.group(1).strip()
    assert cases, "no case labels parsed from ChainDirectionToExit"

    def eval_expr(expr, playerInside, havePlayer):
        expr = expr.strip()
        if expr == "true":
            return True
        if expr == "false":
            return False
        if expr == "!havePlayer || !playerInside":
            return (not havePlayer) or (not playerInside)
        raise AssertionError(f"unparsable return expression: {expr!r}")

    def rule(submode, playerInside, havePlayer):
        expr = cases.get(submode, default_expr)
        return eval_expr(expr, playerInside, havePlayer)

    return rule, cases, default_expr


def select_pre(bnodes, botPos, playerPos, havePlayer, playerInside):
    """The PRE-fix SelectBNodeChain (a3eb3b0), transcribed from the
    pre-fix .cs: direction from the player's position alone
    (inside/no-player -> *_to_exit nearest the bot; outside ->
    exit_to_room* whose far end is nearest the player)."""
    suffix = ""
    if not havePlayer or playerInside:
        c46, c13 = "room46_to_exit", "room13_to_exit"
        d46 = nearest_chain_distance(bnodes, c46, botPos)
        d13 = nearest_chain_distance(bnodes, c13, botPos)
        if d46 < 0 and d13 < 0:
            return None
        if d46 < 0:
            return c13
        if d13 < 0:
            return c46
        return c46 if d46 <= d13 else c13
    far46 = chain_end(bnodes, "exit_to_room46")
    far13 = chain_end(bnodes, "exit_to_room13")
    if far46 is None and far13 is None:
        return None
    if far46 is None:
        return "exit_to_room13"
    if far13 is None:
        return "exit_to_room46"
    return ("exit_to_room46" if math.dist(playerPos, far46) <= math.dist(playerPos, far13)
            else "exit_to_room13")


def select_post(bnodes, botPos, playerPos, havePlayer, playerInside, submode, rule):
    """The POST-fix SelectBNodeChain, driven by the direction rule
    PARSED from the new .cs (not re-typed): direction from the
    submode, room choice as before."""
    suffix = ""
    wantExit = rule(submode, playerInside, havePlayer)
    if not havePlayer or playerInside:
        c46 = ("room46_to_exit" if wantExit else "exit_to_room46")
        c13 = ("room13_to_exit" if wantExit else "exit_to_room13")
        d46 = nearest_chain_distance(bnodes, c46, botPos)
        d13 = nearest_chain_distance(bnodes, c13, botPos)
        if d46 < 0 and d13 < 0:
            return None
        if d46 < 0:
            return c13
        if d13 < 0:
            return c46
        return c46 if d46 <= d13 else c13
    if not wantExit:
        far46 = chain_end(bnodes, "exit_to_room46")
        far13 = chain_end(bnodes, "exit_to_room13")
        if far46 is None and far13 is None:
            return None
        if far46 is None:
            return "exit_to_room13"
        if far13 is None:
            return "exit_to_room46"
        return ("exit_to_room46" if math.dist(playerPos, far46) <= math.dist(playerPos, far13)
                else "exit_to_room13")
    c46, c13 = "room46_to_exit", "room13_to_exit"
    d46 = nearest_chain_distance(bnodes, c46, botPos)
    d13 = nearest_chain_distance(bnodes, c13, botPos)
    if d46 < 0 and d13 < 0:
        return None
    if d46 < 0:
        return c13
    if d13 < 0:
        return c46
    return c46 if d46 <= d13 else c13


def select_tick(bnodes, botPos, playerPos, havePlayer, playerInside,
                submode, rule, active_chain):
    """Model the call site (the latch): if a chain is active, the
    latched chain stands (no re-selection); otherwise select fresh.
    Returns (chain, new_active_chain, new_submode_after_engagement)
    -- the engagement overwrites the submode (GO_TO_SURFACE
    outbound / GO_TO_EXIT on the return), exactly as the .cs does."""
    if active_chain is not None:
        return active_chain, active_chain, submode
    want = select_post(bnodes, botPos, playerPos, havePlayer, playerInside,
                       submode, rule)
    if want is None:
        return None, None, submode
    returning = want.endswith("_to_exit")
    new_sub = "GO_TO_EXIT" if returning else "GO_TO_SURFACE"
    return want, want, new_sub


def run_sim_section(sp_path, bnodes_path, cs_path, pre_cs_path):
    bnodes = load_bnodes(bnodes_path)
    checks = []

    # --- sanity: sidecar has the four chains; print the distances
    # the room choice depends on (measured from the sidecar, not
    # from the fix).
    d13_exit = nearest_chain_distance(bnodes, "room13_to_exit", BOT_POS)
    d46_exit = nearest_chain_distance(bnodes, "room46_to_exit", BOT_POS)
    d13_in = nearest_chain_distance(bnodes, "exit_to_room13", BOT_POS)
    d46_in = nearest_chain_distance(bnodes, "exit_to_room46", BOT_POS)
    print(f"sidecar: bot->room13_to_exit {d13_exit:.1f} m, "
          f"bot->room46_to_exit {d46_exit:.1f} m, "
          f"bot->exit_to_room13 {d13_in:.1f} m, "
          f"bot->exit_to_room46 {d46_in:.1f} m")
    print(f"sidecar: exit end {chain_end(bnodes, 'room13_to_exit')}, "
          f"room13 end {chain_end(bnodes, 'exit_to_room13')}")
    # 3D distance to the goal is NOT the direction signal (it would
    # pick the exit end: 75 m vs 248 m) -- prove it from the sidecar.
    exit_end = chain_end(bnodes, "room13_to_exit")
    room13_end = chain_end(bnodes, "exit_to_room13")
    print(f"3D key->exit end {math.dist(KEY_POS, exit_end):.1f} m, "
          f"key->room13 end {math.dist(KEY_POS, room13_end):.1f} m "
          f"(distance would pick the EXIT end -- wrong metric)")
    checks.append(("3D distance would pick the exit end (wrong metric, "
                   "submode is the signal)",
                   math.dist(KEY_POS, exit_end) < math.dist(KEY_POS, room13_end)))

    # --- pre-fix rule: verify the a3eb3b0 .cs has the old branch and
    # no direction helper, then run it on the flight-6 inputs.
    with open(pre_cs_path, encoding="utf-8-sig") as f:
        pre_src = f.read()
    checks.append(("pre-fix .cs has the old branch-1 rule",
                   "if (!havePlayer || playerInside)" in pre_src
                   and 'string c46 = "room46_to_exit" + suffix;' in pre_src))
    checks.append(("pre-fix .cs has NO ChainDirectionToExit",
                   "ChainDirectionToExit" not in pre_src))
    pre_f6 = select_pre(bnodes, BOT_POS, PLAYER_INSIDE_POS, True, True)
    print(f"PRE  flight-6 (GO_TO_KEY, player inside): {pre_f6}")
    checks.append(("pre reproduces the flight-6 bug "
                   "(room13_to_exit, goalSeg 1708)",
                   pre_f6 == "room13_to_exit"))

    # --- post-fix rule: parse it FROM the new .cs, then run it.
    rule, cases, default_expr = parse_direction_rule(cs_path)
    print(f"parsed ChainDirectionToExit from .cs: {cases} default={default_expr!r}")
    checks.append(("parsed direction rule has GO_TO_KEY->false and "
                   "GO_TO_EXIT/GO_TO_SURFACE->true",
                   cases.get("GO_TO_KEY") == "false"
                   and cases.get("GO_TO_EXIT") == "true"
                   and cases.get("GO_TO_SURFACE") == "true"))
    checks.append(("parsed direction rule has GO_TO_PLAYER/WANDER "
                   "player-following",
                   cases.get("GO_TO_PLAYER") == "!havePlayer || !playerInside"
                   and cases.get("WANDER_NEAR_PLAYER") == "!havePlayer || !playerInside"))

    def post(submode, playerPos, havePlayer, playerInside):
        return select_post(bnodes, BOT_POS, playerPos, havePlayer,
                           playerInside, submode, rule)

    # flight-6: GO_TO_KEY, player inside -> into the level.
    post_f6 = post("GO_TO_KEY", PLAYER_INSIDE_POS, True, True)
    print(f"POST flight-6 (GO_TO_KEY, player inside): {post_f6}")
    checks.append(("post flight-6: exit_to_room13 (into the level, "
                   "toward door #9)",
                   post_f6 == "exit_to_room13"))

    # reverse control: GO_TO_EXIT, player outside -> to the exit.
    post_rev = post("GO_TO_EXIT", PLAYER_OUTSIDE_POS, True, False)
    pre_rev = select_pre(bnodes, BOT_POS, PLAYER_OUTSIDE_POS, True, False)
    print(f"POST reverse (GO_TO_EXIT, player outside): {post_rev} "
          f"(pre: {pre_rev})")
    checks.append(("reverse control post: room13_to_exit (to the exit)",
                   post_rev == "room13_to_exit"))
    checks.append(("reverse control pre: exit_to_room46 (outbound -- "
                   "wrong direction, proves the pre rule is goal-blind)",
                   pre_rev == "exit_to_room46"))

    # GO_TO_KEY + player outside: into the level; pre agrees.
    post_k_out = post("GO_TO_KEY", PLAYER_OUTSIDE_POS, True, False)
    pre_k_out = select_pre(bnodes, BOT_POS, PLAYER_OUTSIDE_POS, True, False)
    print(f"POST GO_TO_KEY + player outside: {post_k_out} (pre: {pre_k_out})")
    checks.append(("GO_TO_KEY + player outside post: exit_to_room46 "
                   "(into the level)",
                   post_k_out == "exit_to_room46"))
    checks.append(("GO_TO_KEY + player outside pre agrees (working "
                   "path unchanged)",
                   pre_k_out == "exit_to_room46"))

    # GO_TO_PLAYER / WANDER_NEAR_PLAYER follow the player.
    for sub in ("GO_TO_PLAYER", "WANDER_NEAR_PLAYER"):
        p_in = post(sub, PLAYER_INSIDE_POS, True, True)
        p_out = post(sub, PLAYER_OUTSIDE_POS, True, False)
        pre_in = select_pre(bnodes, BOT_POS, PLAYER_INSIDE_POS, True, True)
        pre_out = select_pre(bnodes, BOT_POS, PLAYER_OUTSIDE_POS, True, False)
        print(f"POST {sub} player inside: {p_in} (pre: {pre_in}); "
              f"player outside: {p_out} (pre: {pre_out})")
        checks.append((f"{sub} + player inside post: exit_to_room13 "
                       "(into the level, to the player)",
                       p_in == "exit_to_room13"))
        checks.append((f"{sub} + player outside post: room13_to_exit "
                       "(to the exit, to the player)",
                       p_out == "room13_to_exit"))
        checks.append((f"{sub} pre picks the wrong direction in both "
                       "cases (goal-blind)",
                       pre_in == "room13_to_exit"
                       and pre_out == "exit_to_room46"))

    # GO_TO_SURFACE + player inside: the chain-set submode case --
    # proves the latch is REQUIRED (a re-selection with the
    # overwritten submode would flip an outbound chain).
    surf = post("GO_TO_SURFACE", PLAYER_INSIDE_POS, True, True)
    print(f"POST GO_TO_SURFACE + player inside (chain-set submode): {surf}")
    checks.append(("GO_TO_SURFACE + player inside: room13_to_exit "
                   "(latch required -- re-selecting here would flip)",
                   surf == "room13_to_exit"))

    # Latch (two ticks): tick 1 GO_TO_KEY engages exit_to_room13
    # and overwrites the submode to GO_TO_SURFACE; tick 2 (chain
    # active) keeps the latched chain instead of re-selecting to
    # room13_to_exit.
    c1, active1, sub1 = select_tick(bnodes, BOT_POS, PLAYER_INSIDE_POS,
                                    True, True, "GO_TO_KEY", rule, None)
    c2, active2, sub2 = select_tick(bnodes, BOT_POS, PLAYER_INSIDE_POS,
                                    True, True, sub1, rule, active1)
    print(f"latch tick 1: {c1} (submode after engagement: {sub1}); "
          f"tick 2: {c2}")
    checks.append(("latch tick 1: exit_to_room13, submode overwritten "
                   "to GO_TO_SURFACE",
                   c1 == "exit_to_room13" and sub1 == "GO_TO_SURFACE"))
    checks.append(("latch tick 2: latched exit_to_room13 (NOT flipped "
                   "to room13_to_exit)",
                   c2 == "exit_to_room13"))

    # Route endpoint (measures differently from the fix): build the
    # post-fix route from the sidecar (join -> chain remainder) and
    # confirm it ends near the room-13 end (door #9), not the exit.
    slots = bnodes["slots"]
    join = tuple(slots["103"][15]["pos"])
    keys13 = chain_keys(bnodes, "exit_to_room13")
    j = keys13.index((103, 6))
    route_keys = [(103, 15)] + keys13[j:]
    route_wps = [join] + chain_waypoints(bnodes, "exit_to_room13")[j:]
    print(f"post-fix route keys: {route_keys}")
    print(f"post-fix route wps: "
          + ", ".join(f"({w[0]:.0f},{w[1]:.0f},{w[2]:.0f})" for w in route_wps))
    route_end = route_wps[-1]
    d_room = math.dist(route_end, room13_end)
    d_exit = math.dist(route_end, exit_end)
    print(f"route end {tuple(round(x, 1) for x in route_end)}: "
          f"{d_room:.1f} m from room-13 end, {d_exit:.1f} m from exit end")
    checks.append(("route ends near door #9 / room-13 end (< 2 m)",
                   d_room < 2.0))
    checks.append(("route ends far from the exit end (> 100 m)",
                   d_exit > 100.0))
    checks.append(("route does NOT traverse node [103,22] (the 1613 "
                   "waypoint / slab-piercing leg)",
                   (103, 22) not in route_keys))
    # The slab-piercing leg [103,5]->[103,22] is in the OTHER chain
    # (room13_to_exit) -- confirm the post-fix route avoids it by
    # construction, and prove the leg really does pierce the slab
    # (independent of the fix: segment-box test on the sidecar).
    w5 = tuple(slots["103"][5]["pos"])
    w22 = tuple(slots["103"][22]["pos"])
    t = (67.5 - w5[1]) / (w22[1] - w5[1])
    cross = tuple(w5[i] + t * (w22[i] - w5[i]) for i in range(3))
    pierces = (365 <= cross[0] <= 675 and 368 <= cross[2] <= 669)
    print(f"[103,5]->[103,22] crosses Y=67.5 at "
          f"({cross[0]:.1f}, {cross[1]:.1f}, {cross[2]:.1f}) "
          f"inside slab X[365,675] Z[368,669]: {pierces}")
    checks.append(("slab-piercing leg confirmed in the sidecar data "
                   "(the 1613 stall mechanism, independent of the fix)",
                   pierces))

    # Flight sim: the post-fix chain route flies REACHED [103,0]
    # against the live .sp collision world (valley portion; the
    # [103,0]->[13,1] hop is 0.4 m and passes with it).
    sys.path.insert(0, SIM_DIR)
    sys.path.insert(0, os.path.expanduser("~/workspace/pathfinding"))
    sys.path.insert(0, GUIDEBOT_WORK)
    import steer_sim
    from volgeom import load_graph
    from live_collision_dmesh import load_live_collision_dmesh
    import verify_nav_connectivity as vnc
    data, g = load_graph()
    dm = load_live_collision_dmesh(sp_path)
    grid, cell = vnc._build_seg_grid(g)
    from verify_guidebot_1252_steering import run_waypoint_sim
    r3 = run_waypoint_sim(dm, route_wps, BOT_POS, "chaindir-chain")
    print(f"POST chain flight: {r3['outcome']} t={r3['time']}s "
          f"pos={r3['final_pos']} wp {r3['waypoints_passed']}/{r3['waypoints_total']}")
    for line in r3["log"]:
        print("   ", line)
    checks.append(("post-fix chain route flies REACHED [103,0] "
                   "(valley + south to door #9)",
                   r3["outcome"] == "REACHED"
                   and r3["waypoints_passed"] == r3["waypoints_total"]))

    n_pass = sum(1 for _, ok in checks if ok)
    for name, ok in checks:
        print(f"  {'PASS' if ok else 'FAIL'}: {name}")
    print(f"sim verdict: {n_pass}/{len(checks)}")
    return n_pass == len(checks)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--cs-path")
    ap.add_argument("--pre-cs-path",
                    default=os.path.expanduser(
                        "~/workspace/guidebot-stall/work/GuidebotSteering_1252fix.cs"))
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
            ok5 = run_sim_section(args.sp_path, args.bnodes_path, cs,
                                  args.pre_cs_path)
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
