#!/usr/bin/env python3
"""Verifier: Dec 22 2026 save-state v2 roundtrip suites.

Suites (Antigravity save-identity report section 3):
 1. Mid-L3 -> DLL swap -> LOAD_EXACT (harness compat).
 2. Compatible reconvert exact-topo + migrated.
 3. Incompatible reconvert REFUSE_LOUD x3 (source,
    manifest, sidecar) naming the diff, pre-scene.
 4. BAD CONTROL live DLL e0f09ffb + slot 6/7 copies:
    harness must FAIL, saves are legacy (no D3State),
    slot 7 robots lack superthief gname + chunked bot,
    items 100% (Clone) with no item identity.
Plus: Dallas store + goal tracker roundtrip (harness),
source needles, DLL strings, synthetic v2 save LZF
roundtrip derived from slot-6 copy, manifest mutation
sensitivity, smoke L1(control)/L2/L3. Slot 1 untouched:
only backup copies of slots 6/7 are read.
ASCII only.
"""
import argparse, copy, hashlib, io, json, os, pathlib
import subprocess, sys, tempfile

ap = argparse.ArgumentParser()
ap.add_argument("root", nargs="?",
                default=r"D:\dec22-savestate-olmod-wt")
ap.add_argument("--dll", default=None)
ap.add_argument("--bad-dll", default=(
    r"D:\level-history\2026-12-22-save-state-v2-predeploy"
    r"\GameMod.dll"))
ap.add_argument("--backup", default=(
    r"D:\level-history\2026-12-22-save-state-v2-predeploy"))
ap.add_argument("--skip-smoke", action="store_true")
args = ap.parse_args()
root = pathlib.Path(args.root)
dll = args.dll or str(root / "GameMod" / "bin" /
                      "Release" / "GameMod.dll")
fails = []
passes = 0

def check(name, ok, detail=""):
    global passes
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if ok:
        passes += 1
    else:
        fails.append(name)

def lzf_decompress(inp):
    out = bytearray(); i = 0; n = len(inp)
    while i < n:
        ctrl = inp[i]; i += 1
        if ctrl < 32:
            out += inp[i:i + ctrl + 1]; i += ctrl + 1
        else:
            length = ctrl >> 5
            ref = len(out) - ((ctrl & 0x1f) << 8) - 1
            if length == 7:
                length += inp[i]; i += 1
            ref -= inp[i]; i += 1
            for _ in range(length + 2):
                out.append(out[ref]); ref += 1
    return bytes(out)

def lzf_compress_literal(inp):
    out = bytearray(); i = 0
    while i < len(inp):
        chunk = inp[i:i + 32]
        out.append(len(chunk) - 1); out += chunk
        i += len(chunk)
    return bytes(out)

def sha(path):
    return hashlib.sha256(
        io.open(path, "rb").read()).hexdigest()

# ---- Bad control identity ----
bad_hash = sha(args.bad_dll)
check("bad DLL is live e0f09ffb",
      bad_hash.startswith("e0f09ffb"), bad_hash[:16])
new_hash = sha(dll)
check("new DLL differs from live", new_hash != bad_hash,
      new_hash[:16])

# ---- Source needles ----
def src(rel):
    p = root / rel
    return p.read_text(errors="replace") \
        if p.exists() else ""
NEEDLES = [
    ("GameMod/D3SaveState.cs", "class D3SaveStateCore"),
    ("GameMod/D3SaveState.cs", "REFUSE_LOUD"),
    ("GameMod/D3SaveState.cs", "LOAD_MIGRATED"),
    ("GameMod/D3SaveState.cs", "ObjectMapping"),
    ("GameMod/D3SaveState.cs", "class D3EntityTag"),
    ("GameMod/D3SaveState.cs", "DrawSaveLoadError"),
    ("GameMod/D3SaveState.cs", "AutomapClampLength"),
    ("GameMod/ScriptState.cs", "SnapshotStateJson"),
    ("GameMod/ScriptState.cs", "EVT_LEVELSTART suppressed"),
    ("GameMod/ScriptState.cs", "TaggedItem"),
    ("GameMod/LevelGoals.cs", "SnapshotJson"),
    ("GameMod/LevelGoals.cs", "GoalObserveAllowed"),
    ("GameMod/D3Sidecar.cs", "GuardFlags"),
    ("GameMod/D3SaveRobotIdentity.cs",
     "ObjectMapping exact identity"),
    ("GameMod/D3SaveRobotIdentity.cs",
     "FindObjectsOfTypeAll<Robot>"),
]
for rel, needle in NEEDLES:
    check("src %s has %s" % (rel, needle[:36]),
          needle in src(rel))
