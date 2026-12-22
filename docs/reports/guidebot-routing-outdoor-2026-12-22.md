# GuideBot routing stuck/oscillating outdoors/overlap — Dec 22 2026

State: **STAGED on branch `dec22-guidebot-routing-2026-12-22`
(worktree `C:\dec22-gbrouting-olmod-wt`, base live `b3f5c06`),
NOT deployed, NOT merged, NOT flight-proven.** Parent merges/
deploys. Converter/sidecar unchanged.

## Flight / Bug Diagnosis Header

- **Log verified:** archived
  `D:\OverloadLogArchive\logs\output_log_20261222_130231_96200c76.txt`
  (20,158 lines, Unity 2017.4.10f1 header), L3 campaign flight
  Dec 22 ~12:36 CT. Sidecar legs=327. Router ACTIVE Indoor
  botAnchor=2526 targetSeg=3552 (Security Key) at L16167.
- **Trigger anchor:** L16167 ACTIVE; dest oscillation from
  L16198 (dest (135.3,65.8,198.4) vs (135.2,24.6,198.5)/
  (136.4,24.9,198.5), resync pull-back 4->2 hundreds of times,
  bot ~(130,30-33,196-202), never past seg 2530/2525).
  Outdoor: re-anchor 5234->2219 hundreds of times, sidecar-leg
  r31 dest (235.2,69.2,260.3), BFS 5234->2223 no path both
  passes L18423. Reload: BFS 8145->8702/8808/8708 no path.
- **Control check:** L1 hand legs exact 4, Y-clamp no-op at
  waypoint positions (23 sampled, 0 changed), L1 seg889->key
  seg752 indoor BFS 112 segs/0 terrain; existing verifiers
  l3_commands_outdoor 39/0, reskin_wheel FAILS: 0.
- **Proven vs. Open:**
  - Proven on disk: root causes below (geometry + sidecar +
    log + independent sim), build, verifier 21/0, bad control
    5 FAIL on `b3f5c06`.
  - Open: everything in flight. Whether centre-height leg aim
    crosses the 2530->4365 frame cleanly, BFS anchoring under
    stock CreatePath, L1 chute/descent with frame-final leg
    re-assert. Relaunch + flight is the verdict.

## Root causes (universal, no level/seg hardcodes in code)

1. **Unreachable sidecar waypoint Y.** Derived legs carry D3
   node waypoints far outside the traversing segments' volume:
   r53_n0_n1_rev 2530->4365 waypoint y=65.8, segments span
   y 16.1-33.7 (4365 is a thin slab x134.9-135.4); bot pressed
   the ceiling at y~33.6. Same shape r31_n0_n1_fwd 2219->4290
   (wp y=69.2, segs y 45.2-55.4) and r52/r50. 581/845 L3
   waypoints lie outside all their leg segments' AABBs.
   Converter-side waypoint Y is suspect (earmark below); the
   DLL must not aim at a dest the leg volume cannot contain.
2. **Arbitration gap.** Monotonic legs (210/327 on L3) have
   `reassert=false`, so only non-monotonic legs were frame-final.
   The DoPathFollow postfix ran HoldPortalLine after the prefix
   leg aim; its far-centre clamp staged a competing low aim
   (136.4,24.9,198.5) against the leg aim (135.3,65.8,198.4).
   Dest/velocity flipped sign repeatedly; resync pull-back
   4->2 kept resetting the index the stock advance earned.
3. **BFS start not anchored.** Stock CreatePathToSegment starts
   BFS at the position segment, which in overlap areas is a
   terrain cube (5234 over indoor 2219; 4796 over 2520).
   ReanchorBotSegment only fixes m_current_segment, which stock
   recomputes from position every frame (365 re-anchor log
   lines). A terrain-cube start can never exit: its portal
   neighbours are terrain cubes, all blocked, so 5234->2223
   and 4796->3552 found no path in both passes — while the
   anchored indoor BFS exists (2219->2223 = 6 segs/0 terrain;
   2526->3552 = 97 segs via 2528/2530/4365). The autopilot
   gate had deferred to indoor routing because the anchor
   reaches the goal, so nobody owned the bot: destination
   unreachable with no escalation.
