# Black steam gate fix — fix report (Nov 30, 2026)

**Status:** BUILT + VERIFIED + STAGED ONLY. Do NOT deploy yet — Bob verifies
on disk and deploys. No push made (LOCAL ONLY).

**Jason's original request (Nov 29 ~22:53):** "double the black [steam]
coming from the steam pipes — there's white but there's also black, in two
areas above doors. I want that just to be doubled, the amount that it's
spraying out. Remember, it's only the black."

## Why: the first build never fired in flight

Flight log `~/workspace/flight-video/output_log_2026-11-30_flight.txt`
(Jason flew Nov 30 ~07:30, KeyAcquired at 186.99 s, 0 NREs) has exactly
two `[BlackSteam]` lines and NO `[BlackSteam] doubled: 4 …` line:

- `[BlackSteam] no mine particle systems on first scan; retrying for a few seconds.`
- `[BlackSteam] no mine particle systems in the scene (not D3 L1); manager not started.`

**The fix never applied in flight — the black steam Jason saw was the
UNCHANGED steam (rate 10, cap 31).** Jason said it "looked great", but it
was not doubled; his eyeball does not override the log.

## Root cause (Bob verified on disk)

The first build's scan gated on the runtime GameObject name containing
`mine_7` (black) or `mine_4` (white), assuming Unity names the instance
`entity_mine_7` / `entity_mine_7(Clone)`. That assumption is WRONG. Byte
counts in the live `.sp` (`5884ce64`, re-verified this job):

| String in the live `.sp` | Count | Meaning |
|---|---|---|
| `entity_prop_n0000_mine` | **129** | the entity name the `.sp` uses for the spewer GameObjects |
| `mine_7` | 1 | prefab table only, NOT a GameObject name |
| `mine_4` | 1 | prefab table only, NOT a GameObject name |
| `mine_3` | 4 | flame prefab refs (corroborates 4 flame carriers) |
| `entity_mine_7` / `entity_mine_4` | 1 each | prefab table only |
| `entity_mine_3` | 4 | flame prefab refs |

The runtime GameObjects are named `entity_prop_n0000_mine` — the `.sp`
selects the prefab by `properties.index` ("7" black / "4" white / "3"
flame), which is a property, not part of the name. So `n.Contains("mine_7")`
and `n.Contains("mine_4")` NEVER matched, the scan found zero mine
systems, the retry found zero, and the manager gave up. The first build's
verifier §6 could not catch this — it checked the `.sp` and the census,
never the runtime GameObject names. That is the verification gap this job
closes (new §6 Part D).

## Poc-measured startColors (live poc bb4d6f23, UnityPy dump)

Dump script `~/workspace/flight-video/black-steam-gate-fix-work/dump_mine_colors2.py`
(run Nov 30 against the local copy `live_poc_bb4d6f23`, MD5-verified
`bb4d6f23`). All three are `minMaxState: 2` (random between two colours).

| Prefab | maxNumParticles | rateOverTime | startColor min | startColor max |
|---|---|---|---|---|
| `entity_mine_7` (BLACK) | 31 | 10.0 | (0.04, 0.04, 0.04) | (0.08, 0.08, 0.08) |
| `entity_mine_4` (WHITE) | 31 | 10.0 | (0.75, 0.78, 0.82) | (0.92, 0.94, 0.96) |
| `entity_mine_3` (FLAME) | 90 | 45.0 | (1.0, 0.35, 0.05) | (1.0, 0.85, 0.15) |

**The separation is clean (no guessing needed):**
- Black: max RGB ≤ 0.08 → passes the dark test (max ≤ 0.2).
- White: min RGB ≥ 0.75 (R channel min is exactly 0.75) → passes the
  MIN-RGB bright test (min ≥ 0.75).
- Flame: min RGB = 0.05–0.15 (B channel) → fails the bright test by a
  wide margin (0.60); max RGB = 1.0 → fails the dark test. Flame is
  orange: R is always 1.0, B is 0.05–0.15.
- The decisive discriminator: the flame's BRIGHTEST draw (1.0, 0.85,
  0.15) has max RGB 1.0 — under the OLD max-based bright test
  (max ≥ 0.75) it would have counted as WHITE. Under the MIN test it
  is flame. That is why white uses MIN RGB, not max.

The classification is the same whichever end (or draw) of the
random-between-two-colours range `main.startColor.color` returns: every
threshold below holds for the min corner, the max corner, and any draw
in between (verified: the §6D mirror runs both corners for each prefab).

