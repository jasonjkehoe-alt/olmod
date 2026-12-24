#!/usr/bin/env python3
"""Dec 23 2026 campaign double-advance (level skip)
verifier, one script.

Entry = Jason's L4 finish on deployed dbd7796d: both
merc destroy roots scheduled the inlined end-level
subroutine; copy 1 ended L4, AdvanceLevel pointed at
L5, sidecar bind deferred during briefing (stale
geometry, hash pair consistent) with a FAIL-CLOSED
flood, copy 2 applied in briefing and re-entered the
stock exit, AdvanceLevel again, L6 loaded. L5 never
played. Fix (general, DLL only): one-exit latch, one-
advance latch, script driver gameplay gate, sidecar
watcher disarm/deferred-extend. Sidecars unchanged.
Bad control = deployed dbd7796d must FAIL the exact
double-advance symptom in the harness. Independent
checks: sidecar/.sp hash pairs, mission order, goals,
end-level duplication census, harmony targets, smoke
L4/L5/L6 on staged DLL + deployed pairs, saves
manifest read-only. Stage only; nothing deployed.
ASCII only.
"""
import argparse, collections, glob, hashlib, json, os
import re, subprocess, sys, tempfile

FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-64s %s %s" % (name, "PASS" if ok else "FAIL",
                             detail))
    if not ok:
        FAILS.append(name)
def sha256(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""):
            h.update(c)
    return h.hexdigest()

DLC = (r"C:\Program Files (x86)\Steam\steamapps\common"
       r"\Overload\DLC")
PROG = r"C:\ProgramData\Revival\Overload"
SAVES = r"C:\Users\admin\AppData\LocalLow\Revival\Overload"
MANAGED = (r"C:\Program Files (x86)\Steam\steamapps"
           r"\common\Overload\Overload_Data\Managed")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

def load(tag):
    return json.load(open(os.path.join(
        DLC, tag + "-sidecar.json"), encoding="utf-8"))

def export_records(path):
    def pos(p):
        return ",".join(str(x) for x in p) if p else ""
    lines = []
    for n in (4, 14):
        tag = "d3_sp_level%02d" % n
        for a in load(tag)["script_state"]["actions"]:
            ex = a.get("extra") or {}
            conds = []
            for c in a.get("guard_conditions") or []:
                cp = c.get("pos") or ["", "", ""]
                conds.append(",".join([
                    c["kind"], str(c["index"]), c["op"],
                    str(c["value"]), c.get("name") or "",
                    str(cp[0]), str(cp[1]), str(cp[2])]))
            tgt = a.get("target") or {}
            lines.append("|".join([
                "L%d" % n, str(a["root_script"]),
                str(a["script"]), a["op"], a["route"],
                a.get("root_event") or "",
                a.get("root_name") or "",
                tgt.get("name") or "", tgt.get("kind") or "",
                ex.get("goal_name") or "",
                "" if a.get("value") is None
                else str(a["value"]),
                a.get("guard_group") or "",
                str(a.get("at_s") or 0),
                "1" if a["consumer_active"] else "0",
                "1" if a["physical_active"] else "0",
                pos(a.get("root_pos")), pos(tgt.get("pos")),
                "", "", "", "", "", "", "", "",
                (a.get("guard") or "").replace("|", "/"),
                ";".join(conds),
                str(a.get("timer_id") if a.get("timer_id")
                    is not None else -1),
                str(a.get("delay_s") or 0)]))
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    return len(lines)

def compile_cs(src, out, refs):
    cmd = [CSC, "/nologo", "/out:" + out]
    for r in refs:
        cmd.append("/reference:" + os.path.join(MANAGED, r))
    cmd.append(src)
    r = subprocess.run(cmd, capture_output=True, text=True,
                       errors="replace", timeout=300)
    return r

