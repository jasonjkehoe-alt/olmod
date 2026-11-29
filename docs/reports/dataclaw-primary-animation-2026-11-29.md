# DataClaw Primary animation — pilot job (staged only, NOT deployed)

**STAGED ONLY — live files untouched. Live GameMod.dll is still `294b5aa2`
(matcen ping-pong build); live poc is still MD5 `6f5c2c8a…`; live L1.sp is
still `28ed89b3`. Nothing here is deployed. FLIGHT OWED after Jason's go.**

Pilot scope: the **Primary claw only** (room 82, viewed from room 87).
The Left (room 0) and Right (room 89) claws stay static — enforced by a
DLL position gate, not by separate prefabs (see the shared-prefab
correction below).

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-11-29_matcen-flight.txt`
  (769,003 B, 14,183 lines; Unity 2017.4.10f1, RTX 3060, olmod 0.5.14,
  game 1.1.1886.0; ONE level load, L11929 `Level 1: PTMC Data Retention
  Center`). L11942 `[RotatingLights] attached to 15 fixture(s)` — the
  Rotators DO spin in our build. ZERO `[ConsoleMotion]` lines in this
  log or in `output_log_2026-11-28_probe-flight.txt` — no console was
  touched in either flight, so the console-motion patch has never been
  observed firing.
- **Trigger anchor:** Jason, Nov 29 ~16:02, in the D3 editor:
  `Screenshot_2026-11-29_160119.png` + `Screenshot_2026-11-29_160048.png`
  (status bar: `R: 82/102 F: 659/676 … Object 122 selected. Type =
  CLUTTER:Dataclaw, Name = PrimaryDataClaw`). "This was the window in
  the reflex room that I wanted to have this machine thing be
  animated."
- **Control check:** the same .oof chunk scanner
  (`tools/dataclaw_oof_scan.py`, exact byte-consumption asserts on
  RANI/PANI) run on three models: `fixedrotatinglight02.oof` = 1 RANI +
  1 PANI, ~359° about +Y → SPINS (and the flight log proves it spins
  in our build too: 15 fixtures attached); `lev0orbottube.oof` = NO
  RANI, NO PANI chunks at all → STATIC; `dataclaw.oof` = RANI on sm0
  only (1080° signed) + PANI on sm3 only (Y pump) → ANIMATES. The
  method distinguishes animated vs static correctly. Second control:
  the room-82 texture census reproduces exactly in rooms 0 and 89
  (same 9 textures, same counts — the three claw rooms are clones).
- **Proven vs. Open:**
  - Proven: the PrimaryDataClaw animates in D3 (whole-assembly Y spin,
    1080° over frames 0–22, plus an independent sm3 Y pump of
    −4.38…+7.30 m), driven by the level script on console touch +
    level timers; in our build it was a STATIC mine_21 prop (no moving
    children, no DLL code touched it) — now staged with the fix.
  - Proven: the purple disc in Jason's screenshot is NOT a purple
    texture or a matcen face — it is the editor's selection highlight
    on floor face 659 (16-gon, 316 m², P-She Plain3, centroid exactly
    under the claw).
  - Proven: the D3 script's final step enables a matcen at T+22 — and
    the converter ALREADY wired it into the .sp (see the matcen-enable
    finding below). The DLL does NOT implement it and must not
    duplicate it.
  - Open: console motion is live in the DLL but unproven in flight
    (no console touch in either log checked) — a flight that touches
    the Primary console proves it and the claw in one go.

## Phase 0 — reproduction (all inputs re-verified from primary sources)

### The .oof tracks

`dataclaw.oof`, 22,483 B, version 2300, MD5
`9ac74d62b794f0d56600bc8f8a3b5525` (from `D:\SteamLibrary\steamapps\common\Descent 3\d3.hog`;
local copy `~/workspace/oof_audit/dataclaw.oof`, same MD5). 7 submodels;
textures `dataclawhand`, `datamainsupport`, `dataclasp`, `greycap`.

- **RANI — ONLY sm0 (`Line02`, the root) rotates, all about Y.**
  Non-zero deltas (raw / degrees): t=1 +75°, t=4 +155°, t=7 +130°,
  t=8 +120°, t=12 +110°, t=15 +130°, t=16 +90°, t=18 +25°, t=19
  **−65°**, t=20 +55°, t=21 +125°, t=22 +130°. sm1–sm6 have ZERO
  rotation keys. Signed sums per script segment: **frames 0–7: 360°;
  7–15: 360°; 15–22: 360°; total 1080° = 3 full turns.** (An unsigned
  sum reads 1209.96° because it adds the t=19 −Y key as +65°; the
  signed sum is 1080°.) Since sm0 is the root, all descendants inherit
  the rotation — the whole claw spins as one rigid assembly about Y.
- **PANI — ONLY sm3 (`Line01`, the inner arm, child of sm2) translates,
  Y only, ABSOLUTE positions** (see the correction below). Y values
  (oof units; 1 unit = 0.20 m): t=0/1: 0; t=2: −21.565; t=3/4: +1.114;
  t=5: −21.119; t=6: −2.096; t=7/8: 0; t=9: **+36.510**; t=10: −2.038;
  t=11/12: +17.232; t=13: −21.923; t=14: −2.595; t=15/16: 0;
  **t=17–21: −20.569 (hold, 5 frames)**; t=22: 0. Range
  **−21.923…+36.510 oof units = −4.38…+7.30 m** (total travel ≈ 11.7 m).
  X and Z are 0 at every frame. sm0, sm1, sm2, sm4, sm5, sm6 have ZERO
  position keys. The pattern is a violent pump, not a smooth slide.
- Submodel tree: sm0 Line02 root, parent −1, offset (0,0,0), 30 faces;
  sm1 Rectangle01 parent 0 offset (17.19,−9.55,−4.36), 32 faces; sm2
  Rectangle02 parent 1 offset (9.70,14.84,2.16), 7 faces; sm3 Line01
  parent 2 offset (3.88,−12.58,0.03), 26 faces; sm4 Box06 parent 0
  offset (0.43,−16.99,−6.00); sm5 Box05 parent 0 offset (0.43,2.52,−6.00);
  sm6 Line03 parent 0 offset (0,−20.01,0). Chain offset of sm3 =
  (30.765,−7.293,−2.170) oof units = (6.153,−1.459,−0.434) m.

### The level script

`level1.cpp` (DarkCort `D:\DesLevelObj-master\source_libraries\descent3\scripts\level1.cpp`,
MD5 `ca0fb0fb8b24f92dec16e90eff018051`). `Object_names`: [13]
LeftConsoleSwitch, [14] LeftSecondaryDataC, [15] RightConsoleSwitch,
[16] RightSecondaryData, [17] PrimaryLoginSwitch, [18] PrimaryDataClaw
(63 names). Engine side: `DallasFuncs.cpp` L1894–1901 —
`aObjPlayAnim(objref, startframe, endframe, cycletime, looping)` calls
`Obj_SetCustomAnim(...)`: it plays a frame range of the object's own
.oof RANI/PANI tracks over `cycletime` seconds. The .oof tracks ARE the
animation; the script only triggers frame ranges.

Touch (script 004 "Primary Switch Activated", flag 1, one-shot):
PrimaryLoginSwitch [17] 0–7 @ 4 s, PrimaryDataClaw [18] 0–7 @ 3 s,
timer 6 s id 0. Timer continuations (script 007 "Primary Console
Timers", claw alone; the console does not move again): id 0 → claw
7–15 @ 3 s, timer 6 s id 1; id 1 → claw **0–7 replay** @ 3 s, timer
6 s id 7; id 7 → claw 15–22 @ 4 s, timer 4 s id 2; id 2 → enables
Matcen_indexes[0] + HUD message (no claw call). Chain order (by timer
id): touch → 7–15 (t+6) → **0–7 replay (t+12)** → 15–22 (t+18) →
matcen enabled (t+22). Total claw motion per touch: 3 + 3 + 3 + 4 =
**13 s** over a ~22 s wall-clock span. (Left/Right: 3 + 3 + 4 = 10 s
over ~16 s — no replay.)

Frame→time mapping (`ai_do_animation`, AImain.cpp): `anim_frame`
advances linearly from `from` to `to` over `cycletime`, so frame f in
segment [s,e] over C seconds is reached at τ = (f−s)/(e−s) × C. The
claw uses the EXACT mapping (the console DLL's t = f × C/8 is ~12%
fast vs D3's exact mapping).

### Our side — present, exact position, STATIC (before this job)

- Live .sp (re-run on DarkCort): MD5
  `28ed89b315efa54709b936f49c3e8aea` (27,934,291 B, 21,132 commands),
  Cmd 17 `entity_mine_21` at cmd_idx 15736.
- `.overload` (407 entities): 3 PROP / `N0000_MINE` entities,
  `properties.index = "21"`, at EXACTLY the D3 positions (d ≤ 0.01 m):
  LeftSecondaryDataC GUID `2d6b4d52` (719.32, 38.07, 394.57) seg 0;
  RightSecondaryData GUID `6dffa891` (719.32, 38.07, 507.78) seg 762;
  PrimaryDataClaw GUID `3a287774` (825.21, 27.92, 451.17) seg 734.
  3 console mine_30 props at exact D3 positions (GUIDs `3f27eb96`,
  `4ff80925`, `366d1f03`, segs 766/758/755). PrimaryLoginSwitch console
  GUID `366d1f03` at (800.93, 23.33, 451.18), seg 755; console→claw
  distance 24.71 m (all three pairs). The trigger fires TWICE for the
  Primary (two boxes, guids 333 + 334, same position/seg 755) — the
  `s_activated` guard makes the second a no-op.
- Poc bundle (live, UnityPy): `entity_mine_21` = 1 GameObject, 1 child
  (`_stump` collider stub), mesh `mesh_prop_dataclaw` (4 submeshes);
  `entity_mine_30` = 2 children (moving_sm1 + _stump). Claw static in
  our build; zero GameMod code references mine_21/dataclaw.

## Corrections found during this job (recorded, not hidden)

### 1. PANI values are ABSOLUTE positions, not deltas

The earlier Phase 0 note called the PANI values deltas; that wording
was wrong. Proof: polymodel.cpp L2626–2627 — the runtime lerps between
consecutive frames' `keyframe_pos` (`mod_pos = keyframe_pos[current_frame]
+ (keyframe_pos[current_frame+1] − keyframe_pos[current_frame]) ×
normal_state_time`); the raw values return to 0 at frames 7/15/22; a
cumulative sum would end at −20.2 m (the arm would never come home);
and the scanner's own docstring says "RANI angles are DELTAS
(accumulate); PANI positions are ABSOLUTE." The derived keyframe
tables were built from the raw absolute values and are correct — only
the prose label was wrong. The console precedent agrees (console sm1
raw PANI Z −3.237 oof units at t=5..7 equals exactly the DLL's
−0.6474 m slide). `DataClawMotion.cs` documents this correction.

### 2. Shared prefab — the other two claws have no separate prefab

`entity_mine_21` is ONE prefab placed THREE times by the .sp (Left
room 0, Right room 89, Primary room 82). The Tier 2 re-export gives
all three instances the moving children; pilot scope (Primary ONLY
animates) is enforced by the DLL gate, not by separate prefabs. The
prompt's "other two claws' prefabs are untouched (still single-child)"
rests on a false premise and was NOT followed literally — the verifier
checks the Left/Right instances get no animator instead (the gate
excludes them: their consoles are ~78 m from the Primary console, so
a 5 m position gate is unambiguous).

### 3. Rotation angles are whole-degree roundings of the raw .oof values

The .oof RANI angles are integers in 65536ths of a turn, so "75°" is
really 74.9982°, "155°" is 154.9980°, etc. The exact cumulative total
is 1079.9725°, not 1080°. The source uses the whole-degree roundings
(per-keyframe error ≤ 0.002°, cumulative 0.0275° — invisible, ~3 mm
at 6 m radius) so the rounded total lands exactly on the rest pose
(1440°). The verifier compares the angles with a 0.05° tolerance and
states why.

## Phase 1 — Tier 2 poc re-export (converter commit `59109ab`)

- Export script `tools/export_dataclaw_meshes.py` (modeled on
  `export_switch_meshes.py`; flatten transform identical: world vert =
  (local + chain offset) × 0.20, uv=(u,−v), fan triangulation, Newell
  winding check). Outputs in
  `poc-vanilla/unity_project/Assets/Meshes/`:
  `prop_dataclaw_moving_sm0_mesh_data.json` (submodels 0/1/2/4/5/6,
  pivot sm0 chain offset (0,0,0); 434 verts, 212 tris, 3 submeshes:
  datamainsupport/dataclasp/greycap) +
  `prop_dataclaw_moving_sm3_mesh_data.json` (submodel 3 only, pivot =
  chain_offset(sm3); 102 verts, 50 tris, 2 submeshes: dataclawhand/
  greycap) + `prop_dataclaw_manifest.json`. **Partition check PASS:
  212+50 = 262 tris == static `prop_dataclaw_mesh_data.json` (536
  verts, 262 tris); combined bounds identical to the static mesh.**
  Static JSON NOT overwritten (kept as control/rollback).
- `moving_sm3` parent-relative position = chain_offset(sm3) −
  chain_offset(sm0) = **(6.1530, −1.4586, −0.4339) m** (NOT sm3's own
  .oof offset, because sm1/sm2 have no transforms of their own — their
  geometry is merged into moving_sm0).
- `_stump` is **bounds-exact** (centre (3.0332, −0.1851, 0.0000), size
  (12.2561, 19.5649, 6.1897)) — UnityPy-verified against the live
  static prefab's BoxCollider, NOT the manifest's +0.05 values, so the
  re-export preserves the flight-verified collider exactly.
- `SetupPropAssets.cs` (local copy verified MD5-identical to DarkCort's
  before editing, `68797f2bdd1d55345a363a6f7029d6ff`; file is CRLF,
  edits via `~/workspace/flight-video/edit_setuppropassets.py`): added
  `DataclawMineIndex = "21"` constant; removed dataclaw from
  `ModelToMineIndex` and from `SolidModelKeys`; added
  `BuildDataclawPrefab("dataclaw", DataclawMineIndex,...)` after
  `BuildConsoleSwitchPrefab`; added DataclawMineIndex to the bundle-tag
  array; added the `BuildDataclawPrefab` function (mirrors
  `BuildConsoleSwitchPrefab`, no static part, root layer 11 with NO
  MeshFilter/MeshRenderer, two moving children + `_stump`). Edit is
  brace/paren-balanced. Uploaded to DarkCort (MD5
  `27214e076057309e9bb5551bd61a463c`).
- Unity headless build succeeded (Unity 2017.4.10f1, command from
  `unity_setup_switches3.log`): `[Props] Built entity_mine_21 (D3
  dataclaw dataclaw, Tier 2, no static mesh; moving x2 536 verts, 262
  tris total)` and `[Props] SetupAndBuild completed successfully.`
  Build output lands at `C:\ProgramData\Revival\Overload\d3_poc_vanilla\windows\poc`
  (the build-output SRC, NOT a game destination — the live poc was
  untouched).
- **Staged poc: `C:\Users\admin\staging\dataclaw-primary\poc`,
  6,930,324 B, MD5 `e02bc2991991297834f8cbb4ed84e7ad`.** Live poc MD5
  `6f5c2c8a66dbd1b01e22507e5b3ab837` (unchanged; SHA-256 `f660ca9b`
  per the glass-wrap build).
- UnityPy verification ALL PASS (`tools/check_dataclaw_staged.py` on
  the staged copy): entity_mine_21 exactly 1 GameObject; root has NO
  MeshFilter/MeshRenderer; children `['_stump', 'moving_sm0']`;
  moving_sm0 localPosition (0,0,0), mesh
  `mesh_prop_dataclaw_moving_sm0`; moving_sm0 children
  `['moving_sm3']`; moving_sm3 localPosition (6.153, −1.4586,
  −0.4339), mesh `mesh_prop_dataclaw_moving_sm3`; _stump BoxCollider
  centre/size match the live values exactly; entity_mine_30 (console)
  unchanged (children `['_stump', 'moving_sm1']`, root mesh
  `mesh_prop_consoleturnonswitch`); entity_mine_14 greybarrel +
  entity_mine_18 lev0orbottube unchanged. GameObjects: 242 (vs 240
  live — the 2 new moving children).
- Robot check (`tools/check_dataclaw_robots.py`): first attempt FAILED
  all 17 — the check was wrong (it compared the prefab YAML `m_Script`
  fileID −1684684606, but in the built bundle the script reference is
  an internal PathID, m_FileID 0). Corrected to compare the
  MonoBehaviour's `m_Script` PathID against the live bundle: **ALL 17
  PASS** (each robot prefab has exactly one MonoBehaviour →
  MonoScript, PathID −7133361219003412619, identical to live).
- Churn handling: the Unity build dirtied 572 files in
  `poc-vanilla/unity_project/` (re-serialization churn). Staged only
  the dataclaw files + `SetupPropAssets.cs` +
  `entity_mine_21.prefab` (+ the 5 probe/check scripts) — 28 files,
  1787 insertions, 30 deletions — then restored the rest with
  `git checkout -- poc-vanilla/unity_project/`.
- **Commit + push DONE: converter commit `59109ab`** ("DataClaw
  Primary animation Phase 1: Tier 2 poc re-export of entity_mine_21
  (moving_sm0 + nested moving_sm3), staged poc only"), branch
  `test/hole-cutting-fix`, 520b498..59109ab.

## Phase 2 — ConsoleMotion-shaped DLL patch (OLMod commit `d5dcdc0`)

- Keyframe tables generated by `tools/dataclaw_keyframes.py` from the
  raw .oof RANI/PANI keys (compression rule: keep a key if its value
  differs from the previous kept key, or if it is the last key at the
  current value before a change — the hold-end pin, without which the
  sampler would start a move a frame early; equivalent to per-frame
  keyframes). **Rotation track: 26 keys, cumulative 0→1440°** (seg1
  0–360, seg2 360–720, replay 720–1080, seg3 1080–1440; the seg-3 dip
  1195→1130 at T=19.71–20.29 is D3 data — frame 19 = 770° < frame 18 =
  835°). **dY track: 27 keys** (absolute offsets, range
  −4.3846…+7.302 m; returns to 0 at every segment end; seg 3 holds
  −4.1138 m from T=19.14 to T=21.43, then returns to 0 by T=22).
  Sanity: each segment ends at a multiple of 360°; dY starts/ends at 0.
- `GameMod/DataClawMotion.cs` (MD5 `793c11e603e8a33e0f204dad309b0220`
  at write time; a comment-only edit followed — see below). Structure
  mirrors ConsoleMotion.cs: `[HarmonyPatch(typeof(TriggerBase),
  "OnTrigger")] TriggerBase_OnTrigger_DataClawMotion` (fire-condition
  replication, `FindConsoleCarrier` moving_sm1 within 2.0 m, Primary
  gate: distance to (800.93, 23.33, 451.18) < 5.0 m,
  `FindClawCarrier` nearest moving_sm0 within 30 m, `s_activated`
  keyed by claw carrier instance ID, fail-open try/catch) +
  `DataClawMotion: MonoBehaviour` (kDuration 22.0 s; kRotTimes/
  kRotAngles 26 keys; kDyTimes/kDyValues 27 keys; Start finds
  moving_sm0 → moving_sm3, records m_sm3Base; Update:
  `m_sm0.localRotation = AngleAxis(SampleFloat(...), Vector3.up)`,
  `m_sm3.localPosition = m_sm3Base + (0, SampleFloat(...), 0)`;
  latches at 22 s and disables itself). No light (the claw has none
  in D3). Documents the PANI-absolute correction and the matcen-enable
  finding.
- `GameMod.csproj` updated: `<Compile Include="DataClawMotion.cs" />`
  added after ConsoleMotion.cs (line 146).
- Build: MSBuild 17 at `C:\Program Files (x86)\Microsoft Visual
  Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe` (found via
  vswhere; `where MSBuild.exe` finds nothing; dotnet 8.0.421 is present
  but the project is .NET Framework). Restore: succeeded, 0 warnings,
  0 errors. Rebuild (Release): succeeded, **0 errors, 2 warnings —
  CS0162 in GuidebotSteering.cs:2754 and CS0414
  MPLevelSelect.filterNotFound, both pre-existing at HEAD and within
  the allowed set**. `GuidebotSteering.cs` is NOT modified in the
  working tree, so the DLL contains exactly the matcen baseline +
  DataClawMotion.
- **Staged DLL: `C:\Users\admin\staging\dataclaw-primary\GameMod.dll`,
  1,945,088 B, MD5 `7059dce0fc8c1c77c5f0c3707c8ba61f`.** (First build
  was `37e8b765fcd9b964468ac556bf192f29`; a comment-only source edit
  — the whole-degree rounding note — changed the DLL bytes, so the
  final staged DLL is the rebuild `7059dce0…`.) String checks confirm
  the code is in the DLL (UTF-8 metadata: "DataClawMotion" 1,
  "TriggerBase_OnTrigger_DataClawMotion" 1; UTF-16LE literals:
  "Primary claw activated" 1, "moving_sm0" 2, "moving_sm3" 3,
  "DataClawMotion" 5).
- **Commit + push DONE: OLMod commit `d5dcdc0`** ("DataClaw Primary
  animation Phase 2: ConsoleMotion-shaped DLL patch (moving_sm0 spin
  + moving_sm3 pump, D3 segments 0-7/7-15/replay/15-22, staged only)"),
  branch `guidebot-combined`, 66aee23..d5dcdc0. OLMod HEAD was still
  66aee23 at commit time (the concurrent GuideBot seg-1389 job has
  NOT committed yet); `GuidebotSteering.cs` and its verifier were
  never touched.

## Phase 3 — verifier (converter commit `14de9ce`)

`tools/verify_dataclaw_primary.py` + `tools/verify_dataclaw_primary_harness.cs`
(+ `tools/dataclaw_oof_scan.py` and `tools/dataclaw_keyframes.py`,
the .oof scanner and keyframe generator the verifier depends on).
7 sections: (1) poc prefab via `tools/check_dataclaw_staged.py`;
(2) robots via `tools/check_dataclaw_robots.py`; (3) DLL source
(HarmonyPatch present, kDuration 22.0, .csproj lists the file,
no reference to GuidebotSteering.cs, source keyframe tables match
the .oof-derived tables, .oof MD5 check); (4) harness (shipped tables
vs .oof-derived within tolerance, duration 22.0, gate primary
(800.93,23.33,451.18) / 5.0 m / 30.0 m, FrameCycle sequences vs the
Python `sim_rule` reference — exact integer-ms arithmetic, `step =
ms // 70`, full sequence comparison transition-for-transition, and
chute waypoints vs GuidebotSteering.cs); (5) matcen-enable finding
(re-verifies trigger 334 → ACTIVATE_MATCEN delay 22.0 → MATCEN key
322 from the .overload, AND asserts the staged DLL does NOT contain
"ActivateMatcen" in UTF-16LE); (6) level intact (live .sp MD5 still
`28ed89b315efa54709b936f49c3e8aea`, 27,934,291 B; 3 mine_21 + 3
mine_30 props at D3 positions, d ≤ 0.02 m; live DLL MD5 still
`294b5aa250189aa49bb67438fc43c64c`); (7) staged == built (poc MD5,
DLL MD5 vs bin\Release).

