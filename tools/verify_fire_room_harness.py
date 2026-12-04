"""Harness driver: fire-damage ZONE math vs the 4 live flame-jet positions.
Reads jet positions from the LIVE .sp (never hardcoded), compiles the C#
harness against the BUILT DLL + UnityEngine, and runs it -- the harness
calls the shipped ComputeZone / IsInZone / IsInColumn directly.

Exit 0 iff every case passes.
"""
import subprocess, sys, os, re
sys.path.insert(0, r"D:\descent3-overload-converter\tools")
import inspect_sp_binary as I
from pathlib import Path

_HERE = os.path.dirname(os.path.abspath(__file__))
DLL = sys.argv[1] if len(sys.argv) > 1 else r"C:\Users\admin\olmod\GameMod\bin\Release\GameMod.dll"
LIVE_SP = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
EXTRA = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14"
CSC = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
SCRATCH = r"D:\temp\fire_room_harness"

def main():
    parsed = I.parse_sp_binary(Path(LIVE_SP))
    gos = parsed.get("game_objects", {})
    comps = parsed.get("components", {})
    transforms = parsed.get("transforms", {}) or {}
    jets = []
    for gid, o in gos.items():
        for c in o.get("components", []):
            comp = comps.get(c)
            if isinstance(comp, dict) and comp.get("type") == "PropGeneric":
                if comp.get("properties", {}).get("m_index", {}).get("value") == 3:
                    tg = o.get("transform_guid")
                    t = transforms.get(tg) or comps.get(tg)
                    pos = None
                    if isinstance(t, dict):
                        props = t.get("properties", {})
                        p = props.get("position", {}).get("value")
                        if isinstance(p, (list, tuple)) and len(p) == 3:
                            pos = tuple(float(v) for v in p)
                    if pos is not None:
                        jets.append(pos)
    print(f"== jets from live .sp: {len(jets)} ==")
    for j in jets:
        print(f"  {j}")
    if len(jets) != 4:
        print("FAIL: expected exactly 4 flame jets in the live .sp")
        return 1
    # independent Python-side zone expectation (cross-checks the C# result)
    cx = sum(j[0] for j in jets) / 4
    cy = sum(j[1] for j in jets) / 4
    cz = sum(j[2] for j in jets) / 4
    import math
    maxd = max(math.dist((j[0], j[2]), (cx, cz)) for j in jets)
    print(f"Python-side zone: center=({cx:.3f}, {cy:.3f}, {cz:.3f}) maxJetDist={maxd:.3f} radius(+2.0 margin)={maxd + 2.0:.3f}")

    os.makedirs(SCRATCH, exist_ok=True)
    harness_src = os.path.join(_HERE, "verify_fire_room_harness.cs")
    harness_exe = os.path.join(SCRATCH, "fire_room_harness.exe")
    unity_ref = os.path.join(MANAGED, "UnityEngine.CoreModule.dll")
    r = subprocess.run([CSC, "/nologo", "/reference:" + unity_ref,
                        "/out:" + harness_exe, harness_src],
                       capture_output=True, text=True, timeout=300)
    if r.returncode != 0:
        print("FAIL: harness compile failed:")
        print(r.stdout)
        print(r.stderr)
        return 1
    print("harness compiled OK")
    # The harness Main() uses UnityEngine.Vector3 directly, so the CLR must
    # resolve UnityEngine.CoreModule to JIT Main -- before Main's own
    # AssemblyResolve handler is registered. A copy next to the exe lets
    # default probing find it; the handler covers everything else.
    import shutil
    shutil.copy(os.path.join(MANAGED, "UnityEngine.CoreModule.dll"),
                os.path.join(SCRATCH, "UnityEngine.CoreModule.dll"))
    jet_arg = ";".join(f"{j[0]},{j[1]},{j[2]}" for j in jets)
    r = subprocess.run([harness_exe, DLL, MANAGED, EXTRA, jet_arg],
                       capture_output=True, text=True, timeout=300)
    print(r.stdout)
    if r.stderr.strip():
        print("STDERR:", r.stderr[:1000])
    m = re.search(r"SUMMARY: pass=(\d+) fail=(\d+)", r.stdout)
    if m:
        print(f"HARNESS: pass={m.group(1)} fail={m.group(2)}")
    if r.returncode != 0:
        print(f"FAIL: harness rc={r.returncode}")
        return 1
    # cross-check: the C# zone numbers must match the Python-side ones
    cm = re.search(r"zone center=\((-?[\d.]+), (-?[\d.]+), (-?[\d.]+)\) radius=([\d.]+)", r.stdout)
    if not cm:
        print("FAIL: could not parse C# zone numbers from harness output")
        return 1
    ccx, ccy, ccz, cr = float(cm.group(1)), float(cm.group(2)), float(cm.group(3)), float(cm.group(4))
    if abs(ccx - cx) > 0.01 or abs(ccy - cy) > 0.01 or abs(ccz - cz) > 0.01 or abs(cr - (maxd + 2.0)) > 0.01:
        print(f"FAIL: C# zone center=({ccx},{ccy},{ccz}) radius={cr} != Python center=({cx:.3f},{cy:.3f},{cz:.3f}) radius={maxd + 2.0:.3f}")
        return 1
    print("C# zone numbers match the independent Python computation -- PASS")
    print("== HARNESS: PASS ==")
    return 0

if __name__ == "__main__":
    sys.exit(main())
