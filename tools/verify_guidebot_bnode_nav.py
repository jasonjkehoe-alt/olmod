#!/usr/bin/env python3
"""Verifier: Dec 22 2026 GuideBot unified BNode nav.

Antigravity pinning report (verified on disk before implement):
multi-basin slots L3/L6/L8, no-clearance autopilot fallback,
single-ray wall repulsion corner pin, Global_path_length
early-returns killing rescue, sidecar.nav 11,749 BNodes.

This verifier does NOT grep-and-hope:
 A. All-15 sidecar census + multi-slot topology (independent
    graph reachability: each terrain slot reaches another slot
    only via indoor nodes).
 B. Closed-loop 50 Hz .sp collision sim (real deployed
    collision triangles, sphere r=0.60, drag 1.5, stock accel
    10 m/s^2 worst case) where PLAN / ADVANCE / AIM / REP /
    STALL decisions come from the shipped GameMod.dll core
    (GuidebotBnodeNavCore) via the harness exe. Scenarios:
    S1 L3 corner pin -> Security Key, S2 pin -> player in
    Sweitzer's Lab, S3 L2 staging exit -> perimeter turret.
    Route edges independently sphere-swept clear on the .sp.
 C. BAD CONTROL current build: live-era DLL dccbe5e8 lacks
    the core (harness NOCORE, must FAIL) and the legacy
    autopilot aim (single-closest-ray repulsion toward the
    cross-slot node 221:0, exact Dec 22 formula) stays PINNED
    in the same .sp sim for 30 s.
 D. Preservation: L1 canonical gate + F6 hand + reskin/wheel
    source needles present, absent/unchanged in bad root;
    hang-guard caps in core.
 E. Smoke gate shipped DLL on deployed L1/L2/L3 sidecars
    (L1 = control comparison vs bad DLL, known drift).

CollisionWorld adapted from tools/verify_outdoor_autopilot.py.
Usage: verify_guidebot_bnode_nav.py [olmod_root]
  --dll PATH --bad-dll PATH --bad-root PATH --skip-smoke
Exit 0 = all pass (bad controls failing counts pass).
ASCII only.
"""
import argparse, glob, hashlib, io, json, math, os, pathlib
import subprocess, sys, tempfile, time

ap = argparse.ArgumentParser()
ap.add_argument("root", nargs="?", default=r"D:\dec22-gbnav-olmod-wt")
ap.add_argument("--dll", default=None)
ap.add_argument("--bad-dll", default=(
    r"D:\level-history\2026-12-22-guidebot-bnode-nav-predeploy"
    r"\GameMod.dll.dccbe5e8.bak"))
ap.add_argument("--bad-root", default=r"D:\dec22-cartthief-olmod-wt")
ap.add_argument("--skip-smoke", action="store_true")
ap.add_argument("--skip-l2", action="store_true")
args = ap.parse_args()
root = pathlib.Path(args.root)
dll = args.dll or str(root / "GameMod" / "bin" / "Release" / "GameMod.dll")
sys.path.insert(0, str(root / "tools"))
sys.path.insert(0, r"D:\descent3-overload-converter\tools")
import inspect_sp_binary as isp

fails = []
passes = 0
def check(name, ok, detail=""):
    global passes
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if ok:
        passes += 1
    else:
        fails.append(name)

# ---------- vector / collision world ----------
def vsub(a, b): return (a[0]-b[0], a[1]-b[1], a[2]-b[2])
def vadd(a, b): return (a[0]+b[0], a[1]+b[1], a[2]+b[2])
def vscale(a, s): return (a[0]*s, a[1]*s, a[2]*s)
def vdot(a, b): return a[0]*b[0] + a[1]*b[1] + a[2]*b[2]
def vlen(a): return math.sqrt(vdot(a, a))
def vdist(a, b): return vlen(vsub(a, b))
def vnorm(a):
    l = vlen(a)
    return (0.0, 0.0, 0.0) if l < 1e-9 else (a[0]/l, a[1]/l, a[2]/l)

