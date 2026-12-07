# GuideBot Bnodes Re-Entry Grace — Report (Dec 6, 2026)

## Flight / Bug Diagnosis Header
- **Log verified:** `output_log-2026-12-06-guidebot-flight3.txt` (2,275,102 B, SHA-256 `9c127a6c…`, 26,226 lines) and `output_log-2026-12-05-guidebot-flight.txt` (1,931,826 B, SHA-256 `0bd6f15f…`); OLMod `live`, HEAD `b2320a5` (fix `77ea125` + verifier `b2320a5`, on top of Case E `ecf7817`).
- **Trigger anchor:** flight 3, line 14650: `[GuidebotBnodes] re-entry: bot inside seg 850 at (386.6, 54.9, 457.8) -- chain exit_to_room13 done, handing back to stock` — the bot handed back at the first inside tick, |v| = 13.3 m/s, wp 0 still 33 m away, velocity 57° off the waypoint.
- **Control check:** the Dec 5 room-46 re-entry (line 20785, seg 40) entered already aligned (dot 0.93, wp 3/6) and worked — the grace must not block that legitimate handoff. It doesn't: it releases there at tick 79.
- **Proven vs. Open:**
  - Proven: the old rule handed back at tick 0 with no motion condition met (both flight-3 episodes); the new rule delays the handoff to ~70 ticks (~0.6 s) until the bot is deeper and turned toward the chain; the room-46 case still releases promptly. Build clean (0 errors, 2 known warnings); DLL deployed and hash-verified; `.sp`/`.zip`/sidecar unchanged.
  - Open: the flight verdict is Jason's in the morning — whether the bot follows the room 13 chain to the west ledge without early re-entry at seg 850. Not proven until flown.

## What was deployed

- **New deployed DLL:** `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`
  - SHA-256: `6ad69513f3da77283a227aaf370456b86b42aa594b91a29e59cbce68d37b79e3`
  - Size: **2,114,560 B**
- **Backup of the previous live DLL** (`D:\covertd-prop-door-deploy-backup\guidebot-reentry-grace-2026-12-06\GameMod.dll`, new folder; the existing `guidebot-seg8-cased-fix-2026-12-06` backup was not touched):
  - SHA-256: `60fab0bc87f5b2dcf78536f891f23f793687d0e7d34813f1d9c8764f4d864a49`
  - Size: **2,112,000 B** — hash-verified equal to the live DLL before deploying.
- **`.sp` unchanged** (both locations): SHA-256 `c528cc22850a76342dc35f50b0b4a6325b0271c0619fb5266bd2a049cab1547e`
- **`.zip` unchanged** (both locations): SHA-256 `67a0a421a1f7173cd9195f6b0f8b123fa5756caeaf7df80162d48c66eb31ad7c`
- **Sidecar unchanged** (both locations): SHA-256 `3aa2c27a212a4e4c13462113fd42bf5ba400c83bbf842c4161d7eac9cc7bb1c7` (390 nodes / 1214 edges, 4 chains)

## The grace rule as implemented

File: `GameMod/GuidebotSteering.cs` (only file changed; 11 diff hunks, all inside the bnodes handoff region).

When the bot re-enters a segment while a bnodes chain is active, the chain does **not** hand back to stock on the first inside tick. It keeps steering the bot toward the chain's current waypoint until **both** of these hold:

1. The bot has been continuously inside a segment for **N = 70 consecutive ticks** (`kBNodeReentryGraceTicks`, line 679). If the bot bounces back outside during the grace, the counter resets (`re-entry grace reset`, line 3449) and the chain resumes its normal outside steering.
2. **And** the bot is **deeper than the mouth segment** (its current segment differs from the segment it re-entered in) **OR** has **advanced on the chain** (waypoint index past its entry index, **or** velocity aligned with the current waypoint at dot ≥ 0.7, `kBNodeReentryAlignDot`, line 680).

Fail-open: a **max hold of 300 ticks** (`kBNodeReentryGraceMaxTicks`, line 681, ~2.7 s) releases even if the motion conditions never fire, so a stuck bot is never pinned on the chain forever. General rule: no segment numbers, coordinates, or chain names in the code — it is a property of the handoff and applies to every chain (exit_to_room13, room13_to_exit, room 46, and any future chain). While the grace is active the latched chain stands (no re-selection, line 3480) and the DoPathFollow postfix keeps re-asserting the chain's aim.

### Why N = 70, why dot 0.7 (measured, not guessed)

