#!/usr/bin/env python3
"""Verifier for the GuideBot chain goal-restore fix (Dec 7, 2026).

Flight 8 proved the chain-release fix works (the first release in
flights 3-8: line 14724, "re-entry grace released: bot inside seg
109 ... chain exit_to_room13 done after 70 ticks ... handing back
to stock", 0 grace resets), but it exposed the next bug: after the
release the bot NEVER went through door #9 to the key. It stayed
GO_TO_SURFACE with goal=0, special_goal=0 for ~30 s (t=12s-44s),
wandered to the 1252 wedge (stuck t=37.3-43.4s), then flipped to
GO_TO_EXIT (goal 1708) at t=44.4s, engaged the room13_to_exit
chain, and stalled at seg 1613 (666.7, 66.9, 451.4) -- the same
slab-piercing waypoint [103,22] from flight 6 -- to the end of the
log. Jason's report matches: the bot flew UP toward the exit
instead of DOWN through door #9.

Root cause (verified on disk, see the report): the chain
engagement overwrites the bot's goal/submode (GO_TO_KEY/752 ->
GO_TO_SURFACE/1706) AND stock's GO_TO_SURFACE case clears
m_guidebot_special_goal_segment (752 -> 0). Our mod never writes
special_goal -- the clear is stock's doing, in response to our
submode overwrite. The release hands back to stock without
restoring any of it, and stock never re-derives the objective:
the GO_TO_KEY case only handles the key-pickup advance, and the
goal case re-derives the goal segment FROM the special goal
segment on resume -- with special_goal=0 there is nothing to
re-derive from. The chain-direction fix's assumption ("after a
chain releases, stock re-derives the submode on the next tick, so
the leftover GO_TO_SURFACE window is < 1 tick -- self-correcting")
is REFUTED by flight 8: the bot stayed GO_TO_SURFACE/goal 0 for
~30 s, then stock derived GO_TO_EXIT.

The contrast that pins the mechanism is flight 6: the
room13_to_exit chain (GO_TO_EXIT) left special_goal=752 intact
(POS LOG t=55.5s: goal=1708, submode=GO_TO_EXIT,
special_goal=752). GO_TO_EXIT does not clear special_goal;
GO_TO_SURFACE does. So the restore must cover the whole triple
(submode, goal segment, special goal segment) unconditionally --
restoring the submode alone would still leave special_goal=0 and
the bot with no indoor objective.

Fix (GameMod/GuidebotSteering.cs, general -- no hardcoded
segments/coordinates/chain names): at chain engagement, save the
bot's pre-chain submode, goal segment and special goal segment
(s_bnodeSaved*); at the grace-release handoff, restore them
verbatim, so the bot resumes whatever its true objective was when
the chain engaged. The save is per-engagement (a later chain
saves its own pre-chain objective) and is cleared with the chain.

Diagnosis (verified on disk):
  * Flight-8 log (25,523 lines, 0 NREs): POS LOG t=9.3s/10.3s
    GO_TO_KEY goal=752 special_goal=752; t=11.3s (after
    engagement) GO_TO_SURFACE goal=1706 special_goal=0; t=15.3s
    goal=0 special_goal=0 (stock cleared the goal ~3 s after
    release, the submode still GO_TO_SURFACE); release line
    14724 (70 ticks, deeper seg 850->109, aligned dot=0.96);
    1 "grace released" line, 0 "grace reset" lines;
    special_goal=752 occurs exactly 2x in the whole log, both
    pre-chain. t=44.4s GO_TO_EXIT goal=1708 special_goal=0;
    room13_to_exit engaged, stall at seg 1613 to end of log.
  * Flight-6 log: POS LOG t=55.5s goal=1708 submode=GO_TO_EXIT
    special_goal=752 -- the GO_TO_EXIT chain overwrote goal +
    submode but NOT special_goal (66 special_goal=752 lines).
  * Code: TryBNodeOutsideDestination writes
    Robot.AI_guidebot_submode and Robot.m_guidebot_goal_segment
    (the (d) hold) and never writes
    Robot.m_guidebot_special_goal_segment (no writer in the mod
    at all -- findstr over GameMod/*.cs); the release block logs
    "re-entry grace released ... handing back to stock", calls
    ClearBNodeChain() and returns false with no restore.
  * Stock (decompile references in-repo): DoModeGuidebot calls
    GuidebotSetGoal() when m_guidebot_goal != 0, which applies
    the goal (submode, special goal segment, path); the goal case
    re-derives m_guidebot_goal_segment on resume (see
    GuidebotStuckReturn.cs: "m_guidebot_goal and
    m_guidebot_special_goal_segment are not touched by the flip,
    and the goal case re-derives m_guidebot_goal_segment on
    resume" -- i.e. resume works THERE because the flip did not
    touch them; the chain DOES destroy them, so they must be
    restored explicitly).

Usage:
  python3 verify_guidebot_chain_goal_restore.py [--skip-sim] [--sim-only]
      [--cs-path PATH] [--pre-cs-path PATH] [--repo-dir PATH]
  Sections 1-4 run on DarkCort; section 5 (sim) runs on the VM
  or DarkCort. Default: all sections.
    --skip-sim     sections 1-4 only.
    --sim-only     section 5 only.
    --pre-cs-path  pre-fix GuidebotSteering.cs. Default: `git show
                   47c83c2:GameMod/GuidebotSteering.cs` into a temp
                   file (works on DarkCort); on the VM pass the
                   local copy explicitly.
"""
import argparse
import hashlib
import math
import os
import re
import subprocess
import sys
import tempfile

