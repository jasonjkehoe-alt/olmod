# Countermeasure deploy: wheel to pick, button to drop (Dec 22 2026)

Jason go Dec 22 ~16:14 CT: WHEEL TO PICK, BUTTON TO DROP.
Controller player, cannot type in-game. Branch
`dec22-countermeasure-deploy-2026-12-22` off live `be2ff5e`
(HEAD rechecked at build time, had not moved), worktree
`D:\dec22-cm-olmod-wt`. **Built and staged only. NOT
deployed, NOT flight-proven.** Jason's game was running
and the class-13 grind was active throughout; live DLL
`8f4fd850fc859b5dd3bfd242a7381ac71a407597e6f49dbdc2e573e2fa2a558b`
verified untouched at start and end. DLL only: no
converter change, no poc rebuild, no reconvert.

Audit inputs: `dec22-cm-audit-olmod.md` +
`dec22-cm-audit-d3truth.md` (file:line + D3 numbers).
D3 numbers are named constants with source comments in
`GameMod/D3Countermeasures.cs`; sidecar emission is a
named earmark below.

## What shipped (staged)

- **Input**: `COUNTERMEASURE_WHEEL=67`,
  `COUNTERMEASURE_DROP=68` in `CCInputExt`
  (ControlsExt.cs), names in `GetInputName`, two menu
  rows in Controls -> Additional Controls (Menus.cs
  `DrawAdditionalBindings`). Persistence automatic
  (pilot .xconfigmod). Ship unbound; keyboard fallback
  hold F7 = wheel, tap F8 = drop.
- **Wheel**: hold wheel bind -> 5-sector OnGUI wheel
  (Gunboy, Chaff, Proximity Mine, Seeker Mine, Bouncing
  Betty) with counts, grey at 0, yellow highlight, cyan
  centre; stock WHEEL_* stick axes, sector math
  generalised from GuideBot 12-sector; release confirms
  + HUD `COUNTERMEASURE: <NAME> xN` + log; no-stick
  release keeps previous. Suppressed while stock wheel
  state != NONE, dying, menu/automap
  (LevelSession.InGameplay), typing chat, MP, sidecar
  unbound. Own driver MonoBehaviour, not
  GuideBot-dependent.
- **Drop**: tap drop bind -> count>0 decrements and
  deploys at the player + HUD + log
  `[D3Countermeasure] deploy type=.. count_left=.. pos=..`;
  count 0 -> throttled HUD refusal + log, no spawn.
  Selection auto-advances to a nonzero type when the
  selected type hits 0 (logged).
- **Counts/grants D3-true** (multisafe.cpp
  HandleCounterMeasurePowerups): chaff +4 cap 12, prox
  +4 cap 12, seeker +3 cap 12, betty +4 cap 12, gunboy
  +1 cap 4. Fixes chaff +10 / prox +1 uncapped. Partial
  grant at cap consumed; at full cap the pickup stays
  with full HUD text (D3PickupFull counter texts; exact
  D3.STR strings for these four were not in audit
  evidence, GunBoy-shaped named tuning). Pickup HUD
  shows name + new count.
- **Gunboy**: auto-deploy/trail REMOVED from
  PlayerWeapons (TickGunboy deleted). Drop = stationary
  turret at drop pos (1.2 m in front of ship, wall-
  clamped, so its trigger collider does not eat the
  player's own bolts; player-owned projectiles pass
  through it), real poc `mesh_gunboy`, lifetime 160 s,
  HP 50 (sidecar HitPoints when present), trigger
  collider so bot crossfire damages it (logged per hit,
  death/expiry logged; robot AI targeting it is an
  earmark). Multiple active allowed. Fire: nearest
  robot with LOS, range 60 m (named playable tuning;
  D3 sight 100 m, bolt life 5 s at 24.2 m/s), battery
  waits from sidecar, `proj_beam` + existing ApplyShot
  patch. Logs every deploy, every fire
  (`gunboy fire target=.. dist=..`), and hits
  (`gunboy hit target=.. dmg=.. hits=..`, aggregated
  1/s; exact bolt-instance attribution via
  ProcessCollision, since MassDriver also fires
  proj_beam as the player).
