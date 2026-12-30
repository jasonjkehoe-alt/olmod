# Dec 30 Wave C save/load + attach class — STAGED, NOT deployed, NOT flight-proven

**Staged:** GameMod.dll `A999F31B786ED9071791AE294A2B94F2FB62BAE7D264B482C967FC0B1EF36CF7`
(12,943,872 B) at `D:\dec30-wavec-staged\GameMod.dll`, Release build rc0.
**Live unchanged:** weapons `62DB4505…` (game running PID 108312 at final
check) — never deployed/overwritten. Boss branch merging onto weapons by
its owner; this stage does NOT contain boss-disappear b10bbaa, so do NOT
deploy A999F31B over a boss-merged live. Merge order below.
**Branch:** `dec30-wavec-saveload-attach-2026-12-30`, worktree
`D:\dec30-wavec-olmod-wt`: Wave C `a3bffdc` on HUD `e90777f`, merged
weapons `c60f0b8` (59f33cd+e90777f) = `8900d8e`, clean merge (only
D3Sidecar overlap, auto-merged). Pushed private `olmod-d3` only.

## Diagnosis header
- **Log/artifact verified:** live 62DB4505 before/after, staged A999F31B;
  deployed sidecar records read directly: L9 attach x4
  (`aAttachObject "seismicdisruptor",0,parent,1`), pickup x5 Covert
  components, L2 detach/land/pickup x2, L6 tug pickup, L8 attach_existing
  x5, L9 Covert + L11 PrisonShip follow-path, L15 lava CLUTTER follow-path.
- **Trigger anchor:** Jason Dec 30 known-not-done + reverse-audit lists;
  "stop new discovery, implement every known thing square one."
- **Control check:** Wave C harness staged **FAILS 0** (25 checks) vs bad
  control live weapons 62DB4505 **FAILS 15**. Weaponqueue, HUD-arms,
  Dec28 saveload, Dec28 unit2 checkpoint, Dec29 turret, Dec29 botbeh
  harnesses staged FAILS 0. Gates **FAILS 0** (81 checks, 13 warns),
  smoke L1-L15 + Weapon Museum **FAILS 0**, dual-root **FAILS 0**
  (tracked=122, shadows=0, diverged=0). Saves manifest 33 files identical
  before/after (6 Slot-1 files untouched). Poc `79D9B9CE…81E8E` unchanged
  both roots. Bot bolts untouched (no BotWeapons/LaserLookSound diff).
- **Proven vs open:** proven on disk — consumers exist, pure math, sidecar
  physical derivation upgrades deployed records (soft-compat, no reconvert),
  merge preserves HUD+weapons. Open — every behaviour below is flight-owed;
  engine scratch-reload proof still owed (game running, stage-only: no live
  DLL swap, no save touched).

## Implemented (known list order)
1. **Save/load:** Dec28 reconciler/checkpoint harnesses re-proven on staged;
   no-double-bodies decision (dressed=latch-only) + new attach no-double
   spawn guard on script refire/reload. Checkpoint/scratch-reload chain,
   doors/forcefields/thief engine proof: **blocker** — needs a scratch slot
   flight/engine run with staged DLL deployed; not faked from harness.
2. **Spawn-attach** `aAttachObject`: sidecar `args` now parsed (gname rode
   only there; extra.attach_gname never emitted), real D3 graft child
   spawned+parented to stabilizer, loud log if model absent, no substitute.
3. **Detach** `aUnAttachObject`: world-preserving unparent, wasParented log.
4. **Pickup locomotion:** actor flies to object (robot objective / vehicle
   goto / scripted rail), parents only on arrival within 6 m, 120 s loud
   timeout, no teleport-parent. Saved-handle child identity (L2 chemical).
5. **Land / circle / clear-goal:** `ai_land_on_object` locomotion+parent,
   `ai_circle_distance` objective, `ai_clear_goal` clears objective+attach
   jobs. All attach ops now physical in sidecar derivation (soft-compat
   upgrades deployed physical=false records).
6. **Escort identity:** Covert/PrisonShip untyped already scripted-actor
   rail (boss-revive2); extended to CLUTTER/PROP_CLUTTER (L15 lava planes).
   NOTE: bossrevive2 harness control "clutter lava plane not physical" now
   FAILS 1 by design — merge owner updates that control, not edited here.
7. **Gunpoint origins:** grafted stock/matcen bots fire_pos from real D3
   graft bounds forward face (was [root,root] centre). Exact submodel
   gunpoints not in sidecar/graft data = named earmark.
8. **Matcen weapons / Swatter aim:** already latched/driven (BotWeapons
   matcen-prod latch, SwatterAim head) — verified present, untouched.
9. **Turret:** Lance/cons missing moving_sm = root-clamp-only (base solid,
   was whole-root stock aim); muzzle from pitch-head mesh bounds (was
   invented ±0.15/0.5); Diff_ai_turret_speed {0.6,0.7,1,1,1} table landed,
   head snap stands until submodel base rate is emitted (named earmark).
10. **GuideBot legs/ceiling:** L1 legs (seg8_chute) + F6 A/B already in
    sidecar/code; ceiling Priestsign carrier render proof still owed
    (no arrow texture proof — not hand-placed). Patrol decision parked.
11. **Bot speed diversity ±8%:** deterministic hash(gname+placed pos),
    same factor on re-apply/save-load, applied combat/approach/path/
    dodge/backoff. **Avoid-friends/walls:** blended into Evader goal steer
    (robot separation + wall ray deflect). Height bias: biased_flight not
    in sidecar = blocker, not faked.
12. **AIS:** Evader/Melee/Evader2/Stalker/small-AIS classes already driven;
    Sickle ceiling-land approx, Barnswallow ferry, Skiff formation remain
    named earmarks (script-class binding not in sidecar).

## Blockers / parked (not decided, not faked)
Harder Insane, FOV 360 vs 180, red sight, worker-cpus, poc rebuild,
GuideBot L5 patrol — parked per brief. Quad economy + Acid chunks
semantics unresolved in source reports; hangar timer drop; delivered
loudness unmeasured (gain law already D3 linear); exact gunpoint offsets,
turret submodel rate, biased-flight — converter emission gaps.

## Merge order
1. Boss-disappear merges onto weapons live 62DB4505 (owner, in flight).
2. Merge boss result into this branch (files disjoint except none:
   boss CircularDoor/ClutterAnimation/D3Difficulty/D3Reactors vs Wave C
   ScriptState/D3Sidecar/Evader/RobotAi/Turret/RobotBodyGraft/D3BotSpeed),
   update bossrevive2 harness CLUTTER control, rebuild, re-run Wave C +
   boss + weapons + HUD harnesses, gates/smoke/dual-root.
3. Deploy only that rebuilt DLL when Jason out of game; flight brief:
   L9 stabilizer seismic attach + Covert component pickup (flies, then
   carries), L2 shuttle detach/land + chemical pickup, L6 tug pickup,
   L15 lava planes move, turret base solid (Lance), bots varied speed /
   no stacking, save scratch-reload skins+doors+forcefields+thief,
   no double bodies/attach children.

## Action split
- **You:** nothing until boss merge lands; then deploy go + flight above.
- **Coding agent:** staged A999F31B, branch above; do not touch poc,
  Slot 1/saves, bot bolts, upstream, parked decisions.
- **Muse:** after boss+WaveC merge verify hashes/harnesses/gates/smoke,
  read flight log for attach/pickup/land/detach lines.
