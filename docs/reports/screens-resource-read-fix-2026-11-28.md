# Screens Frame-Resource Read Fix — Report (Nov 28, 2026)

**STAGED ONLY — deploy needs Jason's go. Live DLL untouched (52561f7f).**

## Flight / Bug Diagnosis Header

- **Log verified:** flight log `~/workspace/flight-video/output_log_2026-11-28_flight-mismatch.txt` (27,408 lines, 4 level loads in one launch, live DLL 52561f7f, OLMod HEAD faf514a). Deployed DLL verified on disk: `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`, MD5 52561f7f8e7d0c6b509d7cabef07ee0e.
- **Trigger anchor:** first failure in the log, L12643: `[TextureMotion] frame resource short read: 'GameMod.Resources.pillar_frame1.png' (0/3175)`, followed L12644 by `[TextureMotion] frame cycling 'pillar': frame 1 failed to load - scroll-only fallback`. Same pair repeats for datapani at L13339–L13340 (`(0/5166)`). The manager started in all 4 plays (L13354, L15352, L23905, L26327: `started: 3 entr(ies), 18 material(s) scrolling.`).
- **Control check:** the new verifier's runtime harness runs the OLD loop (no `read += n`) against the real built DLL as a control — it reproduces the flight symptom exactly: read=0 for all 10 frames (short read (0/N)). The same harness with the fixed loop reads all 10 frames fully. The harness can see the bug it is meant to catch; the old verifier could not (it only checked byte-presence + frame-index sim).
- **Proven vs. Open:**
  - Proven: root cause is the missing `read += n` in `LoadFrameTexture` (`GameMod/TextureMotionManager.cs`); the loop read at offset 0 forever, so the `read != bytes.Length` check always failed with read stuck at 0 even though the stream length was correct (3175 / 5166) and the resource exists. The fix reads every frame fully from the real DLL manifest (byte counts + MD5s + 128x128 PNG decode, §7 below). Build is clean (0 errors, only the 2 pre-existing warnings CS0162/CS0414). Staged DLL hash == rebuilt DLL hash. Live DLL and live L1.sp untouched.
  - Open: flight proof — the exact log lines in §6 below must appear in the next flight log (no flight has run with this DLL yet). Unity's `ImageConversion.LoadImage` itself cannot run outside the engine; the verifier proves the LoadImage-equivalent instead (the exact bytes the fixed loop reads decode as valid 128x128 PNGs).

## 1. The bug

`LoadFrameTexture` (`GameMod/TextureMotionManager.cs`, ~L534) opened the embedded frame PNG via `Assembly.GetExecutingAssembly().GetManifestResourceStream`, allocated `byte[stream.Length]`, then ran:

```csharp
int read = 0;
while (read < bytes.Length)
{
    int n = stream.Read(bytes, read, bytes.Length - read);
    if (n <= 0)
        break;
}
```

`read` is never incremented, so the loop always reads at offset 0, `read` stays 0, and the check `read != bytes.Length` always fails — logging `short read (0/N)` and returning null. `AttachFrames` then fails open to scroll-only. In the flight log: 28 short-read lines, all `(0/N)`; 0 lines showing successful cycling. The scrolls worked in-game (datascroll 40x, energycenter1 4x, pillar 12x); the cycling never ran.

## 2. The fix (exactly +12 lines, one file)

`GameMod/TextureMotionManager.cs`, `LoadFrameTexture` only:

- Added the missing `read += n;` in the loop.
- Added a defensive guard before the loop: `if (stream.CanSeek && stream.Position != 0) stream.Position = 0;` — a fresh manifest stream starts at 0, so this is a no-op in practice; it exists so a non-zero stream start could never again masquerade as a short read. (The flight symptom is fully explained by the missing increment alone; the guard covers the "first Read returns 0" branch the prompt asked about.)
- The loop is delimited by `BEGIN/END RUNTIME-READ LOOP` markers and mirrored verbatim in the harness; the verifier fails if the two drift apart.
- Nothing else changed: no twin screens, no GuidebotSteering.cs, no SkyFarClip.cs/GlobalFog, no converter code, no .sp, no poc, no other DLL behaviour. The fail-open short-read logging is retained.

Full diff (`git diff GameMod/TextureMotionManager.cs`, +12/-0):

