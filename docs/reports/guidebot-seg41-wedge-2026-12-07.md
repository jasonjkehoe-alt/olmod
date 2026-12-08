# GuideBot Seg 41 Wedge — Fix 5: Wedge-Cycle Escalation (Climb Nudge + Give-Up)

## Flight / Bug Diagnosis Header
- **Log verified:** `output_log-2026-12-07-guidebot-flight12.txt` (2,057,563 B, 23,038 lines, last write 22:30:45 CT); live DLL `a8b5769f…` (teleport-count fix, commit `217787c`); live L1 `.sp` SHA-256 `aac15204e3343711bb73697b7b67589037cdad35c70fd52032c676be23570287` (28,540,568 B); 0 NREs. **0 teleports** — the teleport-count fix worked.
- **Trigger anchor:** Bot wedged in seg 41 at (631.3, 46.9, 483.0), |v| ~0.01–0.05, wall-contact `stay` climbing to 48, log lines 22162–22999. Fix 4 back-off fired at lines 22182 (stay=2) and 22586 (stay=6) — "no-progress recovery: bot wedged in seg 41 (stay=2) -- backing off to seg 41 centre (631.2, 48.2, 474.0) (41->805)". Fix 2 stale-dest repair fired at lines 22121/22165/22179 (dest was route seg 1470 centre, re-resolved to seg 805 centre). Fix 1 chain no-progress release fired at lines 21015–21016; grace release at 22026–22027 (bot inside seg 43 at (609.0, 44.7, 462.6)). Jason quit at t~82 s, ~7 s after the wedge started, before the 12 s free-space stall timer could fire a teleport.
- **Control check:** The wedge reproduced in an offline sim against the live `.sp`/`.overload` segment graph (`tools/verify_guidebot_seg41_wedge.py`): PRE reproduces the pin → back-off → re-pin cycle (19 wedges, 19 back-offs, never crosses the portal); POST with Fix 5 crosses the portal and reaches the key. Geometry facts (segment neighbours, portal quads, BFS routes, clearances) were measured from the decompiled `.overload`, not assumed. The GuideBot collider was proven via UnityPy (below).
- **Proven vs. Open:**
  - Proven: root cause of the pin (step-up + no altitude gain on back-off), each with exact log lines and geometry.
  - Proven: Fix 5 is a general rule (no hardcoded segs/coords); the teleport (`GuidebotStuckReturn.TeleportForward`) is untouched.
  - Proven: build 0 errors, staged DLL hash/size re-measured on disk (below).
  - Open: the exact baked-mesh triangle the bot's sphere touches is not in the `.overload` quads and could not be extracted in this job — the pin is modelled behaviourally in the verifier (see "Root cause"). Flight is the final verdict — the sim proves the fix logic, not the physics.

## Jason's decision (Dec 7 ~21:13 CT, still standing)
Keep the teleport. It is a good crutch. The goal is to minimise how often it fires by fixing the underlying navigation stalls. The teleport count is the score: fewer teleports = better navigation. Flight 11 had 7 teleports, flight 12 had **0** — but the bot did not reach the key; it wedged in seg 41 instead.

## What flight 12 did
- 0 teleports, 0 free-space stalls — the teleport-count fix worked.
- Fix 1 (chain no-progress release) fired at the Room 46 spot and freed the bot; the bot got into Building B and stayed `GO_TO_KEY` the whole flight.
- The bot reached seg 803 (143.38 m from the key) and then wedged in seg 41 at (631.3, 46.9, 483.0) for the rest of the flight; Jason quit at t~82 s.
- The 41→805 portal is LARGE (X 628.85–633.57, 4.72 m wide; Y 44.48–51.96, 7.47 m tall; at Z=484.33; tex `transparent1`). The bot at X=631.3 is centred, Y=46.9 well inside, 1.33 m BEFORE the portal plane. Its sphere (r=0.60 m) does not reach the plane. **The portal itself is not the obstruction.**

## Root cause (proven by log + geometry)

