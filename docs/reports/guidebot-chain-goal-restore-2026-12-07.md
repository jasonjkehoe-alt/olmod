# GuideBot chain release must restore the bot's goal — the release handed back nothing

## Flight / Bug Diagnosis Header
- **Log verified:** flight 8 log `output_log-2026-12-07-guidebot-flight8.txt` (25,523 lines, 2,453,515 B, 0 NREs). Live DLL `8375ce24…` (2,115,584 B, chain-release fix, commit `16f6f1d`). Live .sp `aac15204…` (GRUNTA build).
- **Trigger anchor:** chain `exit_to_room13` selected line 14570 (goalSeg=1706) → bot GO_TO_KEY/752/752 at t=9.3–10.3s → GO_TO_SURFACE/1706/0 at t=11.3s → release line 14724 ("re-entry grace released: bot inside seg 109 … chain exit_to_room13 done after 70 ticks … handing back to stock", 0 grace resets) → bot stays GO_TO_SURFACE/goal 0/special 0 t=12–44s → wanders to the 1252 wedge (stuck t=37.3–43.4s) → flips GO_TO_EXIT/1708 at t=44.4s → `room13_to_exit` selected line 16933 → stalls at seg 1613 (666.7, 66.9, 451.4) t=56.4s to end of log (t=75.5s).
- **Control check:** verifier `tools/verify_guidebot_chain_goal_restore.py` 21/21 sim PASS (pre reproduces flight 8 exactly; post restores GO_TO_KEY/752/752 and paths through door #9 to the key; second-chain + no-chain + stall-request controls pass) + the flight-6 contrast (GO_TO_EXIT chain left special_goal=752 intact) + the flight-8 proof (GO_TO_SURFACE chain cleared it, 2 occurrences of special_goal=752 in the whole log, both pre-chain).
- **Proven vs. Open:** Proven — the chain release works (first release in flights 3–8, 70 ticks, 0 resets); the engagement overwrites submode + goal segment and stock's GO_TO_SURFACE case clears special_goal; after release stock re-derives nothing (the chain-direction fix's "< 1 tick, self-correcting" assumption is refuted); restoring the saved triple at release returns the bot to its pre-chain objective. Open — flight test of the restore fix (Jason flies after Bob verifies on disk and coordinates the deploy); whether stock's re-path from seg 109 to the key crosses door #9 cleanly in the live game (the sim says yes; flight is the verdict); the seg 1613 slab waypoint itself is untouched by this job and remains a latent geometry issue for any future exit-bound chain.

## Summary (one line)
The chain release handed the bot back to stock with no objective — submode GO_TO_SURFACE, goal 0, special_goal 0 — because the engagement had overwritten all three and nothing restored them. Saving the triple at engagement and restoring it at the grace-release handoff returns the bot to its true objective.

## Diagnosis

