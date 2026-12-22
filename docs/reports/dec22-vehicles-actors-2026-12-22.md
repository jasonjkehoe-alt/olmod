# Grind class 9 — vehicles/actors + powerup matcens (Dec 22 2026)

## Flight / Bug Diagnosis Header
- **Log verified:** archived session log `D:\OverloadLogArchive\logs\output_log_20261221_224701_7b225d01.txt` (239.8 MB, 6,565,206 lines) read directly for the DoModeClaw item; live DLL before this job `37570470f8ee72ca244aaf1fb8525c3be643a57a71969a1c528fdc26c93e336c` (GuideBot legs deploy Dec 22 00:47). No flight log for this job yet — NOT flight-proven.
- **Trigger anchor:** DoModeClaw first NRE at log line 18142 during L3 (sidecar loaded line 12986); 504,739 DoModeClaw lines total in that session. Stack: `Robot.MaybePlayQueuedAnimation → DoModeClaw → DoAIModes → FixedUpdate`.
- **Control check:** verifier BAD CONTROL against pre-fix live DLL `37570470…` fails harness (MatcenProduction/ClawAnimGuard types absent, rc=1); mutated identity expectation fails identity check. Candidate passes both.
- **Proven vs. Open:** Proven on disk — census exact (below), identity table matches converter derivation, pure production decisions in built DLL, live smoke L1/L2/L10 FAILS: 0 with staged DLL, goals L1 6/6 L2 18/18. Open — everything runtime: no flight yet; exact null path inside MaybePlayQueuedAnimation not fully proven (guard + finalizer swallow); unemitted script-activation approximation (below).

## Census BEFORE (parse-level, all 15 SP, Dec 22)
Matcens: 85 emit / 27 unemitted / 112 total. Unemitted reasons: powerup_only 13, vehicle_only 12, empty 1, origin_unplaced 1.
Prod slots all matcens: enemy 128, powerup 44, vehicle 22, unknown 0.
- Powerup slots: 27 in unemitted + 17 dropped in 8 emitting matcens (L12 Matcen 1–6 Smart/Mega; L14 West Dock 4 slots; L14 Parts Room 7 slots). 22 distinct names; Shield 6, Smart 5, Mega 5, NapalmTank 3, Mystery 1, rest 1–2.
- Note: emit_reason `vehicle_only` can hide powerup slots (L13 Artillator1/2) — spawner scans ALL unemitted records.
- Vehicle slots 22: 16 unemitted (L2 chemical ×2, L4 trains/cars ×10, L13 Gunboy+ProxMine, L15 TNT ×2) + 6 dropped in emitting L6 Nomad matcens.
- >2 enemy slots: 6 matcens — L2 LowerInnerTowerMatC (4), L3 DatlinkMatcen (3), L13 Cargo Acc Matcen (3), L14 Emitter Room (3), L15 MatCen4 (3), L15 MatCen3 (3). Converter truncated to first 2 in D3 order (`converters/d3_logic.py:2468-2471`).
- Omitted placed: 73 total. Cargoship 18 (L9 17, L10 1), humangreen 9, Bird 6 (L14), Raptorbotlaying 4, Humanblue 4, L6HRock01 3, Covertcargoship 3, Minecart 3, Dr.sweitzer 2, CorpseTubbs 2, CryoFreezer 2, humanother 2, 14 singletons (RescueshipS, Rescueshuttlefloorbox, SweitzerActor, CrashedphoenixRobot, Tugship, L6HRock02/03, new medical frigate, " Tanker w/lt-maps", Capturedship, CorpseStinger, Lifttest, Datship, Medicalfrigate, Starrunnerreleaseclaw). Humans 15 (9+4+2) + Dr.sweitzer 2 + SweitzerActor 1.
- Carrier-texture prod types: 11 earmark rows (`converters/d3_data.py` ~2632–2811): nomad fast, rg unit, Shark, Sparky, old scratch, Spyhunter, Joshbot, Tailbot, Stormtrooperwhite, Stormtrooperred, thresher.

