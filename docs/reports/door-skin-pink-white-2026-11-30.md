# Door-Skin Pink → White: Probe-2 Verdict + the Real Clone Fix (Staged Only)

**Date:** Nov 30, 2026 ~20:40 CT
**Status:** STAGED ONLY. Nothing is deployed. Live is untouched — DLL `1f330ed4` (probe 2), `.sp` `e2c98714`, zip `8dda2d1b`, sidecar `8a1149e1`.

## Flight / Bug Diagnosis Header

- **Log verified:** probe-2 re-flight log `output_log_2026-11-30_door-probe2-flight-2.txt` (14,236 lines; `[DoorSkin]` line 11941: `matched=9 skinned=69 skipped_glow=0`; `[CustomMatClone] cloned=56`, sign PASS; 127 `[DoorProbe2]` lines, load dump only — NO when=30s dump). Live DLL at flight time `1f330ed4`, live `.sp` `e2c98714`. Screenshot `door-probe2-flight-screenshot-2026-11-30.png` (Jason: "instead of being pink, it's white").
- **Trigger anchor:** the probe-2 flight Nov 30 ~20:22 (Jason: "flown again") — the second flight on the probe-2 DLL, after the first probe-2 flight's log was lost (overwritten by a relaunch to the menu).
- **Control check:** the Covert D clone (real Standard-shader copy of stock `metalbeam_01`) renders correctly on the FACTORY1 doors (tex=covertd, textured metal, hazard stripes visible). The Covert 1 clone is the ONLY green-Diffuse fallback in the build.
- **Proven vs. Open:**
  - **PROVEN:** (1) The stale-instance hypothesis is DISPROVEN — for EVERY Covert 1 (ALIEN2) trans-panel, inst == shared == clone (`Legacy Shaders/Diffuse shader=Legacy Shaders/Diffuse color=(0.00,1.00,0.00,1.00) tex=D_1top` in BOTH slots, in both shared and inst). NO door renderer has a stock instance anywhere (zero `alien_door_02` / `alien_door_01_glow` in any inst). The renderer IS using the clone. (2) The white IS a probe side effect on the FACTORY1 null slot — the ONLY shared-vs-inst difference in the whole log. FACTORY1 sliding doors (`rust_door1_sliding1/2`, doors at (530.16,51.09,576.81) and (444.54,51.09,530.41)): shared slot 1 = `<null>`, but inst slot 1 = `Standard (Instance) shader=Standard color=(1.00,1.00,1.00,1.00) tex=null` — a WHITE Standard material with NO texture. Reading `.materials` instantiates the null slot into a white Standard material, and that white instance persists and renders BRIGHT WHITE. The screenshot shows white panels WITH yellow/black hazard stripes — hazard stripes = `stripewarning_01`, which is ONLY on FACTORY1 doors — so the white panels in the screenshot ARE the FACTORY1 sliding doors' middle slot. That is the white Jason reported. The probe is NOT truly read-only: reading `.materials` mutates null slots into white instances. (3) The Covert 1 clone is a green Diffuse fallback — `new Material(Shader.Find("Diffuse"))` + `color = Color.green` — because `alien_door_02` has NO entry in `ResourceDatabase.m_materials` (474 entries, `metalbeam_01` present L157052, no `alien_door_02`; the string `alien_door_02` appears NOWHERE in the decompile). The Covert D clone IS a real Standard-shader copy of stock `metalbeam_01`. (4) The real fix is built + verified (see below): build the Covert 1 clone as a REAL Standard-shader copy of stock `alien_door_02` from the door itself, in the DLL, before the skinning loop.
  - **OPEN:** The Covert 1 trans-panels' CURRENT visual state is UNDETERMINED. They hold the green Diffuse clone (inst == shared), which should render dark greenish metal — NOT white, NOT magenta. The blue-gray textured curved side panels in the screenshot MIGHT be the trans-panels now rendering (fixed!), but that is NOT confirmed — Jason was looking at a FACTORY1 door (hazard stripes prove it), not a Covert 1 door, in this flight. What would settle it: a Covert 1 door screenshot + a 30 s probe dump (the last two flights had NO 30 s dump).

