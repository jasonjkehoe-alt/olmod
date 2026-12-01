# Door-skin pink, shader stage — the clone sticks, but it is a green Diffuse fallback that cannot render magenta (Nov 30, 2026)

**Date:** 2026-11-30
**Status:** INVESTIGATED ON DISK, CAUSE NOT YET PROVEN, PROBE 2 BUILT + VERIFIED, STAGED ONLY — NOT DEPLOYED.
**Staged DLL (probe 2):** MD5 `1f330ed3d74958231bfdfc397d292ba4`, SHA-256 `843c2dbf908a176c31442b6667d4ba9fbf7a2d5f6e9b0a662ad91109215e93ea`, 1,991,680 B, at `C:\Users\admin\staging\door-skin-pink-fix-3\GameMod.dll`.
**Live untouched:** DLL `15019fd4` (the DoorProbe), .sp `e2c98714` (both), zip `8dda2d1b` (both).

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-11-30_door-probe-flight.txt` (14,817 lines), line 12055: `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert 1, PTMC Covert D]`. Line 12054: `[CustomMatClone] cloned=56` (sign still PASS). 108 `[DoorProbe]` lines. Tex counts (DoorProbe only): 99 D_1top, 9 covertd, 16 om_door_exit_basecolor, 6 stripewarning_01_baseColor — ZERO alien_door_02_basecolor, ZERO glow. Live DLL `15019fd4`, live .sp `e2c98714`, zip `8dda2d1b`, sidecar `8a1149e1` — all verified on disk by certutil. UnityPy on `resources.assets` (door prefabs, meshes, materials, renderers, components). Decompile `~/workspace/pathfinding/Assembly-CSharp.decompiled.cs`. Converter `D:\descent3-overload-converter\` (merged trunk `matcen-skin-investigation` HEAD `f99eec1`). All hashes are MD5 unless stated.
- **Trigger anchor:** Jason's probe flight Nov 30 ~19:44 ("i flew it"), after the DoorProbe DLL (`15019fd4`) deployed ~19:30. The probe was built because flight 3 (Nov 30 ~19:21, DLL `59217bd4`, restarted twice) showed the trans-panel fix RAN (skinned=69, skipped_glow=0) yet the pink panels persisted.
- **Control check:** the FACTORY1 (Covert D) doors render TEXTURED in flight — their clone is a real copy of stock `metalbeam_01` (Standard shader, name `metalbeam_01`, tex=covertd). The 7 single-material ALIEN2 leaves hold the Covert 1 clone and render dark D_1top metal ("some texture" in Jason's flight-2/3 reports). The pink is confined to the door side panels — the trans_panels, 6.00 m tall × 1.51 m wide, matching the magenta rectangles in frames `f_012`/`f_018`.
- **Proven vs. Open:** §6 below. Headline: the probe PROVED the clone sticks (load AND 30 s, no stock anywhere), so the pink is NOT a material-assignment problem. The new lead is proven on disk: the Covert 1 clone is a fallback `Legacy Shaders/Diffuse` material (green) because `alien_door_02` is NOT in `ResourceDatabase.m_materials` — and a green Diffuse material CANNOT render magenta (green zeroes the red channel). So the trans-panels are NOT rendering the clone, even though `sharedMaterials` shows it. The disk investigation ruled out the mesh, the renderer, the components, and the overwriters. What it could NOT prove on disk is whether the renderer uses a stale material instance or the pink is on a non-door renderer. DoorProbe2 (§5) settles that in one flight.

---

## 1. The probe verdict — the clone sticks, in one line

The DoorProbe flight PROVED the clone sticks: every door renderer holds the Covert 1 clone (`Legacy Shaders/Diffuse`, tex=D_1top, both trans-panel slots) at level load AND at 30 s, with ZERO stock textures anywhere — so the pink is NOT a material-assignment problem.

Evidence (verified by Bob from the log, not repeated from the handoff): `[DoorSkin]` line 12055 matched=9 skinned=69 skipped_glow=0; `[CustomMatClone]` cloned=56; 108 `[DoorProbe]` lines; when=load (10 doors) every renderer holds the clone; when=30s (3 doors near the player: 2 ALIEN2 + 1 FACTORY1) ALL STILL hold the clone, trans_panels still D_1top in both slots. No door renderer holds stock at either time.

## 2. WHY the Covert 1 clone is named "Legacy Shaders/Diffuse" — proven on disk

The two clones are built DIFFERENTLY, and the difference is in the game, not the converter.

**Converter (same code for both types).** `converters/d3_post.py:179` (`_door_skin_build_commands`): `patch.extend(_sp_build_cmd_asset_register_material(clone_guid, base_stock))` — the clone is registered via Cmd 11 with the lookup name = the type's `skin_materials[0]` from `D3_DOOR_TABLE` (`converters/d3_data.py:1410`): Covert 1 → `alien_door_02`, Covert D → `metalbeam_01`. Same code, same shape. The difference is what the game does with the name.

**Loader (decompile, `ExecuteCmdAssetRegisterMaterial`, L153303–153340).** For a non-`$INTERNAL$:` name it calls `ResourceDatabase.LookupMaterial(name)` then `Resources.Load(path)`. If the load returns null (and the name is not `_diffuse`-suffixed), it falls back to:
```csharp
material = new Material(Shader.Find("Diffuse"));
material.color = Color.green;
```
`new Material(shader)` names the material after the shader — `Shader.Find("Diffuse")` resolves to the `Legacy Shaders/Diffuse` shader, hence the material name `Legacy Shaders/Diffuse`.

**The lookup table (`ResourceDatabase`, L157840 + static ctor).** `LookupMaterial` returns `m_materials[name]` or null. The ctor registers 474 materials — including `m_materials.Add("metalbeam_01", "metalbeam_01/metalbeam_01")` (L157052) — but there is NO `m_materials.Add("alien_door_02", ...)` entry anywhere (the alien entries are decals/ceiling/floor/walls only). So:
- Covert D: `LookupMaterial("metalbeam_01")` → path → `Resources.Load` SUCCEEDS → real stock `metalbeam_01` (Standard shader). The CustomMaterialCloneFix clones it on the first Cmd 29 (`new Material(orig)`, `clone.name = orig.name`) → clone named `metalbeam_01`, Standard shader, tex=covertd. Renders fine.
- Covert 1: `LookupMaterial("alien_door_02")` → null → `Resources.Load(null)` → null → fallback `new Material(Shader.Find("Diffuse"))`, color=GREEN, name=`Legacy Shaders/Diffuse`. The clone fix clones that fallback on the first Cmd 29 → clone named `Legacy Shaders/Diffuse`, Diffuse shader, green, tex=D_1top.

So the Covert 1 "clone" was never a copy of stock `alien_door_02` at all. It is a fresh green Diffuse material with the D_1top texture pasted on. The name in the probe log is the fingerprint of that fallback path.

This also explains the long-standing mystery of why STOCK `alien_door_02` renders magenta in flight 1: the stock material is not loadable through the game's material database either (same missing entry) — but that is a side observation, not the pink's mechanism; the prefab's own renderers reference the stock material directly and the leaves render it fine.

## 3. The color deduction — the trans-panels are NOT rendering the clone

The Diffuse shader computes `tex2D(_MainTex, uv) * _Color`. The clone's `_Color` is GREEN (0,1,0,1) from the loader fallback, preserved by the clone fix's `new Material(orig)`. Green zeroes the red and blue channels:
- R = tex.r × 0 = 0, G = tex.g × 1 = tex.g, B = tex.b × 0 = 0.

The result is (0, g, 0) — a green-tinted texture. It CANNOT be magenta (255,14,254), which needs R=255 and B=254. **Therefore the trans-panels are NOT rendering the green Diffuse clone, even though `sharedMaterials` shows it.** The probe's shared-materials dump cannot see what the renderer actually renders with. Two candidates remain: (a) the renderer uses a stale material INSTANCE (stock) instead of the shared clone, or (b) the pink is on a non-door renderer the probe never dumps. §5's probe settles both.

Note: this deduction does not depend on the D_1top texture's contents (a recursive source-PNG search was started and killed as secondary — the texture cannot produce magenta through a green multiplier, and the stock texture is dark gray with no magenta, so the texture is exonerated either way).

## 4. Ruled OUT on disk — the mesh, the renderer, the components, the overwriters

### 4a. Trans-panel mesh — GEOMETRICALLY NORMAL
UnityPy dumps on the live poc (`resources.assets`, `entity_door_alien2`):
- Submeshes: exactly 2 for 2 materials (submesh 0: 144 indices / 42 verts; submesh 1: 576 indices / 161 verts). Matches the material count — the submesh-count mismatch is disproven (again).
- UVs: normal, non-degenerate. R001 x[0.270,0.694] y[0.887,0.994]; R002 x[0.832,0.939] y[0.026,0.451]; both submeshes similar ranges. Leaves are normal too (Bot001 x[0.047,0.739] y[0.101,0.509], etc.). No degenerate/zero UVs.
- Index buffer: valid, 0 out-of-range indices (R001: 1440 indices, min 0 max 161, 162 verts; R002: max 165, 166 verts; leaves likewise clean). 16-bit format.
- Bounds: trans_panels are 6.00 m tall × 1.51 m wide × 0.45 m thick, at the door sides (X[0.49,2.00], Z[-3.00,3.00]) — exactly the large tall magenta rectangles flanking the door opening in frames `f_012`/`f_018`. The side frames (L/R_side001) are only 4.05 m tall, so the magenta panels ARE the trans_panels, geometrically confirmed. (Frames re-read directly by Bob this job; the earlier "leaves textured, panels pink" reading holds.)
- Vertex channels: positions + normals + UV0 + tangents, stride 48 B, uncompressed (`m_MeshCompression`=0), readable. Nothing anomalous.

### 4b. Trans-panel renderer — IDENTICAL to the leaf renderer
`MeshRenderer` properties are the same for trans_panels, the Bot001 leaf, and the FACTORY1 sliding doors: `m_Enabled` True, `m_CastShadows` 1, `m_ReceiveShadows` 1, `m_StaticBatchInfo` (firstSubMesh=0, subMeshCount=0), `m_LightmapIndex` 65535 (none), `m_ReflectionProbeUsage` 1, `m_LightProbeUsage` 0, `m_SubsetIndices` None (default 1:1 submesh→material mapping). Prefab materials: trans_panel `[alien_door_01_glow, alien_door_02]`, leaf `[alien_door_02]`, FACTORY1 sliding `[metalbeam_01a, null, stripewarning_01]`. No renderer-level difference.

### 4c. Components — NOTHING touches the trans-panels
Full component dump of the ALIEN2 prefab: trans_panels carry ONLY Transform + MeshFilter + MeshRenderer. No MonoBehaviour, no script. Their parents (L/R_side001) likewise. The only scripts are on `alien_door_02a` (Animator + DoorAlienController/DoorBase, unreadable by UnityPy but identified by type) — and the decompile shows `DoorBase.Awake()` only sets `c_go`, `DoorAlienController` only opens/closes, `SetDoorRenderers`/`ActivateDoor` only toggle `renderer.enabled`. Nothing assigns materials. All GOs active, layer 17 (except `_automap`: inactive, layer 14).

### 4d. Overwriter after PostLoadCleanup — NONE FOUND (again)
The `.material` (instance) accessor appears 19 times in the decompile; every occurrence is unrelated to doors (Debug3DText, ProFlare lens flares, a render-layer mesh builder, a ReInput "Change Color" example, a physics-material assignment). No game code accesses `renderer.material` on door renderers. The overbrighten/security sweep does not target door materials (not in either array) and the probe shows the clone held at 30 s anyway. No mechanism found on disk that would create a stale instance on the trans-panels — which is why the instance hypothesis is UNPROVEN, not ruled out: it needs runtime data (§5).

## 5. DoorProbe2 — built, verified, staged (NOT deployed)

**What it is:** `GameMod/DoorProbe2.cs` (new file) + a call in `DoorSkinFix.cs`'s Postfix (after the DoorProbe calls). Same load + 30 s pattern (own resampler host).

**What it logs** (prefix `[DoorProbe2]`):
- Per door renderer: `shared=[name shader=... color=(r,g,b,a) tex=... | ...]` vs `inst=[...]` — the shared array AND the `.materials` instance array, with shader name and `_Color` per slot. The instance values are the verdict: a stale instance shows STOCK names (`alien_door_01_glow` / `alien_door_02`) while shared shows the clone; a fresh instance shows the clone (same values as shared).
- Non-door renderers within 8 m of any door: GO name, position, distance, shared materials (name/shader/tex). Names the pink renderer if it is not a door renderer at all.

**How to read the verdict (for the report, not the code):**
- Trans-panel `inst=[alien_door_01_glow / alien_door_02 ...]` while `shared=[Legacy Shaders/Diffuse ...]`: STALE INSTANCE — the fix is to make the DoorSkin hook clear/replace the instance, not just `sharedMaterials`.
- Trans-panel `inst == shared == clone` (Diffuse, green, D_1top): the renderer IS using the clone; the pink is a shader/mesh issue with the clone on the trans-panel, or a non-door renderer (see the nearby dump).
- Nearby dump shows a non-door renderer holding stock `alien_door_02` / glow near a door: THAT is the pink — name it.

**Caveat (documented in the code):** reading `Renderer.materials` instantiates a copy of every shared material if no instance exists yet. The probe reads but NEVER modifies the instances, so rendering is unchanged (a fresh instance is a value-copy of the shared material). The diagnostic signal is the VALUES, not the reference.

**Verification — all pass:** verifier `tools/verify_door_skin_hook.py` **26/26 PASS** (MSBuild Restore+Rebuild rc=0, only CS0162/CS0414; branch `door-skin-hook`, baseline `3147715` ancestor, NO upstream; `CustomMaterialCloneFix`/`TextureMotionManager`/`ScreenProbe`/`BlackSteamDouble` byte-unchanged; live untouched). C# harness **120/120 PASS** on both built and staged DLLs. Sign-clone regression **62/62 PASS** on the new staged DLL. Staged DLL contains the `DoorProbe2` class and `[DoorProbe2]` log markers. The verifier's live constants were updated to current live (DLL `15019fd4`, .sp `e2c98714`) as a disclosed update, and its staging dir moved to `door-skin-pink-fix-3`; `ALLOWED_DIFF` gained `GameMod/DoorProbe2.cs` + this report. (Line-ending note: the `.cs` files are LF-only, the `.csproj` is CRLF — the edits preserved each file's own endings; the git diff is clean: DoorSkinFix.cs +19 lines, GameMod.csproj +1 line.)

**Staged DLL:** `C:\Users\admin\staging\door-skin-pink-fix-3\GameMod.dll` — MD5 `1f330ed3d74958231bfdfc397d292ba4`, SHA-256 `843c2dbf908a176c31442b6667d4ba9fbf7a2d5f6e9b0a662ad91109215e93ea`, 1,991,680 B. Committed on OLMod branch `door-skin-hook` (LOCAL ONLY, never pushed — OLMod pushes are banned).

**Live untouched** (verified at the end): DLL `15019fd4`, .sp `e2c98714` at BOTH locations, zip `8dda2d1b` at BOTH locations.

## 6. Proven vs. Open

### Proven (this job)
- The DoorProbe flight PROVED the clone sticks (load AND 30 s, no stock anywhere) — the pink is NOT a material-assignment problem. The old "trans-panels are skipped" explanation is disproven (flight 3 + this probe) and is NOT repeated here as the cause.
- The Covert 1 clone is a fallback `Legacy Shaders/Diffuse` material (green, Diffuse shader), NOT a copy of stock `alien_door_02`: `alien_door_02` has NO entry in `ResourceDatabase.m_materials` (decompile L157052 has `metalbeam_01`, 474 entries, no `alien_door_02`), so Cmd 11 falls back to `new Material(Shader.Find("Diffuse"))` + green. The Covert D clone IS a real Standard-shader copy of `metalbeam_01`. Converter code is identical for both types (`d3_post.py:179`).
- A green Diffuse material CANNOT render magenta (green zeroes red) — so the trans-panels are NOT rendering the clone, even though `sharedMaterials` shows it. (Color math, from the decompiled fallback + the probe log.)
- The trans-panel mesh is geometrically normal (UVs, submeshes, index buffer, bounds) and its renderer/components are identical to the leaf's; the magenta panels in `f_012`/`f_018` ARE the trans-panels (6.00 m × 1.51 m, full-height side panels).
- No game code accesses `renderer.material` on doors (19 `.material` hits in the decompile, all unrelated); no overwriter found; the trans-panels carry no scripts.
- DoorProbe2 (shared-vs-instance + nearby non-door dump) is built, verified (26/26 + 120/120 + 62/62), and staged; live is untouched.

### Open (probe-2 flight settles this — not this job)
- Whether the trans-panels hold a stale STOCK instance while `sharedMaterials` shows the clone (the leading hypothesis, unproven — no mechanism found on disk).
- The clone's runtime shader + `_Color` as actually rendered (probe 2 logs both).
- Whether the pink is on a non-door renderer near a door (probe 2's nearby dump).
- WHY stock `alien_door_02` renders magenta on the trans-panel mesh in flight 1 (the mesh breaks the Standard shader too, for an unknown reason — same unknown as the Diffuse case).

---

## Action Split Footer

- **You (Jason):** no action needed for this job — probe 2 is staged, not live. When Bob verifies it on disk and deploys it, fly to any Covert 1 door, look at the pink panels, and stay in the level past 30 s. The log will carry `[DoorProbe2]` lines for every door renderer (shared vs instance, shader + color) and for any non-door renderer near a door — that is what settles whether the panels render a stale stock instance or the pink is not on the doors at all. If you can, grab a screenshot or short clip of the pink door in this flight — there is still no frame from flight 3 or the probe flight, and the pink's exact current location is the one thing the log alone cannot pin down.
- **Coding agent:** (this job complete — probe 2 is built and staged. The next step is reading the probe-2 output after Bob deploys and Jason flies, not another blind fix. If the instance hypothesis is confirmed, the fix is in the DoorSkin hook: clear/replace the renderer instance as well as sharedMaterials. If the nearby dump names a non-door renderer, the fix targets that renderer instead.)
- **Muse:** verify the staged probe-2 DLL (`1f330ed4`) + this report on disk (verifier 26/26, harness 120/120, sign regression 62/62, live untouched), then deploy the DLL to the live path (DLL only — .sp `e2c98714`, sidecar `8a1149e1`, zip `8dda2d1b`, poc, _EN.txt, music unchanged) with the rollback `15019fd4` backed up first. After the probe-2 flight, fetch the log and read the `[DoorProbe2]` shared-vs-inst lines before stating any cause. Remember: the `[DoorSkin]` summary line proves the assignment code ran, NOT what the renderer renders with — and a green Diffuse clone cannot render magenta, so if the panels are still pink with the clone in sharedMaterials, the renderer is using something else.

---

*Staging artifacts: `C:\Users\admin\staging\door-skin-pink-fix-3\` — `GameMod.dll` (`1f330ed4`), sample sidecar, build/harness logs. Committed in the OLMod worktree (branch `door-skin-hook`, LOCAL ONLY, never pushed). Live: DLL `15019fd4`, .sp `e2c98714`, zip `8dda2d1b`, sidecar `8a1149e1`.*
