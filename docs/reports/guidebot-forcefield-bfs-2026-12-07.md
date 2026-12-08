# GuideBot forcefield-aware BFS + goal-component chain selection — the bot's map was inverted

## Flight / Bug Diagnosis Header
- **Log verified:** flight 9 log `output_log-2026-12-07-guidebot-flight9.txt` (25,014 lines, 0 NREs). Live DLL `c63fcfb1…` (2,116,608 B, chain-goal-restore fix, commit `dc6f302`). Live .sp `aac15204…` (GRUNTA build).
- **Trigger anchor:** flight 9, ~17:54 CT Dec 7: bot came out of Room 13, got stuck in the ridge, popped off, went around, hit itself against the side, then made its way back to the forcefield door and oscillated back and forth between terrain and inside at the forcefield drop instead of going through door #9. Log: grace released 5×, goal restored 5× (GO_TO_KEY/752/752 each time), GO_TO_EXIT 0. Chain `exit_to_room13` re-engaged 5×, releases in seg 1707 (538.9, 53.2, 568.2) and seg 33 (538.0, 52.9, 571.8).
- **Control check:** verifier `tools/verify_guidebot_forcefield_bfs.py` 39/39 sim PASS (PRE stock BFS reproduces the flight-9 route exactly, 60 hops via 1252/1613/1708/775/779; POST FF-free BFS is 128 hops via Room 46, 0 visits to 1252/1613/1708/775; the FF-free outdoor leg alone STUCK at seg 1249 in the collision sim, proving Rank 2 is required; `exit_to_room46` route REACHED 10/10 wps in 20.4 s; goal-component selection picks `exit_to_room46` for GO_TO_KEY and the correct chain for GO_TO_EXIT/GO_TO_PLAYER) + Part 0 offline sim (same numbers, run BEFORE any code) + Antigravity fresh-eyes analysis verified on disk by Bob (BFS on the `.overload`, 596 terrain cubes by 16×8×16 bbox).
- **Proven vs. Open:** Proven — the level is two disconnected indoor buildings (Building A west, 312 segs; Building B east, 708 segs); stock BFS treats sealed forcefields as open for the GuideBot, so the 60-hop sealed shortcut beats the 128-hop open Room 46 route; the FF-free BFS outdoor leg stalls at seg 1249, so Rank 1 alone does not clear the outdoor leg; the `exit_to_room46` valley route flies cleanly (10/10 wps, max Y 56.4 m); the first-cut FF-free filter was too permissive (Room 13 "reaches" the key in 129 hops via the 1706↔1707 portal artifact) and the indoor-only filter is what actually drops it. Open — flight test of the Rank 1 + Rank 2 DLL (Jason flies after Bob verifies on disk and coordinates the deploy); whether the bot, once delivered to Room 46, navigates the 113-hop indoor stretch to the key cleanly in the live game (the graph says yes; flight is the verdict); the seg 1613 slab waypoint is untouched by this job and remains a latent geometry issue for any future exit-bound chain.

## Summary (one line)
Stock BFS routes the GuideBot through the sealed exit tube because forcefield segments look open to it, and the chain selector then loops the bot back to Building A's own exit — a two-pass forcefield-aware BFS plus a goal-component filter that only keeps chains whose far end reaches the goal without leaving indoor volume sends the bot to Room 46 instead.

## Diagnosis

### What flight 9 shows, and what the map really is
Flight 9 (Dec 7, ~17:54 CT, DLL `c63fcfb1…`) flew the bot out of Room 13 five times and back to the forcefield door five times, oscillating between terrain and inside instead of going through door #9. The chain-release and goal-restore fixes both worked (grace released 5×, goal restored to GO_TO_KEY/752/752 all 5 times) — the mechanism was fine, the DESTINATION was wrong. Antigravity's fresh-eyes analysis (prompt written by Bob, report `docs/reports/guidebot-fresh-eyes-2026-12-07.md`) proved the map was inverted, and Bob verified every claim on disk:
- The level is **two disconnected indoor buildings**, not one building with door #9 as re-entry. **Building A (West, 312 segs):** spawn (220), Door #9 (seg 68, 66-seg dead-end switch wing — NO indoor path to the key), Room 13 (1706/1707, Forcefield #1 exit). **Building B (East, 708 segs):** key (752), Room 46 (1711/1710, open entrance, 113 indoor hops to the key, zero forcefields), exit tube (1708/775, sealed by forcefields E#333 seg 775 + E#334 seg 779 until seg 755). Bob's BFS: indoor 68→752 NO PATH, 1706→752 NO PATH, 220→752 NO PATH, 1710→752 113 hops, 1708→752 41 hops.
- Stock `Forcefield.UpdateSegmentsForForcefields()` marks active forcefield segments GUIDEBOT_ONLY and the BFS only blocks those when `!is_guide_bot` — so the bot's BFS treats sealed exit forcefields as open; the 60-hop sealed shortcut beats the 128-hop open Room 46 route. Flights 6–9 perfected a mechanism flying the bot back into Building A.
- Flight 3 "PASS" was misdiagnosed (bot never reached the key, closest 172.5 m; both chains were indoor false triggers at the seg 213/850 spawn gap).

