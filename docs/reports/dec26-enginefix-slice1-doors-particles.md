# Dec 26 engine-fix slice 1 — shoot-doors + bot-death particles (staged)

Jason go Dec 26 2026 fix-all ranked, staged only, deploy per unit
later. **Staged unit: DLL `06FCA5619AE04FC0F029CA6B81B1548FE4EDD861D371134C238D76DBD5644BC0`,
6,999,552 B, `D:\dec26-enginefix1-staged\GameMod.dll`, branch
`dec26-enginefix-slice1-doors-particles-2026-12-26` @ `4253823`
(worktree `D:\dec26-enginefix1-olmod-wt`). Not deployed, saves
untouched, game never launched, olmod-d3 push held, private
origin branch push only. Not flight-proven; engine proof owed
(below).**

## Flight / Bug Diagnosis Header
- **Log verified:** L5 session
  `D:\OverloadLogArchive\logs\output_log_20261226_174331_19c25e13.txt`
  (olmod 0.5.14 / game 1.1.1886.0 per slice reports); live DLL
  re-hashed before and after this job:
  `2E7239C8DF3B7D1E2B49FA4E5EBB10C19999622B3721682688799DDFC2CA7B1F`
  6,993,408 B (trichord `7a55c5c`), unchanged. Game not running
  at start. D: free 50.99 GB at start (>20 GB gate), no duplicate
  snapshot/worktree created beyond this slice's one worktree.
- **Trigger anchor:** Jason L5 flight ~18:13 CT Dec 26 — big
  doors touch-only, bots explode into ~1,000 particles. L5 log:
  prop doors built 8, trichord active, no `Collide-open`, no
  `[D3BotDeath]`, RECOILB deaths throughout (79/80 Squid).
- **Control check:** props are the known-good D3-fireball
  control (86 `[D3DeathExplosion]` prop spawns L3, diameter
  2.2–9.0 m); native stock doors are the known-good shoot-open
  control (layer 12). Bad control = live `2E7239C8`: verifier
  harness fails 8 groups (no door receiver/decision, no
  D3BotDeath consumer/patches); stock RECOILB FIREY case-0
  instant burst recomputed from decompile formula =
  254–390 particles before core/exit/debris trails/shatter.
- **Proven vs. Open:** Proven: ancestry, census, decision truth
  tables in staged DLL, gates/cecil/smoke. Open: engine/render
  proof (projectile reaches door receiver; bot kill shows one
  fireball, zero trails) and Jason flight verdict. No runtime
  default claimed ruled out beyond the decompile entry points
  suppressed and cecil-verified.

## Base verification (no merge needed)
Shoot-doors `9ec2839` (DLL `EE0F2326`, C: staged) already sits
on trichord `7a55c5c`; merge-base ancestry verified in verifier:
trichord `7a55c5c`, fix-all `4948c7b`, fixall+AI integrate
`50a6945`, bot-AI `30ef5c5`, music `9f663be`, shoot-doors
`9ec2839` — all ancestors of slice HEAD. Nothing merged/rebased,
nothing lost. Diff vs shoot-doors is slice-1 files only
(verifier-enforced allowlist).

## Doors (carried from staged shoot-doors, unchanged)
D3 truth: `GenericDoor::CallEvent` EVT_COLLIDE only, any
collider except clutter opens an openable door, weapon-door
collision enabled, weapon resolves to parent for keys,
DF_LOCKED refuses, DF_BLASTABLE is the separate destroy route.
Census re-verified: 358 placed / 251 native / 2 circular /
3 pits / 93 prop; L5 Big Door x7 + ExitDoor prop. Native +
trapdoors already shoot-open; prop/circular were proximity-only.
`CircularDoorHitReceiver` collide/trigger (layers 9/11/12/13/15,
GuideBot 21) -> `TryCollideOpen`, locked refuses, open resets
stay. Named limit: Omega arc (robot-only damage) still won't
open prop doors.

## Particles (new consumer `GameMod/D3BotDeath.cs`)
Root: bot death visual never converted — stock
`Robot.ExplodeNow` burst + ExplosionManager flash/core/exit +
child-prop RobotDebris trails + shatter, while props already
die with the D3 fireball.

Fix, one general consumer, no level/bot literals:
- Gate: `D3UpgradeScreen.IsD3Level()` (sidecar-bound SP only);
  vanilla/MP/CM untouched. GuideBot excluded. All other bot
  types included, boss carriers too (only the particle visual
  changes; boss split/lockdown/blur run stock). Sidecar census:
  69 bot types, 233 records, 1,758 instances, 15 carriers
  incl. BOSS2 x1, no GUIDEBOT carrier.