Per level (ENEMY/omit/camera/emit/unemitted): L1 60/0/0/1/0; L2 97/5/40/11/2; L3 126/5/0/2/0; L4 111/0/0/0/6; L5 13/0/0/3/0; L6 141/7/0/6/0; L7 108/2/3/0/0; L8 163/1/0/5/0; L9 123/20/0/0/0; L10 128/8/7/19/3; L11 137/3/15/0/0; L12 125/2/0/9/0; L13 179/13/9/15/7; L14 66/7/0/8/7; L15 154/0/12/6/2. Totals ENEMY 1731, omit 73, camera 86.

## What landed (DLL-only; deployed sidecars already carry full prods[])
New `GameMod/MatcenProduction.cs` + hooks. No converter change, no reconvert, no poc deploy.
- **Powerup spawner:** produces from unemitted records AND dropped powerup slots in emitting matcens. 43/44 slots have a pickup identity (21-name table re-derived from converter `resolve_overload_item_ex` / `player_pickup_identity` / `player_secondary_pickup_identity`); Mystery skipped loud (earmark). D3 timing: first at preprod + slot time, then postprod + next slot time, 1 s floor; per-slot max = alive bound, `max_alive_children` = matcen alive bound, `max_prod` = total-ever (incl. stock enemy total for emitting). Slot choice: status bit 64 (spawn_random) = priority-weighted, else sequential D3 order. Gate: player <50 m; emitting matcens also require stock RobotMatcen activated. Spawn at record pos, real stock prefab, `PickupIdentity.Bind`, D3 visual grafts (globe/secondary/coverage). Fail-open per record; no dummy RobotMatcen.
- **>2-slot enemy rotation:** SpawnRobot prefix chooses prod across all carried enemy slots, sets both spawnable types + prob 1/0, spawn_wait = clamp(postprod + slot time, 0.5, 10). Identity consumers (BotWeapons, RobotHp, RobotAi, DoorBotSounds, MatcenSkinFix, MatcenD3BotFix) consult the rotation registry first. Per-slot alive tracking; alive cap = max_alive_children if >0 else sum of slot maxes. Slots without an EnemyType record excluded loud.
- **DoModeClaw guard:** `ClawAnimGuard` Harmony patches (MaybePlayQueuedAnimation prefix+finalizer, ClawSetAnimationState, ClawStartAnimation, CurrentAnimationState → NONE, ClawNormalizedTime → 1). Root cause: placed D3 poc bots have no Animator; stock code derefs `c_anim` unguarded when a queued state is set; throw before queue clears repeats every FixedUpdate (~1.2 MB/10 s). Log-once per robot.
- **Bound-first grant matching:** D3PickupCoverage grant + PickupAmounts consult bound PickupIdentity before proximity (spawned/displaced items; also fixes displaced placed items).
- Sidecar parse now keeps prod slot time/max/priority + max_alive/control + unemitted max_prod/pre/post (`GameMod/D3Sidecar.cs`, +68 lines).

## Census AFTER (expected runtime; NOT flight-proven)
- Powerup slots producing: 43/44 (Mystery earmark). Unemitted powerup-only 13 + mixed Artillator1/2 now produce; dropped-in-emitting 17 slots now produce.
- >2 enemy matcens rotating across all slots: 6/6 (L2/L3 deployed; L13/L14/L15 paper until reconvert/deploy of those levels — sidecars carry the data when deployed).
- Omitted placed: still 73 (P1 earmark below). Vehicle prod slots: still 22 unproduced (earmark). Carrier-texture types: still 11 (earmark).

