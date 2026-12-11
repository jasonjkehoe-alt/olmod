# GuideBot seg-87 stall pin-down — room 26 (north mouth of the ribbed tube)

**Date:** 2026-11-29 (overnight diagnostic; read-only, no code/DLL/.sp/converter change)
**Log:** `~/workspace/flight-video/output_log_2026-11-29_probe-flight.txt` (flown Nov 29 ~22:30)
**Build under test:** live L1 `.sp` MD5 `05ea2bd8`, GameMod.dll MD5 `fda28fff` (combined probe, OLMod `b2d22db`)

---

## Flight / Bug Diagnosis Header

- **Log verified:** Unity `2017.4.10f1` (9254330dccd6), olmod `0.5.14`, game `1.1.1886.0`, RTX 3060, command line `olmod.exe -modded`. Log is 32,519 lines, **0 NREs**. `[POS LOG] started: interval=1.0s scene=UserLevel key=found` (logline 11963). The combined-probe DLL is confirmed live in the log: `[GuidebotSteering]` resync / HoldPortalLine / `[POS LOG]` lines are present throughout, and the key probe logged the stock key (`entity_item_security_key`, seg 752). No build-hash line for GameMod.dll exists in the log itself; the DLL identity is taken from the deploy record (MD5 `fda28fff`, 1,962,496 B, commit `b2d22db`), which is the build deployed live Nov 29 ~22:10 and not changed since.
- **Trigger anchor:** logline **14090** — the first `[GuidebotSteering]` line with `seg=87`: `dest (439.8, 54.9, 501.4) (portal=False, index=33, seg=87) from (438.6, 55.0, 502.0) vel (17.5, -0.1, -4.5) |v|=18.08 robot_stay=0 stay=0`. The bot entered seg 87 at (438.6, 55.0, 502.0) moving **east at 18.08 m/s** (velocity (17.5, −0.1, −4.5) — east and slightly south), not north toward the 87→88 portal. The `[POS LOG]` first shows the bot in seg 87 at **t=20.3s**; it is still there at t=146.8s and absent after. The stall is 126 seconds, t=20.3s → 146.8s, at (440.2, 54.9, 504.0).
- **Control check:** the same sphere-sweep (bot radius 0.6 m, 0.05 m sampling, room-26 dmesh) run on a known-clean transit — seg 94→91 in room 27, (410.5, 55.0, 499.6) → (419.2, 54.9, 502.1) — gives **4.04 m clearance** (tri 447, `p-she techwall3`), wide open, and the bot flew that leg cleanly in the same flight. The same method on the stall geometry gives: stall point → seg 88 centre **1.124 m clearance** (tri 185, `p-she ribbed1`) — clear; the bot's natural diagonal approach, west portal → seg 88 centre, **0.009 m clearance** (tri 187) — blocked; the bot's actual trajectory **0.533 m** from tri 185 and **0.555 m** from tri 187 — both under the 0.6 m radius, i.e. a collision. The method separates clean from blocked legs by two orders of magnitude, so the room-26 numbers are not a measurement artifact.
- **Proven vs. Open:** see the split at the end of the Findings section. Headline: the physical blocker (west-wall ribs) and the steering trap (50/50 destination flip, Case B never firing, push-through point coinciding with the segment centre) are **proven**; the exact reason Case B never fired (GetPortalCentre failure vs. ordering) and the exact bounce face/edge are **open**.

---

## Findings

### 1. The route is valid; the first leg is 87→88

BFS over the live `.sp` segment graph (`~/workspace/pathfinding/d3_sp_level01.overload`, 1,846 segments) gives an 87-leg route 87 → 752 (key room):
`[87, 88, 89, 828, 827, 82, 81, 818, 817, 65, 794, 793, 13, 15, 16, 790, 789, 8, 791, 792, 22, 25, 26, 27, 28, 1706, 1707, 1257, 1258, 1259, 1252, 1247, 1245, 1243, 1240, 1236, 1292, 1357, 1419, 1472, 1511, 1544, 1578, 1613, 1709, 1708, 775, 1003, 1004, 784, 1008, 1007, 783, 782, 781, 1006, 1005, 779, 778, 942, 941, 619, 616, 613, 607, 608, 609, 603, 604, 935, 936, 634, 635, 631, 632, 633, 951, 952, 768, 769, 770, 992, 991, 740, 993, 994, 752]`.
The route goes through seg 8 (the seg-8 chute fix) and then outside — it is the same v2 outdoor route the bot took to reach room 26. No pathfinding-NONE segment is on the route up to the stall, and the bot's goal was correct throughout (goal=752, lead=TO_GOAL, submode=GO_TO_KEY from t=9.3s). **The stall is not a routing failure and not a NONE-cell failure.** The bot never got past the first leg.

