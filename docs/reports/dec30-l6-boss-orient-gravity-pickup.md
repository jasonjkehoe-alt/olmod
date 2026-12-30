# Dec 30 L6 boss orient + corpse gravity + tug pickup — deployed AAB207B1 on live 39E4732F

Jason flight Dec 30 ~11:47 on live `39E4732F` (boss revive3 + HUD arms2 +
weapons merge, branch dec30-bossarms-merge-2026-12-30 @30bb461): door
opens, boss animation facing away from player, then turns and attacks;
second-death corpse lays in air; tug still didn't pick up the Phoenix
behind the forcefield. All three fixed, general class, no level
coords/IDs in C#. NOT flight-proven.

## Diagnosis header

- **Log verified:** live `output_log.txt`, olmod PID 69696 started
  Dec 30 11:39:49, `olmod.exe -modded`, OLMod 0.5.14, game 1.1.1886.0,
  Unity 2017.4.10f1 (log L1/L10/L11); DLL on disk
  `39E4732FFC77795FFC700F7FB912379122584B55E37159B1FA30CC4AD6E4AE4F`
  (12,966,400 B) — session ran the bossarms merge DLL.
- **Trigger anchor:** consumed-cinematic heal L16444 (root 23, player
  86 m) -> `SetPosition drive f=0 -> 1 over 8s` L16445 -> Boss WAKE
  L16448 frame=126 -> RISE L16507 -> COMBAT L16533. First kill death
  stage 1 L17153 (167->210) -> guard 210 L17365 -> script57 fields
  DOWN + TugPathIn L17387-96 -> REVIVED 20/20 L17411/17417 -> gid0
  script84 TugPathIn2 L17436-49, script85/86 guard-skipped at gid0
  L17450-53 (revive3 fix working) -> death stage 2 L17465 (211->350)
  -> tug path complete gid5 at (589.4,-97.1,626.6) L17490 ->
  **script85 ai_pick_up_object FIRED L17499, `locomotion queued
  dist=13.61m reach=6` L17500, attach job locomoting L17505, never
  parented** -> guard 350 L17519 -> script58/67 TugEscapePath
  L17520-31 -> gid3 script86 TugShipEscape2 L17647-63 -> script68
  cinematic/end_level L17779-17888. Attach job finally dropped
  "actor/child gone" L24866 (level change). Level ended; tug escaped
  WITHOUT the Phoenix.
- **Control check:** orientation — deployed sidecar boss forward row
  (-0.695,0,-0.719) vs boss->door direction dot = 0.999 (placed faces
  door); shipped code negated the row, dot ~-1 (back to player).
  Door-graft mirrors + vehicle templates consume converter rotation
  rows directly (control consumers). Pickup — script84/85/86/67/68
  all fired in order (revive3 counter fix proven in flight); only the
  physical locomotion never moved the tug. Corpse — death stage 2
  anim played with no gravity path in code (BossMode 4 excluded from
  boss tick, GravityOn never set for boss).
- **Proven vs open:** proven by log+sidecar+code+harness — all three
  mechanisms below. Open — flight feel: reveal facing dot in log,
  corpse rest height on floor (collider-bottom rest, model origin
  judged in flight), Phoenix hang offset under tug (reach*0.8 hover,
  gunpoint offset not in sidecar, named earmark), fake-death corpse
  now also falls to floor before revive getup (D3 landed death pos).

## Root causes (general class)

1. **Reveal facing away: `RotationFromMatrix` negated the forward
   row.** Converter rotation rows are already Overload-space
   right/up/forward (door/vehicle consumers use them directly); the
   negation flipped every building_graft entity 180 degrees. Boss
   intro keeps placed orient (D3 AIGame HM_INTRO_CUTSCENE sets no
   orient; placed forward points at the boss door, dot 0.999), so the
   door opened on its back; combat `LookRotation(player)` then turned
   it — exactly Jason's report. Also affected L3/L4 trains/L5
   reactors/L8/L10/L14/L15 Hellion building grafts.
2. **Corpse in air: no death gravity.** D3 ABOUT_TO_FAKE_DEATH /
   ABOUT_TO_DIE travel to a landed death pos (DetermineDeathPos,
   HF_LANDED) before the death anim; ours played 211->350 where
   killed. BossMode 4 had no fall path at all.
3. **Tug never picks up: attach locomotion did nothing for
   scripted-actor rail entities.** Revive3 fix worked — script85
   fired at gid5 — but `DriveActorTo` for rail actors (tug/covert/
   rescue) was a comment assuming a Dallas path was still moving the
   actor. Tug had completed TugPathIn2 13.6 m above the Phoenix
   (hover y=-97.1, Phoenix y=-110.7), attach job waited at reach 6,
   escape path (script67, first node back at hover height) left
   without it. Pickup consumer/parenting itself was sound; it was
   never driven into reach.

## Fix

