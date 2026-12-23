#!/usr/bin/env python3
"""Generate SwitchGraftData.cs model entries from D3 .oof models.

Dec 22 2026 switches-remainder: cooling controls
(Cooling Control L6-1 = cool00.OOF, L6-2 = cool10.OOF per
table.gam generic pages) were the last stock-switch
remainder with model null in the converter taxonomy.
This reproduces the Dec 22 graft-data generation exactly
(scale 0.20, face-corner verts, face normals, uv u/-v,
fan triangulation, faces grouped by texture in first-
appearance order, untextured faces dropped) so the two
cooling models can join the embedded table.

Control: --control regenerates lukeleverswitch.OOF and
asserts part/vert/tri/subtex shape matches the shipped
SwitchGraftData.cs entry (known-working control sample).

Usage (DarkCort):
  python tools/gen_switch_graft_cooling.py ^
    --converter D:\\dec22-swrem-conv-wt ^
    --data GameMod\\SwitchGraftData.cs --control ^
    --out cool_snippet.cs cool00.OOF cool10.OOF
ASCII only.
"""
import argparse
import re
import sys
from pathlib import Path

SCALE = 0.20


def fmt(v):
    s = "%.4f" % v
    s = s.rstrip("0").rstrip(".")
    if s in ("-0", ""):
        s = "0"
    if "." not in s:
        s += ".0"
    # match shipped style: 0.9899f, -0f, 1f
    if s.endswith(".0"):
        s = s[:-2]
    return s + "f"


def model_entry(oof, name):
    textures = oof["textures"]
    lines = []
    lines.append('            new Model { Name = "%s",'
                 % name.lower())
    lines.append('                Textures = new[] { %s },'
                 % ",".join('"%s"' % t for t in textures))
    lines.append('                Parts = new[] {')
    shape = []
    for sub in oof["submodels"]:
        # group faces by texnum, first-appearance order,
        # drop untextured (texnum < 0) faces
        order = []
        grouped = {}
        for face in sub["faces"]:
            tn = face["texnum"]
            if tn is None or tn < 0:
                continue
            if tn not in grouped:
                grouped[tn] = []
                order.append(tn)
            grouped[tn].append(face)
        verts, norms, uvs, tris = [], [], [], []
        sub_counts = []
        for tn in order:
            start = len(tris)
            for face in grouped[tn]:
                base = len(verts) // 3
                for i, vn in enumerate(face["vertnums"]):
                    v = sub["verts"][vn]
                    verts.extend([v[0] * SCALE, v[1] * SCALE,
                                  v[2] * SCALE])
                    norms.extend(face["normal"])
                    uvs.extend([face["u"][i], -face["v"][i]])
                for i in range(1, face["num_verts"] - 1):
                    tris.extend([base, base + i, base + i + 1])
            sub_counts.append(len(tris) - start)
        off = [o * SCALE for o in sub["offset"]]
        shape.append((sub["parent"], len(verts) // 3,
                      len(tris), tuple(order),
                      tuple(sub_counts)))
        lines.append('                    new Part { Parent = %d,'
                     % sub["parent"])
        lines.append('                        Offset = new[] { %s },'
                     % ",".join(fmt(o) for o in off))
        if verts:
            lines.append('                        Verts = new[] { %s },'
                         % ",".join(fmt(v) for v in verts))
            lines.append('                        Normals = new[] { %s },'
                         % ",".join(fmt(v) for v in norms))
            lines.append('                        Uvs = new[] { %s },'
                         % ",".join(fmt(v) for v in uvs))
            lines.append('                        SubTex = new[] { %s },'
                         % ",".join(str(t) for t in order))
            lines.append('                        SubTriCounts = new[] { %s },'
                         % ",".join(str(c) for c in sub_counts))
            lines.append('                        Tris = new[] { %s } },'
                         % ",".join(str(t) for t in tris))
        else:
            lines.append('                        Verts = new float[0],')
            lines.append('                        Normals = new float[0],')
            lines.append('                        Uvs = new float[0],')
            lines.append('                        SubTex = new int[0],')
            lines.append('                        SubTriCounts = new int[0],')
            lines.append('                        Tris = new int[0] },')
    lines.append('                } },')
    return "\n".join(lines) + "\n", shape


def shipped_shape(data_cs, model_name):
    text = Path(data_cs).read_text()
    i = text.index('Name = "%s"' % model_name)
    j = text.index('new Model', i + 10) \
        if 'new Model' in text[i + 10:] else len(text)
    block = text[i:j]
    shape = []
    for part in re.split(r'new Part \{', block)[1:]:
        parent = int(re.search(r'Parent = (-?\d+)', part).group(1))
        def arr(field):
            m = re.search(field + r' = new(?:\[\]| float\[0\]| int\[0\])'
                          r'(?: \{ ([^}]*) \})?', part)
            if not m or not m.group(1):
                return []
            return [x for x in m.group(1).split(',') if x.strip()]
        verts = arr('Verts')
        tris = arr('Tris')
        subtex = tuple(int(x) for x in arr('SubTex'))
        counts = tuple(int(x) for x in arr('SubTriCounts'))
        shape.append((parent, len(verts) // 3, len(tris),
                      subtex, counts))
    return shape


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--converter', required=True)
    ap.add_argument('--hog', default=
        r'D:\SteamLibrary\steamapps\common\Descent 3\d3.hog')
    ap.add_argument('--data')
    ap.add_argument('--control', action='store_true')
    ap.add_argument('--out')
    ap.add_argument('models', nargs='+')
    a = ap.parse_args()
    sys.path.insert(0, str(Path(a.converter) / 'tools'))
    sys.path.insert(0, a.converter)
    from oof_parser import parse_oof_from_hog

    if a.control:
        if not a.data:
            print('FAIL control needs --data')
            return 1
        oof = parse_oof_from_hog(a.hog, 'lukeleverswitch.OOF')
        _, shape = model_entry(oof, 'lukeleverswitch.OOF')
        want = shipped_shape(a.data, 'lukeleverswitch.oof')
        print('control lukelever generated', shape)
        print('control lukelever shipped  ', want)
        if shape != want:
            print('FAIL control shape mismatch')
            return 1
        print('PASS control lukelever shape matches shipped')

    out = []
    for m in a.models:
        oof = parse_oof_from_hog(a.hog, m)
        entry, shape = model_entry(oof, m)
        tris = sum(s[2] for s in shape) // 3
        print('%s textures=%s parts=%d tris=%d shape=%s'
              % (m, oof['textures'], len(shape), tris, shape))
        out.append(entry)
    if a.out:
        Path(a.out).write_text(''.join(out))
        print('wrote', a.out)
    return 0


if __name__ == '__main__':
    sys.exit(main())
