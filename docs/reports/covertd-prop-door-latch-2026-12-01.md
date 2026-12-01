# LATCH FIX: covdlock slides with the COB_DOOR leaf — DLL-only follow-up to the prop-door benchmark (STAGED)

Dec 1 2026. Jason's go Dec 1 ~16:13, from the benchmark flight. **Nothing deployed. Live is untouched (DLL `5fed3650`, `.sp` `2e44b6f4`, poc windows `71dcc478`).**

The benchmark flight PASSED (Jason: "IT WORKED! i AM SO HAPPY WITH IT") but the latch stayed frozen while the leaf slid — in D3 the whole door moves: the `COB_DOOR` leaf slides +X 3.54 m and the small latch `covdlock` slides +X 0.43 m, both driven by the same open/close. This job animates the latch. DLL ONLY: no converter change, no reconvert, no new poc, no new `.sp`.

## Flight / Bug Diagnosis Header

- **Log verified:** no new flight log exists for this job (staged only, nothing flown). Verification is on disk. Verifier `tools/verify_door_skin_hook.py` **PASS 47/47** (was 44/44; +3 latch guards); C# harness **226/226 PASS** (was 212/212; +14 latch checks) on BOTH built and staged DLL, byte-identical; sign regression **62/62 PASS**. MSBuild standalone Restore + Rebuild, 0 errors, only CS0162/CS0414 warnings. Live state verified by certutil after staging: live DLL MD5 `5fed365095beeb673a382451ddd2964e`, live `.sp` `2e44b6f40668d15b1523b06908858c5c` at both locations, live poc windows `71dcc4786486768010e6ffb2baf06a29` at both locations.
- **Trigger anchor:** Jason Dec 1 ~16:13, benchmark flight verdict + follow-up: "IT WORKED! i AM SO HAPPY WITH IT. i DID NOTICE THE ANIMATION IS NOT EXACTLY LIKE d3... the entire door follows to the left... on the current overload version the right part of the door stays there. can we animate it so it slides and then moves with the rest of the door just like the d3 door?"
- **Control check:** D3's latch motion is confirmed from D3's own door data, not from the videos (both videos Jason attached were Overload takes — both show the Overload HUD, no D3 video came through): door audit line 47 + door-type-mismatch report lines 80-81 — "single panel slides +X 3.54 m (+ small latch +X 0.43 m)"; `covdlock` (movement_type 1, 22 verts). The benchmark flight log (`output_log_2026-12-01_prop-door-flight.txt`) is the control for the live behavior: `[DoorPropMirror] prop found (leaf 'COB_DOOR'), 3 renderers hidden, Animator 1 -> 0.5, slide +X 3.54 m` — no latch line, because the benchmark never looked for one. The deployed prop hierarchy is the contract: prefab `entity_mine_9`, children `COB_DOOR` at (0.1127, 0.1448, 0.3442) and `covdlock` at (-2.3931, 0.3398, 0.0000) as a SIBLING (not nested).
- **Proven vs Open:**
  - Proven: the latch lookup (by name, both FindProp passes), the latch slide (0.43 m x the same Animator fraction, same Update as the leaf), the fail-safe (missing latch logs and the leaf mirror still works), the log line, and that the leaf/hide/timing/skin behavior is unchanged (all prior guards still pass).
  - Open: the flight check (needs the staged DLL deployed — §4); the D3 shell frame is still absent (benchmark limitation, unchanged by this job); the latch is a visual-only slide — it has no gameplay role, so blocking/nav are unaffected by construction.

## 1. The change (GameMod/DoorPropMirror.cs, OLMod worktree, branch `door-skin-hook`)

Commit (LOCAL ONLY, never pushed — OLMod pushes are BANNED). Parent `0d4a863` (the benchmark DLL).