- `Robot.ExplodeNow` prefix captures position + visible mesh
  bounds diameter and raises a suppression frame (stack,
  nested deaths safe); finalizer spawns the fireball and logs
  `[D3BotDeath] <type> diameter=… suppressed=…` per death.
- Suppressed while frame is up: instant burst ids
  55/56/59/60/62/63/64/65, shatter/alien emit ids 14–18,
  alien/super/boss-stage instant ids 29/57/58/61,
  `ExplosionManager.CreateRandomExplosionFlash/Core(Transform)/
  CreateExitExplosion2`, `DebrisManager.ShatterPieceEffect`
  (INSTANT_DISAPPEAR alone still shatters — proven in decompile,
  hence explicit suppression), and debris assignment forced to
  `INSTANT_DISAPPEAR` so stock child-props vanish with no
  RobotDebris and no trails.
- Fireball: existing real-D3-art `D3DeathExplosion` (AA 14
  frames x 0.07 s ≈ 1.0 s, quad 1.6x diameter), diameter = bot
  bounds max dimension, fallback `m_explosion_size x 2 m`,
  clamped 0.5–18 m. Spawned silent (`playSound: false`, new
  optional param, prop default unchanged) because DoorBotSounds
  already swaps the bot death cue — one explode sound, not two.
- BarrelBlast-bound robot carriers (tank/turret generic deaths)
  already get fireball + shockwave there, possibly delayed:
  suppression applies, spawn does not double
  (`BarrelBlast.HasRobotDeathFireball`, +13 lines, only change
  to that file). Props (`Destroyable` path) never enter a
  frame: prop control unchanged. Drops, triggered_on_death
  (StartExploding, outside frame), master-list removal, sounds,
  destroy timer all stock.
- Earmarks: D3 breaks-apart submodel debris not recreated
  (fireball + vanish, like props); robot-page
  death_types/delay/shockwave not in sidecar (BarrelBlast covers
  bound carriers); already-alive dying-trail elements keep stock
  detach; bots with no explode sound record keep stock cue
  (existing sound-gap census).

## Verification (logs beside staged DLL)
- `tools/verify_dec26_enginefix_slice1.py` (+ harness):
  **39 checks / 0 fails**. Independent oracles: D3 source door
  lines, decompile stock particle entry points + burst math
  (254–390), sidecar door/bot censuses, L5 log anchor, ancestry,
  diff allowlist, harness truth tables (convert 4, suppress
  71 ids x3, diameter 6, door 48) on staged DLL; bad control
  live `2E7239C8` fails 8 groups both halves.
- Gates G1–G9 (`gate_runner.py --dll staged --olmod-root wt`):
  **FAILS 0 / WARNS 13 / CHECKS 78**, G9 ratchet 814 rows.
- Cecil/Harmony: **FAILS 0**, patches 924 (915 + 9 new),
  targets ok 902, ambiguous 0.
- Smoke L1–L15 staged DLL vs live sidecars: **FAILS 0** each.
- Build: `tools/build-dec26-enginefix-slice1.bat`, restore +
  rebuild exit 0. DLL hash/size above; live hash unchanged.

## Engine proof — owed, with harness criteria
Not run: staged-only unit, deploy is a later per-unit call, and
launching the game would touch profile/saves. Game was closed,
so this is the first hands-off window after deploy approval.
Bad control first (live `2E7239C8`): kill one RECOILB Squid +
one HULKA Stinger at known range — must reproduce burst
(>=256 at FIREY case-0 upper range; 254–390 recomputed) +
debris trails >2 s, doors touch-only. Fixed (staged DLL):
same kills — stock burst/trails/shatter = 0, one D3 fireball
diameter ≈ bot bounds gone ~1.1 s, explode sound once, drops
unchanged, `[D3BotDeath]` line per death with suppressed
count >0; L5 Big Door shot from down the corridor opens on hit
(`[CircularDoor] Collide-open … layer 12`), locked
Start/Exit doors refuse, native door + prop barrel death
unchanged controls, GuideBot death untouched, vanilla level
death untouched. Flight ask only after that + frames shown.

## Action Split
- **You:** deploy call on staged `06FCA561` as its own unit
  (DLL-only, rides live trichord sidecars/poc); then flight:
  L5 shoot Big Door from range, kill Squid close (fireball, no
  room fill), locked-door refusal control.
- **Coding agent:** nothing further for slice 1. Open earmarks
  above; Omega-arc door limit named.
- **Muse:** on deploy, verify live hash = `06FCA561`, pull log
  header first, grep `[D3BotDeath]`, `Collide-open`, locked
  refusal, trichord/music lines; confirm no proximity-door or
  prop-death regression.
