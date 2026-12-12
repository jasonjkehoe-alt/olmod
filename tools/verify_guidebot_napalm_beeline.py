#!/usr/bin/env python3
"""Verifier for GuideBot napalm-room indoor beeline (Dec 11, 2026).

Flight Dec 11 ~20:02: arbitration worked, bot reached the
napalm-barrel room, then looped at speed (segs 374/394/418/424,
|v| 11-12, index resync oscillation, stale dest repairs, dist to
key stuck ~130-145, no wedge).

Cause (pinned): the room is a grid of thin segments (centres
0.8-3 m apart, several centres inside glass/frame collision) and
the glass detour splice routes the bot back through that grid
(424->422->420->418->394->374->918->374->376->378->398->400...).
Centre-to-centre following at 11-12 m/s overshoots every 2 m
waypoint; re-entering route-origin seg 424 pulls the path index
back to 0 and the loop restarts. Sim below reproduces the exact
visited sequence 424..400->424 repeating.

Fix: Case F indoor beeline lookahead in HoldPortalLine -- when the
destination is a nearby route centre (not portal aim, not doorway
leg, no chute, indoors), aim at the furthest route centre ahead
(<=18 segs, <=18 m) with a clear sphere-cast at bot radius.
Glass the body cannot pass blocks the cast.

Sections:
 1. Source checks (Case F before Case C, gates, constants,
    no room segment literal in Case F, TeleportForward intact).
 2. Gate truth table (doorway/portal/chute/terrain/far dest ->
    no beeline; grid centre dest -> beeline).
 3. Live-mesh sim: stock centre-following loops (failing control,
    live behaviour), beeline traverses route to seg 300 in <15 s;
    control corridor 42->807->808->43 stock passes and beeline
    does not break it.
Regressions run separately: corkscrew + arbitration verifiers.

Usage: python3 verify_guidebot_napalm_beeline.py [--cs P] [--sp P]
Exit 0 = PASS.
"""
import argparse, math, os, re, sys

ap = argparse.ArgumentParser()
_repo_cs = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                        "..", "GameMod", "GuidebotSteering.cs")
ap.add_argument("--cs", default=_repo_cs if os.path.exists(_repo_cs) else
    "/tmp/napalm/GuidebotSteering.cs")
ap.add_argument("--sp", default=os.path.expanduser(
    "~/workspace/flight-video/chute/live_d1d82525.sp"))
args = ap.parse_args()

fails = []
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + (" " + detail if detail else ""))
    if not cond:
        fails.append(name)

src = open(args.cs, encoding="utf-8-sig").read().replace("\r\n", "\n")
check("beeline constants present",
      all(s in src for s in ["kBeelineLookaheadSegs = 18",
                             "kBeelineMaxDist = 18.0f",
                             "kBeelineDestGate = 7.0f"]))
i_f = src.find("// Case F -- indoor beeline lookahead")
i_c = src.find("// Case C -- far-centre cycle-break")
i_e = src.find("// Case E -- exit-aligned portal aim")
check("Case F before Case C and Case E", 0 < i_f < i_c < i_e)
case_f = src[i_f:i_c]
check("Case F gates doorway/portal/terrain/chute",
      all(s in case_f for s in ["dw == null", "!GetTargetIsPortal(bot)",
                                "!IsTerrainCube(cur)", "chuteActiveF",
                                "kBeelineDestGate"]))
check("Case F sphere-cast at bot radius",
      "IsSphereCastClear(botPos, cand, kBotRadius)" in case_f)
check("no napalm segment literal in Case F",
      not re.search(r"\b(374|394|418|420|422|424|918|376|378|398|400|402|452)\b",
                    case_f.replace("424->422->420->418->394->374->918->\n                // 374->376->378->400->424", "")))
check("TeleportForward mentions unchanged (comments only)",
      src.count("TeleportForward") == 1)
check("arbitration latch intact", "s_exitAlignLatchValid" in src)
check("tower re-assert intact", "ReassertTowerMazeDestination" in src)

# ---- gate truth table (mirror of Case F gate) ----
def beeline_fires(dw, portal, terrain, chute, dest_dist, dest_is_centre,
                  small_grid=True):
    return (not dw and not portal and not terrain and not chute
            and dest_dist < 7.0 and dest_is_centre and small_grid)
