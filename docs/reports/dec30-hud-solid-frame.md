# Dec 30 HUD solid frame: framing solid, window grey translucent (not clear) — DEPLOYED 8BF4939E, NOT flight-proven

**Deployed:** GameMod.dll `8BF4939E5CA7A558250F58910E85200F9B6DD6EF031AEA3A45CED7B949AB753E`
(12,936,192 B), live hash verified on disk after deploy; backup
`D:\dec30-hud-solid-backup\GameMod-62DB4505.dll` (hash verified).
**Coordination:** started on live `788E0C5F` (HUD arms, e90777f); during
verification live changed to weaponqueue `62DB4505` (deployed 10:32:48,
branch c60f0b8) — merged that branch in (af916bc), rebuilt, re-ran all
harnesses/gates/smoke, deploy script pinned live==62DB4505. Deploy ran
in a relaunch gap (old olmod PID 108312 exited, new PID 31820 appeared
after); Jason should quit/relaunch once to be certain the session is on
8BF4939E. Boss-disappear staged `0182E0A4` (b10bbaa, on e90777f) is NOT
in this DLL — files are disjoint from D3Hud.cs, merge is clean for the
coordinator; do not deploy 0182E0A4 over this (it would revert HUD +
weaponqueue). Wave A/B/C branches were still at e90777f at last check.
**Branch:** `dec30-hud-solid-frame-2026-12-30` (ee3a979 HUD + af916bc
weaponqueue merge), worktree `D:\dec30-hud-solid-olmod-wt`, pushed
private `olmod-d3` only, upstream untouched.
**Render proof:** `dec30-hud-solid-work/dec30-hud-solid-render.png` —
real embedded D3 art over bright vertical stripes like Jason's photo:
OLD 788 LASER/CONCUSSN clear window + ragged holes/speckle (reproduces
photo 6825) vs NEW solid framing + grey translucent window, centre
100/red 0/100, FPS above red 0. Offline render, not flight proof.

## Diagnosis header
- **Log/artifact verified:** live 788E0C5F at start (Jason flight),
  then 62DB4505, now 8BF4939E, all hash-read from disk. ConsoleLog last
  housing keying from the bad session: `backdrop keyed monitorhousing:
  9403/16384 px transparent` — the eaten frame, in the log. Embedded
  monitorhousing 128x128 re-analyzed: palette quantized in ~8/255
  steps; exact backdrop (33,41,49) components are clean — window
  5,743 px (x28-100/y24-105, zero holes in row spans), border exterior
  1,951 px, frame one 8,688 px component + 2 exterior singletons,
  123 enclosed exact-colour shadow dots. D3 reference photos
  6826/6827/6828 + F3 video: thick beveled solid housing, grey-blue
  translucent window, solid centre gauge. Asset check: `armtube` and
  `Cockpitbar` are tiling 3D-mesh textures, `pyroHUD` is the green
  ship — no 2D arm sprite exists; the extended arm in D3 photos is
  the 3D cockpit mesh (Dec 20 decision: retracted final state, no
  extended arms; named earmark below). The monitorhousing art itself
  carries the copper arm/cables/hose framing.
- **Trigger anchor:** Jason Dec 30 ~10:30 flight on 788E0C5F, photo
  6825: LASER window completely clear (prior grey was perfect),
  ragged holes/black speckle eating left/bottom/right frame edges.
