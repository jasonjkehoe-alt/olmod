#!/usr/bin/env python3
"""Dec 26 2026 engine-fix slice4 verifier:
bot constant turn rate + audio linear falloff.

Independent oracles, not the fix's own assumptions:
 * D3 source: AImain.cpp AITurnTowardsDir (constant
   rate, 1/5 deg deadband, walker rotspeed exempt),
   difficulty.cpp Diff_ai_rotspeed, sndlib
   sdlsound.cpp linear gain to zero at max.
 * Stock arithmetic re-derived: proportional step
   min(angle*0.01,0.3)*aim_str*120 deg/s delivered;
   Unity log gain min/dist.
 * Live sidecar census L1-L15: 69 types, 61 mobile
   median 90.6 deg/s, 8 turret zero; sound pages
   median min 2.0 / max 51.2 m.
 * Harness drives pure turn/audio decisions +
   delivered sims in staged DLL; bad controls
   slice3 9DF831ED and live 2E7239C8 must FAIL.
 * Ancestry df24824 (slice3) + prior slices;
   diff allowlist.
ASCII only. Read-only except tempfile harness copies.
"""
import hashlib, json, math, os, shutil, statistics
import subprocess, sys, tempfile
FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-68s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest().upper()
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SLICE3 = r"D:\dec26-enginefix3-staged\GameMod.dll"
STAGED = r"D:\dec26-enginefix4-staged\GameMod.dll"
WT = r"D:\dec26-enginefix4-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
D3SRC = r"D:\temp\Descent3-src"

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="slice4_dll_")
    try:
        dst = os.path.join(d, "GameMod.dll")
        shutil.copyfile(dll, dst)
        harm = os.path.join(os.path.dirname(LIVE), "0Harmony.dll")
        if os.path.exists(harm):
            shutil.copyfile(harm, os.path.join(d, "0Harmony.dll"))
        for n in os.listdir(MANAGED):
            if n.endswith(".dll") and (n.startswith("UnityEngine")
                    or n.startswith("Assembly-CSharp")
                    or n in ("DotNetZip.dll", "Newtonsoft.Json.dll",
                             "Rewired_Core.dll")):
                shutil.copyfile(os.path.join(MANAGED, n),
                                os.path.join(d, n))
        r = subprocess.run([exe, dst], capture_output=True,
                           text=True, errors="replace",
                           timeout=300)
        return r.returncode, r.stdout + r.stderr
    finally:
        shutil.rmtree(d, ignore_errors=True)

ROTSPEED = [0.70, 0.80, 1.00, 1.10, 1.20]
def d3_rate(raw, movement, diff):
    if raw <= 0: return 0.0
    deg = raw / 65536.0 * 360.0
    if movement == 3: return deg
    return deg * ROTSPEED[min(max(diff, 0), 4)]
def linear_gain(dist, mn, mx):
    if dist <= mn: return 1.0
    if dist >= mx: return 0.0
    return 1.0 - (dist - mn) / (mx - mn)
def log_gain(dist, mn, mx):
    if dist <= mn: return 1.0
    if dist >= mx: return 0.0
    return mn / dist
def stock_vel(angle, aim=3.0):
    return min(angle * 0.01, 0.3) * aim * 120.0

def parse_lines(out, tag):
    rows = []
    for line in out.splitlines():
        if line.startswith(tag + " "):
            rows.append(dict(p.split("=", 1)
                             for p in line.split()[1:]
                             if "=" in p))
    return rows
def fnum(v):
    try: return float(v)
    except (TypeError, ValueError): return float("nan")

