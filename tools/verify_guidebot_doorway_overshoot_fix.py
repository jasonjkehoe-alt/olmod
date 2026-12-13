#!/usr/bin/env python3
"""Verifier for GuideBot doorway/ridge overshoot fix (Dec 13, 2026).

Flight Dec 13: bot crossed the table doorway leg at |v|~17.8, Case E
exit-aligned aim latched the first table RIDGE leg (low aim across
the terrain slope), the latch blocked the prefix ridge climb
staging, bot entered the terrain cube low at speed, path re-created
to a downward portal aim through the terrain surface, pinned
|v|~0, no-progress push-through (also through the surface) failed,
teleport backstop fired twice (player far ahead). Napalm room clean.

Fix: (1) Case E defers to a crossings-table ridge leg (like an
active chute); the exit-align latch releases on a ridge leg in both
the movement prefix and HoldPortalLine. The preceding doorway leg
keeps the Dec 11 arbitration (latched exit-aligned aim wins there;
the baked crossing alone wedged). (2) The prefix-staged ridge climb
aim is re-asserted frame-final in the DoPathFollow postfix (tower
pattern), so HoldPortalLine low portal aims / terrain lift cannot
overwrite it and a segment flip back onto the first ridge leg
cannot re-latch the low aim. (3) Terrain pin back-off: stalled in a
terrain cube with a cast-blocked push-through aim, retreat to the
clearance-checked back-off instead of holding an aim through solid
terrain. TeleportForward untouched (block hash pinned).

Sections:
 1. Source checks (ridge statics/order/gates, latch release,
    re-assert order, terrain back-off gate, no L1 literal in new
    code, TeleportForward block hash == live).
 2. Truth tables (frame owner selection; terrain recovery owner).
 3. Live-mesh sims (sliding sphere, prior-verifier physics;
    independent measurement: segment/position/pin outcomes, not
    the fix's own sampling):
    a. Dec 13 replay from logged entry / in-ridge / teleport-
       restart states: live policy (exit-aligned aim owns the
       ridge leg, then downward pin aim) = failing control, pins
       at the flight pin point; fix policy (exit-aligned doorway
       leg, ridge climb sequence owns ridge legs) traverses,
       0 pin = 0 recoveries/teleports.
    b. Dec 11 wedge/entry regression: fix policy traverses;
       doorway-table-only control wedges (Dec 11 arbitration
       preserved, not regressed).
    c. Pin-state terrain back-off: control aim through terrain
       stays pinned; clearance-checked candidate (last clear
       position) is cast-clear and retreat moves the bot off.
 LIMIT: stock destination/index/path-recreate timing is modelled
 by leg policy, not reproduced tick-for-tick; the sim measures aim
 arbitration + momentum on real geometry. Flight verdict is Jason's.
 Regressions run separately: verify_guidebot_napalm_glass_fix.py,
 verify_guidebot_corkscrew_east_thread.py,
 verify_guidebot_override_arbitration.py (its ridge truth-table row
 is superseded by this fix; source/sim checks still run),
 verify_guidebot_napalm_beeline.py.

Usage: python3 verify_guidebot_doorway_overshoot_fix.py [--cs P]
       [--sr P] [--sp P]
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
check("ridge statics present",
      all(s in src for s in ["s_ridgeLastDest", "s_ridgeLastDestValid",
                             "IsRidgeLeg", "ReassertRidgeDestination"]))
check("IsRidgeLeg reads table legs both directions",
      "leg.From == fromSeg && leg.To == toSeg" in src and
      "leg.From == toSeg && leg.To == fromSeg" in src)
check("Case E defers to ridge leg",
      "bool ridgeLeg = IsRidgeLeg(table, fromSeg, toSeg);" in src and
      "if (!chuteActive && !ridgeLeg)" in src)
check("latch releases on ridge leg (prefix + HoldPortalLine)",
      src.count("!IsRidgeLeg(table, fromSeg, toSeg)") >= 1 and
      "!IsRidgeLeg(GetTable(), fromSeg, toSeg)" in src)
check("prefix clears ridge valid before early returns",
      src.find("s_ridgeLastDestValid = false;") <
      src.find("// Release check (must run even indoors)"))
check("prefix ridge staging remembers aim",
      "s_ridgeLastDest = dest;" in src and
      "s_ridgeLastDestValid = true;" in src)
check("ClearRunState clears ridge valid",
      src.count("s_ridgeLastDestValid = false;") >= 2)
# Postfix order: autopilot > bnode > tower > ridge > HoldPortalLine
i_ap = src.rfind("ReassertAutopilotDestination(__instance)")
i_bn = src.rfind("ReassertBNodeDestination(__instance)")
i_tw = src.rfind("ReassertTowerMazeDestination(__instance)")
i_rg = src.rfind("ReassertRidgeDestination(__instance)")
i_hp = src.rfind("HoldPortalLine(__instance)")
check("postfix order autopilot>bnode>tower>ridge>HoldPortalLine",
      0 < i_ap < i_bn < i_tw < i_rg < i_hp,
      "ap=%d bn=%d tw=%d rg=%d hp=%d" % (i_ap, i_bn, i_tw, i_rg, i_hp))
check("ridge re-assert clears portal flag",
      "SetDestination(bot, s_ridgeLastDest, \"ridge\");" in src)
check("terrain pin back-off gate (terrain + cast-blocked)",
      "IsTerrainCube(cur) &&" in src and
      "!IsSphereCastClear(botPos, target, kBotRadius)" in src and
      "no-progress recovery back-off (terrain pin)" in src and
      "cast-blocked -- backing off to" in src)
check("terrain back-off uses clearance-checked candidates",
      src.count("TryClearanceCheckedBackoff(") >= 4)  # def + 3 sites
check("exit-align latch still sets once (Dec 11 preserved)",
      src.count("s_exitAlignLatchValid = true;") == 1)
check("beeline latch intact (Dec 12 preserved)",
      "s_beelineLatchValid" in src and
      src.count("s_beelineLatchValid = true;") == 1)
# TeleportForward block byte-identical to live (hash measured on
# live cc2fd0b source, same pin as the Dec 12 verifier).
i_tp = sr.find("        static bool TeleportForward")
tp_hash = hashlib.sha256(sr[i_tp:].encode()).hexdigest() if i_tp >= 0 else ""
check("TeleportForward block unchanged vs live",
      tp_hash == "ebc6bf335a7432f134c37c2805ea688ae56cee7ba6f5679fdf8bfbab069b0982",
      tp_hash[:16])
check("TeleportForward mentions unchanged",
      src.count("TeleportForward") == 1 and sr.count("TeleportForward") == 2)
# No L1 literal in new code blocks.
new_blocks = ""
for a, b in [("// Ridge ownership (Dec 13, doorway overshoot)",
              "// Clearance-checked wedge back-off"),
             ("// True when the traversing leg is a crossings-table ridge",
              "// Seg-8 chute"),
             ("// Terrain pin back-off (Dec 13",
              "// Recovery hold (Dec 7)"),
             ("// Ridge ownership (Dec 13): while the prefix staged",
              "// Portal-crossing fix (Nov 22)")]:
    i = src.find(a); j = src.find(b, i) if i >= 0 else -1
    if 0 <= i < j:
        new_blocks += src[i:j]
check("new code blocks found", len(new_blocks) > 4000, str(len(new_blocks)))
check("no L1 segment literal in new code",
      not re.search(r"\b(42|43|804|807|808|1468|1469|1470)\b", new_blocks))

# ---- 2. truth tables ----
def frame_owner(leg_kind, case_e_misaligned, latch_match, chute=False,
                tower=False, autopilot=False):
    # Mirror of patched prefix+postfix owner selection.
    if autopilot:
        return "autopilot"
    if tower:
        return "tower"
    if leg_kind == "ridge":
        return "ridge"          # Case E defers; re-assert frame-final
    if latch_match:
        return "exit-aligned-latch"
    if chute:
        return "chute"          # Case E defers to chute
    if case_e_misaligned:
        return "exit-aligned-latch"   # sets latch (doorway/plain leg)
    return leg_kind or "stock"
tt = [
    # leg, misaligned, latch, chute, tower, ap -> owner
    ("doorway", True, False, False, False, False, "exit-aligned-latch"),
    ("doorway", False, True, False, False, False, "exit-aligned-latch"),
    ("doorway", False, False, False, False, False, "doorway"),
    ("ridge", True, False, False, False, False, "ridge"),
    ("ridge", True, True, False, False, False, "ridge"),
    ("ridge", False, False, False, False, False, "ridge"),
    ("chute-leg", True, False, True, False, False, "chute"),
    (None, True, False, False, True, False, "tower"),
    ("ridge", True, False, False, False, True, "autopilot"),
    (None, True, False, False, False, False, "exit-aligned-latch"),
    (None, False, False, False, False, False, "stock"),
]
for i, c in enumerate(tt):
    got = frame_owner(*c[:6])
    check("TT owner case %d -> %s" % (i, c[6]), got == c[6], got)

def terrain_owner(in_terrain, cast_clear, have_backoff):
    if in_terrain and not cast_clear:
        return "back-off" if have_backoff else "hold-chain-backstop"
    return "hold-chain"
for name, got, exp in [
        ("terrain blocked + candidate",
         terrain_owner(True, False, True), "back-off"),
        ("terrain blocked, no candidate",
         terrain_owner(True, False, False), "hold-chain-backstop"),
        ("terrain clear aim", terrain_owner(True, True, True), "hold-chain"),
        ("indoor blocked aim", terrain_owner(False, False, True),
         "hold-chain")]:
    check("TT terrain " + name, got == exp, got)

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

def sub(a, b): return tuple(a[i] - b[i] for i in range(3))
def add(a, b): return tuple(a[i] + b[i] for i in range(3))
def mul(a, s): return tuple(a[i] * s for i in range(3))
def dot(a, b): return sum(a[i] * b[i] for i in range(3))
def norm(a):
    l = math.sqrt(dot(a, a))
    return tuple(x / l for x in a) if l > 1e-9 else (0, 0, 0)

def collide(p, v):
    for _ in range(3):
        d, tri = dm.min_tri_dist(p, radius=2.0)
        if d is None or d >= 0.60:
            break
        cp = dm.closest_point_on_tri(p, tri); n = sub(p, cp)
        l = math.sqrt(dot(n, n))
        if l < 1e-6:
            break
        n = mul(n, 1 / l); p = add(cp, mul(n, 0.60))
        if dot(v, n) < 0:
            v = sub(v, mul(n, dot(v, n)))
    return p, v

def clear(a, b, r=0.60, skip=0.0):
    d = math.dist(a, b); steps = max(2, int(d / 0.25))
    for k in range(steps + 1):
        if skip and k / steps * d < skip:
            continue
        p = tuple(a[i] + (b[i] - a[i]) * k / steps for i in range(3))
        dd, _ = dm.min_tri_dist(p, radius=2.0)
        if dd is not None and dd < r:
            return False
    return True

def endpoint_clear(pt, r=0.60):
    d, _ = dm.min_tri_dist(pt, radius=2.0)
    return d is None or d >= r

# Logged flight states / aims (Dec 13 log + crossings table).
EXIT_DOOR = (584.5, 47.1, 453.5)     # exit-aligned doorway-leg aim
EXIT_RIDGE = (590.7, 46.5, 457.9)    # exit-aligned ridge-leg aim (low)
PIN_AIM = (593.1, 38.5, 456.0)       # downward portal aim at pin
PUSH_AIM = (600.0, 38.5, 456.0)      # no-progress push-through at pin
PIN = (594.0, 44.3, 457.3)
RIDGE = [(604.69, 50.0, 456.0), (605.91, 50.0, 461.19),
         (622.32, 50.0, 461.32)]
CROSS = (582.96, 46.36, 442.20); APPR = (579.0, 46.36, 444.0)

cand_segs = [i for i in range(len(segs))
             if math.dist(CENTRE[i], (600, 47, 456)) < 45]
def seg_of(p):
    best, bv = -1, 1e18
    for i in cand_segs:
        mn, mx = MIN[i], MAX[i]
        if mn[0] <= p[0] <= mx[0] and mn[1] <= p[1] <= mx[1] \
                and mn[2] <= p[2] <= mx[2]:
            vol = (mx[0] - mn[0]) * (mx[1] - mn[1]) * (mx[2] - mn[2])
            if vol < bv:
                bv, best = vol, i
    return best

def ridge_dest(p):
    dirv = norm((RIDGE[-1][0] - RIDGE[0][0], 0, RIDGE[-1][2] - RIDGE[0][2]))
    for wp in RIDGE:
        if math.dist(p, wp) < 2.0 or dot(sub(p, wp), dirv) > 0:
            continue
        if dot(sub(wp, p), dirv) <= 0:
            d = add(p, mul(dirv, 8))
            return (d[0], 50.0, d[2])
        return wp
    return None

def sim(policy, start, vel, seconds=25):
    p, v, dt = start, vel, 1 / 60
    pin = 0.0; maxpin = 0.0; visited = []; owners = {}
    for tick in range(int(seconds / dt)):
        cur = seg_of(p)
        if not visited or visited[-1] != cur:
            visited.append(cur)
        if p[0] > 626 and p[2] > 463:
            return dict(ok=True, t=tick * dt, maxpin=maxpin,
                        visited=visited, end=p, owners=owners)
        if policy == "live":
            if cur in (809, 42, -1) and p[0] < 583:
                dest, owner = EXIT_DOOR, "exit-doorway"
            elif cur == 807 or (p[0] < 589.24 and p[2] > 442):
                dest, owner = EXIT_RIDGE, "exit-ridge"
            elif cur in (808, 43, 804, 1470):
                dest, owner = (ridge_dest(p) or CENTRE[41]), "ridge"
            elif cur == 1469:
                dest, owner = PIN_AIM, "pin-aim-down"
            else:
                dest, owner = (ridge_dest(p) or CENTRE[41]), "ridge"
        elif policy == "fix":
            if cur in (809, 42, -1) and p[0] < 583:
                dest, owner = EXIT_DOOR, "exit-doorway"
            else:
                dest, owner = (ridge_dest(p) or CENTRE[41]), "ridge"
        elif policy == "table-only":
            if p[0] < 582.96:
                dest, owner = (CROSS if p[2] > 443 else APPR), "doorway"
            else:
                dest, owner = (ridge_dest(p) or CENTRE[41]), "ridge"
        owners[owner] = owners.get(owner, 0) + 1
        d = math.dist(p, dest)
        if math.sqrt(dot(v, v)) < 0.5 and d > 1.0:
            pin += dt; maxpin = max(maxpin, pin)
        else:
            pin = 0.0
        accel = 14.4 * (1.5 - min(20, d) / 20)
        v = add(v, mul(norm(sub(dest, p)), accel * dt))
        v = mul(v, math.exp(-1.5 * dt))
        p = add(p, mul(v, dt)); p, v = collide(p, v)
    return dict(ok=False, t=seconds, maxpin=maxpin, visited=visited,
                end=p, owners=owners)

# Geometry anchors (independent measurement).
check("GEO pin push-through cast-blocked",
      not clear(PIN, PUSH_AIM, skip=0.75))
check("GEO pin downward aim cast-blocked",
      not clear(PIN, PIN_AIM, skip=0.75))
check("GEO ridge waypoint endpoint clear",
      endpoint_clear(RIDGE[0]) and endpoint_clear(RIDGE[1]))

starts = [
    ("dec13-entry", (581.4, 49.4, 433.5), (-0.9, -0.4, 17.8)),
    ("dec13-in807", (583.0, 47.8, 451.2), (4.4, -2.8, 18.2)),
    ("dec13-in808", (590.2, 47.4, 457.9), (16.2, -5.4, 1.7)),
    ("teleport1-restart", (582.0, 49.1, 435.8), (0, 0, 0)),
]
for name, s, v in starts:
    ctl = sim("live", s, v)
    print(name, "control:", ctl["ok"], "maxpin=%.1f" % ctl["maxpin"],
          "end", tuple(round(x, 1) for x in ctl["end"]), ctl["visited"][:8])
    check("SIM %s live control pins (failing control)" % name,
          not ctl["ok"] and ctl["maxpin"] > 3.0 and
          math.dist(ctl["end"], PIN) < 1.5,
          "maxpin=%.1f end=%s" % (ctl["maxpin"],
                                  tuple(round(x, 1) for x in ctl["end"])))
    fix = sim("fix", s, v)
    print(name, "fix:", fix["ok"], "t=%.1f" % fix["t"],
          "maxpin=%.2f" % fix["maxpin"], fix["visited"][:8], fix["owners"])
    check("SIM %s fix traverses, 0 recoveries" % name,
          fix["ok"] and fix["maxpin"] < 1.0,
          "t=%.1f maxpin=%.2f" % (fix["t"], fix["maxpin"]))

# Dec 11 regression: wedge/entry, fix traverses; table-only wedges.
for name, s, v in [("wedge-dec11", (581.6, 48.2, 442.8), (0, 0, 0)),
                   ("entry-dec11", (580.0, 49.4, 438.3), (0, 0, 8))]:
    fix = sim("fix", s, v)
    check("SIM %s fix traverses (Dec 11 preserved)" % name,
          fix["ok"] and fix["maxpin"] < 1.0,
          "t=%.1f maxpin=%.2f" % (fix["t"], fix["maxpin"]))
    tab = sim("table-only", s, v)
    check("SIM %s doorway-table-only wedges (control)" % name,
          not tab["ok"] and math.dist(tab["end"], (581.6, 48.2, 443.0)) < 1.0,
          "end=%s" % (tuple(round(x, 1) for x in tab["end"]),))

# Pin-state terrain back-off.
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

# Recent ring along the logged approach (newest first, 1 m samples
# approximated from logged positions in/before the slope).
recent = [(590.2, 47.4, 457.9), (589.4, 47.7, 457.7),
          (583.0, 47.8, 451.2)]
cand, kind = backoff_candidate(PIN, CENTRE[1469],
                               [CENTRE[808], CENTRE[807]], recent)
print("pin back-off candidate:", cand, kind)
check("SIM pin terrain back-off candidate clear",
      cand is not None and kind == "last clear position" and
      math.dist(PIN, cand) >= 1.5)

def steer(dest, start, seconds=4):
    p, v, dt = start, (0, 0, 0), 1 / 60
    for tick in range(int(seconds / dt)):
        d = math.dist(p, dest)
        accel = 14.4 * (1.5 - min(20, d) / 20)
        v = add(v, mul(norm(sub(dest, p)), accel * dt))
        v = mul(v, math.exp(-1.5 * dt))
        p = add(p, mul(v, dt)); p, v = collide(p, v)
    return p

end_ctl = steer(PUSH_AIM, PIN)
# Sliding-sphere model has no contact friction, so the control
# slides low along the slope instead of holding the exact flight
# pin point; the measured failure is it never reaches the aim and
# stays low in the terrain (flight: held at the pin, |v|~0).
check("SIM control pin aim unreachable, stays low in terrain",
      math.dist(end_ctl, PUSH_AIM) > 3.0 and end_ctl[1] < 46.0,
      "end=%s dist=%.1f" % (tuple(round(x, 1) for x in end_ctl),
                            math.dist(end_ctl, PUSH_AIM)))
end_fix = steer(cand, PIN) if cand else PIN
check("SIM fix retreat moves bot off pin",
      math.dist(end_fix, PIN) > 1.5 and math.dist(end_fix, cand) < 1.5,
      "end=%s" % (tuple(round(x, 1) for x in end_fix),))

print("VERDICT:", "PASS" if not fails else "FAIL %s" % fails)
sys.exit(0 if not fails else 1)
