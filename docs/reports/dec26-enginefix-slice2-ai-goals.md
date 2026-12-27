# Dec 26 engine-fix slice 2 — bot AI goals (staged only)

## Flight / Bug Diagnosis Header
- **Log verified:** live DLL `2E7239C8DF3B7D1E2B49FA4E5EBB10C19999622B3721682688799DDFC2CA7B1F` (6,993,408 B, unchanged, re-hashed after staging); slice1 staged `06FCA561…` (6,999,552 B); slice2 staged `A871428D32B2A88CE0DC7CE4B9559EB2246ACFCAD69E654F1E994EF21DE300E7` (7,005,184 B) at `D:\dec26-enginefix2-staged\GameMod.dll`. Game not running; saves untouched; D: free 48.9 GB (>20 GB gate).
- **Trigger anchor:** ranked #1 engine modifier (`dec26-engine-modifiers.md`): Melee1 265, Evader2 46, Stalker 24, small AIS ~161 on stock goals; AIS circle 245 script-only earmark.
- **Control check:** bad controls slice1 `06FCA561` and live `2E7239C8` fail the slice2 harness 39 checks each (no kind consumer = stock/stationary class); stationary sim displacement 0 vs staged charge path 28.6 m.
- **Proven vs. Open:** proven = kind dispatch, band decisions, delivered-motion sims, census, gates/cecil/smoke on staged DLL. Open = engine/flight proof (not deployed), AIS script binding by data signature, ceiling-land/nest-ferry/squad earmarks below.

## Artifact
- Branch `dec26-enginefix-slice2-ai-goals-2026-12-26`, worktree `D:\dec26-enginefix2-olmod-wt`, base slice1 `ba17508`.
- Code commit `8154a8402753b5ea81cf190ed7ac3ed74889e4a1` (this report committed on top).
- Staged DLL `A871428D…300E7`, 7,005,184 B. **Staged only — not deployed, not flight-proven.** Push: private `origin` only; `olmod-d3` held.
- Preserved: slice1 doors/particles, trichord, fixall, bot-AI movement, music (ancestry-checked in verifier).

## What shipped (data-gated, no per-bot fudge)
`GoalKindFor(ai, gname)` in `GameMod/EvaderDriver.cs` dispatches on ai_type/flags/circle/weapon_range; only gname gate is the pre-existing thief exclusion. Turrets (210) stay stationary, walkers stay SurfaceWalker, objective bots keep `SuppressGoal`. COWARD/SNIPER/AMBUSH now redirect to APPROACH so the driver owns movement.

| Kind | Placed | D3 source | Delivered behavior |
|---|---:|---|---|
| Melee1 | 265 | `AIGoal.cpp` Melee1: move-relative + get-to (attack speed, melee status) + melee blend | Charge to contact at combat speed, hold, BotMelee swings; unflagged melee types keep move-relative bands |
| Evader2 guard | 46 | Guard-area home + get-around blend full circle, 25 s last-see enabler | Retreat inside circle (6 m thresher), return home when stale/outside, hold at home |
| Stalker | 24 | Wander-around spawn room | Wander legs around spawn anchor |
| AIS melee-home | 103 | AIGame Sickle: Melee1 type, home after >7 s unseen | Charge seen, return home unseen, hold (ceiling-land earmark) |
| AIS nest | 26 | AIGame BarnSwallow: nest wander, attack get-to 40–50 + get-around 40 | Nest wander, standoff 8 m (40×0.2), retreat inside 8 m |
| AIS skiff | 19 | AIGame Skiff: wander, attack standoff 60–70, get-around 10, 1.6× circle-back | Wander unseen, standoff 12 m, retreat inside 2 m at 1.6×, strafe between |
| AIS get-to | 5 | AIGame Seeker: get-to-obj | Get-to contact |
| AIS circle (existing) | 245 | script-only earmark, unchanged kind | Circle bands, now compensated circle (below) |
| Thief bespoke | 8 | ThiefSteal | Excluded from generic driver, unchanged |

Census (live sidecars L1–L15, 69 types): melee1 265, guard 46, stalker 24, ais-melee-home 103, ais-nest 26, ais-skiff 19, ais-getto 5, ais-circle 245, thieves 8, evader1 586, walker/turret 431. Small AIS = 161 incl. thieves; no stock-goal flyer remains.