def run_dll(probe, dll, records):
    d = tempfile.mkdtemp(prefix="l5skip_dll_")
    dst = os.path.join(d, "GameMod.dll")
    with open(dll, "rb") as f, open(dst, "wb") as g:
        g.write(f.read())
    harmony = os.path.join(
        r"C:\Program Files (x86)\Steam\steamapps\common"
        r"\Overload\olmod-0.5.14", "0Harmony.dll")
    if os.path.exists(harmony):
        with open(harmony, "rb") as f, open(
                os.path.join(d, "0Harmony.dll"), "wb") as g:
            g.write(f.read())
    rr = subprocess.run([probe, dst, records],
                        capture_output=True, text=True,
                        errors="replace", timeout=300)
    return rr.returncode, rr.stdout + rr.stderr

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--olmod-repo", required=True)
    ap.add_argument("--olmod-base", default="74cb5ed")
    ap.add_argument("--conv-repo", default="")
    a = ap.parse_args()
    print("staged %s %d sha256 %s" % (
        a.staged_dll, os.path.getsize(a.staged_dll),
        sha256(a.staged_dll)))
    print("live   %s %d sha256 %s" % (
        a.live_dll, os.path.getsize(a.live_dll),
        sha256(a.live_dll)))
    check("staged DLL differs from deployed",
          sha256(a.staged_dll) != sha256(a.live_dll))
    check("deployed DLL is dbd7796d bad control",
          sha256(a.live_dll) ==
          "dbd7796d8e3961f714bd6f52eb011e79191e709d311e83e2f2ec4cff8efb0f2a")
    raw = open(a.staged_dll, "rb").read()
    for needle in ("double-advance guard",
                   "AdvanceLevel REFUSED",
                   "already fired this level"):
        check("staged strings: " + needle,
              needle.encode("utf-16le") in raw)

    # Sidecars unchanged, hash-equal both destinations.
    for n in range(1, 16):
        tag = "d3_sp_level%02d" % n
        p1 = os.path.join(DLC, tag + "-sidecar.json")
        p2 = os.path.join(PROG, tag + "-sidecar.json")
        h1, h2 = sha256(p1), sha256(p2)
        print("  sidecar %s %d sha256 %s" % (
            tag, os.path.getsize(p1), h1))
        check(tag + " sidecar hash-equal destinations",
              h1 == h2)

    # L4/L5/L6 pairs + L5 playable-start data.
    for n in (4, 5, 6):
        tag = "d3_sp_level%02d" % n
        sc = load(tag)
        sp = os.path.join(DLC, tag + ".sp")
        check(tag + " sidecar/.sp hash pair consistent",
              sc["sp_sha256"] == sha256(sp),
              "segs=%s" % sc["sp_segment_count"])
    l5 = load("d3_sp_level05")
    check("L5 sidecar goals listed (8, reactor chain)",
          len(l5["goals"]) == 8 and
          l5["goals"][0]["title"] == "Keep Reactor 1 Alive" and
          l5["goals"][7]["title"] ==
          "Escape from Red Acropolis",
          str([g["title"] for g in l5["goals"]]))
    check("L5 segments 5223 (deferral was stale L4 geom)",
          l5["sp_segment_count"] == 5223 and
          load("d3_sp_level04")["sp_segment_count"] == 1426)

    # End-level duplication census (independent).
    for n, want in ((4, {(37, 38): 1, (37, 39): 1}),
                    (14, {(47, 35): 1, (47, 45): 1})):
        tag = "d3_sp_level%02d" % n
        ends = [x for x in load(tag)["script_state"]
                ["actions"]
                if x["op"] == "end_level"
                and x["consumer_active"]]
        by = dict(collections.Counter(
            (x["script"], x["root_script"]) for x in ends))
        check(tag + " end_level subroutine duplicated",
              by == want, str(by))
        check(tag + " duplicated guard unevaluable (empty)",
              all(not x["guard_conditions"] for x in ends))

    # Mission sequential order.
    mission = open(os.path.join(DLC, "d3_campaign.mission"),
                   encoding="utf-8", errors="replace").read()
    order = []
    for m in re.finditer(r"d3_sp_level(\d\d)", mission):
        v = int(m.group(1))
        if v not in order:
            order.append(v)
    check("campaign mission sequential 1-15",
          order == list(range(1, 16)), str(order))

    # Saves manifest (read-only; slot 1 present).
    saves = sorted(glob.glob(os.path.join(SAVES, "*.dat")))
    slot1 = [p for p in saves
             if os.path.basename(p).startswith("1;")]
    print("  saves %d slot1 %d" % (len(saves), len(slot1)))
    for p in slot1:
        print("  slot1 %s %d sha256 %s" % (
            os.path.basename(p), os.path.getsize(p),
            sha256(p)))
    check("saves present, slot 1 intact (read-only)",
          len(saves) > 0 and len(slot1) > 0)

    # Harness both DLLs.
    tmp = tempfile.mkdtemp(prefix="l5skip_verify_")
    records = os.path.join(tmp, "records.txt")
    print("  exported %d harness records" %
          export_records(records))
    here = os.path.dirname(os.path.abspath(__file__))
    probe = os.path.join(tmp, "harness.exe")
    r = compile_cs(os.path.join(
        here, "verify_l5_skip_dec23_harness.cs"), probe,
        ["Assembly-CSharp.dll", "UnityEngine.dll",
         "UnityEngine.CoreModule.dll"])
    check("harness compiles", r.returncode == 0 and
          os.path.exists(probe),
          (r.stdout + r.stderr)[-400:])
    rc, out = run_dll(probe, a.live_dll, records)
    print("--- BAD CONTROL deployed dbd7796d ---\n" + out)
    check("BAD CONTROL fails exact double-advance symptom",
          rc != 0 and "fixed=False" in out and
          "FAIL single exit sequence (double-advance)"
          in out and
          "FAIL single AdvanceLevel (level not skipped)"
          in out)
    rc, out = run_dll(probe, a.staged_dll, records)
    print("--- STAGED DLL ---\n" + out)
    check("staged DLL single advance + L5 start passes",
          rc == 0 and "fixed=True" in out and
          "FAILS: 0" in out)

    # Harmony targets on staged DLL.
    hprobe = os.path.join(tmp, "harmony.exe")
    r = compile_cs(os.path.join(
        here, "verify_harmony_targets_harness.cs"), hprobe,
        ["Assembly-CSharp.dll"])
    check("harmony harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-300:])
    rr = subprocess.run([hprobe, a.staged_dll],
                        capture_output=True, text=True,
                        errors="replace", timeout=300)
    print(rr.stdout + rr.stderr)
    check("harmony targets FAILS 0",
          rr.returncode == 0 and "FAILS 0" in rr.stdout)

    # Smoke L4/L5/L6 staged DLL + deployed pairs.
    if a.conv_repo:
        smoke = os.path.join(a.conv_repo, "tools",
                             "live_sidecar_smoke_gate.py")
        for n in (4, 5, 6):
            tag = "d3_sp_level%02d" % n
            rr = subprocess.run(
                [sys.executable, smoke, "--level", tag,
                 "--dll", a.staged_dll],
                capture_output=True, text=True,
                errors="replace", timeout=600)
            tail = (rr.stdout + rr.stderr)[-1500:]
            print("--- smoke %s rc=%d ---\n%s" %
                  (tag, rr.returncode, tail))
            check("smoke " + tag + " staged DLL FAILS 0",
                  rr.returncode == 0)

    # Source gates + no level/name/coordinate literals.
    def read(rel):
        return open(os.path.join(a.olmod_repo, rel),
                    encoding="utf-8",
                    errors="replace").read()
    ss = read("GameMod/ScriptState.cs")
    ls = read("GameMod/LevelSession.cs")
    rb = read("GameMod/D3Rebind.cs")
    check("exit latch enforced in ScriptState",
          "TryBeginExit" in ss and
          "NOT" in ss and "re-entered" in ss)
    check("script driver gameplay gate",
          "LevelSession.InGameplay()" in ss)
    check("advance gate hook in LevelSession",
          "AdvanceLevelGate" in ls and
          "TryAdvance" in ls)
    check("watcher disarm + deferred extend",
          "s_armed" in rb and "TickAction" in rb and
          "IsDeferred" in rb)
    check("carry snapshot guarded on refused advance",
          "LastAdvanceRefused" in read(
              "GameMod/CampaignCarry.cs"))
    check("rescue exit shares latch",
          "TryBeginExit" in read("GameMod/RescueChain.cs"))
    r = subprocess.run(
        ["git", "-C", a.olmod_repo, "diff", a.olmod_base,
         "--", "GameMod"],
        capture_output=True, text=True, errors="replace")
    added = "\n".join(
        l for l in r.stdout.splitlines()
        if l.startswith("+") and not l.startswith("+++"))
    code = "\n".join(
        l for l in added.splitlines()
        if not l.lstrip("+ ").startswith("//"))
    for lit in ("d3_sp_level04", "d3_sp_level05",
                "d3_sp_level06", "BPMain", "BPSideKick",
                "CloakMerc", "CinematicEndCam", "1426",
                "5223"):
        check("no added code literal " + lit,
              ('"%s"' % lit) not in code and
              (" " + lit + ";") not in code)
    print("CHECKS %d FAIL %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s" % FAILS)
        return 1
    print("VERDICT PASS")
    return 0

if __name__ == "__main__":
    sys.exit(main())
