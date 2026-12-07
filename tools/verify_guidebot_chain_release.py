#!/usr/bin/env python3
"""Verifier for the GuideBot chain-release fix (Dec 7, 2026).

Flight 7 proved the chain-direction fix works (correct chain
exit_to_room13 selected, bot traversed to near door #9), but the
bot never went THROUGH door #9. Its submode flipped GO_TO_KEY ->
GO_TO_SURFACE at t=17.3s and never went back. It got stuck at seg
154 (~13 s) and seg 24 (~37 s), reached the chain's final
waypoint (538.3, 53.3, 570.7) in seg 28, ~10 m from door #9, wp
14/15 (holding-final), dist 0.02 m -- but the chain NEVER released
(0 release/handoff lines) and the grace reset 10,580 times. Key
never reached. Jason quit at t=104.7s.

Root cause (verified on disk, see the report): the re-entry
grace reset block in TryBNodeOutsideDestination sits AFTER the
inside branch and is NOT guarded by the bot being outside. It
fires on EVERY call where a chain is active and a grace is
running -- including the very tick the grace starts -- zeroing
the counter. The grace can never reach 70 ticks (nor the
300-tick max-hold fail-open), so the chain can NEVER release.
Proof: 0 "grace released" lines in flights 3/4/5/6/7; the exact
3-line repeating pattern (re-entry -> reset -> grace hold
tick=0/70) matches the code flow; the counter is stuck at 0/70
in every grace-hold line. The bot stays GO_TO_SURFACE holding
at the final waypoint, and the seg 154 / seg 24 stalls persist
because the chain never hands back to stock indoor pathfinding
(the bot was indoors for 13 s / 37 s, far longer than 70/300
ticks).

Fix (GameMod/GuidebotSteering.cs, general -- no hardcoded
segments/coordinates/chain names): guard the grace reset with
botSeg < 0 (the bot is actually outside). The bot being inside
is NOT a bounce; only a genuine outside reading resets the
grace. One condition + comment. The existing max-hold (300
ticks) then releases the chain at the final hold, and stock
re-derives GO_TO_KEY on the next tick (the key is uncollected).

Diagnosis (verified on disk):
  * Flight-7 log: line 14591 chain exit_to_room13 selected
    (goalSeg=1706); POS LOG t=17.3s goal=1706, special_goal=0,
    GO_TO_SURFACE (the chain engagement overwrites the submode;
    documented in the chain-direction fix); 2 GO_TO_KEY lines vs
    10,675 GO_TO_SURFACE in the whole log; 10,580 grace resets;
    0 "grace released" lines; final hold wp 14/15 dist 0.02 m,
    tick 0/70, seg 28.
  * Seg 154 (6.6 x 2.9 x 3.9, indoor), seg 24 (5.2 x 7.4 x 2.4,
    indoor), seg 28 (3.6 x 7.4 x 1.2, indoor) -- all non-terrain,
    so the grace SHOULD count there (terrain suppression does not
    apply). The reset bug is what blocks it, not the terrain rule.
  * The GO_TO_SURFACE flip at t=17.3s is the chain engagement
    doing its documented job (exit_to_room13 is not a "_to_exit"
    chain, so wantSub is GO_TO_SURFACE). It is not itself the
    bug; the bug is that the chain never releases so the submode
    never flips back. Stock re-derives GO_TO_KEY on the next tick
    after release (the key is uncollected, seg_stored=752).
  * The seg 154 / seg 24 stalls are consequences of the same
    bug: the bot is indoors far longer than 70/300 ticks, so the
    grace should have released it to stock indoor pathfinding;
    the reset bug blocks both the normal release and the
    max-hold fail-open, so the bot stays pinned on the chain
    aiming at waypoints it cannot reach from inside.

Usage:
  python3 verify_guidebot_chain_release.py [--skip-sim] [--sim-only]
      [--cs-path PATH] [--pre-cs-path PATH] [--repo-dir PATH]
  Sections 1-4 run on DarkCort; section 5 (sim) runs on the VM
  or DarkCort. Default: all sections.
    --skip-sim     sections 1-4 only.
    --sim-only     section 5 only.
"""
import argparse
import hashlib
import math
import os
import re
import subprocess
import sys

# ---------------------------------------------------------------- constants
GRACE_TICKS = 70
GRACE_MAX_TICKS = 300
ALIGN_DOT = 0.7
KEY_SEG = 752
KEY_POS = (736.7, 37.0, 420.5)
DOOR9_POS = (530.156, 51.087, 576.81)

