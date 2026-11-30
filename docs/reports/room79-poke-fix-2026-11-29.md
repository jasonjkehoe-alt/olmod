# Room-79 poke fix — 2026-11-29

**Status: STAGED ONLY — not deployed.** Staged DLL `C:\Users\admin\staging\room79-poke-fix\GameMod.dll`.
Live DLL (`058718de`) and live .sp (`28ed89b3`) untouched, verified by the verifier (§5).

## The problem

Room 79's ceiling and walls poke up through the floors of the matcen tubes
(rooms 74 north / 75 south) and render inside the tubes, where the player
flies. Jason flagged it in the D3 editor (faces 261/262) and in flight.
Room 79 is the big room directly underneath the tubes (centre
(757.43, 42.61, 451.18)); the poke is visible from the tubes and from the
hub (76) and rooms 69/70, not just from one tube.

D3 hides room 79 from outside the portal chain with per-frame visibility
(`render.cpp` `BuildRoomListSub` + `MarkFacesForRendering`, FF_VISIBLE,
runtime-only) — not with a face flag and not with geometry removal. This
fix mirrors D3: hide room 79's meshes at runtime when the player is not
in rooms 78, 79, or 80.

## Phase 0 — verification on disk (live .sp `28ed89b3`)

The poke face list was re-verified against the live .sp by re-running the
position-matching probe (`matcen_tube_slab_room79_sp.py`) against the
`28ed89b3` copy — results identical to the `04d7de88` run: 799/876 D3
triangles matched at 0.05 m, 340 triangles on room-79 meshes in the
matcen-tube area, all `is_render=True`, 0 in the room-25 mouth boxes, no
`RenderMesh0182`.

### Poke faces (29, all matched, 0 unmatched)

Tube 74 (17): f199, f200, f211, f242, f243, f246, f247, f248, f249, f250,
f274, f275, f276, f277, f278, f279, f280. Three have centroids inside the
tube volume: f248/f249/f250 (C-SSFloor2 ceiling tiles at y=49.02).

Tube 75 (12): f191, f192, f207, f240, f241, f259, f260, f261, f262, f263,
f264, f265 — including f261/f262, the tall vertical P-She Pan2 walls
(72.347 m² each, y 34.46–49.02) Jason flagged in the editor.

### Poke faces → .sp meshes (79 triangles)

| Mesh | Texture | Tris |
|---|---|---|
| `RenderMesh0065_002` | P-NovStripes | 4 |
| `RenderMesh0065_003` | P-She Pan2 | 28 |
| `RenderMesh0065_005` | P-CovPlain3 | 8 |
| `RenderMesh0065_012` | C-SSFloor2 | 39 |

### Gate list (15 meshes — the full room-79 set minus glass)

`RenderMesh0065_001` … `RenderMesh0065_015` (all of room 79's meshes).
`RenderMesh0064_016` (glass, shared across rooms, 1 room-79 triangle) is
EXCLUDED — hiding it would hide glass in other rooms.

The 4-mesh-only alternative and hiding only the 74/75 poke faces were
considered and rejected: D3 hides ALL of room 79's faces from outside the
portal chain, and the poke is visible from the hub and rooms 69/70 too.

### Gate rule (SHOW iff the player is in D3 rooms 78, 79, or 80)

- Room 78: x[752.51, 761.76] y[50.75, 57.46] z[446.55, 455.80]
- Room 79: x[731.79, 783.06] y[34.46, 50.75] z[425.83, 476.52] AND
  (y ≤ 49.02 ceiling OR (x, z) in the 78→79 portal shaft
  x[752.51, 761.76] z[446.55, 455.80])
- Room 80: x[781.00, 804.89] y[33.78, 64.61] z[438.73, 463.62]

The player-room test is POSITION-based, not segment-based (proven): .sp
segments 700/713 span the 76/78 portal region (the player in room 76 and
in room 78 share them), and room 79's interior has NO dedicated .sp
segment AABBs (98/125 grid points inside room 79 fall in ZERO segment
AABBs; the only segment touching room 79's volume is seg 980, a 0.5 m
portal slab at y[50.25, 50.75] — the player inside room 79 keeps the
segment they entered through). Position is exact: room 78 is a small box
inside room 76's volume joined by 4 small portals (normals ±x and ±45°
diagonals, ~2.2×1.7 m); its floor (y=50.75, 9.25×9.25 m) is the portal
into room 79; room 80's glass portals into 79 are 7.11×3.56 m at
(782.89, 43.94, 448.89/453.46).

