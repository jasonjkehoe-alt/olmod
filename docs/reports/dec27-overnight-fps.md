# Dec 27 overnight FPS slice — entity-light gate

Base: Priest `0effc05` (branch `dec27-l6priest-2026-12-27`),
live DLL `26173EC2…` at slice start and end (verified on
disk, untouched — **staged only, no deploy alone**).
Branch: `dec27-overnight-fps-2026-12-27`,
worktree `D:\dec27-overnight-fps-olmod-wt`,
staged `D:\dec27-overnight-fps-staged\GameMod.dll`
SHA-256 `EC578847CC22C838168FF6EEE512E2FFFF14963CA1A7D7FB628DBF3408D59407`.
Preserved Priest L6 `.sp` `46A72725…` + sidecar
`6097646A…` copied into staged (sky already PASS on
that exact `.sp` in the Priest deploy; `.sp` unchanged).

## Flight / Bug Diagnosis Header

- **Log verified:** olmod 0.5.14, game 1.1.1886.0,
  Unity 2017.4.10f1, RTX 3060, command line
  `olmod-0.5.14\olmod.exe -modded`; live
  `olmod-0.5.14\GameMod.dll` = `26173EC2…` = Priest
  staged DLL. Log `output_log.txt` 35,003 lines,
  quit 2026-12-27 23:11:28.
- **Trigger anchor:** Jason Dec 27 Priest-puzzle
  ~10 fps report. In-log anchors: L6 load line 14559
  (`Scene loaded UserLevel Single`, cutscene
  `d3_sp_level06` line 13792), `[D3Priest] init.`
  line 15280, first `[D3Fps]` line 17283; L8 load
  line 19953, quit line 35003. No `[D3Priest]` tick
  lines after init — puzzle-bounds entry is not in
  this log, so the exact 10 fps spot is unanchored.
- **Control check:** L6 windows (same session/DLL) vs
  L8 windows; Priest source + live DLL as verifier
  bad control (FAILS 16), fixed PASS.
- **Proven vs. Open:** proven below from `[D3Fps]`
  counts; frame-time gain is **open** until the
  staged DLL flies (A/B via new `lightGated=` field).
  Sustained 10 fps is **not** in the 10 s windows —
  either a sub-window hitch/spot or pre-Priest-DLL
  feel; do not call it reproduced.

## Log first: first [D3Fps] session

51 `[D3Fps]` lines (24 L6 + 27 L8), 10 s windows:

| level | avg ms | p50 ms | p95 ms | lights on | shadow | bot rend. on |
|---|---|---|---|---|---|---|
| L6 Priest | 12.4–17.2 | 11.3–15.2 | 20.7–29.3 | 763–957 / 1003 | 0 | 1550–2327 |
| L8 | 21.4–33.4 | 12.2–22.5 | 58.2–67.3 | 965–1088 / ~1240 | 6 | 975–1340 |

Menu/pause windows: avg 8.3 ms (120 fps cap), so the
gameplay numbers are real load, not a cap. Chunk cost
is exonerated (`chunkMs` ≤2.14 ms/window, max run
0.46 ms). No exception flood (2 guarded MatcenGhost
lines L6, 0 L8).

Registration lines are the tell:

- L6: `[LightBudget] registered unmanaged=41 shadow=19
  managed=321 skyRigSkipped=10 consumerOwnedSkipped=876`
  — budget held 54 lights; 876 consumer-owned + 321
  managed untouched, yet 763–957 lights enabled.
- L8: `unmanaged=266 shadow=10 managed=442
  consumerOwnedSkipped=1025` — 965–1088 enabled.

## Root (general class)

Dec 19 all-visible render oracle: stock relevance
never turns entity renderers/lights off
(`RobotManager.SetDoorRenderers` even re-enables door
lights on chunk re-activation). FPS slice C re-gated
entity **renderers** (160/185 m) and unmanaged/shadow
**lights** (185 m + range), but explicitly skipped
consumer-owned lights — the prefab lights under
Robot/Door/Prop/Item/Forcefield roots. That skipped
mass (876 L6 / 1025 L8) is the dominant untouched
enabled-light count in both levels. Forward cost =
enabled lights × footprint; ~800–1000 enabled lights
is the standing tax under every frame, worst where
shadow lights also cast (L8 p95 ~62 ms).

## Fix (general, no per-level values)

`GameMod/LightBudget.cs` (+ hook in
`EntityDistanceGate.cs`, field in `D3FpsProbe.cs`):

