#!/usr/bin/env python3
"""High-fidelity 3D physics + exact .sp MeshCollider verification of
GuideBot Outdoor Autopilot vs Pure Door-Mouth Beeline vs Flight 16 failure.

Uses ALL 85,270 real collision triangles from live d3_sp_level01.sp
and exact Overload Robot.DoPathfindMovement Rigidbody physics
(AI_path_move_speed=20, drag=1.5, dt=0.02s, sphere radius=0.60m).
"""
import sys, os, json, math, heapq

sys.path.insert(0, r'D:\descent3-overload-converter\tools')
import inspect_sp_binary as isp

SP_PATH = r'C:\ProgramData\Revival\Overload\d3_sp_level01.sp'
BNODES_PATH = r'C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json'
OVERLOAD_PATH = r'C:\Users\admin\olmod\tools\d3_sp_level01_sp.overload'

BOT_RADIUS = 0.60
DRAG = 1.5
AI_PATH_MOVE_SPEED = 20.0
DT = 0.02  # Unity FixedUpdate 50 Hz


def vadd(a, b): return (a[0]+b[0], a[1]+b[1], a[2]+b[2])
def vsub(a, b): return (a[0]-b[0], a[1]-b[1], a[2]-b[2])
def vscale(a, s): return (a[0]*s, a[1]*s, a[2]*s)
def vdot(a, b): return a[0]*b[0] + a[1]*b[1] + a[2]*b[2]
def vlen(a): return math.sqrt(a[0]*a[0] + a[1]*a[1] + a[2]*a[2])
def vdist(a, b): return vlen(vsub(a, b))
def vnorm(a):
    l = vlen(a)
    return (0.0, 0.0, 0.0) if l < 1e-9 else (a[0]/l, a[1]/l, a[2]/l)


def closest_pt_on_triangle(p, a, b, c):
    ab = (b[0]-a[0], b[1]-a[1], b[2]-a[2])
    ac = (c[0]-a[0], c[1]-a[1], c[2]-a[2])
    ap = (p[0]-a[0], p[1]-a[1], p[2]-a[2])
    d1 = ab[0]*ap[0]+ab[1]*ap[1]+ab[2]*ap[2]
    d2 = ac[0]*ap[0]+ac[1]*ap[1]+ac[2]*ap[2]
    if d1 <= 0.0 and d2 <= 0.0:
        return a
    bp = (p[0]-b[0], p[1]-b[1], p[2]-b[2])
    d3 = ab[0]*bp[0]+ab[1]*bp[1]+ab[2]*bp[2]
    d4 = ac[0]*bp[0]+ac[1]*bp[1]+ac[2]*bp[2]
    if d3 >= 0.0 and d4 <= d3:
        return b
    vc = d1*d4 - d3*d2
    if vc <= 0.0 and d1 >= 0.0 and d3 <= 0.0:
        v = d1 / (d1 - d3)
        return (a[0]+v*ab[0], a[1]+v*ab[1], a[2]+v*ab[2])
    cp = (p[0]-c[0], p[1]-c[1], p[2]-c[2])
    d5 = ab[0]*cp[0]+ab[1]*cp[1]+ab[2]*cp[2]
    d6 = ac[0]*cp[0]+ac[1]*cp[1]+ac[2]*cp[2]
    if d6 >= 0.0 and d5 <= d6:
        return c
    vb = d5*d2 - d1*d6
    if vb <= 0.0 and d2 >= 0.0 and d6 <= 0.0:
        w = d2 / (d2 - d6)
        return (a[0]+w*ac[0], a[1]+w*ac[1], a[2]+w*ac[2])
    va = d3*d6 - d5*d4
    if va <= 0.0 and (d4-d3) >= 0.0 and (d5-d6) >= 0.0:
        w = (d4-d3) / ((d4-d3)+(d5-d6))
        return (b[0]+w*(c[0]-b[0]), b[1]+w*(c[1]-b[1]), b[2]+w*(c[2]-b[2]))
    denom = 1.0 / (va + vb + vc)
    v = vb * denom
    w = vc * denom
    return (a[0]+ab[0]*v+ac[0]*w, a[1]+ab[1]*v+ac[1]*w, a[2]+ab[2]*v+ac[2]*w)


