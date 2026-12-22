# HUD panel + napalm transparency (Jason Dec 22 flight defects) — Dec 22, 2026

**Outcome: DEPLOYED DLL-only, DEPLOY FAILS: 0. NOT flight-proven.
Relaunch required.** HUD primary/secondary panels now draw at D3
HUD alpha 192/255 (semi-transparent gray, world through the window);
napalm player stream + bot flames + burn visuals now use D3
saturate/additive blending (see behind the fire) with the D3
half-life fade. Ship does NOT recolor when hurt in D3 — damage is
the shield ring frame + number; gauges were already wired live.
Ownership released: HUD/napalm files free for the queued Jason-go
jobs (L1 legs A/B, procedural->real art census, Buddybot reskin,
wheel+F4) ahead of class 13. No scope expansion taken.

## Flight / Bug Diagnosis Header
- **Log verified:** no flight log for this defect (Jason Dec 22
  verbal report; last output_log shows HUD closed, no [D3Hud]
  values). Heads verified first: converter origin/main
  `0350c0886831dd234305de9b0574f1353d2dc6e6`, OLMod olmod-d3
  live==main `e0495cf55a0ff81a5b09857be5359afb62d27151`, live DLL
  `51d293d085570ef1598a02fc32a1a4ddb7a2b05df03db2161b330cc5862d2826`
  at Steam `olmod-0.5.14\GameMod.dll`, game closed, D:
  6,084,153,344 B free. After: DLL
  `47fa16bdb5e103715ec312d559e625774796c46e2d01cc883551e9bff0b39fcf`
  staged == deployed SHA-256, OLMod `3cba999` pushed olmod-d3
  live+main (never origin), converter `9ec30237` origin/main
  (verifier) + this report. live-state.json preserved uncommitted
  (stale Dec 22 00:45, untouched).
- **Trigger anchor:** Jason Dec 22 flight: HUD squares opaque
  (D3 semi-transparent gray, see weapon and through it); napalm
  gun + bot flames opaque chunky, cannot see behind (D3
  transparent smooth); ship picture/gauges — do energy/health
  bars work, ship change color when hurt?
- **Control check:** verifier
  `tools/verify_hud_napalm_transparency_dec22.py` FAILS: 0
  pre- and post-deploy. Bad controls FAIL as designed: opaque
  panel alpha 1.0 background-visible 0.000 (<0.20), napalm
  alpha-blend stack occlusion 1.000. Known-good controls:
  shield ring frames 100/50/10/0% = 0/2/4/none, spray alpha
  0/.5/.75/1 = 0.9/0.9/0.45/0. Build 0 errors. Live smoke
  staged + post-deploy L1/L2 LIVE SMOKE FAILS: 0, goals
  L1 6/6 L2 18/18. Sky PASS L1/L2 (levels untouched).
  Render proof `dec22-hud-napalm-transparency-render.png`
  (actual housing/icon/ship/ring + poc napalm frames over
  checker/BOT target; TARGET D3 values vs OURS vs BAD CONTROL
  labelled, not mixed).
- **Proven vs. Open:** proven on disk — D3 alpha/blend values,
  poc material/texture mechanism, code constants, deploy hash.
  Open — everything in flight: panel readability at 0.753,
  additive napalm brightness when stacked (render centre blows
  toward white over a bright checker; D3 mechanism, flight
  judges), burn-overlay GUI alpha approximation.

## D3 source truth
- HUD alpha: `hud.h:308` `#define HUD_ALPHA 192`; `hud.cpp`
  defaults every item alpha to HUD_ALPHA; `D:\d3\hud.inf` +
  `pyrocockpit.inf` override no alpha. Saturation count 0 =>
  `huddisplay.cpp RenderHUDQuad` AT_CONSTANT_TEXTURE
  (SrcAlpha/OneMinusSrcAlpha) at 192/255 = 0.753. Cockpit
  weapon monitors (`gauges.cpp`) draw the icon at brightness
  0.5 on the opaque 3D monitor — our final-state panel is the
  HUD-mode hybrid Jason described, so HUD alpha governs.
- Gauges/ship: `RenderHUDShieldValue` shield number + ring
  frame `ceil((1-sf-0.1)*5)` (frame 0 full, 4 at 10%, none
  below 10%), low dot at <=20%. `RenderHUDEnergyValue` both
  energy arcs bottom-fill, spent portion at alpha/4, number.
  Burn arc left-fill spent alpha/4. `RenderHUDShipStatus` /
  `RenderShipMonitor`: ship bitmap at item alpha, cloak fades
  it (clk_alpha), invulnerable adds invpulse ring overlay.
  **Ship itself never recolors from damage.**
- Napalm: weapon WF_INVISIBLE|WF_SPRAY; visual is per-frame
  spray (`WeaponFire.cpp DoSprayEffect`, player + AI), extras
  for non-viewer, hit-clipped life. Draw (`viseffect.cpp`
  SPRAY_INDEX): frame by norm_time, AT_SATURATE_TEXTURE =
  GL_SRC_ALPHA/GL_ONE additive (`renderer/HardwareOpenGL.cpp`),
  alpha `val * FIREBALL_ALPHA` (`fireball.h` 0.9), val 1 to
  half life then linear to 0, ZWrite off. Additive dst
  coefficient 1: background never occluded, flame adds
  texRGB*texA*0.9*val — "fire consuming air", see behind.

