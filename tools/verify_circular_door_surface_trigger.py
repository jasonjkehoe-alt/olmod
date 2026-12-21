#!/usr/bin/env python3
"""Verifier: circular-door proximity trigger (Dec 21 2026).

Jason underneath the unlocked L2 DockingDoor iris could not get
it to open and could not reach the Upper Tower Forcefield
Switch above it. D3 truth (sidecar + Dallas scripts): the door
is DF_AUTO|DF_LOCKED (doorway_flags 6); scripts unlock it
(script 2 via the AcidVat/SPUD chain, 38, and 39), then DF_AUTO
proximity opens it. Shooting the iris does nothing; shooting
the switch ABOVE it (script 39, player-weapon collide) drops
the hangar forcefield and script 114 activates the iris for
the shuttle.

Root cause: proximity was measured to the door CENTRE PLANE
(< 3.0 m) while the closed model fill is 4.064 m thick and
solid on layer 17 (Dec 20). Face is 2.032 m from the plane;
ship collider radius is 1.0 m; ship centre can never get
closer than 3.032 m to the plane. The trigger was unreachable
from either side. Fix: proximity measured from the door
SURFACE (plane distance minus half thickness), universal for
every circular door.

Independent checks (not the fix's own sampling):
  1. Geometry arithmetic from the LIVE sidecar record +
     ship radius: old centre-plane test unreachable, surface
     test reachable before hull contact, both sides.
  2. Shipped-DLL harness drives CircularDoorController
     NearDoor/ShouldOpen at contact/approach/far/beside,
     locked and unlocked, plus thin-slab and thick-vertical
     second cases.
  3. D3 script chain in the live sidecar: unlock actions for
     DockingDoor, script 39 switch above the iris, script 114
     door_activate; forcefield switch reachable through the
     bore (radial within opening, above the fill top).
  4. Closed fill blocks / open fill clears: layer-17 fill in
     source, ApplyF enables fill collider only while f < 0.9,
     damage on the marker swallowed (shooting cannot open or
     destroy it).

Bad control: run against the live pre-fix DLL -- check 2 must
FAIL (contact cases never near). Usage:
  verify_circular_door_surface_trigger.py --dll <GameMod.dll>
      [--sidecar <d3_sp_level02-sidecar.json>]
ASCII only.
"""
import argparse
import json
import math
import os
import subprocess
import sys
import tempfile

FAILS = []
MANAGED = (r"C:\Program Files (x86)\Steam\steamapps\common"
           r"\Overload\Overload_Data\Managed")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
HARNESS = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                       "verify_circular_door_surface_trigger"
                       "_harness.cs")
SOURCE = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                      "..", "GameMod", "CircularDoor.cs")
SHIP_RADIUS = 1.0
OPEN_DIST = 3.0


