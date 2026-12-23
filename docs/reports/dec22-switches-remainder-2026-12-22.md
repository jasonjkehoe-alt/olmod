# Dec 22 switches remainder — graft harvested, cooling models found — STAGED, NOT deployed

**STAGED ONLY, coordinator bundles. NOT flight-proven.**
Live DLL untouched `330ece86…9d83` (re-hashed start+end);
nothing deployed, no reconvert, no poc rebuild.

## Flight / Bug Diagnosis Header
- **Log verified:** olmod 0.5.14 (`olmod.exe -modded`), game
  1.1.1886.0, Unity 2017.4.10f1. Session `output_log.txt`
  50,536 lines, last write Dec 22 19:14 CT, quit 19:14 —
  AFTER the 17:33 bundle deploy, so this flight DID have
  the switch graft build. Live DLL on disk
  `330ece868586f0404cf50f641ab92c7c3be6f02b51eeb3afb8a82601174c9d83`
  (3,645,952 B). Level: D3 CAMPAIGN L3 only
  (`[D3Bind] d3_sp_level03 sp_sha256=c674c7181a8c BOUND`).
- **Trigger anchor:** log 14777–14791 —
  `[D3SwitchGraft] preloaded 0 switch texture(s),
  donor=False antliteDonor=False` (×7, once per switch)
  then `grafted 0 of 7 stock switch(es)`. First preload
  13207: `0 switch texture(s), donor=False
  antliteDonor=True`. Hits: RadioDoorSwitch1 ×12 from
  41140, RadioDoorSwitch2 ×5 from 41214, RadioToggle1-4
  from 41296 — dispatch + AmbSwitch3 sound fired
  (41137/41210/41287), play_anim `no_carrier NO CARRIER
  BOUND`. Screenshots: shooting the stock switch beside
  the laser (image-693cca07), dome/HUD (image-adc7d215).
- **Control check:** poc bundle container (manifest)
  contains `mat_prop_newswitch_moving_3` and
  `prop_tex_funkyeffect5` — both loaded fine in flight
  (antliteDonor=True, lightning bolt texture 13304) —
  and does NOT contain `prop_tex_warning1/greycap/
  antlite000` or `mat_prop_newswitch_0` — exactly the
  assets that failed. Same check, known-good vs broken,
  opposite results. Generator control: regenerating
  lukeleverswitch.OOF matches shipped graft shape exactly
  (parts/tris/subtex). Verifier bad control: live DLL
  lacks harvest/cooling strings, built has them.
- **Proven vs. Open:** Proven on disk — container
  reachability, census, build, verifiers, smoke, render.
  Open — everything in flight: graft look/orientation/
  scale on stock carriers (incl. big cool00/cool10
  panels), lever throw, prefab-harvest load cost,
  texture coverage per level. NOT flight-proven.

## Jason's two sets, identified
Flight was L3 only, whose stock switches are exactly 7,
so (a) is the only pair besides the toggles and the
forcefield switch itself:
- (a) **RadioDoorSwitch1/2** (adjacent rooms left/right
  of the datalink/laser area) — model
  **`lukeleverswitch.OOF`**, gname Poly Switch L6-1,
  carrier stock. Positions (67.3,20.0,190.0) /
  (39.6,19.8,262.2).
- (b) **RadioToggle1-4** (data center) — model
  **`handleswitch.OOF`**, gname Handleswitch, carrier
  stock. Plus DataTransferSwitch `forcefieldswitch.OOF`
  — all 7 stock in flight, grafted 0.

## Root cause — why the 17:33 graft never applied
Not a missed model type, not poc unload timing. The poc
bundle **container** (loadable-asset manifest, 1,595
entries) does not list the switch textures or
`mat_prop_newswitch_0`: they are dependency-only assets,
reachable through prefabs/materials that reference them.
`bundle.LoadAsset<Texture2D>("prop_tex_warning1")` can
never return them. Preload therefore got 0 textures and
no donor; `Graft()` required `s_donor` specifically and
returned false despite the loaded antlite donor; its
retry called `Preload()` again, which **cleared the
cache first**, destroying even antliteDonor (log shows
antliteDonor=True at 13207, False from 14777). The
17:xx verifier checked poc file contents on disk
(UnityPy m_Name) — never runtime LoadAsset reachability.
Circular check, same shape as the verifier-circularity
lesson.

## Fix (general, DLL + converter taxonomy, no level hardcode)
OLMod worktree `D:\dec22-swrem-olmod-wt`, branch
`dec22-switches-remainder-2026-12-22` off live `8631333`
(fetched first; olmod-d3 main/live still `be2ff5e`,
nothing newer to preserve — bundle is local live).
- **Harvest preload:** merge (never clear) caches;
  harvest materials + every texture they reference from
  container materials, every loadable prefab in the poc
  bundle (`LoadAllAssets<GameObject>`, poc only, counts
  logged), and scene renderers at Bind. Dependency-only
  switch textures are reachable this way.
- **Donor fallback chain:** mat_prop_newswitch_0 →
  antlite donor → harvested moving_3 → stock carrier's
  own material. A missing texture/donor can never block
  the D3 geometry again; missing texture = donor
  untextured, logged.
- **Cooling controls solved:** table.gam generic pages —
  Cooling Control L6-1 = **`cool00.OOF`** (144 tris),
  L6-2 = **`cool10.OOF`** (76 tris). Geometry generated
  into SwitchGraftData (13 models now;
  `tools/gen_switch_graft_cooling.py`, lukelever control
  PASS); DLL gname fallback covers live sidecars with
  model null; converter taxonomy filled (below) so
  reconverts carry the model directly.
