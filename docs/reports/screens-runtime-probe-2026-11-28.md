# Screens Runtime Probe — Report (Nov 28, 2026)

**STAGED ONLY — deploy needs Jason's go. Live DLL untouched (52561f7f). Live L1.sp untouched (fcd7da23).**

## Flight / Bug Diagnosis Header

- **Log verified:** dead-twin diagnosis `~/workspace/flight-video/dead-twin-diagnosis.md` (live .sp `fcd7da23`, 27,953,011 B, at both game locations; DLL `52561f7f`) + flight log `~/workspace/flight-video/output_log_2026-11-28_flight-mismatch.txt` (27,408 lines, 4 level loads). Deployed DLL verified on disk: `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`, MD5 `52561f7f8e7d0c6b509d7cabef07ee0e`.
- **Trigger anchor:** the dead-twin spots themselves (diagnosis Sec. 1): dataplogo faces render purple veiny in video spots 1, 2, 4, 5, 6 while their identical twins (datascroll, datalogon, datapani) render properly next to them. The .sp is exonerated for every dead face (right texture, right pixels, right material, right GUIDs, right colors, right UVs, right winding, counts match D3). The flight log is silent on the dead twins: zero mentions of dataplogo / datalogon / lwpiltop / matcen in any [TextureMotion] line or material/texture warning.
- **Control check:** the new verifier's runtime harness runs the SHIPPED probe logic from the real DLL against 51 cases, including the failure modes the probe must catch: a substituted texture (`matcen_wall_01a` resolving `matcen` instead of `dataplogo`) and a null texture are still ENUMERATED (match=True) and read `TEX-FAIL:substituted` / `TEX-FAIL:null`, while sky/decoy materials (`sun`, `crazy sci-fi`, `marsplanet`, `brick`) are correctly rejected (match=False). The harness can see the failure it is meant to catch; a strings-only check could not. The two full `[SCREEN PROBE]` lines (OK + TEX-FAIL) are byte-exact against the spec.
- **Proven vs. Open:**
  - Proven: the probe logs only (read-only by construction, Sec. 2 below); it hooks the same StartLevel point TextureMotionManager.Scan runs (attribute data in the compiled DLL reads `HarmonyLib.HarmonyPatch(Overload.GameplayManager,StartLevel)`); it enumerates exactly the 7 screen textures + 5 known screen materials, case-insensitively, per sm_ object and per material; the staged DLL is the cycling fix (cba1120) PLUS the probe -- one DLL, hash == rebuilt hash; live DLL and live L1.sp untouched (verified at both .sp locations).
  - Open: flight proof -- the exact log lines in Sec. 6 below must appear in the next flight log (no flight has run with this DLL yet). Per-object enumeration over a live scene cannot run outside the engine; the harness proves the predicate, the formatter and the hook that drive it, on the real DLL. The purple's root cause is still unknown -- this probe is the decisive evidence, not the fix.

## 1. The job

Add a level-load runtime probe (SKY-PROBE style) that logs what the game actually has loaded for the screen materials. Stage only, no deploy without Jason's go. Baseline: OLMod branch `guidebot-combined`, HEAD `cba1120` (the screens resource-read fix). The staged DLL must include the cycling fix (cba1120) PLUS the probe -- one DLL.

## 2. The probe (exactly one new file + one csproj line)

`GameMod/ScreenProbe.cs` (455 lines, new) + `GameMod/GameMod.csproj` (+1 line: `<Compile Include="ScreenProbe.cs" />`).

