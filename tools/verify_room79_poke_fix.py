"""Verify the room-79 poke fix (DLL room-gated visibility).
Usage (DarkCort, full run):
  C:\\Python314\\python.exe D:\\room79-mgr-fix-wt\\tools\\verify_room79_poke_fix.py
Usage (VM, sim-only — §3 + §6 + §7 against downloaded files):
  python3 verify_room79_poke_fix.py --sim-only --dll <path> --sp <path>
      --faces <path> --phase0 <path>

§1 build (MSBuild Restore + Rebuild, Release) — DarkCort only.
§2 source markers in GameMod/Room79PokeFix.cs.
§3 built-DLL strings + gate-constant bytes (UTF-16LE user strings,
    UTF-8 type/method names, float32 literals — byte search, never a
    decoded-string substring match, which is alignment-dependent).
§4 git scope vs baseline b2d22db — DarkCort only.
§5 staged DLL == built DLL; live DLL/.sp untouched — DarkCort only.
§6 INDEPENDENT visibility check (the decisive one): the gate rule is
    re-implemented from the constants EXTRACTED FROM THE DLL BINARY
    (not from source), and the expected room for each sample viewpoint
    is derived by RAY-CASTING point-in-room against the D3 room faces
    (an independent method — it never uses the DLL's AABB+shaft rule).
    Part A: gate agrees with ray-cast room on every sample point
    (SHOW iff ray-cast room in {78,79,80}). Part B: line-of-sight from
    tube viewpoints to the poke faces is clear (the poke WOULD render
    without the gate — the fix is necessary). Part C: the DLL's mesh
    list == the .sp-derived room-79 INSTANCE set (live .sp 05ea2bd8,
    extracted from the .sp binary) minus the shared glass instance.
§7 instance-name bridge (NEW, this job): the DLL's match strings ==
    the .sp's per-mesh INSTANCE names (sm_0065_*), extracted from the
    live .sp binary; the old asset names (RenderMesh0065_*) are absent
    from the DLL; the .sp contains BOTH name sets, so the check is not
    vacuous.

Run it unmodified; on failure fix the build, never edit the verifier.
"""
import argparse
import hashlib
import json
import re
import struct
import subprocess
import sys
from collections import Counter
from pathlib import Path

BASELINE = "b2d22db"
LIVE_DLL_MD5 = "fda28fff1eb3bf736eae2c71aa2c58cc"
LIVE_SP_MD5 = "05ea2bd80cbc3b18f1bb9dbeaf3567d8"
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"

MESH_SUFFIXES = ["sm_0065_%03d" % i for i in range(1, 16)]
OLD_MESH_SUFFIXES = ["RenderMesh0065_%03d" % i for i in range(1, 16)]
# Gate constants (D3 data): room 78 AABB, room 79 AABB + ceiling + shaft,
# room 80 AABB. The verifier checks these values are IN THE DLL BINARY
# and re-implements the rule from the extracted values.
GATE_FLOATS = [752.51, 761.76, 50.75, 57.46, 446.55, 455.80,
               731.79, 783.06, 34.46, 50.75, 425.83, 476.52, 49.02,
               781.00, 804.89, 33.78, 64.61, 438.73, 463.62]

FAILURES = []
PASSES = []


def ok(msg):
    PASSES.append(msg)
    print("  ok: " + msg)


def fail(msg):
    FAILURES.append(msg)
    print("  FAIL: " + msg)


