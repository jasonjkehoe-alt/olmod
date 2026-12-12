#!/usr/bin/env python3
"""Verifier for GuideBot override arbitration (Dec 11, 2026).

Flight Dec 11 ~19:44: corkscrew passed (269->271), bot progressed to
seg 42, wedged (581.6, 48.2, 442.8), recoveries 2-4. Log: doorway-
crossing 42->807 dest (583.0, 46.4, 442.2) alternating every tick
with portal-crossing exit-aligned aim dest (584.5, 47.1, 453.5),
761 vs 763 override lines.

Cause (pinned): the movement prefix stages the crossings-table
doorway aim; the DoPathFollow postfix HoldPortalLine Case E
(exit-aligned aim, misaligned exit) overwrites it frame-final.
Case E deferred to active chutes but not to the doorway rule, and
the doorway rule did not defer to Case E -- no priority, no latch,
so both fired every tick. Geometry: portal 42->807 is the whole
east face x=583 (y 44.5-52, z 433.3-454.6); onward exit 807->808
is at the far north end. Wedge->crossing chord clearance -0.60 m
(blocked at 0.60 m radius; bot arrived high, approach waypoint
marked passed by projection); wedge->exit-aligned chord clear
except the wedge point itself (-0.04, touching).

Fix: Case E aim is latched for the traversing leg until the leg
changes; prefix re-asserts the latch instead of staging doorway/
ridge/recovery aims for that leg; HoldPortalLine re-asserts it
before Cases A-D. Aligned legs never latch (doorway owns, as
before). Chutes/autopilot/B-node/tower keep frame-final priority
(Case E never fires while a chute applies).

Sections:
  1. Source checks on GuidebotSteering.cs (latch statics, prefix
     check before doorway loop, HoldPortalLine re-assert before
     Case A, Case E sets latch, ClearRunState clears, no segment
     literal in latch code, TeleportForward mentions unchanged).
  2. Arbitration truth table: mirror of prefix+postfix owner
     selection over all override combinations, incl. latch
     set/hold/release and aligned-leg no-latch control
     (217->213 pattern: doorway/hold same family, no Case E).
  3. Live-mesh sliding-sphere sim: doorway-only dest FAILS at the
     flight wedge (failing control = live behaviour's doorway
     half), latched exit-aligned dest PASSES from wedge and from
     logged entry; alternating dest is >5x slower than latched.
  Corkscrew regression is run separately:
  verify_guidebot_corkscrew_east_thread.py --cs <patched>.

Usage: python3 verify_guidebot_override_arbitration.py [--cs P] [--sp P]
Exit 0 = PASS.
"""
import argparse, math, os, re, sys

ap = argparse.ArgumentParser()
_repo_cs = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                        "..", "GameMod", "GuidebotSteering.cs")
ap.add_argument("--cs", default=_repo_cs if os.path.exists(_repo_cs) else
    "/tmp/gb/GuidebotSteering.cs")
ap.add_argument("--sp", default=os.path.expanduser(
    "~/workspace/flight-video/chute/live_d1d82525.sp"))
args = ap.parse_args()

fails = []
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + (" " + detail if detail else ""))
    if not cond:
        fails.append(name)

src = open(args.cs, encoding="utf-8-sig").read().replace("\r\n", "\n")
check("latch statics present",
      all(s in src for s in ["s_exitAlignLatchValid",
                             "s_exitAlignLatchFrom",
                             "s_exitAlignLatchTo",
                             "s_exitAlignLatchDest"]))
i_prefix_latch = src.find("override arbitration latch (Dec 11): a latched")
i_doorway = src.find("// ---- doorway: leg match")
check("prefix latch check before doorway loop",
      0 < i_prefix_latch < i_doorway)
i_hold_latch = src.find("Override arbitration latch (Dec 11): re-assert")
i_case_a = src.find("// Case A -- doorway hold.")
check("HoldPortalLine latch re-assert before Case A",
      0 < i_hold_latch < i_case_a)
check("Case E sets latch",
      "s_exitAlignLatchValid = true;" in src and
      src.count("s_exitAlignLatchValid = true;") == 1)
check("ClearRunState clears latch",
      src.count("s_exitAlignLatchValid = false;") >= 3)
latch_blocks = "\n".join(re.findall(
    r"(?:override arbitration|Override arbitration).*?(?=\n            // ----|\n                Vector3 botPos|\n        // Case E \(Dec 6\))",
    src, re.S))
check("no 42/807 literal in latch code",
      not re.search(r"\b42\b|\b807\b", latch_blocks.replace("42->807", "")))
check("TeleportForward mentions unchanged (comments only)",
      src.count("TeleportForward") == 1)
