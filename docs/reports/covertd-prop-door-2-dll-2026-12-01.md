# PROP-DOOR MIRROR, GENERALIZED: first + second Covert D doors (DLL-only, STAGED)

Dec 1 2026. Jason's rollout go Dec 1 ~16:42 ("lets do the rest if you
think"). **Nothing deployed. Live is untouched (DLL `bfaec733`,
`.sp` `2e44b6f4`, poc windows `71dcc478`).**

This is the DLL half of the covertd-prop-door-2 job: generalize the
`DoorPropMirror` hide + mirror from the FIRST Covert D door only to ALL
Covert D prop doors, so the second Covert D door (room 21) gets the
same treatment. The converter half (in parallel) adds the second prop
to the staged `.sp`; this DLL must NOT depend on that `.sp` being
present to build or verify — it mirrors against every covertd prop
found at runtime, and the first door's behaviour is the regression
control. Scope: DLL ONLY — no converter change, no reconvert, no new
poc, no new `.sp` from this half.

## Flight / Bug Diagnosis Header

- **Log verified:** no flight log exists for this job (staged only,
  nothing flown). Verification is on disk. Verifier
  `tools/verify_door_skin_hook.py` **PASS 53/53, 0 failed** (was
  47/47; +6 second-door/generalization guards); C# harness
  **258/258 PASS, 0 failed** (was 227/227; +31) on BOTH built and
  staged DLL, byte-identical output; sign regression **62/62 PASS**.
  MSBuild standalone Restore + Rebuild, 0 errors, only CS0162/CS0414
  warnings (pre-existing: GuidebotSteering.cs, MPLevelSelect.cs).
  Live state verified by certutil before the job ran and again after
  staging: live DLL MD5 `bfaec733255a0815f1af8abc4f266457`, live `.sp`
  `2e44b6f40668d15b1523b06908858c5c` at both ProgramData and Steam DLC,
  live poc windows `71dcc4786486768010e6ffb2baf06a29` at both locations,
  both zips `31cec28d`.
- **Trigger anchor:** Jason Dec 1 ~16:42, rollout go after the
  latch-correction flight passed: the benchmark proved the pattern, so
  it rolls out to the remaining doors. Order: (1) second Covert D door
  (room 21) — same prop, same timing, same code path; the DLL must
  generalize from one door to all prop doors. (2) Covert 1 doors — a
  different mechanism, separate investigation, not this job.
- **Control check:** the benchmark flight log
  (`output_log_2026-12-01_prop-door-flight.txt`) is the control for the
  first door (prop found, 3 renderers hidden, Animator 1 -> 0.5,
  slide +X 3.54 m, latch +X 3.97 m, KeepHidden re-hide proved); the
  latch2 flight log is the control for the corrected latch total. The
  live `.sp` (first prop only, no second prop) is the control for
  per-door fail-open: against it, the second door must log NOT found
  and stay visible while the first door still mirrors. The door audit
  + door-type-mismatch report are the control for the D3 data (Covert D
  used 2x: room 20 + room 21; open 1.0 s / close 1.0 s / stay 3.0 s,
  leaf +X 3.54 m, latch +X 3.97 m total).
- **Proven vs Open:**
  - Proven: the generalization (per-door setup, per-door registry,
    per-door prop lookup, per-door log label); the second door's
    guards (position, gates, mock hide + mirror + latch); fail-open
    per door (no second prop yet -> second stock door stays visible);
    the first door's behaviour unchanged (all prior guards + harness
    checks still pass); the skin counts, steam gate, and sign fix
    untouched; live untouched.
  - Open: the flight check (needs the staged DLL + the sibling's new
    staged `.sp` carrying the second prop + the poc deployed TOGETHER
    — §4); the second door's portal number (not needed by the DLL —
    the lookup is position-based; the converter half owns the portal).

## 1. The change (OLMod worktree `D:\door-skin-hook-olmod-wt\`, branch `door-skin-hook`, LOCAL ONLY)

`GameMod/DoorPropMirror.cs` — generalized from "first door" to ALL prop
doors:

- **Constants:** `kSecondDoorPos = (530.16, 51.09, 576.81)` (room 21)
  alongside `kFirstDoorPos`. Timing, travel, and latch constants are
  unchanged (open/close 1.0 s, stay 3.0 s, leaf 3.54 m, latch 3.97 m =
  3.54 + 0.43, Animator 0.5x).
