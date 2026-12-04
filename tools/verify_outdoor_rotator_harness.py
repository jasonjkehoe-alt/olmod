"""Harness: outdoor-rotator decision + wiring checks that need no Unity run.
  H1  IsActiveNow truth table (Python replica of the C# rule) + the lens
      truth table (unchanged): outdoor is active in EVERY state (light
      on, spinning from t=0); indoor on a non-login level is on from
      t=0; indoor on the login level is on only after the alarm (the
      control that the gating survives). Lens: outdoor always white.
  H2  Source wiring in RotatingLights.cs (the VM copy, md5-verified
      identical to the worktree file at upload): kOutdoorColor is pure
      white (1,1,1); kLightColor still pure red (1,0,0); Start sets the
      Spot color from kOutdoorColor for outdoor fixtures; Update rotates
      after the IsActiveNow early-return (so active fixtures spin every
      frame); the outdoor intensity is steady (not pulsed); the outdoor
      lens stays white (LensShouldBeRed returns False for outdoor).
  H3  The login-alarm harness still passes (pulse math, D3 rotator
      split, console gate, siren audibility, sound files) -- the alarm
      itself is untouched by the outdoor job.
Exit 0 iff every check passes. Runs on the VM.
"""
import os, subprocess, sys

SRC = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser(
    "~/workspace/flight-video/RotatingLights-outdoor.cs")
ALARM_HARNESS = sys.argv[2] if len(sys.argv) > 2 else os.path.expanduser(
    "~/workspace/flight-video/login-alarm-verify_login_alarm_harness.py")

fails = []

def check(label, ok, detail=""):
    print(f"  [{'PASS' if ok else 'FAIL'}] {label}" + (f" -- {detail}" if detail else ""))
    if not ok:
        fails.append(label)

def is_active_now(is_outdoor, login_level, alarm_on):
    if is_outdoor:
        return True
    if not login_level:
        return True
    return alarm_on

def lens_should_be_red(is_outdoor, login_level, alarm_on):
    if is_outdoor:
        return False
    if not login_level:
        return True
    return alarm_on

print("== H1 active + lens decision truth tables (C# replica) ==")
TABLE = [
    # (outdoor, login, alarm, want_active, want_red, why)
    (False, True, False, False, False, "L1 indoor, alarm off: dark + still, white lens"),
    (False, True, True, True, True, "L1 indoor, alarm on: on + spinning, red lens"),
    (False, False, False, True, True, "other level indoor: on from t=0, red lens"),
    (False, False, True, True, True, "other level indoor, alarm on: on, red lens"),
    (True, True, False, True, False, "outdoor, login level, alarm off: on + spinning, white lens"),
    (True, True, True, True, False, "outdoor, login level, alarm on: on + spinning, white lens"),
    (True, False, False, True, False, "outdoor, other level: on + spinning, white lens"),
    (True, False, True, True, False, "outdoor, other level: on + spinning, white lens"),
]
for o, l, a, want_active, want_red, why in TABLE:
    got_active = is_active_now(o, l, a)
    got_red = lens_should_be_red(o, l, a)
    check(f"IsActiveNow(outdoor={o}, login={l}, alarm={a}) == {want_active} [{why}]",
          got_active == want_active, f"got {got_active}")
    check(f"LensShouldBeRed(outdoor={o}, login={l}, alarm={a}) == {want_red} [{why}]",
          got_red == want_red, f"got {got_red}")

print("== H2 source wiring ==")
src = open(SRC).read()
check("RotatingLights.cs exists", os.path.exists(SRC))
check("kOutdoorColor is pure white (1,1,1)",
      "kOutdoorColor = new Color(1.0f, 1.0f, 1.0f)" in src)
check("kLightColor still pure red (1,0,0)",
      "kLightColor = new Color(1.0f, 0.0f, 0.0f)" in src)
check("kLensRed still pure red (1,0,0)",
      "kLensRed = new Color(1.0f, 0.0f, 0.0f)" in src)
check("no orange-red outdoor color left in the file",
      "new Color(1.0f, 0.2f, 0.0f)" not in src)
check("Start sets the Spot color from kOutdoorColor for outdoor",
      "light.color = IsOutdoor ? kOutdoorColor : kLightColor;" in src)
check("outdoor classification is the x<650 rule (oid 448 at x=580.5)",
      "kOutdoorMaxX = 650.0f" in src and "return pos.x < kOutdoorMaxX;" in src)
# Update() must rotate after the IsActiveNow early-return, and the
# outdoor intensity must be steady (not pulsed).
upd = src[src.index("void Update()"):]
rot_pos = upd.index("transform.Rotate(Vector3.up * kDegreesPerSecond * Time.deltaTime);")
inactive_pos = upd.index("if (!IsActiveNow())")
check("Update rotates after the inactive early-return (active fixtures spin every frame)",
      inactive_pos < rot_pos,
      f"inactive-check@{inactive_pos} rotate@{rot_pos}")
check("outdoor intensity is steady, indoor pulses (OLF_DIRECTIONAL vs OLF_PULSE)",
      "m_light.intensity = IsOutdoor" in upd
      and "? kLightIntensity" in upd
      and "kLightIntensity * LoginAlarmState.PulseTriangle(m_time)" in upd)
lsr = src[src.index("internal static bool LensShouldBeRed"):]
lsr = lsr[:lsr.index("private bool WantLensRed()")]
check("LensShouldBeRed still returns False for outdoor (lens untouched, white)",
      "if (isOutdoor)" in lsr and lsr.index("if (isOutdoor)") < lsr.index("return false;"),
      "outdoor branch must return false first")
check("spin rate still 120 deg/s",
      "kDegreesPerSecond = 120f" in src)
check("outdoor light range still 70 m, spot 60 deg, intensity 2.0",
      "kLightRange = 70.0f" in src and "kLightSpotAngle = 60.0f" in src
      and "kLightIntensity = 2.0f" in src)
check("siren still indoor-only (outdoor never gets a siren)",
      "if (!IsOutdoor && LoginAlarmState.AlarmOn && !m_sirenStarted)" in src)

print("== H3 login-alarm harness still passes ==")
r = subprocess.run([sys.executable, ALARM_HARNESS],
                   capture_output=True, text=True, timeout=300)
print("  alarm harness tail:")
for line in (r.stdout.strip().splitlines() or ["<no output>"])[-3:]:
    print("    " + line)
if r.stderr.strip():
    print("  alarm harness stderr: " + r.stderr.strip()[:300])
check("login-alarm harness exit 0", r.returncode == 0, f"rc={r.returncode}")

print(f"== HARNESS: {'PASS' if not fails else 'FAIL'} "
      f"({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
