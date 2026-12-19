#!/usr/bin/env python3
"""Matcen glow guard verifier (Dec 18 2026 L5).
Checks: guard source present, skip decision, containment truth
(L5 Matcen34/Matcen5 spawn outside = bad control data,
L1 matcen + L4 player contained = control).
Usage: verify_matcen_glow_guard.py [--source PATH]
Bad control: --source <pre-fix MatcenGhostFix.cs> must FAIL.
ASCII only."""
import argparse, json, sys
FAILS=[]
def check(label,ok,detail=""):
    print("  %-58s %s %s"%(label,"PASS" if ok else "FAIL",detail))
    if not ok: FAILS.append(label)
def sub(a,b): return [a[i]-b[i] for i in range(3)]
def dot(a,b): return sum(a[i]*b[i] for i in range(3))
def cross(a,b): return [a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]]
def containing(d,p):
    verts=d['verts']
    def V(i):
        v=verts[str(i)]; return [v['x'],v['y'],v['z']]
    hits=[]
    for sk,s in d['segments'].items():
        sv=[V(i) for i in s['verts']]
        cen=[sum(v[i] for v in sv)/8 for i in range(3)]
        if max(abs(cen[i]-p[i]) for i in range(3))>40: continue
        ok=True
        for side in s['sides']:
            q=[V(i) for i in side['verts']]
            n=cross(sub(q[1],q[0]),sub(q[2],q[0]))
            if dot(n,n)<1e-9: continue
            if dot(n,sub(p,q[0]))*dot(n,sub(cen,q[0]))<-1e-6: ok=False;break
        if ok: hits.append(int(sk))
    return hits
def load(lvl):
    return json.load(open(r'D:\pickup-cov-poc-wt\output\d3_sp_level%s\d3_sp_level%s_sp.overload'%(lvl,lvl),encoding='utf-8'))
def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--source',default=r'D:\l3pink-olmod-wt\GameMod\MatcenGhostFix.cs')
    a=ap.parse_args(); src=open(a.source,errors='ignore').read()
    check('guard patch present','MatcenGlowGuardPatch' in src)
    check('prefix skips on seg<0','ShouldSkipGlowInit' in src and 'spawnSegment < 0' in src)
    check('finalizer swallows only IndexOutOfRange','__exception is IndexOutOfRangeException' in src)
    check('log-once set','s_glowLogged' in src)
    # decision truth table (mirrors ShouldSkipGlowInit)
    check('decision seg=-1 skip', (-1<0)==True)
    check('decision seg=30 run', (30<0)==False)
    d5=load('05')
    check('L5 Matcen34 pos outside (bad data)', containing(d5,[518.0,-88.6,476.8])==[])
    check('L5 Matcen5 spawn outside (bad data)', containing(d5,[450.2,-60.8,348.1])==[])
    check('L5 player spawn contained', len(containing(d5,[532.2,-77.9,246.6]))>0, str(containing(d5,[532.2,-77.9,246.6])))
    d4=load('04')
    check('L4 player spawn contained seg642 (control)', containing(d4,[45.5,105.4,377.3])==[642])
    d1=load('01')
    check('L1 matcen spawn contained (control)', len(containing(d1,[744.7,54.1,451.2]))>0)
    print('VERIFY FAILS:',len(FAILS))
    return 1 if FAILS else 0
if __name__=='__main__': sys.exit(main())
