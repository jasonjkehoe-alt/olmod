#!/usr/bin/env python3
"""Track B verifier: matcen graft + console DataScroll (Dec 16 2026).

Flight (L1, DLL f6577d22 / OLMod 598146e): 5 matcen Squidnew spawns
all "[MatcenD3Bot] graft failed (no poc body collider) -- v1 skin
stands"; Jason saw them invisible/unhittable, shooting green plasma.
Consoles went LOGIN -> DataScroll (black/red, correct texture) but
the scroll never moved; TextureMotion logged mask NULL for
datascroll on the 10 wall screens.

Root causes proven on disk:
1. Poc prefabs are rigs now: body (SphereCollider, no renderer) ->
   moving_smN parts (renderers, no colliders). Old graft took the
   first MeshFilter (moving_sm0), found no collider on it, failed
   AFTER HideStockVisuals deactivated the stock body, and never
   restored it. Fix: validate + clone the whole body subtree
   before hiding; restore stock on any failure; bind keyframes.
2. Face-swap stage guard was re-checked every tick. Stage 0
   DataScroll is guarded qUserFlag(n)==false and the console
   script sets that flag true right after entry, freezing the
   scroll at offset 0. Fix: guard gates entry only; the applied
   stage keeps scrolling; a held due stage holds the previous.
   TextureMotion mask NULL is correct for red-on-black datascroll
   (0.0% bright cores) and is not the cause: the 10 cc_wall_04a
   wall screens scroll unmasked (control).

Independent measures: flight-log census, live L1/L2 sidecar census,
source-order trace (validate before hide), shipped-helper harness
on live (failing control: helpers missing) vs staged DLL, and a
console offset simulation through the shipped helpers. Poc rig
census + renders are in the flight report (UnityPy, VM side).

Usage:
  python tools/verify_track_b_matcen_console.py \
      --staged-dll D:\\track-b-matcen-console-olmod-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --repo D:\\track-b-matcen-console-olmod-wt --base 598146e \
      --log <output_log.txt>
Exit 0 iff every check passes (controls included).
"""
import argparse, hashlib, json, os, subprocess, sys, tempfile

FAILS = []
CHECKS = [0]

