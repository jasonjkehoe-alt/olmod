# GuideBot DLL steering — overnight job (Dec 2, 2026)

**STAGE ONLY — nothing deployed to the live game.**

## Verdict (read this first)

- **(a) seg-87 fix: MERGED + sim-verified.** Cherry-picked `1bc6294` (not a full
  merge — see below). Baseline STUCKs at seg 87; fix REACHES seg 828 from
  both starts (4/4 sim flags True).
- **(b) 268/269: the 268 stall is FIXED, the 269 stall REMAINS.** The tower
  chute threads the north-interior entry and the bot passes the old wedge
  point (572.21, 34.5, 393.55) into seg 269 (idx 86). It then stalls in 269
  at (583.9, 35.8, 390.26) against the north wall. The 269→270 leg is sealed
  for steering (fine A* no-path + 5 failed sim trials). **The bot does not
  reach the key.** The fix for 269 needs a different layer (route / nav-data),
  not more waypoints.
- **(c) Stuck recovery: BUILT, activates, fails safe — does not free the
  observed stalls.** It tries alternatives (climb + back-off at the 1360
  pocket, 2 activations) but the pockets are sealed; at 268/269 it never
  fires (the chute owns the leg). It breaks nothing.
- **(d) 1709: SEALED + blocked earlier.** The high route stalls at seg 1252
  (idx 4, ceiling, t=9.9) before ever reaching 1709 (idx 17). The 1709
  geometric seal stands (fine A* no-path + chunk-11 cliff wall at x=674.5 +
  sloped fin). No waypoint set shipped for 1709.

## Build / stage

- **Branch:** `guidebot-combined`
- **Commit:** `4373e61cdbe92a9542ccd8e15853b432753a1ea8`
  (on top of `bc2d36f` seg-87 cherry-pick, on top of `0af8148`)
- **Diff vs `bc2d36f`:** 1 file, **348 insertions, 0 deletions** —
  `GameMod/GuidebotSteering.cs` only. No door file, no FireDoor/flame code,
  no matcen code touched.
- **Build:** MSBuild Restore + Rebuild, `GameMod/GameMod.csproj`, Release —
  **SUCCEEDED**. Warnings only: CS0162 at `GuidebotSteering.cs(3351,21)`
  (pre-existing Fix D code, shifted by my insertions — not my code) and
  CS0414 in `MPLevelSelect.cs` (pre-existing, untouched file). Both in the
  acceptable set.
- **Staged DLL:**
  `C:\Users\admin\staging\door-guidebot-overnight\guidebot-dll\GameMod.dll`
- **SHA-256 (re-measured on disk, staged copy):**
  `3b8f4fd29febaffea1c647f734b5b83af8f7a021418a77b1ce4c73e9dd7eace1`
  (identical to the built DLL — the staged copy is the built binary).
- **Shipped source SHA-256** (`GuidebotSteering.cs`, re-measured):
  `53ccd38f201034b312e1f69ba9ecb2932f43c2fe7cbe4380a3eff4e2e545e7a3`
- **Report staged alongside the DLL** (this file) at
  `C:\Users\admin\staging\door-guidebot-overnight\guidebot-dll\guidebot-steering-2026-12-02.md`
  and in the OLMod tree at `docs/reports/guidebot-steering-2026-12-02.md`.

## Rollback (exact artifacts)

- **Live DLL is `67961266`** (DoorProbe3 build, deployed Dec 1 ~18:46).
  Nothing was deployed by this job, so the live game is untouched and no
  rollback is needed. If the staged DLL is ever deployed and must come out:
- **Backup:** `D:\covertd-prop-door-deploy-backup\GameMod.dll.14686a3e`
  (hash-verified live DLL backup). Restore by copying it back to both game
  folders (`C:\ProgramData\Revival\Overload\` and the Steam DLC folder).
- **Live .sp is `ab68b288`** (stay-fix); this job does not touch the .sp.

## What changed (file + line refs, final file, 3515 lines)

All in `GameMod/GuidebotSteering.cs`:

- **(a) seg-87 cherry-pick (`bc2d36f`, committed before this job's work):**
  `kSeg87ChuteWaypoints` (3 points) + `TrySeg87ChuteDestination` + the
  P0 Case B gate instrumentation. See the seg-87 report
  (`docs/reports/guidebot-seg87-fix-2026-11-29.md`).
- **(b) Tower-maze chute — `kTowerMazeWaypoints` L2285–2292 (5 points,
  north-interior route):**
  `(574, 34.5, 390.0)`, `(580, 34.5, 388.5)`, `(583, 35.5, 392.0)`,
  `(583, 35.5, 395.0)`, `(585.76, 35.57, 397.5)`.
  `TryTowerMazeDestination` L2312, stateful index `s_towerNextIndex` L2308,
  leg fields L2309–2310. Called from PrefixInner L720. Fires on forward
  legs only: 893→894, 894→268, 268→269, 269→270.
- **(c) Stuck recovery — state + constants L503–520** (`s_recovery*`,
  `kRecoveryNoProgressSeconds = 3.0`, `kRecoveryHoldSeconds = 5.0`,
  `kRecoveryCooldownSeconds = 10.0`, `kRecoverySpeedMax = 0.5`,
  `kRecoveryProgressDistance = 0.5`, `kRecoveryAimReach = 1.0`,
  `kRecoveryGiveUpDistance = 2.0`); `StuckRecoveryUpdate` call L593,
  definition L2381; `TryStuckRecoveryDestination` call L740, definition
  L2437. Called in PrefixInner after all chute checks, before the stock
  fallthrough; on a chute leg the chute owns the destination.

## Sim results (live-collision world, `live_L1_04d7de88.sp`, 83,373 tris)

Sim driver: `~/workspace/guidebot-stall/work/overnight/sim_overnight.py`
(parses all waypoint arrays FROM the shipped .cs; mirrors the DLL logic
including lift + lift-guard + resync + the stateful tower index + the
recovery state machine). Geometry assumption: the stay-fix live .sp
(`ab68b288`) is not on the VM; the sim uses `04d7de88` — the stay-fix
changed only DoorAnimating `stay_s` values, so the collision geometry is
identical. If that assumption is wrong, the sim results are void.

### (a) seg-87 — `seg87_sim_test.py` against the shipped .cs

| Run | Result |
|---|---|
| Baseline, entry start (438.6, 55.0, 502.0) | STUCK t=5.4 seg 87 at (440.34, 54.83, 504.01) |
| Baseline, stall-point start | STUCK t=5.0 seg 87, same point |
| Fix, entry start | **REACHED t=1.0 seg 828** at (444.35, 54.86, 507.66) |
| Fix, stall-point start | **REACHED t=0.8 seg 828** at (444.39, 54.86, 507.71) |

SUMMARY: `baseline_entry_stuck87=True baseline_stallpt_stuck87=True
fix_entry_reached828=True fix_stallpt_reached828=True` — 4/4.

### (b) Tower maze — live route (spawn→key, 188 legs, the route the live bot flies)

| Run | Result |
|---|---|
| Live route, tower chute + recovery (speed 8) | **STUCK t=69.5 seg 269 idx 86** at (583.9, 35.8, 390.26), aim (583, 35.5, 395.0), contact normal (0.21, −0.15, −0.97) — the north wall (z≈390.2, x 580.5–584.42). Recovery 0 activations (chute owns the leg). |
| Live route, no tower chute (baseline, from phase1) | STUCK seg 268 at (572.21, 34.5, 393.55) — the old wedge. |

The chute moves the stall from 268 (idx 85) to 269 (idx 86): the 268
entry is fixed, 269 remains. **The bot does not reach the key.**

Entry variations (sub-route 893→key, 106 legs, tower chute + recovery):

| Start | Speed 5 | Speed 8 | Speed 12 |
|---|---|---|---|
| 893 centre (realistic entry) | STUCK seg 269 | STUCK seg 269 | STUCK seg 269 |
| 894 centre (artificial — bot placed in the fin's near-field, clearance 0.598) | STUCK seg 268 | STUCK seg 268 | STUCK seg 268 |
| Old stall point (572.21, 34.5, 393.55) — already wedged | STUCK seg 268 | STUCK seg 268 | STUCK seg 268 |

The realistic entry (from 893) reaches 269 at every speed. A bot placed
already wedged in the pinch cannot escape (the chute cannot un-wedge it).

Tower trials that FAILED (all on the live route, speed 8 — each stalls in
268 unless noted):

- Staging W1 (573, 34.5, 395.5) → south lane: STUCK (572.12, 34.13, 393.78).
  The approach chord from 893's centre is blocked (sweep 0.022) and the
  fin's face slides every eastward push north into the pinch.
- Direct lane aim (577, 34.5, 394.5): STUCK (572.27, 33.92, 393.59).
- Climb-over (574, 36, 394.5): STUCK (572.16, 35.0, 393.48) — slides north
  into the pinch's north wall.
- Steep climb (572, 38, 394.5): STUCK (570.89, 36.27, 393.49) in 894 —
  ceiling at y≈36.5–37 (normal (0, −1, 0)) blocks the climb.
- North-interior (574, 390), (580, 388.5), (586, 395), 270: reaches 269
  (idx 86) then STUCK (587.36, 35.95, 392.14) — the direct southward move
  at x 586–587 is blocked by a structure at (587, 393).
- Same, with the 269 waypoints moved west to x=584: STUCK (586.25, 36.12,
  391.47) — the bot grazes the diagonal surface's west edge (x=584.42)
  and slides east.
- Same, with the 269 waypoints at x=583: STUCK (583.9, 35.8, 390.26) — the
  north wall (the shipped set; the furthest any trial got).
- West-around the north wall (575.5, 389), (575.5, 393), (583, 395):
  TIMEOUT t=240 seg 268 at (580.95, 35.3, 389.67) — oscillates at the
  doorway, never progresses.

Geometry (why the south lane is not the entry): fine A* (0.25 m grid,
clearance ≥ 0.60 = bot radius, 95,817 cells) from the 893→894 portal to
the south lane (577, 34.5, 394.5): **NO PATH**. The fin (x 571–573,
z 393–398, south tip at (570.59, 397.97)) + the pinch (clearance 0.01–0.19
at x 573–574, z 392.5–393.5) + the ceiling (y≈36.5) seal the entry to the
south lane. Fine A* (0.25 m, 142,557 cells) from the 268→269 doorway
(580, 388.5) to 270's centre: **NO PATH** — 269→270 is sealed for
steering at the bot's radius. 268/269 is a bottleneck: 268's only
neighbours are 894 and 269; 269's only neighbours are 270 and 268 —
there is no alternate route around the maze.

### (c) Stuck recovery — BFS low route (spawn→key, 188 legs)

| Run | Result |
|---|---|
| Baseline (chutes only) | STUCK t=65.2 seg 1360 idx 68 at (562.69, 50.87, 472.0), aim 1359's centre — the descent approach. (Note: the live world PASSES 1249; the 1249 stall was a dmesh-world artifact. The BFS route's first stall in the live world is 1360, not 1249.) |
| Recovery-only | STUCK t=73.4 seg 1360 idx 68, **2 recovery activations** (t=63.2 attempt 5/6 climb to (564.7, 52.9, 472.0); t=68.2 attempt 6/6 back-off to (560.7, 50.9, 472.0)) — attempts 1–4 raycast-blocked; neither frees the bot. |
| Tower-only | STUCK t=65.2 seg 1360 idx 68 (the tower chute is downstream; 1360 blocks first). |
| Tower + recovery | STUCK t=73.4 seg 1360 idx 68, 2 activations — same as recovery-only. |

The recovery activates and fails safe (falls back to stock + 10 s
cooldown, logs `[GuidebotSteering] stuck-recovery ...`), but it does not
free the 1360 pocket (all lateral rays blocked) or the 269 pinch (gated
off by the chute). The 1360 stall is a BFS-route-only gap: the descent
chute covers the live route's descent (1355→1354) but not the BFS
approach (1359→1354); the live bot does not take the BFS route.

### (d) 1709 — high route (1257→key, 60 legs, 16 cells enabled)

| Run | Result |
|---|---|
| Baseline | **STUCK t=9.9 seg 1252 idx 4** at (536.0, 66.9, 531.79), aim (536, 68, 520), contact normal (0, −1, 0) — a ceiling over the high lattice. Never reaches 1709 (idx 17). |
| Recovery | STUCK t=13.2 seg 1252 idx 4, **2 recovery activations** (t=7.9 attempt 6/6 back-off; t=11.2 NO clear alternative) — does not free the bot. |

1709 itself: sealed geometrically (from the earlier investigation —
fine A* 0.25 m no-path from (664, 69, 456) to 1708's centre; chunk-11
terrain cliff (vertical wall at x=674.5, y 67.5–75.5, z 368–669) + sloped
fin tri; the game's own route (reimplemented `FindShortestPath`,
backward BFS) includes 1709 at idx 77). No waypoint set shipped for
1709 — a fabricated one would be fiction. The high route is blocked
earlier at 1252 in any case, so 1709 is not the next problem on that
route.

## Verifier / harness results

- **seg-87 sim (`seg87_sim_test.py`, the sim the seg-87 verifier's §6
  runs): PASS 4/4** (see (a) above) against the shipped .cs.
- **Overnight sim matrix (`sim_overnight.py`):** 16 runs, results above.
  No run crashes; the recovery logs its activations; the tower chute
  serves waypoints in order (stateful index).
- **Full seg-87 verifier (`tools/verify_guidebot_seg87_steering_fix.py`):
  NOT re-run.** Its scope/commit checks assume the seg-87 fix is the
  only change; this job adds the tower chute + recovery on top, so those
  checks would fail on scope (not on function — the §6 sim passes).
  The seg-1389 verifier was not re-run either (the descent chute is
  untouched; the live-route descent still works — the live run passes
  1711's approach).

## What was NOT done and why

- **(b) 269→270 not fixed.** Sealed for steering (fine A* no-path +
  5 failed sim trials in 269). Needs a different layer — a route change
  (there is no alternate graph route: 268/269 is a bottleneck), a
  nav-data change, or a new mechanism. Not more waypoints.
- **(d) 1709 not fixed.** Sealed geometrically (A* no-path + cliff wall
  + fin); the high route is blocked earlier at 1252 (ceiling). The fix
  belongs to nav-data / the route, for Jason + the parallel converter
  job (Job 3, None-exemption). Note for Job 3: even with the 16 cells
  enabled, the high route stalls at 1252 (idx 4) before 1709.
- **Fix #4 (room-0 window link 1012↔750) NOT attempted.** Flight-gated;
  only Jason can do the pin-down flight.
- **No full merge of `guidebot-seg87-fix`.** A merge would have pulled 8
  UNRELATED commits (DataClaw, Trapdoor, Room79, CombinedProbe, matcen
  washout). Cherry-picked ONLY `1bc6294` onto `guidebot-combined`
  (`bc2d36f`, clean, no conflicts) so the diff contains only this job's
  change. Deviation noted here as required.
- **Descent chute NOT extended for the BFS 1360 leg.** The live bot flies
  the live route (which the descent chute covers); the BFS route is a
  tie-break variant. Extending the shipped seg-1389 fix's scope without
  a live-route need would be scope creep.
- **No live deployment.** Stage only, per the overnight brief.

## Flight owed (when the staged DLL is deployed)

The bot should now pass the old 268 wedge and stall in 269. Flight list:
1. Spawn, follow the bot to the tower complex; watch it pass the old
   wedge point (572.21, 34.5, 393.55) without stopping.
2. It should stall in seg 269 near (583.9, 35.8, 390.26), aiming south.
   Confirm the stall point matches (not the old 268 point).
3. Log should show the tower chute serving waypoints (no
   `[GuidebotSteering] stuck-recovery` lines are expected on the tower
   legs — the chute owns them).
4. The seg-87 fix: the bot should still pass seg 87→88→89→828 (unchanged
   behaviour, verified in sim).
5. The 1252/1709 high-route stalls are NOT flight-testable from the live
   route (the live bot does not take the high route); they are sim-only
   findings for the converter job.

## Proven vs. Open

- **Proven:** seg-87 fix works (sim 4/4). Tower chute threads the 268
  entry via the north interior (sim: bot reaches 269 at speeds 5/8/12
  from the realistic entry). 269→270 sealed for steering (A* + sim).
  1709 sealed geometrically (A* + wall). 1252 ceiling stall blocks the
  high route before 1709. Recovery activates + fails safe, frees no
  observed stall. Build clean (only pre-existing warnings). Diff is
  1 file, 348 insertions.
- **Open:** whether the game's live bot behaves as the sim predicts at
  268/269 (flight owed). Whether the 1360 BFS-route stall ever occurs
  live (the game computes the live route, not my forward BFS). The
  269→270 and 1709 fixes (different layer — route/nav-data, Jason's
  call). The room-0 window link (flight-gated).

## Action split

- **You (Jason):** flight-check the staged DLL when it's deployed (list
  above); decide the 269→270 and 1709 follow-up layer (route/nav-data —
  not more waypoints); the room-0 pin-down flight is still yours alone.
- **Coding agent:** (this job, done) — the tower chute + recovery are
  committed locally as `4373e61` and staged; no further code until the
  269/1709 direction is decided.
- **Muse:** verify the staged DLL hash on disk matches this report
  (`3b8f4fd2…`), confirm the live game is untouched (live DLL still
  `67961266`), and hand Jason the flight list above when the deploy
  happens.