- **Control check:** old <=8/255 mask simulated on real art =
  transparent 9,403 (border 3,396 + window 5,981 + speckle 26), solid
  6,981 fragmented into 6865+30+28+17+16... islands — exactly the
  photo. New exact mask = transparent 1,953 (exterior 1,951 + 2
  singletons), window 5,743 @ alpha 192, solid framing 8,688, partial
  alpha in framing 0. Harness staged **FAILS 0** (20 checks) vs bad
  control 788E0C5F **FAILS 6** and live-at-merge 62DB4505 **FAILS 6**
  (clear window, dist8 frame eaten). Arms harness FAILS 0 (48) vs
  bad FAILS 4; prior HUD harness FAILS 0 (54) vs bad FAILS 1;
  boss-revive2 FAILS 0 (34); weaponqueue FAILS 0 (25); verifier py
  FAILS 0 vs bad-source FAILS 2. Gates **FAILS 0** (81 checks,
  13 warns), smoke L1-L15 + Weapon Museum **FAILS 0**, dual-root
  **FAILS 0** (tracked=122, shadows=0, diverged=0). Saves manifest
  33 files identical before/after (6 Slot-1 = original L3 dome save,
  untouched). Poc `79D9B9CE…81E8E` unchanged both roots. Bot bolts
  untouched (my diff: D3Hud.cs + HUD verifiers/harnesses + report;
  weaponqueue merge files are that agent's).
- **Proven vs open:** proven on disk — root cause pixel counts, exact
  mask silhouette/window split, grey window alpha = prior effective
  look, FPS/duplicate-hiding/boss-bar/weaponqueue regressions. Open —
  flight feel: window grey density vs D3 reference, housing shadow
  chunk now fully solid, whether Jason wants the extended 3D arm
  tube back (separate decision, Dec 20 retracted state stands).

## Root cause
Two errors in the arms fix: (1) it made the enclosed window fully
transparent — Jason liked the prior grey translucent window;
(2) "within 8/255 of backdrop" matches frame shadow colours one
quantization step away ((33,33,41), (41,49,57), … 1,848 px), so
border/window components leaked through the frame and keyed holes
into it, leaving disconnected black islands/speckle.

## Fix (DLL-only, poc/saves/sidecars untouched)
- **Exact-colour housing mask:** candidate = exact (33,41,49) only.
  Border-connected = exterior transparent (outside silhouette only);
  largest enclosed component = screen window, grey RGB kept at
  alpha `kWindowAlpha = 192/255` (identical effective look to the
  liked prior: opaque window × HUD_ALPHA 192/255; world dimly
  through, label/icon solid on top); everything else alpha 1 —
  frame, copper arm, cables, hose, vents, enclosed shadow dots.
  Framing partial/hole pixels: 0. Speckle <4 px still dropped
  (2 exterior singletons). Icons/keys keep <=8 black-surround test
  (glow-enclosed bodies flight-fine).
- **Unchanged:** PanelAlpha solid settled, FPS fixed label above red
  afterburner 0, F3 duplicate-HUD hiding (18 gates), boss bar,
  weaponqueue merge content.

## Earmarks (named, open)
- Extended 3D arm tube to cockpit (D3 photos 6826/6828): not in the
  2D composite; no 2D sprite exists in D3 art (armtube is a tiling
  mesh texture). Reviving it = 3D cockpit decision Jason reversed
  Dec 16/20 — his call, not a silent add.
- Housing shadow-side chunk fully solid now; flight judges.
- Boss-disappear 0182E0A4 still staged separately, needs merge onto
  8BF4939E source before any deploy.

## Flight brief (Jason: quit/relaunch once, then F3 on, any D3 level)
1. Left LASER / right CONCUSSN: whole framing/arm/cables/hose SOLID,
   no holes, no black speckle, no world through the mounting.
2. Inner window GREY translucent like before (not clear): world
   dimly visible through it, green label + weapon icon solid inside.
3. Centre 100 / red burn 0 / 100, FPS just above red 0, label fixed;
   F3 off = stock HUD back; L6 boss bar still top-centre.
Fail signs: window clear or opaque grey, frame holes/speckle,
FPS clipped/shaking, duplicates back — note which. Log after a level
load: `backdrop keyed monitorhousing: 1953/16384` (was 9403),
`transpiler gated 18`.

## Action split
- **You:** quit/relaunch Overload once, fly F3 on/off per brief.
- **Coding agent:** deployed 8BF4939E on branch
  dec30-hud-solid-frame-2026-12-30; do not touch poc, Slot 1/saves,
  bot bolts, upstream. Coordinator: merge boss-disappear onto this,
  never deploy 0182E0A4 raw.
- **Muse:** after relaunch/flight verify log keyed=1953 + gated 18,
  live hash still 8BF4939E.
