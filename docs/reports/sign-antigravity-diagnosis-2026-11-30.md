# Sign Problem (`dataplogo`) — Forensic Diagnosis & Staged Fix Report (Nov 30, 2026)

**Status: DIAGNOSED, BUILT, VERIFIED, STAGED ONLY — NOT DEPLOYED.**
- **Live (untouched):** `GameMod.dll` MD5 `6a5427e1f1446ed39bf8f9bcb7d8422e` (black-steam gate fix + `[SignShader]` probe), `d3_sp_level01.sp` MD5 `5884ce649e5a28706068d706c31b577e` (27,932,779 B) and `d3_sp_level01.zip` MD5 `86599664d74d57d58abd74da3c5f4720` at BOTH `C:\ProgramData\Revival\Overload\` and `C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\`.
- **Staged (DO NOT DEPLOY until Bob verifies on disk):** `C:\Users\admin\staging\sign-custom-mat-clone\GameMod.dll`, MD5 `936599ca3dfea5c796c45a8763dfb9a3`, SHA-256 `424d2c6fe7e1fac3ecd6a6a5564285dc27f817a9f62c31d17ea4840f121d4235`, 1,977,856 B. Built from local-only OLMod worktree `D:\sign-custom-mat-clone-wt` (branch `sign-custom-mat-clone`, based directly on live DLL commit `1d3d239`). Independent verifier: **19/19 PASS** (C# runtime + `Assembly-CSharp.dll` reflection harness **62/62 PASS**, existing `[SignShader]` probe regression **PASS**). **No push made to OLMod remote (LOCAL ONLY).**

*(Note on report path: `~/workspace/flight-video/` is the Linux/VM workspace path and does not exist on Windows DarkCort. Copies of this report are saved at `D:\sign-custom-mat-clone-wt\docs\reports\sign-antigravity-diagnosis-2026-11-30.md`, `D:\descent3-overload-converter\docs\reports\sign-antigravity-diagnosis-2026-11-30.md`, and `C:\Users\admin\staging\sign-custom-mat-clone\sign-antigravity-diagnosis-2026-11-30.md`.)*

---

## Executive Summary (Plain Language)

**What mutates `dataplogo`:** Overload's own **`GameManager.InitializeOverbrightenMaterials()`** (`Assembly-CSharp.decompiled.cs:47860–47891`), called on **Frame 1 of gameplay** (`GameplayManager.Update`, `m_first_frame` block, `L50083`), swaps every renderer holding the raw stock `matcen_wall_01a` `Material` asset to a **boot-time clone** (`m_overbrighten_duplicates[26]`) captured at process startup by `GameManager.DuplicateOverbrightenMaterials()` (`L47104, 47827–47858`) — **before** any custom level was loaded — with stock `_EmissionColor` multiplied by `10f` (`(0.2980, 0.0353, 0.4000, 1.00) * 10f = (2.98, 0.35, 4.00, 10.00)`).

**Why it hits `dataplogo`:** When `UserLevelLoader.ExecuteCmdAssetRegisterMaterial` (`L153303–153340`) loads `"matcen_wall_01a"` via `Resources.Load`, it stores the **raw shared stock Unity `Material` asset pointer** (`('sharedassets0.assets', 86)`) directly in `m_assetDatabaseAssets` **without cloning it**. Custom `.sp` commands (`Cmd 29`/`19`/`20`/`21`/`23`) mutate that stock asset in place, leaving all 11 `dataplogo` chunk renderers pointing to the exact same `Material` reference held in `GameManager.m_overbrighten_materials[26]`. On Frame 1, pointer equality `sharedMaterials[k] == m_overbrighten_materials[26]` (`L47875`) evaluates to **`true`** and overwrites `sharedMaterials[k]` with the untouched boot-time stock `matcen_wall_01a` duplicate (`matcen_wall_01a_basecolor`, `_EMISSION,_METALLICGLOSSMAP,_NORMALMAP`, `_Color=(1,1,1,1)`, `_EmissionColor=(2.98,0.35,4.00,10.00)`).

**Three bonus discoveries made during verification:**
1. **`dataplogo` is NOT the only hijacked material in live L1.** Three other custom textures (10 more renderers) in live L1 `.sp` (`5884ce64`) are ALSO being silently overwritten on Frame 1 by `GameManager.InitializeOverbrightenMaterials()` (`L50083`) and its sibling `SecurityManager.InitializeSecurityMaterials()` (`L50084`):
   - `om_signs_01e` (`orange grid`, 2 renderers) → overwritten by `m_overbrighten_duplicates[32]`, `_EmissionColor=(20.00, 5.00, 2.00, 10.00)`
   - `om_signs_ambient_01a` (`bright antennas`, 5 renderers) → overwritten by `m_overbrighten_duplicates[33]`, `_EmissionColor=(15.00, 2.36, 1.14, 10.00)`
   - `om_signs_01b` (`purple grid`, 3 renderers) → overwritten by `SecurityManager.m_security_mat_dupes[5]`, stock `om_signs_01a_basecolor` + locked red `(16.50, 0.15, 0.11, 15.00)`
   - Meanwhile, **`om_signs_01a` (`matcen`)** and **`om_signs_01c` (`energycenter1`)** are ALSO in `SecurityManager.m_security_materials` (slots 4 & 6) and **only survived by sheer coincidence** because `TextureMotionManager.Start()` ran in `StartLevel` Postfix (before Frame 1) and cloned them with `new Material(sharedMat)`, breaking pointer equality!
   - Across `SceneBroker.cs`, **32 of 62 slots (51.6%)** in `s_stockEmissiveMaterials` collide with `m_overbrighten_materials` (29) or `m_security_materials` (3) — a latent bug for every future level (L2–L15).
2. **Duplicate `transparent1` clobbering:** Live L1 `.sp` registers `transparent1` twice (`cmd#2846` for `meshglass1`, 26 renderers; `cmd#5532` for `dirty glass`, 3 renderers). Without cloning, `dirty glass` overwrote `meshglass1` on the shared stock `transparent1` asset.
3. **Why Rename Attempts 1 & 2 failed (not dataplogo-specific):** `D:\OverloadCEditor\OverloadLevelEditor\OverloadLevelEditor\Export\SceneBroker.cs:1040–1063` (compiled into `D:\OverloadCEditor\sky-fix-build\OverloadLevelEditor.dll`) validates `meta.stockMaterial` ONLY against its two hardcoded arrays `s_stockOpaqueMaterials` and `s_stockEmissiveMaterials` — NOT the 474-name `ResourceDatabase`. In `s_stockEmissiveMaterials` (`L94–97`), `om_signs_01a/01b/01c/01e` exist, while **`om_signs_01d` is omitted** (verified absent in both `SceneBroker.cs` and the `sky-fix-build\OverloadLevelEditor.dll` binary), whereas the pillar control `om_pillar_01a` IS present.