def closest_pt_on_triangle(p, a, b, c):
    ab = vsub(b, a); ac = vsub(c, a); apv = vsub(p, a)
    d1 = vdot(ab, apv); d2 = vdot(ac, apv)
    if d1 <= 0 and d2 <= 0: return a
    bp = vsub(p, b); d3 = vdot(ab, bp); d4 = vdot(ac, bp)
    if d3 >= 0 and d4 <= d3: return b
    vc = d1*d4 - d3*d2
    if vc <= 0 and d1 >= 0 and d3 <= 0:
        v = d1/(d1-d3); return vadd(a, vscale(ab, v))
    cp = vsub(p, c); d5 = vdot(ab, cp); d6 = vdot(ac, cp)
    if d6 >= 0 and d5 <= d6: return c
    vb = d5*d2 - d1*d6
    if vb <= 0 and d2 >= 0 and d6 <= 0:
        w = d2/(d2-d6); return vadd(a, vscale(ac, w))
    va = d3*d6 - d5*d4
    if va <= 0 and (d4-d3) >= 0 and (d5-d6) >= 0:
        w = (d4-d3)/((d4-d3)+(d5-d6))
        return vadd(b, vscale(vsub(c, b), w))
    denom = 1.0/(va+vb+vc); v = vb*denom; w = vc*denom
    return vadd(a, vadd(vscale(ab, v), vscale(ac, w)))

def ray_tri(orig, d, v0, v1, v2):
    e1 = vsub(v1, v0); e2 = vsub(v2, v0)
    h = (d[1]*e2[2]-d[2]*e2[1], d[2]*e2[0]-d[0]*e2[2],
         d[0]*e2[1]-d[1]*e2[0])
    a = vdot(e1, h)
    if abs(a) < 1e-8: return None
    f = 1.0/a; s = vsub(orig, v0)
    u = f*vdot(s, h)
    if u < -1e-6 or u > 1.0+1e-6: return None
    q = (s[1]*e1[2]-s[2]*e1[1], s[2]*e1[0]-s[0]*e1[2],
         s[0]*e1[1]-s[1]*e1[0])
    v = f*vdot(d, q)
    if v < -1e-6 or u+v > 1.0+1e-6: return None
    t = f*vdot(e2, q)
    return t if t >= 1e-5 else None

