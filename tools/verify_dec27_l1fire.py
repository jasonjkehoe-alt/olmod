"""Dec27 L1 fire-room verifier. Independent simulation from live sidecar
data (not the fix's own sampling): old owners vs new owners.
Old: Observe toggles any event on route proximity/damage (guards ignored);
     FireDamage gate = jet activeSelf (True from load until both switches
     destroyed via stock DEACTIVATE).
New: flag/var-guarded events defer to ScriptState; damage gate = tracked
     fire spewer state.
Bad control = live DLL must lack the new helpers/log strings.
Control = L2 AcidVat (qObjType guard) + L1 steam (unguarded) + trap ON
     (guard=1) must still be observation-allowed."""
import json, sys, hashlib, pathlib
fails=[]
def check(name,cond,detail=""):
    print(("PASS " if cond else "FAIL ")+name+(" "+detail if detail else ""))
    if not cond: fails.append(name)

def allowed_new(guard,route):
    g=(guard or "").strip()
    if g in ("","1","true","True"): return True
    if "qUserFlag" in g or "qUserVar" in g: return False
    if "qObjIsPlayerWeapon" in g and route!="object_damage": return False
    return True

side=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01-sidecar.json"
d=json.load(open(side,encoding="utf-8"))
fire=[r for r in d["spewers"] if r.get("fire")]
check("L1 fire records 8 (4 visual+4 real)",len(fire)==8,str(len(fire)))
check("initial_on all False",all(not r["initial_on"] for r in fire))
off_events=[e for r in fire for e in r["events"] if not e["on"]]
on_events=[e for r in fire for e in r["events"] if e["on"]]
check("OFF events 24 all flag-guarded",len(off_events)==24 and all("qUserFlag" in e["guard"] for e in off_events))
check("ON events 8 guard=1 trap",len(on_events)==8 and all(e["guard"]=="1" for e in on_events))

# --- simulate sequence: load -> in zone pre-trap -> trap -> near 1 switch
#     -> shoot switch1 -> shoot switch2 (ScriptState spew_off) ---
# state: visual_on, jet_activeSelf, scriptstate_off
def simulate(new):
    visual=False; jet_active=True; log=[]
    def damage(): return visual if new else jet_active
    log.append(("pre-trap in zone: flames OFF, damage?",damage()))
    visual=True  # trap ON observed both ways
    log.append(("after trap: flames ON, damage?",damage()))
    # fly near LeftFireSwitch: Observe object_proximity OFF event
    e=[x for x in off_events if x["name"]=="LeftFireSwitch"][0]
    if (allowed_new(e["guard"],"object_proximity") if new else True):
        visual=False
    log.append(("near 1 switch (no shot): flames on?",visual,"damage?",damage()))
    # shoot switch1: object_damage Observe + ScriptState flag2 only, no spew_off
    if (allowed_new(e["guard"],"object_damage") if new else True):
        visual=False
    log.append(("after switch1 shot: flames on?",visual,"damage?",damage()))
    # shoot switch2: ScriptState guard flag2&&flag3 passes -> spew_off;
    # stock ON_COUNT(2) DEACTIVATE -> jet_active=False
    visual=False; jet_active=False
    log.append(("after switch2 shot: flames on?",visual,"damage?",damage()))
    return log

old=simulate(False); new=simulate(True)
print("OLD (live behaviour):"); [print("  ",x) for x in old]
print("NEW (staged):"); [print("  ",x) for x in new]
check("BAD CONTROL reproduces symptom: old damage pre-trap flames off",old[0][1]==True)
check("BAD CONTROL reproduces symptom: old flames off near 1 switch, damage on",old[2][1]==False and old[2][3]==True)
check("NEW no damage pre-trap",new[0][1]==False)
check("NEW damage after trap",new[1][1]==True)
check("NEW flames stay on near 1 switch + damage on",new[2][1]==True and new[2][3]==True)
check("NEW flames stay on after switch1 + damage on",new[3][1]==True and new[3][3]==True)
check("NEW flames off + no damage after switch2",new[4][1]==False and new[4][3]==False)

# controls: same allowed_new check on known-good triggers
l2=json.load(open(side.replace("level01","level02"),encoding="utf-8"))
acid=[e for r in l2["spewers"] for e in r["events"]]
check("CONTROL L2 AcidVat events still observation-allowed",
      len(acid)>0 and all(allowed_new(e["guard"],rt) for e in acid for rt in e["routes"]),
      str([(e["name"],e["guard"][:40]) for e in acid]))
steam=[r for r in d["spewers"] if not r.get("fire")]
sev=[e for r in steam for e in r["events"]]
check("CONTROL L1 steam events still observation-allowed",
      all(allowed_new(e["guard"],rt) for e in sev for rt in e["routes"]),str(len(sev)))
check("CONTROL trap ON still observation-allowed",
      all(allowed_new(e["guard"],"trigger_proximity") for e in on_events))

# DLL bad control / staged presence
live=pathlib.Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll").read_bytes()
staged=pathlib.Path(r"D:\dec27-l1fire-olmod-wt\GameMod\bin\Release\GameMod.dll").read_bytes()
for needle in [b"ObservationAllowed",b"FireZoneLive",b"fire spewers OFF"]:
    check("BAD CONTROL live DLL lacks "+needle.decode(),needle not in live and needle.decode().encode("utf-16le") not in live)
    check("staged DLL has "+needle.decode(),needle in staged or needle.decode().encode("utf-16le") in staged)
print("live sha256",hashlib.sha256(live).hexdigest(),len(live))
print("staged sha256",hashlib.sha256(staged).hexdigest(),len(staged))
print("FAILS",len(fails),fails)
sys.exit(1 if fails else 0)