---

## 1. Question 1: What Mutates `dataplogo` (`matcen_wall_01a`) Between Load and 30 s?

### 1.1 Exact Decompile Mechanism (`C:\Users\admin\full_decompile\Assembly-CSharp.decompiled.cs`)

There are **only two** whole-scene `UnityEngine.Object.FindObjectsOfType<Renderer>()` material-replacement sweeps in the entire 170,957-line decompile:

1. **`GameManager.DuplicateOverbrightenMaterials()`** (`L47827–47858`, called once at game startup in `GameManager.Awake()` at `L47104`) + **`GameManager.InitializeOverbrightenMaterials()`** (`L47860–47891`, called on Frame 1 of every level at `L50083`):
   ```csharp
   // L47838-47844 (runs ONCE at boot, BEFORE any .sp loads):
   m_overbrighten_duplicates[i] = new Material(m_overbrighten_materials[i]);
   Color color = m_overbrighten_duplicates[i].GetColor("_EmissionColor");
   float num = Mathf.Max(color.r, color.g, color.b);
   if (num <= 3f)
   {
       m_overbrighten_duplicates[i].SetColor("_EmissionColor", color * 10f);
   }

   // L47868-47888 (runs on Frame 1 of GameplayState.PLAYING):
   Renderer[] array = UnityEngine.Object.FindObjectsOfType<Renderer>();
   foreach (Renderer renderer in array)
   {
       Material[] sharedMaterials = renderer.sharedMaterials;
       bool flag = false;
       for (int k = 0; k < sharedMaterials.Length; k++)
       {
           if (sharedMaterials[k] == m_overbrighten_materials[i])
           {
               sharedMaterials[k] = m_overbrighten_duplicates[i];
               flag = true;
           }
       }
       if (flag)
       {
           if (!m_overbrighten_materials[i].name.Contains("matcen"))
           {
               m_overbrighten_used_in_level[i] = true;
           }
           renderer.sharedMaterials = sharedMaterials;
       }
   }
   ```
   *(Notice `L47883` even explicitly checks `.name.Contains("matcen")` — Revival authored `matcen_wall_01a` directly into `m_overbrighten_materials`!)*

