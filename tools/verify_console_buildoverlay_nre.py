#!/usr/bin/env python3
"""Console BuildOverlay NRE verifier (Wave 1D, Dec 13, 2026).

Bug (Dec 13 evening flight, sole exception): ScriptedFaceSwaps
.StartLevel selected scripted_lighting records on ConsumerActive
alone. consumer_active is per-kind: the 4 room_fog records are
active for RoomFog and carry FaceVerts=null. After the 3 console
overlays, BuildOverlay(room_fog FireRoomTrap) NRE'd on
FaceVerts.Length, aborting StartLevel before the driver was
created -- later console stages/scroll never ticked.

Fix: kind filter via shipped pure helper
FaceSwapScheduleMath.IsFaceSwapConsumerRecord (mirrors RoomFog),
geometry guard HasOverlayGeometry at BuildOverlay entry, and
per-record try/catch so one bad record cannot abort StartLevel.

Measures differently from the fix:
- Shipped parser (D3Sidecar.Get) driven offline on the real live
  L1 .sp/sidecar pair, for BOTH the live DLL (failing control:
  helpers MISSING, old active-only selection over the parser's
  own records reaches a room_fog record with verts=-1 as the 4th
  BuildOverlay call -- the flight NRE) and the staged DLL
  (selector picks exactly the 3 consoles, geometry guard accepts
  them and rejects every other record).
- Synthetic selector/geometry cases through the shipped helpers
  (future active kind, null kind, malformed geometry).
- Schedule math regression (stage index / scroll wrap).
- Parser output identical live vs staged (REC lines): fog,
  beacon census, consoles/claws untouched by the fix.
- Diff scope vs base: ScriptedFaceSwaps.cs + this verifier pair
  only; RoomFog/RotatingLights/LoginAlarm/DataClawMotion/
  ConsoleMotion/D3Sidecar/GuidebotSteering byte-identical.
BuildOverlay is not called offline (Unity icalls throw
SecurityException outside the player; probed Dec 13).

Usage:
  python tools/verify_console_buildoverlay_nre.py \
      --staged-dll D:\\wave1d-console-nre-olmod-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --repo D:\\wave1d-console-nre-olmod-wt --base ddc82bc
Exit 0 iff every check passes (controls included).
"""
import argparse, hashlib, json, os, re, subprocess, sys, tempfile

FAILS = []
CHECKS = [0]