### Part 0 offline sim (run BEFORE any code — the numbers that shaped the fix)
Loaded the ACTUAL converter intermediate `.overload` (1,754 segments, 421 entities), derived forcefield segments from PROP/FORCE_FIELD entities (28=E#332, 775=E#333, 779=E#334) and terrain cubes by 16×8×16 bbox (596), and ran the BFS + collision sims on the live `.sp` collision world (85,270 tris):
- **Stock BFS 1707→752: 60 hops** via 1707→1257→1258→1259→1252→1247→…→1613→1709→1708→775→…→779→…→752 — through the 1252 wedge, the 1613 slab waypoint, and the sealed exit tube. The flight-9 route, reproduced exactly.
- **FF-free BFS 1707→752 (block 775, 779): 128 hops**, 0 visits to 1252/1613/1708/775. Outdoor leg 1707→1257→1250→1249→1314→1380→1374→1369→1364→1359→1354→1353→1352→1414→1711→1710 (13 terrain cubes, outdoor only), then 1710→752 **113 hops indoors, 0 terrain cubes**.
- **Before FF#1 drops:** FF-free BFS 220→752 = NO PATH and 1706→752 = 129 hops. The 1706 number is a GRAPH ARTIFACT: 1706↔1707 is a direct portal bypassing seg 28, so the BFS walks out through 1707 and around the outdoor route. Physically the FF#1 collider blocks that portal, and the bot can never be at 1706 while FF#1 is active — no practical impact on the route, but it matters for the filter (see below). Stock BFS 220→28 = 57 hops (Pass 2 routes to Forcefield #1).
- **Collision sim: the FF-free BFS outdoor leg STUCK at seg 1249** (535.62, 46.22, 541.7) at t=11.3 s, aiming at the 1249 centre (536, 44, 536), with stock steering. **Rank 1 alone does NOT clear the outdoor leg — Rank 2's `exit_to_room46` valley route is REQUIRED, not optional.** The 1432→1427 hillside question is moot (the BFS route never goes there).
- **BuildBNodeRoute(exit_to_room46) from 1707 (538.5, 52.6, 564.2): REACHED in 20.4 s, 10/10 waypoints, max Y=56.4 m** (chunk-11 slab is Y=67.5). Join 103:0→103:3 via 4 hops.

### The first-cut filter was too permissive — caught by the verifier, fixed before building
The first version of the Rank 2 filter tested the far end against the plain forcefield-free BFS. The verifier's sim showed it does NOT drop `exit_to_room13` for GO_TO_KEY: Room 13 "reaches" the key FF-free in 129 hops via the 1706↔1707 portal artifact + outdoor route, so the filter kept both chains and proximity picked `exit_to_room13` — the flight-9 failure, unchanged. The filter must test **indoor reachability**: the far end must reach the goal WITHOUT leaving indoor volume (no terrain cubes) and WITHOUT crossing an active forcefield. That is the "same indoor component" test — a chain whose far end only reaches the goal by going back outside has NOT delivered the bot to the goal's building. The fix below uses `IsIndoorReachable` (FF + terrain blocked); the FF-only helper was removed (it was used only by the filter). Indoor numbers, verified on the `.overload`: 1710→752 = 113, 1706→752 = NO PATH, 1708→1708 = 0, 1710→68 = NO PATH, 1706→68 = NO PATH (Forcefield #1 seals Room 13 from the door #9 wing while active).

## The fix (GameMod/GuidebotSteering.cs, general)

No hardcoded segments, coordinates, chain names, or forcefield IDs. Diff confined to `GameMod/GuidebotSteering.cs` (+535/−61): the Rank 1 patch class, the Rank 2 helpers + `SelectBNodeChain` rewrite, and the chain-hygiene edits.

### Rank 1 — two-pass forcefield-aware BFS
A Harmony prefix+postfix on the static `Pathfinding.FindShortestPath` (gated on `is_guide_bot`; `Robot.FindShortestPath` calls it with `m_is_guide_bot`, so this covers all GuideBot pathfinding). The prefix flips every ACTIVE forcefield segment (except start/end) to NONE and records the originals; the postfix restores them first, then if Pass 1 found no path it re-runs stock (Pass 2) so a bot sealed inside Building A before Forcefield #1 drops still routes to the forcefield door. Forcefield segments come from `FindObjectsOfType<Forcefield>` (active gameObject), never a list. A depth counter + Pass-2 guard prevent recursion (the postfix's re-run and the filter's direct calls must not re-enter the prefix).

```csharp
// Prefix (abridged): flip active forcefield segments to NONE.
List<int> flipped; List<PathfindingType> orig;
BlockForcefieldSegments(ActiveForcefieldSegments(), start_seg, end_seg,
    out flipped, out orig);
s_ffFlippedSegs = flipped; s_ffFlippedOrig = orig;

// Postfix (abridged): restore first, then Pass 2 if Pass 1 found nothing.
RestoreForcefieldSegments(s_ffFlippedSegs, s_ffFlippedOrig);
if (!__result)  // Pass 1 found no path
{
    s_ffPass2Guard = true;
    try { __result = Pathfinding.FindShortestPath(start_seg, end_seg, avoid_seg,
        max_distance, path, out path_length, out path_distance, is_guide_bot); }
    finally { s_ffPass2Guard = false; }
}
```

### Rank 2 item 1 — goal-component chain selection (indoor reachability)
`SelectBNodeChain` takes `LevelData ld, Robot bot, int goalSeg` (the bot's special goal segment). `FilterChainsByGoal` keeps only the candidates whose far-end indoor segment (from the chain's last node via containment) reaches the goal via `IsIndoorReachable`; fail-open to the unfiltered pair when the goal is unknown, a far end cannot be contained, the check throws, or NO candidate reaches the goal.

```csharp
// IsIndoorReachable (in the Rank 1 patch class): block the active
// forcefield segments AND every terrain cube, run the stock
// pathfinder once, restore. Fail-open (true) on any problem.
internal static bool IsIndoorReachable(int fromSeg, int toSeg)
{
    if (fromSeg < 0 || toSeg < 0 || fromSeg == toSeg)
        return true;
    List<int> flipped = null;
    List<PathfindingType> orig = null;
    try
    {
        LevelData ld = GameManager.m_level_data;
        List<int> blocked = new List<int>(ActiveForcefieldSegments());
        if (ld != null && ld.Segments != null)
        {
            for (int i = 0; i < ld.Segments.Length; i++)
            {
                if (Robot_DoPathfindMovement_GuidebotSteering.IsTerrainCube(i))
                    blocked.Add(i);
            }
        }
        BlockForcefieldSegments(blocked, fromSeg, toSeg, out flipped, out orig);
        s_ffPass2Guard = true;
        try
        {
            int len; float dist;
            return Pathfinding.FindShortestPath(fromSeg, toSeg, -1, 9999f, null,
                out len, out dist, true);
        }
        finally { s_ffPass2Guard = false; }
    }
    catch (Exception ex)
    {
        Debug.Log("[GuidebotSteering] IsIndoorReachable failed: " + ex.ToString());
        return true;
    }
    finally { RestoreForcefieldSegments(flipped, orig); }
}
```

### Rank 2 items 2–6 — chain hygiene
- **(2) Drop the `GO_TO_SURFACE` overwrite.** The (d) hold no longer sets the submode; it holds the goal segment and refreshes the 30 s deactivate timer directly (`RefreshDeactivateTimer`, reflection on private static `m_guidebot_deactivate_timer`, same value stock sets: `GameplayManager.m_game_time + 30f`, as in `GuidebotStuckReturn.cs:293`). Stock's GO_TO_SURFACE case clears `m_guidebot_special_goal_segment` — that is why the special goal was wiped to 0 in flight 8 and why stock ran `CreatePathToSegment(0)` 8 times in flight 9. The per-tick log now prints the ACTUAL submode (`Robot.AI_guidebot_submode`), not the removed `wantSub`.
- **(3) `playerInside` requires a non-terrain segment:** `playerSeg >= 0 && !IsTerrainCube(playerSeg)`. `FindSegmentContainingWorldPosition` returns a valid terrain segment index outdoors, so the old test read true on all 5 flight-9 engagements while the player was flying in the canyon.
- **(4) Grace never starts in terrain:** `if (s_bnodeGraceSeg < 0 && !IsTerrainCube(botSeg))`. Starting the grace in a terrain segment records a terrain mouth segment and makes `deeper` trivially true on the first indoor segment.
- **(5) `sub_move_timer = -1f` on chain release** (before `ClearBNodeChain()`). Restoring the saved objective does not invalidate `Global_path` or reset `sub_move_timer`, so stock keeps flying the chain-era `CreatePathToSegment(0)` path for up to 3 s (flight 9 cycle 1 flew east on the stale path). −1 forces the re-path immediately.
- **(6) Spawn-gap suppression:** if the bot reads outside (`botSeg < 0`) but is within 3 m (`kBNodeGapProbe`) of an indoor segment (probed in the 6 axis directions), it is at a geometry crack between adjacent indoor segments (the seg 213/850 gap near spawn — the flight-3 false triggers), not lost in the terrain. No chain engages; stock handles the doorway. Only at fresh engagement (no chain, not in grace).

Notes on the shape:
- **The direction rule is unchanged.** `ChainDirectionToExit` (GO_TO_KEY→false, GO_TO_EXIT/GO_TO_SURFACE→true, GO_TO_PLAYER/WANDER follow the player, default→false) still decides the direction; the filter only narrows the ROOM within that direction, and proximity still decides among survivors. The latch is kept (the engagement no longer overwrites the submode, but a mid-leg re-selection could still flip the chain if the submode changes).
- **Fail-open everywhere.** Unknown goal (≤ 0), uncontainable far end, a thrown check, or no candidate reaching the goal → the unfiltered pair and the existing proximity rule. A lookup problem must never veto a chain.
- **The (d) hold comment and the flight-6 geography comment were corrected** (door #9 was never the re-entry; Room 46 is). The latch NOTE was updated to reflect that the engagement no longer overwrites the submode.

## Verifier — tools/verify_guidebot_forcefield_bfs.py — 39/39 sim PASS

Same 5-section structure as the prior GuideBot verifiers (1 build, 2 source, 3 DLL strings, 4 git scope, 5 sim). Section 5 runs on the VM (it needs the `.overload`, the live `.sp`, the bnodes sidecar, and the `~/workspace/pathfinding` sim modules); sections 1–4 run on DarkCort. The BFS and the chain far-end containment are computed from the ACTUAL `.overload` graph (exact convex-polyhedron containment on the segment faces); the direction rule is parsed FROM each `.cs` (not re-typed); the selection model is the `.cs` logic with the filter on/off.
- **5a PRE control:** stock BFS 1707→752 = 60 hops via 1252/1613/1708/775/779 — the flight-9 route, reproduced exactly. **Rank 1 Pass 1:** FF-free BFS 1707→752 = 128 hops, 0 visits to 1252/1613/1708/775, reaches Room 46 (1710); 1710→752 = 113 hops indoors, 0 terrain cubes. **Rank 1 Pass 2:** FF-free BFS 220→752 = NO PATH (Pass 1 correctly fails); FF-free BFS 1706→752 = 129 hops (the portal artifact, documented); indoor BFS 1706→752 = NO PATH; stock BFS 220→28 = 57 hops (Pass 2 routes to FF#1).
- **5b collision (live `.sp`, 85,270 tris):** CONTROL — the FF-free BFS outdoor leg alone STUCK at seg 1249 (535.62, 46.22, 541.7) at t=11.3 s (Rank 1 alone is insufficient). **Rank 2 — `BuildBNodeRoute(exit_to_room46)` from 1707: REACHED in 20.4 s, 10/10 waypoints, max Y=56.4 m** (slab is Y=67.5).
- **5c goal-component selection:** far ends by containment — `exit_to_room46`→1710, `exit_to_room13`→1706, both `*_to_exit`→1708. Indoor reachability: 1710→752 = 113, 1706→752 = NO PATH, 1708→1708 = 0. **Scenario A (GO_TO_KEY/752, flight 9): PRE picks `exit_to_room13` (proximity only), POST picks `exit_to_room46`.** Scenario B (GO_TO_EXIT/1708): both exit chains survive the filter, direction unchanged. Scenario C (GO_TO_PLAYER, player in Building B): `exit_to_room46`. Scenario D (GO_TO_PLAYER, player in Building A, seg 68): `exit_to_room13` — the filter is goal-aware, not hardcoded to room46. Scenario E (unknown goal): fail-open to the proximity choice.
- **5d no-regression:** 1252 steering 4/4, chain-direction 25/25, chain-release 22/22, chain-goal-restore 20/21 (see below).
- **Control check:** the sim run with the pre-fix `.cs` as "post" FAILS — the sim discriminates, it does not pass vacuously. (The PRE/POST comparison is built into scenarios A and B.)

## Build + commit

- **New DLL: SHA-256 `317218871548e713eb9ad9de376e6a242bba50b2ff485a7e05d901f00744a6b7`, 2,122,240 B**, staged at `GameMod/bin/Release/GameMod.dll`.
- **Post-fix `.cs` SHA-256 `7653b4e503b5ce69bfce3f99b43d899a72e1f878a1e7e929e6685933beed1f45`** (pre-fix `74922768a91218754666a9432144fb1b658dda02fd15575fe1e87458376046a2`).
- **Commit 7a2f2cf** on OLMod branch `live` (on top of `39efefd`), local only, **never pushed**. 4 files: `GameMod/GuidebotSteering.cs` (+535/−61), `tools/verify_guidebot_forcefield_bfs.py` (new), `tools/build-guidebot-forcefield-bfs.bat` (new), `docs/reports/guidebot-forcefield-bfs-2026-12-07.md` (new).
- **NOT deployed.** Live DLL verified on disk still `c63fcfb1…` (chain-goal-restore fix). Live .sp verified still `aac15204…` at both locations. No converter / .sp / .zip / sidecar / L2 changes. No bnode chain data changes.

## No-regression

- **Full verifier (sections 1–4) on DarkCort: PASS** (section 4 passes once this report exists). Build 0 errors / 2 known warnings (CS0162 at GuidebotSteering.cs:5606 — the same pre-existing unreachable code, shifted by the insertions; CS0414 at MPLevelSelect.cs:14, unchanged); source markers pass (Rank 1 + Rank 2 markers, must-keep for all four prior fixes, `wantSub` absent from code, no hardcoded scenario values in code, filter does not branch on chain names, Rank 1 patch does not name forcefield segments); DLL strings 12/12; git scope vs `39efefd` shows only the 4 job files.
- **Sim (section 5) on the VM: 39/39 PASS.**
- **1252 steering verifier sim: 4/4 PASS** (re-run on the VM against the post-fix `.cs`).
- **Chain-direction verifier sim: 25/25 PASS** (re-run on the VM against the post-fix `.cs`, with its own pre `.cs` from `4938805~1`). Note: an earlier re-run scored 24/25 because the pre file was extracted with cmd's `^` escape stripping the parent operator (`git show 4938805^:` returned the fix commit itself, not its parent). Re-extracted with the resolved parent hashes — 25/25. The chain-direction verifier's flight-6 room expectation (`exit_to_room13`) is superseded by the goal-component filter in the REAL system: its model does not include the filter, so it still reports `exit_to_room13` for the flight-6 scenario on its own terms; the new verifier's Scenario A proves the filter overrides that to `exit_to_room46` for GO_TO_KEY.
- **Chain-release verifier sim: 22/22 PASS** (re-run on the VM against the post-fix `.cs`).
- **Chain-goal-restore verifier sim: 20/21** — the single fail is `post .cs save sits before the (d) overwrite`, whose landmark is the OLD (d) overwrite (`Robot.AI_guidebot_submode = wantSub`). This job removed that overwrite (Rank 2 item 2), so the landmark no longer exists. Measured directly on the post-fix `.cs`: the save sits 777 chars after the engagement (`s_bnodeChain = want;`) and 10,853 chars BEFORE the (d) hold, and the restore is still inside the grace-release block (release log < restore < `ClearBNodeChain()`). The save/restore behaviour itself is intact; the other 20 checks pass, including the stall-request scenario restoring GO_TO_KEY/752/752 and reaching door #9 + key.
- **Targeted diff:** the only change is Rank 1 + Rank 2 (+535/−61 in `GuidebotSteering.cs`). The chain-direction rule, the latch, the grace-release guard (`botSeg < 0`), the 1252 steering fix, Case E, the re-entry grace, and the goal-restore save/restore are byte-identical in behaviour (the save/restore code is untouched; only the (d) hold it used to sit before was rewritten).

## Known edge cases (documented, not blocking)
- **GO_TO_SURFACE with an outdoor goal:** if the special goal segment is outdoors (or 0), the indoor filter drops both chains (neither far end reaches an outdoor goal indoors) and fails open to the proximity choice. Correct — either exit chain works for a surface objective, and proximity decides.
- **Forcefield #1 still up when the player is in Building A:** for GO_TO_PLAYER with the player at seg 68, the indoor filter drops BOTH chains (Room 13 is sealed from the wing by FF#1 while active; Room 46 is in the other building) and fails open to proximity, which picks `exit_to_room13` (nearer). Correct outcome by the fail-open path; once FF#1 drops, the filter keeps `exit_to_room13` outright (1706→68 becomes reachable).
- **A chain engaged with no objective (goal already 0/special 0):** the filter is skipped (goalSeg ≤ 0) and the proximity rule decides, as before. The fix never invents an objective.
- **Terrain-flip window:** `IsIndoorReachable` flips ~596 terrain-cube flags plus the active forcefield segments, calls the stock BFS once, and restores in `finally`. Same pattern as the existing forcefield flip, but a wider window. It runs once per chain engagement (not per tick), and any exception restores via the `finally`. If a future profiler shows the flip cost matters, the terrain list could be cached per level load — not done here.
- **The 1706↔1707 portal artifact remains in the graph.** The FF-free BFS still reports 129 hops from 1706 to the key via the outdoor route. It does not affect the fix (the filter uses indoor reachability; the Rank 1 route uses the FF-free BFS from the bot's actual outdoor position, where the portal is irrelevant). It is a converter/graph wart, not a DLL wart — recorded, not fixed here.
- **The seg 1613 slab waypoint is untouched.** Any future exit-bound chain still pins at seg 1613, 4.6 m below waypoint [103,22]. Latent geometry issue in the sidecar chain data, left alone per the job spec.

## Flight owed (after the fix DLL is deployed)
Fly GuideBot and confirm: (1) after Forcefield #1 drops, the bot takes the `exit_to_room46` chain (not `exit_to_room13`) — check the log for the chain name at engagement; (2) the bot flies the valley route to Room 46 (max Y well below the chunk-11 slab) and enters Building B through the open Room 46 entrance; (3) it then navigates indoors to the key (goal 752) — watch for the 113-hop indoor stretch, no stall at seg 154, seg 24, or seg 28; (4) GO_TO_EXIT still works (the `room13_to_exit` / `room46_to_exit` chains are unchanged in direction); (5) no stall at seg 1613; 0 NREs. (Also still owed: the three GRUNTA-corrected robots + the Crossloop Arena solo flight.)

## Action Split Footer
- **You (Jason):** flight only, after Bob verifies on disk and says it's ready — fly the GuideBot after the forcefield drops, watch it take the Room 46 chain (not Room 13), fly the valley route into Building B, and head to the key; confirm the POS LOG shows the `exit_to_room46` chain at engagement and GO_TO_KEY/752/752 after it enters Room 46; confirm no stall at seg 1249, seg 154, seg 24, seg 28, or seg 1613; then quit immediately so the log is preserved. Do NOT deploy anything yourself.
- **Coding agent:** the job above (Part 0 sim + Rank 1 + Rank 2 + verifier + build, no deploy). Single job, single file set (OLMod repo, branch `live`). Commit at every verified state; never push OLMod.
- **Muse:** I will verify the staged DLL and the verifier output on disk before anything is called ready; I will coordinate the deploy and will not invite a flight until every check has finished.
