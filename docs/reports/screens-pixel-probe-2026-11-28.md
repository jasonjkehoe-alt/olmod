# Screens pixel probe (Nov 28, 2026) — STAGED ONLY, live untouched

**Live vs staged (first line):** the live DLL is still **754b6f9d**
(screens runtime probe, deployed Nov 28 ~14:20) and live L1.sp is still
**fcd7da23** at both locations. This job stages a NEW DLL
(**3ef926e9**) at `C:\Users\admin\staging\screens-pixel-probe\GameMod.dll`.
It does NOT deploy. Bob verifies on disk and deploys on Jason's go.

## 1. Why this probe exists

The dead-twin purple: dataplogo faces render as a purple veiny pattern
while their datascroll twins render correctly. The .sp is exonerated at
every stage (see `~/workspace/flight-video/conversion-collision.md`):
the Cmd 33 blob is the correct white-shield / red-"PTMC" image,
byte-identical to the baked PNG; the poc bundle contains no level
textures at all; the converter assigns no materials to faces; the
editor has no material/texture collision. The runtime [SCREEN PROBE]
(Nov 28 ~14:40 flight) proved texture *resolution* is fine — all 78
verdicts OK, `matcen_wall_01a` tex=dataplogo on all 11 objects — but
it read NAMES, not PIXELS.

So the purple is one of three things, and only pixels can separate
them:

- (a) the runtime texture's pixels are not the shield (substituted
  or corrupted at load);
- (b) something rewrites the texture after load;
- (c) the shader / lighting renders right pixels wrongly.

This probe reads the pixels at load and again at ~30 s, so the flight
log decides between (a), (b) and (c).

## 2. What was built

### 2.1 ScreenProbe.cs extension (+623 lines, 0 deletions)

