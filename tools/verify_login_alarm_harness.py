"""Harness: login-alarm math + data checks that need no Unity run.
Replicates the C# rules in pure Python against the D3 data on disk:
  H1  PulseTriangle: 2 s triangle 0 -> 1 -> 0, period 2 s, range [0,1].
  H2  Rotator split: 15 rotators in level1_objects.json; 14 indoor
      (Rotatinglight3, oid 458, x>=707.7) + 1 outdoor (Rotatinglight2,
      oid 448, x=580.5); the x<650 rule classifies exactly the outdoor one.
  H3  Console gate: PrimaryLoginSwitch is the ONLY console within 5 m
      of kPrimaryConsolePos (800.93, 23.33, 451.18); the other two are
      ~78 m away, so the gate admits only the Primary.
  H4  Siren audibility: every indoor rotator is within the D3 siren
      max_distance (150 m) of the login switch; nearest ~28.3 m,
      farthest ~101 m.
  H5  Sound files: siren + voiceover are 22050 Hz mono 16-bit PCM;
      siren 22145 frames (1.004 s, the D3 loop), voiceover 15.039 s.
Exit 0 iff every check passes.
"""
import json, math, os, sys, wave, hashlib

JSON = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser(
    "~/workspace/level1_objects.json")
SOUNDS = sys.argv[2] if len(sys.argv) > 2 else os.path.expanduser(
    "~/workspace/flight-video/login-alarm/staged_sounds")

PRIMARY = (800.93, 23.33, 451.18)
SWITCH = (800.9277, 23.329, 451.1752)  # PrimaryLoginSwitch position
OUTDOOR_MAX_X = 650.0
SIREN_MAX_DIST = 150.0

fails = []

def check(label, ok, detail=""):
    print(f"  [{'PASS' if ok else 'FAIL'}] {label}" + (f" -- {detail}" if detail else ""))
    if not ok:
        fails.append(label)

def dist(a, b):
    return math.sqrt(sum((x - y) ** 2 for x, y in zip(a, b)))

def pulse_triangle(t):
    ph = t % 2.0
    return ph if ph <= 1.0 else 2.0 - ph

print("== H1 pulse math (C# replica) ==")
samples = [(0.0, 0.0), (0.5, 0.5), (1.0, 1.0), (1.5, 0.5), (2.0, 0.0),
           (2.5, 0.5), (3.0, 1.0), (3.5, 0.5), (4.0, 0.0)]
for t, want in samples:
    got = pulse_triangle(t)
    check(f"PulseTriangle({t}) == {want}", abs(got - want) < 1e-9, f"got {got}")
# period + range over a fine sweep
vals = [pulse_triangle(t / 100.0) for t in range(0, 1000)]
check("pulse in [0,1] over 10 s", all(0.0 <= v <= 1.0 for v in vals))
check("pulse period 2 s", all(
    abs(pulse_triangle(t) - pulse_triangle(t + 2.0)) < 1e-9
    for t in [0.0, 0.13, 0.77, 1.41, 1.99]))
check("pulse rises 0->1 on [0,1]", all(
    pulse_triangle(a) <= pulse_triangle(b) + 1e-9
    for a, b in zip([i / 100.0 for i in range(100)],
                    [i / 100.0 for i in range(1, 101)])))
check("pulse falls 1->0 on [1,2]", all(
    pulse_triangle(a) >= pulse_triangle(b) - 1e-9
    for a, b in zip([1.0 + i / 100.0 for i in range(100)],
                    [1.0 + i / 100.0 for i in range(1, 101)])))

