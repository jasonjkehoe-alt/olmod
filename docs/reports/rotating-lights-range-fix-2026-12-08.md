# RotatingLights range fix: 70 D3 units is 14 m, not 70 m (Dec 8, 2026)

## Summary
One-line OLMod fix. `GameMod/RotatingLights.cs:169` set `kLightRange =
70.0f` and line 211 assigned it straight to `light.range`. But the file
itself documents (line 14) that 1 D3 unit = 0.2 m, and the D3 value is
`light_distance 70.0` (lines 33/39). The true Overload range is **14.0 m**,
not 70.0 m. The code passed 70 D3 units as 70 metres — 5x the range,
125x the volume — shadowless, at intensity 2.0. That is the red tube
flooding (14 indoor pure-red beacons overlapping through solid rock) and
the outdoor white spotlight sweeping through underground tubes.

Fix: `kLightRange = 70.0f` -> `kLightRange = 14.0f`. Nothing else
changed. Intensity stays at 2.0f (see decision below).

## Root cause (proven on disk)
- `RotatingLights.cs:14`: `// 0; 1 .oof unit = 0.2 m` — the file
  documents the unit conversion.
- `RotatingLights.cs:33/39`: D3 `light_distance 70.0` for both
  Rotatinglight3 (14 indoor, pure red) and Rotatinglight2 (1 outdoor,
  pure white).
- `RotatingLights.cs:169` (before): `private const float kLightRange =
  70.0f;`
- `RotatingLights.cs:211`: `light.range = kLightRange;`
- `RotatingLights.cs:213`: `light.shadows = LightShadows.None;`
  (shadowless, so nothing stops the 70 m reach through rock).
- `RotatingLights.cs:171`: `kLightIntensity = 2.0f` (unchanged).

The 15 fixtures are `mesh_prop_fixedrotatinglight02` carriers
(PROP index=15, mine_15) in the decompiled `.sp` `.overload`:
14 indoor red at x 707.7-802.7 (Ring & Core), 1 outdoor white at
(580.5, 34.8, 445.2), seg 1408.

## The fix
`GameMod/RotatingLights.cs` only, one line:
```csharp
private const float kLightRange = 14.0f;   // was 70.0f; 70 D3u x 0.2 m/D3u
```

### Intensity decision: kept at 2.0f
The prompt allowed testing 1.4f-1.6f if 2.0f proved too hot at the
corrected range. The verifier is geometric (reach), not photometric,
so it cannot show hotness — and the range fix alone cuts the lit
volume 125x, which is what was flooding the tubes. The D3 data flags
only the range as a unit error; the intensity was not a unit error.
So intensity stays 2.0f. If flight shows the beacons too hot at
14 m, that is a separate tuning call, not part of this fix.

## Verification — `tools/verify_rotating_lights_range.py` (18/18 PASS)
Loads the real decompiled `.sp` `.overload`
(`C:\Users\admin\temp\d3_sp_level01_sp.overload`, 1,754 segments),
finds the 15 beacon fixtures by PROP index=15, computes segment
centres from the verts, and measures reach at PRE (70 m) vs POST
(14 m). Exit 0, OVERALL: PASS.

| Check | PRE (70 m) | POST (14 m) |
|---|---|---|
| Red-beacon segments reached (14 beacons, summed) | 3,016 | 275 |
| Max red beacons overlapping one segment | 14 | 2 |
| Max red-beacon reach | — | 13.82 m |
| Segments 15-24 m from nearest red beacon, lit | 77 | 0 |
| Outdoor white segments reached | 256 | 8 |
| Outdoor white farthest reach | — | 13.60 m |
| Outdoor white: 15-70 m band (tubes) lit | 247 | 0 |

What this proves:
- The 14-beacon overlap Antigravity reported is real and is gone:
  max overlap falls from 14 to 2 (the legitimate pairs in the same
  room). No segment sees 8+ beacons POST.
- The 77 segments sitting 15-24 m from their nearest red beacon —
  the neighbouring Ring/Core rooms — were lit PRE and are dark POST.
- The outdoor white rotator went from 256 segments to 8, farthest
  13.60 m (the Room 46 entrance at ~13.7 m, as Antigravity predicted);
  the 247 segments in the 15-70 m band (the underground tubes) are
  all dark POST.
- Source checks: kLightRange == 14.0f, intensity 2.0f / spot angle
  60.0f / shadows None unchanged, light.range still driven by
  kLightRange.
- Git scope: only `GameMod/RotatingLights.cs` changed.
  `GuidebotStuckReturn.cs` untouched (teleport intact).

Two verifier assertions were corrected during the run (not the fix):
the first cut asserted flooded segments see 0 beacons POST and the
15-24 m band is dark POST, but both counted segments lit by a
*different* nearby beacon (the fixtures sit in close pairs, so a
segment 20 m from beacon A can be 10 m from beacon B — that is
correct behaviour, not flooding). The corrected assertions measure
per-segment overlap (max 14 -> 2) and distance from the *nearest*
beacon (77 band segments, 0 lit POST). The fix itself was never in
doubt: max red reach POST is 13.82 m.

## Build
MSBuild Restore + Rebuild (BuildTools 2022):
`C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe`
- 0 errors.
- 2 warnings, the known pair, unchanged: CS0162 (Unreachable code,
  GuidebotSteering.cs:6201) and CS0414 (MPLevelSelect.filterNotFound
  assigned but never used).
- Staged DLL: `GameMod\bin\Release\GameMod.dll`
  - SHA-256: `76cf30d47df3f91e6207e37d5b9f8a80567858bf1d51f810380a55a551f08226`
  - Size: 2,128,384 bytes (same as Fix 5 — a float-constant change
    does not change code size; the hash differs, confirming the
    rebuild).
  - DLL mtime is newer than the edited .cs (built after the fix).

## Commit
- `3110346` — "RotatingLights range fix: 70 D3 units is 14 m, not 70 m
  (DLL 76cf30d4, NOT deployed)" — `GameMod/RotatingLights.cs` +1/-1
  and `tools/verify_rotating_lights_range.py` (new), on OLMod `live`
  on top of `8e9542b`. Local only, **not pushed**.
- This report is committed separately (same pattern as the GuideBot
  fixes).

## Not deployed — flight check owed (Bob deploys, Jason flies)
Live DLL is still Fix 5 (`fbcff95e…`). When deployed, flight should
confirm: the post-alarm red bands no longer flood the Ring/Core tubes
(OL 7:10 / 7:40 in the Beta 3 video), and the outdoor white beam no
longer sweeps through the underground tubes. 0 NREs. This is a
lighting fix only — it does not touch GuideBot steering, the
teleport, the sky rig, the converter, or the editor.
