"""Verify the DataClaw all-three animation build (DataClawMotion patch
extended to Left + Right), BEFORE staging/deploying. All-three scope:
Primary (room 82) already live; this job adds Left (room 0) and Right
(room 89). One-shot on console touch, like D3 (Jason, Nov 29) — no
looping. DLL-only: no poc rebuild, no .sp change.

Checks (loud FAIL, exit 1, on any miss):

POC (UnityPy, LIVE poc = C:\\ProgramData\\Revival\\Overload\\poc\\windows\\poc
— this job did NOT rebuild the poc; the live poc IS the DataClaw build):
  1. tools/check_dataclaw_staged.py passes on the live poc:
     entity_mine_21 root has NO MeshFilter/MeshRenderer; children
     moving_sm0 (at 0,0,0, mesh mesh_prop_dataclaw_moving_sm0) + _stump
     (BoxCollider centre (3.0332,-0.1851,0) size (12.2561,19.5649,6.1897),
     the live static prefab's bounds-exact collider); moving_sm3 nested
     in moving_sm0 at (6.1530,-1.4586,-0.4339) with mesh
     mesh_prop_dataclaw_moving_sm3. Console + greybarrel + lev0orbottube
     unchanged.
  2. tools/check_dataclaw_robots.py passes: all 17 robot prefabs still
     carry a Robot MonoBehaviour (same m_Script PathID as live).
     Live poc MD5 == e02bc299 (the DataClaw build) == build-output poc MD5.

DLL SOURCE (OLMod worktree D:\\dataclaw-all3-wt, branch dataclaw-all-three):
  3. GameMod/DataClawMotion.cs exists: HarmonyPatch on
     TriggerBase.OnTrigger; Primary 22 s + Secondary 16 s durations;
     the three gates Primary (800.93, 23.33, 451.18), Left (732.81,
     33.49, 414.76), Right (732.81, 33.49, 487.59), shared radius 5 m,
     claw radius 30 m; the one-shot mechanism (s_activated guard +
     self-disable at duration end); no GuidebotSteering.cs reference;
     no HostageBillboard anywhere in the worktree. GameMod.csproj lists
     DataClawMotion.cs. Worktree branch is dataclaw-all-three and HEAD
     descends from 0af8148 (the room-79 build).
  4. The source keyframe tables (Primary kRotTimes/kRotAngles/kDyTimes/
     kDyValues AND Secondary kSecRotTimes/kSecRotAngles/kSecDyTimes/
     kSecDyValues) match the tables derived from dataclaw.oof (RANI
     deltas accumulated, PANI absolute, exact D3 frame->time mapping) —
     see the derivation below. Primary total 1440 deg, Secondary total
     1080 deg; both start/end dY = 0. This is the ground truth; the
     harness (section 5) proves the SHIPPED DLL carries the same tables.

DLL BINARY (C# harness, tools/verify_dataclaw_all_three_harness.cs,
compiled with csc, run on the STAGED DLL):
  5. The harness reads the SHIPPED Primary + Secondary DataClawMotion
     tables and the three gate constants via reflection and they match
     the .oof-derived tables exactly (tolerance 1e-3), durations 22.0 s
     / 16.0 s, gates Primary/Left/Right at the D3 console positions,
     gate radius 5.0 m, claw radius 30.0 m.
  6. SIM (the decisive independent check, pure Python, no DLL code):
     for each console (D3 positions from the .overload) the DLL gates
     select exactly that console's gate (the other two >= 70 m away)
     and the nearest mine_21 within 30 m is exactly that room's claw
     (the other claws >= 90 m away) — no cross-fire. The shipped
     tables, sampled at 0.25 s steps + every keyframe + every segment
     end, match the continuous .oof track (exact per-frame RANI/PANI
     interpolation) within 0.1 deg / 0.01 m — the track actually played
     is D3's track, not just the keyframe values.
  7. REGRESSIONS — matcen/pillar/datapani cycling unchanged: the
     harness calls the SHIPPED FrameCycle.ComputeFrameIndex (matcen
     N=24 ping-pong 3.43 s, pillar N=8 wrap 2.0 s, datapani N=4 wrap
     2.0 s) and the full sequences match the independent Python
     reference (sim_rule) exactly, transition for transition.
     (Matcen: 0..23..0, max step 1, no seam.) Seg-8 chute unchanged:
     the harness reads the SHIPPED GuidebotSteering.kChuteWaypoints
     and they match the 8 waypoints parsed from GuidebotSteering.cs.
     Room-79 poke fix intact in the shipped DLL: all 15 room-79 mesh
     names present, the shared glass mesh absent, HostageBillboard
     absent.

MATCEN-ENABLE FINDING (the D3 script's final step):
  8. The .sp/.overload ALREADY wires the Primary console's second
     trigger box (guid 334, seg 755) to a SCRIPT ACTIVATE_MATCEN
     (key 387, delay 22.0 s) targeting the MATCEN entity (key 322,
     m_active_at_start False). The DLL does NOT implement it (and
     must not duplicate it). This section VERIFIES the wiring exists;
     it is a finding, not a DLL check.

LEVEL INTACT (this job did NOT reconvert; the live .sp must be untouched):
  9. Live L1.sp MD5 is still 28ed89b3 (27,934,291 B); the 3 mine_21
     PROPs + 3 mine_30 consoles in the .overload are at their D3
     positions (d <= 0.02 m).
 10. Live GameMod.dll MD5 is still 6937616e (room-79 poke-fix build) —
     this job staged only, never deployed.

STAGED == BUILT:
 11. Staged DLL MD5 == worktree bin\\Release\\GameMod.dll MD5, and the
     staged DLL is NOT the live DLL (a new build was actually staged).

Usage:
  python tools\\verify_dataclaw_all_three.py [staged_dll]
Default: staged DLL under C:\\Users\\admin\\staging\\dataclaw-all-three.
"""
import argparse
import hashlib
import json
import math
import os
import re
import struct
import subprocess
import sys
from pathlib import Path

