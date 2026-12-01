# COVERT 1 PROP-DOOR MIRROR, FIRST DOOR (room 22) — DLL-only, STAGED

Dec 1 2026. Jason's go Dec 1 ~16:58 (one door at a time; simultaneous
4-way split, NOT two-phase). **Nothing deployed. Live is untouched
(DLL `63115940`, `.sp` `4602311a`, poc windows `71dcc478`, zip
`58e9e74a`).**

This is the DLL half of the covertd-prop-door-covert1-1 job: extend
the `DoorPropMirror` hide + mirror to the FIRST Covert 1 door (room 22,
Portal 102) with a different mechanism — a simultaneous 4-way split
slaved to the stock ALIEN2 door, with a per-state Animator speed. The
converter half (in parallel) builds the new mine-27 door1sean prop +
new staged `.sp` + rebuilt poc; this DLL must NOT depend on that `.sp`
being present to build or verify — it mirrors against every door1sean
prop found at runtime, and the two Covert D doors' behaviour is the
regression control. Scope: DLL ONLY — no converter change, no
reconvert, no new poc, no new `.sp` from this half.

## Flight / Bug Diagnosis Header

- **Log verified:** no flight log exists for this job (staged only,
  nothing flown). Verification is on disk. Verifier
  `tools/verify_door_skin_hook.py` **PASS 65/65, 0 failed** (was
  53/53; +12 Covert 1 guards); C# harness **322/322 PASS, 0 failed**
  (was 258/258; +64) on BOTH built and staged DLL, byte-identical
  output; sign regression **62/62 PASS**. MSBuild standalone Restore
  + Rebuild, 0 errors, only CS0162/CS0414 warnings (pre-existing).
  Live state verified by certutil before the job ran and again after
  staging: live DLL MD5 `63115940c61bbc8ccb1e127a84f2bbd5`, live `.sp`
  `4602311a06701ad7794186d7912d6445` at both ProgramData and Steam DLC,
  live poc windows `71dcc478` at both locations, both zips `58e9e74a`
  (in-zip `.sp` `4602311a`).
- **Trigger anchor:** Jason Dec 1 ~16:58, after the latch-correction
  flight passed and the Covert 1 investigation landed: "do the
  simultaneous" (4-way split, D3 distances) and one door at a time —
  first Covert 1 door is room 22 (Portal 102, the plain one). The
  Covert 1 single-door build queues behind the second Covert D door
  job (one converter + one DLL job at a time).
- **Control check:** the benchmark + latch2 flight logs are the
  controls for the Covert D doors (prop found, 3 renderers hidden,
  Animator 1 -> 0.5, leaf +X 3.54 m, latch +X 3.97 m, KeepHidden
  re-hide proved); the covertd-prop-door-2 staging is the control
  for the generalized per-door setup (both Covert D doors mirror).
  The Covert 1 investigation
  (`covert1-door-investigation-2026-12-01.md` §2–§4) is the control
  for the D3 data (door1sean.OOF submodel tree, PANI keyframes, ALIEN2
  clips). The live `.sp` (no door1sean prop at all) is the control
  for per-door fail-open: against it, all 7 Covert 1 doors must log
  NOT found and stay visible while the two Covert D doors still
  mirror.