2. **`SecurityManager.DuplicateSecurityMaterials()`** (`L106764–106772`, called in `SecurityManager.Awake()` at `L106761`) + **`SecurityManager.InitializeSecurityMaterials()`** (`L106774–106799`, called on Frame 1 at `L50084`, the very next line after `L50083`):
   - Same exact pattern: clones `m_security_materials[i]` at boot with `_EmissionColor = m_color_locked * 15f`, then on Frame 1 sweeps `FindObjectsOfType<Renderer>()` and swaps `sharedMaterials[k] == m_security_materials[i]` → `m_security_mat_dupes[i]`.

3. **Why `UserLevelLoader` triggers it (`L153303–153340`):**
   ```csharp
   // UserLevelLoader.ExecuteCmdAssetRegisterMaterial (Cmd 11):
   string path = ResourceDatabase.LookupMaterial(cmd.materialLookupName);
   material = Resources.Load(path, typeof(Material)) as Material;
   ...
   m_assetDatabaseAssets.Add(cmd.materialAssetGuid, material);
   ```
   `Resources.Load` returns the **exact singleton Unity `Material` asset instance** already referenced by `GameManager.m_overbrighten_materials[26]`. `UserLevelLoader` never clones it before `ExecuteCmdMaterialSetTexture` (`L153579`), `ExecuteCmdMaterialDisableKeyword` (`L153479`), `ExecuteCmdMaterialSetColor` (`L153499`), etc. mutate it in place.

### 1.2 Exact Asset Ground Truth (UnityPy Dump of `Overload_Data`)

Parsed directly from `C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\sharedassets0.assets` (`GameManager` MonoBehaviour `PathID=1135`, raw 1,452 B, struct alignment verified via `m_security_manager PPtr == (0, 1142)`; `SecurityManager` MonoBehaviour `PathID=1142`, raw 176 B, 176/176 B consumed) and `globalgamemanagers` (`ResourceManager`):

| Field / Property | Stock `matcen_wall_01a` (`sharedassets0.assets`, `PathID=86`) | Boot Duplicate (`L47843`: `color * 10f`) | Flight Log `when=30s` (`output_log.txt:L13822, L13844, L13853`) |
|---|---|---|---|
| Unity Asset PPtr | `('sharedassets0.assets', 86)` (exact same PPtr returned by `Resources.Load("matcen_wall_01a/matcen_wall_01a")` AND stored in `m_overbrighten_materials[26]`) | Fresh `new Material(orig)` (retains `name = "matcen_wall_01a"`, no `" (Instance)"` suffix in Unity) | `mat=matcen_wall_01a` |
| `_MainTex` | `matcen_wall_01a_basecolor` | `matcen_wall_01a_basecolor` | `tex=matcen_wall_01a_basecolor` |
| `_EmissionMap` | `matcen_wall_01a_emissive` | `matcen_wall_01a_emissive` | *(veiny matcen glow pattern)* |
| `m_ShaderKeywords` | `_EMISSION _METALLICGLOSSMAP _NORMALMAP` | `_EMISSION,_METALLICGLOSSMAP,_NORMALMAP` | `keywords=_EMISSION,_METALLICGLOSSMAP,_NORMALMAP` |
| `_Color` | `(1.00, 1.00, 1.00, 1.00)` | `(1.00, 1.00, 1.00, 1.00)` | `_Color=(1.00,1.00,1.00,1.00)` |
| `_EmissionColor` | `(0.2980, 0.0353, 0.4000, 1.00)` | **`(2.98, 0.35, 4.00, 10.00)`** | **`_EmissionColor=(2.98,0.35,4.00,10.00)`** |

**Why `_EmissionColor` alpha is `10.00`:** Unity's `Color.operator *(Color a, float b)` multiplies all four channels `(r*b, g*b, b*b, a*b)`, turning `(0.2980, 0.0353, 0.4000, 1.00) * 10f` into `(2.98, 0.35, 4.00, 10.00)` — an unmistakable four-channel numerical fingerprint.