### Why NOT (b) converter clipping

The poke faces ARE room 79's ceiling and walls — cutting them at the tube
floor plane would cut holes in room 79's shell, visible from inside
room 79; the "tube floor plane" is not a single plane (sloped floors
51.50→46.18); (b) needs a full L1 reconvert + sky gate 34/34 + passkey
.sp patch re-application, risking the live `28ed89b3` build for a problem
the DLL solves without touching level data. (c) full portal-window
culling is out of scope.

## Phase 1 — implementation

New file `GameMod/Room79PokeFix.cs` (11,662 B, CRLF): a
`GameplayManager.StartLevel` postfix starts `Room79PokeFixManager`
(mirrors the TextureMotionManager pattern); a MonoBehaviour evaluates
the gate every frame from
`GameManager.m_local_player.c_player_ship.transform.position` (fallback:
player transform) and toggles ONLY `Renderer.enabled` on the 15 meshes,
only on state change, logging `[Room79Poke] SHOWN/HIDDEN` with the player
position. Fail-open (exception → log, leave visible; unknown player →
SHOW; no meshes found → manager does not start, so other levels are
unaffected). Collision untouched (`CollisionMesh0065_000` never gated; no
`SetActive` anywhere). `GameMod/GameMod.csproj` adds the Compile include.

## Build + hashes

- Worktree `D:\room79-wt`, branch `room79-poke-fix`, baseline `b4235ea`
  (main tree untouched).
- MSBuild 17, standalone `/t:Restore` then `/t:Rebuild`,
  `/p:Configuration=Release`. 0 errors; only the 2 known pre-existing
  warnings (CS0162 `GuidebotSteering.cs(2890,21)`, CS0414
  `MPLevelSelect.cs(14,29)`).
- Built DLL 1,949,184 B:
  - MD5 `6937616e05bca715a80cd000d669b999`
  - SHA-256 `f5aaf83adfda50f958416c75699bcc6dea20d22086e2ed27ec87886c8a8bd8d9`
- Staged `C:\Users\admin\staging\room79-poke-fix\GameMod.dll`
  (MD5 verified == built). Local copy
  `~/workspace/guidebot-stall/work/staged_GameMod_room79.dll` (MD5 verified
  == built).
- Live DLL `058718de` (1,946,112 B) and live .sp `28ed89b3`
  (MD5 `28ed89b315efa54709b936f49c3e8aea`, both locations) untouched.

## Verification — `tools/verify_room79_poke_fix.py` — 25/25 PASS

Full log: `C:\Users\admin\verify_room79_poke_fix.log` (local copy
`~/workspace/flight-video/verify_room79_poke_fix.log`).

- §1 build: Restore rc=0, Rebuild rc=0, no errors, warnings only
  CS0162/CS0414; built DLL MD5 `6937616e`, SHA-256 `f5aaf83a…`.
- §2 source markers: all 15 mesh suffixes present; glass mesh absent
  from code (comment-only mention); StartLevel postfix, renderer toggle,
  player access present; no `SetActive`; no room-25 / d3_key / poc
  references.
