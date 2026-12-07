# GuideBot Chain-Direction Fix — Dec 7, 2026

**Status: BUILT + VERIFIED. NOT DEPLOYED.** New DLL staged at
`GameMod/bin/Release/GameMod.dll`, SHA-256
`96accfa4b0eb9f056b0022618aec49e8c56663a934ed1eef7bb2c8706f022d74`,
2,115,584 B, committed on OLMod branch `live` (on top of
`a3eb3b0`), local only, never pushed. (The commit hash is in the
job's handoff, not in this file — the file names its own commit,
and amending would change the hash.) Live DLL is still `869c396b…`
(steering fix, `a3eb3b0`).

## Flight / Bug Diagnosis Header

- **Log verified:** `output_log-2026-12-07-guidebot-flight6.txt`
  (29,997 lines, 3,015,341 B, last write Dec 7 14:03:07 CT);
  live DLL `869c396b51852a672cf3b5da666daed227b1f643e9071a4c4ce7a2b87318ff56`
  (2,115,584 B, steering fix, commit `a3eb3b0`); live .sp
  `aac15204e3343711bb73697b7b67589037cdad35c70fd52032c676be23570287`.
  0 NREs in the flight.
- **Trigger anchor:** `[GuidebotBnodes] stall request: engaging chain
  from inside terrain seg 1252 at (536.0, 66.9, 531.8)` (line 18233) →
  `[GuidebotBnodes] chain room13_to_exit selected (playerInside=True,
  havePlayer=True) route 10 wps (join 103:15 -> 103:6 via 1 hops, 6 pts
  -> 10 wps (4 subdivided)) goalSeg=1708` (line 18236); bot submode
  flipped GO_TO_KEY → GO_TO_EXIT at t=55.5s (POS LOG: goal=1708,
  submode=GO_TO_EXIT, special_goal=752); second stall at
  (666.7, 66.9, 451.4) in seg 1613, waypoint 7/10 at
  (666.7, 71.5, 451.4), 4.55 m away, grace resetting tick 0/70
  (lines 29936–29956).
- **Control check:** the pre-fix rule, run on the flight-6 inputs
  (bot (536.0, 66.9, 531.8), submode GO_TO_KEY, player inside),
  returns `room13_to_exit` — reproduces the bug. The post-fix rule
  returns `exit_to_room13` — into the level, toward door #9. The
  reverse control (GO_TO_EXIT, player outside) returns
  `room13_to_exit` — to the exit. The corrected chain route flies
  REACHED [103,0] in 13.0 s against the live .sp collision world.
- **Proven vs. Open:**
  - Proven: the direction bug (goal-blind selection), the fix
    (submode-based direction + latch), the 1613 stall mechanism
    (slab-piercing leg, a consequence of the wrong direction), the
    corrected route is flyable (REACHED [103,0]).
  - Open: flight proof (the chain must take the bot INTO the level
    in a real flight — see the flight list below); the GO_TO_EXIT
    traversal of the slab-piercing leg [103,5]→[103,22] from the
    west/below is still a latent hazard (a follow-up, not this job);
    the leftover-submode edge case (see "Known edge case").

## Diagnosis: why the selection picked the exit-bound chain

`SelectBNodeChain` (GameMod/GuidebotSteering.cs, pre-fix lines
4154–4191) took **no goal/submode input** — its signature was
`(graph, botPos, playerPos, havePlayer, playerInside)`. It decided
the direction ENTIRELY from the player's position:

- Branch 1 (`!havePlayer || playerInside`): return a `*_to_exit`
  chain (room46_to_exit or room13_to_exit, whichever is nearest
  the bot).
- Branch 2 (player outside): return an `exit_to_room*` chain (the
  one whose far end is nearest the player).

