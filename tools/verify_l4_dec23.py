#!/usr/bin/env python3
"""Dec 23 2026 L4 readiness verifier (OLMod side).

Jason L4 flight Dec 23 ~09:02-09:09 CT, live DLL
1f87fde1: goal 0 train station done, goal 1 sewer
NO_ROUTE wall (22 lines, 2 stuck teleports, parked
beside Jason in car-road basin). Audit beyond his
stopping point: L4 completion was broken on disk --
script 31 place guard unevaluable (UploadMiddle/Data-
Holder marker objects unresolved), script 32 movie-end
HUD absent, so ctr_032 never incremented and the
mercenary intro could never fire.

Fixes verified here (staged DLL vs live bad control):
- ScriptStateCore cinematic -> movie_end chain by
  target-name linkage, HUD consumer + format, EVT_USE
  unsupported-guard defense, heal inactive markers.
- GuidebotBnodeNavCore.Components basin detection
  (probe-offset join + rescue/partial are runtime
  Unity-cast paths; source-checked + offline .sp sim
  in the converter verifier).
- Staged L4 sidecar shapes asserted independently
  from D:\\dec23-l4-staged (converter verifier owns
  the full census).
"""
import argparse
import hashlib
import json
import os
import subprocess
import sys
import tempfile

FAILS = []
CHECKS = [0]