### 2. Room 26 geometry — the portal is open, the approach is not

Room 26: centre (442.41, 54.9, 503.52), dims 9.19 × 6.64 × 9.15, bounds x[437.81, 447.01] y[51.58, 58.22] z[498.95, 508.1]. Exactly 2 portals: west to room 27 (centre (437.82, 54.82, 501.42)) and north to room 25 (centre (444.53, 54.82, 508.09)). The 87→88 portal is a **3.54 × 7.04 m** opening at z=504.1, centre (440.09, 54.9, 504.1). Seg 87 centre (440.09, 54.9, 501.43); seg 88 centre (440.09, 54.9, 505.85); seg 88 neighbours [−1, −1, 87, −1, 89, −1].

Room 26 is the north mouth of the ribbed tube (room 25), and the ribs continue into it on **both** walls. The west-wall ribs (`p-she ribbed1`, tris 185/187) protrude east to x≈439.72:

- Tri 185: (438.27, 54.82, 505.28), (439.72, 53.58, 502.84), (439.57, 54.82, 502.73)
- Tri 187: (439.72, 56.06, 502.84), (438.27, 54.82, 505.28), (439.57, 54.82, 502.73)

A companion sloped face, tri 154 (`p-she ribbed1`), runs from the rib tip (439.72, 56.06, 502.84) down-east to (441.59, 54.82, 500.69). East-wall ribs reach x≈445.63–446.98 (tris 72–77). The clear lane between the west-rib tips (x≤439.72) and the east ribs (x≥445.63) is ~5.9 m wide in x, but the bot's segment-centre path sits at x=440.09 — only 0.37 m east of the west-rib tips — so the lane is effectively a knife-edge on the west side.

Sphere-sweep results (bot radius 0.6 m, room-26 dmesh, transform verified: transformed bbox matches room bounds exactly):

| Path | Clearance | Verdict |
|---|---|---|
| Stall point (440.2, 54.8, 504.0) → seg 88 centre | **1.124 m** (tri 185) | CLEAR — the portal itself is open |
| West portal → seg 88 centre (direct diagonal) | **0.009 m** (tri 187) | BLOCKED — runs through the rib |
| Bot's actual trajectory (drifting west) | **0.533 m** (tri 185), **0.555 m** (tri 187) | COLLISION — both under 0.6 m radius |
| Stall point → seg 89 centre | **0.007 m** (tri 51, `p-covplain3`) | BLOCKED — aiming past seg 88 is not an option |
| Control: room 27, seg 94→91 | **4.04 m** (tri 447) | CLEAR — bot flew it cleanly |

### 3. The bounce — entry at 18 m/s east, drift west into the ribs

The bot entered seg 87 at logline 14090 moving **east at 18.08 m/s** (velocity (17.5, −0.1, −4.5)), i.e. it came through the west portal at high speed heading east, while the route needs it to go **north** through the 87→88 portal — a ~90° turn inside a 9.19 m-wide room. It overshot east, the steering pulled it north-west, and its trajectory drifted west into the protruding ribs. Velocity flipped from (−2.6, 1.9, 5.3) |v|=6.21 to (1.4, 1.6, −2.4) |v|=3.19 at (439.7, 54.8, 503.7) — a bounce off the ribs (the trajectory passes 0.533 m / 0.555 m from tris 185/187, under the 0.6 m radius). It briefly re-accelerated north (|v| back to ~4.08) then settled. The first |v| < 0.5 is at logline 14248, position (440.3, 54.8, 503.9) — within ~1–2 s of entry the bot was essentially stopped, and it stayed stopped.

After logline 14200, the bot's velocity is **< 0.5 m/s in 14,897 of 15,011 samples (99.2%)**; only 28 samples exceed 2.0 m/s (all in the first moments after the bounce). The position stays at (440.2, 54.9, 504.0) for the whole 126 s. `robot_stay=0` and `stay=0` throughout — this is a **force/damping stall, not a collision stall** (the bot is not wedged against geometry; it is sitting in open space, 1.124 m from the nearest face, and not moving).