def harness_fails(out):
    bad = []
    if "MISSING" in out:
        bad.append("missing turn/audio consumer")
    for row in parse_lines(out, "RATE"):
        raw = fnum(row["raw"])
        for d in range(6):
            want = d3_rate(raw, 1, d)
            if abs(fnum(row["d%d" % d]) - want) > 0.01:
                bad.append("rate %s d%d" % (row, d))
    w = parse_lines(out, "WALKER")
    if not w or abs(fnum(w[0]["d0"]) - d3_rate(14000, 3, 0)) > 0.01 \
            or abs(fnum(w[0]["d4"]) - d3_rate(14000, 3, 4)) > 0.01 \
            or abs(fnum(w[0]["flyerD0"]) - d3_rate(14000, 1, 0)) > 0.01:
        bad.append("walker %s" % w)
    sims = {r["name"]: r for r in parse_lines(out, "SIM")}
    t = sims.get("turn90")
    rate = d3_rate(16500, 1, 2)
    if not t or abs(fnum(t["rate"]) - rate) > 0.01 \
            or abs(fnum(t["minVel"]) - rate) > 0.5 \
            or abs(fnum(t["maxVel"]) - rate) > 0.5 \
            or abs(fnum(t["lag"]) - 89.0 / rate) > 0.01 \
            or fnum(t["angleLeft"]) > 1.0:
        bad.append("turn90 sim %s" % t)
    s = sims.get("stock90")
    # stock settle 90->1 deg must be much slower than
    # constant-rate (proportional crawl oracle).
    if not s or not (fnum(s["time"]) > 89.0 / rate + 0.3):
        bad.append("stock90 sim %s" % s)
    st = parse_lines(out, "STEP")
    if not st or fnum(st[0]["inDeadband"]) != 0 \
            or fnum(st[0]["bigDeadband"]) != 0 \
            or abs(fnum(st[0]["snap"]) - 1.2) > 0.001 \
            or abs(fnum(st[0]["stock10"]) * 60 - stock_vel(10)) > 0.5 \
            or abs(fnum(st[0]["stock90"]) * 60 - stock_vel(90)) > 0.5:
        bad.append("step %s" % st)
    dr = parse_lines(out, "DRIVE")
    if not dr or dr[0].get("d3") != "True" \
            or dr[0].get("turret") != "False" \
            or dr[0].get("guide") != "False" \
            or dr[0].get("vanilla") != "False" \
            or dr[0].get("unlatched") != "False":
        bad.append("drive %s" % dr)
    gains = parse_lines(out, "GAIN")
    if len(gains) < 40:
        bad.append("gain rows %d" % len(gains))
    for row in gains:
        mn, mx, dist = fnum(row["min"]), fnum(row["max"]), fnum(row["dist"])
        if abs(fnum(row["linear"]) - linear_gain(dist, mn, mx)) > 0.001 \
                or abs(fnum(row["log"]) - log_gain(dist, mn, mx)) > 0.001:
            bad.append("gain %s" % row)
            break
    am = parse_lines(out, "AUDIOMISC")
    if not am or abs(fnum(am[0]["minExact"]) - 0.4) > 0.001 \
            or am[0].get("swapPos") != "True" \
            or am[0].get("swap2d") != "False" \
            or am[0].get("swapNoPage") != "False":
        bad.append("audiomisc %s" % am)
    pr = parse_lines(out, "PRIOR")
    if not pr or pr[0].get("econ") != "True" \
            or abs(fnum(pr[0]["spread"]) - 13.82) > 0.05:
        bad.append("prior slices %s" % pr)
    return bad

def read_wt(rel):
    with open(os.path.join(WT, rel), errors="ignore") as f:
        return f.read()
def read_src(rel):
    with open(os.path.join(D3SRC, rel), errors="ignore") as f:
        return f.read()

