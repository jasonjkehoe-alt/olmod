#!/usr/bin/env python3
"""Verifier for GuideBot napalm glass-stick fix (Dec 12, 2026).

Flight Dec 12 ~07:02: Case F beeline 374->514 fired clear from
(635.1,57.6,517.2) |v|=6.16, then Case B portal-crossing 398->400
replaced the aim at speed (|v|~10.95); bot overshot off-route into
seg 333, new portal aim 333->334 (643.1,58.1,517.8) glass-blocked,
bot pinned at (641.3,57.4,517.5). Recovery failed: back-off to seg
333 centre (0.96 m away, inside the 1.0 m back-off reach -- a no-op)
with no clearance check; stall recovery silently declined with the
player off-route (GuidebotStuckReturn).

Fix: (1) latch the Case F beeline aim, re-assert each frame ahead of
Cases A-E with per-frame sphere-cast re-check at bot radius, release
on arrival / cast blocked / terrain / doorway / chute / goal change /
target no longer ahead / exit from small grid; Case F selection also
runs ahead of Case B. (2) Clearance-checked wedge back-off: cast
clear + endpoint clearance + >=1.5 m retreat; own centre, else
nearest clear route centre behind, else last clear position.
(3) StuckReturn logs decline reasons; player off-route falls back to
return-to-player. TeleportForward untouched (block hash pinned).

Sections:
 1. Source checks (latch statics/order/release conditions, back-off
    helper, decline logs, no L1 literal in new code, TeleportForward
    block hash == live).
 2. Truth tables (latch release, StuckReturn owner selection).
 3. Live-mesh sims (sliding sphere, prior-verifier physics):
    a. Dec 12 entry replay: live order (Case B before Case F, no
       latch) = failing control, aim stolen by Case B frames;
       fix order (latch + Case F before Case B) = no steal, latch
       holds, traverses. LIMIT: stock dest is modelled as next
       route centre each tick; the sim does not reproduce the full
       stock index-resync/path-recreate sequence that pinned the
       bot in flight -- it measures aim arbitration + momentum on
       real geometry, and the pin state itself is sim (c).
    b. Perfect-run regression: Dec 11 napalm route entry
       (424 start, napalm-beeline verifier state), fix traverses
       spawn-route to seg 300, 0 recoveries (no >=3 s pin).
    c. Pin-state back-off: control centre back-off is a reach
       no-op and the portal aim stays glass-blocked (bot stays);
       fix candidate selection rejects the centre and retreats to
       a clearance-clear last-clear position (synthetic recent-
       position ring along the documented eastward approach).
 Corkscrew + arbitration regressions run separately:
  verify_guidebot_corkscrew_east_thread.py
  verify_guidebot_override_arbitration.py
  verify_guidebot_napalm_beeline.py

Usage: python3 verify_guidebot_napalm_glass_fix.py [--cs P] [--sr P] [--sp P]
Exit 0 = PASS.
"""
import argparse, hashlib, math, os, re, sys

ap = argparse.ArgumentParser()
_repo = os.path.dirname(os.path.abspath(__file__))
ap.add_argument("--cs", default=os.path.join(_repo, "..", "GameMod",
                                             "GuidebotSteering.cs"))
ap.add_argument("--sr", default=os.path.join(_repo, "..", "GameMod",
                                             "GuidebotStuckReturn.cs"))
ap.add_argument("--sp", default=os.path.expanduser(
    "~/workspace/flight-video/chute/live_d1d82525.sp"))
args = ap.parse_args()

fails = []
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name +
          (" " + detail if detail else ""))
    if not cond:
        fails.append(name)

src = open(args.cs, encoding="utf-8-sig").read().replace("\r\n", "\n")
sr = open(args.sr, encoding="utf-8-sig").read().replace("\r\n", "\n")

# ---- 1. source checks ----
check("latch statics present",
      all(s in src for s in ["s_beelineLatchValid", "s_beelineLatchDest",
                             "s_beelineLatchTargetSeg",
                             "s_beelineLatchGoalSeg",
                             "kBeelineLatchReach", "kSmallGridSpacing"]))
i_latch = src.find("TryReassertBeelineLatch(bot, botPos, cur, pos, dw)")
i_f = src.find("// Case F -- indoor beeline lookahead")
i_a = src.find("// Case A -- doorway hold.")
i_b = src.find("// Case B -- cycle-break")
i_c = src.find("// Case C -- far-centre cycle-break")
i_e = src.find("// Case E -- exit-aligned portal aim")
check("latch re-assert + Case F ahead of Cases A/B/C/E",
      0 < i_latch < i_f < i_a < i_b < i_c < i_e,
      "latch=%d F=%d A=%d B=%d C=%d E=%d" % (i_latch, i_f, i_a, i_b, i_c, i_e))
