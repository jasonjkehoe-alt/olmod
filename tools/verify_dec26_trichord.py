#!/usr/bin/env python3
"""Dec 26 2026 trichord-only verifier (one script).

Independent expectations: stock Overload move magnitude
re-derived here from the decompile constants
(tc_falloff_start/anti_boost/falloff_spd, forward boost
1.05, boost slide 0.75, slide force 27, drag 2.5);
D3 stacking = axis-equal cruise unit 1.3125 x input
vector length (sqrt2 two-axis, sqrt3 three-axis),
boost slides full at anti-boost unit 1.25. ODE sim
(dv/dt = mag*27 - 2.5v, dt 1/60) proves terminal
speeds from the DLL magnitudes. Bad control: live
e6043655 must FAIL (no D3Trichord, capped ~14.3/17.3).
Also slices: music volume percent + LOS mask, outside-
world guard truth table, wake-heal log count (actual
line is 'placed bot wake heal', fired 9x).
ASCII only."""
import hashlib, math, os, re, shutil, subprocess, sys, tempfile
FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-66s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest().upper()
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
STAGED = r"D:\dec26-trichord-staged\GameMod.dll"
WT = r"D:\dec26-trichord-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
HARNESS_SRC = os.path.join(WT, r"tools\verify_dec26_trichord_harness.cs")
LOG = r"D:\OverloadLogArchive\logs\output_log_20261226_133537_47ca35ae.txt"

START = [1.05, 1.05, 1.1, 1.75]; ANTI = [1, 1.25, 1.16, 1]
SPD = [0.02, 0.01, 0.35, 0.5]
def stock_mag(x, y, z, boosting, bs=1.6, opt=1):
    if boosting:
        x *= 0.75; y *= 0.75; z = bs
    else:
        if z > 0: z *= 1.05
        if opt == 3 and x*x + y*y + z*z < 1.05**2:
            x *= 1.05; y *= 1.05
    mag = math.sqrt(x*x + y*y + z*z)
    start = bs if boosting else START[opt]
    if mag > start: mag = start + (mag - start) ** 0.86 * SPD[opt]
    if not boosting: mag *= ANTI[opt]
    return mag
def desired_mag(x, y, z, boosting, bs=1.6):
    x = max(-1, min(1, x)); y = max(-1, min(1, y)); z = max(-1, min(1, z))
    if boosting: return math.sqrt(bs*bs + 1.25**2 * (x*x + y*y))
    return 1.3125 * math.sqrt(x*x + y*y + z*z)