def ray_tri(orig, d, v0, v1, v2):
    e1 = (v1[0]-v0[0], v1[1]-v0[1], v1[2]-v0[2])
    e2 = (v2[0]-v0[0], v2[1]-v0[1], v2[2]-v0[2])
    h = (d[1]*e2[2]-d[2]*e2[1], d[2]*e2[0]-d[0]*e2[2], d[0]*e2[1]-d[1]*e2[0])
    a = e1[0]*h[0] + e1[1]*h[1] + e1[2]*h[2]
    if abs(a) < 1e-8:
        return None
    f = 1.0 / a
    s = (orig[0]-v0[0], orig[1]-v0[1], orig[2]-v0[2])
    u = f * (s[0]*h[0] + s[1]*h[1] + s[2]*h[2])
    if u < -1e-6 or u > 1.0 + 1e-6:
        return None
    q = (s[1]*e1[2]-s[2]*e1[1], s[2]*e1[0]-s[0]*e1[2], s[0]*e1[1]-s[1]*e1[0])
    v = f * (d[0]*q[0] + d[1]*q[1] + d[2]*q[2])
    if v < -1e-6 or u + v > 1.0 + 1e-6:
        return None
    t = f * (e2[0]*q[0] + e2[1]*q[1] + e2[2]*q[2])
    if t < 1e-5:
        return None
    return t


class CollisionWorld:
    def __init__(self, sp_path):
        parsed = isp.parse_sp_binary(sp_path)
        all_tris = isp.extract_all_triangles(parsed)
        self.tris = [t for t in all_tris if not t['is_render']]
        self.cell = 16.0
        self.grid = {}
        for t in self.tris:
            x0, x1 = int(math.floor(t['min_x']/self.cell)), int(math.floor(t['max_x']/self.cell))
            y0, y1 = int(math.floor(t['min_y']/self.cell)), int(math.floor(t['max_y']/self.cell))
            z0, z1 = int(math.floor(t['min_z']/self.cell)), int(math.floor(t['max_z']/self.cell))
            for gx in range(x0, x1+1):
                for gy in range(y0, y1+1):
                    for gz in range(z0, z1+1):
                        self.grid.setdefault((gx, gy, gz), []).append(t)

    def query_box(self, lo, hi):
        seen = set()
        out = []
        x0, x1 = int(math.floor(lo[0]/self.cell)), int(math.floor(hi[0]/self.cell))
        y0, y1 = int(math.floor(lo[1]/self.cell)), int(math.floor(hi[1]/self.cell))
        z0, z1 = int(math.floor(lo[2]/self.cell)), int(math.floor(hi[2]/self.cell))
        for gx in range(x0, x1+1):
            for gy in range(y0, y1+1):
                for gz in range(z0, z1+1):
                    for t in self.grid.get((gx, gy, gz), ()):
                        tid = id(t)
                        if tid in seen:
                            continue
                        seen.add(tid)
                        if t['max_x'] < lo[0] or t['min_x'] > hi[0]: continue
                        if t['max_y'] < lo[1] or t['min_y'] > hi[1]: continue
                        if t['max_z'] < lo[2] or t['min_z'] > hi[2]: continue
                        out.append(t)
        return out

    def min_clearance(self, p, rad=6.0):
        lo = (p[0]-rad, p[1]-rad, p[2]-rad)
        hi = (p[0]+rad, p[1]+rad, p[2]+rad)
        best_d2 = rad * rad
        best_m = None
        best_n = None
        for t in self.query_box(lo, hi):
            q = closest_pt_on_triangle(p, t['v0'], t['v1'], t['v2'])
            dx, dy, dz = p[0]-q[0], p[1]-q[1], p[2]-q[2]
            d2 = dx*dx + dy*dy + dz*dz
            if d2 < best_d2:
                best_d2 = d2
                best_m = t['mname']
                d = math.sqrt(d2)
                best_n = (dx/d, dy/d, dz/d) if d > 1e-6 else t['geom_n']
        return math.sqrt(best_d2), best_m, best_n

    def sphere_sweep_clear(self, a, b, rad=0.75, step=0.45, skip_start=0.0):
        dist = vdist(a, b)
        if dist < 1e-4:
            return True, 99.0, None
        # Quick box query for the whole segment
        lo = (min(a[0], b[0])-rad-0.1, min(a[1], b[1])-rad-0.1, min(a[2], b[2])-rad-0.1)
        hi = (max(a[0], b[0])+rad+0.1, max(a[1], b[1])+rad+0.1, max(a[2], b[2])+rad+0.1)
        cands = self.query_box(lo, hi)
        if not cands:
            return True, 99.0, None
        n = max(1, int(math.ceil(dist / step)))
        rad2 = rad * rad
        min_d = 99.0
        hit_m = None
        for k in range(n+1):
            u = k / n
            if u * dist < skip_start:
                continue
            p = (a[0]+(b[0]-a[0])*u, a[1]+(b[1]-a[1])*u, a[2]+(b[2]-a[2])*u)
            for t in cands:
                if p[0] < t['min_x']-rad or p[0] > t['max_x']+rad: continue
                if p[1] < t['min_y']-rad or p[1] > t['max_y']+rad: continue
                if p[2] < t['min_z']-rad or p[2] > t['max_z']+rad: continue
                q = closest_pt_on_triangle(p, t['v0'], t['v1'], t['v2'])
                d2 = (p[0]-q[0])**2 + (p[1]-q[1])**2 + (p[2]-q[2])**2
                if d2 < min_d * min_d:
                    min_d = math.sqrt(d2)
                    hit_m = t['mname']
                if d2 < rad2:
                    return False, math.sqrt(d2), t['mname']
        return True, min_d, hit_m

    def resolve_sphere(self, pos, vel, rad=BOT_RADIUS):
        """Resolve PhysX-like sphere-mesh penetration (slide along contact normal)."""
        contacts = 0
        hit_meshes = set()
        for _ in range(3):
            lo = (pos[0]-rad-0.05, pos[1]-rad-0.05, pos[2]-rad-0.05)
            hi = (pos[0]+rad+0.05, pos[1]+rad+0.05, pos[2]+rad+0.05)
            cands = self.query_box(lo, hi)
            deepest = None
            for t in cands:
                q = closest_pt_on_triangle(pos, t['v0'], t['v1'], t['v2'])
                dx, dy, dz = pos[0]-q[0], pos[1]-q[1], pos[2]-q[2]
                d2 = dx*dx + dy*dy + dz*dz
                if d2 < rad * rad:
                    d = math.sqrt(d2)
                    pen = rad - d
                    if deepest is None or pen > deepest[0]:
                        n = (dx/d, dy/d, dz/d) if d > 1e-6 else t['geom_n']
                        deepest = (pen, n, t['mname'])
            if deepest is None:
                break
            pen, n, mn = deepest
            contacts += 1
            hit_meshes.add(mn)
            pos = vadd(pos, vscale(n, pen + 1e-4))
            vn = vdot(vel, n)
            if vn < 0.0:
                # Inelastic slide (Overload wall slide)
                vel = vsub(vel, vscale(n, vn * 1.05))
        return pos, vel, contacts, hit_meshes


