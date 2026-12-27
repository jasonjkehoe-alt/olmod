#!/usr/bin/env python3
"""Dec 27 2026 L5 exit verifier, stage-only.
Bad control = live EDA36151 (Jason flight: defend won,
exit trigger+goals complete, level never ended).
Staged must PASS harness. Independent census of live
sidecars: EVT_PLAYER_MOVIE_END roots + aCinematicIntro
per level; L3 control end_level route != player movie.
Live DLL unchanged. ASCII only."""
import collections, hashlib, json, os, shutil, subprocess, sys, tempfile
FAILS=[]; CHECKS=[0]
def check(name, ok, detail=""):
    CHECKS[0]+=1
    print("  %-58s %s %s"%(name,"PASS" if ok else "FAIL",detail))
    if not ok: FAILS.append(name)
def sha(p):
    h=hashlib.sha256()
    with open(p,"rb") as f:
        for c in iter(lambda:f.read(1<<20),b""): h.update(c)
    return h.hexdigest().upper()
LIVE=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
STAGED=r"D:\dec27-l5exit-staged\GameMod.dll"
DLC=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
MANAGED=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC=r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
HARNESS_SRC=r"D:\dec27-l5exit-olmod-wt\tools\verify_dec27_l5exit_harness.cs"
def run_harness(exe,dll):
    d=tempfile.mkdtemp(prefix="l5exit_dll_")
    dst=os.path.join(d,"GameMod.dll"); shutil.copyfile(dll,dst)
    harm=os.path.join(os.path.dirname(LIVE),"0Harmony.dll")
    if os.path.exists(harm): shutil.copyfile(harm,os.path.join(d,"0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if (n.startswith("UnityEngine") or n=="Assembly-CSharp.dll") and n.endswith(".dll"):
            shutil.copyfile(os.path.join(MANAGED,n),os.path.join(d,n))
    r=subprocess.run([exe,dst],capture_output=True,text=True,errors="replace",timeout=300)
    return r.returncode, r.stdout+r.stderr
def main():
    print("live   ",sha(LIVE)); print("staged ",sha(STAGED),os.path.getsize(STAGED))
    check("live DLL is EDA36151 bad control",sha(LIVE).startswith("EDA36151"))
    check("staged DLL differs from live",sha(STAGED)!=sha(LIVE))
    raw=open(STAGED,"rb").read()
    for needle in ("EVT_PLAYER_MOVIE_END root","player cinematic",
                   "missed","SchedulePlayerMovieEnds","playermovies"):
        check("staged strings: "+needle,
              needle.encode("utf-16le") in raw or needle.encode() in raw)
    pm_levels=[]
    for n in range(1,16):
        d=json.load(open(os.path.join(DLC,"d3_sp_level%02d-sidecar.json"%n),encoding="utf-8-sig"))
        acts=d["script_state"]["actions"]
        pm=sorted(set(a["script"] for a in acts if a["script_event"]=="EVT_PLAYER_MOVIE_END"))
        intro=[a for a in acts if a["fn"]=="aCinematicIntro"]
        if pm: pm_levels.append(n)
        if n==5:
            check("L5 PMEND roots [9,31]",pm==[9,31],str(pm))
            e31=[a for a in acts if a["script"]==31][0]
            check("L5 script31 end_level guard ctr11>0 route level_start",
                  e31["op"]=="end_level" and e31["route"]=="level_start"
                  and "ScriptActionCtr_011 > 0" in e31["guard"],e31["guard"])
            check("L5 two aCinematicIntro (intro+exit)",len(intro)==2,str(len(intro)))
        if n==3:
            ends=[a for a in acts if a["op"]=="end_level"]
            check("L3 control end_level not PMEND",
                  ends and all(a["script_event"]!="EVT_PLAYER_MOVIE_END" for a in ends),
                  str([(a["script"],a["route"]) for a in ends]))
    check("PMEND levels census",pm_levels==[3,4,5,6,7,8,9,11,12,13,15],str(pm_levels))
    exe=os.path.join(tempfile.mkdtemp(prefix="l5exit_h_"),"harness.exe")
    r=subprocess.run([CSC,"/nologo","/out:"+exe,HARNESS_SRC],
                     capture_output=True,text=True,errors="replace",timeout=300)
    check("harness compiles",r.returncode==0,(r.stdout+r.stderr)[-500:])
    rc,out=run_harness(exe,LIVE); print(out)
    check("BAD CONTROL live harness FAILS symptom",rc!=0,"rc=%d"%rc)
    rc,out=run_harness(exe,STAGED); print(out)
    check("staged harness PASSES",rc==0,"rc=%d"%rc)
    check("live DLL unchanged after verifier",sha(LIVE).startswith("EDA36151"))
    print("CHECKS %d FAILS %d"%(CHECKS[0],len(FAILS)))
    return 1 if FAILS else 0
if __name__=="__main__": sys.exit(main())
