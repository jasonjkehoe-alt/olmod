# Geometry (class 12) + LevelInfo checks (17) + CI patterns (18) — Dec 22, 2026

**Outcome: DEPLOYED (DLL + additive sidecar patch L1-L10),
DEPLOY FAILS: 0. NOT flight-proven.** D3 room pulse/strobe/
flicker lighting was read-then-dropped by every ROOM walker;
it now drives live lights in 16 rooms (L1 flicker 3, L2
pulse 4, L4 flicker 9) with the exact D3 scalar. Relaunch
required.

## Flight / Bug Diagnosis Header
- **Log verified:** no flight log — pre-flight deploy. Live
  DLL before `868d79fcfc88891082d1cbeb38bff5c7d1f99ef4c0068ea8e30f07c2f173019f`
  (class 11), after `51d293d085570ef1598a02fc32a1a4ddb7a2b05df03db2161b330cc5862d2826`
  (3,448,832 B) at Steam `olmod-0.5.14\GameMod.dll`,
  staged == deployed SHA-256. Converter `2d1236b9`
  origin/main, OLMod `df2cef6` olmod-d3 live+main (never
  origin); live-state.json preserved uncommitted.
- **Trigger anchor:** coordinator dispatch Dec 22 ~06:35 CT,
  class 12. Heads verified first: converter `03381ca2`,
  OLMod `d8f42ae`, D: free 6,153,281,536 B, game closed.
- **Control check:** verifier
  `tools/verify_geometry_dec22.py` PASS FAILS: 0 pre-deploy
  (incl. GEOM_ONLY L1 real convert rc=0, work/poc asserted)
  and post-deploy against live DLL+sidecars. Bad controls
  FAIL: pre-fix DLL harness rc=1 (RoomPulseMath absent),
  mutated census fails, synthetic bad room trips
  non-planar/duplicate/unused/double/shell detectors while
  a synthetic tetrahedron control is clean. L1/L2 controls
  goals 6/6, 18/18. Sky PASS L1/L2/L4; staged + post-deploy
  live smoke L1/L2/L4 LIVE SMOKE FAILS: 0.
- **Proven vs. Open:** proven on disk — census recount,
  geometry_rooms records, scalar math in shipped DLL,
  sidecar patch other-sections-unchanged, deploy hashes.
  Open — everything in flight; the rendering route is a
  named approximation (below).

## Census before -> after (15 SP, independent ROOM walk)
Rooms 2,829; faces 386,267; verts 480,529; portals 8,498.
- Specular/special faces 7,393 (29,572 bright-centre
  instances); smooth-specular faces 2,531 / vertnorms
  9,246 (L1 2,356 faces). Still dropped at
  `converters/d3_rooms.py` special-face skip — earmark 1.
- Volume-light grids: 2,652 rooms, 7,385,860 cells,
  6,670,284 nonzero. Grid still uncarried; per-room
  332-RGB mean now carried in geometry_rooms records
  for pulse/mirror rooms — earmark 2.
- Vertex alpha: 11 gradient faces (L2 2, L4 1, L15 8),
  FF_VERTEX_ALPHA bit1 = 11 exactly. Still dropped
  (`a` byte, d3_rooms.py face-vert loop) — earmark 3.
- Face flags: LIGHTMAP 384,909; CORONA 185,488;
  TEXTURE_CHANGED 433; HAS_TRIGGER 2,484; SPEC_INVISIBLE
  11; FLOATING_TRIG 11; VOLUMETRIC 0 (converter skip is
  dead code for SP); TRIANGULATED 4,780; VISIBLE 814;
  NOT_SHELL 140,494; TOUCHED 19,169; GOALFACE 962.
- Room flags: FUELCEN 36; DOOR 358; EXTERNAL 180;
  TOUCHES_TERRAIN 26; SORTED_INC_Y 402; FOG 213;
  TRIANGULATE 2; STROBE 4; FLICKER 21; MINE bits20-23
  443/184/80/5; MANUAL_PATH_PNT 304; SECRET 82;
  MIRROR_VISIBLE 0 (runtime flag, never in files).
