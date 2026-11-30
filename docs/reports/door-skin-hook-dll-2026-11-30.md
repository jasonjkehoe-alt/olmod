# Door-skin DLL hook — staged build (Nov 30, 2026)

**Date:** 2026-11-30
**Status:** BUILT, VERIFIED, STAGED ONLY — NOT DEPLOYED, NOT PUSHED.
**Branch:** `door-skin-hook` (worktree `D:\door-skin-hook-olmod-wt`), off commit `3147715`
(branch `sign-custom-mat-clone`, the commit that produced live DLL `936599ca`).
**Update Nov 30 ~16:30 (GUID byte-order fix):** rebuilt + re-verified, staged only.
Staged DLL is now MD5 `98eb5948f38603504ee050577a19b5e9` (was `0c720e82...`);
harness 100/100 (was 82/82). See section 3b. Still NOT DEPLOYED, NOT PUSHED.
Local only; no OLMod push, ever.

## Flight / Bug Diagnosis Header

- **Log verified:** live L1 `.sp` MD5 `80ef4d5545b2507a5c9e2cc942b44b5d` (27,934,319 B, 21,132 commands)
  at both game locations; live GameMod.dll MD5 `936599ca3dfea5c796c45a8763dfb9a3`;
  decompile `~/workspace/pathfinding/Assembly-CSharp.decompiled.cs`
  (`UserLevelLoader` L152711+; `PostLoadCleanup` L152779, called L153046 + L153111;
  activation L153095-153100; `ClearAllInternalBookkeeping` L152766-152769).
- **Trigger anchor:** Jason's go Nov 30 ~15:47 ("Why don't you run it? Maybe you can have
  it all done by the time I get home."). This job is STAGED ONLY.
- **Control check:** the sign fix (`CustomMaterialCloneFix.cs`, live `936599ca`) is the
  positive control for the Harmony pattern and for the clone this hook reads; the
  sign-clone harness re-run on the NEW staged DLL (62/62 PASS) is the control that
  the sign fix still works with the door hook present.
- **Proven vs. Open:** §5 below. Headline: the hook is built and its logic is proven
  by the harness (82/82); the in-game material check stays flight-only.

---

## 1. What was built

- **Worktree & branch (LOCAL ONLY, no push):** `D:\door-skin-hook-olmod-wt`,
  branch `door-skin-hook`, branched directly from the live DLL baseline `3147715`.
- **Files added/changed:**
  - `GameMod/DoorSkinFix.cs` (new): Harmony patches + pure decision helpers.
  - `GameMod/GameMod.csproj`: added `<Compile Include="DoorSkinFix.cs" />`.
  - `tools/verify_door_skin_hook.py` + `tools/verify_door_skin_hook_harness.cs`:
    independent verifier + C# runtime/reflection harness.
  - `docs/reports/door-skin-hook-dll-2026-11-30.md`: this report.
- **Unchanged:** `CustomMaterialCloneFix.cs`, `TextureMotionManager.cs`,
  `ScreenProbe.cs`, `BlackSteamDouble.cs` (byte-unchanged vs `3147715`, verifier §2);
  live `GameMod.dll` (`936599ca`), live `.sp` (`80ef4d55`), live `.zip`
  (in-zip `.sp` `80ef4d55`, zip MD5 `752a9a71`) — all untouched, verifier §3.
  (Live .sp moved `067ddd51` -> `80ef4d55` Nov 30 ~16:15 by the separate
  matcen-hide re-apply, not by this job; see section 3b.)
- **Staged DLL:** `C:\Users\admin\staging\door-skin-hook\GameMod.dll`
  - **MD5:** `98eb5948f38603504ee050577a19b5e9`
  - **SHA-256:** `717991995214a117c32db46e09ffbdeb1896c8654657df958cfd09eeb16d50a0`
  - **Size:** `1,984,512` bytes (built == staged byte-identical).
  - Supersedes `0c720e82...` (pre-GUID-fix build, section 3b).

### How the hook works

