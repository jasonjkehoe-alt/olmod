#!/usr/bin/env python3
"""Verifier: countermeasure DEFAULT bindings (Dec 22 2026,
Jason 20:40 CT: shouldn't hunt bindings for Gunboy/chaff).

Defaults: DROP = D-Pad Left tap + V, WHEEL = Back/View
hold + F7, applied only if unbound + conflict-free,
existing user bindings preserved, deliberate joystick
clear (-1,0,-1 sentinel) respected.

Checks:
1. Source: decision core, hooks (InitControl / pilot
   Select / controller connected), candidate order
   DROP-first, no hardcoded F7/F8 fallback in
   D3Countermeasures (F8 = stock QUICKSAVE), menu rows.
2. DLL strings in built DLL; BAD CONTROL base DLL
   (90ec296 evening bundle, unbound) must FAIL them.
3. Harness drives built DLL pure core (binding
   resolution sims); bad base DLL must FAIL harness.
4. Independent census sim: stock gamepad template
   buttons used in gameplay (from Assembly-CSharp
   SetGamepadDefaults IL) leave exactly D-Pad Left
   (22) + Back/View (14) free among standard pad
   buttons; stock keyboard defaults leave F7/V free
   and F8 taken by QUICKSAVE.

Usage:
  verify_countermeasure_default_bindings_2026_12_22.py
      [olmod_root] --dll PATH --bad-dll PATH
Exit 0 = all pass (bad control failing counts as pass).
ASCII only.
"""
import argparse
import pathlib
import subprocess
import sys
import tempfile

ap = argparse.ArgumentParser()
ap.add_argument("root", nargs="?", default=".")
ap.add_argument("--dll", default=None)
ap.add_argument("--bad-dll", default=None)
args = ap.parse_args()
root = pathlib.Path(args.root)
fails = []


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if not ok:
        fails.append(name)


def read(rel):
    p = root / rel
    return p.read_text(errors="replace") if p.exists() else ""


controls = read("GameMod/ControlsExt.cs")
cm = read("GameMod/D3Countermeasures.cs")
menus = read("GameMod/Menus.cs")

# ---- 1. Source ----
check("core: CountermeasureDefaultBindings present",
      "class CountermeasureDefaultBindings" in controls)
check("core: template constants Back=14 DPadLeft=22",
      "TemplateBackView = 14" in controls and
      "TemplateDPadLeft = 22" in controls)
check("core: DROP candidates DPadLeft then Back",
      "new int[] { TemplateDPadLeft," in controls)
check("core: WHEEL candidates Back then DPadLeft",
      "new int[] { TemplateBackView," in controls)
check("core: keyboard defaults F7 wheel / V drop",
      "KeyCode.F7" in controls and
      "KeyCode.V" in controls)
check("core: clear sentinel respected",
      "cleared-respected" in controls and
      "ClassifyJoySlot" in controls)
check("core: preserve valid binding",
      "preserved:" in controls)
check("core: conflict scans present",
      "JoyCandidateFree" in controls and
      "KeyboardCandidateFree" in controls)
check("core: menu actions excluded from joy scan",
      "a >= 45 && a <= 58" in controls)
check("hooks: InitControl postfix",
      "CountermeasureDefaults_InitControl" in controls)
check("hooks: PilotManager Select postfix",
      "CountermeasureDefaults_PilotSelect" in controls)
check("hooks: OnControllerConnected postfix",
      "CountermeasureDefaults_Connected" in controls)
check("input: no hardcoded F7/F8 fallback",
      "Input.GetKey(KeyCode.F7)" not in cm and
      "Input.GetKeyDown(KeyCode.F8)" not in cm)
check("input: poll IsPressed wheel / JustPressed drop",
      "Controls.IsPressed((CCInput)" in cm and
      "Controls.JustPressed((CCInput)" in cm)
check("menu: rows still in Additional Controls",
      menus.count('SelectAndDrawControlOption('
                  '"COUNTERMEASURE') == 2)