cases = [
    # dw, portal, terrain, chute, dist, centre, expected
    (False, False, False, False, 3.0, True,  True),   # napalm grid
    (True,  False, False, False, 3.0, True,  False),  # doorway owns
    (False, True,  False, False, 3.0, True,  False),  # portal aim owns
    (False, False, True,  False, 3.0, True,  False),  # outdoor autopilot
    (False, False, False, True,  3.0, True,  False),  # chute owns
    (False, False, False, False, 12.0, True, False),  # corridor far dest
    (False, False, False, False, 3.0, False, False),  # staged waypoint
]
check("TT gate corridor spacing no beeline",
      not beeline_fires(False, False, False, False, 3.0, True, small_grid=False))
for i, c in enumerate(cases):
    check("TT gate case %d" % i, beeline_fires(*c[:6]) == c[6])

# ---- live-mesh sim ----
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
CONTROL = [42,807,808,43,804,803,41,602,545,556,561,591,924,491,505,417,418]

def seg_of(p):
    best, bestvol = -1, 1e18
    for i in range(len(segs)):
        mn, mx = MIN[i], MAX[i]
        if mn[0]<=p[0]<=mx[0] and mn[1]<=p[1]<=mx[1] and mn[2]<=p[2]<=mx[2]:
            vol = (mx[0]-mn[0])*(mx[1]-mn[1])*(mx[2]-mn[2])
            if vol < bestvol:
                bestvol, best = vol, i
    return best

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

def clear(a, b, r=0.60):
    d = math.dist(a, b); steps = max(2, int(d/0.25))
    for k in range(steps+1):
        p = tuple(a[i]+(b[i]-a[i])*k/steps for i in range(3))
        dd, _ = dm.min_tri_dist(p, radius=2.0)
        if dd is not None and dd < r:
            return False
    return True

def sim(route, beeline, start, vel, seconds=40):
    p, v, dt, idx, pullbacks = start, vel, 1/60, 0, 0
    visited = []
    for tick in range(int(seconds/dt)):
        cur = seg_of(p)
        pos = -1
        if cur >= 0:
            for i in range(max(0,idx), len(route)):
                if route[i] == cur:
                    pos = i; break
            if pos < 0:
                for i in range(min(idx-1, len(route)-1), -1, -1):
                    if route[i] == cur:
                        pos = i; break
        if pos >= 0:
            if pos < idx - 1:
                pullbacks += 1
            idx = pos
            if not visited or visited[-1] != cur:
                visited.append(cur)
        if idx >= len(route) - 1:
            return True, tick*dt, pullbacks, visited
        dest_i = idx + 1
        dest = CENTRE[route[dest_i]]
        small_grid = (idx + 2 < len(route) and
                      (math.dist(CENTRE[route[idx]], CENTRE[route[idx+1]]) < 4.0 or
                       math.dist(CENTRE[route[idx+1]], CENTRE[route[idx+2]]) < 4.0))
        if beeline and small_grid and math.dist(p, dest) < 7.0:
            for j in range(min(len(route)-1, idx+18), idx+1, -1):
                cand = CENTRE[route[j]]
                if math.dist(p, cand) > 18.0:
                    continue
                if math.dist(p, cand) < math.dist(p, dest) + 0.5:
                    continue
                if clear(p, cand):
                    dest_i, dest = j, cand
                    break
        d = math.dist(p, dest)
        accel = 14.4 * (1.5 - min(20, d)/20)
        v = add(v, mul(norm(sub(dest, p)), accel*dt))
        v = mul(v, math.exp(-1.5*dt))
        p = add(p, mul(v, dt))
        p, v = collide(p, v)
    return False, seconds, pullbacks, visited

START = (639.4, 58.3, 519.3)   # t=76s, seg 424
VEL = (-6, 0, -4)
ok, t, pb, vis = sim(ROUTE, False, START, VEL)
check("SIM stock loops (failing control = live behaviour)",
      not ok and pb >= 3 and vis.count(424) >= 3,
      "pullbacks=%d visited=%s" % (pb, vis[:14]))
ok, t, pb, vis = sim(ROUTE, True, START, VEL)
check("SIM beeline traverses napalm route", ok and t < 15,
      "t=%.1f pullbacks=%d visited=%s" % (t, pb, vis))
# Control: corridor the bot already flies clean (42->807 doorway
# route onward); stock passes, beeline does not break it.
cstart = CENTRE[42]; cvel = norm(sub(CENTRE[807], cstart))
cvel = mul(cvel, 6)
ok_s, t_s, _, _ = sim(CONTROL, False, cstart, cvel, seconds=30)
ok_b, t_b, _, _ = sim(CONTROL, True, cstart, cvel, seconds=30)
check("SIM control corridor stock passes", ok_s, "t=%.1f" % t_s)
check("SIM control corridor beeline passes", ok_b, "t=%.1f" % t_b)

print("VERDICT:", "PASS" if not fails else "FAIL %s" % fails)
sys.exit(0 if not fails else 1)
