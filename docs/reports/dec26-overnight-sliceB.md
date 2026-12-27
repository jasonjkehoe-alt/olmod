# Dec 26 2026 overnight slice B — bot fidelity burn-down

## Flight / Bug Diagnosis Header
- **Log verified:** live DLL re-hashed this session =
  `F08FFF829070E4D88CC6B9879F69C89AC579EEA3237F36E2FA9B2A1087FE4D1A`
  (7,026,688 B, slice6, parent deploy landed; trichord
  `2E7239C8…` superseded). Base branch
  `dec26-enginefix-slice6-radius-speed-2026-12-26` @ `bb8f083`.
  Staged slice B DLL `D:\dec26-sliceb-staged\GameMod.dll`
  SHA256 `9DE56A750B034EBBBF30B96DFB83AB7039C32625A251E4DCAAD04939F36C4AB6`
  (11,998,720 B). **Not deployed. Saves / Slot 1 / game untouched.**
- **Trigger anchor:** parent task Dec 26 22:54 CST, reports
  `dec26-bot-audit.md` + `dec26-engine-fixall.md`.
- **Control check:** harness on staged DLL PASS; same harness
  on slice6/live `F08FFF82…` FAIL 13 and slice5 `43C52B54…`
  FAIL 13 (bad controls). Converter verifier bad controls:
  pre-slice weapon map fails predicate; pre-slice embedded
  clip list leaves 34 clip slots open. Armor control:
  `AIGame3.cpp` AlienBoss has `EVT_DAMAGED`, `AIGame.cpp` zero.
- **Proven vs. Open:** Proven (T0–T2 arithmetic/census/render):
  bodies, weapon representability + ratios, clip closure,
  armor-none, AIS script census + pure band decisions,
  gates/smoke on staged DLL. Open: T3 engine-observed
  delivery and T4 Jason flight for everything in this slice;
  delivered loudness; named earmarks below. Nothing here is
  flight-proven.

## Counts before → after

| Dimension | Before | After |
|---|---|---|
| Wrong bodies | 27 types / 471 placed | 0 types / 0 placed (38/69 types grafted, rest carrier-true) |
| Graft models in DLL | 15 | 42 (11,500 tris total) |
| Embedded graft textures | 162 | 269 (+107 PNG) |
| Weapon batteries inactive | 14 sidecar records / 4 types | 0 (62/62 batteries representable, 44 armed types) |
| Bot clips missing | 29 false-staged + 22 unstaged measured (census claimed 59; measured 51 + collector) | 0 open bot clip slots; 56 embedded `botclip_*.wav` (53 new) |
| Armor unknown | 69 types | 0 — none proven for all 69 |
| AIS circle earmark | 10 types / 245 placed | 0 circle by name; per-script kinds below |
| Asset registry robots missing | 529 | 0 |
| Asset registry weapons_bot missing | 14 | 0 |
| Bot registry T0 pass / T1 pass | — | 338 / 394 cells; claimed_done still false everywhere |

Priority bodies grafted first: Tailbot (60, fullrestailbot.oof,
304 tris), supertrooper (53, superlegs.oof, 120), Shark (52,
sharc.oof, 278), Sparky (50, sparky.oof, 282), Lance (43,
lance.oof, 182) — plus thresher, Orange sickle, Spyhunter,
Nomadskiffgreen, nomad ufo, L15 Stinger, Flak, L15 Tailbot,
red supertrooper, L11 Stinger Boss, L15 Thresher, Tracker,
cons monitr droid, L10 guard, rg unit, Jugg, L11 Tailbot
Boss, Joshbot, Moverbot, nomad fast, L11 Sixgun Boss,
L11 Thresher Boss. Real D3 `.oof` from hog via
`gen_robot_graft_dec26.py`; render proof
`D:\dec26-sliceb-staged\dec26-sliceb-render-proof.png`
(27 rows, D3 hog panel vs graft-data panel, tri counts equal
every row).

## Weapons (all 69, D3 truth + consumer)
New mappings in `OVERLOAD_WEAPON_MAP`: Robot EMD (Tailbot,
burst ×8, 2 s cycle, dmg 0.6, 18 m/s, range 90 m), EMDblob
(Manta Ray, dmg 3.5, 60 m/s, range 102 m), Cyclone Pack
(Hood, dmg 10+10 impact, 16 m/s, range 9.6 m), Omega
(Stormtroopergreen, DPS 20 → tick 0.1 s, dmg 2.0/tick,
range 10 m from WeaponFire.cpp electrical acquire).
Delivered ratios (consumer arithmetic, T2): damage 1.0
(player_damage; missiles direct+impact), projectile speed
1.0 (velocity × 0.20; speed-cap weapons extend life to hold
range 1.0), rate 1.0 (battery waits, dps floor for Omega),
range 1.0 (speed × life). supertrooper + Sparky confirmed
genuinely unarmed in table.gam (no armed battery) — closes
"unarmed-unverified". Census tool:
`tools/bot_fidelity_census.py` (69 types, 1,758 placed in
live sidecars, 62 batteries, 13 melee types).

