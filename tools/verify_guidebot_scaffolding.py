#!/usr/bin/env python
# verify_guidebot_scaffolding.py -- one named verifier for the
# GuideBot terrain scaffolding DLL job (Dec 5 2026). Holds every check:
#   pre  phase: built DLL exists + differs from the live base, the new
#        outside-waypoint rule + BNode loader in the built DLL
#        (markers), the probes + MaybeFire fix + purple fix + fire zone
#        + reflection-probe fix still present, source/branch state
#        (branch live, HEAD descends from d46f842), rule shape in
#        source (placed first, fresh-containment outside test,
#        kBNodePreferOpenAir, TO_GOAL submode hold), protected files
#        untouched, sidecar present + readable + valid at BOTH level
#        locations (390 nodes / 1214 edges, chains match the
#        investigation), .sp/.zip unchanged, live DLL still the base
#        build, game not running.
#   post phase: backup present with the pre-deploy hashes, deployed
#        DLL == built DLL (hash + size), .sp/.zip unchanged, rule +
#        loader + probes + MaybeFire fix + no-regression markers in
#        the DEPLOYED DLL, sidecar still valid at both locations,
#        game not running.
# Read-only: never edits, builds, or deploys anything.
# Usage: C:\Python314\python.exe tools\verify_guidebot_scaffolding.py --phase pre|post
# Exit code 0 = all checks PASS; 1 = any FAIL.

import argparse
import hashlib
import json
import os
import subprocess
import sys

