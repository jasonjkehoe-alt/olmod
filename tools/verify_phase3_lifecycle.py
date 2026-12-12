#!/usr/bin/env python3
"""Phase 3 lifecycle/Harmony + probes-to-debug verifier (Dec 11, 2026).

Measures differently from the fix:
- Hook inventory BEFORE is taken from the live base source
  (git show <base>:GameMod/...), AFTER from the worktree; every
  StartLevel/PostLoadCleanup hook must declare a distinct
  HarmonyPriority except GuidebotSteering (untouched regression
  control -- its diff vs base must be empty).
- Probe absence is measured on the DLL bytes two ways: type/method
  names in UTF-8 metadata and log-tag literals in the UTF-16 #US
  heap, in Release (absent), Debug (present) and the live DLL
  (present -- failing control proving the markers are real).
- Laser lifecycle: the shipped LifecycleDecision is driven in a
  reflection harness (16-combination truth table + load sequences
  incl. stock-after-D3 and the loader-timing transient), and IL
  call-graph checks prove StartLevelPatch -> OnLevelLoad ->
  apply/restore and the trail restore wiring. Live DLL control:
  no Laser StartLevelPatch / LifecycleDecision (the bug shape).
- Consumer regression markers: sidecar loader, door prop mirror,
  rotating-lights markers, F5 ribbon, F6 beams present in Release.

Usage:
  python tools/verify_phase3_lifecycle.py \
      --release-dll D:\\phase3-lifecycle-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --debug-dll D:\\phase3-lifecycle-wt\\GameMod\\bin\\Debug\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --repo D:\\phase3-lifecycle-wt --base ccfdd65
Exit code 0 iff every check passes (controls included).
"""
import argparse
import hashlib
import os
import re
import struct
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import verify_gyro_red_visual as gyro  # IL decoder reuse (read-only)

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


PROBES = {
    "CombinedProbe.cs": ("CombinedProbeManager", "[KEY PROBE]"),
    "ScreenProbe.cs": ("ScreenProbePatch", "[SCREEN PROBE]"),
    "SkyProbe.cs": ("SkyProbePatch", "[SKY PROBE]"),
    "LiveLightProbe.cs": ("LiveLightProbePatch", "[LIVE LIGHT AUDIT]"),
    "MaybeFireProbe.cs": ("MaybeFireProbePatch", "[MAYBEFIRE PROBE]"),
    "MaybeFireFinalizer.cs": ("MaybeFireFinalizerPatch",
                              "[MAYBEFIRE FINALIZER]"),
    "DoorProbe.cs": ("DoorProbeResampler", "[DoorProbe]"),
    "DoorProbe2.cs": ("DoorProbe2Resampler", "[DoorProbe2]"),
    "DoorProbe3.cs": ("DoorProbe3Ticker", "[DoorProbe3]"),
}

HOOK_RE = re.compile(
    r'\[HarmonyPatch\(typeof\((\w+)\),\s*"(StartLevel|PostLoadCleanup)"\)\]')


def hooks_in(text):
    """[(target, class, has_priority, priority_const)] for one file."""
    lines = text.splitlines()
    out = []
    for i, l in enumerate(lines):
        m = HOOK_RE.search(l)
        if not m:
            continue
        cls, prio = "?", None
        for j in range(i, min(i + 6, len(lines))):
            cm = re.search(r'class\s+(\w+)', lines[j])
            pm = re.search(r'HarmonyPriority\(LevelLifecycle\.(\w+)\)',
                           lines[j])
            if pm:
                prio = pm.group(1)
            if cm:
                cls = cm.group(1)
                break
        out.append((m.group(1) + "." + m.group(2), cls, prio))
    return out


