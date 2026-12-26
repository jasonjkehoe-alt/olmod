#!/usr/bin/env python3
"""Dec 26 2026 L5 fail-state verifier, stage-only.
Bad control = live DLL 314E7CE1: harness must FAIL
(failed goal completes; no fail latch/reload decision).
Staged DLL must PASS. Independent checks: sidecar
census (L5 fail chain; L6/L13 negative controls, no
fail ops in D3 or sidecar), staged strings, live DLL
unchanged. ASCII only."""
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
STAGED=r"D:\dec26-failstate-staged\GameMod.dll"
SIDECARS=r"D:\dec26-integrate-staged-final"
MANAGED=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC=r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
HARNESS_SRC=r"D:\dec26-failstate-olmod-wt\tools\verify_dec26_failstate_harness.cs"
def run_harness(exe,dll):
    d=tempfile.mkdtemp(prefix="failstate_dll_")
    dst=os.path.join(d,"GameMod.dll"); shutil.copyfile(dll,dst)
    harm=os.path.join(os.path.dirname(LIVE),"0Harmony.dll")
    if os.path.exists(harm): shutil.copyfile(harm,os.path.join(d,"0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if n.startswith("UnityEngine") and n.endswith(".dll"):
            shutil.copyfile(os.path.join(MANAGED,n),os.path.join(d,n))
    r=subprocess.run([exe,dst],capture_output=True,text=True,errors="replace",timeout=300)
    return r.returncode, r.stdout+r.stderr
def main():
    print("live   ",sha(LIVE)); print("staged ",sha(STAGED),os.path.getsize(STAGED))
    check("live DLL is 314E7CE1 bad control",sha(LIVE).startswith("314E7CE1"))
    check("staged DLL differs from live",sha(STAGED)!=sha(LIVE))
    raw=open(STAGED,"rb").read()
    for needle in ("MISSION FAILED","OBJECTIVE FAILED","same-level",
                   "no campaign advance","ReloadLevel","TryBeginFail"):
        check("staged strings: "+needle,
              needle.encode("utf-16le") in raw or needle.encode() in raw)
    # census: only L5 carries fail ops; L6/L13 negative controls
    for n in range(1,16):
        d=json.load(open(os.path.join(SIDECARS,"d3_sp_level%02d-sidecar.json"%n),encoding="utf-8-sig"))
        c=collections.Counter(a["op"] for a in d["script_state"]["actions"]
                              if a["op"] in ("goal_fail","fail_level") and a["consumer_active"])
        if n==5:
            check("L5 goal_fail x6 + fail_level x1 active",
                  c["goal_fail"]==6 and c["fail_level"]==1,str(dict(c)))
            fo=[g["title"] for g in d["goals"] if g.get("fail_only")]
            check("L5 fail_only keep-reactor goals x5",len(fo)==5,str(fo))
        elif n in (6,13):
            check("L%d negative control: no fail ops/goals"%n,
                  not c and not any(g.get("fail_only") for g in d["goals"]),
                  str(dict(c)))
        else:
            check("L%d no fail ops"%n,not c,str(dict(c)))
    exe=os.path.join(tempfile.mkdtemp(prefix="failstate_h_"),"harness.exe")
    r=subprocess.run([CSC,"/nologo","/out:"+exe,HARNESS_SRC],
                     capture_output=True,text=True,errors="replace",timeout=300)
    check("harness compiles",r.returncode==0,(r.stdout+r.stderr)[-500:])
    rc,out=run_harness(exe,LIVE); print(out)
    check("BAD CONTROL live harness FAILS symptom",rc!=0,"rc=%d"%rc)
    rc,out=run_harness(exe,STAGED); print(out)
    check("staged harness PASSES",rc==0,"rc=%d"%rc)
    check("live DLL unchanged after verifier",sha(LIVE).startswith("314E7CE1"))
    print("CHECKS %d FAILS %d"%(CHECKS[0],len(FAILS)))
    return 1 if FAILS else 0
if __name__=="__main__": sys.exit(main())