- **Mines/chaff**: custom tick objects (static list +
  driver, cleared StartLevel/SessionReset), visuals
  reuse pickup item meshes via D3PickupCoverage
  accessor at D3 size, sphere fallback + MISS log,
  never invisible-silent. Earmark: pickup model vs
  deployed D3 model (poc slice later).
  - Prox: stationary, 3 s owner grace, triggers on
    robot within 2.5 m with LOS (named playable tuning;
    D3 collide-only), blast 10 dmg linear to 18 m,
    LOS-gated, explosion art, trigger + blast victims
    logged.
  - Seeker: hunts nearest robot at 4.0 m/s steering,
    explodes on contact <1.5 m or wall collide (D3
    collide-any), waits/brakes with no target, blast
    19 to 6.4 m falloff, logged.
  - Betty: 1 drop -> 3 children, authored spread
    (named deviation from D3 stacked-velocity bug),
    gravity + bounce restitution 1.1, speed cap
    24 m/s, life 15 s, no blast on timeout,
    player-collide only after 3 s grace: blast 10/18 m
    + direct |vel|/4 (vel m/s x5 to D3 units). Floor
    bounce is a raycast reflect (crude, named).
  - Chaff: 1 drop -> 10 chunks, authored spread, life
    30 s; while any chunk lives, scan
    ProjectileManager.proj_list for non-player homing
    projectiles and clear m_cur_target* /
    m_homing_cur_strength via cached FieldInfo; decoy
    clears logged per chaff group (first clear + total
    at expiry). Named deviation: D3 only pre-empts
    acquisition, ours breaks lock. Player homing never
    decoyed (owner check).
- **Persistence**: campaign carry for chaff/prox/
  seeker/betty (CampaignCarry fields + new
  DerivedCountermeasures bit 8 gating restore after
  coverage derivation, merge max(derived,carried)
  capped 12); derive-from-world on StartLevel
  (placed-present x grant capped, Gunboy rule, generous
  named rule) so save-load/death-restart keeps
  collected counts. Deployed objects cleared on
  StartLevel. Active Gunboy turrets do not carry
  (already decremented from inventory).
- **Dev command**: `d3cm <gunboy|chaff|prox|seeker|
  betty|all>` grants to cap (Console.cs precedent).
- **Preserved**: GuideBot wheel/reskin/routing, L1
  legs/F6, locked bot bolts, napalm, doors. Full-tick
  trace: countermeasure driver polls input + ticks
  deployed; PlayerWeapons Tick no longer ticks Gunboy
  (no double spawn); pickup intercept grants, this
  consumes; CampaignCarry restore waits for the
  DerivedCountermeasures derivation bit; stock wheel
  suppresses this wheel.

## Verification (stage only)

- Build: MSBuild Restore + Release Rebuild foreground,
  exit 0 both, fresh DLL 2026-12-22 16:30 CT, strings
  check for new log tags in DLL (verifier). Build log
  `tools/build-dec22-countermeasure.log`, script
  `tools/build-dec22-countermeasure.bat`.
- Staged DLL `C:\dec22-cm-stage\GameMod.dll`,
  3,514,368 B, SHA256
  `e954064a708de128a2683e6a9a9028a829424fc3a7027d514de41a04f12a1ae5`.
  Rollback = live `8f4fd850...` (above), untouched.
- Verifier `tools/verify_countermeasure_deploy_2026_12_22.py`:
  **FAILS: 0** (source checks, DLL strings, independent
  sims: 5-sector math, grant/cap partial math, blast
  falloff prox/seeker, betty bounce cap + direct
  damage, seeker steering convergence stationary
  t=7.7 s / moving t=10.0 s, auto-advance, derive,
  battery cycle, campaign merge). **Bad control**:
  live DLL 8f4fd850 fails all deploy string checks;
  be2ff5e PlayerWeapons source still carries the
  auto-deploy comment. Both behave as required.
- Neighbouring verifiers: verify_guidebot_reskin_wheel
  FAILS: 0. verify_pickup_coverage_dll: 5 FAILs, and
  the identical 5 FAILs with the live DLL as the built
  DLL (control check) -- pre-existing stale verifier
  (spec table 27->35 mission items, census drift, live
  control now has the types), not this change; its
  harness decision checks all pass.
- Smoke gate: `live_sidecar_smoke_gate.py` (converter
  peek13b tree, read-only) supports `--dll`; run
  against the STAGED DLL, L1/L2/L3:
  **LIVE SMOKE FAILS: 0**. Post-deploy smoke still owed
  after any deploy.

## Earmarks (named, open)