# Segment terrain classification, from the .overload sizes
# (IsTerrainCube: 15-17 x 7-9 x 15-17 m). Verified on disk Dec 7.
# 154 (6.6x2.9x3.9), 24 (5.2x7.4x2.4), 28 (3.6x7.4x1.2),
# 1707 (16.0x8.0x9.5) are indoor; 1252 (16x8x16) is terrain.
TERRAIN_SEGS = {1252, 1115}


def dist(a, b):
    return math.sqrt(sum((a[i] - b[i]) ** 2 for i in range(3)))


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
    # the guard: reset only when the bot is actually outside
    "botSeg < 0 && s_bnodeChain != null && s_bnodeGraceSeg >= 0",
    "only a genuine outside reading resets",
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
    # re-entry grace (77ea125) + release
    "kBNodeReentryGraceTicks",
    "kBNodeReentryGraceMaxTicks",
    "ReassertBNodeDestination",
    "TryBNodeOutsideDestination",
    "NoProgressRecovery",
    "re-entry grace released",
    "re-entry grace reset: bot outside again",
    # Case E / seg-8 chute
    "kChuteWaypoints",
    "kExitAlignThreshold",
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
    # The old UNGUARDED reset condition must be gone: the bare
    # "if (s_bnodeChain != null && s_bnodeGraceSeg >= 0)" with no
    # botSeg < 0 guard.
    if re.search(r"if\s*\(\s*s_bnodeChain\s*!=\s*null\s*&&\s*s_bnodeGraceSeg\s*>=\s*0\s*\)",
                 src):
        fails.append("old unguarded grace-reset condition still present")
    # No hardcoded flight-7 values in the CODE (comments may name
    # them as the motivating case; the code must not branch on
    # them). Distinctive flight-7 positions as tuples.
    code = re.sub(r"//.*", "", src)  # strip line comments
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    for bad in ("405.5, 51.7", "532.5, 54.7", "538.3, 53.3",
                "407.7, 48.8", "567.2, 55.7", "539.3, 52.9"):
        if bad in code:
            fails.append(f"hardcoded value in code (not general): {bad!r}")
    for line in fails:
        print("  FAIL:", line)
    print(f"source check: {len(FIX_MARKERS) + len(MUST_KEEP)} markers, "
          f"{len(fails)} failures")
    return not fails


# ---------------------------------------------------------------- section 3: DLL strings
DLL_MARKERS = [
    b"re-entry grace released",   # release path (must still exist)
    b"re-entry grace reset",      # reset path (still exists for genuine bounces)
    b"ChainDirectionToExit",      # chain-direction fix (must-keep)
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
    base = "4938805"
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
        "tools/verify_guidebot_chain_release.py",
        "docs/reports/guidebot-chain-release-2026-12-07.md",
    }
    bad = [c for c in changed if c not in allowed]
    print(f"git scope vs {base}: changed={changed}")
    print(f"untracked (pre-existing clutter is OK): {untracked}")
    if bad:
        print("  FAIL: out-of-scope changed files:", bad)
        return False
    return True


# ---------------------------------------------------------------- section 5: release sim
def parse_reset_guard(cs_path):
    """Parse the grace-reset condition FROM the .cs (not a re-type):
    True if the reset is guarded by botSeg < 0 (POST), False if it
    is the unguarded pre-fix condition. Raises if the block is
    missing or unparsable."""
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    if "botSeg < 0 && s_bnodeChain != null && s_bnodeGraceSeg >= 0" in src:
        return True
    if re.search(r"if\s*\(\s*s_bnodeChain\s*!=\s*null\s*&&\s*s_bnodeGraceSeg\s*>=\s*0\s*\)",
                 src):
        return False
    raise AssertionError("grace-reset condition not found in " + cs_path)