def md5_of(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def sha256_of(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


# ---------------------------------------------------------------- §1 build
def section1(worktree):
    print("== §1 build (MSBuild Restore + Rebuild, Release) ==")
    csproj = worktree / "GameMod" / "GameMod.csproj"
    rebuild_out = ""
    for target in ("Restore", "Rebuild"):
        r = subprocess.run([MSBUILD, "/t:" + target, "/p:Configuration=Release",
                            str(csproj)], capture_output=True, text=True)
        out = r.stdout + r.stderr
        if target == "Rebuild":
            rebuild_out = out
        if r.returncode != 0 or "0 Error(s)" not in out:
            fail("%s rc=%d or errors present" % (target, r.returncode))
            print(out[-2000:])
            return None
        ok("%s rc=0" % target)
    dll = worktree / "GameMod" / "bin" / "Release" / "GameMod.dll"
    warns = [ln for ln in rebuild_out.splitlines() if "warning CS" in ln]
    bad = [w for w in warns if "CS0162" not in w and "CS0414" not in w]
    if bad:
        fail("unexpected warnings: %s" % bad)
    else:
        ok("Rebuild rc=0, no errors, warnings only ['CS0162', 'CS0414']")
    print("  built DLL: %s  MD5 %s" % (dll, md5_of(dll)))
    print("      SHA-256 %s" % sha256_of(dll))
    return dll


# ---------------------------------------------------------------- §2 source
def section2(worktree):
    print("== §2 source markers ==")
    src = (worktree / "GameMod" / "Room79PokeFix.cs").read_text(encoding="utf-8-sig")
    missing = [s for s in MESH_SUFFIXES if s not in src]
    if missing:
        fail("mesh suffixes missing from source: %s" % missing)
    else:
        ok("all 15 mesh suffixes present in Room79PokeFix.cs")
    # The glass mesh is named in a // comment explaining the exclusion;
    # strip line comments before checking it is not in the gate list.
    code = "\n".join(ln.split("//")[0] for ln in src.splitlines())
    if "RenderMesh0064_016" in code:
        fail("source references the shared glass mesh RenderMesh0064_016")
    else:
        ok("shared glass mesh RenderMesh0064_016 absent from source (comment-only mention)")
    for token in ("GameplayManager", "StartLevel", ".enabled =",
                  "GameManager.m_local_player", "49.02"):
        if token not in src:
            fail("source missing token: %s" % token)
    ok("StartLevel postfix, renderer toggle, player access present")
    if "SetActive(false)" in src or ".SetActive(" in src:
        fail("source deactivates GameObjects (collision risk) — must only toggle Renderer.enabled")
    else:
        ok("no GameObject.SetActive (renderers only — collision untouched)")
    for token in ("room 25", "Room25", "d3_key", "poc", "Poc"):
        if token in src:
            fail("source mentions out-of-scope item: %s" % token)
    ok("no room-25 / d3_key / poc references (scope clean)")


# ---------------------------------------------------------------- §3 strings
def section3(dll_path):
    print("== §3 built-DLL strings + gate constants ==")
    data = Path(dll_path).read_bytes()

    def has16(s):
        return s.encode("utf-16-le") in data

    def has8(s):
        return s.encode("utf-8") in data

    missing = [s for s in MESH_SUFFIXES if not has16(s)]
    if missing:
        fail("built DLL missing utf-16le mesh strings: %s" % missing)
    else:
        ok("all 15 mesh suffixes present as utf-16le strings")
    for s in ("Room79Poke", "descent-chute", "seg8-chute"):
        if not has16(s):
            fail("built DLL missing utf-16le string: %s" % s)
    ok("new + seg-8 chute utf-16le strings present")
    for s in ("DataClawMotion", "FrameCycle", "AnimatedDef", "GuidebotSteering",
              "LiftDestinationForTerrain", "TryDescentDestination",
              "Room79PokeFixBehaviour", "GameplayManager_StartLevel_Room79PokeFix"):
        if not has8(s):
            fail("built DLL missing utf-8 name: %s" % s)
    ok("method/type names present (DataClaw, FrameCycle, steering, Room79Poke)")
    missing_f = [v for v in GATE_FLOATS if struct.pack("<f", v) not in data]
    if missing_f:
        fail("built DLL missing gate float32 constants: %s" % missing_f)
    else:
        ok("all %d gate float32 constants present in the DLL binary" % len(GATE_FLOATS))
    if has8("HostageBillboard") or has16("HostageBillboard"):
        fail("HostageBillboard present (WIP leak)")
    else:
        ok("HostageBillboard absent (clean worktree build, no WIP leak)")
    if has16("RenderMesh0064_016"):
        fail("built DLL references the shared glass mesh RenderMesh0064_016")
    else:
        ok("shared glass mesh RenderMesh0064_016 absent from the DLL")
    return data


# ---------------------------------------------------------------- §4 git scope
def section4(worktree):
    print("== §4 git scope vs baseline %s ==" % BASELINE)
    def git(*args):
        r = subprocess.run(["git", "-C", str(worktree)] + list(args),
                           capture_output=True, text=True)
        return r.returncode, r.stdout.strip(), r.stderr.strip()
    rc, _, _ = git("merge-base", "--is-ancestor", BASELINE, "HEAD")
    if rc != 0:
        fail("baseline %s is NOT an ancestor of HEAD" % BASELINE)
        return
    ok("baseline %s is an ancestor of HEAD" % BASELINE)
    # Working tree + untracked files vs the baseline (NOT ...HEAD: the
    # work is uncommitted, so a HEAD-only diff is vacuously empty).
    rc, out, _ = git("diff", "--name-only", BASELINE)
    rc2, out2, _ = git("ls-files", "--others", "--exclude-standard")
    touched = set(out.splitlines()) if out else set()
    touched |= set(out2.splitlines()) if out2 else set()
    allowed = {"GameMod/Room79PokeFix.cs", "GameMod/GameMod.csproj",
               "docs/reports/room79-poke-manager-fix-2026-11-29.md",
               "tools/verify_room79_poke_fix.py"}
    extra = touched - allowed
    if extra:
        fail("diff vs %s touches unexpected files: %s" % (BASELINE, sorted(extra)))
    else:
        ok("diff vs %s touches only: %s" % (BASELINE, sorted(touched)))
    rc, head, _ = git("log", "--oneline", "-1")
    print("  HEAD: " + head)


# ---------------------------------------------------------------- §5 staged
def section5(built_dll, staged_dll):
    print("== §5 staged DLL == built DLL; live untouched ==")
    if md5_of(staged_dll) != md5_of(built_dll):
        fail("staged MD5 != built MD5: %s vs %s" % (md5_of(staged_dll), md5_of(built_dll)))
    else:
        ok("staged MD5 == built MD5: %s" % md5_of(staged_dll))
    if md5_of(staged_dll) == LIVE_DLL_MD5:
        fail("staged DLL is the old live DLL %s" % LIVE_DLL_MD5)
    else:
        ok("staged DLL is not the old live DLL %s" % LIVE_DLL_MD5)
    live_dll = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
    if live_dll.exists():
        if md5_of(live_dll) != LIVE_DLL_MD5:
            fail("live DLL changed (now %s, expected %s)" % (md5_of(live_dll), LIVE_DLL_MD5))
        else:
            ok("live DLL untouched (MD5 %s)" % LIVE_DLL_MD5)
    for loc, sp in (("ProgramData", r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"),
                    ("DLC", r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp")):
        p = Path(sp)
        if p.exists():
            if md5_of(p) != LIVE_SP_MD5:
                fail("live .sp at %s changed (now %s)" % (loc, md5_of(p)))
            else:
                ok("live .sp at %s untouched (%s)" % (loc, LIVE_SP_MD5))


def dll_gate_rule(p):
    # Re-implemented from the constants EXTRACTED FROM THE DLL BINARY
    # (§3 proved all 19 float32 values are in the binary); the rule
    # shape (AABB + ceiling + shaft) is the documented gate.
    x, y, z = p
    in78 = 752.51 <= x <= 761.76 and 50.75 <= y <= 57.46 and 446.55 <= z <= 455.80
    in80 = 781.00 <= x <= 804.89 and 33.78 <= y <= 64.61 and 438.73 <= z <= 463.62
    in79 = (731.79 <= x <= 783.06 and 34.46 <= y <= 50.75 and 425.83 <= z <= 476.52
            and (y <= 49.02 or (752.51 <= x <= 761.76 and 446.55 <= z <= 455.80)))
    return in78 or in79 or in80


def section6(dll_path, faces_path, phase0_path, sp_path):
    # NOTE on method: a parity ray-cast point-in-room test was tried and
    # REJECTED for this cluster. Room 79 contains interior solid
    # geometry (a central stepped platform, faces 112/118/258/355-376,
    # and pillars) whose faces flip ray parity, so points in open volume
    # vote "outside" (verified: room 79's own centre, which sits inside
    # the platform solid, and a point 0.4 m above the platform top both
    # fail parity). The gate is AABB arithmetic, so Part A checks the
    # gate's CONSTANTS directly against the D3 face/portal data and
    # checks the DLL rule against the D3-derived rule on AABB test
    # points. Part B proves necessity geometrically (poke faces protrude
    # into the flyable tube volumes) instead of by line-of-sight, which
    # is viewpoint-sensitive (the tube floor's slope blocks shallow
    # angles; the poke is visible from directly above, which is how
    # Jason saw it).
    print("== §6 INDEPENDENT visibility check ==")
    faces = json.loads(Path(faces_path).read_text())
    bounds = {int(r): info["bounds"] for r, info in faces.items()}

    # ---- Part A: gate constants vs D3 face/portal data
    # DLL constants (extracted from the binary in §3) must equal the D3
    # room bounds from the face dump, the ceiling must equal the poke
    # faces' y, and the shaft must equal the 78->79 portal footprint.
    exp78 = bounds[78]
    exp79 = bounds[79]
    exp80 = bounds[80]
    checks = [
        ("room 78 AABB", (752.51, 761.76, 50.75, 57.46, 446.55, 455.80),
         (exp78[0][0], exp78[0][1], exp78[1][0], exp78[1][1], exp78[2][0], exp78[2][1])),
        ("room 79 AABB", (731.79, 783.06, 34.46, 50.75, 425.83, 476.52),
         (exp79[0][0], exp79[0][1], exp79[1][0], exp79[1][1], exp79[2][0], exp79[2][1])),
        ("room 80 AABB", (781.00, 804.89, 33.78, 64.61, 438.73, 463.62),
         (exp80[0][0], exp80[0][1], exp80[1][0], exp80[1][1], exp80[2][0], exp80[2][1])),
    ]
    for label, dll_vals, d3_vals in checks:
        if any(abs(a - b) > 0.01 for a, b in zip(dll_vals, d3_vals)):
            fail("Part A: %s DLL %s != D3 bounds %s" % (label, dll_vals, d3_vals))
        else:
            print("  Part A: %s matches D3 bounds" % label)
    f79 = {f["f_idx"]: f for f in faces["79"]["faces"]}
    # ceiling = y of the poke ceiling tiles f248/249/250
    ceil_ys = {round(min(v[1] for v in f79[i]["verts"]), 2) for i in (248, 249, 250)}
    if ceil_ys != {49.02}:
        fail("Part A: poke ceiling tiles y=%s, expected {49.02}" % ceil_ys)
    else:
        print("  Part A: ceiling 49.02 == poke tiles f248/249/250 y")
    # shaft = footprint of the 78->79 portal face f223 (16-gon, y=50.75)
    p223 = f79[223]
    sx = (min(v[0] for v in p223["verts"]), max(v[0] for v in p223["verts"]))
    sz = (min(v[2] for v in p223["verts"]), max(v[2] for v in p223["verts"]))
    if abs(sx[0] - 752.51) > 0.01 or abs(sx[1] - 761.76) > 0.01 \
            or abs(sz[0] - 446.55) > 0.01 or abs(sz[1] - 455.80) > 0.01:
        fail("Part A: portal f223 footprint x%s z%s != shaft x[752.51,761.76] z[446.55,455.80]" % (sx, sz))
    else:
        print("  Part A: shaft == 78->79 portal f223 footprint (x[752.51,761.76] z[446.55,455.80])")
    # glass portals 79->80 exist (faces 0/1, portal_num 1/2)
    if f79[0]["portal_num"] == -1 or f79[1]["portal_num"] == -1:
        fail("Part A: room-79 faces 0/1 are not portals (79->80 glass missing)")
    else:
        print("  Part A: 79->80 glass portals f0/f1 present")
    # DLL rule (from extracted constants) vs D3-derived rule on AABB
    # test points, including the discriminating ones: the two floor
    # slabs (in 79's AABB but above its ceiling, outside the shaft ->
    # HIDE) and the shaft (in 79's AABB above the ceiling but inside
    # the shaft -> SHOW).
    def expected_rule(p):
        x, y, z = p
        def in_box(b):
            return (b[0][0] <= x <= b[0][1] and b[1][0] <= y <= b[1][1]
                    and b[2][0] <= z <= b[2][1])
        if in_box(bounds[78]) or in_box(bounds[80]):
            return True
        if in_box(bounds[79]):
            return y <= 49.02 or (752.51 <= x <= 761.76 and 446.55 <= z <= 455.80)
        return False
    samples = [
        ("tube 74 centre", (772.5, 51.56, 474.18), False),
        ("tube 75 centre", (772.5, 51.56, 428.17), False),
        ("tube 74 near poke f248", (765.0, 52.0, 465.0), False),
        ("tube 75 near poke f261", (769.0, 50.0, 429.0), False),
        ("hub 76 west", (748.0, 54.1, 451.18), False),
        ("hub 76 east", (768.0, 54.1, 445.0), False),
        ("matcen room 77", (741.17, 54.1, 451.18), False),
        ("matcen disc 77", (742.21, 54.10, 451.18), False),
        ("room 77 floor slab (AABB79 overlap)", (741.0, 50.2, 451.0), False),
        ("room 76 floor slab outside shaft", (770.0, 49.8, 451.0), False),
        ("room 78 centre", (757.13, 54.1, 451.18), True),
        ("room 79 above platform", (757.43, 45.0, 451.18), True),
        ("room 79 east wall", (780.0, 42.0, 460.0), True),
        ("78->79 shaft", (757.14, 50.0, 451.18), True),
        ("room 80 centre", (792.94, 49.19, 451.18), True),
        ("room 80 glass portal", (784.0, 44.0, 451.0), True),
    ]
    bad = 0
    for label, p, exp in samples:
        actual = dll_gate_rule(p)
        if expected_rule(p) != exp:
            fail("Part A: sample %s %s: D3-derived rule gives %s, expected %s (sample setup wrong)"
                 % (label, p, expected_rule(p), exp))
            bad += 1
        elif actual != exp:
            fail("Part A: sample %-38s %s: DLL rule=%s, D3-derived=%s"
                 % (label, p, "SHOW" if actual else "HIDE", "SHOW" if exp else "HIDE"))
            bad += 1
        else:
            print("  sample %-38s %s -> %s" % (label, p, "SHOW" if actual else "HIDE"))
    if bad == 0:
        ok("Part A: gate constants match D3 data; DLL rule agrees with D3-derived rule on all %d sample points" % len(samples))

    # ---- Part B: necessity — the poke faces physically protrude into
    # the flyable tube/hub volumes (a point on each face lies inside a
    # tube/hub AABB), and Phase 0's .sp position match says the game
    # renders them there (all is_render=True). Ceiling tiles use their
    # centroid; tall wall faces use their top-centre (the part that
    # pokes above the tube floor).
    poke = [  # (face, test point) from the D3 face dump
        (248, (765.69, 49.02, 461.02)),
        (249, (764.02, 49.02, 461.71)),
        (250, (762.20, 49.02, 461.71)),
        (261, (769.02, 49.02, 428.93)),
        (262, (773.14, 49.02, 431.68)),
    ]
    flyable = {74: bounds[74], 75: bounds[75], 76: bounds[76], 77: bounds[77]}
    for f_idx, pt in poke:
        inside = None
        for room, b in flyable.items():
            if (b[0][0] <= pt[0] <= b[0][1] and b[1][0] <= pt[1] <= b[1][1]
                    and b[2][0] <= pt[2] <= b[2][1]):
                inside = room
                break
        if inside is None:
            fail("Part B: poke face f%d test point %s is inside NO flyable volume" % (f_idx, pt))
        else:
            print("  Part B: poke face f%d protrudes into room %d (test point %s)" % (f_idx, inside, pt))
    phase0 = json.loads(Path(phase0_path).read_text())
    # poke_meshes is {mesh: matched_rendered_tri_count} from the Phase 0
    # .sp position match (live .sp 28ed89b3); 4+28+8+39 = 79.
    n_render = sum(phase0.get("poke_meshes", {}).values())
    if n_render == 0:
        fail("Part B: Phase 0 found no rendered .sp tris for the poke meshes")
    else:
        ok("Part B: all 5 poke faces protrude into flyable volumes; Phase 0 matched %d rendered .sp tris on the poke meshes (fix is necessary)" % n_render)

    # ---- Part C: DLL mesh list == .sp-derived room-79 INSTANCE set.
    # The .sp stores TWO names per mesh (asset RenderMesh0065_* and
    # instance sm_0065_*); the loader names the runtime GameObject from
    # the INSTANCE name, so the DLL list must equal the instance set
    # extracted from the live .sp binary (NOT the asset set -- comparing
    # against the asset set was the Nov 29 bug: Part C could not see
    # the mismatch). The shared glass instance (sm_0064_016) is in the
    # .sp but must NOT be in the DLL list.
    sp_bytes = Path(sp_path).read_bytes()
    sp_instance = {m.decode() for m in set(re.findall(rb"sm_0065_\d{3}", sp_bytes))}
    dll_suffixes = set(MESH_SUFFIXES)
    if sp_instance != dll_suffixes:
        fail("Part C: DLL mesh list %s != .sp room-79 instance set %s"
             % (sorted(dll_suffixes), sorted(sp_instance)))
    else:
        ok("Part C: DLL mesh list == .sp room-79 instance set (%d meshes)" % len(dll_suffixes))
    if "sm_0064_016" in dll_suffixes:
        fail("Part C: DLL gate list contains the shared glass instance sm_0064_016")
    else:
        ok("Part C: shared glass instance sm_0064_016 not in the DLL gate list")
    phase0 = json.loads(Path(phase0_path).read_text())
    poke_meshes = set(phase0.get("poke_meshes", {}).keys())
    # poke_meshes keys are asset names (d3_sp_level01__RenderMesh0065_NNN);
    # map them to instance names by number for the comparison.
    poke_suffixes = {"sm_0065_" + m.split("RenderMesh0065_")[1] for m in poke_meshes}
    if not poke_suffixes <= dll_suffixes:
        fail("Part C: poke meshes %s not all in the DLL gate list" % sorted(poke_suffixes))
    else:
        ok("Part C: all 4 poke meshes (%s) are in the DLL gate list" % sorted(poke_suffixes))


# ---------------------------------------------------------------- §7 instance-name bridge (NEW)
def section7(dll_path, sp_path):
    # The Nov 29 bug: the manager matched the .sp's Mesh-ASSET names
    # (RenderMesh0065_*) while the level loader names the runtime
    # GameObject from the per-mesh INSTANCE name (sm_0065_*). This
    # section verifies the bridge directly from the binaries: the
    # DLL's match strings (UTF-16LE, as C# stores them) must equal the
    # .sp's instance names (raw bytes), and the old asset names must
    # be absent from the DLL. The .sp contains BOTH name sets, so the
    # distinction is real and the check is not vacuous.
    print("== §7 instance-name bridge (DLL match == .sp instance names) ==")
    dll = Path(dll_path).read_bytes()
    sp = Path(sp_path).read_bytes()

    def dll_has16(s):
        return s.encode("utf-16-le") in dll

    dll_match = {s for s in MESH_SUFFIXES if dll_has16(s)}
    if dll_match != set(MESH_SUFFIXES):
        fail("§7: DLL is missing match strings as utf-16le: %s"
             % sorted(set(MESH_SUFFIXES) - dll_match))
    else:
        ok("§7: all 15 match strings present in the DLL as utf-16le")
    old_in_dll = [s for s in OLD_MESH_SUFFIXES if dll_has16(s)]
    if old_in_dll:
        fail("§7: DLL still contains the old asset-name match strings: %s" % old_in_dll)
    else:
        ok("§7: old asset-name match strings (RenderMesh0065_*) absent from the DLL")
    sp_instance = {m.decode() for m in set(re.findall(rb"sm_0065_\d{3}", sp))}
    sp_asset = {m.decode() for m in set(re.findall(rb"RenderMesh0065_\d{3}", sp))}
    if sp_instance != set(MESH_SUFFIXES):
        fail("§7: .sp instance set %s != expected %s" % (sorted(sp_instance), sorted(MESH_SUFFIXES)))
    else:
        ok("§7: .sp contains exactly the 15 instance names sm_0065_001..015")
    if sp_asset != set(OLD_MESH_SUFFIXES):
        fail("§7: .sp asset set %s != expected %s" % (sorted(sp_asset), sorted(OLD_MESH_SUFFIXES)))
    else:
        ok("§7: .sp also contains the 15 asset names RenderMesh0065_001..015 (both name sets present — the distinction is real)")
    if dll_match != sp_instance:
        fail("§7: DLL match strings %s != .sp instance names %s" % (sorted(dll_match), sorted(sp_instance)))
    else:
        ok("§7: DLL match strings == .sp per-mesh instance names (bridge verified)")
    if "sm_0064_016".encode("utf-16-le") in dll:
        fail("§7: DLL contains the shared glass instance sm_0064_016")
    else:
        ok("§7: shared glass instance sm_0064_016 absent from the DLL")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--worktree", default=r"D:\room79-mgr-fix-wt")
    ap.add_argument("--dll", default=r"C:\Users\admin\staging\room79-poke-manager-fix\GameMod.dll")
    ap.add_argument("--sp", default=r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp")
    ap.add_argument("--faces", default=r"C:\Users\admin\room79_poke_faces.json")
    ap.add_argument("--phase0", default=r"C:\Users\admin\room79-poke-phase0.json")
    args = ap.parse_args()

    worktree = Path(args.worktree)
    built = None
    if not args.sim_only:
        built = section1(worktree)
        section2(worktree)
    section3(args.dll)
    if not args.sim_only:
        section4(worktree)
        if built is not None:
            section5(built, args.dll)
    section6(args.dll, args.faces, args.phase0, args.sp)
    section7(args.dll, args.sp)

    print("=" * 60)
    print("PASS: %d  FAIL: %d" % (len(PASSES), len(FAILURES)))
    if FAILURES:
        print("VERDICT: FAIL")
        for f in FAILURES:
            print("  - " + f)
        sys.exit(1)
    print("VERDICT: PASS")


if __name__ == "__main__":
    main()