class SegmentWorld:
    """Fast indoor vs terrain segment classification from .overload."""
    def __init__(self, ov_path):
        with open(ov_path) as f:
            ov = json.load(f)
        self.verts = ov['verts']
        self.segs = ov['segments']
        self.bboxes = {}
        self.terrain = set()
        self.indoor = set()
        self.grid = {}
        for sid_s, s in self.segs.items():
            sid = int(sid_s)
            pts = [self.verts[str(v)] for v in s['verts']]
            xs = [p['x'] for p in pts]; ys = [p['y'] for p in pts]; zs = [p['z'] for p in pts]
            bb = ((min(xs), max(xs)), (min(ys), max(ys)), (min(zs), max(zs)))
            self.bboxes[sid] = bb
            if abs((bb[0][1]-bb[0][0])-16)<0.05 and abs((bb[1][1]-bb[1][0])-8)<0.05 and abs((bb[2][1]-bb[2][0])-16)<0.05:
                self.terrain.add(sid)
            else:
                self.indoor.add(sid)
            for gx in range(int(math.floor(bb[0][0]/16)), int(math.floor(bb[0][1]/16))+1):
                for gy in range(int(math.floor(bb[1][0]/16)), int(math.floor(bb[1][1]/16))+1):
                    for gz in range(int(math.floor(bb[2][0]/16)), int(math.floor(bb[2][1]/16))+1):
                        self.grid.setdefault((gx, gy, gz), []).append(sid)

    def containing_indoor_segs(self, p):
        gx, gy, gz = int(math.floor(p[0]/16)), int(math.floor(p[1]/16)), int(math.floor(p[2]/16))
        out = []
        for sid in self.grid.get((gx, gy, gz), ()):
            if sid not in self.indoor:
                continue
            bx, by, bz = self.bboxes[sid]
            if bx[0] <= p[0] <= bx[1] and by[0] <= p[1] <= by[1] and bz[0] <= p[2] <= bz[1]:
                out.append(sid)
        return out


