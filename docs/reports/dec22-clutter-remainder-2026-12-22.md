# Grind class 10 — clutter remainder + building set-pieces/vents (Dec 22 2026)

**Outcome: DEPLOYED (DLL-only + converter eligibility/baseline
ratchet), DEPLOY FAILS: 0. NOT flight-proven.** Clutter /
set-piece placed-object lights now cast real light: 55 eligible
instances live L1-L10, 40 more parse-level L11-L15 (95 total).
No reconvert, no poc rebuild (D: 6.16 GiB). Relaunch required.

## Flight / Bug Diagnosis Header
- **Log verified:** no flight log for this job — pre-flight
  deploy. Live DLL before `1aa126549df5fca82f3edb5e98050ae24a1509efe435afea92afd60545ac082f`
  (class 9), converter `ecbc8809` = origin/main at dispatch,
  OLMod `250f366`. Game verified closed (no olmod.exe)
  immediately before deploy.
- **Trigger anchor:** coordinator dispatch Dec 22 ~02:36 CT,
  grind class 10, census-first.
- **Control check:** verifier bad controls — harness against
  pre-fix live DLL FAILS rc=1 (ClutterLights type absent);
  mutated census expectation fails. L1/L2 controls goals
  6/6 + 18/18 (live sidecars + smoke goals_active). Sky PASS
  L3/L4/L6/L7/L9/L10 (levels gaining lights). Smoke staged
  DLL L1/L2/L4/L10 LIVE SMOKE FAILS: 0. GEOM_ONLY L1 real
  convert rc=0 (work/poc populated asserted;
  D3_MIN_FREE_GB=2 sanctioned override, D: 6.16 GiB).
- **Proven vs. Open:** proven on disk — census exact all 15,
  live join 55, harness pure decisions, smoke/sky/convert.
  Open — everything in flight: light intensity/look, carrier
  claim in scene, flicker waveform (approximation, below),
  directional cone (point approximation, below).

## Census BEFORE (recounted Dec 22, all 15 SP parse-level)
- Clutter placed PROP_CLUTTER **2,002**, carried CLUTTER
  **25** (the round-2 exclusions, unchanged): MatCenMapPeg 5
  (L15), Soundemitter 1 (L3), terrain planes 8 (L15),
  Dropship 3 (L3, class-9 vehicle earmark — not double
  counted), Mobilematcen 1 (L10, matcen class), boss rocks
  4 + TNTrockwall 1 (L15, scripted), L5PlatformClutch 2 (L6).
  Dropped 0. Round-2 +812 is materialized live L1-L10:
  sidecar objects PROP_CLUTTER == parse placed per level
  (86/246/165/330/44/49/50/87/146/106), .sp hash ==
  sidecar sp_sha256 all 10. L11-L15 parse-only
  (224/214/77/58/120 placed), no live .sp/sidecar yet.
- Building set-pieces: round-2 city set live in L4 (330
  placed, 301 city-keyword objects: Citydoor6 37, Citylight1
  36, Citydoor1 21, Citybench 19, Cityneonhandy 17,
  Citylampsmall 14, neon/signs); L11 warehouse Pboxlt etc.
  parse-only. No unplaced building set-piece types remain
  beyond the 25 exclusions.
- Placed-object lights (table.gam generics): 668 instances
  all 15 with light_dist>0 or OLF flags, **all
  consumer_active=false census** before this job except
  Rotatinglight2/3 fixtures driven by RotatingLights
  (58 instances L1-L10: Rot2 25 + Rot3 33).
  Eligible clutter lights (PROP_CLUTTER, dist>0, not
  rotating-owned): **95 instances / 23 types** —
  L3 5 (Blinking Red Light-DM 3, Rotatinglight1 2),
  L4 23 (8 Cityneon types), L6 1 (L5GhostLight),
  L7 6 (Flash Light L6-1 2, Rotatinglight1 4),
  L9 12 (Rotatinglight1), L10 8 (Flash L6-1/L6-2, Genlight),
  L12 6 (Repairunit), L13 4, L14 1 (Repairunit),
  L15 29 (BossCrystals). L1/L2/L5/L8/L11 eligible 0.
- Vents/spewers live L1-L10: 140 records, 79 consumer-active
  (steam carriers, SpewerState + Dec 20 tuning), 61 inactive
  all flame/explosion effects (MED_EXPLOSION etc.,
  steam_carrier=false, wired via SCRIPT DEACTIVATE — census
  by design, not unconsumed steam vents). No steam-vent
  remainder found.
- Animated clutter: round-2 23 types / 113 instances via
  hierarchy prefabs + ClutterAnimation general playback;
  timing is general cycle, not D3-tuned per type (unchanged
  earmark). Keyframes general records live per level
  (L1 7 … L10 22).
- LavaCrank 3 (L15, mine 152, animated): texture AntLite000
  absent from every hog/table.gam, exporter remap to
  TotalRust stands — approximation needing Jason's eye,
  unchanged (poc rebuild to fix, disk).

## What landed
- **DLL `GameMod/ClutterLights.cs`** (new): StartLevel
  consumer (priority 828). Eligible = PROP_CLUTTER +
  light_dist_m>0 + not Rotatinglight2/3 (universal by
  gname/type, no per-level literals). Point light at D3
  object pos, colour = generic rgb (lerp to rgb2 on
  OLF_PULSE_TO_SECOND), range = light_dist_m, intensity 1.0,
  shadows none. OLF_PULSE triangle period 2*time_interval
  (LoginAlarm reading). Carrier claim: nearest distinct
  mesh_prop_*/moving_sm-root within 2 m (destroyed prop
  takes its light), else standalone logged. Cap 256 loud.
  Fail-open. Log `[ClutterLights] bound X/Y …`.
