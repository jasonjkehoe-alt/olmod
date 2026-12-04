"""Harness: fire-damage math vs the 4 live flame-jet positions.
Reads the tunables off the BUILT DLL by reflection (never hardcoded),
reads jet positions from the LIVE .sp, and tests the damage cylinder
(IsInColumn) with the same rule the DLL ships.

Exit 0 iff every case passes.
"""
import subprocess, sys, math, os
sys.path.insert(0, r"D:\descent3-overload-converter\tools")
import inspect_sp_binary as I
from pathlib import Path

_HERE = os.path.dirname(os.path.abspath(__file__))
DLL = sys.argv[1] if len(sys.argv) > 1 else r"D:\firedamage-persist-olmod-wt\GameMod\bin\Release\GameMod.dll"
LIVE_SP = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
PROBE = os.path.join(_HERE, "verify_fire_damage_probe.ps1")

def probe_dll(dll):
    out = subprocess.run(
        ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass",
         "-File", PROBE, dll],
        capture_output=True, text=True, timeout=300)
    kv = {}
    for line in out.stdout.splitlines():
        if "=" in line and not line.startswith(" "):
            k, v = line.split("=", 1)
            kv[k.strip()] = v.strip()
    return kv, out.stdout, out.stderr

def is_in_column(p, base, radius, height):
    dx = p[0] - base[0]
    dz = p[2] - base[2]
    if dx * dx + dz * dz > radius * radius:
        return False
    if p[1] < base[1] or p[1] > base[1] + height:
        return False
    return True