class GraceSim:
    """Faithful per-tick model of TryBNodeOutsideDestination's
    grace/release path (GuidebotSteering.cs). Mirrors the .cs order:
    (a) outside test + grace start/count, (b) grace reset, (c)
    advance (index driven by the scenario), (d) release check,
    (e) submode/goal hold. The ONLY difference between pre and
    post is the reset guard, parsed from the .cs (see
    parse_reset_guard): pre resets whenever a grace is running;
    post resets only when the bot is actually outside (botSeg<0).
    """

    def __init__(self, guarded):
        self.guarded = guarded
        self.chain = None
        self.n = 0
        self.index = 0
        self.goal_seg = -1
        self.grace_seg = -1
        self.grace_ticks = 0
        self.grace_entry_index = 0
        self.submode = "GO_TO_KEY"
        self.released_at = None
        self.release_reason = None
        self.reset_count = 0
        self.reentry_count = 0
        self.max_ticks_seen = 0

    def engage(self, chain, n, goal_seg):
        self.chain = chain
        self.n = n
        self.index = 0
        self.goal_seg = goal_seg
        # (d) in the .cs: the engagement overwrites the submode.
        self.submode = ("GO_TO_EXIT" if chain.endswith("_to_exit")
                        else "GO_TO_SURFACE")
        self.grace_seg = -1
        self.grace_ticks = 0

    @staticmethod
    def _align_dot(bot_pos, vel, target):
        # Mirrors BNodeGraceAlignDot: -1 when nearly still or the
        # index is out of range (all waypoints passed).
        if vel is None:
            return -1.0
        sp = math.sqrt(sum(v * v for v in vel))
        if sp < 0.5:
            return -1.0
        to = [target[i] - bot_pos[i] for i in range(3)]
        tl = math.sqrt(sum(v * v for v in to))
        if tl < 1e-3:
            return -1.0
        return sum((vel[i] / sp) * (to[i] / tl) for i in range(3))

    def tick(self, bot_seg, bot_pos, vel, target, tick_no):
        """One steering tick. Returns 'released' | 'holding' |
        'no-chain'. The scenario sets self.index before the tick
        to model waypoint passing."""
        if self.chain is None:
            return "no-chain"
        in_grace = False
        # (a) outside test + grace start/count.
        if bot_seg >= 0:
            if self.grace_seg < 0:
                self.grace_seg = bot_seg
                self.grace_ticks = 1
                self.grace_entry_index = self.index
                self.reentry_count += 1
            else:
                if bot_seg not in TERRAIN_SEGS:
                    self.grace_ticks += 1
            in_grace = True
        # (b) grace reset -- THE FIX. Pre: fires whenever a grace
        # is running (no botSeg guard). Post: only when the bot is
        # actually outside.
        reset_fires = (self.chain is not None and self.grace_seg >= 0
                       and (bot_seg < 0 if self.guarded else True))
        if reset_fires:
            self.reset_count += 1
            self.grace_seg = -1
            self.grace_ticks = 0
            self.grace_entry_index = 0
        if self.grace_ticks > self.max_ticks_seen:
            self.max_ticks_seen = self.grace_ticks
        # (d) release check (only while in grace and not in terrain).
        if in_grace and bot_seg not in TERRAIN_SEGS:
            align = self._align_dot(bot_pos, vel, target)
            # NOTE: index out of range (all waypoints passed) makes
            # _align_dot return -1, matching BNodeGraceAlignDot.
            deeper = (bot_seg != self.grace_seg)
            advanced = (self.index > self.grace_entry_index)
            aligned = (align >= ALIGN_DOT)
            max_hold = (self.grace_ticks >= GRACE_MAX_TICKS)
            release = ((self.grace_ticks >= GRACE_TICKS
                        and (deeper or advanced or aligned))
                       or max_hold)
            if release:
                self.release_reason = ("maxHold" if max_hold else
                                       ("deeper" if deeper else
                                        ("advanced" if advanced else "aligned")))
                self.chain = None
                self.grace_seg = -1
                self.grace_ticks = 0
                self.released_at = tick_no
                # Stock re-derives the submode on the next tick: the
                # key is uncollected (seg_stored=752), so GO_TO_KEY.
                self.submode = "GO_TO_KEY"
                self.goal_seg = KEY_SEG
                return "released"
        # (e) chain holds the submode/goal (GO_TO_SURFACE/1706).
        return "holding"


def run_scenario(name, guarded, bot_seg_fn, bot_pos, vel, target,
                 index_fn, n_ticks, chain="exit_to_room13", goal_seg=1706):
    """Run one scenario for n_ticks. bot_seg_fn(t) -> segment (or -1);
    index_fn(t) -> waypoint index. Returns the sim."""
    sim = GraceSim(guarded)
    sim.engage(chain, 15, goal_seg)
    for t in range(1, n_ticks + 1):
        sim.index = index_fn(t)
        st = sim.tick(bot_seg_fn(t), bot_pos, vel, target, t)
        if st == "released":
            break
    print(f"  {name} guarded={guarded}: released_at={sim.released_at} "
          f"reason={sim.release_reason} resets={sim.reset_count} "
          f"reentries={sim.reentry_count} max_ticks={sim.max_ticks_seen} "
          f"submode={sim.submode} goal={sim.goal_seg}")
    return sim