class CollisionWorld:
    def __init__(self, sp_path):
        parsed = isp.parse_sp_binary(pathlib.Path(sp_path))
        all_tris = isp.extract_all_triangles(parsed)
        self.tris = [t for t in all_tris if not t['is_render']]
        self.cell = 16.0
        self.grid = {}
        for t in self.tris:
            for gx in range(int(math.floor(t['min_x']/self.cell)),
                            int(math.floor(t['max_x']/self.cell))+1):
                for gy in range(int(math.floor(t['min_y']/self.cell)),
                                int(math.floor(t['max_y']/self.cell))+1):
                    for gz in range(int(math.floor(t['min_z']/self.cell)),
                                    int(math.floor(t['max_z']/self.cell))+1):
                        self.grid.setdefault((gx, gy, gz), []).append(t)
    def query_box(self, lo, hi):
        seen = set(); out = []
        for gx in range(int(math.floor(lo[0]/self.cell)),
                        int(math.floor(hi[0]/self.cell))+1):
            for gy in range(int(math.floor(lo[1]/self.cell)),
                            int(math.floor(hi[1]/self.cell))+1):
                for gz in range(int(math.floor(lo[2]/self.cell)),
                                int(math.floor(hi[2]/self.cell))+1):
                    for t in self.grid.get((gx, gy, gz), ()):
                        if id(t) in seen: continue
                        seen.add(id(t))
                        if t['max_x'] < lo[0] or t['min_x'] > hi[0]: continue
                        if t['max_y'] < lo[1] or t['min_y'] > hi[1]: continue
                        if t['max_z'] < lo[2] or t['min_z'] > hi[2]: continue
                        out.append(t)
        return out
    def sphere_sweep_clear(self, a, b, rad=0.55, step=0.45):
        dist = vdist(a, b)
        if dist < 1e-4: return True
        lo = tuple(min(a[i], b[i])-rad-0.1 for i in range(3))
        hi = tuple(max(a[i], b[i])+rad+0.1 for i in range(3))
        cands = self.query_box(lo, hi)
        n = max(1, int(math.ceil(dist/step)))
        for k in range(n+1):
            u = k/n
            p = tuple(a[i]+(b[i]-a[i])*u for i in range(3))
            for t in cands:
                if p[0] < t['min_x']-rad or p[0] > t['max_x']+rad: continue
                if p[1] < t['min_y']-rad or p[1] > t['max_y']+rad: continue
                if p[2] < t['min_z']-rad or p[2] > t['max_z']+rad: continue
                q = closest_pt_on_triangle(p, t['v0'], t['v1'], t['v2'])
                if vdist(p, q) < rad:
                    return False
        return True
    def raycast(self, orig, d, max_dist=1.6):
        end = vadd(orig, vscale(d, max_dist))
        lo = tuple(min(orig[i], end[i])-0.1 for i in range(3))
        hi = tuple(max(orig[i], end[i])+0.1 for i in range(3))
        best = None; best_n = None
        for t in self.query_box(lo, hi):
            tt = ray_tri(orig, d, t['v0'], t['v1'], t['v2'])
            if tt is not None and tt <= max_dist and \
                    (best is None or tt < best):
                best = tt
                n = t['geom_n']
                if vdot(n, d) > 0:
                    n = vscale(n, -1.0)
                best_n = vnorm(n)
        return best, best_n
    def resolve_sphere(self, pos, vel, rad=0.60):
        contacts = 0
        for _ in range(3):
            lo = tuple(pos[i]-rad-0.05 for i in range(3))
            hi = tuple(pos[i]+rad+0.05 for i in range(3))
            deepest = None
            for t in self.query_box(lo, hi):
                q = closest_pt_on_triangle(pos, t['v0'], t['v1'], t['v2'])
                d = vdist(pos, q)
                if d < rad:
                    pen = rad-d
                    if deepest is None or pen > deepest[0]:
                        n = vscale(vsub(pos, q), 1.0/d) if d > 1e-6 \
                            else t['geom_n']
                        deepest = (pen, n)
            if deepest is None:
                break
            pen, n = deepest
            contacts += 1
            pos = vadd(pos, vscale(n, pen+1e-4))
            vn = vdot(vel, n)
            if vn < 0:
                vel = vsub(vel, vscale(n, vn*1.05))
        return pos, vel, contacts

# ---------- sidecar graph ----------
GAME = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
def load_sidecar(level):
    with io.open(os.path.join(GAME, level + "-sidecar.json"),
                 encoding="utf-8") as f:
        return json.load(f)

def graph_arrays(sc):
    nav = sc["nav"]; slots = nav["slots"]
    keys = []
    for room in sorted(slots.keys(), key=lambda x: int(x)):
        for i in range(len(slots[room])):
            keys.append("%s:%d" % (room, i))
    keys.sort()
    idx = {k: i for i, k in enumerate(keys)}
    nodes = []; rooms = []
    for k in keys:
        room, i = k.split(":")
        nodes.append(tuple(slots[room][int(i)]["pos"]))
        rooms.append(int(room))
    ef = []; et = []
    for k in keys:
        room, i = k.split(":")
        for e in slots[room][int(i)].get("edges") or []:
            tk = "%d:%d" % (e["to_room"], e["to_index"])
            if tk in idx:
                ef.append(idx[k]); et.append(idx[tk])
    return keys, idx, nodes, rooms, ef, et