# ---- 4. Independent census sim (stock IL numbers) ----
# SetGamepadDefaults template buttons by action:
# ROLL_L90=7 ROLL_R90=4 SWITCH_W=5 SWITCH_M=8
# SLIDE_UP=10 SLIDE_DOWN=11 FIRE_M=12 FIRE_W=13
# BOOST=17 FLARE=18 HEADLIGHT=19 HOLOGUIDE=20 MAP=21
gameplay_used = {4, 5, 7, 8, 10, 11, 12, 13, 17, 18,
                 19, 20, 21}
# Standard pad template buttons that exist on an
# Xbox-style pad: A4 B5 X7 Y8 LB10 LT11 RB12 RT13
# Back14 Start15 LS17 RS18 DPad19-22. (6/9/16 are
# extra-row/center buttons absent on standard pads;
# 15 Start = PAUSE in menu defaults.)
standard = {4, 5, 7, 8, 10, 11, 12, 13, 14, 15, 17,
            18, 19, 20, 21, 22}
free = standard - gameplay_used - {15}
check("census: free gameplay pad buttons = {14,22}",
      free == {14, 22}, "free=%s" % sorted(free))
# SetKBMouseDefaults + ClearKBMouse KeyCodes (stock):
stock_kc = {276, 275, 273, 274, 113, 101, 119, 115,
            97, 100, 32, 304, 323, 324, 103, 116, 501,
            102, 327, 114, 104, 9, 122, 107, 110, 289,
            290, 98, 291, 286, 49, 50, 51, 52, 53, 54,
            55, 56, 13, 27, 127, 280, 500, 281, 278,
            279, 19}
check("census: F7(288) free stock kb", 288 not in stock_kc)
check("census: V(118) free stock kb", 118 not in stock_kc)
check("census: F8(289) = QUICKSAVE stock kb",
      289 in stock_kc)
# D3 hardcoded keys: F3 HUD, F4 GuideBot, F5 nav,
# F6 legs, F9 probe, Shift+1..8.
d3_hardcoded = {284, 285, 286, 287, 290}
check("census: F7/V free vs D3 hardcoded",
      288 not in d3_hardcoded and
      118 not in d3_hardcoded)

# ---- 2/3. DLL strings + harness, bad control ----
needles = [b"CountermeasureDefaultBindings",
           "default bindings entry=".encode("utf-16-le"),
           b"TemplateDPadLeft",
           "cleared-respected".encode("utf-16-le")]


def dll_strings(path):
    data = pathlib.Path(path).read_bytes()
    return [n in data for n in needles]


if not args.dll or not args.bad_dll:
    check("dll args given", False,
          "--dll and --bad-dll required")
else:
    got = dll_strings(args.dll)
    check("dll: default-bindings strings in built DLL",
          all(got), str(got))
    bad = dll_strings(args.bad_dll)
    check("BAD control: base DLL lacks strings",
          not any(bad), str(bad))

    csc = (r"C:\Windows\Microsoft.NET\Framework64"
           r"\v4.0.30319\csc.exe")
    src = root / "tools" / \
        "verify_countermeasure_default_bindings_harness.cs"
    with tempfile.TemporaryDirectory() as td:
        exe = pathlib.Path(td) / "harness.exe"
        r = subprocess.run(
            [csc, "/nologo", "/out:" + str(exe), str(src)],
            capture_output=True, text=True)
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[-400:])
        if r.returncode == 0:
            for path, label, want in (
                    (args.dll, "built", 0),
                    (args.bad_dll, "BAD base", 1)):
                stage = pathlib.Path(td) / \
                    label.replace(" ", "_")
                stage.mkdir()
                staged = stage / "GameMod.dll"
                staged.write_bytes(
                    pathlib.Path(path).read_bytes())
                harmony = pathlib.Path(
                    r"C:\Program Files (x86)\Steam"
                    r"\steamapps\common\Overload"
                    r"\olmod-0.5.14\0Harmony.dll")
                if harmony.exists():
                    (stage / "0Harmony.dll").write_bytes(
                        harmony.read_bytes())
                r = subprocess.run(
                    [str(exe), str(staged)],
                    capture_output=True, text=True)
                print(r.stdout[-2000:])
                check("harness %s DLL rc" % label,
                      (r.returncode == 0) == (want == 0),
                      "rc=%d" % r.returncode)

print("---")
print("FAILS: %d" % len(fails))
for f in fails:
    print("  FAIL " + f)
sys.exit(1 if fails else 0)
