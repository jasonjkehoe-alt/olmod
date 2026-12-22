#!/usr/bin/env python3
"""Verifier: GuideBot routing stuck/oscillating outdoors/overlap
(Dec 22 2026 L3 campaign flight, log 130231_96200c76).

Independent check -- destination selection, BFS and motion are
reimplemented here from the converter intermediate + deployed
sidecar + logged positions, not shared with the C# under test.

Root causes proven from the log + geometry:
 1. Sidecar leg r53_n0_n1_rev 2530->4365 waypoint y=65.8 while
    the traversing segments span y 16.1-33.7: unreachable dest,
    bot pressed ceiling y~33.6, never crossed into 4365.
    Same shape r31_n0_n1_fwd 2219->4290 (wp y=69.2, segs
    y 45.2-55.4).
 2. Monotonic legs have reassert=false, so HoldPortalLine's
    far-centre clamp staged a competing low aim (136.4,24.9)
    against the leg aim in the postfix: dest/velocity flipped.
 3. Stock BFS starts at the position segment = terrain cube
    5234 (over indoor 2219); terrain neighbours all blocked, so
    5234->2223 no path both passes, while anchored 2219->2223
    exists (6 segs). Autopilot had deferred to indoor routing
    because the anchor reaches the goal: nobody owned the bot.
 4. Re-anchor log unthrottled (365 lines).

Fix audited in source: Y-clamp of selected leg dest into the
traversing leg Y range when bot inside / dest >1 m outside;
every matched leg frame-final re-assert; BFS terrain endpoints
anchored to indoor segment containing bot/player; re-anchor
log throttled. L1 hand legs: clamp is a no-op (sim below).

Bad control: --base-ref b3f5c06 MUST FAIL the source checks.
"""
import argparse, collections, json, math, subprocess, sys
from pathlib import Path

FAILS = []; CHECKS = [0]
def check(label, ok, detail=""):
    CHECKS[0] += 1
    print(("PASS " if ok else "FAIL ") + label +
          ((" -- " + detail) if detail else ""))
    if not ok: FAILS.append(label)

def load_intermediate(path):
    d = json.load(open(path)); raw = d["segments"]
    segs = ([raw.get(str(i), {"neighbors": [], "verts": []})
             for i in range(max(int(k) for k in raw) + 1)]
            if isinstance(raw, dict) else raw)
    return segs, d["verts"]

def is_terrain(segs, i):
    return segs[i].get("terrain_region") is not None

def bounds(segs, verts, i):
    pts = [verts[str(v)] for v in segs[i]["verts"]]
    return ([min(p[k] for p in pts) for k in "xyz"],
            [max(p[k] for p in pts) for k in "xyz"])

def bfs(segs, src, dst):
    prev = {src: None}; q = collections.deque([src])
    while q:
        u = q.popleft()
        for v in segs[u].get("neighbors", []):
            if v < 0 or v in prev: continue
            if v != dst and is_terrain(segs, v): continue
            if segs[v].get("pathfinding") == "None" and v != dst: continue
            prev[v] = u; q.append(v)
    if dst not in prev: return None
    p = [dst]
    while p[-1] != src: p.append(prev[p[-1]])
    return p[::-1]

def monotonic_dest(leg, bot):
    """Reimplementation of monotonic selection (horizontal chord)."""
    wps = leg["waypoints"]; reach = leg.get("reach_m") or 2.0
    dx = wps[-1][0] - wps[0][0]; dz = wps[-1][2] - wps[0][2]
    n = math.hypot(dx, dz)
    if n < 1e-6: return None
    dx, dz = dx / n, dz / n
    for wp in wps:
        if math.dist(bot, wp) < reach: continue
        along = (bot[0] - wp[0]) * dx + (bot[2] - wp[2]) * dz
        if along > 0: continue
        return list(wp)
    return None

