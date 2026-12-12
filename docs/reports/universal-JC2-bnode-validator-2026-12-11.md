# J-C2 bnode validator relaxation — STAGED, not deployed — Dec 11, 2026

Slice C job J-C2 (audit `universal-audit-sliceC-guidebot-2026-12-11.md`,
finding C6): replace `GuidebotBnodes.ParseBnodes`' strict L1 constants
(exactly 390 nodes / 1,214 edges + canonical chains 5/560, 6/1195) with
consistency checks, so an editor E2 add/delete save no longer silently
rejects the whole sidecar and disables the autopilot. `GuidebotBnodes.cs`
only; `GuidebotSteering.cs` untouched. **Staged only — live DLL and live
bnodes unchanged, no deploy.**

- Branch `universalization-jc2-bnode-validator` @ `80a1f03` (off live
  `7105327`), worktree `D:\jc2-bnode-validator-wt`, pushed to fork
  `olmod-d3` (never origin).
- Staged Release DLL `D:\jc2-bnode-validator-wt\GameMod\bin\Release\GameMod.dll`,
  2,132,992 B, SHA-256
  `bbd2f20d3c2c354e946728e4b5038b91d5422a31ea16f944608b529c4a592d06`
  (MSBuild Rebuild Release, VS2022 BuildTools, explicit OverloadDir:
  0 errors, 17 pre-existing warnings, none in GuidebotBnodes.cs;
  rebuild on the committed tree reproduced the identical hash).
- Live DLL unchanged: `a7eadc84038c33fbc626827b6225c492abf33f1438aa2df338ff786ea34e80ea`
  (`olmod-0.5.14\GameMod.dll`). Live bnodes unchanged:
  `06e0a994d6b43d1b54dcbb99cfef6cfd22225faca029e1a428c4d41955d05468`
  (190,666 B).
- Verifier `tools/verify_bnode_validator_relaxation.py` +
  `tools/verify_bnode_validator_harness.cs`: **79/79 PASS, 0 FAIL**.

## Diagnosis header (AGENTS.md)

- **Log verified:** no flight in this job. OLMod `live` @ `7105327`
  re-measured on DarkCort before branching; live DLL `a7eadc84…` and
  live bnodes `06e0a994…` hashes re-measured before and after (above,
  unchanged). Validator constants read from source at `7105327`:
  count gate `totalNodes != 390 || totalEdges != 1214`,
  `ExpectedChain` 5/560 + 6/1195, `kChainNames` mandatory-chain loop.
- **Trigger anchor:** Jason Dec 11 ~22:22 universal-work go; slice C
  audit J-C2 spec (consistency checks: recount == header,
  handoffs/chains resolve, hops == nodes−1, cost > 0; chains optional).
- **Control check:** GuideBot spawn→key PERFECT flight Dec 11 ~20:28
  (0 wedged recoveries) is the regression control — preserved by
  construction here: `GuidebotSteering.cs` diff vs `7105327` empty
  (verifier-proven; file SHA-256
  `071379d1f2373344270c22ad27a6db113a69f610d3bda6c64126f1bcf11f850b`),
  and the live bnodes file loads to a byte-identical graph (below).
  Failing control: the live DLL itself, driven through the same
  harness — add/delete mutations rejected before, accepted after.
- **Proven vs. open:** proven on disk — shipped `ParseBnodes` verdicts
  on 23 files × 2 DLLs, live-file graph identity, diff confinement,
  Release build. Open — flight: nothing here changes behaviour for the
  current live file, but only a flight proves the staged DLL in-game;
  deploy bundling recommendation below. Editor E2 itself is J-C5, not
  this job.

## Change (GuidebotBnodes.cs only, +65/−77 in that file)

Removed: the 390/1214 count gate, `kChainNames`, `ExpectedChain`, and
the mandatory-canonical-chain loop.

Consistency validation now enforced, every reject logged with its
reason (`[GuidebotBnodes] …`) before returning null:

- format `BNODES`, version 1, tag matches level/mission when known
  (unchanged);
- header fields present (new explicit guard — a missing
  `total_nodes` previously threw `ArgumentNullException` out of the
  parser; now a loud reject with reason);
- `total_nodes > 0`, `total_edges >= 0`, and **recount from the slots
  must equal the header** (unchanged recount, now the only count gate);
- every edge target resolves to a slot node (unchanged second pass);
- handoffs present, indoor/outdoor keys resolve, outdoor rooms hold
  nodes (unchanged — handoffs remain mandatory; they define the
  outdoor-room set);
