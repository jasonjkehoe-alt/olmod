# Door-skin ALIEN2 matching fix — staged build (Nov 30, 2026)

**Date:** 2026-11-30
**Status:** BUILT, VERIFIED, STAGED ONLY — NOT DEPLOYED, NOT PUSHED.
**Branch:** `door-skin-hook` (worktree `D:\door-skin-hook-olmod-wt`), off commit `0527918`
(the GUID-fixed build that produced live DLL `98eb5948`).
Local only; no OLMod push, ever.

## Flight / Bug Diagnosis Header

- **Log verified:** flight log `~/workspace/flight-video/output_log_2026-11-30_door-flight.txt`
  line 11961: `[DoorSkin] doors=10 matched=2 unmatched=8 missing_clone=0 skinned=6
  skipped_automap=0 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert D]`
  (live DLL `98eb5948` / .sp `fe3546ed`). Expected: `doors=10 matched=9 unmatched=1
  missing_clone=0 skinned=69 skipped_automap=9 skipped_null=2 skipped_glow=14
  types=[PTMC Covert D, PTMC Covert 1]`. Only the 2 FACTORY1 (Covert D) doors
  matched and got skinned (6 renderers). The 7 Covert 1 (ALIEN2) doors did NOT
  match (8 unmatched = 7 Covert 1 + 1 OM_EXIT) and render as solid error-magenta
  (pixel-sampled (255,14,254)). Sign fix HELD in the same flight
  (`[CustomMatClone] cloned=56`; 30 s `[SignShader]` dataplogo
  `_EmissionColor=(0.42,0.42,0.42,1.00)`). Black steam HELD (`[BlackSteam] doubled: 4`).
- **Trigger anchor:** Jason's flight Nov 30 ~16:55 + his message (~17:01) reporting
  the pink on the door. This job is STAGED ONLY.
- **Control check:** the FACTORY1 doors matching (2/2, 6 renderers skinned) is the
  positive control for the sidecar, the clone GUIDs, and the skinning path; the
  sign fix (`CustomMaterialCloneFix.cs`, 62/62 regression on the new DLL) is the
  control that the sign fix still works with the walk-up present.
- **Proven vs. Open:** §5 below. Headline: the root cause is a case-sensitive
  name-prefix mismatch (NOT an intermediate assembly), proven by UnityPy on the
  real prefabs and by the decompile; the walk-up fix is proven by the harness
  (113/113); the in-game ALIEN2 skin + pink clearing stays flight-only.

---

## 1. Root cause — VERIFIED on disk (the prompt's hypothesis was wrong)

The prompt's hypothesis was that `alien_door_02a`'s parent is "evidently not the
root (likely an intermediate assembly/group)". **That is refuted.** UnityPy on
`Overload_Data/resources.assets` (the real stock prefabs) proves:

**FACTORY1** (`entity_door_factory1`):
```
entity_door_factory1 (root, Transform only)
├── _frame (local 0,0,0) [Transform, MeshFilter, MeshCollider, MeshRenderer, Animator, DoorBase]
│   ├── rust_door1_sliding2 [MeshRenderer]
│   └── rust_door1_sliding1 [MeshRenderer]
└── _automap [MeshRenderer]
```

**ALIEN2** (`entity_door_alien2`):
```
entity_door_alien2 (root, Transform only)
├── _automap [MeshRenderer]
└── alien_door_02a (local 0,-3.0,0) [Transform, Animator, DoorBase, DoorAnimating]
    ├── alien_door_4x6_Bot001 (local 0,3.0,0) [MeshRenderer, BoxCollider]
    ├── alien_door_4x6_frame001 (local 0,3.0,-0.024) [MeshRenderer, MeshCollider]
    ├── alien_door_4x6_L_side001 (local 0,3.0,0) [MeshRenderer] (+ translucent panel + lights)
    ├── alien_door_4x6_R_side001 (local 0,3.0,0) [MeshRenderer] (+ translucent panel + lights)
    └── alien_door_4x6_Top001 (local 0,3.0,0) [MeshRenderer, BoxCollider]
```