OLMod branch `dec30-bossorient-2026-12-30` on live source 30bb461,
worktree `D:\dec30-bossorient-olmod-wt`, private `olmod-d3` push only,
upstream untouched. Diff: `GameMod/D3Reactors.cs`,
`GameMod/ScriptState.cs`, harness. Bot bolts/BotWeapons untouched.
No sidecar/.sp/poc/save change.

- `RotationFromMatrix`: forward row as-is via pure
  `ForwardFromMatrixRows`; WAKE log now carries `fwd=` +
  `facingPlayerDot=` proof.
- Corpse gravity: BossMode 4 (fake + final death) falls under
  `GravityStep` with the same Level/Door floor ray as Dallas gravity,
  rest at collider bottom on floor, smooth interpolation, 40 m
  floorless cap (loud log), clean velocity/grounded reset per death
  stage and on revive.
- Attach locomotion: `D3Reactors.DriveToTransform` drives rail
  actors to the attach destination on the path rail with silent
  completion (no Dallas goal-complete broadcast, gid -1000);
  pickup destination hovers at reach*0.8 above the child (ship grabs
  from above, child hangs below on escape rail; land jobs drive to
  the child); attach job re-drives a stalled idle rail actor while
  still within 30 m (never fights an escape path that carried it
  away).

## Verification (bad control = live 39E4732F)

- New independent harness `tools/verify_dec30_bossorient_harness.cs`
  (expectations from deployed sidecar geometry + flight-log
  positions, not fix helpers): staged **FAILS 0** (17 checks: placed
  dot 0.999, shipped forward dot 0.999, RotationFromMatrix IL neg
  opcodes 0, corpse falls/lands/rest/cap, pickup dest 4.80 m above
  child in reach, tug arrives within reach in 2.0 s at 4 m/s,
  re-drive bounded, silent drive, DLL log strings) vs live
  **FAILS 11** (IL neg opcodes 3, no death-fall, no attach drive).
- Regression harnesses on staged FAILS 0 (11): bossrevive3,
  hud_arms2, wavec, waveb, bossdisappear, bossrevive2, bossrevive,
  weaponqueue, hud, hud_arms, hud_solid.
- Build Release rc0, 0 errors, 21 pre-existing warnings.
  Staged `D:\dec30-bossorient-staged\GameMod.dll` 12,969,472 B
  SHA-256 `AAB207B14BD9FD4E22711F1D039B2F4215252CD321876CF0262FB148E103347B`.
- Smoke L1-L15 + museum on staged: 4 FAILs, **identical on live
  39E4732F control** (L1 pickups 105 vs baseline 108, L4/L5/museum
  forcefield coverage n=0 — baseline drift from today's reconverts,
  pre-existing, not this change). L6 smoke PASS both.
- Dual-root L6 .sp/sidecar/mission hashes identical both roots;
  poc `79D9B9CE` both roots untouched. Saves/Slot 1 untouched (no
  save writes; DLL-only deploy).

## Deploy

Game was running at diagnosis (PID 69696), closed by deploy time;
live pinned `39E4732F` (HUD work had not moved live), staged pinned
`AAB207B1`, backup `D:\dec30-bossorient-backup\GameMod-39E4732F.dll`,
deploy script refuses while game running / aborts if live or staged
moved. If a HUD merge stages on top, it must merge onto this live —
never deploy raw over it. NOT flight-proven.

## Flight brief (Jason)

Load a save before the boss door. Door slides open ~8 s: **boss
should face you/the door during the rise animation** (not its back),
then combat. First kill: fake death, fields drop, **tug descends to
the Phoenix, grabs it (ship visibly hanging under the tug)**, boss
revives 20/20, one burst second kill, bar hides, **corpse drops to
the floor and lays there** (not floating), tug escapes WITH Phoenix,
escape2, cinematic, level ends. Fail signs: boss back to you at
reveal, corpse floating/sunk through floor, tug leaves Phoenix,
Phoenix clipping floor on lift — note where.

## Action split

- **You:** fly L6 boss per brief (game closed, new DLL live).
- **Coding agent:** branch dec30-bossorient-2026-12-30 on live
  30bb461; do not touch poc, Slot 1/saves, bot bolts, upstream; HUD
  merge must build on AAB207B1 live.
- **Muse:** after flight read log for WAKE facingPlayerDot ~+1,
  `drive_to TugShip`, attach job parented, `death fall floor stop`,
  script67/86/68 chain with Phoenix attached.

## Earmarks

- Phoenix attach offset is hover reach*0.8, not D3 gunpoint (not in
  sidecar) — flight judges hang/clipping.
- Corpse rest = collider bottom on floor; model-origin offset judged
  in flight. SafeDeath01-06 markers not in sidecar; gravity-to-floor
  is the delivered-behavior substitute for travel-to-death-pos.
- Cinematic camera timer-only; Joshbot attach/rocks/taunt; tug path
  speed 4 m/s. Unchanged prior earmarks.