## Root causes (measured)
1. HUD: Dec 20 flood-key cleared housing corners only; enclosed
   window (33,41,49, 7,817 px in embedded bin, 100% opaque art)
   stayed opaque and DrawPanelGui drew housing+icon+label at
   GUI alpha 1. Gauge/numbers also alpha 1.
2. Napalm: live poc `mat_napalm_blob_0..12` are
   Particles/Alpha Blended, _TintColor (0.5,0.5,0.5,0.5) =>
   effective alpha = texA; texA is a binary mask (0/255, frame
   means 29.8..133.4/255, zero mid-alpha px) over dark flame
   RGB. Normal blend replaces background inside the mask;
   stacked stream quads saturate opaque/chunky. Stream
   particles also never applied the D3 half-life fade.
3. Gauges: no defect found. Shield = player.m_hitpoints,
   energy = player.m_energy, burn = boost heat/overheat
   (BurnCharge), GaugeTexture rebuilds on any value change,
   values logged every 5 s (`[D3Hud] values shield=.. energy=..
   burn=.. ringFrame=..`). Energy arcs + shield ring + burn
   arc + numbers all live. Ship no-recolor is D3-correct.

## Fix (DLL-only, no poc rebuild/reconvert, disk-safe)
- `D3Hud.cs`: kHudAlpha = 192/255, PanelAlpha(ease) pure;
  housing+icon+label, gauge, energy/shield/burn numbers draw
  at ease*kHudAlpha (24.7% background through the gray window,
  icon/label readable in render).
- `NapalmStream.cs`: kFireballAlpha 0.9, SprayAlpha/FadeBucket/
  AdditiveTintGrey pure; SaturateInPlace clones poc frame
  materials to Particles/Additive, tint grey 0.45 (2*tint =
  0.9), queue 3000, idempotent, fail-open log if shader
  missing. Stream particles pick frame x fade-bucket (0..8)
  clones = D3 half-life fade. Burn canopy overlay (OnGUI, no
  additive GUI blend) alpha 0.82/0.70 -> 0.45/0.38.
- `BotWeapons.cs` / `PlayerWeapons.cs`: preloads saturate
  their napalm frame lists — bot FlameRAS, player blob,
  victim burn quads all additive. Damage/timing/diameter/
  spacing unchanged. Locked bot bolts/Squid/concussion/
  Microwave-Orbot rings untouched (diff = 4 files above).

## Deploy / snapshot
- Game verified closed immediately before deploy; DEPLOY
  FAILS: 0; staged == live `47fa16bd...`; snapshot
  `D:\level-history\2026-12-22-hud-napalm-transparency\`
  (pre/post DLL + hashes.txt), not NAS-queued, nothing pruned.
- D: ~6.08 GB free throughout. No levels/poc touched.

## Named earmarks (open)
1. Burn canopy overlay cannot additive-blend in OnGUI; alpha
   0.45/0.38 is an approximation of D3 attached-flame saturate
   (FIREBALL_ALPHA). Proper: screen-space additive quad pass.
   Jason approval needed only if flight says it still blocks.
2. Bot/player blob animator cycles frames at 0.07 s without
   per-particle norm-life fade (frame art itself fades,
   mean alpha 133->30); stream particles have the exact fade.
3. Additive stacking brightness is D3-mechanism-true at
   FIREBALL_ALPHA 0.9; if flight reads too hot/white, tuning
   below 0.9 is a Jason call, not a silent change.
4. Explosion fireballs (D3DeathExplosion) still alpha-blended;
   D3 fireball draw is also saturate — same class, not in
   Jason's Dec 22 ask, queued as known work only.

## Flight brief (relaunch first, F3 for D3 HUD)
- Bottom-left/right panels: gray window semi-transparent —
  room/wall visible through it around the weapon icon + name;
  name/count still readable. Gauge + numbers slightly
  translucent too.
- Centre gauge: take damage — purple shield ring around the
  green ship steps down (gone below 10% shield), ship itself
  stays green (D3); shield number right drops. Fire energy
  weapons — both yellow side arcs drain from the top (spent
  faint), energy number left drops. Boost — red top arc +
  centre number drain.
- Napalm gun (L1 fire room pickup / any level): continuous
  flame you can see the wall/bot through, fading downrange,
  not solid orange chunks. Bot napalm (FlameRAS) same
  see-through additive flame incoming.
- Log: `[D3NapalmStream] napalm saturate clones=13
  shader=Particles/Additive tintGrey=0.45`, `[D3Hud] values
  shield=.. energy=.. burn=.. ringFrame=..` every 5 s.

## Action Split
- **You:** relaunch, F3 HUD on, fly panels/gauge damage +
  napalm both ways; judge panel readability + flame brightness.
- **Coding agent:** queued Jason-go jobs next (L1 legs A/B,
  procedural->real art census, Buddybot reskin, wheel+F4),
  then class 13; HUD/napalm ownership released by this report.
- **Muse:** check flight log loaded DLL `47fa16bd...`,
  saturate-clone + D3Hud values lines; keep L1/L2 controls
  6/6 and 18/18; watch NAS pull.
