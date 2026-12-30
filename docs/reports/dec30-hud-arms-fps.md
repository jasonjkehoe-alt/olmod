# Dec 30 HUD arms/FPS: solid D3 mounting, window-only transparency, FPS fixed label above burn zero — STAGED, deploy REFUSED (game running), NOT flight-proven

**Staged:** GameMod.dll `788E0C5FCED4372F1D7165421CCB68ABDE0FBCBF7510D18E24E2B6AF48148712`
(12,928,512 B) at `D:\dec30-hud-arms-staged\GameMod.dll`, Release build rc0.
**Live unchanged:** `9CA1324F87829BB1F0A4EEEC7B3C06AD367FAD3FC78A95AFDFD6C92488A52B92`
(boss-revive2 + HUD 41773435), game running (olmod PID 29668 at final check) — never deployed under it.
**Branch:** `dec30-hud-arms-fps-2026-12-30` off boss-revive2 `faf5937` (code `40db07c`),
worktree `D:\dec30-hud-arms-olmod-wt`, pushed private `olmod-d3` only, upstream untouched.
**Deploy (Jason closes Overload first):**
`python D:\dec30-hud-arms-staged\deploy_dec30_hud_arms.py`
Refuses while running (proven: REFUSED PID 29668, rc2, live untouched 9CA1324F),
aborts unless live==9CA1324F and staged==788E0C5F, backs up to
`D:\dec30-hud-arms-backup\GameMod-9CA1324F.dll`, verifies deployed hash.
**Render proof:** `dec30-hud-arms-work/dec30-hud-arms-render.png` (real embedded D3
art, Jason photo composition: LASER left, CONCUSSN 15 right, 100/red 0/100 centre,
FPS above red 0; OLD ghosted vs NEW solid insets; FPS 9/60/144 label-fixed strip.
Offline render, not flight proof.)

## Diagnosis header
- **Log/artifact verified:** live DLL hash on disk 9CA1324F (above), staged
  788E0C5F; embedded `d3hud_data.bin` dumped: 77 textures, monitorhousing
  128x128 100% opaque, window uniform (33,41,49) x28-99/y24-105 enclosed
  component 5,743 px exact-colour (5,981 within 8/255), copper arm + purple
  cables + hose all present in the real D3 art — no art was missing.
  Stock DrawHUD IL re-dumped: FPS string at x=0, y=UI_TOP-188 (armor
  UI_TOP-128, +35 energy, +70 indicators, -165 FPS), scale 0.5, colour
  m_col_ui4, StringOffset.CENTER; XP at UI_TOP+70/UI_RIGHT-20. Prior gate
  moved FPS to UI_TOP+38 right-aligned — above XP, clipped (photo 4) and
  label shook with digit count (right-aligned).
- **Trigger anchor:** Jason Dec 30 flight on 9CA1324F + 4 photos: LASER
  window grey translucent, frame/mounting/cables ghosted with world
  showing through; centre yellow 100 / red 0 / white 100 over gauge;
  FPS clipped at top edge above 161400 XP / 000 / PASSKEY.
- **Control check:** old pipeline simulated on the real housing art =
  **0 fully-opaque pixels, 13,083/16,384 partial alpha, max alpha 192**
  (soft matte ramp + whole-panel HUD_ALPHA 192/255) — exactly the photo
  ghosting; enclosed window stayed opaque grey at 0.753. New mask on
  same art: 7,007 opaque alpha-1, 9,377 transparent, 0 partial.
  New harness staged **FAILS 0** (45 checks) vs bad control live
  9CA1324F **FAILS 11** (alpha wash, FPS pos, matte ramp, grey window,
  partial alpha). Updated prior HUD harness staged FAILS 0 (54) vs
  live FAILS 6; boss-revive2 + boss-revive harnesses FAILS 0;
  verifier py staged FAILS 0 vs live+source FAILS 2. Gates **FAILS 0**
  (81 checks, 13 warns), smoke L1-L15 + Weapon Museum **FAILS 0**,
  dual-root **FAILS 0** (recursive tracked=122, shadows=0, diverged=0;
  DLL-only, no .sp/sidecar touched, sky N/A). Saves manifest 33 files
  identical before/after (6 Slot-1 files = Jason's original L3 dome
  save, untouched). Poc windows bundle `79D9B9CE…81E8E` unchanged both
  roots. Bot bolts untouched (diff: D3Hud.cs + 2 verifier files + new
  harness + this report).
- **Proven vs open:** proven on disk — root cause counts, binary mask
  window/frame split on real art, FPS anchor math, duplicate-hiding
  (18 gates) and boss bar regression. Open — flight feel: exact FPS
  line vs the 100s (stock y-28 target is in line/just above burn;
  render shows target composition), solid housing shadow-side chunk
  look, window readability against bright world.

