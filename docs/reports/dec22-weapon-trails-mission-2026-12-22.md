# Grind class 11 — weapon art/trails/particles/clips remainder + countermeasures/inventory + held models (Dec 22 2026)

**Outcome: DEPLOYED (DLL-only + converter census ratchet),
DEPLOY FAILS: 0. NOT flight-proven.** Secondary D3 smoke
trails now render (rsa.oaf real frames) for Homing/Smart/
Mega/Napalm Rocket/Black Shark; mission-item inventory
consumer completed (all nine identities, none rides stock
ENERGY). No reconvert, no poc rebuild (D: ~6.16 GiB).
Relaunch required.

## Flight / Bug Diagnosis Header
- **Log verified:** no flight log — pre-flight deploy. Live
  DLL before `40a06217a2f8b81819aa0539bf55ab192479c49d30911a6029534a42aaafb2d6`
  (class 10), after staged/deployed hash in commit record
  below. Converter `d717ac06`, OLMod `ad36ee1` at dispatch.
  Game verified closed (no Overload.exe/olmod.exe)
  immediately before deploy.
- **Trigger anchor:** coordinator dispatch Dec 22 ~04:35 CT,
  grind class 11, census-first.
- **Control check:** verifier
  `tools/verify_weapon_trails_mission_dec22.py` PASS
  FAILS: 0 incl. GEOM_ONLY L1 real convert rc=0 (work/poc
  asserted, D3_MIN_FREE_GB=2 sanctioned override); bad
  controls FAIL (pre-fix DLL harness rc=1 D3WeaponTrail
  absent; mutated census fails). L1/L2 goals 6/6, 18/18.
  Sky PASS L1/L2/L9/L10. Smoke staged L1/L2/L9/L10 LIVE
  SMOKE FAILS: 0; post-deploy smoke in commit record.
- **Proven vs. Open:** proven on disk — census exact all
  15, harness pure decisions, smoke/sky/convert, render
  proof PNG. Open — everything in flight: trail density/
  size feel, mission pickup HUD/grant in scene, counter-
  measure deploy (earmark 1), poc grafts (earmark 2).

## Census BEFORE (recounted Dec 22, all 15 SP parse-level)
- ITEM pickups **1,924** all 15. Consumer classes:
  globe 777, secondary 610, primary 157, countermeasure
  **54**, cloak 53, gunboy 52, buddy 48, super_laser 27,
  mission_item **25**, quad 23, afterburner 22,
  invulnerability 21, rapidfire 19, unknown 12,
  security_key 8, fullmap 6, converter 6, security_pass 4.
  Headlight placed 0 all 15 (grant exists, no instances).
- Countermeasures 54 all15 / **34 live L1-L10**: Chaff
  19/11, ProxMinePowerup 11/10, Seeker3pack 13/9,
  Betty4pack 11/4. Counts recorded by D3PickupCoverage
  (chaff 10, prox 1, seeker 3, betty 4 defaults); **no
  deploy consumer** — weapon pages are robot-spawn based
  (Chaff->ChaffBomb, ProxMine->ProxMine robot,
  SeekerMine->Seeker, betty->BettyBomb; table.gam), no
  sidecar section carries them, poc has pickup item
  meshes only. Deploy = converter sidecar emission +
  poc deployed models + input binding decision (Jason
  plays controller; Gunboy auto-deploy / F4 menu are the
  only precedents). Named earmark, not faked.
- Mission items 25 all15 / **15 live**: Data Cartridge
  5/4 (already consumed), Seismic Disruptor 4/4, Virus
  Sample 2/2, Rgcartridge 7/1, Covert Transmitter 1/1,
  Camera Monitor 1/1, Landpoint 1/1, Data Interface 1/1,
  Bypass Connector 3/0. Before: only Data Cartridge had
  a spec; the other **11 live rode stock ENERGY grant**.
  Poc item meshes for the eight new identities are NOT
  staged (checked poc-vanilla assets).