CONVERTER_REPO = r"D:\descent3-overload-converter"
OLMOD_REPO = r"C:\Users\admin\olmod"
WORKTREE = r"D:\dataclaw-all3-wt"
WORKTREE_HEAD = "0af8148"
STAGING_DIR = r"C:\Users\admin\staging\dataclaw-all-three"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
BUILT_DLL = os.path.join(WORKTREE, "GameMod", "bin", "Release", "GameMod.dll")
BUILT_POC = r"C:\ProgramData\Revival\Overload\d3_poc_vanilla\windows\poc"
LIVE_POC = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
LIVE_POC_MD5 = "e02bc2991991297834f8cbb4ed84e7ad"
LIVE_DLL = (r"C:\Program Files (x86)\Steam\steamapps\common\Overload"
            r"\olmod-0.5.14\GameMod.dll")
LIVE_DLL_MD5 = "6937616e05bca715a80cd000d669b999"
LIVE_L1_SP = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
LIVE_L1_SP_MD5 = "28ed89b315efa54709b936f49c3e8aea"
LIVE_L1_SP_SIZE = 27934291
OOF = r"D:\D3items\03_Models_And_Animation\Polymodels_OOF\dataclaw.oof"
OOF_MD5 = "9ac74d62b794f0d56600bc8f8a3b5525"
DATACLAW_CS = os.path.join(WORKTREE, "GameMod", "DataClawMotion.cs")
CSPROJ = os.path.join(WORKTREE, "GameMod", "GameMod.csproj")
GUIDEBOT_CS = os.path.join(WORKTREE, "GameMod", "GuidebotSteering.cs")
OVERLOAD = os.path.join(CONVERTER_REPO, "output", "d3_sp_level01",
                        "d3_sp_level01_sp.overload")
PYTHON = r"C:\Python314\python.exe"
HARNESS_SRC = os.path.join(WORKTREE, "tools",
                           "verify_dataclaw_all_three_harness.cs")
HARNESS_EXE = os.path.join(STAGING_DIR, "dataclaw_harness.exe")
CSC_CANDIDATES = [
    (r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools"
     r"\MSBuild\Current\Bin\Roslyn\csc.exe"),
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe",
]
SCALE = 0.20
# (name, from, to, duration_s, start_s, rot_offset_deg)
PRIMARY_SEGMENTS = [
    ("seg1", 0, 7, 3.0, 0.0, 0),
    ("seg2", 7, 15, 3.0, 6.0, 0),
    ("replay", 0, 7, 3.0, 12.0, 720),
    ("seg3", 15, 22, 4.0, 18.0, 360),
]
# Same D3 tracks, no replay: touch seg 0-7 @ 3 s, then +6 s seg 7-15 @ 3 s,
# then +6 s seg 15-22 @ 4 s. The seg-3 offset is 0 because rot_at_frame is
# already cumulative (frame 15 = 720 deg, exactly where seg 2 ended); the
# Primary's +360 only compensates for the replay inserting an extra turn.
SEC_SEGMENTS = [
    ("seg1", 0, 7, 3.0, 0.0, 0),
    ("seg2", 7, 15, 3.0, 6.0, 0),
    ("seg3", 15, 22, 4.0, 12.0, 0),
]
PRIMARY_CONSOLE = (800.93, 23.33, 451.18)
LEFT_CONSOLE = (732.81, 33.49, 414.76)
RIGHT_CONSOLE = (732.81, 33.49, 487.59)
GATE_RADIUS = 5.0
CLAW_RADIUS = 30.0
PRIMARY_DURATION = 22.0
SEC_DURATION = 16.0
TOL = 1e-3
# Rotation-angle tolerance: the .oof RANI angles are integers in 65536ths
# of a turn, so the "round" degrees in the source (75, 155, 230, ...) are
# whole-degree roundings of the exact values (74.9982, 154.9980, ...).
# The per-keyframe rounding error is <= 0.002 deg; the cumulative error
# over the 12 deltas is 0.0275 deg (exact total 1079.9725 deg, not 1080).
# 0.05 deg covers it with margin, and is invisible (0.03 deg at 6 m
# radius is ~3 mm). Times and dY values are exact, so they keep TOL.
ROT_TOL = 0.05
# Sampled-motion tolerance: the shipped tables are keyframes (rounded
# times to 4 dp, rounded angles to whole degrees); the exact track is
# per-frame linear. The deviation is bounded by the keyframe rounding
# (<= 0.03 deg) plus the time rounding times the max slope (155 deg over
# 0.4286 s = 362 deg/s x 0.00005 s = 0.018 deg). 0.1 deg covers it with
# margin; dY 0.01 m (the arm moves metres; 1 cm is invisible).
SIM_ROT_TOL = 0.1
SIM_DY_TOL = 0.01

fails = []
passes = []


def ok(msg):
    passes.append(msg)
    print("PASS " + msg)


def fail(msg):
    fails.append(msg)
    print("FAIL " + msg)
    return False


