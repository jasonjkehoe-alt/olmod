# Dec 30 L6 boss revive2 — tug follow-paths were skipped at sidecar parse; corpse message; flutter

Status: **FIXED + BUILT + VERIFIED + DEPLOYED 9CA1324F, NOT flight-proven.**
Game was closed (quit 10:07), live was HUD 41773435; deploy verified on disk. Jason flies next.

## Diagnosis header

- **Log verified:** live `output_log.txt` session Dec 30 09:57 (olmod PID 78940), Unity 2017.4.10f1, OLMod 0.5.14, game 1.1.1886.0, `olmod.exe -modded`; DLL on disk then 17FA2E05652175436AA2ADB77DAEDF94396EFE9C48D43D40A8ACFC41224B8BD7 (12,925,952 B). L6 from save LOAD_EXACT sp 0933702dd074, Boss shields 6000/6000 guards 210/350, tug spawned L14779 `scripted actor TugShip (Tugship) spawned model=tugship.oof at (612.2,-35.6,652.2)`.
- **Trigger anchor:** heal wake L16244 root23 player 90 m -> WAKE dur=14s L16248 -> slag L16257 -> RISE L16329 -> COMBAT L16340. Death stage1 L16948 -> guard210 L17032 -> script56 timer7 + script53 matcens off L17036-43 -> script57 fields DOWN + sound + hud L17053-60, **no follow_path line** -> REVIVED frame211 shields20 L17075 -> shields 20->14 L17089 -> death stage2 211->350 L17095 -> guard350 L17325 -> script58 timer9 L17330 -> final frame L17359 -> script67 cinematic/wind skipped (guard) L17391-92. No tug descent, no pickup, no end_level. Lethal-clamp hits: 38 fake-death + 144 death-anim + 192 final-corpse = Jason shooting the invulnerable corpse ("shield detected, object can't be destroyed").
- **Control check:** sidecar-parse probe on deployed L6 sidecar: bad control live 41773435 = 378 actions, tug_follow=0, skipped 16 (records 102/103/250/254 named); staged 9CA1324F = 382 actions, tug_follow=4 (57 TugPathIn, 67 TugEscapePath, 84 TugPathIn2, 86 TugShipEscape2), skipped 12 (door-op counted-but-added). New harness staged **FAILS 0** (34 checks) vs bad live **FAILS 28**. Prior boss-revive harness FAILS 0, HUD harness FAILS 0. Gates FAILS 0 (81 checks, 13 warns), smoke L1-15 + museum FAILS 0, dual-root FAILS 0 pre+post, sky L6 PASS, post-deploy smoke L6 FAILS 0.
- **Proven vs open:** proven by log+code+sidecar+probe — parse-skip root cause, corpse-message mechanism, 10 Hz step flutter mechanism. Open — flight feel of smoothed charge/tug descent, cycle-pose look, tug timing at 4 m/s rail (pickup ~14.9 s inside 27.7 s script67 window by path length), cinematic camera (timer only, pre-existing earmark), Joshbot attach/rocks/taunt earmarks unchanged.

## Root causes (general class, no L6 coords/IDs in C#)

1. **Tug never descends: physical-honesty mirror skipped every tug follow-path at parse.** Dec 29 added the scripted-actor consumer (EnsureScriptedActor + graft rail) and Dec 30 fixed the gname clobber so the tug spawns — but D3Sidecar's Dec 24 mirror still derived follow_path physical only for saved_handle/event_object/ENEMY/BUILDING. Converter-credited physical=true untyped-object records (name+gname+pos: TugShip, RescueShuttle, frigate/tanker/covert class) disagreed with the mirror and were dropped fail-open: log L13712-15 records 102/103/250/254, exactly script57/67/84/86. Script57's other actions executed (fields/sound/hud), follow-path absent -> goal_uid 0/5 never -> script84/85 pickup never (ctr085=0) -> script67 guard skipped -> no escape/cinematic/end. Census: L2 RescueShuttle 13 + Sweitzer 1 same class; older sidecars physical=false (Covert 14, MedicalFrigate, Tanker, PrisonShip, MineCart, DatShip) already executed via the op gate.
2. **Invulnerable message:** corpse hits (shields already 0) passed through stock ApplyDamage with clamped 0 damage + m_invulnerable, so stock printed its shield message every hit and we logged 374 lethal-clamp lines.
3. **Flutter:** locomotion logic tick is 10 Hz; boss death-charge 9 m/s + getup velY 8 m/s wrote Go.position in ~0.9-1.2 m steps with rotation snaps, pose frozen at death frame 210 (no cycle anim played on revive/combat). Tug rail stepped 0.4 m/tick the same way.