- **DLL sidecar parse** (`D3Sidecar.cs`): placed_object_light
  deep-parsed; consumer_active=true accepted only when
  fields prove eligibility (active lie refuses whole);
  pre-Dec22 active=false sidecars derive eligibility from
  fields. objects[] parsed fail-open per record for the join.
- **Converter** (`d3_scripted_lighting.py`): eligibility
  mirrors `ClutterLights.IsEligible`; records now carry
  clutter_count + placed_types + specific inactive_reason
  (rotating-owned / dist-0 / non-clutter). Census baselines
  + syrupy snapshot ratcheted: inactive types
  L3 6→4, L4 15→7, L6 5→4, L7 9→7, L9 6→5, L10 6→3,
  L12 6→5, L13 7→4, L14 3→2, L15 6→5; active emit class
  added (23 types total). Next reconverts emit active=true
  (deploy DLL first — old DLL refuses active census kinds).
- Verifier `tools/verify_clutter_remainder_dec22.py`:
  **VERIFIER PASS, FAILS: 0** incl. GEOM_ONLY real convert,
  bad controls above. No shutil.rmtree; temp dirs only.

## Counts AFTER (expected runtime; NOT flight-proven)
- Clutter lights casting: 0 → **55 live** (L3 5, L4 23,
  L6 1, L7 6, L9 12, L10 8); +40 when L11-L15 deploy
  (BossCrystals 29 pulsing two-colour in L15).
- Placed/carried unchanged 2,002/25. Spewers unchanged
  79/140 active. Rotatinglight2/3 unchanged (owned).

## Deploy / disk / NAS
- Game verified closed immediately before deploy.
  DLL `1aa12654…` → staged/deployed hash in commit record
  below, DEPLOY FAILS: 0, snapshot
  `D:\level-history\2026-12-22-clutter-remainder\` +
  hashes.txt. DLL-only: no .sp/sidecar/poc change.
- D: 6,164,172,800 B free at dispatch, ~6.16 GiB after.
  NAS pull (coordinator, ~26 pending) untouched; nothing
  pruned (prune guard). Snapshot not NAS-queued (DLL-only,
  noted in hashes.txt).
- Commits: see git log (converter origin/main; OLMod
  olmod-d3 live+main, never origin). live-state.json
  preserved uncommitted (pre-existing modification).

## Named earmarks (open, exact)
1. **25 exclusions** remain carried: terrain planes 8 +
   MatCenMapPeg 5 + Soundemitter 1 are correctly not
   scenery; Dropship 3 + Mobilematcen 1 belong to class-9
   vehicle/matcen earmarks (73 placed vehicles/actors,
   22 vehicle slots — not claimed here); boss rocks 4 +
   TNTrockwall 1 need scripted boss-cave consumer;
   L5PlatformClutch 2 needs platform mechanism. Placing any
   needs poc rebuild + reconverts (disk/NAS headroom).
2. **Dist-0 lit clutter** (Cityneonhandy 17, Cityneonvol 1,
   Cityneonwhat7 1, Seismicstabilizer 4 live): D3 casts no
   light; texture emission only — correct, no consumer owed
   unless Jason wants glow wash.
3. **Non-clutter lit types**: GuideBot spewer carriers 38
   live (dist 5 m), switches Cooling Control/Poly Switch
   (L7) — own consumers, not ClutterLights.
4. **Flicker waveform** approximation: deterministic
   0.65–1.0 step hash ~8/s (FLICKERING), 0.88–1.0
   (FLICKER_SLIGHTLY); D3 exact waveform/flicker-field
   semantics not recovered. Intensity 1.0 tunable.
5. **OLF_DIRECTIONAL** Rotatinglight1 18: point light, not
   D3 cone — sidecar objects[] has no rotation; emit
   rotation + spot along fixture forward on a reconvert.
6. **LavaCrank AntLite000** texture remap (3, L15) and
   **animated clutter timing** general-not-D3-tuned
   (23 types/113 inst) stand.
7. L11-L15 clutter/set-pieces/lights materialize on
   class-13 peek deploy; BossCrystals/Repairunit lights
   ride along via sidecar data.

## Flight brief (relaunch first)
- **L4 city streets**: neon signs should now cast coloured
  flickering light (23 signs, range 2–6 m). Shoot one:
  its light should die with the sign.
- **L9 / L7 / L3**: Rotatinglight1 fixtures (12/4/2) cast
  warm steady light, range 16 m; L3 blinking red beacons
  pulse (3, range 12 m).
- **L10**: flash lights pulse red/orange, genlights flicker
  white. **L6**: one red ghost light.
- Controls unchanged: L1 rotating alarm lights, L2 prison.
- Log should show `[ClutterLights] bound 23/23` on L4,
  `12/12` L9, `0/0` L1/L2; no REFUSED/FAIL-OPEN lines.

### Action Split Footer
- **You:** relaunch, fly L4 city + L9; judge neon light
  strength/flicker and sign-death light behaviour.
- **Coding agent:** next grind class 11; earmarks above
  after NAS/disk headroom (poc slice).
- **Muse:** on flight report fetch log, check loaded DLL
  hash + [ClutterLights] bound counts per level, keep
  L1/L2 controls 6/6 and 18/18.
