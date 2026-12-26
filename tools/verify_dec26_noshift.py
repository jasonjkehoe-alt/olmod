#!/usr/bin/env python3
"""Dec 26 2026 +1-shift removal verifier.
Independent: D3 tables parsed from D:\\temp\\Descent3-src
difficulty.cpp; DLL values via reflection harness dump.
Bad controls: live 314E7CE1 and staged failstate F3D041C2
(both shifted) must FAIL D3-true assertions; new staged
must PASS. Second cases: L1/L4 bot HP bolt counts.
ASCII only."""
import hashlib, json, math, os, re, shutil, subprocess, sys, tempfile
FAILS=[]; CHECKS=[0]
def check(name, ok, detail=""):
    CHECKS[0]+=1
    print("  %-62s %s %s"%(name,"PASS" if ok else "FAIL",detail))
    if not ok: FAILS.append(name)
def sha(p):
    h=hashlib.sha256()
    with open(p,"rb") as f:
        for c in iter(lambda:f.read(1<<20),b""): h.update(c)
    return h.hexdigest().upper()
LIVE=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
FAILSTAGED=r"D:\dec26-failstate-staged\GameMod.dll"
STAGED=r"D:\dec26-noshift-staged\GameMod.dll"
SIDECARS=r"D:\dec26-integrate-staged-final"
MANAGED=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC=r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
HARNESS_SRC=r"D:\dec26-failstate-olmod-wt\tools\verify_dec26_noshift_harness.cs"
D3SRC=r"D:\temp\Descent3-src\Descent3\difficulty.cpp"
STOCK_HP=[1.45,1.20,1.00,0.95,0.90,0.90]
STOCK_DEST=[1.2,1.1,1.0,0.9,0.8,0.8]
STOCK_COMBAT=[0.60,0.85,1.10,1.25,1.35,1.35]
def d3_tables():
    src=open(D3SRC,encoding="utf-8",errors="replace").read()
    out={}
    for name in ("Diff_robot_damage","Diff_ai_speed",
                 "Diff_ai_weapon_speed","Diff_ai_dodge_percent",
                 "Diff_ai_dodge_speed","Diff_ai_circle_dist",
                 "Diff_ai_vis_dist","Diff_homing_strength",
                 "Diff_shield_energy_scalar"):
        m=re.search(name+r"\[5\]\s*=\s*\{([^}]+)\}",src)
        out[name]=[float(x.rstrip("f")) for x in m.group(1).split(",")]
    return out