- **Constants:** `kLatchTravelM = 0.43f` (D3 latch slide +X, audit line 47) and `kLatchNameContains = "COVDLOCK"` (case-insensitive contains, same contract style as the leaf's `COB_DOOR`).
- **Pure helpers (harness-driven, same pattern as the leaf):** `FindLatchIndex(IList<string>)` — index of the child containing `COVDLOCK`, or -1 when the prop has no latch child (null/empty → -1); `LatchOffset(float fraction)` — `Vector3.right * kLatchTravelM * fraction`, i.e. (0, 0, 0) / (0.215, 0, 0) / (0.43, 0, 0) at fractions 0 / 0.5 / 1.
- **Lookup:** `FindProp` gains an `out Transform latch`. Pass 1 (leaf by name): the latch is found as a direct child of the carrier via a new `FindChildByName(parent, contains)` helper. Pass 2 (fallback): the latch index comes from `FindLatchIndex(names)` over the carrier's children. A missing latch yields `null` — never a setup failure.
- **Mirror:** `DoorPropMirrorMotion.Init` takes the latch (nullable — it does NOT throw on null; a null latch means the prop has no covdlock child). `Update` sets the latch's local position to its recorded closed position + `LatchOffset(f)` in the same frame as the leaf's `3.54 m x f`, driven by the same `OpenFraction` from the same stock Animator (slowed to 0.5x). Leaf and latch can never desync: same fraction, same frame, same driver. If the latch Transform is destroyed mid-flight, its assignment is caught, the latch is forgotten, and the leaf keeps mirroring.
- **Log:** the existing `[DoorPropMirror]` setup line now carries the latch: `latch 'covdlock' slide +X 0.43 m` when found, `latch NOT found -- leaf mirror only (D3 latch absent)` when absent. Expected live line after deploy: `[DoorPropMirror] first door (444.5, 51.1, 530.4): prop found (leaf 'COB_DOOR' via name contains COB_DOOR), 3 renderers hidden (_automap kept), stock Animator speed 1 -> 0.5 (0.5 s clip -> 1 s open/close, D3 timing), slide +X 3.54 m, latch 'covdlock' slide +X 0.43 m, stay 3 s, lights on door: 0 (left enabled).`
- **Unchanged, by design:** leaf travel 3.54 m, Animator slowdown 0.5x, stay 3.0 s, hide logic, KeepHiddenPatch, the `[DoorSkin]` summary line (the mirror never touches the skin counts), `CustomMaterialCloneFix.cs`, the door table, the portal geometry, the `.sp`, the poc. The verifier's `renderer.enabled=false` count guard still passes (exactly 2 disables, 1 enable = setup-failure rollback only) — this job adds no renderer writes.

## 2. Verification (all on disk)

- **Verifier** `tools/verify_door_skin_hook.py`: **PASS 47/47, 0 failed** (was 44/44). New guards: latch slide pinned (covdlock +X 0.43 m); latch found by name (FindLatchIndex) and slid with the leaf (LatchOffset); latch logged in the setup line (found / NOT found forms). All prior guards still pass, including the leaf, timing, hide-atomicity, KeepHidden, and skin-count guards.
- **C# harness** `tools/verify_door_skin_hook_harness.cs`: **226/226 PASS, 0 failed** (was 212/212; +14) on BOTH the built and staged DLL, byte-identical output. New checks: FindLatchIndex (7: found by name, case-insensitive, latch alone, no latch → -1, no latch with frontface → -1, empty → -1, null → -1); LatchOffset (3: 0 / 0.5 / 1 → 0 / 0.215 / 0.43 m); `kLatchTravelM == 0.43 m`; mock sync (at fraction 0.5 leaf +1.77 m AND latch +0.215 m — same fraction drives both; latch +0.43 m at fraction 1); mock fail-safe (latch absent → -1 but leaf still found → leaf mirror proceeds).
- **MSBuild:** standalone Restore rc=0, Rebuild rc=0, 0 errors, warnings only CS0162/CS0414.
- **Sign regression:** 62/62 PASS on the new staged DLL (CustomMaterialCloneFix intact).
- **Disclosed verifier updates (same precedent as the verifier's own 704c1368 → 1fc4acc0 note):** the live constants moved to the CURRENT live state, verified on disk by certutil before this job ran — DLL `1fc4acc0` → `5fed3650` (SHA-256 `3dd5c16903bf3a048bb03c80d21fce213e6478ac9e8b03b12bc2cc4247688cd5`), `.sp` `e2c98714` → `2e44b6f4` (zip `8dda2d1b` → `31cec28d`, in-zip `.sp` `2e44b6f4`); STAGING_DIR moved to `C:\Users\admin\staging\covertd-prop-door-latch`; ALLOWED_DIFF gained this report. No verifier was edited to make it pass — the constants track live, which is the verifier's stated job.

## 3. Staging (NOT deployed) + deploy notes

- **Staged DLL:** `C:\Users\admin\staging\covertd-prop-door-latch\GameMod.dll`
  - MD5: `7ef89245de80e0e1ecd522fb3acc44be`
  - SHA-256: `1db950f78300aa8f0860e57a43f3710536222fd05eff990334ed8e85ab025b88`
  - 2,002,944 B. Built == staged (verifier §3).
- **Live untouched, verified after staging:** live DLL MD5 `5fed365095beeb673a382451ddd2964e`, live `.sp` `2e44b6f40668d15b1523b06908858c5c` at both ProgramData and Steam DLC, live poc windows `71dcc4786486768010e6ffb2baf06a29` at both locations.
- **Deploy is DLL-ONLY:** copy the staged DLL over the live `GameMod.dll` (one file, one place — the olmod-0.5.14 folder), hash-verify it reads `7ef89245`. No `.sp`, no poc, no zip change (the prop is already live in `.sp` `2e44b6f4` + poc `71dcc478`). Rollback is the live DLL `5fed3650` (backed up at `D:\covertd-prop-door-deploy-backup\GameMod.dll.1fc4acc0` — note: that backup is the PRE-benchmark DLL; the benchmark DLL `5fed3650` should be backed up before this deploy overwrites it).

## 4. Flight check for after Bob deploys (DLL only)

First door (room 20, (444.54, 51.09, 530.41)):

- The D3 prop leaf slides +X over 1.0 s as before — and now the **latch (the circular element on the right of the door face) slides left with it**, 0.43 m over the same 1.0 s, so the whole door face moves together exactly like D3. When the door closes, the latch returns with the leaf.
- Everything else as the benchmark flight: stock FACTORY1 invisible; leaf holds 3.0 s, closes in 1.0 s; doorway never passable while the leaf looks closed, never blocked while it looks open; blocks when closed, opens on proximity, GuideBot through, sounds play. Second Covert D door (room 21) unchanged.
- Log must read `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 filled_null=4 filled_stock=4 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert 1, PTMC Covert D]` (UNCHANGED) PLUS the `[DoorPropMirror]` line with `latch 'covdlock' slide +X 0.43 m` in it. 0 NREs; stay past 30 s.
- If the log instead reads `latch NOT found`, the DLL is running against a `.sp`/poc without the covdlock child — the leaf mirror still works; that would mean the deployed `.sp` or poc is not the benchmark set (`2e44b6f4` / `71dcc478`).

## Action Split Footer

- **You (Jason):** nothing to decide — you already gave the go (Dec 1 ~16:13). When you fly next (after Bob deploys the staged DLL), check the first door per §4: the latch slides left with the leaf, 0.43 m over the same 1.0 s, and returns with it on close.
- **Coding agent:** DONE. DLL: commit on branch `door-skin-hook`, LOCAL ONLY, never pushed; staged DLL `7ef89245` at `C:\Users\admin\staging\covertd-prop-door-latch\GameMod.dll`. Do not touch: the leaf travel (3.54 m), the Animator slowdown (0.5x), the stay (3.0 s), the hide logic, KeepHiddenPatch, `CustomMaterialCloneFix.cs`, the converter repo, the `.sp`, the poc.
- **Muse:** deploy the staged DLL (`7ef89245`) to the olmod folder with hash verification (back up the live `5fed3650` first), then hand Jason the flight check (§4). No `.sp`, poc, or zip work — DLL only.

## Evidence

- This report: `~/workspace/flight-video/covertd-prop-door-latch-2026-12-01.md` (+ OLMod worktree `docs/reports/`, same commit as the code).
- References: benchmark report `~/workspace/flight-video/covertd-prop-door-2026-12-01.md`; door-type-mismatch report `~/workspace/flight-video/door-type-mismatch-2026-12-01.md` (latch data lines 80-81, 95); benchmark flight log `~/workspace/flight-video/output_log_2026-12-01_prop-door-flight.txt`.
- Staging: `C:\Users\admin\staging\covertd-prop-door-latch\` (DLL `7ef89245`, build logs, harness outputs, sample sidecar).
- Live: DLL `5fed3650`, `.sp` `2e44b6f4`, poc windows `71dcc478` — all verified untouched after staging.
