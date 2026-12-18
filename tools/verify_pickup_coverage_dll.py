#!/usr/bin/env python3
"""Pickup coverage DLL verifier (Dec 18 2026).

Drives the built DLL's pure decision tables (D3PickupCoverage
DecideSpec/DecideCount/ConverterEnergySpent, PickupMatch
DecideAccept/Match) through the harness against ACTUAL live
sidecar pickup records L1-L5, plus bad controls (unknown /
globe / quad identities, cross-bind cluster, displaced
record, converter floor/full). Control: the live DLL must
lack the types entirely (NOTYPE) -- decision table absent
pre-fix, so a pass cannot be circular.

Usage: verify_pickup_coverage_dll.py <built-dll> <live-dll>
"""
import json, os, subprocess, sys, tempfile

FAILS = []
def check(name, ok, detail=""):
    print("  %-58s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok:
        FAILS.append(name)

# Expected coverage counts per level from live sidecars
# (recon census Dec 18 2026; identity -> spec id).
EXPECTED = {
    "d3_sp_level01": {"cloak": 1, "invisiblepowerup": 1,
                      "invulnerability": 1,
                      "buddyextinguisher": 1,
                      "buddyantivirus": 1, "superlaser": 1},
    "d3_sp_level02": {"cloak": 3, "invulnerability": 2,
                      "buddyextinguisher": 1, "buddyspeed": 1,
                      "vauss": 2, "superlaser": 1},
    "d3_sp_level03": {"cloak": 2, "invisiblepowerup": 1,
                      "invulnerability": 1, "datacartridge": 2,
                      "buddyextinguisher": 1, "buddyassist": 1,
                      "gunboy": 2, "napalm": 1, "vauss": 2,
                      "superlaser": 2},
    "d3_sp_level04": {"cloak": 3, "invisiblepowerup": 1,
                      "invulnerability": 3, "chaff": 4,
                      "datacartridge": 1,
                      "buddyextinguisher": 1, "buddyassist": 1,
                      "buddyspeed": 1, "proxminepowerup": 2,
                      "seeker3pack": 2, "napalm": 2,
                      "plasma": 1, "vauss": 3, "superlaser": 3},
    "d3_sp_level05": {"cloak": 1, "invulnerability": 2,
                      "converter": 1, "fullmap": 1,
                      "buddyantivirus": 2, "buddywingnut": 3,
                      "proxminepowerup": 3, "gunboy": 18,
                      "napalm": 1, "plasma": 1, "vauss": 2,
                      "superlaser": 2},
}
EXPECTED_SPECS = 27

def main():
    built, live = sys.argv[1], sys.argv[2]
    here = os.path.dirname(os.path.abspath(__file__))
    harness_src = os.path.join(
        here, "verify_pickup_coverage_harness.cs")
    managed = (r"C:\Program Files (x86)\Steam\steamapps"
               r"\common\Overload\Overload_Data\Managed")
    csc = (r"C:\Windows\Microsoft.NET\Framework64"
           r"\v4.0.30319\csc.exe")
    tmp = tempfile.mkdtemp(prefix="pickcov_verify_")
    probe = os.path.join(tmp, "harness.exe")
    r = subprocess.run(
        [csc, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(managed,
                                      "UnityEngine.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.CoreModule.dll"),
         harness_src],
        capture_output=True, text=True, errors="replace")
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-300:])
    if r.returncode != 0:
        print("VERIFY FAILS: %d" % len(FAILS))
        return 1

    # Actual sidecar records.
    base = r"C:\ProgramData\Revival\Overload"
    records = os.path.join(tmp, "records.txt")
    totals = {}
    with open(records, "w") as fh:
        for tag in sorted(EXPECTED):
            side = json.load(open(os.path.join(
                base, tag + "-sidecar.json")))
            totals[tag] = len(side["pickups"])
            for p in side["pickups"]:
                fh.write("%s|%s|%s\n" % (
                    tag, p.get("d3_name") or "<null>",
                    p.get("d3_ammo_count") or 0))

    def run(dll):
        r = subprocess.run([probe, dll, records],
                           capture_output=True, text=True,
                           errors="replace", timeout=300)
        return r.stdout + r.stderr

    out_live = run(live)
    check("live DLL control lacks coverage types (NOTYPE)",
          "NOTYPE" in out_live,
          [l for l in out_live.splitlines()
           if "NOTYPE" in l][:1])

    out = run(built)
    check("built DLL has coverage types", "NOTYPE" not in out)
    specs = [l for l in out.splitlines()
             if l.startswith("SPEC ")]
    check("spec table size", len(specs) == EXPECTED_SPECS,
          "%d specs" % len(specs))
    for line in specs:
        print("   " + line)
    counts = {}
    for line in out.splitlines():
        if line.startswith("COUNT "):
            _, level, spec_id, n = line.split()
            counts.setdefault(level, {})[spec_id] = int(n)
    for tag in sorted(EXPECTED):
        got = {k: v for k, v in counts.get(tag, {}).items()
               if k != "null"}
        check(tag + " coverage counts == sidecar census",
              got == EXPECTED[tag],
              "got=%s want=%s" % (got, EXPECTED[tag]))
        total = sum(counts.get(tag, {}).values())
        check(tag + " every record decided (incl null)",
              total == totals[tag],
              "%d/%d" % (total, totals[tag]))
    checks = [l for l in out.splitlines()
              if l.startswith("CHECK ")]
    for line in checks:
        print("   " + line)
    bad = [l for l in checks if " FAIL " in l]
    check("harness decision checks all pass",
          "HARNESS FAILS: 0" in out and not bad,
          bad[:3])
    print("VERIFY FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