OLMOD = r"C:\Users\admin\olmod"
GAMEMOD = os.path.join(OLMOD, "GameMod")
BUILT_DLL = os.path.join(GAMEMOD, "bin", "Release", "GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
SP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
ZIP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
ZIP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
SIDECAR_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01-bnodes.json"
SIDECAR_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json"
BACKUP = r"D:\covertd-prop-door-deploy-backup\guidebot-scaffolding-2026-12-05"

BASE_DLL_SHA256 = "ba9a65b68cd798890b63ea9898b5ae904ccf9dc1031acb3eccdc91accdab3865"
# NOTE (Dec 5, mid-job redeploy -- NOT by this job): the .sp/.zip were
# redeployed by the PARALLEL converter reflection-probe fix job
# (converter branch reflection-probe-fix @ e0df164, "export None so
# the headless editor generates zero probes") at 12:18:48 (.sp) and
# 12:20:28 (.zip) on Dec 5, AFTER this job's baseline check (which
# saw 4ecd9846... / 11588df2...). The sidecar was NOT touched by it
# (still 3aa2c27a... at both locations -- NODE data is unchanged by
# the probe fix). This job does not change the .sp/.zip; the expected
# hashes below are the post-redeploy on-disk values, so the verifier
# still guards "unchanged by THIS job" (any further change between
# the pre and post phases fails). Old pair, for the record:
# .sp 4ecd984689c5e87eeba65280582925722144b491c3c3b407e8ec351119c2ca84,
# .zip 11588df227f3c5a8eeca6c67d3a62e9dc98267349f3b5a034ed73e93f2c03045.
LIVE_SP_SHA256 = "c528cc22850a76342dc35f50b0b4a6325b0271c0619fb5266bd2a049cab1547e"
LIVE_ZIP_SHA256 = "67a0a421a1f7173cd9195f6b0f8b123fa5756caeaf7df80162d48c66eb31ad7c"
SIDECAR_SHA256 = "3aa2c27a212a4e4c13462113fd42bf5ba400c83bbf842c4161d7eac9cc7bb1c7"

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
BNODE_MARKERS = [
    "GuidebotBnodes", "TryBNodeOutsideDestination", "SelectBNodeChain",
    "LiftBNodeWaypoint", "FindBNodeGoalSegment", "LoadBnodesData",
    "GetGraph", "ParseBnodes", "TryGetChain", "TryGetChainEnd",
    "NearestChainDistance", "ClearBNodeChain",
    "[GuidebotBnodes]", "outside=True chain=", "re-entry: bot inside seg ",
    " selected (playerInside=", "loaded bnodes for level",
    "no bnodes sidecar for level",
    "exit_to_room46", "room46_to_exit", "exit_to_room13", "room13_to_exit",
    "-bnodes.json", "BNODES",
]
PREFIX_PROBE_MARKERS = [
    "[MAYBEFIRE PROBE]", "MaybeFireProbePatch",
    "CheckThrower", "SPAWN matcen=",
]
FINALIZER_MARKERS = [
    "[MAYBEFIRE FINALIZER]", "MaybeFireFinalizerPatch",
    "MaybeFireFinalizer", "CheckThrow", "THROW exc=",
]
LIGHT_PROBE_MARKERS = [
    "[LIVE LIGHT AUDIT]", "LiveLightProbePatch",
    "DumpAudit", "TeleportToExitTube",
]
MAYBEFIRE_FIX_MARKERS = [
    "[MAYBEFIRE FIX]", "MaybeFireIndexFix",
    "NormalizeIndex", "TryNormalizeFirePosIndex", "ResetFirePosIndex",
    "WRAPPED type=",
]
NO_REGRESSION_MARKERS = [
    "HideDoorLights", "ClearRegistry",      # purple fix (DoorSkinFix)
    "ComputeZone", "IsInZone",             # fire zone (FireDamage)
    "ReflectionProbeFix", "DisableContainerProbes",
    "_container_reflection_probes",         # reflection-probe fix
]

EXPECTED_CHAINS = {
    "exit_to_room46": (5, 560),
    "room46_to_exit": (5, 560),
    "exit_to_room13": (6, 1195),
    "room13_to_exit": (6, 1195),
}

results = []


def check(name, ok, detail=""):
    results.append((name, bool(ok), detail))
    print(("PASS " if ok else "FAIL ") + name + ((" -- " + detail) if detail else ""))


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def file_bytes(path):
    with open(path, "rb") as f:
        return f.read()


def marker_present(data, marker):
    return (marker.encode("utf-8") in data) or (marker.encode("utf-16-le") in data)


def git(args):
    p = subprocess.run(["git"] + args, cwd=OLMOD, capture_output=True, text=True)
    # NOTE: strip newlines only, NOT spaces -- git status --short
    # encodes the index/worktree state in the first two columns, so
    # stripping the whole output would eat the first line's leading
    # status column and break the P4d path parse.
    return p.stdout.strip("\n"), p.stderr.strip(), p.returncode


def game_running():
    p = subprocess.run(["tasklist", "/FI", "IMAGENAME eq Overload.exe"],
                       capture_output=True, text=True)
    return "Overload.exe" in p.stdout


def sidecar_ok(path):
    """Sidecar file: hash matches, JSON parses, counts + chains match
    the investigation (exit->46 5 hops/cost 560, exit->13 6/1195)."""
    try:
        if sha256(path) != SIDECAR_SHA256:
            return False, "hash mismatch"
    except Exception as e:
        return False, "unreadable (%s)" % e
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
    except Exception as e:
        return False, "bad JSON (%s)" % e
    if data.get("format") != "BNODES":
        return False, "format=%r" % data.get("format")
    if data.get("version") != 1:
        return False, "version=%r" % data.get("version")
    if data.get("tag") != "d3_sp_level01":
        return False, "tag=%r" % data.get("tag")
    if data.get("total_nodes") != 390:
        return False, "total_nodes=%r" % data.get("total_nodes")
    if data.get("total_edges") != 1214:
        return False, "total_edges=%r" % data.get("total_edges")
    slots = data.get("slots") or {}
    counted_nodes = sum(len(v) for v in slots.values())
    counted_edges = sum(len(n.get("edges") or []) for v in slots.values() for n in v)
    if counted_nodes != 390 or counted_edges != 1214:
        return False, "recount nodes=%d edges=%d" % (counted_nodes, counted_edges)
    chains = data.get("chains") or {}
    for name, (hops, cost) in EXPECTED_CHAINS.items():
        c = chains.get(name)
        if c is None:
            return False, "missing chain %s" % name
        if c.get("hops") != hops or c.get("cost") != cost:
            return False, "chain %s hops=%r cost=%r" % (name, c.get("hops"), c.get("cost"))
        nodes = c.get("nodes") or []
        if len(nodes) != hops + 1:
            return False, "chain %s node count %d" % (name, len(nodes))
        for room, index in nodes:
            slot = slots.get(str(room))
            if slot is None or index < 0 or index >= len(slot):
                return False, "chain %s node %s:%s unresolved" % (name, room, index)
    return True, "390 nodes / 1214 edges, 4 chains match (exit->46 5/560, exit->13 6/1195)"


def check_markers(data, markers):
    return [m for m in markers if not marker_present(data, m)]


def phase_pre(built_sha):
    # P1: built DLL exists, changed vs the live base.
    ok = os.path.isfile(BUILT_DLL)
    size = os.path.getsize(BUILT_DLL) if ok else 0
    check("P1 built DLL exists and differs from live base ba9a65b6",
          ok and built_sha != BASE_DLL_SHA256,
          "size=%d sha256=%s" % (size, built_sha) if ok else "missing")
    data = file_bytes(BUILT_DLL) if ok else b""
    # P2: new rule + loader markers in the built DLL.
    missing = check_markers(data, BNODE_MARKERS)
    check("P2 BNode rule + loader in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(BNODE_MARKERS))
    # P2b-d: probes still present in the built DLL.
    missing = check_markers(data, PREFIX_PROBE_MARKERS)
    check("P2b MaybeFire Prefix probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = check_markers(data, FINALIZER_MARKERS)
    check("P2c MaybeFire Finalizer probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = check_markers(data, LIGHT_PROBE_MARKERS)
    check("P2d light probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    # P2e: MaybeFire fix still present in the built DLL.
    missing = check_markers(data, MAYBEFIRE_FIX_MARKERS)
    check("P2e MaybeFire fix still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_FIX_MARKERS))
    # P3: no-regression markers in the built DLL.
    missing = check_markers(data, NO_REGRESSION_MARKERS)
    check("P3 purple fix + fire zone + reflection-probe fix still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    # P4: source + branch state.
    src = os.path.join(GAMEMOD, "GuidebotBnodes.cs")
    steer = os.path.join(GAMEMOD, "GuidebotSteering.cs")
    csproj = os.path.join(GAMEMOD, "GameMod.csproj")
    src_ok = os.path.isfile(src) and os.path.isfile(steer)
    inc_ok = False
    try:
        with open(csproj, "r", encoding="utf-8-sig") as f:
            inc_ok = '<Compile Include="GuidebotBnodes.cs" />' in f.read()
    except Exception:
        inc_ok = False
    branch, _, _ = git(["branch", "--show-current"])
    head, _, _ = git(["log", "--oneline", "-1"])
    _, _, anc_rc = git(["merge-base", "--is-ancestor", "d46f842", "HEAD"])
    check("P4 source present + csproj include + branch live + HEAD descends from d46f842",
          src_ok and inc_ok and branch == "live" and anc_rc == 0,
          "src=%s include=%s branch=%s head=%s ancestor_rc=%d" % (src_ok, inc_ok, branch, head, anc_rc))
    # P4b: rule shape in source -- placed FIRST (before the resync),
    # fresh-containment outside test, open-air const, TO_GOAL hold,
    # reach-based advance, own lift, fail-open handoff.
    shape_ok = False
    shape_detail = ""
    try:
        with open(steer, "r", encoding="utf-8-sig") as f:
            text = f.read()
        call = text.find("TryBNodeOutsideDestination(__instance, out bnodeDest)")
        resync = text.find("ResyncPathIndex(__instance);")
        shape_ok = (call > 0 and resync > 0 and call < resync
                    and "FindSegmentContainingWorldPosition(botPos)" in text
                    and "kBNodePreferOpenAir = true" in text
                    and "AIGuidebotSubmodeType.GO_TO_EXIT" in text
                    and "AIGuidebotSubmodeType.GO_TO_SURFACE" in text
                    and "Robot.m_guidebot_goal_segment" in text
                    and "IsPassed(wp, botPos, s_bnodeDir, true, reach)" in text
                    and "LiftBNodeWaypoint" in text
                    and "hit.point.y + 2.5f" in text
                    and "outside=True chain=" in text
                    and "re-entry: bot inside seg " in text)
        shape_detail = "call@%d resync@%d" % (call, resync)
    except Exception as e:
        shape_detail = "read failed: %s" % e
    check("P4b rule shape (first, fresh-containment test, open-air const, TO_GOAL hold, IsPassed advance, own lift, per-tick log, re-entry handoff)",
          shape_ok, shape_detail)
    # P4c: protected files untouched.
    protected = [
        "GameMod/MaybeFireProbe.cs", "GameMod/MaybeFireFinalizer.cs",
        "GameMod/LiveLightProbe.cs", "GameMod/MaybeFireIndexFix.cs",
        "GameMod/MatcenD3BotFix.cs", "GameMod/DoorSkinFix.cs",
        "GameMod/FireDamage.cs", "GameMod/ReflectionProbeFix.cs",
        "GameMod/PresetData.cs", "GameMod/Config.cs",
    ]
    all_clean = True
    dirty = []
    for rel in protected:
        st, _, _ = git(["status", "--short", rel])
        if st != "":
            all_clean = False
            dirty.append(rel + ":" + st)
    check("P4c probe/fix/graft/purple/fire/reflection/crossings/config files untouched",
          all_clean, "dirty=%s" % dirty if dirty else "all clean")
    # P4d: only expected files changed (plus pre-existing untracked).
    allowed = {
        "GameMod/GuidebotSteering.cs", "GameMod/GuidebotBnodes.cs",
        "GameMod/GameMod.csproj", "tools/verify_guidebot_scaffolding.py",
        "GameMod/HostageBillboard.cs",
        "docs/reports/guidebot-seg87-pindown-2026-11-29.md",
        "docs/reports/guidebot-steering-2026-12-02.md",
        "tools/__pycache__/", "tools/verify_reflection_probe_fix.py",
    }
    st, _, _ = git(["status", "--short"])
    unexpected = []
    for line in st.splitlines():
        path = line[3:].strip().strip('"')
        if path not in allowed and not path.startswith("tools/__pycache__/"):
            unexpected.append(line)
    check("P4d no unexpected repo changes", not unexpected,
          "unexpected=%s" % unexpected if unexpected else "only expected files")
    # P5: sidecar present + readable + valid at BOTH level locations.
    ok_steam, detail_steam = sidecar_ok(SIDECAR_STEAM)
    check("P5 sidecar valid at DLC location", ok_steam, detail_steam)
    ok_pd, detail_pd = sidecar_ok(SIDECAR_PD)
    check("P5b sidecar valid at ProgramData location", ok_pd, detail_pd)
    # P6: .sp/.zip unchanged at both locations.
    try:
        sp_ok = sha256(SP_STEAM) == LIVE_SP_SHA256 and sha256(SP_PD) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(ZIP_STEAM) == LIVE_ZIP_SHA256 and sha256(ZIP_PD) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("P6 .sp unchanged at both locations", sp_ok)
    check("P6b .zip unchanged at both locations", zip_ok)
    # P7: live DLL still the base build; game not running.
    try:
        live_ok = sha256(LIVE_DLL) == BASE_DLL_SHA256
    except Exception:
        live_ok = False
    check("P7 live DLL still base build ba9a65b6", live_ok)
    check("P7b game not running", not game_running())


def phase_post(built_sha, built_size):
    # D1: backup present with the pre-deploy hashes.
    b_dll = os.path.join(BACKUP, "GameMod.dll")
    b_sp = os.path.join(BACKUP, "d3_sp_level01.sp")
    b_zip = os.path.join(BACKUP, "d3_sp_level01.zip")
    try:
        dll_ok = sha256(b_dll) == BASE_DLL_SHA256
    except Exception:
        dll_ok = False
    try:
        sp_ok = sha256(b_sp) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(b_zip) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("D1 backup DLL is base build ba9a65b6", dll_ok)
    check("D1b backup .sp matches live", sp_ok)
    check("D1c backup .zip matches live", zip_ok)
    # D2: deployed DLL == built DLL (hash + size).
    try:
        dep_sha = sha256(LIVE_DLL)
        dep_size = os.path.getsize(LIVE_DLL)
    except Exception:
        dep_sha, dep_size = "", 0
    check("D2 deployed DLL == built DLL", dep_sha == built_sha and dep_size == built_size,
          "deployed=%s size=%d built=%s size=%d" % (dep_sha, dep_size, built_sha, built_size))
    # D3: .sp/.zip unchanged at both locations.
    try:
        sp_ok = sha256(SP_STEAM) == LIVE_SP_SHA256 and sha256(SP_PD) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(ZIP_STEAM) == LIVE_ZIP_SHA256 and sha256(ZIP_PD) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("D3 .sp unchanged at both locations", sp_ok)
    check("D3b .zip unchanged at both locations", zip_ok)
    # D4: rule + loader + probes + MaybeFire fix + no-regression
    # markers in the DEPLOYED DLL.
    try:
        data = file_bytes(LIVE_DLL)
    except Exception:
        data = b""
    missing = check_markers(data, BNODE_MARKERS)
    check("D4 BNode rule + loader in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(BNODE_MARKERS))
    missing = check_markers(data, PREFIX_PROBE_MARKERS)
    check("D4b MaybeFire Prefix probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = check_markers(data, FINALIZER_MARKERS)
    check("D4c MaybeFire Finalizer probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = check_markers(data, LIGHT_PROBE_MARKERS)
    check("D4d light probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = check_markers(data, MAYBEFIRE_FIX_MARKERS)
    check("D4e MaybeFire fix in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_FIX_MARKERS))
    missing = check_markers(data, NO_REGRESSION_MARKERS)
    check("D4f purple fix + fire zone + reflection-probe fix in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    # D5: sidecar still valid at both locations.
    ok_steam, detail_steam = sidecar_ok(SIDECAR_STEAM)
    check("D5 sidecar valid at DLC location", ok_steam, detail_steam)
    ok_pd, detail_pd = sidecar_ok(SIDECAR_PD)
    check("D5b sidecar valid at ProgramData location", ok_pd, detail_pd)
    # D6: game not running (checked at deploy time; re-confirm now).
    check("D6 game not running", not game_running())


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--phase", choices=["pre", "post"], required=True)
    args = ap.parse_args()
    built_sha = ""
    built_size = 0
    if os.path.isfile(BUILT_DLL):
        built_sha = sha256(BUILT_DLL)
        built_size = os.path.getsize(BUILT_DLL)
    print("verify_guidebot_scaffolding.py phase=%s built=%s size=%d" % (args.phase, built_sha, built_size))
    if args.phase == "pre":
        phase_pre(built_sha)
    else:
        phase_post(built_sha, built_size)
    fails = [r for r in results if not r[1]]
    print("RESULT: %d PASS, %d FAIL" % (len(results) - len(fails), len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
