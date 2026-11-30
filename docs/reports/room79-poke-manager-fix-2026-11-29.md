# Room-79 poke manager fix — report (2026-11-29)

**Status: STAGED ONLY. Do NOT deploy. Bob verifies and deploys.**

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-11-29_probe-flight.txt`
  (32,519 lines, Nov 29 ~22:30; Unity 2017.4.10f1, olmod 0.5.14, game
  1.1.1886.0). Live DLL MD5 `fda28fff` (combined probe), live L1 `.sp`
  MD5 `05ea2bd8` (27,932,779 B). Log line **11954** is the bug:
  `[Room79Poke] no room-79 render meshes in the scene (not D3 L1);
  manager not started.` Zero `started:` lines and zero SHOWN/HIDDEN
  lines in the whole flight: the gate never ran, not once.
- **Trigger anchor:** Jason, Nov 29 ~22:40: the mech-center entrance
  and exit textures still poke through from the bottom. "It's important
  to get the entrance and exit of the MEC center to get the textures
  from poking out from the bottom. That's been a problem for a long
  time it needs to be resolved if we can." This job is his priority.
- **Control check:** (a) The live `.sp` (05ea2bd8) contains BOTH name
  sets, verified by raw-byte regex on disk: exactly 15 instance names
  `sm_0065_001`…`_015` AND exactly 15 asset names
  `RenderMesh0065_001`…`_015`, plus the glass pair `sm_0064_016` /
  `RenderMesh0064_016`. (b) The Screen Probe and Pixel Probe proved
  `sm_0065_008` is in the scene with a live MeshRenderer (probe flight,
  parentChain `Chunk0065/sm_0065_008`). (c) In the same StartLevel
  sequence as the failed scan, ConsoleMotion/DataClawMotion found their
  consoles and claws — scene lookup works in general. (d) The built
  DLL contains all 15 new `sm_0065_*` match strings as UTF-16LE and
  zero `RenderMesh0065_*` strings (verifier §7).
- **Proven vs. Open:** Proven: the name mismatch (the manager matched
  Mesh-asset names; the loader names GameObjects from the instance
  names) and the fix (suffix rename + retry scan + verifier bridge
  check, 32/0 PASS). Open: only the flight verdict — the log's
  `started: 15` line and the tube/room-79 flight list after Bob deploys.

## 1. Root cause (proven Nov 29, investigation report)

`Room79PokeFixManager.Scan()` kept MeshRenderers whose GameObject name
ended with `RenderMesh0065_001`…`_015`. That is the shared Mesh **asset**
name. The level loader names the runtime GameObject from the per-mesh
**instance** name: `sm_0065_001`…`_015` under parent `Chunk0065`. Zero
occurrences of `RenderMesh` as a scene object name in any flight log;
62 distinct `sm_*` objects; `sm_0065_008` proven in the scene. `EndsWith`
failed on all 15, `Scan()` returned empty, the manager concluded "not D3
L1" and never started. The gate never ran, so the poke was visible exactly
as before the fix — including from the mech-center exits (room 77 → room
76 → tubes 74/75), which are outside the gate's show region (78/79/80),
so a running gate hides the poke from them. No separate face set is
implicated; the 15-mesh gate covers these faces (29 poke faces, 79 tris
on meshes 0065_002/_003/_005/_012).

Full evidence: `~/workspace/flight-video/room79-poke-manager-investigation-2026-11-29.md`
(local copy; repo original in the converter repo's docs/reports).

## 2. What changed (DLL only — no `.sp` change, no reconvert, no sky gate)

Branch `room79-poke-manager-fix`, worktree `D:\room79-mgr-fix-wt`,
built on top of the combined-probe HEAD `b2d22db` (the live DLL).
Commit `7c07cdb` (pushed to `origin/room79-poke-manager-fix`).
Two files touched, nothing else:

- `GameMod/Room79PokeFix.cs` (+99/-43 lines):
  1. **Primary fix:** the 15 suffixes in `kMeshSuffixes` changed from
     `RenderMesh0065_001`…`_015` to `sm_0065_001`…`_015` (the runtime
     instance names). Same 15 meshes, same gate rule (show only while
     the player is in D3 rooms 78/79/80, per the existing gate
     constants), same fail-open behavior, same `Renderer.enabled`-only
     toggle, glass still excluded (it lives in chunk 64 as
     `sm_0064_016`). The misleading comment asserting the scene names
     "carry the same suffix" is corrected; the old asset names are gone
     from the source entirely (0 occurrences of `RenderMesh0065_*`).
  2. **Scan hardening:** `Start()` no longer concludes "not D3 L1" on
     a single `StartLevel` scan. A first-scan miss now starts a
     `Room79PokeFixRetryBehaviour` that re-scans every 0.5 s for up to
     5 s (wall-clock `Time.realtimeSinceStartup`, so a paused timeScale
     cannot stall it). On first non-empty scan it starts the gating
     behaviour on the same GameObject and logs the exact same
     `started:` line as the first-scan path. Only after the window
     expires with nothing found does it log the "not D3 L1" line and
     destroy itself. Fail-open throughout: the meshes stay visible
     until the manager starts and the gate decides.
- `tools/verify_room79_poke_fix.py` (+121/-43 lines): the verifier
  update (see §4). No other manager, trapdoor/DataClaw/matcen/probe
  code, gate rule, mesh list, or glass exclusion touched.

## 3. Build

MSBuild 17, standalone `/t:Restore` then `/t:Rebuild`, Release.
**0 errors. Only the 2 known pre-existing warnings** (CS0162 in
`GuidebotSteering.cs:2890`, CS0414 in `MPLevelSelect.cs:14`).
Build is `/deterministic+`; the rebuild inside the verifier produced
the identical bytes.

- Built DLL: `D:\room79-mgr-fix-wt\GameMod\bin\Release\GameMod.dll`
- Staged DLL: `C:\Users\admin\staging\room79-poke-manager-fix\GameMod.dll`
- **Staged DLL MD5 `e5b62abfda8622bcd3efc7ef4ce0c5eb`**
  (built == staged, certutil-verified)
- **Staged DLL SHA-256 `bb1153ffef0e7a13b47e64af96fc1a54288d2badeaed6397207af25c7f2e1839`**
- Live DLL (`fda28fff`) and live `.sp` at both locations
  (`05ea2bd8`) untouched (verifier §5).

## 4. Verification — `tools/verify_room79_poke_fix.py`, 32 PASS / 0 FAIL

Full log: `C:\Users\admin\verify_room79_poke_manager_fix.log`
(local copy `~/workspace/flight-video/room79-mgr-fix-work/verify_room79_poke_manager_fix.log`).

| § | Result |
|---|--------|
| §1 build | Restore rc=0, Rebuild rc=0, warnings only CS0162/CS0414; built DLL MD5 `e5b62abf…` |
| §2 source markers | all 15 suffixes present; glass absent from code; StartLevel postfix, renderer toggle, player access present; no SetActive; scope clean |
| §3 DLL strings + gate constants | all 15 suffixes as UTF-16LE; probe + seg-8 chute strings present; type/method names present; all 19 gate float32 constants present; HostageBillboard absent; glass absent |
| §4 git scope | baseline `b2d22db` is an ancestor of HEAD; diff touches only `GameMod/Room79PokeFix.cs` + `tools/verify_room79_poke_fix.py` |
| §5 staged == built; live untouched | staged MD5 == built MD5 `e5b62abf…`; staged is not the old live DLL; live DLL `fda28fff` and both live `.sp` copies `05ea2bd8` untouched |
| §6 independent visibility check | Part A: gate constants match D3 data; DLL rule agrees with the D3-derived rule on all 16 sample points (matcen room 77 + disc → HIDE; rooms 78/79/80 → SHOW). Part B: all 5 poke faces protrude into flyable volumes; Phase 0 matched 79 rendered `.sp` tris (fix is necessary). Part C: DLL mesh list == `.sp` room-79 **instance** set (15 meshes); glass `sm_0064_016` not in the list; all 4 poke meshes (`sm_0065_002/_003/_005/_012`) in the list |
| §7 instance-name bridge (**NEW**) | all 15 match strings in the DLL as UTF-16LE; old asset names `RenderMesh0065_*` absent from the DLL; `.sp` contains exactly the 15 instance names AND the 15 asset names (both sets present — the distinction is real); DLL match strings == `.sp` per-mesh instance names; glass `sm_0064_016` absent from the DLL |

**VERDICT: PASS (32 ok, 0 fail).**

### Verifier spec changes in this job (deliberate, disclosed)

The verifier's old constants were written for the original room-79 job's
base and live state and are stale against the combined-probe HEAD. These
were updated as part of this job (not to make a failing check pass — the
checks themselves are unchanged in intent):

- `MESH_SUFFIXES`: `RenderMesh0065_*` → `sm_0065_*` (the fix itself);
  `OLD_MESH_SUFFIXES` added for the §7 absence check.
- `BASELINE`: `b4235ea` → `b2d22db` (this job builds on the
  combined-probe HEAD, per the prompt; the §4 intent — "the diff vs the
  base touches only this job's files" — is preserved).
- `LIVE_DLL_MD5` → `fda28fff1eb3bf736eae2c71aa2c58cc`,
  `LIVE_SP_MD5` → `05ea2bd80cbc3b18f1bb9dbeaf3567d8` (current live values;
  the old values were the pre-trapdoor/pre-probe live state).
- §4 allowed set: report name `room79-poke-fix-2026-11-29.md` →
  `room79-poke-manager-fix-2026-11-29.md` (this job's report).
- §6 Part C: now compares the DLL list to the `.sp`'s **instance** set
  extracted from the live `.sp` binary (the old comparison against the
  asset set was the exact blind spot the investigation found); poke
  meshes are mapped asset→instance by number. `--spjson` removed (Part C
  no longer uses the `_sp` JSON).
- NEW §7: the instance-name bridge check (see the table above).
- Defaults: `--worktree` → `D:\room79-mgr-fix-wt`, `--dll` →
  `C:\Users\admin\staging\room79-poke-manager-fix\GameMod.dll`.

No other verifier check was edited. The one remaining `28ed89b3`
reference is a Part B comment noting the Phase 0 data was derived from
that `.sp` (historically accurate, not a check).

## 5. Lineage

- Base: OLMod branch `combined-probe`, HEAD `b2d22db` (live DLL
  `fda28fff`, the combined key-probe + position-logger build).
- This job: branch `room79-poke-manager-fix`, worktree
  `D:\room79-mgr-fix-wt`, commit `7c07cdb` (code + verifier),
  pushed to `origin/room79-poke-manager-fix`.
- Report commit: this report (`docs/reports/room79-poke-manager-fix-2026-11-29.md`)
  is committed on the same branch (see `git log`).
- **STAGED ONLY. Not deployed.** The live DLL is still `fda28fff`;
  the live `.sp` is still `05ea2bd8`.

## 6. Flight list (after Bob deploys)

- D3 L1 load: log shows `[Room79Poke] started: 15 room-79 mesh
  renderer(s) gated.` (NOT the "not D3 L1" line).
- Matcen tubes (74/75) from inside — no poke from the tubes or from
  the mech-center entrance/exit (rooms 77/76).
- Room 79 from inside (via the room 78 floor portal and via the room
  80 glass) — walls and ceiling intact, no holes.
- SHOWN/HIDDEN lines in the log when moving between the tubes and
  room 79.
- Regression: matcen shimmer still ping-pongs, pillar/datapani still
  cycle, seg-8 chute and DataClaw unaffected, trapdoors unaffected.

## Action Split Footer

- **You (Jason):** nothing to do until Bob deploys — then the flight
  list in §6 (tubes first, then room 79 from inside). The poke you saw
  at the mech-center exits is the same room-79 faces this fix covers;
  it was never hidden because the manager never started.
- **Coding agent:** done — staged only, report + branch pushed. Do not
  touch the gate rule, the mesh list, the glass exclusion, or any other
  manager.
- **Muse (Bob):** verify on disk before repeating any claim (staged
  hash `e5b62abf…`, verifier log `C:\Users\admin\verify_room79_poke_manager_fix.log`,
  report + branch `7c07cdb` pushed). Then deploy DLL-only and fly §6.
  The "not D3 L1" line is still the expected output on Roseta levels —
  only the D3 L1 load's line is the bug.
