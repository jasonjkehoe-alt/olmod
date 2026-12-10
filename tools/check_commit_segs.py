import json
ov = json.load(open(r'C:\Users\admin\olmod\tools\d3_sp_level01_sp.overload'))
verts = ov['verts']
segs = ov['segments']
pts = {'46:2': (580.51, 30.44, 433.70), '13:4': (536.02, 52.91, 571.89),
       '46:0': (580.51, 30.44, 443.95), '13:1': (539.29, 52.91, 569.65)}
for name, p in pts.items():
    hits = []
    for sid_s, s in segs.items():
        sid = int(sid_s)
        pp = [verts[str(v)] for v in s['verts']]
        xs = [q['x'] for q in pp]; ys = [q['y'] for q in pp]; zs = [q['z'] for q in pp]
        if min(xs) <= p[0] <= max(xs) and min(ys) <= p[1] <= max(ys) and min(zs) <= p[2] <= max(zs):
            hits.append(sid)
    print(name, p, '-> segs', hits)