- §3 built-DLL strings + gate constants: all 15 mesh suffixes as
  UTF-16LE user strings; `Room79Poke`, `descent-chute`, `seg8-chute`
  present; `DataClawMotion`, `FrameCycle`, `AnimatedDef`,
  `GuidebotSteering`, `LiftDestinationForTerrain`,
  `TryDescentDestination`, `Room79PokeFixBehaviour`,
  `GameplayManager_StartLevel_Room79PokeFix` present (UTF-8); all 19 gate
  float32 constants present as float32 literals; `HostageBillboard`
  absent; shared glass `RenderMesh0064_016` absent.
- §4 git scope: baseline `b4235ea` is an ancestor of HEAD; working tree
  + untracked touches only `GameMod/GameMod.csproj`,
  `GameMod/Room79PokeFix.cs`, `tools/verify_room79_poke_fix.py`.
- §5 staged == built; staged is not the old live DLL; live DLL
  untouched (`058718de`); live .sp untouched at BOTH locations
  (`28ed89b315efa54709b936f49c3e8aea`).
- §6 independent visibility check (Part A: gate constants vs D3
  face/portal data — room 78/79/80 AABBs, ceiling 49.02 == poke tiles
  f248/249/250 y, shaft == 78→79 portal f223 footprint, 79→80 glass
  portals f0/f1 present; DLL rule agrees with the D3-derived rule on
  all 16 sample points incl. the discriminating ones — the two floor
  slabs HIDE, the shaft SHOWS. Part B: all 5 poke faces protrude into
  flyable tube volumes; Phase 0 matched 79 rendered .sp triangles on
  the poke meshes. Part C: DLL mesh list == .sp room-79 set minus
  shared glass, all 4 poke meshes in the gate list.)

Method note (§6): a parity ray-cast point-in-room test was tried and
REJECTED for this cluster — room 79 contains interior solid geometry
(a central stepped platform, faces 112/118/258/355–376, and pillars)
whose faces flip ray parity, so points in open volume vote "outside"
(verified: a point 0.4 m above the platform top fails parity, and the
room's own centre sits inside the platform solid). The gate is AABB
arithmetic, so §6 checks the gate's constants directly against the D3
face/portal data instead. Line-of-sight was likewise rejected as the
necessity proof (viewpoint-sensitive — the tube floor's slope blocks
shallow angles); necessity is proved geometrically by protrusion into
the flyable volumes plus Phase 0's rendered-triangle match.

Three verifier bugs were found and fixed during this job (all verifier
bugs, not build bugs): §2 flagged the glass mesh named in a `//`
comment and the toggle written as `r.enabled = show` instead of the
literal `renderer.enabled`; §5 compared the full 32-char live-.sp MD5
against the 8-char prefix `28ed89b3`; §4 compared the baseline to the
committed HEAD only, which is vacuously empty for uncommitted work
(now: working tree + untracked vs baseline).

## Flight list (after deploy)

1. Matcen tubes (74/75) from inside — no poke visible (no ceiling
   tiles, no wall strips through the floor).
2. Room 79 from inside (via room 78 floor portal, and via room 80
   glass) — walls and ceiling intact, no holes where the poke was cut
   (nothing was cut — this is visibility-only).
3. Regression: matcen shimmer still ping-pongs; pillar/datapani
   screens still cycle; seg-8 chute and DataClaw unaffected (same DLL
   carries them; strings verified present).

## Files

- `GameMod/Room79PokeFix.cs`, `GameMod/GameMod.csproj` (worktree
  `D:\room79-wt`, branch `room79-poke-fix`)
- `tools/verify_room79_poke_fix.py` (worktree; also
  `~/workspace/flight-video/verify_room79_poke_fix.py`)
- Phase 0: `~/workspace/flight-video/room79-poke-phase0.py`,
  `room79-poke-phase0.json`,
  `matcen_tube_slab_room79_sp_28ed89b3.json`,
  `room79_poke_portals.py` + `.json`, `room79_poke_faces.py` + `.json`
- Verifier log: `C:\Users\admin\verify_room79_poke_fix.log`