### The POS LOG corrects the prompt's summary: the back-off DID move the bot
- Bot entered seg 41 t=68.5 at (632.2, 46.9, 476.5); t=69.5 (630.8, 46.9, 482.8); pinned t=70.5–74.5 at (631.3, 46.9, 483.0); t=75.5 (631.2, 46.4, 472.4) — retreated ~10 m to the back-off area; hovered t=76.5–80.5 near (631.3, 46.6, 474.2), within ~1.6 m of the back-off target (631.2, 48.2, 474.0) but never reaching it (Y stayed ~46.6 vs target 48.2); t=81.5 (631.3, 46.9, 482.3); t=82.5 (631.3, 46.9, 483.0) re-pinned.
- **The real cycle is pin → back-off → retreat → release → re-approach → re-pin at the same spot.** The back-off works as designed; it does not cure the pin.
- The earlier "leg=41->80" reading was a truncation artifact of a 200-char print; the real leg is 41→805.

### Seg 41 and seg 805 geometry (from `d3_sp_level01_sp.overload`, 1,754 segs)
- Seg 41: plain axis-aligned box, X 628.848–633.569, Y 44.484–51.957, Z 463.624–484.327; neighbours `[805, -1, -1, -1, -1, 803]`; pathfinding All; all sides tex `transparent1`, door −1. Centre (631.21, 48.22, 473.98). No entities in seg 41 except one ENEMY (GRUNTA) at (631.30, 49.66, 478.52), 5.26 m from the pin point.
- Seg 805: 0.5 m deep (Z 484.327–484.827); **floor ramp (side 3) rises from Y=44.48 at the portal plane to Y=47.54 at Z=484.827 (a 3.06 m step)**; side 4 (to 806) spans only Y 47.54–51.96; neighbours `[-1, -1, -1, -1, 806, 41]`; no entities. Seg 806 neighbours `[-1, -1, -1, -1, 805, 602]`; seg 803 neighbours `[-1, -1, -1, -1, 804, 41]`.
- **Seg 805 is the step-up:** the 805→806 portal bottom edge is Y=47.54, above the bot's flight height 46.9. Clearance height for the bot's centre = 47.54 + 0.60 = **48.14 m**. The bot needs to be at Y ≥ 48.14 to clear the step; it flies at 46.9.
- BFS 41→752 is 62 hops, starting 41→805→806→602→934→933→547→…→752. There is no path bug.

### The pin itself: no `.overload` surface is within reach
- **GuideBot collider PROVEN via UnityPy:** prefab `entity_enemy_Guidebot` (pathid 6153) in `Overload_Data/resources.assets`; root layer 10, Rigidbody mass 40.0, drag 1.1; child `_level_collider` layer 21 with a single **SphereCollider radius 0.6000000238418579, centre (0,0,0), isTrigger False**, localPos (0,0,0) — the sphere is centred on the transform and r=0.60 is correct. (The 1252 data point corroborates r=0.60: the bot at Y=66.9 with the chunk-11 slab at Y=67.5–68.0 sits exactly 0.60 m below it.)
- **Exhaustive quad search (all 1,754 segs, all sides) from the pin point (631.3, 46.9, 483.0):** nearest surface is the 41→805 portal quad itself at **1.327 m**; next the seg 805 floor ramp at **1.700 m**; then seg 805 side 4 / seg 806 sides at 1.936 m; everything else ≥2.27 m. So **no `.overload` surface is within 0.60 m of the pin point**, yet stay=48 proves continuous layer 0/14 wall contact. The contact is therefore with **baked chunk-mesh geometry not represented in the `.overload` quads**. The exact baked-mesh triangle could not be extracted in this job; the pin is modelled behaviourally in the verifier.
- **No forcefield entities exist in the `.overload`** (entity types: PROP 132, ITEM 108, ENEMY 77, SCRIPT 61, DOOR 10, LIGHT 9, TRIGGER 8, SPECIAL 2). The seg 41 GRUNTA is layer 11 and robot_stay=0, so it is definitively NOT the pin.
- `stay` = `m_collided_stay_count` (wall contact, layer 0/14, via `OnCollisionStay`); `robot_stay` = `m_collided_robot_stay_count` (layer 11, other robots). Flight 12 shows robot_stay=0, stay up to 48 → continuous wall contact, no robot contact.