## The white mechanism — confirmed on disk

Reading `Renderer.materials` instantiates a copy of every shared material if no instance exists yet — AND it instantiates a NULL shared slot into a default white Standard material (color white, no texture) that PERSISTS and renders bright white. This is Unity behavior, confirmed by the probe-2 flight log itself: the FACTORY1 sliding doors are the ONLY renderers in the whole log where shared and inst differ, and the difference is exactly slot 1 going from `<null>` (shared) to a white Standard instance (inst). The FACTORY1 prefab materials are `[metalbeam_01a, null, stripewarning_01]` for `rust_door1_sliding1/2` (UnityPy on the live poc, confirmed by the probe log) — slot 1 is the null. The probe's `.materials` read caused the white. The probe is not read-only.

**The probe side effect is fixed in this job:** `DoorProbe2.LogDoorInstances` now checks `shared` for any null slot BEFORE reading `.materials`; if any slot is null, it SKIPS the `.materials` read and logs inst as skipped. The next probe is truly read-only. The header comment's false "read-only / rendering is unchanged" claim is corrected in the source.

## The real fix — Covert 1 clone must be a real Standard-shader copy of stock `alien_door_02`

### Why the fallback exists (disk proof)

The converter builds both clones identically (`converters/d3_post.py:179` registers via Cmd 11 with lookup name = the type's `skin_materials[0]`). The difference is in the game: `ExecuteCmdAssetRegisterMaterial` (decompile L153303–153340) does `ResourceDatabase.LookupMaterial(name)` → `Resources.Load`; on null it falls back to `new Material(Shader.Find("Diffuse"))` with `material.color = Color.green`. `ResourceDatabase.m_materials` HAS `metalbeam_01` (L157052) but has NO `alien_door_02` entry (474 entries, alien decals/ceiling/floor/walls only). So the Covert D clone is a real Standard-shader copy of stock `metalbeam_01`, while the Covert 1 clone is a fresh GREEN Diffuse-shader fallback with D_1top pasted on — never a copy of stock `alien_door_02`.

### Route chosen: (a) DLL — build a real clone from the stock material on the door itself

Routes considered: (a) DLL, copy stock `alien_door_02` from the door renderer (bypassing the `ResourceDatabase` lookup) — CHOSEN; (b) converter, register so the lookup succeeds — NOT possible, because `alien_door_02` is simply not in `ResourceDatabase.m_materials` and there is no alternate name mapping to it (`$INTERNAL$:` requires a Guid already in `m_assetDatabaseAssets`; the `_diffuse` suffix retry strips to `alien_door_02` and still fails); (c) DLL, fix up the fallback clone's shader + color after Cmd 11 — simpler but less faithful (no stock maps: bump/metallic/emission). Route (a) matches the goal exactly.

### Disk proof for route (a) (UnityPy on live `resources.assets`)

- Stock `alien_door_02`: shader PPtr (FileID=2, PathID=332) — the SAME Standard shader as `metalbeam_01`/`metalbeam_01a`/`stripewarning_01` (all PPtr (2,332), keywords `_EMISSION _METALLICGLOSSMAP _NORMALMAP`). `_MainTex`=alien_door_02_basecolor, `_BumpMap`=alien_door_02_normal, `_MetallicGlossMap`=alien_door_02_metallic, `_EmissionMap`=alien_door_02_emissive (black), `_Color`=white (1,1,1,1), `_EmissionColor`=(15.0, 3.84, 0.53, 1.0).
- Stock `alien_door_01_glow`: DIFFERENT shader PPtr (FileID=0, PathID=3976) — custom shader (overload/lancer_fins2), `_Emission`=Smoke01.
- FACTORY1 prefab: `_frame`=[metalbeam_01], `rust_door1_sliding1/2`=[metalbeam_01a, null, stripewarning_01] (slot 1 null CONFIRMED), `_automap`=[automap_solid_door].
- ALIEN2 prefab: 7 single-material `alien_door_02` leaves + 2 trans-panels `[alien_door_01_glow, alien_door_02]` + 1 `_automap`.
- Converter: `converters/d3_post.py:95` `_door_skin_build_commands` — `base_stock = row["skin_materials"][0]`, `clone_guid = _det_guid_bytes("door_skin:%s" % d3_type)`, emits Cmd 11 (register base stock), Cmd 33 (embed texture), Cmd 29 (`_MainTex`). `converters/d3_data.py:1384` Covert D `skin_materials`=[metalbeam_01, metalbeam_01a, stripewarning_01]; `:1410` Covert 1 `skin_materials`=[alien_door_02, alien_door_01_glow]. Sidecar: Covert D GUID `75ff16f0b2b190508398f6dabfa35150`, Covert 1 GUID `038d3e1fb4151453baee2d74c773b939`.

### Risk noted for route (a)

Stock `alien_door_02` rendered magenta in flight 1, and the root magenta mechanism is still unexplained on disk. Mitigation: when building the real clone (`new Material(stockAlien)` + `mainTexture = D_1top`), ALSO reset `_EmissionColor` to black — stock has (15, 3.84, 0.53) with a black emission map, so emission is ~0 if the map loads, but if the map ever failed to load the Standard shader would emit that bright color; the Covert D clone's stock `metalbeam_01` already has black emission. The D_1top texture (proven to load and render dark metal) replaces `_MainTex`, avoiding the stock `_MainTex` as a failure source.

## Implementation (`GameMod/DoorSkinFix.cs`, inside `ApplyDoorSkinsPatch`)

- `IsFallbackCloneDesc(string shaderName, float r, float g, float b)` — PURE helper, harness-testable: true iff shader name contains "Diffuse" (case-insensitive) AND color is green (r<0.01, g>0.99, b<0.01). Plus a runtime wrapper `IsFallbackClone(Material clone)` that extracts shader name + color from the Material.
- `BuildRealCloneFromStock(DoorSkinEntry entry, Material fallbackClone, MeshRenderer[] renderers)` — finds the stock base material (entry.stockMaterials[0], e.g. "alien_door_02") among the door's renderers' `sharedMaterial` (only index 0, never the glow), builds `new Material(stock)`, sets `mainTexture = fallbackClone.mainTexture` (D_1top), resets `_EmissionColor` to black, returns the real clone or null (fail-open).
- Call in `ApplySkinToDoor`, after resolving the clone and fetching renderers but BEFORE the skinning loop (renderers still hold stock at that point): if `IsFallbackClone(clone)`, build the real clone, replace `s_cloneSnapshot[entry.cloneGuid] = real`, set `clone = real`, log a `[DoorSkin] real-clone built for <d3Type>` line. Idempotent (after the first fix the snapshot holds the real clone; subsequent doors resolve it directly).
- No new `sharedMaterials` array write (the real clone is assigned via the existing `renderer.sharedMaterial = clone` and `TrySkinGlowRenderer`); no `sharedMaterials[` index write. The verifier §5 guards still pass.

## Probe side-effect fix (`GameMod/DoorProbe2.cs`, `LogDoorInstances`)

Before reading `renderer.materials`, check `shared` for any null slot; if any slot is null, SKIP the `.materials` read and log inst as skipped (do NOT read `.materials`). This makes the probe truly read-only. The header comment's false "read-only / rendering is unchanged" claim is corrected.

## Verifier + harness updates (disclosed)

- `tools/verify_door_skin_hook.py`: `STAGING_DIR` → `door-skin-pink-fix-4`; `LIVE_DLL_MD5`/`LIVE_DLL_SHA256` → `1f330ed4` (MD5 `1f330ed3d74958231bfdfc397d292ba4`, SHA-256 `843c2dbf908a176c31442b6667d4ba9fbf7a2d5f6e9b0a662ad91109215e93ea` — live moved 15019fd4 → 1f330ed4 by the probe-2 deploy Nov 30 ~20:01; .sp still `e2c98714`); added `docs/reports/door-skin-pink-white-2026-11-30.md` to `ALLOWED_DIFF`; added §5 source-shape guards for the real-clone fix (helpers present, `new Material(stock)` + `_EmissionColor` black reset, snapshot replaced) and the probe null-slot guard.
- `tools/verify_door_skin_hook_harness.cs`: 8 new checks for `IsFallbackCloneDesc` (Diffuse+green → true; Diffuse+white → false; Standard+green → false; Standard+white → false; null/empty shader → false; half-green → false). Harness now 128 checks (was 120). The harness calls methods by name via reflection, so adding new methods did not break it.

## Build + verification (staged only)

- MSBuild: standalone Restore then Rebuild — only CS0162/CS0414 warnings (pre-existing, acceptable). No new warnings or errors.
- **Built DLL: MD5 `b5d97b4ae9b2df0073bdbb3234e94955`, SHA-256 `9d00e336a7d9240e9a610585ffca0872cb92f424dcaa46fbf94a3b08b56447a8`, 1,993,216 B.**
- **Verifier `tools/verify_door_skin_hook.py`: 30/30 PASS** (was 26/26; +4 new §5 guards). §2 git/scope 6/6, §3 staging/live-untouched 6/6 (built == staged DLL `b5d97b4a`, live DLL untouched `1f330ed4`, live `.sp` untouched `e2c98714` at both locations, live zip in-zip `.sp` == live `.sp` at both), §4 harness 2/2, §5 guards 12/12, §6 sign regression 1/1.
- **Harness: 128/128 PASS** on BOTH built and staged DLLs with byte-identical output (the 8 new `IsFallbackCloneDesc` checks all pass).
- **Sign regression: 62/62 PASS** on the NEW staged DLL (CustomMaterialCloneFix intact).
- **Staged DLL:** `C:\Users\admin\staging\door-skin-pink-fix-4\GameMod.dll` (MD5 `b5d97b4ae9b2df0073bdbb3234e94955`, SHA-256 `9d00e336a7d9240e9a610585ffca0872cb92f424dcaa46fbf94a3b08b56447a8`, 1,993,216 B). NOT deployed to live.
- **Commit:** OLMod branch `door-skin-hook`, LOCAL ONLY (never pushed). See `git log` in the worktree for the commit hash.

## What NOT to repeat as the cause

- The old "trans-panels are skipped" explanation — DISPROVEN by flight 3 (skinned=69, skipped_glow=0) + the probe (the clone IS on the panels).
- The old "stale instance" explanation — DISPROVEN by the probe-2 re-flight (inst == shared == clone for every trans-panel; no stock instance anywhere).
- The pink's root mechanism is still unexplained on disk (the green Diffuse clone should render dark greenish metal, not magenta). The real-clone fix replaces the fallback with a real Standard-shader copy; if the Covert 1 doors STILL render pink/magenta with the real clone, the pink has a different cause (a non-door renderer, or a shader/mesh issue with the stock material itself) — a separate investigation, not a re-blame of the assignment.

## Flight check (after Bob deploys the staged DLL)

- Covert 1 doors: fully textured dark D_1top metal, no pink, no white. (The FACTORY1 white panels should also be gone — the probe no longer instantiates the null slot — but the FACTORY1 doors were never pink; their middle slot is null by design and renders as the stock null.)
- Log MUST read `[DoorSkin] matched=9 skinned=69 skipped_glow=0` + a `[DoorSkin] real-clone built for PTMC Covert 1` line. 0 NREs.
- **Covert 1 door screenshot + stay past 30 s** so the 30 s probe dump runs (the last two flights had NO 30 s dump) — the 30 s dump is what settles whether the real clone holds at render time.
- Sign still PASS (`[CustomMatClone] cloned=56`).

## Action Split Footer

- **You:** Nothing to do until Bob deploys the staged DLL. When he says it's live, fly to a Covert 1 door, look at the side panels, screenshot it, and stay past 30 s so the 30 s probe dump runs.
- **Coding agent:** (No further coder work — the fix is built, verified, and staged. The next step is Bob's deploy + Jason's flight.)
- **Muse:** I will deploy the staged DLL (`b5d97b4a`) to live when Jason says go, verify it at both game locations, then hand Jason the flight list above and fetch the log myself after the flight.
