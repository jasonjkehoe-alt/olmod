#!/usr/bin/env python3
"""Dec 26 2026 objective-driver speed netting verifier.
Independent: Diff_ai_speed parsed from D3 difficulty.cpp;
Squid raw path speed from staged L5 sidecar robots[].ai
path_speed; second case = a different raw speed type
(6 m/s) + L6 sidecar objective census (no objective-attack
records outside L5, driver fallback untouched there).
Bad control: live e6043655 must FAIL (fixed 8, no
ObjectivePathSpeed). Staged must PASS all tiers.
ASCII only."""
import hashlib, json, os, re, shutil, subprocess, sys, tempfile
FAILS=[]; CHECKS=[0]
def check(name, ok, detail=""):
    CHECKS[0]+=1
    print("  %-64s %s %s"%(name,"PASS" if ok else "FAIL",detail))
    if not ok: FAILS.append(name)
def sha(p):
    h=hashlib.sha256()
    with open(p,"rb") as f:
        for c in iter(lambda:f.read(1<<20),b""): h.update(c)
    return h.hexdigest().upper()
LIVE=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
STAGED=r"D:\dec26-objspeed-staged\GameMod.dll"
SIDECARS=r"D:\dec26-fixall-ai-staged\sidecars"
MANAGED=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC=r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
HARNESS_SRC=r"D:\dec26-objspeed-olmod-wt\tools\verify_dec26_objspeed_harness.cs"
D3SRC=r"D:\temp\Descent3-src\Descent3\difficulty.cpp"
def d3_ai_speed():
    src=open(D3SRC,encoding="utf-8",errors="replace").read()
    m=re.search(r"Diff_ai_speed\[5\]\s*=\s*\{([^}]+)\}",src)
    return [float(x.rstrip("f")) for x in m.group(1).split(",")]
def run_harness(exe,dll):
    d=tempfile.mkdtemp(prefix="objspeed_dll_")
    dst=os.path.join(d,"GameMod.dll"); shutil.copyfile(dll,dst)
    harm=os.path.join(os.path.dirname(LIVE),"0Harmony.dll")
    if os.path.exists(harm): shutil.copyfile(harm,os.path.join(d,"0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if n.endswith(".dll") and (n.startswith("UnityEngine")
                or n.startswith("Assembly-CSharp")
                or n=="DotNetZip.dll" or n=="Newtonsoft.Json.dll"
                or n=="Rewired_Core.dll"):
            shutil.copyfile(os.path.join(MANAGED,n),os.path.join(d,n))
    r=subprocess.run([exe,dst],capture_output=True,text=True,errors="replace",timeout=300)
    return r.returncode, r.stdout+r.stderr
def tier_fails(out,T,squid_raw):
    bad=[]
    tiers={}
    for line in out.splitlines():
        if line.startswith("TIER "):
            p=line.split(); tiers[int(p[1])]=dict(kv.split("=",1) for kv in p[2:])
    for d in range(6):
        d3=min(d,4)
        if d not in tiers: bad.append("tier%d missing"%d); continue
        v=tiers[d]
        for key,raw in (("Squid8",squid_raw),("Type6",6.0),("Zero",0.0)):
            want=raw*T[d3] if raw>0 else 0.0
            try: got=float(v[key])
            except Exception: bad.append("t%d %s=%s want %s"%(d,key,v.get(key),want)); continue
            if abs(got-want)>1e-5: bad.append("t%d %s %s!=%s"%(d,key,got,want))
    if "FALLBACK net5.6=5.6" not in out.replace("5.599999","5.6"):
        # float R-format may vary; parse instead
        m=re.search(r"FALLBACK net5\.6=([\d.]+) net0=([\d.]+) netNeg=([\d.]+)",out)
        if not m: bad.append("fallback missing")
        elif abs(float(m.group(1))-5.6)>1e-5 or float(m.group(2))!=8.0 or float(m.group(3))!=8.0:
            bad.append("fallback values "+m.group(0))
    return bad
def load_sidecar(lvl):
    p=os.path.join(SIDECARS,"d3_sp_level%02d-sidecar.json"%lvl)
    return json.load(open(p,encoding="utf-8-sig"))
def objective_dps_count(d):
    n=[0]
    def walk(o):
        if isinstance(o,dict):
            if o.get("objective_dps"): n[0]+=1
            for v in o.values(): walk(v)
        elif isinstance(o,list):
            for v in o: walk(v)
    walk(d); return n[0]
def main():
    T=d3_ai_speed(); print("D3 Diff_ai_speed",T)
    print("live  ",sha(LIVE)); print("staged",sha(STAGED),os.path.getsize(STAGED))
    check("live is e6043655 bad control",sha(LIVE).startswith("E6043655"))
    check("staged differs from live",sha(STAGED)!=sha(LIVE))
    # Squid raw path speed from L5 sidecar (independent of DLL)
    d5=load_sidecar(5); squid=[]
    for b in d5["robots"]:
        ai=(b.get("ai") or {}).get("overload") or {}
        if "squid" in b["gname"].lower() and ai.get("path_speed"):
            squid.append((b["gname"],ai["path_speed"]))
    print("L5 squid path_speed records:",squid)
    check("L5 squid path_speed present",bool(squid))
    squid_raw=squid[0][1] if squid else 8.0
    check("squid raw = max_vel40 x 0.20 = 8",abs(squid_raw-8.0)<1e-6,str(squid_raw))
    check("L5 objective_dps records >0",objective_dps_count(d5)>0,
          str(objective_dps_count(d5)))
    # Second case level: L6 has no objective-attack records
    d6=load_sidecar(6)
    check("L6 objective_dps records = 0 (second level)",
          objective_dps_count(d6)==0,str(objective_dps_count(d6)))
    exe=os.path.join(tempfile.mkdtemp(prefix="objspeed_h_"),"harness.exe")
    r=subprocess.run([CSC,"/nologo","/out:"+exe,HARNESS_SRC],
                     capture_output=True,text=True,errors="replace",timeout=300)
    check("harness compiles",r.returncode==0,(r.stdout+r.stderr)[-400:])
    rc,out=run_harness(exe,LIVE); print(out)
    bad=tier_fails(out,T,squid_raw)
    check("BAD CONTROL live e6043655 FAILS netted assertions",
          len(bad)>0,"%d fails e.g. %s"%(len(bad),bad[:3]))
    rc,out=run_harness(exe,STAGED); print(out)
    bad=tier_fails(out,T,squid_raw)
    check("staged netted speeds all tiers (Squid 5.6/6.4/8/8.8/9.6)",
          rc==0 and not bad,str(bad[:5]))
    names=["Trainee","Rookie","Hotshot","Ace","Insane"]
    for d in range(5):
        print("  %s squid objective %.2f m/s, type6 %.2f m/s"%
              (names[d],squid_raw*T[d],6.0*T[d]))
    print("CHECKS %d FAILS %d"%(CHECKS[0],len(FAILS)))
    return 1 if FAILS else 0
if __name__=="__main__": sys.exit(main())
