# Matcen Shimmer Wash-Out Fix (Nov 29, 2026)

**Status: BUILT + VERIFIED + STAGED ONLY — NOT DEPLOYED.**
**Live DLL is still the room-79 fix (`e5b62abf`); live `.sp` is still `05ea2bd8`.**
**Branch `matcen-washout-fix` is LOCAL ONLY on DarkCort — NOT pushed to origin.**
(Jason, Nov 29 ~22:56: no more pushes to the OLMod repo / his public fork.
The staged DLL + this report + the local branch are the deliverables;
Bob verifies on disk. No push was made for this job.)

## Flight / Bug Diagnosis Header

- **Log verified:** N/A — no flight log for this fix yet; the complaint is
  Jason's Nov 29 ~21:40 flight observation ("pretty washed out — more
  toward the white side instead of being purplish"). Root cause was
  proven on disk from the live `.sp` (`05ea2bd8`) + the DLL source.
- **Trigger anchor:** the matcen shimmer disc in room 77 (west wall
  x=739.3, centred (54.6, 451.2)) — the disc shimmers but reads white.
- **Control check:** pillar (unmasked but warm — fine), datapani (cool
  but masked — fine), datascroll (near-black — fine). Matcen is the
  only unmasked + cool texture, so it is the only one inverted.
- **Proven vs. Open:**
  - Proven: the DLL's fixed warm yellow `kGlowColor (1.5, 1.125, 0.1875)`
    applied unmasked inverts matcen's purple hue. Emission alone is
    (0.757, 0.337, 0.107) orange-amber (blue crushed 8× vs red); room
    77's two pale-lavender lights ([220,196,255], ~4–5.5 m away) push R
    to clip, so bright patches render (1.0, 1.0, 0.47) yellow-white.
    The `.sp` material is exonerated (dim purple `_EmissionColor
    (0.42, 0.30, 0.42)`, `_Color (0.749, 0.541, 0.75)`); the DLL
    overwrites it at Scan.
  - Proven: the fix (below) makes matcen's emission purple on disk,
    leaves pillar/datascroll effectively unchanged, and leaves the
    masked textures untouched. Verifier 63/63 PASS.
  - Open: the in-game look — only Jason's flight settles whether the
    disc now reads purple while still shimmering. The Screen Probe
    logs `_EmissionColor` at runtime if a reading is needed.

## The fix (DLL-only, no `.sp` change, no reconvert)

Base: OLMod branch `room79-poke-manager-fix`, HEAD `3db8e19` (the live
DLL `e5b62abf`). Worktree `D:\matcen-washout-wt`, branch
`matcen-washout-fix`.