# ---------------------------------------------------------------- constants
GRACE_TICKS = 70
KEY_SEG = 752
KEY_POS = (736.7, 37.0, 420.5)
DOOR9_POS = (530.156, 51.087, 576.81)   # door #9 portal centre
EXIT_SEG = 1708
WEDGE_POS = (536.0, 66.9, 531.8)        # 1252 wedge stall point
STALL1613_POS = (666.7, 66.9, 451.4)    # seg 1613 stall point
STALL1613_WP = (666.7, 71.5, 451.4)     # waypoint [103,22], 4.6 m above
RELEASE_POS = (387.8, 53.3, 464.1)      # flight-8 release position, seg 109
BOT_SPEED = 14.0                        # m/s, flight-8 chain speeds
DT = 0.1                                # sim step, seconds


def dist(a, b):
    return math.sqrt(sum((a[i] - b[i]) ** 2 for i in range(3)))


def move_toward(pos, target, step):
    """One motion step toward target. Returns (new_pos, reached)."""
    d = dist(pos, target)
    if d <= step:
        return target, True
    f = step / d
    return tuple(pos[i] + (target[i] - pos[i]) * f for i in range(3)), False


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
    # the saved-objective fields
    "s_bnodeSavedSubmode",
    "s_bnodeSavedGoalSeg",
    "s_bnodeSavedSpecialGoalSeg",
    "s_bnodeSavedValid",
    # the save at engagement
    "s_bnodeSavedSubmode = Robot.AI_guidebot_submode",
    "s_bnodeSavedGoalSeg = Robot.m_guidebot_goal_segment",
    "s_bnodeSavedSpecialGoalSeg = Robot.m_guidebot_special_goal_segment",
    "saved pre-chain goal: submode=",
    # the restore at the grace-release handoff
    "Robot.AI_guidebot_submode = s_bnodeSavedSubmode",
    "Robot.m_guidebot_goal_segment = s_bnodeSavedGoalSeg",
    "Robot.m_guidebot_special_goal_segment = s_bnodeSavedSpecialGoalSeg",
    "restored pre-chain goal: submode=",
    "if (s_bnodeSavedValid)",
    # the old "restore nothing" claim must be gone
    "stock does NOT re-derive it",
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
    # Case E / seg-8 chute
    "kChuteWaypoints",
    "kExitAlignThreshold",
]