## What was built

`GameMod/BlackSteamDouble.cs`, in a fresh worktree
`D:\black-steam-gate-fix-wt`, branch `black-steam-gate-fix`, from the
sign-shader-probe HEAD `4e333f2` (`git log` checked first; every newer
commit preserved; nothing reverted). Branch has no upstream.
**No push made.**

**Gate (fixed):** the scan matches GameObject names containing `mine`
(the runtime name `entity_prop_n0000_mine`) and separates the three mine
prefabs by `startColor` only:
- dark (max RGB ≤ 0.2) → **DOUBLE** (rate 10 → 20 AND cap 31 → 62).
- bright (MIN RGB ≥ 0.75) → count as skipped white, never modify.
- flame-like (R ≥ 0.9 AND B ≤ 0.2) → count separately as
  flame/other, never modify.
- mine-named but matching none of the three → MISMATCH, logged and
  left alone, never doubled.

The doubling itself is UNCHANGED (both fields, black only — the cap trap
still applies). Never touched: `startColor`, `startLifetime`,
`startSpeed`, `startSize`, the shape, white steam, flames, the `.sp`,
the poc, or the converter. The retry behaviour is unchanged (5 s window,
0.5 s interval, fail-open). The old `mine_7` / `mine_4` name-gate is gone
from the code entirely — `mine_7` / `mine_4` now appear only in `//`
comments (the header documents the old gate as the bug); the built DLL
contains neither string.

**Log lines (same prefixes so the flight log is comparable, nouns now
accurate to what the code knows):**
- `[BlackSteam] doubled: 4 black mine particle system(s): rate 10 -> 20, maxParticles 31 -> 62.`
- `[BlackSteam] skipped (white, unchanged): 6 white mine particle system(s).`
- `[BlackSteam] skipped (flame/other, unchanged): 4 flame/other mine particle system(s).`
- `[BlackSteam] MISMATCH (not doubled): '<name>' isDark=… isBright=… isFlameLike=… startColor=(…)` (per system, only for anomalies)
- `[BlackSteam] mismatched (not doubled): N system(s).` (summary, only if N > 0)

## Base

OLMod repo, fresh worktree `D:\black-steam-gate-fix-wt`, branch
`black-steam-gate-fix`, from the sign-shader-probe HEAD `4e333f2`
(on top of black-steam `cf9dd28`, on top of seg-87 `1bc6294`). `git log`
checked first; every newer commit preserved; nothing reverted. Branch
has no upstream. **No push made.**

## Verifier

Extended `tools/verify_black_steam_double.py` (same style as the first
build's): **51 PASS / 0 FAIL** — log at
`C:\Users\admin\staging\black-steam-gate-fix\verify_black_steam_double.log`
(third confirming run:
`verify_black_steam_double_run3.log`, also 51/0, same built-DLL hash).

- §1 build: MSBuild Restore + Rebuild, Release — 0 errors, only the 2
  known warnings (CS0162, CS0414).
- §2 source (17 checks): header documents the runtime name
  `entity_prop_n0000_mine`; NO `mine_7` / `mine_4` in code (comment-
  stripped); exactly one `Contains("mine")`; `Mathf.Min` present (white
  is MIN RGB); dark/bright/flame-like variables present; threshold
  constants in source equal the verifier's (0.2 / 0.75 / 0.9 / 0.2 —
  this closes the mirror-divergence gap for §6D); exactly one
  `rateOverTime` assignment, `maxParticles` twice (assignment + log);
  doubled constants `kNewRate = 20f`, `kNewMaxParticles = 62`; both
  doubling assignments inside the dark branch, before the bright
  branch; flame branch after the bright branch (dark → bright →
  flame → mismatch); all three log literals present; no old-value
  assignment; no SetActive; no .sp / poc / converter references.
- §3 DLL strings: NO `mine_7` / `mine_4` strings in the DLL (old
  name-gate gone); `mine` gate string present; doubled + skipped-white
  + skipped-flame + MISMATCH log literals present; float32 constants
  20.0 / 0.2 / 0.75 / 0.9 present; manager / postfix / retry type
  names present; HostageBillboard absent.
- §4 git scope vs baseline `4e333f2`: only `GameMod/BlackSteamDouble.cs`
  and `tools/verify_black_steam_double.py` (report added by the second
  commit, also allowed).
