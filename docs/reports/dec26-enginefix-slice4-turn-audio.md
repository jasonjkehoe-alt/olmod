# Dec 26 engine-fix slice 4 — bot constant turn rate + audio linear falloff (staged only)

## Flight / Bug Diagnosis Header
- **Log verified:** live DLL `2E7239C8DF3B7D1E2B49FA4E5EBB10C19999622B3721682688799DDFC2CA7B1F` (unchanged, re-hashed after staging); slice3 staged `9DF831ED…AC23A`; slice4 staged `AC00518F305668F276A96E4253B5B1CEAB65008CC0703723E0711DF20FBCE6BF` (7,014,912 B) at `D:\dec26-enginefix4-staged\GameMod.dll`. Game not running; saves untouched; D: free 48.5 GB (>20 GB gate).
- **Trigger anchor:** ranked modifiers #4/#5 (`dec26-engine-modifiers.md` + bots/doors and systems slices, `dec26-bot-audit.md`): bot turn/aim lag, audio falloff.
- **Control check:** bad controls slice3 `9DF831ED` and live `2E7239C8` fail the slice4 harness 6 and 7 checks (no D3BotTurn/D3AudioFalloff = stock proportional settle + logarithmic gain class); stock settle sim 90°→1° slower than constant-rate by >0.3 s, log gain 0.20 at 10 m vs D3 0.84.
- **Proven vs. Open:** proven = D3-source formulas, turn/gain pure decisions, delivered sims/ratios, census, gates/cecil/smoke on staged DLL. Open = engine/flight proof (not deployed), earmarks below. `max_delta_turn_rate` has no consumer in `AImain.cpp` (copied at init only) — no angular-acceleration ramp exists to reproduce.

## Artifact
- Branch `dec26-enginefix-slice4-turn-audio-2026-12-26`, worktree `D:\dec26-enginefix4-olmod-wt`, base slice3 `df24824`.
- Code commit `b66b01e` (this report committed on top).
- Staged DLL `AC00518F…CE6BF`, 7,014,912 B. **Staged only — not deployed, not flight-proven.** Push held (no push this slice).
- Preserved: slice3 economy/accuracy, slice2 AI goals, slice1 doors/particles, trichord, fixall, bot-AI movement, music (ancestry + prior-slice harness checks in verifier).

## Turn shipped (D3 sidecar-bound SP only, latched robots)
New `GameMod/D3BotTurn.cs`; raw `max_turn_rate` parsed exact from sidecar `ai.raw` (`D3Sidecar.RobotAiRecord.MaxTurnRateRaw`):
- Rate = raw/65536×360 °/s × `Diff_ai_rotspeed` {0.7,0.8,1,1.1,1.2}, identity tiers, Insane+ clamps to Insane; walkers (`movement_type` 3) exempt from difficulty scaling (`AImain.cpp:3787`).
- Harmony prefixes on stock `Robot.AimTowardsTarget` / `AimTowardsPoint` / `AimTowardsPointWithUpVector` replace the proportional step `min(angle×0.01×bank, 0.3°)×aim_str` with D3 `AITurnTowardsDir` shape: minimal rotation toward the goal direction at constant rate, step `min(angle, rate×dt)`, 1° deadband (5° when estimated size >32 D3 units), dt = `FRAMETIME_FIXED` (the per-call step stock `FIXED_FT_RATIO` assumes). `aim_str`, `dl_turn_rate_scale` and `dl_charger_turn_speed` no longer modify a D3 bot; stock lead (`MaybeLeadTarget`, slice3 scaling), cloaked no-lead, and wind-tunnel fail-open preserved. No stock side-bank roll.
- Surface walkers turn at their D3 rate in `SurfaceWalker` (was invented 240 °/s; 240 remains only as older-sidecar fallback).
- Turret class (rate 0, 8 types) keeps stock root aim — freezing the root would freeze the stock fire gate (`m_target_angle_diff` from root forward) for every turret without a head driver. GuideBot never latched, stock steering stands.

Delivered rate °/s (squid 13000 / median-mobile 16500 / stinger 18000 / boss 36000):
| Tier | Squid | Median | Stinger | Boss |
|---|---:|---:|---:|---:|
| Trainee | 50.0 | 63.4 | 69.2 | 138.4 |
| Rookie | 57.1 | 72.5 | 79.1 | 158.2 |
| Hotshot | 71.4 | 90.6 | 98.9 | 197.8 |
| Ace | 78.6 | 99.7 | 108.8 | 217.5 |
| Insane/+ | 85.7 | 108.8 | 118.7 | 237.3 |

Delivered angular velocity sim (90° goal, median Hotshot): min=max=90.6 °/s until deadband — constant, no decay; aim lag to deadband 0.98 s. Stock oracle (aim_str 3): cap 108 °/s at large angle, 36 °/s at 10°, 3.6 °/s at 1°; settle sim >0.3 s slower than D3. Census L1–L15: 69 types all carry `max_turn_rate`, 61 mobile 4.4–197.8 °/s median 90.6, 8 turret zero (Hangturret, L10 Swatter, Lance, Repeater, Swatter, Turret2, cons monitr droid, small repeater).