First run: 24 PASS, 4 FAIL — **all 4 were verifier/harness bugs, not
product bugs**, fixed in the verifier/harness and re-run (never edited
to make it pass — each fix is a genuine correction, disclosed here):
(1) rotation-angle tolerance — the expected tables use the exact raw
65536ths values (74.9982°) while the source uses whole-degree
roundings (75°); fixed with a 0.05° rotation tolerance (cumulative
error 0.0275°). (2) live .sp MD5 — the check compared the full hash
to the 8-char prefix "28ed89b3"; fixed to the full hash
`28ed89b315efa54709b936f49c3e8aea` (the .sp was unchanged — the
prefix matched). (3) harness used type name
`GameMod.GuidebotSteering`, which does not exist — the chute field
lives in `GameMod.Robot_DoPathfindMovement_GuidebotSteering`
(GuidebotSteering.cs L372). (4) FrameCycle max_step — the check
demanded ≤ 1 for all cases, but the wrap cases legitimately jump
count−1 on wrap (pillar 7, datapani 3); only ping-pong needs ≤ 1.

**Final run: 40 PASS, 0 FAIL. Full output:**

```
== 1. poc prefab (staged) ==
staged C:\ProgramData\Revival\Overload\d3_poc_vanilla\windows\poc -> C:\Users\admin\staging\dataclaw-primary\poc (6930324 B)
GameObjects: 242, named: 242
PASS entity_mine_21: exactly 1 GameObject (found 1)
PASS entity_mine_21 root has NO MeshFilter (no static mesh)
PASS entity_mine_21 root has NO MeshRenderer
  entity_mine_21 children: ['_stump', 'moving_sm0']
PASS entity_mine_21 children == ['_stump', 'moving_sm0'] (got ['_stump', 'moving_sm0'])
PASS moving_sm0 localPosition == (0,0,0) (got {'x': 0.0, 'y': 0.0, 'z': 0.0})
PASS moving_sm0 mesh == mesh_prop_dataclaw_moving_sm0 (got mesh_prop_dataclaw_moving_sm0)
  moving_sm0 children: ['moving_sm3']
PASS moving_sm0 children == ['moving_sm3'] (got ['moving_sm3'])
PASS moving_sm3 localPosition == (6.153, -1.4586, -0.4339) (got {'x': 6.1529998779296875, 'y': -1.4586000442504883, 'z': -0.43389999866485596})
PASS moving_sm3 mesh == mesh_prop_dataclaw_moving_sm3 (got mesh_prop_dataclaw_moving_sm3)
PASS _stump has a BoxCollider
PASS _stump centre == (3.0332, -0.1851, 0.0) (got {'x': 3.0332000255584717, 'y': -0.1851000040769577, 'z': 0.0})
PASS _stump size == (12.2561, 19.5649, 6.1897) (got {'x': 12.256099700927734, 'y': 19.564899444580078, 'z': 6.189700126647949})
PASS entity_mine_30: exactly 1 GameObject (found 1)
  entity_mine_30 children: ['_stump', 'moving_sm1']
PASS entity_mine_30 children unchanged == ['_stump', 'moving_sm1'] (got ['_stump', 'moving_sm1'])
PASS entity_mine_30 root mesh unchanged == mesh_prop_consoleturnonswitch (got mesh_prop_consoleturnonswitch)
PASS entity_mine_14: exactly 1 GameObject (found 1)
PASS entity_mine_14 mesh unchanged == mesh_prop_greybarrel (got mesh_prop_greybarrel)
PASS entity_mine_18: exactly 1 GameObject (found 1)
PASS entity_mine_18 mesh unchanged == mesh_prop_lev0orbottube (got mesh_prop_lev0orbottube)

RESULT: ALL STAGED-POC CHECKS PASSED
PASS check_dataclaw_staged.py ALL PASS on C:\Users\admin\staging\dataclaw-primary\poc

== 2. robot prefabs (staged poc vs live) ==
PASS entity_enemy_GruntA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_DroneA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_RecoilB: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_BladesA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_RecoilA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_ClawbotA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_ClawbotB: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_DroneB: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_HulkA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_HulkB: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_TeleporterA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_ViperA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_ViperB: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_CannonB: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_Boss2: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_DetonatorA: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])
PASS entity_enemy_Swatter: staged=('mono', [(-7133361219003412619, 'MonoScript')]) live=('mono', [(-7133361219003412619, 'MonoScript')])

RESULT: ALL 17 ROBOT PREFABS VERIFIED (MonoBehaviour -> MonoScript, identical to live)
PASS check_dataclaw_robots.py ALL 17 PASS on C:\Users\admin\staging\dataclaw-primary\poc

== 3. DLL source ==
PASS DataClawMotion.cs exists
PASS HarmonyPatch on TriggerBase.OnTrigger
PASS kDuration 22.0 s in source
PASS GameMod.csproj lists DataClawMotion.cs
PASS DataClawMotion.cs does not reference GuidebotSteering.cs
PASS dataclaw.oof MD5 9ac74d62b794f0d56600bc8f8a3b5525
  expected ROT: 26 keys, 0..1440 deg
  expected DY: 27 keys, range -4.3846..7.3019 m
PASS expected total rotation 1439.9725 deg (1440 within 0.05 deg; raw 65536ths rounding)
PASS expected dY starts and ends at 0
PASS source kRotTimes matches expected (26 keys)
PASS source kRotAngles matches expected (26 keys)
PASS source kDyTimes matches expected (27 keys)
PASS source kDyValues matches expected (27 keys)

== 4. harness (shipped DLL tables + gate + regressions) ==
PASS csc.exe: C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe
PASS harness compiled: C:\Users\admin\staging\dataclaw-primary\dataclaw_harness.exe
ROT times=0.0000,0.4286,1.2857,1.7143,2.5714,3.0000,6.0000,6.3750,7.5000,7.8750,8.6250,9.0000,12.0000,12.4286,13.2857,13.7143,14.5714,15.0000,18.0000,18.5714,19.1429,19.7143,20.2857,20.8571,21.4286,22.0000 angles=0.0000,75.0000,75.0000,230.0000,230.0000,360.0000,360.0000,480.0000,480.0000,590.0000,590.0000,720.0000,720.0000,795.0000,795.0000,950.0000,950.0000,1080.0000,1080.0000,1170.0000,1170.0000,1195.0000,1130.0000,1185.0000,1310.0000,1440.0000
DY times=0.0000,0.4286,0.8571,1.2857,1.7143,2.1429,2.5714,3.0000,6.3750,6.7500,7.1250,7.5000,7.8750,8.2500,8.6250,9.0000,12.4286,12.8571,13.2857,13.7143,14.1429,14.5714,15.0000,18.5714,19.1429,21.4286,22.0000 values=0.0000,0.0000,-4.3130,0.2228,0.2228,-4.2238,-0.4192,0.0000,0.0000,7.3020,-0.4076,3.4464,3.4464,-4.3846,-0.5190,0.0000,0.0000,-4.3130,0.2228,0.2228,-4.2238,-0.4192,0.0000,0.0000,-4.1138,-4.1138,0.0000
DURATION 22.0000
GATE primary=800.9300,23.3300,451.1800 gate_radius=5.0000 claw_radius=30.0000
FRAMECYCLE matcen N=24 pingpong=1 duration=3.43 transitions=47 max_step=1 seq=0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,22,21,20,19,18,17,16,15,14,13,12,11,10,9,8,7,6,5,4,3,2,1,0,1
FRAMECYCLE pillar N=8 pingpong=0 duration=2.00 transitions=28 max_step=7 seq=0,1,2,3,4,5,6,7,0,1,2,3,4,5,6,7,0,1,2,3,4,5,6,7,0,1,2,3,4
FRAMECYCLE datapani N=4 pingpong=0 duration=2.00 transitions=28 max_step=3 seq=0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,3,0
CHUTE count=8 waypoints=458.0000,52.0000,540.0000;466.0000,50.5000,543.5000;474.0000,47.5000,547.0000;482.0000,45.0000,551.0000;490.0000,45.0000,554.5000;498.0000,46.5000,558.5000;506.0000,49.5000,562.5000;514.0000,52.0000,566.5000
PASS harness exit 0 on staged DLL
PASS shipped kRotTimes matches expected (26 keys)
PASS shipped kRotAngles matches expected (26 keys)
PASS shipped kDyTimes matches expected (27 keys)
PASS shipped kDyValues matches expected (27 keys)
PASS shipped duration 22.0 s
PASS shipped gate primary == (800.93, 23.33, 451.18)
PASS shipped gate_radius 5.0 m
PASS shipped claw_radius 30.0 m
PASS FRAMECYCLE matcen: 47 transitions, max_step 1, seq == reference
PASS FRAMECYCLE pillar: 28 transitions, max_step 7, seq == reference
PASS FRAMECYCLE datapani: 28 transitions, max_step 3, seq == reference
PASS shipped chute == GuidebotSteering.cs (8 waypoints, seg-8 chute intact)

== 5. matcen-enable finding (.overload wiring) ==
PASS trigger 334 -> ACTIVATE_MATCEN (key 387), delay 22.0 s
PASS ACTIVATE_MATCEN targets MATCEN key 322 at [742.209716796875, 54.09999389648438, 451.17636718750003] (m_active_at_start False, RECOILB, max_alive 4)
PASS staged DLL does NOT contain ActivateMatcen (no duplicate of the .sp wiring)

== 6. level intact (live .sp untouched) ==
PASS live .sp MD5 28ed89b315efa54709b936f49c3e8aea, 27934291 B (unchanged)
PASS mine_21 props: 3 (Left, Right, Primary)
PASS mine_30 props: 3 (Left, Right, Primary)
PASS PrimaryDataClaw at D3 position (d=0.01 m)
PASS PrimaryLoginSwitch at D3 position (d=0.01 m)
PASS live DLL MD5 294b5aa250189aa49bb67438fc43c64c (unchanged, matcen ping-pong build)

== 7. staged == built ==
PASS staged poc MD5 == build-output poc MD5 (e02bc2991991297834f8cbb4ed84e7ad)
PASS staged DLL MD5 == bin\Release\GameMod.dll MD5 (7059dce0fc8c1c77c5f0c3707c8ba61f)

RESULT: 40 PASS, 0 FAIL
RESULT: ALL CHECKS PASSED
```