def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-68s %s %s" % (name, "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(name)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def git(repo, *args):
    r = subprocess.run(["git", "-C", repo] + list(args),
                       capture_output=True, text=True,
                       errors="replace")
    return r.returncode, r.stdout


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="203655d")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_l4_dec23_harness.cs")
    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))
    check("staged DLL differs from live DLL",
          sha256(args.staged_dll) != sha256(args.live_dll))

    # Staged L4 sidecar shapes (independent of harness).
    staged = json.load(open(
        r"D:\dec23-l4-staged\sidecars"
        r"\d3_sp_level04-sidecar.json", encoding="utf-8"))
    acts = staged["script_state"]["actions"]
    s31 = [a for a in acts if a["script"] == 31]
    place = [a for a in s31 if a["guard_conditions"] and
             a["guard_conditions"][0]["op"] == "<"]
    check("staged s31 place branch active w/ 7m guard",
          len(place) >= 6 and
          all(a["consumer_active"] for a in place) and
          abs(place[0]["guard_conditions"][0]["value"]
              - 7.0) < 0.01)
    check("staged s31 cinematic target UploadMiddle 10s",
          any(a["op"] == "cinematic" and
              a["target"]["name"] == "UploadMiddle" and
              a["value"] == 10.0 for a in s31))
    else31 = [a for a in s31 if a["guard_conditions"] and
              a["guard_conditions"][0]["op"] == ">="]
    check("staged s31 else branch negated >=7m",
          len(else31) == 3)
    s32 = [a for a in acts if a["script"] == 32]
    check("staged s32 movie_end HUD active",
          len(s32) == 1 and s32[0]["route"] == "movie_end"
          and s32[0]["consumer_active"] and
          s32[0]["root_name"] == "UploadMiddle" and
          "Upload successful" in
          s32[0]["extra"]["message_text"])
    s35 = [a for a in acts if a["script"] == 35]
    check("staged s35 merc intro guard ctr_032 active",
          bool(s35) and all(a["consumer_active"]
                            for a in s35) and
          any(c["kind"] == "script_counter" and
              c["index"] == 32 for a in s35
              for c in a["guard_conditions"]))
    hud = [a for a in acts if a["family"] == "hud"]
    check("staged L4 hud 5/5 active",
          len(hud) == 5 and
          all(a["consumer_active"] for a in hud))
    live = json.load(open(
        r"C:\ProgramData\Revival\Overload"
        r"\d3_sp_level04-sidecar.json", encoding="utf-8"))
    live_hud = [a for a in live["script_state"]["actions"]
                if a["family"] == "hud"]
    check("BAD CONTROL live L4 hud absent (0)",
          len(live_hud) == 0, "%d" % len(live_hud))
    live31 = [a for a in live["script_state"]["actions"]
              if a["script"] == 31 and
              a["op"] == "goal_complete"]
    check("BAD CONTROL live s31 goal inactive, no conds",
          bool(live31) and
          not live31[0]["consumer_active"] and
          not live31[0]["guard_conditions"])

    # Harness both DLLs.
    tmp = tempfile.mkdtemp(prefix="l4_verify_")
    probe = os.path.join(tmp, "l4_harness.exe")
    managed = (r"C:\Program Files (x86)\Steam\steamapps"
               r"\common\Overload\Overload_Data\Managed")
    csc = (r"C:\Windows\Microsoft.NET\Framework64"
           r"\v4.0.30319\csc.exe")
    r = subprocess.run(
        [csc, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(
             managed, "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.CoreModule.dll"),
         harness_src],
        capture_output=True, text=True, errors="replace",
        timeout=300)
    check("harness compiles",
          r.returncode == 0 and os.path.exists(probe),
          (r.stdout + r.stderr)[-500:])

    def run(dll):
        rr = subprocess.run([probe, dll],
                            capture_output=True, text=True,
                            errors="replace", timeout=300)
        return rr.returncode, rr.stdout + rr.stderr

    rc, out = run(args.live_dll)
    print("--- BAD CONTROL live DLL ---\n" + out)
    check("BAD CONTROL live DLL chain FAILS",
          rc != 0 and "fixed=False" in out and
          "unsupported_guard passes=True" in out)
    rc, out = run(args.staged_dll)
    print("--- STAGED DLL ---\n" + out)
    check("staged DLL chain passes end-to-end",
          rc == 0 and "fixed=True" in out and
          "FAILS: 0" in out)

    # Source checks: GuideBot runtime paths + no literals.
    gb = open(os.path.join(args.repo, "GameMod",
                           "GuidebotBnodeNav.cs"),
              encoding="utf-8", errors="replace").read()
    for token in ("probe-offset join", "PARTIAL basin-edge",
                  "RESCUE bot stranded", "ProbeDirs26",
                  "EnsureComponents", "RescueTeleport"):
        check("GuidebotBnodeNav contains %s" % token,
              token in gb)
    ss = open(os.path.join(args.repo, "GameMod",
                           "ScriptState.cs"),
              encoding="utf-8", errors="replace").read()
    for token in ("ScheduleMovieEnds", "FormatHudMessage",
                  "IsTrivialGuard", "movie_end root"):
        check("ScriptState contains %s" % token,
              token in ss)
    rc, diff = git(args.repo, "diff", args.base, "--", "GameMod")
    added = "\n".join(
        l for l in diff.splitlines()
        if l.startswith("+") and not l.startswith("+++"))
    for lit in ("d3_sp_level04", "UploadMiddle",
                "DataCartridge", "PlazaEntrance",
                "683.2", "250.6753"):
        check("no added code literal %s" % lit,
              ('"%s"' % lit) not in added)
    rc, names = git(args.repo, "diff", "--name-only",
                    args.base)
    changed = set(names.split())
    rc, status = git(args.repo, "status", "--porcelain")
    for line in status.splitlines():
        path = line[3:].strip().strip('"')
        if path.startswith(("GameMod/bin/", "GameMod/obj/",
                            "tools/__pycache__/")):
            continue
        changed.add(path)
    allowed = {
        "GameMod/ScriptState.cs",
        "GameMod/D3Sidecar.cs",
        "GameMod/GuidebotBnodeNav.cs",
        "tools/verify_l4_dec23.py",
        "tools/verify_l4_dec23_harness.cs",
    }
    check("diff scope vs %s within allowed set" % args.base,
          changed <= allowed, str(sorted(changed)))
    print("CHECKS %d FAIL %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s" % FAILS)
        return 1
    print("VERDICT PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