## Compensation class + delivered ratios
Converter `backoff_dist` clamps circle×scale to 2–20 m, distorting small circles (Nomad circle 5 → delivered 2.0 m vs D3 1.0 m, ratio 2.0) and accel. `RecordScale` recovers true scale from uncapped approach/combat speeds (fallback backoff/circle); circle = raw×scale. `BrakingSpeed` stop-at-boundary cap prevents charge overshoot (verifier sim caught 9.6 m overshoot pre-fix).

Delivered/D3 ratios (approach, combat, circle): old scratch 1.000/0.500/1.000, Tubbs 1.000/0.800/1.000, Shark 0.857/0.857/1.000, Sparky 1.000/0.667/1.000, thresher 1/1/1, Inspectorgadget 1/1/1, Sickle 1/1/1, Barnswallow 1/1/1, Nomadskiffgreen 0.857/1.000/1.000, Seeker 1/1/no-circle, Spyhunter 1/1/0.500, Stinger 1/0.667/0.909. Floor compensation ratio = 1.0; retained caps are named earmarks: 20 m circle ceiling (Spyhunter 0.5, Stinger 0.909) and 12 m/s speed cap (combat ratios <1 above).

Sim delivered (1-D, accel-capped, braking): melee charge 30 m → contact, path 28.6 m; guard retreat to 5.92 m (circle 6), return+hold; stalker wander path 28.1 m; sickle charge contact + home hold; nest approach/retreat settle 7.99/8.00 m (standoff 8); skiff approach 11.47 m (standoff 12, ratio 0.956), retreat 2.17 m; seeker get-to contact; evader approach/flee controls pass; stationary control path 0.

## Verification (staged `A871428D`)
- Verifier `tools/verify_dec26_enginefix_slice2.py`: **CHECKS 55 FAILS 0**; bad controls slice1 + live fail 39 each. D3-source token oracles, sidecar census, ratio table, ancestry, diff allowlist (EvaderDriver + RobotAi header + tools/report only).
- Gates G1–G9: **FAILS 0 / WARNS 13 / CHECKS 78**, G9 asset ratchet 814 rows. Unknown-Dallas ratchet FAILS 0 (55 fns/346 calls, recorded-only 435).
- Harmony/cecil: **FAILS 0**, patches 924 (unchanged — no new patch classes), targets ok 902, ambiguous 0.
- Smoke L1–L15 vs live sidecars: **FAILS 0**.
- Logs beside staged DLL: `verify.log`, `gate-runner.log`, `ratchet.log`, `cecil.log`, `smoke.log`, build log.

## Earmarks / blockers
- AIS script binding by data signature, not gname→script table (binding not in sidecar).
- Sickle ceiling land/sleep approximated hold-at-home; Barnswallow powerup ferry + friend nest centre unbuilt (nest = own home); Skiff squad/leader formation unbuilt.
- Stalker room-graph wander approximated anchor legs, only after has-seen/not asleep.
- Guard home-hold 5×scale proxy (bot size not in AI record; D3 guard circle = size×2); D3 re-home-on-room-change quirk not reproduced.
- Return-home/wander: no navmesh, LOS/timeout mitigation only — wall/door can strand a return.
- 20 m circle ceiling + 12 m/s speed cap retained (ratios above); contact radius from collider bounds may overestimate elongated carriers.
- Full Dallas `ai_goal` consumer unchanged (thresher goto-room/follow-path not newly built); objective suppression preserved.

## Engine proof owed (deploy approval + hands-off window)
Bad control first (slice1/live): melee stock/stationary, thresher leaves home, Inspector/rg stock, Sickle/Barnswallow/Nomad/Seeker stock goals — measure displacement/approach/retreat. Fixed: `[D3Evader] kind=melee1/evader2-guard/stalker-wander/ais-melee-home/ais-nest/ais-skiff/ais-getto` attaches; melee charge+swing no strafe; thresher holds/returns, retreats inside 6 m; stalker wander path >0; sickle home after 7 s unseen; barnswallow standoff ~8 m; nomad standoff ~12 m retreat <2 m; seeker contact. Controls unchanged: Evader/AIS-circle, turret stationary, walker, objective matcen + SuppressGoal, GuideBot, shoot-doors, death fireball, trichord/music. Exceptions 0, saves untouched, rollback hash named before any temporary deploy.

## Action Split
- **You:** deploy/flight call — staged `A871428D` on slice1 base; nothing live changed.
- **Coding agent:** none dispatched; slice2 complete staged. Next slice per ranked modifiers only on go.
- **Muse:** on deploy go, bad-control-first engine proof above, then flight brief spatial per kind; verify live hash before/after, saves untouched.