- Mirror: mirror_face>=0 in 18 rooms (L1 3, L2 9, L4 1,
  L6 2 live; L11 2, L12 1 parse). 16 wear TF_ALPHA
  MirrorTexture (alpha 0.2); L11's 2 wear Boiling Lava
  (no TF_ALPHA — D3's own do_mirror_face gate disables
  those too). Records carried census-only — earmark 4.
- Pulse/strobe/flicker: pulse_time>0 7 rooms (L2 4 at
  pulse 2, L13 1 at 7, L14 1 at 4 + strobe, L15 1 at 20),
  strobe 4, flicker 21. **Consumed 0 -> 28 active records
  all15, 16 live** (this slice).
- Procedural textures: 59 pages (45 water); used faces
  2,371. Fire/water pre-render consumed; matcen disc
  census-only stands — earmark 5.
- Texture pages 2,487 unique: reflectivity>0 2,486
  (values 0.1..1.0, radiosity-only in D3, not exported
  to texture_metadata.json — earmark 6); slide_u!=0 34,
  slide_v!=0 52; alpha<1 125; smooth-specular TF 3;
  corona now carried in meta (1 page corona=1, rest 0;
  FF_CORONA faces use default corona — earmark 7);
  damage>0 2 pages.
- Slide semantics (GamTool cross-check): period
  seconds-per-cycle confirmed in D3 source
  (render.cpp `Gametime / slide_u`) and retail values
  (u -2..200, v -30..100, sub-second values present)
  fit period, not rate. Converter already converts
  period->rate; **no flip**.
- Generic page comment fixed: table.gam generic is
  ptype 10/v27; "type 11" is the page's object-type
  field (OBJ_CLUTTER). Fixed in d3_data.py, d3_logic.py,
  d3_mp_converter.py.

## LevelInfo-style checks (retail = control, report-all-15)
- Non-planar faces (>0.1 D3 units): 257; max dev 16.18
  (L10, 38 faces >1.0). Portal non-planar >0.1: 4.
- Duplicate faces 33; unused points 0; double verts 9.
- Shell-problem edges (FF_NOT_SHELL excluded): count-1
  edges 45,107, count>2 edges 423 — retail D3 shells are
  not closed edge-manifolds under this definition, so
  these are named exact-count exceptions in the verifier,
  not passes. Synthetic bad control proves the detector.
- Limits all pass: rooms/level max 268/400, portals/room
  39/40, faces/room 1,784/3,000, verts/room 2,024/10,000,
  objects/level max 640/1,500, verts/face max 32.
- CI patterns: verifier is deterministic (seeded flicker
  hash, no RNG), report-all-15 (collects every failure),
  hash-bound live checks; no new caches (fit_cache stale
  class untouched — no fit-code change).

## Slice landed
1. Converter: `parse_room_payload` carries
   pulse_time/pulse_offset + volume-light summary;
   new `converters/d3_geometry_rooms.py` builder;
   sidecar `geometry_rooms[]` section (46 records all15,
   28 consumer_active; mirror-only census). Corona/
   damage carried in texture meta.
2. DLL: `D3Sidecar` parses/validates geometry_rooms
   (consumer_active re-derived, lie refuses sidecar);
   `RoomPulseLights` claims existing point/spot lights
   inside the room AABB (never clutter_light_*/own
   spawns) and scales intensity by the exact D3
   ComputeRoomPulseLight scalar (triangle pulse
   half-period pulse_time*0.01 s, strobe alternate
   0.1 s steps by room num, flicker seeded coin flip);
   rooms with no claimable light get a spawned centre
   point light (0.8, range = room diagonal).
3. Deploy materialization without reconvert: additive
   sidecar patch (`tools/patch_geometry_sidecars_dec22.py`)
   L1-L10 — only geometry_rooms added, every other
   section asserted unchanged, sp_sha256 binding intact.
   (Whole-sidecar regen was measured to drift doors/
   scripted_lighting/matcens at equal counts — rejected.)