## Audio closure + volume
Every distinct bot clip named by L1–L15 sidecars that was
absent from poc is now embedded byte-identical from hog
(29 false-staged + 22 unstaged + collector + EMD/Cyclone
fire clips). Consumers with embedded fallback:
BotWeapons, DoorBotSounds, BotKeyframeDriver, BotMelee.
Volume: sound-page `import_volume` carried and applied per
slot class (voice own-source, per-step fire, anim, melee);
delivered loudness vs D3 is T3-unknown. Remaining open clip
values are non-bot: `Default` placeholder + 6 Vox briefing
stems (no decoded WAV, pre-existing census row).

## Armor (all 69)
None. table.gam generic page has no armor/resistance/shield
field (parser field-for-field vs `manage/generic.cpp`);
`armor_scalar` is ship-pages only; D3 `damage.cpp` applies
armor to players/ships; robot resistance would need an
`EVT_DAMAGED` script hook and `AIGame.cpp` has zero such
handlers. HP + difficulty scalar is the whole story
(Tubbs/Swatter settled exceptions preserved).

## AIS script-goal census
Converter now captures generic script name/module/override,
derives `script_class`, emits `ai.script_class`; DLL parses
it, with embedded gname→class census table for current
sidecars (named earmark, retires on reconvert). Circle
earmark replaced: Stinger family 5 types/131 placed →
`ais-stinger` (Evader1 bands far, melee charge <10 m =
50 D3 units, hurt switch pure `StingerMeleeMode`), Sixgun +
L11 Sixgun Boss 49 → `ais-sixgun` (dormant hold → move-
relative), Spyhunter 28 → `ais-spyhunter` (wander unseen /
Evader1 seen), Manta Ray 24 → `ais-mantaray` (get-around
bands), Hood 13 → existing `ais-skiff` (its D3 class is
Skiff). Script census all 69: 29 no module, rest by class
in census JSON (`D:\dec26-sliceb-census.json`).

## Verification
- Converter verifier `tools/verify_sliceb_dec26.py`: PASS
  all checks incl. real GEOM_ONLY convert L1 RC=0
  (work/poc populated first — fresh-worktree trap).
- DLL harness: staged PASS (kinds, Stinger mode, script
  table, DecideAction bands, 269 graft_tex + 56 botclip
  resources); slice6/live and slice5 bad controls FAIL 13.
- Gates G1–G10 on staged DLL: **FAILS 0 / WARNS 13 /
  CHECKS 89**, self-test bad controls all fail as designed.
- Smoke L1–L15 on staged DLL: **FAILS 0** every level.
- Baselines regenerated: asset registry (robots missing
  529→0, weapons_bot 14→0, audio_census false-staged
  29→0) and bot registry (body/weapons/sounds/hp/ai dims
  census-measured T0/T1, T3/T4 unknown, claimed_done false).

## Named earmarks
- Tracker texture `weak00`: no `.ogf` in either hog, not in
  poc; cleared-donor fallback + loud log at runtime.
- EMD orange spinner: poc `emd` mesh + orange tint (real
  orange model textures differ; mesh_key alias).
- Cyclone Swarm spawn ×6 homing: no consumer; direct-hit
  mapping only.
- Omega: arc visual + energy leech unbuilt; DPS tick
  approximation.
- SpyHunter BOMB_ATTACK (EMD-hit ticking bomb/summon)
  unbuilt.
- MantaRay/Skiff squad + leader formation unbuilt.
- Sixgun weapon-disable-while-dormant unbuilt (movement
  dormancy only); Stinger random mode-flip timer + runtime
  hp feed unbuilt (pure mode function proven).
- Embedded script-class table until reconvert emits
  `ai.script_class`; sidecar weapon `consumer_active` and
  `clip_staged` flags stale until reconvert (registry reads
  converter truth meanwhile).
- Delivered loudness T3; stock pool cue volume/distance
  folding (slice 4 earmark stands).
- T3 engine proof + T4 flight owed for all of slice B.
  DLL grew ~5 MB (textures + clips) — watch load time.

## Action Split Footer
- **You:** flight verdict after parent deploys staged DLL
  `9DE56A75…` — Tailbot/Shark/Sparky/Lance look, Stinger
  close-charge, Sixgun dormancy, Hood skiff bands, EMD/
  Cyclone/Omega feel, bot voice audibility.
- **Coding agent:** none dispatched; slice B complete as
  staged unit. Next job candidate: reconvert sidecars to
  emit `ai.script_class` + fresh weapon/clip flags, retire
  embedded tables.
- **Muse:** on deploy, re-hash live DLL, fetch flight log,
  check graft/clip fallback logs (weak00 named), compare
  against this report's counts.