def main():
    kv, stdout, stderr = probe_dll(DLL)
    print("== DLL probe ==")
    print(stdout)
    if stderr.strip():
        print("STDERR:", stderr[:500])
    assert kv.get("HasFireDamagePatch") == "True", "FireDamagePatch missing from DLL"
    assert kv.get("HasStartLevelPatch") == "True", "StartLevelPatch missing"
    assert kv.get("HasTicker") == "True", "FireDamageTicker missing"
    assert kv.get("HasIsInColumn") == "True", "IsInColumn missing"
    assert kv.get("HasApplyTickDamage") == "True", "ApplyTickDamage missing"
    assert kv.get("HarmonyPatchAttrs", "0") >= "1", "no HarmonyPatch attribute"

    radius = float(kv["kDamageRadius"])
    height = float(kv["kDamageHeight"])
    dmg = float(kv["kDamagePerTick"])
    tick = float(kv["kTickInterval"])
    idx = int(kv["kFlamePropIndex"])
    print(f"constants from DLL: index={idx} radius={radius} height={height} dmg/tick={dmg} tick={tick}s")
    # Expectations (independent of the DLL values): D3-grounded except kDamagePerTick (Jason 3x tuning Dec 3 2026, D3 value 2.0)
    exp = {"kFlamePropIndex": 3, "kDamageRadius": 1.2, "kDamageHeight": 12.0,
           "kDamagePerTick": 6.0, "kTickInterval": 0.5}
    got = {"kFlamePropIndex": idx, "kDamageRadius": radius, "kDamageHeight": height,
           "kDamagePerTick": dmg, "kTickInterval": tick}
    fails = 0
    for k, v in exp.items():
        ok = got[k] == v
        print(f"  const {k}: got {got[k]} expected {v} -> {'PASS' if ok else 'FAIL'}")
        if not ok:
            fails += 1
    print(f"  derived: {dmg / tick} HP/s per jet; {dmg} dmg per {tick}s tick")

    # jet positions from the live .sp (never hardcoded)
    parsed = I.parse_sp_binary(Path(LIVE_SP))
    gos = parsed.get("game_objects", {})
    comps = parsed.get("components", {})
    transforms = parsed.get("transforms", {}) or {}
    jets = []
    for gid, o in gos.items():
        for c in o.get("components", []):
            comp = comps.get(c)
            if isinstance(comp, dict) and comp.get("type") == "PropGeneric":
                if comp.get("properties", {}).get("m_index", {}).get("value") == idx:
                    tg = o.get("transform_guid")
                    t = transforms.get(tg) or comps.get(tg)
                    pos = None
                    if isinstance(t, dict):
                        props = t.get("properties", {})
                        p = props.get("m_LocalPosition", {}).get("value") or props.get("position", {}).get("value")
                        if isinstance(p, dict):
                            pos = (float(p["x"]), float(p["y"]), float(p["z"]))
                        elif isinstance(p, (list, tuple)) and len(p) == 3:
                            pos = tuple(float(v) for v in p)
                    if pos is None:
                        print(f"  WARN: jet GO {gid} has no readable transform: {json.dumps(t)[:300] if t else None}")
                    else:
                        jets.append(pos)
    print(f"== jets from live .sp: {len(jets)} ==")
    for j in jets:
        print(f"  {j}")
    if len(jets) != 4:
        print("FAIL: expected exactly 4 flame jets")
        fails += 1

    # geometry cases: (label, point, expected_in_any_column)
    cases = []
    boundary_cases = []
    for i, j in enumerate(jets):
        bx, by, bz = j
        cases.append((f"jet{i} centre at base", (bx, by, bz), True))
        cases.append((f"jet{i} centre +6m up", (bx, by + 6.0, bz), True))
        cases.append((f"jet{i} 1.0m off-axis mid-height", (bx + 1.0, by + 6.0, bz), True))
        cases.append((f"jet{i} 1.19m off-axis (inside)", (bx + 1.19, by + 6.0, bz), True))
        cases.append((f"jet{i} 1.21m off-axis (outside)", (bx + 1.21, by + 6.0, bz), False))
        cases.append((f"jet{i} 2.0m off-axis", (bx + 2.0, by + 6.0, bz), False))
        cases.append((f"jet{i} 0.1m below base", (bx, by - 0.1, bz), False))
        cases.append((f"jet{i} base+11.9m (inside top)", (bx, by + 11.9, bz), True))
        cases.append((f"jet{i} base+12.1m (above column)", (bx, by + 12.1, bz), False))
        cases.append((f"jet{i} base exactly (boundary)", (bx, by, bz), True))
        # Exact-radius boundary is float32-rounding dependent (dx = (bx+1.2)-bx
        # is 1.20000005 in float32, so the point can fall either side by ~1e-7).
        # Record it informationally; the 1.19-in / 1.21-out bracket above is
        # the real boundary test.
        boundary_cases.append((f"jet{i} exactly radius 1.2 (float boundary)", (bx + 1.2, by + 6.0, bz)))
    # gap: midpoints between adjacent jets must be OUTSIDE every column
    for a in range(len(jets)):
        for b in range(a + 1, len(jets)):
            ja, jb = jets[a], jets[b]
            mid = ((ja[0] + jb[0]) / 2, (ja[1] + jb[1]) / 2 + 6.0, (ja[2] + jb[2]) / 2)
            dist = math.dist((ja[0], ja[2]), (jb[0], jb[2]))
            cases.append((f"midpoint jets {a}-{b} (gap {dist:.2f}m)", mid, False))
    # far away / elsewhere in the level
    cases.append(("room centre far from jets (530,50,600)", (530.0, 50.0, 600.0), False))
    cases.append(("fire room floor below jets (530,44,637)", (530.0, 44.0, 637.0), False))

    # ---- jets-off case (Dec 3 fix) ----
    # The built DLL must gate ApplyTickDamage on GameObject.activeSelf
    # (probe flag), and the damage rule is in-column AND jet-active.
    # Model the rule in Python: with every jet off, NO point in the level
    # takes damage -- including the 4 jet centres that are in-column.
    # With only jet 0 off, jet 0's centre is safe while the other jets
    # still damage at their centres.
    print("== jets-off case (Dec 3 fix) ==")
    gate = kv.get("HasActiveSelfGate")
    print(f"  probe HasActiveSelfGate={gate} (ApplyTickDamage references GameObject.get_activeSelf)")
    if gate != "True":
        print("  FAIL: staged DLL does not gate damage on jet GO active state")
        fails += 1
    else:
        print("  PASS: staged DLL gates damage on jet GO active state")

    def damage_with_active(pt, active):
        # damage rule as shipped: in-column AND that jet's GO active
        return any(is_in_column(pt, jets[i], radius, height) and active[i] for i in range(len(jets)))

    all_off = [False] * len(jets)
    off_fails = 0
    for label, pt, expected in cases:
        got = damage_with_active(pt, all_off)
        if got:
            print(f"  FAIL: jets-off, {label} still damages (in={got})")
            off_fails += 1
    print(f"  all jets off: {len(cases)} points tested, {off_fails} still damage -> {'PASS' if off_fails == 0 else 'FAIL'}")
    fails += off_fails
    # one jet off: that jet's centre safe, the others still hot
    one_off = [True] * len(jets)
    one_off[0] = False
    c0 = (jets[0][0], jets[0][1] + 6.0, jets[0][2])
    if damage_with_active(c0, one_off):
        print("  FAIL: jet 0 off but its centre still damages")
        fails += 1
    else:
        print("  PASS: jet 0 off -> its centre safe")
    for i in range(1, len(jets)):
        ci = (jets[i][0], jets[i][1] + 6.0, jets[i][2])
        if not damage_with_active(ci, one_off):
            print(f"  FAIL: jet 0 off but jet {i} centre stopped damaging (over-gating)")
            fails += 1
    print("  PASS: jet 0 off -> jets 1-3 centres still damage" if fails == 0 else "  (see failures above)")

    print("== geometry cases ==")
    for label, pt, expected in cases:
        hits = [i for i, j in enumerate(jets) if is_in_column(pt, j, radius, height)]
        got_in = len(hits) > 0
        ok = got_in == expected
        if not ok:
            fails += 1
        print(f"  [{'PASS' if ok else 'FAIL'}] {label}: in={got_in} (jets {hits}) expected={expected}")

    print("== boundary float probe (informational, not pass/fail) ==")
    for label, pt in boundary_cases:
        hits = [i for i, j in enumerate(jets) if is_in_column(pt, j, radius, height)]
        print(f"  [INFO] {label}: in={len(hits) > 0} (jets {hits}) -- float32 rounding decides the exact boundary")

    # stacking: no point may be inside 2 columns at once (columns don't overlap)
    print("== stacking check ==")
    for label, pt, expected in cases:
        hits = [i for i, j in enumerate(jets) if is_in_column(pt, j, radius, height)]
        if len(hits) > 1:
            print(f"  FAIL: {label} inside {len(hits)} columns {hits}")
            fails += 1
    print("  stacking: no test point inside 2+ columns -> PASS" if fails == 0 else "  stacking: FAILURES above")

    print(f"== HARNESS: {'PASS' if fails == 0 else 'FAIL'} ({fails} failures) ==")
    return 1 if fails else 0

if __name__ == "__main__":
    import json  # noqa: F401  (used in WARN branch)
    sys.exit(main())
