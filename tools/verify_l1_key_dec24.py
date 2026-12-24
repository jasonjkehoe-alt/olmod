#!/usr/bin/env python3
"""Dec 24 2026 L1 key verifier, one script.

Entry = Jason's Dec 23 night L1 flight on deployed
1daf8c99: grabbed passkey (Dallas script 3 proximity
grant, goal complete), door said no key, HUD key
missing. Log: script 3 key given, no KeyAcquired, key
item triggers=0/1 renderers=0/1. Morning control:
KeyAcquired before script given, triggers=1/1, HUD
held. Cause: give_key/inv_add physical consumer
ghost-hid the KEY_SECURITY item without granting the
stock key; proximity root (3.5 m) can beat stock touch
(~1 m). Fix (general, DLL only): key-class grant =
stock-equivalent grant + item removal, key_num parsed,
restore heal. Sidecars unchanged. Bad control =
deployed 1daf8c99 must FAIL the exact symptom.
Independent checks: sidecar census x15, door lock vs
key_num, log archive morning/night, harmony, smoke
L1-L4, saves manifest read-only. Stage only.
ASCII only.
"""
import argparse, collections, glob, hashlib, json, math
import os, re, subprocess, sys, tempfile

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
LOGS = r"D:\OverloadLogArchive\logs"

def load(tag):
    return json.load(open(os.path.join(
        DLC, tag + "-sidecar.json"), encoding="utf-8"))

def export_records(path):
    def pos(p):
        return ",".join(str(x) for x in p) if p else ""
    lines = []
    for n in (1, 2, 3, 6, 12, 15):
        tag = "d3_sp_level%02d" % n
        for a in load(tag)["script_state"]["actions"]:
            ex = a.get("extra") or {}
            conds = []
            for c in a.get("guard_conditions") or []:
                conds.append(",".join([
                    c["kind"], str(c["index"]), c["op"],
                    str(c["value"]), c.get("name") or ""]))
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
                str(ex.get("key_num") or 0),
                tgt.get("gname") or "",
                tgt.get("type") or "",
                (a.get("guard") or "").replace("|", "/"),
                ";".join(conds),
                str(a.get("timer_id") if a.get("timer_id")
                    is not None else -1),
                str(a.get("delay_s") or 0),
                "1" if a.get("guard_supported") else "0"]))
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    return len(lines)

def compile_cs(src, out, refs):
    cmd = [CSC, "/nologo", "/out:" + out]
    for r in refs:
        cmd.append("/reference:" + os.path.join(MANAGED, r))
    cmd.append(src)
    return subprocess.run(cmd, capture_output=True,
                          text=True, errors="replace",
                          timeout=300)

