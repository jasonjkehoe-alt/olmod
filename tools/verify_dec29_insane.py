#!/usr/bin/env python3
"""Dec29 insane/fog/skirt/scratch verifier. Bad control live AEF137AD must FAIL fog law."""
import hashlib,math,os,shutil,subprocess,sys,tempfile,json,glob
LIVE=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
STAGED=r"D:\dec29-insane-staged\GameMod.dll"
MANAGED=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC=r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
SRC=r"D:\dec29-insane-olmod-wt\tools\verify_dec29_insane_harness.cs"
def sha(p):
    h=hashlib.sha256()
    with open(p,"rb") as f:
        for c in iter(lambda:f.read(1<<20),b""): h.update(c)
    return h.hexdigest().upper()
def run(dll):
    d=tempfile.mkdtemp(prefix="dec29_dll_")
    exe=os.path.join(d,"h.exe")
    r=subprocess.run([CSC,"/nologo","/out:"+exe,SRC],capture_output=True,text=True,errors="replace")
    assert r.returncode==0, r.stdout+r.stderr
    dst=os.path.join(d,"GameMod.dll"); shutil.copyfile(dll,dst)
    harm=os.path.join(os.path.dirname(LIVE),"0Harmony.dll")
    if os.path.exists(harm): shutil.copyfile(harm,os.path.join(d,"0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if n.startswith("UnityEngine") and n.endswith(".dll"):
            shutil.copyfile(os.path.join(MANAGED,n),os.path.join(d,n))
    # Assembly-CSharp for Overload types
    ac=os.path.join(MANAGED,"Assembly-CSharp.dll")
    if os.path.exists(ac): shutil.copyfile(ac,os.path.join(d,"Assembly-CSharp.dll"))
    r=subprocess.run([exe,dst],capture_output=True,text=True,errors="replace",timeout=300)
    return r.stdout+r.stderr
def parse(out):
    v={}
    for line in out.splitlines():
        p=line.split()
        if len(p)>=3 and p[0] in ("Density","RobotDamageScalar"):
            try: v[(p[0],p[1])]=float(p[2])
            except: pass
        if len(p)>=4 and p[0]=="DensityRoom":
            try: v[("DensityRoom",p[1],p[2])]=float(p[3])
            except: pass
        if line.startswith("Wake "): v[line.split()[1]]=line.split()[2]
    return v
fails=0; checks=0
def check(name,ok,detail=""):
    global fails,checks; checks+=1
    print("  %-58s %s %s"%(name,"PASS" if ok else "FAIL",detail))
    if not ok: fails+=1
print("live",sha(LIVE)[:8],"staged",sha(STAGED)[:8])
sv=parse(run(STAGED)); lv=parse(run(LIVE))
print("staged",sv); print("live",lv)
# Fog law: D3 alpha at 20m = min(1,100/depth)
for depth,want in [(70,1.0),(100,1.0),(300,100/300),(500,0.2),(2000,0.05),(4000,0.025)]:
    got=sv.get(("Density",str(depth)))
    check("fog density depth %s"%depth, got is not None and abs(got-want)<1e-4, "got=%s want=%.4f"%(got,want))
got=sv.get(("DensityRoom","300","6.3"))
check("fog EC room 300/6.3m", got is not None and abs(got-31.5/300)<1e-3, "got=%s want=0.105"%got)
# bad control: live must fail at least depth300 + EC
live_bad = abs((lv.get(("Density","300")) or 0)-100/300)>0.1
check("BAD CONTROL live fails fog law", live_bad, "live300=%s"%lv.get(("Density","300")))
# Difficulty STK: Super Laser dual 18 raw, scalars
scalars=[2.75,1.5,1.0,0.8,0.6]
for i,want in enumerate(scalars):
    got=sv.get(("RobotDamageScalar",str(i)))
    check("robot damage scalar tier %d"%i, got is not None and abs(got-want)<1e-4,"got=%s"%got)
bots=[("Pest",10),("nomad fast",1),("Nomadskiffgreen",20),("nomad ufo",25),("Orange sickle",40),("old scratch",120)]
print("STK dual Super Laser pulls Trainee/Rookie/Hotshot/Ace/Insane:")
for name,hp in bots:
    stk=[math.ceil(hp/(18*s)-1e-9) for s in scalars]
    print("  %-18s HP%-4s %s"%(name,hp,stk))
check("Insane Pest 1 pull, Drone20 2, Sickle 4, Scratch 12",
      [math.ceil(hp/(18*0.6)-1e-9) for _,hp in bots]==[1,1,2,3,4,12])
# Squid control: HP? bolts single Laser L2 7.5: reference Trainee3 Insane12-14 implies HP ~62-63? just print
for hp in (60,62,65):
    print("  squid-like HP",hp,"bolts",[math.ceil(hp/(7.5*s)-1e-9) for s in scalars])
check("wake sitting true", sv.get("sitting")=="True", str(sv.get("sitting")))
check("wake noMove false", sv.get("noMove")=="False")
check("wake far false", sv.get("far")=="False")
print("FAILS",fails,"CHECKS",checks)
sys.exit(1 if fails else 0)