### 1.3 Flight Log Double-Proof (`C:\Users\admin\AppData\LocalLow\Revival\Overload\output_log.txt`)

Verified directly on disk (1,123,163 B, 16,866 lines, 82 `[SignShader]` lines):

- **`L13511` / `L13543` (`[SignShader]` `when=load`, during `StartLevel` Postfix):**
  ```text
  [SignShader] MAT when=load mat=matcen_wall_01a tex=dataplogo shader=Standard keywords=_EMISSION renderQueue=2000 _Mode=0.00 _ZWrite=1.00 scale=(1.000,1.000) offset=(0.000,0.000) _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00) objects=11
  ```
- **`L13812` (`[PIXEL PROBE] RESAMPLE t=30s`) — THE SMOKING-GUN OBJECT-SWAP PROOF:**
  `[PIXEL PROBE]` caches the load-time `Material` reference (`rec.mat`, i.e., `m_overbrighten_materials[26]`) and re-reads it at 30 s:
  ```text
  [PIXEL PROBE] RESAMPLE t=30s mat=matcen_wall_01a tex=dataplogo size=128x128 readable=True path=direct mean=(61.3,28.2,28.2,255.0) md5=29ffcdea001d0e8c79f92c7a957e56a8 ... verdict=PIXEL-OK changed=False
  ```
  The original load-time `Material` object **still has `dataplogo` intact at 30 s!**
- **`L13822` / `L13844` / `L13853` (`[SignShader] when=30s`, 10 lines later at the exact same timestamp):**
  `[SignShader]` re-reads each renderer's **CURRENT `sharedMaterials`** and finds the swapped `m_overbrighten_duplicates[26]`:
  ```text
  [SignShader] MAT when=30s mat=matcen_wall_01a tex=matcen_wall_01a_basecolor shader=Standard keywords=_EMISSION,_METALLICGLOSSMAP,_NORMALMAP renderQueue=2000 _Mode=0.00 _ZWrite=1.00 scale=(1.000,1.000) offset=(0.000,0.000) _Color=(1.00,1.00,1.00,1.00) _EmissionColor=(2.98,0.35,4.00,10.00) objects=11
  ```
- **Working Controls (`L13544, L13549` vs `L13854, L13858`):**
  - `cc_floor_01b` (`datalogon`, 3 objects): `('resources.assets', 299)`, NOT in `m_overbrighten_materials` or `m_security_materials` → identical at load and 30 s (`_Color=(0.58,0.75,0.75,1.00) _EmissionColor=(0.32,0.42,0.42,1.00)`).
  - `cc_wall_04a` (`datascroll`, 10 objects): `('resources.assets', 310)`, NOT in either array → unchanged except expected scroll `offset=(0.000,0.003)`.
  - `alien_walls_02a` (`datapani`, 4 objects) & `alien_walls_02c` (`lwpiltop`, 2 objects): NOT in either array → unchanged.

---

## 2. Question 2: Why ONLY `matcen_wall_01a` (and Full L1 + `SceneBroker` Census)?

Intersecting all **54 Cmd-11 registrations (53 unique stock names)** in live L1 `.sp` (`5884ce64`) against `GameManager.m_overbrighten_materials` (52 slots, 44 non-null unique) and `SecurityManager.m_security_materials` (8 slots):