check("Case F sets latch",
      "s_beelineLatchValid = true;" in src and
      src.count("s_beelineLatchValid = true;") == 1)
check("off-route latch re-assert present",
      "TryReassertBeelineLatch(bot, bot.transform.position," in src)
for reason in ["arrival", "cast blocked", "bot exits grid (terrain)",
               "doorway leg owns the crossing", "chute owns the leg",
               "goal changed", "target no longer ahead on route",
               "bot exits small-segment grid"]:
    check("latch release: " + reason,
          'ReleaseBeelineLatch("%s")' % reason in src)
check("latch per-frame cast at bot radius",
      "IsSphereCastClear(botPos, s_beelineLatchDest, kBotRadius)" in src)
check("ClearRunState clears latch + recent",
      src.count("s_beelineLatchValid = false;") >= 2 and
      "s_recentFilled = 0;" in src)
check("back-off helper cast + endpoint + min retreat",
      all(s in src for s in ["TryClearanceCheckedBackoff",
                             "IsClearBackoffCandidate",
                             "Physics.CheckSphere(cand, kBotRadius, kApDefaultMask)",
                             "kBackoffMinRetreat = 1.5f",
                             "route centre behind", "last clear position",
                             "RecordRecentPosition(botPos)"]))
check("both back-off sites clearance-checked",
      src.count("TryClearanceCheckedBackoff(") >= 3)  # def + 2 sites
check("no-clear back-off logged (both sites)",
      src.count("no clearance-clear back-off") >= 2)
check("StuckReturn decline logs",
      all(s in sr for s in ["recovery declined: submode",
                            "recovery declined: no player ship",
                            "recovery declined: player in bot's own route segment",
                            "recovery declined: player off-route with invalid segment"]))
check("StuckReturn off-route return fallback",
      "return-to-player fallback" in sr and
      'ReturnToPlayer(__instance, submode, gameTime,\n                    "player off-route")' in sr)
check("StuckReturn behind branch uses shared helper",
      "ReturnToPlayer(__instance, submode, gameTime, null);" in sr)
# TeleportForward block byte-identical to live (hash of decoded text
# from its signature to EOF, measured on live 8955def source).
i_tp = sr.find("        static bool TeleportForward")
tp_hash = hashlib.sha256(sr[i_tp:].encode()).hexdigest() if i_tp >= 0 else ""
check("TeleportForward block unchanged vs live",
      tp_hash == "ebc6bf335a7432f134c37c2805ea688ae56cee7ba6f5679fdf8bfbab069b0982",
      tp_hash[:16])
check("TeleportForward mentions unchanged",
      src.count("TeleportForward") == 1 and sr.count("TeleportForward") == 2)
# No L1 literal in new code blocks.
new_blocks = ""
for a, b in [("// Beeline latch (Dec 12, napalm glass stick)",
              "// Ridge proximity guard"),
             ("// Beeline latch release (Dec 12)",
              "// PORTAL-CROSSING FIX"),
             ("// Player OFF-ROUTE (Dec 12", "// Player AHEAD")]:
    pool = src if a in src else sr
    i, j = pool.find(a), pool.find(b)
    if 0 <= i < j:
        new_blocks += pool[i:j]
check("new code blocks found", len(new_blocks) > 4000, str(len(new_blocks)))
check("no L1 segment literal in new code",
      not re.search(r"\b(333|334|374|376|378|398|400|402|424|452|484|514|918)\b",
                    new_blocks))
check("arbitration latch intact", "s_exitAlignLatchValid" in src)
check("tower/autopilot re-assert intact",
      "ReassertTowerMazeDestination" in src and
      "ReassertAutopilotDestination" in src)

# ---- 2. truth tables ----
def latch_holds(arrival, terrain, dist, goal_same, doorway, chute,
                target_ahead, small_grid, cast_clear):
    if arrival or terrain or dist > 18.0 or not goal_same or doorway \
            or chute or not target_ahead or not small_grid \
            or not cast_clear:
        return False
    return True
