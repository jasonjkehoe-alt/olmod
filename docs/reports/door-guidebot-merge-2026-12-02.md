# Door + GuideBot DLL merge — one live DLL (Dec 2, 2026, overnight Integration A)

**Status: STAGED ONLY — NOT DEPLOYED. Live game untouched.**

- **Branch:** `door-guidebot-merged` (worktree `D:\door-guidebot-merge-wt\`)
- **Base:** `d622899f889a4dc2f290f29029157cfa057b5c05` (door line, `door-skin-hook`)
- **Merged code commit:** `8c682c4ff25eae94e46414df4c5da5256e762a35` (cherry-pick of `4373e61cdbe92a9542ccd8e15853b432753a1ea8` from `guidebot-combined`; local commit only, NO push)
- **Staged DLL:** `C:\Users\admin\staging\door-guidebot-overnight\merged-dll\GameMod.dll`
  - MD5 `2b315b8f4e3407f835afcdbef85fbea3`
  - SHA-256 `5f6c8af00b52866f58334645cc8dc39dc14bbdacb342b6a9c478e2da90ba8134`
  - Size 2,027,520 B — built DLL and staged copy hash-identical (build reproducibility confirmed by a second independent build with the same SHA-256).

## Log verified / Trigger anchor / Control check / Proven vs. Open

- **Log verified:** live DLL `67961266` (SHA-256 `ed42ad6d…ffd26a`, see Rollback), live `.sp` `ab68b288` both locations, live `.zip` `23ead35b` both locations — all re-measured on disk with `certutil` during this job (door verifier §3, all PASS). The two input staged DLLs were re-measured before merging: door DLL `c644845568d4f87b40fa85c28411ecf90ce917d2159fb4d8da3709caae4d6723`, GuideBot DLL `3b8f4fd29febaffea1c647f734b5b83af8f7a021418a77b1ce4c73e9dd7eace1` — both match their job reports exactly.
- **Trigger anchor:** overnight brief — two staged DLL lines must become the single `GameMod.dll` the game loads.
- **Control check:** the door line's staged DLL and the GuideBot line's staged DLL were both hash-verified against their reports before any merge step, so a bad input cannot masquerade as a bad merge. The merge's only tree change vs the door base is `GuidebotSteering.cs` +348 (see below).
- **Proven vs. Open:**
  - *Proven:* both lines' behavior survives in one binary (door harness 404/404, sign 62/62, seg-87 sim 4/4, DLL strings 32/32 — all on the merged DLL). The two door-verifier failures are scope-only (see below), not functional.
  - *Open (flight must settle):* everything the two input jobs left open stays open — the tower-maze bot still stalls in seg 269 (does not reach the key), 1709 stays sealed, the room-0 window link is still flight-gated, and the door fixes still need their morning flight (0.75 s open, glow gone at rooms 22 + 94, `[DoorProbe3]` lines intact).

## What merged (and conflicts)

- **Door line (base `d622899`):** DoorProbe3 read-only logging; mirror-desync fix (`StateFraction` drives the prop from the DoorAnimating state machine + transition clock, `OpenFraction` DELETED); purple-glow fix (`HideDoorLights`/`DisableDoorLights`, all 8 ALIEN2 lights on all 7 ALIEN2 doors, security lights kept); corrected Covert 1 speeds (0.89x/0.64x, clips 1.0/0.9667 s, effective clips 0.667/0.644 s).
- **GuideBot line (`4373e61`):** tower-maze north-interior chute (`kTowerMazeWaypoints`, 5 points) + stuck recovery (`kRecoveryNoProgressSeconds = 3.0`, `kRecoveryHoldSeconds = 5.0`, `kRecoveryCooldownSeconds = 10.0`, `StuckRecoveryUpdate`, `TryStuckRecoveryDestination`). The seg-87 chute (`kSeg87ChuteWaypoints`, 3 points) came with the base — see below.
- **Conflicts: NONE.** The `4373e61` cherry-pick applied cleanly: 1 file changed, 348 insertions, 0 deletions, clean tree.
- **The `bc2d36f` cherry-pick was EMPTY and was skipped, not forced.** `1bc6294` (the seg-87 fix `bc2d36f` cherry-picks) is already an ancestor of `d622899`, and `git diff d622899 bc2d36f -- GameMod/GuidebotSteering.cs` is empty — the door base already carries the seg-87 code byte-identical to the GuideBot line. Skipped with `git cherry-pick --skip`; no empty commit was created. (`git diff 1bc6294 bc2d36f` is also empty, re-confirming the guidebot job's content-identity claim.)
- **Content-identity proofs (merged tree vs sources):**
  - `git diff d622899 8c682c4 --stat` = `GameMod/GuidebotSteering.cs` +348 only. Nothing else changed.
  - `git diff 4373e61 8c682c4 -- GameMod/GuidebotSteering.cs` = empty — the merged steering file is identical to the GuideBot line's.
  - `git hash-object GameMod/GuidebotSteering.cs` is identical in both worktrees: `2b9a6ea5aa2f7beec4d0412b05a2faf5ec401a71`.
  - Working-tree byte hashes differ ONLY by line endings (proven, not assumed): merged copy CRLF, 185,145 B, SHA-256 `177b74f444dcc52bd8e86ba65189393b75246e8cabc0b05d1438ae0ed4960e05`; GuideBot-line copy LF, 181,630 B, SHA-256 `53ccd38f201034b312e1f69ba9ecb2932f43c2fe7cbe4380a3eff4e2e545e7a3` (matches the guidebot report); LF-normalized the two files are byte-identical. Checkout normalization artifact only — it does not affect compilation (the merged DLL is reproducible across builds) or the sim (run against the CRLF copy, PASS).
- **Source symbol checks in the merged tree (all PASS):** `StateFraction` 7 refs; `OpenFraction(` 0 code refs (one comment mention only); `HideDoorLights` 8 refs in `DoorPropMirror.cs`; `DisableDoorLights` 1 in `DoorPropMirror.cs` + 3 in `DoorSkinFix.cs`; `kTowerMazeWaypoints` 9 refs; `kSeg87ChuteWaypoints` 5 refs; stuck-recovery constants/methods 17 refs; `DoorProbe3.cs` present (28,186 B).

## Verification results

| Gate | Result |
|---|---|
| MSBuild Restore + Rebuild (Release, `GameMod/GameMod.csproj`) | **PASS** — rc=0, 0 errors, warnings only `CS0162` at `GuidebotSteering.cs(3351,21)` (pre-existing Fix D code, shifted by the tower insertions — matches the guidebot report's 3351) + `CS0414` in `MPLevelSelect.cs` (pre-existing). Second independent build: identical SHA-256 (build reproducibility). |
| Door verifier, unmodified `tools/verify_door_skin_hook.py` run from the merge worktree | **84 passed, 2 failed — both failures are §2 SCOPE, not function** (see below). Raw log: `merged-dll/door-verifier-merged-run.log`. |
| Door verifier §1 build | **PASS** (warnings `['CS0162', 'CS0414']`). |
| Door verifier §2 git/scope | **2 FAIL (scope):** (1) `expected branch door-skin-hook, got door-guidebot-merged` — the verifier hardcodes the door branch name; (2) `unexpected files modified/added vs 3147715: ['GameMod/GuidebotSteering.cs']` — the single merged file. The other §2 checks PASS (baseline `3147715` is an ancestor; `door-skin-hook` has no upstream; `CustomMaterialCloneFix.cs` / `TextureMotionManager.cs` / `ScreenProbe.cs` byte-unchanged). |
| Door verifier §3 staging + live-untouched | **PASS** — built == staged (MD5 `2b315b8f…`, SHA-256 `5f6c8af0…`, 2,027,520 B), distinct from live; live DLL `67961266` untouched; live `.sp` `ab68b288` both locations; live `.zip` in-zip `.sp` == live `.sp` (zip `23ead35b`) both locations. |
| Door verifier §4 C# harness (built AND staged DLL vs real Assembly-CSharp.dll) | **PASS — 404/404, 0 fail, byte-identical output on both DLLs.** |
| Door verifier §5 sidecar + source-shape guards | **PASS** — all guards, incl. StateFraction/OpenFraction-gone, no `normalizedTime` in code, 4× `.enabled=false` / 5× `.enabled=true`, corrected speeds/clips, light helpers, skin-pass call. |
| Door verifier §6 sign-clone regression | **PASS — 62/62** on the new staged DLL. |
| Door verifier §7 DoorProbe3 guards + DLL strings | **PASS** — probe intact, byte-strings present. |
| Door harness, re-run independently (fresh `csc` compile, built + staged merged DLL) | **PASS — 404/404 on both, byte-identical output** (`merged-dll/harness-output-built.log`, `harness-output-staged.log`). |
| Sign harness, re-run independently (fresh `csc` compile, staged merged DLL) | **PASS — 62/62** (`merged-dll/sign-output.log`). |
| Seg-87 verifier `--sim-only` on the VM, against the merged `GuidebotSteering.cs` (download SHA-256-verified `177b74f4…`) | **PASS** — §2 source markers all ok (seg-87 3 points parsed from the shipped source, seg-8 8 points, descent 4 points, Case B gate log, no `FrameCycle`); §6 sim **4/4**: `baseline_entry_stuck87=True baseline_stallpt_stuck87=True fix_entry_reached828=True fix_stallpt_reached828=True`. |
| DLL string checks (seg-87 verifier §3-equivalent + merged-line markers, `merged-dll/check_strings.py`) | **PASS — 32/32**: u16 `seg87-chute`, `seg8-chute`, `descent-chute`, `[DoorProbe3]`, `m_open_timer`, `m_close_timer`; ascii chute/destination/cycling/DataClaw names + `kTowerMazeWaypoints`, `TryTowerMazeDestination`, `kRecoveryNoProgressSeconds`, `StuckRecoveryUpdate`, `TryStuckRecoveryDestination`, `StateFraction`, `HideDoorLights`, `DisableDoorLights`, `IsAlien2Prefab`, `DoorProbe3Ticker`; `HostageBillboard` absent; `OpenFraction` absent. |

**On the door verifier's 86/86 expectation:** it cannot be met on a merged tree without editing the verifier, which is forbidden. §2 hardcodes `BRANCH = "door-skin-hook"` and an `ALLOWED_DIFF` without `GuidebotSteering.cs`. The 2 failures are exactly the merge itself (a different branch name + the one merged file) — the same class of scope limitation the brief already anticipates for the seg-87 verifier. Every functional check (build, harness, sign, guards, probe, live-untouched) passes. Reported honestly as **84/86 with 2 scope failures**, not papered over as 86/86.

**Door-dll staging preservation:** before running the door verifier (which hardcodes its staging dir to `door-dll` and copies the built DLL there), the whole `door-dll` dir was backed up to `door-dll-BACKUP-merge-run`. After the run it was restored with `/MIR` and re-verified: DLL SHA-256 `c644845568d4f87b40fa85c28411ecf90ce917d2159fb4d8da3709caae4d6723`, report SHA-256 `03b87b74424454c84d3a29d1144f76d3ba36c8067bfc3c69cdea4c644f1e6f0d`, all 8 files present. The backup dir was then removed. The door line's staged artifacts are intact.

## Staged artifacts (re-measured on disk, never copied)

Staging dir: `C:\Users\admin\staging\door-guidebot-overnight\merged-dll\`

| Artifact | MD5 | SHA-256 | Size |
|---|---|---|---|
| `GameMod.dll` (the merged DLL) | `2b315b8f4e3407f835afcdbef85fbea3` | `5f6c8af00b52866f58334645cc8dc39dc14bbdacb342b6a9c478e2da90ba8134` | 2,027,520 B |
| This report (`door-guidebot-merge-2026-12-02.md`) | — | (this file — its staged copy's SHA-256 was measured after the final upload and is recorded in the merge handoff to the parent, since a file cannot contain its own final hash) | 15,976 B |

Supporting evidence in the same dir (verifier/harness outputs, not deliverables) — all SHA-256 re-measured on disk:

| Artifact | SHA-256 | Size |
|---|---|---|
| `door-verifier-merged-run.log` (full 84/86 run) | `115252439021b8626988429d0495b52b9aa6f5a3c7b6a3ede68dba826c1501b3` | 10,975 B |
| `build.log` (merge build, warnings CS0162/CS0414 only) | `f7a58b484d9c92cbe7abd1178102857d7ad53f3a433ecc76a15e78861db6d743` | 495 B |
| `build-restore.log` | `0bb59338b871b5d3133e4381dc7b1811ea03a1bb7a966db6f176c1c6988b6cd2` | 139 B |
| `harness.exe` (door harness, fresh `csc` compile) | `a0aad98ce7afcb4d79db080b639a7da28becdbe7b6b1a792da9cb0169b59dc65` | 123,392 B |
| `harness-output-built.log` (SUMMARY pass=404 fail=0) | `f0d36643756e6d4e60267dd4fabc65fca570ba2006af569694169a94eb1421df` | 33,259 B |
| `harness-output-staged.log` (SUMMARY pass=404 fail=0 — identical hash to the built run: byte-identical output) | `f0d36643756e6d4e60267dd4fabc65fca570ba2006af569694169a94eb1421df` | 33,259 B |
| `sign_regression_harness.exe` (fresh `csc` compile) | `b7ef7cf278f2070ee453fa3464b3a191467d179a7b4ffd675d1bbb443e3054cb` | 21,504 B |
| `sign-output.log` (SUMMARY pass=62 fail=0) | `3f4afc1f7a535502ce4632823b503d3d30526cc7f8625e58f7c5b00d3952127d` | 4,846 B |
| `check_strings.py` (32/32 PASS) | `a7cf25652a028d67a05ca87354dea61c27a4096213e851f542f940b737691b3a` | 1,808 B |

## What was NOT done and why

- **No deploy.** STAGE ONLY per the assignment. The merged DLL sits in `merged-dll/`; live is untouched (verifier §3 re-confirmed live DLL/` .sp`/`.zip` after the build).
- **No push.** All commits local on `door-guidebot-merged`.
- **No verifier edits.** Neither the door verifier nor the seg-87 verifier was modified. The door verifier's 2 scope failures and the seg-87 verifier's foregone scope failures are reported, not edited away.
- **Full seg-87 verifier NOT run on DarkCort.** Its §4 hardcodes baseline `8a9f81d`, branch `guidebot-seg87-fix`, and a 3-file `ALLOWED_DIFF`, and its §5 hardcodes a stale live pin (`53c6d193` — live is now `67961266`) and the `guidebot-seg87-fix` staging path. It would fail on scope/staleness, not function, and §1 would have overwritten the seg-87 job's staging logs. The functional gate is the §6 sim, run `--sim-only` on the VM: PASS 4/4. The §3 DLL-string checks were run directly against the merged DLL instead (32/32 PASS).
- **No FireDoor / flame / matcen / key / L2 / showroom changes.** Out of scope; the merge touches only `GuidebotSteering.cs` on top of the door base. No `.sp` change — DLL-only merge.
- **No `bc2d36f` commit.** Its content was already in the base (see above); creating an empty commit for it would have been fiction.

## Rollback (exact artifacts)

If this DLL misbehaves live, restore the current live DLL — **no `.sp` / `.zip` / poc change is involved in this job** (DLL-only):

- **Live DLL to restore:** `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`, MD5 `67961266b04e51044c27dbf732cd692a`, SHA-256 `ed42ad6df8a161150ead9cae39d4e9d95a961f2465f86b90f733e5a248ffd26a` (the DoorProbe3 probe build, commit `97562cf`).
- **Backup dir:** `D:\covertd-prop-door-deploy-backup\` — holds the hash-verified live DLL backup `GameMod.dll.14686a3e` (the pre-probe DLL; the probe DLL `67961266` is the current live one — restore `67961266` from the live location's own copy before overwriting, or from the staged probe build at `C:\Users\admin\staging\door-probe3\GameMod.dll`).
- **Rollback is DLL-only:** replace the live `GameMod.dll` with the `67961266` DLL and restart the game. No `.sp` rebuild, no poc change, no sidecar change. The staged merged DLL (`2b315b8f`) must NOT be copied anywhere live until the deploy go.

## Morning flight list (for Jason, after the deploy go)

The merged DLL carries both lines' flight lists — nothing new is introduced by the merge itself:

1. **Doors (door line):** room 22 walk-through, 6+ m clear, wait 15 s — prop closes in 1.0 s and stays closed; re-enter mid-close — prop re-opens (not pinned shut), door passable while open; open should feel like 0.75 s. Room 94 (stock-only ALIEN2): closes as before, **no purple glow**. Room 22: no magenta wash, open or closed. Log: `[DoorProbe3]` lines intact; `[DoorPropMirror]` setup lines show `lights on door: 8 (disabled -- D3 doors carry no lights)`; `[DoorSkin]` unchanged (`matched=9 skinned=69 filled_null=4 filled_stock=4`); 0 NREs. Thread the doorway LOW mid-open (bottom-leaf trail note, still owed).
2. **GuideBot (guidebot line):** spawn, follow the bot to the tower complex — it should pass the old 268 wedge point (572.21, 34.5, 393.55) without stopping, then stall in seg 269 near (583.9, 35.8, 390.26), aiming south (the 269 stall REMAINS — the bot does not reach the key). Seg-87: the bot should still pass seg 87→88→89→828. Log should show the tower chute serving waypoints; no `[GuidebotSteering] stuck-recovery` lines are expected on the tower legs.

## Action split

- **You (Jason / parent):** deploy go (or hold) for the staged merged DLL `2b315b8f`; if go, deploy DLL-only to both game locations, then the flight list above. The merge itself adds no new flight items beyond the two input jobs' lists.
- **Coding agent (this job):** done — merge, build, verify, stage, report. Nothing further owed from Integration A.
- **Muse (verification after deploy):** confirm the live DLL hash is `2b315b8f` at both game locations after deploy, pull the flight log, and check the flight-list items (close behavior, glow gone at rooms 22 + 94, 0.75 s open, `[DoorProbe3]` lines intact, bot past the 268 wedge stalling in 269).