- **Hook:** Harmony postfix on `GameplayManager.StartLevel` -- the same point `TextureMotionManager.Scan` runs, by which time the level is fully loaded and the renderers/materials exist. The attribute line is identical to SkyProbe's flight-proven hook and to TextureMotionManager's: `[HarmonyPatch(typeof(GameplayManager), "StartLevel")]`. Harmony `PatchAll` picks it up automatically; no registration code was needed.
- **Scan:** `Resources.FindObjectsOfTypeAll<MeshRenderer>()`, live-scene objects only (`go.scene.IsValid()`), names starting `sm_` only, reading `sharedMaterials` only. One line per screen sm_ object (per material slot) plus one MAT summary line per distinct (material, texture) pair, plus NOT-FOUND lines for expected textures/materials with zero objects in the loaded level.
- **Coverage:** every sm_ renderer whose material's mainTexture is one of the 7 screen textures (`dataplogo`, `datalogon`, `lwpiltop`, `datascroll`, `datapani`, `energycenter1`, `matcen`) OR whose material name is one of the 5 known screen materials (`matcen_wall_01a`, `cc_floor_01b`, `alien_walls_02c`, `cc_wall_04a`, `alien_walls_02a`). The material-name match matters: if the runtime substituted a texture, the texture-name match alone would miss the face entirely.
- **Expected texture map:** `matcen_wall_01a` -> `dataplogo`, `cc_floor_01b` -> `datalogon`, `alien_walls_02c` -> `lwpiltop`, `cc_wall_04a` -> `datascroll`, `alien_walls_02a` -> `datapani` (from the live .sp inventory). Materials not in the map (the energycenter1 / matcen materials, whose stock names are not in the diagnosis) expect their own texture.
- **READ-ONLY, by construction:** the scan reads `sharedMaterials` only (never `r.materials`, which would instantiate a copy of every material -- see the Nov 21 TextureMotionManager fix comment) and never calls SetTexture / SetColor / EnableKeyword, never assigns mainTexture, never creates or destroys anything. The verifier checks this from the code (Sec. 4, Sec. 2 of the verifier). Log once per level load, not per frame. Fail-open throughout: any failure is logged and the level loads unchanged.
- **ORDER CAVEAT:** this postfix and TextureMotionManager's postfix both run on StartLevel and Harmony does not guarantee their order, so the 4 TextureMotion-touched textures (datascroll, energycenter1, pillar, datapani) may show instance / glow-modified values depending on which postfix ran first. The dead-twin textures (dataplogo, datalogon, lwpiltop) are never touched by TextureMotionManager, so their lines are order-independent. (Pillar is not a probe texture; it is listed here only because TextureMotion touches it.)

### Log format (per sm_ object)

```
[SCREEN PROBE] SCREEN <obj> slot=<i> mat=<name> shader=<shader> tex=<mainTexture.name> emissionMap=<name> _Color=<rgba> _EmissionColor=<rgba> renderQueue=<n> active=<bool> enabled=<bool> visible=<bool> emission=<bool> texSize=<WxH> expectedTex=<name> verdict=<OK|TEX-FAIL:null|TEX-FAIL:substituted> parentChain=<chain>
```

Plus, once per level load: a `LEVEL-LOAD scan start` line, one `MAT mat=... tex=... expectedTex=... verdict=... shader=... _Color=... _EmissionColor=... renderQueue=... emission=... objects=<n>` line per distinct material, a `LEVEL-LOAD screen objects found: <n> (materials: <k>, sm_ renderers scanned: <r>)` line, and `NOT-FOUND tex=<name>` / `NOT-FOUND mat=<name>` lines for expected entries with zero objects.

### Example lines (from the harness run on the real DLL)

The spot-1 dead twin as the .sp says it should be:

```
[SCREEN PROBE] SCREEN sm_0136_006 slot=0 mat=matcen_wall_01a shader=Standard tex=dataplogo emissionMap=dataplogo _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00) renderQueue=2000 active=True enabled=True visible=True emission=True texSize=128x128 expectedTex=dataplogo verdict=OK parentChain=Chunk0013/sm_0136_006
```

The same face with the runtime texture substituted (the failure the probe must catch):

