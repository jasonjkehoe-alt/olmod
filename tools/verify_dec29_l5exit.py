#!/usr/bin/env python3
"""Dec 29 L5 exit-timer verifier (independent).
Usage: verify_dec29_l5exit.py <staged_dll> <live_dll> <harness_exe>
       <grafted_sidecar_dir> <live_sidecar_dir> <olmod_src_dir>
Bad control = live DLL must FAIL harness; live sidecars must
lack chain_id (graft is the fix)."""
import glob
import json
import os
import subprocess
import sys

staged, live, harness, grafted, livedir, src = sys.argv[1:7]
fails = 0


def check(name, ok, detail=""):
    global fails
    print(("PASS " if ok else "FAIL ") + name + " " + detail)
    if not ok:
        fails += 1


for label, dll in (("staged", staged), ("live-bad", live)):
    r = subprocess.run([harness, dll], capture_output=True, text=True)
    print("== harness", label, dll, "rc", r.returncode)
    print(r.stdout.strip())
    if label == "staged":
        check("harness staged FAILS0", r.returncode == 0)
    else:
        check("harness live bad-control FAILS>0", r.returncode != 0)

# Source checks
ss = open(os.path.join(src, "ScriptState.cs"), encoding="utf-8").read()
check("ctr counted-blocks", "CountedBlocks" in ss and
      "ctrblock" in ss)
check("chain cancel on arming skip",
      "downstream" in ss and "ChainId" in ss)
sc = open(os.path.join(src, "D3Sidecar.cs"), encoding="utf-8").read()
check("sidecar chain_id parse", '"chain_id"' in sc)

# Sidecar census: grafted carry chain_id, live do not; L5 chain exact
def census(d):
    per = {}
    for f in sorted(glob.glob(os.path.join(d, "*-sidecar.json"))):
        data = json.load(open(f, encoding="utf-8"))
        acts = (data.get("script_state") or {}).get("actions") or []
        per[os.path.basename(f)] = sum(
            1 for a in acts if (a.get("extra") or {}).get("chain_id"))
    return per


g, l = census(grafted), census(livedir)
print("grafted chain_id per level", g)
print("live chain_id per level", l)
check("grafted all 15 tagged", len(g) == 15 and all(v > 0 for v in g.values()),
      "total=%d" % sum(g.values()))
check("live bad-control untagged", sum(l.values()) == 0)
d5 = json.load(open(os.path.join(
    grafted, "d3_sp_level05-sidecar.json"), encoding="utf-8"))
chain = [(a["script"], a["fn"], a["at_s"])
         for a in d5["script_state"]["actions"]
         if (a.get("extra") or {}).get("chain_id") == "script004_timer2"]
print("L5 script004_timer2 chain", chain)
check("L5 defend chain stages",
      (4, "aSetLevelTimer", 0.0) in chain and
      (69, "aSetLevelTimer", 720.0) in chain and
      (29, "aTimerShow", 780.0) in chain and
      (39, "aFadeWhiteAndEndlevel", 810.0) in chain)
print("FAILS", fails)
sys.exit(0 if fails == 0 else 1)