### Why the back-off cannot cure it
- The back-off retreats the bot **horizontally** to the segment centre, but it does **not gain altitude**: Y stays ~46.6, 1.6 m below the back-off target's height (48.2), and the back-off times out after 3.0 s (`kRecoveryBackoffSeconds`; the bot is 1.61 m from the target, > `kRecoveryBackoffReach` 1.0 m). It re-approaches at the same low height and re-pins at the same spot. The cycle repeats forever.
- "stale portal flag cleared" fired repeatedly for the back-off dest (lines 22184–22200) because the back-off dest is the seg centre, not a portal-crossing aim — cosmetic, not a cause.

### Is this seg-41-specific or a class of pin?
- **A class.** Any portal where the next segment is a steep step-up and the bot is below the clearance will pin the same way: the back-off retreats horizontally, never climbs, and the re-approach re-pins. Fix 5 is written as a general rule for that class (leg, crossing height, and ceiling clamp all come from the level data), not for seg 41.

## Fix 5 — Wedge-cycle escalation (all in `GameMod/GuidebotSteering.cs`)
- New state (after `kRecoveryWedgedWindowSeconds`): `s_wedgeLegFrom/To`, `s_wedgeCount`, `s_wedgeLastTime`, `s_wedgeGiveUpLegFrom/To`, `s_wedgeGiveUpUntil`; constants `kWedgeCycleWindowSeconds = 60.0f`, `kWedgeNudgeCount = 2`, `kWedgeGiveUpCount = 3`, `kWedgeGiveUpSeconds = 15.0f`.
- New helper `TryGetSegmentMaxY(LevelData, seg, out maxY)` — the maximum Y of a segment's vertices, from the level data (uses `Segments[seg].VertIndices` + `SegmentVerts`, the established pattern). Used to clamp a nudge below the current segment's ceiling. Fail-open on missing data.
- In `NoProgressRecovery`'s wedged back-off branch, derive the leg from the route (`pos`/`len`, in scope):
  - If the give-up is active for this leg, re-arm the anchor and return (no recovery, so the 12 s stall → teleport backstop can fire).
  - Else track consecutive wedges at the same leg (within the 60 s window).
  - **On the 3rd wedge, give up for 15 s** — longer than the 12 s stall sensor — and clear recovery, so the teleport backstop can fire. The teleport Jason kept remains the backstop for a pin no recovery can cure.
  - **On the 2nd wedge, apply a climb nudge:** lift the bot's position Y to max(dest Y, next segment centre Y), clamped to the current segment's ceiling − radius − 0.1, via `bot.c_rigidbody.position` (else `transform.position`), then set the dest to the portal dest and return — drive forward through the portal at the new height instead of backing off again.
  - Otherwise the normal Fix 4 back-off to the segment centre.
- For the 41→805 leg: nudge Y = max(49.0, 48.98) = 49.0, ceiling cap 51.257, so the bot lifts 46.9 → 49.0 (sphere bottom 48.4, above the ramp top 47.54).
- General rule: no hardcoded segments or coordinates. `GuidebotStuckReturn.cs` NOT touched.

## What was NOT changed
- `GuidebotStuckReturn.cs` and the teleport (`TeleportForward`) are **untouched** — the teleport stays exactly as it is, as Jason decided.
- No other `GameMod` files were modified. Only `GameMod/GuidebotSteering.cs` (+ verifier + this report).
- Prior fixes are preserved: 1252 steering, chain direction, chain release, chain goal-restore, forcefield BFS, 919/322 portal, and teleport-count Fixes 1–4 are all still in place and are covered by the no-regression sims below.