def md5(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def run(cmd, cwd=None):
    return subprocess.run(cmd, cwd=cwd, capture_output=True, text=True)


# ---------------------------------------------------------------- .oof ----
def oof_chunks(data):
    pos = 8
    out = []
    while pos + 8 <= len(data):
        cid = data[pos:pos + 4].decode("latin-1")
        clen = struct.unpack("<I", data[pos + 4:pos + 8])[0]
        out.append((cid, clen, pos + 8))
        pos = pos + 8 + clen
    return out


def decode_rani(cbytes):
    p, idx, out = 0, 0, {}
    while p < len(cbytes):
        n_keys, mn, mx = struct.unpack("<iii", cbytes[p:p + 12])
        p += 12
        keys = []
        for _ in range(n_keys):
            t = struct.unpack("<i", cbytes[p:p + 4])[0]
            p += 4
            axis = struct.unpack("<3f", cbytes[p:p + 12])
            p += 12
            ang = struct.unpack("<i", cbytes[p:p + 4])[0]
            p += 4
            keys.append((t, axis, ang))
        out[idx] = {"n_keys": n_keys, "min": mn, "max": mx, "keys": keys}
        idx += 1
    assert p == len(cbytes), "RANI consumed %d of %d" % (p, len(cbytes))
    return out


def decode_pani(cbytes):
    p, idx, out = 0, 0, {}
    while p < len(cbytes):
        n_keys, mn, mx = struct.unpack("<iii", cbytes[p:p + 12])
        p += 12
        keys = []
        for _ in range(n_keys):
            t = struct.unpack("<i", cbytes[p:p + 4])[0]
            p += 4
            posv = struct.unpack("<3f", cbytes[p:p + 12])
            p += 12
            keys.append((t, posv))
        out[idx] = {"n_keys": n_keys, "min": mn, "max": mx, "keys": keys}
        idx += 1
    assert p == len(cbytes), "PANI consumed %d of %d" % (p, len(cbytes))
    return out


def decode_oof_tracks(oof_path):
    """Raw per-frame D3 tracks from dataclaw.oof. Returns (deltas, pani_y):
    deltas = {frame: signed deg about +Y} (RANI deltas, nonzero only);
    pani_y = {frame: absolute Y in metres} (PANI absolute positions)."""
    data = open(oof_path, "rb").read()
    by_id = {}
    for cid, clen, off in oof_chunks(data):
        by_id[cid] = data[off:off + clen]
    rani = decode_rani(by_id["RANI"])
    pani = decode_pani(by_id["PANI"])
    deltas = {}
    for (t, axis, ang) in rani[0]["keys"]:
        d = ang * 360.0 / 65536.0
        if axis[1] < 0:
            d = -d
        if abs(d) > 1e-9:
            deltas[t] = d
    pani_y = {}
    for (t, posv) in pani[3]["keys"]:
        if abs(posv[1]) > 1e-9:
            pani_y[t] = posv[1] * SCALE
    return deltas, pani_y


def rot_at_frame(deltas, f):
    return sum(d for t, d in deltas.items() if t <= f)


def dy_at_frame(pani_y, f):
    return pani_y.get(f, 0.0)


def derive_tables(oof_path, segments):
    """Derive the expected keyframe tables from dataclaw.oof for one
    segment layout. RANI = deltas (accumulate); PANI = absolute positions.
    Frame->time: tau = (f-s)/(e-s) * C. Rotation is a continuous
    cumulative angle (per-segment offsets so the track never jumps).
    Compression: keep a key if its value differs from the previous kept
    key, or if it is the last key at the current value before a change.
    Returns (rot_times, rot_angles, dy_times, dy_values)."""
    deltas, pani_y = decode_oof_tracks(oof_path)

    def compress(keys):
        out = [keys[0]]
        for i in range(1, len(keys) - 1):
            t, v = keys[i]
            if v != out[-1][1] or keys[i + 1][1] != v:
                out.append((t, v))
        out.append(keys[-1])
        return out

    rot_keys, dy_keys = [], []
    for name, s, e, c, start, off in segments:
        for f in range(s, e + 1):
            tau = (f - s) / (e - s) * c
            rot_keys.append((start + tau, rot_at_frame(deltas, f) + off))
            dy_keys.append((start + tau, dy_at_frame(pani_y, f)))
    rot_c = compress(rot_keys)
    dy_c = compress(dy_keys)
    return ([t for t, _ in rot_c], [v for _, v in rot_c],
            [t for t, _ in dy_c], [v for _, v in dy_c])


def close_lists(got, want, name, tol=TOL):
    if len(got) != len(want):
        return fail("%s length %d, want %d" % (name, len(got), len(want)))
    for i, (g, w) in enumerate(zip(got, want)):
        if abs(g - w) > tol:
            return fail("%s[%d] = %s, want %s (tol %.4g)" % (name, i, g, w, tol))
    ok("%s matches expected (%d keys)" % (name, len(want)))
    return True


# ------------------------------------------------------- FrameCycle ref ----
def sim_rule(count, pingpong, duration_s):
    """Independent pure-Python implementation of FrameCycle.ComputeFrameIndex.
    Exact integer millisecond arithmetic (t = ms/1000, step = ms // 70)."""
    interval_ms = 70
    seq = [0]
    times = []
    prev = 0
    total_ms = int(duration_s * 1000)
    for ms in range(1, total_ms + 1):
        step = ms // interval_ms
        if not pingpong:
            fi = step % count
        else:
            p = step % (2 * count)
            fi = p if p < count else (2 * count - 1 - p)
        if fi != prev:
            times.append(ms)
            seq.append(fi)
            prev = fi
    return times, seq


def parse_cs_float_array(src, name):
    m = re.search(name + r"\s*=\s*\{([^}]*)\}", src, re.S)
    if not m:
        return None
    vals = []
    for tok in m.group(1).replace("f", "").split(","):
        tok = tok.strip()
        if tok:
            vals.append(float(tok))
    return vals


def parse_chute_waypoints(src):
    m = re.search(r"kChuteWaypoints\s*=\s*new Vector3\[\]\s*\{(.*?)\};",
                  src, re.S)
    if not m:
        return None
    wps = []
    for vm in re.finditer(r"new Vector3\(\s*([0-9.\-]+)f,\s*([0-9.\-]+)f,\s*([0-9.\-]+)f\s*\)",
                          m.group(1)):
        wps.append(tuple(float(x) for x in vm.groups()))
    return wps


# ------------------------------------------------------- sampled motion ----
def sample_float(times, values, t):
    """Python copy of DataClawMotion.SampleFloat (linear interpolation
    between keyframes, clamped to the first/last key)."""
    if t <= times[0]:
        return values[0]
    if t >= times[-1]:
        return values[-1]
    for i in range(len(times) - 1):
        if times[i] <= t <= times[i + 1]:
            span = times[i + 1] - times[i]
            if span <= 0:
                return values[i]
            u = (t - times[i]) / span
            return values[i] + (values[i + 1] - values[i]) * u
    return values[-1]


def exact_track(deltas, pani_y, segments, t):
    """The continuous D3 track at time t, from the raw per-frame RANI/PANI
    data: find the segment, map t to a fractional frame, linearly
    interpolate the cumulative angle / absolute dY between the two
    bracketing integer frames, apply the segment rotation offset.
    Between segments (the D3 script's gaps: 3-6 s, 9-12 s, 15-18 s) the
    claw holds the previous segment's end pose (rotation = that
    segment's end angle, dY = 0) — the shipped tables hold there too
    (both gap endpoints are equal keys).
    Returns (angle_deg, dy_m)."""
    prev_end = None
    for name, s, e, c, start, off in segments:
        end = start + c
        if t <= end + 1e-9:
            if t >= start - 1e-9:
                f = s + (min(max(t, start), end) - start) / c * (e - s)
                f0 = int(math.floor(f))
                f1 = min(int(math.ceil(f)), e)
                u = f - f0
                ang = (rot_at_frame(deltas, f0) * (1 - u)
                       + rot_at_frame(deltas, f1) * u) + off
                dy = (dy_at_frame(pani_y, f0) * (1 - u)
                      + dy_at_frame(pani_y, f1) * u)
                return ang, dy
            if prev_end is not None:
                return prev_end
            raise ValueError("time %.4f before the first segment" % t)
        prev_end = (rot_at_frame(deltas, e) + off, dy_at_frame(pani_y, e))
    if prev_end is not None:
        return prev_end
    raise ValueError("time %.4f outside all segments" % t)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("staged_dll", nargs="?", default=STAGED_DLL)
    args = ap.parse_args()
    staged_dll = args.staged_dll

    def section(title):
        print("")
        print("== %s ==" % title)

    # ---- Section 1: poc prefab (LIVE — this job did not rebuild it) ----
    section("1. poc prefab (live)")
    r = run([PYTHON, os.path.join(CONVERTER_REPO, "tools",
                                  "check_dataclaw_staged.py"), LIVE_POC])
    print(r.stdout, end="")
    if r.returncode != 0:
        fail("check_dataclaw_staged.py exit %d:\n%s" % (r.returncode, r.stderr))
    else:
        ok("check_dataclaw_staged.py ALL PASS on %s" % LIVE_POC)
    if os.path.isfile(LIVE_POC) and os.path.isfile(BUILT_POC):
        live_md5 = md5(LIVE_POC)
        if live_md5 != LIVE_POC_MD5:
            fail("live poc MD5 %s, want %s" % (live_md5, LIVE_POC_MD5))
        elif live_md5 != md5(BUILT_POC):
            fail("live poc MD5 %s != build-output poc MD5 %s"
                 % (live_md5, md5(BUILT_POC)))
        else:
            ok("live poc MD5 %s == build-output poc (DataClaw build)"
               % live_md5)
    else:
        fail("poc missing for MD5 check")

    # ---- Section 2: robots ----
    section("2. robot prefabs (live poc)")
    r = run([PYTHON, os.path.join(CONVERTER_REPO, "tools",
                                  "check_dataclaw_robots.py"), LIVE_POC])
    print(r.stdout, end="")
    if r.returncode != 0:
        fail("check_dataclaw_robots.py exit %d:\n%s" % (r.returncode, r.stderr))
    else:
        ok("check_dataclaw_robots.py ALL 17 PASS on %s" % LIVE_POC)

    # ---- Section 3: DLL source (worktree) ----
    section("3. DLL source (worktree)")
    if not os.path.isfile(DATACLAW_CS):
        fail("missing %s" % DATACLAW_CS)
        src = ""
    else:
        src = open(DATACLAW_CS, encoding="utf-8").read()
        ok("DataClawMotion.cs exists in worktree")
    if 'HarmonyPatch(typeof(TriggerBase), "OnTrigger")' in src:
        ok("HarmonyPatch on TriggerBase.OnTrigger")
    else:
        fail("no HarmonyPatch on TriggerBase.OnTrigger in DataClawMotion.cs")
    if "kDuration = 22.0f" in src:
        ok("kDuration 22.0 s (Primary) in source")
    else:
        fail("kDuration != 22.0 s in source")
    if "kSecDuration = 16.0f" in src:
        ok("kSecDuration 16.0 s (Left/Right) in source")
    else:
        fail("kSecDuration != 16.0 s in source")
    for label, triple in (("Primary", "800.93f, 23.33f, 451.18f"),
                          ("Left", "732.81f, 33.49f, 414.76f"),
                          ("Right", "732.81f, 33.49f, 487.59f")):
        if triple in src:
            ok("%s gate position (%s) in source" % (label, triple))
        else:
            fail("%s gate position (%s) missing from source" % (label, triple))
    if "kGateRadius = 5.0f" in src:
        ok("kGateRadius 5.0 m in source")
    else:
        fail("kGateRadius != 5.0 m in source")
    if "kPrimaryGateRadius" in src:
        fail("stale pilot constant kPrimaryGateRadius still in source")
    else:
        ok("no stale kPrimaryGateRadius in source")
    if "m_primary" in src and "m_primary = (variant == 0)" in src:
        ok("variant selection sets m_primary (Primary vs Left/Right track)")
    else:
        fail("variant selection does not set m_primary in source")
    # One-shot mechanism: per-carrier guard + self-disable at duration end.
    if "s_activated.Contains" in src and "s_activated.Add" in src:
        ok("one-shot guard s_activated (Contains + Add) in source")
    else:
        fail("one-shot guard s_activated missing from source")
    if "enabled = false" in src:
        ok("animator disables itself at duration end (one-shot, no loop)")
    else:
        fail("animator does not disable itself (loop risk)")
    csproj = open(CSPROJ, encoding="utf-8").read()
    if '<Compile Include="DataClawMotion.cs" />' in csproj:
        ok("GameMod.csproj lists DataClawMotion.cs")
    else:
        fail("GameMod.csproj does NOT list DataClawMotion.cs")
    if "GuidebotSteering.cs" not in src:
        ok("DataClawMotion.cs does not reference GuidebotSteering.cs")
    else:
        fail("DataClawMotion.cs references GuidebotSteering.cs (forbidden)")
    hb = []
    for p in Path(os.path.join(WORKTREE, "GameMod")).glob("*.cs"):
        if "HostageBillboard" in p.read_text(encoding="utf-8"):
            hb.append(p.name)
    if hb:
        fail("HostageBillboard in worktree source: %s" % hb)
    elif "HostageBillboard" in csproj:
        fail("GameMod.csproj lists HostageBillboard.cs")
    else:
        ok("no HostageBillboard anywhere in the worktree (source or csproj)")
    # Worktree lineage: branch dataclaw-all-three, HEAD descends from 0af8148.
    r = run(["git", "-C", WORKTREE, "rev-parse", "--abbrev-ref", "HEAD"])
    branch = r.stdout.strip()
    if branch != "dataclaw-all-three":
        fail("worktree branch is %s, want dataclaw-all-three" % branch)
    else:
        ok("worktree branch dataclaw-all-three")
    r = run(["git", "-C", WORKTREE, "merge-base", "--is-ancestor",
             WORKTREE_HEAD, "HEAD"])
    if r.returncode != 0:
        fail("worktree HEAD does not descend from %s (room-79 build)"
             % WORKTREE_HEAD)
    else:
        ok("worktree HEAD descends from %s (room-79 build)" % WORKTREE_HEAD)

    # ---- Section 4: expected tables from the .oof (ground truth) ----
    section("4. expected tables from dataclaw.oof")
    if md5(OOF) != OOF_MD5:
        fail("dataclaw.oof MD5 %s, want %s" % (md5(OOF), OOF_MD5))
        exp_rot_t = exp_rot_a = exp_dy_t = exp_dy_v = []
        sec_rot_t = sec_rot_a = sec_dy_t = sec_dy_v = []
    else:
        ok("dataclaw.oof MD5 %s" % OOF_MD5)
        exp_rot_t, exp_rot_a, exp_dy_t, exp_dy_v = derive_tables(
            OOF, PRIMARY_SEGMENTS)
        sec_rot_t, sec_rot_a, sec_dy_t, sec_dy_v = derive_tables(
            OOF, SEC_SEGMENTS)
        print("  expected Primary ROT: %d keys, 0..%.0f deg"
              % (len(exp_rot_t), exp_rot_a[-1]))
        print("  expected Primary DY: %d keys, range %.4f..%.4f m"
              % (len(exp_dy_t), min(exp_dy_v), max(exp_dy_v)))
        print("  expected Secondary ROT: %d keys, 0..%.0f deg"
              % (len(sec_rot_t), sec_rot_a[-1]))
        print("  expected Secondary DY: %d keys, range %.4f..%.4f m"
              % (len(sec_dy_t), min(sec_dy_v), max(sec_dy_v)))
        if abs(exp_rot_a[-1] - 1440.0) > ROT_TOL:
            fail("expected Primary total rotation %.4f, want 1440 (tol %.2f)"
                 % (exp_rot_a[-1], ROT_TOL))
        else:
            ok("expected Primary total rotation %.4f deg (1440 within %.2f "
               "deg; raw 65536ths rounding)" % (exp_rot_a[-1], ROT_TOL))
        if abs(sec_rot_a[-1] - 1080.0) > ROT_TOL:
            fail("expected Secondary total rotation %.4f, want 1080 (tol %.2f)"
                 % (sec_rot_a[-1], ROT_TOL))
        else:
            ok("expected Secondary total rotation %.4f deg (1080 within "
               "%.2f deg)" % (sec_rot_a[-1], ROT_TOL))
        for label, dy_v in (("Primary", exp_dy_v), ("Secondary", sec_dy_v)):
            if any(abs(v) > TOL for v in (dy_v[0], dy_v[-1])):
                fail("expected %s dY does not start/end at 0" % label)
            else:
                ok("expected %s dY starts and ends at 0" % label)
        # The Secondary seg-3 dip (835 -> 770 at T=13.71-14.29) is D3 data
        # (frame 19); it must survive into the expected table. (Compare
        # with ROT_TOL: the exact .oof values are 834.9982/769.9980,
        # not the rounded 835/770.)
        if (any(abs(v - 835.0) <= ROT_TOL for v in sec_rot_a)
                and any(abs(v - 770.0) <= ROT_TOL for v in sec_rot_a)):
            ok("expected Secondary ROT carries the seg-3 dip (835 -> 770)")
        else:
            fail("expected Secondary ROT missing the seg-3 dip (835 -> 770)")
    for name, want, tol in (("kRotTimes", exp_rot_t, TOL),
                           ("kRotAngles", exp_rot_a, ROT_TOL),
                           ("kDyTimes", exp_dy_t, TOL),
                           ("kDyValues", exp_dy_v, TOL),
                           ("kSecRotTimes", sec_rot_t, TOL),
                           ("kSecRotAngles", sec_rot_a, ROT_TOL),
                           ("kSecDyTimes", sec_dy_t, TOL),
                           ("kSecDyValues", sec_dy_v, TOL)):
        got = parse_cs_float_array(src, name)
        if got is None:
            fail("could not parse %s from DataClawMotion.cs" % name)
        else:
            close_lists(got, want, "source " + name, tol)

    # ---- Section 5: harness (shipped DLL tables + gates) ----
    section("5. harness (shipped DLL tables + gates)")
    csc = None
    for cand in CSC_CANDIDATES:
        if os.path.isfile(cand):
            csc = cand
            break
    harness_out = ""
    if csc is None:
        fail("no csc.exe found")
    else:
        ok("csc.exe: %s" % csc)
        r = run([csc, "/nologo", "/out:" + HARNESS_EXE, HARNESS_SRC])
        if r.returncode != 0:
            fail("harness compile failed:\n%s" % (r.stdout + r.stderr))
        else:
            ok("harness compiled: %s" % HARNESS_EXE)
            r = run([HARNESS_EXE, staged_dll])
            print(r.stdout, end="")
            if r.returncode != 0:
                fail("harness exit %d:\n%s" % (r.returncode, r.stderr))
            else:
                ok("harness exit 0 on staged DLL")
                harness_out = r.stdout

    shipped = {}
    if harness_out:
        m = re.search(r"ROT times=([0-9.,\-]+) angles=([0-9.,\-]+)",
                      harness_out)
        if not m:
            fail("harness printed no ROT line")
        else:
            shipped["rot_t"] = [float(x) for x in m.group(1).split(",")]
            shipped["rot_a"] = [float(x) for x in m.group(2).split(",")]
            close_lists(shipped["rot_t"], exp_rot_t, "shipped kRotTimes")
            close_lists(shipped["rot_a"], exp_rot_a, "shipped kRotAngles",
                        ROT_TOL)
        m = re.search(r"DY times=([0-9.,\-]+) values=([0-9.,\-]+)",
                      harness_out)
        if not m:
            fail("harness printed no DY line")
        else:
            shipped["dy_t"] = [float(x) for x in m.group(1).split(",")]
            shipped["dy_v"] = [float(x) for x in m.group(2).split(",")]
            close_lists(shipped["dy_t"], exp_dy_t, "shipped kDyTimes")
            close_lists(shipped["dy_v"], exp_dy_v, "shipped kDyValues")
        m = re.search(r"DURATION ([0-9.]+)", harness_out)
        if not m:
            fail("harness printed no DURATION line")
        elif abs(float(m.group(1)) - PRIMARY_DURATION) > TOL:
            fail("shipped duration %s, want %.1f"
                 % (m.group(1), PRIMARY_DURATION))
        else:
            ok("shipped Primary duration %.1f s" % PRIMARY_DURATION)
        m = re.search(r"ROT2 times=([0-9.,\-]+) angles=([0-9.,\-]+)",
                      harness_out)
        if not m:
            fail("harness printed no ROT2 line")
        else:
            shipped["sec_rot_t"] = [float(x) for x in m.group(1).split(",")]
            shipped["sec_rot_a"] = [float(x) for x in m.group(2).split(",")]
            close_lists(shipped["sec_rot_t"], sec_rot_t,
                        "shipped kSecRotTimes")
            close_lists(shipped["sec_rot_a"], sec_rot_a,
                        "shipped kSecRotAngles", ROT_TOL)
        m = re.search(r"DY2 times=([0-9.,\-]+) values=([0-9.,\-]+)",
                      harness_out)
        if not m:
            fail("harness printed no DY2 line")
        else:
            shipped["sec_dy_t"] = [float(x) for x in m.group(1).split(",")]
            shipped["sec_dy_v"] = [float(x) for x in m.group(2).split(",")]
            close_lists(shipped["sec_dy_t"], sec_dy_t,
                        "shipped kSecDyTimes")
            close_lists(shipped["sec_dy_v"], sec_dy_v,
                        "shipped kSecDyValues")
        m = re.search(r"DURATION2 ([0-9.]+)", harness_out)
        if not m:
            fail("harness printed no DURATION2 line")
        elif abs(float(m.group(1)) - SEC_DURATION) > TOL:
            fail("shipped Secondary duration %s, want %.1f"
                 % (m.group(1), SEC_DURATION))
        else:
            ok("shipped Secondary duration %.1f s" % SEC_DURATION)
        m = re.search(r"GATE primary=([0-9.,\-]+) left=([0-9.,\-]+) "
                      r"right=([0-9.,\-]+) gate_radius=([0-9.]+) "
                      r"claw_radius=([0-9.]+)", harness_out)
        if not m:
            fail("harness printed no GATE line")
        else:
            shipped["gates"] = {
                "Primary": tuple(float(x) for x in m.group(1).split(",")),
                "Left": tuple(float(x) for x in m.group(2).split(",")),
                "Right": tuple(float(x) for x in m.group(3).split(",")),
            }
            for label, want in (("Primary", PRIMARY_CONSOLE),
                                ("Left", LEFT_CONSOLE),
                                ("Right", RIGHT_CONSOLE)):
                got = shipped["gates"][label]
                if any(abs(a - b) > 0.01 for a, b in zip(got, want)):
                    fail("shipped gate %s %s, want %s" % (label, got, want))
                else:
                    ok("shipped gate %s == %s" % (label, want))
            if abs(float(m.group(4)) - GATE_RADIUS) > TOL:
                fail("shipped gate_radius %s, want %.1f"
                     % (m.group(4), GATE_RADIUS))
            else:
                ok("shipped gate_radius %.1f m" % GATE_RADIUS)
            if abs(float(m.group(5)) - CLAW_RADIUS) > TOL:
                fail("shipped claw_radius %s, want %.1f"
                     % (m.group(5), CLAW_RADIUS))
            else:
                ok("shipped claw_radius %.1f m" % CLAW_RADIUS)

    # ---- Section 6: sim (gates + cross-fire + sampled motion) ----
    section("6. sim (gate selection, cross-fire, sampled motion)")
    ov = json.load(open(OVERLOAD, encoding="utf-8"))
    ents = ov["entities"]
    claws, consoles = [], []
    for k, e in ents.items():
        idx = (e.get("properties") or {}).get("index")
        if str(idx) == "21":
            claws.append(e.get("position"))
        if str(idx) == "30":
            consoles.append(e.get("position"))
    if len(claws) != 3:
        fail("mine_21 props: %d, want 3" % len(claws))
    else:
        ok("mine_21 props: 3 (Left, Right, Primary)")
    if len(consoles) != 3:
        fail("mine_30 props: %d, want 3" % len(consoles))
    else:
        ok("mine_30 props: 3 (Left, Right, Primary)")
    # Match each .overload console/claw to its D3 room by nearest position.
    want_consoles = {"Primary": PRIMARY_CONSOLE, "Left": LEFT_CONSOLE,
                     "Right": RIGHT_CONSOLE}
    want_claws = {"Primary": (825.21, 27.92, 451.17),
                  "Left": (719.32, 38.07, 394.57),
                  "Right": (719.32, 38.07, 507.78)}
    got_consoles, got_claws = {}, {}
    for label, want in want_consoles.items():
        d = min(math.dist(want, p) for p in consoles) if consoles else 999
        if d > 0.02:
            fail("%s console nearest .overload pos is %.2f m off"
                 % (label, d))
        else:
            ok("%s console at D3 position (d=%.2f m)" % (label, d))
            got_consoles[label] = min(consoles, key=lambda p: math.dist(want, p))
    for label, want in want_claws.items():
        d = min(math.dist(want, p) for p in claws) if claws else 999
        if d > 0.02:
            fail("%s claw nearest .overload pos is %.2f m off" % (label, d))
        else:
            ok("%s claw at D3 position (d=%.2f m)" % (label, d))
            got_claws[label] = min(claws, key=lambda p: math.dist(want, p))
    if "gates" in shipped:
        # Gate selection + cross-fire: for each console, exactly one DLL
        # gate within 5 m (its own), the other two >= 70 m away; the
        # nearest claw within 30 m is exactly that room's claw (the other
        # claws >= 90 m away). This is the trigger prefix's decision,
        # recomputed in Python from the shipped constants.
        for label in ("Primary", "Left", "Right"):
            cpos = got_consoles[label]
            near = [g for g, gp in shipped["gates"].items()
                    if math.dist(cpos, gp) <= GATE_RADIUS]
            far = min(math.dist(cpos, gp) for g, gp in shipped["gates"].items()
                      if g != label)
            if near != [label]:
                fail("%s console gate match %s, want [%s] (far gate %.1f m)"
                     % (label, near, label, far))
            elif far < 70.0:
                fail("%s console: nearest other gate %.1f m, want >= 70 m"
                     % (label, far))
            else:
                ok("%s console selects only its own gate (other gates "
                   ">= %.1f m away)" % (label, far))
            claw_d = {g: math.dist(cpos, cp) for g, cp in got_claws.items()}
            nearest = min(claw_d, key=claw_d.get)
            others = min(d for g, d in claw_d.items() if g != label)
            if nearest != label:
                fail("%s console nearest claw is %s (%.2f m), want %s"
                     % (label, nearest, claw_d[nearest], label))
            elif claw_d[label] > CLAW_RADIUS:
                fail("%s console to its claw %.2f m, want <= %.1f m"
                     % (label, claw_d[label], CLAW_RADIUS))
            elif others < 90.0:
                fail("%s console: nearest other claw %.1f m, want >= 90 m"
                     % (label, others))
            else:
                ok("%s console -> %s claw (%.2f m; other claws >= %.1f m "
                   "away, no cross-fire)" % (label, label, claw_d[label], others))
        # Sampled motion: shipped tables vs the continuous .oof track.
        deltas, pani_y = decode_oof_tracks(OOF)
        for label, segs, dur, rt, ra, dt, dv in (
                ("Primary", PRIMARY_SEGMENTS, PRIMARY_DURATION,
                 shipped.get("rot_t"), shipped.get("rot_a"),
                 shipped.get("dy_t"), shipped.get("dy_v")),
                ("Secondary", SEC_SEGMENTS, SEC_DURATION,
                 shipped.get("sec_rot_t"), shipped.get("sec_rot_a"),
                 shipped.get("sec_dy_t"), shipped.get("sec_dy_v"))):
            if None in (rt, ra, dt, dv):
                fail("%s sampled motion: shipped tables missing" % label)
                continue
            times = set()
            t = 0.0
            while t <= dur + 1e-9:
                times.add(round(t, 4))
                t += 0.25
            times.update(rt)
            times.update(dt)
            for s in segs:
                times.add(round(s[4], 4))
                times.add(round(s[4] + s[3], 4))
            max_rot = max_dy = 0.0
            worst = None
            for t in sorted(times):
                if t > dur + 1e-9:
                    continue
                sa = sample_float(rt, ra, t)
                sd = sample_float(dt, dv, t)
                ea, ed = exact_track(deltas, pani_y, segs, t)
                dr, dd = abs(sa - ea), abs(sd - ed)
                if dr > max_rot:
                    max_rot, worst = dr, ("rot", t, sa, ea)
                if dd > max_dy:
                    max_dy = dd
                    if dd > dr:
                        worst = ("dy", t, sd, ed)
            if max_rot > SIM_ROT_TOL or max_dy > SIM_DY_TOL:
                fail("%s sampled motion: max rot dev %.4f deg, max dY dev "
                     "%.4f m (worst %s)" % (label, max_rot, max_dy, worst))
            else:
                ok("%s sampled motion == .oof track (%d samples; max rot "
                   "dev %.4f deg, max dY dev %.4f m)"
                   % (label, len(times), max_rot, max_dy))
    else:
        fail("sim skipped: no shipped gates from harness")

    # ---- Section 7: regressions ----
    section("7. regressions (FrameCycle, chute, room-79, hostages)")
    if harness_out:
        for name, count, pingpong, dur in (("matcen", 24, True, 3.43),
                                           ("pillar", 8, False, 2.0),
                                           ("datapani", 4, False, 2.0)):
            m = re.search(r"FRAMECYCLE " + name + r" N=(\d+) pingpong=(\d) "
                          r"duration=([0-9.]+) transitions=(\d+) max_step=(\d+) "
                          r"seq=([0-9,]+)", harness_out)
            if not m:
                fail("harness printed no FRAMECYCLE %s line" % name)
                continue
            want_times, want_seq = sim_rule(count, pingpong, dur)
            got_seq = [int(x) for x in m.group(6).split(",")]
            if got_seq != want_seq:
                fail("FRAMECYCLE %s seq != reference (got %d entries, want %d)"
                     % (name, len(got_seq), len(want_seq)))
            elif int(m.group(4)) != len(want_times):
                fail("FRAMECYCLE %s transitions %s, want %d"
                     % (name, m.group(4), len(want_times)))
            elif pingpong and int(m.group(5)) > 1:
                fail("FRAMECYCLE %s max_step %s, want <= 1 (ping-pong seam)"
                     % (name, m.group(5)))
            elif not pingpong and int(m.group(5)) != count - 1:
                fail("FRAMECYCLE %s max_step %s, want %d (the wrap jump)"
                     % (name, m.group(5), count - 1))
            else:
                ok("FRAMECYCLE %s: %d transitions, max_step %s, seq == reference"
                   % (name, len(want_times), m.group(5)))
        m = re.search(r"CHUTE count=(\d+) waypoints=(.+)", harness_out)
        want_chute = parse_chute_waypoints(
            open(GUIDEBOT_CS, encoding="utf-8").read())
        if not m:
            fail("harness printed no CHUTE line")
        elif want_chute is None:
            fail("could not parse kChuteWaypoints from GuidebotSteering.cs")
        else:
            got_chute = [tuple(float(x) for x in wp.split(","))
                         for wp in m.group(2).split(";")]
            if len(got_chute) != len(want_chute):
                fail("shipped chute count %d, want %d"
                     % (len(got_chute), len(want_chute)))
            elif any(abs(a - b) > 0.01 for g, w in zip(got_chute, want_chute)
                     for a, b in zip(g, w)):
                fail("shipped chute waypoints != GuidebotSteering.cs")
            else:
                ok("shipped chute == GuidebotSteering.cs (%d waypoints, seg-8 chute intact)"
                   % len(want_chute))
    else:
        fail("regressions skipped: no harness output")
    # Room-79 poke fix intact in the shipped DLL (lineage).
    dll_bytes = open(staged_dll, "rb").read()
    missing = []
    for i in range(1, 16):
        name = "RenderMesh0065_%03d" % i
        if name.encode("utf-16-le") not in dll_bytes:
            missing.append(name)
    if missing:
        fail("room-79 gate meshes missing from staged DLL: %s" % missing)
    elif "RenderMesh0064_016".encode("utf-16-le") in dll_bytes:
        fail("shared glass RenderMesh0064_016 in staged DLL (must be excluded from the room-79 gate)")
    elif b"Room79PokeFix" not in dll_bytes:
        fail("Room79PokeFix missing from staged DLL (room-79 fix lost)")
    else:
        ok("room-79 gate intact in staged DLL (15 meshes, shared glass excluded)")
    if b"HostageBillboard" in dll_bytes:
        fail("HostageBillboard in staged DLL (hostages are shelved)")
    else:
        ok("HostageBillboard absent from staged DLL")

    # ---- Section 8: matcen-enable finding ----
    section("8. matcen-enable finding (.overload wiring)")
    by_uuid = {}
    for k, e in ents.items():
        if e.get("guid"):
            by_uuid[e["guid"]] = (k, e)
    trig334 = ents.get("334")
    if trig334 is None:
        fail("trigger 334 not in .overload")
    else:
        link0 = (trig334.get("properties") or {}).get("entity_link0")
        hit = by_uuid.get(link0)
        if hit is None:
            fail("trigger 334 link0 does not resolve")
        else:
            k, te = hit
            delay = (te.get("properties") or {}).get("delay")
            if te.get("sub_type") != "ACTIVATE_MATCEN":
                fail("trigger 334 link0 is %s, want ACTIVATE_MATCEN"
                     % te.get("sub_type"))
            elif delay != "22.0":
                fail("ACTIVATE_MATCEN delay %s, want 22.0" % delay)
            else:
                ok("trigger 334 -> ACTIVATE_MATCEN (key %s), delay 22.0 s" % k)
                mlink = (te.get("properties") or {}).get("entity_link0")
                mhit = by_uuid.get(mlink)
                if mhit is None or mhit[1].get("sub_type") != "MATCEN":
                    fail("ACTIVATE_MATCEN does not target a MATCEN entity")
                else:
                    mprops = mhit[1].get("properties") or {}
                    ok("ACTIVATE_MATCEN targets MATCEN key %s at %s "
                       "(m_active_at_start %s, %s, max_alive %s)"
                       % (mhit[0], mhit[1].get("position"),
                          mprops.get("m_active_at_start"),
                          mprops.get("matcen_spawn_type_1"),
                          mprops.get("m_max_alive")))
    if "ActivateMatcen".encode("utf-16-le") in dll_bytes:
        fail("staged DLL contains ActivateMatcen (the .sp already wires it; the DLL must not duplicate it)")
    else:
        ok("staged DLL does NOT contain ActivateMatcen (no duplicate of the .sp wiring)")

    # ---- Section 9: level intact ----
    section("9. level intact (live .sp untouched)")
    if not os.path.isfile(LIVE_L1_SP):
        fail("live .sp missing: %s" % LIVE_L1_SP)
    else:
        actual_md5 = md5(LIVE_L1_SP)
        actual_size = os.path.getsize(LIVE_L1_SP)
        if actual_md5 != LIVE_L1_SP_MD5:
            fail("live .sp MD5 %s, want %s" % (actual_md5, LIVE_L1_SP_MD5))
        elif actual_size != LIVE_L1_SP_SIZE:
            fail("live .sp size %d, want %d" % (actual_size, LIVE_L1_SP_SIZE))
        else:
            ok("live .sp MD5 %s, %d B (unchanged)" % (actual_md5, actual_size))
    if not os.path.isfile(LIVE_DLL):
        fail("live DLL missing: %s" % LIVE_DLL)
    elif md5(LIVE_DLL) != LIVE_DLL_MD5:
        fail("live DLL MD5 %s, want %s (LIVE DLL CHANGED!)"
             % (md5(LIVE_DLL), LIVE_DLL_MD5))
    else:
        ok("live DLL MD5 %s (unchanged, room-79 poke-fix build)"
           % LIVE_DLL_MD5)

    # ---- Section 10: staged == built ----
    section("10. staged == built")
    if os.path.isfile(BUILT_DLL) and os.path.isfile(staged_dll):
        built_md5 = md5(BUILT_DLL)
        staged_md5 = md5(staged_dll)
        if staged_md5 != built_md5:
            fail("staged DLL MD5 %s != built %s" % (staged_md5, built_md5))
        elif staged_md5 == LIVE_DLL_MD5:
            fail("staged DLL MD5 == live DLL MD5 (nothing new was staged)")
        else:
            ok("staged DLL MD5 == bin\\Release\\GameMod.dll MD5 (%s) "
               "and != live DLL" % staged_md5)
    else:
        fail("DLL missing for staged==built check")

    print("")
    print("RESULT: %d PASS, %d FAIL" % (len(passes), len(fails)))
    if fails:
        print("FAILURES:")
        for f in fails:
            print("  - " + f)
        return 1
    print("RESULT: ALL CHECKS PASSED")
    return 0


if __name__ == "__main__":
    sys.exit(main())