- **chains optional**: absent or empty `chains` loads with 0 chains
  (visible in GetGraph's loaded line, format unchanged:
  `loaded bnodes for level … (390 nodes, 1214 edges, 4 chains)` for the
  live file). A present-but-not-an-object `chains` is malformed and
  rejected. Present chains: nodes resolve, hops == nodes−1, cost > 0
  (canonical hops/cost no longer pinned). Chain consumers already
  guard absence (`TryGetChain`/`TryGetChainEnd` return false;
  GuidebotSteering call sites check), so a chains-dropped graph still
  serves the autopilot Dijkstra + handoffs.
- Tightening, same file: malformed edges (non-object, missing
  `to_room`/`to_index`/`cost`) and **edge cost ≤ 0** now reject loudly
  in the first pass. The old validator silently accepted a zero-cost
  edge (verifier control below); D3 costs are ≥ 1 (live file min 1,
  210 cost-1 portal edges), so no legitimate file is affected.

Not changed: loader paths/fallbacks (migration J-C4 territory),
`GetGraph` caching/log line, Dijkstra, outside-node classification,
any GuidebotSteering code.

## Verifier (79/79 PASS)

Reflection harness drives the **shipped** `ParseBnodes(text,
"d3_sp_level01")` in each DLL over the live file + 22 generated
mutations (independent mutation construction in Python; verdicts from
the DLLs, not a re-implementation). Graph identity = FNV-1a checksum
over sorted node keys/positions, edges, chain keys/costs, handoffs.

| File | Live DLL (control) | Staged DLL |
|---|---|---|
| live unmutated `06e0a994…` | ACCEPT 390/1214/4/3, checksum `71b35935` | ACCEPT 390/1214/4/3, checksum `71b35935` (identical) |
| add_node (391 nodes, reciprocal edges, recount) | REJECT | ACCEPT 391/1216 |
| delete_node (389, incoming dropped, renumbered, recount) | REJECT | ACCEPT 389/1210 |
| delete_edge (1213) | REJECT | ACCEPT |
| add_edge (1215) | REJECT | ACCEPT |
| chains_dropped / chains_empty | REJECT | ACCEPT, 0 chains |
| chain_cost_changed (560→561) | REJECT | ACCEPT |
| chain_extended (hops/cost +1, consistent) | REJECT | ACCEPT |
| corrupt header nodes / edges (recount mismatch) | REJECT | REJECT |
| dangling edge / handoff / chain node | REJECT | REJECT |
| chain hops mismatch / chain cost 0 | REJECT | REJECT |
| bad format / bad version / tag mismatch | REJECT | REJECT |
| non-object edge (header adjusted) | REJECT | REJECT |
| edge cost 0 | **ACCEPT** (old hole) | REJECT |
| missing total_nodes | EXCEPTION ArgumentNullException | REJECT (logged reason) |
| truncated JSON | EXCEPTION JsonReaderException | EXCEPTION (same) |

Plus: checksum sensitivity control (add_node graph ≠ live graph),
source checks (no `!= 390` / `!= 1214` / `ExpectedChain` /
`kChainNames` / canonical costs left), **every one of the 31
`return null` rejects in ParseBnodes is immediately preceded by a
`Debug.Log` reason** (static check — in the harness `Debug.Log`, a
Unity internal call, throws `SecurityException` outside Unity, which
the harness maps to REJECT; in-game it writes the reason, as the
historical `[GuidebotBnodes]` log lines prove), GuidebotSteering diff
empty, diff scope confined to GuidebotBnodes.cs + verifier + this
report, staged-DLL string checks (reject reasons in, `expected 390`
gate string out).

## Staged vs live / next

- **STAGED, not live.** Relaxing validation changes nothing for the
  current live file (identical graph, identical load line), so per the
  audit it is safe to deploy — but bundling with the next DLL deploy /
  J-C4 migration saves a flight. Deploy only on Jason's go, with the
  usual backup + DEPLOY FAILS discipline.
- Unblocks editor E2 add/delete (J-C5) on the bnodes format; audit
  recommendation stands that migration-first (J-C4 → E2-on-nav) avoids
  rework — Jason's order call.
- Flight check when deployed: L1 load line
  `(390 nodes, 1214 edges, 4 chains)`, GuideBot spawn→key, 0 wedged
  recoveries, 0 exceptions (perfect-run control).

## Action split

- **You (Jason):** deploy go / bundling call; E2-before-or-after
  migration order (J-C5); flight check after any deploy.
- **Coding agent:** done — branch `universalization-jc2-bnode-validator`
  @ `80a1f03` pushed to fork `olmod-d3`, verifier 79/79, staged DLL
  `bbd2f20d…`. Do not touch GuidebotSteering.cs or deploy without a go.
- **Muse:** verify branch/commit/verifier/staged hash on disk, relay
  staged-vs-live, hold deploy until Jason's go.