def main():
    print("live  ", sha(LIVE))
    print("slice3", sha(SLICE3))
    print("staged", sha(STAGED), os.path.getsize(STAGED))
    check("live is 2E7239C8 unchanged",
          sha(LIVE).startswith("2E7239C8"))
    check("slice3 control is 9DF831ED",
          sha(SLICE3).startswith("9DF831ED"))
    check("staged differs from live + slice3",
          sha(STAGED) not in (sha(LIVE), sha(SLICE3)))

    # Ancestry + diff allowlist vs df24824.
    for anc in ["df24824", "5cfb762", "6146948"]:
        r = subprocess.run(
            ["git", "-C", WT, "merge-base", "--is-ancestor",
             anc, "HEAD"], capture_output=True, text=True)
        check("ancestry %s preserved" % anc, r.returncode == 0)
    r = subprocess.run(
        ["git", "-C", WT, "diff", "--name-only", "df24824"],
        capture_output=True, text=True)
    changed = set(x.strip() for x in r.stdout.splitlines() if x.strip())
    r2 = subprocess.run(
        ["git", "-C", WT, "status", "--porcelain"],
        capture_output=True, text=True)
    for line in r2.stdout.splitlines():
        if line.startswith("?? "):
            changed.add(line[3:].strip())
    allowed = {
        "GameMod/D3BotTurn.cs", "GameMod/D3AudioFalloff.cs",
        "GameMod/D3Sidecar.cs", "GameMod/RobotAi.cs",
        "GameMod/D3Difficulty.cs", "GameMod/DoorBotSounds.cs",
        "GameMod/ScriptSounds.cs", "GameMod/D3DeathExplosion.cs",
        "GameMod/LoginAlarm.cs", "GameMod/SurfaceWalker.cs",
        "GameMod/GameMod.csproj",
        "tools/build-dec26-enginefix-slice4.bat",
        "tools/verify_dec26_enginefix_slice4.py",
        "tools/verify_dec26_enginefix_slice4_harness.cs",
        "docs/reports/dec26-enginefix-slice4-turn-audio.md",
    }
    check("diff vs df24824 is slice4 files only",
          changed <= allowed, "extra=%s" % sorted(changed - allowed))

    # D3 source oracles.
    aimain = read_src(r"Descent3\AImain.cpp")
    difficulty = read_src(r"Descent3\difficulty.cpp")
    sdlsound = read_src(r"sndlib\sdlsound.cpp")
    for token, text, name in [
            ("max_angle = turn_rate * Frametime", aimain, "constant rate"),
            ("ONE_DEGREE_ARC_COS", aimain, "1deg deadband"),
            ("FIVE_DEGREE_ARC_COS", aimain, "5deg deadband"),
            ("obj->size > 32.0f", aimain, "big size gate"),
            ("MT_WALKING) ? 1.0f : Diff_ai_rotspeed", aimain, "walker exempt"),
            ("Diff_ai_rotspeed[5] = {0.70f, 0.80f, 1.00f, 1.10f, 1.20f}",
             difficulty, "rotspeed table"),
            ("1.0f - ((dist - Sounds[sound_index].min_distance)",
             sdlsound, "linear gain"),
            ("dist >= Sounds[sound_index].max_distance",
             sdlsound, "zero at max")]:
        check("D3 source: " + name, token in text)

    # Sidecar census.
    types = {}
    pages = []
    def walk(o):
        if isinstance(o, dict):
            if "min_dist_m" in o and "max_dist_m" in o:
                pages.append(o)
            for v in o.values(): walk(v)
        elif isinstance(o, list):
            for v in o: walk(v)
    for lvl in range(1, 16):
        with open(os.path.join(
                DLC, "d3_sp_level%02d-sidecar.json" % lvl)) as f:
            d = json.load(f)
        walk(d)
        for rec in d.get("robots", []):
            raw = (rec.get("ai") or {}).get("raw") or {}
            g = rec.get("gname")
            if g not in types:
                types[g] = raw
    rates = sorted(d3_rate(t["max_turn_rate"], t.get("movement_type"), 2)
                   for t in types.values()
                   if t.get("max_turn_rate"))
    zeros = [g for g, t in types.items()
             if not t.get("max_turn_rate")]
    check("census 69 types all carry max_turn_rate",
          len(types) == 69 and
          all("max_turn_rate" in t for t in types.values()),
          "types=%d" % len(types))
    check("census 61 mobile median 90.6 range 4.4-197.8",
          len(rates) == 61 and abs(statistics.median(rates) - 90.6) < 0.1
          and abs(rates[0] - 4.4) < 0.1 and abs(rates[-1] - 197.8) < 0.1,
          "n=%d med=%.1f" % (len(rates), statistics.median(rates)))
    check("census 8 turret types rate 0", len(zeros) == 8,
          ",".join(sorted(zeros)))
    mins = [p["min_dist_m"] for p in pages]
    maxs = [p["max_dist_m"] for p in pages]
    check("sound pages median min 2.0 max 51.2",
          abs(statistics.median(mins) - 2.0) < 0.01
          and abs(statistics.median(maxs) - 51.2) < 0.01,
          "pages=%d" % len(pages))

    # Delivered tables (printed + gated).
    print("  delivered turn deg/s (squid/median/stinger/boss)")
    for d in range(6):
        print("    diff%d %.1f %.1f %.1f %.1f" % (
            d, d3_rate(13000, 1, d), d3_rate(16500, 1, d),
            d3_rate(18000, 1, d), d3_rate(36000, 1, d)))
    print("  aim lag 90deg median: D3 %.2fs Hotshot, "
          "stock settle >%.2fs (sim)" % (89.0 / rates[len(rates)//2],
                                         89.0 / rates[len(rates)//2] + 0.3))
    print("  delivered gain min2/max51.2 dist:linear(log)")
    for dist in [2, 5, 10, 25, 40, 51.2]:
        print("    %5.1fm %.2f (%.2f) ratio %s" % (
            dist, linear_gain(dist, 2, 51.2),
            log_gain(dist, 2, 51.2),
            ("%.1fx" % (linear_gain(dist, 2, 51.2) /
                        log_gain(dist, 2, 51.2)))
            if log_gain(dist, 2, 51.2) > 0 else "inf"))
    check("gain 10m linear 0.84 vs log 0.20",
          abs(linear_gain(10, 2, 51.2) - 0.84) < 0.01
          and abs(log_gain(10, 2, 51.2) - 0.20) < 0.01)
    check("gain zero at/beyond max, full inside min",
          linear_gain(51.2, 2, 51.2) == 0
          and linear_gain(100, 2, 51.2) == 0
          and linear_gain(1, 2, 51.2) == 1)

    # Source wiring checks.
    turn_src = read_wt(r"GameMod\D3BotTurn.cs")
    audio_src = read_wt(r"GameMod\D3AudioFalloff.cs")
    sidecar = read_wt(r"GameMod\D3Sidecar.cs")
    check("sidecar parses raw max_turn_rate",
          '"max_turn_rate", 0f, 131072f' in sidecar)
    for name in ["AimTowardsTarget", "AimTowardsPoint",
                 "AimTowardsPointWithUpVector"]:
        check("turn patch covers " + name,
              ('"%s"' % name) in turn_src)
    check("turn keeps stock lead + wind tunnel open",
          "MaybeLeadTarget" in turn_src
          and "inWindTunnel" in turn_src)
    check("audio Configure sets Linear",
          "AudioRolloffMode.Linear" in audio_src)
    for rel in [r"GameMod\DoorBotSounds.cs",
                r"GameMod\ScriptSounds.cs",
                r"GameMod\D3DeathExplosion.cs",
                r"GameMod\LoginAlarm.cs"]:
        check(rel + " uses D3AudioFalloff.Configure",
              "D3AudioFalloff.Configure" in read_wt(rel))
    # No own-source Logarithmic left in swapped files;
    # music/voice 2D controls untouched.
    for rel in [r"GameMod\DoorBotSounds.cs",
                r"GameMod\ScriptSounds.cs",
                r"GameMod\D3DeathExplosion.cs",
                r"GameMod\LoginAlarm.cs"]:
        check(rel + " no Logarithmic left",
              "Logarithmic" not in read_wt(rel)
              or "was Unity logarithmic" in read_wt(rel)
              or "was Unity\n" in read_wt(rel))
    music = read_wt(r"GameMod\D3Music.cs")
    check("music control 2D untouched",
          "spatialBlend = 0f" in music
          and "D3AudioFalloff" not in music)
    walker = read_wt(r"GameMod\SurfaceWalker.cs")
    check("walker turn rate from D3 data, 240 fallback only",
          "m_turnRateDegPerSec * dt" in walker
          and "240f * dt" not in walker)

    # Harness: staged must pass, bad controls must fail.
    tmp = tempfile.mkdtemp(prefix="slice4_harness_")
    try:
        exe = os.path.join(tmp, "harness.exe")
        src = os.path.join(
            WT, r"tools\verify_dec26_enginefix_slice4_harness.cs")
        r = subprocess.run([CSC, "/nologo", "/out:" + exe, src],
                           capture_output=True, text=True)
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[:200])
        for label, dll in [("staged", STAGED),
                           ("slice3", SLICE3),
                           ("live", LIVE)]:
            rc, out = run_harness(exe, dll)
            bad = harness_fails(out)
            print("  harness %s rc=%d fails=%d %s" %
                  (label, rc, len(bad), bad[:4]))
            if label == "staged":
                check("harness staged passes", not bad,
                      "; ".join(bad[:4]))
            else:
                check("bad control %s fails" % label,
                      len(bad) >= 3, "fails=%d" % len(bad))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED:", FAILS)
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