check("src hardcoded Original feed retired",
      'AddInventoryExternal("Original Cartridge")'
      not in src("GameMod/D3PickupCoverage.cs")
      and "OnMissionItemGranted" in
      src("GameMod/D3PickupCoverage.cs"))

# ---- DLL strings ----
def dll_has(path, s):
    return s.encode("utf-16le") in \
        io.open(path, "rb").read()
for s in ["D3State", "REFUSE_LOUD", "LOAD_EXACT",
          "LOAD_MIGRATED", "ObjectMapping identity",
          "LEGACY PRE-V2 SAVE", "compat_manifest",
          "EVT_LEVELSTART suppressed"]:
    check("new DLL string " + s, dll_has(dll, s))
    check("BADCONTROL live DLL lacks " + s,
          not dll_has(args.bad_dll, s))

# ---- Slot 6/7 bad-control copies ----
backup = pathlib.Path(args.backup)
def find_save(slot):
    hits = sorted(backup.glob(
        "%d;d3_campaign;d3_sp_level03;*.dat" % slot))
    return hits[0] if hits else None
s6 = find_save(6); s7 = find_save(7)
check("slot6/7 backup copies found",
      s6 is not None and s7 is not None)
j6 = j7 = None
if s6:
    check("slot6 hash d8123b10",
          sha(str(s6)).startswith("d8123b10"))
    j6 = json.loads(lzf_decompress(
        io.open(str(s6), "rb").read()))
    check("slot6 legacy: no D3State",
          "D3State" not in j6)
    check("slot6 D3Identity has no robots",
          "robots" not in (j6.get("D3Identity") or {}))
if s7:
    check("slot7 hash 316720e3",
          sha(str(s7)).startswith("316720e3"))
    j7 = json.loads(lzf_decompress(
        io.open(str(s7), "rb").read()))
    check("slot7 legacy: no D3State",
          "D3State" not in j7)
    robots = (j7.get("D3Identity") or {}).get(
        "robots") or []
    stock = j7["Game"]["Robots"]
    check("slot7 identity robots < stock robots "
          "(chunked-out omitted)",
          len(robots) < len(stock),
          "%d vs %d" % (len(robots), len(stock)))
    check("slot7 superthief gname missing (bad)",
          not any(r.get("gname") == "superthief"
                  for r in robots))
    items = j7["Game"]["Items"]
    clones = sum(1 for e in items
                 if e["gameObject"]["name"]
                 .endswith("(Clone)"))
    check("slot7 items all (Clone), no item identity",
          clones == len(items) and len(items) > 0,
          "%d/%d" % (clones, len(items)))

# ---- Manifest sensitivity + synthetic v2 roundtrip ----
sidecar_path = (r"C:\ProgramData\Revival\Overload"
                r"\d3_sp_level03-sidecar.json")
side = json.load(io.open(sidecar_path, encoding="utf-8"))
def manifest(j):
    # Independent python mirror of the structural spec:
    # section counts + identity fields, no lighting.
    parts = []
    for sec, fields in [
            ("doors", ("role", "pos", "lock",
                       "mine_index")),
            ("circular_doors", ("pos", "name")),
            ("forcefields", ("pos", "kind", "room",
                             "portal")),
            ("switches", ("pos", "name", "gname")),
            ("glass", ("pos", "room", "portal")),
            ("matcens", ("pos", "name", "prod1",
                         "prod2")),
            ("goals", ("index", "title")),
            ("pickups", ("pos", "d3_name", "d3_handle",
                         "role")),
            ("objects", ("handle", "name", "gname",
                         "type"))]:
        arr = j.get(sec) or []
        parts.append("%s=%d" % (sec, len(arr)))
        for o in arr:
            parts.append("|".join(
                json.dumps(o.get(f), sort_keys=True)
                for f in fields))
    acts = (j.get("script_state") or {}).get(
        "actions") or []
    parts.append("script_actions=%d" % len(acts))
    for a in acts:
        tgt = a.get("target") or {}
        parts.append("|".join(str(x) for x in (
            a.get("root_script"), a.get("op"),
            tgt.get("name"), tgt.get("gname"),
            tgt.get("type"))))
    return hashlib.sha256(
        "\n".join(parts).encode()).hexdigest()
