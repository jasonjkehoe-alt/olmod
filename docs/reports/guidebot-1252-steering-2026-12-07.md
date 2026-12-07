# GuideBot 1252 steering fix — Dec 7, 2026

## Flight / Bug Diagnosis Header

- **Log verified:** Flight 4 `output_log-2026-12-07-guidebot-flight4.txt` (1,179,044 B, 17,135 lines, last write Dec 7 07:34:43 CT); flight 3 `output_log-2026-12-06-guidebot-flight3.txt` (2,275,102 B, 26,226 lines). Live DLL `6ad69513…` (2,114,560 B, re-entry grace build, deployed overnight Dec 6). Live .sp at flight time `c528cc22…` (28,540,568 B); GRUNTA deploy has since replaced it with `aac15204…` (28,540,568 B, same size) — collision geometry verified IDENTICAL (85,270 collision tris, same raycast hits), so this diagnosis holds for the current live .sp.
- **Trigger anchor:** Flight 4, bot enters seg 1252 flying fast (|v|≈16.5, climbing +12.3 Y), then stops at (536.0, 66.9, 531.8), velocity (0.0, 0.0, 0.0), t=36.4–42.4 s. Destination (536.0, 68.0, 528.0), the 1252→1247 portal centre, 4.0 m away. Flight 3 stalled at the SAME spot (535.9, 66.9, 531.8), vel 0, 4.0 m from the portal — the stall is reproducible, not a flight-4 one-off.
- **Control check:** Steering sim against the live .sp collision world (85,270 tris). Stock rules from the stall → STUCK at (536.0, 66.9, 531.79) seg 1252, matching both flights. Seg-8 chute leg (waypoints parsed from the .cs) → bot clears seg 8 (route idx 62, past the seg-8 leg) — the method distinguishes a clean leg from a stall, and indoor navigation is unaffected.
- **Proven vs. Open:**
  - **Proven:** (1) The 1252→1247 portal is physically blocked across its full width by a ramp rising into the chunk-11 slab — a level re-aim alone cannot free the bot (sim: 0.01 m in 5 s). (2) The recovery's one-frame re-aim is discarded by ClearStalePortalFlag (flight 4 log lines 16690–16694: aim lasted ~1 frame). (3) The portal centre (536, 68, 528) sits inside the slab (Y 67.5–68.0). (4) The B-node chain's valley route from the stall is fully flyable (all legs raycast CLEAR) and the sim proves the bot reaches [103,5] (valley, eastward) in 13.5 s. (5) The BFS to the key goes via 1252→1247 from every western outdoor segment — releasing the chain outdoors hands back to stock, which routes back through the blocked portal.
  - **Open:** Flight test of the new DLL (not yet deployed — GRUNTA .sp flight first, one change at a time). Whether the bot, once on the chain, completes the full climb to the east building in flight (flight 3 proved the full chain completes twice when engaged from outside; the climb legs need the DLL's LiftBNodeWaypoint + subdivision, which the straight-line sim does not model).

## Diagnosis — the ramp wedge (the prompt's fix alone is insufficient)

The prompt's diagnosis (slab pin + recovery discard + destination flipping) is correct as far as it goes, but it misses the actual blocker. The bot is not just pinned under a slab — it is **wedged between a rising ramp and the slab**.

Verified on disk against the live .sp collision mesh (`live_L1_aac15204.sp`, SHA-256 `aac15204e3343711bb73697b7b67589037cdad35c70fd52032c676be23570287`, 28,540,568 B; identical geometry to the pre-deploy `c528cc22…`):

- **The slab** (Fix C comment, Nov 29): 0.5 m slab at Y 67.5–68.0 spanning x[365,675] z[368,669] — the whole outdoor area. Ray down at (536, 108, 531.8) hits Y=68.0 (slab top). Ray up from the bot hits Y=67.5 (slab underside) at 0.6 m. `min_tri_dist` at the bot centre is 0.599 — the bot's top touches the slab underside. The bot pins at Y=66.9 = 67.5 − 0.6 (bot radius).
- **The ramp** (new finding): a sloped terrain surface rising northward from Y≈62 at Z=534 to Y≈68.5 at Z=528 (the portal face), spanning the full portal width (X 528–544). The gap between ramp and slab underside narrows northward: **1.62 m at the bot (Z=531.8), 0.7 m at Z=531, negative at Z=528**. The bot (1.2 m diameter) cannot fit. The closest triangle to the bot is a ramp triangle; the contact normal is (0,−1,0) (the slab). The bot is squeezed between the two.
- **The portal centre is inside the slab**: (536, 68, 528) is at Y=68.0, inside the slab (67.5–68.0). The ray bot→portal-centre is blocked by the slab at (536, 67.5, 529.7). The bot steers at a point inside solid collision and can never reach it.
- **The level aim does not help**: the sim's `move_slide` (the game's sliding model) moves the bot only **0.006 m north** on a level push, and a full level-aim sim run stalls at (536.0, 66.9, 531.79) — 0.01 m in 5 s. The ramp rises into the slab; there is no level path north. The prompt's prescribed fix (level re-aim + persistent hold) is therefore **necessary but not sufficient** for this stall — it fixes the recovery defects, but the bot needs a different route, not a different aim.
- **The route is the problem**: the game's BFS routes the bot to the key (seg 752) via 1252→1247 from every western outdoor segment (verified: 1252→752 is 57 hops via 1247; 1259→752 is 58 via 1252→1247; 1707→752 is 61 via 1252→1247). Only the eastern segments (1322, 1387) route east without via 1252. So the bot must get to the eastern/valley area — it cannot go north through 1252→1247.
- **Flight 3 confirms the viable route**: after stalling at the same spot, the bot returned to the player, descended to Y≈52, and reached the key via the low eastern route (1322→1387). The valley/east route works; the northern route does not.

