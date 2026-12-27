# Dec 26 engine-fix slice 3 — energy/AB economy + bot spread/lead (staged only)

## Flight / Bug Diagnosis Header
- **Log verified:** live DLL `2E7239C8DF3B7D1E2B49FA4E5EBB10C19999622B3721682688799DDFC2CA7B1F` (unchanged, re-hashed after staging); slice2 staged `A871428D…300E7` (7,005,184 B); slice3 staged `9DF831ED8F8E3D655E158FD945F007354A67A2F76BD00A49350AC6126A7AC23A` (7,010,304 B) at `D:\dec26-enginefix3-staged\GameMod.dll`. Game not running; saves untouched; D: free 45.3 GB (>20 GB gate).
- **Trigger anchor:** ranked modifiers #2/#3/#6 (`dec26-engine-modifiers.md` + ship/bots slices, `dec26-bot-audit.md`): energy regen/converter, bot spread/lead, AB duty.
- **Control check:** bad controls slice2 `A871428D` and live `2E7239C8` fail the slice3 harness 8 checks each (no D3Economy, no spread/lead scaling = stock economy class); stock duty oracle 0.444 vs staged sim 0.667.
- **Proven vs. Open:** proven = D3-source formulas, tank/spread/lead pure decisions, delivered sims/ratios, census, gates/cecil/smoke on staged DLL. Open = engine/flight proof (not deployed), earmarks below. Two census claims corrected on source: stock has **no passive energy regen consumer** (decompile: `BonusStat.ENERGY_REGENERATION` is an enum only; "energy regens" was lore in a PlayerWeapons comment), and the converter was **not inert** (D3PickupCoverage auto-convert 20/s, 2:1, floor 100 already live). Stock boost also *did* cost energy (0.5/s while burning) — the inverse of D3's recharge-paid model.

## Artifact
- Branch `dec26-enginefix-slice3-economy-accuracy-2026-12-26`, worktree `D:\dec26-enginefix3-olmod-wt`, base slice2 `6146948`.
- Code commit `5cfb762` (this report committed on top).
- Staged DLL `9DF831ED…AC23A`, 7,010,304 B. **Staged only — not deployed, not flight-proven.** Push: private `origin` only; `olmod-d3` held.
- Preserved: slice2 AI goals, slice1 doors/particles, trichord, fixall, bot-AI movement, music (ancestry-checked in verifier).

## Economy shipped (D3 sidecar-bound SP only, `IsD3Level` gate)
New `GameMod/D3Economy.cs` owns a D3 tank and drives stock fields as gate+display around `PlayerShip.FixedUpdateProcessControlsInternal`:
- Tank 5 s (`AFTERBURN_TIME`), burn −1/s, forward ×1.6 with punch ×1.8 above 90% tank ramping 1.0→1.8 across 80–90% (object.cpp verbatim; punch applied in D3Trichord desired magnitude, so diagonal stacking composes; single-axis boost terminal 31.1 m/s at full tank, 17.3 m/s at/below 80%).
- Recharge only with burn key released, 2 tank-s/s, costing 1 energy per tank-second (5 energy/full refill), gated energy >5. Holding the key on an empty tank recharges nothing (D3 truth). No overheat lockout: partial tank burns immediately.
- Stock 0.5/s burn drain refunded exactly each tick; stock heat zeroed pre-tick (overheat trigger/sound unreachable), overheat timer used only as the empty-tank gate, heat written back as 5−tank so the D3 HUD burn gauge reads tank %.
- Tank full on fresh level start; derived from serialized `boost_heat` on save/checkpoint/carry (`PlayerShip.Deserialize`, tank = 5−heat; old stock-heat saves migrate approximately). Overdrive cheat keeps full tank; charge-attack neither burns nor recharges.
- No-regen: alien weak-energy volume refill (`AddWeakEnergy` 15/s to 10) blocked on D3 levels; energy-center `AddEnergyDefault` (15/s to 100) stands — D3 has energy centers. Energy pickups no longer relieve boost heat (display overwritten from tank).
- Converter unchanged (already shipped): auto-convert 20 energy/s at 2:1 above 100 energy, shields cap 200, 6 placed converter pickups censused. This slice makes the energy it spends finite.

Delivered duty/energy: sim 10 cycles burn 50.0 s / recharge 25.0 s, **duty 0.667** (stock feather 0.444, full-burn lockout cycle 0.50), energy spent **50.0 = 5.0/cycle recharge-paid** (stock 2.5/cycle burn-paid, upgrade-scaled). Energy-gate sims: energy 5 → no recharge; 5.5 → tank 0.52 then gate closes; held-empty → tank/energy unchanged.

