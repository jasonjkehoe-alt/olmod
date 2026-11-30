# Black steam double — fix report (Nov 29, 2026)

**Status:** BUILT + VERIFIED + STAGED ONLY. Do NOT deploy yet — Bob verifies
on disk and deploys. No push made (LOCAL ONLY).

**Jason's request (Nov 29 ~22:53):** "double the black [steam] coming from
the steam pipes — there's white but there's also black, in two areas above
doors. I want that just to be doubled, the amount that it's spraying out.
Remember, it's only the black."

## What was built

New DLL manager `GameMod/BlackSteamDouble.cs` (added to
`GameMod/GameMod.csproj` after `Room79PokeFix.cs`), same pattern as
`Room79PokeFixManager`: a Harmony postfix on `GameplayManager.StartLevel`
calls `BlackSteamDoubleManager.Start()`, which scans every
`ParticleSystem` in the scene once at level load.

**Gate (black only):** runtime GameObject name contains `mine_7`
(`entity_mine_7` / `entity_mine_7(Clone)`) AND `main.startColor.color`
is dark (max RGB ≤ 0.2 — black smoke max 0.08, white steam min 0.82 on
the max channel). A system passing one gate but not the other is logged
as a MISMATCH and left alone, never doubled.

**The doubling (both fields — the cap trap):** for each black system,
`emission.rateOverTime = 20f` (was 10.0/s) AND `main.maxParticles = 62`
(was 31). The system is already saturated at 31 alive particles
(10/s × mean lifetime 3.5 s ≈ 35, capped at 31), so the rate alone
would show NO visible change; both fields must change together.
Equilibrium with the fix ≈ 70, capped at 62 alive — 2× the current 31.

**White control (untouched):** name contains `mine_4` AND a bright
startColor (max RGB ≥ 0.75) is counted and logged as skipped, never
modified. Nothing else is touched — not `startColor`, `startLifetime`,
`startSpeed`, `startSize`, or the shape; not the `.sp`, the poc, or the
converter. Fail-open: any exception logs and leaves the particle
systems as they are. If the first scan finds no mine system at all, it
retries for 5 s (same as Room79PokeFixManager) before concluding the
level is not D3 L1.

**Log lines (runtime proof):**
- `[BlackSteam] doubled: 4 mine_7 particle system(s): rate 10 -> 20, maxParticles 31 -> 62.`
- `[BlackSteam] skipped (white, unchanged): 6 mine_4 particle system(s).`

## Base

OLMod repo, fresh worktree `D:\black-steam-double-wt`, branch
`black-steam-double`, from the seg-87 fix HEAD `1bc6294`
(`guidebot-seg87-fix`, on top of matcen-washout-fix `8a9f81d`). `git log`
checked first; every newer commit preserved; nothing reverted. Branch
has no upstream. **No push made.**

## Verifier

New `tools/verify_black_steam_double.py` (same style as
`verify_room79_poke_fix.py`): **36 PASS / 0 FAIL** — log at
`C:\Users\admin\staging\black-steam-double\verify_black_steam_double.log`.

- §1 build: MSBuild Restore + Rebuild, Release — 0 errors, only the 2
  known warnings (CS0162 GuidebotSteering.cs, CS0414 MPLevelSelect.cs).
- §2 source: `mine_7`/`mine_4` each exactly twice (gate + log); exactly
  one `rateOverTime` assignment and it sits inside the black branch,
  before the white branch; doubled constants `kNewRate = 20f`,
  `kNewMaxParticles = 62`; no old-value assignment; no SetActive; no
  `.sp` / poc / converter references.
- §3 DLL bytes: `mine_7`/`mine_4` each exactly twice as UTF-16LE; the
  doubled + skipped log literals present (with the 10->20 / 31->62
  values); float32 20.0 present; manager/postfix/retry type names
  present; HostageBillboard absent (clean worktree build).
- §4 git scope vs baseline `1bc6294`: only `GameMod/BlackSteamDouble.cs`,
  `GameMod/GameMod.csproj`, `tools/verify_black_steam_double.py`.