## Audio shipped (curve swap where distances are D3 data)
New `GameMod/D3AudioFalloff.cs`: D3 linear law `vol ×= 1−(dist−min)/(max−min)`, full inside min, zero at/beyond max (`sndlib/sdlsound.cpp`), applied via `Configure` to own positional sources whose min/max already come from the sound page:
- `DoorBotSounds` (door open/close, bot ambient/flee/turret/see), `ScriptSounds` positional voices, `D3DeathExplosion` default explode, `LoginAlarm` siren. BotMelee/BotKeyframeDriver were already Linear (control).
- The 2 m min-distance floor is removed: it existed only because logarithmic rolloff is inaudible at arm's length with a small min; page min now stands exact (census median 2.0 m, many pages 0.4–1.0 m).
- Music and voice are 2D (`spatialBlend` 0) and untouched — the control pair. Stock UnityAudio pool cues are **not** swapped (earmark below).

Delivered gain, census page min 2 m / max 51.2 m, linear (old log) [ratio]:
| Dist | Gain |
|---:|---|
| 2 m | 1.00 (1.00) [1.0×] |
| 5 m | 0.94 (0.40) [2.3×] |
| 10 m | 0.84 (0.20) [4.2×] |
| 25 m | 0.53 (0.08) [6.7×] |
| 40 m | 0.23 (0.05) [4.6×] |
| 51.2 m | 0.00 (0.00) [zero at max] |

Census: 6,393 sound pages, median min 2.0 m / max 51.2 m. **Volume unknown, named not fudged:** delivered loudness vs D3 (import volume, cue volume tables, clip levels) remains unmeasured — this slice fixes the gain law where distances are D3 data; no volume was adjusted to compensate.

## Verification (staged `AC00518F`)
- Verifier `tools/verify_dec26_enginefix_slice4.py`: **CHECKS 41 FAILS 0**; bad controls slice3 fail 6, live fail 7. D3-source token oracles, sidecar census, delivered rate/gain tables, ancestry, diff allowlist vs `df24824`.
- Gates G1–G9: **FAILS 0 / WARNS 13 / CHECKS 78**, G9 asset ratchet 814 rows. Unknown-Dallas ratchet FAILS 0 (55 fns/346 calls, recorded-only 435).
- Harmony/cecil: **FAILS 0**, patches 930 (+3 new), targets ok 908, ambiguous 0.
- Smoke L1–L15 vs live sidecars: **FAILS 0** (all 15 levels rc 0).
- Logs beside staged DLL: `verify.log`, `gate-runner.log`, `ratchet.log`, `cecil.log`, `smoke.log`, build log.

## Earmarks / blockers
- Turret submodel aim unbuilt: 8 turret types keep stock proportional root aim (SwatterAim head still snaps instantly, rest-return 90 °/s invented); D3 `Diff_ai_turret_speed` {0.6,0.7,1,1,1} × submodel rps is not in the sidecar. Freezing roots without head drivers would break their fire gate.
- Stock pool cue swaps (bot see/attack/death, weapon/stock SFX) keep stock volume + 250 m SP maxDistance + logarithmic rolloff: page distance/volume folding into cue swaps is unbuilt, and linear-to-250 m would overshoot D3 (zero beyond page max, median 51.2 m) worse than log undershoots. `.sp` ambient emitters (stock `GatherAmbientSounds`) likewise untouched.
- Delivered loudness vs D3 unknown (above); script volume = Dallas value, page import volume not folded (pre-existing); room-ambient 1 voice vs D3 overlapping patterns stands.
- Turn: big-object 5° deadband size estimated from collider bounds (D3 `obj->size` not in sidecar); script-set turn rates (`aSetTurnRate`, ramming modifiers) not consumed; difficulty change mid-level re-reads per aim call (rate follows tier instantly, unlike slice3 apply-time fields); bots no longer side-bank into strafes (stock cosmetic removed with the proportional step — flight feel owed).
- Aim lag truth cuts both ways: slow types (Jugg 4.4 °/s, Tank1 33.0, Tracker 35.2) will visibly lag a strafing player where stock settle tracked them; that is D3, but flight judges whether the fire gate starves them.

## Engine proof owed (deploy approval + hands-off window)
Bad control first (slice3/live): proportional settle (fast large-angle, crawling final degrees), door/bot-ambient gain ~0.20 at 10 m. Fixed: `[D3BotTurn] constant-rate turn active` log + `turn=` in `[D3RobotAi]` latch lines; median bot swings 90° in ~1 s at visibly constant speed and stops dead inside ~1°; squid slower (71 °/s Hotshot), stinger faster (99 °/s), Trainee all ~30% slower, walker scrubber turns at 76.9 °/s not 240; door/bot sounds audible at D3 range (gain 0.84 at 10 m, 0.53 at 25 m, silent beyond page max). Controls unchanged: vanilla/MP/CM bot aim + audio, GuideBot steering, music/voice volume, turret root aim, shoot-doors, trichord, economy/spread/lead. Exceptions 0, saves untouched, rollback hash named before any temporary deploy.

## Action Split
- **You:** deploy/flight call — staged `AC00518F` on slice3 base; nothing live changed. Bots will track steadier but slow types will lag honestly, and D3 positional sounds will carry much farther — your call whether that lands with the integrated deploy.
- **Coding agent:** none dispatched; slice4 complete staged. Next slice per ranked modifiers only on go.
- **Muse:** on deploy go, bad-control-first engine proof above, then flight brief spatial per system; verify live hash before/after, saves untouched.