def load_methods(path, type_names):
    """{type_name: {method_name: il}} via dnfile (gyro decoder)."""
    import dnfile
    dn = dnfile.dnPE(path)
    md = dn.net.mdtables
    raw = open(path, "rb").read()
    memberrefs = {i: str(mr.Name)
                  for i, mr in enumerate(md.MemberRef.rows, 1)}
    methoddefs = {i: str(m.Name)
                  for i, m in enumerate(md.MethodDef.rows, 1)}
    out = {}
    for td in md.TypeDef.rows:
        tn = str(td.TypeName)
        if tn not in type_names:
            continue
        methods = {}
        for idx in td.MethodList:
            m = idx.row
            off = None
            for s in dn.sections:
                va = s.VirtualAddress
                vsz = max(s.Misc_VirtualSize, s.SizeOfRawData)
                if va <= m.Rva < va + vsz:
                    off = s.PointerToRawData + (m.Rva - va)
                    break
            if off is None or m.Rva == 0:
                continue
            body = raw[off:off + 16384]
            b0 = body[0]
            if (b0 & 0x03) == 0x02:
                code_size = b0 >> 2
                il = body[1:1 + code_size]
            else:
                hdr_size = (body[1] >> 4) * 4
                code_size = struct.unpack_from("<I", body, 4)[0]
                il = body[hdr_size:hdr_size + code_size]
            methods[str(m.Name)] = il
        out.setdefault(tn, {}).update(methods)
    return memberrefs, methoddefs, out


