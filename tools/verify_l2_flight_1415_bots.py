#!/usr/bin/env python3
"""Verifier: L2 Dec 17 14:15 unhittable/dumb bots instrumentation.

Usage: verify_l2_flight_1415_bots.py <GameMod-dir>
Checks the staged source carries (1) SurfaceWalker zero-heading
LookRotation guard, (2) D3BotProbe census with UNHITTABLE-VISIBLE
flag, (3) first-hit instance name/pos/seg logging, (4) csproj
includes D3BotProbe.cs. Run against pre-fix (live) source it must
FAIL (bad control). Prints VERIFY FAILS: n.
"""
import sys
from pathlib import Path

FAILS = []

def check(cond, msg):
    print(("PASS " if cond else "FAIL ") + msg)
    if not cond:
        FAILS.append(msg)

def main():
    d = Path(sys.argv[1])
    sw = (d / "SurfaceWalker.cs").read_text(errors="replace")
    check("m_heading == Vector3.zero" in sw and
          sw.index("m_heading == Vector3.zero") <
          sw.index("Quaternion.LookRotation(\n                m_heading"),
          "SurfaceWalker zero-heading guard before LookRotation")
    probe_path = d / "D3BotProbe.cs"
    check(probe_path.exists(), "D3BotProbe.cs exists")
    if probe_path.exists():
        probe = probe_path.read_text(errors="replace")
        for needle in ("UNHITTABLE-VISIBLE", "m_master_robot_list",
                       "colliders=", "renderers=", "playerSeg="):
            check(needle in probe, "probe logs " + needle)
    rd = (d / "RobotDamage.cs").read_text(errors="replace")
    check('robot.name' in rd and 'seg=" + robot.SegmentIndex' in rd,
          "first-hit log carries name/pos/seg")
    csproj = (d / "GameMod.csproj").read_text(errors="replace")
    check('Compile Include="D3BotProbe.cs"' in csproj,
          "csproj includes D3BotProbe.cs")
    print("VERIFY FAILS:", len(FAILS))
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