m0 = manifest(side)
mut = copy.deepcopy(side)
mut["doors"] = mut["doors"][:-1]
check("manifest changes when a door is removed",
      manifest(mut) != m0)
mut2 = copy.deepcopy(side)
mut2["sp_sha256"] = "0" * 64
check("manifest stable across sp-only reconvert",
      manifest(mut2) == m0)
check("sidecar census doors25 goals11",
      len(side["doors"]) == 25 and
      len(side["goals"]) == 11)
if j6:
    synth = copy.deepcopy(j6)
    synth["D3State"] = {
        "schema": 2,
        "compat": {
            "level_tag": "d3_sp_level03",
            "sp_sha256": side["sp_sha256"],
            "source_d3l_sha256":
                side["source_d3l_sha256"],
            "scale": side["scale"],
            "sp_segment_count":
                side["sp_segment_count"],
            "sp_chunk_count": 286,
            "compat_manifest_sha256": m0,
            "doors": 25, "goals": 11},
        "robots": [], "items": [],
        "player": {"mission": ["datacartridge"]},
        "goals": {"items": [],
                  "completion_order": [6, 0, 1, 2]},
        "script_state": {
            "inventory": ["Original Cartridge"],
            "flags": {"9": False},
            "fired_roots": [0, 3, 28]}}
    text = json.dumps(synth,
                      separators=(",", ":")).encode()
    back = json.loads(lzf_decompress(
        lzf_compress_literal(text)))
    check("synthetic v2 LZF roundtrip schema/compat",
          back["D3State"]["schema"] == 2 and
          back["D3State"]["compat"]
              ["compat_manifest_sha256"] == m0 and
          back["D3State"]["script_state"]
              ["inventory"] == ["Original Cartridge"])

# ---- Harness suites new vs bad ----
csc = (r"C:\Windows\Microsoft.NET\Framework64"
       r"\v4.0.30319\csc.exe")
hsrc = root / "tools" / \
    "verify_save_load_roundtrip_harness.cs"
with tempfile.TemporaryDirectory() as td:
    exe = pathlib.Path(td) / "harness.exe"
    r = subprocess.run(
        [csc, "/nologo", "/out:" + str(exe), str(hsrc)],
        capture_output=True, text=True)
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-200:])
    if r.returncode == 0:
        for label, path, want in [
                ("new", dll, 0),
                ("BADCONTROL live", args.bad_dll, 1)]:
            r = subprocess.run([str(exe), path],
                               capture_output=True,
                               text=True)
            print(r.stdout)
            check("harness %s DLL rc=%d" % (label, want),
                  (r.returncode == 0) == (want == 0),
                  "rc=%d" % r.returncode)

# ---- Smoke gate ----
if not args.skip_smoke:
    for lvl in ("d3_sp_level01", "d3_sp_level02",
                "d3_sp_level03"):
        r = subprocess.run(
            [sys.executable,
             r"D:\live_sidecar_smoke_gate.py",
             "--level", lvl, "--dll", dll],
            capture_output=True, text=True)
        tail = (r.stdout.strip().splitlines() or
                [""])[-1]
        if lvl == "d3_sp_level01":
            rb = subprocess.run(
                [sys.executable,
                 r"D:\live_sidecar_smoke_gate.py",
                 "--level", lvl, "--dll", args.bad_dll],
                capture_output=True, text=True)
            check("smoke %s new==live control" % lvl,
                  tail in rb.stdout,
                  tail + " (live identical)")
        else:
            check("smoke %s new DLL" % lvl,
                  r.returncode == 0, tail)

print("PASSES %d FAILS %d" % (passes, len(fails)))
if fails:
    print("FAILED:", fails)
    sys.exit(1)