## Verification
- Verifier: `tools/verify_guidebot_seg41_wedge.py` (717 lines, in the OLMod repo). It loads the real `.overload` segment graph (1,754 segs) and steps the flight-12 seg-41 scenario at 0.1 s ticks, mirroring the C# `NoProgressRecovery` (anchor, 3.0 s wedged window, direct back-off, Fix 5 gated by `post`). The pin is modelled behaviourally: the bot is blocked from advancing through 41→805 while its centre Y is below the clearance 48.14 and it is within 1.5 m of the portal plane; the back-off dest is never blocked. Level flight holds Y constant during approach/back-off, matching the flight-12 POS LOG (the straight-line 3D model would climb the bot to ~47.8 m by the pin and ~48.2 m on the back-off, above the clearance on re-approach, so it would NOT reproduce the PRE pin cycle).
- After the nudge the bot follows the forcefield-free BFS route (41→752, 62 hops) to the key with portal-PLANE crossing detection (not `find_segment`, whose 0.1 m bounding-box tolerance mis-assigns points near the boundary of a 0.5 m-thick segment such as 934 — proven at the 602→934 portal), lateral centering before narrow portals (the 933→547 portal is 2.17 m wide; the bot approaches 0.67 m off-centre and would clip the frame by 0.18 m without it), and a `seg_at` fallback for non-axis-aligned portals (301→300) and legs where the portal plane is not the crossing the bot makes (991→740: the shared quad is at Z=420.71 but the bot is already below it at Z=420.6 and descends into 740).
- **PRE (old logic): PINNED** — 19 wedges, 19 back-offs, never crossed the 41→805 portal, never reached the key. The cycle matches flight 12 exactly (wedge → back-off to seg 41 centre → back-off cleared by the 3.0 s timeout, bot at (631.2, 46.9, 474.0), 1.3 m from the target → re-wedge).
- **POST (Fix 5): FREED, key reached** — nudge fired at 9.0 s, lifting the bot (631.2, 46.9, 483.0) → (631.2, 49.0, 483.0); crossed the 41→805 portal at 9.3 s; crossed 806 (9.4 s), 602 (9.6 s), 934 (12.3 s), 933 (12.4 s), 547 (12.7 s), …, 991 (59.4 s), 740 (59.5 s), 993 (62.7 s), 994 (63.1 s); **reached key seg 752 at 63.3 s**.
- **No-regression — PASS** (teleport-count verifier `--both`, run as a subprocess): PRE 7 teleports, POST 0 teleports, no-regression PASS in both. That covers 1252 steering, chain direction, chain release, chain goal-restore, forcefield BFS, 919/322 portal, and the teleport-count 7 stalls.
- Commands (from `~/workspace/guidebot-tc/work/` on the VM, and `C:\Users\admin\olmod\tools\` on DarkCort): `python3 verify_guidebot_seg41_wedge.py --pre` → PRE PINNED, exit 0; `--post` → POST FREED + key, exit 0; `--both` → `PRE reproduces the seg-41 pin: PASS`, `POST frees the bot and reaches the key: PASS`, `OVERALL: PASS`, exit 0. The DarkCort run used the decompiled `.sp` `.overload` at `C:\Users\admin\temp\d3_sp_level01_sp.overload` (SHA-256 prefix `98f091128a…`), copied into `tools/` for the run, and a copy of the current `GuidebotSteering.cs` in `tools/` for the no-regression source checks.
- The verifier verifies the **logic as specified** against the C# text; it does not prove the compiled C# behaves this way in the game. Flight remains the verdict.

## Build
- MSBuild Restore + Rebuild, **0 errors**. 2 warnings, both known and unchanged from the previous build: CS0162 (unreachable code) and CS0414 (`MPLevelSelect.filterNotFound`, never used).
- Staged DLL: `GameMod/bin/Release/GameMod.dll`, SHA-256 `fbcff95e7cf26c3df72e66846619d3e754f9ad3c690d1b88c9cdba9b392a9d76`, 2,128,384 bytes (previous DLL `a8b5769f…` was 2,126,336 bytes; +2,048 bytes for Fix 5). Hash and size re-measured on disk after the build. DLL strings verified: Fix 5 identifiers (`TryGetSegmentMaxY`, `kWedgeCycleWindowSeconds`, `s_wedgeCount`, `s_wedgeGiveUpLegFrom`) and log strings (`wedge escalation`, `climb nudge`, `giving up for`, `to clear the step-up`) all present.
- Commit: `7b9ed03` (local only, on OLMod `live`; **not pushed**).
- Live DLL is still `a8b5769f…` — **not deployed**. Do not fly until Bob verifies on disk and deploys.

## Action Split Footer
- **You:** Nothing yet — do not fly. Bob verifies on disk and deploys; the flight check comes after that.
- **Coding agent:** Done — Fix 5 is implemented, built (0 errors), verified in sim, and committed locally. Do not push OLMod. Do not deploy.
- **Muse:** I will verify the staged DLL hash/size on disk against the build, confirm the commit, and deploy when Jason says to fly.
