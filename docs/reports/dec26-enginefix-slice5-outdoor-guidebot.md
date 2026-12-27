# Dec 26 engine-fix slice 5 — outdoor ship speed x1.3 + GuideBot cap 12 (staged only)

## Flight / Bug Diagnosis Header
- **Log verified:** live DLL `2E7239C8DF3B7D1E2B49FA4E5EBB10C19999622B3721682688799DDFC2CA7B1F` (unchanged, re-hashed after staging); slice4 staged `AC00518F…CE6BF`; slice5 staged `43C52B5432F7D74BC84E2241E78E02CC923F1CD47FD660C0E5418C36CB74001F` (7,019,008 B) at `D:\dec26-enginefix5-staged\GameMod.dll`. Game not running; saves untouched; D: free 48.5 GB (>20 GB gate).
- **Trigger anchor:** ranked engine modifiers / GuideBot reports: D3 outdoor thrust scalar missing, GuideBot lead collapses to stock terminal 6.7 m/s when the player falls behind.
- **Control check:** bad controls slice4 `AC00518F` and live `2E7239C8` fail the slice5 harness 3 checks each (no `D3GuideBotSpeed`, no outdoor trichord decisions = indoor speed outdoors + 6.7 m/s behind-player lead class); delivered sims below reproduce both stock shapes before the fix.
- **Proven vs. Open:** proven = D3-source formulas, pure classification/speed decisions, delivered sims/tables, terrain census, gates/cecil/smoke on staged DLL. Open = engine/flight proof (not deployed), earmarks below.

## Artifact
- Branch `dec26-enginefix-slice5-outdoor-guidebot-2026-12-26`, worktree `D:\dec26-enginefix5-olmod-wt`, base slice4 `662cabf`.
- Code commit `e8087f9` (this report committed on top).
- Staged DLL `43C52B54…74001F`, 7,019,008 B. **Staged only — not deployed, not flight-proven.** Push held (no push this slice).
- Preserved: slice4 turn/audio, slice3 economy/accuracy, slice2 AI goals, slice1 doors/particles, trichord, fixall, bot-AI movement, music (ancestry + prior-slice harness checks in verifier).

## Outdoor shipped (D3 sidecar-bound SP only)
`GameMod/D3Trichord.cs`: D3 `object.cpp` ObjDoControl — `if (OBJECT_OUTSIDE(obj)) speed_scalar *= 1.3f`, multiplying the whole thrust vector (all axes, afterburner forward included). `OBJECT_OUTSIDE` is BOA room truth (roomnum is a terrain cell), so detection reuses the proven RotatingLights classification shape, not bounds alone:
- Bound sidecar `terrain_bounds` present + ship inside bounds + at least one containing segment + **every** containing segment a terrain cube (16x8x16 AABB, `SkyLightGate.IsTerrainCubeSize`, containing set from `RotatingLight.ContainingSegmentSizes`). The every-segment clause is load-bearing: terrain cubes overlap building interiors (L3 seg 4805 over indoor 3108), so bounds/current-segment alone would speed the ship indoors. Overlap, no-segment, outside-bounds, and no-terrain all classify indoor (scalar exactly 1.0).
- Scalar composes **after** trichord stacking on the same `moveDir`, including single-axis cruise/boost where trichord scale is 1.0. Cruise control needs no separate path: `cc_move_vec` is the same axis input the trichord consumer reads, held or momentary, so held cruise gets stacking + outdoor scalar like stick input.
- Classification cached (rescan on level/segment change, >4 m moved, or 0.25 s); transition log `[D3Trichord] outdoor=… seg=… pos=…`. Fail-open indoor on any lookup failure.
- Census L1–L15 sidecars: terrain on 13 levels (L1 596 cubes … L9 17,845, L12 23,309); L4/L14 `terrain_bounds` null = never outdoor, indoor control levels.

Delivered ship terminal speed m/s, upgrade 0 (indoor -> outdoor):
| Case | Indoor | Outdoor |
|---|---:|---:|
| Cruise 1-axis | 14.2 | 18.4 |
| Cruise 2-axis | 20.0 | 26.1 |
| Cruise 3-axis trichord | 24.6 | 31.9 |
| Boost 1-axis | 17.3 | 22.5 |
| Boost trichord | 25.8 | 33.5 |

Indoor unchanged exactly (scalar 1.0, trichord thrust scale 1.0 single-axis — harness control).

## GuideBot shipped (D3 sidecar-bound SP only)
New `GameMod/D3GuideBotSpeed.cs`. Stock hologuide (decompile): path speed 20, drag 1.5, lead factor `1.5-min(20,dist)/20` (terminal 20.0 player-close, 13.3 at 10 m, **6.7 at >=20 m behind** — the farther behind, the slower it leads), follow factor `min(20,dist)/20` (13.3 far, 6.7 at 10 m). D3 GuideBot is a physical robot under a `max_velocity` cap (`AImain.cpp` AIMoveTowardsDir goal velocity, normal scale 1.0); delivered cap 12 m/s at converter scale, player-distance independent:
- Lead/goal submodes (incl. commanded GO_AWAY return): terminal **12.0 flat** — behind-player lead 6.7 -> 12, near-player lead capped 20 -> 12.
- Follow `GO_TO_PLAYER`: `min(12, 1.2*dist)` — 12 at >=10 m, 6.0 at 5 m, 2.4 at 2 m (arrival shaping kept, far follow capped 13.3 -> 12).
- Wander/start: `min(12, stock)` — near-player calm preserved, never above cap.
- Mechanism preserves route behavior: postfix on `Robot.DoPathfindMovement` adds only corrective force `(desiredAccel-stockAccel)` along the same destination direction stock used. `AI_path_move_speed` is never written, so steering readers deriving desired speed from it (autopilot maxSpd, BnodeNav Aim) see the exact stock field; destinations, waypoints, portal lines, reach radii, goal routing untouched (verifier: no destination/submode writes, steering files not in diff). Aim/turn untouched.
- Deactivate/energy truth: stock drains player energy per tick (`dl_hologuide_energy_rate[difficulty]`) and auto-deactivates after the 30 s timer in follow/wander; D3 has neither (inventory robot, no drain/timer in Descent3-src, returns only on command). On D3 levels the exact drain is refunded each `DoModeGuidebot` tick (rate by reflection from the same table, refund = rate x FRAMETIME_FIXED, no cap invention) and the deactivate timer is held at game_time+30 in a prefix so expiry can never fire. Commanded return/wheel/goals untouched; existing steering timer refreshes become harmless.

