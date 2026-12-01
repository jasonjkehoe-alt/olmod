# White steam halve — fix report (Dec 1, 2026)

**Status:** BUILT + VERIFIED + STAGED ONLY. Do NOT deploy yet — Bob verifies
on disk and deploys. No push made (LOCAL ONLY).

## Flight / Bug Diagnosis Header

- **Log verified:** live DLL `6ae1ee39` (SHA-256 `85d5710b…`, latch correction,
  deployed Dec 1 ~16:32), live `.sp` `2e44b6f4` at BOTH locations,
  live poc windows `71dcc478` at BOTH locations — all certutil-verified
  before the job and again after staging; unchanged.
- **Trigger anchor:** Jason, Dec 1 ~16:42 — "1/2 the white steam again.
  there is to much." (Same message also confirmed the latch correction
  "worked and looked good" and asked to do the rest of the doors.)
- **Control check:** the black-steam doubling is the control — it is
  UNCHANGED by this job and still verifies (verifier §6 Part A: new
  black rate 20.0 == 2x poc-measured 10.0, cap 62 == 2x 31; expected
  log line `[BlackSteam] doubled: 4 …` still present in the built DLL).
  The white steam's pre-fix state was measured, not assumed: UnityPy
  dump of the LIVE poc `71dcc478` (MD5-verified download) shows
  `entity_mine_4` at rate 10.0 / cap 31 — back to full strength.
- **Proven vs. Open:**
  - Proven: white steam is back at rate 10.0 / cap 31 in the live poc
    (dumped Dec 1); the Nov 11/19/22 halvings were poc edits lost in
    rebuilds; the gate now halves white in the DLL (rate 10 -> 5,
    cap 31 -> 15); verifier 57/0, door-skin regression 47/47,
    harness 227/227, sign harness 62/62; staged DLL `bfaec733`.
  - Open: flight — whether the halved white reads as "half as much" to
    Jason's eye in the start area and fire room (the log line is the
    proof the gate fired; his eyeball is the second check).

## Why the white steam is back to full strength

The white steam was halved repeatedly as direct poc-bundle edits:
Nov 11 (rate 20 -> 10), Nov 19 (halved again), Nov 22 (rate 5.0 with
15 particles, then halved again to rate 2.5 with 7 particles). Those
were one-off poc edits, NOT a converter rule and NOT a DLL gate — so
every poc rebuild since has reverted them. The Nov 30 poc dump (live
poc `bb4d6f23`, UnityPy, in the black-steam report) proves it:
`entity_mine_4` white was back at rate 10.0 cap 31. Re-dumped Dec 1
against the current live poc `71dcc478` (the prop-door rebuild):
STILL rate 10.0 cap 31. That is why Jason sees too much white steam
again. This job puts the halving in the DLL gate (like the black
doubling) so it survives poc rebuilds. Do NOT edit the poc.

Poc-measured values, live poc `71dcc478` (UnityPy dump Dec 1,
`~/workspace/flight-video/live_poc_71dcc478`, MD5-verified):

| Prefab | maxNumParticles | rateOverTime | startColor min | startColor max |
|---|---|---|---|---|
| `entity_mine_7` (BLACK) | 31 | 10.0 | (0.04, 0.04, 0.04) | (0.08, 0.08, 0.08) |
| `entity_mine_4` (WHITE) | 31 | 10.0 | (0.75, 0.78, 0.82) | (0.92, 0.94, 0.96) |
| `entity_mine_3` (FLAME) | 90 | 45.0 | (1.0, 0.35, 0.05) | (1.0, 0.85, 0.15) |

Identical to the Nov 30 `bb4d6f23` dump — the prop-door poc rebuild
carried the same full-strength white values.

## What was built

`GameMod/BlackSteamDouble.cs`, in the door-skin-hook worktree
`D:\door-skin-hook-olmod-wt`, branch `door-skin-hook`, from HEAD
`c74ce74` (the live DLL `6ae1ee39` source — `git log` checked first;
every newer commit preserved; nothing reverted). Branch has no
upstream. **No push made.**

**The change:** the bright/white branch of the existing gate now
HALVES instead of skipping. Dark doubling and flame skip are
UNCHANGED; MISMATCH behaviour unchanged; retry behaviour (5 s window,
0.5 s interval, fail-open) unchanged.

- Bright (MIN RGB >= 0.75, `entity_mine_4` white): rate 10 -> 5 AND
  cap 31 -> 15 (`kWhiteNewRate = 5f`, `kWhiteNewMaxParticles = 15`).
  The cap is rounded DOWN (31 / 2 = 15.5 -> 15), the Nov 22 precedent
  of halving 15 particles to 7. Same cap-trap rule as the doubling,
  in reverse: rate 5 alone would leave ~17 alive (5 x 3.5 s mean
  lifetime), so the cap must halve with it — capped at 15 alive it is
  half the current 31.