```
[SCREEN PROBE] SCREEN sm_0136_006 slot=0 mat=matcen_wall_01a shader=Standard tex=matcen emissionMap=matcen _Color=(0.75,0.75,0.75,1.00) _EmissionColor=(0.42,0.42,0.42,1.00) renderQueue=2000 active=True enabled=True visible=True emission=True texSize=128x128 expectedTex=dataplogo verdict=TEX-FAIL:substituted parentChain=Chunk0013/sm_0136_006
```

## 3. Decisive-reading table (read the flight log on sight)

| Flight-log reading for `matcen_wall_01a` (dataplogo) | Meaning | Next step |
|---|---|---|
| `tex=dataplogo` and `emissionMap=dataplogo`, `verdict=OK` | Texture resolution is fine | The purple is a shader / lighting / tint effect -- look at the shader path and the light/fog on those faces |
| `tex=matcen`, `verdict=TEX-FAIL:substituted` | Texture-resolution failure (the face resolves the wrong texture) | Force-assign the correct texture at level load (DLL, same pattern as TextureMotionManager.Scan) or rebuild the material so its reference resolves |
| `tex=null`, `verdict=TEX-FAIL:null` | Texture-resolution failure (no texture resolved at all) | Same as above |
| `tex=<anything else>`, `verdict=TEX-FAIL:substituted` | Texture-resolution failure (some other texture) | Same as above; the `tex=` value names the substitute |
| No `[SCREEN PROBE]` lines at all | The probe did not fire (deploy / hook problem) | Check the DLL hash on disk first; do NOT conclude anything about the screens |

Read the same way for the other materials: `cc_floor_01b` expects `datalogon`, `alien_walls_02c` expects `lwpiltop`, `cc_wall_04a` expects `datascroll`, `alien_walls_02a` expects `datapani`. The spot-6 control: the working datalogon face in the big circular room must read `tex=datalogon verdict=OK` on `cc_floor_01b` -- if it does while a dataplogo face in the same room reads `TEX-FAIL`, the failure is per-face; if both read `OK`, the purple is a shader/lighting/tint effect, not a texture failure.

## 4. Verification -- new verifier closes the gap

New verifier: `tools/verify_screens_runtime_probe.py` (896 lines) + C# harness `tools/verify_screens_runtime_probe_harness.cs` (167 lines).
**Result: VERDICT: PASS -- 7/7 sections** (`build`, `source`, `dll`, `git`, `staged`, `harness`, `hook`).