In flight 6 the bot's submode was **GO_TO_KEY** (goal 752, the key,
inside the level) and the player was inside near door #9
(playerInside=True), so branch 1 fired and returned
`room13_to_exit` (nearer the bot than room46_to_exit: 34.9 m vs
97.2 m). The chain engagement then OVERWROTE the bot's goal and
submode (lines ~3818–3835: `wantSub = s_bnodeReturning ?
GO_TO_EXIT : GO_TO_SURFACE`, then `Robot.AI_guidebot_submode =
wantSub` and `Robot.m_guidebot_goal_segment = s_bnodeGoalSeg`),
flipping the bot to GO_TO_EXIT / goal 1708. The bot followed the
chain EAST (1317→1376→1370→1365→1295→1290→1355→1418→1471→1510→
1544→1613) toward the forcefield exit — exactly what Jason
reported ("went right up to the force field exit... should just dip
down into the level").

The POS LOG proves the overwrite: at t=55.5s the bot shows
goal=1708, submode=GO_TO_EXIT, **special_goal=752**. The chain
overwrites `m_guidebot_goal_segment` and `AI_guidebot_submode`
but NOT `m_guidebot_special_goal_segment` — the key (752) was
still the bot's true objective. Only ONE chain selection line
appears in the whole flight-6 log (line 18236).

A 3D-distance rule ("closest chain end to the goal") does NOT
work as the direction signal: the key (736.7, 37.0, 420.5) is
75.4 m from the exit end but 247.9 m from the room-13 end, so it
would pick the exit end — the wrong direction. The submode is the
only signal that carries the objective. (Measured from the sidecar,
not from the fix.)

## The 1613 waypoint climb (investigation)

The second stall (666.7, 66.9, 451.4) in seg 1613, waypoint 7/10
at (666.7, 71.5, 451.4), is a **consequence of the wrong
direction**, not a separate bug.

- Waypoint (666.7, 71.5, 451.4) is node **[103,22]**, shared by
  both room-13 chains.
- The bot at (666.7, 66.9, 451.4) is pinned under the chunk-11
  slab (Y 67.5–68.0; bot pins at Y=66.9 = 67.5 − 0.6 radius)
  directly below the waypoint, 4.6 m below it (bot→waypoint
  distance 4.60 m, matching the log's 4.55 m).
- The leg **[103,5] (553.7, 52.9, 464.2) → [103,22] (666.7, 71.5,
  451.4) PIERCES the slab**: the straight line crosses Y 67.5 at
  (642.7, 67.5, 454.1), inside the slab's X[365,675] Z[368,669]
  box. A bot following that leg from the west/below gets pinned
  at Y 66.9 and cannot climb to [103,22] (Y 71.5).
- On the correct chain (`exit_to_room13`) the bot goes from the
  join [103,6] SOUTH to [103,0]/[13,1] (door #9) and never
  approaches [103,22] from the west/below. The post-fix route's
  node keys are [(103,15), (103,6), (103,0), (13,1)] — no [103,22].
- Flight 3's `room13_to_exit` completion is consistent: the bot
  joined near the exit and skipped the [103,5]→[103,22] leg via
  the IsPassed advance loop, so it never had to fly it.
- The slab-piercing leg is a **latent geometry issue in the
  sidecar chain data** (do NOT modify the sidecar per the job
  spec). The direction fix avoids it for the GO_TO_KEY case.
  The GO_TO_EXIT traversal of the same leg from the west/below
  could still hit it — a follow-up, not this job.
- Grace flicker confirmed at both 1252 and 1613: `re-entry: bot
  inside seg... grace holds (wp N/10, entryDot=-1.00) -- holding
  for 70 ticks` then `re-entry grace reset: bot outside again
  (was seg..., 1 ticks)` — tick stays 0/70; the bot flickers
  in/out of the segment. At 1252 the bot still moved (vel
  0.2→0.9); at 1613 vel stayed 0.00 (pinned under the slab).

## Fix (GameMod/GuidebotSteering.cs, general)

Two edits, 100 net lines added (5104 → 5204 lines). No hardcoded
segments, coordinates, or chain names beyond the sidecar's chain
names (the same strings the pre-existing code used). The diff is
confined to exactly two regions (lines 3635 and 4138–4184); every
other line is byte-identical to `a3eb3b0`.

### 1. Direction from the submode (new helper `ChainDirectionToExit`)

`SelectBNodeChain` now takes the bot's submode as a parameter.
The direction (which end of the chain pair) is decided by the
submode — the bot's objective:

| Submode | Direction |
|---|---|
| GO_TO_EXIT / GO_TO_SURFACE | Toward the exit (`*_to_exit`) — the exit/surface IS the goal |
| GO_TO_KEY (and every other indoor objective: security door, reactor/boss, robot, armor, energy/ammo, powerup, cryotube, energy center, alien ship, go-away, none/start/napping) | Toward a room/re-entry point (`exit_to_room*`) — the goal is inside the level |
| GO_TO_PLAYER / WANDER_NEAR_PLAYER | Follow the player (inside → into the level; outside → to the exit). No player to judge by → to the exit (fail-open, the pre-fix behaviour for `!havePlayer`). |

The room choice (13 vs 46) is unchanged: nearest chain to the
bot when there is no player or the player is inside; when the
player is outside and the direction is into the level, the
outbound chain whose FAR end (room node) is nearest (3D) to the
player. When the direction is to the exit and the player is
outside, both chains end at the same exit, so the far end cannot
discriminate the room — fall back to the chain nearest the bot.
Tie defaults to room 46 (nearer, ground-level).

### 2. Latch (call site)

The chain engagement OVERWRITES the submode (GO_TO_SURFACE
outbound / GO_TO_EXIT on the return). If `SelectBNodeChain` were
re-called every tick, it would read the overwritten submode and
flip an outbound chain back to the exit (GO_TO_SURFACE maps to
wantExit). The call site now selects only at fresh engagement
(no chain active); while a chain is active the latched chain
stands:

```csharp
string want = (inGrace || s_bnodeChain != null) ? s_bnodeChain
    : SelectBNodeChain(graph, botPos, playerPos, havePlayer,
                       playerInside, Robot.AI_guidebot_submode);
```

When the chain clears (re-entry handoff, level change) the next
engagement re-selects with the bot's then-current (true) submode.
The pre-existing comment ("the active chain only changes when the
desired chain changes") is now exact: the active chain NEVER
changes mid-leg; it only changes at engagement.

### Known edge case (documented, not blocking)

After a chain releases, stock re-derives the submode from the
bot's objective on the next tick, so the leftover GO_TO_SURFACE
(chain-set) window is < 1 tick. If a stall request fired in that
window, the direction could be wrong for one chain — but the
chain completes, stock re-paths, and the next stall request picks
the right chain. Self-correcting; no action needed.

## Verifier

New: `tools/verify_guidebot_chain_direction.py`. Sections 1–4
run on DarkCort; section 5 (sim) runs on the VM.

- **Section 1 build: PASS.** MSBuild Restore + Rebuild, 0 errors,
  2 known warnings (CS0162, CS0414). Built DLL 2,115,584 B,
  SHA-256 `96accfa4b0eb9f056b0022618aec49e8c56663a934ed1eef7bb2c8706f022d74`.
- **Section 2 source: PASS.** 22 markers, 0 failures. New markers
  (ChainDirectionToExit + cases, latch, wantExit branches) present;
  1252 steering / Case E / re-entry grace markers still present;
  old 5-arg call site gone; no flight-6/1252/1613 values hardcoded
  in code.
- **Section 3 DLL strings: PASS.** 3/3 (`ChainDirectionToExit`
  method name + 1252 steering strings).
- **Section 4 git scope: PASS.** Diff vs `8cebc6f` confined to
  the steering .cs, the two GuideBot verifiers, the two reports,
  and the 1252 build script.
- **Section 5 sim: 25/25 PASS.** The direction rule is PARSED from
  the new .cs (switch case labels → return expressions), NOT
  re-typed, and simulated with sidecar-computed distances:
  - Pre reproduces the flight-6 bug: `room13_to_exit`.
  - Post flight-6 (GO_TO_KEY, player inside): `exit_to_room13`.
  - Reverse control (GO_TO_EXIT, player outside): post
    `room13_to_exit`; pre `exit_to_room46` (outbound — wrong
    direction, proves the pre rule is goal-blind).
  - GO_TO_KEY + player outside: post `exit_to_room46`; pre
    agrees (working path unchanged).
  - GO_TO_PLAYER / WANDER_NEAR_PLAYER: post follows the player
    (inside → `exit_to_room13`, outside → `room13_to_exit`);
    pre picks the wrong direction in both cases.
  - GO_TO_SURFACE + player inside: `room13_to_exit` (proves the
    latch is required).
  - Latch (two ticks): tick 1 `exit_to_room13`, submode
    overwritten to GO_TO_SURFACE; tick 2 latched `exit_to_room13`
    (NOT flipped).
  - Route endpoint (measures differently from the fix): the
    post-fix route ends 0.0 m from the room-13 end (door #9) and
    181.8 m from the exit end.
  - Route does NOT traverse [103,22]; slab-piercing leg confirmed
    in the sidecar data.
  - Flight sim: the post-fix chain route (join [103,15] →
    [103,6] → [103,0] → [13,1]) flies REACHED [103,0] in 13.0 s,
    4/4 waypoints, ending at (540.27, 52.93, 568.05) near door #9.

## 1252 steering verifier — expectation updated (not a regression)

`tools/verify_guidebot_1252_steering.py` hardcoded `room13_to_exit`
for its post-chain sim (the eastward route). With the direction
fix, the bot (GO_TO_KEY) follows `exit_to_room13` SOUTH to door
#9, so that expectation was updated to `exit_to_room13` /
REACHED [103,0] (and the docstring + comments). Re-run:

- **Sim (VM): 4/4 PASS.** Pre stock STUCK at 1252; post-level
  STUCK (honest negative); post-chain REACHED [103,0] in 13.0 s,
  4/4 waypoints; control cleared seg 8 (idx 62, seg 1249 — the
  known tower-complex stall, not a regression).
- **Sections 1–4 (DarkCort): PASS.** Build 0 errors / 2 known
  warnings; source 18 markers, 0 failures; DLL strings 4/4; git
  scope PASS.
- Its scope allowed set also gained the 1252 build script
  (a 1252-job artifact that was tracked after the list was
  written) and the chain-direction files (its baseline predates
  that job).

## No-regression (Case E / re-entry grace)

The targeted diff proves the ONLY changed code regions are the
call site (line 3635) and `SelectBNodeChain` + `ChainDirectionToExit`
(lines 4138–4184). Case E, re-entry grace, the 1252 steering
(level clamp, hold, chain request, grace terrain suppression),
and all other code are byte-identical to `a3eb3b0`. The
chain-direction verifier's MUST_KEEP markers confirm the Case E
(`kChuteWaypoints`, `kExitAlignThreshold`), grace
(`kBNodeReentryGraceTicks`, `ReassertBNodeDestination`), and 1252
markers are still present in the source.

The Case E (`verify_guidebot_seg8_cased_fix.py`) and grace
(`verify_guidebot_reentry_grace.py`) verifiers' `--phase pre`
checks are tied to their original jobs' baselines (specific DLL
hashes, git ancestry, and the live-DLL state at the time) and
cannot be re-run meaningfully after two subsequent deploys — they
would fail on baseline mismatch (e.g. "live DLL still the base
build"), not on a regression from this change. The targeted diff
+ markers above are the no-regression evidence for those paths.

## Files

- `GameMod/GuidebotSteering.cs` — the fix (100 net lines added).
- `tools/verify_guidebot_chain_direction.py` — new verifier
  (SHA-256 `61034754e21cc0e282a186ddf17d371f2e795ecb9030b016932c686b50d14751`).
- `tools/verify_guidebot_1252_steering.py` — updated post-chain
  expectation (SHA-256 `79ce186422c4a02c8a14e27966c7c1553edf7d2c382e9f03d3aeb4203e113834`).
- `docs/reports/guidebot-chain-direction-2026-12-07.md` — this report.
- Local copies: `~/workspace/guidebot-chain/work/` (patched .cs,
  apply script, verifier) and `~/workspace/flight-video/` (report).

## What was NOT touched

- The DLL was built and staged only — **NOT deployed**. Live DLL
  is still `869c396b…`.
- No converter / .sp / .zip / sidecar changes. No Level 2 changes.
  No bnode chain data (sidecar) changes.

## Flight owed (after the fix DLL is deployed)

Fly GuideBot and confirm:
1. The chain takes the bot INTO the level (toward door #9 / the
   key) when it stalls outside — NOT toward the forcefield exit.
2. No stall at (536, 66.9, 531.8), (580.5, 57.2, 498.6), or
   (666.7, 66.9, 451.4).
3. The bot reaches the key area. 0 NREs.
4. (Also still owed from before) the three GRUNTA-corrected robots
   (OUT1 GRUNTA → seg 269, OUT2 DRONEA → seg 690, OUT3 Tubbs →
   seg 1408).

## Action split

- **You (Jason):** deploy the staged DLL when ready (Bob
  coordinates), then fly the flight list above.
- **Muse:** verify the deployed DLL hash on disk after deploy,
  then read the flight log and confirm the chain direction.