Delivered GuideBot terminal m/s (stock -> delivered):
| Mode | d0 | d5 | d10 | d20 | d40 |
|---|---|---|---|---|---|
| Lead | 20.0->12.0 | 16.7->12.0 | 13.3->12.0 | 6.7->12.0 | 6.7->12.0 |
| Follow | 0.0->0.0 | 3.3->6.0 | 6.7->12.0 | 13.3->12.0 | 13.3->12.0 |
| Wander | 20.0->12.0 | 16.7->12.0 | 13.3->12.0 | 6.7->6.7 | 6.7->6.7 |

Sims (force/drag ODE, dt 1/60, 5 s from rest): lead-behind stock 6.7 vs delivered 12.0; lead-close 20.0 vs 12.0; follow-far 13.3 vs 12.0; follow-near delivered 6.0. Delivered never above cap 12 in any mode/distance.

## Verification (staged `43C52B54`)
- Verifier `tools/verify_dec26_enginefix_slice5.py`: **CHECKS 32 FAILS 0**; bad controls slice4 fail 3, live fail 3. D3-source token oracles (object.cpp x1.3, AImain max_velocity), stock decompile oracles (20/1.5/lead factor/energy/deactivate), terrain census, delivered tables, ancestry, diff allowlist vs `662cabf`.
- Gates G1–G9: **FAILS 0 / WARNS 13 / CHECKS 78**, G9 asset ratchet 814 rows. Unknown-Dallas ratchet FAILS 0 (55 fns/346 calls, recorded-only 435).
- Harmony/cecil: **FAILS 0**, patches 932 (+2 new), targets ok 910, ambiguous 0.
- Smoke L1–L15 vs live sidecars: **FAILS 0** (all 15 levels rc 0).
- Logs beside staged DLL: `verify.log`, `gate-runner.log`, `ratchet.log`, `cecil.log`, `smoke.log`, build log.

## Earmarks / blockers
- Outdoor classification cache: transition can lag up to 0.25 s / 4 m at a boundary the segment index does not report; D3 switches instantly at the room boundary. Charge-attack slide penalty still returns stock thrust whole (pre-existing trichord limit), so outdoor scalar is also off during charge. Mouse-slide diagonal still gets no trichord stacking (pre-existing), though the outdoor scalar does apply to its thrust.
- GuideBot acceleration shape is stock force/drag exponential (tau 1/1.5 s), not D3 `max_delta_velocity` stepping; cap is delivered flat 12 at every difficulty (no Diff_ai_speed scaling — revisit only on flight evidence). GuideBot page max_vel is not in the sidecar, so cap 12 is the modifiers-report value, not a per-level data read.
- Arrival overshoot: lead indoors now arrives at up to 12 m/s where stock behind-player lead gave 6.7; destination shaping is unchanged, so tight-doorway overshoot is the flight risk to judge. Energy refund depends on the reflected `dl_hologuide_energy_rate` table; if a future build renames it, refund silently stops (log line) while speed/deactivate hold stand.
- Removing auto-deactivate changes stock hologuide expectations: bot stays out in follow/wander until commanded back; that is D3 truth, but Jason's flight call.

## Engine proof owed (deploy approval + hands-off window)
Bad control first (slice4/live): outdoor cruise stays 14.2, GuideBot lead with player 20 m+ behind crawls ~6.7, energy ticks down with bot out, follow/wander deactivates ~30 s. Fixed: `[D3Trichord] outdoor=True` transition at terrain exit (L1/L3/L6 canyon), cruise ~18.4 and trichord ~31.9 outdoors, indoor exactly 14.2/24.6, L4/L14 never outdoor; `[D3GuideBotSpeed]` active log, lead holds ~12 with player behind, follow caps 12 far / eases near, route/waypoints unchanged, energy flat with bot out, no auto-deactivate in follow/wander, commanded return still works. Controls unchanged: vanilla/MP/CM ship + GuideBot, trichord indoor, turn/audio/economy/doors. Exceptions 0, saves untouched, rollback hash named before any temporary deploy.

## Action Split
- **You:** deploy/flight call — staged `43C52B54` on slice4 base; nothing live changed. Outdoor flight gets properly faster and the GuideBot will actually lead at 12 instead of crawling when you fall behind, and it will stop draining energy/auto-deactivating — your call whether that lands with the integrated deploy.
- **Coding agent:** none dispatched; slice5 complete staged. Next slice per ranked modifiers only on go.
- **Muse:** on deploy go, bad-control-first engine proof above, then flight brief spatial per system; verify live hash before/after, saves untouched.