## Fixes

OLMod branch `dec30-bossrevive2-2026-12-30` @ `40db07c` (base HUD b432d09 / live 41773435), worktree `D:\dec30-bossrevive2-olmod-wt`, pushed private `olmod-d3` only, upstream untouched:
- `D3Sidecar.cs`: pure `FollowPathPhysical` — untyped object with name+gname+pos is physical (scripted-actor rail); no-gname (Meteor1) and CLUTTER controls stay recorded-only; soft-compat upgrades old physical=false scripted-actor records instead of skipping.
- `D3Reactors.cs`: pure `BossCorpseHitSkip` — hits with shields already <=0 skip stock entirely (killing blow still passes for feedback); pure `SmoothSpeedFor`/`BossCycleS`; logic tick sets smooth target/rotation, `D3ReactorsDriver.Update` interpolates per frame (boss charge/getup + path rails incl. tug/elevator); `PlayBossCycle` loops class-0 cycle pose on wake/combat/revive (Dallas AnimFrame clock untouched).
- `tools/verify_dec30_bossrevive2_harness.cs`: 34 checks, bad control live 41773435 FAILS 28.
- Diff = 2 code files + harness + this report. BotWeapons/bot bolts untouched. Poc 79D9B9CE both roots before/after. Saves manifest 33 files identical, 6 Slot-1 files (Jason's original L3 dome save) untouched. No sidecar/.sp change; save compatibility preserved (load pre-boss save; corpse save still dead).

## Deployed

- DLL `9CA1324F87829BB1F0A4EEEC7B3C06AD367FAD3FC78A95AFDFD6C92488A52B92` (**9CA1324F**), 12,929,024 B, Release build rc0, staged `D:\dec30-bossrevive2-staged\GameMod.dll`.
- Deploy `python D:\dec30-bossrevive2-staged\deploy_dec30_bossrevive2.py` — game closed, live 41773435 -> deployed 9CA1324F hash-verified, backup `D:\dec30-bossrevive2-backup\GameMod-41773435.dll`. Script refuses while game running / on hash mismatch (rollback = copy backup back while closed).

## Flight brief (Jason)

Load a save before the boss door / before first kill. Reveal ~14 s, boss rises ~8 s in. First kill: fake death, forcefields over Phoenix/escape drop, **tug should now descend and grab the Phoenix** (~15 s), boss revives at 20 shields and charges — smoother, pose alive, no invulnerable message when you shoot the corpse between phases. Second kill quick but real; then tug escapes with Phoenix, ~18 s cinematic wait, ~10 s, level ends. Fail signs: tug still parked, boss still fluttering/stepping, message on corpse hits, or no end after second kill — note where.

## Action split

- **You:** fly L6 boss per brief.
- **Coding agent:** deployed 9CA1324F, branch dec30-bossrevive2-2026-12-30 @ 40db07c; do not touch poc, Slot 1/saves, bot bolts, upstream.
- **Muse:** read flight log for script_state skipped 12 (not 16) -> follow_path TugShip TugPathIn -> goal-complete gid0 -> TugPathIn2 -> gid5 -> ai_pick_up_object CrashedShip parented -> REVIVED shields stay 20 -> death stage2 only after real second kill -> script67 follow TugEscapePath + cinematic -> script68 -> end_level; corpse hits produce no lethal-clamp spam.