```diff
@@ -545,12 +545,24 @@ namespace GameMod
                     byte[] bytes = new byte[stream.Length];
                     int read = 0;
+                    // Fix Nov 28: the old loop never did 'read += n',
+                    // so read stayed 0 and every frame failed with a
+                    // spurious short read (0/N) -- see flight log
+                    // output_log_2026-11-28_flight-mismatch.txt (28x).
+                    // The Position guard is defensive: a fresh manifest
+                    // stream starts at 0, but if one ever did not, the
+                    // first Read would return 0 and look identical.
+                    // BEGIN RUNTIME-READ LOOP (mirrored verbatim in tools/verify_screens_resource_read_harness.cs -- keep in sync; the verifier checks)
+                    if (stream.CanSeek && stream.Position != 0)
+                        stream.Position = 0;
                     while (read < bytes.Length)
                     {
                         int n = stream.Read(bytes, read, bytes.Length - read);
                         if (n <= 0)
                             break;
+                        read += n;
                     }
+                    // END RUNTIME-READ LOOP
                     if (read != bytes.Length)
```

## 3. Verification — new verifier closes the gap

New verifier: `tools/verify_screens_resource_read.py` (+ C# harness `tools/verify_screens_resource_read_harness.cs`).
**Result: VERDICT: PASS — 7/7 sections** (`build`, `source`, `dll`, `git`, `staged`, `sim`, `runtime`).

- §1 build: MSBuild 17.14.23, Restore + Rebuild, rc=0, 0 errors, warnings only CS0162 + CS0414 (the 2 pre-existing).
- §2 source: AnimatedDefs parsed from the shipped .cs (datapani=4, pillar=8), kFrameInterval 0.07 s, `read += n;` present, Position guard present, GlobalFog strings present in SkyFarClip.cs.
- §3 DLL: frame-cycling + GlobalFog strings present, SwatterFire absent, all 10 embedded frame PNGs byte-present in the DLL.
- §4 git: branch guidebot-combined, baselines faf514a + 43e31f0 ancestors of HEAD; diff vs faf514a touches only the .cs, the new verifier, the harness, and this report.
- §5 staged == built; live DLL 52561f7f and live L1.sp fcd7da23 untouched.
- §6 sim (kept from the old verifier): datapani visits [0,1,2,3], pillar [0..7], each held 0.07 s; frame 0 MD5 == bundle texture for both; mask MASK on all datapani frames, UNMASKED on all pillar frames; scroll+cycle compose (pillar t=0.36 s: frame 5, offset 0.928); static screens untouched.
- §7 runtime read (NEW — the gap that let this bug ship): the harness loads the REAL built DLL, opens each frame via `GetManifestResourceStream`, and reads it with the shipped loop verbatim (verifier checks the loop text is identical in .cs and harness). Control first: the old loop reproduces read=0 for all 10 frames. Then the fixed loop:

### Runtime-read evidence (fixed loop, real DLL manifest)

| Resource | Stream length | Bytes read | MD5 of bytes read | Decodes |
|---|---|---|---|---|
| `GameMod.Resources.datapani_frame1.png` | 5166 | 5166 | f1c9e5fd7b932b73f3e4850b47920104 | 128x128 PNG, yes |
| `GameMod.Resources.datapani_frame2.png` | 5190 | 5190 | 7959d51df40f36ed60c0eddfdd319895 | 128x128 PNG, yes |
| `GameMod.Resources.datapani_frame3.png` | 4678 | 4678 | 3c5e2204133c94362797809b282f9b50 | 128x128 PNG, yes |
| `GameMod.Resources.pillar_frame1.png` | 3175 | 3175 | 0ca6bd57e48c86c79508db0516e2708e | 128x128 PNG, yes |
| `GameMod.Resources.pillar_frame2.png` | 2960 | 2960 | c5cabbaab7bd2d76aab4e1862117e334 | 128x128 PNG, yes |
| `GameMod.Resources.pillar_frame3.png` | 3090 | 3090 | 220e15755f0a711b791801666b09b06d | 128x128 PNG, yes |
| `GameMod.Resources.pillar_frame4.png` | 2999 | 2999 | fc43f12cf468e390819c0ddd5fab3ded | 128x128 PNG, yes |
| `GameMod.Resources.pillar_frame5.png` | 3028 | 3028 | d45c931ec8c9a22953dc6e978fa1ba12 | 128x128 PNG, yes |
| `GameMod.Resources.pillar_frame6.png` | 3174 | 3174 | 7e701bfc7c07fb7b41dac5655f1885c0 | 128x128 PNG, yes |
| `GameMod.Resources.pillar_frame7.png` | 3061 | 3061 | 35261a4edf0a7bd8b3e6ef5fe4fbfeec | 128x128 PNG, yes |

Every MD5 equals the source PNG in `GameMod/Resources/` (and the probe frames). The bytes the fixed loop reads decode as valid 128x128 PNGs — the LoadImage-equivalent proof (Unity's `ImageConversion.LoadImage` cannot run outside the engine, so the verifier decodes the exact bytes instead). The same fixed-mode run against the STAGED DLL gives identical per-frame evidence.

Note: the first staged DLL of this job (MD5 ab7f60b5a0f5547a50b0943fef50a6f3) was superseded before the final verifier run — a comment-only repositioning in the .cs changed the DLL hash (PDB GUID in the debug directory), so the DLL was re-staged from the final build. The staged hash below is from the final source.

## 4. Staged DLL (stage only — NOT live)

- Path: `C:\Users\admin\staging\screens-resource-read-fix\GameMod.dll`
- MD5: `d1a91466bc99a03a7708d9e793fa130a`
- SHA-256: `e3d41e5c4df455e8070ee9e92a06f8716707f674edd48104f628dadc32432bf3`
- Size: 1,273,856 bytes
- Live DLL still `52561f7f8e7d0c6b509d7cabef07ee0e` at `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll` (verified by the verifier §5). Live L1.sp still `fcd7da2381e2b1c0739ae8fc6e668edb`.
- Build logs + harness outputs: `C:\Users\admin\staging\screens-resource-read-fix\` (`build-restore.log`, `build.log`, `harness.exe`, `harness-buggy/`, `harness-fixed/`, `harness-staged/`).

## 5. Git

- Branch: `guidebot-combined`, baseline HEAD `faf514a` (preserved, no revert; nothing newer had landed).
- Commit: on `guidebot-combined` directly on top of `faf514a`, 4 files changed, +1102/-0 (see `git log` for the hash — the hash cannot name itself inside its own commit).
- Files: `GameMod/TextureMotionManager.cs` (+12/-0), `tools/verify_screens_resource_read.py` (new), `tools/verify_screens_resource_read_harness.cs` (new), `docs/reports/screens-resource-read-fix-2026-11-28.md` (this report).

## 6. Flight check (what the next flight log must show)

After Jason's go + deploy, in `output_log.txt` on a Level 1 load:

```
[TextureMotion] frame cycling 'datapani': 4 frames @ 0.07s (masked)
[TextureMotion] frame cycling 'pillar': 8 frames @ 0.07s (unmasked)
```

And ZERO lines matching `short read` or `failed to load - scroll-only fallback` anywhere in the log. In-game: the datapani screens cycle through 4 frames and the pillar screens through 8 frames (instead of sitting on static frame 0 / scroll-only). Scrolls unchanged (datascroll 40x, energycenter1 4x, pillar 12x). Static twin screens (dataplogo/datalogon/lwpiltop) unchanged by construction — separate scope decision, still Jason's call.

## Action Split Footer

- **You:** Say go (or not) on deploying the staged DLL `d1a91466...` to `olmod-0.5.14`; then fly Level 1 and check the two `frame cycling` lines above are in the log with no `short read` lines, and eyeball the datapani + pillar screens actually cycling. No deploy, no flight, no credentials needed from you for anything else.
- **Coding agent:** Done — fix staged, verifier PASS 7/7, committed + pushed on guidebot-combined. Do not touch anything else (no deploy, no twin screens, no steering/GlobalFog).
- **Muse:** Once Jason says go, deploy the staged DLL (hash-verify `d1a91466bc99a03a7708d9e793fa130a` before and after the copy, back up live `52561f7f` first), then verify the flight log shows the §6 lines and no short-read lines, and confirm live L1.sp is still `fcd7da23` after deploy.
