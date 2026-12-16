#!/usr/bin/env python3
"""Dec 16 2026: pickups role player_secondary refused whole sidecar.

Drives shipped D3Sidecar.Get() (trapdoor harness) against the LIVE
level/sidecar pairs. Control: pre-fix live DLL must REFUSE naming
player_secondary. Fixed DLL must load both levels (L1 pits 3).
Usage: verify_sidecar_pickup_roles.py <built-dll> <live-dll>
"""
import json, os, subprocess, sys, tempfile
FAILS=[]
def check(name, ok, detail=""):
    print("  %-60s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def main():
    built, live = sys.argv[1], sys.argv[2]
    here = os.path.dirname(os.path.abspath(__file__))
    harness = os.path.join(here, "verify_trapdoor_sidecar_harness.cs")
    managed = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
    csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    tmp = tempfile.mkdtemp(prefix="role_verify_")
    probe = os.path.join(tmp, "harness.exe")
    r = subprocess.run([csc, "/nologo", "/out:"+probe,
        "/reference:"+os.path.join(managed,"Assembly-CSharp.dll"),
        "/reference:"+os.path.join(managed,"UnityEngine.dll"),
        "/reference:"+os.path.join(managed,"UnityEngine.CoreModule.dll"),
        "/reference:"+os.path.join(managed,"Newtonsoft.Json.dll"),
        harness], capture_output=True, text=True, errors="replace")
    check("harness compiles", r.returncode==0, (r.stdout+r.stderr)[-300:])
    for tag, want_pits in (("d3_sp_level01",3),("d3_sp_level02",0)):
        base = r"C:\ProgramData\Revival\Overload"
        sp = os.path.join(base, tag+".sp")
        side = json.load(open(os.path.join(base, tag+"-sidecar.json")))
        seg = side["sp_segment_count"]
        roles = [p.get("role") for p in side["pickups"]]
        check(tag+" sidecar has player_secondary pickups",
              roles.count("player_secondary")>0, str(roles.count("player_secondary")))
        for label, dll in (("live-control",live),("built",built)):
            r = subprocess.run([probe, dll, tag, sp, str(seg), "none", "none"],
                capture_output=True, text=True, errors="replace", timeout=300)
            out = r.stdout + r.stderr
            if label=="live-control":
                check(tag+" live DLL refuses player_secondary (control)",
                      "REFUSED" in out and "player_secondary" in out
                      and "RESULT null=True" in out,
                      [l for l in out.splitlines() if "REFUSED" in l][:1])
            else:
                check(tag+" built DLL loads sidecar",
                      "RESULT null=False" in out and "REFUSED" not in out,
                      [l for l in out.splitlines() if l.startswith("LOG ")][:2])
                check(tag+" built DLL pit count",
                      ("DATA PitCount=%d"%want_pits) in out)
    print("VERIFY FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0
if __name__=="__main__":
    sys.exit(main())