- Dark (max RGB <= 0.2, `entity_mine_7` black): still DOUBLE
  (rate 10 -> 20, cap 31 -> 62). Unchanged.
- Flame-like (R >= 0.9 AND B <= 0.2, `entity_mine_3`): still counted
  separately as flame/other, never modified. Unchanged.
- Mine-named but matching none of the three colour signatures:
  still MISMATCH, logged and left alone, never doubled or halved.

**Log lines (the flight proof):**

- `[BlackSteam] doubled: 4 black mine particle system(s): rate 10 -> 20, maxParticles 31 -> 62.` (unchanged)
- `[BlackSteam] halved (white): 6 white mine particle system(s): rate 10 -> 5, maxParticles 31 -> 15.` (NEW — replaces the old `skipped (white, unchanged): 6` line)
- `[BlackSteam] skipped (flame/other, unchanged): 4 flame/other mine particle system(s).` (unchanged)
- `[BlackSteam] MISMATCH (not doubled): '…'` per anomaly, plus the
  `mismatched (not doubled): N system(s).` summary if N > 0 (unchanged)

**Expected counts, re-derived from the live `.sp` `2e44b6f4` + the D3
spewer census this job (not carried over):** doubled 4 / halved-white
6 / skipped-flame 4. Census: 4 BLACK / 6 WHITE, all 10 spewer D3
positions present as float32 triples in the live `.sp`;
`entity_mine_7` / `entity_mine_4` once each (prefab table);
`entity_mine_3` x4 (flame carriers). One count moved since Nov 30:
`entity_prop_n0000_mine` occurs **130** times in the live `.sp` (was
129) — the prop-door `.sp` added one, the mine-9 prop door entity
itself. It has no ParticleSystem, so it does not affect the scan
counts; the verifier's §6D expectation was updated to 130 with this
reason stated.

**Never touched:** pink fog, orange fog, grey fog, fire, black steam,
`startColor`, `startLifetime`, `startSpeed`, `startSize`, the shape,
the `.sp`, the poc, or the converter. White steam ONLY, as Jason
asked.

## Verifier

Extended `tools/verify_black_steam_double.py`: **57 PASS / 0 FAIL**
(three runs: run 1 was 50/1 — the single failure was the missing
staged DLL, expected on a first run, resolved by staging the built
DLL, NOT by changing the fix code or the verifier; runs 2 and 3 both
passed 57/0 with the identical built DLL hash, so the staged==built
check is sound). Logs: `D:\verify_white_steam_run1.log`,
`D:\verify_white_steam_run2.log`, `D:\verify_white_steam_run3.log`.

- §1 build: MSBuild Restore + Rebuild, Release — 0 errors, only the 2
  known warnings (CS0162, CS0414).
- §2 source: exactly two `rateOverTime` assignments (double + halve);
  `maxParticles` four times (2 assignments + 2 log literals);
  halved constants present (`kWhiteNewRate = 5f`,
  `kWhiteNewMaxParticles = 15`); doubling assignments inside the dark
  branch, halving assignments inside the bright branch (before the
  flame branch); halved-white log literal present; old skipped-white
  log line gone; no old-value assignment; no SetActive; no .sp / poc /
  converter references in code.
- §3 DLL strings + constants: no `mine_7` / `mine_4` strings (old
  name-gate gone); `mine` gate string present; doubled + halved-white
  + skipped-flame + MISMATCH log literals present; old skipped-white
  line absent; float32 constants 20.0 / 5.0 / 0.2 / 0.75 / 0.9 present;
  manager / postfix / retry type names present; HostageBillboard absent.