### 4. The trap — the destination flips portal ↔ centre exactly 50/50

During the stall (loglines 14144–31000), the `[GuidebotSteering] dest` lines flip between two aim points:

- `dest (440.1, 54.9, 504.1) (portal=True, index=34, seg=87)` — the 87→88 portal centre, 0.14 m from the bot
- `dest (440.1, 54.9, 505.6) (portal=False, index=33, seg=87)` — seg 88's centre, 1.6 m from the bot

Count: **portal=True 7,515 lines, portal=False 7,515 lines — exactly 50/50**, alternating every frame. The two aim directions from the bot are ~50° apart (portal-point direction ≈ (−0.58, 0.58, 0.58); seg-88-centre direction ≈ (−0.06, 0.06, 0.998)). This is the E2D820BC limit cycle described in `GuidebotSteering_live.cs` L1371–1385: the stock `DoPathFollowPreDefined` branch 6 aims at the portal centre when the next centre is not visible, re-aims at the segment centre when the bot comes within 1.0 m of the portal centre, and `MaybeAdvanceSegment` advances the index on mere visibility — while the resync pins the index back. The constant-magnitude `AddForce` (`DoPathfindMovement`, decompile L91810) never builds velocity in either direction because the aim flips every frame.

Supporting log evidence in the stall window: **473×** `resync path index 35 -> 33 (pull-back: bot segment 87 at path pos 33)`; **160×** `resync path index 2 -> 0 (pull-back: bot segment 87 at path pos 0)` (after the key grab rebuilt the path with seg 87 at pos 0); **31×** `kept path to 752 (bot seg 87 at path pos 33, index 33 preserved)`; **30** `stuck-watch` lines, e.g. logline 14961: `leg=87->88`, `portal=0.2m from portal`, `goal=GO_TO_KEY/752`, `nearest-doorway=217->213 78.4m`, `vel (0,0,0) |v|=0.02`. The index can never advance because the bot never enters seg 88, and the bot never enters seg 88 because the force cancels.

### 5. HoldPortalLine Case B never fires — and could not help this leg even if it did

`HoldPortalLine` (`GuidebotSteering_live.cs` L1439–1624) is the cycle-break built for exactly this pattern. Case B (non-doorway legs) fires when: the destination is the next segment's centre (within 0.5 m), the portal flag is false, and the bot is within 1.0 m of the portal centre — and it replaces the destination with a point 1.5 m beyond the portal plane along the portal normal (`pc + dir * 1.5f`). Case A (doorway hold) fired 66× for the 217→213 leg earlier in the flight, so `HoldPortalLine` **is** live in the deployed DLL. Case C (far-centre clamp) fired 1×.

For the 87→88 leg, **Case B fired 0 times** in 126 s (0 `portal-crossing 87->88` lines in 15,030 dest lines). The logged values appear to satisfy all four Case B conditions on the portal=False frames: dest (440.1, 54.9, 505.6) is 0.25 m from seg 88's centre (440.09, 54.9, 505.85) — within 0.5 m; portal=False; bot (440.2, 54.8, 504.0) is 0.18 m from the portal centre (440.09, 54.9, 504.1) — within 1.0 m; `TryGetSegmentCentre(88)` reads `ld.Segments[88].Center` and seg 88 is valid. The `dw` lookup correctly finds no doorway for 87→88 (the crossings table has 10 doorways; 87→88 is not one).

**But the deeper finding is that Case B could not break this cycle even if it fired.** Its push-through point is `pc + portalNormal * 1.5` = (440.09, 54.9, 504.1) + (0, 0, 1) × 1.5 = **(440.09, 54.9, 505.6)** — within **0.25 m of seg 88's centre** (440.09, 54.9, 505.85), which is already one of the two flip targets. Seg 88's centre sits only 1.75 m beyond the portal plane (z 504.1 → 505.85), so the 1.5 m push-through lands on top of it. Holding the destination at the push-through point would be indistinguishable from holding it at seg 88's centre — the cycle's other pole (the portal point, 0.14 m from the bot) would still be there, and the force would still flip. Case B was designed for legs where the next centre is far beyond the portal (e.g. 803→41); on this short leg it is geometrically vacuous.

### 6. No waypoint lane exists from the west portal at any height tried