- **Commit + push DONE: converter commit `14de9ce`** ("DataClaw
  Primary animation Phase 3: verifier (poc prefab + DLL timings +
  matcen/pillar/datapani + seg-8 chute regressions, 40 checks, ALL
  PASS) + harness + .oof scanner/keyframe generator"), branch
  `test/hole-cutting-fix`, 59109ab..14de9ce.

## The matcen-enable finding (reported, NOT implemented)

The D3 script's final step (timer id 2, T+22) enables a matcen.
Proven from the `.overload` (not a guess): the Primary console's
second trigger box (guid 334, seg 755) links to a SCRIPT
ACTIVATE_MATCEN (key 387, **delay 22.0 s**) targeting the MATCEN
entity (key 322) at (742.21, 54.10, 451.18), `m_active_at_start:
False`, spawn type RECOILB, max_alive 4. **The converter ALREADY
wired this into the .sp** — the D3 timer-id-2 step is the .sp's
trigger-334 ACTIVATE_MATCEN link. The DLL does NOT implement it and
must not duplicate it (verified: the staged DLL contains no
"ActivateMatcen" in any encoding). The other trigger box (guid 333)
links to DOOR_LOCK + FORCEFIELD_DISABLE + 3 COMM_MESSAGEs (delays
0/18/22, special_index 4/8/9); the Left (399) and Right (400)
triggers link only to 2 COMM_MESSAGEs each. Whether the matcen
actually spawns in our build at T+22 is a flight observation, not a
DLL question.

## What to look for in flight (after Jason's go + deploy)

1. Touch the Primary login console (room 87, (800.93, 23.33,
   451.18)) — the console paddles animate (ConsoleMotion, 4 s; first
   flight proof of that patch too) and the Primary claw (room 82,
   visible through the windows) spins 360° over 3 s.
2. The claw keeps going on timers: 7–15 @ 3 s at t+6, **0–7 replay**
   @ 3 s at t+12, 15–22 @ 4 s at t+18 — 13 s of motion over ~22 s —
   with the inner arm pumping in Y (−4.38…+7.30 m) throughout, and
   ends at rest (0° / 0 m). Note the seg-3 dip: the spin briefly
   reverses (1195°→1130°) around T=19.7–20.3 — that is D3 data, not a
   bug.
3. The Left and Right claws must NOT animate (they stay static — the
   DLL gate is Primary-only). If either moves, the gate is wrong.
4. At T+22 the matcen at (742.21, 54.10, 451.18) activates (RECOILB,
   max 4) — the .sp wiring, not the DLL.
5. Regression: matcen disc shimmer (ping-pong, 3.36 s, no seam);
   pillar/datapani unchanged; GuideBot seg-8 chute unchanged.

## Staged artifacts (deploy needs Jason's go)

- Staged poc: `C:\Users\admin\staging\dataclaw-primary\poc`,
  6,930,324 B, MD5 `e02bc2991991297834f8cbb4ed84e7ad`
- Staged DLL: `C:\Users\admin\staging\dataclaw-primary\GameMod.dll`,
  1,945,088 B, MD5 `7059dce0fc8c1c77c5f0c3707c8ba61f`
- Live DLL still `294b5aa2` (matcen ping-pong build); live poc still
  MD5 `6f5c2c8a66dbd1b01e22507e5b3ab837`; live L1.sp still
  `28ed89b315efa54709b936f49c3e8aea`. The staged DLL is built on the
  matcen baseline (66aee23 + DataClawMotion only) — it contains the
  matcen shimmer, so deploying it does not regress that.

## Commits

- Converter `test/hole-cutting-fix`: `59109ab` (Phase 1, poc
  re-export) + `14de9ce` (Phase 3, verifier + harness + scanner +
  keyframe generator)
- OLMod `guidebot-combined`: `d5dcdc0` (Phase 2, DataClawMotion.cs +
  GameMod.csproj)
- Report: this file (OLMod `docs/reports/dataclaw-primary-animation-2026-11-29.md`)

## Action Split Footer

- **You:** deploy decision (poc + DLL to live — the staged DLL is
  built on the matcen baseline, so it carries the shimmer too), then
  fly with the list above.
- **Coding agent:** none — this job is done; no further coder work.
  (The concurrent GuideBot seg-1389 job is separate and untouched.)
- **Muse:** verify the deploy hashes on disk after Jason's go (live
  poc + live DLL == staged hashes above), then the flight list.