## Fix — recovery + chain engagement (general, no hardcoded segments/coordinates)

All in `GameMod/GuidebotSteering.cs` (169 insertions, 6 deletions). No hardcoded segment numbers, coordinates, or chain names in the logic (1252 appears only in comments as the motivating case).

1. **NoProgressRecovery level clamp** (the prompt's fix): when re-aiming at the push-through point, if the portal normal is mostly horizontal (|normal.y| < 0.5 — a vertical portal, not a floor/ceiling portal), clamp the target's Y to the bot's current Y. The bot flies level instead of climbing into the slab. Do not clamp for a floor/ceiling portal (|normal.y| ≥ 0.5): there the height IS the traversal.
2. **NoProgressRecovery persistent hold** (the prompt's fix): the recovery aim is re-asserted every frame while the bot is still in the same segment and the goal/path hasn't changed (the stock follower's `ClearStalePortalFlag` discards a one-frame re-aim — the push-through point is 1.5 m from the portal centre, outside its 0.5 m tolerance). Cleared on segment change, goal/path change, or reaching the target. Never runs on chain-active frames (the postfix returns early), so the hold can never fight the chain.
3. **B-node chain stall request** (the actual unblock): when the recovery fires in an outdoor terrain segment (`IsTerrainCube`), it sets `s_bnodeChainStallRequest`. `TryBNodeOutsideDestination` honours it by engaging the chain from inside terrain — the join route is built from the bot's current position (the outside-node graph does not require the bot to be outside), and the valley route goes around the blockage. Fail-open: no sidecar / no chain / no join → stock destination untouched. The request is consumed on attempt; the recovery re-requests after its next window if the bot is still stuck.
4. **Re-entry grace terrain suppression**: the grace does not count ticks and does not release while the bot is in an outdoor terrain segment. The grace is a re-entry hold for entering a BUILDING (indoor); releasing outdoors hands back to stock, whose BFS routes back through the blocked portal. The chain releases once the bot is in a non-terrain (indoor) segment — the grace then counts and hands back for indoor navigation — or on the fail-open max hold. This preserves the normal indoor grace behaviour (flight-3 chain completions) while preventing premature release outdoors.

## Verifier — `tools/verify_guidebot_1252_steering.py` (4/4 sim checks)

Run on DarkCort (sections 1–4) and the VM (section 5, live .sp `aac15204…` + sidecar). Build via `tools/build-guidebot-1252-steering.bat` (MSBuild Restore + Rebuild, Release).

| Section | Result |
|---|---|
| 1. Build (MSBuild Restore + Rebuild, Release) | **PASS** — 0 errors, 2 known warnings only (CS0162, CS0414). Built DLL SHA-256 `869c396b51852a672cf3b5da666daed227b1f643e9071a4c4ce7a2b87318ff56`, **2,115,584 B**. |
| 2. Source (18 markers: level clamp, hold, chain request, gate, grace suppression; seg-8 chute + Case E + grace kept; FrameCycle absent; no hardcoded 1252/1247/coords in code) | **PASS** — 0 failures. |
| 3. DLL strings (new recovery/chain strings, UTF-8 + UTF-16LE) | **PASS** — 4/4. |
| 4. Git scope vs `8cebc6f` | **PASS** — only `GameMod/GuidebotSteering.cs` differs (tracked). |
| 5. Sim (live .sp collision world) | **PASS 4/4** (below). |

Sim results (section 5, live .sp `aac15204…`, 85,270 collision tris):

| Check | Result |
|---|---|
| **Pre** (stock rules from the flight-4 stall) reproduces the stall | **PASS** — STUCK at (536.0, 66.9, 531.79), seg 1252, t=5.0 s. Matches flight 4 (and flight 3). |
| **Post-level** (level aim, bot's Y) still stalls | **PASS** (honest negative) — STUCK at (536.0, 66.9, 531.79), 0.01 m in 5 s. Proves the level re-aim alone is insufficient for this wedge — the chain is the unblock. |
| **Post-chain** (room13_to_exit waypoints parsed FROM the sidecar, not hardcoded) reaches the valley | **PASS** — REACHED [103,5] (553.7, 52.9, 464.2) in 13.5 s, 3/3 waypoints: stall → [103,15] (2.5 s) → [103,6] (6.3 s) → [103,5] (13.5 s). Bot descended to Y≈53 (valley) and moved eastward past the ridge. All four chain legs raycast CLEAR against the live collision mesh. |
| **Control** (seg-8 chute leg, waypoints parsed FROM the .cs) clears seg 8 | **PASS** — route idx 62, past the seg-8 leg (final seg 1249). The full spawn→key run later stalls at seg 1249 — the known tower-complex stall from the seg-1389 work, a separate job, not a regression from this change. |

**No-regression** (built DLL markers): grace 8/8, Case E 5/5, Case D 5/5, Bnode 7/7 — all prior fix markers still present in the built DLL. The Case E / re-entry-grace phase verifiers are deploy-tied (their `post` phase checks a deployment), so they were not re-run; the marker + sim-control evidence above is the no-regression proof for this build-only job.

**Scope note (honest):** the sim models the valley portion of the chain only (stall → [103,15] → [103,6] → [103,5]). The remaining climb ([103,5] → [103,22] → [103,1] → [96,0], the east building) is NOT modelled: those legs climb through/above the slab and need the DLL's `LiftBNodeWaypoint` + subdivision to fly faithfully; a straight-line sim would falsely stall on the climb. Flight 3 already proved the full chain completes (twice) once engaged. The sim proves the new part — the stall → valley unblock.

## Build / deploy state

- **New DLL (built, NOT deployed):** SHA-256 `869c396b51852a672cf3b5da666daed227b1f643e9071a4c4ce7a2b87318ff56`, **2,115,584 B**, at `GameMod/bin/Release/GameMod.dll`. Re-measured on disk (full SHA-256, not copied from a report).
- **Live DLL (untouched):** SHA-256 `6ad69513f3da77283a227aaf370456b86b42aa594b91a29e59cbce68d37b79e3`, **2,114,560 B**, at `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`. **Do NOT deploy yet** — the GRUNTA .sp (`aac15204…`) was just deployed Dec 7 and its flight comes first; flights stay one change at a time.
- **Live .sp (GRUNTA deploy, Dec 7):** SHA-256 `aac15204e3343711bb73697b7b67589037cdad35c70fd52032c676be23570287`, 28,540,568 B, at both game locations. Collision geometry identical to the pre-deploy `c528cc22…` (85,270 tris).
- **OLMod repo:** branch `live`, HEAD `8cebc6f` before this job. This job commits the fix + verifier + report (local only — **never push OLMod**).
- **Files:** `GameMod/GuidebotSteering.cs` (modified), `tools/verify_guidebot_1252_steering.py` (new), `tools/build-guidebot-1252-steering.bat` (new), `docs/reports/guidebot-1252-steering-2026-12-07.md` (this report). The build log `tools/build-guidebot-1252-steering.log` is a build artifact, not committed.

## Flight owed (after the GRUNTA flight, when Jason says go)

Deploy the new DLL (`869c396b…`, 2,115,584 B), then fly the GuideBot from the forcefield door toward the key and confirm:
1. The bot does NOT stall at (536, 66.9, 531.8) in seg 1252 (the flight-3/4 wedge spot).
2. On stall in outdoor terrain, the recovery requests the chain (`[GuidebotBnodes] stall request: engaging chain from inside terrain seg …` in the log) and the bot descends to the valley (Y≈52–56) and follows the chain eastward.
3. The bot reaches the key area (or the east building) without the 1252 wedge; 0 NREs.
4. The re-entry grace still works on indoor re-entry (chain hands back to stock inside the building, no premature release outdoors).
5. Seg-8 leg still passes (Case E aim), and no regression in the room-13 chain completions.

## Action Split Footer

- **You (Jason):** Fly the GRUNTA .sp first (three corrected robots + unmoved target; OUT2's 3.78 m move is a judgment call). When that flight is done, say go and I will deploy this DLL (`869c396b…`) for the GuideBot flight above. Nothing to click or install for this job.
- **Coding agent:** Job complete. No further code work in this job. (If the flight shows the chain does not engage or the climb to the east building fails, that is the next job — bring the flight log.)
- **Muse (Bob):** Once Jason says go (after the GRUNTA flight): deploy the new DLL (hash-verify `869c396b…`, 2,115,584 B, at the game DLL path; back up the live `6ad69513…` first), fetch `output_log.txt` immediately after the flight, and check the five flight items above.
