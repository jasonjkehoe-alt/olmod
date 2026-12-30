# Dec 29 evening merge - turret + L5 exit + boss-end onto live

Status: **MERGED + BUILT + VERIFIED, STAGED, DEPLOY REFUSED
(game running), NOT flight-proven.** Jason approved Dec 29
22:07 CST. olmod.exe PID 76952 has been running since 18:51
CST; deploy was refused, never force-closed. Live is
unchanged.

- Live before/after (verified on disk, unchanged):
  GameMod.dll `C5345BA738E9024AC0DE357111EEFD2EF030E59260FE246E523454782544AA5C`
  (12,581,888 B), weapon-template build on OLMod `3e2fc9e`.
  No discrepancy vs brief.
- Merged staged DLL: `E3D99DB1A3D81DAEA7E5261CA4DC8346AEA2B3948B34C195404BA1877D9F3E93`
  (12,925,440 B) at `D:\dec29-evening-merge-staged\GameMod.dll`,
  Release Rebuild rc0, fresh timestamp.
- Deploy, one command once Jason closes Overload:
  `python D:\dec29-evening-merge-staged\deploy_evening_merge.py`
  Guards: refuses if game running (proven: exit 2, live hash
  re-verified C5345BA7 after), aborts if live != C5345BA7,
  staged DLL/sidecar hashes pinned, backup to
  `D:\dec29-evening-merge-backup` (live DLL + sidecar/zip both
  roots, hash-verified), DLL + grafted sidecars L1-15 to BOTH
  roots + sidecar entry inside both zips, in-zip sidecar and
  in-zip .sp vs loose .sp verified, saves manifest and poc
  hash guards. Then run verify_deploy_roots.py + smoke
  L1-15/museum post-deploy.

## Merges (never staged DLLs as-is)

OLMod branch `dec29-evening-merge-2026-12-29`, worktree
`D:\dec29-evening-merge-olmod-wt`, pushed private `olmod-d3`
only (origin/upstream untouched):
- `3765711` merge turret `bd5b33d` onto live `3e2fc9e` (clean).
- `8ceec96` merge L5 exit `c384792` (clean).
- `90528c3` merge boss-end `fabdc9a`; one conflict,
  MatcenD3Consumer.cs, additive: kept BOTH bot-behavior
  ScriptWait (unclamped matcen cycle) and boss SpawnCounted
  (cap-spam guard). Postfix now SpawnCounted-gated and uses
  ScriptWait. Diff vs live: 32 files, +2864/-23.
- BotWeapons.cs diff vs live is declined-fire probe log
  fields only (vis/angleDiff/fireAngle/refire); bot bolts
  untouched/locked.
- Detection, tubbs, museum poc-load, bot-behavior,
  weapon-template/missiles all preserved (ancestors of
  3e2fc9e; weapon/missiles/botbeh harnesses FAILS 0 on
  merged DLL).

Converter branch `dec29-evening-merge-conv-2026-12-29`,
worktree `D:\dec29-evening-merge-conv-wt`, pushed private
converter repo only. Base L5 `beacc846` (ffshape + insane +
chain_id), then merges `e544cbd8` tubbs/detect reports
a9740e09, `1eff6450` missiles e7ab58eb, `a9a5afef` turret
4c5153af, `147dc471` boss-end 1b02311a. All clean.
Terrain skirt geometry NOT included/deployed: no L6
reconvert, no .sp change in this merge (skirt code already
in the insane converter base; deploying it still needs its
own reconverted L6 pair + containment fix).

## Sidecars re-grafted onto current deployed (not staged copies)

