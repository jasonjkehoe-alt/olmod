# Dec 30 HUD arms2: real cockpit mesh arms/framing solid, grey window only, smooth edges, FPS fixed — STAGED 118BFFC4, deploy REFUSED (game running), NOT flight-proven

**Staged:** GameMod.dll `118BFFC41B07125CC7DC16BC4B5142500A37B26BB88A9A965186C88F8B535082`
(12,965,888 B) at `D:\dec30-hud-arms2-staged\GameMod.dll`, Release build rc0, 0 errors.
**Live unchanged:** `92E5225EA3CD524FD0B9FACCF2755AEC313CC2EFB86A9A98938E2FAECF79EB5D`
(boss+HUD-solid+weapons), game running olmod PID 3116 — never deployed under it.
**Branch:** `dec30-hud-arms2-2026-12-30`, worktree `D:\dec30-hud-arms2-olmod-wt`.
Base = WaveB census `e057873` (WaveC save/load/attach + boss + HUD-solid + weapons)
merged with live `226dbea` (92E5225E) at `b6a82eb` — merge clean (report file only;
WaveB already carried the same boss/weapons code). This staged DLL **supersedes
WaveB staged F5005458** (no arms2, no live merge): do not deploy F5005458 over it.
WaveA olmod branch `0373fbd` is an ancestor of WaveB (included); WaveA converter
sidecars are separate and untouched.
**Deploy (Jason closes Overload first):**
`python D:\dec30-hud-arms2-staged\deploy_dec30_hud_arms2.py`
Refuses while running (proven: REFUSED PID 3116, rc2, live untouched 92E5225E),
aborts unless live==92E5225E and staged==118BFFC4, backs up to
`D:\dec30-hud-arms2-backup\GameMod-92E5225E.dll`, verifies deployed hash.
**Render proof:** `dec30-hud-arms2-work/dec30-hud-arms2-render.png` — NEW real mesh
assembly (LASER left / CONCUSSN right, arms extending to both edges, base boxes,
gauge octagon, 100/red 0/100, FPS above red 0) vs OLD flat sprite vs D3 reference
photo 6826. Offline render replicating the C# rasterizer, not flight proof.

## Diagnosis header
- **Log/artifact verified:** live DLL hash on disk 92E5225E, staged 118BFFC4;
  D3 reference photos 6826 (LASER monitor + arm + base), 6827 (centre gauge,
  100/red/100), 6828 (CONCUSSN monitor + arm), video (F3 cockpit swing-in,
  final cluster), broken 6825 (ragged keyed sprite). Cockpit.OOF census:
  21 submodels — left/right arm bottom+top (armtube), left/right monitor
  housing (BlueMetal + monitorhousing), cockpitbar, center gauge, plus
  glare/bubble glass and monitor01/03 quads. Embedded `d3hud_data.bin`
  already carried the mesh + armtube/Cockpitbar/BlueMetal textures;
  runtime skipped the mesh bytes since Dec 20.
- **Trigger anchor:** Jason Dec 30 flight on live 92E5225E: HUD better,
  still jagged edges, arms supposed to be there, why not pull the images,
  no partial transparency.