# ---------- A. census + topology ----------
total_nodes = 0
multi = {}
for i in range(1, 16):
    lvl = "d3_sp_level%02d" % i
    sc = load_sidecar(lvl)
    nav = sc["nav"]
    keys, idx, nodes, rooms, ef, et = graph_arrays(sc)
    total_nodes += len(keys)
    ts = nav.get("terrain_slots") or []
    inter = sum(1 for a, b in zip(ef, et)
                if rooms[a] in ts and rooms[b] in ts
                and rooms[a] != rooms[b])
    if len(ts) > 1:
        multi[lvl] = ts
        # each slot reaches another slot via graph (multi-hop)
        adj = {}
        for a, b in zip(ef, et):
            adj.setdefault(a, []).append(b)
        for slot in ts:
            seen = set(); stack = [j for j in range(len(keys))
                                   if rooms[j] == slot]
            seen.update(stack)
            while stack:
                u = stack.pop()
                for v in adj.get(u, []):
                    if v not in seen:
                        seen.add(v); stack.append(v)
            others = [s for s in ts if s != slot and
                      any(rooms[j] == s for j in seen)]
            check("%s slot %d reaches other slots via indoor" %
                  (lvl, slot), len(others) > 0, str(others))
    check("%s nav census" % lvl,
          len(keys) == nav["total_nodes"] and inter == 0,
          "nodes=%d edges=%d terrain=%s inter=%d" %
          (len(keys), len(ef), ts, inter))
check("total BNodes 11749", total_nodes == 11749, str(total_nodes))
check("multi-slot levels L3/L6/L8",
      sorted(multi.keys()) == ["d3_sp_level03", "d3_sp_level06",
                               "d3_sp_level08"], str(multi))

# ---------- harness ----------
csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
hsrc = root / "tools" / "verify_guidebot_bnode_nav_harness.cs"
tmp = tempfile.mkdtemp(prefix="gbnav_")
exe = os.path.join(tmp, "harness.exe")
r = subprocess.run([csc, "/nologo", "/out:" + exe, str(hsrc)],
                   capture_output=True, text=True)
check("harness compiles", r.returncode == 0,
      (r.stdout + r.stderr)[-200:])

bad_hash = hashlib.sha256(io.open(args.bad_dll, "rb").read()).hexdigest()
check("bad DLL is current-build dccbe5e8",
      bad_hash.startswith("dccbe5e8"), bad_hash[:16])
rb = subprocess.run([exe, args.bad_dll], capture_output=True, text=True)
check("BADCONTROL current DLL core absent (pinned build)",
      rb.returncode == 1 and "NOCORE" in rb.stdout,
      rb.stdout.strip()[:80])

proc = subprocess.Popen([exe, dll], stdin=subprocess.PIPE,
                        stdout=subprocess.PIPE, text=True, bufsize=1)
ready = proc.stdout.readline().strip()
check("new DLL core present", ready == "READY", ready)

def send(line):
    proc.stdin.write(line + "\n"); proc.stdin.flush()
    return proc.stdout.readline().strip()

def fmt(vals):
    return " ".join(repr(float(v)) for v in vals)
def bits(vals):
    return " ".join("1" if v else "0" for v in vals) or "0"