## The red "zero" readout
**Afterburner/boost charge** — Jason's guess was right. `BurnCharge`
(D3Hud.cs): 0 when boost is not unlocked (`m_unlock_boost` false),
otherwise 100 scaled by boost heat/overheat timer. Drawn red at
screen centre x=0.50, fy=0.720, between/below energy (yellow 100,
x=0.425) and shield (white 100, x=0.575) at fy=0.685, above the
gauge burn arc. FPS now sits one stock line above its old spot,
targeting that 100s line, clear of the red 0.

## Root cause
Transparency was applied to the whole image twice: (1) Dec 30 minimax
soft matte ramped alpha 8..56 (housing) / 6..72 (icons) over every
shadow/glow/frame-edge pixel; (2) Dec 22 whole-panel draw at D3
HUD_ALPHA 192/255 multiplied even solid art to 0.753. Result: zero
opaque housing pixels, mounting see-through; the one place Jason
wants transparent — the enclosed screen window — was the only
opaque grey part. FPS: right-aligned at UI_TOP+38 clipped off the
top and the label moved as digits changed width.

## Fix (DLL-only, poc/saves/sidecars untouched)
- **Binary component mask** (`FloodKeyBackdrop` rewritten, no ramp,
  no un-matting, RGB untouched): candidate backdrop = within 8/255 of
  backdrop colour; border-connected components transparent (corners/
  icon surround); housing only: largest enclosed component >=2% of
  texture = screen window, transparent (real window ~36%, 5,981 px);
  everything else alpha 1 solid — frame, copper arm, cables, hose,
  vents, weapon body enclosed by glow, glow itself. Opaque speckle
  <4 px dropped, disconnected art >=4 px kept. BleedTransparentRgb
  retained (edge RGB only, alpha unchanged).
- **Solid draw alpha:** `PanelAlpha(ease)=ease` (1 settled); panels,
  gauge, numbers, RAPIDFIRE bar, boss bar all solid. Ease only
  animates the F3 intro. Duplicate-HUD hiding (18 transpiler gates)
  and boss health bar unchanged in behaviour.
- **FPS:** stock font/scale (0.5)/colour/alpha preserved; anchor =
  stock pos raised one line (y-28, XP->score line is 26), label
  LEFT-anchored at fixed x=-52 UI units. Digit count 1->2->3 extends
  right, "FPS:" word pixel-fixed (render strip + harness). No longer
  top-right/clipped; near stock spot above the burn zero.

## Earmarks (named, open)
- FPS exact vertical line vs 100s is flight-judged (stock y-28);
  one-line nudge is a one-constant change (`kFpsRaiseY`) if Jason
  wants it higher/lower. Label x=-52 (`kFpsLabelX`) likewise.
- Housing shadow-side dark chunk (real D3 art, was ghosted) now
  reads solid on the panel's left edge — flight judges; tightening
  the mask threshold to 16 eats frame sides (opaque 7,007 -> 5,881),
  so 8 stands unless Jason dislikes the chunk.
- Full-bleed key plaques, weapon banner hidden while F3 open, boss
  bar placement: unchanged prior earmarks.

## Flight brief (after deploy + relaunch, Jason)
1. F3 on, any D3 level: left LASER / right CONCUSSN panels — copper
   arm, cables, hose and frame SOLID, no world through the mounting;
   only the inner window is transparent, label + weapon icon solid
   inside it, world visible through the window around them.
2. Centre gauge solid; yellow 100 / white 100, red burn 0 between/
   below them; FPS just above the red 0, roughly in line with the
   100s, stock look, "FPS:" label does not move as digits change.
   Nothing clipped at the top; XP/score top-right as before.
3. F3 off: full stock HUD back (FPS stays raised/fixed-label).
   L6 boss bar still top-centre, revive reset 20/20.
Fail signs: mounting still see-through, window still grey/opaque,
FPS clipped/shaking/covering the red 0 or 100s, duplicates back
with F3 on — note which. Log: `transpiler gated 18`, backdrop
keyed lines (housing ~9,377 transparent).

## Action split
- **You:** close Overload, say deploy (or run the one command), fly
  F3 on/off per brief.
- **Coding agent:** staged 788E0C5F, branch dec30-hud-arms-fps-2026-12-30;
  do not touch poc, Slot 1/saves, bot bolts, upstream.
- **Muse:** after deploy verify live hash 788E0C5F, dual-root/smoke
  post, read flight log for gated-18 + backdrop keyed counts.