- **Control check:** offline mesh raster (same algorithm as C#) = 330 tris,
  1,172,133 opaque px at SS2, **0 partial-alpha px** in framing/arms;
  grey only in monitor windows. New harness staged **FAILS 0** (38 checks)
  vs bad control live 92E5225E **FAILS 30** (no assembly, no arms, no
  smooth upscale, FPS raise old). Prior harnesses staged FAILS 0:
  hud_solid, hud_arms, hud, bossdisappear, bossrevive2, weaponqueue,
  waveb, wavec (live92 controls: bossrevive2 FAILS 2, waveb FAILS 10,
  wavec FAILS 15 — grind/boss merge content present in staged).
  Py verifiers hud + d3_hud staged FAILS 0 (hud vs live92 FAILS 4).
  Gates **FAILS 0** (81 checks, 13 warns), smoke L1–L15 + Weapon Museum
  **FAILS 0**, dual-root **FAILS 0** (tracked=122, shadows=0, diverged=0;
  DLL-only, no .sp/sidecar touched, sky N/A). Saves manifest 33 files
  identical before/after (6 Slot-1 files = Jason's original L3 dome save,
  untouched). Poc `79D9B9CE…81E8E` unchanged both roots. Bot bolts
  untouched (diff: D3Hud.cs + HUD verifiers/harnesses + this report).
- **Proven vs open:** proven on disk — mesh census, solid raster counts,
  window/gauge/arm layout from keyframe-9 vfov-62 projection, merge
  ancestry, harness/gate/smoke discrimination. Open — flight feel:
  monitor size vs old corner panels (mesh truth is a centre-bottom
  cluster, smaller), FPS exact line (raise 84), label size in window,
  assembly stretch on ultrawide aspect (fraction-fixed HUD layout).

## Why not pull images — the honest answer
There is no 2D arm image in D3 to pull. The arms, thick beveled housings,
base boxes and gauge octagon are a **3D mesh** (cockpit.OOF) wearing tiling
textures (armtube, Cockpitbar, BlueMetalfacemap); `monitorhousing.ogf` is
only the flat monitor-face art the old HUD drew as a sprite — that is why
it looked flat and jagged (128px art drawn ~460px wide, binary alpha).
The mesh was already embedded in the DLL; Dec 20 chose retracted arms.
Jason reversed that, so now the mesh is rasterized at load.

## Fix (DLL-only, poc/saves/sidecars untouched)
- **Mesh assembly:** parse cockpit submodels from the embedded bin,
  transform to keyframe 9 (frame_max, PANI + cumulative RANI, parent
  chain, viewer anchor), project vfov 62, software-rasterize arms +
  housings + cockpitbar + center gauge at 3840-wide supersample with
  z-buffer and bilinear texture sampling. Solid alpha 1 everywhere;
  glare/bubble glass submodels excluded — **no partial transparency**
  in framing/arms (edge AA only from supersampling). Flat sprite is
  fail-soft fallback only if the raster fails (logged).
- **Grey window only:** monitor01/03 window rects drawn
  (33,41,49) at alpha 192/255 under the assembly; green label + weapon
  icon solid inside. World dims through the window, never the mounting.
- **Smooth edges:** mesh raster supersampled; weapon/key/housing art
  smooth-upscaled 3x (interior alpha 1, partial only within ~1 source
  px of silhouette, RGB bled first); gauge/reticle sampling bilinear
  (was nearest — stair-stepped arcs).
- **Layout:** mesh truth — housings x .267–.417/.583–.732, y .614–.841;
  arms extend to both screen edges with base boxes; gauge art inside
  the mesh octagon (centre fy .779, diameter .20H); numbers above gauge
  (energy/shield fy .632, red burn 0 fy .665); RAPIDFIRE bar moved up.
- **FPS fixed:** label left-anchored x=-52 (never shakes), raise
  28→84 UI units to stay above the moved-up red zero, in line with the
  100s; stock font/scale/colour kept. Duplicate-HUD hiding (18 gates)
  and boss health bar unchanged.

## Earmarks (named, open)
- Monitors are smaller / more central than the old corner panels —
  that is D3 mesh truth (video final state); if Jason wants them
  bigger, scale the assembly projection, do not go back to the sprite.
- FPS exact vertical line is flight-judged (`kFpsRaiseY=84` one constant).
- Assembly is fraction-fixed: on ultrawide it stretches horizontally
  like the prior HUD layout; true-aspect projection is a follow-up
  if Jason dislikes the stretch.
- Intro is settle-up of the whole assembly (existing ease), not the
  full D3 swing-in keyframe animation (video); named, not silent.

## Flight brief (after deploy + relaunch, Jason)
1. F3 on, any D3 level: LASER left / CONCUSSN right monitors with thick
   solid framing, hose on the outer side, arm tube + base box extending
   out to each screen edge — all SOLID, no world through the mounting,
   no ragged/jagged edges, no glass wings.
2. Inner windows GREY translucent: world dimly through, green label +
   weapon icon solid inside. Centre gauge octagon solid, ship/arcs
   inside, yellow 100 / white 100 above, red burn 0 between/below,
   FPS just above the red 0, "FPS:" label fixed as digits change.
3. F3 off: full stock HUD back. L6 boss bar still top-centre.
Fail signs: arms missing/ghosted, window clear or opaque, jagged frame
edges, FPS clipped/shaking/covering numbers, duplicates back — note
which. Log after a level load: `cockpit assembly rasterized: 8
submodels, 330 tris`, `transpiler gated 18`.

## Action split
- **You:** close Overload, say deploy (or run the one command), fly
  F3 on/off per brief.
- **Coding agent:** staged 118BFFC4, branch dec30-hud-arms2-2026-12-30;
  do not deploy WaveB F5005458 over it; do not touch poc, Slot 1/saves,
  bot bolts, upstream.
- **Muse:** after deploy verify live hash 118BFFC4, dual-root/smoke
  post, read flight log for assembly rasterized + gated 18.