print("== H2/H3/H4 D3 data (level1_objects.json) ==")
objs = json.load(open(JSON))
rot = [o for o in objs if "Rotatinglight" in str(o.get("gname", ""))]
print(f"  rotators: {len(rot)}")
check("15 rotators", len(rot) == 15)
indoor = [o for o in rot if o["position"][0] >= OUTDOOR_MAX_X]
outdoor = [o for o in rot if o["position"][0] < OUTDOOR_MAX_X]
check("14 indoor (x>=650)", len(indoor) == 14, f"got {len(indoor)}")
check("1 outdoor (x<650)", len(outdoor) == 1, f"got {len(outdoor)}")
if outdoor:
    o = outdoor[0]
    check("outdoor is Rotatinglight2 / oid 448",
          o.get("gname") == "Rotatinglight2" and o.get("oid") == 448,
          f"{o.get('gname')} oid {o.get('oid')}")
    check("outdoor position (580.5058, 34.7574, 445.2091)",
          all(abs(a - b) < 0.001 for a, b in zip(
              o["position"], (580.5058, 34.7574, 445.2091))),
          str(o["position"]))
check("all indoor are Rotatinglight3 / oid 458",
      all(o.get("gname") == "Rotatinglight3" and o.get("oid") == 458
          for o in indoor))
check("indoor x range 707.68-802.65",
      abs(min(o["position"][0] for o in indoor) - 707.683) < 0.01
      and abs(max(o["position"][0] for o in indoor) - 802.6545) < 0.01)

consoles = [o for o in objs if o.get("gname") == "Consoleturnonswitch"]
print(f"  consoles: {len(consoles)}")
check("3 consoles", len(consoles) == 3)
primary = [o for o in consoles if o.get("name") == "PrimaryLoginSwitch"]
check("PrimaryLoginSwitch present", len(primary) == 1)
if primary:
    d = dist(primary[0]["position"], PRIMARY)
    check("Primary within 0.01 m of kPrimaryConsolePos", d < 0.01, f"{d:.4f} m")
others = [o for o in consoles if o.get("name") != "PrimaryLoginSwitch"]
dists = [dist(o["position"], PRIMARY) for o in others]
print(f"  other consoles {dists[0]:.1f} m, {dists[1]:.1f} m from Primary")
check("other consoles >= 77 m from Primary (5 m gate admits only it)",
      all(d >= 77.0 for d in dists))

sd = sorted(dist(o["position"], SWITCH) for o in indoor)
print(f"  indoor rotator distance from login switch: "
      f"nearest {sd[0]:.1f} m, farthest {sd[-1]:.1f} m")
check("nearest indoor rotator ~28.3 m", abs(sd[0] - 28.3) < 0.5, f"{sd[0]:.2f}")
check("farthest indoor rotator ~101 m", abs(sd[-1] - 101.0) < 0.5, f"{sd[-1]:.2f}")
check("all indoor rotators within siren 150 m",
      all(d < SIREN_MAX_DIST for d in sd))

print("== H5 sound files ==")
def wav_info(path):
    with wave.open(path, "rb") as w:
        return (w.getnchannels(), w.getframerate(), w.getsampwidth(),
                w.getnframes(), w.getnframes() / w.getframerate())

for fname, want_frames, want_secs in (
        ("ambsirenbredacrop.wav", 22145, 1.004),
        ("voxl01endlevel.wav", None, 15.039)):
    p = os.path.join(SOUNDS, fname)
    ok = os.path.exists(p)
    check(f"{fname} exists", ok)
    if not ok:
        continue
    ch, rate, width, frames, secs = wav_info(p)
    md5 = hashlib.md5(open(p, "rb").read()).hexdigest()
    print(f"  {fname}: ch={ch} rate={rate} width={width} "
          f"frames={frames} secs={secs:.3f} md5={md5}")
    check(f"{fname} mono 22050 Hz 16-bit", ch == 1 and rate == 22050 and width == 2)
    if want_frames is not None:
        check(f"{fname} {want_frames} frames (D3 loop)", frames == want_frames)
    check(f"{fname} {want_secs} s", abs(secs - want_secs) < 0.01, f"{secs:.3f}")

print(f"== HARNESS: {'PASS' if not fails else 'FAIL'} "
      f"({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
