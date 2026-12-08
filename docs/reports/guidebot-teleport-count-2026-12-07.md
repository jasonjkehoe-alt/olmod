# GuideBot Teleport Count — Fix the 7 Stall Points from Flight 11

## Flight / Bug Diagnosis Header
- **Log verified:** `output_log-2026-12-07-guidebot-flight11.txt` (4,253,522 B, 37,666 lines, last write 21:08:00 CT); live DLL `82d21fd7…` (919/322 portal fix, commit `f41fd51`); live L1 `.sp` SHA-256 `aac15204e3343711bb73697b7b67589037cdad35c70fd52032c676be23570287` (28,540,568 B); 0 NREs.
- **Trigger anchor:** 7 `[GuidebotStuckReturn] bot teleported forward` lines (33442, 34233, 34717, 35828, 36443, 36580, 36792). T1 and T3 fired via the 12 s free-space stall sensor (log lines 33440, 34715: "bot still 12 s"); T2/T4/T5/T6/T7 fired via the stock wall-contact trigger (3 stuck-resets, `m_collided_stay_count` > 50) — no free-space stall line precedes those teleports. In each case the bot was still (net displacement < 0.5 m) and the player was ahead on the goal route.
- **Control check:** Each stall reproduced in an offline sim against the live `.sp`/`.overload` segment graph (`tools/verify_guidebot_teleport_count.py`): PRE run reproduces all 7 stalls (7 teleports); the same sim with the fixes shows the POST count below. Geometry facts (segment neighbours, portal quads, BFS routes) were measured from the decompiled `.overload`, not assumed.
- **Proven vs. Open:**
  - Proven: root cause of each of the 7 stalls (below), each with exact log lines and sim output.
  - Proven: the 4 fixes are general rules (no hardcoded segs/coords); the teleport (`GuidebotStuckReturn.TeleportForward`) is untouched.
  - Proven: build 0 errors, staged DLL hash/size re-measured on disk (below).
  - Open: flight is the final verdict — the sim proves the fix logic, not the physics. A flight may still hit a NEW stall point (as flight 11 did vs flight 10); the teleport remains the backstop for any stall the fixes do not cure.

## Jason's decision (Dec 7 ~21:13 CT)
Keep the teleport. It is a good crutch. The goal is to minimise how often it fires by fixing the underlying navigation stalls. The teleport count is the score: fewer teleports = better navigation. Flight 10 had 3 teleports, flight 11 had 7 — the count went UP because the bot got further and hit new stall points.

## The 7 stalls (Flight 11)

| # | Flight t | Bot stuck at (POS LOG seg / pos) | Teleport (log segs) | Stall dest / dist |
|---|----------|----------------------------------|---------------------|-------------------|
| 1 | ~99.7 s  | seg 1345, (575.6, 31.3, 445.0) | 1352 → 1711 | (580.5, 30.4, 443.9), 5.1 m |
| 2 | ~110.7 s | seg 269, (584.1, 35.8, 390.3)  | 270 → 285  | (568.0, 28.0, 440.0), stale |
| 3 | ~123.8 s | seg 285, (571.0, 41.2, 411.3)  | 284 → 294  | (569.0, 41.4, 412.1), 2.2 m |
| 4 | ~129.8 s | seg 42, (581.6, 48.2, 442.8)   | 807 → 804  | (not logged separately) |
| 5 | ~156.9 s | seg 333, (641.7, 56.6, 517.1)  | 334 → 322  | (644.6, 57.4, 517.8), 3.3 m |
| 6 | ~163.0 s | seg 322, (640.0, 58.3, 515.7)  | 321 → 801  | (636.9, 58.1, 515.3), 3.1 m |
| 7 | ~172.0 s | seg 1576, (645.6, 51.6, 454.6) | 1575 → 603 | (648.0, 48.0, 456.0), ~4 m |

The bot got to seg 740, 22.76 m from the key (3 hops via BFS), but did not reach seg 752. The 919/322 loop is FIXED (bot never went to seg 919, passed through 322 without looping) — these are 7 different stall points.

## Root causes (proven by log + geometry sim)

