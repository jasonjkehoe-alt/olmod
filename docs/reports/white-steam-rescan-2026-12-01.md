# White steam re-scan — DLL job report (Dec 1, 2026)

**STAGE ONLY. Nothing deployed; live is untouched (DLL `a47c45d6`, `.sp` `24d7ba46`, poc windows `7b107853`, zip `2404faef`).**

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-12-01_doors-stuck.txt` (Dec 1 ~17:07 flight, live DLL `63115940` + live `.sp` `4602311a`): `[BlackSteam] doubled: 4, halved (white): 2, skipped (flame): 4` — halved should be 6. 0 NREs, 0 Exceptions.
- **Trigger anchor:** Jason, Dec 1 ~17:15 (flight observation): "Is only the white steam at the beginning." The cause was proven by the ALIEN2 investigation (`alien2-doors-stuck-open-2026-12-01.md` §7) by code reading + log.
- **Control check:** the gate works where systems exist at load — in the same flight the start-area whites (2, room 27) were halved, black steam doubled 4, flames skipped 4. The failure is only for systems in chunks unloaded at spawn.
- **Proven vs. Open:**
  - PROVEN: the gate was one-shot at `StartLevel` — if the first scan found ANY mine system it returned and never looked again; the 5 s retry only exists when ZERO systems are found. The fire-room whites (4, room 45) live in a chunk unloaded at spawn, so they were never scanned and stay at rate 10 / cap 31 (full strength).
  - PROVEN: the fix catches them — periodic re-scan + instance-ID registry + cumulative totals (verifier §7 three-scan simulation + harness Part 5, below).
  - OPEN: nothing for this job. The flight check is owed (see below).

## The bug (proven by code + log)

`GameMod/BlackSteamDouble.cs` (before this job): `BlackSteamDoubleManager.Start()` called `ScanAndApply()` once; on any mine system found it returned immediately. The retry behaviour (`BlackSteamDoubleRetryBehaviour`, 5.0 s window, 0.5 s interval) is only created when the first scan finds ZERO mine systems. The start-area mine systems (rooms 25/27) exist at load, so the first scan succeeded and the gate never looked again — the fire-room chunk (room 45) loads only when Jason flies there, minutes later. Log proof: a single batch of `[BlackSteam]` lines, no retry lines, `halved (white): 2`.

## The change (`GameMod/BlackSteamDouble.cs` only)

Line numbers are the committed file's (`git show HEAD:GameMod/BlackSteamDouble.cs`, branch `door-skin-hook`).

- **Periodic re-scan (the fix):** `BlackSteamDoubleRescanBehaviour` (L461–477, `kRescanIntervalSeconds = 5.0f`, L463) — a `MonoBehaviour` that calls `ScanAndApply(true)` every 5 s for the whole level. Started by `StartRescan()` (L221–231) after the first scan (L192–195) or after a successful retry (L434–439, which now also destroys the whole retry GameObject instead of just the component). The re-scan GameObject takes the manager slot, so the next `StartLevel` destroys it with the old manager. Uses wall-clock time (`realtimeSinceStartup`), like the retry. Fail-open: if it never runs, the first-scan systems are still fixed.
- **Idempotency, layer 1 — instance-ID registry:** `s_processedIds` (`HashSet<int>`, L138). `ScanAndApply` claims every mine-named system on first sight via `ClaimSystemId(s_processedIds, ps.GetInstanceID())` (L300; pure helper L235–245, harness-tested) and skips claimed IDs forever after — never modified, never re-counted. Keyed by instance ID, never by name: all spewers share the runtime name `entity_prop_n0000_mine`. A chunk that unloads and reloads creates NEW instances with new IDs, so its systems are (correctly) processed again — they are back at their poc defaults. `Start()` clears the set and the totals (L182–186) on every level load.
- **Idempotency, layer 2 — value check:** `IsAlreadyAtTarget(isDark, isBright, curRate, curCap)` (L251–261, pure, harness-tested). Called at L322–328 with `ps.emission.rateOverTime.constant` and `(int)ps.main.maxParticles`: a dark system already at (20, 62) or a bright system already at (5, 15) counts as already done. A half-state (rate changed, cap not, or vice versa) is NOT done and still gets the full fix. Flames / mismatches are never "already done" (the gate never modifies them).
- **Cumulative totals:** `s_totalDoubled` / `s_totalHalvedWhite` / `s_totalSkippedFlame` / `s_totalMismatched` (L142–145), incremented only for newly processed systems. The three summary lines now print the cumulative totals (L398–407), so the log's last summary is the whole level (doubled 4 / halved-white 6 / skipped-flame 4), not one scan.
- **Re-scan log line:** `ScanAndApply(bool isRescan)` (L274). When a re-scan catches new systems it logs one line (L390–395): `[BlackSteam] re-scan: <new> black doubled, <new> white halved, <new> flame skipped (late chunk load); totals doubled: <D>, halved (white): <H>, skipped (flame): <F>, mismatched: <M>.` When a re-scan finds nothing new it logs nothing (silent). The first scan / retry keep the existing three summary lines, unchanged in shape.
- **Unchanged:** the classification (dark → double, bright/MIN-RGB≥0.75 → halve, flame-like → skip, else MISMATCH), the values (black 10→20 / 31→62, white 10→5 / 31→15), the retry behaviour's window/interval, the door mirror, the skin counts, the sign fix. The poc was NOT edited.

## Idempotency proof (two independent checks)

- **Verifier §7 (three-scan simulation, Python mirror of the registry + counters):** scan 1 (start area only) totals doubled 4 / halved 2 / skipped 4 — exactly the Dec 1 ~17:07 flight log; scan 2 (fire-room whites appear with new instance IDs) catches exactly 4 new whites, re-counts nothing old — cumulative halved (white): 6; scan 3 finds nothing new, totals stay 4 / 6 / 4, re-scan silent; all 14 systems acted on exactly once; halved IDs are exactly the 2 start-area + 4 fire-room whites. Old-gate control (one-shot, scan 1 only) reproduces the flight log (halved: 2) — the bug, reproduced. `IsAlreadyAtTarget` mirror: 11/11 cases (already-doubled, already-halved, half-states, flame, mismatch).
- **Harness Part 5 (real compiled DLL, reflection):** `ClaimSystemId` — first claim succeeds, second claim of the same ID fails, a different ID succeeds; `IsAlreadyAtTarget` — dark (20, 62) done / (10, 31) and (20, 31) not, bright (5, 15) done / (10, 31) and (5, 31) not, non-dark/non-bright never done; two-scan sequence through the real `ClaimSystemId` — scan 1 claims all 10 start-area systems, scan 2 claims 0 old + exactly the 4 late whites, scan 3 claims nothing, 14 claimed in total.

## Verification (all on DarkCort, Dec 1 ~17:35)

- **Black-steam verifier `tools/verify_black_steam_double.py`: PASS 69/69, FAIL 0.** §1 MSBuild Restore + Rebuild rc=0, no errors, warnings only CS0162/CS0414. §2 source markers (incl. the new re-scan markers; `rateOverTime` 3×, `maxParticles` 5× — the +1 each is the `IsAlreadyAtTarget` call-site read, not a third assignment). §3 DLL strings (incl. `BlackSteamDoubleRescanBehaviour`, `ClaimSystemId`, `IsAlreadyAtTarget`, `StartRescan`, `[BlackSteam] re-scan: `). §4 git scope vs baseline `de1ff18` — only the 4 job files. §5 staged == built, live untouched. §6 independent (poc values 2×/½, census 4 BLACK / 6 WHITE, all 10 spewer positions in the live `.sp`, runtime name ×132, gate predicate 14/14). §7 re-scan simulation (above).
- **Door-skin verifier `tools/verify_door_skin_hook.py`: PASS 65/65, FAIL 0.** Harness `tools/verify_door_skin_hook_harness.cs` **333/333** on BOTH the built and staged DLLs (byte-identical output; was 322, +11 new Part 5 checks). Sign-clone regression harness **62/62** on the new staged DLL (`CustomMaterialCloneFix` intact). `BlackSteamDouble.cs` is exempt from that verifier's byte-unchanged guard by design (the white-steam job's file).
- **MSBuild clean** (only CS0162/CS0414 warnings acceptable) — confirmed by both verifiers' §1.
- **Disclosed verifier updates** (never edit a verifier to make it pass — these are spec changes, stated here): black-steam verifier baseline `c74ce74` → `de1ff18`, live constants → DLL `a47c45d6` / `.sp` `24d7ba46` / poc `7b107853` (all verified on disk by certutil before this job ran), §6 Part D runtime-name count 130 → 132 (was 130 in `2e44b6f4`; +1 second Covert D prop in `4602311a`, verified 131; +1 Covert 1 room-22 prop in `24d7ba46`, verified 132 — prop-door entities have no ParticleSystem and do not affect scan counts), §2 counts 2→3 / 4→5 (the `IsAlreadyAtTarget` read), new §7, `--dll` default → the new staging dir; door-skin verifier live constants → `a47c45d6` / `24d7ba46` (+ SHA-256 `8878259f…`), staging dir → `white-steam-rescan`, allowed-diff + the new report. NOTE: the standalone sign verifier (`D:\sign-custom-mat-clone-wt`, a different branch) was NOT updated — its live constants are stale from months of deploys; its §2 byte-unchanged check on its own worktree still passes, and the sign harness 62/62 on the new DLL is the sanctioned sign check (door-skin verifier §6).

## Staged artifacts (hashes verified with certutil)

- `C:\Users\admin\staging\white-steam-rescan\GameMod.dll` — MD5 `14686a3ec92ea1d6a146fedc1b23efa3`, SHA-256 `15bff95da803f45658293e214903ba23319a0a37cd7d2be7c4e13e52a5ab26d6`, 2,012,160 B. Built DLL == staged DLL (verifier §5).
- **Live untouched, verified after the job:** DLL `a47c45d6`, `.sp` `24d7ba46` at BOTH locations, poc windows `7b107853` at BOTH, zip `2404faef` at BOTH.
- Commit: on branch `door-skin-hook`, LOCAL ONLY, never pushed (see git log).

## Flight check (for after deploy)

- Start area (room 27, 2 white pipes): white steam visibly half as thick — as in the last flight.
- Fire room (room 45, 4 white pipes): white steam half as thick AFTER reaching the fire room (the re-scan catches them within ~5 s of the chunk loading) — this is the fix; in the last flight they were full strength.
- Log must show: first-scan summary `halved (white): 2`, then a `[BlackSteam] re-scan: 4 white halved ... totals doubled: 4, halved (white): 6, skipped (flame): 4` line; `doubled: 4` (black steam still doubled at rooms 25/36); flames unchanged; 0 NREs; stay past 30 s.
- Note: the re-scan line appears only when the fire-room chunk loads — if Jason never goes to the fire room, only the first-scan summary appears (correct: nothing late was caught).

## Action Split Footer

- **You:** fly it when ready — start area first (white steam half), then the fire room (white steam half there too, after ~5 s). I'll pull the log after and check for the re-scan line + halved (white): 6 total.
- **Coding agent:** nothing outstanding on this job. (If the flight shows the fire-room whites still full strength after 5 s in the room, the next step is a chunk-load hook instead of the 5 s poll — do NOT change the gate until that flight exists.)
- **Muse:** I will verify the staged DLL hash on disk before any deploy (staged `14686a3e…`), deploy DLL-only (no `.sp`, no poc, no zip change — this job touches no level data), and hand Jason the flight check above.
