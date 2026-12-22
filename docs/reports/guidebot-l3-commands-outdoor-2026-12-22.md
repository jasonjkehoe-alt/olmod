# GuideBot L3: F4 commands don't act + terrain wedge — Dec 22 2026

State: **STAGED on branch `dec22-guidebot-l3-commands-outdoor`
(worktree `D:\gb-l3-olmod-wt`, base `3a7668c`, merged forward onto
olmod-d3/main `c98782e` incl. parallel GuideBot wheel/reskin/
explosion slices; wheel sectors 8/9/10 dispatch Command(2/3/8)
so they inherit the wired return/escort/chatter), NOT deployed,
NOT merged, NOT flight-proven.** Converter unchanged
(origin/main `23b659b0`).

## Flight / Bug Diagnosis Header

- **Log verified:** olmod 0.5.14, game 1.1.1886.0, Unity
  2017.4.10f1 (output_log.txt header, Dec 22 session, 28.1 MB,
  last write 09:18 CT). Live GameMod.dll at flight time is now
  overwritten by parallel work (hash at audit 09:29:
  `53fe6470...`); staged DLL from this branch:
  `ce2f3b6f44ba13709b74e931be5ca12d4dd714457f7b3890888b50362f3ec88a`
  (merged tree; pre-merge build was `f8c4f650...`).
- **Trigger anchor:** L28577 `[GuidebotGoalRouter] NO_ROUTE to
  goal 6 (Disable Access Forcefield) targetSeg=2622` after
  forcefield BFS `3103 -> 2622` found no path (L28572-75);
  later L423960-65 forcefield BFS `4804 -> 3552` (key) ACTIVE
  appliedCount=714/715, dest terrain centres (136,32,216) ->
  (136,40,216), bot (137.7,32.2,216.7) wedged on portal
  4805->4806 (L425781-85), stuck-return to player, then wander
  guard. Wander guard total **882 hits** (segs 4803/4804);
  GuidebotAutopilot **never engaged** (1 log line, terrain-seg
  census only); F4 menu opened 24x, one command logged
  (L411897 command 9 not wired), no return/escort/find logs.
- **Control check:** L1 hand legs exact 4
  (seg8_chute/seg87_chute/tower_maze/descent), leg pairs
  neighbour-contiguous, goal0 seg889 -> key seg752 indoor BFS
  terrain-blocked 112 segs / 0 terrain, canonical_txt
  spawn->key gate preserved. L3 sim below.
- **Proven vs. Open:**
  - Proven on disk: root causes (below), build, verifier 39/0,
    bad control 17 FAIL on base `3a7668c`.
  - Open: everything in flight. Autopilot funnel flight,
    find-* targets, return/escort feel, L1 spawn->key with
    terrain-blocked BFS. Relaunch + flight is the verdict.

## Root causes (all universal, no level/seg hardcoding in code)

1. **Menu claims vs wired:** 4-7 and 9 were "(not wired)"
   entries; 2/3 set only `m_guidebot_goal`, which stock
   GuidebotSetGoal overwrites — submode is what acts; 8 was a
   flag with no consumer. Only 1 acted, and it routed into
   the wedge below.
2. **Terrain-cube BFS:** GuideBot BFS blocked forcefields only.
   From tracked terrain seg 4804 to key seg 3552 it routed
   122 segs / 9 terrain cubes, first steps 4804->4805->4806
   straight up through the ceiling (independent BFS sim on the
   L3 intermediate; forcefield seg 4464 blocked). Activate
   validation used that same BFS, so it reported ACTIVE.
3. **Overlap cube, no autopilot:** bot pos (137.7,32.2,216.7)
   is inside indoor seg 3108 AND terrain cube 4805. Tracked
   seg was terrain, but not a *proven outdoor* cube (overlap),
   so Outdoor Autopilot never engaged; indoor legs/BFS never
   owned it either. Wander guard fail-open = stays put (882x).
4. **No outdoor->indoor staging in Activate:** staging only
   handled indoor->outdoor; outdoor bot + indoor target got a
   raw CreatePathToSegment from the terrain cube.
5. **Replan spam:** 716 ACTIVE replans for one goal (stock
   FindNextGuidebotObjective + F4), each rebuilding path and
   resetting phase/index.
6. **Why gates passed:** legs verifier/smoke counted legs
   (L3 320), goals positioned (11/11), handoffs (17) — never
   simulated a bot moving spawn->objective, never dispatched
   an F4 command, never asserted autopilot engagement or that
   a BFS path contains 0 terrain cubes. Counts are not motion.

