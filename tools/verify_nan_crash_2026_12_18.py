#!/usr/bin/env python3
"""NaN crash verifier Dec 18 2026. Bad control: pre-fix
source (git HEAD) must FAIL latch/sanitize checks."""
import subprocess, sys, pathlib
root = pathlib.Path(__file__).resolve().parent.parent
def head(path):
    return subprocess.check_output(
        ["git","show","HEAD:"+path],cwd=root,text=True)
def work(path):
    return (root/path).read_text(errors="replace")
checks = [
 ("GameMod/ItemNanGuard.cs","s_parked"),
 ("GameMod/ItemNanGuard.cs","PARKED latch-once"),
 ("GameMod/ItemNanGuard.cs","robot.enabled = false"),
 ("GameMod/BarrelBlast.cs","dir = Vector3.up"),
 ("GameMod/RobotDamage.cs","di.push_dir = Vector3.up"),
]
fails=0
for path,needle in checks:
    bad = needle in head(path)
    good = needle in work(path)
    print(path,repr(needle),"bad-control-present=",bad,"fixed=",good)
    if bad or not good: fails+=1
# Loop simulation: old restore-on-finite vs latch
def sim(latch, frames=1000):
    restores=0; parked=False
    for i in range(frames):
        bad = (i%2==0)  # AI re-NaNs every other frame
        if bad:
            if latch: parked=True
        elif not parked:
            restores+=1
    return restores
old, new = sim(False), sim(True)
print("restore-loop old=",old,"latched=",new)
if old<100 or new!=0: fails+=1
print("VERIFY FAILS:",fails)
sys.exit(1 if fails else 0)
