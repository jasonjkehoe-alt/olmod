# Door-skin pink investigation — the trans-panel (Nov 30, 2026)

**Date:** 2026-11-30
**Status:** INVESTIGATED, FIX BUILT + VERIFIED, STAGED ONLY — NOT DEPLOYED.
**Staged DLL:** MD5 `59217bd469fe70b8740b9d851f7279fa`, SHA-256 `252fa8a38e987f27b47135a8ae0680155a382a23546cc7ffe73fdcc2f8ad4eb7`, 1,985,536 B, at `C:\Users\admin\staging\door-skin-pink-fix\GameMod.dll`.
**Live untouched:** DLL `df099484`, .sp `e2c98714` (both), zip `8dda2d1b` (both).

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-11-30_door-flight-2.txt` (14,113 lines), line 11970: `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=55 skipped_automap=9 skipped_null=0 skipped_glow=14 skipped_other=0 types=[PTMC Covert 1, PTMC Covert D]`. Live .sp `e2c98714`, live DLL `df099484`. UnityPy on `resources.assets` (door prefabs, materials, textures, shaders). Video frames `f_012` / `f_018` (magenta pixel-sampled (255,14,254)). All hashes are MD5 unless stated.
- **Trigger anchor:** Jason's flight Nov 30 ~18:51: "trap doors look great. doors are the same. some texture and some pink" / "other door is the same with some pink and some textured." The trapdoor/secrets fix is CONFIRMED SOLVED by this flight (both leaves shinygrid) — this job is ONLY about the regular door skin.
- **Control check:** the FACTORY1 (Covert D) doors render TEXTURED in flight (the Covert D clone works). The 49 skinned ALIEN2 renderers are ALSO textured — in frames `f_012`/`f_018` the door's top/bottom leaves and frame are dark metal (the D_1top clone), while ONLY the side panels are magenta. The Covert 1 clone works; the pink is confined to one renderer type.
- **Proven vs. Open:** §5 below. Headline: the matching is proven fixed (matched=9), skinned=55 is CORRECT (the harness expectation of 69 was a modeling error, not a runtime bug), and the pink is proven to be on the 14 ALIEN2 trans_panel renderers — which the hook skips because their slot-0 material is glow. The fix (re-skin the trans_panels) is built, verified 26/26 + harness 120/120 + sign regression 62/62, and staged. The in-game pink-clearing stays flight-only (Bob deploys first). The exact shader mechanism for WHY the trans_panel renders magenta (glow custom shader vs. stock slot) is NOT fully proven on disk — but the fix eliminates the pink regardless of which slot causes it, by replacing all of the trans_panel's materials with the clone.

---

## 1. The 55-vs-69 reconciliation — the harness expectation was wrong, not the runtime

The harness expected 69 skinned = 6 factory1 (3 per FACTORY1 door) + 63 alien2 (9 per ALIEN2 door), with 9 automap + 2 null + 14 glow skipped. The runtime shows 55 skinned = 6 factory1 + 49 alien2 (7 per ALIEN2 door), with 9 automap + 0 null + 14 glow.

UnityPy on the REAL prefabs in `resources.assets` proves the runtime is right and the harness mock was wrong. The mock flattened multi-material renderers into separate single-material fakes; the hook's `DecideRenderer` only looks at `sharedMaterial` (slot 0).

### ALIEN2 prefab (`entity_door_alien2`) — 10 MeshRenderers

| GO | Materials (slots) | Slot 0 | Hook decision |
|---|---|---|---|
| `_automap` | `automap_solid_door` | automap | SkipAutomap |
| `alien_door_4x6_Bot001` | `alien_door_02` | alien_door_02 | Skin |
| `new004` | `alien_door_02` | alien_door_02 | Skin |
| `alien_door_4x6_frame001` | `alien_door_02` | alien_door_02 | Skin |
| `alien_door_4x6_L_side001` | `alien_door_02` | alien_door_02 | Skin |
| `alien_door_4x6_R_side001` | `alien_door_02` | alien_door_02 | Skin |
| `alien_door_4x6_Top001` | `alien_door_02` | alien_door_02 | Skin |
| `new007` | `alien_door_02` | alien_door_02 | Skin |
| `alien_door_4x6_trans_panel_R001` | `alien_door_01_glow`, `alien_door_02` | **glow** | **SkipGlow** |
| `alien_door_4x6_trans_panel_R002` | `alien_door_01_glow`, `alien_door_02` | **glow** | **SkipGlow** |

Per ALIEN2 door: **7 skinned + 2 glow + 1 automap = 10 renderers.** The harness counted 9 skinnable because it counted 9 `alien_door_02` material SLOTS — but 2 of those are slot-1 on the trans_panels, whose slot-0 is glow, so `DecideRenderer` returns SkipGlow for the whole renderer. 7 × 7 = 49 skinned (runtime) vs. the mock's 63. **The 14-renderer gap is exactly the 2 trans_panels per door × 7 doors.** It is a wrong harness expectation (option (c) in the task), NOT renderers the hook fails to reach and NOT a guard the summary doesn't count.

### FACTORY1 prefab (`entity_door_factory1`) — 4 MeshRenderers

| GO | Materials (slots) | Slot 0 | Hook decision |
|---|---|---|---|
| `_frame` | `metalbeam_01` | metalbeam_01 | Skin |
| `rust_door1_sliding2` | `metalbeam_01a`, `<null>`, `stripewarning_01` | metalbeam_01a | Skin |
| `rust_door1_sliding1` | `metalbeam_01a`, `<null>`, `stripewarning_01` | metalbeam_01a | Skin |
| `_automap` | `automap_solid_door` | automap | SkipAutomap |

Per FACTORY1 door: **3 skinned + 1 automap = 4 renderers.** The `<null>` is slot 1, never `sharedMaterial`, so it is never counted as a null skip.

### Runtime totals (flight 2) — exact match to the prefab

| Count | Runtime | Prefab-derived | Match |
|---|---|---|---|
| skinned | 55 | 7×7 + 2×3 = 49 + 6 | YES |
| skipped_automap | 9 | 7×1 + 2×1 | YES |
| skipped_null | 0 | 0 (null is slot 1 only) | YES |
| skipped_glow | 14 | 7×2 + 2×0 | YES |
| skipped_other | 0 | 0 | YES |

**The runtime counts are exactly correct for the real prefabs. There is no missing-renderer bug.** The old harness mock is corrected in this job (it now models the real multi-material renderers; see §4).

## 2. Why skipped_null=0, not 2

The flight-1 `skipped_null=2` came from the OLD harness mock / old DLL era, not from the current runtime. In the real FACTORY1 prefab the null is slot 1 of each sliding door (`[metalbeam_01a, null, stripewarning_01]`). The hook checks `renderer.sharedMaterial` — slot 0, which is `metalbeam_01a` (not null) — so the renderer is Skinned, and the slot-1 null is never examined and never counted. **skipped_null=0 is correct for the current .sp/DLL.** The old mock modeled the sliding door's 3 slots as 3 separate single-material fake renderers (including a phantom `panel_null`), which is why it expected 2. The mock is fixed in this job.

## 3. Whether the Covert 1 clone renders — YES, it does

The Covert 1 clone (base `alien_door_02` + texture `D_1top`) IS assigned and DOES render:
- The 49 skinned ALIEN2 renderers hold the clone (the hook assigns `sharedMaterial = clone`; `missing_clone=0` in the log).
- In frames `f_012`/`f_018` the door's top/bottom leaves and frame are dark metal — the D_1top texture, not magenta. The FACTORY1 doors (Covert D clone, base `metalbeam_01` + `covertd`) are also textured, so the clone mechanism works for both types.
- Both base materials use the SAME shader (UnityPy: `metalbeam_01` and `alien_door_02` both point at shader PPtr FileID=2, PathID=332, keywords `_EMISSION _METALLICGLOSSMAP _NORMALMAP`, identical floats). The shader is not the difference.
- The stock `alien_door_02` basecolor texture is dark gray (avg RGB (83,76,88), 2048×2048), NOT magenta — so the pink is not a magenta texture. The `alien_door_02_emissive` map is essentially black (avg (1,1,1)), so the stock `_EmissionColor` (15.0, 3.84, 0.53) contributes ~nothing. Emission is not the pink.
- `alien_door_02` and `metalbeam_01` are NOT in `GameManager.m_overbrighten_materials` or `SecurityManager.m_security_materials` (the flight-2 `[CustomMatClone]` protected lists name only the 3 sign overbrighten + 3 sign security materials), so the Frame-1 pointer-swap sweep does not target the door materials.

**The clone is fine. The pink is not a clone-rendering failure.**

## 4. Which doors/renderers are pink — the 14 trans_panels, and only those

Frames `f_012` (396 magenta samples) and `f_018` (317) show the ALIEN2 door head-on: the top/bottom leaves and frame are dark metal (textured), while the LEFT and RIGHT side panels are solid bright magenta (255,14,254) — the Unity error-shader magenta. The magenta is confined to the side panels.

The only renderers present ONLY on the left/right sides — and nowhere else on the door — are the two trans_panels (`alien_door_4x6_trans_panel_R001` under `L_side001`, `R002` under `R_side001`). Every other ALIEN2 renderer is either skinned (the 7 leaves/frame, textured) or the `_automap` (not visible in 3D). The trans_panels are the only renderers that (a) are large and visible on the sides, (b) are skipped by the hook, and (c) keep stock materials.

In flight 1 the WHOLE stock ALIEN2 door was solid magenta (the doors were unmatched, so every renderer kept stock `alien_door_02`). In flight 2 the skinned renderers are textured and ONLY the trans_panels remain pink. **The pink is exactly the 14 trans_panel renderers (2 per ALIEN2 door), which the hook skips because their slot-0 material is `alien_door_01_glow`.** The trans_panel keeps stock `[glow, alien_door_02]`; the glow uses a custom shader (`overload/lancer_fins2`, PathID 3976, fallback Diffuse) and the stock slot-1 `alien_door_02` is the same material that rendered magenta across the whole stock door in flight 1.

**NOT proven on disk:** which of the trans_panel's two slots actually produces the magenta (the glow slot's custom shader, or the stock `alien_door_02` slot). Both are plausible and the frame geometry cannot separate them. The fix below eliminates the pink regardless of which slot causes it, by replacing ALL of the trans_panel's materials with the clone. If a future probe needs the slot-level answer, the next flight's log (with the fix deployed) will show whether any pink remains — if the panels are textured, the fix is confirmed; if any pink remains, it is not from the trans_panel.

## 5. The fix — re-skin the trans_panels (staged only)

**Change (`GameMod/DoorSkinFix.cs`, OLMod worktree `D:\door-skin-hook-olmod-wt\`, branch `door-skin-hook`):**
- New pure helper `ShouldSkinGlowRenderer(string[] materialNames, List<string> stockMaterials)`: true iff slot 0 is `alien_door_01_glow` AND a later slot holds a stock material. A pure-glow renderer (glow only, no stock slot) still returns false and stays skipped.
- In `ApplySkinToDoor`, the `SkipGlow` case now calls `TrySkinGlowRenderer`: if the renderer has a stock slot, it builds a replacement `sharedMaterials` array with every non-null slot set to the clone and assigns it, counting the renderer as skinned. **Null slots are preserved as null** — the factory1 null slot is never written into (that is why the array write is confined to this helper and only fires for a glow renderer with a stock slot).
- The glow window effect on the trans_panel is sacrificed (the panel becomes textured D_1top metal like the rest of the door). That is the right tradeoff: the glow currently renders as error-magenta, so replacing it with the working texture is strictly better.

**Why this is safe:** the array write only fires for a glow renderer with a stock slot (the 14 trans_panels). FACTORY1 renderers are never glow renderers, so they never take this path, and their slot-1 null is preserved (verified by the harness). `CustomMaterialCloneFix.cs`, `TextureMotionManager.cs`, `ScreenProbe.cs`, `BlackSteamDouble.cs` are byte-unchanged.

**Expected log line after deploy:**
`[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert D, PTMC Covert 1]`
(skinned 55→69 as the 14 trans_panels join; skipped_glow 14→0; everything else unchanged.)

**Harness/mock corrections (deliberate, disclosed — the mock modeled the prefabs wrong):** `tools/verify_door_skin_hook_harness.cs` now models the REAL prefabs — FACTORY1 sliding doors as multi-material `[metalbeam_01a, null, stripewarning_01]`, ALIEN2 trans_panels as multi-material `[glow, alien_door_02]` — and `FakeRenderer` gained a `sharedMaterials` array. Expected counts corrected to skinned=69, automap=9, null=0, glow=0, other=0. The `FormatSummaryLine` exact-match test now uses the new expected line. 7 new `ShouldSkinGlowRenderer` unit tests added.

**Verifier updates (deliberate, disclosed):** `tools/verify_door_skin_hook.py` live constants updated to the current live state (DLL `df099484`, SHA-256 `1c7870ef…`, .sp `e2c98714`) — verified on disk by certutil before this job ran; staging dir moved to `C:\Users\admin\staging\door-skin-pink-fix\`; `ALLOWED_DIFF` gained this report; the §5 source-shape guard now allows exactly ONE `sharedMaterials` array write, confined to `TrySkinGlowRenderer`, with null preservation (previously it forbade any array write — that guard's intent is null-slot safety, which the fix preserves).

## 6. Verification — all pass

Verifier `tools/verify_door_skin_hook.py`: **26/26 PASS, 0 failed.**
- §1 Build: MSBuild Restore rc=0, Rebuild rc=0, 0 errors, warnings only CS0162/CS0414.
- §2 Git & Source Scope: branch `door-skin-hook`, baseline `3147715` is an ancestor, NO upstream (LOCAL ONLY), changed files within allowed scope, `CustomMaterialCloneFix.cs` / `TextureMotionManager.cs` / `ScreenProbe.cs` / `BlackSteamDouble.cs` byte-unchanged.
- §3 Staging & Live-Untouched: built == staged DLL (MD5 `59217bd4…`, SHA-256 `252fa8a3…`, 1,985,536 B), distinct from live. Live DLL `df099484` untouched, live .sp `e2c98714` untouched at BOTH locations, live zip in-zip .sp `e2c98714` at BOTH.
- §4 C# harness: **120/120 PASS, 0 fail** on BOTH built and staged DLLs (byte-identical output; was 113/113 — 7 new `ShouldSkinGlowRenderer` tests). Mock confirms: all 9 doors matched; skinned == 69 (6 factory1 + 63 alien2, incl. 14 trans-panels); _automap skipped on all 9; no null sharedMaterial; no glow renderer left skipped; factory1 slot-1 null preserved (never array-written); all 14 trans-panels array-assigned with every slot holding the Covert 1 clone; every skinned renderer holds exactly its type clone.
- §5 Sample Sidecar + Guards: GUIDs match, sample sidecar written, per-renderer assignment present, the ONLY array write is inside `TrySkinGlowRenderer` and preserves nulls, no index write, guards present.
- §6 Sign regression: **62/62 PASS** on the new staged DLL (`CustomMaterialCloneFix` intact).

## 7. Staging (do NOT deploy)

`C:\Users\admin\staging\door-skin-pink-fix\`:
- `GameMod.dll` — MD5 `59217bd469fe70b8740b9d851f7279fa`, SHA-256 `252fa8a38e987f27b47135a8ae0680155a382a23546cc7ffe73fdcc2f8ad4eb7`, 1,985,536 B.
- `d3_sp_level01-doorskin.txt` — sample sidecar (same content as live `8a1149e1`).
- `build-restore.log`, `build.log`, `harness-output.log`, `sign_regression_harness.exe`.

**Live untouched** (verified at the end): DLL `df099484`, .sp `e2c98714` at BOTH locations, zip `8dda2d1b` at BOTH locations.

Git: changes are committed on OLMod branch `door-skin-hook` (worktree `D:\door-skin-hook-olmod-wt\`), LOCAL ONLY — never pushed (OLMod pushes are banned). Commit hash recorded in the worktree log.

### Proven (this job)

- The runtime `[DoorSkin]` counts (55/9/0/14/0) exactly match the real door prefabs; skinned=55 was correct and the harness expectation of 69 was a modeling error (it flattened multi-material renderers).
- skipped_null=0 is correct (the factory1 null is slot 1, never sharedMaterial).
- The Covert 1 clone renders (the 49 skinned ALIEN2 renderers are textured; both base materials share one shader; the basecolor texture is dark gray, not magenta; the emissive map is black; the door materials are not in the overbrighten/security arrays).
- The pink is on the 14 trans_panel renderers only (geometry + frames f_012/f_018 + flight-1 whole-door magenta vs. flight-2 textured leaves).
- The trans-panel fix is built, verified (26/26 + 120/120 + 62/62), and staged; live is untouched.

### Open (flight settles this — not this job)

- Visual confirmation that the 14 trans_panels are now textured (D_1top) with no pink on any Covert 1 door; log must show `skinned=69 skipped_glow=0`.
- The slot-level cause of the trans-panel magenta (glow custom shader vs. stock `alien_door_02` slot) is not proven on disk; the fix removes the pink either way. If any pink remains after this deploy, it is not from the trans_panel and needs a new probe.

---

## Action Split Footer

- **You (Jason):** no action needed for this job — the fix is staged, not live. When Bob verifies it on disk and deploys, fly to any Covert 1 door and look at the side panels: they should show the dark D_1top metal texture like the rest of the door, no pink. The log should read `skinned=69 skipped_glow=0`.
- **Coding agent:** (this job complete — nothing further to build on this track. The trans-panel fix is in `DoorSkinFix.cs`; the harness now models the real multi-material prefabs.)
- **Muse:** verify the staged DLL (`59217bd4`) + this report on disk (verifier 26/26, harness 120/120, sign regression 62/62, live untouched), then deploy the DLL to the live path (DLL only — .sp `e2c98714`, sidecar `8a1149e1`, zip `8dda2d1b`, poc, _EN.txt, music unchanged) with the rollback `df099484` backed up first. Remember: the old harness mock was wrong about multi-material renderers (it flattened them) — any future renderer-count expectation must come from the real prefab via UnityPy, not from the mock. Standing lesson: **a branch that is never merged is a branch that never shipped** — the door-skin-hook branch is still local-only; the converter-side merges landed in the trunk (`f99eec1`) but the branch named `main` is still 83 behind.

---

*Staging artifacts: `C:\Users\admin\staging\door-skin-pink-fix\` — `GameMod.dll` (`59217bd4`), sample sidecar, build/harness logs. Committed in the OLMod worktree (branch `door-skin-hook`, LOCAL ONLY, never pushed). Live: DLL `df099484`, .sp `e2c98714`, zip `8dda2d1b`, sidecar `8a1149e1`.*