- §5 staged == built; live DLL / `.sp` / poc untouched (hashes below).
- §6 INDEPENDENT check: (A) new values exactly 2× the poc-measured old
  values; (B) census 4 BLACK / 6 WHITE, all 10 spewer D3 positions in
  the `.sp`, `entity_mine_7` / `entity_mine_4` once each; (C) expected
  log counts (doubled 4 / skipped-white 6 / skipped-flame 4) match
  census + flame carriers; (D) **THE GATE**: `.sp` runtime-name census
  (`entity_prop_n0000_mine` ×129, `mine_7`/`mine_4` ×1 each,
  `mine_3` ×4) PLUS a Python mirror of the classification predicate
  run against the poc-measured colour ranges (both ends) and 8 edge
  cases — 14 cases, all correct — PLUS a control proving the OLD gate
  matches NOTHING on the runtime name (the bug, reproduced).

Three verifier runs: run 1 was 44/1 — the single failure was the
missing staged DLL (expected on a first run; it did not exist yet). It
was resolved by staging the built DLL, NOT by changing the fix code or
the verifier. Runs 2 and 3 both passed 51/0 with the identical built
DLL hash, so the staged==built check is sound.

## Hashes (all verified before and after)

| Artifact | MD5 |
|---|---|
| Staged DLL `C:\Users\admin\staging\black-steam-gate-fix\GameMod.dll` | `6a5427e1f1446ed39bf8f9bcb7d8422e` |
| Staged DLL SHA-256 | `1a6f2f2edfb5d4193256bbe18eff9569eafabba287882f3445ae463fec1d52a7` |
| Live DLL (sign-shader-probe, untouched) | `a64cdb0eb968206f410fee8a811b9d7f` |
| Live `.sp` ProgramData + DLC (untouched) | `5884ce649e5a28706068d706c31b577e` |
| Live poc windows ProgramData + DLC (untouched) | `bb4d6f235b6c64991f0946eef68bec5a` |

Note: the first build's staged DLL was `7b9b20b1` (same doubling, old
gate). This build's staged DLL is `6a5427e1` — same doubling, fixed
gate. The live DLL is still the shader-probe `a64cdb0e` (which contains
the OLD black-steam gate); deploying this build supersedes it.

## Commits (local only, no push)

- `6da4f45` — Black steam gate fix: code + verifier (51/0 PASS, staged
  DLL `6a5427e1`, staged only), on top of `4e333f2`.
- (this report, committed in the same branch — see the commit log for
  its hash.)

## Flight check (Jason, after Bob deploys)

- **Room 25 south door** (the ribbed tube, south end): the two
  black-steam pipes flanking the door spray **twice as much black
  smoke** — visibly denser/longer plume. (Last flight this was the
  UNCHANGED steam; the difference should now be visible.)
- **Room 36 north door** (the second ribbed tube, north end): the two
  black-steam pipes flanking the door spray **twice as much black
  smoke**.
- **White steam unchanged:** the start area (room 27, two white pipes)
  and the fire room (room 45, four white pipes) look exactly as before.
- **Flames unchanged:** the four fire-room flame jets look exactly as
  before (they were never the target).
- Log must show `[BlackSteam] doubled: 4 …` and
  `[BlackSteam] skipped (white, unchanged): 6 …` and
  `[BlackSteam] skipped (flame/other, unchanged): 4 …`. **The log
  lines are the proof the gate works; Jason's eyeball is the second
  check, not the first.** If the flight shows no visible change despite
  the log saying 4 doubled, re-check `maxParticles` first — that is
  the known trap.

## Action Split Footer

- **You:** Nothing until Bob deploys. Then fly it: room 25 south door +
  room 36 north door (black steam twice as thick — this time for real);
  start area + fire room (white steam unchanged); flames unchanged.
- **Coding agent:** Done — DLL-only job, staged only, no push. Do not
  touch the `.sp`, the poc, or the converter. Do not change only the
  rate — the cap must change with it or the flight will show nothing.
- **Muse:** Verify the staged DLL on disk (verifier output + the gate
  strings + the poc colour values + the `.sp` `5884ce64` and poc
  `bb4d6f23` hashes unchanged), deploy it DLL-only to `olmod-0.5.14`
  when the slot opens, back up the outgoing DLL (`a64cdb0e`), and hand
  Jason the flight check above. The flight log MUST show
  `doubled: 4` + `skipped (white): 6` + `skipped (flame/other): 4` —
  that is the proof; if it shows the old "no mine particle systems"
  lines instead, the gate is still wrong.