def run_sim_section(cs_path, pre_cs_path):
    """Section 5: grace/release simulation, pre vs post, on the
    flight-7 scenarios. The guard is parsed from each .cs (not
    re-typed). Returns True only if every check passes."""
    post_guarded = parse_reset_guard(cs_path)
    pre_guarded = parse_reset_guard(pre_cs_path)
    print(f"reset guard parsed: pre .cs guarded={pre_guarded}, "
          f"post .cs guarded={post_guarded}")
    checks = []

    def expect(desc, cond):
        checks.append((desc, bool(cond)))
        print(f"    {'PASS' if cond else 'FAIL'}: {desc}")

    expect("pre .cs has the UNGUARDED reset (the bug)", pre_guarded is False)
    expect("post .cs has the GUARDED reset (the fix)", post_guarded is True)

    # --- Scenario A: flight-7 final hold (the bug). Bot at the
    # final waypoint in seg 28 (indoor), all waypoints passed,
    # stationary, 400 ticks.
    final_pos = (538.3, 53.3, 570.7)
    final_target = (538.3, 53.3, 570.7)  # lifted final wp = bot pos
    seg28 = lambda t: 28
    idx15 = lambda t: 15
    zero_vel = (0.0, 0.0, 0.0)
    print("  Scenario A: flight-7 final hold, seg 28, wp 15/15, 400 ticks")
    pre_a = run_scenario("A pre ", False, seg28, final_pos, zero_vel,
                         final_target, idx15, 400)
    post_a = run_scenario("A post", True, seg28, final_pos, zero_vel,
                          final_target, idx15, 400)
    expect("A pre: chain NEVER releases in 400 ticks (the bug)",
           pre_a.released_at is None)
    expect("A pre: grace resets every tick (tick stuck at 0)",
           pre_a.reset_count >= 390 and pre_a.max_ticks_seen <= 1)
    expect("A post: chain releases (maxHold) at tick 300",
           post_a.released_at == 300 and post_a.release_reason == "maxHold")
    expect("A post: no spurious resets while inside",
           post_a.reset_count == 0)
    expect("A post: submode back to GO_TO_KEY, goal 752 (the key)",
           post_a.submode == "GO_TO_KEY" and post_a.goal_seg == KEY_SEG)
    # Independent check (measures differently from the fix): after
    # release the bot is ~10 m from door #9 and its goal is the
    # key inside the level -- stock can path it through the door.
    d_door = dist(final_pos, DOOR9_POS)
    d_key = dist(final_pos, KEY_POS)
    print(f"    final hold: {d_door:.1f} m from door #9, {d_key:.1f} m from key")
    expect("A post (independent): released bot is <15 m from door #9 "
           "with goal=key inside the level",
           post_a.released_at is not None and d_door < 15.0
           and post_a.goal_seg == KEY_SEG)

    # --- Scenario B: mid-route, terrain -- no early release.
    # Bot in seg 1252 (TERRAIN), wp 7/15, 100 ticks. Ticks must not
    # accumulate (terrain suppression) and the chain must hold.
    print("  Scenario B: mid-route in terrain seg 1252, wp 7/15, 100 ticks")
    valley_pos = (536.0, 66.9, 531.8)
    valley_target = (567.2, 55.7, 520.7)
    seg1252 = lambda t: 1252
    idx7 = lambda t: 7
    pre_b = run_scenario("B pre ", False, seg1252, valley_pos, zero_vel,
                         valley_target, idx7, 100)
    post_b = run_scenario("B post", True, seg1252, valley_pos, zero_vel,
                          valley_target, idx7, 100)
    expect("B pre: no release mid-route in terrain",
           pre_b.released_at is None)
    expect("B post: no release mid-route in terrain (no early release)",
           post_b.released_at is None)
    expect("B post: ticks do not accumulate in terrain",
           post_b.max_ticks_seen <= 1)

    # --- Scenario B2: mid-route, indoor, under 70 ticks -- no
    # early release. Bot in seg 1707 (indoor), wp 13/15, 50 ticks.
    print("  Scenario B2: mid-route indoor seg 1707, wp 13/15, 50 ticks")
    seg1707 = lambda t: 1707
    idx13 = lambda t: 13
    mid_pos = (540.9, 53.0, 567.2)
    mid_target = (539.5, 52.8, 569.4)
    pre_b2 = run_scenario("B2 pre ", False, seg1707, mid_pos, zero_vel,
                          mid_target, idx13, 50)
    post_b2 = run_scenario("B2 post", True, seg1707, mid_pos, zero_vel,
                           mid_target, idx13, 50)
    expect("B2 pre: no release before 70 ticks",
           pre_b2.released_at is None)
    expect("B2 post: no release before 70 ticks (no early release)",
           post_b2.released_at is None)

    # --- Scenario C: seg 154 stall. Bot at (405.5, 51.7, 482.1),
    # seg 154 (indoor), wp 0/15, 400 ticks.
    print("  Scenario C: seg 154 stall, wp 0/15, 400 ticks")
    s154_pos = (405.5, 51.7, 482.1)
    s154_target = (407.7, 48.8, 482.5)
    seg154 = lambda t: 154
    idx0 = lambda t: 0
    pre_c = run_scenario("C pre ", False, seg154, s154_pos, zero_vel,
                         s154_target, idx0, 400)
    post_c = run_scenario("C post", True, seg154, s154_pos, zero_vel,
                          s154_target, idx0, 400)
    expect("C pre: seg 154 stall never releases (the bug)",
           pre_c.released_at is None)
    expect("C post: seg 154 stall releases at tick 300 (maxHold)",
           post_c.released_at == 300 and post_c.release_reason == "maxHold")

    # --- Scenario D: seg 24 stall. Bot at (532.5, 54.7, 569.0),
    # seg 24 (indoor), wp 7/15, 400 ticks.
    print("  Scenario D: seg 24 stall, wp 7/15, 400 ticks")
    s24_pos = (532.5, 54.7, 569.0)
    seg24 = lambda t: 24
    pre_d = run_scenario("D pre ", False, seg24, s24_pos, zero_vel,
                         valley_target, idx7, 400)
    post_d = run_scenario("D post", True, seg24, s24_pos, zero_vel,
                          valley_target, idx7, 400)
    expect("D pre: seg 24 stall never releases (the bug)",
           pre_d.released_at is None)
    expect("D post: seg 24 stall releases at tick 300 (maxHold)",
           post_d.released_at == 300 and post_d.release_reason == "maxHold")

    # --- Scenario E: genuine outside bounce -- the reset must
    # still fire when the bot really is outside. Bot in seg 28,
    # 50 ticks inside, 1 tick outside (botSeg=-1), then inside.
    # Post: exactly 1 reset (the genuine bounce), then the grace
    # restarts and maxHold releases 300 ticks after the restart.
    print("  Scenario E: genuine outside bounce at tick 51")
    def seg_bounce(t):
        return -1 if t == 51 else 28
    pre_e = run_scenario("E pre ", False, seg_bounce, final_pos, zero_vel,
                         final_target, idx15, 400)
    post_e = run_scenario("E post", True, seg_bounce, final_pos, zero_vel,
                          final_target, idx15, 400)
    expect("E post: exactly 1 reset, on the genuine outside tick",
           post_e.reset_count == 1)
    expect("E post: releases 300 ticks after the restart (tick 351)",
           post_e.released_at == 351 and post_e.release_reason == "maxHold")
    expect("E pre: never releases (reset bug)",
           pre_e.released_at is None)

    # --- Scenario F: normal release via 'deeper'. Bot in seg
    # 1707 for 70 ticks, then moves to seg 28 (deeper). Post:
    # releases at tick 71 via deeper, not maxHold.
    print("  Scenario F: normal release via deeper (seg 1707 -> 28)")
    def seg_deeper(t):
        return 1707 if t <= 70 else 28
    def idx_deeper(t):
        return 13
    pre_f = run_scenario("F pre ", False, seg_deeper, mid_pos, zero_vel,
                         mid_target, idx_deeper, 120)
    post_f = run_scenario("F post", True, seg_deeper, mid_pos, zero_vel,
                          mid_target, idx_deeper, 120)
    expect("F pre: never releases (reset bug)",
           pre_f.released_at is None)
    expect("F post: releases at tick 71 via deeper (normal path)",
           post_f.released_at == 71 and post_f.release_reason == "deeper")

    fails = [d for (d, ok) in checks if not ok]
    print(f"sim: {len(checks) - len(fails)}/{len(checks)} checks passed")
    for d in fails:
        print("  FAIL:", d)
    return not fails


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--cs-path")
    ap.add_argument("--pre-cs-path",
                    default=os.path.expanduser(
                        "~/workspace/guidebot-chain/work/GuidebotSteering_4938805.cs"))
    ap.add_argument("--repo-dir")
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
            ok5 = run_sim_section(cs, args.pre_cs_path)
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
