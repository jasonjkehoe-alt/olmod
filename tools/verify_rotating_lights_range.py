#!/usr/bin/env python3
"""Verifier: RotatingLights range fix (70 D3u = 14 m, not 70 m).

Proves, from the real decompiled .sp .overload geometry, that the beacons'
effective reach drops from 70 m to 14 m:
  * Red beacons (14 indoor fixtures): PRE they overlap 8-14 deep into
    neighbouring Ring/Core rooms 15-24 m away; POST no segment beyond
    14 m is reached by any red beacon.
  * Outdoor white rotator (1 fixture at ~(580.5, 34.8, 445.2)): PRE it
    reaches the underground tubes (segments 15-70 m away); POST it
    reaches only its immediate vicinity (farthest ~13.7 m, the Room 46
    entrance), and nothing in the 15-70 m band.

Also checks the source: kLightRange is 14.0f, intensity/spot-angle/
shadows unchanged, and git scope is RotatingLights.cs only.

Usage (on DarkCort, from C:\\Users\\admin\\olmod):
    python tools\\verify_rotating_lights_range.py [--overload PATH]
Exit 0 = OVERALL PASS, non-zero = FAIL.
"""
import argparse
import json
import math
import os
import re
import subprocess
import sys

REPO = r'C:\Users\admin\olmod'
SRC = os.path.join(REPO, r'GameMod\RotatingLights.cs')
DEFAULT_OVERLOAD = r'C:\Users\admin\temp\d3_sp_level01_sp.overload'
PRE_RANGE = 70.0   # the buggy value (70 D3 units passed as 70 metres)
POST_RANGE = 14.0  # the fix (70 D3u x 0.2 m/D3u)
OUTDOOR_MAX_X = 650.0

results = []


def check(name, ok, detail=''):
    results.append((name, bool(ok), detail))
    print(('PASS' if ok else 'FAIL') + '  ' + name + (('  -- ' + detail) if detail else ''))


