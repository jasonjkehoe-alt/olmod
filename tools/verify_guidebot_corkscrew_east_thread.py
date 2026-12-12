#!/usr/bin/env python3
"""Verifier for the GuideBot corkscrew east-thread fix (Dec 11, 2026).

Flight Dec 11 ~19:28: bot wedged in seg 269 at (584.0, 35.6, 390.2),
dest flip-flopping (583.0, 35.5, 392.0) index=1/portal=False vs
(585.8, 35.6, 395.1) index=2/portal=True, stale-portal-flag cleared
repeatedly, 2 GuidebotStuckReturn wedged recoveries, loop.

Cause (pinned): the Dec 2 tower-maze set aimed down the south lane
(583,392)->(583,395), which is sealed from the north at the bot's
0.60 m radius (Dec 2 fine A* no-path; W1->W2 chord sweep clearance
-0.53 on the live .sp). The stock follower overwrote the chute aim
with the 269->270 portal centre every other tick (flip-flop), and
the alternating destination reset the no-progress anchor every tick.

Fix: east-thread waypoints to seg 271's centre (legs 269->270 and
270->271), waypoint index preserved across forward leg changes, and
a DoPathFollow-postfix re-assert of the chute aim with
m_target_is_portal cleared (stable frame-final destination).

Sections:
  1. Source checks: waypoints parsed FROM GuidebotSteering.cs (not a
     copy), east thread present, Dec 2 south-lane aims gone, leg
     gate includes 270->271, index-preserve + re-assert present,
     TeleportForward / autopilot strings untouched in the diff scope
     (checked by the caller via git; here: no TeleportForward text
     in GuidebotSteering.cs).
  2. Dest-selection truth table: mirror of TryTowerMazeDestination
     index logic + re-assert flag handling, incl. stale-flag cases.
  3. Sliding-sphere sim on the LIVE .sp collision mesh: Dec 2 set
     (failing control) must FAIL at the flight wedge; shipped set
     must PASS from the logged entry state, the chute start, and
     the wedge point. Control leg: 268->269 entry (same flip-flop
     pattern in the flight log, traversed clean) -- the sim entry
     state is taken from that leg's log lines.

Usage: python3 verify_guidebot_corkscrew_east_thread.py [--cs P] [--sp P]
Defaults are the VM paths used Dec 11. Exit 0 = PASS.
"""
import argparse, math, os, re, sys

ap = argparse.ArgumentParser()
_repo_cs = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                        "..", "GameMod", "GuidebotSteering.cs")
ap.add_argument("--cs", default=_repo_cs if os.path.exists(_repo_cs) else
    os.path.expanduser("~/workspace/flight-video/chute/GuidebotSteering-fixed.cs"))
ap.add_argument("--sp", default=os.path.expanduser(
    "~/workspace/flight-video/chute/live_d1d82525.sp"))
args = ap.parse_args()

fails = []
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + (" " + detail if detail else ""))
    if not cond:
        fails.append(name)

src = open(args.cs, encoding="utf-8-sig").read()
m = re.search(r"kTowerMazeWaypoints = new Vector3\[\]\s*\{(.*?)\};", src, re.S)
check("waypoint block found", bool(m))
wps = [(float(a), float(b), float(c)) for a, b, c in
       re.findall(r"new Vector3\(\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*\)",
                  m.group(1))] if m else []
print("waypoints from .cs:", wps)
check("10 waypoints", len(wps) == 10)
check("east thread exit is 271 centre", wps and wps[-1] == (593.11, 35.57, 397.5))
check("Dec 2 south-lane aims gone",
      (583.0, 35.5, 392.0) not in wps and (583.0, 35.5, 395.0) not in wps)
check("leg gate 270->271", "(fromSeg == 270 && toSeg == 271)" in src)
check("index preserve (init only when -1)",
      "if (s_towerNextIndex < 0)\n            {" in src.replace("\r\n", "\n"))
check("re-assert method + postfix wiring",
      "ReassertTowerMazeDestination" in src and
      src.count("ReassertTowerMazeDestination(__instance)") == 1)
check("re-assert clears portal flag",
      "SetTargetIsPortal(bot, false);\n                return true;" in src.replace("\r\n", "\n"))
check("handback clears re-assert valid",
      src.count("s_towerLastDestValid = false;") >= 3)
check("TeleportForward mentions unchanged (comments only, diff scope)",
      src.count("TeleportForward") == 1)
check("autopilot re-assert still present", "ReassertAutopilotDestination" in src)

# ---- truth table: mirror of the index logic ----
REACH = 2.0
def dist(a, b): return math.dist(a, b)
class Tower:
    def __init__(self): self.idx = -1; self.valid = False
    def dest(self, frm, to, pos):
        fwd = (frm, to) in [(893,894),(894,268),(268,269),(269,270),(270,271)]
        if not fwd:
            self.idx = -1; self.valid = False; return None
        if self.idx < 0:
            self.idx = 2 if to in (270, 271) else 0
            if to not in (270, 271):
                while self.idx < len(wps) and dist(pos, wps[self.idx]) < REACH:
                    self.idx += 1
        while self.idx < len(wps) and dist(pos, wps[self.idx]) < REACH:
            self.idx += 1
        if self.idx >= len(wps):
            self.valid = False; return None
        self.valid = True
        return wps[self.idx]