- Weapon art/trails/particles/clips: primaries 10 +
  secondaries 10 records per level, all fire_built.
  Smoke fields: Microwave `MicrowaveTrail`, MassDriver
  `MassRing`, secondaries `rsa` x5 (Homing/Smart/Mega/
  Napalm Rocket/Black Shark), rest empty. Particles:
  Microwave/EMD `bluespark`, MassDriver
  `SmokeTrailVortex`, Impact Mortar `orangespark`,
  Mega/Napalm Rocket particle = explode art. Explode
  art consumed Dec 21 (D3WeaponExplosion, 38 sets staged,
  SAMPLE TEXTURE unresolved). Secondary Smoke parsed in
  DLL since Dec 16, **never consumed** before this job.
  Primary smoke/particle not parsed by DLL (sidecar
  weapon_page carries them).
- Held models: **no held/viewmodel data carried anywhere**
  (no held_model in converter/sidecar; D3 cockpit has no
  viewmodel). Pickup models + ship gunpoints + HUD weapon
  images (Dec 21) are the carried equivalents, consumed.
- Impact damage: parsed (primaries ImpactGenericDamage,
  secondaries ImpactPlayer/GenericDamage) but not applied
  as a separate direct-hit term; D3 semantics unproven in
  repo docs and damage tuning is Jason-owed — not flipped.
- Locked untouched: bot bolts, Squid plasma, concussion,
  Microwave/Orbot rings; Napalm stream/Omega arc/EMD spin
  not regressed (no primary fire/visual code touched).

## What landed
- **DLL `D3WeaponTrail`** (in `D3WeaponExplosion.cs`):
  tracked secondary shots with non-empty sidecar smoke
  spawn growing billboard puffs from the staged real D3
  `rsa.oaf` 3-frame set (`mat_weaponfx_rsa_*`, Dec 21
  staging). Distance-interval cadence 0.6 m, puff life
  0.35 s, size 0.3 -> 0.8 m (render-proof tuned: first
  0.4 m/0.5 s/1.0 m read as solid opaque band offline).
  One puff per tick max, cap 64 tracked, fail-open, log
  `[D3WeaponTrail] tracking/untrack ... puffs=N`.
  Wired in `PlayerSecondaries.ApplyShot/AfterExplode/
  Tick`. Stock carrier trail renderers are already
  disabled by the mesh graft, so no doubling.
- **DLL `D3PickupCoverage`**: eight new mission specs
  (seismicdisruptor, virussample, rgcartridge,
  coverttransmitter, cameramonitor, landpoint,
  datainterface, bypassconnector), grant = mission
  inventory flag + HUD message, `HasMission(id)` query.
  Graft misses fail open to stock carrier at 1x (poc
  earmark); grant consumer is the slice.
- **Converter** `d3_pickup_identity.py`: taxonomy truth
  ratchet — cloak/invulnerability/converter/fullmap/
  headlight (Dec 18), buddy (Dec 20 NapalmStream),
  mission_item (this job) move to ESTABLISHED;
  NO_CONSUMER = {unknown_pickup} only. Coordinated
  identities +8. Baselines L1-L10 `no_consumer`
  **95 -> 1** (L10 memoryplasma unknown stands);
  `countermeasure_no_consumer` 34 unchanged.
- Render proof: `docs/reports/dec22-weapon-trail-rsa-render.png`
  (real staged rsa frames composited at shipped cadence/
  size; head marker positional only).

## Counts AFTER (expected runtime; NOT flight-proven)
- Smoke trails: 0 -> **5 secondary identities** every
  level (Homing/Smart/Mega/Napalm Rocket/Black Shark).
- Mission inventory consumed: live 4 -> **15/15**,
  all15 5 -> **25/25** (L11-L15 materialize class 13).
- Census no_consumer live 95 -> **1**; countermeasure
  recorded-not-deployed **34 live / 54 all15** stands.
- ENERGY-fallback pickups: 0 before and after (fallback
  sentinel already 0; mission items rode ENERGY carrier
  with stock grant, now D3 grant).

