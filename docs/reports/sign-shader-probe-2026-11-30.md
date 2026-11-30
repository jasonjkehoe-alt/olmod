# Sign shader/render probe — [SignShader] extension to ScreenProbe (Nov 30, 2026)

**Date:** Nov 30, 2026 (~00:20–00:45 CT)
**Job:** DLL-only (diagnostic probe extension), staged only. Do NOT deploy. Do NOT push (LOCAL ONLY).
**Verdict: BUILT + VERIFIED, staged.** The probe now logs, for every screen material at level load AND at 30 s, the runtime shader/render state read from the renderers' CURRENT sharedMaterials: shader name, shader keywords, renderQueue, `_Mode`, `_ZWrite`, mainTexture scale/offset, `_Color`, `_EmissionColor` — tagged `[SignShader]`, read-only by construction. Verifier 7/7 PASS (19 harness cases, byte-exact lines, built == staged). Staged DLL `a64cdb0e` at `C:\Users\admin\staging\sign-shader-probe\GameMod.dll`. Live DLL (`7b9b20b1`, black steam fix) untouched; live `.sp` (`5884ce64`) untouched.

## Flight / Bug Diagnosis Header

- **Log verified:** OLMod repo `C:\Users\admin\olmod\`, worktree `D:\sign-shader-probe-wt`, branch `sign-shader-probe`, HEAD `b1f6d0b` (code + verifier) on top of `cf9dd28` (black steam fix report) ← `c98e983` (black steam code) ← `1bc6294` (seg-87 fix). `git log` checked first; no commit reverted; branch has no upstream (LOCAL ONLY). Live GameMod.dll MD5 `7b9b20b1e4236fb3d9cf928d85c39caf` (black steam fix) at `...\Overload\olmod-0.5.14\`; live L1.sp MD5 `5884ce649e5a28706068d706c31b577e` at BOTH game locations, untouched.
- **Trigger anchor:** Jason's GO for the sign fix (Nov 29 ~22:50, "I want the sign fixed"). The rename path is EXHAUSTED — this is the pre-agreed next step from the attempt-2 report, not a new idea.
- **Control check:** The probe logs all 7 screen materials, so dataplogo (dead) is compared in the same lines against datascroll (works, red scrolling) and datalogon (works, plain static, the closest control) — plus the other four. The harness proves the formatters byte-exact on the dataplogo/datascroll/datalogon cases before any flight.
- **Proven vs. Open:** see below. Proven: the extension is built, read-only, verified on the real DLL, staged, and the old probe is intact. Open: what the runtime material actually IS — that is what the flight log's `[SignShader]` lines will say, and per-object firing over a live scene is proven only by the flight log.

## Why this probe (the rename path is dead — evidence chain)

- **Attempt 1** (`sign-fix-2026-11-29.md`): converter emitted `stockMaterial="dataplogo"` correctly; the editor ignored the non-stock value, material stayed `matcen_wall_01a`. Hypothesis then: the editor only honours stock-pool names.
- **Attempt 2** (`sign-fix-attempt2-2026-11-30.md`): converter emitted `stockMaterial="om_signs_01d"` correctly — `om_signs_01d` confirmed in the 474-name stock pool and confirmed FREE in the live .sp — and the editor ignored it too, while honouring `om_pillar_01a` for the pillar in the SAME convert. The stock-pool hypothesis is REFUTED. **The rejection is dataplogo-specific, not value-specific.** The material name is STILL `matcen_wall_01a` in the staged and live .sp (Bob verified independently on disk, both attempts).
- **The gap this probe closes** (`sign-deoverengineer-probe-2026-11-29.md`, §6 "Open"): the probes so far never logged the material's shader name, shader keywords, renderQueue, `_Mode` / `_ZWrite`, or texture scale/offset — a template-derived difference there would be invisible to every probe run so far. And they read the LOAD-TIME material objects, not the renderers' current materials, so a material swap on a renderer after load would NOT be seen.
- **Do NOT try a third material name.** The question is now WHAT the runtime material actually is, not what it is named in the .sp.

## What was done

1. **Worktree** `D:\sign-shader-probe-wt`, NEW branch `sign-shader-probe`, HEAD `cf9dd28` (NOT built on any other branch). Clean tree at start; no other files touched.
2. **Extended `GameMod/ScreenProbe.cs`** (in `GameMod.csproj` as `ScreenProbe.cs`; +330 lines, −5 comment lines replaced) — the existing probe was extended, not replaced; no new probe was written from scratch:
   - New `kSignTag = "[SignShader]"` const; new `SignShaderState` (all-string state holder) + `SignShaderMatAgg` classes.
   - New pure helpers (harness-driven from the real DLL): `ShaderKeywordsString` (null/empty → `"none"`, else comma-joined), `FmtVec2(float, float)` (`"(x,y)"`, F3 — takes floats, not a Vector2, so the harness needs no Unity engine), `FmtPropFloat(mat, name)` (`HasProperty` guard + `GetFloat`, else `"n/a"` — absence of `_Mode`/`_ZWrite` is data, not an error).
   - New `ReadSignShaderState(Material)` — the Unity-dependent read: shader name, keywords, renderQueue, `_Mode`, `_ZWrite`, `mainTextureScale`, `mainTextureOffset`, `_Color`, `_EmissionColor`. Property gets only, fail-open per field (`"n/a"` on a failed read, never an exception out of the scan).
   - New pure formatters `FormatSignShaderLine` / `FormatSignShaderMatLine` — one `[SignShader] SHADER` line per renderer object (when, obj, slot, mat, tex, shader, keywords, renderQueue, `_Mode`, `_ZWrite`, scale, offset, `_Color`, `_EmissionColor`) and one `[SignShader] MAT` line per distinct material (same fields + `objects=`).
   - New `SignShaderScan(string when)` — enumerates `UnityEngine.Object.FindObjectsOfType<Renderer>()` (the prompt's call, fully qualified — unqualified `Object` would be ambiguous between `System.Object` and `UnityEngine.Object`), filters to live-scene `sm_` objects (`go.scene.IsValid()` + `StartsWith("sm_")`), reads each renderer's CURRENT `sharedMaterials` (read-only — never `r.materials`, which would instantiate), logs the SHADER + MAT lines for every screen material (`IsScreenMaterial` — the same predicate the old probe uses, so all 7 textures are covered). `when` is `"load"` or `"30s"`.
   - New `ResampleSignShader()` — the 30 s re-read: the same scan with `when="30s"`, so a post-load material swap (or shader/state change) shows as a load-vs-30s difference.
   - Hooked in `OnLevelLoaded()` (`SignShaderScan("load")`, own fail-open try/catch, after the pixel scan) and in `PixelProbeResampler.Update` (`ScreenProbePatch.ResampleSignShader()` right after `ResamplePixels()` — SAME timer, SAME host, no second timer created; the resampler's class comment was updated to say so).
   - Header comment extended with a SIGN SHADER PROBE paragraph (why, what it logs, read-only).
   - **Left alone:** the probe expectation map (`ScreenProbe_new.cs:205`, `{ "matcen_wall_01a", "dataplogo" }`) — it still matches reality, and the verifier asserts it is byte-unchanged. No third material name was tried. The `.sp`, the poc, and the converter were not touched. The probe was NOT removed.
3. **New verifier** `tools/verify_sign_shader_probe.py` + `tools/verify_sign_shader_probe_harness.cs` (the Nov 28 runtime verifier was NOT extended: its baseline/live constants are stale — baseline `cba1120`, live DLL `52561f7f` — and its §2 read-only check bans `new GameObject`/`Destroy(` globally, which the pixel probe's resampler host has legitimately had since Nov 28; a fresh focused verifier was the honest route):
   - §1 MSBuild Restore + Rebuild (0 errors, only CS0162/CS0414).
   - §2 source markers + expectation-map-unchanged + read-only check. The read-only check is scoped precisely: after stripping `//` comments, no instantiating `.material` access (sharedMaterials scrubbed first); no `SetTexture`/`SetColor`/`EnableKeyword`/`new Material`/`mainTexture =`; no assignment to a MATERIAL's property — the ban is on a `mat.`/`material.` receiver, because the probe's own state classes assign their OWN `renderQueue` fields (`s.renderQueue = ...`, `summary.renderQueue = ...`), which a naive `.renderQueue =` ban would false-flag (verified: the 3 `.renderQueue =` occurrences in the file are all state-class fields, never a Material). `new GameObject` in code must be exactly the one pre-existing PixelProbeResampler host; `Destroy(` must be only its teardown and the blit scratch's.
   - §3 built-DLL strings (utf-16le user strings + ascii metadata names).
   - §4 git scope vs `cf9dd28` (only the 3 job files + the report may differ) + NO-UPSTREAM checks (branch has no remote configured and tracks nothing).
   - §5 staged == built; staged ≠ live `7b9b20b1`; staged not an older staged DLL; live DLL + live `.sp` untouched at both locations.
   - §6 runtime harness (19 cases: 5 K keyword-join, 4 G vec2, 3 S full SHADER lines, 2 T full MAT lines, 5 M predicate) against the REAL built DLL and the STAGED DLL (byte-identical output required).
   - §7 hook/wiring (`SignShaderScan("load")` in `OnLevelLoaded`, `ResampleSignShader()` from the resampler, StartLevelPatch + Postfix in both DLLs, attribute data naming `GameplayManager.StartLevel`).
4. **Staged** the built DLL to `C:\Users\admin\staging\sign-shader-probe\GameMod.dll` (MD5-verified copy). **STAGED ONLY. NOT deployed.**
5. **Committed locally** (NO push): `b1f6d0b` (code + verifier) on branch `sign-shader-probe`, on top of `cf9dd28`. This report is a second local commit after this report is written.

## Verifier results — VERDICT: PASS (7/7 sections)

Log: `C:\Users\admin\staging\sign-shader-probe\verify_sign_shader_probe.log` (local copy `~/workspace/flight-video/sign-shader-probe-work/verify_sign_shader_probe.log`).

| Section | Result | Detail |
|---|---|---|
| §1 build | PASS | Restore rc=0; Rebuild rc=0, no errors, warnings only CS0162/CS0414. Built DLL MD5 `a64cdb0eb968206f410fee8a811b9d7f`, SHA-256 `2363306326e956b9ca3825a73e99a1cfd44285f0dc3df1801b2aadb38f4a5352`, 1,972,736 B. Rebuilds are byte-identical within this worktree (same hash across all three verifier runs). |
| §2 source | PASS | Expectation map unchanged (all 5 pairs); `{ "matcen_wall_01a", "dataplogo" }` line present; all SignShader markers/field reads/enumeration/cadence present; [SCREEN PROBE]/[PIXEL PROBE] code intact; read-only check passes; hook attribute identical to SkyProbe's; ScreenProbe.cs in the .csproj. |
| §3 DLL strings | PASS | `[SignShader]` markers + `_Mode`/`_ZWrite`/screen names (utf-16le); SignShader/hook/resampler method + class names + `shaderKeywords`/`mainTextureScale`/`mainTextureOffset`/`renderQueue` (ascii). |
| §4 git scope | PASS | Branch `sign-shader-probe`; `cf9dd28` is an ancestor; diff touches only the 3 job files; branch has NO upstream remote and tracks nothing (LOCAL ONLY). |
| §5 staged | PASS | Staged MD5 == built MD5 `a64cdb0e`; staged ≠ live `7b9b20b1`; not an older staged DLL; live DLL `7b9b20b1` untouched; live L1.sp `5884ce64` untouched at both locations. |
| §6 harness | PASS | 19 cases (5 K, 4 G, 3 S, 2 T, 5 M) correct on the real DLL; all 3 SHADER + 2 MAT lines byte-exact, fields in order; staged DLL byte-identical harness output. HOOK attrData: `HarmonyLib.HarmonyPatch(Overload.GameplayManager,StartLevel)`. |
| §7 hook/wiring | PASS | StartLevelPatch + Postfix in BOTH DLLs; attribute names `GameplayManager.StartLevel` in both; `SignShaderScan("load")` in `OnLevelLoaded()`; `ResampleSignShader()` from the 30 s resampler (same timer/host); `FindObjectsOfType<Renderer>` + sm_ filter + sharedMaterials present. |

**Sample harness lines (byte-exact, from the real DLL):**
- `[SignShader] SHADER when=load obj=sm_0136_006 slot=0 mat=matcen_wall_01a tex=dataplogo shader=Standard keywords=_EMISSION renderQueue=2000 _Mode=0.00 _ZWrite=1.00 scale=(1.000,1.000) offset=(0.000,0.000) _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00)`
- `[SignShader] SHADER when=30s obj=sm_0057_012 slot=0 mat=cc_wall_04a tex=datascroll shader=Standard keywords=_EMISSION renderQueue=2000 _Mode=0.00 _ZWrite=1.00 scale=(1.000,1.000) offset=(0.000,0.000) _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00)`
- `[SignShader] SHADER when=load obj=sm_0060_003 slot=0 mat=cc_floor_01b tex=datalogon shader=Standard keywords=none renderQueue=2000 _Mode=n/a _ZWrite=n/a scale=(1.000,1.000) offset=(0.000,0.000) _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00)`
- `[SignShader] MAT when=load mat=matcen_wall_01a tex=dataplogo shader=Standard keywords=_EMISSION renderQueue=2000 _Mode=0.00 _ZWrite=1.00 scale=(1.000,1.000) offset=(0.000,0.000) _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00) objects=11`

## Verifier fixes during the job (disclosed — the CODE was never changed to make anything pass)

Three failures across the first two verifier runs were all bugs in my own NEW verifier's spec, not in the probe code; the probe source was not touched after the first build (the built DLL hash `a64cdb0e` is identical across all three runs):

1. **§2 `GetFloat("_Mode")` literal never appears** (run 1): the code passes the property name as a variable — `FmtPropFloat(mat, "_Mode")`, body `mat.GetFloat(name)`. The check now asserts the call sites + the body. Same for `HasProperty("_Mode")` (run 2): the guard is `mat.HasProperty(name)` inside `FmtPropFloat`.
2. **`find_repo_root` rejected worktrees** (run 1, before any section ran): it required `.git` to be a DIRECTORY, but in a linked worktree `.git` is a FILE (gitdir pointer). It now accepts either. (The Nov 28 runtime verifier has the same latent bug — it was written against the main tree.)
3. **§5 staged DLL missing** (run 1): expected — the DLL is staged between the first run and the re-run, per the established pattern.

## Proven vs. Open

**Proven:**
- The extension builds clean (0 errors, only CS0162/CS0414), is read-only by construction (sharedMaterials only; no material/texture/shader assignment; creates/destroys nothing new — the 30 s re-read reuses the pixel resampler's timer and host), and its pure logic is proven on the real DLL (19 harness cases, byte-exact lines, staged == built).
- The expectation map is unchanged and still matches reality; the old [SCREEN PROBE]/[PIXEL PROBE] code is intact; the hook is the flight-proven `GameplayManager.StartLevel` postfix.
- The staged DLL (`a64cdb0e`) is new (≠ live `7b9b20b1`, ≠ every older staged DLL) and the live DLL + live `.sp` are untouched. No push was made: branch `sign-shader-probe` has no upstream, tracks nothing, and the remote still has only `main` (verified — see below).
- The rename path is exhausted on the evidence (attempts 1 + 2 + pillar control); no third name was tried.

**Open (what the flight still has to settle):**
- WHAT the runtime material actually is: whether dataplogo's shader/keywords/renderQueue/`_Mode`/`_ZWrite`/scale/offset differ from datascroll/datalogon at load, and whether anything changes by 30 s (a post-load swap would show as a load-vs-30s difference on the same object). The flight log's `[SignShader]` lines are the evidence.
- Per-object firing over a live scene (`FindObjectsOfType<Renderer>` + sm_ filter) cannot run outside the engine — the harness proves the formatters and the wiring, the flight log proves it fires. If the log shows NO `[SignShader]` lines at all, the scan never ran (hook/enumeration failure), which is itself a finding — report the absence, do not assume the lines are there.
- The mechanism is still unproven until those lines are compared on disk. This probe does not fix the sign; it makes the runtime state visible so the fix can be chosen on evidence.

## Staged artifacts (DO NOT DEPLOY — Bob verifies, then deploys)

- Staged DLL: `C:\Users\admin\staging\sign-shader-probe\GameMod.dll`, MD5 `a64cdb0eb968206f410fee8a811b9d7f`, SHA-256 `2363306326e956b9ca3825a73e99a1cfd44285f0dc3df1801b2aadb38f4a5352`, 1,972,736 B. (Built DLL at `D:\sign-shader-probe-wt\GameMod\bin\Release\GameMod.dll`, same hash.)
- Verifier: `tools/verify_sign_shader_probe.py` + `tools/verify_sign_shader_probe_harness.cs` (branch `sign-shader-probe`). Verifier log: `C:\Users\admin\staging\sign-shader-probe\verify_sign_shader_probe.log`.
- **Do NOT deploy yet.** Bob verifies the staged DLL on disk first, then deploys and hands Jason the flight list. The flight data is what settles the mechanism.

## Flight list (for Bob + Jason, AFTER Bob deploys, in the morning)

Stand at the dataplogo faces (spots 1, 2, 4, 5, 6) and the datascroll / datalogon controls; stay in the level past 30 s so both the load and the 30 s scans fire. The log must show the `[SignShader]` lines for dataplogo vs datascroll vs datalogon (SHADER per object + MAT per material, at `when=load` and `when=30s`). Bob compares them on disk and reports what differs — in particular: shader name, keywords, renderQueue, `_Mode`, `_ZWrite`, scale/offset, and whether any line changes between load and 30 s. Regressions to watch in the same flight: [SCREEN PROBE] / [PIXEL PROBE] lines still present and unchanged in shape (the probe was extended, not replaced); matcen shimmer, pillar/datapani, seg-8 chute, DataClaw, trapdoors unaffected (nothing else in the DLL changed — the diff vs `cf9dd28` is only this probe + its verifier).

## Commits (LOCAL ONLY — no push)

- `b1f6d0b` (branch `sign-shader-probe`, local only): `GameMod/ScreenProbe.cs` (the [SignShader] extension) + `tools/verify_sign_shader_probe.py` + `tools/verify_sign_shader_probe_harness.cs`.
- (This report — second local commit on `sign-shader-probe` after this report is written.)
- **No push was made.** Verified: `git config --get branch.sign-shader-probe.remote` returns nothing, `git status -sb` shows no tracking, and `git ls-remote --heads origin` still shows only `refs/heads/main` (`b310179`, stock 0.5.14). The fork is untouched.

## Action Split Footer

- **You:** (Jason) — Nothing to fly yet; the staged DLL is NOT live. After Bob deploys it in the morning, the flight list above applies (dataplogo spots 1, 2, 4, 5, 6 + datascroll/datalogon controls, past 30 s). The sign itself is NOT fixed by this job — this probe tells us what the game actually renders, so the fix can be chosen on evidence.
- **Coding agent:** (none — this job is done; no further coder work from this report. The next step after the flight is Bob's call on what the `[SignShader]` lines show.)
- **Muse:** I will (a) commit this report locally on branch `sign-shader-probe` (no push); (b) leave the staged DLL in place (do NOT deploy — Bob verifies and deploys); (c) after the flight, fetch the log myself and compare the `[SignShader]` lines for dataplogo vs datascroll vs datalogon on disk.

---

*Report path (OLMod repo): `docs/reports/sign-shader-probe-2026-11-30.md`. Local copy: `~/workspace/flight-video/sign-shader-probe-2026-11-30.md`. Verifier: `tools/verify_sign_shader_probe.py` (+ harness). Staged DLL: `C:\Users\admin\staging\sign-shader-probe\GameMod.dll` (MD5 `a64cdb0eb968206f410fee8a811b9d7f`). Verifier log: `C:\Users\admin\staging\sign-shader-probe\verify_sign_shader_probe.log`.*
