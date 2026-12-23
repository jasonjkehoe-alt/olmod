#!/usr/bin/env python3
"""Dec 23 2026 SuperThief verifier.

Jason L3 flight (live 1f87fde1): touched Super Thief
twice, stole Homing + Vauss ammo, never the cartridge,
no chase, no red laser sight, looked skippable.
Log: root 87 false-destroy at load (binding NO ROBOT
NEAR, Bot==null read as dead, thief alive hp326
ghosted) -> root 49 Reacquire + Final inventory before
upload; encounter jitter in ~3x4x4 m box, CLAW
declined, Laser Level 5 battery skipped.

D3 truth: AIGame.cpp SuperThief modes WAIT/INTRO/
RANGED(Evader1)/MELEE(Melee1), STEmitter + Stlaser
sight bolt; DoSteal weapons-only; cartridge stolen
by Dallas level3 script 91 ghost at uncloak, returned
by script 87 on destroy, reacquire script 49 guard
qObjExists(SuperThief)==false + flag9. Exit script 5
has no cartridge guard in D3 either.

Fix: unbound destroy binding never dead + identity
rebind; SuperThief mode consumer (melee chase to
bump/steal, ranged evader + CLAW illegal, red sight
beam, Stlaser texture named earmark).

Independent: sidecar/D3-source shapes asserted here;
harness drives shipped cores + ScriptStateCore chain
on live (bad control must FAIL: premature destroy,
cartridge-not-stolen, no chase) and staged (pass).
Usage: --staged-dll --live-dll --repo --base 203655d
"""
import argparse, glob, hashlib, json, os, shutil, subprocess, sys, tempfile
FAILS=[]; CHECKS=[0]
def check(name, ok, detail=""):
    CHECKS[0]+=1
    print("  %-66s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha256(p):
    h=hashlib.sha256()
    with open(p,"rb") as f:
        for c in iter(lambda:f.read(1<<20),b""): h.update(c)
    return h.hexdigest()
def git(repo,*a):
    r=subprocess.run(["git","-C",repo]+list(a),capture_output=True,text=True,errors="replace")
    return r.returncode,r.stdout
def main():
    ap=argparse.ArgumentParser()
    ap.add_argument("--staged-dll",required=True)
    ap.add_argument("--live-dll",required=True)
    ap.add_argument("--repo",required=True)
    ap.add_argument("--base",default="203655d")
    args=ap.parse_args()
    print("staged %s sha256 %s" % (args.staged_dll,sha256(args.staged_dll)))
    print("live   %s sha256 %s" % (args.live_dll,sha256(args.live_dll)))
    check("staged differs from live",sha256(args.staged_dll)!=sha256(args.live_dll))
    # Sidecar shapes (deployed L3)
    d=json.load(open(r"C:\ProgramData\Revival\Overload\d3_sp_level03-sidecar.json",encoding="utf-8"))
    acts=d["script_state"]["actions"]
    def script(n): return [a for a in acts if a.get("script")==n]
    check("sidecar s87 destroy root SuperThief ENEMY",
        any(a.get("root_event")=="EVT_DESTROY" and a.get("root_name")=="SuperThief" for a in script(87)))
    check("sidecar s91 ghosts Final Cartridge (script steal)",
        any(a["op"]=="ghost" and a["value"]==1.0 and (a.get("target") or {}).get("name")=="Final Cartridge" for a in script(91)))
    g49=[c for a in script(49) for c in a.get("guard_conditions",[])]
    check("sidecar s49 guard exists(SuperThief)==0 + flag9",
        any(c["kind"]=="object_exists" and c.get("name")=="SuperThief" and c["value"]==0 for c in g49)
        and any(c["kind"]=="flag" and c["index"]==9 for c in g49),str(g49)[:200])
    robot=[r for r in d["robots"] if r["gname"]=="superthief"][0]
    check("sidecar superthief ai_type 5 (AIT_AIS script-driven) hp800 circle30",
        robot["ai"]["raw"]["ai_type"]==5 and robot["hp"]==800
        and robot["ai"]["raw"]["circle_distance"]==30.0)
    goal9=[g for g in d["goals"] if g["title"].startswith("Reacquire")][0]
    check("sidecar Reacquire goal: Destroy the SuperThief...",
        "Destroy the SuperThief" in goal9["description"])
    # Census ENEMY destroy roots (universal bug class)
    roots=set()
    for f in glob.glob(r"C:\ProgramData\Revival\Overload\d3_sp_level*-sidecar.json"):
        dd=json.load(open(f,encoding="utf-8"))
        for a in dd["script_state"]["actions"]:
            if a.get("route")=="object_damage" and a.get("root_event")=="EVT_DESTROY" and a.get("root_type")=="ENEMY":
                roots.add((os.path.basename(f)[:14],a["root_script"],a.get("root_name")))
    print("  ENEMY destroy roots:",sorted(roots))
    check("census ENEMY destroy roots span >=5 levels",
        len(set(r[0] for r in roots))>=5,"%d roots"%len(roots))
    # D3 source truth
    ai=open(r"D:\temp\Descent3-src\scripts\AIGame.cpp",encoding="utf-8",errors="ignore").read()
    l3=open(r"D:\temp\Descent3-src\scripts\level3.cpp",encoding="utf-8",errors="ignore").read()
    for tok in ("SUPERTHIEF_RANGED","SUPERTHIEF_MELEE","AIT_EVADER1","AIT_MELEE1",
                "STEmitter","Stlaser","laser_on","force_ranged_shields"):
        check("D3 AIGame contains %s"%tok,tok in ai)
    check("D3 level3 s49 guard qObjExists SuperThief false + flag9",
        "qObjExists(Object_handles[2]) == false" in l3 and "qUserFlag(9) == true" in l3)
    check("D3 level3 s91 ghosts Final (Object_handles[3])",
        "aObjGhostSet(1, Object_handles[3])" in l3)
    # Harness both DLLs
    tmp=tempfile.mkdtemp(prefix="superthief_verify_")
    probe=os.path.join(tmp,"harness.exe")
    managed=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
    csc=r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    harness=os.path.join(os.path.dirname(os.path.abspath(__file__)),
                         "verify_superthief_dec23_harness.cs")
    r=subprocess.run([csc,"/nologo","/out:"+probe,
        "/reference:"+os.path.join(managed,"Assembly-CSharp.dll"),
        "/reference:"+os.path.join(managed,"UnityEngine.dll"),
        "/reference:"+os.path.join(managed,"UnityEngine.CoreModule.dll"),
        harness],capture_output=True,text=True,errors="replace",timeout=300)
    check("harness compiles",r.returncode==0 and os.path.exists(probe),
          (r.stdout+r.stderr)[-400:])
    for dll_name in ("UnityEngine.dll","UnityEngine.CoreModule.dll"):
        shutil.copy(os.path.join(managed,dll_name),tmp)
    def run(dll):
        rr=subprocess.run([probe,dll],capture_output=True,text=True,errors="replace",timeout=300)
        return rr.returncode,rr.stdout+rr.stderr
    rc,out=run(args.live_dll); print("--- BAD CONTROL live ---\n"+out)
    check("BAD CONTROL live FAILS (premature destroy + cartridge-not-stolen + no chase)",
        rc!=0 and "fixed=False" in out and "premature_destroy=True" in out
        and "bumped=False" in out)
    rc,out=run(args.staged_dll); print("--- STAGED ---\n"+out)
    check("staged passes chain + chase + laser",rc==0 and "fixed=True" in out and "FAILS: 0" in out)
    # Harmony targets staged
    hprobe=os.path.join(tmp,"harmony.exe")
    hsrc=os.path.join(args.repo,"tools","verify_harmony_targets_harness.cs")
    r=subprocess.run([csc,"/nologo","/out:"+hprobe,hsrc],
        capture_output=True,text=True,errors="replace",timeout=300)
    if r.returncode==0:
        rr=subprocess.run([hprobe,args.staged_dll],capture_output=True,text=True,errors="replace",timeout=300)
        print(rr.stdout+rr.stderr)
        check("harmony targets FAILS 0",rr.returncode==0 and "FAILS 0" in rr.stdout)
    else:
        check("harmony harness compiles",False,(r.stdout+r.stderr)[-400:])
    # Source tokens + no L3 literals in added code
    ts=open(os.path.join(args.repo,"GameMod","ThiefSteal.cs"),encoding="utf-8",errors="replace").read()
    ss=open(os.path.join(args.repo,"GameMod","ScriptState.cs"),encoding="utf-8",errors="replace").read()
    for tok in ("SuperModeStep","SuperDesiredVelocity","LaserSightEnd","DriveSuper","D3SuperThiefLaserSight"):
        check("ThiefSteal contains %s"%tok,tok in ts)
    check("ScriptState RobotDestroyFires + rebind", "RobotDestroyFires" in ss and "rebound" in ss)
    rc,diff=git(args.repo,"diff",args.base,"--","GameMod")
    added="\n".join(l for l in diff.splitlines() if l.startswith("+") and not l.startswith("+++"))
    for lit in ("d3_sp_level03","519.4","740.7","Final Cartridge"):
        check("no added code literal %s"%lit,('"%s"'%lit) not in added)
    rc,names=git(args.repo,"diff","--name-only",args.base)
    changed=set(names.split())
    rc,status=git(args.repo,"status","--porcelain")
    for line in status.splitlines():
        path=line[3:].strip().strip('"')
        if path.startswith(("GameMod/bin/","GameMod/obj/","tools/__pycache__/","build.log")): continue
        changed.add(path)
    allowed={"GameMod/ThiefSteal.cs","GameMod/ScriptState.cs","GameMod/RobotAi.cs",
             "tools/verify_superthief_dec23.py","tools/verify_superthief_dec23_harness.cs"}
    check("diff scope within allowed set",changed<=allowed,str(sorted(changed)))
    print("CHECKS %d FAIL %d"%(CHECKS[0],len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s"%FAILS); return 1
    print("VERDICT PASS"); return 0
if __name__=="__main__":
    sys.exit(main())