Locked visuals untouched (bot bolts, Squid, concussion,
Microwave/Orbot rings). No poc rebuild/reconvert (disk).

## Deploy / disk / NAS
- Game verified closed immediately before deploy;
  DEPLOY FAILS: 0; staged == deployed SHA-256
  `51d293d0...`; snapshot
  `D:\level-history\2026-12-22-geometry\` + hashes.txt
  (pre/post DLL + L1-L10 sidecars), not NAS-queued,
  nothing pruned.
- D: 6,153,281,536 B at dispatch -> 6,084,235,264 B
  after deploy (snapshot sidecars ~55 MB).
- NAS pull not touched by this job (pending queue stands).

## Named earmarks (open)
1. Specular/smooth normals: 7,393 special faces /
   29,572 instances / 9,246 vertnorms dropped in
   `converters/d3_rooms.py` special-face skip (~L1332).
   Proper: carry vertnorms into dmesh normals + material
   gloss from TF_METAL/MARBLE/PLASTIC/SMOOTH_SPECULAR;
   needs reconvert + render proof. Jason approval for
   any approximation in place of D3 specular art.
2. Volume-light consumer: 2,652 rooms / 7.39M cells;
   mean RGB carried only on geometry_rooms records.
   Proper: per-room VL summary for all rooms + DLL
   object-light scalar (GetRoomDynamicScalar analogue).
3. Vertex alpha: 11 faces; `a` byte dropped in
   d3_rooms.py face-vert loop. Proper: dmesh vertex
   colour alpha + editor support check; reconvert.
4. Mirror rendering: 16 real mirrors live+parse
   (L1 3, L2 9, L4 1, L6 2). Proper: planar reflection
   or portal-style render in DLL; records already carry
   room/centre/extents/mirror_face. Big, Jason's call.
5. Procedural remainder: matcen disc census-only
   (d3_outputs.py texturemotion census line); 27 used
   procedural textures / 2,371 faces already pre-render.
6. Reflectivity export: meta carries it; exported
   texture_metadata.json (d3_textures.py ~L1439) does
   not. Proper: export + editor SceneBroker consumer
   check before any reconvert relies on it.
7. Corona glow: FF_CORONA 185,488 faces, corona_type
   now in meta (1 page =1). Proper: DLL glow sprites at
   fixture faces (real D3 corona art), capped/culled;
   decal lights already cover much of this.
8. Room-pulse rendering approximation: additive/claimed
   lights vs D3 multiplicative vertex scale; flicker/
   strobe rooms never go darker than baked base.
   Flight-tunable (kSpawnIntensity 0.8).
9. L11-L15 geometry_rooms materialize at class 13
   (records already universal: L11 2, L12 1, L13 1,
   L14 1, L15 10 active 10).

## Flight brief (relaunch first)
- L1 rooms 78/79/84 and L4 flicker rooms: fixture
  lights should cut in/out rapidly (D3 flicker).
- L2 pulse rooms 45/217/218/232: fast breathing
  (pulse_time 2 = 0.04 s triangle — shimmer/dim).
- Mirror rooms (L1 91/93/101, L2 records rooms):
  unchanged flat MirrorTexture — mirror earmark stands.
- Log: `[RoomPulseLights] bound 3/4/9 active geometry
  room(s), claimed N existing light(s), spawned M`.

## Action Split
- **You:** relaunch, fly L1/L2/L4 pulse/flicker rooms,
  judge intensity/shimmer feel; mirror-render call when
  ready.
- **Coding agent:** next grind class 13 (L11-L15 peek
  deploy; geometry_rooms records already universal);
  specular/VL/mirror slices after disk headroom.
- **Muse:** check flight log loaded DLL `51d293d0...`,
  RoomPulseLights bound/claimed lines; keep L1/L2
  controls 6/6 and 18/18; watch NAS pull.
