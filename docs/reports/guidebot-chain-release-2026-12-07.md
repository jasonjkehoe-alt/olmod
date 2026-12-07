# GuideBot chain release + GO_TO_KEY transition — the grace reset never let the chain go

## Flight / Bug Diagnosis Header
- **Log verified:** flight 7 log `output_log-2026-12-07-guidebot-flight7.txt` (56,112 lines, 6,784,060 B, last write Dec 7 14:29:39 CT). Live DLL `96accfa4…` (2,115,584 B, chain-direction fix, commit `4938805`). Live .sp `aac15204…` (GRUNTA build).
- **Trigger anchor:** chain selected `exit_to_room13` (goalSeg=1706) at line 14591 → bot submode GO_TO_KEY → GO_TO_SURFACE at t=17.3s (POS LOG) → bot stuck seg 154 (405.5, 51.7, 482.1) t=19.3–32.4s → bot stuck seg 24 (532.5, 54.7, 569.0) t=41.4–78.6s → bot reached wp 14/15 (holding-final) at (538.3, 53.3, 570.7) seg 28, dist 0.02 m, t=88.6–104.7s, grace tick 0/70, submode GO_TO_SURFACE, 0 release/handoff lines.
- **Control check:** verifier `tools/verify_guidebot_chain_release.py` 22/22 sim PASS (pre reproduces the never-release bug; post releases at tick 300 via maxHold and transitions to GO_TO_KEY; mid-route no-early-release controls pass) + the flight-6 proof (chain engaged, wrong direction) + the flight-7 proof (chain engaged, correct direction, but never released).
- **Proven vs. Open:** Proven — the chain direction fix works (correct chain `exit_to_room13` selected, bot traversed to near door #9); the bot's submode flipped to GO_TO_SURFACE at t=17.3s and never returned to GO_TO_KEY; the chain never released (0 release/handoff lines in flights 3/4/5/6/7); the grace reset 10,580 times in flight 7 with the counter stuck at 0/70; the key was never reached. The reset bug is proven by code + log (see Diagnosis). Open — flight test of the release fix (Jason flies after Bob verifies on disk and coordinates the deploy); whether the seg 154 waypoint (4.1 m away, 3 m below the bot) is reachable by stock after release, or whether it needs its own look (the release hands back to stock, which re-paths — flight will tell).

## Summary (one line)
The re-entry grace could never release the chain because its reset block was missing the "bot is actually outside" guard — it fired on the very tick the grace started and zeroed the counter every tick, so the chain held GO_TO_SURFACE forever. One condition (`botSeg < 0 &&`) restores the release.

## Diagnosis

### The never-release: a missing guard, not a flicker
The re-entry grace (Dec 6, commit `77ea125`) holds the chain while the bot is inside until BOTH (1) it has been inside for 70 consecutive ticks AND (2) it is deeper than the mouth segment, or has advanced on the chain, or its velocity is aligned with the waypoint (dot ≥ 0.7). A fail-open max hold (300 ticks) releases even if the motion conditions never fire.

The reset block in `TryBNodeOutsideDestination` (`GameMod/GuidebotSteering.cs`, lines ~3601–3608 in the `4938805` code) reads:

```csharp
// Grace reset: the bot bounced back outside before
// the grace released -- the counter resets and the
// chain resumes its normal outside steering. Only
// when a grace was actually running.
if (s_bnodeChain != null && s_bnodeGraceSeg >= 0)
{
    Debug.Log("[GuidebotBnodes] re-entry grace reset: ...");
    ResetBNodeGrace();
}
```

That block sits AFTER the `if (botSeg >= 0)` inside branch, at function top level — it is **not guarded by `botSeg < 0`**. It fires on EVERY call where a chain is active and a grace is running, including the very same call that just started the grace (ticks=1) or incremented it. The counter is zeroed on the same tick it starts. It can never reach 70, and the 300-tick max-hold fail-open can never fire either. The release condition is unreachable. The chain can never release via the grace.

Evidence (all verified on disk):
- **0 "grace released" lines in flights 3, 4, 5, 6, AND 7.** The release path has never fired in any flight since the grace was added. (Flight 3's chain "completion" used the pre-grace code, which handed back immediately on re-entry — "chain room13_to_exit done, handing back to stock", flight-3 log line 21297. That message does not exist in the current code.)
- **Flight 7: 10,580 grace resets**, and the counter is stuck at 0/70 in every grace-hold line. The log repeats a 3-line pattern that matches the code flow exactly: `re-entry: bot inside seg 28 ... grace holds (wp 15/15, entryDot=-1.00)` → `re-entry grace reset: bot outside again (was seg 28, 1 ticks)` → `grace hold ... tick=0/70`. One call starts the grace (ticks=1), the unconditional reset block in the same call zeroes it, and the per-tick log shows 0/70.
- **The bot is NOT flickering in/out of the segment.** The containment result is stable (seg 28, seg 1707, seg 154, seg 24 in turn); the "outside again" in the reset message is wrong — the bot is inside, and the reset fires anyway. The prompt's flicker hypothesis is refuted by the code: the reset has no outside test at all.
- **Submode counts in flight 7:** 2 GO_TO_KEY lines vs 10,675 GO_TO_SURFACE. The chain holds GO_TO_SURFACE/goal 1706 every tick (the submode/goal overwrite at the end of `TryBNodeOutsideDestination`), so stock never gets control back to re-derive GO_TO_KEY.

### Why the bot flipped to GO_TO_SURFACE at t=17.3s (not a bug)
The chain engaged at log line 14591 while the bot was crossing a portal between seg 213 and seg 850/122 (bot at (387.0, 54.8, 457.0); POS LOG t=16.3s seg 213 goal 752 GO_TO_KEY, t=17.3s seg 122 goal 1706 GO_TO_SURFACE). At the engagement frame `FindSegmentContainingWorldPosition` returned -1 — the bot was momentarily in neither segment, exactly on the portal plane — and the outside rule engaged the chain. That is the rule working as designed. The chain `exit_to_room13` does not end with `_to_exit`, so `s_bnodeReturning` is false and the engagement sets the submode to GO_TO_SURFACE (the documented behaviour from the chain-direction fix). The flip itself is correct; the bug is that the chain never releases, so the submode never flips back.

### Why the bot never went through door #9
After the chain completes (all 15 waypoints passed, holding-final at the final waypoint), the only way back to stock is the grace release. The release never fires (reset bug), so the chain keeps owning the destination every tick and holding GO_TO_SURFACE/1706. Stock never re-paths the bot through door #9 to the key. The bot holds at (538.3, 53.3, 570.7), ~10 m from door #9 (530.156, 51.087, 576.81), until Jason quits.

### Why seg 154 (~13 s) and seg 24 (~37 s) stalled (consequences, not separate bugs)
Both segments are indoor (non-terrain), so the grace SHOULD count there:
- Seg 154: 6.6 × 2.9 × 3.9 m, indoor. Bot at (405.5, 51.7, 482.1), wp 0/15 at (407.7, 48.8, 482.5), 4.1 m away, 3 m below, entryDot negative (drifting away from the waypoint).
- Seg 24: 5.2 × 7.4 × 2.4 m, indoor. Bot at (532.5, 54.7, 569.0), wp 7/15 at (567.2, 55.7, 520.7), 59.5 m away (the valley waypoint, outdoors — the bot is inside aiming out).
- Seg 28 (final hold): 3.6 × 7.4 × 1.2 m, indoor.

The bot was indoors for 13 s / 37 s / 14 s — far longer than 70 ticks (~0.6 s) and 300 ticks (~2.5–3 s). The grace should have released it to stock indoor pathfinding within seconds. The reset bug blocks both the normal release and the max-hold fail-open, so the bot stays pinned on the chain aiming at waypoints it cannot reach from inside. The seg 154 waypoint reachability (4.1 m away, 3 m below) is a separate question for flight: after release, stock re-paths and the bot should move normally; if it still cannot reach that spot, it is a geometry problem, not a chain problem.

### The TO_GOAL hold (noted, not changed)
`GuideBotLeadPlayer` carries a test-flight setting (`kHoldGuidebotToGoal_TestFlight = true`, Nov 22) that holds TO_GOAL and suppresses the TO_PLAYER flip. It logged twice in flight 7 ("holding goal 752", line 14495; "holding goal 0", line 14595). It does not block the chain release or the GO_TO_KEY transition, and its header comment says to revisit it with Jason before any later flight. Left untouched.

## The fix (GameMod/GuidebotSteering.cs, general)

One condition + comment, in `TryBNodeOutsideDestination` (lines 3598–3608, was 3598–3599). No hardcoded segments, coordinates, or chain names. Diff confined to exactly that block; everything else is byte-identical to `4938805`.

```csharp
// Grace reset: the bot bounced back outside before
// the grace released -- the counter resets and the
// chain resumes its normal outside steering. Only
// when a grace was actually running AND the bot is
// actually outside (botSeg < 0). The guard matters:
// this block sits AFTER the inside branch above, so
// without it the reset fires on the very tick the
// grace starts (or any tick the bot is inside) and
// zeroes the counter -- the grace can never reach
// 70 ticks and the chain can never release (flight
// 7: 10,580 resets, tick stuck at 0/70, 0 releases
// in every flight). The bot being inside is NOT a
// bounce; only a genuine outside reading resets.
if (botSeg < 0 && s_bnodeChain != null && s_bnodeGraceSeg >= 0)
```

With the guard, the grace counts up while the bot is inside, and the existing release paths work as designed: the normal release (70 ticks + deeper/advanced/aligned) and the fail-open max hold (300 ticks). At the flight-7 final hold the bot is stationary at the final waypoint with no motion condition met, so the max hold releases it after 300 ticks (~2.5–3 s) and stock re-derives GO_TO_KEY (goal 752, the key, uncollected) on the next tick. The reset still fires for a genuine outside bounce (botSeg < 0), so the bounce protection is preserved.

## Verifier — tools/verify_guidebot_chain_release.py — 22/22 sim PASS

The verifier has 5 sections (same structure as the chain-direction verifier: 1 build, 2 source, 3 DLL strings, 4 git scope, 5 sim). The sim models the `TryBNodeOutsideDestination` grace/release state machine per tick, with the reset guard parsed FROM each .cs (not re-typed), and runs the flight-7 scenarios pre vs post:
- **Scenario A (flight-7 final hold):** bot at (538.3, 53.3, 570.7), seg 28, wp 15/15, 400 ticks. PRE: never releases, 400 resets, max ticks 0 (exactly the flight-7 log). POST: releases at tick 300 (maxHold), 0 resets, submode GO_TO_KEY, goal 752. Independent check: released bot is 10.4 m from door #9 with goal=key inside the level.
- **Scenario B (mid-route, terrain):** seg 1252, wp 7/15, 100 ticks. Both: no release (terrain suppression; ticks do not accumulate). No early release.
- **Scenario B2 (mid-route, indoor, <70 ticks):** seg 1707, wp 13/15, 50 ticks. Both: no release. No early release.
- **Scenario C (seg 154 stall):** PRE never releases; POST releases at tick 300 (maxHold).
- **Scenario D (seg 24 stall):** PRE never releases; POST releases at tick 300 (maxHold).
- **Scenario E (genuine outside bounce):** botSeg=-1 for 1 tick at tick 51. POST: exactly 1 reset (the genuine bounce), releases 300 ticks after the restart (tick 351). PRE: never releases. The fix preserves the intended reset.
- **Scenario F (normal release via deeper):** seg 1707 → seg 28 at tick 71. POST: releases at tick 71 via deeper (normal path, not maxHold). PRE: never releases.

## Build + commit

- **New DLL: SHA-256 `8375ce2491b6c1b1cd0044b009d8b1dfc36c7dad2b1b5836aec3a5bc05aa2b77`, 2,115,584 B**, staged at `GameMod/bin/Release/GameMod.dll`.
- **Commit `16f6f1d`** on OLMod branch `live` (on top of `4938805`), local only, **never pushed**. 3 files: `GameMod/GuidebotSteering.cs`, `tools/verify_guidebot_chain_release.py` (new), `docs/reports/guidebot-chain-release-2026-12-07.md` (new).
- **NOT deployed.** Live DLL verified on disk still `96accfa4…` (chain-direction fix). Live .sp verified still `aac15204…` at both locations. No converter / .sp / .zip / sidecar / L2 changes. No bnode chain data changes.

## No-regression

- **Full verifier (sections 1–5) on DarkCort: PASS.** Build 0 errors / 2 known warnings (CS0162, CS0414); source 20 markers, 0 failures; DLL strings 5/5; git scope vs `4938805` shows only `GameMod/GuidebotSteering.cs`; sim 22/22.
- **1252 steering verifier sim: 4/4 PASS** (re-run on the VM against the post-fix .cs: pre STUCK at 1252; post-level STUCK; post-chain REACHED [103,0]; control cleared seg 8).
- **Chain-direction verifier sim: 25/25 PASS** (re-run on the VM against the post-fix .cs with the a3eb3b0 pre: direction rule, latch, and route checks all pass).
- **Targeted diff:** the only change is the reset condition + comment (lines 3598–3608). Case E, Case D, the 1252 steering fix, the chain-direction fix, the bnode chain, and the re-entry grace are byte-identical. The Case E / grace phase verifiers are baseline-tied (specific DLL hashes, git ancestry, live-DLL state) and cannot be re-run meaningfully after subsequent deploys — they would fail on baseline mismatch, not on a regression; the targeted diff + MUST_KEEP markers (kChuteWaypoints, kExitAlignThreshold, kBNodeReentryGraceTicks, ReassertBNodeDestination) are the no-regression evidence for those paths (same position as the chain-direction job).

## Known edge case (documented, not blocking)
If the bot genuinely flickers in/out of a segment (botSeg alternating 28 / -1 on consecutive frames), the guarded reset will fire on the outside frames and the grace will restart. That is the designed bounce protection working as intended — the bot re-enters and the grace counts again. The flight-7 "flicker" was not this: the containment was stable and the reset fired unconditionally. A genuine flicker would delay release by at most one grace cycle (300 ticks), not block it forever.

## Flight owed (after the fix DLL is deployed)
Fly GuideBot and confirm: (1) the chain takes the bot into the level (door #9 / key), not to the forcefield exit; (2) after the chain completes near door #9, the chain RELEASES (a "re-entry grace released" line in the log) and the bot transitions to GO_TO_KEY and goes THROUGH door #9 into the level; (3) no stall at seg 154, seg 24, or seg 28; (4) the bot reaches the key area; 0 NREs. (Also still owed: the three GRUNTA-corrected robots.)

## Action Split Footer
- **You (Jason):** flight only, after Bob verifies on disk and says it's ready — fly the GuideBot, watch it go through door #9 into the level (not just to near it) and head to the key; confirm no stall at seg 154, seg 24, or seg 28; then quit immediately so the log is preserved. Do NOT deploy anything yourself.
- **Coding agent:** the job above (diagnose + release fix + verifier + build, no deploy). Single job, single file set (OLMod repo, branch `live`). Commit at every verified state; never push OLMod.
- **Muse:** I will verify the staged DLL and the verifier output on disk before anything is called ready; I will coordinate the deploy and will not invite a flight until every check has finished.
