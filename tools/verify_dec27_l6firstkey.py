import json, os, re, sys
# usage: verify_dec27_l6firstkey.py <staged_dir> <olmod_wt> [dll]
staged, olmod = sys.argv[1], sys.argv[2]
dll = sys.argv[3] if len(sys.argv) > 3 else os.path.join(staged, "GameMod.dll")
fails = []
def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + (" " + str(detail) if detail else ""))
    if not ok: fails.append(name)
def ev(e, diff=0, vars=None):
    vars = vars or {}
    if e is None: return None
    k = e.get("kind")
    if k == "const": return e["value"]
    if k == "var": return vars.get(e["index"], 0)
    if k == "difficulty": return diff
    if k == "ctr": return vars.get(("ctr", e["index"]), 0)
    if k == "add": return ev(e["a"], diff, vars) + ev(e["b"], diff, vars)
    if k == "sub": return ev(e["a"], diff, vars) - ev(e["b"], diff, vars)
    if k == "mul": return ev(e["a"], diff, vars) * ev(e["b"], diff, vars)
    if k == "div":
        b = ev(e["b"], diff, vars); return ev(e["a"], diff, vars) / b if b else 0
    return None
VALUE_OPS = ("var_set","flag_set","mission_flag_set","mission_level_flag_set",
             "mission_secret_flag_set","set_shields","apply_damage",
             "viewer_shake","shake_area")
total_expr = 0; missing = []
for lvl in range(1, 16):
    p = os.path.join(staged, "d3_sp_level%02d-sidecar.json" % lvl)
    if not os.path.exists(p): continue
    d = json.load(open(p))
    for a in d.get("script_state", {}).get("actions", []):
        if a.get("op") in VALUE_OPS and a.get("consumer_active") and a.get("value") is None:
            if (a.get("extra") or {}).get("value_expr"): total_expr += 1
            else: missing.append((lvl, a["script"], a["op"], a["args"][:80]))
check("no active null-value without value_expr", not missing, missing[:8])
check("value_expr census >=25", total_expr >= 25, total_expr)
d6 = json.load(open(os.path.join(staged, "d3_sp_level06-sidecar.json")))
for sid in (29, 30):
    rows = [a for a in d6["script_state"]["actions"] if a["script"] == sid]
    var15 = [a for a in rows if a["fn"] == "aUserVarSet" and a["index"] == 15][0]
    expr = (var15.get("extra") or {}).get("value_expr")
    check("L6 script%d var15 expr" % sid, expr is not None, var15["args"][:60])
    for diff, want in ((0,60),(1,50),(2,40),(4,20)):
        check("L6 script%d var15 diff%d=%d" % (sid,diff,want), ev(expr,diff)==want, ev(expr,diff))
    timers = [a for a in rows if a["fn"]=="aSetLevelTimer"]
    check("L6 script%d timer3 delay var15" % sid,
          ev((timers[0].get("extra") or {}).get("delay_expr"),0,{15:60})==60)
    check("L6 script%d timer4 delay var15-3" % sid,
          ev((timers[1].get("extra") or {}).get("delay_expr"),0,{15:60})==57)
src = open(os.path.join(olmod,"GameMod","ScriptState.cs"),encoding="utf-8",errors="replace").read()
side = open(os.path.join(olmod,"GameMod","D3Sidecar.cs"),encoding="utf-8",errors="replace").read()
check("src EvalExpr difficulty", '"difficulty"' in src and "store.Difficulty" in src)
check("src var_set evals ValueExpr", "ValueExpr" in src)
check("src timer ArmedTimers evals DelayExpr", "float delay = a.DelayExpr" in src and "ArmedTimers[a.TimerId] = now + delay" in src)
check("src FormatHud %.0f", '"%.0f"' in src or "'%.0f'" in src or '%.0f' in src.split("FormatHudMessage")[1][:2000])
check("src store Difficulty from game", "CurrentDifficulty" in src and ".Difficulty =" in src)
check("sidecar parses value_expr", '"value_expr"' in side)
check("sidecar derivable mirror value_expr", side.count("ValueExpr") >= 3, side.count("ValueExpr"))
if os.path.exists(dll):
    blob = open(dll,"rb").read()
    check("dll string value_expr", b"value_expr" in blob or "value_expr".encode("utf-16-le") in blob)
print("FAILS:", len(fails), fails)
sys.exit(1 if fails else 0)