tt = [
    # arr terr dist goal dw chute ahead grid cast -> holds
    (False, False, 10, True, False, False, True, True, True, True),
    (True, False, 1, True, False, False, True, True, True, False),
    (False, False, 10, True, False, False, True, True, False, False),
    (False, True, 10, True, False, False, True, True, True, False),
    (False, False, 10, True, True, False, True, True, True, False),
    (False, False, 10, True, False, True, True, True, True, False),
    (False, False, 10, False, False, False, True, True, True, False),
    (False, False, 10, True, False, False, False, True, True, False),
    (False, False, 10, True, False, False, True, False, True, False),
    (False, False, 19, True, False, False, True, True, True, False),
]
for i, c in enumerate(tt):
    check("TT latch case %d" % i, latch_holds(*c[:9]) == c[9])

def stuck_owner(player_pos, idx, player_seg):
    # mirror of patched StuckReturn owner selection
    if player_pos == idx:
        return "decline-same-seg-logged"
    if player_pos < 0:
        return "decline-invalid-seg-logged" if player_seg < 0 \
            else "return-off-route"
    if player_pos > idx:
        return "teleport-forward-unchanged"
    return "return-behind"
for name, got, exp in [
        ("behind", stuck_owner(2, 5, 100), "return-behind"),
        ("ahead", stuck_owner(8, 5, 100), "teleport-forward-unchanged"),
        ("off-route", stuck_owner(-1, 5, 100), "return-off-route"),
        ("same-seg", stuck_owner(5, 5, 100), "decline-same-seg-logged"),
        ("invalid-seg", stuck_owner(-1, 5, -1), "decline-invalid-seg-logged")]:
    check("TT stuckreturn " + name, got == exp, got)

# ---- 3. live-mesh sims ----
sys.path.insert(0, os.path.expanduser("~/workspace/guidebot-stall/work"))
sys.path.insert(0, os.path.expanduser("~/workspace/sky-fix"))
from pathlib import Path
import inspect_sp_binary as isb
from live_collision_dmesh import load_live_collision_dmesh
sp = isb.parse_sp_binary(Path(args.sp))
geo = [a for a in sp['assets'].values() if a.get('type') == 'LevelGeometry'][0]
segs = geo['segments']
CENTRE = {s['index']: s['center'] for s in segs}
MIN = {s['index']: s['min'] for s in segs}
MAX = {s['index']: s['max'] for s in segs}
dm = load_live_collision_dmesh(args.sp)
print("live collision tris", len(dm.tris))

ROUTE = [424,422,420,418,394,374,918,374,376,378,398,400,402,426,452,484,514,
         913,914,351,349,348,347,344,340,336,329,323,322,321,320,307,303,302,
         917,302,301,300]

def sub(a,b): return tuple(a[i]-b[i] for i in range(3))
def add(a,b): return tuple(a[i]+b[i] for i in range(3))
def mul(a,s): return tuple(a[i]*s for i in range(3))
def dot(a,b): return sum(a[i]*b[i] for i in range(3))
def norm(a):
    l = math.sqrt(dot(a,a))
    return tuple(x/l for x in a) if l > 1e-9 else (0,0,0)

def collide(p, v):
    for _ in range(3):
        d, tri = dm.min_tri_dist(p, radius=2.0)
        if d is None or d >= 0.60:
            break
        cp = dm.closest_point_on_tri(p, tri); n = sub(p, cp)
        l = math.sqrt(dot(n,n))
        if l < 1e-6:
            break
        n = mul(n, 1/l); p = add(cp, mul(n, 0.60))
        if dot(v, n) < 0:
            v = sub(v, mul(n, dot(v, n)))
    return p, v

def clear(a, b, r=0.60, skip=0.0):
    d = math.dist(a, b); steps = max(2, int(d/0.25))
    for k in range(steps+1):
        if skip and k/steps*d < skip:
            continue
        p = tuple(a[i]+(b[i]-a[i])*k/steps for i in range(3))
        dd, _ = dm.min_tri_dist(p, radius=2.0)
        if dd is not None and dd < r:
            return False
    return True

def endpoint_clear(pt, r=0.60):
    d, _ = dm.min_tri_dist(pt, radius=2.0)
    return d is None or d >= r

def portal_centre(a, b):
    lo = tuple(max(MIN[a][i], MIN[b][i]) for i in range(3))
    hi = tuple(min(MAX[a][i], MAX[b][i]) for i in range(3))
    if any(hi[i] < lo[i]-0.01 for i in range(3)):
        return None
    return tuple((lo[i]+hi[i])/2 for i in range(3))