### T1 — Chain final-waypoint wall (RECURRING; same stall as flight 10)
- The bot is on chain `exit_to_room46`, wp 8/9, holding-final, aiming directly at the final waypoint `[46,0]` = (580.5, 30.4, 443.9) in seg 1710.
- The direct line from (575.6, 31.3, 445.0) in seg 1345 crosses the +X face (X=576), which has **no portal** to seg 1711: 1345's neighbours are [1352, 1346]; 1711's neighbours are [1710, 1414]. It is a solid wall. The bot flies into it and wedges (vel 0.00).
- The chain never releases: the re-entry grace never starts because the bot is in a **terrain** segment (1345) — grace init and tick counting are terrain-guarded in `TryBNodeOutsideDestination` — and the grace release only fires when the bot is inside a non-terrain segment. Deadlock: the chain holds forever, the grace never starts, the stall sensor fires.
- Why the first three T1 stalls did not teleport: the player was off-route (in terrain segs 1429, 1296, 1354 at t~63.5/75.6/87.6 s), so `GuidebotStuckReturn` silently declined (playerPos = −1, not on the bot's `Global_path`). Only at the 4th stall (t~99.7 s) was the player at seg 1408 (on the path, idx 5 > bot idx 1), so the teleport fired (1352→1711).
- Correct route (forcefield-free BFS, verified in sim): 1345→1352→1414→1711→1710→263→…→752, 117 hops via Room 46. The chain's final leg has no bnode that routes the bot around the wall; the chain aims straight at the waypoint.
- Log: teleport at line 33442; stall lines 22319, 26047, 29742, 33440 (same dest); chain lines show `wp 8/9 (holding-final), tick=0/70`.

### T2 — Stale off-route destination
- After teleport 1, the bot's destination is (568.0, 28.0, 440.0) = **seg 1345's centre**. Seg 1345 is **not on the bot's new route** (forcefield-free BFS 1711→752). The destination flips between that stale centre and the correct 269→270 portal aim (585.8, 35.6, 395.1) / (583.0, 35.5, 395.0); the bot slows (vel 5.85 → 1.03 m/s) and stalls.
- `RepairStaleDestination` only repairs destinations matching route segments **behind** the bot (`i < pos`). A destination matching a segment that is not on the route at all is never repaired — that is the gap. The kept-path skip in `CreatePathToSegment` leaves the destination at the old route origin's centre after a teleport re-path.
- Log: line 34193 `stale portal flag cleared: dest (568.0, 28.0, 440.0) is not the 269->270 portal/next centre`; teleport at 34233 (270→285, player idx 30 > bot idx 16).

### T3 — Wedged straddling the 285→284 portal (frozen, stay=23)
- The bot was teleported into seg 285 (neighbours [902, 284]; a dead-end off the main route). Its route is 285→284→283→… The bot sits at (571.0, 41.2, 411.3), **exactly frozen** for 5+ s (POS LOG t=118.8–123.8 identical to 0.1 m), vel 0.00, `stay=23` (wall contact, `m_collided_stay_count`).
- The portal 285→284 is LARGE (X=570.48, Y[37.26, 45.94], Z[409.67, 414.45], 8.68×4.78 m) and the bot is centred in it — this is **not** a narrow-portal clip. The bot's sphere straddles the plane (west edge X=570.4, 0.08 m past it) and the physics treats it as wedged. No entities in seg 285/284 (verified: no door, prop, or forcefield) — a pure geometry wedge.
- The no-progress recovery hold re-asserts the push-through target (569.0, 41.4, 412.1) every frame, but the bot does not move — the hold re-asserts the **same unreachable aim** instead of trying a different approach.
- Log: teleport at 34717 (284→294); overrides `portal-crossing far-centre clamp 285->284` and `no-progress recovery hold` alternating at 34711–34714.

### T4 — Path-index desync + wedge at the 42→807 portal (stock wall-contact trigger)
- Teleport at line 35828 with **no preceding "free-space stall" line** — this is the stock wall-contact trigger (`m_collided_stay_count` > 50), not the free-space sensor.
- The bot is at seg 42, (581.6, 48.2, 442.8), but its path segment is 807 (index 51): the bot is in 42, the path is at 807. The overrides alternate `portal-crossing exit-aligned aim 42->807` and `doorway-crossing 42->807` — the bot is at the 42→807 portal, trying to cross, while the path index points past it.
- After the teleport the repair DID fire for the behind-the-bot case (`resync path index 51 -> 54`, `stale-origin destination repaired: dest was route seg 807 centre (path pos 51, behind bot at pos 54), re-resolved to seg 803 centre (path pos 55)`), but it did not prevent the stall — the bot was already wedged at the portal.

### T5 — Wedged at the narrow 333→334 portal (stay=41)
- Portal 333→334 at X=643.07, Y[54.53, 61.71], Z[516.78, 518.77] — only **1.99 m wide in Z**. Bot radius 0.60 m (diameter 1.20 m). The bot is at (641.7, 56.6, 517.1), Z=517.1, 0.675 m off the portal centre Z=517.775. Its Z extent [516.5, 517.7] overlaps the portal's low-Z edge (516.78) by **0.28 m** — it is clipping the frame. Seg 333's low-Z face (Z=516.8) is a solid wall (neighbour −1); the bot's sphere penetrates it by 0.3 m.
- The recovery hold (`no-progress recovery 333->334` → (644.6, 57.4, 517.8), the push-through point) re-asserts the same aim, but the bot does not move (vel 0.00, stay=41). Frozen at (641.7, 56.6, 517.1) t=151.9–156.9 (POS LOG).
- Log: teleport at 36443 (334→322, player idx 4 > bot idx 1).

### T6 — Wedged at the narrow 322→321 portal + path-index desync (at the 919/322 portal)
- Portal 322→321 at X=638.39, Y[54.53, 61.71], Z[514.32, 516.28] — only **1.96 m wide in Z**. The bot is at (640.0, 58.3, 515.7), Z=515.7, 0.4 m off the portal centre Z=515.3. Its Z extent [515.1, 516.3] overlaps the portal's high-Z edge (516.28) by **0.02 m** — clipping the frame.
- ALSO a desync: the bot is physically in 322, but its path index is 5 = seg 321 (it already crossed 321→322, but the index still points at 321, so the steering aims it **backward** to 321). Seg 322 is not on the bot's path (the path goes via 321, not 322), so `ResyncPathIndex` cannot find 322 on the route and the index stays at 321.
- Overrides alternate `portal-crossing far-centre clamp 322->321` → (636.9, 58.1, 515.3) and `no-progress recovery hold` → (636.9, 58.3, 515.3). Frozen at (640.0, 58.3, 515.7) t=157.9–163.0.
- Log: teleport at 36580 (321→801, player idx 14 > bot idx 5).

### T7 — Destination flipping / oscillation (seg 1576, path 171 long)
- The bot is at seg 1576, (645.6, 51.6, 454.6), path pos 1 of 171. Its destination flips between (648.0, 48.0, 456.0) [the 1576→1575 portal centre, Y=48] and (648.0, 44.0, 456.0) [seg 1575's centre, Y=44].
- The bot **moves** (1.55 m/s; defers `bot moving |v|=1.44`, `|v|=1.16`) but makes **no net progress** — it oscillates vertically between the two destinations. The portal 1576→1575 is HUGE (Y=48, X[640, 656], Z[448, 464], 16×16 m floor); the bot should descend easily.
- `NoProgressRecovery` does **not** fire: it resets its anchor when the bot moves > 0.5 m **gross** from the anchor, and the oscillation moves > 0.5 m gross, so the anchor keeps resetting. But the stall sensor measures **net** displacement over 12 s (< 0.5 m), which the oscillation fails. Mismatch: the recovery uses gross movement, the stall sensor uses net displacement.
- The forcefield-free BFS 1576→752 is 122 hops via 1575→1574→…→1414→1711→1710→263 (not the 48-hop plain BFS via the sealed exit 1613→1709→1708→775→779). Seg 603 is at pos 103 on the FF-free 1576→752 path (path len 123); the log's path (603 at pos 171) is a longer/stale path.
- Log: teleport at 36792 (1575→603, player idx 171 > bot idx 1).

### Common causes (grouped)
- **A. Chain pinned in terrain (T1):** the grace cannot start or release in terrain, so a chain aiming across a solid wall deadlocks. One fix (chain no-progress release).
- **B. Stale destination the repair does not cover (T2, and T4's desync):** `RepairStaleDestination` only handles route segments behind the bot, not segments off the route entirely. One fix (off-route extension).
- **C. Recovery hold re-asserting an unreachable aim (T3, T4, T5, T6):** the bot is wedged against a wall/portal frame, and the no-progress recovery hold re-asserts the same push-through aim forever instead of freeing the wedge. One fix (hold escalation: back off to the segment centre, then re-approach).
- **D. Gross-movement vs net-progress mismatch (T7):** `NoProgressRecovery` resets on gross movement, so an oscillating bot never triggers it, while the stall sensor (net displacement) still fires. One fix (net-progress criterion).

## The fixes (all in `GameMod/GuidebotSteering.cs`; general rules, no hardcoded segs/coords)

### Fix 1 — Chain no-progress release (T1)
- New constants `kChainNoProgressSeconds = 8.0f`, `kChainNoProgressDistance = 0.5f`; new state `s_chainProgressAnchorPos/Time/Armed` (reset in `ClearBNodeChain`).
- In `TryBNodeOutsideDestination`, after the advance loop: if the bot has made no net progress (> 0.5 m from the anchor) for 8 s while a chain is active, release the chain — log `chain no-progress release`, restore the saved pre-chain goal triple (same as the grace release), set `sub_move_timer = -1`, `ClearBNodeChain()`, return false so stock takes over.
- 8 s is inside the 12 s stall window, so stock BFS gets 4 s to route the bot (the forcefield-free BFS from 1345 routes via Room 46) before the teleport fires. Normal chain flight moves metres per second, so the anchor resets constantly and the release never trips in normal flight.

### Fix 2 — `RepairStaleDestination` off-route extension (T2, T4)
- After the existing behind-the-bot scan and the pos-0 own-centre case, if no match, scan **all** segments: if the destination matches any segment's centre within 0.5 m and that segment is **not** on the route at-or-after the bot's path position, re-resolve the destination forward to `Global_path[pos+1]` centre, set the portal flag false, and log `stale off-route destination repaired`.
- A destination matching a segment centre off the route can never be a legitimate forward aim (a forward aim is a route segment at-or-after pos, or a portal point), so the repair is safe. Portal points, chain waypoints, and forward route centres are unaffected. The full-segment scan only runs when the route scans found nothing.

### Fix 3 — `NoProgressRecovery` net-progress criterion (T7)
- Progress is now measured as **getting closer to the destination**, not as gross movement from the anchor. New state `s_noProgressAnchorDest` / `s_noProgressAnchorDestDist` (set whenever the anchor is set/armed/reset).
- The anchor resets only when the bot's distance to the destination has shrunk by > 0.5 m since the anchor was set, or when the destination has changed by > 1.0 m (the old progress measurement is invalid for a new dest). An oscillating bot (moving grossly but never approaching its dest) no longer resets the anchor, so the recovery fires after 5 s and re-aims at the push-through point, breaking the oscillation.
- Log text updated from "has not moved" to "has not approached dest by" to match the new criterion.

### Fix 4 — Recovery-hold escalation: back off to the segment centre (T3, T4, T5, T6)
- When the recovery hold is set, record the hold-start position/time/distance (`s_recoveryHoldStartPos/Time/Dist`). While the hold is active, if the bot has not approached the hold target by > 0.5 m in 5 s (`kRecoveryHoldEscalateSeconds`), the hold is failing (the bot is wedged) — escalate: set the destination to the bot's **current segment's centre** (open space, away from the wall/frame), log `no-progress recovery escalation`, and enter the back-off state.
- The back-off is re-asserted every frame until the bot moves within 1.0 m of the segment centre, changes segment, the goal changes, or 3 s elapse (`kRecoveryBackoffSeconds`, `kRecoveryBackoffReach`). Then it clears and stock re-derives the destination, so the bot re-approaches the portal from a clean centred position.
- This is a standard unstick behaviour, and it only fires when the hold is demonstrably failing (5 s of no approach). It never fires during normal flight. If the back-off does not free the bot, the teleport remains the backstop (the fix can only help, not hurt).

### Fix 4 revision — wedged bots back off immediately (T4, T5)
- Trigger audit (verified from the flight log): T1 and T3 fired via the 12 s **free-space stall** sensor (log lines 33440, 34715). T2/T4/T5/T6/T7 fired via the **stock wall-contact trigger** (3 stuck-resets, `m_collided_stay_count` > 50 each), ~5–6 s after wedging — faster than the 12 s sensor. The original Fix 4 (5 s recovery + 5 s hold escalation = 10 s) is too slow for T4/T5 (wall-contact at ~5–5.8 s). Note: T3 fired via free-space at 12 s, so the 10 s escalation does beat it — the verifier's first audit erred in calling T3 "too late".
- A **wedged** bot is one in wall contact AND nearly still: `GetCollidedStayCount(bot) > 0` AND `|velocity| < 0.5 m/s`. New constant `kRecoveryWedgedWindowSeconds = 3.0f`.
- Wedged window: the recovery fires after **3.0 s** (not 5.0 s) when wedged. Non-wedged bots still use 5.0 s.
- Direct back-off: when the recovery fires AND the bot is wedged AND it is in a **non-terrain (indoor)** segment, go **directly** to the back-off (current segment's centre) — skip the push-through hold entirely. Log `no-progress recovery back-off (wedged)`.
- Terrain exception (critical): a wedged bot in a **terrain** segment does NOT take the direct back-off — it sets the hold AND requests the chain (the 1252 fix). The back-off would bypass the chain and leave the bot on the blocked BFS portal. The 3 s window still applies in terrain (it requests the chain sooner).
- The 5 s hold escalation (original Fix 4) remains as a fallback for bots that become wedged after the hold is set, or whose hold fails for another reason.
- Revised timing: a wedged indoor bot recovers at ~3 s and backs off immediately, beating the ~5–6 s wall-contact trigger by 2–3 s. T7 is not wedged (the bot moves at 1.55 m/s), so it uses Fix 3's 5 s net-progress recovery — marginal vs the ~6 s wall-contact trigger, reported as marginal, not hidden.

## What was NOT changed
- `GuidebotStuckReturn.cs` and the teleport (`TeleportForward`) are **untouched** — the teleport stays exactly as it is, as Jason decided.
- No other `GameMod` files were modified. Only `GameMod/GuidebotSteering.cs` (+ verifier + this report).
- Prior fixes are preserved: 1252 steering, chain direction, chain release, chain goal-restore, forcefield BFS, and the 919/322 portal fix are all still in place and are covered by the no-regression sims below.

## Verification
- Verifier: `tools/verify_guidebot_teleport_count.py` (2,025 lines, in the OLMod repo). It loads the real `.overload` segment graph (1,754 segs), steps each of the 7 Flight 11 stall scenarios at 0.1 s ticks with the bot's real stuck position/path/dest from the log, and models **both** teleport triggers: the 12 s free-space stall sensor (T1/T3) and the stock wall-contact trigger (3 stuck-resets) at the per-scenario log times (T2 3.7 s, T4 5.8 s, T5 5.0 s, T6 5.1 s, T7 6.0 s). A POST cure must beat the trigger that actually fired, not just the 12 s sensor. The POST count is simulated, not hardcoded.
- **PRE (old logic): 7 teleports** — reproduces every Flight 11 stall: T1 12.0 s (free-space), T2 3.7 s (wall-contact), T3 12.0 s (free-space), T4 5.8 s (wall-contact), T5 5.0 s (wall-contact), T6 5.1 s (wall-contact), T7 6.0 s (wall-contact).
- **POST (new logic): 0 teleports** — every stall is cured before its trigger fires:

| Scenario | Outcome | Cure | Trigger | Verdict |
|---|---|---|---|---|
| T1 chain final-waypoint wall | FREED 9.2 s (seg 1352) | 8.1 s | free-space 12.0 s | beats it (Fix 1 chain release at 8.0 s) |
| T2 stale off-route destination | FREED 0.9 s (seg 270) | 0.0 s | wall-contact 3.7 s | beats it (Fix 2) |
| T3 straddling 285→284 portal | FREED 3.6 s (seg 284) | 3.1 s | free-space 12.0 s | beats it (direct back-off at 3.0 s) |
| T4 desync + wedge at 42→807 | FREED 3.6 s (seg 807) | 3.0 s | wall-contact 5.8 s | beats it (direct back-off at 3.0 s) |
| T5 narrow 333→334 portal | FREED 3.5 s (seg 334) | 3.0 s | wall-contact 5.0 s | beats it (direct back-off at 3.0 s) |
| T6 narrow 322→321 portal + desync | FREED 0.2 s (seg 309) | 0.1 s | wall-contact 5.1 s | beats it (Fix 2) |
| T7 dest-flip oscillation | FREED 5.8 s (seg 1575) | 5.0 s | wall-contact 6.0 s | **MARGINAL** — ~1 s of margin |

- **T7 is marginal, not hidden.** Its cure (5.0 s, Fix 3's net-progress recovery) beats the wall-contact trigger (~6.0 s) by only ~1 s, and the trigger timing can vary run to run. Flight 12 is the verdict for T7; if it still teleports there, the next step is a faster recovery for oscillating bots, not a teleport change.
- **No-regression sims — all PASS in both PRE and POST** (zero FAIL lines): (a) 1252 steering — POST fires at 3.0 s (wedged window applies in terrain) and takes the **hold, not the direct back-off**, and **requests the chain** (the terrain exception is verified); (b) chain direction; (c) chain release; (d) chain goal-restore; (e) forcefield BFS (1707→752 128 hops, 1710→752 113 hops indoors); (f) 919/322 portal (PRE clearance −0.15 m CLIPS, POST +0.20 m CLEARS, aim 639.49). Spec-geometry checks (9 BFS hop counts, centres, portal spans, terrain cubes, no entities in stall segs) all PASS. 139 PASS lines in the both-mode run.
- Commands (from `~/workspace/guidebot-tc/work/`): `python3 verify_guidebot_teleport_count.py --pre` → PRE 7/7, exit 0; `--post` → POST 0/7, exit 0; default (`--both`) → `SUMMARY: PRE 7 teleports, POST 0 teleports (free-space + wall-contact triggers modelled); no-regression PASS`, `OVERALL: PASS`, exit 0, 7.3 s.
- The verifier verifies the **logic as specified** against the C# text; it does not prove the compiled C# behaves this way in the game. Flight remains the verdict, especially for T7's marginal case.

## Build
- MSBuild Restore + Rebuild, **0 errors**. 2 warnings, both known and unchanged from the previous build: CS0162 (unreachable code, pre-existing test-flight hold at `GuidebotSteering.cs:6007` — line number shifted from 5946 by the added code) and CS0414 (`MPLevelSelect.filterNotFound`, never used).
- Staged DLL: `GameMod/bin/Release/GameMod.dll`, SHA-256 `a8b5769f1708a8881cc9abe14680391b52e79e42ae5c823e39be4f0a410199e7`, 2,126,336 bytes (previous DLL `82d21fd7…` was 2,122,752 bytes; +3,584 bytes for the four fixes plus the Fix 4 wedged revision). Hash and size re-measured on disk after the build. The first build (Fixes 1–4 as originally specified) was SHA-256 `ba744359f8cf119dffc89a2606d9037f6e8565ae4981b110436ade1092c2aea3`, 2,125,824 bytes; the Fix 4 revision superseded it (rebuilt, same 0 errors / 2 known warnings).
- Commit: `217787c` (local only, on OLMod `live`; **not pushed**).
- Live DLL is still `82d21fd7…` — **not deployed**. Do not fly until Bob verifies on disk and deploys.

## Action Split Footer
- **You:** Nothing yet — do not fly. Bob verifies on disk and deploys; the flight check comes after that.
- **Coding agent:** Done — the four fixes are implemented, built (0 errors), verified in sim, and committed locally. Do not push OLMod. Do not deploy.
- **Muse:** I will verify the staged DLL hash/size on disk against the build, confirm the commit, and deploy when Jason says to fly.
