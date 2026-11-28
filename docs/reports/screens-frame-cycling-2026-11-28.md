# OLMod Screens Frame-Cycling — Report (Nov 28, 2026)

## Flight / Bug Diagnosis Header

- **Log verified:** OLMod branch `screens-frame-cycling`, HEAD `524afcd` (includes GlobalFog reload fix `43e31f0` + GuideBot seg-8 steering fix; the prompt's `43e31f0` baseline is an ancestor — HEAD moved, nothing reverted). Built + staged DLL MD5 `09942743f05a9af72c4bd3cac5dd2bdd`, SHA-256 `facc8636e7a66fbe3c7b57f5210a21796ff4604cce1d8b1e550b5c386218d9b9`, 1,271,808 bytes. Verifier `tools/verify_screens_frame_cycling.py` — **VERDICT: PASS, all 6 sections**.
- **Trigger anchor:** Prompt `~/workspace/screens/screens-frame-cycling-prompt.md` — datapani (4 frames @ 0.07 s) + pillar (8 frames @ 0.07 s) frozen in Overload; video-problems fix (converter HEAD d09ade9) left these two + matcen as the remaining screen gaps.
- **Control check:** Independent re-run of `probe_video_oaf5.py` reproduced the Nov 28 OAF walk exactly — datapani v2, 4 frames, consumed 52645/52645, frame 0 MD5 `56a45341…` == emitted `datapani.png` (pixel-equal); pillar v2, 8 frames, consumed 221136/221136, frame 0 MD5 `1a364082…` == emitted `pillar.png`. Mask stats re-measured from the PNGs match the Nov 21 header numbers (pillar 19.1% >= 450, 0.0% dark).
- **Proven vs. Open:**
  - Proven: mechanism needs no converter change (Phase 0 gate passed); DLL builds clean (only CS0162 + CS0414); all 10 embedded frame PNGs are byte-present in the built DLL; the cycling rule is driven in the verifier from the shipped constants (datapani [0,1,2,3], pillar [0..7], 0.07 s dwells, periods 0.28 s / 0.56 s); scroll + static screens + emission untouched by construction and by check; live DLL `de90eca8` untouched; live L1.sp is `fcd7da23` (see below — not this job).
  - Open: **flight check owed** — in-game visual confirmation that datapani/pillar animate (no flight has flown this DLL); **merge with `guidebot-combined` owed before deploy** (this DLL and the steering DLL are separate staged builds; one combined DLL deploys); matcen NOT built (assessment only, §5).

## Phase 0 — mechanism (stop gate: PASSED, no converter change)

TextureMotionManager (`GameMod/TextureMotionManager.cs`) scrolls UV offsets from `texturemotion.txt` entries matched by `mainTexture.name`. Frame cycling needs the frames from somewhere, and the .sp carries frame 0 only. Viable mechanism, proven in-repo: **embed the frames as DLL resources**. `GameMod.Resources.meshes` / `audio` already load via `Assembly.GetExecutingAssembly().GetManifestResourceStream(...)` (`MPShips.cs:42`, `MPSoundExt.cs:50`), and the .csproj already carries `<EmbeddedResource>` entries — so the DLL can carry the frames with zero converter, editor, or .sp change.

Chosen mechanism:

- Frames 1..N-1 decoded once at build time from D3's own `.oaf` files (`databpani.oaf`, `pillar.oaf`) to 128x128 RGBA PNGs, embedded as `GameMod.Resources.<name>_frame<i>.png` (10 PNGs, ~36 KB total). Frame 0 stays the bundle texture — today's rendering is byte-identical when cycling is off.
- At level start (`Scan()`), for materials whose `mainTexture.name` is `datapani` or `pillar`, the frames are decoded with `ImageConversion.LoadImage` (see build note §3), per-frame emission masks are built with the existing `BuildEmissionMask` logic, and the frame list is attached to the `ScrollingMaterial`.
- In `TextureMotionBehaviour.Update()`, frame index = `floor(m_time / 0.07) % count`; on change, `material.mainTexture` swaps (and `_EmissionMap` follows: the frame's mask when masked, else the frame itself). Pillar keeps its scroll (`slide_v -0.2`) AND cycles; datapani has no scroll entry (slide 0,0 in table.gam) and is handled by an animated-only pass in `Scan()`. The swap is fail-open: any frame failing to load leaves the material scroll-only.

## Implementation (what changed)

Branch `screens-frame-cycling` from `524afcd`. Diff vs `524afcd` (verifier §4): only

- `GameMod/TextureMotionManager.cs` (+256 lines, 0 deletions — pure insertions: `AnimatedDef` table, `LoadFrameTexture`, `AttachFrames`, animated-only scan pass, `Update()` frame swap, frame-texture cleanup in `Start()`),
- `GameMod/GameMod.csproj` (+11 lines: 10 `<EmbeddedResource>` PNG entries + 1 `UnityEngine.ImageConversionModule` reference),
- `GameMod/Resources/` — 10 new PNGs (`datapani_frame1..3`, `pillar_frame1..7`),
- `tools/verify_screens_frame_cycling.py` (new),
- this report.

Nothing else touched: no converter, no .sp, no L2, no poc, no steering code, no GlobalFog fix, no forcefield guard, no P1 thresholds.

## Verification (verifier run, all numbers from the run itself)

`tools/verify_screens_frame_cycling.py` — **VERDICT: PASS** (build, source, dll, git, staged, sim):

- §1 build: Restore rc=0; Rebuild rc=0, no errors, warnings only `CS0162` + `CS0414` (the two known pre-existing warnings). Built DLL MD5 `09942743f05a9af72c4bd3cac5dd2bdd`, SHA-256 `facc8636…d9b9`, 1,271,808 bytes.
- §2 source: `AnimatedDef`s parsed FROM the shipped .cs — datapani=4, pillar=8; `kFrameInterval` parsed as 0.07 s. `AttachFrames` / `LoadFrameTexture` / `GetManifestResourceStream` / `ImageConversion.LoadImage` present; `ImageConversionModule` referenced in the .csproj; GlobalFog reload-fix strings present in `SkyFarClip.cs`.
- §3 DLL: frame-cycling + scroll + GlobalFog strings present; `SwatterFire` still absent; **all 10 embedded frame PNGs present in the DLL** (manifest names + exact PNG bytes).
- §4 git: branch `screens-frame-cycling`; baselines `524afcd` and `43e31f0` are ancestors; diff touches only the allowed files.
- §5 staged: staged MD5 == built MD5 `09942743…`; staged DLL is not the old globalfog (`5134ee52`) or steering (`0a5feab3`) DLL; live DLL untouched (`de90eca8798a2d35174ba0884489855a`); live L1.sp `fcd7da23` (see live-state note).
- §6 cycle proof (drives the shipped rule over 2.0 s at 1 ms steps): datapani visits `[0,1,2,3]` in order, 28 transitions, each frame held 0.07 s, period 0.28 s; pillar visits `[0..7]`, 28 transitions, 0.07 s dwells, period 0.56 s. All 12 frames decode at 128x128 with distinct MD5s; frame 0 MD5 == bundle texture for both. Mask decision consistent across frames: datapani MASK on all 4 (emission follows the per-frame mask), pillar UNMASKED on all 8 (emission follows the frame). Pillar at t=0.36 s: frame 5 AND scroll offset 0.928 — scroll and cycle compose on the same clock. Static screens (`dataplogo`/`datalogon`/`lwpiltop`) have no `AnimatedDef` — untouched by construction.

## Live-state note (important, not a regression)

Live L1.sp is `fcd7da23`, not the `5079e693` the prompt pinned: the **separate video-problems .sp deploy went live while this job ran** (live == staged video-problems .sp, verified byte-identical, both `fcd7da2381e2b1c0739ae8fc6e668edb`). This job touched no game files. The verifier's live-L1.sp pin was updated to `fcd7da23` with that reason recorded in the verifier itself — the pin tracks the authorized live state so it can still catch tampering by this job. Live DLL is still `de90eca8`, untouched.

## Build notes (two real findings, both fixed in the job)

1. **`Texture2D.LoadImage` does not exist in the referenced assemblies.** The project references the game's own `UnityEngine.CoreModule.dll`, which has `LoadRawTextureData` / `SetPixels32` but no `LoadImage` (verified by string-searching the game's Managed DLLs: `LoadImage` lives in `UnityEngine.ImageConversionModule.dll`). Fix: decode with the static `ImageConversion.LoadImage(tex, bytes)` (Unity 2017.1+) and add the `UnityEngine.ImageConversionModule` reference to the .csproj — same pattern as the other `UnityEngine.*Module` references. No fallback was needed; the build passes with it.
2. **Verifier §3 false negative (fixed in the verifier, not waived).** Searching a whole-file UTF-16LE decode misses a user string that starts at an ODD byte offset in the DLL (the decode misaligns). The check now searches for the UTF-16LE byte sequence directly. The DLL was never at fault — the bytes were present all along.

## Matcen assessment (NOT built — the bigger job, as scoped)

Matcen is `TF_PROCEDURAL + TF_WATER_PROCEDURAL` (table.gam flags 50855936, bits 24+25, speed 1.7). Unlike datapani/pillar it has **no stored frames**: D3 generates the shimmer per frame in-engine. The converter today emits a static stand-in — `create_procedural_texture` (`d3_decode.py`) is a flat hash-color with a border + grid overlay, not the D3 effect. What a real fix would take (one of two routes):

- **(a) DLL runtime generator (no converter change):** port D3's procedural-texture generator into the DLL, render it into a 128x128 `Texture2D` per frame (or at ~10–15 Hz) via `SetPixels32` + `Apply`, and swap it the way frame cycling swaps. Needs the D3 algorithm from source (the water/noise function) plus a look-match against D3 — the work is getting the shimmer right, not the plumbing (the plumbing is this job's swap path).
- **(b) Converter pre-render:** run the D3 procedural algorithm offline in the converter and emit a frame sequence like the OAF frames, then cycle it with this job's mechanism — but that IS a converter change plus a new data path, and the frames would be an approximation frozen at bake time.