`alien_door_02a` **IS a direct child of the root** — there is no intermediate
assembly between them. (The two unreadable MonoBehaviours on `alien_door_02a`
are DoorBase + DoorAnimating; UnityPy cannot deserialize Assembly-CSharp
MonoBehaviour fields, but the component counts and placement match the DLL
report and the decompile. The leaves carry no MonoBehaviours at all, so
DoorBase can only sit on the assembly child.)

The real cause is a **case-sensitive name-prefix mismatch**:

- `DoorSkinFix.cs` (old code) required the parent GO's name to start with
  `kDoorRootPrefix = "entity_DOOR_"` (uppercase) under `StringComparison.Ordinal`
  (case-sensitive).
- The runtime GO names are **lowercase** `entity_door_...`: the decompile contains
  **ZERO** occurrences of `"entity_DOOR"` and **42** of `"entity_door"` (including
  the prefab registry `m_prefabs.Add("entity_door_alien2", "entity_door_alien2")`
  and `m_prefabs.Add("entity_door_factory1", "entity_door_factory1")`); the .sp
  GO names (Cmd 6) are lowercase `entity_door_alien2` / `entity_door_factory1`;
  the prefab asset names in `resources.assets` are lowercase too. The uppercase
  `entity_DOOR_ALIEN2` appears only as the .sp prefab-reference lookup key
  (Cmd 12), never as a GameObject name.
- So the name check **failed for EVERY door** at runtime, and the code fell back
  to the DoorBase GO's own position (`door.transform.position`) for matching.

Why FACTORY1 still matched, and ALIEN2 did not:

- FACTORY1: DoorBase sits on `_frame`, whose **local position is (0,0,0)**.
  Its world position therefore EQUALS the root position, so the fallback
  position coincides with the sidecar position and matches within 0.05 m.
  FACTORY1 survived by coincidence, not by the name check.
- ALIEN2: DoorBase sits on `alien_door_02a`, whose **local position is
  (0,-3.0,0)** — 3.0 m below the root. The fallback position is the root
  position + (0,-3,0) (the root carries yaw-only rotation, which leaves the
  Y offset unchanged), i.e. 3.0 m away from the sidecar position — far outside
  the 0.05 m tolerance. All 7 Covert 1 doors went unmatched, were left
  untouched, and render in their stock material, which shows as solid
  error-magenta (255,14,254) in this level.

Quantitative check (sidecar entry 2, Covert 1 door at (530.11, 58.43, 576.79)):
old fallback matchPos = (530.11, 55.43, 576.79), distance 3.0 m → no match;
root matchPos = (530.11, 58.43, 576.79), distance 0.0 m → match. The harness
proves both (see §3).

## 2. What was built

- **Worktree & branch (LOCAL ONLY, no push):** `D:\door-skin-hook-olmod-wt`,
  branch `door-skin-hook`, off `0527918`.
