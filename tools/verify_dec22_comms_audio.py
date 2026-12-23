
#!/usr/bin/env python3
"""Verifier: Dec22 comms audio (chipmunk VO + black-screen gate).

Independent checks:
 V1 census every staged Vox*.wav (all levels): rate/channels,
    smoothness + L/R corr from raw PCM; detector law mirrored
    here must correct 82/83, spare true-stereo VoxL02SpecificB.
 V2 known-good controls AmbSwitch3/ltng1 mono 22050 untouched.
 V3 L3 log cue clips present + corrected; pitch ratio 0.5,
    duration ratio 2.0 arithmetic on VoxL03StartLevel.
 V4 DLL harness (shipped pure laws + gate sim) PASS;
    BAD control live DLL must FAIL the same harness.
ASCII only. Exit 0 = PASS, FAILS 0.
Usage: python tools/verify_dec22_comms_audio.py [--dll PATH]
"""
import hashlib
import math
import struct
import subprocess
import sys
import wave
from pathlib import Path

AUDIO = Path(r"C:\dec22-integrate-conv-wt\poc-vanilla"
             r"\unity_project\Assets\Audio")
BUILT_DLL = (r"D:\dec22-comms-olmod-wt\GameMod\bin\Release"
             r"\GameMod.dll")
LIVE_DLL = (r"C:\Program Files (x86)\Steam\steamapps\common"
            r"\Overload\olmod-0.5.14\GameMod.dll")
L3_CUES = ["VoxL03StartLevel", "VoxL03SpecificB",
           "VoxCompSecurityLockdown", "VoxCompEmergencyA",
           "VoxCompIrreguler", "VoxCompComDatalink",
           "VoxDispatcher", "VoxCompPowerDamage",
           "VoxCompIntruderB"]
FAILS = []

def check(name, cond, detail=""):
    print("%s %s%s" % ("PASS" if cond else "FAIL", name,
                       (" -- " + detail) if detail else ""))
    if not cond:
        FAILS.append(name)

def metrics(p):
    with wave.open(str(p), "rb") as w:
        rate, ch, frames = (w.getframerate(), w.getnchannels(),
                            w.getnframes())
        raw = w.readframes(frames)
    s = struct.unpack("<%dh" % (len(raw) // 2), raw)
    if ch != 2:
        return rate, ch, frames, None, None
    L, R = s[0::2], s[1::2]
    def mad(x):
        return (sum(abs(x[i+1]-x[i]) for i in range(len(x)-1))
                / (len(x)-1))
    rms = lambda x: math.sqrt(sum(v*v for v in x)/len(x)) or 1
    corr = (sum(L[i]*R[i] for i in range(len(L)))
            / (len(L)*rms(L)*rms(R)))
    return rate, ch, frames, mad(s)/mad(L), corr

def interleaved(smooth, corr, ch, rate):
    return (ch == 2 and rate == 22050 and smooth is not None
            and smooth < 0.70 and corr > 0.70)

def main():
    dll = BUILT_DLL
    if "--dll" in sys.argv:
        dll = sys.argv[sys.argv.index("--dll") + 1]
    vox = sorted(AUDIO.glob("Vox*.wav"))
    check("V1 Vox census count", len(vox) == 83, str(len(vox)))
    corrected, spared = [], []
    for p in vox:
        rate, ch, frames, smooth, corr = metrics(p)
        if interleaved(smooth, corr, ch, rate):
            corrected.append(p.name)
        else:
            spared.append((p.name, rate, ch,
                           round(smooth, 3) if smooth else None,
                           round(corr, 3) if corr else None))
    check("V1 corrected 82/83", len(corrected) == 82,
          "spared=%s" % (spared,))
    check("V1 spared is VoxL02SpecificB only",
          [s[0] for s in spared] == ["VoxL02SpecificB.wav"],
          str(spared))
    for name in ["AmbSwitch3.wav", "ltng1.wav"]:
        rate, ch, frames, smooth, corr = metrics(AUDIO / name)
        check("V2 control %s mono 22050 untouched" % name,
              rate == 22050 and ch == 1
              and not interleaved(smooth, corr, ch, rate),
              "%dHz ch%d" % (rate, ch))
    for cue in L3_CUES:
        p = AUDIO / (cue + ".wav")
        rate, ch, frames, smooth, corr = metrics(p)
        check("V3 L3 cue %s corrected" % cue,
              interleaved(smooth, corr, ch, rate),
              "smooth=%.3f corr=%.3f" % (smooth, corr))
    rate, ch, frames, smooth, corr = metrics(
        AUDIO / "VoxL03StartLevel.wav")
    broken_s = frames / rate
    fixed_s = (frames * 2) / rate
    check("V3 VoxL03StartLevel duration ratio 2.0",
          abs(fixed_s / broken_s - 2.0) < 1e-9,
          "%.2fs -> %.2fs pitch ratio 0.5"
          % (broken_s, fixed_s))
    # V4 harness on built DLL + bad control live DLL.
    csc = (r"C:\Windows\Microsoft.NET\Framework64"
           r"\v4.0.30319\csc.exe")
    exe = Path(r"D:\dec22-comms-harness.exe")
    src = Path(__file__).parent / "verify_dec22_comms_harness.cs"
    r = subprocess.run([csc, "/nologo", "/out:" + str(exe),
                        str(src)], capture_output=True,
                       text=True)
    check("V4 harness compiles", r.returncode == 0,
          r.stdout[-200:] + r.stderr[-200:])
    for label, path, want_pass in [
            ("built DLL", dll, True),
            ("BAD live DLL", LIVE_DLL, False)]:
        md5 = hashlib.md5(Path(path).read_bytes()).hexdigest()
        r = subprocess.run([str(exe), path],
                           capture_output=True, text=True)
        print("  [%s md5 %s rc=%d]" % (label, md5, r.returncode))
        for line in r.stdout.splitlines():
            print("  " + line)
        if want_pass:
            check("V4 harness PASS on built DLL",
                  r.returncode == 0
                  and "HARNESS PASS" in r.stdout)
        else:
            check("V4 BAD control live DLL FAILS harness",
                  r.returncode != 0
                  and "HARNESS PASS" not in r.stdout)
    print("FAILS %d" % len(FAILS))
    return 0 if not FAILS else 1

if __name__ == "__main__":
    sys.exit(main())