Current deployed sidecars verified identical across both
roots, chain_id count 0 everywhere (bad control). Graft tool
from merged converter tagged exactly **1415** actions
(L1 42, L2 112, L3 80, L4 26, L5 38, L6 39, L7 4, L8 224,
L9 22, L10 403, L11 1, L12 223, L13 34, L14 165, L15 2;
159 unmatched census-family chain actions, none
timer/end-critical, retire on reconvert). Semantic diff:
grafted minus chain_id == current deployed, every level.
Grafted sidecars at `D:\dec29-evening-merge-staged\sidecars\`
(L5 EC265BFB, matching the L5 slice). Turret/boss DLL paths
work on these sidecars (embedded turret census,
EnsureScriptedActor); converter turret_aim/actor_props
emission lands on next reconvert.

## Verification (merged DLL E3D99DB1, bad control = live C5345BA7)

- Turret verifier FAILS 0; harness merged 0 / live bad 12.
  Census 8 turret types / 210 instances from deployed
  sidecars; patrol Skiff HP20, Pest HP10 recomputed.
- L5 verifier FAILS 0; timeline harness merged 0 / live
  bad 13; grafted 1415 vs live 0; L5 chain stages
  4@0 / 69@720 / 29@780 / 39@810.
- Boss harness merged FAILS 0 (31 checks incl. movie-end
  first/dedupe/second) / live bad FAILS 26. Note: harness
  needs UnityEngine/Assembly-CSharp deps beside the DLL or
  nested-type lookup returns the abstract parent and
  movie-end false-fails 1 (proven: original boss harness
  fails identically on its own staged 9CDBC3CC without deps,
  passes with deps in staged\harness-deps).
- Regression harnesses on merged: weapon-template FAILS 0,
  missiles FAILS 0, bot-behavior FAILS 0.
- Gates FAILS 0 (81 checks, 13 warns). Smoke L1-15 FAILS 0
  (merged DLL + grafted sidecars + live .sp), museum smoke
  FAILS 0. Dual-root pre FAILS 0 (122 tracked, 0 diverged).
  Sky PASS L5/L6/L7 live .sp (.sp untouched by this merge).
- Converter: py_compile clean on all merged files;
  GEOM_ONLY real convert d3_sp_level05 rc0 (census
  warn-only by design, same as L5 slice). Fresh-worktree
  work/poc populated from L5 wt before converting.
- Poc untouched: windows bundle 79D9B9CE both roots,
  before and after. Museum sidecar BBA59E9B both roots
  untouched. Saves manifest identical before/after
  (33 files, 6 Slot-1 files; Slot 1 = Jason's original L3
  dome save, untouched). Staged slice DLLs E937ECD4 /
  B95482FA / 9CDBC3CC not deployed.

## Earmarks / open

- Deploy + flight verdicts owed (game running at merge).
- Slice earmarks carry over: turret head snap rate, muzzle
  offset, Lance/cons graft hierarchy, embedded census
  retirement; L5 graft 159 unmatched + duplicate-arming
  chain share; boss Joshbot/attach/rocks/taunt unbuilt,
  ranged abstract LOS-gated, tug path speed 4 m/s default,
  actor spawn rotation, census texture baseline stale.
- work/poc windows bundle in converter worktrees is
  7465D832, not deployed poc 79D9B9CE (pre-existing,
  consistent across slice worktrees) - settle before any
  full reconvert deploy that ships poc.
- Terrain skirt still separate (reconverted L6 pair +
  containment entity 294).

## Flight brief (after deploy, not flight-proven until Jason flies)

1. L7 Repeater turret: approach 80-120 m out, it should
   open fire at range; base plate stays flat on the
   building while head yaws/pitches to track; pitch stops
   ~42 deg above/below.
2. L5: defend clock 12:00; at expiry exit door opens, HUD
   timer disappears for a hidden 60 s, then "Only 30
   seconds left" + 0:30 clock. Wait inside to see it;
   exiting promptly = cinematic end, no countdown (D3-true).
3. L6 boss: save before boss door. Melee only point-blank,
   ranged only with clear LOS inside 50 m. First kill:
   boss plays fake death and stays visible, forcefields
   over Phoenix/escape tunnel drop, tug flies in and grabs
   the Phoenix, boss revives at 20 shields, second kill
   quick, tug escapes, cinematic, level ends. Fail signs:
   boss vanishes at first kill, fields stay, no tug, no end.
4. Museum spot-check: labels, D3 banners (PLASMA not
   CYCLONE), Napalm stream only, Fusion sound.

## Action split

- **You:** close Overload when ready, say deploy (or run the
  one command), then fly L7/L5/L6 per brief.
- **Coding agent:** merged OLMod 90528c3 / converter
  147dc471, staged E3D99DB1 + grafted sidecars; do not touch
  poc, Slot 1/saves, bot bolts, upstream.
- **Muse:** after deploy, verify live hash = E3D99DB1 both
  roots dual-root FAILS 0, smoke post, read flight log for
  TurretAim attach, timer 13/3 chain, boss death stage ->
  frame 210 -> script57/85/68 chain.