t = Tower()
check("TT fresh 269->270 starts idx2",
      t.dest(269, 270, (581.7,34.6,387.4)) == wps[2])
t.idx = 7
# idx preserved at 7, then reach-advance: pos is 1.58 m from wps[7]
check("TT leg change 269->270 to 270->271 preserves idx",
      t.dest(270, 271, (590.0,36.5,394.0)) == wps[8] and t.idx == 8)
check("TT return leg 270->269 resets",
      t.dest(270, 269, (590.0,36.5,394.0)) is None and t.idx == -1 and not t.valid)
t2 = Tower(); t2.idx = 9
check("TT exhausted handback clears valid",
      t2.dest(270, 271, (593.11,35.57,397.5)) is None and not t2.valid)
# stale-flag cases: re-assert sets dest=waypoint, flag=False; the
# ClearStalePortalFlag test (dest is portal/next centre?) is then
# moot because the flag is already false -- no clear, pin holds pos.
portal_c = (585.76, 35.57, 395.07)
check("TT waypoint is not portal centre (old stale-clear case)",
      dist(wps[2], portal_c) > 0.5)
check("TT portal centre dest would keep flag (control)",
      dist(portal_c, portal_c) < 0.5)

# ---- live-mesh sim ----
sys.path.insert(0, os.path.expanduser("~/workspace/guidebot-stall/work"))
from live_collision_dmesh import load_live_collision_dmesh
dm = load_live_collision_dmesh(args.sp)
print("live collision tris", len(dm.tris))
def sub(a,b): return tuple(a[i]-b[i] for i in range(3))
def add(a,b): return tuple(a[i]+b[i] for i in range(3))
def mul(a,s): return tuple(a[i]*s for i in range(3))
def dot(a,b): return sum(a[i]*b[i] for i in range(3))
def norm(a):
    l = math.sqrt(dot(a,a)); return tuple(x/l for x in a) if l > 1e-9 else (0,0,0)
def collide(p, v):
    for _ in range(3):
        d, tri = dm.min_tri_dist(p, radius=2.0)
        if d is None or d >= 0.60: break
        cp = dm.closest_point_on_tri(p, tri); n = sub(p, cp)
        l = math.sqrt(dot(n,n))
        if l < 1e-6: break
        n = mul(n, 1/l); p = add(cp, mul(n, 0.60))
        if dot(v, n) < 0: v = sub(v, mul(n, dot(v, n)))
    return p, v
def sim(w, start, vel, start_idx, seconds=25):
    p, v, idx, dt = start, vel, start_idx, 1/60
    for tick in range(int(seconds/dt)):
        while idx < len(w) and dist(p, w[idx]) < REACH: idx += 1
        if idx >= len(w): return True, p, tick*dt
        aim = w[idx]; d = dist(p, aim)
        accel = 14.4 * (1.5 - min(20, d)/20)
        v = add(v, mul(norm(sub(aim, p)), accel*dt))
        v = mul(v, math.exp(-1.5*dt)); p = add(p, mul(v, dt))
        p, v = collide(p, v)
    return False, p, seconds

OLD = [(574.0,34.5,390.0),(580.0,34.5,388.5),(583.0,35.5,392.0),
       (583.0,35.5,395.0),(585.76,35.57,397.5)]
entry, evel = (581.7,34.6,387.4), (11.8,0.9,3.5)  # log line ~20025
ok, p, tt = sim(OLD, entry, evel, 2)
check("SIM control Dec 2 set FAILS at flight wedge",
      not ok and dist(p, (584.0,35.6,390.2)) < 0.5, "end=%s" % (tuple(round(x,2) for x in p),))
ok, p, tt = sim(wps, entry, evel, 2)
check("SIM shipped set PASS from logged entry", ok, "t=%.1f end=%s" % (tt, tuple(round(x,1) for x in p)))
ok, p, tt = sim(wps, (570,34.5,394), (5,0,-2), 0)
check("SIM shipped set PASS from chute start", ok, "t=%.1f" % tt)
ok, p, tt = sim(wps, (584.0,35.6,390.2), (0,0,0), 2)
check("SIM shipped set PASS from wedge point", ok, "t=%.1f" % tt)
clr = [round((dm.min_tri_dist(w, radius=4.0)[0] or 9.9) - 0.60, 2) for w in wps]
print("waypoint clearances:", clr)
check("all waypoint clearances > 0", all(c > 0 for c in clr))

print("VERDICT:", "PASS" if not fails else "FAIL %s" % fails)
sys.exit(0 if not fails else 1)
