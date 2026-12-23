#!/usr/bin/env python3
"""Dec 23 2026 L4 invisible shooters verifier.

Jason L4 flight ~15:15-15:56 CT, live DLL 0da585a5:
goal 2 PTMC Tower done, three visible Swatter turrets
firing, gunfire from empty air, died at (302,121,450)
goal 3 upload not started. Log proof: script 36
Mercenary INIT ghosted CloakMerc/BPMain/BPSideKick
(renderers 0/9 colliders 0/2) at level start, but
stock AI + evader + BotWeapons ignored the ghost tag:
all three awoke/drove at the plaza, BlackPyroVauss
fired Vauss from 35 m and was 3.8 m away facing the
player at death. Script 35 intro (unghost after
upload) never fired. Fix: Dallas-ghosted robot is
inert (set_AI_mode forced ASLEEP, UpdateTargetInfo
blocked, MaybeFire refused, evader/dodge gated);
cloak stays live. General rule, second cases L1
EndSquids x4 / L3 SuperThief / L10 ambush x11.
Bad control = live DLL must FAIL the harness.
"""
import argparse, hashlib, json, os, subprocess, sys, tempfile

FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-64s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha256(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest()

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="3410bba")
    a = ap.parse_args()
    print("staged %s sha256 %s" % (a.staged_dll, sha256(a.staged_dll)))
    print("live   %s sha256 %s" % (a.live_dll, sha256(a.live_dll)))
    check("staged differs from live",
          sha256(a.staged_dll) != sha256(a.live_dll))

    # Independent sidecar census (deployed data, not fix flags).
    dlc = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
    def sidecar(n):
        return json.load(open(os.path.join(
            dlc, "d3_sp_level%02d-sidecar.json" % n),
            encoding="utf-8"))
    def ghost_enemies(d):
        return [x for x in d["script_state"]["actions"]
                if x.get("op") == "ghost" and x.get("value") == 1.0
                and (x.get("target") or {}).get("type") == "ENEMY"]
    l4 = sidecar(4); gh = ghost_enemies(l4)
    check("L4 ghosted mercenaries x3 script36",
          len(gh) == 3 and all(x["script"] == 36 for x in gh),
          str([x["target"]["name"] for x in gh]))
    s35 = [x for x in l4["script_state"]["actions"]
           if x["script"] == 35 and x.get("op") == "ghost"]
    check("L4 script35 unghosts only BPMain+BPSideKick",
          sorted(x["target"]["name"] for x in s35) ==
          ["BPMain", "BPSideKick"] and
          all(x["value"] == 0.0 for x in s35))
    s37 = [x for x in l4["script_state"]["actions"]
           if x["script"] == 37]
    check("L4 script37 CloakMerc unghost+cloak (cloak live)",
          any(x["op"] == "ghost" and x["value"] == 0.0 for x in s37)
          and any(x["op"] == "cloak" for x in s37))
    check("second case L1 EndSquids ghosted x4",
          len(ghost_enemies(sidecar(1))) == 4)
    check("second case L10 ambush ghosted x11",
          len(ghost_enemies(sidecar(10))) == 11)
    check("second case L3 SuperThief ghosted x1",
          len(ghost_enemies(sidecar(3))) == 1)
    # Energy / quad census for the flight brief.
    pk = l4["pickups"]
    energy = [p for p in pk if p.get("d3_name") == "Energy"]
    quad = [p for p in pk if p.get("d3_name") == "QuadLaser"]
    check("L4 energy globes 39, quadlasers 3",
          len(energy) == 39 and len(quad) == 3,
          "energy=%d quad=%s" % (len(energy),
              [p["pos"] for p in quad]))
    check("L4 no energy-center records in sidecar",
          "energy_center" not in json.dumps(l4).lower())

    # Harness both DLLs (0Harmony copied beside each).
    tmp = tempfile.mkdtemp(prefix="invis_verify_")
    probe = os.path.join(tmp, "harness.exe")
    managed = (r"C:\Program Files (x86)\Steam\steamapps\common"
               r"\Overload\Overload_Data\Managed")
    csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    src = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                       "verify_l4_invisible_dec23_harness.cs")
    r = subprocess.run([csc, "/nologo", "/out:" + probe,
        "/reference:" + os.path.join(managed, "Assembly-CSharp.dll"),
        "/reference:" + os.path.join(managed, "UnityEngine.dll"),
        "/reference:" + os.path.join(managed,
                                     "UnityEngine.CoreModule.dll"),
        src], capture_output=True, text=True, errors="replace",
        timeout=300)
    check("harness compiles", r.returncode == 0 and
          os.path.exists(probe), (r.stdout + r.stderr)[-400:])
    harmony = os.path.join(
        r"C:\Program Files (x86)\Steam\steamapps\common\Overload"
        r"\olmod-0.5.14", "0Harmony.dll")
    def run(dll):
        d = tempfile.mkdtemp(prefix="invis_dll_")
        dst = os.path.join(d, "GameMod.dll")
        with open(dll, "rb") as f, open(dst, "wb") as g:
            g.write(f.read())
        if os.path.exists(harmony):
            with open(harmony, "rb") as f, open(
                    os.path.join(d, "0Harmony.dll"), "wb") as g:
                g.write(f.read())
        rr = subprocess.run([probe, dst], capture_output=True,
                            text=True, errors="replace", timeout=300)
        return rr.returncode, rr.stdout + rr.stderr
    rc, out = run(a.live_dll)
    print("--- BAD CONTROL live DLL ---\n" + out)
    check("BAD CONTROL live DLL fails ghost-inert",
          rc != 0 and "fixed=False" in out)
    rc, out = run(a.staged_dll)
    print("--- STAGED DLL ---\n" + out)
    check("staged DLL ghost-inert passes",
          rc == 0 and "fixed=True" in out and "FAILS: 0" in out)

    # Source gates present in consumers + no level literals.
    def read(rel):
        return open(os.path.join(a.repo, rel), encoding="utf-8",
                    errors="replace").read()
    check("BotWeapons MaybeFire ghost gate",
          "IsGhostedRobot" in read("GameMod/BotWeapons.cs"))
    check("EvaderDriver ghost gate",
          read("GameMod/EvaderDriver.cs").count(
              "IsGhostedRobot") >= 2)
    # Re-diagnosis entry reproduction (Dec 23 evening
    # flight, deployed 68e11e89 failed): fresh L4 start,
    # script ghost op runs BEFORE TagSceneEntities
    # creates D3EntityTag. Old SetVisible wrote Ghosted
    # only to a pre-existing tag -> tag created later
    # with Ghosted=false -> every inert gate read false,
    # mercs drove/fired invisible, colliders 0/2.
    ss_src = read("GameMod/ScriptState.cs")
    ds_src = read("GameMod/D3SaveState.cs")
    check("SetVisible creates tag if missing",
          "AddComponent<D3EntityTag>" in ss_src)
    check("IsGhostedRobot store fallback",
          "ObjectStateGhosted" in ss_src and
          "ObjectStates.TryGetValue" in ss_src)
    check("heal call sites tag-scene/complete/robot-start",
          ds_src.count("HealGhostedRobot") >= 3 and
          "HealGhostedRobots" in ss_src)
    check("ScriptState gates + park",
          "Robot_set_AI_mode_GhostGate" in
          read("GameMod/ScriptState.cs") and
          "AIModeType.ASLEEP" in read("GameMod/ScriptState.cs"))
    r = subprocess.run(["git", "-C", a.repo, "diff", a.base,
                        "--", "GameMod"], capture_output=True,
                       text=True, errors="replace")
    added = "\n".join(l for l in r.stdout.splitlines()
                      if l.startswith("+") and
                      not l.startswith("+++"))
    for lit in ("d3_sp_level04", "BlackPyro", "BPMain",
                "BPSideKick", "CloakMerc", "Suzuki", "PTMC"):
        check("no added code literal %s" % lit,
              ('"%s"' % lit) not in added and lit not in
              [w for w in added.split() if w == lit])
    print("CHECKS %d FAIL %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s" % FAILS); return 1
    print("VERDICT PASS"); return 0

if __name__ == "__main__":
    sys.exit(main())