- §4 git scope vs baseline `c74ce74` (this job's starting HEAD): only
  `GameMod/BlackSteamDouble.cs`, `tools/verify_black_steam_double.py`,
  `tools/verify_door_skin_hook.py`, and (after this report is added)
  `docs/reports/white-steam-halve-2026-12-01.md`.
- §5 staged == built; live DLL / `.sp` / poc untouched (hashes below).
- §6 INDEPENDENT check: (A) new black values exactly 2x the
  poc-measured old values AND new white values exactly 1/2 (cap
  rounded down); (B) census 4 BLACK / 6 WHITE, all 10 positions in
  the live `.sp`, prefab refs 1 / 1; (C) expected log counts
  (doubled 4 / halved-white 6 / skipped-flame 4) match census + flame
  carriers; (D) THE GATE: runtime-name census (130) + the Python
  mirror of the classification predicate over the poc-measured colour
  ranges (both ends) and 8 edge cases — 14 cases, all correct,
  including the decisive discriminator (the flame's brightest draw,
  max RGB 1.0, classifies as flame, NOT white) — PLUS a control
  proving the OLD gate matches NOTHING on the runtime name.

**Disclosed verifier updates (spec changes, not pass-chasing):**
the black-steam verifier's baseline moved to `c74ce74` and its live
constants to the current live state (DLL `6ae1ee39`, `.sp` `2e44b6f4`,
poc `71dcc478`); §6D runtime-name expectation 129 -> 130 (prop-door
`.sp`, reason above); Part C counts now say halved-white 6 instead of
skipped-white 6. The door-skin regression verifier
(`tools/verify_door_skin_hook.py`) got the same live-constant move
(DLL `7ef89245` -> `6ae1ee39`, staging dir -> white-steam-halve),
its ALLOWED_DIFF gained this job's files, and its §2 byte-unchanged
guard exempts `BlackSteamDouble.cs` — this job's entire change is in
that file; the other three guarded files must still be byte-unchanged.

**Regression (same run):** door-skin verifier **47/47 PASS**
(log `D:\verify_white_steam_doorskin.log`); C# harness **227/227
PASS** on BOTH built and staged DLL (byte-identical output); sign
harness **62/62 PASS** on the new staged DLL
(`CustomMaterialCloneFix` intact). The door, latch (3.97 m), stripes,
and sign fixes are all unaffected by this change.

## Hashes (all verified before and after)

| Artifact | MD5 |
|---|---|
| Staged DLL `C:\Users\admin\staging\white-steam-halve\GameMod.dll` | `bfaec733255a0815f1af8abc4f266457` |
| Staged DLL SHA-256 | `e800342e0aaaef8c30d02c23dbe2711e40bc37fc7a0bf34a1e6eea0d37615985` |
| Staged DLL size | 2,002,944 B |
| Live DLL (latch correction, untouched) | `6ae1ee396388f9dd32a20cdefe8c1faa` |
| Live `.sp` ProgramData + DLC (untouched) | `2e44b6f40668d15b1523b06908858c5c` |
| Live poc windows ProgramData + DLC (untouched) | `71dcc4786486768010e6ffb2baf06a29` |
| Live zip ProgramData + DLC (untouched) | `31cec28d11753e04e722cac34d076cc3` |

## Commits (local only, no push)

- (this job — `GameMod/BlackSteamDouble.cs`, `tools/verify_black_steam_double.py`,
  `tools/verify_door_skin_hook.py`, this report — on branch
  `door-skin-hook`, on top of `c74ce74`; see the commit log for its hash.)

## Flight check (Jason, after Bob deploys)

- **Start area (room 27):** the two white steam pipes spray **half as
  much white steam** — visibly thinner/shorter plume than before.
- **Fire room (room 45):** the four white steam pipes spray **half as
  much white steam**.
- **Black steam unchanged:** room 25 south door + room 36 north door
  pipes still spray twice as much black smoke (the Nov 30 doubling).
- **Flames unchanged:** the four fire-room flame jets look exactly as
  before (they were never the target).
- Log must show `[BlackSteam] halved (white): 6 …` AND
  `[BlackSteam] doubled: 4 …` AND
  `[BlackSteam] skipped (flame/other, unchanged): 4 …`. **The log
  lines are the proof the gate works; Jason's eyeball is the second
  check, not the first.** If the flight shows no visible change
  despite the log saying 6 halved, re-check `maxParticles` first —
  that is the known trap (and the reason the cap halves with the rate).

## Action Split Footer

- **You:** Nothing until Bob deploys. Then fly it: start area + fire
  room (white steam half as thick); room 25 + room 36 (black steam
  still doubled); flames unchanged.
- **Coding agent:** Done — DLL-only job, staged only, no push. Do not
  touch the `.sp`, the poc, or the converter. Do not change only the
  rate — the cap must change with it or the halving will not be exact.
- **Muse:** Verify the staged DLL on disk (verifier output + the gate
  strings + the poc colour values + the live `.sp` `2e44b6f4` and poc
  `71dcc478` hashes unchanged), deploy it DLL-only to `olmod-0.5.14`
  when the slot opens, back up the outgoing DLL (`6ae1ee39`), and hand
  Jason the flight check above. The flight log MUST show
  `halved (white): 6` + `doubled: 4` + `skipped (flame/other): 4` —
  that is the proof; if it shows the old `skipped (white, unchanged)`
  line instead, the deployed DLL is the old one.