- **When:** a Postfix on `UserLevelLoader.PostLoadCleanup`. Activation runs at
  L153095-153100 and `PostLoadCleanup` is called at L153111 — after activation, so
  door instances are active and `Object.FindObjectsOfType<DoorBase>()` sees them.
- **Sidecar:** `<level_tag>-doorskin.txt` (e.g. `d3_sp_level01-doorskin.txt`), CRLF,
  loose next to the `.sp`, read via `Mission.LoadAddonData` — the exact
  `DataReader.GetTextureMotionData` precedent (`PresetData.cs`): full-path tries
  (loose case → `FindAddonFile` reads the loose file when `ZipPath == null`) plus
  bare-filename tries (zip case: exact-name zip lookup). Level tag first, then
  mission tag, then bare `doorskin`; plus the `OLMODDIR/doorskin.txt` fallback.
  Format (implemented exactly as pinned):
  ```
  DOORSKIN_DATA
  9
  444.54,51.09,530.41|PTMC Covert D|FACTORY1|<guid-hex>|metalbeam_01,metalbeam_01a,stripewarning_01
  ```
  One line per native D3 door with route=stock (L1: 9 — 2 Covert D + 7 Covert 1).
  Fields: `x,y,z|D3 type|Overload prefab|clone GUID hex|stock1,stock2,...`
  (stock list = the type's `skin_materials` from `D3_DOOR_TABLE`, in table order).
- **Clone source:** the hook builds NO materials. The converter emits per D3 type
  Cmd 11 (register the base stock material under the deterministic GUID) + Cmd 33
  (embed the D3 texture) + Cmd 29 (`_MainTex`); under the live clone fix the first
  Cmd 29 clones the stock into `m_assetDatabaseAssets[guid]`, and this hook reads
  the clone from there (via the snapshot — see §2).
- **Per door:** `DoorBase` sits on the assembly child (`_frame` / `alien_door_02a` /
  `om_door_hatch_01a`); its parent is the door root (sanity: root GO name starts
  with `entity_DOOR_`; if the parent hop doesn't yield one, falls back to the
  `DoorBase`'s own GO position). The root position must match a sidecar entry
  within **0.05 m**, else the door is skipped + counted.
- **Per renderer:** `root.GetComponentsInChildren<MeshRenderer>(includeInactive: true)`.
  Skip if the renderer GO is named `_automap`; skip if `sharedMaterial` is null
  (the factory1 null slot); skip if the material is `alien_door_01_glow`
  (checked BEFORE the stock-list test, so glow stays untouched even if the
  sidecar lists it as a stock material); skin only if the material is in the
  entry's stock list, by per-renderer `renderer.sharedMaterial = clone` —
  NEVER a `sharedMaterials` array write (which is what would write into the
  factory1 null slot).
- **Log:** one concise `[DoorSkin]` line per level load
  (`doors= matched= unmatched= missing_clone= skinned= skipped_automap=
  skipped_null= skipped_glow= skipped_other= types=[...]`). Fail-open
  try/catch everywhere; no sidecar / bad header / 0 entries / no match /
  missing clone → stock doors, nothing thrown.
- **Clone GUIDs** (`_det_guid_bytes`, uuid5 namespace
  `d3a0b000-0000-5000-8000-000000000000`):
  - `door_skin:PTMC Covert D` → `f016ff75-b1b2-5090-8398-f6dabfa35150`
  - `door_skin:PTMC Covert 1` → `1f3e8d03-15b4-5314-baee-2d74c773b939`

## 2. Deviation from the pinned spec (one, forced by the decompile)

The spec says the Postfix should read the clone from the injected
`___m_assetDatabaseAssets`. **That cannot work as written:** `PostLoadCleanup`'s
body calls `ClearAllInternalBookkeeping()` (L152766), which does
`m_assetDatabaseAssets.Clear()` (L152769) — so by the time ANY Postfix runs, the
injected dictionary is EMPTY, and the clone (referenced nowhere else — the
converter emits no Cmd 10 on doors) is unreachable. This was verified in the
decompile, not assumed.

The fix, kept as small as possible: a **Prefix on the SAME method**
(`SnapshotClonesPatch`) snapshots the Material entries out of
`___m_assetDatabaseAssets` into a static dictionary BEFORE the original body
clears it; the Postfix (`ApplyDoorSkinsPatch`) does the skinning from that
snapshot and clears it in a `finally`. The Postfix remains the skinning point,
the timing is unchanged, no other method is hooked, and the sign fix's own
`PostLoadCleanup` hook is a Prefix for the same structural reason. The harness
explicitly asserts the Prefix injects `___m_assetDatabaseAssets`, and the
verifier's §5 source-shape guard asserts the snapshot is present.

No other deviation. In particular: the sidecar read uses `Mission.LoadAddonData`
(the `GetTextureMotionData` precedent) rather than a bare `FindAddonFile` call —
`LoadAddonData` IS the precedent function and internally calls `FindAddonFile`
for the loose case; a bare `FindAddonFile` alone would miss the zip case.

## 3. Verification (`tools/verify_door_skin_hook.py` — 24/24 PASS)

Log: `C:\Users\admin\staging\door-skin-hook\` (`build.log`, `build-restore.log`,
`harness-output.log`); sample sidecar
`C:\Users\admin\staging\door-skin-hook\d3_sp_level01-doorskin.txt`.

1. **§1 Build:** MSBuild Restore + Rebuild (Release) rc=0, 0 errors, only
   pre-existing warnings `['CS0162', 'CS0414']`.
2. **§2 Git & Source Scope:** ancestor == `3147715`, branch `door-skin-hook` has NO
   upstream remote (LOCAL ONLY), only the 4 allowed files changed,
   `CustomMaterialCloneFix.cs` / `TextureMotionManager.cs` / `ScreenProbe.cs` /
   `BlackSteamDouble.cs` byte-unchanged.
3. **§3 Staging & Live-Untouched Parity:** built == staged DLL (`98eb5948…`,
   `1,984,512` B), distinct from live; live DLL untouched (`936599ca`); live
   `.sp` untouched (`80ef4d55` at both locations); live `.zip` in-zip `.sp` ==
   `80ef4d55` at both locations (zip MD5 `752a9a713433a32d98cc7312aeeb07f8`).
4. **§4 C# Reflection + Runtime Harness (100/100 PASS on BOTH built & staged DLLs,
   byte-identical output):** both patch classes bind to real
   `Assembly-CSharp.dll` (`PostLoadCleanup` resolves; Prefix injects
   `___m_assetDatabaseAssets` as `Dictionary<Guid, UnityEngine.Object>`);
   sidecar parsing (valid 9-entry L1 sample, bad header/count, malformed lines,
   null/empty, LF-only); GUID resolution for both types; position matching
   (exact, 0.04 m in, 0.06 m out); `_automap` / null-slot / glow untouched
   (glow skipped even when listed in the stock list); snapshot + clone
   resolution; `FormatSummaryLine` exact match; mock 9-door test (69 renderers
   skinned — 6 factory1 + 63 alien2; 9 automap, 2 null-slot, 14 glow skipped;
   every skinned renderer holds exactly its type clone by `ReferenceEquals`);
   fail-open without the sidecar (0 doors processed). Plus 18 new real-sidecar
   checks (Nov 30 GUID fix, section 3b): the REAL raw-hex sidecar parses to
   Guids EQUAL to new Guid(.sp Cmd 11 raw bytes) for both types, both resolve
   against a loader-keyed snapshot, and the OLD new Guid(hexString) form is
   proven NOT equal for both types.
5. **§5 Sample Sidecar + Source-Shape Guards:** GUIDs match `_det_guid_bytes`;
   sample sidecar is CRLF with header + count 9 + 9 entries; source assigns
   per-renderer `sharedMaterial` only (no `sharedMaterials` array write
   anywhere); `_automap` + glow guards + plural renderer fetch present.
6. **§6 Regression:** existing sign-clone harness **62/62 PASS** on the NEW
   staged DLL (`CustomMaterialCloneFix` intact).

## 3b. GUID byte-order fix (Nov 30 ~16:30 -- this rebuild, staged only)

### The bug (verified on disk by the coordinator, then re-proven here)

The staged .sp's Cmd 11 door-clone GUIDs (raw bytes) match the sidecar hex
exactly -- but the DLL's `new Guid(hexString)` did NOT equal the loader's
`new Guid(rawBytes)`, so TryResolveClone would have failed for all 9 doors
and no skin would have applied in-game.

- Real sidecar (converter track,
  `level-history/2026-11-30_door-skin-hook-staged/d3_sp_level01-doorskin.txt`):
  Covert D `75ff16f0b2b190508398f6dabfa35150`, Covert 1
  `038d3e1fb4151453baee2d74c773b939` (raw `_det_guid_bytes` as hex, no dashes).
- Staged .sp (`31682f33300d2aea62f08233622d38b1`, 28,065,687 B): each 16-byte
  sequence occurs exactly 2x in the file (Cmd 11 raw bytes) -- re-verified
  on disk in this job, not assumed.
- Loader Guid (`new Guid(byte[])` on those bytes): Covert D
  `f016ff75-b1b2-5090-8398-f6dabfa35150`, Covert 1
  `1f3e8d03-15b4-5314-baee-2d74c773b939` (.NET ToString form -- first 4 +
  next 2 + next 2 bytes little-endian).
- OLD DLL Guid (`new Guid("75ff16f0...")` on the hex string): Covert D
  `75ff16f0-b2b1-9050-...`, Covert 1 `038d3e1f-b415-1453-...`. DIFFERENT.
  Dictionary lookup fails.
- Why the harness missed it: it used the .NET-form GUIDs (with dashes,
  `f016ff75-b1b2-...`) in its sample sidecar, so its "GUIDs resolve" test
  was circular -- it never tested the real raw-hex sidecar against
  loader-constructed Guids.

### The fix (DLL side only -- sidecar format unchanged)

`GameMod/DoorSkinFix.cs` ParseSidecar now calls a new helper
`TryParseGuidBytes(fields[3], out guid)`: a 32-char hex string is parsed
into a 16-byte array (each pair of hex digits = one byte, in order) and
constructed as `new Guid(byte[])` -- exactly the loader's Guid for the
same .sp bytes. The dashed .NET form is still accepted via
`new Guid(string)` (backward compat for sample/older sidecars); both forms
yield the same Guid. Bad hex / short / null returns false and the line is
skipped, as before (fail-open). Nothing else in DoorSkinFix.cs changed;
`CustomMaterialCloneFix.cs`, `TextureMotionManager.cs`, `ScreenProbe.cs`,
`BlackSteamDouble.cs` are byte-unchanged vs `3147715` (verifier section 2).

### Verification (this rebuild)

- Harness now 100/100 (was 82/82): the 82 previous tests all still pass,
  plus 18 new real-sidecar checks -- the REAL sidecar (raw hex, embedded
  verbatim in the harness) parses to 9 entries whose Guids EQUAL the
  loader Guids for both types, both resolve via TryResolveClone against a
  loader-keyed snapshot, and the OLD `new Guid(hexString)` form is proven
  NOT equal for both types (documents the bug). Positions parse exactly.
- Verifier `tools/verify_door_skin_hook.py` 24/24 PASS on the rebuilt DLL;
  sign regression harness 62/62 PASS on the new staged DLL.
- New staged DLL: MD5 `98eb5948f38603504ee050577a19b5e9`, SHA-256
  `717991995214a117c32db46e09ffbdeb1896c8654657df958cfd09eeb16d50a0`,
  1,984,512 B (built == staged byte-identical). Supersedes `0c720e82...`.
- Live untouched: DLL `936599ca`, .sp `80ef4d55` at both locations, zips
  `752a9a71` at both (in-zip .sp `80ef4d55`). NOTE: live .sp moved
  `067ddd51` -> `80ef4d55` on Nov 30 ~16:15 by the SEPARATE matcen-hide
  re-apply (post-convert patch, not this job); the verifier's live-.sp
  constant was updated to the current live value so section 3 guards the
  live state as it is now.

## 4. Integration note

The converter track is generating the real sidecar + the `.sp` material build
(Cmd 11 + Cmd 33 + Cmd 29 per D3 type) in parallel from the same pinned spec.
**The final end-to-end verifier run (`tools/verify_first_door.py` V0–V6) happens
after both tracks land** — it is not part of this job. This DLL is staged only;
it has never been copied to either game location and must not be deployed until
Bob's deploy call, after the end-to-end verifier passes.

## 5. Proven vs. open

### Proven (this job)

- The hook builds cleanly on the live DLL baseline and stages byte-identical
  (built == staged, `98eb5948…`).
- Both Harmony patches bind to the real `UserLevelLoader.PostLoadCleanup`;
  the clone-snapshot Prefix exists because the decompile proves the Postfix
  alone would see an empty asset dictionary (L152769).
- The pure decision logic is proven by the harness on the real compiled DLL:
  parsing, GUIDs, tolerance, all three skip guards, clone resolution, summary
  format, and the 9-door mock (69 skinned / 25 skipped, all guards holding).
- The parsed Guids from the REAL raw-hex sidecar EQUAL the loader Guids
  (`new Guid(.sp Cmd 11 bytes)`) for both types and resolve against a
  loader-keyed snapshot (harness 100/100) -- the Nov 30 byte-order bug is
  closed on disk; the in-game material check stays flight-only.
- The sign fix is intact on the new DLL (62/62 regression).
- Live DLL / `.sp` / `.zip` untouched at both game locations.

### Open (flight settles these — not this job)

- **The in-game material check.** The harness proves the logic, not the render:
  whether `covertd` / `D_1top` look right on the factory1 / alien2 UVs, whether
  the factory1 travel gap looks wrong in the eye, and whether the glow panels
  (left stock) look right — only Jason's flight settles those.
- **The `[DoorSkin]` log line in a real load** (expected shape:
  `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69
  skipped_automap=9 skipped_null=2 skipped_glow=14 skipped_other=0
  types=[PTMC Covert D, PTMC Covert 1]` — the unmatched 1 is the OM_EXIT
  GuideBot door, which is not in the sidecar).
- **The sign-fix DLL flight check is still owed** (`[CustomMatClone] cloned=54`)
  — the door hook builds on that DLL, so confirming it before stacking the
  door hook is the safe order (per the first-door build report §6.6).
- **End-to-end verifier V0–V6** (converter track + this DLL, after both land).

---

## Action Split Footer

- **You (Jason):** no action needed for this job — the DLL is staged, not live.
  When the end-to-end verifier passes and Bob calls the deploy, fly the flight
  check in the first-door build report §6.4 (first door slides +X with the D3
  Covert D texture; Covert 1 doors 4-way split with the D3 texture; SRAD still
  needs the key; 0 NREs; log must show the `[DoorSkin]` summary line).
- **Coding agent (converter track):** the real sidecar + `.sp` material build
  are yours — the GUIDs above and the sidecar format in §1 are the contract.
  Do NOT touch: the trapdoor code, the grate/barrel Destroyables, the sign fix,
  or the OLMod remote (local-only; no pushes).
- **Muse:** once the converter track lands, run `tools/verify_first_door.py`
  V0–V6 against the staged `.sp` + this staged DLL on disk (sidecar +
  material build + hook presence + sky gate) before handing Jason the flight
  list; fetch the game log myself after he flies and check the first-door
  behavior against §6.4.

---

*Staging artifacts (not in the repo): `C:\Users\admin\staging\door-skin-hook\` —
`GameMod.dll` (staged), `harness.exe`, `sign_regression_harness.exe`,
`d3_sp_level01-doorskin.txt` (sample sidecar), `build.log`,
`build-restore.log`, `harness-output.log`. Committed in worktree
`D:\door-skin-hook-olmod-wt` (branch `door-skin-hook`, local only): the hook,
the verifier + harness, this report.*