- Lever anim / sound / hit dispatch unchanged — they
  already worked in flight; anim was blocked only by
  the missing graft (`PlayAnim` needs GraftRoot).

Converter worktree `D:\dec22-swrem-conv-wt`, branch
`dec22-switches-remainder-2026-12-22` off origin/main
`3382cf8b`: SWITCH_TAXONOMY cooling models
None → cool00.OOF / cool10.OOF (2 lines). No reconvert
run (DLL fallback covers live sidecars; next reconvert
picks it up). Taxonomy now matches table.gam generic
model for all 16 rows (checked).

## Census — stock-switch remainder = 0
Live L1–L15 sidecars: **94 stock switches**, all
graftable. By model: handleswitch 24, forcefieldswitch
21, tntswitches 14, lukeleverswitch 11, matcenswitches
7, switch10 3, switch40 3, purgetorchswitch 3,
switch20 1, switch50 1, cedbutton 1, cooling null 5
(cool00 ×1 CoolerMain + cool10 ×4 CoolControl1-4, L7).
Per level stock: L1 0, L2 2, L3 7, L4–L6 0, L7 14,
L8 7, L9 4, L10 13, L11 16, L12 7, L13 3, L14 9,
L15 12. **Remainder 0 — no earmark needing Jason's
approval for geometry.** Texture earmark only (below).

## Staged artifact
- `C:\dec22-swrem-stage\GameMod.dll` — 3,667,456 B —
  SHA256 `89ae6d7933dca7b3f9cb2ca9b51c17cd61ab8985625264a400fb278e29bb7d05`
  (built foreground MSBuild Release Rebuild, RC 0;
  first build failed CS1061 GetTexturePropertyNames —
  Unity 2017.4 has no such API — fixed to fixed texture
  slots, Console.cs precedent).
- Base = live bundle `8631333` / DLL `330ece86…`.
  DLL-only deploy; no .sp/sidecar/poc/zip change.
  Sky gate N/A (no reconvert).
- Render: `dec22-switches-remainder-render.png`
  (lukelever / handleswitch / cool00 / cool10 exact
  graft geometry, poc texture avg colours, donor grey
  where texture missing in poc).

## Verification
- `tools/verify_switches_remainder_dec22.py --dll staged
  --base-dll live`: **FAILS: 0** (census remainder 0,
  container non-reachability + controls, harvest reaches
  L3 textures, DLL strings vs live bad control, source
  guards).
- `tools/verify_l3_switches_dec22.py` harness on built:
  hit → anim frame → script unlock/toggle **PASS**;
  its bad-control checks FAIL as expected now because
  live already contains the (broken) graft — noted, not
  a regression.
- Smoke gate staged DLL: L1/L2/L3/L7 **LIVE SMOKE
  FAILS: 0** each.
- Generator control lukelever shape = shipped: PASS.

## Earmarks
- Textures absent from poc entirely (donor untextured,
  geometry still exact D3): blueplasma, cedlogobiege,
  cedlogobiege2, metalpanel02x/06x/07x, p-covfloor3.
  Affects switch20/40/50, cedbutton, purgetorch, and
  cool00 (metalpanel07x + blueplasma faces) / cool10
  (blueplasma faces). Poc texture export is the proper
  fix, separate job.
- Prefab harvest loads all poc prefabs at
  PostLoadCleanup (261 prefabs, no instantiation);
  counts/time logged — flight-judged load cost. Targeted
  prefab list is the fallback if load hitches.
- Graft orientation/scale inherits stock carrier
  transform (inverse-scale compensated); cool00/cool10
  are big panels (rad ~7.5 m / ~4 m at 0.20 scale) —
  flight-judged.
- Embedded geometry table remains interim architecture.

## Deploy steps (coordinator bundles; game closed first)
1. `tasklist /FI "IMAGENAME eq olmod.exe"` — none running.
2. Backup live DLL, hash-verify `330ece86…9d83`.
3. Copy staged (or bundle DLL containing this branch)
   over `olmod-0.5.14\GameMod.dll`, hash-verify.
4. Post-deploy smoke L1/L2/L3/L7, expect FAILS: 0.
5. Git ff main/live + push only on Jason's explicit yes
   (held). Branch push only until then.
Rollback: restore backup DLL `330ece86…` (game closed).

## Flight brief (after deploy + relaunch, D3 CAMPAIGN L3)
- Datalink adjacent rooms: both switches are D3 lever
  panels (lukelever), not stock buttons. Shoot
  Switch1 — lever throws, clunk, door stays locked.
  Shoot Switch2 — lever throws, RadioDoor unlocks.
- Data center: RadioToggle1-4 are D3 handle switches;
  shoot each — handle flips, all four on drops the
  RadioArmory field. Bump a Radio switch: nothing
  (shoot-only). DataTransfer switch: D3 forcefield
  switch model.
- Log: `[D3SwitchGraft] preloaded … switch prop_tex`,
  `harvested … material(s)`, `grafted 7 of 7`,
  `play_anim … graft PLAYING`. Any `grafted 0` or
  `donor=null` = fix failed, report it.
- L7 (when reached): CoolerMain + CoolControl1-4 are
  D3 cooling panels (cool00/cool10), not stock buttons.

## Action Split
- **You:** flight verdict after coordinator deploy
  (levers, toggles, log grafted 7 of 7).
- **Coding agent:** done — branches + staged DLL +
  verifier/render above; no deploy, no main/live push.
- **Muse:** coordinator bundles; on deploy hash-verify,
  smoke, then read graft/play_anim log lines after
  Jason's flight.