- **Files changed (all within the verifier's allowed scope):**
  - `GameMod/DoorSkinFix.cs`: new pure helper `FindDoorRootIndex` + rewritten
    root-finding in `ApplySkinToDoor` + header comment documenting the fix.
  - `tools/verify_door_skin_hook_harness.cs`: 13 new checks (8×
    `FindDoorRootIndex`, 5× ALIEN2 flight regression); helper-presence check
    updated from 6 to 7 pure helpers.
  - `tools/verify_door_skin_hook.py`: live constants updated to the CURRENT
    live state (DLL `98eb5948`, .sp `fe3546ed` — live moved at the Nov 30
    ~16:45 door-skin deploy, after this verifier was written); the new report
    added to `ALLOWED_DIFF`.
  - `docs/reports/door-skin-alien2-fix-2026-11-30.md`: this report.
- **Unchanged:** `CustomMaterialCloneFix.cs`, `TextureMotionManager.cs`,
  `ScreenProbe.cs`, `BlackSteamDouble.cs` (byte-unchanged vs `3147715`,
  verifier §2); live `GameMod.dll` (`98eb5948`), live `.sp` (`fe3546ed`),
  live `.zip` (in-zip `.sp` `fe3546ed`, zip MD5 `09c82336`) — all untouched,
  verifier §3.
- **Staged DLL:** `C:\Users\admin\staging\door-skin-hook\GameMod.dll`
  - **MD5:** `df0994849f016aa39ffc510fcb8d0723`
  - **SHA-256:** `1c7870efd67ff114edf02cfb417059f578dc7f9944d9c14d831b19f435a4557c`
  - **Size:** `1,985,024` bytes (built == staged byte-identical).
  - Supersedes `98eb5948...` (the live DLL; the GUID-fixed build).

### The fix

- **New pure helper `FindDoorRootIndex(IList<string> ancestorNames)`** —
  `ancestorNames[0]` is the DoorBase GO itself, `[1]` its parent, `[2]` its
  grandparent, up to the topmost ancestor. Returns the index of the FIRST
  ancestor whose name starts with the door-root prefix under
  `StringComparison.OrdinalIgnoreCase` (case-insensitive — so the lowercase
  runtime names `entity_door_...` match the `entity_DOOR_` prefix), or the
  LAST (topmost) ancestor if none matches, or -1 for null/empty.
- **`ApplySkinToDoor` now walks UP the hierarchy** from the DoorBase GO,
  collecting the ancestor chain (capped at 16 levels for safety), calls
  `FindDoorRootIndex`, and uses the FOUND ancestor's GameObject as the root
  and its position as `matchPos`. The immediate parent is still the fast
  path in effect (the helper returns index 1 first when the parent matches);
  the walk-up covers deeper nesting; the topmost-ancestor fallback covers a
  hierarchy with no prefix match at all. The DoorBase GO's own position is
  NEVER used as `matchPos` anymore.
- **Unchanged by design:** the 0.05 m match tolerance (NOT widened), the
  sidecar format, the GUIDs, the stock-list test, and all skip guards
  (`_automap` / null / glow). `CustomMaterialCloneFix.cs`,
  `TextureMotionManager.cs`, `ScreenProbe.cs`, `BlackSteamDouble.cs` untouched.

## 3. Verification (`tools/verify_door_skin_hook.py` — 24/24 PASS)

Log: `C:\Users\admin\staging\door-skin-hook\` (`build.log`, `build-restore.log`,
`harness-output.log`); sample sidecar
`C:\Users\admin\staging\door-skin-hook\d3_sp_level01-doorskin.txt`.

1. **§1 Build:** MSBuild Restore + Rebuild (Release) rc=0, 0 errors, only
   pre-existing warnings `['CS0162', 'CS0414']`.
2. **§2 Git & Source Scope:** ancestor == `3147715`, branch `door-skin-hook` has NO
   upstream remote (LOCAL ONLY), only the allowed files changed (5 files),
   `CustomMaterialCloneFix.cs` / `TextureMotionManager.cs` / `ScreenProbe.cs` /
   `BlackSteamDouble.cs` byte-unchanged.
3. **§3 Staging & Live-Untouched Parity:** built == staged DLL (`df099484…`,
   `1,985,024` B), distinct from live; live DLL untouched (`98eb5948`); live
   `.sp` untouched (`fe3546ed` at both locations); live `.zip` in-zip `.sp` ==
   `fe3546ed` at both locations (zip MD5 `09c82336`).
4. **§4 C# Reflection + Runtime Harness (113/113 PASS on BOTH built & staged DLLs,
   byte-identical output):** was 100/100; the 13 new checks all pass:
   - `FindDoorRootIndex` (8): FACTORY1 `[_frame, entity_door_factory1]` → 1;
     ALIEN2 `[alien_door_02a, entity_door_alien2]` → 1; uppercase
     `[_frame, entity_DOOR_FACTORY1]` → 1 (case-insensitive); deep
     `[leaf, assembly, entity_door_alien2]` → 2 (walk-up past intermediate);
     no prefix match → topmost (2); single GO → 0; empty → -1; null → -1.
   - ALIEN2 flight regression (5): the OLD panel position (root + (0,-3,0))
     does NOT match (documents the bug); the walk-up finds the root at chain
     index 1; the ROOT position matches sidecar entry 2 (Covert 1 door);
     FACTORY1 walk-up finds the root at index 1; room-20 root position still
     matches entry 0 (fast path intact).
   - All 100 previous checks still pass (sidecar parsing incl. the real raw-hex
     sidecar vs loader Guids, FindMatch tolerance, DecideRenderer guards,
     snapshot/clone resolution, FormatSummaryLine, mock 9-door test 69 skinned).
5. **§5 Sample Sidecar + Source-Shape Guards:** GUIDs match `_det_guid_bytes`;
   sample sidecar CRLF, header + count 9 + 9 entries; source assigns
   per-renderer `sharedMaterial` only (no `sharedMaterials` array write);
   `_automap` + glow guards + plural renderer fetch present; snapshot Prefix
   present; `Mission.LoadAddonData` sidecar read present.
6. **§6 Regression:** existing sign-clone harness **62/62 PASS** on the NEW
   staged DLL (`CustomMaterialCloneFix` intact).

## 4. Integration note

The converter track is unchanged by this job — no `.sp`, sidecar, or converter
change of any kind. The live `.sp` (`fe3546ed`) and sidecar (`8a1149e1`) already
carry the per-type Cmd 11/33/29 material build and the 9-entry sidecar; only
the DLL changes. Deploy is DLL-only.

## 5. Proven vs. open

### Proven (this job)

- The root cause is the case-sensitive prefix, not an intermediate assembly:
  UnityPy proves `alien_door_02a` is a direct child of the root; the decompile
  proves the runtime names are lowercase (`entity_door_...`, 42 occurrences)
  and the uppercase form never occurs (0 occurrences).
- The walk-up fix is proven by the harness on the real compiled DLL: the
  ALIEN2 root position matches entry 2, the old panel position does not, and
  the FACTORY1 fast path still works.
- The hook builds cleanly on the live DLL baseline and stages byte-identical
  (built == staged, `df099484…`).
- The sign fix is intact on the new DLL (62/62 regression); black steam and
  the other fixes are byte-unchanged.
- Live DLL / `.sp` / `.zip` untouched at both game locations.

### Open (flight settles these — not this job)

- **The in-game ALIEN2 skin + pink clearing.** The harness proves the matching
  logic, not the render. Expected after deploy: the 7 Covert 1 doors match,
  get skinned with the per-type clone (`alien_door_02` + `D_1top` texture),
  and the pink clears — because the pink is what the UNMATCHED stock material
  shows in this level, and the skin replaces that stock material with the
  working clone (the same mechanism that already renders the 2 FACTORY1 doors
  correctly, with no pink, in the Nov 30 flight). **Caveat:** if the flight
  shows `matched=9 skinned=69` and the ALIEN2 doors are STILL pink, the pink
  has a different cause (the clone itself not rendering) and that is a separate
  investigation — do not re-blame the matching.
- **The `[DoorSkin]` log line in a real load** (expected shape:
  `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69
  skipped_automap=9 skipped_null=2 skipped_glow=14 skipped_other=0
  types=[PTMC Covert D, PTMC Covert 1]` — the unmatched 1 is the OM_EXIT
  GuideBot door, which is not in the sidecar).
- **The D3 texture look on stock UVs** (`D_1top` on alien2) — only Jason's
  flight settles whether it reads right.

---

## Action Split Footer

- **You (Jason):** no action needed for this job — the DLL is staged, not live.
  When Bob verifies it and deploys (DLL only — the .sp/sidecar are unchanged),
  fly the same door check: Covert 1 doors 4-way split WITH the D3 texture, no
  pink; log must show `matched=9 skinned=69`; 0 NREs. (The trapdoor/secrets
  texture issue from the same message is a separate item — not this job.)
- **Coding agent:** (this job complete — nothing further to build on this track.)
- **Muse:** verify the staged DLL (`df099484…`) + this report on disk, then
  deploy DLL-only and hand Jason the flight list; fetch the game log after he
  flies and check the `[DoorSkin]` line (matched=9, skinned=69) and the pink.

---

*Staging artifacts (not in the repo): `C:\Users\admin\staging\door-skin-hook\` —
`GameMod.dll` (staged, `df099484…`), `harness.exe`, `sign_regression_harness.exe`,
`d3_sp_level01-doorskin.txt` (sample sidecar), `build.log`,
`build-restore.log`, `harness-output.log`. Committed in worktree
`D:\door-skin-hook-olmod-wt` (branch `door-skin-hook`, local only): the fix,
the extended harness, the updated verifier, this report.*