A two-leg lane (west portal → waypoint → seg 88 centre) was swept over waypoint x ∈ {440.5, 441.0, 441.5, 442.0, 442.5}, z ∈ {501.5, 501.8, 502.0, 502.3} at y=54.9, and a 3D sweep over x ∈ {441, 442, 443}, y ∈ {53.0, 54.9, 56.5}, z ∈ {501.5, 502.5, 503.0}. **Zero clear lanes found.** Leg 1 (west portal → waypoint) is blocked in every case (clearance 0.000–0.263 m; blockers tri 154/25/43/44/69/150/151/153/19/24/28/46/155/156/67/11/26), while leg 2 (waypoint → seg 88 centre) is often clear (up to 1.65 m). The west-portal start point itself sits essentially on geometry — the portal centre (437.82, 54.82, 501.42) is at the wall plane flanked by ribs — so a straight leg out of it is not a valid lane primitive. **A simple "go east first" waypoint (the seg-8 chute pattern) does not work here.** The bot's actual entry path (which it found on its own, curving from the portal to (440.4, 54.5, 503.1)) is not a two-leg lane, and any fix that routes the bot must either use the bot's real entry trajectory or run a proper 3D path search — not assume a waypoint.

Note the bot **does** reach the clear lane on its own: the stall point (440.2, 54.8, 504.0) is in open space with a 1.124 m-clear run to seg 88's centre. The problem is not getting into the lane; it is moving north once there.

### Proven vs. Open

**Proven**
- The route 87→752 is valid (87 legs, BFS on the live `.sp` segment graph); no NONE cell and no routing failure is involved. The bot's goal was correct (752, TO_GOAL, GO_TO_KEY).
- The 87→88 portal is a 3.54 × 7.04 m opening, and the direct line stall point → seg 88 centre has 1.124 m clearance — the portal itself is open.
- The bot's natural diagonal approach (west portal → seg 88 centre) is blocked by the west-wall ribs (0.009 m clearance, tri 187). The bot's actual trajectory clips tris 185/187 at 0.533 m / 0.555 m, under the 0.6 m radius — a real collision, and the bounce (velocity flip (−2.6, 1.9, 5.3) → (1.4, 1.6, −2.4) at (439.7, 54.8, 503.7)) is its signature.
- The bot entered seg 87 at 18.08 m/s moving east (logline 14090), needing a ~90° turn to go north in a 9.19 m-wide room — the overshoot/drift into the ribs follows from the entry speed and direction.
- After the bounce the bot sat at (440.2, 54.8, 504.0) with velocity < 0.5 m/s in 99.2% of samples for 126 s, `stay=0` — a force/damping stall in open space, not a collision stall.
- The destination flipped portal ↔ centre exactly 50/50 (7,515 / 7,515 lines) — the E2D820BC limit cycle — and the resync pulled the index back to 33 (473×) / 0 (160×).
- HoldPortalLine Case B never fired for 87→88 (0 lines), and its push-through point (440.09, 54.9, 505.6) coincides with seg 88's centre (within 0.25 m), so Case B's mechanism cannot break this cycle.
- Aiming at seg 89's centre from the stall point is blocked (0.007 m, tri 51) — the "aim further through" escape is not available.
- No two-leg waypoint lane exists from the west portal to seg 88's centre at any height tried (0 clear lanes in a 20-point 2D sweep + 27-point 3D sweep); leg 1 is always blocked.
- Control: the same sweep method gives 4.04 m clearance on the clean room-27 transit the bot flew, so the method discriminates.

