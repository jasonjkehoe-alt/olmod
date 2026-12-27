# Slice 6 (final engine-fixall): bot radius/collider + speed cap + registry/G10 — STAGED

Dec 26 2026 evening. Base slice5 branch
`dec26-enginefix-slice5-outdoor-guidebot-2026-12-26`
HEAD `2146408`, DLL `43C52B54`, all preserved
(ancestry + diff allowlist in verifier).

## Flight / Bug Diagnosis Header
- **Log verified:** no flight log — staged only, game not
  launched, nothing deployed. Live DLL re-hashed
  `2E7239C8DF3B7D1E2B49FA4E5EBB10C19999622B3721682688799DDFC2CA7B1F`
  unchanged; slice5 staged `43C52B54…74001F` retained.
- **Trigger anchor:** task Dec 26 20:10 CST, slice6 final.
- **Control check:** verifier bad controls slice5 + live
  DLLs FAIL the slice6 harness (types absent); GuideBot
  (slice5 cap 12, no radius row), turrets (max_vel 0 ->
  null speeds, pinned), vanilla/MP (never latched) are
  explicit controls. Known-good carrier control:
  Repeater poc sphere 7.59 m already true-size, stands.
- **Proven vs. Open:** proven = table.gam census all 69,
  pure consumer decisions (harness 42/42), distortion
  census, gates G1–G10/ratchet/cecil/smoke on staged
  DLL. Open = engine-observed delivery (T3) and flight
  (T4); registry records both unknown, claimed_done
  empty. Staged ≠ deployed ≠ flight-proven.

## Artifact (exact)
- Staged DLL `D:\dec26-enginefix6-staged\GameMod.dll`
  SHA-256 `F08FFF829070E4D88CC6B9879F69C89AC579EEA3237F36E2FA9B2A1087FE4D1A`,
  7,026,688 bytes. NOT deployed. Saves untouched.
  Push held (both repos).
- OLMod branch `dec26-enginefix-slice6-radius-speed-2026-12-26`,
  worktree `D:\dec26-enginefix6-olmod-wt`, code commit
  `5bc52eb` on `2146408`.
- Converter G10 branch `dec26-enginefix-slice6-g10-2026-12-26`,
  worktree `D:\dec26-enginefix6-conv-wt`, commit `1bf02d22`
  on fixall `e52c1853` (integration worktree untouched).
- D: free 46.9 GB at staging; slice5 staged retained.
- Logs beside staged DLL: `verify.log`, `gate-runner.log`,
  `ratchet.log`, `cecil.log`, `smoke.log`,
  `build-dec26-enginefix-slice6.log`, census6/prefab census.

## Radius / collider
- D3 truth: generic `size` (table.gam, extra.hog) is the
  collision radius; all 69 sidecar types extracted,
  0.95–112.2 D3 units = 0.1901–22.4351 m at scale 0.20.
  Correction: squid(CED) size is 10.812 units = 2.1624 m;
  the audit's 9.17 was the OOF OHDR model radius.
  Size/visual-radius median 1.15 (0.66–1.82): D3 hit
  sphere is deliberately larger than the model sphere.
- Sidecar `size_m` exists only 13/69, so sizes ride in
  generated `D3BotRadiusData.cs`
  (`tools/gen_d3_bot_radius.py`) — named earmark until
  the converter emits size on every `robots[]` record.
- Consumer `D3BotRadius` (latched D3 identity only,
  GuideBot excluded, reveal `"latched"` ignored, 0.5 s
  idempotent ticker for late graft spheres, fail-open):
  every non-trigger layer-11 SphereCollider resized to
  exact D3 world radius (local ÷ lossy scale); none ->
  one root sphere added, stock part boxes named residual.
  `_level_collider` (layer 15) exact when size ≤3 m or
  carrier already ~true-size.
- Delivered hitbox ratio before -> after (carrier 0.77 m
  default unless noted): Dragontorso 0.08 -> 1.0,
  Jugg 0.03 -> 1.0, Stinger 0.31 -> 1.0,
  squid(CED) 0.36 -> 1.0, Repeater 1.0 -> 1.0 (control),
  Tank1/Hangturret/Turret2 true-size carriers stand.
  Full 69-type table: census6.json beside staged DLL +
  verifier re-extraction vs table.gam (69/69 match).
- Earmark: Jugg/Dragontorso/Tracker level sphere keeps
  carrier 0.77 m (level ratio 0.03/0.08/0.14) — growing
  it at spawn risks physics ejection/sealed spawn;
  hitbox exact. Stock capsule level colliders stand
  (shape earmark); hitbox exact.

## Speed cap removal (slice2 earmarks retired)
- `D3BotSpeed` recomputes truth from raw sidecar fields
  (max_vel × scale × attack/flee/dodge percents, circle,
  max_delta_vel); no reconvert. Consumers: RobotAi stock
  fields, EvaderDriver goals, SurfaceWalker, ThiefSteal
  superthief, ScriptState objective path. Difficulty
  netting unchanged (D3Difficulty); accel not difficulty
  scaled and walker speed exempt, per AImain AIInit.
