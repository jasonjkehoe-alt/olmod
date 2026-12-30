# Dec 30 L6 boss revive — revived boss re-killed itself in the revive tick; tug gname clobbered

Status: **FIXED + BUILT + VERIFIED, STAGED, DEPLOY REFUSED (game running PID 105036), NOT flight-proven.**
Live unchanged E3D99DB1. Jason closes Overload, then one command deploys.

## Diagnosis header

- **Log verified:** live `output_log.txt` session Dec 30 09:39:51, Unity 2017.4.10f1, OLMod 0.5.14, game 1.1.1886.0, `olmod.exe -modded`; deployed DLL on disk E3D99DB1A3D81DAEA7E5261CA4DC8346AEA2B3948B34C195404BA1877D9F3E93 (12,925,440 B). L6 loaded from save (LOAD_EXACT), Boss built shields 6000/6000, guards 210/350.
- **Trigger anchor:** consumed-cinematic heal L16367 (root 23, player 90 m) -> WAKE dur=4s L16371 -> slag script51 L16378 -> RISE L16398 -> COMBAT L16399. First kill: death stage 1 L17489 (167->210) -> guard 210 L17556 -> script56 timer7 + script53 matcens off L17560-65 -> script57 forcefields CrashedShipRoom + EscapeTunnelStart DOWN L17567-74 (Jason: fields dropped, correct) -> **REVIVED frame 211 shields 20 L17579 -> shields 20 -> 1 (stock damage) L17580 same tick -> script66 warning L17581-85 -> death stage 2 anim 211->350 L17587**. Guard 350 L17919 -> script58 timer9 L17923 -> final frame stands L18005 -> script67 cinematic/wind skipped (guard) L18028-29. No tug, no pickup, no end_level. Lethal-clamp spam thereafter = Jason shooting the invulnerable corpse ("shield detected, object can't be destroyed").
- **Control check:** new harness staged 17FA2E05 **FAILS 0** (27 checks) vs bad control live E3D99DB1 **FAILS 23**. Old boss-end harness FAILS 0 on staged; weapon/missiles/bot-behavior harnesses FAILS 0. Gates FAILS 0 (81 checks, 13 warns), smoke L1-15 + museum FAILS 0 (staged DLL + deployed sidecars), dual-root FAILS 0 (122 tracked, 0 diverged), sky L6 PASS. Non-guard buildings/reactors unchanged (readback folds normal hits; stockhp control).
- **Proven vs open:** proven by log+code+sidecar — revive-tick collapse, tug gname clobber, script67 guard starved by missing pickup (ctr085==0), heal wake 4s vs Dallas 14s. Open — flight feel of second phase (20 shields, death-charge speed), tug path timing at 4 m/s default, pickup parenting visual, cinematic 18s/10s + end_level chain in flight, Joshbot attach/rocks/taunt earmarks unchanged.

## Root causes (general class, no L6 coords/IDs in C#)

1. **Revive raised store shields, left stock hp at death floor.** Fake-death clamp floors Destroyable hp at 1, shields 0. Revive set shields=20, BossMode=3, but never synced the Destroyable mirror. Same tick, TickReactors readback (`hp < shields` = damage) collapsed 20 -> 1; Jason's next hit (damage >= hp 1) was a "lethal blow" to the guard, shields -> 0, death stage 2 started immediately. BossMode=4 death anim 211->350 over 23.7 s: waving arms, invulnerable (AnimTarget/shields<=0), no melee/ranged — inert both ways, exactly Jason's report. Combat never re-entered because it was already dead again.
2. **Tug gname clobbered at sidecar parse.** Deployed L6 sidecar is correct: script57/67/84/86/68 targets TugShip gname=Tugship, paths TugPathIn/TugPathIn2/TugEscapePath/TugShipEscape2 present, tugship.oof graft in DLL. But D3Sidecar extra.target_gname override: GetNullableString returns true+null when absent, so it overwrote target.gname with null on every action without extra.target_gname. Log L14767: `scripted actor TugShip () no graft model`. No tug -> script57 follow-path recorded -> goal_uid 0/5 never -> script84/85 pickup never (ctr085=0) -> script67 guard `(id==9) && (ctr085>0)` skipped -> script68 movie-end/end_level never. Same class hits every untyped scripted actor (RescueShuttle, frigate, tanker, etc.).
3. **Boss-door reveal timing compressed on save-load heal.** D3: script23 trigger unlocks BossDoor, timer1 1 s -> script24 cinematic 14 s + door_set_pos open; boss rise at 8 s door wait, combat at movie end 14 s. Jason's save had root23 consumed, so heal synthesized wake at 90 m with hardcoded 4 s: door snapped open, rise+combat at 4 s. Cinematic "pretty good, timing not right" = 4 s vs 14 s.