- **Proven vs Open:**
  - Proven: the Covert 1 split mirror (4 leaves, simultaneous, D3
    distances, local space); the per-state Animator speed (open
    1.38x / close 1.0x, Covert D untouched at single 0.5x); the
    center leaf never moved independently (no center offset helper,
    no center field, no `Door_5` localPosition write); the type-keyed
    gating (any PTMC Covert 1 door with a door1sean prop mirrors —
    the other six need no DLL change); Covert 1-first dispatch (the
    Covert D fallback leaf lookup can never claim a Covert 1 prop);
    fail-open per door; the skin counts, steam gate, and sign fix
    untouched; live untouched.
  - Open: the flight check (needs the staged DLL + the sibling's new
    staged `.sp` carrying the mine-27 prop + the rebuilt poc deployed
    TOGETHER — §4); the position contract check against the staged
    `.sp` (the converter half stages into the same dir — at the time
    this DLL staged, no `.sp` was there yet, so the prop-presence /
    leaf-name / Door_5-nesting / yaw-180 check against the real
    staged `.sp` is still owed to the parent's combined report — see
    §3); the bottom-leaf trail, below.
  - Open (analysis, NOT flight-proven — a flight-check item, not a
    redesign): the simultaneous split trades the horizontal clip
    window the investigation analyzed (§6.1, two-phase) for a
    bottom-leaf trail it did not. The stock bottom leaf travels
    3.07 m vs the prop's 1.477 m, so it clears the doorway strictly
    faster in proportion to its height: with D3's 1.39 m bottom leaf
    the prop bottom exits the aperture at f ≈ 0.94 while the stock
    bottom (same height) exits at f ≈ 0.45 — mid-open, the bottom of
    the doorway is physically clear before the visible leaf finishes
    dropping. The top leaf is the other way (prop top exits at
    f ≈ 0.54; stock top at f ≈ 0.42–0.63 depending on its height)
    and the sides are near-exact (1.603 vs 1.62 m), so the bottom is
    the axis to watch. The contract as decided (simultaneous, D3
    distances) is implemented as instructed; the flight check (§4)
    has Jason thread the doorway LOW mid-open so his eye settles
    whether the trail reads in play.

## 1. The change (OLMod worktree `D:\door-skin-hook-olmod-wt\`, branch `door-skin-hook`, LOCAL ONLY)

`GameMod/DoorPropMirror.cs` — Covert 1 mirror alongside the Covert D
mirror (Covert D path untouched in behaviour):

- **Constants:** `kCovert1FirstDoorPos = (530.11, 58.43, 576.79)`
  (room 22, Portal 102 — the rounded investigation position, within
  the existing 0.05 m lookup tolerance); `kCovert1MineIndex = 27`
  (door1sean.OOF); `kCovert1TypeName = "PTMC Covert 1"` (the sidecar
  type key). Timing: open 0.75 s / close 1.0 s / stay 3.0 s (shared
  `kStayOpenS`); stock ALIEN2 clips open ~1.033 s / close 1.0 s.
  Split distances (D3 PANI, investigation §3): top +Y 2.551 m,
  bottom −Y 1.477 m, left −X 1.603 m, right +X 1.738 m. Per-state
  speeds: open 1.38x (1.033 / 0.75 = 1.377, pinned 1.38), close
  1.0x. Leaf names `Door_1` (top) / `Door_2` (left) / `Door_3`
  (right) / `Door_4` (bottom) / `Door_5` (center, nested under
  `Door_1`).
- **Position + type gates:** `IsCovert1FirstDoor(pos)` (room 22
  within 0.05 m — pinned for the log label + the contract check);
  `IsCovert1PropDoor(string d3Type)` (true iff the sidecar type is
  exactly `"PTMC Covert 1"` — the TYPE-keyed gate); `IsPropDoor`
  now also true for the first Covert 1 door; `DoorLabel` gains
  `"first Covert 1 door"` (room 22) with `"prop door"` still the
  fallback for any other position (e.g. room 23 — routed by TYPE,
  not by its position label).
- **Dispatch:** `TrySetupForDoor` looks the Covert 1 prop up FIRST
  (`FindPropCovert1(doorPos, ...)`), then the Covert D prop
  (`FindProp`). The order matters: the Covert D fallback leaf lookup
  (`FindLeafIndex` rule 2, contains `"DOOR"`) would match a Covert 1
  leaf name, so the Covert 1 check must run before the Covert D check
  can see the prop. A door with neither prop logs NOT found and is
  never hidden (fail-open per door, unchanged).
- **Covert 1 setup (`SetupCovert1Door`):** same atomicity as the
  Covert D setup — hide (`HideDoorRenderers`, `_automap` kept) +
  per-door registry entry (`RemoveEntryFor` + `HiddenDoorEntry`, so
  the `KeepHiddenPatch` covers it across chunk re-activation) +
  attach the motion component, all inside one try with the same
  rollback (restore exactly the renderers this setup disabled, so a
  failed setup leaves the stock door exactly as the skin loop left
  it). The Animator starts at the OPEN speed (1.38x — the door is
  closed at setup, so its first motion is an open); the motion
  component then sets the speed per state every frame. The log line
  keeps the Covert D shape with the Covert 1 facts (mine 27,
  four leaf names, per-state speeds, split distances, center-leaf
  note, stay 3 s).