1. Converter sidecar emission for countermeasure
   numbers (damage/radius/life/cap/physics) like the
   gunboy section; today named constants in
   D3Countermeasures.cs.
2. Deployed D3 models in poc (ProxMine.OOF, Seeker.oof,
   Betty.OOF, Chaff.oof) + blast/spark art; today
   pickup item meshes at D3 size, stock minor-explosion
   art.
3. Robot AI targeting deployed Gunboys (today:
   crossfire damage only via trigger collider).
4. Deployed mines/chaff not shootable (no colliders;
   D3 seeker HP 10, betty HP 15, prox/chaff HP 0
   unknown).
5. Chaff breaks lock vs D3 pre-empt-acquisition;
   prox 2.5 m trigger vs D3 collide-only; gunboy 60 m
   range vs D3 sight 100 m; authored betty/chaff
   spread vs D3 stacked-velocity bug. All named
   playable tuning in code, flight-tunable.
6. Betty bounce raycast-crude (no rigidbody); chaff
   chunks drift through walls; seeker steering accel
   10 m/s^2 named (D3 max_delta_vel units unproven);
   betty gravity 9.8 named (D3 constant not audited).
7. Full-cap HUD texts for chaff/prox/seeker/betty are
   GunBoy-shaped, not quoted D3.STR.
8. Thief cannot steal countermeasures (no entry);
   death-spew of held countermeasures not converted;
   between-levels save/load re-derives from world
   (CampaignCarry in-process limit, pre-existing).
9. Gunboy hit log depends on ProcessCollision firing
   for beam bolts; if flight log shows fire lines but
   no hit lines while bots visibly take red bolts,
   that hook is the suspect (fallback: ApplyDamage
   attribution).

## Flight brief (after deploy, not done)

1. Bind first: Controls -> Additional Controls ->
   COUNTERMEASURE WHEEL and COUNTERMEASURE DROP, two
   free controller buttons. They ship unbound. Keyboard
   fallback: hold F7, tap F8.
2. Wheel sequence: HOLD wheel bind, push right stick
   toward a sector (Gunboy top, then clockwise Chaff,
   Proximity Mine, Seeker Mine, Bouncing Betty),
   RELEASE to confirm. HUD shows
   `COUNTERMEASURE: <NAME> xN`. Centre/no-stick release
   keeps the previous pick. TAP drop bind to deploy;
   HUD `<NAME> DEPLOYED x<left>`.
3. L3 test: pick up a Gunboy (after the Napalm gun
   area; L3 has 2 placed). It must STAY in inventory --
   no trailer following you. Wheel-pick Gunboy, fly
   into a room with bots, tap drop: turret appears in
   front of you and stays put, turns to the nearest
   bot, fires red bolts in bursts. Watch it fire; it
   should keep shooting for up to 160 s or until bots
   shoot it down (50 HP).
4. Other deploys (d3cm all in console if a level has
   none): Chaff = 10 drifting chunks, homing missiles
   should go dumb; Prox = mine sits, bot within ~2.5 m
   sets it off; Seeker = mine flies at the nearest bot
   and pops on contact; Betty = 3 bouncing balls for
   15 s -- do not fly into them after 3 s, they hurt
   (blast + speed damage).
5. Log lines to check (`[D3Countermeasure]`):
   `wheel open counts=...`, `select type=gunboy
   count=..`, `deploy type=gunboy count_left=.. pos=..`,
   `gunboy turret deployed pos=.. hp=50`,
   `gunboy fire target=.. dist=..` per shot,
   `gunboy hit target=.. dmg=.. hits=..` (proves hits),
   `gunboy took dmg=.. hp_left=..` if bots shoot it,
   `prox trigger`, `seeker contact`, `betty player
   collide`, `chaff decoy first clear` /
   `chaff expired ... decoy_clears=..`,
   `countermeasures derived:` at level start.
   Jason does not need to note where the Gunboy was;
   fire/hit lines carry target + distance.

## Action Split

- **You:** deploy call (merge branch onto current live,
  rebuild, smoke, deploy DLL only) + bind two buttons +
  flight (L3 Gunboy first).
- **Coding agent:** this branch, staged DLL, verifier,
  report. No deploy/merge done.
- **Muse:** after deploy, verify loaded DLL hash in
  log, post-deploy smoke L1/L2/L3, read fire/hit log
  lines from Jason's flight.