## Accuracy shipped (scale input, identity tiers, no difficulty shift)
`D3Difficulty.FiringSpreadHalfConeDeg` / `LeadFieldScale`, applied in `RobotAi.Apply` (placed/matcen/save-load/reveal), raw `fire_spread` fraction now parsed exact from sidecar `ai.raw` (derived degrees were fraction-as-radians capped at 15, not invertible for Tailbot 0.4; fallback inverts on older sidecars):
- Spread field = D3 half-cone: `max(frac, floor[d]) × fs(d) / 65536 × 360 / 2`, fs 16768→5000 Trainee→Insane, floor {0.30, 0.15, 0, 0, 0}, rebel-team exempt via `ai_flags`.
- Lead fields (both `AI_target_lead_scale` and `AI_target_lead_insane`, flat lerp) = `2 × lead_accuracy / dl_aim_overall[d]`, 0 at Trainee. The ×2 compensates stock `MaybeLeadTarget` double-counting the target diff (aim = 2·diff + vel·LeadScaleFactor), which the census had not counted — old delivered lead was overall/2 of D3, not overall.

Delivered half-cone ° (median frac 0 / squid 0.02 / tailbot 0.4), old in brackets:
| Tier | Median | Squid | Tailbot |
|---|---:|---:|---:|
| Trainee | 13.82 (0) | 13.82 (1.15) | 18.42 (15.00) |
| Rookie | 5.70 (0) | 5.70 (1.15) | 15.19 (15.00) |
| Hotshot | 0 (0) | 0.60 (1.15) | 11.96 (15.00) |
| Ace | 0 | 0.44 | 8.73 |
| Insane/+ | 0 | 0.27 | 5.49 |

Delivered lead ratio vs D3 (median lead 0.72): Trainee 0 (D3 zero), Rookie–Insane+ **1.000** (old 0.10/0.20/0.40/0.50/0.50). Census L1–L15: 69 types, spread nonzero 14 (max 0.4), lead median 0.72 / zero 13, rebel = Seeker only, AB pickups 22.

## Verification (staged `9DF831ED`)
- Verifier `tools/verify_dec26_enginefix_slice3.py`: **CHECKS 62 FAILS 0**; bad controls slice2 + live fail 8 each. D3-source token oracles, sidecar census, delivered ratio tables, ancestry, diff allowlist vs `6146948`.
- Gates G1–G9: **FAILS 0 / WARNS 13 / CHECKS 78**, G9 asset ratchet 814 rows. Unknown-Dallas ratchet FAILS 0 (55 fns/346 calls, recorded-only 435).
- Harmony/cecil: **FAILS 0**, patches 927 (+3 new), targets ok 905, ambiguous 0.
- Smoke L1–L15 vs live sidecars: **FAILS 0**.
- Logs beside staged DLL: `verify.log`, `gate-runner.log`, `ratchet.log`, `cecil.log`, `smoke.log`, build log.

## Earmarks / blockers
- Rebel Trainee lead undeliverable by input scaling (stock `dl_aim_overall[0]=0` zeroes any field; Seeker only) — needs a `LeadScaleFactor` patch if Jason wants it.
- Spread shape: stock disc (`insideUnitCircle`, no bank) vs D3 per-axis uniform square + bank roll; max cone exact, per-axis RMS ratio 0.866. Fixed-angle stock weapon paths (boss/special, deliberate-miss 0.5 s offset ~9.5°) bypass `m_firing_spread`/lead norm — untouched.
- Lead shape: stock near-range ramp (<12 m), 30° angle cap, carrier projectile speed for time-of-flight, and no Hotshot+ thrust prediction (D3 `ApplyConstantForce` when lead ≥0.4) remain stock/unbuilt.
- Difficulty change mid-level: spread/lead fields are set at apply time (same class as existing netted speeds); stock dl scales move instantly, ours refresh on reveal/matcen/save-load.
- AB: levels with no AB pickup record keep stock unlock and get the with-item 2/s recharge (granted/carried model, not D3 1/s no-item rate); boost-speed upgrade 1.75 no longer applies on D3 levels (old save keeps only direction weighting); tank-from-heat save migration approximate; energy-dry primary auto-switch behavior unproven (hold-identity stands, comment corrected).
- Converter auto-convert vs D3 hold-key remains the named deviation (no spare binding); it will drain energy >100 to shields while AB recharge needs energy >5 — interaction is D3-shaped but flight feel owed.

## Engine proof owed (deploy approval + hands-off window)
Bad control first (slice2/live): stock heat duty/overheat lockout, Trainee median bot spread ~0 / lead ratio 0.10 at Rookie. Fixed: `[D3Economy] tank economy active` log; full burn 5 s no lockout, release recharge 2.5 s costing 5 energy, held-empty stays empty, energy ≤5 blocks recharge, punch kick at full tank; HUD burn gauge = tank %; Trainee bots visibly spray (13.8° half-cone) and never lead, Rookie bots lead a strafing player, Hotshot squid tightens to 0.60°. Controls unchanged: vanilla/MP/CM boost+accuracy, GuideBot, shoot-doors, death fireball, trichord diagonals, converter drain. Exceptions 0, saves untouched, rollback hash named before any temporary deploy.

## Action Split
- **You:** deploy/flight call — staged `9DF831ED` on slice2 base; nothing live changed. Trainee will feel much sloppier bots and AB will feel stronger/more available but energy-hungry — your call whether that lands with the integrated deploy.
- **Coding agent:** none dispatched; slice3 complete staged. Next slice per ranked modifiers only on go.
- **Muse:** on deploy go, bad-control-first engine proof above, then flight brief spatial per system; verify live hash before/after, saves untouched.