| Live L1 Cmd-11 Material | D3 Texture (`_MainTex`) | `sm_` Renderers | Engine Array & Slot | Asset PPtr (`Resources.Load` == Array) | Outcome on Frame 1 in Live Build |
|---|---|---:|---|---|---|
| **`matcen_wall_01a`** | **`dataplogo`** | **11** | `m_overbrighten_materials[26]` | `('sharedassets0.assets', 86)` | **HIJACKED** → `matcen_wall_01a_basecolor`, `_Em=(2.98,0.35,4.00,10.00)` |
| **`om_signs_01e`** | **`orange grid`** | **2** (`sm_0099_002`, `sm_0100_003`) | `m_overbrighten_materials[32]` | `('sharedassets0.assets', 59)` | **HIJACKED** (unmonitored!) → `om_signs_01a_basecolor`, `_Em=(20.00,5.00,2.00,10.00)` |
| **`om_signs_ambient_01a`** | **`bright antennas`** | **5** (`sm_0104_006`..`sm_0111_007`) | `m_overbrighten_materials[33]` | `('sharedassets0.assets', 60)` | **HIJACKED** (unmonitored!) → `om_signs_ambient_01a_basecolor`, `_Em=(15.00,2.36,1.14,10.00)` |
| **`om_signs_01b`** | **`purple grid`** | **3** (`sm_0089_002`..`sm_0091_002`) | `m_security_materials[5]` | `('sharedassets0.assets', 57)` | **HIJACKED** (unmonitored!) → `om_signs_01a_basecolor`, locked red `(16.50,0.15,0.11,15.00)` |
| `om_signs_01a` | `matcen` | 1 (`sm_0067_003`) | `m_security_materials[4]` | `('sharedassets0.assets', 56)` | **Accidental escape**: `TextureMotionManager` cloned it (`new Material`) in `StartLevel` before Frame 1 (`TextureMotionManager.cs:794`, `output_log.txt:L13370`) |
| `om_signs_01c` | `energycenter1` | 1 (`sm_0092_006`) | `m_security_materials[6]` | `('sharedassets0.assets', 58)` | **Accidental escape**: `TextureMotionManager` cloned it (`new Material`) in `StartLevel` before Frame 1 (`TextureMotionManager.cs:695`, `output_log.txt:L12662`) |
| `cc_floor_01b`, `cc_wall_04a`, `alien_walls_02a`, `alien_walls_02c` + 43 others | `datalogon`, `datascroll`, `datapani`, `lwpiltop`, etc. | — | **Neither array** | `resources.assets` | **Untouched** |

**Why `dataplogo` was the ONLY `[SignShader]` casualty:** Among the 7 watched signs, 4 are not in either array; 2 (`matcen`, `energycenter1`) ARE in `m_security_materials` but were accidentally shielded by `TextureMotionManager`'s `new Material(...)` clone in `StartLevel`; only `dataplogo` (`matcen_wall_01a`) is both in `m_overbrighten_materials` AND static (untouched by `TextureMotionManager`).

**Editor Pool Audit (`SceneBroker.cs` — latent time-bomb for L2–L15):**
- `s_stockEmissiveMaterials` (62 entries, `SceneBroker.cs:81–144`): **32 / 62 (51.6%) collide!**
  - **29 in `m_overbrighten_materials`:** slots 8 (`matcen_wall_01a`), 15 (`om_signs_01e`), 16 (`om_signs_ambient_01a`), 22–27 (`tn_lights05-08_2a..2f`), 28–31 (`om_decals_02a..02d-white`), 32–34 (`tn_decals_02a..04a`), 44 (`cc_props_01a`), 45 (`matcen_decals_01a`), 46–47 (`titan_temple_cap01a/b`), 49–54 (`alien_decals_01a..03j`), 55 (`ec_light_decal_01a`), 56–57 (`mat_foundryDecalLights01/Y`).
  - **3 in `m_security_materials`:** slots 12–14 (`om_signs_01a`, `om_signs_01b`, `om_signs_01c`).
- `s_stockOpaqueMaterials` (284 entries): **0 / 284 collide.**

**Why Rename Attempts 1 & 2 Failed:**
`D:\OverloadCEditor\OverloadLevelEditor\OverloadLevelEditor\Export\SceneBroker.cs:1040–1063` validates `meta.stockMaterial` ONLY against `s_stockOpaqueMaterials` and `s_stockEmissiveMaterials` (falling back to positional allocation with a warning if absent). In `s_stockEmissiveMaterials` (`L94–97`), `om_signs_01a`, `01b`, `01c`, `01e` exist — **`om_signs_01d` is missing** (confirmed absent in both `SceneBroker.cs` and UTF-16 strings of `D:\OverloadCEditor\sky-fix-build\OverloadLevelEditor.dll`), while `om_pillar_01a` is present. The fallback was NOT dataplogo-specific.

---

## 3. Question 3: Exact Timing (When It Fires)

Exact frame-by-frame call chain from `Assembly-CSharp.decompiled.cs` and `output_log.txt`:

1. **Process Boot (`level0`):** `GameManager.Awake()` (`L47104`) → `DuplicateOverbrightenMaterials()` (`L47827`); `SecurityManager.Awake()` (`L106761`) → `DuplicateSecurityMaterials()` (`L106764`). Captures untouched stock clones with `10×` / `15×` HDR emission.
2. **Level Load (`UserLevelLoader.Awake()`, `L152905–153113`):** Executes all 21,100 `.sp` commands synchronously. Cmd 11 registers raw stock `Material` assets; Cmd 29/19/20/21/23 mutate them in place; Cmd 10 binds them to `sm_*` `MeshRenderer.sharedMaterial`.
3. **`GameplayManager.StartLevel()` (`L49415–49569`):** Sets `m_first_frame = true` (`L49559`), finishes, then Harmony Postfixes run in order:
   - `TextureMotionManager.Start()` (`output_log.txt:L11970–13370`): clones scrolling/animated materials (`energycenter1`/`om_signs_01c`, `matcen`/`om_signs_01a`, `datascroll`, `datapani`, `pillar`) with `new Material(sharedMat)`.
   - `ScreenProbePatch.OnLevelLoaded()` (`L13412–13550`): logs `[SCREEN PROBE]`, `[PIXEL PROBE]` (caching raw `m_overbrighten_materials[26]`), and `[SignShader] when=load` (`L13510–13550`) — **all 11 `dataplogo` renderers are still intact (`verdict=OK`)**.
4. **Frame 1 of `GameplayState.PLAYING` (`GameplayManager.Update()`, `if (m_first_frame)`, `L50079–50084`):**
   - `L50081`: `m_first_frame = false;`
   - `L50082`: `ChunkManager.CacheLights();`
   - **`L50083`: `m_gm.InitializeOverbrightenMaterials();`** ← **MUTATES `dataplogo` (11), `orange grid` (2), `bright antennas` (5) HERE!**
   - **`L50084`: `m_gm.m_security_manager.InitializeSecurityMaterials();`** ← **MUTATES `purple grid` (3) HERE!**
5. **`t = 30 s` (`ScreenProbe` resample, `L13811–13860`):** Re-reads renderers' current `sharedMaterials` and observes the Frame-1 swap.

---

## 4. Question 4: Evaluation of Candidate Fix Paths & Chosen Fix

| Candidate Path | Verdict | Evidence & Trade-offs |
|---|---|---|
| **(a) `.sp` post-process rename** (`matcen_wall_01a` → non-stock `d3_dataplogo_mat` or safe stock name) | **REJECTED** | **Non-stock name FAILS:** `UserLevelLoader.ExecuteCmdAssetRegisterMaterial` (`L153322–153336`) calls `ResourceDatabase.LookupMaterial`; an unknown name returns `null` and falls back to `new Material(Shader.Find("Diffuse"))` (`color = Color.green`) — legacy `Diffuse` has NO `_EmissionMap`/`_EmissionColor`! Renaming to an unused safe stock name (e.g. `om_signs_ambient_02a`) would fix only 1 texture on 1 level, leaving `orange grid`/`bright antennas`/`purple grid`/`meshglass1` broken, requiring `.sp` + 93 MB `.zip` re-deploy at both locations, and solving nothing for L2–L15. |
| **(b) DLL clone-on-write in `UserLevelLoader`** (`GameMod/CustomMaterialCloneFix.cs`) | **CHOSEN (BUILT & STAGED)** | Fixes the **exact engine root cause** in one small (~240-line incl. docs), fail-open Harmony patch. On the first `ExecuteCmdMaterialSetTexture` (Cmd 29) for any external stock material registered by `ExecuteCmdAssetRegisterMaterial` (Cmd 11), clones `Material clone = new Material(orig); clone.name = orig.name;` into `m_assetDatabaseAssets[guid]` **before** `SetTexture` and all subsequent Cmd 19–31 / Cmd 10 run. Verified on live `.sp` (`5884ce64`): **54/54 Cmd-11 materials execute Cmd 29 `_MainTex` as their very first mutator command before any Cmd 10 renderer assignment.** Fixes `dataplogo` + `orange grid` + `bright antennas` + `purple grid` + duplicate `transparent1` (`meshglass1`/`dirty glass`) + all 32/62 emissive slots across L1–L15 + eliminates cross-level stock-asset pollution, with **zero `.sp`/`.zip` changes** and **zero impact on stock Overload campaign or stock-textured community maps** (which never run Cmd 29 on stock materials). |
| **(c) Converter / Editor change (`SceneBroker.cs`)** | **OPTIONAL HYGIENE ONLY** | Removing the 32 overbrighten/security names from `SceneBroker.s_stockEmissiveMaterials` prevents future collisions at export time, but would require rebuilding the editor, re-exporting L1 (re-introducing the +31 command drift seen in attempts 1–2), re-patching matcen-hide/music/`_EN.txt`, and re-syncing `.sp`+`.zip`, while still leaving the underlying `UserLevelLoader` in-place mutation and `transparent1` sharing bug unfixed. |
| **(d) Guarding `InitializeOverbrightenMaterials` / `InitializeSecurityMaterials`** | **INFERIOR TO (b)** | Skipping swaps in Frame 1 still allows `UserLevelLoader` to mutate the shared `Resources.Load` stock Unity assets in place (permanently polluting stock Overload levels loaded later in the same session, and leaving `meshglass1`/`dirty glass` clobbered on `transparent1`). |