**Open**
- Why Case B never fired despite the logged values appearing to satisfy its four conditions. Candidates: `GetPortalCentre(87, 88)` returning false (portal-index mismatch between the two segments' `Portals` arrays, or a `SideVertexOrder` failure) — this would early-return before Case B; or an ordering subtlety in what `dest` HoldPortalLine sees vs. what `LogDestination` records. **Not resolved from the log alone; the fix job must instrument it** (log the `GetPortalCentre` result and each Case B condition for the 87→88 leg) rather than assume.
- The exact bounce face/edge. The delta-v impulse direction (≈ (0.46, −0.03, −0.89), east-south) does not match the computed normal of tri 185 ((0.881, 0.146, 0.449), east-north-up). The bounce may be off a rib edge, a different tri (154/25/43), or a compound contact. The collision itself (trajectory within 0.533 m of tris 185/187) is proven; which face delivered the impulse is not.
- Whether the `AddForce` is actually applied during the stall, or whether an arrival/stop condition suppresses it when the destination is 0.14 m away (the portal point). The 50/50 flip + the comment's "constant-magnitude AddForce never builds velocity" account for the stillness, but the decompile's `DoPathfindMovement` (L91810) was not re-read in this diagnostic to confirm there is no arrival gate. The fix job's sim should confirm the force is applied on both flip poles.
- Whether the 18.08 m/s entry speed is normal GuideBot behaviour in the tube or an overspeed (e.g. the bot accelerating unchecked down the long room-27 tube toward a far destination). If it is normal, the turn into room 26 will always be hot; if it is an overspeed, capping approach speed on the 91→87 leg is part of the fix. The log shows the speed; it does not say whether the speed is intended.

---

## Root cause (one paragraph)

The GuideBot stalls at seg 87 because of two linked causes. **Trigger (physical):** it enters room 26 through the west portal at 18 m/s moving east, needs a ~90° turn to go north through the 87→88 portal in a 9.19 m-wide room, overshoots, and drifts west into room 26's protruding west-wall ribs (`p-she ribbed1`, tris 185/187, tips at x≈439.72) — its natural diagonal approach to the portal has 0.009 m clearance, its actual trajectory passes 0.533 m from the ribs (under its 0.6 m radius), and it bounces. **Trap (steering):** after the bounce it sits at (440.2, 54.8, 504.0) in open space, 0.2 m from a wide-open portal with a 1.124 m-clear run to seg 88's centre, but the stock destination flips portal-centre ↔ segment-centre exactly 50/50 every frame, the constant-magnitude AddForce cancels, and velocity stays ~0 for 126 s. The existing cycle-break (`HoldPortalLine` Case B) never fires for this leg, and — decisively — could not help if it did, because seg 88's centre sits only 1.75 m beyond the portal plane, so Case B's 1.5 m push-through point lands on top of the segment centre that is already one of the flip targets. A simple "go east first" waypoint does not work either: no two-leg lane exists from the west portal (0 clear lanes in 47 swept waypoints), and aiming past seg 88 at seg 89's centre is blocked (0.007 m).

---

## Scoped fix proposal (for the later sequential DLL job — not this diagnostic)

**What it changes (GuidebotSteering.cs only; no `.sp`, no converter, no poc):**

1. **Instrument first (log-only, same build).** Before changing behaviour, log for the 87→88 leg (and only it, to keep the log readable): the `GetPortalCentre(87, 88)` result, each Case B condition (`haveToCentre`, `Distance(dest, toCentre)`, `!GetTargetIsPortal`, `Distance(botPos, pc)`), and the `FindRoutePosition` result. This settles the open "why Case B never fired" question in one flight and prevents fixing the wrong thing. If `GetPortalCentre` is failing, fix that (portal-index matching) — it would also harden every other short leg.
2. **Break the cycle with a held destination that is actually distinct from both flip poles.** Because the push-through point coincides with seg 88's centre here, Case B's 1.5 m push is vacuous on this leg. The fix should hold a single destination that the bot can build velocity toward and that carries it through the portal: either (a) extend the push-through distance on short legs so the held point is clearly beyond the next centre (e.g. portal centre + normal × 3.0 m, landing inside seg 89 — but note the stall → seg 89 line is blocked at 0.007 m by tri 51, so the held point must be chosen by a clearance check, not a fixed distance; a point 3.0 m beyond the portal at the portal's x (440.09, 54.9, 507.1) needs its own sweep), or (b) hold the destination at seg 88's centre **and suppress the portal-point re-aim** while the bot is within 1.0 m of the portal (i.e. stop the flip at its source rather than overriding its result — the flip is the stock `DoPathFollowPreDefined` branch 6 re-aim, and holding one pole only works if the other pole is not re-asserted the next frame). Option (b) is the smaller change and directly addresses the observed mechanism; option (a) is the fallback if (b) alone does not carry the bot through. The fix job's sim (live-collision world, same harness as the seg-1389 fix) decides between them before any DLL is built.
3. **Cool the entry (only if the sim shows it is needed).** If the sim reproduces the rib clip at the flown 18 m/s entry speed, add an approach-speed cap or a staged turn on the 91→87 leg (the seg-8 chute pattern: a waypoint that bleeds eastward speed before the turn, not a two-leg lane out of the west portal — the sweep proves a two-leg lane does not exist). Do not add this blindly; the cycle-break (item 2) may be sufficient once the bot is in the lane, since the bot already reaches the clear lane on its own.
4. **Do not change:** the route, the segment graph, the portal geometry, the `.sp`, the crossings table, or the resync. Do not add 87→88 as a doorway (it is not one; Case A does not apply). Do not widen the room or move the ribs (Jason's standing rule: steer the bot, do not change the shape of the level).

**Done criteria (staged DLL, before any deploy):**
- MSBuild 0 errors, only the 2 known warnings (CS0162, CS0414).
- Sim (live-collision world, same harness as the seg-1389 fix): baseline reproduces the seg-87 stall exactly (bot at (440.2, 54.8, 504.0), |v| ~0, 126 s-equivalent); fix clears seg 87→88→89 and reaches seg 828 (the next route waypoint) without a rib contact; the 50/50 destination flip is gone on the 87→88 leg (destination held at a single point until the segment changes); `GetPortalCentre` / Case B instrumentation logged and explained.
- Regression sim: the seg-8 chute, the 1389 descent, the 217→213 doorway hold, and the matcen/DataClaw/trapdoor behaviours are unchanged (no new HoldPortalLine cases on other legs; no change to the crossings table).
- Verifier: a new or extended steering verifier covering the 87→88 leg (entry speed, rib clearance, flip count, segment advance) passes, plus the existing steering checks.

**Flight check (Jason, after deploy):**
- Release the GuideBot at spawn and follow it to the key room (room 86). Watch the north mouth of the ribbed tube (room 26, the small room at the top of the tube): the bot should come through the west portal, turn north, and pass through the 87→88 portal without stopping — no 2-minute hover at (440.2, 54.9, 504.0).
- Regression: the bot still clears the seg-8 chute and descends to the tower complex (the 268/269 stall there is a separate known job, not a regression); matcen shimmer, pillar, datapani, and the DataClaw consoles are unchanged.
- Bob pulls the log and confirms: the bot's segment advances 87 → 88 → 89 → 828, the 87→88 leg shows a single held destination (no 50/50 flip), and the Case B / GetPortalCentre instrumentation line explains the earlier non-firing.

---

## Action Split Footer

- **You:** Nothing to do until the fix is built and deployed — no flight yet, no decision needed. When the fix lands, fly the GuideBot to the key room and watch the north mouth of the ribbed tube (room 26); the list above is the what-to-look-for. (The 268/269 tower stall is a separate known job — do not treat it as a regression of this fix.)
- **Coding agent:** Sequential DLL job, after the room-79 poke fix lands (one GameMod job at a time). Single copy-paste prompt to follow; scope is `GameMod/GuidebotSteering.cs` only, on top of OLMod combined-probe HEAD `b2d22db`. P0: instrument `GetPortalCentre` + the four Case B conditions for the 87→88 leg and explain why Case B never fired (log-only, in the same build). P1: break the 50/50 destination flip on the 87→88 leg — hold a single destination distinct from both flip poles (suppress the portal-point re-aim while within 1.0 m of the portal, and/or extend the push-through past seg 88's centre with a clearance-checked target; the sim decides). P2 (only if the sim shows it is needed): cool the 18 m/s eastward entry on the 91→87 leg with a staged turn (seg-8 chute pattern — do NOT use a two-leg "go east first" waypoint; the sweep proves none exists). Done criteria: staged DLL (MSBuild 0 errors, only CS0162/CS0414), sim reproduces the stall at baseline and clears 87→88→89→828 with the fix, no 50/50 flip on the leg, regressions (seg-8 chute, 1389 descent, 217→213 hold, matcen/DataClaw/trapdoor) unchanged, steering verifier extended and passing. **Do not touch:** the route/segment graph, the `.sp`, the converter, the poc, the crossings table, or room geometry; do not add 87→88 as a doorway; do not push to the OLMod repo (DLL work stays local on DarkCort).
- **Muse:** I will verify the staged DLL on disk (hash, verifier log, sim output, and the instrumentation explanation for the Case B non-firing) before it is deployed, deploy it DLL-only to `olmod-0.5.14` at both game locations with a backup, and hand Jason the flight list above. I will pull the game log myself after his flight and confirm the segment advance 87 → 88 → 89 → 828 and the absence of the 50/50 flip.