1. Entity lights (Robot non-GuideBot / DoorBase /
   PropGeneric / Item / Forcefield roots) join
   LightBudget at the same safe bound: off at
   ≥210 m + range, on at ≤185 m + range, 25 m
   hysteresis. Proof unchanged: a light that far
   cannot reach any surface rendered within 185 m
   (surface-to-light ≥ 25 m + range > range);
   terrain/sky exception named as in slice C, sky
   rig still excluded/left alone.
2. Compose `base && near && intensity > 0.001`
   (`ComposeEntityLightEnabled`). The idle term
   keeps hidden-door / matcen lights (intensity 0)
   from being resurrected by a near restore —
   DoorPropMirror re-hide reads enabled+intensity.
   Base re-observed only while neither gate holds
   the light; external on while far captured as
   base and gated back off (stock re-enable safe).
3. Owner-driven lights stay excluded: clutter /
   room-pulse / rotating / console by name,
   `D3BuildingGlow`, PlayerShip (their owners gate
   them, slice C item 1). Managed `m_level_lights`
   stay DisableLights-owned. GuideBot exempt,
   matching EntityGate.
4. Spawned entity lights register via
   `EntityGate.RegisterRoot` →
   `LightBudget.RegisterRootLights` (matcen/graft
   spawns, building-exempt roots included); no new
   scene scan. StartLevel roots caught by the
   LightBudget scan (it starts after EntityGate).
5. `[D3Fps]` gains `lightGated=` (lights currently
   held off) and registration log gains `entity=`
   / `ownerDrivenSkipped=` — the flight A/B readout:
   expect `lights=` to fall by roughly the far
   entity share and `lightGated=` to carry it.
6. Relevance/AI/SetActive/colliders untouched;
   every D3 light stays (gate, never cut).

Named earmarks (open): per-bot component/AI stagger
(slice C, wake damage/hearing/script unproven);
item-root spawned lights after StartLevel (no
EntityGate root to hook); owner toggling `enabled`
while idle-held keeps prior base until intensity
returns; L8 shadow-light count (6) unchanged —
shadow distance/resolution is a visual call for
Jason, not taken overnight.

## A/B frame proof

- **Bad control:** verifier on Priest source
  `0effc05` + live DLL `26173EC2` → FAILS 16
  (all entity-gate + DLL-symbol checks), controls
  PASS. Fixed source + staged DLL → FAILS 0.
- **Log A/B arithmetic** (in verifier, re-derived):
  untouched lights 1197 (L6) / 1467 (L8) vs
  registered 54 / 276; lightsOn exceeds the whole
  registered budget in both levels; no 10 s window
  sustains 100 ms in either level.
- **Engine frame A/B: owed, not faked.** No deploy
  alone per instructions, so the staged DLL has not
  flown. Flight readout: same L6 Priest route +
  L8 stretch, compare `[D3Fps]` avg/p95 and
  `lights=`/`lightGated=` against the table above.
  Pop-in verdict stacks with slice C's.

## Verification (staged, on disk)

- Build Release Rebuild exit 0, 0 errors
  (20 pre-existing warnings), DLL `EC578847…`.
- `tools/verify_dec27_overnight_fps.py` fixed PASS
  FAILS 0; bad control FAILS 16.
- Slice A verifier PASS, slice B PASS, Priest
  verifier PASS (FAILS 0). Slice C verifier FAILS 1:
  its "consumer-owned lights excluded" check is the
  contract this slice deliberately supersedes —
  left unedited, superseded by the overnight
  verifier's owner-driven/entity checks.
- Gates FAILS 0 (89 checks), cecil FAILS 0,
  unknown-Dallas ratchet FAILS 0, smoke L1–L15
  FAILS 0 (L6 on preserved Priest `.sp`/sidecar).
- Live DLL re-hashed after staging: `26173EC2…`
  unchanged. Slot 1 untouched (no deploy at all).

## Action Split Footer

- **You:** nothing tonight. On the next deploy go,
  fly L6 Priest puzzle + an L8 stretch and call
  pop-in / light feel; log carries the numbers.
- **Coding agent:** none dispatched; slice built
  and verified in `D:\dec27-overnight-fps-olmod-wt`.
  Do not touch live, Priest branch, or slice C
  verifier contract without a go.
- **Muse:** on deploy, verify live hash = staged
  `EC578847…`, then read `[D3Fps]` `lights=` /
  `lightGated=` / p95 against this report's table
  before claiming any frame gain. Not flight-proven.
