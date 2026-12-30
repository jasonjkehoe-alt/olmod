# Dec30 Wave B census remainder — staged F5005458, NOT deployed

Status: **MERGED onto boss+WaveC+HUD+weapons lineage
(dec30-boss-wavec-hud-merge-2026-12-30 0373fbd / staged
33AB9F01) + BUILT + VERIFIED + STAGED
`F5005458E60DD8A45A65769C385A1DA7EEA75D6C7B05D8B83C9C950A2C30D4F`
at `D:\dec30-waveb-staged\GameMod.dll` + 15 staged sidecars
`D:\dec30-waveb-staged\sidecars\`, NOT deployed, NOT
flight-proven.** Live at last parent update 92E5225E;
33AB9F01 superset deploying closed — coordinator re-pins
deploy to whatever live is then, game-closed only.
OLMod branch dec30-waveb-census-2026-12-30 (689c8a9 WaveB,
acd5f78 merge, 72f9c62 harness), pushed private olmod-d3.
Converter branch dec30-waveb-census-conv-2026-12-30
8fa8d295 on bc6c72cc, pushed private origin.

## Implemented (general rules, no level coords in C#)
- Finale rendering: graft mesh bounds RecalculateBounds+80m
  pad (was fixed 80m — 162m BossChamberLava / 135m
  LargeVolcanoPlane frustum-culled), graft materials
  double-sided (_Cull=0). L15 lava/volcano/Hellion, L14
  Starrunner.
- Artillator L13: Gunboy->GunboyPowerup, ProxMine->
  ProxMinePowerup (TIMEBOMB) identities; vehicle-kind
  pickup slots produce; vehicles record owner
  matcen_production active. Mystery identity still loud
  earmark (no wrong orb); Temp Bolt empty stays empty.
- TNT L15: tntcrate.oof graft generated; stationary
  vehicle prods solid+shootable (collider+Destroyable),
  reap decrements spawner once. Vehicles active.
- Monitors L14: converter parses Dallas texture_info
  (11 faces), aSetTextureForMonitors expands to face
  swaps; DLL monitor_texture applies ApplyDallas per
  face. Matcen groups A/B/C (4/5/5 names from Dallas
  loops) -> matcen_group_enable physical (vehicles +
  production gate). Powerup producers gated by Dallas
  matcen enable. Fuelcen: room_fuelcen by name+num,
  GuideBot Find Energy skips off rooms (player recharge
  consult still unbuilt, named).
- Dallas unknown reduction: flicker/strobe physical
  (room pulse; rates named approximation), matcen_set_
  values caps physical, trigger/velocity/physflags/AI
  mode/drop/ship/scripted-death/weather/popup/cloak/
  controls/deform/cinematic-camera/base-alert/bypass-
  display/matcen-puzzle recorded with named physical
  gaps. **unknown_dallas_fns = {} all 15 staged.**
- Envelope/energy staged sidecars: envelope L4 98, L5 2,
  L6 8, L13 11; L7/L9/L14 derivation yields 0 placeholder
  portal faces (verified zero, no invented cap; escape
  end_level/timer/cinematic actions already present).
  Energy L13 3 (was missing), L10 0 (no RF_FUELCEN rooms),
  others as deployed (L11 3 already, audit stale).
- C Deck L13 origin matcen: converter room-centre
  fallback emission + sidecar pos_source fallback.
  Reconverge owed: GEOM_ONLY L13 convert ran (intermediate
  written, census warn-only) but d3_mtcn unavailable in
  that convert path, matcen emission not exercised —
  L13 reconvert after converter merge with Wave A.
- Sweitzer L2 rescue chain + Meteor1 L10 spewers already
  consumer_active deployed; no code change, flight
  verdict owed. L11 escort goal: Dallas-completed, no
  aGoalCompleted route — named blocker. L12 EndBoss
  already armed deployed (audit stale).

## Verification (staged F5005458)
- Build 0 errors. Harness FAILS 0 staged; control
  33AB9F01 FAILS 10 (bounds, Gunboy, ProxMine, Mystery,
  enemy-slot, TNT stationary, train, matcen gate,
  fuelcen gate).
- Gates FAILS 0 (81 checks, 13 warns); smoke L1-L15
  staged sidecar+DLL FAILS 0; dual-root staged copies
  PASS 16/16.
- Converter helper test PASS with bad controls (monitors
  11, groups 4/5/5, empty table []).
- Saves manifest 32 files read-only; poc/saves/Slot1/
  bot bolts untouched (no live writes at all).

## Merge order
1. OLMod: this branch already contains 33AB lineage;
   deploy F5005458 + staged sidecars together game-closed
   after re-pin (sidecars additive; older DLL ignores new
   ops, new DLL on old sidecars logs recorded-only).
2. Converter: merge 8fa8d295 with Wave A reconverts;
   then L13 reconvert for C Deck emission, L14 reconvert
   optional (staged sidecar already carries monitors).

## Flight brief (after deploy, quit/relaunch)
L15 finale: lava plane + volcano plane + Hellion visible
from arena edge, TNT crates solid/shootable. L14 monitors
change texture on bypass events; matcen groups stop/start
powerup rooms. L13 Artillator drops Gunboy/ProxMine.
L5/L13 envelope barriers block placeholder portals.
GuideBot Find Energy skips fuelcen-off rooms.

## Action split
- You: nothing until coordinator deploys game-closed;
  then flight above.
- Coding agent: branches above; do not touch poc, Slot
  1/saves, bot bolts, upstream.
- Muse: verify live hash after deploy, read flight log
  monitor/group/TNT/Artillator lines.