def sim(fix, start, vel, start_idx, seconds=30):
    # candidate segments near the route for seg_of
    cand_segs = [i for i in range(len(segs))
                 if math.dist(CENTRE[i], start) < 40]
    def seg_of(p):
        best, bv = -1, 1e18
        for i in cand_segs:
            mn, mx = MIN[i], MAX[i]
            if mn[0]<=p[0]<=mx[0] and mn[1]<=p[1]<=mx[1] and mn[2]<=p[2]<=mx[2]:
                vol = (mx[0]-mn[0])*(mx[1]-mn[1])*(mx[2]-mn[2])
                if vol < bv:
                    bv, best = vol, i
        return best
    p, v, dt, idx = start, vel, 1/60, start_idx
    latch = None; steals = 0; bframes = 0; latchframes = 0
    beelines = 0; pin = 0.0; maxpin = 0.0; visited = []
    prev_owner = None; t514 = None; releases = []
    for tick in range(int(seconds/dt)):
        cur = seg_of(p); pos = -1
        if cur >= 0:
            for i in range(max(0, idx), len(ROUTE)):
                if ROUTE[i] == cur:
                    pos = i; break
            if pos < 0:
                for i in range(min(idx-1, len(ROUTE)-1), -1, -1):
                    if ROUTE[i] == cur:
                        pos = i; break
        if pos >= 0:
            idx = pos
            if not visited or visited[-1] != cur:
                visited.append(cur)
        if idx >= len(ROUTE)-1:
            return dict(ok=True, t=tick*dt, steals=steals, bframes=bframes,
                        latchframes=latchframes, beelines=beelines,
                        maxpin=maxpin, visited=visited, t514=t514,
                        releases=releases, end=p)
        dest = CENTRE[ROUTE[idx+1]]; owner = "stock"
        small = (idx+2 < len(ROUTE) and
                 (math.dist(CENTRE[ROUTE[idx]], CENTRE[ROUTE[idx+1]]) < 4.0 or
                  math.dist(CENTRE[ROUTE[idx+1]], CENTRE[ROUTE[idx+2]]) < 4.0))
        def case_f():
            nonlocal dest, owner, beelines, latch
            if not small or math.dist(p, dest) >= 7.0:
                return False
            for j in range(min(len(ROUTE)-1, idx+18), idx+1, -1):
                cand = CENTRE[ROUTE[j]]
                if math.dist(p, cand) > 18.0 or \
                        math.dist(p, cand) < math.dist(p, dest)+0.5:
                    continue
                if clear(p, cand):
                    dest, owner = cand, "beeline"; beelines += 1
                    if fix:
                        latch = (cand, ROUTE[j])
                    return True
            return False
        def case_b():
            nonlocal dest, owner, steals, bframes
            pc = portal_centre(ROUTE[idx], ROUTE[idx+1])
            if pc and math.dist(p, pc) < 1.0:
                n = norm(sub(CENTRE[ROUTE[idx+1]], pc))
                dest, owner = add(pc, mul(n, 1.5)), "caseB"
                bframes += 1
                if prev_owner in ("beeline", "latch"):
                    steals += 1
                return True
            return False
        if fix and latch:
            cand, tseg = latch
            if math.dist(p, cand) <= 1.0 or cur == tseg or \
                    math.dist(p, cand) > 18.0 or not clear(p, cand):
                releases.append((round(tick*dt, 2), tseg))
                latch = None
            else:
                dest, owner = cand, "latch"; latchframes += 1
        if owner == "stock":
            if fix:
                if not case_f():
                    case_b()
            else:
                if not case_b():
                    case_f()
        prev_owner = owner
        if t514 is None and math.dist(p, CENTRE[514]) < 2.0:
            t514 = tick*dt
        d = math.dist(p, dest)
        if math.sqrt(dot(v, v)) < 0.5 and d > 1.0:
            pin += dt; maxpin = max(maxpin, pin)
        else:
            pin = 0.0
        accel = 14.4*(1.5-min(20, d)/20)
        v = add(v, mul(norm(sub(dest, p)), accel*dt))
        v = mul(v, math.exp(-1.5*dt))
        p = add(p, mul(v, dt)); p, v = collide(p, v)
    return dict(ok=False, t=seconds, steals=steals, bframes=bframes,
                latchframes=latchframes, beelines=beelines, maxpin=maxpin,
                visited=visited, t514=t514, releases=releases, end=p)

# geometry anchors (independent measurement)
entry = (635.1, 57.6, 517.2); pin_pt = (641.3, 57.4, 517.5)
check("GEO entry beeline to 514 centre clear",
      clear(entry, CENTRE[514]))