class Planner:
    def __init__(self, level, world):
        self.sc = load_sidecar(level)
        self.world = world
        (self.keys, self.idx, self.nodes, self.rooms,
         self.ef, self.et) = graph_arrays(self.sc)
        # bridges <2m inter-room, sweep-clear
        self.bf = []; self.bt = []; self.bc = []
        n = len(self.keys)
        for i in range(n):
            for j in range(i+1, n):
                if self.rooms[i] == self.rooms[j]:
                    continue
                if vdist(self.nodes[i], self.nodes[j]) <= 2.0:
                    self.bf.append(i); self.bt.append(j)
                    self.bc.append(world.sphere_sweep_clear(
                        self.nodes[i], self.nodes[j], rad=0.50))
        print("  %s bridges %d pairs %d clear" %
              (level, len(self.bf), sum(self.bc)))
    def clear_nearest(self, frm):
        order = sorted(range(len(self.keys)),
                       key=lambda i: vdist(frm, self.nodes[i]))[:32]
        clear = [False]*len(self.keys)
        for i in order:
            clear[i] = self.world.sphere_sweep_clear(
                frm, self.nodes[i], rad=0.55)
        return clear
    def plan(self, bot, target, blacklist=()):
        direct = self.world.sphere_sweep_clear(bot, target, rad=0.65)
        entry = self.clear_nearest(bot)
        goal = self.clear_nearest(target)
        m = len(self.ef)
        blf = [a for a, b in blacklist]
        blt = [b for a, b in blacklist]
        t0 = time.time()
        proc.stdin.write("PLAN %d %d %d %d %d\n" %
                         (len(self.keys), m, len(self.bf),
                          len(blf), 1 if direct else 0))
        lines = [
            fmt([c for p in self.nodes for c in p]),
            " ".join(str(x) for x in self.rooms),
            " ".join(str(x) for x in self.ef) or "0",
            " ".join(str(x) for x in self.et) or "0",
            fmt(list(bot) + list(target)),
            bits(entry), bits(goal),
            bits([False]*m), bits([False]*m),
            " ".join(str(x) for x in self.bf) or "0",
            " ".join(str(x) for x in self.bt) or "0",
            bits(self.bc),
            " ".join(str(x) for x in blf) or "0",
            " ".join(str(x) for x in blt) or "0",
        ]
        for ln in lines:
            proc.stdin.write(ln + "\n")
        proc.stdin.flush()
        resp = proc.stdout.readline().strip()
        plan_ms = (time.time()-t0)*1000.0
        if resp == "NOROUTE" or resp.startswith("ERR"):
            return None, plan_ms, resp
        parts = resp.split()
        assert parts[0] == "ROUTE", resp
        vals = [int(x) for x in parts[1:]]
        return (vals[0], vals[1:]), plan_ms, resp

DIRS14 = [(1,0,0),(-1,0,0),(0,1,0),(0,-1,0),(0,0,1),(0,0,-1)]
_d = 0.70710678
DIRS14 += [(_d,0,_d),(_d,0,-_d),(-_d,0,_d),(-_d,0,-_d),
           (_d,_d,0),(-_d,_d,0),(0,_d,_d),(0,_d,-_d)]

def wall_probes(world, pos):
    dists = []; normals = []
    for d in DIRS14:
        dist, n = world.raycast(pos, d, 1.6)
        if dist is None:
            dists.append(99.0); normals += [0, 0, 0]
        else:
            dists.append(dist); normals += list(n)
    return dists, normals

