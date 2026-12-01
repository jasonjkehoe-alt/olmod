# LATCH CORRECTION: covdlock rides the leaf — slide 3.97 m, not 0.43 m (DLL-only, STAGED)

Dec 1 2026. Jason's verdict Dec 1 ~16:25: "door is worse." **Nothing deployed.
Live is untouched (DLL `7ef89245`, `.sp` `2e44b6f4`, poc windows `71dcc478`).**

The 0.43 m latch fix (DLL `7ef89245`, deployed Dec 1 ~16:19) made the door
worse: the latch slides only 0.43 m and stays behind in the open doorway,
detached from the leaf. The root cause is a misread number, proven on disk
below: 0.43 m is the latch's motion ON TOP of the leaf's, not its total.
The latch is nested under the leaf in D3's model, so it rides the leaf's
3.54 m slide and adds its own 0.43 m — total world motion +X 3.97 m.
This job corrects the slide to 3.97 m. DLL-only: no converter change, no
reconvert, no new poc.

## Flight / Bug Diagnosis Header

- **Log verified:** the latch flight log
  (`~/workspace/flight-video/output_log_2026-12-01_latch-flight.txt`,
  fetched Dec 1 ~16:25): `[DoorPropMirror] first door (444.5, 51.1, 530.4):
  prop found (leaf 'COB_DOOR' via name contains COB_DOOR), 3 renderers
  hidden (_automap kept), stock Animator speed 1 -> 0.5 (0.5 s clip ->
  1 s open/close, D3 timing), slide +X 3.54 m, latch 'covdlock' slide
  +X 0.43 m, stay 3 s, lights on door: 0 (left enabled)`; `[DoorSkin]`
  unchanged (matched=9 skinned=69 filled_null=4 filled_stock=4);
  0 NREs, 0 Exceptions. The code ran exactly as written — the 0.43 m
  number was the wrong total, not a code bug. Verifier
  `tools/verify_door_skin_hook.py` **47/47 PASS**; C# harness
  **227/227 PASS** (was 226/226; +1 new `kLatchOwnTravelM` check);
  sign regression **62/62 PASS**; MSBuild Restore + Rebuild rc=0,
  0 errors, only CS0162/CS0414 warnings. Live verified by certutil
  after staging: DLL `7ef89245`, `.sp` `2e44b6f4` at both locations,
  poc windows `71dcc478` at both locations.
- **Trigger anchor:** Jason Dec 1 ~16:25, two videos (D3 + ours):
  "door is worse. i have 2 videos. d3 and our door. see the difference?"
- **Control check:** D3's covertd.OOF submodel tree, dumped from `d3.hog`
  with the converter's own `oof_parser.py` (`D:\dump_parents.py`,
  re-run by the subagent Dec 1 ~16:30):
  `0 frontface parent=-1 static; 1 shell parent=-1 static;
  2 COB_DOOR parent=-1 movement_type=1;
  3 covdlock parent=2 (COB_DOOR) movement_type=1`.
  The D3 video confirms it: when the D3 door opens the doorway is
  COMPLETELY clear — leaf and latch both disappear behind the wall.
  The 0.43 m is the latch's own relative slide (door-type-mismatch
  report lines 80-81: "single panel slides +X 3.54 m (+ small latch
  +X 0.43 m)").
