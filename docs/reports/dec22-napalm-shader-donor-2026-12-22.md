# Napalm donor-shader fix (Jason Dec 22: fix all) -- Dec 22, 2026

**Outcome: branch only, NOT deployed, NOT merged, NOT
flight-proven.** Branch `dec22-napalm-shader-donor-2026-12-22`
off olmod-d3/live `c98782e` (fetched first; live==main at
c98782e, newer local stack 25fbecd/6048e03/3a7668c is its
ancestry, preserved). Worktree `C:\napalm-shader-olmod-wt`
(C: to spare D:, 3.76 GB free at end).

## Flight / Bug Diagnosis Header
- **Log verified:** no new flight log (audit was the trigger);
  heads verified on disk: olmod-d3/live `c98782e`, live poc
  windows `70085544` B sha256
  `847291cf00d59cd462a65c8724da717c1ea0b01d734b5b6cd2050d922a570735`.
  Built DLL (branch, undeployed) sha256
  `1c65e1758ca9292a120acc901ecfb6195c1293ed5126850e1ca51823e264b6fb`.
- **Trigger anchor:** Dec 22 audit: Shader.Find
  ("Particles/Additive") null in game (shader only in poc
  bundle), SaturateInPlace failed open alpha-blended opaque;
  spray preload lazy after bundle unload.
- **Control check:** verifier
  `tools/verify_napalm_shader_donor_2026_12_22.py` PASS=51
  FAIL=0 (harness 16/16). Bad control: 12 stacked real
  NapalmGunBlob frames alpha-blended, background visibility
  0.045 (opaque). Fixed additive stack visibility 1.000.
  Render `dec22-napalm-shader-donor-render.png` sha256
  `b1b7a4ed070dc4108de9b7ad402b17a0b6a3c0fc3a83f19fbe254bdfd74067e0`
  (player viewpoint, checker wall + bot, BAD vs FIXED labelled).
- **Proven vs. Open:** proven on disk -- donor shader name/
  blend in live poc, tint math, eager call sites, build
  0 errors, render mechanism. Open -- everything in flight:
  donor cache survival across bundle unload/level change,
  stacked brightness, spray continuity.

## Measured poc truth (UnityPy parse, live poc)
- Only 4 shaders in poc. `mat_laser_*_1/_2` (red/blue/green/
  purple/yellow) all carry **Particles/Additive, blend
  SrcAlpha(5)/One(1), ZWrite off**, tint (0.5,0.5,0.5,1.0).
  (Old comments saying One/One were wrong; tint alpha is the
  saturate factor.)
- `mat_napalm_blob_0..12`: Particles/Alpha Blended
  SrcAlpha/OneMinusSrcAlpha(10), tint (0.5,0.5,0.5,0.5),
  texA binary 0/255, 64x64.
- Explosion AA 14 / BB 13 / smoke 9 alpha-blended in poc
  (AA/BB saturate at runtime via same mechanism).

## Fix
- `NapalmStream.cs`: donor shader from poc materials
  (`mat_laser_red_1` first, then red_2/blue/green/purple/
  yellow _1/_2), shader name verified == Particles/Additive,
  cached (`s_additiveShader`/`s_donorName`), Shader.Find only
  as fallback. `SaturateInPlace` clones frame mats onto the
  donor shader, tint `SaturateTint(val)` =
  (0.5,0.5,0.5,0.45*val) (fragment alpha 0.9*val*texA =
  FIREBALL_ALPHA*val, SrcAlpha/One adds texRGB*that, exact
  D3 saturate), queue 3000, returns bool, retryable.
  Fade-bucket clones use SaturateTint(1-b/8); fade set
  rebuilds if a later preload saturates after an early miss.
- Eager spray preload: `PlayerWeapons.PreloadAssets` and
  `BotWeapons.LoadBoltAssets` (before its early return) call
  `NapalmStream.PreloadAssets()` inside the bundle window;
  lazy NoteFiring call remains fallback.
- Saturate retry outside count guards in PlayerWeapons/
  BotWeapons; D3DeathExplosion AA/BB retry on preload.
- Loud logs: `donor shader cached donor=mat_laser_red_1
  shader=Particles/Additive`, `spray frames=13 donor=...
  saturated=True`, `napalm saturate clones=N donor=...
  tint=(0.50,0.50,0.50,0.45)`; ERROR logs (once until
  success) if donor missing / spray frames=0.
- Damage/timing/diameter/spacing unchanged. Locked bot
  bolts/rings untouched. Omega arc + LightningChain still
  Shader.Find Particles/Additive (same null class, outside
  this napalm ask -- named, not touched).

## Build / verifier
- `dotnet build GameMod/GameMod.csproj -c Release`: 0 errors,
  18 pre-existing warnings, DLL sha256 above (3,461,632 B).
- Verifier parses live poc blend, source-checks donor/cache/
  tint/eager/loud-log, renders bad-vs-fixed stacked stream,
  checks DLL strings, reflection harness on pure tint/alpha/
  fade logic. No deploy, no merge, no level/poc change.

## Action Split
- **You:** nothing until parent merges/deploys; then relaunch
  and fly napalm gun + bot FlameRAS + explosion fireballs.
- **Coding agent:** this branch; do not merge main/live or
  deploy without parent go.
- **Muse:** on deploy, check flight log for donor/spray/
  saturate lines above and loaded DLL hash; Jason's eye is
  the verdict on brightness/continuity.