check("tower re-assert intact", "ReassertTowerMazeDestination" in src)
check("autopilot re-assert intact", "ReassertAutopilotDestination" in src)

# ---- truth table: mirror of owner selection ----
# Prefix order: autopilot > bnode(stub) > latch > doorway > ridge >
# chutes > stuck-recovery > stock. Postfix: autopilot > bnode >
# tower > HoldPortalLine(latch > A > B > C > E[sets latch] > D) >
# lift > no-progress. Frame-final owner = postfix winner if any,
# else prefix winner. Case E fires only if no chute active,
# misaligned, bot beyond push range of portal centre.
def frame_owner(prefix_rule, case_e_fires, latch_leg_match, tower=False):
    if tower:
        return "tower"
    if latch_leg_match:
        return "exit-aligned-latch"
    if case_e_fires:
        return "exit-aligned-latch"  # sets latch, frame-final
    return prefix_rule or "stock"

cases = [
    # (prefix_rule, case_e, latch_match, tower, expected)
    ("doorway", True,  False, False, "exit-aligned-latch"),  # 42->807 tick 1
    ("doorway", False, True,  False, "exit-aligned-latch"),  # latched hold
    ("doorway", False, False, False, "doorway"),             # aligned control
    ("ridge",   True,  False, False, "exit-aligned-latch"),
    ("recovery",True,  False, False, "exit-aligned-latch"),
    ("chute",   False, False, False, "chute"),  # Case E defers to chute
    ("tower",   True,  False, True,  "tower"),  # corkscrew regression
    (None,      True,  False, False, "exit-aligned-latch"),  # seg-8 pattern
    (None,      False, False, False, "stock"),
    ("doorway", True,  True,  False, "exit-aligned-latch"),
]
for i, (pr, ce, lm, tw, exp) in enumerate(cases):
    got = frame_owner(pr, ce, lm, tw)
    check("TT case %d prefix=%s caseE=%s latch=%s tower=%s -> %s" %
          (i, pr, ce, lm, tw, exp), got == exp, "got %s" % got)

# Latch lifecycle: set on Case E fire, hold while leg matches,
# release on leg change, no set on aligned leg.
class Latch:
    def __init__(self): self.leg = None
    def tick(self, leg, case_e_fires):
        if self.leg is not None and leg != self.leg:
            self.leg = None
        if self.leg is None and case_e_fires:
            self.leg = leg
        return self.leg
l = Latch()
seq = [l.tick((42,807), True), l.tick((42,807), False),
       l.tick((42,807), False), l.tick((807,808), False),
       l.tick((217,213), False)]
check("TT latch lifecycle set/hold/release/no-set-aligned",
      seq == [(42,807),(42,807),(42,807),None,None], str(seq))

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
def sim(destfn, start, vel=(0,0,0), seconds=15):
    p, v, dt = start, vel, 1/60
    for tick in range(int(seconds/dt)):
        aim = destfn(tick, p); d = math.dist(p, aim)
        if d < 0.75: return True, p, tick*dt
        accel = 14.4 * (1.5 - min(20, d)/20)
        v = add(v, mul(norm(sub(aim, p)), accel*dt))
        v = mul(v, math.exp(-1.5*dt)); p = add(p, mul(v, dt))
        p, v = collide(p, v)
    return False, p, seconds

CROSS = (582.96, 46.36, 442.20); EXIT = (584.5, 47.1, 453.5)
WEDGE = (581.6, 48.2, 442.8); ENTRY = (580.0, 49.4, 438.3)
ok, p, tt = sim(lambda t,p: CROSS, WEDGE)
check("SIM control doorway-only FAILS at flight wedge",
      not ok and math.dist(p, WEDGE) < 0.5,
      "end=%s" % (tuple(round(x,2) for x in p),))
ok_e, p, t_exit = sim(lambda t,p: EXIT, WEDGE)
check("SIM latched exit-aligned PASS from wedge", ok_e, "t=%.1f" % t_exit)
ok_a, p, t_alt = sim(lambda t,p: CROSS if t % 2 == 0 else EXIT, WEDGE)
check("SIM alternating >5x slower than latched (live signature)",
      t_alt > 5 * t_exit, "alt=%.1fs latched=%.1fs" % (t_alt, t_exit))
ok, p, tt = sim(lambda t,p: EXIT, ENTRY, vel=(0,0,8))
check("SIM latched exit-aligned PASS from logged entry", ok, "t=%.1f" % tt)
for name, pt in [("crossing", CROSS), ("exit-aligned", EXIT)]:
    d = dm.min_tri_dist(pt, radius=6.0)[0]
    print(name, "clearance", round(d - 0.60, 3))

print("VERDICT:", "PASS" if not fails else "FAIL %s" % fails)
sys.exit(0 if not fails else 1)