def simulate(planner, start, target, arrive_r, label,
             max_time=None):
    world = planner.world
    plan, plan_ms, resp = planner.plan(start, target)
    check(label + " plan exists", plan is not None, resp[:60])
    check(label + " plan <50ms core+ipc", plan_ms < 50.0,
          "%.1fms" % plan_ms)
    if plan is None:
        return False
    pass_no, node_idx = plan
    route = [planner.nodes[i] for i in node_idx] + [tuple(target)]
    route_rooms = [planner.rooms[i] for i in node_idx] + \
        [planner.rooms[node_idx[-1]] if node_idx else -1]
    route_len = vdist(start, route[0]) + sum(
        vdist(route[i], route[i+1]) for i in range(len(route)-1))
    print("  %s pass=%d wps=%d len=%.0fm first=%s" %
          (label, pass_no, len(route), route_len,
           planner.keys[node_idx[0]] if node_idx else "direct"))
    # independent route-edge clearance
    pts = [tuple(start)] + route
    blocked = 0
    for i in range(len(pts)-1):
        if not world.sphere_sweep_clear(pts[i], pts[i+1], rad=0.55):
            blocked += 1
    check(label + " route edges sweep-clear r0.55",
          blocked == 0, "%d/%d blocked" % (blocked, len(pts)-1))
    if max_time is None:
        max_time = route_len/4.0 + 30.0
    throat = [False] + [route_rooms[i] != route_rooms[i-1]
                        for i in range(1, len(route))]
    route_xyz = fmt([c for p in route for c in p])
    route_rooms_s = " ".join(str(x) for x in route_rooms)
    throat_s = bits(throat)
    pos = tuple(start); vel = (0.0, 0.0, 0.0)
    idx = 0; t = 0.0; dt = 0.02
    last_prog_pos = pos; last_prog_t = 0.0
    longest_stall = 0.0; replans = 0; blacklist = []
    contacts = 0; aim_ms_total = 0.0; aim_calls = 0
    arrived = False
    while t < max_time:
        if vdist(pos, target) <= arrive_r:
            arrived = True; break
        # advance + lookahead at 5 Hz (runtime: every tick)
        if int(round(t/dt)) % 5 == 0:
            look = []
            for j in range(1, 5):
                k = idx + j
                look.append(k < len(route) and
                            world.sphere_sweep_clear(
                                pos, route[k], rad=0.55))
            resp = send("ADVANCE %d %d %s %s %s %s %s" %
                        (len(route), idx, fmt(pos), route_xyz,
                         route_rooms_s, throat_s, bits(look)))
            idx = int(resp.split()[1])
        wp = route[idx]
        dists, normals = wall_probes(world, pos)
        stall_age = t - last_prog_t
        t0 = time.time()
        resp = send("AIM %s %s %s 20 %d %s %s %s" %
                    (fmt(pos), fmt(vel), fmt(wp),
                     1 if throat[idx] else 0, repr(stall_age),
                     fmt(dists), fmt(normals)))
        aim_ms_total += (time.time()-t0)*1000.0; aim_calls += 1
        dest = tuple(float(x) for x in resp.split()[1:4])
        aim_dir = vnorm(vsub(dest, pos))
        accel = 10.0  # stock worst case: player far, GO_TO_EXIT
        acc = vsub(vscale(aim_dir, accel), vscale(vel, 1.5))
        vel = vadd(vel, vscale(acc, dt))
        pos = vadd(pos, vscale(vel, dt))
        pos, vel, c = world.resolve_sphere(pos, vel)
        contacts += c
        if vdist(pos, last_prog_pos) > 1.0:
            longest_stall = max(longest_stall, t-last_prog_t)
            last_prog_pos = pos; last_prog_t = t; replans = 0
        elif t - last_prog_t > 2.5:
            resp = send("STALL %s %d" % (repr(t-last_prog_t), replans))
            decision = int(resp.split()[1])
            if decision == 1:
                if 0 < idx < len(node_idx):
                    blacklist.append((node_idx[idx-1], node_idx[idx]))
                    blacklist.append((node_idx[idx], node_idx[idx-1]))
                replans += 1
                plan2, _, _ = planner.plan(pos, target, blacklist)
                if plan2 is not None:
                    _, node_idx = plan2
                    route = [planner.nodes[i] for i in node_idx] + \
                        [tuple(target)]
                    route_rooms = [planner.rooms[i]
                                   for i in node_idx] + \
                        [planner.rooms[node_idx[-1]]
                         if node_idx else -1]
                    throat = [False] + [
                        route_rooms[i] != route_rooms[i-1]
                        for i in range(1, len(route))]
                    route_xyz = fmt([c for p in route for c in p])
                    route_rooms_s = " ".join(
                        str(x) for x in route_rooms)
                    throat_s = bits(throat)
                    idx = 0
                last_prog_pos = pos; last_prog_t = t
            elif decision == 2:
                print("  %s ESCALATED at t=%.1f pos=%s" %
                      (label, t, pos))
                break
        t += dt
    longest_stall = max(longest_stall, t-last_prog_t)
    print("  %s arrived=%s t=%.1fs end=%s dist=%.1f contacts=%d "
          "longest_stall=%.1fs aim_avg=%.2fms" %
          (label, arrived, t, tuple(round(x, 1) for x in pos),
           vdist(pos, target), contacts, longest_stall,
           aim_ms_total/max(1, aim_calls)))
    check(label + " ARRIVED", arrived,
          "t=%.1f budget=%.0f" % (t, max_time))
    check(label + " no 12s pin", longest_stall < 12.0,
          "longest=%.1fs" % longest_stall)
    return arrived