## Fix

- **Anchor segment** (`GuidebotSteering.ResolveAnchorSegment/
  ReanchorBotSegment`): smallest non-terrain segment whose
  AABB contains the bot and whose polyhedron the stock lookup
  confirms with that segment as hint (protects L1 indoor
  16x8x16 cubes). Re-anchored in router tick, CreatePath
  prefix, wander guard, autopilot gate.
- **BFS tiers:** GuideBot BFS Pass 1 blocks forcefields +
  terrain cubes (endpoints exempt); Pass 2 allows forcefields
  (lead to the mouth) but **still blocks terrain**. No terrain
  path is ever returned.
- **PlanRoute tiers** (`GuidebotGoalRouter.PlanRoute`):
  Indoor (anchor indoor-reaches target) / StagingExit (route
  to exit handoff mouth connector, flip to outdoor leg at the
  mouth) / OutdoorEntry (autopilot funnel, commit must
  indoor-reach target, forcefield-marginal tier included) /
  OutdoorPoint. Honest NO_ROUTE + HUD otherwise.
- **Autopilot gate:** any terrain cube (not only proven
  outdoor) or router outdoor leg engages, unless an indoor
  anchor indoor-reaches the goal (then indoor legs own it).
  Funnel select gained the forcefield-marginal tier; Mode 3
  goal is the router's final target, not a staging commit.
- **Commands 1-8 all act:** 1 objective (router; L1 canonical
  preserved), 2 return (router Player target tracking ship,
  stock GO_TO_PLAYER fallback), 3 escort (submode
  WANDER_NEAR_PLAYER), 4 shield / 5 energy / 6 powerup
  (nearest live item -> router Command target), 7 robot/thief
  (thief preferred), 8 chatter (consumer: router phase HUD).
  Shift+1-8 quick commands. Every command HUDs, including
  none-found/unreachable. Exit/repair/rename/use-item/marker
  removed from the menu (no honest implementation in
  converted levels) instead of pressable dead entries.
- **Same-target re-activation is a no-op** (timer refresh
  only), killing the replan/index-reset spam.
- Wander guard re-anchors and wanders indoors; true-outdoor
  guard kept, log throttled (was 882 lines).

## Verifier

`tools/verify_guidebot_l3_commands_outdoor.py` — independent
BFS reimplemented from converter intermediates + live sidecars
+ source audit. **39 checks, 0 FAIL.** Bad control
`--base-ref 3a7668c`: **17 FAIL** (commands, PlanRoute, anchor,
BFS terrain, autopilot gate, chatter, quick commands).
Sim highlights: old 4804->key 122/9-terrain flagged bad;
anchor 3108->Datlink 3148 = 13/0, 3108->key 3552 = 92/0,
staging 3108->mouth 5179 = 34/0, funnel commit 2617 ->
Datlink 44/0 and key 111/0, commit 2618 indoor-dead
rejected; L1 control above.
Build: MSBuild Release Rebuild exit 0 on merged tree, DLL
`ce2f3b6f...` (3,468,288 B), verifier re-run 39/0.

## Files

- `GameMod/GuideBotCommands.cs` — menu/commands wired.
- `GameMod/GuidebotGoalRouter.cs` — PlanRoute, ActivateTarget,
  target kinds, staging transition, chatter consumer.
- `GameMod/GuidebotSteering.cs` — anchor, BFS tiers,
  autopilot gate/funnel marginal, wander re-anchor.
- `tools/verify_guidebot_l3_commands_outdoor.py`
- `docs/reports/guidebot-l3-commands-outdoor-2026-12-22.md`

## Deploy (not done — parent/Jason call)

Merge branch onto current olmod-d3 main (recheck HEAD, preserve
newer), rebuild, smoke L1/L2/L3, sky gate, snapshot, deploy
DLL only (no sidecar/level change). Flight brief: relaunch;
L3 spawn area deploy GuideBot, F4-1 (should lead via Datlink
complex, not up through terrain), F4-4/5/6/7 find targets,
F4-2 return, F4-3 escort, Shift+1 quick; L1 spawn->key
control flight (hand legs, F6 A/B untouched).

## Action Split

- **You:** merge/deploy call + flight (L3 commands, L1 control).
- **Coding agent:** this branch; no deploy/merge done.
- **Muse:** after deploy, verify log loaded DLL hash, check
  `[GuidebotGoalRouter] ACTIVE ... mode=` tiers, autopilot
  ENGAGED on outdoor legs, wander-guard count near zero,
  command HUD/log lines for 1-8.