def vel(mag): return mag * 27.0 / 2.5
CASES = {
    "cruise1fwd": (0, 0, 1, False, 1.6, 1),
    "cruise1slide": (1, 0, 0, False, 1.6, 1),
    "cruise1rev": (0, 0, -1, False, 1.6, 1),
    "cruise2fwdslide": (1, 0, 1, False, 1.6, 1),
    "cruise2slides": (1, 1, 0, False, 1.6, 1),
    "cruise3": (1, 1, 1, False, 1.6, 1),
    "cruise3neg": (-1, -1, -1, False, 1.6, 1),
    "cruisePartial": (0.5, 0.5, 0.5, False, 1.6, 1),
    "cruiseNone": (0, 0, 0, False, 1.6, 1),
    "cruise1fwdTc3": (0, 0, 1, False, 1.6, 3),
    "cruise3Tc3": (1, 1, 1, False, 1.6, 3),
    "cruise3Tc2": (1, 1, 1, False, 1.6, 2),
    "boost1": (0, 0, 1, True, 1.6, 1),
    "boost2": (1, 0, 1, True, 1.6, 1),
    "boost3": (1, 1, 1, True, 1.6, 1),
    "boost3upg": (1, 1, 1, True, 1.75, 1),
}
def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="trichord_dll_")
    dst = os.path.join(d, "GameMod.dll"); shutil.copyfile(dll, dst)
    harm = os.path.join(os.path.dirname(LIVE), "0Harmony.dll")
    if os.path.exists(harm): shutil.copyfile(harm, os.path.join(d, "0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if n.endswith(".dll") and (n.startswith("UnityEngine")
                or n.startswith("Assembly-CSharp")
                or n in ("DotNetZip.dll", "Newtonsoft.Json.dll",
                         "Rewired_Core.dll")):
            shutil.copyfile(os.path.join(MANAGED, n), os.path.join(d, n))
    r = subprocess.run([exe, dst], capture_output=True, text=True,
                       errors="replace", timeout=300)
    return r.returncode, r.stdout + r.stderr
def parse_cases(out):
    cases = {}
    for line in out.splitlines():
        if line.startswith("CASE "):
            p = line.split()
            cases[p[1]] = dict(kv.split("=", 1) for kv in p[2:])
    return cases
def case_fails(out):
    cases = parse_cases(out); bad = []
    for label, (x, y, z, b, bs, opt) in CASES.items():
        if label not in cases:
            bad.append(label + " missing"); continue
        c = cases[label]
        want_stock = vel(stock_mag(x, y, z, b, bs, opt))
        want_des = vel(desired_mag(x, y, z, b, bs))
        for key, want in (("stockV", want_stock), ("desiredV", want_des)):
            got = float(c[key])
            if abs(got - want) > 0.02:
                bad.append("%s %s %.3f!=%.3f" % (label, key, got, want))
    return bad, cases
def ode_terminal(mag, seconds=12.0):
    v = 0.0; dt = 1.0 / 60.0
    for _ in range(int(seconds / dt)):
        v += (mag * 27.0 - 2.5 * v) * dt
    return v
def main():
    print("live  ", sha(LIVE)); print("staged", sha(STAGED), os.path.getsize(STAGED))
    check("live is e6043655 bad control", sha(LIVE).startswith("E6043655"))
    check("staged differs from live", sha(STAGED) != sha(LIVE))
    # Independent speed table (printed for the report).
    for label in ("cruise1fwd", "cruise2fwdslide", "cruise3",
                  "boost1", "boost2", "boost3"):
        x, y, z, b, bs, opt = CASES[label]
        print("  %-16s stock %5.2f m/s -> D3-stacked %5.2f m/s"
              % (label, vel(stock_mag(x, y, z, b, bs, opt)),
                 vel(desired_mag(x, y, z, b, bs))))
    duty = 0.44 * vel(desired_mag(1, 1, 1, True)) + \
        0.56 * vel(desired_mag(1, 1, 1, False))
    live_duty = 0.44 * vel(stock_mag(1, 1, 1, True)) + \
        0.56 * vel(stock_mag(1, 1, 1, False))
    print("  trichord boost duty: live %.2f -> staged %.2f m/s"
          % (live_duty, duty))
    print("  R2->R3 517.9 m at duty: live %.1f s -> staged %.1f s (+doors)"
          % (517.9 / live_duty, 517.9 / duty))
    check("1-axis cruise kept 14.2", abs(vel(desired_mag(0, 0, 1, False)) - 14.175) < 0.01)
    check("2-axis sqrt2 cruise", abs(vel(desired_mag(1, 0, 1, False))
          / vel(desired_mag(0, 0, 1, False)) - math.sqrt(2)) < 1e-9)
    check("3-axis sqrt3 cruise", abs(vel(desired_mag(1, 1, 1, False))
          / vel(desired_mag(0, 0, 1, False)) - math.sqrt(3)) < 1e-9)
    check("trichord duty ~25.1 (D3 24.0 at 12.0 cruise, kept 14.2)",
          abs(duty - 25.08) < 0.05, "%.2f" % duty)
    check("live trichord duty capped ~15.6", abs(live_duty - 15.62) < 0.05,
          "%.2f" % live_duty)
    exe = os.path.join(tempfile.mkdtemp(prefix="trichord_h_"), "harness.exe")
    r = subprocess.run([CSC, "/nologo", "/out:" + exe, HARNESS_SRC],
                       capture_output=True, text=True, errors="replace",
                       timeout=300)
    check("harness compiles", r.returncode == 0, (r.stdout + r.stderr)[-400:])
    rc, out = run_harness(exe, LIVE); print(out)
    bad, _ = case_fails(out)
    check("BAD CONTROL live e6043655 FAILS trichord assertions",
          len(bad) > 0, "%d fails e.g. %s" % (len(bad), bad[:3]))
    rc, out = run_harness(exe, STAGED); print(out)
    bad, cases = case_fails(out)
    check("staged axis combos 1/2/3 +/- boost, tc1/tc2/tc3, partial/reverse",
          rc == 0 and not bad, str(bad[:5]))
    if cases:
        s1 = float(cases["cruise1fwd"]["scale"])
        sb = float(cases["boost1"]["scale"])
        check("single-axis scale exactly 1 (cruise+boost untouched)",
              abs(s1 - 1) < 1e-6 and abs(sb - 1) < 1e-6,
              "cruise %.6f boost %.6f" % (s1, sb))
        # ODE speed proof from DLL magnitudes.
        for label in ("cruise1fwd", "cruise3", "boost3"):
            mag = float(cases[label]["desiredMag"])
            want = float(cases[label]["desiredV"])
            got = ode_terminal(mag)
            check("ODE terminal %s %.2f m/s" % (label, want),
                  abs(got - want) < 0.05, "sim %.3f" % got)
    # Music slice.
    vol = dict(re.findall(r"VOLUME pct=(\d+) v=([\d.]+)", out))
    check("music volume percent law 0/23/70/100",
          vol.get("0") == "0" and abs(float(vol.get("23", -1)) - 0.23) < 1e-6
          and abs(float(vol.get("70", -1)) - 0.7) < 1e-6
          and vol.get("100") == "1", str(vol))
    check("music LOS mask = stock 67256320", "LOSMASK 67256320" in out)
    music_src = open(os.path.join(WT, r"GameMod\D3Music.cs"),
                     errors="replace").read()
    check("music damage edge reads m_hitpoints, not m_armor",
          "m_hitpoints" in music_src and '"m_armor"' not in music_src)
    # Outside-world guard slice.
    check("guard intercepts only D3 + not-believed + seg -1",
          "GUARD d3=True believed=False seg=-1 intercept=True" in out
          and "GUARD d3=True believed=True seg=-1 intercept=False" in out
          and "GUARD d3=False believed=False seg=-1 intercept=False" in out
          and "seg=12 intercept=False" in out)
    # Gate / vanilla untouched (source-level; runtime gate is
    # the existing sidecar-pair consumer).
    for fn in ("D3Trichord.cs", "D3OutsideWorldGuard.cs"):
        src = open(os.path.join(WT, "GameMod", fn), errors="replace").read()
        check(fn + " gates on IsD3Level, no level-name gate",
              "D3UpgradeScreen.IsD3Level()" in src
              and "d3_sp_level" not in src)
    # Wake-heal slice: actual log line fired 9x.
    if os.path.exists(LOG):
        text = open(LOG, errors="replace").read()
        check("wake heal fired 9x ('placed bot wake heal')",
              text.count("placed bot wake heal") == 9,
              str(text.count("placed bot wake heal")))
        check("outside-world flood 40340 in source log",
              text.count("outside the world") == 40340,
              str(text.count("outside the world")))
        check("combat never entered in source log",
              text.count("COMBAT enter") == 0)
    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    return 1 if FAILS else 0
if __name__ == "__main__":
    sys.exit(main())