def run_dll(probe, dll, records):
    d = tempfile.mkdtemp(prefix="l1key_dll_")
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
    ap.add_argument("--olmod-base", default="78bb4a5")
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
    check("deployed DLL is 1daf8c99 bad control",
          sha256(a.live_dll) ==
          "1daf8c990431cce537d34518629c14041d400913a6fb7f"
          "6c9e088990a0bdc59f")
    raw = open(a.staged_dll, "rb").read()
    for needle in ("key grant", "restore heal",
                   "item already collected",
                   "item removed"):
        check("staged strings: " + needle,
              needle.encode("utf-16le") in raw)

    # Sidecars unchanged, hash-equal both destinations.
    for n in range(1, 16):
        tag = "d3_sp_level%02d" % n
        p1 = os.path.join(DLC, tag + "-sidecar.json")
        p2 = os.path.join(PROG, tag + "-sidecar.json")
        print("  sidecar %s %d sha256 %s" % (
            tag, os.path.getsize(p1), sha256(p1)))
        check(tag + " sidecar hash-equal destinations",
              sha256(p1) == sha256(p2))

    # L1 counts preserved + hash pair.
    l1 = load("d3_sp_level01")
    check("L1 sidecar/.sp hash pair consistent",
          l1["sp_sha256"] == sha256(os.path.join(
              DLC, "d3_sp_level01.sp")))
    check("L1 counts preserved",
          l1["sp_segment_count"] == 1782 and
          len(l1["pickups"]) == 105 and
          len(l1["doors"]) == 11 and
          len(l1["robots"]) == 7 and
          len(l1["glass"]) == 8 and
          len(l1["matcens"]) == 1 and
          len(l1["goals"]) == 6,
          "segs=%d pickups=%d doors=%d" % (
              l1["sp_segment_count"], len(l1["pickups"]),
              len(l1["doors"])))

    # Census x15 (independent of harness).
    tot_keys = tot_give = tot_invkey = tot_locked = 0
    for n in range(1, 16):
        tag = "d3_sp_level%02d" % n
        d = load(tag)
        keys = [p for p in d["pickups"]
                if p.get("role") == "security_key"]
        acts = d["script_state"]["actions"]
        give = [x for x in acts if x["op"] == "give_key"]
        invkey = []
        for x in acts:
            if x["op"] not in ("inv_add", "inv_add_named"):
                continue
            tp = (x.get("target") or {}).get("pos")
            if tp and any(math.dist(tp, k["pos"]) <= 2.5
                          for k in keys):
                invkey.append(x)
        locked = [dr for dr in d["doors"]
                  if dr.get("lock") not in (None, "NONE")]
        tot_keys += len(keys); tot_give += len(give)
        tot_invkey += len(invkey); tot_locked += len(locked)
        print("  census %s keys=%d %s give_key=%d "
              "inv_add_on_key=%d locked=%d %s" % (
                  tag, len(keys),
                  [k["d3_name"] for k in keys], len(give),
                  len(invkey), len(locked),
                  [(dr.get("d3_name"), dr.get("lock"))
                   for dr in locked]))
    check("census security keys x15 = 18", tot_keys == 18,
          str(tot_keys))
    check("census give_key x15 = 7", tot_give == 7,
          str(tot_give))
    check("census inv_add on key x15 = 28",
          tot_invkey == 28, str(tot_invkey))
    check("census locked doors x15 = 10",
          tot_locked == 10, str(tot_locked))

    # L1 mechanism data: grant target = key pickup pos,
    # door LEVEL1, access-denied script present.
    key = [p for p in l1["pickups"]
           if p.get("role") == "security_key"][0]
    grant = [x for x in l1["script_state"]["actions"]
             if x["op"] == "give_key"][0]
    check("L1 grant target pos = key pickup pos",
          math.dist(grant["target"]["pos"], key["pos"]) < 0.01
          and grant["extra"]["key_num"] == 1.0
          and grant["root_event"] == "EVT_COLLIDE")
    door = [dr for dr in l1["doors"]
            if dr.get("lock") == "LEVEL1"]
    check("L1 exactly one LEVEL1 locked door",
          len(door) == 1, str([d.get("d3_name")
                                for d in door]))

    # Log archive: morning control vs night symptom.
    morning = os.path.join(
        LOGS, "output_log_20261223_075232_82eb43c7.txt")
    night = os.path.join(
        LOGS, "output_log_20261223_233722_a3ea7133.txt")
    if os.path.exists(morning) and os.path.exists(night):
        m = open(morning, encoding="utf-8",
                 errors="replace").read()
        nt = open(night, encoding="utf-8",
                  errors="replace").read()
        check("morning log KeyAcquired L1 + triggers 1/1",
              "KeyAcquired" in m and
              "d3_sp_level01" in m and
              "security_key type=KEY_SECURITY" in m and
              "triggers=1/1 renderers=1/1" in m)
        check("morning HUD PASSKEY held after acquire",
              m.find("KeyAcquired") <
              m.rfind("[D3Hud] keys [PASSKEY=held]"))
        check("night log script key given, no KeyAcquired",
              "script 3 key SRADDoorKey given" in nt and
              "KeyAcquired" not in nt)
        check("night key item triggers 0/1 renderers 0/1",
              "security_key type=KEY_SECURITY" in nt and
              "triggers=0/1 renderers=0/1" in nt)
    else:
        check("log archive present", False,
              morning + " / " + night)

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
    tmp = tempfile.mkdtemp(prefix="l1key_verify_")
    records = os.path.join(tmp, "records.txt")
    print("  exported %d harness records" %
          export_records(records))
    here = os.path.dirname(os.path.abspath(__file__))
    probe = os.path.join(tmp, "harness.exe")
    r = compile_cs(os.path.join(
        here, "verify_l1_key_dec24_harness.cs"), probe,
        ["Assembly-CSharp.dll", "UnityEngine.dll",
         "UnityEngine.CoreModule.dll"])
    check("harness compiles", r.returncode == 0 and
          os.path.exists(probe),
          (r.stdout + r.stderr)[-400:])
    rc, out = run_dll(probe, a.live_dll, records)
    print("--- BAD CONTROL deployed 1daf8c99 ---\n" + out)
    check("BAD CONTROL fails exact L1 key symptom",
          rc != 0 and "fixed=False" in out and
          "FAIL L1 key grant unlocks LEVEL1 door" in out and
          "FAIL L1 HUD key held after grant" in out and
          "FAIL L1 key item removed not ghost-hidden"
          in out)
    rc, out = run_dll(probe, a.staged_dll, records)
    print("--- STAGED DLL ---\n" + out)
    check("staged DLL key grant passes",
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

    # Smoke L1-L4 staged DLL + deployed pairs.
    if a.conv_repo:
        smoke = os.path.join(a.conv_repo, "tools",
                             "live_sidecar_smoke_gate.py")
        for n in (1, 2, 3, 4):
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
    ds = read("GameMod/D3Sidecar.cs")
    check("key grant decision in ScriptStateCore",
          "KeyGrantUnlockLevel" in ss and
          "KeyGrantRemovesItem" in ss)
    check("physical grant removes + notes pass",
          "GrantSecurityKeyItem" in ss and
          "NotePassPickup" in ss and
          "m_player_picked_up_security_key" in ss)
    check("key_num parsed in D3Sidecar",
          "KeyNum" in ds and '"key_num"' in ds)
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
    for lit in ("d3_sp_level01", "SRADDoorKey",
                "Level0key", "MainKey", "Bivouackey",
                "736.65", "420.54"):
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
