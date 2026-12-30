# Dec 30 L6 boss disappear + ghost double + reveal door vanish — stock damage scale bypassed the lethal guard

Status: **FIXED + BUILT + VERIFIED, STAGED 0182E0A4, DEPLOY REFUSED (game running PID 108312), NOT flight-proven.**
Live unchanged `788E0C5F` (HUD arms, deployed by Jason/HUD agent mid-job; our branch is based on its commit e90777f, so no overwrite either way). Jason closes Overload, then one command deploys.

## Diagnosis header

- **Log verified:** live `output_log.txt` session Dec 30 10:19 (olmod PID 29668), Unity 2017.4.10f1, OLMod 0.5.14, game 1.1.1886.0, `olmod.exe -modded`; DLL on disk then `9CA1324F87829BB1F0A4EEEC7B3C06AD367FAD3FC78A95AFDFD6C92488A52B92` (12,929,024 B). L6 from save, Boss shields 6000/6000 guards 210/350, tug spawned, sidecar 382/382 actions.
- **Trigger anchor:** consumed-cinematic heal L16313 (root 23, player 89 m) -> `[CircularDoor] SetPosition f=1` L16314 (instant) -> WAKE dur=14s L16317, boss bar 5157/6000 -> slag L16329 -> RISE L16371 -> COMBAT L16405. Fight: bar drains 5096 -> 107.6 L17491, burn start L17489, Vauss fire, bar hidden L17516, **death stage 1 L17518 (167->210 over 7.34 s), then nothing**: no guard-210 line, no script53/56/57, no REVIVED, no follow_path, fields stay up. **Zero lethal-clamp lines in the whole session.** Driver kept ticking (tickMs lines to end of log), player alive and moving after — clock froze, not driver death.
- **Control check:** stock IL probe on shipped Assembly-CSharp.dll (probe_il.cs): `Destroyable.ApplyDamage` does `m_hp -= damage * dl_destroyable_hp_scale[DifficultyLevel]`, then `StartExploding` at `m_hp<=0` (IL 0092-0108). Table 1.2/1.1/1.0/0.9/0.8/0.8. New harness staged **FAILS 0** (32 checks) vs bad control flight DLL 9CA1324F **FAILS 27** and vs live HUD 788E0C5F **FAILS 27**. Prior harnesses on staged FAILS 0: boss-revive, boss-revive2, HUD, HUD-arms. Gates FAILS 0 (81 checks, 13 warns), smoke L1-15 + museum FAILS 0, dual-root FAILS 0 (122 tracked, 0 diverged). No sidecar/.sp touched, sky N/A. Saves manifest 33 files identical, 6 Slot-1 files (Jason's original L3 dome save) untouched. Poc 79D9B9CE both roots before/after.
- **Proven vs open:** proven by log+IL+code+sidecar — delivered-damage bypass, double pose writer, door snap. Open — flight feel: single-pose boss, 8 s door slide look, revive/tug/end chain finally completing in flight (tug rail itself still unflown), cinematic camera (timer only, pre-existing earmark), Joshbot attach/rocks/taunt earmarks unchanged.

## Root causes (general class, no L6 coords/IDs in C#)

1. **Boss disappeared / no first-death trigger: lethal guard compared raw damage, stock delivers scaled damage.** `BossDamageMode(hp, damage, shields)` passed any hit with raw < hp and raw < shields to stock — but stock subtracts `damage * 1.2` at difficulty 0. A Vauss-class hit in the window raw < hp <= raw*1.2 (store shields stale at 107, hp near 20) crossed hp<=0 inside stock, `StartExploding` destroyed the boss GameObject, and the death clock — gated on `e.Go != null` in TickLocomotion — froze before guard 210. Hence: death stage 1 logged, boss gone, no script53/56/57, fields up, stuck. Same hole in the clamp itself: lethal clamp set raw = hp-1, delivered 1.2*(hp-1), lethal for hp>6 (prior flights survived only because clamp fired at small hp). Hypotheses (a) smoothing, (b) corpse-skip swallowing killing blow, (d) frame stuck pre-guard: ruled out as primary — death stage started, corpse-skip only fires shields<=0, smoothing writes position only. (c) stock destroy was right, mechanism was the scale.
2. **Ghost double / fast glitch: two pose writers on the same graft.** ClutterAnimation bound the boss model cycle 126->167 loop at StartLevel (log L15283) and ApplyFrame'd it at 30 Hz with a handle phase; revive2's PlayBossCycle then drove the same KeyframeMotion/moving_sm children per-frame at a different phase. Alternating poses = two bosses glitching. Death anim would have fought clutter the same way.
3. **Reveal door vanishes: aDoorSetPos snapped.** D3 sequence from deployed sidecar: script23 unlock + timer 1 s; script24 cinematic 14 s + `aDoorSetPos(BossDoor,1)`; door page timings open_s=8, close_s=0.3, stay_s=8; PANI slide +28.35 m up. So D3 timing is: door slides open over **8 s** (not stretched to the 14 s cinematic), boss rises at the 8 s door wait, combat at 14 s. Our `SetPositionF` set f=1 in one frame — 28 m slab teleported, door gone.

## Fixes

OLMod branch `dec30-bossdisappear-2026-12-30` (base HUD-arms e90777f / live 788E0C5F, which contains boss-revive2 40db07c), worktree `D:\dec30-bossdisappear-olmod-wt`, pushed private `olmod-d3` only, upstream untouched:
- `D3Reactors.cs`: pure `BossEffectiveDamage`/`BossDamageModeScaled`/`BossClampLethalScaled` — guard and clamp decide on delivered damage; prefix reads the live engine table `GameplayManager.dl_destroyable_hp_scale[DifficultyLevel]` (fallback D3Difficulty table accessor), mode-2 manual shields subtract delivered. Death clock extracted to `TickDeathClock` and runs **headless** if the Go is destroyed/deleted (Dallas guards are store state; one stock destroy can never soft-lock the level again), null-Go guards on revive visuals. Pure `AnimGuardOwnsCycle` ownership decision.
- `ClutterAnimation.cs`: anim-guard building grafts skipped (single pose writer = D3Reactors), logged.
- `CircularDoor.cs`: `SetPositionF` drives to target fraction at door-page open/close timing (pure `DoorSetPosState`/`DoorSetPosStep`); proximity/activate/collide/force-close set target 1/0 through the same stepper; save restore still snaps to saved fraction. Log: `SetPosition drive f=0 -> 1 over 8s (D3 door timing, no snap)`.
- `D3Difficulty.cs`: `StockDestroyableScale` accessor.
- `tools/verify_dec30_bossdisappear_harness.cs`: 32 checks incl. flight slip case (hp20/raw17/scale1.2), clamp floor, ownership controls, door 8 s-not-14 s steps.
- Diff = 4 code files + harness + this report. BotWeapons/bot bolts untouched. No sidecar/.sp/poc/save change; load pre-boss save (corpse save still dead).

## Staged / deploy

- Staged DLL `D:\dec30-bossdisappear-staged\GameMod.dll`, 12,930,560 B, SHA-256 `0182E0A490884FC290102F63BF201D42A733FC250D97E1C40019FF0D4F8E7BA0` (**0182E0A4**), Release build rc0.
- Deploy: `python D:\dec30-bossdisappear-staged\deploy_dec30_bossdisappear.py` — refuses while game running (proven live: REFUSED PID 108312, live 788E0C5F untouched, rc2), aborts unless live==788E0C5F and staged==0182E0A4, backs up live to `D:\dec30-bossdisappear-backup\GameMod-788E0C5F.dll`, verifies deployed hash. Rollback = copy backup back while closed.

## Flight brief (after deploy + relaunch, Jason)

Load a save before the boss door / before first kill. **Door: visibly slides open over ~8 s** timed to the reveal (not slow, not vanishing, not flipping side-on), boss rises as it clears, combat at ~14 s. Boss bar top-centre drains; **one boss, no ghost double, movements smooth**. First kill (Vauss fine — that's what killed it last time): fake death stays visible, forcefields over Phoenix/escape drop, tug descends and grabs the Phoenix, boss revives at 20 shields and charges; second kill quick and real; tug escapes, cinematic wait, level ends. Fail signs: door snaps/vanishes, ghost double returns, boss disappears at first kill, fields stay up, no tug, or no end after second kill — note where.

## Action split

- **You:** close Overload, say deploy (or run the one command), fly L6 boss per brief.
- **Coding agent:** staged 0182E0A4, branch dec30-bossdisappear-2026-12-30 on HUD e90777f; do not touch poc, Slot 1/saves, bot bolts, upstream.
- **Muse:** after deploy verify live hash 0182E0A4, dual-root/smoke post, read flight log for `SetPosition drive f=0 -> 1 over 8s` -> ClutterAnimation boss owned/skipped -> `lethal blow clamped ... stockScale=` -> anim guard 210 -> script57 fields DOWN + follow_path TugPathIn -> goal gid0/5 -> pickup -> REVIVED 20 -> death stage 2 only after real second kill -> script67/68 -> end_level; no second pose writer, no corpse message.