def clamp_y(dest, lo, hi, bot_y):
    if bot_y < lo or bot_y > hi: return dest
    if lo - 1 <= dest[1] <= hi + 1: return dest
    d = list(dest); d[1] = (lo + hi) / 2
    return d

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--conv-output", default=r"D:\dec21-script2-conv-wt\output")
    ap.add_argument("--live-dir", default=r"C:\ProgramData\Revival\Overload")
    ap.add_argument("--base-ref", default=None)
    args = ap.parse_args()
    repo = Path(__file__).resolve().parent.parent
    if args.base_ref:
        steering = subprocess.check_output(
            ["git", "-C", str(repo), "show",
             "%s:GameMod/GuidebotSteering.cs" % args.base_ref], text=True)
    else:
        steering = (repo / "GameMod" / "GuidebotSteering.cs").read_text(
            encoding="utf-8", errors="replace")

    # ---- source audit ----
    check("leg dest Y-clamp present (bot-inside/dest-outside gate)",
          "ClampSidecarLegDestinationY" in steering and
          "bot outside leg volume: leg owns Y" in steering)
    check("every matched leg frame-final (no reassert=false arbitration gap)",
          "EVERY matched sidecar leg is" in steering and
          "if (sidecarLegReassert)" not in steering)
    check("BFS terrain endpoints anchored (start+end, Pass2 same)",
          "BFS start anchored" in steering and
          "s_bfsAnchoredStart" in steering and
          "pass2Start" in steering)
    check("re-anchor log throttled",
          '"guidebot-reanchor"' in steering)
    clamp_code = ""
    if "ClampSidecarLegDestinationY" in steering:
        clamp_code = "\n".join(
            ln for ln in steering.split("ClampSidecarLegDestinationY")[1]
            .split("Read-only probe")[0].splitlines()
            if not ln.strip().startswith("//"))
    check("no level/seg hardcodes in new code (comments excluded)",
          bool(clamp_code) and all(x not in clamp_code
              for x in ("2530", "4365", "5234", "2219")))

    out = Path(args.conv_output); live = Path(args.live_dir)
    segs3, verts3 = load_intermediate(
        out / "d3_sp_level03" / "d3_sp_level03_sp.overload")
    sc3 = json.loads((live / "d3_sp_level03-sidecar.json").read_text())
    legs = {l["name"]: l for l in sc3["guidebot_legs"]}

    # ---- case 1: r53 oscillation leg, logged bot pos ----
    leg = legs["r53_n0_n1_rev"]
    bot = (128.6, 33.5, 197.5)  # log L16238
    dest = monotonic_dest(leg, bot)
    mn1, mx1 = bounds(segs3, verts3, 2530)
    mn2, mx2 = bounds(segs3, verts3, 4365)
    lo, hi = min(mn1[1], mn2[1]), max(mx1[1], mx2[1])
    check("r53 selected dest is the unreachable wp y=65.8",
          dest is not None and abs(dest[1] - 65.8464) < 0.01,
          "dest=%s legY=%.1f-%.1f" % (dest, lo, hi))
    check("BAD CONTROL old dest >30 m above leg ceiling (unreachable)",
          dest[1] - hi > 30, "above=%.1f" % (dest[1] - hi))
    fixed = clamp_y(dest, lo, hi, bot[1])
    check("clamped dest inside leg Y range, XZ preserved",
          lo <= fixed[1] <= hi and fixed[0] == dest[0]
          and fixed[2] == dest[2], "fixed=%s" % fixed)
    # Motion sim: alternating dest (old arbitration) vs single
    # owner (new). Force toward dest, ceiling at hi-0.3, 0.05 s
    # steps, accel-limited velocity; enter 4365 = x>=134.9.
    def sim(alternate):
        pos = list(bot); vel = [0.0, 0.0, 0.0]
        clamp_dest = [136.4, 24.9, 198.5]
        flips = 0; last_sign = 0
        for step in range(400):
            d = clamp_dest if (alternate and step % 2) else (
                dest if alternate else fixed)
            sign = 1 if d[1] > pos[1] else -1
            if last_sign and sign != last_sign: flips += 1
            last_sign = sign
            for j in range(3):
                vel[j] += (d[j] - pos[j]) * 0.02
                vel[j] *= 0.92
            for j in range(3): pos[j] += vel[j] * 0.05 * 10
            pos[1] = min(pos[1], hi - 0.3)
            if pos[0] >= 134.9: return step, pos, flips
        return None, pos, flips
    old_step, old_pos, old_flips = sim(True)
    new_step, new_pos, new_flips = sim(False)
    check("motion sim: alternating dest flips Y-force sign repeatedly (log oscillation)",
          old_flips >= 10 and new_flips == 0,
          "old_flips=%d new_flips=%d" % (old_flips, new_flips))
    check("motion sim: single-owner clamped dest enters 4365 (index progresses)",
          new_step is not None, "step=%s end=%s" % (
              new_step, [round(x, 1) for x in new_pos]))

    # ---- case 2: r31 outdoor/overlap leg ----
    leg31 = legs["r31_n0_n1_fwd"]
    bot31 = (235.4, 54.5, 258.0)  # log dest line seg=2219
    dest31 = monotonic_dest(leg31, bot31)
    mn1, mx1 = bounds(segs3, verts3, 2219)
    mn2, mx2 = bounds(segs3, verts3, 4290)
    lo, hi = min(mn1[1], mn2[1]), max(mx1[1], mx2[1])
    fixed31 = clamp_y(dest31, lo, hi, bot31[1]) if dest31 else None
    check("r31 dest y=69.2 above leg ceiling, clamped inside",
          dest31 is not None and dest31[1] - hi > 10
          and lo <= fixed31[1] <= hi,
          "dest=%s fixed=%s legY=%.1f-%.1f" % (dest31, fixed31, lo, hi))

    # ---- case 3: BFS endpoint anchoring ----
    check("BAD CONTROL BFS 5234(terrain)->2223 no path (neighbours terrain)",
          bfs(segs3, 5234, 2223) is None and is_terrain(segs3, 5234))
    p = bfs(segs3, 2219, 2223)
    check("anchored BFS 2219->2223 exists, 0 terrain",
          p is not None and not any(is_terrain(segs3, x) for x in p),
          "path=%s" % p)
    check("BAD CONTROL BFS 4796(terrain)->3552 no path",
          bfs(segs3, 4796, 3552) is None and is_terrain(segs3, 4796))
    p = bfs(segs3, 2526, 3552)
    check("indoor BFS 2526->key exists via 2528/2530/4365, 0 terrain",
          p is not None and p[:4] == [2526, 2528, 2530, 4365]
          and not any(is_terrain(segs3, x) for x in p),
          "len=%s head=%s" % (len(p) if p else None, p[:4] if p else None))
    check("reload case 8145->8702 both terrain (honest no-path, autopilot owns)",
          is_terrain(segs3, 8145) and is_terrain(segs3, 8702)
          and bfs(segs3, 8145, 8702) is None)
    # Anchor containment: bot pos inside indoor 2219 AABB + terrain 5234
    for seg, want in ((2219, False), (5234, True)):
        mn, mx = bounds(segs3, verts3, seg)
        inside = all(mn[j] <= bot31[j] <= mx[j] for j in range(3))
        check("bot31 pos inside seg %d AABB (terrain=%s)" % (seg, want),
              inside and is_terrain(segs3, seg) == want)

    # ---- L1 control: hand legs clamp no-op + legs exact ----
    segs1, verts1 = load_intermediate(
        out / "d3_sp_level01" / "d3_sp_level01_sp.overload")
    sc1 = json.loads((live / "d3_sp_level01-sidecar.json").read_text())
    hand = sc1["guidebot_legs_hand"]
    check("L1 hand legs exact 4 (F6/hand preserved)",
          [l["name"] for l in hand] ==
          ["seg8_chute", "seg87_chute", "tower_maze", "descent"])
    changed = 0; sampled = 0
    for leg in hand:
        for wp in leg["waypoints"]:
            botpos = tuple(wp)
            d = monotonic_dest(leg, botpos) if leg["mode"] == "monotonic" else None
            if d is None: continue
            for a, b in leg["legs"]:
                if a >= len(segs1) or b >= len(segs1): continue
                if not segs1[a].get("verts") or not segs1[b].get("verts"): continue
                lo = min(bounds(segs1, verts1, a)[0][1],
                         bounds(segs1, verts1, b)[0][1])
                hi = max(bounds(segs1, verts1, a)[1][1],
                         bounds(segs1, verts1, b)[1][1])
                sampled += 1
                if clamp_y(d, lo, hi, botpos[1]) != d: changed += 1
    check("L1 hand-leg selected dests: Y-clamp no-op at waypoint positions",
          changed == 0, "sampled=%d changed=%d" % (sampled, changed))
    p = bfs(segs1, 889, 752)
    check("L1 goal0 seg889 -> key seg752 indoor, 0 terrain",
          p is not None and not any(is_terrain(segs1, x) for x in p),
          "len=%s" % (len(p) if p else None))

    print("verify_guidebot_routing_outdoor: %d checks, %d FAIL"
          % (CHECKS[0], len(FAILS)))
    if FAILS: print("FAILS: " + ", ".join(FAILS))
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