# ---------- B/C. L3 sim + legacy bad control ----------
t0 = time.time()
world3 = CollisionWorld(os.path.join(GAME, "d3_sp_level03.sp"))
print("  L3 collision tris %d parsed %.1fs" %
      (len(world3.tris), time.time()-t0))
check("L3 .sp collision tris ~190k", len(world3.tris) > 150000,
      str(len(world3.tris)))
planner3 = Planner("d3_sp_level03", world3)
pin = (449.7, 36.5, 666.3)
key_goal = [g for g in planner3.sc["goals"]
            if g.get("title") == "Get Security Key"][0]
key_pos = tuple(key_goal["items"][0]["pos"])
simulate(planner3, pin, key_pos, 4.5, "S1 pin->key")
simulate(planner3, pin, (441.0, -28.0, 688.0), 14.0,
         "S2 pin->player")

# corner repulsion unit: two walls +X (n=-X d=0.58), -Z (n=+Z d=0.58)
dists = [99.0]*14; normals = [0.0]*42
dists[0] = 0.58; normals[0:3] = [-1, 0, 0]
dists[5] = 0.58; normals[15:18] = [0, 0, 1]
resp = send("REP %s %s" % (fmt(dists), fmt(normals)))
rep = [float(x) for x in resp.split()[1:4]]
check("summed repulsion diagonal out of corner",
      rep[0] < -0.3 and rep[2] > 0.3, str(rep))
resp = send("STALL 3.0 3")
check("stall decision escalates after 3 replans",
      resp == "DECISION 2", resp)

# legacy bad-control sim: exact Dec 22 autopilot aim toward
# cross-slot node 221:0 with single-closest-ray repulsion.
legacy_target = planner3.nodes[planner3.idx["221:0"]]
pos = pin; vel = (0.0, 0.0, 0.0); dt = 0.02
start_pos = pos
for step in range(int(30.0/dt)):
    dir_wp = vnorm(vsub(legacy_target, pos))
    d_wp = vdist(pos, legacy_target)
    v_along = vdot(vel, dir_wp)
    v_perp = vsub(vel, vscale(dir_wp, v_along))
    v_des = vscale(dir_wp, min(13.33, max(5.0, d_wp*1.6)))
    steer = vsub(v_des, vadd(vscale(vel, 0.85), vscale(v_perp, 1.35)))
    aim = vnorm(steer) if vlen(steer) > 0.2 else dir_wp
    best = 1.6; best_dir = None
    for d in DIRS14[:6]:
        dist, n = world3.raycast(pos, d, 1.6)
        if dist is not None and dist < best:
            best = dist; best_dir = vscale(d, -1.0)
    if best_dir is not None and best < 1.3:
        w = (1.3-best)/1.3*1.2
        aim = vnorm(vadd(aim, vscale(best_dir, w)))
    acc = vsub(vscale(aim, 10.0), vscale(vel, 1.5))
    vel = vadd(vel, vscale(acc, dt))
    pos = vadd(pos, vscale(vel, dt))
    pos, vel, _ = world3.resolve_sphere(pos, vel)
print("  BADCONTROL legacy 30s end=%s disp=%.2fm |v|=%.3f" %
      (tuple(round(x, 1) for x in pos), vdist(pos, start_pos),
       vlen(vel)))
check("BADCONTROL legacy autopilot PINNED in .sp sim",
      vdist(pos, start_pos) < 2.5 and vlen(vel) < 0.5,
      "disp=%.2f" % vdist(pos, start_pos))

if not args.skip_l2:
    world2 = CollisionWorld(os.path.join(GAME, "d3_sp_level02.sp"))
    planner2 = Planner("d3_sp_level02", world2)
    turret = tuple(planner2.sc["goals"][0]["items"][0]["pos"])
    simulate(planner2, (617.8, 24.1, 493.3), turret, 4.5,
             "S3 L2 staging->turret")