- **Position helpers:** `IsSecondDoor(pos)`, `IsPropDoor(pos)` (first
  OR second within 0.05 m), `DoorLabel(pos)` ("first door" /
  "second door" / "prop door" fallback), `IsWithinTolerance(pos,
  target)` (now takes the door being looked up). `IsFirstDoor` is
  unchanged.
- **Setup:** `TrySetupForDoor(DoorBase door, GameObject doorRoot)`
  replaces the first-door-only `TrySetupForFirstDoor` (the rename IS
  this job's generalization — see §2, disclosed). One call per prop
  door; the prop is found at THAT door's position
  (`FindProp(doorPos, ...)`), so each door finds only its own prop.
  Atomicity is per door: a door with no prop is never hidden.
- **Registry:** one `HiddenDoorEntry` per mirrored door (door +
  renderers + label + rehide-logged flag) in the `s_hiddenDoors`
  list, replacing the single `s_hiddenDoor` / `s_hiddenRenderers`.
  `ClearRegistry()` clears it once per level load (called by the
  Postfix before the setup loop — never per door, or the first door's
  entry would be wiped while setting up the second). A setup also
  replaces any existing entry for its own door (`RemoveEntryFor`), so
  a re-setup can never double-hide.
- **KeepHiddenPatch:** the `SetDoorRenderers` Postfix now iterates
  the entries, matches by `ReferenceEquals` per door, re-hides only
  that door's renderers, and logs each door's first re-hide once with
  its own label. The patch target is unchanged.
- **Log:** the first door's setup line shape is unchanged
  (`[DoorPropMirror] first door (444.5, 51.1, 530.4): prop found ...`).
  The second door logs the same shape with its own label and position
  (`[DoorPropMirror] second door (530.2, 51.1, 576.8): prop found ...`).
  The NOT-found line carries the label too (`prop NOT found at
  (530.2, 51.1, 576.8) (second door -- live .sp has no prop yet) --
  stock door left visible: no hide, no mirror.`).

`GameMod/DoorSkinFix.cs` — the Postfix now collects EVERY prop-door
root from the skin loop (was: first root only), calls
`DoorPropMirror.ClearRegistry()` once, then
`DoorPropMirror.TrySetupForDoor` per door, after the skin loop (so the
`[DoorSkin]` counts are final and unchanged). `ApplySkinToDoor`
returns the root iff the door is a prop door
(`DoorPropMirror.IsPropDoor(matchPos)` — was: iff it is the first
door); every other door returns null, so the mirror never sees it.

**Design note (why door-driven, not a prop scan):** the task says
"mirror against every covertd prop found at runtime". The mirror is
driven from the skin loop per door, and the prop lookup is by position
at that door — so every Covert D door is attempted, and a door is
hidden + mirrored iff a covertd prop sits at its position. That IS
every covertd prop found at runtime (each prop sits at its door), and
it reuses the flight-proven wiring instead of adding a second scan
path. The first door's behaviour is preserved exactly by
construction: same lookup, same hide, same motion, same log shape.

**Unchanged, by design:** leaf travel 3.54 m, latch travel 3.97 m,
Animator slowdown 0.5x, stay 3.0 s, hide logic, KeepHiddenPatch
target, the `[DoorSkin]` summary line (matched=9 skinned=69
filled_null=4 filled_stock=4), the steam gate (`BlackSteamDouble.cs`
untouched), the sign fix (`CustomMaterialCloneFix.cs` byte-unchanged
vs baseline), the door table, the portal geometry, the `.sp`, the poc.

## 2. Verification (all on disk)

- **Verifier** `tools/verify_door_skin_hook.py`: **PASS 53/53, 0
  failed** (was 47/47). New guards (+6): second-door position pinned
  (`kSecondDoorPos` 530.16, 51.09, 576.81); position gates
  generalized (`IsSecondDoor` + `IsPropDoor` + `DoorLabel`); one
  hide-registry entry per door (`s_hiddenDoors` /
  `HiddenDoorEntry` / `RemoveEntryFor`); per-door prop lookup
  (`FindProp` takes the door's target position); `TrySetupForDoor`
  replaces `TrySetupForFirstDoor`; Postfix clears the registry once
  then calls `TrySetupForDoor` per prop door; `ApplySkinToDoor`
  gates the root on `IsPropDoor(matchPos)`. All prior guards still
  pass, including the first-door position, D3 timing, Animator 0.5,
  no-material-writes, exactly-2x `enabled=false` / 1x `enabled=true`
  (rollback only), hide atomicity, `SetDoorRenderers` patch, leaf
  (`COB_DOOR` + `FindLeafIndex`), latch (3.97 m = 3.54 + 0.43,
  `FindLatchIndex` + `LatchOffset` + log line).
- **C# harness** `tools/verify_door_skin_hook_harness.cs`: **258/258
  PASS, 0 failed** (was 227/227; +31) on BOTH the built and staged
  DLL, byte-identical output. New checks: Part 1 registry reflection
  (4: `s_hiddenDoors` is a `List<HiddenDoorEntry>`,
  `HiddenDoorEntry` type exists, `ClearRegistry` exists,
  `TrySetupForDoor` exists); gate helpers (18: `IsSecondDoor` exact /
  0.04 / 0.06 / first-door / origin; `IsPropDoor` first / second /
  0.04 / 0.06 / Covert 1 door / origin; `DoorLabel` first / second /
  other; `IsWithinTolerance(pos, target)` exact / 0.04 / 0.06 /
  wrong-target); mock D rewritten (8: prop at the second door -> 3
  renderers hidden, `_automap` kept, log label "second door", open
  1.0 s at speed 0.5, leaf +1.77 m / latch +1.985 m at fraction 0.5,
  latch +3.97 m at fraction 1); mock E (1: Covert 1 door position is
  NOT a prop door); mock F (1: second door with no prop — the current
  live `.sp` — -> 0 hidden, first door still mirrors). The
  first-door checks (mock A/B/C, leaf/latch/timing helpers, skin
  counts 69/4/4) pass unchanged.
- **MSBuild:** standalone Restore rc=0, Rebuild rc=0, 0 errors,
  warnings only CS0162 (GuidebotSteering.cs, pre-existing) + CS0414
  (MPLevelSelect.cs, pre-existing).
- **Sign regression:** 62/62 PASS on the new staged DLL
  (`CustomMaterialCloneFix` intact).
- **Independent check:** the harness drives the REAL compiled DLL by
  reflection (not the verifier's source shapes) — the 3-renderers
  expectation is grounded in the benchmark flight log (3 renderers
  hidden on the real first door) and the FACTORY1 prefab's renderer
  set, not invented by the mock; the mock replays the same
  names/positions. The staged DLL hash was re-checked with certutil
  independently of the verifier's hashlib (§3).
- **Disclosed verifier/harness updates (the spec change that IS the
  job):** the live constants moved to the CURRENT live state,
  verified on disk by certutil before this job ran — DLL `6ae1ee39` ->
  `bfaec733` (SHA-256 `e800342e...`), `.sp` `2e44b6f4` (zip
  `31cec28d`) unchanged; `STAGING_DIR` moved to
  `covertd-prop-door-2`; `ALLOWED_DIFF` gained this report. The
  `TrySetupForFirstDoor` guard was replaced by the `TrySetupForDoor`
  / `ClearRegistry` / `IsPropDoor` guards — the rename IS the
  generalization. The harness mock D assertion changed from "prop at
  the second door -> no hide, no mirror" to "prop at the second door
  -> same hide + mirror as the first" — that old assertion IS the
  first-door-only scope this job removes, superseded by Jason's
  rollout go; the `IsFirstDoor(second door) == false` check itself
  still passes (it is the second door, not the first). No verifier
  was edited to make it pass — the constants track live, which is
  the verifier's stated job, and the guard changes track the
  generalization, which is this job.

## 3. Staging (NOT deployed) + deploy notes

- **Staged DLL:** `C:\Users\admin\staging\covertd-prop-door-2\GameMod.dll`
  (2,003,968 B)
  - MD5: `63115940c61bbc8ccb1e127a84f2bbd5`
  - SHA-256: `ff1be6949198ada38a697ef8b6aeec1c3732960687893ff1e03ea352affac306`
  - Built == staged (verifier §3); independently re-checked with
    certutil after staging.
- **Sibling's staged `.sp` (same dir, NOT touched by this half):**
  `C:\Users\admin\staging\covertd-prop-door-2\d3_sp_level01.sp`
  (28,065,134 B, MD5 `4602311a06701ad7794186d7912d6445`) — recorded
  for the record; the verifier only writes the DLL, build logs,
  harness outputs, and the sample sidecar into that dir. The
  converter half owns the `.sp` and its verification.
- **Commit (LOCAL ONLY, never pushed):** on branch `door-skin-hook`,
  parent `b251317` (white-steam commit); new commit on top — see
  `git log`. Branch has no upstream remote; working tree clean after
  commit; no push was run.
- **Live untouched, verified after staging:** live DLL MD5
  `bfaec733255a0815f1af8abc4f266457`, live `.sp`
  `2e44b6f40668d15b1523b06908858c5c` at both ProgramData and Steam DLC,
  live poc windows `71dcc4786486768010e6ffb2baf06a29` at both
  locations, both zips' in-zip `.sp` `2e44b6f4` (zip MD5 `31cec28d`).
- **Deploy is DLL + new `.sp` + poc TOGETHER:** the staged DLL
  (`63115940`) + the converter's new staged `.sp` (with BOTH props —
  confirm its hash from the converter half's report, not this one)
  + the poc (`71dcc478`, unchanged — no new poc in this job). A zip
  must be rebuilt with `rebuild_zip_sp.py` (replace only the `.sp`
  entry) if one is staged. Rollback is the live DLL `bfaec733` +
  live `.sp` `2e44b6f4` (back both up before deploying). The DLL
  alone is safe against the live `.sp` (the second door logs NOT
  found and stays visible and skinned; the first door mirrors as
  live does today), but the second door only shows with the new
  `.sp`.

## 4. Flight check for after Bob deploys (DLL + new `.sp` + poc TOGETHER)

First door (room 20, (444.54, 51.09, 530.41)) — as the benchmark
flight, unchanged:

- The stock FACTORY1 door is INVISIBLE; the visible door is the D3
  Covert D prop (leaf + latch, D3 textures). Leaf slides +X over
  1.0 s, holds 3.0 s, closes in 1.0 s; the latch rides the leaf
  (+3.97 m) and the doorway is COMPLETELY clear when open.
- The door still blocks when closed, still opens on proximity, still
  lets the GuideBot through, still plays its sounds.

Second door (room 21, (530.16, 51.09, 576.81)) — the same, for the
first time:

- The stock FACTORY1 door is INVISIBLE (no panels, no frame, no
  hazard stripes, no pink); the visible door is the D3 Covert D prop
  (gray metal `COB_DOOR` leaf + `covdlock` latch, D3 textures).
- Approach: the prop leaf slides +X, taking 1.0 s to open (visibly
  slower than the stock 0.5 s), holds 3.0 s, takes 1.0 s to close.
  The latch rides the leaf and disappears behind the wall with it —
  no piece of the door stays behind in the opening. The doorway must
  never be passable while the leaf still looks closed, and never
  blocked while the leaf looks open — walk through as it opens and
  as it closes.
- The door still blocks when closed (fly into it), still opens on
  proximity, still lets the GuideBot through, still plays its sounds.

Log must read `[DoorSkin] doors=10 matched=9 unmatched=1
missing_clone=0 skinned=69 filled_null=4 filled_stock=4
skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0
types=[PTMC Covert 1, PTMC Covert D]` (UNCHANGED — the mirror does not
touch the skin counts) PLUS TWO `[DoorPropMirror]` lines, one per
door:

- `[DoorPropMirror] first door (444.5, 51.1, 530.4): prop found
  (leaf 'COB_DOOR' via ...), 3 renderers hidden (_automap kept), stock
  Animator speed 1 -> 0.5 (0.5 s clip -> 1 s open/close, D3 timing),
  slide +X 3.54 m, latch 'covdlock' slide +X 3.97 m (3.54 leaf + 0.43
  own), stay 3 s, lights on door: 0 (left enabled).`
- `[DoorPropMirror] second door (530.2, 51.1, 576.8): prop found
  (leaf 'COB_DOOR' via ...), 3 renderers hidden (_automap kept), stock
  Animator speed 1 -> 0.5 (0.5 s clip -> 1 s open/close, D3 timing),
  slide +X 3.54 m, latch 'covdlock' slide +X 3.97 m (3.54 leaf + 0.43
  own), stay 3 s, lights on door: 0 (left enabled).`

If the player leaves and comes back, the log may add one re-hide line
per door (`[DoorPropMirror] chunk manager re-enabled the hidden first
door; ...` / `... hidden second door; ...`) — that is the KeepHidden
patch proving each hide survived chunk re-activation. 0 NREs; stay
past 30 s.

If the log instead reads `[DoorPropMirror] prop NOT found at
(530.2, 51.1, 576.8) (second door -- live .sp has no prop yet) ...`
the DLL is running against a `.sp` without the second prop — the
second stock door stays visible and skinned; that is the fail-open
path, not a bug, and it means the new `.sp` did not deploy. (The
first door still mirrors in that case.)

## Action Split Footer

- **You (Jason):** nothing to decide — you already gave the rollout
  go (Dec 1 ~16:42). When you fly next (after Bob deploys DLL + new
  `.sp` + poc together), check BOTH doors per §4: D3 prop visible,
  stock door invisible, 1.0 s open / 3.0 s stay / 1.0 s close,
  latch rides the leaf, blocking in sync with the leaf, GuideBot
  gets through.
- **Coding agent (DLL half):** DONE. `GameMod/DoorPropMirror.cs`
  (generalized: `kSecondDoorPos`, `IsSecondDoor` / `IsPropDoor` /
  `DoorLabel`, `TrySetupForDoor`, `FindProp(targetPos)`, per-door
  `HiddenDoorEntry` registry + `ClearRegistry`, KeepHiddenPatch
  iterates entries) + `GameMod/DoorSkinFix.cs` (Postfix collects all
  prop doors, clears once, sets each up; `ApplySkinToDoor` gates on
  `IsPropDoor`) + verifier/harness extensions; commit on branch
  `door-skin-hook`, LOCAL ONLY, never pushed; staged DLL `63115940`
  at `C:\Users\admin\staging\covertd-prop-door-2\GameMod.dll`. Do not
  touch: the leaf travel (3.54 m), the latch travel (3.97 m), the
  Animator slowdown (0.5x), the stay (3.0 s), the hide logic,
  `CustomMaterialCloneFix.cs`, the steam gate, the converter repo,
  the `.sp`, the poc.
- **Converter half (parallel):** owns the second prop + new staged
  `.sp` + the prop-presence verification. The DLL half's contract is
  fixed: prop at exactly (530.16, 51.09, 576.81), moving leaf a
  distinct child named after the `.oof` submodel (`COB_DOOR`,
  `moving_` prefix OK), latch `covdlock` as its sibling.
- **Muse:** once both halves are staged, deploy the staged DLL
  (`63115940`) + the converter's new staged `.sp` (confirm its hash
  from the converter half's report) + the poc (`71dcc478`,
  unchanged) to BOTH locations with hash verification (rebuild the
  zip with `rebuild_zip_sp.py`, replace only the `.sp` entry), then
  hand Jason the flight check (§4). Rollback is the live DLL
  `bfaec733` + live `.sp` `2e44b6f4` (back both up before deploying).
  The DLL alone is safe to deploy without the new `.sp` (fail-open:
  second door stays visible), but the second door only shows with
  both.

## Evidence

- This report: `~/workspace/flight-video/covertd-prop-door-2-dll-2026-12-01.md`
  (+ OLMod worktree `docs/reports/`, same commit as the code).
- References: benchmark report
  `~/workspace/flight-video/covertd-prop-door-2026-12-01.md`; latch
  `~/workspace/flight-video/covertd-prop-door-latch-2026-12-01.md`;
  latch correction
  `~/workspace/flight-video/covertd-prop-door-latch2-2026-12-01.md`;
  door-type-mismatch report
  `~/workspace/flight-video/door-type-mismatch-2026-12-01.md`.
- Staging: `C:\Users\admin\staging\covertd-prop-door-2\` (DLL
  `63115940`, sibling `.sp` `4602311a`, sample sidecar, build +
  harness logs).
- Verifier run log: `D:\verify_prop_door_2.log` (53/53 PASS, harness
  258/258, sign 62/62).
- Live: DLL `bfaec733`, `.sp` `2e44b6f4`, poc windows `71dcc478` —
  all verified untouched after staging.
