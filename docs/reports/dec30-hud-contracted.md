# Dec 30 HUD contracted end pose — DEPLOYED 6497007E (merged bossorient AAB207B1), NOT flight-proven

**Live now:** GameMod.dll `6497007E8332D1298B3F9C90B6B7CABAD1E56641BE982AF5442EEFF3E6CDFC6F`
(12,970,496 B), deployed with game closed (closed during verify, not by this job;
deploy script refuses while running and pins live/staged hashes).
**Live before:** `AAB207B14BD9FD4E22711F1D039B2F4215252CD321876CF0262FB148E103347B`
(bossorient, deployed by a parallel job mid-verify over the `39E4732F` Jason flew;
this job merged it instead of deploying over it). Backup
`D:\dec30-hud-contracted-backup\GameMod-AAB207B1.dll`.
**Branch:** `dec30-hud-contracted-2026-12-30`, worktree `D:\dec30-hud-contracted-olmod-wt`,
base bossarms `30bb461` (live 39E4732F) + HUD commit `cf1860b` + merge `633e065`
of bossorient `33ffc34`. Pre-merge staged was `ACA5F419` (superseded, do not deploy).
**Deploy command (already run, pinned):**
`python D:\dec30-hud-contracted-staged\deploy_dec30_hud_contracted.py`
**Render proof:** `dec30-hud-contracted-work/dec30-hud-contracted-render.png` —
NEW contracted composition at 16:9 + ultrawide (housings bottom left/right, base
boxes in corners, short tube stubs, grey windows, centre gauge, 100/red 0/100,
FPS above red 0, no grey arc) vs BAD live pose (extended arms + cockpitbar arc).
Offline render replicating the C# rasterizer/layout, not flight proof.

## Diagnosis header
- **Log/artifact verified:** live hash on disk 39E4732F at start (game running),
  AAB207B1 after parallel bossorient deploy, 6497007E after this deploy;
  Jason's Dec 30 photos (extended arm boxes mid-screen, monitors at edges,
  grey arc bottom centre) + D3 reference crops 6826/6827/6828 (base box in
  bottom corner, monitor bottom-inset, gauge bottom centre).
- **Trigger anchor:** Jason Dec 30 flight on 39E4732F: arms fully extended like
  the F3 animation start frozen; D3 arms extend then contract, screens end
  closer bottom left/right; remove grey curved line bottom centre.
- **Control check:** cockpit.OOF animation census — glare/bar PANI frames 0-3,
  arm-bottom PANI 4-7, monitor RANI 7-9, gauge PANI/RANI 7-9;
  `COCKPIT_COMPLETE_FRAME = frame_max = 9` (D3 cockpit.cpp), so frame 9 IS the
  settled pose. Candidate renders: literal frame-6 arm pose shrinks/rotates the
  monitors wrong; frame 9 placed contracted matches the D3 crops. New harness
  staged **FAILS 0** vs bad control live AAB207B1 **FAILS 11** (same vs 39E4732F).
- **Proven vs open:** proven on disk — frame census, layout rects (housing
  x 0.20..0.54H from each edge, y 0.68..0.97H; window x 0.30H, y 0.732H,
  square, height-based at ultrawide), cockpitbar excluded, merge ancestry,
  harness/gate/smoke discrimination. Open — flight feel: exact housing
  size/inset vs Jason's eye, label size in the bigger window.

## Root cause
Not the animation frame: placement. Arms2 drew one full-width fraction rect,
stretching the frame-9 assembly across the screen (worse on ultrawide),
housings mid-screen with long arm boxes crossing, and the `cockpitbar`
submodel drew the grey bottom arc.

## Fix (DLL-only, poc/saves/sidecars untouched)
- Rasterize frame 9 as three solid parts (left arm+housing, right arm+housing,
  gauge octagon); `cockpitbar` excluded — no grey arc. Glare/bubble glass still
  excluded; solid framing, grey translucent (192/255) window only, label/icon
  solid inside.
- Height-based bottom-corner placement (no ultrawide stretch): housings bottom
  left/right, base box + short tube stub in each corner, long arm runs off
  screen. No F3 animation — settle ease into the contracted end state only.
- Gauge octagon/ship, energy/shield numbers, red burn 0, FPS fixed label above
  the red 0, duplicate-HUD hiding (18 gates), boss health bar: unchanged.
  Bot bolts untouched (diff vs bossorient: D3Hud.cs + HUD verifiers/harnesses).

## Verification
- Build Release rc0, 0 errors. Harnesses staged **FAILS 0** (12): contracted,
  arms2, hud_solid, hud_arms, hud, bossdisappear, bossrevive2, bossrevive3,
  weaponqueue, waveb, wavec, bossorient (bossorient also FAILS 0 on live
  control — preserved, not regressed). Contracted/arms2 vs live AAB207B1
  **FAILS 11** each. Py hud + d3_hud **FAILS 0**.
- Gates **FAILS 0** (81 checks, 13 warns), smoke L1-L15 + Weapon Museum
  **FAILS 0**, dual-root **FAILS 0** pre and post deploy (tracked=122,
  shadows=0, diverged=0; DLL-only, sky N/A). Post-deploy L1 smoke on live DLL
  FAILS 0.
- Saves manifest 33 files identical before/after (6 Slot-1 files = Jason's
  original L3 dome save, untouched). Poc `79D9B9CE...81E8E` unchanged both
  roots. Private push olmod-d3 only; origin/upstream untouched.

## Flight brief (Jason, relaunch first)
1. F3 on, any D3 level: LASER bottom-left / CONCUSSN bottom-right monitors,
   solid framing, grey translucent window with green label + weapon icon,
   base box + short arm stub in each bottom corner — no long arms crossing
   mid-screen, **no grey curved line bottom centre**.
2. Centre gauge octagon unchanged, yellow 100 / white 100 above, red burn 0,
   FPS just above the red 0 with fixed label. F3 off: stock HUD back.
   L6 boss bar still top-centre; boss orient/corpse/tug fixes from AAB207B1
   are included in this DLL.
Fail signs: monitors mid-screen/at edges, arc back, window clear/opaque,
FPS shaking/clipped, duplicates back — note which. Log after a level load:
`cockpit assembly rasterized: 7 submodels, ... 3 parts (contracted
bottom-corner pose, cockpitbar arc excluded...)`, `transpiler gated 18`.

## Action split
- **You:** relaunch Overload, fly F3 on/off per brief (+ L6 boss if desired).
- **Coding agent:** deployed 6497007E, branch dec30-hud-contracted-2026-12-30;
  do not deploy pre-merge ACA5F419 or arms2 118BFFC4 over it; do not touch
  poc, Slot 1/saves, bot bolts, upstream.
- **Muse:** after flight, read log for assembly rasterized 3 parts + gated 18;
  verify live hash still 6497007E before diagnosing.
