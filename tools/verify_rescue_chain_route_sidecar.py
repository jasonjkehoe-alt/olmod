#!/usr/bin/env python3
"""Dec 17 2026 regression: goals[10] consumer_active +
rescue_chain_route refused the whole L2 sidecar.

Drives shipped D3Sidecar.Get() (trapdoor harness) offline.
Controls:
  - old/live DLL + live L2 sidecar: REFUSED goals[10]
    consumer_active without a completion route (the bug).
  - built DLL + live L2 sidecar: loads, no REFUSED, graft
    counts in the loaded log line match the sidecar.
  - built DLL + L2 sidecar with rescue_chain removed but
    rescue_chain_route flags kept: REFUSED (bare flag lie).
  - built DLL + L2 sidecar with goal 10's
    rescue_chain_route stripped (active, route none):
    REFUSED goals[10] without a completion route.
  - built DLL + live L1/L3 sidecars: load (controls
    unchanged, rescue_chain null there).
Usage: verify_rescue_chain_route_sidecar.py <built-dll> [old-dll]
ASCII only.
"""
import copy
import json
import os
import shutil
import subprocess
import sys
import tempfile

FAILS = []


def check(name, ok, detail=""):
    print("  %-64s %s %s" % (name, "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(name)


def main():
    built = os.path.abspath(sys.argv[1])
    old = os.path.abspath(sys.argv[2]) if len(sys.argv) > 2 \
        else None
    here = os.path.dirname(os.path.abspath(__file__))
    harness = os.path.join(
        here, "verify_trapdoor_sidecar_harness.cs")
    managed = (r"C:\Program Files (x86)\Steam\steamapps"
               r"\common\Overload\Overload_Data\Managed")
    csc = (r"C:\Windows\Microsoft.NET\Framework64"
           r"\v4.0.30319\csc.exe")
    tmp = tempfile.mkdtemp(prefix="rescue_route_verify_")
    probe = os.path.join(tmp, "harness.exe")
    r = subprocess.run(
        [csc, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(
             managed, "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.CoreModule.dll"),
         "/reference:" + os.path.join(
             managed, "Newtonsoft.Json.dll"),
         harness], capture_output=True, text=True,
        errors="replace")
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-300:])
    if r.returncode != 0:
        print("VERIFY FAILS: %d" % len(FAILS))
        return 1

    base = r"C:\ProgramData\Revival\Overload"

    def run_case(dll, tag, sidecar_obj=None):
        """sidecar_obj None = live pair in place; else a
        mutated copy in tmp with a hardlinked .sp."""
        live_side = json.load(open(os.path.join(
            base, tag + "-sidecar.json")))
        seg = live_side["sp_segment_count"]
        if sidecar_obj is None:
            sp = os.path.join(base, tag + ".sp")
        else:
            d = tempfile.mkdtemp(dir=tmp)
            sp = os.path.join(d, tag + ".sp")
            try:
                os.link(os.path.join(base, tag + ".sp"), sp)
            except OSError:
                shutil.copyfile(
                    os.path.join(base, tag + ".sp"), sp)
            with open(os.path.join(
                    d, tag + "-sidecar.json"), "w") as f:
                json.dump(sidecar_obj, f)
        r = subprocess.run(
            [probe, dll, tag, sp, str(seg), "none", "none"],
            capture_output=True, text=True,
            errors="replace", timeout=300)
        return r.stdout + r.stderr, live_side

    l2 = json.load(open(os.path.join(
        base, "d3_sp_level02-sidecar.json")))
    flagged = [g["index"] for g in l2["goals"]
               if g.get("rescue_chain_route")]
    check("L2 sidecar rescue_chain_route goals present",
          flagged == [10, 12, 14, 17], str(flagged))
    check("L2 sidecar rescue_chain record present",
          isinstance(l2.get("rescue_chain"), dict))

    if old and os.path.abspath(old) != built:
        out, _ = run_case(old, "d3_sp_level02")
        check("CONTROL old DLL refuses L2 goals[10] (bug)",
              "REFUSED" in out and "goals[10]" in out and
              "without a completion route" in out and
              "RESULT null=True" in out,
              [l for l in out.splitlines()
               if "REFUSED" in l][:1])

    out, _ = run_case(built, "d3_sp_level02")
    loaded = [l for l in out.splitlines()
              if "loaded sidecar" in l]
    check("built DLL loads L2 sidecar (rescue route)",
          "RESULT null=False" in out and
          "REFUSED" not in out, loaded[:1])
    # Graft counts restored: loaded-line counts must match
    # the sidecar sections the consumers graft from.
    for label, key in (("robots", "robots"),
                       ("doors", "doors"),
                       ("glass", "glass"),
                       ("pickups", "pickups"),
                       ("consoles", "consoles")):
        n = len(l2.get(key) or [])
        check("L2 graft count %s=%d in loaded line" % (label, n),
              loaded and ("%s %d" % (label, n)) in loaded[0],
              loaded[:1])

    bad = copy.deepcopy(l2)
    bad["rescue_chain"] = None
    out, _ = run_case(built, "d3_sp_level02", bad)
    check("BAD rescue_chain removed, flags kept: refused",
          "REFUSED" in out and
          "rescue_chain_route without a rescue_chain" in out
          and "RESULT null=True" in out,
          [l for l in out.splitlines() if "REFUSED" in l][:1])

    bad2 = copy.deepcopy(l2)
    for g in bad2["goals"]:
        if g["index"] == 10:
            g.pop("rescue_chain_route", None)
    out, _ = run_case(built, "d3_sp_level02", bad2)
    check("BAD goal10 active no route at all: refused",
          "REFUSED" in out and "goals[10]" in out and
          "without a completion route" in out and
          "RESULT null=True" in out,
          [l for l in out.splitlines() if "REFUSED" in l][:1])

    bad3 = copy.deepcopy(l2)
    bad3["rescue_chain"]["goals"]["locate_max"] = \
        "Some Other Goal"
    out, _ = run_case(built, "d3_sp_level02", bad3)
    check("BAD record does not name goal10: refused",
          "REFUSED" in out and "goals[10]" in out and
          "RESULT null=True" in out,
          [l for l in out.splitlines() if "REFUSED" in l][:1])

    for tag in ("d3_sp_level01", "d3_sp_level03"):
        side = json.load(open(os.path.join(
            base, tag + "-sidecar.json")))
        check(tag + " control rescue_chain null",
              side.get("rescue_chain") is None)
        out, _ = run_case(built, tag)
        check("built DLL loads " + tag + " (control)",
              "RESULT null=False" in out and
              "REFUSED" not in out,
              [l for l in out.splitlines()
               if "loaded sidecar" in l][:1])

    print("VERIFY FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