- **Proven vs Open:**
  - Proven: covdlock's parent is COB_DOOR (`.oof` dump above); the
    latch's total world slide is 3.54 + 0.43 = 3.97 m; the corrected
    DLL (slide 3.97 m) passes every verifier; live is untouched.
  - Open: the flight check (needs the corrected DLL deployed — §4);
    whether the latch's 0.43 m own slide is exactly right in flight
    (it is D3's own number; the flight will show it).

## 1. Root cause — the 0.43 m was misread as the total

D3's covertd.OOF nests the latch UNDER the leaf:

| submodel | parent | movement |
|---|---|---|
| 0 frontface | -1 (root) | static |
| 1 shell | -1 (root) | static |
| 2 COB_DOOR | -1 (root) | slides +X 3.54 m |
| 3 covdlock | **2 (COB_DOOR)** | slides +X 0.43 m **on top of the leaf's** |

A child inherits its parent's motion. The latch rides the leaf's
3.54 m slide and adds its own 0.43 m relative slide, so its total
world motion is +X **3.97 m**. The door audit's "latch +X 0.43 m"
(door-type-mismatch report lines 80-81) is the latch's OWN slide —
the number was read as the latch's ABSOLUTE motion, which the `.oof`
hierarchy disproves.

The converter report (`covertd-prop-door-converter-2026-12-01.md`
lines 62-63) considered nesting and rejected it ("nesting would drag
it 3.54 m") — that reasoning treated 0.43 m as absolute. It was wrong
in the other direction: nesting does NOT drag the latch an extra
3.54 m on top of a 0.43 m total; nesting IS the 3.54 m, and the 0.43 m
is on top of it.

What Jason saw: with the latch sliding only 0.43 m on its own, it
stays behind in the open doorway while the leaf disappears behind
the wall — a piece of the door floating detached in the opening.
In D3 the doorway is completely clear when open, because the latch
rides the leaf all the way behind the wall.

## 2. The change (DLL only)

OLMod worktree (`D:\door-skin-hook-olmod-wt\`, branch `door-skin-hook`),
commit to be made on top of `8947772` (parent, the 0.43 m latch fix),
LOCAL ONLY, never pushed. `GameMod/DoorPropMirror.cs` only:

- **Constants:** `kLatchOwnTravelM = 0.43f` (the latch's own relative
  slide, D3 audit line 47) and `kLatchTravelM = kTravelM +
  kLatchOwnTravelM` = **3.97 m** (the total world slide). The
  3.54 + 0.43 relationship is explicit in the code, not a magic
  number.
- **Motion:** `LatchOffset(fraction)` now returns
  `Vector3.right * 3.97 m * fraction`, in the same frame and on the
  same Animator normalizedTime fraction as the leaf's 3.54 m ×
  fraction. The latch stays a SIBLING of the leaf in our prop —
  sliding it by the summed 3.97 m is exactly equivalent to nesting
  it under the leaf, because the leaf only translates (no rotation),
  so the inherited motion is a pure translation.
- **Log:** the `[DoorPropMirror]` setup line now reads
  `latch 'covdlock' slide +X 3.97 m (3.54 leaf + 0.43 own)` so the
  flight log proves the corrected total.
- **Fail-safe unchanged:** a missing latch logs `latch NOT found --
  leaf mirror only` and the leaf mirror keeps working; a destroyed
  latch mid-flight is caught, forgotten, and the leaf keeps mirroring.
- **Unchanged by design:** leaf 3.54 m, Animator 0.5×, stay 3.0 s,
  hide logic, KeepHiddenPatch, `[DoorSkin]` counts,
  `CustomMaterialCloneFix.cs`, the `.sp`, the poc.

## 3. Verification (all on disk)

- **MSBuild:** standalone Restore rc=0, Rebuild rc=0, 0 errors, only
  CS0162/CS0414 warnings.
- **Verifier `tools/verify_door_skin_hook.py`: 47/47 PASS, 0 failed.**
  Corrected latch guards: slide pinned at 3.97 m = 3.54 + 0.43
  (`kLatchTravelM = kTravelM + kLatchOwnTravelM`,
  `kLatchOwnTravelM = 0.43f`); latch logged in the setup line with
  the `(3.54 leaf + 0.43 own)` breakdown; `FindLatchIndex` +
  `LatchOffset` present. Disclosed verifier updates (same precedent
  as the file's own notes): live constants moved to the current live
  state, verified on disk by certutil before the job — DLL
  `5fed3650` → `7ef89245` (SHA-256 `1db950f7…`), `.sp` `2e44b6f4`
  (zip `31cec28d`); `STAGING_DIR` moved to the latch2 staging dir;
  `ALLOWED_DIFF` gained the new report. No verifier was edited to
  make it pass.
- **C# harness: 227/227 PASS, 0 failed** (was 226/226; +1 new
  `kLatchOwnTravelM == 0.43 m` check), on BOTH built and staged DLL,
  byte-identical output. Corrected checks: `LatchOffset(0.5)` ==
  (1.985, 0, 0); `LatchOffset(1)` == (3.97, 0, 0);
  `kLatchTravelM == 3.97 m`; mock sync at fraction 0.5 — leaf +1.77 m
  and latch +1.985 m; latch +3.97 m at fraction 1.
- **Sign regression: 62/62 PASS** on the new staged DLL.
- **Staged DLL:** `C:\Users\admin\staging\covertd-prop-door-latch2\GameMod.dll`
  (2,002,944 B)
  - MD5: `6ae1ee396388f9dd32a20cdefe8c1faa`
  - SHA-256: `85d5710b17c6b4bc2b77c9bf13b73e0fbb2b6886688612e1df2b324aa5abb225`
  - Built == staged (verifier §3).
- **Live untouched, verified after staging:** live DLL MD5
  `7ef89245de80e0e1ecd522fb3acc44be`, live `.sp`
  `2e44b6f40668d15b1523b06908858c5c` at both locations, live poc
  windows `71dcc478` at both locations, live zip `31cec28d` at both.

## 4. Staging (NOT deployed) + deploy note

- **Staged DLL:** `C:\Users\admin\staging\covertd-prop-door-latch2\GameMod.dll`
  (MD5 `6ae1ee396388f9dd32a20cdefe8c1faa`).
- **Deploy is DLL-only:** copy the staged DLL over the live
  `GameMod.dll` (one file, one place), hash-verify `6ae1ee39`.
  No `.sp`, poc, or zip change. **Back up the live `7ef89245` DLL
  first** — the existing rollback dir
  `D:\covertd-prop-door-deploy-backup\` holds `5fed3650` (benchmark)
  and `1fc4acc0` (pre-benchmark), not the latch DLL.

## 5. Flight check for after Bob deploys (DLL-only)

First door (room 20, (444.54, 51.09, 530.41)):

- The latch (circular element on the right of the door face) RIDES
  the leaf and disappears behind the wall with it — the doorway is
  COMPLETELY clear when open, exactly like D3. No piece of the door
  stays behind in the opening.
- The leaf still slides +X 3.54 m in 1.0 s, holds 3.0 s, closes in
  1.0 s; the latch travels 3.97 m over the same 1.0 s and returns
  with the leaf on close. Blocking stays in sync with the visible
  prop (unchanged mechanism).
- Log must read `[DoorSkin]` UNCHANGED (matched=9 skinned=69
  filled_null=4 filled_stock=4) PLUS `[DoorPropMirror]` with
  `latch 'covdlock' slide +X 3.97 m (3.54 leaf + 0.43 own)`.
  0 NREs; stay past 30 s.
- The SECOND Covert D door (room 21) must look exactly as live does
  today. If the log instead reads `latch NOT found`, the deployed
  `.sp`/poc is not the benchmark set (`2e44b6f4` / `71dcc478`) —
  the leaf mirror still works.

## Action Split Footer

- **You (Jason):** nothing to decide — you already gave the verdict
  (Dec 1 ~16:25, "door is worse"). When you fly next (after Bob
  deploys the corrected DLL), check the first door per §5: the latch
  rides the leaf behind the wall and the doorway is completely clear
  when open.
- **Coding agent:** DONE. DLL: commit on branch `door-skin-hook`,
  LOCAL ONLY, never pushed; staged DLL `6ae1ee39` at
  `C:\Users\admin\staging\covertd-prop-door-latch2\GameMod.dll`.
  Do not touch: the leaf's 3.54 m, the 0.5× Animator slowdown,
  the 3.0 s stay, the hide logic, `CustomMaterialCloneFix.cs`,
  the `.sp`, the poc.
- **Muse:** deploy the staged DLL (`6ae1ee39`) over the live
  `GameMod.dll` with hash verification (back up the live `7ef89245`
  DLL first), then hand Jason the flight check (§5).

## Evidence

- Root cause: `D:\dump_parents.py` re-run Dec 1 ~16:30 (covdlock
  parent=2); door-type-mismatch report lines 80-81, 95;
  converter report `covertd-prop-door-converter-2026-12-01.md`
  lines 62-63 (the wrong nesting call); D3 video frames
  `~/workspace/flight-video/latch-frames/ol_*.png` (D3 door, clear
  doorway when open) and Overload frames
  `~/workspace/flight-video/latch-frames/d3_*.png` (our door).
- Latch flight log: `~/workspace/flight-video/output_log_2026-12-01_latch-flight.txt`
  (old code ran as written: latch +X 0.43 m, 0 NREs).
- Prior reports: benchmark
  `~/workspace/flight-video/covertd-prop-door-2026-12-01.md`;
  latch `~/workspace/flight-video/covertd-prop-door-latch-2026-12-01.md`.
- Staging: `C:\Users\admin\staging\covertd-prop-door-latch2\`
  (DLL `6ae1ee39`, sidecar, build + harness logs).
- Verifier run log: `D:\verify_latch2.log` (47/47 PASS, harness
  227/227, sign 62/62).