### What Was Built (STAGED ONLY — DO NOT DEPLOY)

- **Worktree & Branch (LOCAL ONLY, no push):** `D:\sign-custom-mat-clone-wt`, branch `sign-custom-mat-clone`, branched directly from live DLL baseline `1d3d239` (`6a5427e1`).
- **Files added/changed:**
  - `GameMod/CustomMaterialCloneFix.cs`: Harmony Postfix on `UserLevelLoader.ExecuteCmdAssetRegisterMaterial`, Prefix on `UserLevelLoader.ExecuteCmdMaterialSetTexture`, Prefix on `UserLevelLoader.PostLoadCleanup`. Preserves exact `clone.name = orig.name` (no `" (Instance)"` suffix), uses `.NET 3.5`-compatible `WeakReference` loader scope, fail-open `try/catch` everywhere, logs one concise `[CustomMatClone]` summary line per custom-textured level load.
  - `GameMod/GameMod.csproj`: added `<Compile Include="CustomMaterialCloneFix.cs" />`.
  - `tools/verify_sign_custom_mat_clone.py` + `tools/verify_sign_custom_mat_clone_harness.cs`: independent verifier + C# runtime/reflection harness.
- **Unchanged:** `ScreenProbe.cs` (`[SignShader]` probe stays intact), `TextureMotionManager.cs`, `BlackSteamDouble.cs`, live `GameMod.dll` (`6a5427e1`), live `.sp` (`5884ce64`), live `.zip` (`86599664`).
- **Staged DLL:** `C:\Users\admin\staging\sign-custom-mat-clone\GameMod.dll`
  - **MD5:** `936599ca3dfea5c796c45a8763dfb9a3`
  - **SHA-256:** `424d2c6fe7e1fac3ecd6a6a5564285dc27f817a9f62c31d17ea4840f121d4235`
  - **Size:** `1,977,856` bytes (built == staged byte-identical).

### Independent Verification Results (`verify_sign_custom_mat_clone.py` — 19/19 PASS)

Log: `C:\Users\admin\staging\sign-custom-mat-clone\verify_sign_custom_mat_clone.log`
1. **§1 Build:** MSBuild Restore + Rebuild (Release) rc=0, 0 errors, only pre-existing warnings `['CS0162', 'CS0414']`.
2. **§2 Git & Source Scope:** ancestor == `1d3d239`, branch `sign-custom-mat-clone` has NO upstream remote (LOCAL ONLY), only allowed files changed, `ScreenProbe.cs`/`TextureMotionManager.cs`/`BlackSteamDouble.cs` byte-unchanged.
3. **§3 Staging & Live-Untouched Parity:** built == staged (`936599ca`), live DLL untouched (`6a5427e1`), live `.sp` untouched (`5884ce64` at both locations), live `.zip` untouched (`86599664` at both locations).
4. **§4 C# Reflection + Runtime Harness (62/62 PASS on BOTH built & staged DLLs, byte-identical):**
   - Verified all 3 Harmony patches bind cleanly to real `Assembly-CSharp.dll` (`UserLevelLoader.ExecuteCmdAssetRegisterMaterial`, `ExecuteCmdMaterialSetTexture`, `PostLoadCleanup`, private field `m_assetDatabaseAssets` type `Dictionary<Guid, UnityEngine.Object>`, exact parameter types).
   - Reproduced unfixed Frame-1 hijack (negative control → `matcen_wall_01a_basecolor`, `(2.98,0.35,4.00,10.00)`).
   - Proved fixed path protects `dataplogo`, `orange grid`, `bright antennas`, `purple grid`, `matcen`, `energycenter1`, isolates duplicate `transparent1` (`meshglass1` vs `dirty glass`), preserves `clone.name = orig.name`, leaves all stock assets unpolluted, and leaves unmodified stock Overload Cmd-11 materials, stock prefabs, `$INTERNAL$:`, and Cmd 18 materials untouched.
