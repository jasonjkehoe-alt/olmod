#!/usr/bin/env python3
"""Chunk child-renderer culling verifier (Dec 17 2026).

Live .sp proof of the energy-center see-through root cause and fix:
  BAD CONTROL (live MPFix b4fe7a1+77a2b3f): toggles only the chunk
    GameObject's OWN Renderer. Real chunks (L2 0-22, L1 0-10) have
    none; all own-renderer chunks are wafer chunks and exempt, so
    chunkRenderers=34/322 constant all flight while every sm_*
    CHILD renderer (L2 2123 of 2157) stays on -- whole map renders.
  FIXED MODEL (MPFix child culling): toggle ALL renderers under
    each chunk GO. Wafer chunk visible iff terrain/sky-sized
    (bounds max horizontal extent >= 90 m: L2 42 chunks) OR bounds
    closest point <= 60 m from player. Real chunk: stock 45 m
    segment-visibility array. Robot force-on unchanged.
Usage: verify_chunk_child_culling_2026_12_17.py <parser_dir> <sp>...
Exit 0 iff fixed model culls far non-exempt chunks at every anchor
and bad control leaves everything on (proving checker sensitivity).
"""
import sys, math, re, collections
sys.path.insert(0, sys.argv[1])
from inspect_sp_binary import parse_sp_binary

ANCHORS = {
    'level02': [('spawn', (766, 19, 306)),
                ('energy_center', (525, 19, 719)),
                ('tower_top', (525, 63, 725)),
                ('boss_low', (528, -24, 747)),
                ('records', (589, 25, 543))],
    'level01': [('seg0', (715, 38, 395)), ('centre', (600, 48, 514))],
}

def load(path):
    sp = parse_sp_binary(path)
    gos, comps, tr, assets = (sp['game_objects'], sp['components'],
                              sp['transforms'], sp['assets'])
    lg = next(a for a in assets.values() if a.get('type') == 'LevelGeometry')
    t2go = {tg: gos[t['go_guid']] for tg, t in tr.items()
            if t.get('go_guid') in gos}
    def parent(g):
        pg = tr.get(g['transform_guid'], {}).get('parent_guid')
        return t2go.get(pg) if pg else None
    def chunk_of(g):
        m = re.fullmatch(r'Chunk(\d+)', g['name'])
        if m: return int(m.group(1))
        cur = g
        for _ in range(6):
            p = parent(cur)
            if p is None: return None
            m = re.fullmatch(r'Chunk(\d+)', p['name'])
            if m: return int(m.group(1))
            cur = p
        return None
    rend, bounds, own = collections.Counter(), {}, set()
    for g in gos.values():
        types = [comps[c].get('type') for c in g['components'] if c in comps]
        if 'MeshRenderer' not in types: continue
        ch = chunk_of(g)
        if ch is None: continue
        if re.fullmatch(r'Chunk(\d+)', g['name']): own.add(ch)
        rend[ch] += 1
        for c in g['components']:
            comp = comps.get(c, {})
            if comp.get('type') == 'MeshFilter':
                mesh = assets.get(comp['properties']['sharedMesh']['value'])
                if not mesh: continue
                b = bounds.setdefault(ch, [[1e9]*3, [-1e9]*3])
                for v in mesh['verts']:
                    for i in range(3):
                        b[0][i] = min(b[0][i], v[i])
                        b[1][i] = max(b[1][i], v[i])
    segs = lg['segments']
    has_real, has_any = set(), set()
    for s in segs:
        has_any.add(s['chunk_num'])
        if s['center'][1] >= -200: has_real.add(s['chunk_num'])
    return segs, len(lg['chunks']), rend, bounds, own, has_real, has_any - has_real

def main():
    fails = 0
    for path in sys.argv[2:]:
        segs, nch, rend, bounds, own, real, wafer = load(path)
        total = sum(rend.values())
        print(f"{path}: segs={len(segs)} chunks={nch} real={len(real)} "
              f"wafer={len(wafer)} chunk_renderers={total} "
              f"own_renderer_chunks={len(own)} own_on_real={len(own & real)} "
              f"own_on_wafer={len(own & wafer)}")
        # Bad control must show the bug: own-only toggling culls nothing.
        if own & real:
            print("  BAD CONTROL INCONCLUSIVE: real chunk has own renderer")
            fails += 1
        else:
            print(f"  BAD CONTROL live model: {total}/{total} renderers on "
                  f"at every anchor (child renderers never toggled)")
        exempt = {ch for ch, (lo, hi) in bounds.items()
                  if ch in wafer and max(hi[0]-lo[0], hi[2]-lo[2]) >= 90}
        print(f"  terrain/sky exempt chunks={len(exempt)} "
              f"renderers={sum(rend[c] for c in exempt)}")
        key = 'level02' if 'level02' in path else 'level01'
        for label, pos in ANCHORS[key]:
            pseg = min((i for i, s in enumerate(segs)
                        if s['center'][1] >= -200),
                       key=lambda i: math.dist(segs[i]['center'], pos))
            pc = segs[pseg]['center']
            stock = {segs[k]['chunk_num'] for k in range(len(segs))
                     if math.dist(segs[k]['center'], pc) <= 45}
            on = set()
            for ch, (lo, hi) in bounds.items():
                if ch in exempt or ch in stock:
                    on.add(ch); continue
                if ch in wafer:
                    closest = math.sqrt(sum(
                        max(lo[k]-pos[k], 0, pos[k]-hi[k])**2
                        for k in range(3)))
                    if closest <= 60:
                        on.add(ch)
            far_on = [c for c in on - exempt
                      if math.dist([(bounds[c][0][k]+bounds[c][1][k])/2
                                    for k in range(3)], pos) > 120]
            print(f"  anchor {label} pos={pos} pseg={pseg} "
                  f"chunks_on={len(on)}/{len(bounds)} "
                  f"renderers_on={sum(rend[c] for c in on)}/{total} "
                  f"far_non_exempt_on={len(far_on)}")
            if far_on or sum(rend[c] for c in on) >= total:
                fails += 1
    print(f"VERIFY FAILS: {fails}")
    return 1 if fails else 0

if __name__ == '__main__':
    sys.exit(main())