- **Covert 1 lookup (`FindPropCovert1`):** pass 1 — top leaf by name
  (contains `Door_1`), carrier = its parent, the other three leaves
  by name among the carrier's children; pass 2 (fallback) — carrier
  at the target position, leaves by `FindCovert1LeafIndices` over
  its direct children. Door-side candidates excluded in both passes.
  `FindCovert1LeafIndices` requires ALL FOUR leaves (a partial set
  is a fail-open, never a half mirror) and returns false if any child
  contains `COB_DOOR` (a Covert D prop, never a Covert 1 prop). The
  center leaf is looked up ONLY as a child of `Door_1` (the nesting
  check — never a setup requirement, never moved); a missing nested
  center leaf is logged, never a setup failure.
- **Covert 1 motion (`Covert1DoorPropMirrorMotion`, new
  `MonoBehaviour`):** slaves the FOUR leaves to the stock Animator's
  normalizedTime via the shared `OpenFraction` (same state/clip-name
  mapping as the Covert D motion — the ALIEN2 clips carry the same
  `door_open` / `door_close` names), all in LOCAL space
  (`localPosition` + `Covert1Top/Bottom/Left/RightOffset` — local
  +Y/+X etc., so the yaw-180 prop at room 22 splits the right way;
  a world-space offset would split it the wrong way). Sets the
  Animator speed per state every frame via `Covert1AnimatorSpeed`
  (opening → 1.38x, closing → 1.0x, unknown/settled → current speed
  unchanged, so a settled door is never re-timed). The class has
  exactly four leaf fields (`m_top` / `m_bottom` / `m_left` /
  `m_right`) — NO center-leaf field. `Door_5` is never moved
  independently anywhere in the source (the covdlock lesson: a
  nested child's motion is inherited, never driven).
- **Log:** room 22 logs
  `[DoorPropMirror] first Covert 1 door (530.1, 58.4, 576.8): prop
  found (mine 27 door1sean leaves 'Door_1'/'Door_2'/'Door_3'/
  'Door_4' via ...), 9 renderers hidden (_automap kept), stock
  Animator speed 1 -> 1.38 opening / 1.0 closing (per-state:
  1.033 s open clip -> 0.75 s open, 1.0 s close clip -> 1.0 s
  close, D3 timing), split +Y 2.551 / -Y 1.477 / -X 1.603 / +X
  1.738 m (simultaneous, same fraction), center leaf 'Door_5'
  nested under Door_1 -- rides free (never moved independently),
  stay 3 s, lights on door: 0 (left enabled).` The other six
  Covert 1 doors log the NOT-found line each (fail-open, expected
  until the converter emits their props).

`GameMod/DoorSkinFix.cs` — one gate change + comments:

- `ApplySkinToDoor` now returns the root iff
  `DoorPropMirror.IsPropDoor(matchPos) ||
  DoorPropMirror.IsCovert1PropDoor(entry.d3Type)`. The mirror is
  keyed by prop TYPE, not by room: any Covert 1 door with a
  door1sean prop at its position gets mirrored (room 22 first), and
  a Covert 1 door with no prop yet fails open in `TrySetupForDoor`,
  so the other six Covert 1 doors need no DLL change when the
  converter emits their props. Every other door still returns null,
  so the mirror never sees it.

**Unchanged, by design:** Covert D leaf 3.54 m, latch 3.97 m
(3.54 + 0.43), single Animator speed 0.5x, stay 3.0 s, hide logic,
`KeepHiddenPatch` target (`RobotManager.SetDoorRenderers`), the
`[DoorSkin]` summary line (matched=9 skinned=69 filled_null=4
filled_stock=4), the steam gate (`BlackSteamDouble.cs` untouched),
the sign fix (`CustomMaterialCloneFix.cs` byte-unchanged vs
baseline), the door table, the portal geometry, the `.sp`, the poc.

## 2. Verification (all on disk)

- **Verifier** `tools/verify_door_skin_hook.py`: **PASS 65/65, 0
  failed** (was 53/53). New guards (+12, all Covert 1): first Covert
  1 door position (530.11, 58.43, 576.79) + mine 27 pinned; type-keyed
  gating (`IsCovert1FirstDoor` + `IsCovert1PropDoor("PTMC Covert
  1")`); split distances +2.551 / −1.477 / −1.603 / +1.738 m pinned;
  per-state speeds open 1.38x / close 1.0x (open 0.75 s / close
  1.0 s) pinned; per-state speed set every frame
  (`Covert1AnimatorSpeed` + `Covert1DoorPropMirrorMotion`); four
  leaves offset in local space (`Covert1Top/Bottom/Left/RightOffset`);
  prop found by its door1sean leaves (`FindPropCovert1` +
  `FindCovert1LeafIndices` over `Door_1`..`Door_4`); Covert 1 looked
  up FIRST in `TrySetupForDoor` (`FindPropCovert1` +
  `SetupCovert1Door`); center leaf never moved independently (no
  `Covert1CenterOffset`, no `m_center`, and no `Door_5` line touches
  `localPosition`); `ApplySkinToDoor` gates on
  `IsCovert1PropDoor(entry.d3Type)` as well as `IsPropDoor(matchPos)`;
  Covert D setup keeps its single 0.5x speed (`anim.speed =
  kAnimatorSpeed`). All prior guards still pass, including the
  first/second Covert D door positions, D3 timing, leaf 3.54 / latch
  3.97, no-material-writes, `SetDoorRenderers` patch, leaf
  (`COB_DOOR` + `FindLeafIndex`), latch log line. One guard changed
  by disclosure (the spec change that IS this job): the
  `enabled=true` count went 1 → 2 — one setup-failure rollback per
  door type (Covert D `TrySetupForDoor` + Covert 1
  `SetupCovert1Door`, each `'stock door restored'`); `enabled=false`
  stays exactly 2 (HideDoorRenderers + KeepHidden Postfix).
- **C# harness** `tools/verify_door_skin_hook_harness.cs`: **322/322
  PASS, 0 failed** (was 258/258; +64) on BOTH the built and staged
  DLL, byte-identical output. New checks: Covert 1 motion reflection
  (4: `Covert1DoorPropMirrorMotion` exists, derives from
  `MonoBehaviour`, carries exactly the four leaf fields, has NO
  center-leaf field); 8 new pure helpers bound (20 total);
  `IsCovert1FirstDoor` exact / 0.04 / 0.06 / first Covert D door /
  room 23 / origin; `IsCovert1PropDoor` ("PTMC Covert 1" true,
  "PTMC Covert D" / null / "" / lowercase false);
  `FindCovert1LeafIndices` (full set, case-insensitive, flat
  `Door_5` never confuses it, missing leaf → false, `COB_DOOR`
  present → false, empty / null → false); Covert 1 offsets at
  fraction 0.5 (top +1.2755, bottom −0.7385, left −0.8015, right
  +0.869) and 1 (full D3 distances); `Covert1AnimatorSpeed`
  (door_open → 1.38, door_close / door_close_rev → 1.0, unknown /
  null → current speed unchanged) + `AnimatorSpeedFor(1.033, 0.75)
  ≈ 1.38`; Covert 1 constants (travels, durations, speeds, clips,
  mine 27, type name); mock E rewritten (room 22 IS a prop door —
  the old "NOT a prop door" was the pre-Covert-1 scope, superseded
  by Jason's go; an unrelated position is still NOT a prop door);
  mock G (new, Covert 1 prop at room 22: 9 ALIEN2 renderers hidden,
  `_automap` kept, open 0.75 s at 1.38x / close 1.0 s at 1.0x,
  split at fraction 0.5 and 1, label "first Covert 1 door", room 23
  with no prop → 0 hidden, fail-open per door). The Covert D
  checks (mock A/B/C/D/F, leaf/latch/timing helpers, skin counts
  69/4/4) pass unchanged. Renderer-count expectations come from the
  real prefab via UnityPy (Part 3 mock: ALIEN2 = 10 renderers —
  `_automap` + 7 single-material leaves/frame + 2 trans-panels),
  never from a harness mock.
- **MSBuild:** standalone Restore rc=0, Rebuild rc=0, 0 errors,
  warnings only CS0162 (pre-existing) + CS0414 (pre-existing).
- **Sign regression:** 62/62 PASS on the new staged DLL
  (`CustomMaterialCloneFix` intact).
- **Independent check:** the harness drives the REAL compiled DLL by
  reflection (not the verifier's source shapes). The staged DLL hash
  was re-checked with certutil independently of the verifier's
  hashlib (§3).
- **Disclosed verifier/harness updates (the spec change that IS the
  job):** the live constants moved to the CURRENT live state,
  verified on disk by certutil before this job ran — DLL `bfaec733` /
  `.sp` `2e44b6f4` (zip `31cec28d`) -> DLL `63115940` (SHA-256
  `ff1be694...`) / `.sp` `4602311a` (zip `58e9e74a`);
  `STAGING_DIR` moved to `covertd-prop-door-covert1-1`;
  `ALLOWED_DIFF` gained this report. The `enabled=true` guard went
  1 → 2 (one rollback per setup path — the Covert 1 setup IS a
  second path, and the guard now pins both rollbacks by their
  `'stock door restored'` logs). The harness mock E assertion changed
  from "Covert 1 door position is NOT a prop door" to "first Covert
  1 door IS a prop door" — that old assertion IS the pre-Covert-1
  scope this job removes, superseded by Jason's go; the
  `IsPropDoor(origin) == false` check itself still passes. No
  verifier was edited to make it pass — the constants track live,
  which is the verifier's stated job, and the guard changes track
  the Covert 1 extension, which is this job.

## 3. Staging (NOT deployed) + deploy notes

- **Staged DLL:** `C:\Users\admin\staging\covertd-prop-door-covert1-1\GameMod.dll`
  (2,010,624 B)
  - MD5: `a47c45d60fe04d96c89bf3d8e1f4a664`
  - SHA-256: `8878259fa7fec79ede81745e21e1c50cf3e34000e5c95aea1fe1829ae4b75dcb`
  - Built == staged (verifier §3); independently re-checked with
    certutil after staging.
- **Sibling's staged files (same dir, NOT touched by this half):**
  at the time this DLL staged, the dir held only the DLL half's
  files (build logs, harness outputs, sample sidecar) — **no staged
  `.sp` and no rebuilt poc yet**. The converter half stages its
  `.sp` + poc into the same dir; different files, no conflict. The
  position contract check against the staged `.sp` is therefore
  STILL OWED to the parent's combined report: the new prop must sit
  at (530.1112, 58.4349, 576.7882) (within 0.05 m of the DLL's
  (530.11, 58.43, 576.79)), carry the leaves `Door_1`..`Door_4`
  with `Door_5` nested under `Door_1`, and sit yaw-180. The DLL
  cannot have found the prop at runtime — it cannot until the new
  `.sp` deploys; the fail-open path (NOT-found log, stock door
  visible and skinned) is the expected behaviour against the live
  `.sp`, not a bug.
- **Commit (LOCAL ONLY, never pushed):** `8b4d404` on branch
  `door-skin-hook` (parent `735bf19`, the covertd-prop-door-2
  commit). Branch has no upstream remote; working tree clean after
  commit; no push was run (OLMod pushes are BANNED).
- **Live untouched, verified after staging (certutil):** live DLL MD5
  `63115940c61bbc8ccb1e127a84f2bbd5`, live `.sp`
  `4602311a06701ad7794186d7912d6445` at both ProgramData and Steam DLC,
  live poc windows `71dcc478` at both locations, both zips' in-zip
  `.sp` `4602311a` (zip MD5 `58e9e74a`).
- **Deploy is DLL + new `.sp` + new poc TOGETHER:** the staged DLL
  (`a47c45d6`) + the converter's new staged `.sp` (with the mine-27
  prop — confirm its hash from the converter half's report, not this
  one) + the rebuilt poc (new mine 27 — confirm its hash from the
  converter half's report). A zip must be rebuilt with
  `rebuild_zip_sp.py` (replace only the `.sp` entry). Rollback is the
  live DLL `63115940` + live `.sp` `4602311a` + live poc `71dcc478`
  (back all three up before deploying). The DLL alone is safe
  against the live `.sp` (all 7 Covert 1 doors log NOT found and
  stay visible and skinned; both Covert D doors mirror as live does
  today), but the room-22 door only shows with all three artifacts.

## 4. Flight check for after Bob deploys (DLL + new `.sp` + new poc TOGETHER)

First + second Covert D doors (rooms 20/21) — as the benchmark /
door-2 flights, unchanged:

- The stock FACTORY1 doors are INVISIBLE; the visible doors are the
  D3 Covert D props (leaf + latch, D3 textures). Leaf slides +X over
  1.0 s, holds 3.0 s, closes in 1.0 s; the latch rides the leaf
  (+3.97 m) and the doorway is COMPLETELY clear when open.
- The doors still block when closed, still open on proximity, still
  let the GuideBot through, still play their sounds.

First Covert 1 door (room 22, (530.11, 58.43, 576.79), Portal 102) —
the same pattern, for the first time:

- The stock ALIEN2 door is INVISIBLE (no leaves, no frame, no trans
  panels, no pink); the visible door is the D3 Covert 1 prop (four
  leaves + center leaf, `D_1top` / `D_1side` textures). The doorway
  itself reads as the level's round portal opening (no D3 shell frame
  — same as the Covert D benchmark).
- Approach: all four leaves split at once (simultaneous, Jason's
  call — NOT vertical-then-horizontal like D3): top rises, bottom
  drops, sides part, taking 0.75 s to open (visibly quicker than the
  Covert D doors' 1.0 s), holds 3.0 s, takes 1.0 s to close. The
  center leaf rides the top leaf up — no piece of the door stays
  behind in the opening when fully open. The doorway must never be
  passable while the leaves still look closed, and never blocked
  while the leaves look open — walk through as it opens and as it
  closes, and **thread it LOW while it is mid-open** (the bottom
  leaf trails the stock bottom leaf — see the Open item in the
  header — so the low pass is the one to watch for a visible clip).
- The door still blocks when closed (fly into it), still opens on
  proximity, still lets the GuideBot through, still plays its sounds.

Log must read `[DoorSkin] doors=10 matched=9 unmatched=1
missing_clone=0 skinned=69 filled_null=4 filled_stock=4
skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0
types=[PTMC Covert 1, PTMC Covert D]` (UNCHANGED — the mirror does not
touch the skin counts) PLUS THREE `[DoorPropMirror]` found lines, one
per mirrored door:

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
- `[DoorPropMirror] first Covert 1 door (530.1, 58.4, 576.8): prop
  found (mine 27 door1sean leaves 'Door_1'/'Door_2'/'Door_3'/'Door_4'
  via ...), 9 renderers hidden (_automap kept), stock Animator speed
  1 -> 1.38 opening / 1.0 closing (per-state: 1.033 s open clip ->
  0.75 s open, 1.0 s close clip -> 1.0 s close, D3 timing), split
  +Y 2.551 / -Y 1.477 / -X 1.603 / +X 1.738 m (simultaneous, same
  fraction), center leaf 'Door_5' nested under Door_1 -- rides free
  (never moved independently), stay 3 s, lights on door: 0 (left
  enabled).`

PLUS six NOT-found lines, one per remaining Covert 1 door (rooms 23,
24, 43, 83, 94, 95 — no prop yet, fail-open, expected):
`[DoorPropMirror] prop NOT found at (...) (prop door -- live .sp has
no prop yet) -- stock door left visible: no hide, no mirror.`

If the player leaves and comes back, the log may add one re-hide line
per mirrored door (`[DoorPropMirror] chunk manager re-enabled the
hidden first door; ...` / `... hidden second door; ...` /
`... hidden first Covert 1 door; ...`) — that is the KeepHidden patch
proving each hide survived chunk re-activation. 0 NREs; stay past
30 s.

If the log instead reads `[DoorPropMirror] prop NOT found at
(530.1, 58.4, 576.8) (first Covert 1 door -- live .sp has no prop
yet) ...` the DLL is running against a `.sp` without the mine-27
prop — the room-22 stock door stays visible and skinned; that is the
fail-open path, not a bug, and it means the new `.sp` did not deploy.
(The two Covert D doors still mirror in that case.)

## Action Split Footer

- **You (Jason):** nothing to decide — you already gave the go
  (Dec 1 ~16:58, one door at a time, simultaneous split). When you
  fly next (after Bob deploys DLL + new `.sp` + new poc together),
  check the room-22 door per §4: D3 prop visible, stock door
  invisible, 0.75 s open / 3.0 s stay / 1.0 s close, four leaves
  split at once, center leaf rides the top leaf, blocking in sync
  with the leaves, GuideBot gets through — and thread it LOW
  mid-open (the bottom-leaf trail in the header's Open item).
- **Coding agent (DLL half):** DONE. `GameMod/DoorPropMirror.cs`
  (Covert 1 constants + gates `IsCovert1FirstDoor` /
  `IsCovert1PropDoor`, `TrySetupForDoor` dispatches Covert 1 first,
  `SetupCovert1Door` + `FindPropCovert1` +
  `FindCovert1LeafIndices`, `Covert1DoorPropMirrorMotion` with
  per-state speed + four local-space leaf offsets, center leaf
  never moved) + `GameMod/DoorSkinFix.cs` (gate on
  `IsCovert1PropDoor(entry.d3Type)` as well as
  `IsPropDoor(matchPos)`) + verifier/harness extensions; commit
  `8b4d404` on branch `door-skin-hook`, LOCAL ONLY, never pushed;
  staged DLL `a47c45d6` at
  `C:\Users\admin\staging\covertd-prop-door-covert1-1\GameMod.dll`.
  Do not touch: the Covert D leaf travel (3.54 m), the latch travel
  (3.97 m), the Covert D Animator slowdown (0.5x), the stay (3.0 s),
  the hide logic, `CustomMaterialCloneFix.cs`, the steam gate, the
  converter repo, the `.sp`, the poc.
- **Converter half (parallel):** owns the mine-27 prop + new staged
  `.sp` + rebuilt poc + the prop-presence verification. The DLL
  half's contract is fixed: prop at exactly (530.11, 58.43, 576.79)
  (room-22 door at (530.1112, 58.4349, 576.7882)), four moving
  leaves as distinct children named after the `.oof` submodels
  (`Door_1`/`Door_2`/`Door_3`/`Door_4`), center leaf `Door_5`
  NESTED under `Door_1` (never a sibling — the DLL never moves it),
  prop yaw-180 (all offsets are local-space).
- **Muse:** once both halves are staged, verify the staged `.sp` +
  DLL + poc on disk (hashes; the position contract check in §3 —
  prop at the room-22 door within 0.05 m, leaves `Door_1`..`Door_4`,
  `Door_5` nested, yaw-180; sky gate 34/34; door validator;
  matcen 738.5; sidecar intact), deploy the staged DLL (`a47c45d6`)
  + the converter's new staged `.sp` (confirm its hash from the
  converter half's report) + the rebuilt poc to BOTH locations with
  hash verification (rebuild the zip with `rebuild_zip_sp.py`,
  replace only the `.sp` entry), then hand Jason the flight check
  (§4). Rollback is the live DLL `63115940` + live `.sp` `4602311a`
  + live poc `71dcc478` (back all three up before deploying). The
  DLL alone is safe against the live `.sp` (fail-open: all 7 Covert
  1 doors stay visible), but the room-22 door only shows with all
  three artifacts.

## Evidence

- This report: `~/workspace/flight-video/covertd-prop-door-covert1-1-dll-2026-12-01.md`
  (+ OLMod worktree `docs/reports/`, same commit as the code).
- References: Covert 1 investigation
  `~/workspace/flight-video/covert1-door-investigation-2026-12-01.md`
  (§2 submodel tree, §3 PANI two-phase, §4 ALIEN2 clips/travel,
  §6.1 simultaneous vs two-phase, §6.2 per-state speed, §6.3
  center-leaf nesting); benchmark report
  `~/workspace/flight-video/covertd-prop-door-2026-12-01.md`; latch
  correction
  `~/workspace/flight-video/covertd-prop-door-latch2-2026-12-01.md`;
  door-2 report
  `~/workspace/flight-video/covertd-prop-door-2-dll-2026-12-01.md`;
  door-type-mismatch report
  `~/workspace/flight-video/door-type-mismatch-2026-12-01.md`.
- Staging: `C:\Users\admin\staging\covertd-prop-door-covert1-1\`
  (DLL `a47c45d6`, sample sidecar, build + harness logs; no `.sp`
  or poc from the converter half yet at stage time).
- Verifier run: `tools/verify_door_skin_hook.py` PASS 65/65,
  harness 322/322, sign 62/62 (logs in the staging dir).
- Live: DLL `63115940`, `.sp` `4602311a`, poc windows `71dcc478`,
  zip `58e9e74a` — all verified untouched after staging.
