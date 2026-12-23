#!/usr/bin/env python3
"""Verifier: countermeasure DEFAULT bindings, KEYBOARD
ONLY (Dec 22 2026: Jason 20:40 CT shouldn't hunt
bindings; 21:45 CT "key shortcuts should be keyboard
only").

Defaults: DROP = V tap, WHEEL = F7 hold, applied only
if unbound + conflict-free, existing user bindings
preserved. NO controller default is applied (the
20:40 D-Pad Left / Back/View defaults were removed
before that build ever deployed). F8 stays stock
QUICKSAVE; no hardcoded F7/F8 fallback.

Checks:
1. Source: keyboard core present; controller-default
   machinery ABSENT (template constants, joy decision
   core, SetButton, controller-connected hook);
   hooks InitControl / pilot Select; menu rows.
2. DLL strings in built DLL (keyboard-only present,
   controller symbols absent); BAD CONTROL DLL must
   FAIL: either the pre-removal staged bundle DLL
   (controller defaults present) or the evening DLL
   (no default-bindings core at all).
3. Harness drives built DLL pure core (keyboard
   resolution sims + joy-absence); bad DLL must FAIL.
4. Independent census sim: stock keyboard defaults
   leave F7/V free and F8 taken by QUICKSAVE.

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
check("core: keyboard defaults F7 wheel / V drop",
      "KeyCode.F7" in controls and
      "KeyCode.V" in controls)
check("core: keyboard-only log marker",
      '" keyboard-only"' in controls)
for sym in ("TemplateBackView", "TemplateDPadLeft",
            "ApplyJoyDefault", "DecideJoyTemplate",
            "JoyCandidateFree", "ClassifyJoySlot",
            "SetButton", "CountermeasureDefaults_Connected",
            "OnControllerConnected"):
    check("core: controller default absent: " + sym,
          sym not in controls)
check("core: preserve valid binding",
      "preserved:" in controls)
check("core: keyboard conflict scan present",
      "KeyboardCandidateFree" in controls and
      "DecideKeyboard" in controls)
check("hooks: InitControl postfix",
      "CountermeasureDefaults_InitControl" in controls)
check("hooks: PilotManager Select postfix",
      "CountermeasureDefaults_PilotSelect" in controls)
check("input: no hardcoded F7/F8 fallback",
      "Input.GetKey(KeyCode.F7)" not in cm and
      "Input.GetKeyDown(KeyCode.F8)" not in cm)
check("input: poll IsPressed wheel / JustPressed drop",
      "Controls.IsPressed((CCInput)" in cm and
      "Controls.JustPressed((CCInput)" in cm)
check("comments: keyboard-only in cm + menus",
      "keyboard F7 hold only" in cm and
      "KEYBOARD ONLY" in menus)
check("menu: rows still in Additional Controls",
      menus.count('SelectAndDrawControlOption('
                  '"COUNTERMEASURE') == 2)

# ---- 4. Independent census sim (stock IL numbers) ----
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
present = [b"CountermeasureDefaultBindings",
           "default bindings entry=".encode("utf-16-le"),
           " keyboard-only".encode("utf-16-le")]
absent = [b"TemplateDPadLeft", b"TemplateBackView",
          b"ApplyJoyDefault", b"DecideJoyTemplate",
          "cleared-respected".encode("utf-16-le")]


def dll_ok(path):
    data = pathlib.Path(path).read_bytes()
    got_p = [n in data for n in present]
    got_a = [n in data for n in absent]
    return all(got_p) and not any(got_a), got_p, got_a


if not args.dll or not args.bad_dll:
    check("dll args given", False,
          "--dll and --bad-dll required")
else:
    ok, gp, ga = dll_ok(args.dll)
    check("dll: keyboard-only strings, no controller "
          "symbols", ok, "present=%s absent_found=%s"
          % (gp, ga))
    ok_bad, gp, ga = dll_ok(args.bad_dll)
    check("BAD control: bad DLL fails keyboard-only "
          "strings", not ok_bad,
          "present=%s absent_found=%s" % (gp, ga))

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
                    (args.bad_dll, "BAD", 1)):
                stage = pathlib.Path(td) / label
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