## Deploy / disk / NAS
- Game verified closed immediately before deploy;
  DEPLOY FAILS: 0; staged == deployed SHA-256 (certutil);
  snapshot `D:\level-history\2026-12-22-weapon-trails-mission\`
  + hashes.txt, not NAS-queued (DLL-only pattern),
  nothing pruned. D: 6,157,049,856 B at dispatch.
- Commits: see git log (converter origin/main; OLMod
  olmod-d3 live+main, never origin). live-state.json
  preserved uncommitted.

## Named earmarks (open, exact)
1. **Countermeasure deploy consumer** (34 live / 54
   all15): needs converter sidecar emission of the four
   weapon/robot pages (Chaff/ProxMine/SeekerMine/betty
   in `converters/d3_bot_weapons.py` table.gam data),
   poc deployed models (betty.OOF/ProxMine.OOF/seeker.OOF
   + ChaffBomb/BettyBomb robots), DLL deploy behaviours
   (chaff decoy vs homing, prox proximity blast, seeker
   homing mine, betty bounce), and Jason's input binding
   decision (controller). Counts already recorded in
   `D3PickupCoverage.s_counters`. Poc+reconvert after
   disk/NAS headroom; do not fake with auto-deploy.
2. **Mission-item poc grafts**: eight identities have no
   `mesh_<key>_item` in poc; stock ENERGY orb visual at
   1x stands until poc rebuild stages real D3 models
   (search hog generics first). Grant/HUD already D3.
3. **Primary smoke/particle trails**: MicrowaveTrail
   (ring locked — needs Jason go), MassRing +
   SmokeTrailVortex (MassDriver), bluespark (EMD,
   not flight-proven spin — do not regress). DLL parser
   does not read primary smoke/particle; sidecar carries
   them in weapon_page. Art staged (microwavetrail/
   massring/smoketrailvortex/bluespark sets in poc).
4. **Secondary particle/spawn art remainder**: Impact
   Mortar orangespark, Mega/Napalm Rocket particle =
   explode set, Smart/Cyclone/Mega/Impact spawn patterns
   carrier's (PlayerSecondaries header), submunition
   smoke (Swarm rsa) untracked.
5. **Impact damage** direct-hit term unapplied
   (semantics unproven; Jason damage tuning owed).
   Blast radius carrier's; homing 2.0, Omega range, quad
   economy, Gunboy defaults untouched (Jason-owed).
6. **Trail cadence/size/life approximation**: D3 weapon
   page carries no trail rate; 0.6 m/0.35 s/0.3-0.8 m is
   flight-tunable (`D3WeaponTrail` constants).
7. Unknown pickups 12 all15 (fuse, icons, emitter lens,
   anti-virus program, recon interface, memoryplasma,
   damkey-2/3/4): identity taxonomy only, no consumer
   claimed; icons/damkeys ride security-key route live.
8. L11-L15 mission/countermeasure/trail materialize on
   class-13 peek deploy (sidecar data already universal).

## Flight brief (relaunch first)
- Fire Homing/Smart/Mega/Napalm Rocket/Black Shark:
  grey D3 smoke trail should stream behind the missile.
  Concussion/Frag/Guided/Cyclone/Impact Mortar: no trail
  (D3 page smoke empty — correct).
- L9 Seismic Disruptor / Covert Transmitter, L7 Virus
  Sample, L10 Rgcartridge/Camera Monitor/Landpoint/Data
  Interface: pickup should show its D3 name, not grant
  energy. Model still looks like an energy orb (earmark 2).
- Log: `[D3WeaponTrail] tracking Homing smoke=rsa`,
  `untrack ... puffs=N`; `[D3PickupCov] granted
  seismicdisruptor mission inventory flag set`.

### Action Split Footer
- **You:** relaunch, fly homing missiles + L9/L10 mission
  pickups; judge trail density/size; countermeasure
  input binding call when ready.
- **Coding agent:** next grind class 12 (geometry);
  countermeasure deploy + mission poc grafts after
  disk/NAS headroom + binding decision.
- **Muse:** on flight report fetch log, check loaded DLL
  hash + [D3WeaponTrail]/[D3PickupCov] lines, keep L1/L2
  controls 6/6 and 18/18.