## Verifier + smoke
- `tools/verify_vehicles_actors_dec22.py` (converter repo): census exact asserts, identity re-derivation, reflection harness on built DLL (ChooseSlotIndex sequential/weighted/zero-weight, CycleSeconds floor, caps, IdentityFor incl. Mystery null, ClawAnimGuard.ShouldSkip). **VERIFIER PASS rc=0.** BAD CONTROL pre-fix DLL harness FAIL rc=1; mutated identity FAIL. No `shutil.rmtree` in verifier (grep clean); harness in TemporaryDirectory only.
- Live smoke staged DLL: L1/L2/L10 `LIVE SMOKE FAILS: 0` each; goals 6/6, 18/18, L10 13. L10 is the deployed powerup-matcen level (MemPlasmaMatcen Mystery, Benny's Matcen).
- Build: MSBuild Release rc=0, 0 errors. Staged DLL SHA-256 `1aa126549df5fca82f3edb5e98050ae24a1509efe435afea92afd60545ac082f` (3,437,056 B).

## Named earmarks (open, with design)
1. **Mystery powerup slot** (L10 MemPlasmaMatcen, 40/-1/100): mysteryorb.OOF exists, no consumer anywhere; converter fallback_energy never suffix-matches. Skipped loud, never wrong-identity energy orb. Needs a Mystery grant/visual consumer decision.
2. **Placed vehicles/actors (73):** all `.oof` exist in `D:\D3items\03_Models_And_Animation\Polymodels_OOF` (cargoship 233 tris, covertcargoship 231, newhuman/newhumanblue/drsweitzer 308, bird 28, raptorbotlaying 364, Minecart 155, deadtubbs 222, cfrez03 204, rescueshipS 306, CrashedPhoenix 362, tugship 165, medicalfrigate 272, fueltanker 437, capturedship 312, deadstinger 340, datship 194, Starrunnerclaw 120, rocks/floorbox/lifttest small). Correct route: static props/corpses/rocks via PROP_CLUTTER pipeline (`converters/d3_data.py:51` PROP_CLUTTER_GNAME_TO_MODEL, `:4811` MODEL_TO_MINE_INDEX, poc entity_mine_N) — needs poc bundle rebuild + reconverts (disk/time; NAS pull running). Humans/bird need ambient non-hostile actor consumer (score −800, idle anim). Ships need script-motion consumer. ENEMY mapping would be wrong behaviour — not done.
3. **Vehicle matcen spawner (22 slots):** L4 trains/cars, L2 chemical, L15 TNT, L6 Nomad. Same missing consumer as (2); earmarked, not faked.
4. **Carrier-texture prod types (11):** no poc model; carrier texture = placed look. Unchanged.
5. **All-prod skin registration:** rotation prod outside entry prod1/prod2 skips v1 skin (explicit log; D3 body graft stands). Converter registers clone materials only for prod_1/prod_2 (`converters/d3_deploy.py:539`); registering all prods needs reconvert.
6. **Unemitted script activation:** no script activation consumer for unemitted matcens; they produce on the 50 m gate alone, bounded by D3 caps. Named approximation.
7. **DoModeClaw exact null path** not fully proven from log (0 "No animator controller" lines); guard + finalizer swallow covers all claw entry points. Flight log check owed.
8. Barnswallow ferry (prior earmark, unchanged).

## Deploy
- Game verified CLOSED immediately before deploy (no olmod/Overload process).
- D: free before 6,171,070,464 B (6.17 GiB); after: see hashes.txt in snapshot.
- Snapshot `D:\level-history\2026-12-22-vehicles-actors\` with hashes.txt (old + new DLL).
- DEPLOY FAILS: 0. Deployed DLL SHA-256 at destination recorded in hashes.txt; must equal staged `1aa12654…`.
- NAS backup queue: see hashes.txt note (pull already running coordinator-owned; queue only if disk allows).
- **Staged vs deployed vs flight-proven:** deployed DLL-only; NOT flight-proven. Jason flight owed: L10 Benny's/MemPlasma powerup production, L2 LowerInnerTower rotation variety, L3 claw log spam gone, L14 paper until deployed.

## Action Split Footer
- **You:** relaunch game; fly L10 (Benny's Matcen powerups), L2 tower matcen variety, any claw-bot level and check log growth; decide Mystery consumer + vehicles/actors poc-rebuild slice.
- **Coding agent:** done this slice; next slice = PROP_CLUTTER vehicles/actors (poc rebuild + reconverts) or Mystery consumer, per Jason's call. Do not touch GuideBot steering.
- **Muse:** verify commits/hashes on disk, post-deploy smoke L1/L2/L10, check flight log for [MatcenProd] lines + DoModeClaw absence after Jason flies.