### What flight 8 shows, tick by tick
- **Pre-chain (t=9.3s, 10.3s):** `goal=752 special_goal=752 lead=TO_GOAL submode=GO_TO_KEY`, key at seg 752, active. The bot's objective is the key, inside the level.
- **Engagement (line 14570, ~t=10.5s):** chain `exit_to_room13` selected (route 15 wps, goalSeg=1706). By t=11.3s the POS LOG reads `goal=1706 special_goal=0 submode=GO_TO_SURFACE`. Two overwrites land on the engagement tick: our (d) hold writes the submode (GO_TO_SURFACE, outbound) and the goal segment (1706, the chain's far doorway), and stock's GO_TO_SURFACE case clears `m_guidebot_special_goal_segment` (752 → 0). Our mod never writes special_goal — no writer exists anywhere in `GameMod/*.cs` (findstr) — so the clear is stock's doing, in response to our submode overwrite.
- **The chain works (t=11–12s):** the bot follows the outdoor route to near door #9 (seg 27/28 at t=29–32s in the earlier pass; the release itself happens at t≈12.2s, line 14724, after 70 grace ticks, deeper seg 850→109, aligned dot=0.96). 1 "grace released" line, 0 "grace reset" lines — the chain-release fix did its job.
- **After release (t=12.3–14.3s):** goal is still 1706, special still 0, submode still GO_TO_SURFACE. At t=15.3s the goal goes to 0 (`goal=0 special_goal=0 submode=GO_TO_SURFACE`) — stock's GO_TO_SURFACE case clears the goal ~3 s after the handoff, because a surface objective has no goal segment. Nothing re-derives GO_TO_KEY.
- **The wander (t=15–44s):** with no objective the bot drifts to the 1252 wedge and sits at (536.0, 66.9, 531.8) seg 1252, stuck t=37.3–43.4s. At t=44.4s stock derives a new objective from nothing: `goal=1708 special_goal=0 submode=GO_TO_EXIT`. The bot engages `room13_to_exit` (line 16933) and stalls at seg 1613 (666.7, 66.9, 451.4), 4.6 m below waypoint [103,22] (666.7, 71.5, 451.4), from t=56.4s to the end of the log (t=75.5s). Jason's report matches: the bot flew UP toward the exit instead of DOWN through door #9.

### Why stock never re-derives the key (the refuted assumption)
The chain-direction fix assumed "after a chain releases, stock re-derives the submode on the next tick, so the leftover GO_TO_SURFACE window is < 1 tick — self-correcting." Flight 8 refutes it: the bot stayed GO_TO_SURFACE/goal 0 for ~30 s, then stock derived GO_TO_EXIT. The reason is in the stock goal machinery (decompile references in-repo):
- The persistent objective is a triple: `AI_guidebot_submode` (current), `m_guidebot_goal_segment` (goal=), `m_guidebot_special_goal_segment` (special_goal=). `m_guidebot_goal` (the pending-command enum) is consumed by `GuidebotSetGoal()` at command time and is NONE during steady guiding — it carries nothing across a chain.
- `GuidebotSetGoal()` applies a goal (submode, special goal segment, path) when a command arrives. Nothing calls it after a chain release — there is no new command.
- The GO_TO_KEY case in `DoModeGuidebot` only handles the key-pickup advance (`FindNextGuidebotObjective`, dead unless force_find). It does not re-derive a key objective from nothing.
- The goal case re-derives `m_guidebot_goal_segment` FROM `m_guidebot_special_goal_segment` on resume — see `GuidebotStuckReturn.cs`: "m_guidebot_goal and m_guidebot_special_goal_segment are not touched by the flip, and the goal case re-derives m_guidebot_goal_segment on resume." Resume works THERE because the flip did not touch them. The chain DOES destroy them: the submode overwrite (ours) + the goal-segment overwrite (ours) + the special-goal clear (stock's GO_TO_SURFACE case). With special_goal=0 there is nothing to re-derive from, so the goal stays 0 and the submode stays GO_TO_SURFACE until stock invents GO_TO_EXIT.

### The flight-6 contrast pins the mechanism
Flight 6's `room13_to_exit` chain (GO_TO_EXIT) left special_goal intact: POS LOG t=55.5s reads `goal=1708 submode=GO_TO_EXIT special_goal=752` (66 `special_goal=752` lines in the flight-6 log, before and during the chain). GO_TO_EXIT does not clear special_goal; GO_TO_SURFACE does. So the restore must cover the whole triple unconditionally — restoring the submode alone would still leave special_goal=0 and the bot with no indoor objective. Flight 8's `special_goal=752` occurs exactly 2× in the whole log, both pre-chain (t=9.3s, 10.3s): once the GO_TO_SURFACE chain engages, the key's segment is gone from the bot's state for the rest of the flight, including through the later GO_TO_EXIT flip (t=44.4s: `special_goal=0`).

### Why the 1613 stall is a consequence, not a separate bug
The leg [103,5] → [103,22] pierces the chunk-11 slab (proven in the chain-direction report), so a bot on the exit-bound chain pins at Y 66.9, 4.6 m below the waypoint. The bot only takes that chain because, after the release, it has no key objective and stock derives GO_TO_EXIT. With the goal restored, the bot never takes the exit-bound chain here. The slab waypoint itself is NOT fixed in this job — it is a latent geometry issue in the sidecar chain data, left alone per the job spec.

## The fix (GameMod/GuidebotSteering.cs, general)

Save the triple at engagement, restore it at the grace-release handoff. No hardcoded submodes, segments, coordinates, or chain names. Diff confined to `GameMod/GuidebotSteering.cs` (+85/−2): four `s_bnodeSaved*` fields, a save block, a restore block, a clear in `ClearBNodeChain`, and a corrected (d) header comment (the old "Restore nothing on handoff — stock re-derives the goal" is deleted; it is refuted by flight 8).

```csharp
// Fields (near s_bnodeGoalSeg): the bot's objective as it stood
// when the chain engaged -- saved at engagement, restored at the
// grace-release handoff. Valid only while a chain is active.
private static AIGuidebotSubmodeType s_bnodeSavedSubmode = AIGuidebotSubmodeType.NONE;
private static int s_bnodeSavedGoalSeg = -1;
private static int s_bnodeSavedSpecialGoalSeg = -1;
private static bool s_bnodeSavedValid;
```

```csharp
// Save -- in the engagement block, right after "s_bnodeChain = want;"
// (route known good) and BEFORE the (d) hold below writes the submode
// and the goal segment on this same tick. Stock's GO_TO_SURFACE case
// clears the special goal segment, so the save must happen here.
try
{
    s_bnodeSavedSubmode = Robot.AI_guidebot_submode;
    s_bnodeSavedGoalSeg = Robot.m_guidebot_goal_segment;
    s_bnodeSavedSpecialGoalSeg = Robot.m_guidebot_special_goal_segment;
    s_bnodeSavedValid = true;
    Debug.Log("[GuidebotBnodes] saved pre-chain goal: submode=" + ...);
}
catch (Exception) { s_bnodeSavedValid = false; }
```

```csharp
// Restore -- in the grace-release block, after the "re-entry grace
// released" log and before ClearBNodeChain(). Restores the saved
// triple verbatim: whatever the objective was when this chain
// engaged -- key, exit, reactor, player -- it is restored.
if (s_bnodeSavedValid)
{
    try
    {
        Robot.AI_guidebot_submode = s_bnodeSavedSubmode;
        Robot.m_guidebot_goal_segment = s_bnodeSavedGoalSeg;
        Robot.m_guidebot_special_goal_segment = s_bnodeSavedSpecialGoalSeg;
        Debug.Log("[GuidebotBnodes] restored pre-chain goal: submode=" + ...);
    }
    catch (Exception ex)
    {
        Debug.Log("[GuidebotBnodes] goal restore failed: " + ex.ToString());
    }
}
```

Notes on the shape:
- **Per-engagement, not per-level or per-goal.** A later chain saves its own pre-chain objective; the second-chain control in the verifier proves a `room13_to_exit` release restores GO_TO_EXIT/1708/752, not GO_TO_KEY. Nothing in the code names GO_TO_KEY, 752, door #9, or any segment.
- **Save timing matters.** The save sits after the route is known good and before the (d) hold on the same tick. Saving anywhere later would capture the overwritten values. The verifier checks the ordering from the source (save before the `wantSub` overwrite, inside the engagement block).
- **The stall-request engagement is covered.** It flows through the same engagement block (`want != s_bnodeChain`), so a chain engaged from inside terrain also saves/restores (verifier scenario D).
- **Only the grace release restores.** Level change and the `ld == null` path clear the chain (and the saved state, via `ClearBNodeChain`) without restoring — a stale objective from another level must never be restored. The degenerate inside-branch clear (chain set but nodes null) also restores nothing; it is unreachable in practice (chain and nodes are always set together) and pre-existing.
- **No timer touch.** `DoModeGuidebot` refreshes the 30 s deactivate timer for any submode other than GO_TO_PLAYER/WANDER, so the restored GO_TO_KEY refreshes it; the chain already refreshed it throughout (GO_TO_SURFACE). `kHoldGuidebotToGoal_TestFlight` untouched.

## Verifier — tools/verify_guidebot_chain_goal_restore.py — 21/21 sim PASS

Same 5-section structure as the chain-release verifier (1 build, 2 source, 3 DLL strings, 4 git scope, 5 sim). The sim models the engagement / grace-release / stock-goal state machine per tick, with the save/restore behaviour parsed FROM each .cs (not re-typed), and runs the flight-8 scenarios pre vs post. The stock rules in the sim are flight-grounded and independent of the fix code: GO_TO_SURFACE clears special_goal at engagement and the goal ~3 s after release; GO_TO_EXIT leaves special_goal alone; GO_TO_KEY keeps goal/special and re-derives the goal from special. Motion is a straight steer at 14 m/s in 0.1 s steps.
- **Scenario A (flight 8 main):** `exit_to_room13`, pre-chain GO_TO_KEY/752/752, release at seg 109 after 70 ticks. PRE: steady post-release triple GO_TO_SURFACE/0/0, wanders to the 1252 wedge, flips GO_TO_EXIT/1708, stalls at seg 1613 (waypoint gap 4.6 m) — flight 8 exactly. POST: release restores GO_TO_KEY/752/752; the save captured the PRE-chain triple; independent path check: the bot passes within 5 m of the door #9 portal (min 3.7 m) and reaches the key area (within 10 m), closing on the key.
- **Scenario B (second-chain control):** `room13_to_exit` release with pre-chain GO_TO_EXIT/1708/752 (flight-6 state). POST restores exactly that triple — NOT GO_TO_KEY. A hardcoded "always restore GO_TO_KEY" fix fails here.
- **Scenario C (no-chain control):** no engagement → GO_TO_KEY/752/752 untouched in both pre and post, nothing saved.
- **Scenario D (stall-request engagement):** chain engaged from inside terrain seg 1252. PRE leaves GO_TO_SURFACE/0/0; POST restores GO_TO_KEY/752/752 and the bot reaches door #9 + key.
- **Control check:** the sim run with the pre-fix .cs as "post" FAILS (exit 1) — the sim discriminates, it does not pass vacuously.

## Build + commit

- **New DLL: SHA-256 `c63fcfb1ba32433d010c9d5b56d8620a54e7ae94e3ba2cf822f1d8bc264aa9ba`, 2,116,608 B**, staged at `GameMod/bin/Release/GameMod.dll`.
- **Commit `COMMIT_HASH_PLACEHOLDER`** on OLMod branch `live` (on top of `47c83c2`), local only, **never pushed**. 3 files: `GameMod/GuidebotSteering.cs`, `tools/verify_guidebot_chain_goal_restore.py` (new), `docs/reports/guidebot-chain-goal-restore-2026-12-07.md` (new).
- **NOT deployed.** Live DLL verified on disk still `8375ce24…` (chain-release fix). Live .sp verified still `aac15204…` at both locations. No converter / .sp / .zip / sidecar / L2 changes. No bnode chain data changes.

## No-regression

- **Full verifier (sections 1–5) on DarkCort: PASS.** Build 0 errors / 2 known warnings (CS0162, CS0414); source markers pass (fix markers + must-keep, save before overwrite, restore inside the release block, no hardcoded flight-8 values); DLL strings 7/7; git scope vs `47c83c2` shows only the 3 job files; sim 21/21.
- **1252 steering verifier sim: 4/4 PASS** (re-run on the VM against the post-fix .cs).
- **Chain-direction verifier sim: 25/25 PASS** (re-run on the VM against the post-fix .cs).
- **Chain-release verifier sim: 22/22 PASS** (re-run on the VM against the post-fix .cs).
- **Targeted diff:** the only change is the save/restore (+85/−2 in `GuidebotSteering.cs`). The chain-direction latch, the grace-release guard (`botSeg < 0`), the 1252 steering fix, Case E, and the re-entry grace are byte-identical. (As with the previous jobs, the full Case E / grace-phase verifiers are baseline-tied and cannot be re-run meaningfully after subsequent deploys — they would fail on baseline mismatch, not on a regression; the targeted diff + MUST_KEEP markers are the no-regression evidence for those paths.)

## Known edge cases (documented, not blocking)
- **Mid-chain re-command:** if the player issues a new GuideBot command mid-chain, stock applies it for one tick and the chain's (d) hold overwrites it on the next — the chain already ignores mid-chain commands today. At release the restore returns the pre-chain objective, not the mid-chain command. Acceptable: the chain owns the bot's objective while active by design, and the restore is faithful to the objective the chain interrupted.
- **Restore with a stale save across a level change:** impossible by construction — `ClearBNodeChain` clears the saved state, and level change clears the chain. A save only lives as long as its chain.
- **A chain engaged with no objective (goal already 0/special 0):** the save captures that faithfully and the restore is a no-op. The fix never invents an objective.

## Flight owed (after the fix DLL is deployed)
Fly GuideBot and confirm: (1) the chain takes the bot to near door #9 as before; (2) after the chain releases, the bot transitions back to GO_TO_KEY (goal 752, special_goal 752 in the POS LOG) and goes THROUGH door #9 into the level; (3) no stall at seg 154, seg 24, or seg 28, and no stall at seg 1613; (4) the bot reaches the key area; 0 NREs. (Also still owed: the three GRUNTA-corrected robots.)

## Action Split Footer
- **You (Jason):** flight only, after Bob verifies on disk and says it's ready — fly the GuideBot, watch it go through door #9 into the level (not just to near it) and head to the key; confirm the POS LOG shows GO_TO_KEY/752/752 after the release; confirm no stall at seg 154, seg 24, seg 28, or seg 1613; then quit immediately so the log is preserved. Do NOT deploy anything yourself.
- **Coding agent:** the job above (diagnose + goal-restore fix + verifier + build, no deploy). Single job, single file set (OLMod repo, branch `live`). Commit at every verified state; never push OLMod.
- **Muse:** I will verify the staged DLL and the verifier output on disk before anything is called ready; I will coordinate the deploy and will not invite a flight until every check has finished.