4. **Reload both-terrain endpoints** (8145->8702): bot and
   player segments both terrain cubes; BFS honestly fails.
   With endpoint anchoring, an indoor segment containing the
   player/bot is used when one exists; true-outdoor endpoints
   stay unanchored and the Autopilot owns outdoor travel.

## Fix (`GameMod/GuidebotSteering.cs` only)

- **Leg dest Y rule** (`ClampSidecarLegDestinationY`): when the
  bot is inside the traversing leg's Y range but the selected
  dest Y is >1 m outside it, aim dest Y at the leg volume's
  centre height (stock centre-following height; not the ceiling
  corner), XZ preserved. Bot also outside the range (shaft/
  descent legs) or dest only slightly outside (deliberate exit
  aims): untouched. L1 hand legs unaffected (sim-verified).
- **One owner per leg:** every matched sidecar leg is
  frame-final re-asserted in the postfix, not only
  reassert=true legs. NoProgressRecovery still runs after.
- **BFS endpoint anchoring:** FindShortestPath prefix anchors
  a terrain-cube start to the indoor segment containing the
  bot, and a terrain-cube end to the indoor segment containing
  the player, when one exists; Pass 2 re-runs from the same
  anchored endpoints. True-outdoor endpoints unchanged.
- **Re-anchor log throttled** (5 s, LevelSessionCore.ShouldLog).

Preserved: L1 hand legs/F6, commands/wheel/reskin (verifiers
above), PlanRoute/anchor/autopilot tiers from af4616b.

## Verifier

`tools/verify_guidebot_routing_outdoor.py` — independent
destination-selection/BFS/motion sim from converter
intermediate + deployed sidecar + logged positions (not the
fix's sampling): r53 dest unreachable +32.1 m, clamped to
y=24.9, alternating-dest Y-force flips 19 vs 0, single-owner
sim enters 4365; r31 clamped y 69.2->50.3; BFS 5234->2223 and
4796->3552 no-path bad controls, anchored 2219->2223 and
2526->key 0-terrain; 8145->8702 both-terrain honest no-path;
L1 control above. **21 checks, 0 FAIL.** Bad control
`--base-ref b3f5c06`: **5 FAIL** (all source checks).
Existing: verify_guidebot_l3_commands_outdoor 39/0,
verify_guidebot_reskin_wheel FAILS: 0.
Build: MSBuild Release Rebuild exit 0, fresh DLL
`C:\dec22-gbrouting-olmod-wt\GameMod\bin\Release\GameMod.dll`
3,491,840 B, SHA256
`e401f34724827296999783b19ab1b367d89386153424d11afa07ef4efed819a1`,
strings check for new log lines present.

## Earmarks

- Converter derived-leg waypoint Y (581/845 L3 waypoints
  outside leg AABBs) is the upstream suspect; DLL rule is a
  guard, not proof the data is right. XZ outside-volume aims
  are deliberately not clamped (L1 chute exit aims).
- Frame-final re-assert now also covers L1 monotonic chutes/
  descent; flight must confirm spawn->key feel unchanged.
- Both-terrain BFS (true outdoor bot+player) still no-path by
  design; autopilot/stuck-return own it — watch reload case.

## Deploy (not done — parent/Jason call)

Merge branch onto current live (recheck HEAD, preserve newer),
rebuild, smoke L1/L2/L3, sky gate, snapshot, deploy DLL only.
Flight brief: relaunch; L3 Find Objective from spawn area
(bot should cross 2530->4365 at centre height, no ceiling
press, dest log single-owner, `sidecar-leg dest Y clamped`
and `BFS start anchored` lines throttled); outdoors/overlap
return-to-player; L1 spawn->key control (hand legs, F6 A/B).

## Action Split

- **You:** merge/deploy call + flight (L3 objective, L1 control).
- **Coding agent:** this branch; no deploy/merge done.
- **Muse:** after deploy, verify loaded DLL hash in log,
  check dest alternation gone, resync pull-back count down,
  BFS anchored lines, re-anchor log throttled.