- Sec. 1 build: MSBuild 17.14.23, Restore + Rebuild, rc=0, 0 errors, warnings only CS0162 + CS0414 (the 2 pre-existing). Built DLL MD5 `754b6f9d7e3e79df0aa977f49a6534fc`, SHA-256 `bc51b714230fd71e82bcf7da031ab30a7377d586d6fd7b865781254d035ce140`, 1,280,000 bytes. Rebuilt 4 times across the job with the identical hash (deterministic build, `Deterministic>true` in the csproj).
- Sec. 2 source: the 7 textures, 5 materials and expected-texture map parsed FROM the shipped .cs (never a copy) and equal to the diagnosis values; all required log/scan/verdict strings present; read-only proven from the code (//-comments stripped first, then no non-shared `.material`, no SetTexture/SetColor/EnableKeyword, no `new Material`, no `new GameObject`, no `mainTexture =`, no `Destroy(`); hook attribute identical to SkyProbe's flight-proven line; `ScreenProbe.cs` in the csproj `<Compile>` list; cycling-fix strings (`read += n;`, `BEGIN RUNTIME-READ LOOP`, `AttachFrames`) still present in TextureMotionManager.cs; GlobalFog strings still present in SkyFarClip.cs.
- Sec. 3 DLL: `[SCREEN PROBE]` + all 7 screen textures + all 5 screen materials + `NOT-FOUND` + `LEVEL-LOAD screen objects found` + cycling-fix strings present (utf-16le byte search); probe/hook/cycling/GlobalFog method and class names present (ascii); SwatterFire still absent.
- Sec. 4 git: branch guidebot-combined, baselines cba1120 + 43e31f0 ancestors of HEAD; diff vs cba1120 touches only the probe .cs, the csproj (+1 line), this verifier + its harness, and this report.
- Sec. 5 staged == built; live DLL 52561f7f and live L1.sp fcd7da23 untouched (L1.sp verified at BOTH locations).
- Sec. 6 harness (NEW -- the gap a strings-only check would leave): the harness loads the REAL built DLL, invokes the shipped probe's own pure methods via reflection (IsScreenMaterial / ExpectedTexture / DecisiveReading / FormatScreenLine), and proves them on 51 cases. The same run against the STAGED DLL gives byte-identical output.

### Harness evidence (real DLL, 51 cases: 31 M, 10 E, 8 V, 2 F)

| Case group | What it proves | Result |
|---|---|---|
| M (31): all 7 textures by texture name; all 5 materials by material name; the diagnosis's real pairs (dead twin matcen_wall_01a/dataplogo, working twin cc_wall_04a/datascroll, spot-6 cc_floor_01b/datalogon, alien_walls_02c/lwpiltop, alien_walls_02a/datapani, energycenter1, matcen); substituted (`matcen_wall_01a`/`matcen`) and null textures; case variants (`MATCEN_WALL_01A`/`DATAPLOGO`) | The probe enumerates exactly the screen materials, catches substituted/null textures, and is case-insensitive | All 31 correct |
| M decoys (6 of the 31): `brick`, `sun`, `crazy sci-fi`, `marsplanet`, empty/empty | Sky and non-screen materials are NOT logged | All 6 correctly False |
| E (10): expected texture per material, including `matcen_wall_01a`/`matcen` -> `dataplogo` (the map wins over the runtime texture) and unknown material + empty tex -> `?` | expectedTex stays correct even when the runtime texture is wrong | All 10 correct |
| V (8): `dataplogo`/`dataplogo` -> OK, `matcen`/`dataplogo` -> TEX-FAIL:substituted, empty/`dataplogo` -> TEX-FAIL:null, `dataplogo`/`?` -> OK | The decisive verdict reads correctly for every flight-log outcome | All 8 correct |
| F (2): the two full lines in Sec. 2 above | The exact logged text, prefix, fields and field order (mat, shader, tex, emissionMap, _Color, _EmissionColor, renderQueue) | Both byte-exact |

- Sec. 7 hook: nested `ScreenProbePatch+StartLevelPatch` type + `Postfix` method exist in BOTH built and staged DLLs; the attribute data read from the compiled DLL names the target directly: `HarmonyLib.HarmonyPatch(Overload.GameplayManager,StartLevel)` (both DLLs); probe and TextureMotionManager share the identical hook line; enumeration markers present (FindObjectsOfTypeAll + sm_ filter + sharedMaterials). Two harness-environment notes (both fixed in the verifier, not worked around): the harness's first version used .NET Core's `CustomAttributeData.GetCustomAttributesData`, which does not exist on .NET Framework -- switched to `CustomAttributeData.GetCustomAttributes`; and the staged-DLL run initially read the attribute data as `unreadable (FileNotFoundException)` because the staging dir lacked the referenced DLLs -- the verifier now copies every referenced *.dll except GameMod.dll itself next to harness.exe (58 files, incl. 0Harmony.dll + Assembly-CSharp.dll). GameMod.dll is deliberately never copied by the verifier, so Sec. 5's staged==built check stays independent.

## 5. Staged DLL (stage only -- NOT live)

- Path: `C:\Users\admin\staging\screens-runtime-probe\GameMod.dll`
- MD5: `754b6f9d7e3e79df0aa977f49a6534fc`
- SHA-256: `bc51b714230fd71e82bcf7da031ab30a7377d586d6fd7b865781254d035ce140`
- Size: 1,280,000 bytes
- Live DLL still `52561f7f8e7d0c6b509d7cabef07ee0e` at `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll` (verified by the verifier Sec. 5). Live L1.sp still `fcd7da2381e2b1c0739ae8fc6e668edb` at both locations (verified by the verifier Sec. 5). The staged DLL is the cycling fix (cba1120, staged DLL d1a91466) PLUS the probe -- one DLL.
- Build logs + harness outputs: `C:\Users\admin\staging\screens-runtime-probe\` (`build-restore.log`, `build.log`, `harness.exe`, `harness-cases.txt`, `verifier-final.log`, plus the referenced DLLs copied for the harness).

## 6. Flight check (what the next flight log must show)

After Jason's go + deploy, in `output_log.txt` on a Level 1 load:

```
[SCREEN PROBE] LEVEL-LOAD scan start (read-only: sharedMaterials only -- no material, texture or shader is changed)
[SCREEN PROBE] SCREEN sm_0136_006 slot=0 mat=matcen_wall_01a shader=Standard tex=<...> ...
[SCREEN PROBE] MAT mat=matcen_wall_01a tex=<...> expectedTex=dataplogo verdict=<...> ... objects=<n>
[SCREEN PROBE] LEVEL-LOAD screen objects found: <n> (materials: <k>, sm_ renderers scanned: <r>)
```

And read the `verdict=` field on every `matcen_wall_01a` line with the Sec. 3 table. In-game: nothing changes -- the probe logs only, so the screens must look exactly as they do on the live build (purple dead twins included). If any screen looks different, that is NOT the probe (it changes nothing) -- say so in the flight report. Also still expected in the same log (cycling fix, same DLL): `[TextureMotion] frame cycling 'datapani': 4 frames @ 0.07s (masked)` and `[TextureMotion] frame cycling 'pillar': 8 frames @ 0.07s (unmasked)`, with NO `short read` lines.

## 7. Git

- Branch: `guidebot-combined`, baseline HEAD `cba1120` (preserved, no revert; nothing newer had landed -- verified by `git log` at job start).
- Commit: on `guidebot-combined` directly on top of `cba1120`, 5 files changed (see `git log` for the hash -- the hash cannot name itself inside its own commit).
- Files: `GameMod/ScreenProbe.cs` (new, 455 lines), `GameMod/GameMod.csproj` (+1 line), `tools/verify_screens_runtime_probe.py` (new, 896 lines), `tools/verify_screens_runtime_probe_harness.cs` (new, 167 lines), `docs/reports/screens-runtime-probe-2026-11-28.md` (this report).

## 8. Diagnostic earmark (open item -- the probe is not the final state)

**DIAGNOSTIC EARMARK:** `GameMod/ScreenProbe.cs` is a diagnostic, not the proper final state. It stays open until the dead-twin root cause is found AND fixed AND verified in flight -- then the proper state is to remove the probe (delete the file + its csproj line + the verifier/harness, in a commit of its own) unless Jason says to keep it as a permanent diagnostic. Do not let it become the shipped state by being forgotten. What "proper" looks like: the dead twins render their D3 shield, the probe is gone, and the DLL contains no `[SCREEN PROBE]` lines.

## Action Split Footer

- **You:** Say go (or not) on deploying the staged DLL `754b6f9d...` to `olmod-0.5.14`; then fly Level 1 and check the flight log for the Sec. 6 `[SCREEN PROBE]` lines, and read the `verdict=` on every `matcen_wall_01a` line with the Sec. 3 table (OK = shader/lighting/tint; TEX-FAIL = texture-resolution failure). No deploy, no flight, no credentials needed from you for anything else.
- **Coding agent:** Done -- probe staged, verifier PASS 7/7, committed + pushed on guidebot-combined. Do not touch anything else (no deploy, no twin screens, no steering/GlobalFog, no converter code, no .sp, no poc).
- **Muse:** Once Jason says go, deploy the staged DLL (hash-verify `754b6f9d7e3e79df0aa977f49a6534fc` before and after the copy, back up live `52561f7f` first), then verify the flight log shows the Sec. 6 lines, read the verdicts off the Sec. 3 table, and confirm live L1.sp is still `fcd7da23` after deploy.
