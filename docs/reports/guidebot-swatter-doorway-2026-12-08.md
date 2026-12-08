# GuideBot Swatter-Doorway Fix — Flight 13 Stall Cured on Disk

**Date:** December 8, 2026
**Job:** `job-guidebot-swatter-doorway-prompt-2026-12-08.md` (Jason's go Dec 8 ~17:20 CT: "Yes make him go threw the doorway")
**Status:** Fixed, verified, built, committed locally. **NOT deployed. No flight invited.**
**Live DLL unchanged:** `76cf30d4…` (2,128,384 B). Staged DLL: `f28bfee6…` (2,128,896 B).

## Diagnosis header (required)

- **Log verified:** Flight 13, `output_log-2026-12-08-guidebot-flight13.txt` (1,885,150 B, 21,805 lines), game launched Dec 8 17:05 CT. Live DLL `76cf30d4…` (seg-41 Fix 5 + RotatingLights range fix). Live Level 1 `.sp` `3f4b43a1…`.
- **Trigger anchor:** Chain `exit_to_room46` wp 8/9 (holding-final) starts at log line ~17840: bot at (570.9, 34.6, 440.0) seg 1346, |v|=15.35, dest (580.5, 30.4, 443.9). The stall is lines 17840–21141 (~8 s): bot at (575.6, 31.3, 445.0) seg 1345, vel exactly (0.0, 0.0, 0.0). The 8 s chain no-progress release fires at ~line 21144; the bot is in seg 1352 by line 21281 (|v|=10.80), then races through Building B.
- **Control check:** The same spot stalled identically in flights 10/11 (teleport #1) and flight 12's T1 model. The post-release stock route (1345→1352→1414→1711→1710) is the control: flight 13 proves it works first try once the chain releases. The verifier's PRE sim reproduces the stall (9.2 s) and its POST sim the cure (1.2 s) from the same inputs.
- **Proven vs. Open:**
  - **Proven:** (1) The destination is STABLE during the chain stall — 1,814 dest lines at (580.5, 30.4, 443.9), only 1 override line. The flight-13 report's mechanism #1 (a per-tick vertical aim flip, y 28.0 vs 30.9) is WRONG: the Case E aim (574.9, 28.0, 449.5) and the terrain-lift (574.9, 30.9, 449.5) appear only AFTER the release (~line 21150+), as the sequential Case E → lift pair within one frame. There is no alternation to latch. (2) The bot is physically blocked, not aim-flipped: it flew in at |v|=15.35 and its velocity reversed sharply ((13.1,−7.9,−1.2) → (−3.0,−3.8,7.1) — a collision bounce) before coming to rest. (3) The chain's final node (580.5, 30.4, 443.9) is seg 1710's centre (Room 46 doorway); there is NO portal 1345→1710/1711 (1711's neighbours are only 1710 and 1414; 1710's only 1711 and 263). The straight line bot→node crosses the solid west face of seg 1711 (plane x=576, z 444.1–448.0, y 24.0–32.9) at (576, 31.2, 444.9) — 0.9 m north of the doorway (1710 z 443.6–444.1). That is Jason's "smacks the right side of that structure right by the door," measured. (4) The grace-hold tick stays 0/70 because segs 1345/1346/1252 are terrain cubes and the grace only starts/counts in non-terrain segments — so the ONLY release that can fire is the 8 s no-progress one. (5) Stock's route from 1345 is valid: FF-free BFS 1345→752 is [1345, 1352, 1414, 1711, 1710, 263, …], 118 hops. (6) The DECOMPILER `.overload` (1754 segs) is NOT authoritative: it drops 92 segments including 1407 and replaces their neighbour refs with −1, so 1345's +X face reads solid there — but in the real graph (converter `.overload`, 1846 segs, matching the `.sp`) it is a portal to 1407. The teleport-count verifier's T1 model (solid +X face) is therefore a decompiler artifact; the real block is the building wall (1711's west face), not a segment face.
  - **Open:** The exact collision-mesh feature the bot bounced off (1711's slanted west wall vs the terrain slope under the bot) is not resolved from the `.overload` alone — the `.overload` carries no terrain/collision mesh. It does not affect the fix: the fix removes the chain override so stock routes the bot, regardless of which surface blocked it. The `stay` counter stays 0–1 during the stall (not climbing as in the T3/T5 wedges), so the bot is resting after the bounce rather than pressing hard — consistent with either surface. A flight (flight 14) is the only way to confirm the in-game behaviour.

## The fix (general rule, no hardcoded segs/coords/portals)

**File:** `GameMod/GuidebotSteering.cs`, `TryBNodeOutsideDestination`, 61 lines added (lines 4379–4439), between the final-node push-through block and the 8 s no-progress release. Pure insertion; the diff against the pre-fix file is only these 61 lines.

**Rule:** when the chain is holding-final (all waypoints passed) AND the bot is inside a terrain segment, hand back to stock immediately — same goal restore (saved submode / goal segment / special goal segment) and same `sub_move_timer = -1` re-path as the other releases. The chain has delivered the bot to the doorway area; the bot is inside the segment graph, so stock BFS can route from here.

**Why this does NOT contradict the (e2) terrain suppression:** (e2) is about a MID-chain bot in western terrain — releasing there hands back to stock, whose BFS routes back through the blocked 1252→1247 portal. This fires only while holding-final (all waypoints passed), i.e. the bot is already at the chain's end by the goal building, where stock routes FORWARD to the goal instead of back through the blocked portal. While the bot is outside (`botSeg < 0`) the holding-final push still fires, so the doorway-crossing case is untouched.

**What was deliberately NOT changed:** the Case E aim and the terrain lift (they work — the bot crossed first try after the release, and the "alternation" does not occur during the chain stall); the 8 s no-progress release (still present as a backstop); the grace release (still present); the teleport backstop (`GuidebotStuckReturn.TeleportForward` untouched — the fix block contains no teleport call, and `GuidebotStuckReturn.cs` still contains `TeleportForward`). The prompt's fix items (a) "reconcile the chain waypoint with the portal-crossing aim" and (b) "stop the per-tick alternation" do not apply as literally specified: the aims disagree because they route different legs (chain east across the wall, stock north through the portal), and the resolution is the handoff to stock, not a merged aim point; and there is no alternation during the stall to stop.

## Verification

**Verifier:** `tools/verify_guidebot_swatter_doorway.py` (new). It steps the bot's position through the CONVERTER `.overload` (1846 segs, authoritative) under a wall model derived from the `.overload` (1711's solid west face — plane/bounds computed from the segment's verts, verified at load), and measures the BOT, not the rule: the stall time is the time until the bot ENTERS seg 1352 (a segment change read off the position trace), plus whether the 8 s release fired and whether a teleport fired. The wall is the environment, identical in PRE and POST; only the chain-release rule changes. Full log: `tools/verify_guidebot_swatter_doorway.log`.

| | PRE (old logic) | POST (fix) |
|---|---|---|
| Stall time (to entering seg 1352) | **9.2 s** | **1.2 s** |
| No-progress release fires | Yes, at 8.0 s | No (fix released at 0.0 s) |
| Teleport fires | No (released at 8 s, before the 12 s sensor) | No |
| Outcome | CROSSED 1345→1352 | CROSSED 1345→1352 |
| **Improvement** | — | **8.0 s** |

All 9 main-sim checks PASS, all 18 diagnosis-geometry checks PASS, C# source check PASS (fix condition/log/comment present; no teleport call in the fix block; 8 s release and grace release still present; `TeleportForward` still in `GuidebotStuckReturn.cs`).

**No-regression suite (all PASS):**
- Teleport-count verifier, POST, in-process (decompiler `.overload`, as calibrated): **0/7 teleports** (PRE was 7/7; all 7 FREED). Six checks PASS: (a) 1252 steering, (b) chain direction, (c) chain release, (d) chain goal-restore, (e) forcefield BFS, (f) 919/322 portal (POST clearance +0.20 m, was −0.15 m).
- Seg-41 wedge verifier, `--post`, subprocess: **PASS** (exit 0; POST frees the bot and reaches the key — nudged at 9.0 s, crossed 9.3 s, key True).
- **OVERALL: PASS** on the VM and on DarkCort (identical numbers).

**Control check (AGENTS.md A1):** the verifier was run against the pre-fix logic (PRE) and the post-fix logic (POST) from the same inputs — PRE reproduces the flight-13 stall (9.2 s ≈ the flight's ~8 s + crossing), POST cures it (1.2 s). The wall model and the movement rule are independent of the fix (the fix is a chain-release rule; the verifier measures position/segment/teleport).

## Build

- **Command:** MSBuild `GameMod.csproj`, `/p:Configuration=Release /t:Restore,Rebuild`, on DarkCort. **RC 0, 0 errors.** 2 warnings, both pre-existing: CS0162 unreachable code in `GuidebotSteering.cs` (line 6262 now, was 6201 — shifted exactly 61 lines by this insertion) and CS0414 in `MPLevelSelect.cs` (unrelated file).
- **Staged DLL:** `C:\Users\admin\olmod\GameMod\bin\Release\GameMod.dll`, **2,128,896 B**, SHA-256 **`f28bfee67036ee7f22d3f1db27cc48e1c7bd870ad43e228f9607094cf43e72a6`** (re-measured twice: build script + `Get-FileHash`).
- **Fix confirmed in the DLL:** the UTF-16LE byte pattern for `holding-final in terrain seg` is present in the staged DLL (byte-level search; a whole-file UTF-16 decode misaligns and misses it — the first check was a false negative). Pre-existing strings `chain no-progress release` and `re-entry grace released` also present. `TeleportForward` present in the UTF-8 metadata (teleport backstop intact).
- **Live DLL unchanged (NOT deployed):** `76cf30d47df3f91e6207e37d5b9f8a80567858bf1d51f810380a55a551f08226`, 2,128,384 B, at `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`.

## Commit

- **Branch:** OLMod `live`, HEAD was `7428566`. Committed locally (do NOT push — per the job prompt).
- **Commit:** `78aa9db` — "GuideBot Swatter-doorway fix: release the chain when holding-final in terrain (DLL f28bfee6, NOT deployed)" (fix + verifier; 2 files, 815 insertions). Report committed separately as `docs/reports/guidebot-swatter-doorway-2026-12-08.md`.
- **Files:** `GameMod/GuidebotSteering.cs` (fix, +61 lines), `tools/verify_guidebot_swatter_doorway.py` (new verifier), `docs/reports/guidebot-swatter-doorway-2026-12-08.md` (this report). `tools/GuidebotSteering.cs` (the verifier working copy) is untracked, matching the existing convention — it was updated with the fix but is not committed.

## What is still owed (not this job)

- **Deploy + flight 14:** Bob verifies on disk and deploys (this job is verified, not deployed). Flight 14 should check: the bot crosses the Swatter doorway (1345→1352) promptly with no 8 s stall and no teleport, then continues to the key (919/322 portal, seg-41 Fix 5, and the key itself are still untested in flight).
- **Flight-13 report correction:** `guidebot-flight13-2026-12-08.md` mechanism #1 (per-tick vertical aim flip during the chain stall) is refuted — the flip happens only after the release. The report's stall-mechanism section should be corrected to the wall-wedge + chain-pin reading. (Not done in this job; the report file was not edited.)
- **Teleport-count T1 model:** its `+X face solid` premise is a decompiler artifact (1407 dropped). T1's sim still passes (0/7 POST), but the model should eventually be re-based on the converter `.overload` + the wall. Not done here — out of scope, no behaviour change.

## Action split footer (required)

- **You (Jason):** Nothing to do until Bob deploys. When he says the staged DLL is deployed, fly flight 14: watch the bot at the doorway under the first Swatter — it should go straight through with no 8-second hang and no teleport — then let it run toward the key. Report whether it reaches the key and whether the 919/322 glass door and the seg-41 step-up behave.
- **Coding agent:** Done. The fix is committed locally on OLMod `live` (do NOT push). Do not touch the teleport backstop, the Case E aim, or the terrain lift without a new prompt.
- **Muse (Bob):** Verify the staged DLL hash/size on disk once more at deploy time, deploy it (backup the live DLL first, hash-verified), then invite Jason to fly flight 14. Correct the flight-13 report's mechanism #1 when the flight-14 verdict lands.