check("GEO pin to portal aim glass-blocked",
      not clear(pin_pt, (643.1, 58.1, 517.8), skip=0.75))
check("GEO pin to own centre inside back-off reach (no-op)",
      math.dist(pin_pt, CENTRE[333]) < 1.0,
      "dist=%.2f" % math.dist(pin_pt, CENTRE[333]))

# 3a entry replay: eastward entry velocity (log: accelerated east)
ctl = sim(False, entry, (6.16, 0, 0), 7)
print("control entry replay:", {k: ctl[k] for k in
      ("ok","t","steals","bframes","beelines","maxpin","t514")},
      ctl["visited"][:12])
check("SIM control aim stolen by Case B (failing control)",
      ctl["steals"] >= 1 and ctl["bframes"] >= 10,
      "steals=%d bframes=%d" % (ctl["steals"], ctl["bframes"]))
fix = sim(True, entry, (6.16, 0, 0), 7)
print("fix entry replay:", {k: fix[k] for k in
      ("ok","t","steals","bframes","latchframes","beelines","maxpin","t514")},
      fix["visited"][:12], "releases", fix["releases"])
check("SIM fix latch holds, no steal",
      fix["steals"] == 0 and fix["latchframes"] > 60,
      "steals=%d latchframes=%d" % (fix["steals"], fix["latchframes"]))
check("SIM fix entry traverses, no pin",
      fix["ok"] and fix["t514"] is not None and fix["maxpin"] < 1.0,
      "t=%.1f t514=%s maxpin=%.2f" % (fix["t"], fix["t514"], fix["maxpin"]))

# 3b perfect-run regression (napalm verifier entry state)
perf = sim(True, (639.4, 58.3, 519.3), (-6, 0, -4), 0)
print("perfect-run regression:", {k: perf[k] for k in
      ("ok","t","steals","latchframes","maxpin")}, perf["visited"])
check("SIM perfect-run route traverses <15 s, 0 recoveries",
      perf["ok"] and perf["t"] < 15 and perf["maxpin"] < 3.0 and
      perf["steals"] == 0,
      "t=%.1f maxpin=%.2f steals=%d" % (perf["t"], perf["maxpin"],
                                        perf["steals"]))

# 3c pin-state back-off
def backoff_candidate(bot_pos, own_centre, route_behind, recent):
    for cand, kind in [(own_centre, "own centre")] + \
            [(c, "route centre behind") for c in route_behind] + \
            [(c, "last clear position") for c in recent]:
        d = math.dist(bot_pos, cand)
        if d < 1.5 or d > 12.0:
            continue
        if not clear(bot_pos, cand, skip=0.75):
            continue
        if not endpoint_clear(cand):
            continue
        return cand, kind
    return None, None

# synthetic recent ring along documented eastward approach (newest first)
recent = [(639.3, 57.5, 517.4), (638.3, 57.6, 517.3), (637.3, 57.6, 517.2)]
cand, kind = backoff_candidate(pin_pt, CENTRE[333], [], recent)
print("pin back-off candidate:", cand, kind)
check("SIM pin centre rejected, clear retreat chosen",
      cand is not None and kind == "last clear position" and
      math.dist(pin_pt, cand) >= 1.5)
def steer(dest, start, seconds=4):
    p, v, dt = start, (0, 0, 0), 1/60
    for tick in range(int(seconds/dt)):
        d = math.dist(p, dest)
        accel = 14.4*(1.5-min(20, d)/20)
        v = add(v, mul(norm(sub(dest, p)), accel*dt))
        v = mul(v, math.exp(-1.5*dt))
        p = add(p, mul(v, dt)); p, v = collide(p, v)
    return p
end_ctl = steer((643.1, 58.1, 517.8), pin_pt)  # glass-blocked portal aim
check("SIM control pin stays (portal aim blocked)",
      math.dist(end_ctl, pin_pt) < 0.5,
      "end=%s" % (tuple(round(x, 1) for x in end_ctl),))
end_fix = steer(cand, pin_pt) if cand else pin_pt
check("SIM fix retreat moves bot off pin",
      math.dist(end_fix, pin_pt) > 1.5 and math.dist(end_fix, cand) < 1.0,
      "end=%s" % (tuple(round(x, 1) for x in end_fix),))

print("VERDICT:", "PASS" if not fails else "FAIL %s" % fails)
sys.exit(0 if not fails else 1)