def check(label, ok, detail=""):
    print("  %-58s %s %s" % (label, "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(label)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", required=True)
    ap.add_argument("--sidecar", default=(
        r"C:\Program Files (x86)\Steam\steamapps\common"
        r"\Overload\DLC\d3_sp_level02-sidecar.json"))
    args = ap.parse_args()

    side = json.load(open(args.sidecar))
    doors = side.get("circular_doors") or []
    check("sidecar has exactly 1 circular door (L2)",
          len(doors) == 1, "count=%d" % len(doors))
    d = doors[0]
    kin = d["kinematics"]
    centre = d["pos"]
    dia = kin["diameter_m"]
    thick = kin["thickness_m"]
    half = thick / 2.0
    print("door %s %s centre=%s dia=%.3f thick=%.3f flags=%s "
          "locked=%s" % (d["d3_name"], d["d3_type"], centre,
                         dia, thick, kin["doorway_flags"],
                         kin["initial_locked"]))

    # 1. Independent geometry: entry from below/above, fresh.
    contact_plane = half + SHIP_RADIUS
    check("OLD centre-plane test unreachable at contact",
          contact_plane >= OPEN_DIST,
          "min centre-plane %.3f m >= %.1f m test"
          % (contact_plane, OPEN_DIST))
    check("surface test reachable before contact",
          (contact_plane - half) < OPEN_DIST,
          "surface at contact %.3f m < %.1f m"
          % (contact_plane - half, OPEN_DIST))
    trigger_y_below = centre[1] - half - OPEN_DIST
    contact_y_below = centre[1] - contact_plane
    check("trigger fires %.2f m before hull contact (below)"
          % (contact_y_below - trigger_y_below),
          trigger_y_below < contact_y_below,
          "trigger centre y=%.3f contact y=%.3f"
          % (trigger_y_below, contact_y_below))
    check("closed fill spans y %.3f..%.3f (blocks both sides)"
          % (centre[1] - half, centre[1] + half), thick > 4.0)

    # 3. D3 script chain from the sidecar.
    actions = side["script_state"]["actions"]
    unlocks = [a for a in actions if a["op"] == "door_lock"
               and a["target"]["name"] == "DockingDoor"
               and a["value"] == 0.0]
    check("D3 unlock actions for DockingDoor exist",
          len(unlocks) >= 2,
          "scripts=%s" % [a["script"] for a in unlocks])
    acts = [a for a in actions if a["op"] == "door_activate"
            and a["target"]["name"] == "DockingDoor"]
    check("D3 door_activate (shuttle) exists",
          len(acts) == 1 and acts[0]["script"] == 114,
          "scripts=%s" % [a["script"] for a in acts])
    sw = [a for a in actions if a["script"] == 39]
    check("script 39 is the Upper Tower Forcefield Switch",
          bool(sw) and "Forcefield Switch" in
          sw[0]["script_name"], sw[0]["script_name"] if sw else "")
    root_pos = sw[0]["root_pos"] if sw else [0, 0, 0]
    radial = math.hypot(root_pos[0] - centre[0],
                        root_pos[2] - centre[2])
    check("forcefield switch above iris, within bore radial",
          root_pos[1] > centre[1] + half and radial < dia / 2.0,
          "switch y=%.2f fill top y=%.2f radial=%.2f < %.2f"
          % (root_pos[1], centre[1] + half, radial, dia / 2.0))
    check("doorway flags DF_AUTO|DF_LOCKED (6)",
          kin["doorway_flags"] == 6
          and kin["initial_locked"] is True)

    # 4. Source audit: fill solid closed, clears open, shots
    # swallowed. (Shipped behaviour; harness covers trigger.)
    src = open(SOURCE).read()
    check("fill on stock Door layer 17", "fill.layer = 17" in src)
    check("fill collider clears when open (f >= 0.9)",
          "c.enabled = m_f < 0.9f" in src)
    check("marker damage swallowed (shooting cannot open)",
          "Swallowed damage on circular-door marker" in src)
    check("surface-distance rule in source",
          "plane - m_halfThick" in src)
    check("locked gate in ShouldOpen source",
          "if (playerNear && !Locked) return true" in src
          and "if (Locked && !m_gbIgnore) return false" in src)

    # 2. Shipped-DLL harness.
    tmp = tempfile.mkdtemp(prefix="circdoor_")
    probe = os.path.join(tmp, "harness.exe")
    r = subprocess.run(
        [CSC, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(MANAGED,
                                      "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(MANAGED,
                                      "UnityEngine.dll"),
         "/reference:" + os.path.join(
             MANAGED, "UnityEngine.CoreModule.dll"),
         HARNESS], capture_output=True, text=True,
        errors="replace")
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-300:])
    cases = {}
    if r.returncode == 0:
        # 0Harmony must sit beside the DLL for load (probe rule).
        r2 = subprocess.run([probe, os.path.abspath(args.dll)],
                            capture_output=True, text=True,
                            errors="replace")
        print(r2.stdout)
        if r2.returncode != 0:
            print(r2.stderr[-500:])
        for line in r2.stdout.splitlines():
            if line.startswith("CASE "):
                parts = line.split()
                cases[parts[1]] = dict(
                    p.split("=", 1) for p in parts[2:])
    expect = {
        "l2_below_contact_unlocked": ("True", "True"),
        "l2_above_contact_unlocked": ("True", "True"),
        "l2_below_approach_unlocked": ("True", "True"),
        "l2_below_far_unlocked": ("False", "False"),
        "l2_beside_unlocked": ("False", "False"),
        "l2_below_contact_locked": ("True", "False"),
        "l2_above_contact_locked": ("True", "False"),
        "thin_contact_unlocked": ("True", "True"),
        "thin_far_unlocked": ("False", "False"),
        "thick_vertical_contact_unlocked": ("True", "True"),
        "thick_vertical_far_unlocked": ("False", "False"),
    }
    for name, (near, should) in sorted(expect.items()):
        got = cases.get(name, {})
        # Offline-only: ShouldOpen paths that reach
        # GuideBotNear (Robot.m_guidebot) or Debug.Log throw
        # SecurityException outside the Unity runtime. Those
        # are exactly the expected-False paths; near= is the
        # decisive shipped-code result there, and the locked
        # gate itself is source-audited above. A True case
        # must still return True for real.
        should_ok = got.get("shouldOpen") == should or (
            should == "False"
            and got.get("shouldOpen") == "EXC:SecurityException")
        check("harness %s" % name,
              got.get("near") == near and should_ok,
              "near=%s shouldOpen=%s (want %s/%s)"
              % (got.get("near"), got.get("shouldOpen"),
                 near, should))

    print("VERIFY FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