Base: OLMod repo `C:\Users\admin\olmod\`, branch `guidebot-combined`,
HEAD **d7ae9af** (the screens runtime probe; parent cba1120, the
resource-read fix). HEAD had not moved — no newer commits to preserve.
`git diff` vs d7ae9af: `GameMod/ScreenProbe.cs` +623/−0; the existing
[SCREEN PROBE] code is byte-identical. New files: the verifier and its
C# harness (see §3).

At level start, in the same `StartLevelPatch` Postfix (identical hook
line to SkyProbe's flight-proven `[HarmonyPatch(typeof(GameplayManager),
"StartLevel")]`, the point `TextureMotionManager.Scan` runs), the probe
now also runs `PixelProbeScan()` and arms the resampler. Per screen
object, per material, it reads the material's `mainTexture` pixels:

- **Direct path:** try `GetPixels32()` first. (Unity 2017.4 has no
  `Texture.isReadable` property — see §4.2. "readable" in the log
  means "direct GetPixels32 succeeded".)
- **Blit fallback:** if the direct read throws, render the texture
  into a temporary `RenderTexture` (`Graphics.Blit`), `ReadPixels`
  into a scratch `Texture2D`, release both temporaries in a `finally`.
- **Fail-open:** a null texture, or both paths throwing, logs
  `PIXEL-UNKNOWN` (mean 0, md5 `none`, samples `none`) and never
  throws. The null check precedes any Unity call in
  `ReadTexturePixels`, so in the game a null texture returns
  PIXEL-UNKNOWN without throwing.

The probe is read-only: it uses `sharedMaterials` only, never
`SetTexture` / `SetColor` / `EnableKeyword`, never instantiates a
material, never assigns `mainTexture`. The only `GameObject` it
creates is the resampler timer host (mirroring
`TextureMotionManager`'s manager object), and the only `Destroy`
calls are that host's own teardown and the blit path's scratch
texture. No per-texture cache: pixels are read per OBJECT, so the
per-material agree check is real (two objects on the same material
with different pixels would disagree).

### 2.2 Log lines

Per object (at load):

```
[PIXEL PROBE] PIXELS obj=sm_0057_013 mat=matcen_wall_01a tex=dataplogo size=128x128 readable=True path=direct mean=(61.3,28.2,28.2,255.0) md5=29ffcdea001d0e8c79f92c7a957e56a8 samples=(49,0,0,255)|(0,0,0,255)|(0,0,0,255)|(0,0,0,255)|(0,0,0,255) verdict=PIXEL-OK
```

Per material (agree summary — all objects on one material must have
the same MD5):

```
[PIXEL PROBE] MAT mat=matcen_wall_01a tex=dataplogo objects=11 agree=True md5=29ffcdea001d0e8c79f92c7a957e56a8
```

Re-read at ~30 s (`PixelProbeResampler`, a `MonoBehaviour` on the
timer host; fires once at `Time.time - start >= 30f`, disarms on
error; re-reads the load-time records per material):

```
[PIXEL PROBE] RESAMPLE t=30s mat=matcen_wall_01a tex=dataplogo size=128x128 readable=True path=direct mean=(61.3,28.2,28.2,255.0) md5=29ffcdea001d0e8c79f92c7a957e56a8 samples=(49,0,0,255)|(0,0,0,255)|(0,0,0,255)|(0,0,0,255)|(0,0,0,255) verdict=PIXEL-OK changed=True
```

### 2.3 Verdict rule (shipped)

**PURPLE-TINT if meanB > meanG + 30 AND meanR > meanG + 20**,
otherwise PIXEL-OK (PIXEL-UNKNOWN when no pixels could be read).
See §4.1 for why this is not the prompt's literal formula.

### 2.4 Byte-order contract

The canonical MD5 is over the raw RGBA bytes in the order Unity's
`GetPixels32` returns them (row-major, bottom row first). The .sp
Cmd 33 blob is stored in exactly that order — byte-proven Nov 28
(blob == baked PNG flipped vertically, blob != PNG top-down). So the
expected MD5 is the MD5 of the .sp blob bytes directly, with no flip,
and the probe does NOT flip. Samples are reported in image terms over
that bottom-up array (center, TL, TR, BL, BR, as `SamplesString`
defines them).

Reference MD5s (computed at verify time from the live .sp, never
hardcoded — the verifier recomputes them from the live .sp Cmd 33
blobs on every run):

| texture | size | MD5 of .sp blob | mean RGBA |
|---|---|---|---|
| dataplogo | 128x128 | `29ffcdea001d0e8c79f92c7a957e56a8` | (61.3, 28.2, 28.2, 255.0) |
| datascroll | 128x128 | `a01114b74b0c4ba4a52780d58b2f4193` | (31.5, 0.0, 0.0, 255.0) |
| datalogon | 128x128 | `0d3e148ecf25a6f3ba7674d8eddb54fb` | (28.2, 40.0, 40.0, 255.0) |
| datapani | 128x128 | `945a7af57eeff3f7df7ba10466559407` | (32.6, 29.1, 52.5, 255.0) |
| lwpiltop | 128x128 | — | (98.1, 80.3, 28.9, 255.0) |
| matcen | 128x128 | — | (128.6, 76.4, 146.0, 255.0) |
| energycenter1 | 128x128 | — | (104.0, 102.2, 18.9, 255.0) |

## 3. Verification — PASS 8/8

New verifier `tools/verify_screens_pixel_probe.py` (1,663 lines) +
C# harness `tools/verify_screens_pixel_probe_harness.cs` (282 lines).
It loads the REAL built DLL and drives the SHIPPED pixel methods over
test Texture2Ds. Pre-commit run (log
`C:\Users\admin\verify_pixel_probe_precommit.log`):

```
Section results: build=PASS, source=PASS, dll=PASS, git=PASS,
staged=PASS, harness=PASS, hook=PASS, existing-probe=PASS
VERDICT: PASS
```

- **§1 build:** MSBuild 17.14.23, Restore rc=0, Rebuild rc=0, 0
  errors, only the two pre-existing warnings (CS0162 GuidebotSteering,
  CS0414 MPLevelSelect). Built DLL MD5
  `3ef926e9d23061eb1f5705a8a00cea25`, SHA-256
  `69ed4c948fe1d4dd61254fba188c1e7a9bc283706eabc4a8f3b6b124f19168ff`,
  1,287,680 B.
- **§2 source markers:** pixel methods, read paths, verdicts,
  formatters, resampler and the existing [SCREEN PROBE] markers
  present in the shipped .cs; shipped verdict rule present, the
  rejected literal formula absent; no `isReadable` use; byte-order
  contract documented, no flip in the pixel path; read-only
  (sharedMaterials only, one resampler host, Destroy only for that
  host + the blit scratch texture); hook attribute identical to
  SkyProbe's; 30 s resample delay present; ScreenProbe.cs in the
  .csproj Compile list; cycling fix (cba1120) and GlobalFog reload
  fix (43e31f0) strings present.
- **§3 built-DLL strings:** pixel-probe + screen-probe prefixes,
  verdicts, textures/materials, cycling-fix strings present
  (UTF-16LE); all probe/hook/cycling/GlobalFog method and class
  names present; SwatterFire still absent.
- **§4 git scope:** branch guidebot-combined; baselines d7ae9af,
  cba1120, 43e31f0 are ancestors of HEAD; diff vs d7ae9af touches
  only `GameMod/ScreenProbe.cs`,
  `tools/verify_screens_pixel_probe.py`,
  `tools/verify_screens_pixel_probe_harness.cs` (the report +
  .md5 sidecar are in the allowed diff for the committed run).
- **§5 staged DLL:** staged MD5 == built MD5 (3ef926e9); staged DLL
  is not an older staged DLL; live DLL untouched (754b6f9d) and live
  L1.sp untouched (fcd7da23) at both locations.
- **§6 runtime harness (36 cases on the real DLL):** 13 P
  (pixel-analysis over real .sp bytes + synthetics), 14 V2 (verdict
  rule), 1 S (SamplesString), 2 H (Md5Hex), 2 F2 (PIXELS formatter),
  2 M2 (MAT formatter), 2 R (RESAMPLE formatter). The verdict rule
  is correct on the real DLL: the 6 healthy .sp screen means ->
  PIXEL-OK, matcen -> PURPLE-TINT, pure magenta -> PURPLE-TINT.
  dataplogo MD5 from the shipped code == MD5 of the live .sp Cmd 33
  blob (`29ffcdea…`, computed at verify time, never hardcoded).
  Identical pixel arrays -> identical MD5s; path label does not
  change the analysis. SamplesString correct on the 2x2 bottom-up
  pattern. Md5Hex correct (`b"abc"` + empty -> `none`). PIXELS /
  MAT / RESAMPLE formatter lines byte-exact (OK + UNKNOWN, agree +
  mixed, changed + unchanged). The staged DLL gives byte-identical
  harness evidence.
- **§7 hook:** nested StartLevelPatch + Postfix AND
  PixelProbeResampler + Update in BOTH built and staged DLLs;
  attribute data names `GameplayManager.StartLevel` directly in
  both; probe and TextureMotionManager share the identical hook
  line; enumeration markers present. (Per-object firing over a live
  scene and the 30 s timer are proven only by the flight log.)
- **§8 existing [SCREEN PROBE] unchanged:** re-runs the existing
  screens-probe verifier's HARNESS (§6) + HOOK (§7) logic — its own
  harness source + cases, unmodified — against the NEW built DLL
  and the OLD staged DLL (754b6f9d). All 51 old probe cases correct
  on the new DLL (predicate + expected-texture + decisive-verdict +
  both full [SCREEN PROBE] lines byte-exact), and the old harness
  gives byte-identical output on the new DLL and the old staged
  DLL. The old verifier's §2 source-marker check is NOT re-run: it
  bans `new GameObject` outright, and the pixel probe legitimately
  adds one resampler timer host; this verifier's §2 supersedes it
  with the scoped allowance.

The verifier is run twice: pre-commit (PASS, above) and post-commit
(to confirm the committed state still passes).

## 4. Disclosed corrections (spec changes made during the build)

### 4.1 Verdict heuristic — the prompt's literal formula fails its own required cases

The prompt's formula was: PURPLE-TINT if meanB > meanR + 20.
Checked against the prompt's own two required cases, it fails both:

- matcen mean (128.6, 76.4, 146.0): 146 > 128.6 + 20 = 148.6 is
  FALSE — matcen would report PIXEL-OK.
- pure magenta (255, 0, 255): 255 > 255 + 20 = 275 is FALSE —
  magenta would report PIXEL-OK.

It also nearly false-flags healthy datapani (B−R = +20.0, margin
0.1). The shipped rule — **PURPLE-TINT if meanB > meanG + 30 AND
meanR > meanG + 20** — was validated against all 7 real .sp screen
means: it flags matcen (B−G = 69.6, R−G = 52.2) and magenta
(255, 255), and clears dataplogo (B−G = 0), datascroll (0),
datalogon (0), datapani (23.4), lwpiltop (−51.4) and
energycenter1 (−83.3).

### 4.2 `Texture.isReadable` does not exist in Unity 2017.4

The first Rebuild failed with one error:
`ScreenProbe.cs(568,32): error CS1061: 'Texture2D' does not contain
a definition for 'isReadable'`. Unity 2017.4 has no `Texture.isReadable`
property. The shipped code attempts direct `GetPixels32` first and
falls through to the blit path on throw; "readable" in the log means
"direct GetPixels32 succeeded". The verifier's §2 now also guards
that `.isReadable` must NOT appear in the code (it does not compile
in 2017.4).

### 4.3 ReadTexturePixels cannot be invoked outside the engine (ECall wall)

`ReadTexturePixels` itself cannot be driven by the harness — its body
calls Unity ECalls (`GetPixels32` / `Graphics.Blit` / `ReadPixels`),
and the runtime refuses to JIT a method containing ECall references
unless the caller is a Unity system module. The harness reproduces
this: invoking it with a null argument throws
`System.Security.SecurityException: ECall methods must be packaged
into a system module` at JIT time, before any of its code runs. The
harness therefore checks the method's PRESENCE only (READTEX line,
no invocation). Consequences, stated plainly:

- The blit path's SUCCESS (a real non-readable Texture2D returning
  pixels) can only be proven by the flight log — a `path=blit` line
  with real pixels.
- The null fail-open is proven by code inspection (the null check
  precedes any Unity call), and by the flight log if a null texture
  ever occurs.
- What the harness DOES prove: the pure analysis the blit path feeds
  into is correct, the shipped verdict rule flags matcen + magenta
  and clears the healthy screens, and the method the game calls is
  present in the DLL.

This is a limitation of the test environment, not of the probe — in
the game the ECalls work.

### 4.4 Verifier self-artifact: no .pyc in the git diff

The verifier's §8 imports the old screens-probe verifier, and Python
wrote `tools/__pycache__/verify_screens_runtime_probe.cpython-314.pyc`
into the working tree, which §4 (correctly) flagged as out of scope.
Fixed two ways: the stale .pyc was deleted, and the verifier now sets
`sys.dont_write_bytecode = True` before the §8 import, so it cannot
recur.

## 5. How to read the flight log

Each screen object gets one PIXELS line at load, each material one
MAT line, each material one RESAMPLE line at ~30 s. Decision tree:

- **PIXELS md5 == .sp MD5 (§2.4) and verdict PIXEL-OK, on a face
  that renders purple** -> the texture is intact at load; the purple
  is (c) shader / lighting / render-path, not the data. The fix is
  in the render path, not the conversion.
- **PIXELS verdict PURPLE-TINT at load** -> the runtime texture is
  not the shield (a); the texture itself is wrong in memory. Look
  at `path=` (direct vs blit) and at whether the MAT line agrees.
- **RESAMPLE changed=True** -> something rewrites the texture after
  load (b); compare the load-time and 30 s means/MD5s to see what it
  becomes.
- **MAT agree=False** -> two objects on the same material have
  different pixels; the failure follows the OBJECT, not the texture.
  (agree=True on all 11 dataplogo objects would say it follows the
  texture.)
- **PIXELS verdict PIXEL-UNKNOWN / path=none** -> the texture could
  not be read at all (null or both paths threw); the material has no
  pixels to render from.
- **path=blit** on a line -> that texture is non-readable in the
  build; the blit fallback supplied the pixels (its success is proven
  here, in flight).

## 6. Flight list (when Jason flies this DLL)

1. The dead right monitor in room 87 — `sm_0057_013`, dataplogo,
   matcen_wall_01a — the circled dead twin.
2. One uncircled dataplogo face: room 86 `sm_0056_013` or room 88
   `sm_0058_013`. Purple there too = the failure follows the
   texture; correct there = it follows the face.

Also still owed from the earlier list: the grab counts for the
recentered secret orbs (0/3 -> 3/3). The terrain exact-fix L1.sp
(4505d150) is still staged and must NOT deploy while Jason is testing
the screens — it would swap the live level under this test.

## 7. Live / staged state and rollback

- **Live (unchanged):** GameMod.dll MD5 `754b6f9d` in
  `olmod-0.5.14` only; L1.sp `fcd7da23` at both locations.
- **Staged (this job):** `C:\Users\admin\staging\screens-pixel-probe\GameMod.dll`,
  MD5 `3ef926e9d23061eb1f5705a8a00cea25`, SHA-256
  `69ed4c948fe1d4dd61254fba188c1e7a9bc283706eabc4a8f3b6b124f19168ff`,
  1,287,680 B. Built from OLMod guidebot-combined, on top of d7ae9af
  (the pixel-probe change; the commit hash is in the commit message).
- **Rollback:** the live DLL 754b6f9d, backup at
  `C:\Users\admin\GameMod-backups\2026-11-28_pre-screens-probe\GameMod.dll`
  (hash-verified). The probe DLL is a superset of the probe build —
  it includes the resource-read fix (cba1120), the frame-cycling
  manager, the steering fix, the variant-shader fix and the
  GlobalFog reload fix.

## 8. Earmark (standing rule)

`ScreenProbe.cs` (both [SCREEN PROBE] and [PIXEL PROBE]) stays
earmarked OPEN until the dead-twin root cause is found, fixed, and
flight-verified, then removed unless Jason says keep it. This probe
is a diagnostic, not the fix.

## 9. Next steps

- **You (Jason):** go / no-go on deploying the staged DLL
  (3ef926e9) to olmod-0.5.14, then fly the §6 list.
- **Coding agent:** none — this job is done; no further code work
  until the flight evidence lands.
- **Muse:** deploy on Jason's go (backup live 754b6f9d first,
  hash-verify after), fetch the game log himself after the flight,
  and read the [PIXEL PROBE] lines per the §5 decision tree.