def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-72s %s %s" % (name, "PASS" if ok else "FAIL", detail))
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
    ap.add_argument("--base", default="ddc82bc")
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
    check("live DLL is 37330be3 (flight build)",
          sha256(args.live_dll).startswith("37330be3"))

    sidecar_path = os.path.join(args.dlc_dir, "d3_sp_level01-sidecar.json")
    sp_path = os.path.join(args.dlc_dir, "d3_sp_level01.sp")
    sidecar = json.load(open(sidecar_path))
    recs = sidecar["scripted_lighting"]
    seg_count = sidecar["sp_segment_count"]
    print("    sidecar scripted_lighting=%d segments=%d" %
          (len(recs), seg_count))

    print("== live sidecar census (independent of fix) ==")
    kinds = [(r["kind"], r["consumer_active"]) for r in recs]
    face_active = [i for i, (k, a) in enumerate(kinds)
                   if k == "face_texture_swap" and a]
    fog_active = [i for i, (k, a) in enumerate(kinds)
                  if k == "room_fog" and a]
    old_sel = [i for i, (k, a) in enumerate(kinds) if a]
    check("3 active face_texture_swap (consoles)", len(face_active) == 3,
          str(face_active))
    check("4 active room_fog (RoomFog consumer)", len(fog_active) == 4,
          str(fog_active))
    check("old active-only selection reaches fog as 4th call",
          old_sel[:3] == face_active and old_sel[3] in fog_active,
          "old_sel=%s" % old_sel)
    fourth = recs[old_sel[3]]
    check("4th old-selection record has no face geometry",
          fourth["kind"] == "room_fog" and not fourth.get("face_verts"),
          "trigger=%s" % (fourth.get("trigger") or {}).get("name"))

    print("== source trace: base vs staged StartLevel ==")
    rc, base_src = git(args.repo, "show",
                       "%s:GameMod/ScriptedFaceSwaps.cs" % args.base)
    check("base source readable", rc == 0)
    base_loop = base_src.split("foreach (D3Sidecar.ScriptedLightingRecord")[1] \
        .split("Debug.Log(\"[ScriptedFaceSwaps] StartLevel:")[0] \
        if "foreach (D3Sidecar.ScriptedLightingRecord" in base_src else ""
    check("CONTROL base loop: ConsumerActive only, no Kind check",
          "ConsumerActive" in base_loop and "Kind" not in base_loop)
    check("CONTROL base: no IsFaceSwapConsumerRecord helper",
          "IsFaceSwapConsumerRecord" not in base_src)
    staged_src = open(os.path.join(
        args.repo, "GameMod", "ScriptedFaceSwaps.cs"),
        encoding="utf-8", errors="replace").read()
    check("staged loop uses IsFaceSwapConsumerRecord",
          "IsFaceSwapConsumerRecord(\n                        rec.Kind" in staged_src
          or "IsFaceSwapConsumerRecord(rec.Kind" in staged_src)
    check("staged BuildOverlay guards geometry before CloneInitialMaterial",
          staged_src.index("HasOverlayGeometry(") <
          staged_src.index("Material mat = CloneInitialMaterial"))
    check("staged per-record try/catch around BuildOverlay",
          "overlay failed for" in staged_src)
    check("staged driver creation still after loop",
          staged_src.index("other-kind scripted-lighting") <
          staged_src.index("ScriptedFaceSwapsDriver\""))

    print("== diff scope vs base ==")
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    changed = sorted(x.strip() for x in diff.splitlines() if x.strip())
    allowed = {"GameMod/ScriptedFaceSwaps.cs",
               "tools/verify_console_buildoverlay_nre.py",
               "tools/verify_console_buildoverlay_nre_harness.cs"}
    check("only ScriptedFaceSwaps.cs + verifier pair changed",
          set(changed) <= allowed, str(changed))
    for f in ("GameMod/RoomFog.cs", "GameMod/RotatingLights.cs",
              "GameMod/LoginAlarm.cs", "GameMod/DataClawMotion.cs",
              "GameMod/ConsoleMotion.cs", "GameMod/D3Sidecar.cs",
              "GameMod/GuidebotSteering.cs"):
        check("%s untouched (fog/beacon/console regression)" % f,
              f not in changed)

    print("== harness: shipped parser + helpers, live vs staged ==")
    tmp = tempfile.mkdtemp(prefix="wave1d_verify_")
    probe = os.path.join(tmp, "verify_console_buildoverlay_nre_harness.exe")
    managed = (r"C:\Program Files (x86)\Steam\steamapps\common"
               r"\Overload\Overload_Data\Managed")
    csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    harness_src = os.path.join(
        args.repo, "tools", "verify_console_buildoverlay_nre_harness.cs")
    r = subprocess.run(
        [csc, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(managed, "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(managed, "UnityEngine.dll"),
         "/reference:" + os.path.join(managed, "UnityEngine.CoreModule.dll"),
         "/reference:" + os.path.join(managed, "Newtonsoft.Json.dll"),
         harness_src],
        capture_output=True, text=True, errors="replace", timeout=300)
    check("harness compiles", r.returncode == 0 and os.path.exists(probe),
          (r.stdout + r.stderr)[-500:])

    def run(dll):
        r = subprocess.run([probe, dll, "d3_sp_level01", sp_path,
                            str(seg_count)],
                           capture_output=True, text=True,
                           errors="replace", timeout=300)
        return r.stdout + r.stderr

    live_out = run(args.live_dll)
    staged_out = run(args.staged_dll)

    def rec_lines(out):
        return [l for l in out.splitlines() if l.startswith("REC ")]
    def parse_rec(l):
        d = {}
        m = re.match(r"REC (\d+) (.*)", l)
        d["i"] = int(m.group(1))
        for kv in m.group(2).split(" "):
            if "=" in kv:
                k, v = kv.split("=", 1)
                d[k] = v
        return d

    for label, out in (("live", live_out), ("staged", staged_out)):
        check("%s harness: no throw, data loaded" % label,
              "THREW False" in out and "DATA null=False" in out,
              out[-400:] if "DATA" not in out else "")
        check("%s harness: DONE" % label, "DONE" in out)
    live_recs = [parse_rec(l) for l in rec_lines(live_out)]
    staged_recs = [parse_rec(l) for l in rec_lines(staged_out)]
    check("parser records == sidecar census", len(live_recs) == len(recs),
          "%d vs %d" % (len(live_recs), len(recs)))
    check("parser output identical live vs staged (fog/beacon/console)",
          rec_lines(live_out) == rec_lines(staged_out))
    for label, out in (("live", live_out), ("staged", staged_out)):
        for c in ("COUNT Consoles=3", "COUNT Claws=3",
                  "COUNT ScriptedLighting=%d" % len(recs)):
            check("%s %s" % (label, c), c in out)

    print("== failing control: live DLL ==")
    check("CONTROL live helpers MISSING",
          "HELPER IsFaceSwapConsumerRecord=False HasOverlayGeometry=False"
          in live_out)
    parser_old_sel = [r["i"] for r in live_recs if r["active"] == "True"]
    check("CONTROL old selection over shipped-parser records = census",
          parser_old_sel == old_sel, str(parser_old_sel))
    fourth_rec = live_recs[parser_old_sel[3]]
    check("CONTROL 4th BuildOverlay call: room_fog, verts=-1 (NRE site)",
          fourth_rec["kind"] == "room_fog" and fourth_rec["verts"] == "-1"
          and fourth_rec["uvs"] == "-1" and fourth_rec["stages"] == "0",
          str(fourth_rec))
    check("CONTROL first 3 calls are the consoles with geometry",
          all(live_recs[i]["kind"] == "face_texture_swap" and
              int(live_recs[i]["verts"]) >= 3 for i in parser_old_sel[:3]))

    print("== staged selection + geometry (shipped helpers) ==")
    check("staged helpers present",
          "HELPER IsFaceSwapConsumerRecord=True HasOverlayGeometry=True"
          in staged_out)
    recsel = {int(m.group(1)): m.group(2) for m in
              re.finditer(r"RECSEL (\d+) -> (\w+)", staged_out)}
    recgeo = {int(m.group(1)): m.group(2) for m in
              re.finditer(r"RECGEO (\d+) -> (\w+)", staged_out)}
    check("selector picks exactly the 3 consoles",
          sorted(i for i, v in recsel.items() if v == "True") == face_active,
          str(recsel))
    check("selector rejects all 4 active room_fog",
          all(recsel[i] == "False" for i in fog_active))
    check("geometry guard accepts consoles, rejects all others",
          all((recgeo[i] == "True") == (i in face_active)
              for i in recgeo), str(recgeo))
    for line in ("SEL kind=room_fog active=True -> False",
                 "SEL kind=face_texture_swap active=True -> True",
                 "SEL kind=face_texture_swap active=False -> False",
                 "SEL kind=future_kind active=True -> False",
                 "SEL kind=<null> active=True -> False",
                 "SEL kind=placed_object_light active=True -> False",
                 "GEO v=4 u=4 s=5 n=1 -> True",
                 "GEO v=-1 u=-1 s=0 n=0 -> False",
                 "GEO v=2 u=2 s=1 n=1 -> False",
                 "GEO v=4 u=3 s=1 n=1 -> False",
                 "GEO v=4 u=4 s=0 n=1 -> False",
                 "GEO v=4 u=4 s=1 n=0 -> False"):
        check("synthetic: " + line, line in staged_out)

    print("== console schedule regression ==")
    expect_labels = {
        "PrimaryLoginSwitch": "0s:DataScroll,6s:DataSwit,12s:DataMatDef,18s:DataSecAlrt,22s:DataClasLog,",
        "RightConsoleSwitch": "0s:DataScroll,6s:DataDrav,12s:DataLab,16s:DataCrash,",
        "LeftConsoleSwitch": "0s:DataScroll,6s:DataCED,12s:DataBoss,16s:DataPlogo,",
    }
    for trig, labels in expect_labels.items():
        check("%s stages intact" % trig,
              ("trigger=%s" % trig) in staged_out and
              ("stageLabels=" + labels) in staged_out)
    for line in ("STAGE t=-1 -> -1", "STAGE t=0 -> 0", "STAGE t=5.9 -> 0",
                 "STAGE t=6 -> 1", "STAGE t=21 -> 3", "STAGE t=22 -> 4",
                 "STAGE t=100 -> 4",
                 "SCROLL slideV1 speed1 t0.25 -> 0,0.25",
                 "SCROLL wrap t1.25 -> 0.25"):
        check("schedule math: " + line, line in staged_out)

    print("== fog regression (parser payload intact) ==")
    fog_recs = [r for r in staged_recs if r["kind"] == "room_fog"]
    check("4 fog records, all active, stages+rooms parsed",
          len(fog_recs) == 4 and
          all(r["active"] == "True" and int(r["fogStages"]) > 0 and
              int(r["fogRooms"]) > 0 for r in fog_recs),
          str([(r["trigger"], r["fogStages"], r["fogRooms"])
               for r in fog_recs]))

    print("\n%d checks, %d FAIL" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED: " + "; ".join(FAILS))
        return 1
    print("ALL PASS (controls included)")
    return 0

if __name__ == "__main__":
    sys.exit(main())