def call_names(memberrefs, methoddefs, il):
    names = set()
    for _, op, operand in gyro.decode_il(il):
        if op in (0x28, 0x6F) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            table = (tok >> 24) & 0xFF
            row = tok & 0xFFFFFF
            if table == 0x0A:
                names.add(memberrefs.get(row, "?"))
            elif table == 0x06:
                names.add(methoddefs.get(row, "?"))
    return names


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--release-dll", required=True)
    ap.add_argument("--debug-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="ccfdd65")
    args = ap.parse_args()
    repo = args.repo
    gm = os.path.join(repo, "GameMod")

    for label, p in [("release", args.release_dll),
                     ("debug", args.debug_dll),
                     ("live", args.live_dll)]:
        print("%s DLL %s (%d B, sha256 %s)" %
              (label, p, os.path.getsize(p), sha256(p)))

    # ---- source inventory before/after ----
    rc, base_csproj = git(repo, "show",
                          args.base + ":GameMod/GameMod.csproj")
    check("base csproj readable", rc == 0)
    base_compiles = re.findall(r'Compile Include="([^"]+)"', base_csproj)
    after_csproj = open(os.path.join(gm, "GameMod.csproj"),
                        encoding="utf-8-sig").read()
    after_compiles = re.findall(r'Compile Include="([^"]+)"',
                                after_csproj)
    check("csproj Debug defines DEBUG, Release does not",
          "<DefineConstants>DEBUG;TRACE</DefineConstants>" in after_csproj
          and "<DefineConstants>TRACE</DefineConstants>" in after_csproj)
    check("csproj adds only LevelLifecycle.cs",
          sorted(set(after_compiles) - set(base_compiles)) ==
          ["LevelLifecycle.cs"]
          and not (set(base_compiles) - set(after_compiles)),
          str(sorted(set(after_compiles) - set(base_compiles))))

    def inventory(get_text, compiles):
        inv = []
        for f in compiles:
            if not f.endswith(".cs"):
                continue
            text = get_text(f)
            if text is None:
                continue
            for target, cls, prio in hooks_in(text):
                inv.append((f, target, cls, prio))
        return inv

    def base_text(f):
        rc, out = git(repo, "show", args.base + ":GameMod/" + f)
        return out if rc == 0 else None

    def after_text(f):
        p = os.path.join(gm, f)
        if not os.path.exists(p):
            return None
        return open(p, encoding="utf-8-sig", errors="replace").read()

    before = inventory(base_text, base_compiles)
    after = inventory(after_text, after_compiles)
    b_start = [h for h in before if h[1].endswith("StartLevel")]
    a_start = [h for h in after if h[1].endswith("StartLevel")]
    b_post = [h for h in before if h[1].endswith("PostLoadCleanup")]
    a_post = [h for h in after if h[1].endswith("PostLoadCleanup")]
    print("hooks before: StartLevel %d PostLoadCleanup %d; "
          "after: StartLevel %d PostLoadCleanup %d" %
          (len(b_start), len(b_post), len(a_start), len(a_post)))
    check("before: 27 StartLevel + 9 PostLoadCleanup, 0 priorities",
          len(b_start) == 27 and len(b_post) == 9
          and all(h[3] is None for h in before),
          "%d/%d" % (len(b_start), len(b_post)))
    check("after: 28 StartLevel (laser added) + 9 PostLoadCleanup",
          len(a_start) == 28 and len(a_post) == 9,
          "%d/%d" % (len(a_start), len(a_post)))
    no_prio = [h for h in after if h[3] is None]
    check("after: only GuidebotSteering lacks priority (untouched)",
          len(no_prio) == 1 and no_prio[0][0] == "GuidebotSteering.cs",
          str(no_prio))
    prios = [h[3] for h in after if h[3]]
    check("after: priorities distinct", len(prios) == len(set(prios)),
          "%d priorities" % len(prios))
    # priority constants resolve to distinct ints in LevelLifecycle
    lc = after_text("LevelLifecycle.cs") or ""
    consts = dict(re.findall(r'const int (\w+) = (\d+);', lc))
    vals = [int(consts[p]) for p in prios if p in consts]
    check("priority consts all defined, values distinct",
          len(vals) == len(prios) and len(set(vals)) == len(vals))
    laser_prio = [int(consts[h[3]]) for h in a_start
                  if h[0] == "LaserLookSound.cs"]
    check("laser StartLevel hook is first (highest priority)",
          laser_prio and laser_prio[0] == max(
              int(consts[h[3]]) for h in a_start if h[3]),
          str(laser_prio))

    rc, diff = git(repo, "diff", args.base, "--",
                   "GameMod/GuidebotSteering.cs")
    check("GuidebotSteering.cs diff vs base empty", rc == 0
          and diff.strip() == "", diff[:200])
    rc, names = git(repo, "diff", "--name-only", args.base)
    changed = [n.strip() for n in names.splitlines() if n.strip()]
    rc2, untracked = git(repo, "ls-files", "--others",
                         "--exclude-standard")
    changed += [n.strip() for n in untracked.splitlines() if n.strip()]
    allowed_prefixes = ("GameMod/", "tools/verify_phase3")
    check("diff scope: GameMod + phase3 verifier only",
          all(n.startswith(allowed_prefixes) for n in changed),
          str(changed))

    # ---- probe wraps + caller guards (source) ----
    for fname in sorted(PROBES):
        text = after_text(fname) or ""
        lines = [l for l in text.splitlines() if l.strip()]
        check("%s wrapped #if DEBUG..#endif" % fname,
              "#if DEBUG" in text
              and lines[-1].startswith("#endif")
              and text.index("#if DEBUG") < text.index("namespace")
              if "namespace" in text else "#if DEBUG" in text)
    door = after_text("DoorSkinFix.cs") or ""
    check("DoorSkinFix probe callers guarded (3x #if DEBUG)",
          door.count("#if DEBUG") == 3
          and door.count("#endif // DEBUG") == 3)
    # no other compiled file calls probe classes outside comments
    probe_classes = ["DoorProbe.", "DoorProbe2.", "DoorProbe3.",
                     "CombinedProbeManager", "ScreenProbePatch",
                     "SkyProbePatch", "LiveLightProbePatch",
                     "MaybeFireProbePatch", "MaybeFireFinalizerPatch"]
    offenders = []
    for f in after_compiles:
        if f in PROBES or f == "DoorSkinFix.cs" or not f.endswith(".cs"):
            continue
        text = after_text(f) or ""
        for line in text.splitlines():
            code = line.split("//")[0]
            if any(pc in code for pc in probe_classes):
                offenders.append(f + ": " + line.strip()[:80])
    check("no unguarded probe callers in compiled source",
          not offenders, str(offenders[:5]))

    # ---- DLL probe absence / presence ----
    rel = open(args.release_dll, "rb").read()
    dbg = open(args.debug_dll, "rb").read()
    live = open(args.live_dll, "rb").read()

    def utf16(s):
        return s.encode("utf-16-le")

    for fname, (typename, tag) in sorted(PROBES.items()):
        check("%s absent in Release (type UTF-8 + tag UTF-16)" % fname,
              typename.encode() not in rel and utf16(tag) not in rel)
        check("%s present in Debug (control)" % fname,
              typename.encode() in dbg and utf16(tag) in dbg)
        check("%s present in live (failing control)" % fname,
              typename.encode() in live and utf16(tag) in live)
    check("Release smaller than live (probes out)",
          len(rel) < len(live), "%d vs %d" % (len(rel), len(live)))

    # F6/F5 editing aids stay in Release
    check("F6 GuidebotDebugBeams present in Release",
          b"GuidebotDebugBeams" in rel
          and utf16("[GuidebotBeams]") in rel)
    check("F5 NavRibbon/NavEdgeArrow present in Release",
          b"NavRibbon" in rel and utf16("[NavRibbon]") in rel)
    # consumer regression markers
    for marker in [b"D3Sidecar", b"DoorPropMirror", b"RotatingLights",
                   b"LaserLookSound", b"GuidebotSteering"]:
        check("consumer marker %s in Release" % marker.decode(),
              marker in rel)
    check("rotating-lights marker string in Release",
          utf16("[RotatingLights]") in rel
          or utf16("RotatingLights") in rel)
    check("sidecar loaded log string in Release",
          utf16("[D3Sidecar] loaded sidecar for ") in rel)
    check("laser lifecycle log strings in Release",
          utf16("non-D3 level with D3 laser installed") in rel
          and utf16("D3 level with stock laser installed") in rel)
    check("laser lifecycle strings absent in live (control)",
          utf16("non-D3 level with D3 laser installed") not in live)

    # ---- IL call graph ----
    types = {"LaserLookSound", "StartLevelPatch", "PostLoadCleanupPatch",
             "ProjectileFirePatch"}
    mrefs, mdefs, methods = load_methods(args.release_dll, types)
    laser_methods = methods.get("LaserLookSound", {})
    for m in ["LifecycleDecision", "OnLevelLoad", "ApplyD3OnLoad",
              "RestoreStockOnLoad", "RestoreTrail", "TintTrail"]:
        check("LaserLookSound.%s in Release IL" % m, m in laser_methods)
    on_calls = call_names(mrefs, mdefs, laser_methods.get("OnLevelLoad", b""))
    check("OnLevelLoad calls decision+apply+restore+gate",
          {"LifecycleDecision", "ApplyD3OnLoad",
           "RestoreStockOnLoad", "IsD3Level"} <= on_calls,
          str(sorted(on_calls)))
    restore_calls = call_names(
        mrefs, mdefs, laser_methods.get("RestoreStockOnLoad", b""))
    check("RestoreStockOnLoad restores sound + prefab/pooled",
          {"SwapFireSound", "SwapPrefabAndPooled"} <= restore_calls,
          str(sorted(restore_calls)))
    pooled_calls = call_names(
        mrefs, mdefs, laser_methods.get("SwapPrefabAndPooled", b""))
    check("SwapPrefabAndPooled restores trail on pooled",
          "RestoreTrail" in pooled_calls, str(sorted(pooled_calls)))
    # StartLevelPatch/Postfix exists in some type; at least one
    # Postfix calls OnLevelLoad (the laser one)
    postfix_calls = set()
    for tn, ms in methods.items():
        if "Postfix" in ms:
            postfix_calls |= call_names(mrefs, mdefs, ms["Postfix"])
    check("a StartLevel Postfix calls OnLevelLoad",
          "OnLevelLoad" in postfix_calls)
    fire_calls = call_names(
        mrefs, mdefs,
        methods.get("ProjectileFirePatch", {}).get("Postfix", b""))
    check("ProjectileFire Postfix restores trail off-level",
          "RestoreTrail" in fire_calls, str(sorted(fire_calls)))
    # live control IL: no LifecycleDecision
    _, _, live_methods = load_methods(args.live_dll, {"LaserLookSound"})
    check("live LaserLookSound has no LifecycleDecision (control)",
          "LifecycleDecision" not in live_methods.get("LaserLookSound", {}))

    # ---- harness: shipped decision truth table + sequences ----
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_phase3_harness.cs")
    tmp = tempfile.mkdtemp(prefix="p3_verify_")
    probe = os.path.join(tmp, "verify_phase3_harness.exe")
    csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    r = subprocess.run([csc, "/nologo", "/out:" + probe, harness_src],
                       capture_output=True, text=True, errors="replace",
                       timeout=300)
    check("harness compiles", r.returncode == 0 and os.path.exists(probe),
          (r.stdout + r.stderr)[-400:])

    def run_harness(dll):
        r = subprocess.run([probe, dll], capture_output=True, text=True,
                           errors="replace", timeout=300)
        return r.returncode, r.stdout + r.stderr

    rc, out = run_harness(args.release_dll)
    check("harness runs on Release, no throw",
          rc == 0 and "THREW False" in out, out[-400:])
    # expected truth table from the spec, independent of the code
    expected = {}
    for known in (False, True):
        for applied in (False, True):
            for is_d3 in (False, True):
                for auth in (False, True):
                    if auth:
                        exp = 1 if is_d3 else -1
                    elif is_d3:
                        exp = 0 if (known and applied) else 1
                    else:
                        exp = 0 if (known and not applied) else -1
                    expected[(known, applied, is_d3, auth)] = exp
    got = {}
    seq = {}
    for line in out.splitlines():
        m = re.match(r"DECISION known=(\w+) applied=(\w+) isD3=(\w+) "
                     r"auth=(\w+) -> (-?\d+)", line.strip())
        if m:
            key = tuple(v == "True" for v in m.groups()[:4])
            got[key] = int(m.group(5))
        m = re.match(r"SEQ (\w+) (-?\d+)(.*)", line.strip())
        if m:
            seq[m.group(1)] = (int(m.group(2)), m.group(3))
    check("truth table 16/16 matches spec", got == expected,
          "got %d entries" % len(got))
    seq_expected = {
        "stock_first": -1, "d3_postload": 1, "d3_startlevel": 0,
        "d3_respawn": 0, "stock_after_d3": -1, "stock_again": 0,
        "d3_again_postload": 1, "d3_again_startlevel": 0,
        "transient_postload": -1, "transient_startlevel": 1,
        "nond3_addon_postload": -1, "nond3_addon_startlevel": 0,
    }
    for name, exp in sorted(seq_expected.items()):
        check("sequence %s -> %d" % (name, exp),
              seq.get(name, (None,))[0] == exp, str(seq.get(name)))
    check("stock_after_d3 ends stock-applied state",
          "applied=False" in seq.get("stock_after_d3", (0, ""))[1])
    check("transient_startlevel ends D3-applied state",
          "applied=True" in seq.get("transient_startlevel", (0, ""))[1])
    # live control harness must fail to find the decision
    rc, out_live = run_harness(args.live_dll)
    check("live harness control: no LifecycleDecision",
          "METHOD LifecycleDecision False" in out_live, out_live[-300:])

    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAIL: " + "; ".join(FAILS))
        return 1
    print("PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
