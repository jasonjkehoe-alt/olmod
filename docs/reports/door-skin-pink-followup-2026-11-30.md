# Door-skin pink follow-up — the trans-panel fix RAN but the pink persists (Nov 30, 2026)

**Date:** 2026-11-30
**Status:** INVESTIGATED ON DISK, CAUSE NOT YET PROVEN, PROBE BUILT + VERIFIED, STAGED ONLY — NOT DEPLOYED.
**Staged DLL (probe):** MD5 `15019fd6013158040ca9b093de172823`, SHA-256 `b933d8a3c67e7c4dcc316d9b41fe33e5c8540fbb8f81bc7ccaf6542872442524`, 1,988,096 B, at `C:\Users\admin\staging\door-skin-pink-fix-2\GameMod.dll`.
**Live untouched:** DLL `59217bd4`, .sp `e2c98714` (both), zip `8dda2d1b` (both).

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-11-30_door-flight-3.txt` (14,044 lines), line 11941: `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert 1, PTMC Covert D]`. Line 11940: `[CustomMatClone] cloned=56` (sign still PASS). 0 NREs. Live DLL `59217bd4`, live .sp `e2c98714`, zip `8dda2d1b`, sidecar `8a1149e1` — all verified on disk by certutil. UnityPy on `resources.assets` (door prefabs, meshes, materials, shaders). Decompile `~/workspace/pathfinding/Assembly-CSharp.decompiled.cs`. All hashes are MD5 unless stated.
- **Trigger anchor:** Jason's flight Nov 30 ~19:21, after the trans-panel fix DLL (`59217bd4`) deployed ~19:08: "doors still the same. pink panels. I restarted twice to be sure." The trapdoors are SOLVED (flight-confirmed Nov 30 ~18:51) — this job is ONLY about the regular door skin.
- **Control check:** the FACTORY1 (Covert D) doors render TEXTURED in flight (the Covert D clone works, single-material `sharedMaterial` write). The 49 skinned ALIEN2 leaf/frame renderers are ALSO textured (dark D_1top metal in frames `f_012`/`f_018`). The Covert 1 clone works on single-material renderers. The pink is confined to the door side panels.
- **Proven vs. Open:** §6 below. Headline: the trans-panel fix RAN (skinned 55→69, skipped_glow 14→0) but the pink persists, so the previous job's conclusion — "the pink is on the 14 trans_panels because the hook skips them; re-skin them and the pink goes away" — is WRONG or incomplete and is NOT repeated here as the cause. The disk investigation ruled out the submesh-count mismatch, the DoorBase/Animator overwriter, the PropBase glow-dupe overwriter, the overbrighten sweep, and the _automap renderer. What it could NOT prove on disk is whether the trans-panel `sharedMaterials` array assignment actually sticks at render time, or whether the pink is on a different renderer. The probe below settles that in one flight.

---

## 1. The fix RAN — the log proves it, and the pink is still there

Flight 3 (Nov 30 ~19:21, DLL `59217bd4`, .sp `e2c98714`, Jason restarted twice so the new DLL definitely loaded):

`[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert 1, PTMC Covert D]`

This is EXACTLY the expected line from the trans-panel fix. Skinned went 55→69 (the 14 trans_panels ARE now assigned the clone, per the code), skipped_glow went 14→0. The sign is still PASS (`[CustomMatClone] cloned=56`). 0 NREs.

Jason: "doors still the same. pink panels."

So assigning the clone to the trans_panels did NOT clear the pink. The previous investigation's conclusion is disproven by this flight. Do NOT re-state it as the cause.

**Critical caveat the previous job did not state:** the `[DoorSkin]` summary line only proves the assignment CODE ran (`TrySkinGlowRenderer` returned true and incremented `renderersSkinned`). It does NOT prove the renderer's materials still hold the clone at render time. The counter is incremented right after `renderer.sharedMaterials = replacement`, with no read-back. If the assignment is reverted after `PostLoadCleanup`, or never takes effect, the log still reads skinned=69.

## 2. WHERE the pink is now — NOT determinable from the available evidence

**There is NO fresh visual evidence from flight 3.** The only frames in `~/workspace/flight-video/door-flight-frames/` are `f_001`–`f_018` from flight 1 (Nov 30 ~16:55), and the only video is the Nov 28 D3-to-Overload recording. No frame or video from flight 3 (Nov 30 ~19:21) exists in the workspace. The previous investigation's "pink is on the trans_panels" claim rests on flight-1 frames — from BEFORE the trans-panel fix — and must NOT be re-used to claim where the pink is now.

What is known about the pink's location:
- Jason (flight 3): "pink panels" — the same description as flights 1–2. The panels are on the door sides.
- In flight 2, the leaves/frame were textured (clone) and only the side panels were pink. The side panels are the only place the pink was ever seen.
- The candidates on the ALIEN2 door sides are: the 2 trans_panels (`alien_door_4x6_trans_panel_R001` under `L_side001`, `R002` under `R_side001`) and the 2 side frames (`L_side001`, `R_side001` themselves).

The probe (§5) is what pins the location down: it logs every door renderer's CURRENT materials at load and at 30 s, so the pink renderer is identified by which one does NOT hold the clone at render time.

## 3. Ruled OUT on disk — the submesh count, the overwriters, the _automap

### 3a. Submesh-count mismatch — DISPROVEN
Hypothesis: the trans_panel Mesh has MORE submeshes than the material array length, so extra submeshes render with the error shader. UnityPy dump (`dump_door_meshes.py`, run by Bob on the live poc): the trans_panel Mesh has EXACTLY 2 submeshes and the renderer has EXACTLY 2 materials. Every ALIEN2 renderer matches (1-mat renderers have 1 submesh; trans_panels 2 and 2). FACTORY1 also matches (sliding doors 3 and 3). The material array length matches the submesh count everywhere. This is not the cause.

### 3b. DoorBase / DoorAlienController / Animator overwriting materials — NOT FOUND
- `DoorBase` (decompile L30465): `Awake()` only sets `c_go`. No `Start()`, no material handling. It holds `m_renderer_list` / `m_light_list` but never assigns materials.
- `DoorAlienController` (L45192, the ALIEN2 door's controller): `Start()` only finds the `DoorAnimating` component; `MaybeChangeStatus()` only calls `OpenDoor` / `ForceClose`. No material handling.
- `SetDoorRenderers` / `ActivateDoor` (L103429): only toggles `renderer.enabled` (chunking/activation). Never assigns materials.
- The Animator animates transforms (the 4-way split), not materials.

### 3c. PropBase glow-dupe overwriter — NOT APPLICABLE TO DOORS
The `DuplicateGlowMaterials()` systems (decompile L29146, L29541, L31450, etc.) that replace glow materials with dupes live in `PropBase`-derived classes (`AlienPower`, `AlienWarp`, `PropAlienStasis`, `PropCryotube`, `PropEmLight`) — PROPS, not doors. Doors are `DoorBase`, not `PropBase`. They do not touch doors.

### 3d. Overbrighten / security sweep — NOT THE DOORS
`GameManager.InitializeOverbrightenMaterials()` (Frame 1 of PLAYING) only swaps renderers whose material pointer-equals a stock material in `m_overbrighten_materials[]` / `SecurityManager.m_security_materials[]`. The flight-3 `[CustomMatClone]` protected lists name only the 3 sign overbrighten + 3 sign security materials; `alien_door_02` and `metalbeam_01` are in NEITHER array. The sweep does not target the door materials. (And it runs AFTER the DoorSkin hook anyway, so it would see the clone, not stock.)

### 3e. PrepareForDamage material cloning — NOT DOORS
The `PrepareForDamage()` material-clone-and-assign-by-name system (decompile L29838–29879) lives in a class with `m_hp` / `m_alive` / `m_dying` (a Destroyable/Robot), not in `DoorBase`. It does not touch doors.

### 3f. _automap renderer — INACTIVE, NOT THE PINK
UnityPy dump (`dump_automap.py`): the ALIEN2 `_automap` GO is `active: False`, on layer 14. It is NOT rendered in the 3D view. Its material (`automap_solid_door`, PPtr FileID=2 PathID=27) does NOT resolve in `resources.assets` — but since the GO is inactive, that does not matter for the 3D view. _automap is NOT the pink source. (This also confirms the hook is right to skip it.)

## 4. Why stock alien_door_02 renders magenta — STILL NOT PROVEN

This is the root of the pink, and it is still unexplained on disk. The stock material looks fine on paper:
- `_MainTex` = `alien_door_02_basecolor` (resolves; dark gray, avg RGB (83,76,88), 2048×2048).
- `_EmissionMap` = `alien_door_02_emissive` (resolves; essentially black, avg (1,1,1)), so `_EmissionColor` (15.0, 3.84, 0.53) × black ≈ 0. Emission is not the pink.
- `_BumpMap` / `_MetallicGlossMap` resolve. `_Color` (1,1,1,1).
- Shader: same PPtr as `metalbeam_01` (FileID=2, PathID=332, keywords `_EMISSION _METALLICGLOSSMAP _NORMALMAP`) — and `metalbeam_01` renders fine. So the shader resolves.
- NOT in the overbrighten/security arrays.

A dark-gray texture + black emissive + a valid shader should render dark gray, NOT error-magenta (255,14,254). Yet in flight 1 the whole stock ALIEN2 door was solid magenta. Something about the stock `alien_door_02` material — or about how the ALIEN2 door's renderers use it — makes it render with the error shader at runtime, and the disk data does not say what.

The clone (`new Material(alien_door_02)` + `_MainTex` = `D_1top`) renders fine on the 7 single-material leaves, so the shader itself works when the material is a clone. The difference between the clone (works) and stock (magenta) is therefore NOT the shader PPtr alone — it is something in the material instance or in how the renderer holds it. The probe (§5) distinguishes the two live cases: if the trans_panel holds the clone at 30 s and is still pink, the clone renders pink specifically on a multi-material renderer; if it holds stock at 30 s, the assignment was reverted.

## 5. The probe — built, verified, staged (NOT deployed)

**What it is:** `GameMod/DoorProbe.cs` (new file) + a 3-line call in `DoorSkinFix.cs`'s Postfix. Read-only diagnostic, mirroring `ScreenProbe.cs`'s pattern (including the 30 s resampler timer host).

**What it logs** (prefix `[DoorProbe]`, one line per MeshRenderer):
- At level load, right after the DoorSkin Postfix (so AFTER the clone assignment): every door renderer's GO name + per-slot material name + `_MainTex` name.
- At 30 s (via a `DoorProbeResampler` MonoBehaviour, same pattern as `PixelProbeResampler`): the same per-renderer dump again.

The clone and the stock material share a NAME (`clone.name = orig.name`), so the `_MainTex` name is what distinguishes them: clone Covert 1 → `D_1top`, clone Covert D → `covertd`, stock `alien_door_02` → `alien_door_02_basecolor`, glow → (no `_MainTex`; `mainTexture` null).

**How to read the verdict (for the report, not the code):**
- Trans-panel slots show `tex=D_1top` at BOTH load and 30 s: the assignment stuck and the clone itself renders pink on the trans_panel (a shader/mesh issue with the clone on a multi-material renderer) — look at the shader path.
- Trans-panel slots show `tex=D_1top` at load but a stock texture (`alien_door_02_basecolor` / `Smoke01`) at 30 s: something overwrote the assignment after load — find the overwriter.
- Trans-panel slots show stock textures at load too: the array assignment never took effect — `TrySkinGlowRenderer` itself is the problem.
- The pink is on a renderer this probe shows holding stock materials (not the trans_panel): the previous attribution was wrong — name that renderer.

**Read-only, by construction:** reads `renderer.sharedMaterials` only (never `r.materials`, which would instantiate a copy), never assigns a material/texture/shader, never calls `SetTexture` / `SetColor` / `EnableKeyword`, never creates or destroys anything except the resampler host. Fail-open throughout: any failure is logged and the level loads unchanged. Logs once at load and once at 30 s.

**Verification — all pass:** verifier `tools/verify_door_skin_hook.py` **26/26 PASS** (MSBuild Restore+Rebuild rc=0, only CS0162/CS0414; branch `door-skin-hook`, baseline `3147715` ancestor, NO upstream; `CustomMaterialCloneFix`/`TextureMotionManager`/`ScreenProbe`/`BlackSteamDouble` byte-unchanged; live untouched). C# harness **120/120 PASS** on both built and staged DLLs. Sign-clone regression **62/62 PASS** on the new staged DLL. The verifier's live constants were updated to current live (DLL `59217bd4`, .sp `e2c98714`) as a disclosed update, and its staging dir moved to `door-skin-pink-fix-2`; `ALLOWED_DIFF` gained `GameMod/DoorProbe.cs` + this report. (One fix during verification: the `.csproj` edit initially wrote LF line endings; git flagged it, and the file was re-normalized to CRLF before the passing run.)

**Staged DLL:** `C:\Users\admin\staging\door-skin-pink-fix-2\GameMod.dll` — MD5 `15019fd6013158040ca9b093de172823`, SHA-256 `b933d8a3c67e7c4dcc316d9b41fe33e5c8540fbb8f81bc7ccaf6542872442524`, 1,988,096 B. Committed on OLMod branch `door-skin-hook` (LOCAL ONLY, never pushed — OLMod pushes are banned).

**Live untouched** (verified at the end): DLL `59217bd4`, .sp `e2c98714` at BOTH locations, zip `8dda2d1b` at BOTH locations.

## 6. Proven vs. Open

### Proven (this job)
- The trans-panel fix RAN in flight 3 (skinned=69, skipped_glow=0, sign PASS, 0 NREs) and the pink persists — the previous "trans-panels are skipped" conclusion is disproven as the cause. The `[DoorSkin]` line proves the assignment code ran, NOT that the materials stuck.
- There is NO fresh visual evidence from flight 3 (no frame/video); the pink's current location cannot be stated from flight-1 frames.
- The trans-panel Mesh has exactly 2 submeshes for 2 materials — the submesh-count mismatch is disproven.
- No in-game system found on disk overwrites door materials after `PostLoadCleanup` (DoorBase, DoorAlienController, ActivateDoor/SetDoorRenderers, PropBase glow-dupes, overbrighten sweep, PrepareForDamage — all ruled out or inapplicable).
- _automap is inactive (layer 14) and is NOT the pink source.
- Stock `alien_door_02` renders magenta in flight 1 despite a dark-gray basecolor, black emissive map, valid shared shader, and no overbrighten/security membership — the root magenta mechanism is still unexplained on disk.
- The DoorProbe (load + 30 s per-renderer material dump) is built, verified (26/26 + 120/120 + 62/62), and staged; live is untouched.

### Open (flight with the probe settles this — not this job)
- Whether the trans_panel holds the clone (`tex=D_1top`) or stock at load and at 30 s — the probe's two dumps decide between "assignment reverted" and "clone renders pink on a multi-material renderer."
- WHERE the pink is now (which renderer), if it is not the trans_panel.
- WHY stock `alien_door_02` renders magenta at all (shader/texture/reference mechanism).

---

## Action Split Footer

- **You (Jason):** no action needed for this job — the probe is staged, not live. When Bob verifies it on disk and deploys it, fly to any Covert 1 door, look at the pink panels, and stay in the level past 30 s. The log will carry `[DoorProbe] when=load` and `[DoorProbe] when=30s` lines for every door renderer — that is what settles whether the clone is still held at render time. If you can, grab a screenshot or short clip of the pink door in this flight — there is no frame from flight 3, and the pink's current location is the one thing the log alone cannot pin down.
- **Coding agent:** (this job complete — the probe is built and staged. The next step is reading the probe output after Bob deploys and Jason flies, not another blind fix.)
- **Muse:** verify the staged probe DLL (`15019fd4`) + this report on disk (verifier 26/26, harness 120/120, sign regression 62/62, live untouched), then deploy the DLL to the live path (DLL only — .sp `e2c98714`, sidecar `8a1149e1`, zip `8dda2d1b`, poc, _EN.txt, music unchanged) with the rollback `59217bd4` backed up first. After the probe flight, fetch the log and read the `[DoorProbe]` load-vs-30s lines before stating any cause. Remember: the `[DoorSkin]` summary line proves the assignment code ran, NOT that the materials stuck — and the previous "trans-panels are skipped" conclusion is disproven, so do not repeat it.

---

*Staging artifacts: `C:\Users\admin\staging\door-skin-pink-fix-2\` — `GameMod.dll` (`15019fd4`), sample sidecar, build/harness logs. Committed in the OLMod worktree (branch `door-skin-hook`, LOCAL ONLY, never pushed). Live: DLL `59217bd4`, .sp `e2c98714`, zip `8dda2d1b`, sidecar `8a1149e1`.*