- **Tick rate ~100–120/s**, measured two ways in flight 3: destination-change bursts of 101–121/s while the bot weaves, and ~0.01 s between per-tick bnodes lines at |v| ≈ 13 m/s. So 70 ticks ≈ 0.6 s (1.2 s at 60 Hz — still brief; the bot travels ~8 m inside in that time, mouth segment into the next).
- **Turn rate ~0.75–1.0°/tick** under chain steering, measured from both flight-3 chain episodes (heading −25° → −17° and −26° → −15° over the ~11-tick episodes, from 58° off the waypoint). The constant-speed turn model dφ/dt = −k·sin φ, using the slowest calibration, reaches dot 0.9 in ~60 ticks and dot 0.925 by tick 70 (faster calibration: 0.965). So 70 covers the turn with margin.
- **Align dot 0.7 (45.6°):** the bug case enters at dot 0.53 (flight 3, both episodes), so 0.7 requires real turning; the legitimate room-46 case enters at 0.93, already above it, so the grace does not block a good handoff.

### Code map (line numbers in the deployed source)

| Piece | Lines |
|---|---|
| Grace state fields + consts (N=70, dot 0.7, max 300) + justification comment | 639–687 (consts 679–681) |
| Re-entry branch: grace start / count-up, `inGrace` | 3390–3432 (`bool inGrace` 3402) |
| Grace reset when the bot bounces outside | 3440–3450 (log line 3449) |
| Latched chain stands during grace (no re-selection) | 3476–3480 |
| Release evaluation (after the advance loop, before the submode hold) | 3586–3624 |
| Per-tick `grace hold` log line | 3650 |
| `ResetBNodeGrace()` / `BNodeGraceAlignDot()` helpers; `ClearBNodeChain()` resets grace | 3693, 3710, 3736 |

### Exact log strings (what to watch for in the morning flight)

- **Grace holds (first inside tick):**
  `[GuidebotBnodes] re-entry: bot inside seg 850 at (386.6, 54.9, 457.8) -- chain exit_to_room13 grace holds (wp 0/15, entryDot=0.53) -- holding for 70 ticks`
- **Grace holding (one line per tick while held):**
  `[GuidebotBnodes] grace hold chain=exit_to_room13 wp=0/15 bot=(...) wp=(407.7, 48.9, 482.4) dist=... seg=850 tick=12/70 submode=GO_TO_SURFACE`
- **Grace releases (the handoff):**
  `[GuidebotBnodes] re-entry grace released: bot inside seg 107 at (...) -- chain exit_to_room13 done after 70 ticks (deeper=seg 850->107, advanced=no, aligned=dot=0.84) -- handing back to stock`
- **Grace resets (bot bounced back outside before release):**
  `[GuidebotBnodes] re-entry grace reset: bot outside again (was seg 850, 12 ticks) -- chain exit_to_room13 resumes`

## Verifier results

Verifier: `tools/verify_guidebot_reentry_grace.py` — runs the build itself (MSBuild Restore + Rebuild via `tools/build-guidebot-reentry-grace.bat`), then replays the flight logs. It measures the bot's **motion** (positions, velocities, segments, waypoint dots) from the logs, never the fix's own counter. Wall times come from the POS LOG 1 s samples with line-number interpolation; tick counts use the measured ~110/s rate.

- **Pre phase: 46 PASS, 0 FAIL** (build, built-DLL markers, source shape, git state, replay, sidecar, `.sp`/`.zip`, live DLL still the base, game not running).
- **Post phase: 26 PASS, 0 FAIL** (backup hash, deployed DLL == built DLL, all markers in the deployed DLL, `.sp`/`.zip`/sidecar unchanged, git state).

### Old-rule bug reproduction (flight 3, both episodes)

| Episode | Entry | Old-rule handoff |
|---|---|---|
| `exit_to_room13`, line 14650 | seg 850 at (386.6, 54.9, 457.8), \|v\| = 13.3 m/s, wp 0/15 at (407.7, 48.9, 482.4), dot **0.53** | tick 0, no motion condition met |
| `room13_to_exit`, line 21297 | seg 850 at (386.6, 54.8, 457.7), \|v\| = 12.0 m/s, wp 0/16 at (407.7, 48.8, 482.3), dot **0.55** | tick 0, no motion condition met |

### New-rule proof (same log replayed through the grace rule)

| Episode | Replay release | Motion at release |
|---|---|---|
| `exit_to_room13` | tick **73** (delay 0.67 s), line 14683, seg 107 | deeper (850 → 107) **and** aligned (dot **0.84**) |
| `room13_to_exit` | tick **70** (delay 0.64 s), line 21331, seg 110 | deeper (850 → 110); dot 0.50 at that sample (the velocity flickers through the 850/849 dogleg — the release comes via N + deeper, per the OR) |

Turn model (calibrated on the two chain-steered episodes): from the entry misalignment the bot reaches dot **0.925–0.962** by tick 70 (slow–fast calibration), ≥ 0.90 on the slowest calibration.

One honest note on the prompt's parenthetical: the bot does **not** advance past wp 0 before the grace release in this geometry — wp 0 is 33 m away and the bot passes it (IsPassed "beyond" test along the route direction) only at **tick ~480–483** on the trace, well after the release. That is why the rule is an OR: the release path here is N + deeper + velocity alignment, not waypoint advancement. The verifier checks the wp-0 pass as a consistency fact (it happens, at tick 483 and 480), not as the release path.