5. **§5 Independent `Overload_Data` + Live `.sp` Audit:** Confirmed UnityPy PPtr equality `Resources.Load == m_overbrighten[26] == ('sharedassets0.assets', 86)`, stock `_EmissionColor * 10 == (2.98, 0.35, 4.00, 10.00)`, and 54/54 Cmd-11 ordering invariant (`Cmd 29 _MainTex` first, before all `Cmd 10`).
6. **§6 Existing `[SignShader]` Probe Regression:** `verify_sign_shader_probe_harness.cs` PASS on the NEW staged DLL.

### Honest Residual Risks (What Could Still Go Wrong)

1. **Runtime Harmony dispatch via `MethodInfo.Invoke`:** `UserLevelLoader.Awake()` caches `MethodInfo` for `ExecuteCmdMaterialSetTexture` and invokes it via reflection (`L153117`). Under Mono/Harmony, detours patch the compiled method entry point so `MethodInfo.Invoke` executes the Prefix/Postfix, but final proof requires the flight log showing `[CustomMatClone] cloned=54 ...`.
2. **Newly un-hijacked textures in L1:** Fixing `orange grid` (`om_signs_01e`, 2 renderers), `bright antennas` (`om_signs_ambient_01a`, 5 renderers), `purple grid` (`om_signs_01b`, 3 renderers), and `meshglass1` (`transparent1`, 26 renderers) will make those surfaces display their true D3 textures instead of Overload's stock substitutes (`om_signs_01a_basecolor` / `dirty glass`). Visually confirm during flight that `meshglass1` windows and the 3 light-grid textures look right (not unexpectedly dark or opaque).
3. **Future `.sp` files emitting `Cmd 21`/`Cmd 19` before `Cmd 29`:** All 54/54 materials in live L1 `.sp` (and `SceneBroker.cs` by construction) emit `Cmd 29 _MainTex` first; if a custom hand-patched `.sp` ever mutated color/keywords before `Cmd 29`, those earlier writes would still hit the stock asset prior to cloning.

### Flight Verification Criteria (After Bob Verifies & Deploys)

In the post-deploy flight log (stay in Level 1 past 30 s, stand at `dataplogo` flanking the door vs `datascroll` and `datalogon` controls):
1. **New fix marker during level load:**
   ```text
   [CustomMatClone] cloned=54 stock_registered=54 protected_overbrighten=3 (matcen_wall_01a[dataplogo], om_signs_01e[orange grid], om_signs_ambient_01a[bright antennas]) protected_security=3 (om_signs_01a[matcen], om_signs_01b[purple grid], om_signs_01c[energycenter1])
   ```
2. **`[SignShader]` `when=load` AND `when=30s` MUST match for `dataplogo` (all 11 objects):**
   ```text
   [SignShader] MAT when=30s mat=matcen_wall_01a tex=dataplogo shader=Standard keywords=_EMISSION renderQueue=2000 _Mode=0.00 _ZWrite=1.00 scale=(1.000,1.000) offset=(0.000,0.000) _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00) objects=11
   ```
   Zero occurrences of `tex=matcen_wall_01a_basecolor` or `_EmissionColor=(2.98,0.35,4.00,10.00)` at 30 s.
3. **Controls unchanged:** `datalogon` (`cc_floor_01b`, 3 objects), `datascroll` (`cc_wall_04a`, 10 objects, scrolling), `energycenter1` (`om_signs_01c`, 1 object, scrolling), `datapani` (`alien_walls_02a`, 4 objects, cycling), `lwpiltop` (`alien_walls_02c`, 2 objects), `matcen` (`om_signs_01a`, 1 object, ping-pong cycling), and `[BlackSteam] doubled: 4 ...` all unaffected, with **0 NREs**.