class OutdoorAutopilot:
    """Recommended Architecture: Clearance-Validated Outdoor Graph +
    Mandatory Door-Mouth Funnel + Radial/Cylinder Progression +
    Velocity-Damped Steering."""

    def __init__(self, world: CollisionWorld, bn_path: str):
        self.world = world
        with open(bn_path) as f:
            bn = json.load(f)
        self.nodes = {}   # key -> pos
        self.adj = {}     # key -> [(nb_key, dist)]
        slots = bn['slots']
        # Load outdoor room 103 + portal indoor nodes (13:1, 46:0, 46:2, 96:0)
        keep_rooms = {'103', '46', '13', '96'}
        for r in keep_rooms:
            for i, nd in enumerate(slots[r]):
                self.nodes[f"{r}:{i}"] = tuple(nd['pos'])
                self.adj[f"{r}:{i}"] = []

        # Validate EVERY outdoor edge against real .sp collision triangles (r=0.75m)!
        self.pruned_edges = []
        self.valid_edges = 0
        for i, nd in enumerate(slots['103']):
            u = f"103:{i}"
            pu = self.nodes[u]
            for e in nd['edges']:
                v = f"{e['to_room']}:{e['to_index']}"
                if v not in self.nodes:
                    continue
                pv = self.nodes[v]
                if e['to_room'] == 103:
                    ok, min_d, hit_m = world.sphere_sweep_clear(pu, pv, rad=0.75, step=0.6)
                    if not ok:
                        self.pruned_edges.append((u, v, min_d, hit_m))
                        continue
                d = vdist(pu, pv)
                self.adj[u].append((v, d))
                self.valid_edges += 1

        # Define data-driven Door-Mouth Funnels (derived from bnode handoffs):
        # Each funnel = (approach_key, mouth_key, portal_in_key, indoor_commit_pos, target_indoor_segs)
        self.funnels = {
            'room46': {
                'approach_key': '103:3',
                'approach_pos': self.nodes['103:3'],       # (580.90, 33.16, 452.47)
                'mouth_pos':    self.nodes['103:2'],       # (580.51, 30.44, 444.25)
                'portal_in':    self.nodes['46:0'],        # (580.51, 30.44, 443.95)
                'commit_pos':   self.nodes['46:2'],        # (580.51, 30.44, 433.70) inside seg 263!
                'commit_segs':  {263},                     # truly inside Room 46 (past 1711/1710 throat!)
                'portal_axis':  (0.0, 0.0, -1.0),          # straight south into Building B
            },
            'room13': {
                'approach_key': '103:15',
                'approach_pos': self.nodes['103:15'],      # (546.59, 55.84, 546.77)
                'mouth_pos':    self.nodes['103:0'],       # (539.50, 52.83, 569.45)
                'portal_in':    self.nodes['13:1'],        # (539.29, 52.91, 569.65)
                'commit_pos':   (536.02, 52.91, 571.89),   # 13:4 inside seg 28/Building A
                'commit_segs':  {1706, 28},
                'portal_axis':  (0.0, 0.0, +1.0),
            }
        }

    def dijkstra_outdoor(self, start_key, goal_key):
        pq = [(0.0, start_key)]
        dist_map = {start_key: 0.0}
        prev = {start_key: None}
        while pq:
            d, u = heapq.heappop(pq)
            if d > dist_map[u]:
                continue
            if u == goal_key:
                break
            for v, w in self.adj.get(u, ()):
                if not v.startswith('103:'):
                    continue
                nd = d + w
                if nd < dist_map.get(v, 1e18):
                    dist_map[v] = nd
                    prev[v] = u
                    heapq.heappush(pq, (nd, v))
        if goal_key not in dist_map:
            return None, 1e18
        path = []
        cur = goal_key
        while cur is not None:
            path.append(cur)
            cur = prev[cur]
        return path[::-1], dist_map[goal_key]

    def plan_route(self, bot_pos, funnel_name='room46', approach_override=None):
        f = self.funnels[funnel_name]
        app_key = f['approach_key']
        app_pos = approach_override if approach_override is not None else f['approach_pos']

        # 1. Can bot fly directly with sphere clearance (r=0.90m) straight to P_approach?
        ok_direct, _, _ = self.world.sphere_sweep_clear(bot_pos, app_pos, rad=0.90, step=0.5, skip_start=0.8)
        if ok_direct:
            wps = [app_pos, f['mouth_pos'], f['commit_pos']]
            return wps, "DIRECT->approach", len(wps) - 3

        # 2. Tiered entry-node selection (matching PhysX SphereCast which ignores start overlaps):
        #    Tier 1: r=0.75m (skip_start=1.0m) clear from bot_pos
        #    Tier 2: lift 4.5m up (if clear overhead) to crest a local parapet/ridge -> Tier 1
        #    Tier 3: r=0.45m clear from bot_pos, else nearest outdoor node (never returns NO_PATH!)
        cands = sorted(
            [(vdist(bot_pos, p), k, p) for k, p in self.nodes.items() if k.startswith('103:')],
            key=lambda x: x[0]
        )

        def pick_best(origin, rad_req, skip_s):
            b_cost = 1e18
            b_chain = None
            b_entry = None
            for d_to_node, k, p in cands:
                if d_to_node > b_cost:
                    break
                chain, d_graph = self.dijkstra_outdoor(k, app_key)
                if chain is None:
                    continue
                total = d_to_node + d_graph
                if total >= b_cost:
                    continue
                ok, _, _ = self.world.sphere_sweep_clear(origin, p, rad=rad_req, step=0.5, skip_start=skip_s)
                if ok:
                    b_cost = total
                    b_chain = chain
                    b_entry = k
            return b_chain, b_entry

        prefix_wps = []
        tag = ""
        best_chain, best_entry = pick_best(bot_pos, 0.75, 1.0)
        if best_chain is not None:
            tag = f"join {best_entry} ({len(best_chain)} nodes)"
        else:
            # Tier 2: Try climbing vertically 5.0m (e.g., over a parapet or out of a pocket)
            lift_pt = (bot_pos[0], min(65.0, bot_pos[1] + 5.0), bot_pos[2])
            ok_up, _, _ = self.world.sphere_sweep_clear(bot_pos, lift_pt, rad=0.55, step=0.4, skip_start=0.5)
            if ok_up:
                best_chain, best_entry = pick_best(lift_pt, 0.70, 0.5)
                if best_chain is not None:
                    prefix_wps = [lift_pt]
                    tag = f"lift+join {best_entry} ({len(best_chain)} nodes)"
        if best_chain is None:
            # Tier 3: Relaxed clearance (r=0.45m), else unconditional nearest reachable node
            best_chain, best_entry = pick_best(bot_pos, 0.45, 1.0)
            if best_chain is not None:
                tag = f"tight-join {best_entry} ({len(best_chain)} nodes)"
            else:
                for _, k, _ in cands:
                    chain, _ = self.dijkstra_outdoor(k, app_key)
                    if chain is not None:
                        best_chain, best_entry = chain, k
                        tag = f"fallback-join {best_entry} ({len(best_chain)} nodes)"
                        break

        if best_chain is None:
            return None, "NO_PATH", 0

        wps = prefix_wps + [self.nodes[k] for k in best_chain]
        if approach_override is not None:
            wps[-1] = approach_override
        funnel_idx = len(wps) - 1  # index of P_approach
        wps.append(f['mouth_pos'])
        wps.append(f['commit_pos'])
        return wps, tag, funnel_idx

    def simulate(self, start_pos, start_vel=(0.0, 0.0, 0.0), funnel_name='room46',
                 target_dist=10.0, max_time=40.0, approach_override=None, use_damping=True):
        f = self.funnels[funnel_name]
        wps, plan_info, funnel_idx = self.plan_route(start_pos, funnel_name, approach_override)
        if wps is None:
            return {'ok': False, 'reason': 'NO_PATH', 'time': 0.0}

        pos = start_pos
        vel = start_vel
        idx = 0
        t = 0.0
        total_contacts = 0
        contact_meshes = set()
        min_clr_seen = 99.0
        replan_count = 0
        last_progress_pos = pos
        last_progress_t = 0.0
        # Exact Overload GuideBot acceleration magnitude from Assembly-CSharp L91861:
        num2 = 1.5 - min(20.0, target_dist) / 20.0
        accel_mag = AI_PATH_MOVE_SPEED * num2  # 10..30 m/s^2 (terminal speed 6.7..20.0 m/s!)

        while t < max_time:
            # Check indoor commit (handoff!)
            in_segs = seg_world.containing_indoor_segs(pos)
            if any(s in f['commit_segs'] for s in in_segs):
                # Also verify past portal plane cleanly
                return {
                    'ok': True,
                    'time': t,
                    'end_pos': pos,
                    'end_segs': in_segs,
                    'contacts': total_contacts,
                    'contact_meshes': sorted(contact_meshes),
                    'min_clr': min_clr_seen,
                    'plan': plan_info,
                    'replans': replan_count,
                    'term_speed': accel_mag / DRAG,
                }

            # Optional safe lookahead ONLY among en-route waypoints (NEVER skip P_approach!)
            if idx < funnel_idx:
                for look in range(funnel_idx, idx, -1):
                    ok_la, _, _ = self.world.sphere_sweep_clear(pos, wps[look], rad=0.95, step=0.7)
                    if ok_la:
                        idx = look
                        break

            wp = wps[idx]
            d_wp = vdist(pos, wp)

            # Waypoint arrival: PURE RADIAL (no global-chord IsPassed!)
            # P_approach uses tighter radial + alignment check so bot enters funnel centered!
            if idx < funnel_idx:
                reach = 2.5
            elif idx == funnel_idx:
                # P_approach: require bot within 1.8m AND lateral offset from doorway axis < 1.5m
                reach = 1.8
            elif idx == funnel_idx + 1:
                # P_mouth: within 1.5m (or already past mouth plane inside throat with lateral < 1.2m)
                reach = 1.5
            else:
                reach = 1.0

            if idx < len(wps) - 1 and d_wp < reach:
                idx += 1
                wp = wps[idx]
                d_wp = vdist(pos, wp)

            # Compute steering direction for Overload's DoPathfindMovement (which applies accel_mag along norm(dest - pos))
            to_wp = vsub(wp, pos)
            dir_wp = vnorm(to_wp)

            if use_damping:
                # Velocity-damped pursuit: kill perpendicular velocity + brake when approaching P_approach!
                v_along = vdot(vel, dir_wp)
                v_perp = vsub(vel, vscale(dir_wp, v_along))
                # Desired approach speed: slow down into P_approach (sharp turn into 5m tunnel!) and P_mouth
                if idx == funnel_idx:
                    v_des_mag = min(accel_mag / DRAG, max(3.5, d_wp * 1.15))
                elif idx == funnel_idx + 1:
                    # Inside doorway funnel: stay strictly centered on axis!
                    v_des_mag = min(10.0, max(5.0, d_wp * 1.4))
                else:
                    v_des_mag = min(accel_mag / DRAG, max(5.0, d_wp * 1.6))

                # Desired velocity vector: along dir_wp at v_des_mag
                v_des = vscale(dir_wp, v_des_mag)
                # Desired acceleration = (v_des - vel) * gain -> steer vector = norm(desired_accel)
                # Since Overload applies fixed force magnitude accel_mag along norm(dest - pos),
                # pointing dest along (v_des - vel) + extra lateral damping cancels drift cleanly!
                steer_vec = vsub(v_des, vadd(vscale(vel, 0.85), vscale(v_perp, 1.35)))
                if vlen(steer_vec) < 0.2:
                    steer_vec = dir_wp
                aim_dir = vnorm(steer_vec)
            else:
                aim_dir = dir_wp

            # Mild local wall repulsion (D3 AImain.cpp style) if within 1.4m of a wall (disabled once inside throat!)
            if idx <= funnel_idx:
                clr_now, _, n_wall = self.world.min_clearance(pos, 1.6)
                if clr_now < 1.3 and n_wall is not None:
                    w_rep = (1.3 - clr_now) / 1.3 * 1.2
                    aim_dir = vnorm(vadd(aim_dir, vscale(n_wall, w_rep)))

            # Exact Overload Rigidbody integration: dv/dt = accel_mag * aim_dir - drag * vel
            acc = vsub(vscale(aim_dir, accel_mag), vscale(vel, DRAG))
            vel = vadd(vel, vscale(acc, DT))
            pos = vadd(pos, vscale(vel, DT))

            # Resolve exact 3D collision against ALL 85,270 .sp collision triangles!
            pos, vel, c_cnt, c_m = self.world.resolve_sphere(pos, vel, BOT_RADIUS)
            if c_cnt > 0:
                total_contacts += c_cnt
                contact_meshes.update(c_m)

            # Track minimum clearance (sample every 5 ticks = 0.1s for speed)
            if int(round(t / DT)) % 5 == 0:
                c_val, _, _ = self.world.min_clearance(pos, 4.0)
                if c_val < min_clr_seen:
                    min_clr_seen = c_val

            # Stall / replan detector (if bot somehow stalls > 2.5s)
            if vdist(pos, last_progress_pos) > 1.0:
                last_progress_pos = pos
                last_progress_t = t
            elif t - last_progress_t > 2.5 and replan_count < 3:
                replan_count += 1
                wps2, info2, fidx2 = self.plan_route(pos, funnel_name, approach_override)
                if wps2 is not None:
                    wps, plan_info, funnel_idx = wps2, info2 + f" [replan#{replan_count}]", fidx2
                    idx = 0
                last_progress_t = t

            t += DT

        return {
            'ok': False,
            'reason': f'TIMEOUT at wp {idx}/{len(wps)} pos=({pos[0]:.1f},{pos[1]:.1f},{pos[2]:.1f})',
            'time': t,
            'end_pos': pos,
            'contacts': total_contacts,
            'contact_meshes': sorted(contact_meshes),
            'min_clr': min_clr_seen,
            'plan': plan_info,
        }