def dist(a, b):
    return math.sqrt((a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2 + (a[2] - b[2]) ** 2)


def load_overload(path):
    with open(path) as f:
        return json.load(f)


def seg_centers(d):
    verts = d['verts']
    centers = {}
    for sid, seg in d['segments'].items():
        pts = []
        for i in seg.get('verts', []):
            v = verts.get(str(i))
            if v is not None:
                pts.append((float(v['x']), float(v['y']), float(v['z'])))
        if pts:
            n = float(len(pts))
            centers[int(sid)] = (sum(p[0] for p in pts) / n,
                                 sum(p[1] for p in pts) / n,
                                 sum(p[2] for p in pts) / n)
    return centers


def beacon_positions(d):
    beacons = []
    for k, e in d['entities'].items():
        if e.get('type') == 'PROP' and e.get('properties', {}).get('index') == '15':
            beacons.append((int(k), tuple(float(c) for c in e['position']),
                            int(e['segnum'])))
    return beacons


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--overload', default=DEFAULT_OVERLOAD)
    args = ap.parse_args()

    src = open(SRC).read()

    # ---- Section 1: source values ----
    m = re.search(r'private const float kLightRange = ([\d.]+)f;', src)
    k_range = float(m.group(1)) if m else None
    check('source kLightRange == 14.0f', k_range == POST_RANGE,
          'kLightRange=%s' % k_range)
    check('source kLightIntensity unchanged (2.0f)',
          'private const float kLightIntensity = 2.0f;' in src)
    check('source kLightSpotAngle unchanged (60.0f)',
          'private const float kLightSpotAngle = 60.0f;' in src)
    check('source shadows unchanged (None)',
          'light.shadows = LightShadows.None;' in src)
    check('source light.range still driven by kLightRange',
          'light.range = kLightRange;' in src)

    # ---- Section 2: geometry ----
    d = load_overload(args.overload)
    centers = seg_centers(d)
    beacons = beacon_positions(d)
    check('found 15 beacon fixtures (PROP index=15)', len(beacons) == 15,
          'found %d' % len(beacons))
    indoor = [b for b in beacons if b[1][0] >= OUTDOOR_MAX_X]
    outdoor = [b for b in beacons if b[1][0] < OUTDOOR_MAX_X]
    check('14 indoor red beacons (x>=650)', len(indoor) == 14,
          'found %d' % len(indoor))
    check('1 outdoor white rotator (x<650)', len(outdoor) == 1,
          'found %d' % len(outdoor))
    if len(outdoor) == 1:
        op = outdoor[0][1]
        check('outdoor rotator at ~(580.5, 34.8, 445.2)',
              abs(op[0] - 580.5) < 1.0 and abs(op[1] - 34.8) < 1.0
              and abs(op[2] - 445.2) < 1.0,
              'pos=(%.1f, %.1f, %.1f)' % op)

    seg_ids = sorted(centers)
    # distance from each beacon to each segment centre
    def reached(beacon_list, rng):
        hit = {}
        for (k, pos, seg) in beacon_list:
            s = set()
            for sid in seg_ids:
                if dist(pos, centers[sid]) <= rng:
                    s.add(sid)
            hit[k] = s
        return hit

    pre_red = reached(indoor, PRE_RANGE)
    post_red = reached(indoor, POST_RANGE)
    pre_n = sum(len(s) for s in pre_red.values())
    post_n = sum(len(s) for s in post_red.values())
    print('  red beacons: segments reached PRE(70m)=%d  POST(14m)=%d'
          % (pre_n, post_n))
    check('red reach collapses POST (fewer segments reached)',
          post_n < pre_n, 'PRE=%d POST=%d' % (pre_n, post_n))

    # Overlap: for each segment, how many red beacons are within range.
    def overlap(hit):
        ov = {}
        for s in hit.values():
            for sid in s:
                ov[sid] = ov.get(sid, 0) + 1
        return ov
    pre_ov = overlap(pre_red)
    post_ov = overlap(post_red)
    flooded = [sid for sid, n in pre_ov.items() if n >= 8]
    print('  segments within 70m of >=8 red beacons (flooded) PRE: %d'
          % len(flooded))
    max_pre_ov = max(pre_ov.values()) if pre_ov else 0
    max_post_ov = max(post_ov.values()) if post_ov else 0
    print('  max beacons per segment: PRE=%d  POST=%d'
          % (max_pre_ov, max_post_ov))
    check('no segment sees 8+ red beacons POST (overlap collapses)',
          max_post_ov < 8 and len(flooded) > 0,
          'max overlap PRE=%d POST=%d' % (max_pre_ov, max_post_ov))
    # No segment beyond 14 m is reached by any red beacon POST.
    max_post = 0.0
    for (k, pos, seg) in indoor:
        for sid in post_red[k]:
            max_post = max(max_post, dist(pos, centers[sid]))
    check('no red-beacon reach beyond 14 m POST',
          max_post <= POST_RANGE + 1e-6, 'max=%.2f m' % max_post)
    # The 15-24 m band, measured from each segment's NEAREST red
    # beacon: those rooms were lit PRE (nearest < 70 m) and must be
    # dark POST (nearest > 14 m, so no beacon reaches them).
    def nearest_red(sid):
        return min(dist(pos, centers[sid]) for (k, pos, seg) in indoor)
    band_segs = [sid for sid in seg_ids
                 if 15.0 <= nearest_red(sid) <= 24.0]
    band_lit_post = [sid for sid in band_segs if post_ov.get(sid, 0) > 0]
    check('15-24 m band rooms (nearest beacon) lit PRE, dark POST',
          len(band_segs) > 0 and len(band_lit_post) == 0,
          'band=%d lit POST=%d' % (len(band_segs), len(band_lit_post)))

    # Outdoor white rotator.
    pre_w = reached(outdoor, PRE_RANGE)
    post_w = reached(outdoor, POST_RANGE)
    pre_ws = set().union(*pre_w.values()) if pre_w else set()
    post_ws = set().union(*post_w.values()) if post_w else set()
    print('  outdoor white: segments reached PRE(70m)=%d  POST(14m)=%d'
          % (len(pre_ws), len(post_ws)))
    check('outdoor white reach collapses POST',
          len(post_ws) < len(pre_ws) and len(pre_ws) > 0,
          'PRE=%d POST=%d' % (len(pre_ws), len(post_ws)))
    if post_ws:
        op = outdoor[0][1]
        far = max(dist(op, centers[sid]) for sid in post_ws)
        check('outdoor white farthest reach POST ~13.7 m (Room 46 only)',
              far <= 14.0 and far >= 12.0, 'farthest=%.2f m' % far)
    # Nothing in the 15-70 m band POST.
    band_w = [sid for sid in seg_ids
              if 15.0 <= dist(outdoor[0][1], centers[sid]) <= 70.0]
    band_w_post = [sid for sid in band_w if sid in post_ws]
    check('outdoor white: 15-70 m band (tubes) dark POST',
          len(band_w_post) == 0 and len(band_w) > 0,
          'band=%d lit POST=%d' % (len(band_w), len(band_w_post)))

    # ---- Section 3: git scope ----
    try:
        st = subprocess.run(['git', '-C', REPO, 'diff', '--name-only'],
                            capture_output=True, text=True, check=True)
        changed = [l for l in st.stdout.splitlines() if l.strip()]
    except Exception as ex:
        changed = ['<git failed: %s>' % ex]
    check('git scope: only GameMod/RotatingLights.cs changed',
          changed == [r'GameMod/RotatingLights.cs'],
          'changed=%s' % changed)
    try:
        st = subprocess.run(['git', '-C', REPO, 'diff', '--',
                             'GameMod/GuidebotStuckReturn.cs'],
                            capture_output=True, text=True, check=True)
        check('GuidebotStuckReturn.cs untouched', st.stdout.strip() == '')
    except Exception as ex:
        check('GuidebotStuckReturn.cs untouched', False, str(ex))

    fails = [r for r in results if not r[1]]
    print('\n%d/%d checks passed' % (len(results) - len(fails), len(results)))
    if fails:
        print('OVERALL: FAIL')
        return 1
    print('OVERALL: PASS')
    return 0


if __name__ == '__main__':
    sys.exit(main())