def run_harness(exe,dll):
    d=tempfile.mkdtemp(prefix="noshift_dll_")
    dst=os.path.join(d,"GameMod.dll"); shutil.copyfile(dll,dst)
    harm=os.path.join(os.path.dirname(LIVE),"0Harmony.dll")
    if os.path.exists(harm): shutil.copyfile(harm,os.path.join(d,"0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if n.startswith("UnityEngine") and n.endswith(".dll"):
            shutil.copyfile(os.path.join(MANAGED,n),os.path.join(d,n))
    r=subprocess.run([exe,dst],capture_output=True,text=True,errors="replace",timeout=300)
    tiers={}
    for line in r.stdout.splitlines():
        if line.startswith("TIER "):
            parts=line.split()
            tiers[int(parts[1])]={kv.split("=")[0]:float(kv.split("=")[1])
                                  for kv in parts[2:]}
    return r.returncode, tiers, r.stdout+r.stderr
def tier_fails(tiers,T):
    """Count D3-true assertion failures for a DLL dump."""
    bad=[]
    keys=[("RobotDamageScalar","Diff_robot_damage"),
          ("AiSpeed","Diff_ai_speed"),
          ("AiWeaponSpeed","Diff_ai_weapon_speed"),
          ("AiDodgePercent","Diff_ai_dodge_percent"),
          ("AiDodgeSpeed","Diff_ai_dodge_speed"),
          ("AiCircleDist","Diff_ai_circle_dist"),
          ("AiVisDist","Diff_ai_vis_dist"),
          ("HomingStrength","Diff_homing_strength"),
          ("ShieldEnergyScalar","Diff_shield_energy_scalar")]
    for d in range(6):
        d3=min(d,4)
        if d not in tiers: bad.append("tier%d missing"%d); continue
        v=tiers[d]
        if int(v["MapLevel"])!=d3: bad.append("t%d MapLevel %s!=%d"%(d,v["MapLevel"],d3))
        for k,tk in keys:
            if abs(v[k]-T[tk][d3])>1e-6:
                bad.append("t%d %s %s!=D3 %s"%(d,k,v[k],T[tk][d3]))
        if abs(v["DodgeGoalScalar"]-T["Diff_ai_dodge_speed"][d3]*T["Diff_ai_speed"][d3])>1e-6:
            bad.append("t%d DodgeGoalScalar %s"%(d,v["DodgeGoalScalar"]))
        if abs(v["RobotDamageCorrection"]*STOCK_HP[d]-T["Diff_robot_damage"][d3])>1e-5:
            bad.append("t%d net robot dmg %s"%(d,v["RobotDamageCorrection"]*STOCK_HP[d]))
        if abs(v["DestroyableDamageCorrection"]*STOCK_DEST[d]-T["Diff_robot_damage"][d3])>1e-5:
            bad.append("t%d net destroyable dmg"%d)
        if abs(v["DrivenSpeed100"]-100*T["Diff_ai_weapon_speed"][d3])>1e-4:
            bad.append("t%d DrivenSpeed %s"%(d,v["DrivenSpeed100"]))
        if abs(v["CombatField100"]*STOCK_COMBAT[d]-100*T["Diff_ai_speed"][d3])>1e-4:
            bad.append("t%d net combat speed %s"%(d,v["CombatField100"]*STOCK_COMBAT[d]))
    return bad
def main():
    T=d3_tables(); print("D3 tables",T)
    print("live   ",sha(LIVE)); print("failstaged",sha(FAILSTAGED))
    print("staged ",sha(STAGED),os.path.getsize(STAGED))
    check("staged differs from live+failstaged",
          sha(STAGED) not in (sha(LIVE),sha(FAILSTAGED)))
    raw=open(STAGED,"rb").read()
    for needle in ("MISSION FAILED","same-level","ReloadLevel",
                   "TryBeginFail","D3-true tiers"):
        check("staged strings (fail-fix retained): "+needle,
              needle.encode("utf-16le") in raw or needle.encode() in raw)
    check("staged has no '+1 shift' log string",
          "+1 shift".encode("utf-16le") not in raw)
    exe=os.path.join(tempfile.mkdtemp(prefix="noshift_h_"),"harness.exe")
    r=subprocess.run([CSC,"/nologo","/out:"+exe,HARNESS_SRC],
                     capture_output=True,text=True,errors="replace",timeout=300)
    check("harness compiles",r.returncode==0,(r.stdout+r.stderr)[-400:])
    for label,dll in (("BAD CONTROL live 314E7CE1",LIVE),
                      ("BAD CONTROL failstaged F3D041C2",FAILSTAGED)):
        rc,tiers,out=run_harness(exe,dll); print(out)
        bad=tier_fails(tiers,T)
        check(label+" FAILS D3-true (shifted)",len(bad)>0,
              "%d fails e.g. %s"%(len(bad),bad[:3]))
    rc,tiers,out=run_harness(exe,STAGED); print(out)
    bad=tier_fails(tiers,T)
    check("staged D3-true all tiers 0..5",rc==0 and not bad,str(bad[:5]))
    # bolt counts: Laser 7.5 raw, D3 scalar per tier
    def bolts(hp,scalar): return math.ceil(hp/(7.5*scalar)-1e-9)
    cases=[]
    for lvl in (5,1,4):
        d=json.load(open(os.path.join(SIDECARS,"d3_sp_level%02d-sidecar.json"%lvl),
                         encoding="utf-8-sig"))
        bots=[b for b in d["robots"] if b.get("hp_source")=="table_gam"]
        if lvl==5: bots=[b for b in bots if b.get("matcen_prod")]
        bots.sort(key=lambda b:-b["hp"])
        for b in bots[:2]: cases.append((lvl,b["gname"],b["hp"]))
    print("bolt cases (level,gname,hp):",cases)
    names=["Trainee","Rookie","Hotshot","Ace","Insane"]
    for lvl,gname,hp in cases:
        for d in range(5):
            want=bolts(hp,T["Diff_robot_damage"][d])
            got=bolts(hp,tiers[d]["RobotDamageScalar"])
            check("L%d %s HP%s %s bolts=%d"%(lvl,gname,hp,names[d],want),
                  got==want,"got %d"%got)
    # L5 Squid explicit flight-brief numbers
    sq=[c for c in cases if c[0]==5]
    check("L5 squid cases present",len(sq)==2,str(sq))
    # objective DPS exempt: sidecar data value, no tier input
    d5=json.load(open(os.path.join(SIDECARS,"d3_sp_level05-sidecar.json"),
                      encoding="utf-8-sig"))
    dps=[]
    def walk(o):
        if isinstance(o,dict):
            if o.get("objective_dps"): dps.append(o["objective_dps"])
            for v in o.values(): walk(v)
        elif isinstance(o,list):
            for v in o: walk(v)
    walk(d5)
    check("L5 objective_dps present (unscaled data)",bool(dps),str(sorted(set(dps))))
    print("CHECKS %d FAILS %d"%(CHECKS[0],len(FAILS)))
    return 1 if FAILS else 0
if __name__=="__main__": sys.exit(main())