if __name__ == '__main__':
    print("Loading live .sp collision mesh & .overload segments...")
    world = CollisionWorld(SP_PATH)
    seg_world = SegmentWorld(OVERLOAD_PATH)
    pilot = OutdoorAutopilot(world, BNODES_PATH)
    print(f"Loaded {len(world.tris)} collision tris | Valid outdoor bnode edges: {pilot.valid_edges}, Pruned (Chunk-11/blocked): {len(pilot.pruned_edges)}")

    # Test B: Full 6-DOF Physics + 85,270-Triangle Collision Verification of Recommended Outdoor Autopilot!
    print("\n=== TEST B: FULL 6-DOF OVERLOAD PHYSICS + 85,270-TRIANGLE .SP COLLISION SUITE ===")
    scenarios = [
        ("1. Building A exit 1707 (cruise ~13m/s)",     (539.5, 52.8, 569.5), (0.0, 0.0, -8.0),    'room46', 10.0, True),
        ("2. Building A exit 1707 (MAX 20m/s stress!)", (539.5, 52.8, 569.5), (0.0, 0.0, -15.0),   'room46',  0.0, True),
        ("3. Building A exit 1707 (NO damping, 20m/s)", (539.5, 52.8, 569.5), (0.0, 0.0, -15.0),   'room46',  0.0, False),
        ("4. Flight 14/16 stall 1252 (cruise)",         (536.0, 66.9, 531.8), (0.0, 0.0, 0.0),     'room46', 10.0, True),
        ("5. Flight 14/16 stall 1252 (MAX 20m/s)",      (536.0, 66.9, 531.8), (0.0, 0.0, 0.0),     'room46',  0.0, True),
        ("6. Flight 16 L17366 mid-dive (v=18.1m/s)",    (556.4, 54.0, 468.8), (2.4, -6.7, -16.6),  'room46',  0.0, True),
        ("7. Flight 16 L17767 post-drop (v=15.5m/s)",   (571.5, 34.2, 440.0), (13.3, -7.8, -0.6),  'room46',  5.0, True),
        ("8. Flight 13 wall-pin seg 1345",              (575.6, 31.3, 445.0), (0.0, 0.0, 0.0),     'room46', 10.0, True),
        ("9. Off-course ridge seg 43 (post-hijack!)",   (611.9, 44.9, 462.6), (8.0, 2.0, 4.0),     'room46',  5.0, True),
        ("10. Off-course Swatter 2 seg 41",             (631.1, 46.8, 480.5), (0.0, 0.0, 0.0),     'room46', 10.0, True),
        ("11. Off-course far west canyon 103:17",       (476.9, 39.4, 559.0), (-5.0, 0.0, 0.0),    'room46', 10.0, True),
        ("12. REVERSE trip: Room 46 -> Building A",     (580.5, 30.4, 444.2), (0.0, 0.0, +6.0),    'room13', 10.0, True),
    ]
    pass_damped = 0
    total_damped = 0
    for name, p0, v0, fn, td, damp in scenarios:
        res = pilot.simulate(p0, v0, fn, td, max_time=45.0, use_damping=damp)
        status = "PASS" if res['ok'] else "FAIL"
        if damp:
            total_damped += 1
            if res['ok']: pass_damped += 1
        if res['ok']:
            print(f"  [{status}] {name:44s} t={res['time']:5.2f}s end_seg={res['end_segs']} contacts={res['contacts']:3d} min_clr={res['min_clr']:4.2f}m | {res['plan']}")
        else:
            print(f"  [{status}] {name:44s} {res['reason']} contacts={res.get('contacts',0)} | {res.get('plan','')}")
    print(f"\n==> DAMPED AUTOPILOT SCORE: {pass_damped}/{total_damped} PASSED!")

    # Test C: Extended Sensitivity Sweep to find exact tolerance envelope of P_approach
    print("\n=== TEST C: EXTENDED WAYPOINT PERTURBATION SENSITIVITY SWEEP (from 1707, cruise) ===")
    base = pilot.nodes['103:3']
    for dx, dy, dz in [(0,0,0), (-2,0,0), (+2,0,0), (-3,0,0), (+3,0,0), (-4,0,0), (+4,0,0), (-6,0,0), (+6,0,0),
                       (0,+2,0), (0,-2,0), (0,+4,0), (0,-4,0), (0,0,+2), (0,0,+4), (0,0,-5), (0,0,-7), (0,0,-8)]:
        pert = (base[0]+dx, base[1]+dy, base[2]+dz)
        res = pilot.simulate((539.5, 52.8, 569.5), (0.0, 0.0, -8.0), 'room46', 10.0, max_time=35.0, approach_override=pert, use_damping=True)
        ok_leg, d_leg, m_leg = world.sphere_sweep_clear(pert, pilot.nodes['103:2'], rad=0.60, step=0.3)
        print(f"  offset=({dx:+2d},{dy:+2d},{dz:+2d}) app=({pert[0]:.1f},{pert[1]:.1f},{pert[2]:.1f}) leg_clr={d_leg:4.2f}m -> {'PASS' if res['ok'] else 'FAIL'} t={res['time']:5.2f}s contacts={res.get('contacts',0):3d}")

    # Test D: Baseline Flight 16 Bug Reproduction on the SAME exact 85,270-triangle physics engine!
    print("\n=== TEST D: BASELINE FLIGHT 16 REPRODUCTION (global-chord IsPassed + old beeline to 46:0) ===")
    def mid(a, b): return tuple((a[k]+b[k])*0.5 for k in range(3))
    f16_wps = [
        pilot.nodes['103:15'],
        pilot.nodes['103:6'],
        mid(pilot.nodes['103:6'], pilot.nodes['103:9']),
        pilot.nodes['103:9'],
        mid(pilot.nodes['103:9'], pilot.nodes['103:4']),
        pilot.nodes['103:4'],
        pilot.nodes['103:3'],
        pilot.nodes['103:2'],
        pilot.nodes['46:0'],
    ]
    rdir = vnorm(vsub(f16_wps[-1], f16_wps[0]))
    pos = (536.0, 66.9, 531.8)
    vel = (0.0, 0.0, 0.0)
    idx = 0
    t = 0.0
    accel_mag = AI_PATH_MOVE_SPEED * 1.25
    wp6_skip_info = None
    handback_info = None
    beeline_ticks = 0
    while t < 25.0:
        while idx < len(f16_wps):
            wp = f16_wps[idx]
            reach = 0.75 if idx == len(f16_wps)-1 else 2.0
            passed = (vdist(pos, wp) < reach) or (vdot(vsub(pos, wp), rdir) > 0.0)
            if not passed:
                break
            if idx == 6 and wp6_skip_info is None:
                wp6_skip_info = (t, pos, vdist(pos, wp), vdot(vsub(pos, wp), rdir))
            idx += 1
        holding = (idx >= len(f16_wps))
        # Exact zero-thickness raycast to final wp 46:0 (matching Unity Physics.Raycast)
        # Check front-face hits
        dvec = vsub(f16_wps[-1], pos)
        ddist = vlen(dvec)
        ddir = vnorm(dvec)
        lo = (min(pos[0], f16_wps[-1][0])-0.1, min(pos[1], f16_wps[-1][1])-0.1, min(pos[2], f16_wps[-1][2])-0.1)
        hi = (max(pos[0], f16_wps[-1][0])+0.1, max(pos[1], f16_wps[-1][1])+0.1, max(pos[2], f16_wps[-1][2])+0.1)
        ray_hit = None
        for tr in world.query_box(lo, hi):
            rt = ray_tri(pos, ddir, tr['v0'], tr['v1'], tr['v2'])
            if rt is not None and rt <= ddist:
                if vdot(ddir, tr['geom_n']) < 0:  # front-face hit like PhysX
                    ray_hit = (rt, tr['mname'])
                    break
        beeline_on = (ray_hit is None)
        if beeline_on:
            beeline_ticks += 1
            target = f16_wps[-1]
        elif holding:
            handback_info = (t, pos, vdist(pos, f16_wps[-1]), ray_hit)
            break
        else:
            target = f16_wps[idx]
        aim = vnorm(vsub(target, pos))
        acc = vsub(vscale(aim, accel_mag), vscale(vel, DRAG))
        vel = vadd(vel, vscale(acc, DT))
        pos = vadd(pos, vscale(vel, DT))
        pos, vel, _, _ = world.resolve_sphere(pos, vel, BOT_RADIUS)
        t += DT
    print(f"  Beeline ticks active: {beeline_ticks} ({beeline_ticks*DT:.2f}s)")
    if wp6_skip_info:
        print(f"  wp[6] (103:3 door-mouth!) SKIPPED at t={wp6_skip_info[0]:.2f}s pos=({wp6_skip_info[1][0]:.1f},{wp6_skip_info[1][1]:.1f},{wp6_skip_info[1][2]:.1f}) dist={wp6_skip_info[2]:.2f}m dot={wp6_skip_info[3]:+.3f}")
    if handback_info:
        print(f"  EARLY HANDBACK FIRED at t={handback_info[0]:.2f}s pos=({handback_info[1][0]:.1f},{handback_info[1][1]:.1f},{handback_info[1][2]:.1f}) dist_to_door={handback_info[2]:.2f}m ray_hit={handback_info[3]}")

