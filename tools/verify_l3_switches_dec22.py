#!/usr/bin/env python3
"""Verifier: Dec 22 2026 L3 switches stock+dead (Jason flight).

S1 live sidecars: stock switch census by model; every stock
   model except cooling (model null) is in the graft table
   (read from SwitchGraftData.cs in this repo); L3 set exact.
S2 poc bundle: L3 switch textures + AmbSwitch3 clip present;
   missing-texture earmark list exact.
S3 DLL harness: built PASS, staged base (44ca62c) FAIL.
S4 built DLL strings: graft/preload/bump log tags present,
   base DLL lacks them (bad control).
ASCII only. Exit 0 = PASS.
"""
import json, os, re, subprocess, sys, tempfile
from pathlib import Path
REPO = Path(__file__).resolve().parent.parent
FAILS = []
def check(name, cond, detail=""):
    print("%s %s%s" % ("PASS" if cond else "FAIL", name,
                       (" -- " + detail) if detail else ""))
    if not cond: FAILS.append(name)

def main():
    dll = base = None
    if "--dll" in sys.argv: dll = sys.argv[sys.argv.index("--dll")+1]
    if "--base-dll" in sys.argv: base = sys.argv[sys.argv.index("--base-dll")+1]
    data_cs = (REPO/"GameMod"/"SwitchGraftData.cs").read_text()
    graft_models = set(re.findall(r'Name = "([^"]+)"', data_cs))
    print("== S1 sidecar stock switch census ==")
    root = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC")
    stock = {}
    l3 = {}
    for n in range(1,16):
        p = root/("d3_sp_level%02d-sidecar.json"%n)
        if not p.exists(): continue
        sc = json.loads(p.read_text())
        for s in sc.get("switches",[]):
            if s.get("carrier")=="stock":
                stock.setdefault((s.get("model") or "null").lower(),0)
                stock[(s.get("model") or "null").lower()]+=1
                if n==3: l3[s["name"]]=s
    print("stock by model:",stock)
    ungraftable = {m:c for m,c in stock.items()
                   if m not in graft_models and m!="null"}
    check("all stock models graftable except cooling null",
          not ungraftable, str(ungraftable))
    check("L3 RadioDoorSwitch1/2 lukelever stock",
          l3.get("RadioDoorSwitch1",{}).get("model")=="lukeleverswitch.OOF" and
          l3.get("RadioDoorSwitch2",{}).get("model")=="lukeleverswitch.OOF")
    check("L3 RadioToggle1-4 handleswitch stock",
          all(l3.get("RadioToggle%d"%i,{}).get("model")=="handleswitch.OOF" for i in range(1,5)))
    check("L3 DataTransfer forcefieldswitch stock",
          l3.get("DataTransferSwitch",{}).get("model")=="forcefieldswitch.OOF")
    sc3 = json.loads((root/"d3_sp_level03-sidecar.json").read_text())
    goodie = [s for s in sc3["switches"] if s["name"]=="GoodieRoomSwitch"][0]
    check("L3 Goodie mine_31", goodie["carrier"]=="mine_31", str(goodie))
    guards = {}
    for a in sc3["script_state"]["actions"]:
        if a.get("root_event")=="EVT_COLLIDE" and a.get("root_name"):
            guards.setdefault(a["root_name"], a.get("guard") or "")
    check("Goodie guard bump-or-shoot",
          "qObjIsPlayerOrPlayerWeapon" in guards.get("GoodieRoomSwitch",""))
    check("RadioDoor guards shoot-only",
          "qObjIsPlayerWeapon" in guards.get("RadioDoorSwitch1","") and
          "qObjIsPlayerOrPlayerWeapon" not in guards.get("RadioDoorSwitch1",""))

    print("== S2 poc textures/clips ==")
    import UnityPy
    env = UnityPy.load(r"C:\ProgramData\Revival\Overload\poc\windows\poc")
    tex=set(); clips=set()
    for o in env.objects:
        if o.type.name in ("Texture2D","AudioClip"):
            try: nm=o.read().m_Name.lower()
            except Exception: continue
            (tex if o.type.name=="Texture2D" else clips).add(nm)
    for t in ["prop_tex_warning1","prop_tex_greycap","prop_tex_antlite000",
              "prop_tex_switchcautionstripe","prop_tex_tugmagnet"]:
        check("poc texture "+t, t in tex)
    check("poc clip AmbSwitch3", "ambswitch3" in clips)
    missing = [t for t in ["blueplasma","cedlogobiege","metalpanel02x",
               "metalpanel06x","metalpanel07x","p-covfloor3"]
               if "prop_tex_"+t not in tex and t not in tex]
    check("missing texture earmark list exact (6)",
          len(missing)==6, str(missing))

    print("== S3 DLL harness ==")
    if not dll or not base:
        check("dll args given", False, "--dll and --base-dll required")
    else:
        csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
        src = REPO/"tools"/"verify_l3_switches_dec22_harness.cs"
        with tempfile.TemporaryDirectory() as td:
            exe = Path(td)/"harness.exe"
            r = subprocess.run([csc,"/nologo","/out:"+str(exe),str(src)],
                               capture_output=True,text=True)
            check("harness compiles", r.returncode==0,(r.stdout+r.stderr)[-400:])
            if r.returncode==0:
                for path,label,want in ((dll,"built",0),(base,"BAD base",1)):
                    stage=Path(td)/label.replace(" ","_"); stage.mkdir()
                    staged=stage/"GameMod.dll"
                    staged.write_bytes(Path(path).read_bytes())
                    harmony=Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\0Harmony.dll")
                    if harmony.exists():
                        (stage/"0Harmony.dll").write_bytes(harmony.read_bytes())
                    r=subprocess.run([str(exe),str(staged)],capture_output=True,text=True)
                    print(r.stdout[-2000:])
                    check("harness %s DLL rc"%label,(r.returncode==0)==(want==0),
                          "rc=%d"%r.returncode)
    print("== S4 DLL strings ==")
    if dll and base:
        built = Path(dll).read_bytes(); based = Path(base).read_bytes()
        for s in ["D3SwitchGraft","preloaded","bump"]:
            check("built DLL has "+s,
                  s.encode("utf-16le") in built)
        check("BAD base DLL lacks D3SwitchGraft",
              "D3SwitchGraft".encode("utf-16le") not in based)
    print("FAILS: %d"%len(FAILS))
    for f in FAILS: print("  FAIL "+f)
    return 0 if not FAILS else 1
if __name__=="__main__":
    sys.exit(main())
