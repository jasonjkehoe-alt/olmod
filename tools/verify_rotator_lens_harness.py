"""Harness: rotator-lens decision + wiring checks that need no Unity run.
  H1  LensShouldBeRed truth table (Python replica of the C# rule):
      indoor + login level + alarm off -> white (False);
      indoor + login level + alarm on  -> red (True);
      indoor + non-login level         -> red from t=0 (True either way);
      outdoor (any state)              -> white (False, untouched).
  H2  Source wiring in RotatingLights.cs (the VM copy, md5-verified
      identical to the worktree file at upload): kLensRed is pure red
      (1,0,0); the lens is driven in Update BEFORE the inactive
      early-return (so it goes white again when the alarm is off);
      the original emission is recorded per fixture and restored by
      SetLens; the switch uses renderer.materials (per-carrier clone),
      never sharedMaterials (which would retint all 15 fixtures).
  H3  The login-alarm harness still passes (pulse math, D3 rotator
      split, console gate, siren audibility, sound files) -- the alarm
      itself is untouched by the lens job.
Exit 0 iff every check passes. Runs on the VM.
"""
import os, subprocess, sys

SRC = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser(
    "~/workspace/flight-video/RotatingLights-lens.cs")
ALARM_HARNESS = sys.argv[2] if len(sys.argv) > 2 else os.path.expanduser(
    "~/workspace/flight-video/login-alarm-verify_login_alarm_harness.py")

fails = []

def check(label, ok, detail=""):
    print(f"  [{'PASS' if ok else 'FAIL'}] {label}" + (f" -- {detail}" if detail else ""))
    if not ok:
        fails.append(label)

def lens_should_be_red(is_outdoor, login_level, alarm_on):
    if is_outdoor:
        return False
    if not login_level:
        return True
    return alarm_on

print("== H1 lens decision truth table (C# replica) ==")
TABLE = [
    # (outdoor, login, alarm, want_red, why)
    (False, True, False, False, "L1 indoor, alarm off: white + still"),
    (False, True, True, True, "L1 indoor, alarm on: red + spinning"),
    (False, False, False, True, "other level indoor, alarm n/a: red from t=0"),
    (False, False, True, True, "other level indoor, alarm on: red"),
    (True, True, False, False, "outdoor, login level, alarm off: untouched white"),
    (True, True, True, False, "outdoor, login level, alarm on: untouched white"),
    (True, False, False, False, "outdoor, other level: untouched white"),
    (True, False, True, False, "outdoor, other level: untouched white"),
]
for o, l, a, want, why in TABLE:
    got = lens_should_be_red(o, l, a)
    check(f"LensShouldBeRed(outdoor={o}, login={l}, alarm={a}) == {want} [{why}]",
          got == want, f"got {got}")

print("== H2 source wiring ==")
src = open(SRC).read()
check("RotatingLights.cs exists", os.path.exists(SRC))
check("kLensRed is pure red (1,0,0)",
      "kLensRed = new Color(1.0f, 0.0f, 0.0f)" in src)
check("kLensRed matches the Spot color kLightColor (1,0,0)",
      "kLightColor = new Color(1.0f, 0.0f, 0.0f)" in src)
check("FindLensMaterial looks for a non-black _EmissionColor slot",
      'HasProperty("_EmissionColor")' in src
      and "if (e.r <= 0f && e.g <= 0f && e.b <= 0f)" in src)
check("original emission recorded per fixture",
      "m_lensOriginalEmission = e;" in src)
check("SetLens restores the recorded emission when white",
      'm_lensMaterial.SetColor("_EmissionColor", red ? kLensRed : m_lensOriginalEmission)' in src)
check("per-carrier clone: renderer.materials used",
      "Material[] mats = rend.materials;" in src)
check("sharedMaterials never used (no cross-fixture retint)",
      "sharedMaterials" not in src)
# Update() must drive the lens BEFORE the inactive early return.
upd = src[src.index("void Update()"):]
setlens_pos = upd.index("SetLens(WantLensRed());")
inactive_pos = upd.index("if (!IsActiveNow())")
check("Update drives the lens before the inactive early-return",
      setlens_pos < inactive_pos,
      f"SetLens@{setlens_pos} inactive-check@{inactive_pos}")
check("Start applies the lens state after FindLensMaterial",
      src.index("FindLensMaterial();") < src.index("SetLens(WantLensRed());"))
check("SetLens is a no-op on state change only (logs transitions)",
      'if (!m_lensFound || m_lensMaterial == null || m_lensRed == red)' in src
      and 'lens " + (red ? "RED" : "WHITE")' in src)
check("lens lookup is fail-open (own try/catch, never kills light/spin)",
      "FindLensMaterial failed:" in src)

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