In `TextureMotionManager.ApplyGlow`'s **unmasked** branch, the emission
colour is now derived from the texture's own mean, normalised so its
brightest channel equals `kGlowPeak` (1.5, `kGlowColor`'s peak):

- New helper class `GameMod/GlowColorMath.cs` — `public static float[]
  HueMatchedGlowColor(float meanR, float meanG, float meanB)` (pure,
  no Unity types) + `public const float kGlowPeak = 1.5f`. The method
  lives in its own Unity-free class (not on `TextureMotionManager`)
  because that class's type initializer constructs `UnityEngine.Color`
  fields — a call on it would pull UnityEngine in and the verifier
  harness could not run against the built DLL. `GlowColorMath` has no
  Unity static fields at all, so the harness calls the shipped method
  via reflection without loading the engine.
- New `TextureMotionManager.TryGetMeanColor(Texture, out …)` — reads
  the mean via `GetPixels32()` (the same call `BuildEmissionMask`
  already makes on the source texture). Fail-open: if the mean cannot
  be read, `ApplyGlow` falls back to `kGlowColor` (the old behaviour).
- `ApplyGlow`'s unmasked branch now calls
  `GlowColorMath.HueMatchedGlowColor(meanR, meanG, meanB)` and sets
  `_EmissionColor` from the result; the masked branch is untouched.
- `kGlowColor` is **unchanged** (1.5, 1.125, 0.1875). This is NOT a
  dim-only change — dimming `kGlowColor` does not fix the hue
  inversion (the inversion is in the channel ratios, not the
  magnitude), and the verifier would FAIL a dim-only change.
- Untouched: the mask rule's thresholds, the frame cycling, the
  ping-pong, the room-79 fix, the trapdoor/DataClaw/probe code, and
  every other manager. `GameMod.csproj` gains one line
  (`GlowColorMath.cs`); no other project file changes.

### Numbers (from the live `.sp` `05ea2bd8`, re-read by the verifier)

| texture | mean (R,G,B) | mask? | old emission | new emission | verdict |
|---|---|---|---|---|---|
| matcen | (0.5044, 0.2996, 0.5725) | unmasked (bright 31.7%, dark 5.9%) | (0.757, 0.337, 0.107) orange-amber R>G>B | (0.667, 0.235, 0.859) **purple B>R>G** | glow (1.3218, 0.7849, 1.5000), peak 1.5 |
| pillar | (0.7242, 0.5605, 0.0) | unmasked (bright 19.1%, dark 0.0%) | (1.0864, 0.6306, 0.0) | (1.0864, 0.6507, 0.0) | max diff 0.0201 (within ±0.05) |
| datascroll | (0.1235, 0.0, 0.0) | unmasked (bright 0.0%, dark 83.7%) | (0.1852, 0.0, 0.0) | (0.1852, 0.0, 0.0) | byte-identical (diff 0.0) |
| energycenter1 | (0.4078, 0.4007, 0.0740) | MASKED (bright 21.6%, dark 43.8%) | — (kMaskGlowColor) | — (kMaskGlowColor) | unaffected |
| datapani | (0.1277, 0.1143, 0.2061) | MASKED (bright 11.1%, dark 79.3%) | — (kMaskGlowColor) | — (kMaskGlowColor) | unaffected |

## Verification

New OLMod verifier `tools/verify_matcen_washout_fix.py` + harness
`tools/verify_matcen_washout_fix_harness.cs`. The converter's
`tools/verify_matcen_shimmer.py` was NOT extended — it is a Phase-2
converter verifier with stale baselines (converter 084e9c4, OLMod
2fe1ff3, live DLL 3ef926e9) and converter sections, so it cannot express
this DLL-only check. The converter verifier remains the authority for
the `.sp` / pre-render side; this one is the authority for the DLL
glow side.

The verifier: §0 preconditions (live DLL `e5b62abf`, live `.sp`
`05ea2bd8`, baseline `3db8e19`); §1 source + `.csproj` (helper is
Unity-free, `kGlowColor` unchanged, mask thresholds unchanged, frame
cycling / room-79 untouched); §2 build (MSBuild Restore + Rebuild,
Release, **0 errors, only the 2 known warnings CS0162/CS0414**); §3 DLL
strings (`GlowColorMath`, `HueMatchedGlowColor`, `TryGetMeanColor`
present; built ≠ live); §4 git scope (only the 5 intended files vs
`3db8e19`); **§5 the emission-colour check** — reads the per-texture
means from the live `.sp` with the converter's `inspect_sp_binary.py`,
re-implements the mask rule and the hue-matched glow independently in
Python, runs the harness against the REAL built DLL, and confirms
matcen is purple B>R>G peak 1.5, pillar/datascroll unchanged within
±0.05 (datascroll byte-identical), energycenter1/datapani still masked,
and the harness matches the independent Python computation within
1e-4 — plus controls (black → `kGlowColor`, pure red → (1.5, 0, 0));
§6 live `.sp` + live DLL untouched; §7 stage + harness vs the STAGED
DLL (must agree with the built DLL).

**Result: 63 PASS / 0 FAIL. ALL CHECKS PASS.**
Log: `~/workspace/flight-video/matcen-washout-fix-work/verify_matcen_washout_fix.log`
(local copy; the verifier lives in the worktree at
`tools/verify_matcen_washout_fix.py`).

Note: the first verifier run was 57 PASS / 6 FAIL — all 6 were
verifier bugs, not code bugs (a fabricated full live-DLL MD5 — the
correct one is `e5b62abfda8622bcd3efc7ef4ce0c5eb`, confirmed by the
live DLL's SHA-256 `bb1153ff…` matching the room-79 fix; marker checks
tripping on words in comments; a `kGlowColor` regex also matching
inside `kMaskGlowColor`; the "PingPong" marker spelled "ping-pong" in
the source). The verifier was fixed and re-run clean (63/0). The code
was not changed to make the verifier pass.

## Delivery (staged only — do NOT deploy yet)

- **Staged DLL:** `C:\Users\admin\staging\matcen-washout-fix\GameMod.dll`
  - MD5 `53c6d1936fda57cbf4c1634f18b971bb`
  - SHA-256 `0d1e7e6ba579bfac50eff9ac901a66f7e7d64639478baaf05b809925fd4b7222`
  - 1,964,032 bytes. Staged == built by hash; the staged DLL's harness
    output agrees with the built DLL on all 5 cases.
- **Branch:** `matcen-washout-fix`, commit `2caae3a`, on top of
  `3db8e19` (room79-poke-manager-fix). **LOCAL ONLY on DarkCort —
  not pushed.**
- **Live state (unchanged):** DLL `e5b62abf` (MD5
  `e5b62abfda8622bcd3efc7ef4ce0c5eb`, SHA-256 `bb1153ff…`), `.sp`
  `05ea2bd8`, poc `bb4d6f23`. Nothing was deployed.
- **Git scope vs `3db8e19`:** `GameMod/GlowColorMath.cs` (new),
  `GameMod/TextureMotionManager.cs` (+57/−5),
  `GameMod/GameMod.csproj` (+1 line),
  `tools/verify_matcen_washout_fix.py` (new),
  `tools/verify_matcen_washout_fix_harness.cs` (new),
  `docs/reports/matcen-washout-fix-2026-11-29.md` (this report).

## Flight check (for Jason, once Bob deploys)

- Room 77 matcen disc: reads **purple** (not white/yellow-white) and
  **still shimmers** (the frames still scroll; only the emission colour
  changed).
- Pillar, datascroll, datapani, energycenter1: unchanged (same look as
  before this fix).
- Regressions to watch: matcen shimmer motion, pillar/datapani,
  seg-8 chute, DataClaw, trapdoors, room-79 poke (all untouched by
  this change, but they share the DLL).

## Action Split Footer

- **You:** fly room 77 and say whether the disc reads purple and still
  shimmers; say whether pillar/datascroll/datapani/energycenter1 look
  unchanged.
- **Coding agent:** (none — this job is done; the next DLL job is the
  seg-87 stall fix, scoped from the pin-down report, on top of this
  branch once it lands.)
- **Muse:** deploy the staged DLL (back up the live DLL first,
  hash-verified) once Jason says go, then fetch the log and confirm
  the disc's `_EmissionColor` reads purple at runtime.