- §5 staged == built; live DLL / `.sp` / poc untouched (hashes below).
- §6 INDEPENDENT check: (A) new values are exactly 2× the poc-measured
  old values (rate 10.0, cap 31 — UnityPy dump of the live poc
  `bb4d6f23` in the investigation, not the fix's own claims); (B) the
  live `.sp` + the D3 spewer census (`C:\Users\admin\spewer_census.json`):
  all 10 spewer D3 positions present as float32 triples in the live
  `.sp`, 4 BLACK / 6 WHITE, `entity_mine_7` / `entity_mine_4` each
  referenced exactly once; (C) the expected log counts (doubled 4 /
  skipped-white 6) equal the census counts — the gate's 4/6 comes from
  D3 data, not from the fix.

Two verifier runs: the first run (29/1) failed only on the missing
staged DLL (expected — it did not exist yet) and exposed a bug in the
verifier itself (§3 read the staged path instead of the freshly built
DLL, crashing on a first run with no staged copy). The verifier was
fixed to check the built DLL in §3 (§5 still compares staged vs
built); the fix code was NOT changed to make anything pass. The second
run passed 36/0, and a third logged run confirmed 36/0.

## Hashes (all verified before and after)

| Artifact | MD5 |
|---|---|
| Staged DLL `C:\Users\admin\staging\black-steam-double\GameMod.dll` | `7b9b20b1e4236fb3d9cf928d85c39caf` |
| Staged DLL SHA-256 | `1b11b4d4e2028390d6eedfd071620099d7ab6fce6b57b75926b380d80b764661` |
| Live DLL (seg-87 fix, untouched) | `03a6f0fabed736fe02c584effbd2ee6e` |
| Live `.sp` ProgramData + DLC (untouched) | `5884ce649e5a28706068d706c31b577e` |
| Live poc windows ProgramData + DLC (untouched) | `bb4d6f235b6c64991f0946eef68bec5a` |

Note: a clean-worktree baseline rebuild (before the fix) hashes
`c44fe579`, not the live `03a6f0fa` — the two builds came from
different worktree paths, which are embedded in the DLL. Rebuilds
within the same worktree are byte-identical (verified: two consecutive
rebuilds both `c44fe579` before the fix, both `7b9b20b1` after it), so
the §5 staged==built check is sound.

## Commits (local only, no push)

- `c98e983` — Black steam double: code + verifier (36/0 PASS, staged
  DLL `7b9b20b1`, staged only), on top of `1bc6294`.
- (this report, committed in the same branch — see the commit log for
  its hash.)

## Flight check (Jason, after Bob deploys)

- **Room 25 south door** (the ribbed tube, south end): the two
  black-steam pipes flanking the door spray **twice as much black
  smoke** — visibly denser/longer plume.
- **Room 36 north door** (the second ribbed tube, north end): the two
  black-steam pipes flanking the door spray **twice as much black
  smoke**.
- **White steam unchanged:** the start area (room 27, two white pipes)
  and the fire room (room 45, four white pipes) look exactly as before.
- Log must show `[BlackSteam] doubled: 4 …` and
  `[BlackSteam] skipped (white, unchanged): 6 …`. If the flight shows
  no visible change despite the log saying 4 doubled, re-check
  `maxParticles` first — that is the known trap.

## Action Split Footer

- **You:** Nothing until Bob deploys. Then fly it: room 25 south door +
  room 36 north door (black steam twice as thick), start area + fire
  room (white steam unchanged).
- **Coding agent:** Done — DLL-only job, staged only, no push. Do not
  touch the `.sp`, the poc, or the converter. Do not change only the
  rate — the cap must change with it or the flight will show nothing.
- **Muse:** Verify the staged DLL on disk (verifier output + the 20/62
  values + the `mine_7` gate + the `.sp` `5884ce64` and poc `bb4d6f23`
  hashes unchanged), deploy it DLL-only to `olmod-0.5.14` when the slot
  opens, back up the outgoing DLL (`03a6f0fa`), and hand Jason the
  flight check above.