Either way it is a separate job; nothing for matcen was built here.

## Staging

- Staged DLL: `C:\Users\admin\staging\screens-frame-cycling\GameMod.dll` (MD5 `09942743f05a9af72c4bd3cac5dd2bdd`, SHA-256 `facc8636e7a66fbe3c7b57f5210a21796ff4604cce1d8b1e550b5c386218d9b9`) — hash-verified == rebuilt DLL.
- Commit + push: branch `screens-frame-cycling` (this report included).
- **A merge with `guidebot-combined` is owed before deploy** — the steering DLL (staged `0a5feab3`) and this DLL are separate staged builds; one combined DLL deploys. Do NOT deploy this DLL alone.

## Action Split Footer

- **You:** Flight-check the screens once the combined DLL is staged (datapani + pillar animate; datascroll/energycenter1 still scroll; static screens still static; emission still 0.42 glow) — and give the go for the `guidebot-combined` merge + deploy. No deploy of this DLL on its own.
- **Coding agent:** Nothing further on this job — done and verified. The merge with `guidebot-combined` is a separate job (merge this branch in, rebuild, re-run BOTH verifiers, stage one combined DLL). Matcen is a separate job when Jason asks for it (see §5 assessment).
- **Muse:** After the merge + Jason's go, verify the combined staged DLL (both verifiers green, one hash), then verify live after deploy (DLL hash == staged, sky 34/34 gate still applies to any .sp touch — none here).