send("QUIT")

# ---------- D. preservation / source ----------
def src(base, rel):
    p = pathlib.Path(base) / rel
    return p.read_text(errors="replace") if p.exists() else ""
NEEDLES = [
    ("GameMod/GuidebotBnodeNav.cs", "class GuidebotBnodeNavCore"),
    ("GameMod/GuidebotBnodeNav.cs", "SummedRepulsion"),
    ("GameMod/GuidebotBnodeNav.cs", "NO_ROUTE"),
    ("GameMod/GuidebotGoalRouter.cs", "forceUserCommand"),
    ("GameMod/GuidebotGoalRouter.cs", "RouteMode.BnodeNav"),
    ("GameMod/GuidebotSteering.cs", "GuidebotBnodeNav.TryDestination"),
    ("GameMod/GuidebotSteering.cs", "GuidebotBnodeNav.Reassert"),
    ("GameMod/GuidebotStuckReturn.cs", "IsReturningToPlayer"),
    ("GameMod/GuideBotCommands.cs", "ActivateCurrentGoal(bot, true)"),
]
for rel, needle in NEEDLES:
    check("src %s has %s" % (rel, needle[:36]),
          needle in src(root, rel))
check("BADCONTROL bad root lacks BnodeNav file",
      not (pathlib.Path(args.bad_root) / "GameMod" /
           "GuidebotBnodeNav.cs").exists())
# preserved subsystems: byte-identical reskin, wheel labels, F6
check("reskin untouched vs bad root",
      src(root, "GameMod/GuideBotReskin.cs") ==
      src(args.bad_root, "GameMod/GuideBotReskin.cs"))
check("L1 canonical gate preserved",
      'sc.GuidebotCrossings.Source == "canonical_txt"' in
      src(root, "GameMod/GuidebotGoalRouter.cs") and
      "HasLiveSecurityKeyItem()" in
      src(root, "GameMod/GuidebotGoalRouter.cs"))
check("F6 hand toggle preserved",
      "ToggleLegsAb" in src(root, "GameMod/GuideBotCommands.cs") and
      'sc.GuidebotLegsMode == "hand"' in
      src(root, "GameMod/GuidebotBnodeNav.cs"))
sc1 = load_sidecar("d3_sp_level01")
check("L1 sidecar canonical + 4 hand legs",
      (sc1.get("guidebot_crossings") or {}).get("source") ==
      "canonical_txt" and len(sc1.get("guidebot_legs") or []) >= 4,
      str((sc1.get("guidebot_crossings") or {}).get("source")))
def dll_has(path, s):
    return s.encode("utf-16le") in io.open(path, "rb").read()
for s in ["[GuidebotBnodeNav] PLAN", "force replan",
          "NO ROUTE - RE-COMMAND"]:
    check("new DLL string " + s, dll_has(dll, s))
    check("BADCONTROL bad DLL lacks " + s, not dll_has(args.bad_dll, s))

# ---------- E. smoke ----------
if not args.skip_smoke:
    for lvl in ("d3_sp_level01", "d3_sp_level02", "d3_sp_level03"):
        r = subprocess.run(
            [sys.executable, r"D:\live_sidecar_smoke_gate.py",
             "--level", lvl, "--dll", dll],
            capture_output=True, text=True)
        tail = (r.stdout.strip().splitlines() or [""])[-1]
        if lvl == "d3_sp_level01":
            rb2 = subprocess.run(
                [sys.executable, r"D:\live_sidecar_smoke_gate.py",
                 "--level", lvl, "--dll", args.bad_dll],
                capture_output=True, text=True)
            check("smoke %s new==bad control" % lvl,
                  tail in rb2.stdout, tail)
        else:
            check("smoke %s new DLL" % lvl, r.returncode == 0, tail)

print("PASSES %d FAILS %d" % (passes, len(fails)))
if fails:
    print("FAILED:", fails)
    sys.exit(1)
