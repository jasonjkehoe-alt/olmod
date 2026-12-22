# Upgrade screen removal + upgrade globes census (Jason go) — Dec 22, 2026

**Outcome: DEPLOYED DLL-only, DEPLOY FAILS: 0. NOT flight-proven.
Relaunch required.** Stock end-of-level upgrade screen is skipped
on D3 sidecar-bound SP levels only; upgrade points are suppressed
on every D3 path; the 3 invented L1 secret orbs are removed at
runtime (secret tally moved to real D3 pit powerups) and the
converter no longer emits them. Stock / MP / CM untouched
(CM_UPGRADES is a different MenuState, never redirected).
Ownership released to class 13.

## Flight / Bug Diagnosis Header
- **Log verified:** no flight log — pre-flight deploy. Heads
  verified first: converter origin/main
  `874c7b396695bfaf850176530ba8f89783cb5199`, OLMod olmod-d3
  live==main `c98782e1a21f518fae1d8fd706aa4e3f28e40a94`, live DLL
  `53fe647095f48932392b5eeb084f911060f37620bf2db35df3a5a2f80b0b07d5`
  at Steam `olmod-0.5.14\GameMod.dll`, poc windows
  `847291cf00d59cd462a65c8724da717c1ea0b01d734b5b6cd2050d922a570735`,
  game closed, D: 3,729,264,640 B free. After: DLL
  `e86d193376cd47bf08b74ab526ca0d694761ed63d610927a5d135c9d7492433e`
  (3,470,848 B) staged == deployed SHA-256, OLMod `4c49db4`
  pushed olmod-d3 live+main (never origin), converter
  `efab304f` origin/main, poc unchanged. Snapshot
  `D:\level-history\2026-12-22-upgrade-save\` (pre/post DLL +
  hashes.txt), not NAS-queued (DLL-only). D: 3,277,295,616 B
  free after (convert temp; NAS pull/prune still owed).
- **Trigger anchor:** Jason go Dec 22 ~08:13 CT queued after
  GuideBot batch, before class 13; claimed ~09:30 CT.
- **Control check:** verifier
  `tools/verify_upgrade_save_dec22.py` PASS FAILS: 0 pre- and
  post-deploy, incl. real GEOM_ONLY L1 convert rc=0
  (work/poc asserted). Bad controls FAIL as designed: harness
  on pre-fix DLL (D3UpgradeScreen absent), mutated census,
  pre-fix intermediate UPGRADE_L1 == 4 vs new convert == 1.
  Stock/MP/CM controls in harness keep points and screen.
  Live smoke staged + post-deploy L1/L2 LIVE SMOKE FAILS: 0,
  goals L1 6/6 L2 18/18, sky PASS L1/L2 (levels untouched).
- **Proven vs. Open:** proven on disk — stock flow from the
  real Assembly-CSharp (ilspycmd), census counts, pure
  decisions, convert emission, deploy hash. Open — everything
  in flight: menu redirect in the real campaign transition,
  secret-orb removal in the live .sp, save/load/death in game.

## Stock flow (real DLL, not decompile namespaces)
EscapeLevel grants +1 point (+1 super NGP) -> DEBRIEF ->
LEVEL_RESULTS -> AdvanceLevel (serializes player incl. points,
pending next level) -> GoToNextBriefing routes
ENTITY_BRIEFING -> UPGRADE_MENU unless CM or LevelNum 0, then
-> LEVEL_BRIEFING (PLAY_GAME if no description). Item
UPGRADE_L1/L2 + cryotube bonus call AddUpgradePoint;
InitializeForNewGame seeds points from loadout;
Serialize/Deserialize carry them through saves, checkpoints,
secret return, advance carry. D3 campaign mission loadout
already seeds 0/0.

## Fix
- `GameMod/D3UpgradeScreen.cs` (new): gate = add-on SP +
  sidecar pair bound (format/schema/level_tag/sp_file +
  sp_sha256 == .sp hash; pre-bind check because geometry is
  not loaded at menu time; fail-open to stock). Hooks:
  ChangeMenuState redirects UPGRADE_MENU -> LEVEL_BRIEFING /
  PLAY_GAME performing UpgradeUpdate CONTINUE's exit work
  (UpdateUpgrades + serialize advance data, points zeroed);
  AddUpgradePoint suppressed; EscapeLevel / AdvanceLevel /
  InitializeForNewGame / Deserialize zero points;
  StartLevel zeroes + removes legacy secret orbs.
- Points suppressed, not converted: D3 has no currency to
  convert into; inventing XP/score would be scaffold. Bought
  stock upgrade levels in old saves left alone (can no
  longer be bought on D3 levels).
- `GameMod/D3Sidecar.cs`: PickupRecord gains IdentityVia +
  Secret (typed-or-null; older sidecars read null/false).
- Converter `d3_build.py`: no secret-orb entity; secret flag
  on lowest real D3 pit powerup (fails loud if none / no D3
  identity). `d3_sidecar.py`: secret flag alone is not an orb;
  real identity preserved.

## Upgrade globes census (thoughts + evidence)
D3 source, all 15 SP, parse-level: ITEM 1,924; Afterburner
22 [1,1,1,2,2,1,3,2,1,0,1,2,2,2,1] + GunboyPowerup 52
[0,0,2,0,18,0,0,7,2,4,3,2,6,3,5] = 74 real UPGRADE_L1
carriers; shield 318, energy 295 (untouched). Live L1-L10
emitted UPGRADE_L1 50 [4,1,3,2,20,1,3,9,3,4] = 47 real
(14 Afterburner + 33 Gunboy, exact D3 art/consumers) + 3
invented secret orbs (L1 only, no D3 object, converter code
said so). UPGRADE_L2 emitted: 0 everywhere. Each L1 pit
already holds real D3 powerups 0.34-0.54 m from the invented
orb (4packConc / Energy+Shield+Homing / Shield+4packConc+
Homing), so the orb was pure scaffold clutter duplicating
the pit reward. Verdict: remove orbs, keep real carriers,
secret tally on the real pit item. After: live visible
UPGRADE_L1 50 -> 47 (runtime removal), future reconvert
L1 intermediate 4 -> 1 (Afterburner only; secret-flagged
real 3: 4packConc, Energy, Shield; shield/energy in
intermediate 24/37 == D3 L1 source control).

## Earmarks
1. Bought stock upgrade levels / ship unlocks in an old save
   still apply on D3 levels (points can no longer be earned
   or spent there). Strip-on-D3-entry is a Jason call.
2. Secret-flagged real item light dimming: runtime flag set
   after Item start, so no dimming this load; after a
   reconvert the flagged item dims 0.7/0.6 like stock
   secrets. Flight judges.
3. L11-L15 secret/upgrade behaviour materializes at class 13
   (source carriers counted above; no orbs emitted there).
4. Between-levels save loaded in a fresh process: points in
   the save are zeroed on Deserialize; D3 identity carry
   re-derivation is the pre-existing CampaignCarry earmark.

## Flight brief (relaunch first)
1. Campaign L1: finish level -> results -> Continue: NO
   upgrade screen; straight to L2 briefing/play, loadout
   carried, no upgrade-point HUD messages.
2. L1 trapdoor pits: no green orb; real pit powerup counts
   as the secret (results secrets tally).
3. Save mid-L1, load it; die and restart: no points, no
   upgrade screen on restart briefing path.
4. Stock level / CM: upgrade screens unchanged (control).
Log: `[D3UpgradeScreen]` skip/suppressed/removed lines.

## Action Split
- **You:** relaunch, fly campaign transition + pits + save/
  death; judge secret tally.
- **Coding agent:** class 13 next (peek-deploy L11-L15 +
  campaign extension); NAS pull/prune before big converts
  (D: ~3.28 GB).
- **Muse:** check flight log loaded DLL `e86d1933...`,
  [D3UpgradeScreen] lines; keep L1/L2 controls 6/6, 18/18.