### Second case (Dec 5, room 46 — the grace must not block a good handoff)

Re-entry at seg 40, line 20785: entry dot **0.93**, wp **3/6** (already past wp 0), |v| = 15.8 m/s. The grace releases at **tick 79** (delay 0.72 s), seg 39, via deeper + advanced — not the 300-tick cap, not indefinitely delayed. The bot keeps advancing after release: **28.7 m in 3.0 s** (seg 1569 → 1613).

### Verification failures found and fixed during this job (verifier bugs, not build bugs)

1. The build-log warning count read the **Restore** block's `0 Warning(s)` instead of the Rebuild block's `2 Warning(s)` — fixed to take the last count. The build itself was clean throughout.
2. The probe-marker list named `HUDProbe`, which is in **neither** the live base DLL nor the built DLL (no such file/class — the 9 real probe files are CombinedProbe, DoorProbe, DoorProbe2, DoorProbe3, LiveLightProbe, MaybeFireProbe, MaybeFireFinalizer, ScreenProbe, SkyProbe, all present in both DLLs). Fixed the list to the real files.
3. The git-clean check flagged the verifier's own build-log regeneration and the untracked verifier file in pre phase — fixed with a phase-aware allowance; both are committed now.

No verifier or test tool was edited to make a check pass — the two failures above were wrong expectations in the new verifier, corrected against the on-disk evidence (live-DLL marker scan, build-log structure), and the full suite was re-run green afterwards (46/46 pre, 26/26 post).

## What changed

- `GameMod/GuidebotSteering.cs` only: the bnodes re-entry handoff (grace start/count, bounce reset, latched chain, release evaluation, grace log lines, two helpers, grace reset in `ClearBNodeChain`). 203 insertions, 18 deletions. The old instant handoff (`done, handing back to stock` on the first inside tick) is gone.
- New: `tools/build-guidebot-reentry-grace.bat` + `tools/build-guidebot-reentry-grace.log`, `tools/verify_guidebot_reentry_grace.py`.
- Build: clean — **0 errors**, 2 pre-existing warnings only (CS0162 unreachable code in GuidebotSteering.cs, CS0414 unused field in MPLevelSelect.cs). No new warnings.
- Deployed DLL only. Nothing else was deployed.

## What did NOT change

- Case D / Case E / HoldPortalLine / the seg-8 chute, the fire zone, the purple/reflection-probe fix, MaybeFire, the matcen-lights disable, the 9 diagnostic probe files (all still present in the deployed DLL — verified by marker scan), the converter, the editor, the sidecar, any `.sp`/`.zip`/level file.
- No other source file was modified; the diff from `ecf7817` to HEAD contains only the four grace files above. All commits preserved; nothing pushed. Commits on `live`: fix `77ea125`, verifier `b2320a5`, report (this file) next.
- The pre-existing untracked files (GameMod/HostageBillboard.cs, two reports, tools/__pycache__/, tools/verify_reflection_probe_fix.py) were left alone.

## Flight list for Jason in the morning (the report is the handoff — Jason flies it)

1. Release the GuideBot and command it to the key.
2. Watch it **pass seg 8 without stalling** (Case E, already flight-proven — this flight re-confirms it on the new DLL).
3. Watch it **exit through the forcefield door** and take the outside chain toward room 13.
4. Watch it **follow the room 13 chain to the west ledge WITHOUT re-entering early at seg 850** — the bot should stay on the chain past wp 0 before handing back. In the log, look for the grace lines: `re-entry: bot inside seg ... grace holds (wp 0/15, entryDot=...)`, then `grace hold ... tick=.../70` lines, then `re-entry grace released: ... done after 70 ticks (deeper=..., aligned=dot=...) -- handing back to stock`. The release should come ~0.6 s after re-entry, in a segment past 850, with the bot turned toward the waypoint — not on the first inside tick.
5. Watch the **room 46 chain still works** (same flight, on the way back or as a separate leg).
6. **Quit right after and launch nothing else** so the log is preserved.

Watch item (not a blocker): at the room-46 re-entry the chain steers toward wp 3 at y 71.5 for ~0.6 s, so the bot may ride a few metres higher than the Dec 5 line through segs 40/1543/39 before handing back. If it clips a ceiling there, that is the grace hold to look at — the log will show the `grace hold` lines with the waypoint and the tick count.

## Action Split Footer
- **You:** fly the list above in the morning (one flight, then quit — launch nothing else so the log is preserved). The verdict — bot reaches the room 13 west ledge without early re-entry — is yours, not this job's.
- **Coding agent:** nothing outstanding — the job is built, verified 46/46 pre + 26/26 post, deployed, and committed (fix `77ea125`, verifier `b2320a5`). Do not touch the DLL or the grace code until the flight verdict is in.
- **Muse:** I will verify the morning flight log against the grace lines above (hold at ~70 ticks, release reason, no early re-entry at seg 850) once Jason says it is flown.