def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-74s %s %s" % (name, "PASS" if ok else "FAIL", detail))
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
                       capture_output=True, text=True, errors="replace")
    return r.returncode, r.stdout

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="598146e")
    ap.add_argument("--log", default="")
    ap.add_argument("--dlc-dir", default=r"C:\Program Files (x86)\Steam"
                    r"\steamapps\common\Overload\DLC")
    args = ap.parse_args()

    print("== inputs ==")
    for label, p in (("staged", args.staged_dll), ("live", args.live_dll)):
        check("%s DLL exists" % label, os.path.exists(p), p)
        if os.path.exists(p):
            print("    %s sha256 %s" % (label, sha256(p)))
    check("staged != live DLL",
          sha256(args.staged_dll) != sha256(args.live_dll))
    check("live DLL is f6577d22 (Dec 16 flight build)",
          sha256(args.live_dll).startswith("f6577d22"))

    if args.log and os.path.exists(args.log):
        print("== flight log census ==")
        log = open(args.log, errors="replace").read()
        check("5x graft failed (no poc body collider)",
              log.count("graft failed (no poc body collider)") == 5)
        check("5x graft failed (validation) Squidnew",
              log.count("graft failed (validation)") == 5)
        check("5x MatcenSkin Squidnew slot=1 renderers=25",
              log.count("[MatcenSkin] matcen=(738.5, 54.1, 451.2) "
                        "type=RECOILB d3=Squidnew") == 5)
        check("matcen Squids latched weapons/HP (shooting, alive)",
              log.count("latched matcen spawn Squidnew") == 5 and
              log.count("Squidnew HP 50 via matcen spawn") == 5)
        check("matcen Squid keyframes: carrier lacks track child x5",
              log.count("Squidnew carrier lacks a track child") == 5)
        check("placed Squidnew keyframes driving (control)",
              "driving Squidnew (11 tracks, 5 ranges)" in log)
        check("3 consoles face -> DataScroll at 0s",
              log.count("face -> DataScroll at 0s") == 3)
        check("console flags flip true after entry (1/4/5)",
              all(("flag[%d]=True" % n) in log for n in (1, 4, 5)))
        check("later console stages still applied",
              "face -> DataClasLog at 22s" in log and
              "face -> DataCrash at 16s" in log and
              "face -> DataPlogo at 16s" in log)
        check("TextureMotion datascroll scrolling x10 (wall control)",
              log.count("scrolling 'datascroll' (material "
                        "'cc_wall_04a'): slide_u=0, slide_v=1") == 10)
        check("TextureMotion mask NULL datascroll x10 (red-on-black)",
              log.count("mask NULL for 'datascroll'") == 10 and
              "coverage 0.0% >= 450, dark 83.7%" in log)
        check("0 exceptions in log", "Exception" not in log)

    print("== live sidecar census ==")
    l1 = json.load(open(os.path.join(
        args.dlc_dir, "d3_sp_level01-sidecar.json")))
    consoles = [r for r in l1["scripted_lighting"]
                if r["kind"] == "face_texture_swap"
                and r["consumer_active"]]
    check("L1 3 active console face swaps", len(consoles) == 3)
    check("L1 stage0 DataScroll slide_v=1 guard qUserFlag==false x3",
          all(r["stages"][0]["texture"] == "DataScroll" and
              r["stages"][0]["slide_v"] == 1.0 and
              "qUserFlag" in r["stages"][0]["guard"] and
              "==false" in r["stages"][0]["guard"]
              for r in consoles))
    check("L1 matcen prod Squidnew/Squidnew",
          len(l1["matcens"]) == 1 and
          l1["matcens"][0]["prod_1"] == "Squidnew" and
          l1["matcens"][0]["prod_2"] == "Squidnew")
    l2 = json.load(open(os.path.join(
        args.dlc_dir, "d3_sp_level02-sidecar.json")))
    prods = sorted({p for m in l2["matcens"]
                    for p in (m["prod_1"], m["prod_2"])})
    check("L2 matcen prods are rigged-body types (universal clone)",
          prods == ["D3bot20", "RAS1 Light Security Flyer",
                    "Squidnew", "Tubbs"], str(prods))
    statics = [s for r in l2["scripted_lighting"]
               if r["kind"] == "face_texture_swap"
               and r["consumer_active"]
               for s in r["stages"] if s["texture"] == "Staticscrolling"]
    check("L2 Staticscrolling slide_v=5 guard var>7 (held-stage case)",
          len(statics) > 0 and
          all(s["slide_v"] == 5.0 for s in statics) and
          any("qUserVarValue" in s["guard"] for s in statics),
          "%d stages" % len(statics))

    print("== source trace ==")
    rc, base_matcen = git(args.repo, "show",
                          "%s:GameMod/MatcenD3BotFix.cs" % args.base)
    check("base MatcenD3BotFix readable", rc == 0)
    check("CONTROL base: HideStockVisuals before collider check",
          base_matcen.index("GraftCounts c = HideStockVisuals(robot);") <
          base_matcen.index("pocRenderer.GetComponent<SphereCollider>()"))
    check("CONTROL base: first-MeshFilter graft, no body clone",
          "GraftSquidBody" in base_matcen and
          "Instantiate" not in base_matcen)
    rc, base_face = git(args.repo, "show",
                        "%s:GameMod/ScriptedFaceSwaps.cs" % args.base)
    check("CONTROL base: guard early-return freezes scroll",
          "if (!guardPass)" in base_face and
          "ScrollStageIndex" not in base_face)
    matcen_src = open(os.path.join(args.repo, "GameMod",
                      "MatcenD3BotFix.cs"),
                      encoding="utf-8", errors="replace").read()
    graft = matcen_src[matcen_src.index("internal static GraftCounts? GraftD3Body"):]
    check("staged: ValidatePocBody before hiding stock",
          graft.index("ValidatePocBody(pocBody") <
          graft.index("SetStockVisualsActive(stockVisuals, false)"))
    check("staged: clones whole poc body subtree",
          "Instantiate(\n                    pocBody.gameObject)" in graft
          or "Instantiate(pocBody.gameObject)" in graft)
    check("staged: restore stock on failure after hide",
          "if (stockHidden)" in graft and
          "SetStockVisualsActive(stockVisuals, true)" in graft)
    check("staged: old graft dropped (pooled reuse), legacy name known",
          "IsGraftChildName(child.name)" in graft and
          '"D3SquidBody"' in matcen_src)
    check("staged: keyframe latch after graft (rig bind)",
          "BotKeyframeDriver.OnLatched(robot, prod)" in matcen_src)
    check("staged: no first-MeshFilter graft remains",
          "GraftSquidBody" not in matcen_src)
    face_src = open(os.path.join(args.repo, "GameMod",
                    "ScriptedFaceSwaps.cs"),
                    encoding="utf-8", errors="replace").read()
    check("staged: guard gates entry only (ShouldApplyStage)",
          "ShouldApplyStage(" in face_src and
          "if (!guardPass)" not in face_src)
    check("staged: applied stage scrolls via ScrollStageIndex",
          "ScrollStageIndex(" in face_src)

    print("== diff scope vs base ==")
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    changed = sorted(x.strip() for x in diff.splitlines() if x.strip())
    allowed = {"GameMod/MatcenD3BotFix.cs",
               "GameMod/ScriptedFaceSwaps.cs",
               "tools/verify_track_b_matcen_console.py",
               "tools/verify_track_b_harness.cs"}
    check("only 2 GameMod files + verifier pair changed",
          set(changed) <= allowed, str(changed))

    print("== harness: shipped helpers, live vs staged ==")
    tmp = tempfile.mkdtemp(prefix="track_b_verify_")
    probe = os.path.join(tmp, "verify_track_b_harness.exe")
    managed = (r"C:\Program Files (x86)\Steam\steamapps\common"
               r"\Overload\Overload_Data\Managed")
    csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    harness_src = os.path.join(args.repo, "tools",
                               "verify_track_b_harness.cs")
    r = subprocess.run(
        [csc, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(managed, "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(managed, "UnityEngine.dll"),
         "/reference:" + os.path.join(managed, "UnityEngine.CoreModule.dll"),
         harness_src],
        capture_output=True, text=True, errors="replace", timeout=300)
    check("harness compiles", r.returncode == 0 and os.path.exists(probe),
          (r.stdout + r.stderr)[-500:])

    def run(dll):
        # 0Harmony next to the DLL for reflection load (AGENTS.md).
        r = subprocess.run([probe, dll], capture_output=True,
                           text=True, errors="replace", timeout=300)
        return r.stdout + r.stderr

    live_out = run(args.live_dll)
    staged_out = run(args.staged_dll)
    print("    live:   " + " | ".join(live_out.splitlines()))
    print("    staged: " + " | ".join(staged_out.splitlines()))
    check("CONTROL live helpers missing (flight build)",
          "HELPER face=False matcen=False" in live_out)
    check("staged helpers present",
          "HELPER face=True matcen=True" in staged_out)
    check("staged apply semantics (entry only)",
          "APPLY entry=True sameGuardFlipped=False dueHeld=False "
          "duePass=True" in staged_out)
    check("staged scroll index (applied scrolls, held holds previous)",
          "SCROLLIDX appliedGuardFlipped=0 noneAppliedHeld=-1 "
          "holdPrevious=0 duePass=1" in staged_out)
    check("staged console offsets scroll 0->1 over 6s window",
          "OFFSETS 0.00 0.50 0.00 0.50 0.00 0.50 0.00 0.50 "
          "0.00 0.50 0.00 0.50 0.00" in staged_out)
    check("staged graft plan gate",
          "GRAFTPLAN rig=True noCollider=False noRenderers=False "
          "badRenderer=False noBody=False" in staged_out)
    check("staged body/track/graft names",
          "NAMES body=True moving=False track=True graftNew=True "
          "graftLegacy=True stock=False" in staged_out)
    check("harness DONE both", "DONE" in live_out and
          "DONE" in staged_out)

    print("TRACK B VERIFY FAILS: %d (%d checks)" % (len(FAILS), CHECKS[0]))
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