- Census distortion (placed basis, 69 types/1,758 placed;
  task's 22/555 differs by counting basis — verifier
  recomputes and gates these numbers): combat capped
  21 types/536, approach 12/153, dodge (8 m/s) 27/617,
  backoff 3/32, circle clamped 2–20 m 11/269.
- Examples truth -> capped, now delivered truth:
  L11 Stinger Boss combat 45.0 -> 12, Hood 27 -> 12,
  old scratch 24 -> 12, Thiefbot 23.76 -> 12,
  Stinger 18 -> 12, superthief 15.9 -> 12;
  Spyhunter circle 40 -> 20, Stinger 22 -> 20,
  Joshbot circle 0.2 floored 2, nomad circles 1.0/0.4
  floored 2. After ratio 1.0 by consumer arithmetic;
  engine displacement still T3-owed.
- Scale-recovery bug fixed: old clamped-circle fallback
  delivered Joshbot accel 70 vs truth 7.0 m/s² (scale
  read 2.0); sight/track rescue (500/800 × scale, never
  capped) restores scale 0.20. Stinger/nomad-ufo accel
  0.91×/0.56× also corrected.
- Circle bands now D3 gap distance (centre − bot size −
  player 1.3352 m, AImain dist_to_target_actual) with
  the D3 radius; BotSizeM no longer bounds-extents
  magnitude (√3 overestimate). AIS script-goal
  approximation remains the slice2 earmark — circle
  truth does not make AIS goals D3-true.
- Fallback: record without raw fields delivers capped
  derived value, named, ratio <1. Turret max_vel 0 ->
  null speeds exactly as before. Parser ranges widened
  so a future uncapped sidecar cannot refuse whole.

## Registry / G10
- `tools/bot_gate.py` (20/20 self-test bad controls),
  `tools/bot_registry.py` generator,
  `converters/levels/bot_registry_baseline.json`
  (191 types: placed 68, matcen_only 1, container_only
  27, omitted 39, never_place 56), gate_runner G10 +
  bad control, default gates now G1–G10.
- Honest cells: size_radius T0 pass 13 / fail 56
  (embedded-table earmark), speed T0 pass 69; T1 pass
  138 (consumer+harness); T2 unknown 949 / fail 3
  (level earmarks) / na 8 (stationary turrets);
  T3 unknown 960, T4 unknown 960, claimed_done none.
  Delivered-ratio evidence recorded with
  "consumer arithmetic, not engine-observed" — no
  greenwash; other 8 dimensions unknown everywhere.

## Verification
- Verifier `tools/verify_dec26_enginefix_slice6.py`:
  CHECKS 34 FAILS 0. Harness staged pass 42 fail 0;
  slice5/live bad controls fail. Independent oracles:
  table.gam re-extraction, sidecar distortion census,
  poc prefab carrier census (29), D3 source tokens.
- Gates G1–G10: FAILS 0 / WARNS 13 / CHECKS 89
  (G9 814 rows, G10 191 types, all 10 bad controls fail
  as designed). Unknown-Dallas ratchet FAILS 0
  (55 fns/346 calls, recorded-only 435). Harmony/cecil
  FAILS 0, patches 932, targets ok 910, ambiguous 0.
  Live sidecar smoke L1–L15 FAILS 0 on staged DLL.

## Earmarks (open, named)
1. Embedded radius table until converter emits size
   on every robots[] record (registry size T0 fail 56).
2. Level-collider carrier stands: Jugg/Dragontorso/
   Tracker + stock capsule shape; movement clearance
   ratio <1, hitbox exact.
3. Stock part-box residual where no layer-11 sphere.
4. AIS circle approximation (slice2) unchanged.
5. Accel coverage: Evader/Walker/thief/objective paths;
   stock navigation accel still carrier where stock
   owns movement.
6. Registry T2/T3/T4 unknowns; re-measure on deploy
   (evidence names staged consumer, no artifact hash).
7. Engine/flight proof owed; staged only.

## Engine proof owed (bad-control first)
- Radius: hit registration offset sweep at visual edge
  for squid(CED)/Stinger/Dragontorso/Jugg/turret +
  GuideBot control; slice5 DLL must reproduce carrier
  misses first. No sealed spawn/wall-clip, exceptions 0.
- Speed: displacement timing L11 Stinger Boss/Hood/
  Thiefbot, Spyhunter circle radius, Joshbot accel;
  capped slice5 control first.
- Rollback hash named before any temporary deploy:
  live `2E7239C8…`, slice5 `43C52B54…`. Saves untouched.

## Action Split
- **You:** approve deploy/flight window when ready;
  nothing needed now.
- **Coding agent:** none dispatched; slice6 + G10
  committed staged, push held.
- **Muse:** on deploy go, hash-verify staged F08FFF82,
  run engine-proof sweeps above, then flight brief.