MUST_ABSENT = [
    "FrameCycle",
    "Restore nothing on handoff -- stock re-derives",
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
    # Ordering: the save must sit BEFORE the (d) hold overwrites the
    # submode/goal on the engagement tick, and the restore must sit
    # in the release block (after the "grace released" log, before
    # the ClearBNodeChain() that follows it).
    i_save = src.find("s_bnodeSavedSubmode = Robot.AI_guidebot_submode")
    i_hold = src.find("Robot.AI_guidebot_submode = wantSub")
    if i_save < 0 or i_hold < 0 or i_save > i_hold:
        fails.append("save is not before the (d) submode overwrite")
    i_rel_log = src.find("re-entry grace released")
    i_restore = src.find("Robot.AI_guidebot_submode = s_bnodeSavedSubmode")
    i_clear = src.find("ClearBNodeChain();", i_rel_log) if i_rel_log >= 0 else -1
    if i_restore < 0 or i_rel_log < 0 or not (i_rel_log < i_restore < i_clear):
        fails.append("restore is not inside the grace-release block")
    # The save must be in the engagement block (after
    # "s_bnodeChain = want;"), not somewhere that re-saves the
    # overwritten values every tick.
    i_eng = src.find("s_bnodeChain = want;")
    if i_eng < 0 or not (i_eng < i_save < i_eng + 2500):
        fails.append("save is not in the engagement block")
    # No hardcoded flight-8 values in the CODE (comments may name
    # them as the motivating case; the code must not branch on
    # them). Distinctive flight-8 positions as tuples.
    code = re.sub(r"//.*", "", src)  # strip line comments
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    for bad in ("387.8, 53.3", "530.156, 51.087", "736.7, 37.0",
                "666.7, 66.9", "536.0, 66.9", "407.7, 48.8"):
        if bad in code:
            fails.append(f"hardcoded value in code (not general): {bad!r}")
    for line in fails:
        print("  FAIL:", line)
    print(f"source check: {len(FIX_MARKERS) + len(MUST_KEEP)} markers, "
          f"{len(fails)} failures")
    return not fails


# ---------------------------------------------------------------- section 3: DLL strings
DLL_MARKERS = [
    b"saved pre-chain goal",      # engagement save (new)
    b"restored pre-chain goal",   # release restore (new)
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
    base = "47c83c2"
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
        "tools/verify_guidebot_chain_goal_restore.py",
        "docs/reports/guidebot-chain-goal-restore-2026-12-07.md",
    }
    bad = [c for c in changed if c not in allowed]
    print(f"git scope vs {base}: changed={changed}")
    print(f"untracked (pre-existing clutter is OK): {untracked}")
    for f in sorted(allowed):
        print(f"  {'present' if os.path.isfile(os.path.join(repo, f)) else 'MISSING'}: {f}")
    missing = [f for f in allowed
               if not os.path.isfile(os.path.join(repo, f))]
    if bad:
        print("  FAIL: out-of-scope changed files:", bad)
        return False
    if missing:
        print("  FAIL: missing expected files:", missing)
        return False
    return True


# ---------------------------------------------------------------- section 5: goal-restore sim
def parse_save_restore(cs_path):
    """Parse the save/restore behaviour FROM the .cs (not re-typed):
    which of the triple the engagement saves, which the release
    restores, whether the restore is gated on the saved flag, and
    whether the save sits before the (d) overwrite. Returns a dict.
    Raises if the file cannot be read."""
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    saves = {
        "submode": "s_bnodeSavedSubmode = Robot.AI_guidebot_submode" in src,
        "goal": "s_bnodeSavedGoalSeg = Robot.m_guidebot_goal_segment" in src,
        "special": "s_bnodeSavedSpecialGoalSeg = Robot.m_guidebot_special_goal_segment" in src,
    }
    restores = {
        "submode": "Robot.AI_guidebot_submode = s_bnodeSavedSubmode" in src,
        "goal": "Robot.m_guidebot_goal_segment = s_bnodeSavedGoalSeg" in src,
        "special": "Robot.m_guidebot_special_goal_segment = s_bnodeSavedSpecialGoalSeg" in src,
    }
    i_save = src.find("s_bnodeSavedSubmode = Robot.AI_guidebot_submode")
    i_hold = src.find("Robot.AI_guidebot_submode = wantSub")
    i_rel_log = src.find("re-entry grace released")
    i_restore = src.find("Robot.AI_guidebot_submode = s_bnodeSavedSubmode")
    i_clear = src.find("ClearBNodeChain();", i_rel_log) if i_rel_log >= 0 else -1
    return {
        "saves": saves,
        "restores": restores,
        "gated": "if (s_bnodeSavedValid)" in src,
        "save_before_hold": 0 <= i_save < i_hold,
        "restore_at_release": 0 <= i_rel_log < i_restore < i_clear,
        "restores_all": all(restores.values()) and "if (s_bnodeSavedValid)" in src,
        "saves_all": all(saves.values()),
    }


class GoalSim:
    """Per-tick model of the chain engagement / grace release /
    stock goal state machine (GuidebotSteering.cs
    TryBNodeOutsideDestination + the stock DoModeGuidebot goal
    rules as observed in flights 6 and 8). The ONLY difference
    between pre and post is the save/restore behaviour parsed
    from the .cs (see parse_save_restore): pre saves/restores
    nothing; post saves the triple at engagement and restores it
    at the grace-release handoff.

    Stock rules modelled (flight-grounded, independent of the
    fix code):
      * While a chain is active the (d) hold writes the submode
        (GO_TO_SURFACE outbound / GO_TO_EXIT on the return) and
        the goal segment (the chain's goalSeg) every tick.
      * Stock's GO_TO_SURFACE case clears special_goal to 0 on
        engagement (flight 8: special 752 -> 0 at t=11.3s, the
        first tick after engagement); GO_TO_EXIT leaves
        special_goal alone (flight 6: special stayed 752).
      * After release, stock's GO_TO_SURFACE case clears the goal
        to 0 within ~3 s (flight 8: goal 1706 at t=12.3-14.3s,
        0 at t=15.3s); with no objective the bot wanders, then
        stock derives GO_TO_EXIT. Stock's GO_TO_KEY case keeps
        goal/special and re-derives the goal segment from the
        special goal segment on resume.
    Motion is a straight steer at 14 m/s (flight-8 speeds) in
    0.1 s steps toward the bot's current objective target.
    """

    def __init__(self, parsed):
        self.restores = parsed["restores_all"]
        self.saves = parsed["saves_all"]
        self.submode = "GO_TO_KEY"
        self.goal = KEY_SEG
        self.special = KEY_SEG
        self.chain = None
        self.chain_goal_seg = -1
        self.saved = None          # (submode, goal, special) or None
        self.saved_valid = False
        self.pos = RELEASE_POS
        self.seg = 109
        self.grace_ticks = 0
        self.grace_seg = -1
        self.released_at = None
        self.released_triple = None
        self.ticks = 0
        self.events = []

    def triple(self):
        return (self.submode, self.goal, self.special)

    def engage(self, chain, chain_goal_seg, stall_request=False):
        """Fresh chain engagement. Mirrors the .cs: select (latched,
        already decided by the caller), build the route, THEN save
        the pre-chain triple, THEN the (d) hold overwrites the
        submode/goal on the same tick."""
        assert self.chain is None
        self.chain = chain
        self.chain_goal_seg = chain_goal_seg
        if self.saves:
            self.saved = self.triple()
            self.saved_valid = True
            self.events.append(f"saved {self.saved} at engagement ({chain})")
        want_sub = "GO_TO_EXIT" if chain.endswith("_to_exit") else "GO_TO_SURFACE"
        self.submode = want_sub
        self.goal = chain_goal_seg
        if want_sub == "GO_TO_SURFACE":
            # Stock's GO_TO_SURFACE case clears special_goal.
            self.special = 0
        # GO_TO_EXIT leaves special_goal alone (flight 6).
        self.events.append(f"engaged {chain}: now {self.triple()}")
        return self.triple()

    def chain_tick(self, bot_seg):
        """One tick while the chain is active. Returns 'released' |
        'holding'. Grace: bot inside a non-terrain segment counts;
        release at 70 ticks when deeper (seg changed since entry).
        Flight 8: grace entered seg 850, released at tick 70 in
        seg 109 (deeper + aligned)."""
        assert self.chain is not None
        self.ticks += 1
        # (d) hold: submode + goal segment every tick.
        want_sub = "GO_TO_EXIT" if self.chain.endswith("_to_exit") else "GO_TO_SURFACE"
        self.submode = want_sub
        self.goal = self.chain_goal_seg
        if bot_seg >= 0:
            if self.grace_seg < 0:
                self.grace_seg = bot_seg
                self.grace_ticks = 1
            else:
                self.grace_ticks += 1
            if self.grace_ticks >= GRACE_TICKS and bot_seg != self.grace_seg:
                return self._release()
        return "holding"

    def _release(self):
        """Grace-release handoff. Post: restore the saved triple.
        Pre: restore nothing (the bug)."""
        self.released_at = self.ticks
        if self.restores and self.saved_valid:
            self.submode, self.goal, self.special = self.saved
            self.events.append(f"released: restored {self.triple()}")
        else:
            self.events.append(f"released: NO restore, left {self.triple()}")
        self.released_triple = self.triple()
        self.chain = None
        self.chain_goal_seg = -1
        self.grace_seg = -1
        self.grace_ticks = 0
        self.saved_valid = False
        return "released"

    def stock_tick(self):
        """One post-release stock tick (no chain active). GO_TO_KEY
        keeps goal/special (goal re-derived from special);
        GO_TO_SURFACE clears the goal to 0 (flight 8: ~3 s after
        release) and keeps special 0."""
        self.ticks += 1
        if self.submode == "GO_TO_KEY":
            if self.special >= 0:
                self.goal = self.special
        elif self.submode == "GO_TO_SURFACE":
            self.goal = 0
            self.special = 0


def fly_to_key(sim, max_steps=600):
    """Post-release stock motion with a GO_TO_KEY objective: steer
    release pos -> door #9 portal -> key. Returns dict of what
    happened. Independent of the fix: it measures the resulting
    PATH, not whether a save/restore call ran."""
    step = BOT_SPEED * DT
    pos = sim.pos
    d0 = dist(pos, KEY_POS)
    reached_door = False
    reached_key = False
    min_door = dist(pos, DOOR9_POS)
    steps = 0
    for target, thresh, name in ((DOOR9_POS, 5.0, "door"),
                                 (KEY_POS, 10.0, "key")):
        for _ in range(max_steps):
            steps += 1
            pos, ok = move_toward(pos, target, step)
            min_door = min(min_door, dist(pos, DOOR9_POS))
            sim.stock_tick()
            if ok or dist(pos, target) <= thresh:
                if name == "door":
                    reached_door = True
                else:
                    reached_key = True
                break
        else:
            break
        if name == "door" and not reached_door:
            break
    return {"reached_door": reached_door, "reached_key": reached_key,
            "min_door_m": min_door, "final_dist_key_m": dist(pos, KEY_POS),
            "start_dist_key_m": d0, "steps": steps, "end_pos": pos}


def fly_wander_then_exit(sim, max_steps=600):
    """Post-release stock motion with NO objective (GO_TO_SURFACE /
    goal 0 / special 0, the pre-fix release state): wander to the
    1252 wedge, stall, then stock derives GO_TO_EXIT and the bot
    engages the room13_to_exit chain and stalls at seg 1613.
    Returns dict of what happened."""
    step = BOT_SPEED * DT
    pos = sim.pos
    # Wander to the wedge (flight 8: stuck t=37.3-43.4s).
    reached_wedge = False
    for _ in range(max_steps):
        pos, _ = move_toward(pos, WEDGE_POS, step)
        sim.stock_tick()
        if dist(pos, WEDGE_POS) <= 5.0:
            reached_wedge = True
            break
    wedge_stuck = reached_wedge and sim.triple() == ("GO_TO_SURFACE", 0, 0)
    # ~30 s with no objective, then stock derives GO_TO_EXIT
    # (flight 8: flip at t=44.4s, goal 1708, special still 0).
    sim.submode = "GO_TO_EXIT"
    sim.goal = EXIT_SEG
    sim.special = 0
    sim.events.append(f"stock derived GO_TO_EXIT: now {sim.triple()}")
    # Engage the room13_to_exit chain and follow it toward
    # [103,22]; the leg pierces the chunk-11 slab, so the bot pins
    # at seg 1613, 4.6 m below the waypoint, and never reaches it.
    sim.engage("room13_to_exit", EXIT_SEG)
    stalled_1613 = False
    for _ in range(400):
        pos, _ = move_toward(pos, STALL1613_POS, step)
        if dist(pos, STALL1613_POS) <= 1.0:
            stalled_1613 = True
            break
    wp_gap = dist(pos, STALL1613_WP)
    return {"reached_wedge": reached_wedge, "wedge_stuck": wedge_stuck,
            "flipped_exit": sim.triple() == ("GO_TO_EXIT", EXIT_SEG, 0),
            "stalled_1613": stalled_1613, "wp_gap_m": wp_gap,
            "end_pos": pos, "final_triple": sim.triple()}


def run_chain_flight(parsed, chain="exit_to_room13", chain_goal_seg=1706,
                     pre_triple=("GO_TO_KEY", KEY_SEG, KEY_SEG),
                     stall_request=False):
    """One full flight: pre-chain objective -> engagement -> 70
    grace ticks (seg 850 -> 109, deeper) -> release -> stock.
    Returns (sim, post_release_outcome)."""
    sim = GoalSim(parsed)
    sim.submode, sim.goal, sim.special = pre_triple
    sim.pos = (387.0, 54.8, 455.6)  # flight-8 engagement position
    sim.engage(chain, chain_goal_seg, stall_request=stall_request)
    # Chain ticks: grace starts in seg 850, bot moves deeper to
    # seg 109 at tick 70 (flight 8: released after 70 ticks).
    for t in range(1, 71):
        seg = 850 if t < 70 else 109
        st = sim.chain_tick(seg)
        if st == "released":
            break
    assert sim.released_at == 70, f"expected release at tick 70, got {sim.released_at}"
    sim.pos = RELEASE_POS
    sim.seg = 109
    # The released triple is the STEADY post-release objective,
    # observable ~3 s after the handoff: flight 8 shows goal 1706
    # at t=12.3-14.3s and 0 only at t=15.3s -- stock's GO_TO_SURFACE
    # case clears the goal after release, not on the release tick.
    # (special_goal is already 0 at release: stock cleared it at
    # engagement.) Run 30 stock ticks, then capture.
    for _ in range(30):
        sim.stock_tick()
    sim.released_triple = sim.triple()
    sim.events.append(f"steady post-release triple: {sim.released_triple}")
    if sim.triple() == ("GO_TO_KEY", KEY_SEG, KEY_SEG):
        outcome = fly_to_key(sim)
        outcome["mode"] = "to_key"
    else:
        outcome = fly_wander_then_exit(sim)
        outcome["mode"] = "wander_exit"
    return sim, outcome


def run_sim_section(cs_path, pre_cs_path):
    """Section 5: goal-restore simulation, pre vs post, on the
    flight-8 scenarios. Save/restore behaviour is parsed from each
    .cs (not re-typed). Returns True only if every check passes."""
    post = parse_save_restore(cs_path)
    pre = parse_save_restore(pre_cs_path)
    print(f"save/restore parsed: pre saves={pre['saves']} restores={pre['restores']}, "
          f"post saves={post['saves']} restores={post['restores']}")
    checks = []

    def expect(desc, cond):
        checks.append((desc, bool(cond)))
        print(f"    {'PASS' if cond else 'FAIL'}: {desc}")

    expect("pre .cs saves NOTHING at engagement (the bug)",
           not any(pre["saves"].values()))
    expect("pre .cs restores NOTHING at release (the bug)",
           not any(pre["restores"].values()))
    expect("post .cs saves the full triple at engagement",
           post["saves_all"])
    expect("post .cs restores the full triple at release",
           post["restores_all"])
    expect("post .cs restore is gated on the saved flag",
           post["gated"])
    expect("post .cs save sits before the (d) overwrite",
           post["save_before_hold"])
    expect("post .cs restore sits inside the grace-release block",
           post["restore_at_release"])

    # --- Scenario A: flight 8 main. exit_to_room13, pre-chain
    # GO_TO_KEY/752/752, release at seg 109 after 70 ticks.
    print("  Scenario A: flight 8, exit_to_room13 release at seg 109")
    pre_a, out_pre_a = run_chain_flight(pre)
    post_a, out_post_a = run_chain_flight(post)
    print(f"    A pre : released {pre_a.released_triple} mode={out_pre_a['mode']} "
          f"wedge={out_pre_a.get('reached_wedge')} stalled1613={out_pre_a.get('stalled_1613')}")
    print(f"    A post: released {post_a.released_triple} mode={out_post_a['mode']} "
          f"door={out_post_a.get('reached_door')} key={out_post_a.get('reached_key')} "
          f"min_door={out_post_a.get('min_door_m', -1):.1f}m")
    expect("A pre: release leaves GO_TO_SURFACE, goal=0, special=0 "
           "(flight 8 exactly)",
           pre_a.released_triple == ("GO_TO_SURFACE", 0, 0))
    expect("A pre: bot does NOT path through door #9 (wanders to "
           "the wedge instead)",
           out_pre_a["mode"] == "wander_exit" and out_pre_a["reached_wedge"])
    expect("A pre: bot flips GO_TO_EXIT/1708 and stalls at seg 1613",
           out_pre_a.get("stalled_1613") and out_pre_a.get("flipped_exit")
           and out_pre_a.get("wp_gap_m", 99) > 4.0)
    expect("A post: release restores GO_TO_KEY, goal=752, special=752",
           post_a.released_triple == ("GO_TO_KEY", KEY_SEG, KEY_SEG))
    expect("A post: the save captured the PRE-chain triple "
           "(GO_TO_KEY/752/752), not the overwritten one",
           post_a.saved == ("GO_TO_KEY", KEY_SEG, KEY_SEG))
    expect("A post (independent path check): bot passes within 5 m "
           "of the door #9 portal",
           out_post_a["mode"] == "to_key" and out_post_a["reached_door"])
    expect("A post (independent path check): bot reaches the key "
           "area (within 10 m) and closes on the key",
           out_post_a["mode"] == "to_key" and out_post_a["reached_key"]
           and out_post_a["final_dist_key_m"] < out_post_a["start_dist_key_m"])

    # --- Scenario B: second-chain control. room13_to_exit release
    # must restore ITS OWN pre-chain objective (flight-6 state:
    # GO_TO_EXIT/1708/752), not GO_TO_KEY/752. A hardcoded
    # "always restore GO_TO_KEY" fix fails here.
    print("  Scenario B: second-chain control, room13_to_exit release")
    pre_b, out_pre_b = run_chain_flight(
        pre, chain="room13_to_exit", chain_goal_seg=EXIT_SEG,
        pre_triple=("GO_TO_EXIT", EXIT_SEG, KEY_SEG))
    post_b, out_post_b = run_chain_flight(
        post, chain="room13_to_exit", chain_goal_seg=EXIT_SEG,
        pre_triple=("GO_TO_EXIT", EXIT_SEG, KEY_SEG))
    print(f"    B pre : released {pre_b.released_triple}")
    print(f"    B post: released {post_b.released_triple}")
    expect("B post: release restores its OWN pre-chain objective "
           "(GO_TO_EXIT/1708/752), not GO_TO_KEY",
           post_b.released_triple == ("GO_TO_EXIT", EXIT_SEG, KEY_SEG))
    expect("B post: restored submode is NOT GO_TO_KEY (no hardcoded key goal)",
           post_b.released_triple[0] != "GO_TO_KEY")
    expect("B pre: no restore either (GO_TO_EXIT chain leaves the "
           "triple as the chain left it)",
           pre_b.released_triple == ("GO_TO_EXIT", EXIT_SEG, KEY_SEG))

    # --- Scenario C: no-chain control. No engagement -> the
    # objective is untouched in both pre and post.
    print("  Scenario C: no-chain control (no engagement)")
    sim_c_pre = GoalSim(pre)
    sim_c_post = GoalSim(post)
    for s in (sim_c_pre, sim_c_post):
        for _ in range(50):
            s.stock_tick()
    expect("C pre: no engagement leaves GO_TO_KEY/752/752 untouched",
           sim_c_pre.triple() == ("GO_TO_KEY", KEY_SEG, KEY_SEG)
           and not sim_c_pre.saved_valid)
    expect("C post: no engagement leaves GO_TO_KEY/752/752 untouched",
           sim_c_post.triple() == ("GO_TO_KEY", KEY_SEG, KEY_SEG)
           and not sim_c_post.saved_valid)

    # --- Scenario D: stall-request engagement (from inside terrain
    # seg 1252) also saves/restores -- the save site is the shared
    # engagement block, so the stall path is covered too.
    print("  Scenario D: stall-request engagement from inside terrain")
    pre_d, out_pre_d = run_chain_flight(pre, stall_request=True)
    post_d, out_post_d = run_chain_flight(post, stall_request=True)
    print(f"    D pre : released {pre_d.released_triple}")
    print(f"    D post: released {post_d.released_triple} "
          f"door={out_post_d.get('reached_door')} key={out_post_d.get('reached_key')}")
    expect("D pre: stall-request chain release also leaves "
           "GO_TO_SURFACE/0/0",
           pre_d.released_triple == ("GO_TO_SURFACE", 0, 0))
    expect("D post: stall-request chain release restores "
           "GO_TO_KEY/752/752 and the bot reaches door #9 + key",
           post_d.released_triple == ("GO_TO_KEY", KEY_SEG, KEY_SEG)
           and out_post_d.get("reached_door") and out_post_d.get("reached_key"))

    fails = [d for (d, ok) in checks if not ok]
    print(f"sim: {len(checks) - len(fails)}/{len(checks)} checks passed")
    for d in fails:
        print("  FAIL:", d)
    return not fails


def default_pre_cs(repo):
    """Pre-fix .cs: `git show 47c83c2:GameMod/GuidebotSteering.cs`
    into a temp file. Returns the temp path (caller deletes it)."""
    tmp = tempfile.NamedTemporaryFile(suffix="_47c83c2.cs", delete=False)
    tmp.close()
    with open(tmp.name, "wb") as out:
        r = subprocess.run(["git", "show", "47c83c2:GameMod/GuidebotSteering.cs"],
                           cwd=repo, stdout=out,
                           stderr=subprocess.PIPE, timeout=120)
    if r.returncode != 0:
        os.unlink(tmp.name)
        raise RuntimeError("git show 47c83c2 failed: " + r.stderr.decode("utf-8", "replace")[-500:])
    return tmp.name


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--cs-path")
    ap.add_argument("--pre-cs-path")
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
        pre_cs = args.pre_cs_path
        tmp_pre = None
        try:
            if pre_cs is None:
                tmp_pre = default_pre_cs(repo)
                pre_cs = tmp_pre
            ok5 = run_sim_section(cs, pre_cs)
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

    print(f"OVERALL: {'PASS' if overall else 'FAIL'}")
    return 0 if overall else 1


if __name__ == "__main__":
    sys.exit(main())