D3 scripts 51-68 chain (sidecar): 51 slag on anim!=126; 53/56 at frame210 (matcens off, timer7); 57 timer7 fields down + tug TugPathIn gid0; 66 frame!=210 & var13 (revive warning); 84 goal0 tug TugPathIn2 gid5; 85 goal5 pickup CrashedShip; 58 frame350 timer9; 67 timer9+ctr85 tug TugEscapePath gid3 + cinematic18; 86 goal3 TugShipEscape2 gid4; 68 movie_end ctr0 cinematic10, ctr1 end_level. All consumers existed; starved by causes 1-2.

## Fixes

OLMod branch `dec30-bossrevive-2026-12-30` (base evening-merge e28711d), worktree `D:\dec30-bossrevive-olmod-wt`, pushed private `olmod-d3` only:
- `D3Reactors.cs`: revive calls SyncFromStore same tick (hp=20, invulnerable off, alive, LastHp); pure `ReadbackShields` (fold hp drop since LastHp only), `BossDamageMode` (lethal vs shields; stale-floor non-lethal manual mode, no double-count), `HealWakeDur` (Dallas cinematic duration, 4 s fallback only); lethal guard shields-aware.
- `ScriptState.cs`: TickReactors delta readback; heal wake uses cinematic action value (14 s).
- `D3Sidecar.cs`: pure `MergeTargetGname` — extra.target_gname overrides only when present; play_anim carrier control preserved.
- `tools/verify_dec30_bossrevive_harness.cs`: 27 checks, bad control live E3D99DB1 FAILS 23.
- BotWeapons/bot bolts untouched (diff = 3 files + harness + this report). Poc untouched 79D9B9CE both roots. Saves manifest 33 files, 6 Slot-1 files (Jason's original L3 dome save) untouched. No sidecar/.sp change needed — deployed sidecar already correct; save compatibility preserved (load pre-boss or boss save; if save is mid-death-stage-2 corpse, reload earlier save).

## Staged / deploy

- Staged DLL `D:\dec30-bossrevive-staged\GameMod.dll`, 12,925,952 B, SHA-256 `17FA2E05652175436AA2ADB77DAEDF94396EFE9C48D43D40A8ACFC41224B8BD7` (**17FA2E05**), Release Rebuild rc0.
- Deploy: `python D:\dec30-bossrevive-staged\deploy_dec30_bossrevive.py` — DLL-only, refuses while game running (proven live: REFUSED PID 105036, live E3D99DB1 untouched, rc2), aborts unless live==E3D99DB1 and staged==17FA2E05, backs up live to `D:\dec30-bossrevive-backup\GameMod-E3D99DB1.dll`, verifies deployed hash. After deploy: dual-root + smoke post, read flight log.

## Flight brief (after deploy, Jason)

Load a save before the boss door / before first kill (not the waving-corpse save). Reveal should take its time now: door opens, boss rises around 8 s in, combat at ~14 s. First kill: fake death, forcefields over Phoenix/escape drop, **tug flies in and grabs the Phoenix**, boss revives at 20 shields and **charges you again — it can hurt you and you can hurt it**; second kill is quick but real. Then tug escapes with the Phoenix, cinematic, level ends. Fail signs: no tug, revived boss inert/invulnerable, or no end after second kill — note where.

## Action split

- **You:** close Overload, say deploy (or run the one command), fly L6 boss per brief.
- **Coding agent:** staged 17FA2E05, branch dec30-bossrevive-2026-12-30; do not touch poc, Slot 1/saves, bot bolts, upstream.
- **Muse:** after deploy verify live hash 17FA2E05, dual-root/smoke post, read flight log for REVIVED -> shields stay 20 -> combat hits -> death stage 2 only after real second kill -> script85 pickup -> 67/68 -> end_level, and scripted actor TugShip (Tugship) spawned at level start.
