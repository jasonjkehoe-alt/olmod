# Combined diagnostic probe (key probe + position logger) — build report (2026-11-29)

**Status: STAGED ONLY. Nothing deployed. DLL-only (GameMod) — no `.sp`,
poc, converter, Light, key-entity, trigger-radius, or layer change.**

**Jason's go:** Nov 29 ~21:39 (tapped "Yes, build the combined probe").

## What was built

Two read-only, log-only probes in one DLL build, both read from the same
flight (fly to the key in room 86 with the GuideBot leading, try to grab
the key). One build, one deploy, one flight settles both the key grab and
the bot's route.

- **Part A — key probe (P0; the L1 blocker).** Background:
  `~/workspace/flight-video/d3-key-grab-investigation-2026-11-29.md`.
  Every link testable from disk is exonerated against the stock key; the
  failure is runtime-only and leaves no log trace. This probe makes the
  runtime visible.
- **Part B — position logger (GuideBot route ground truth).** Once per
  second while a level is loaded: the player's position + segment, the
  GuideBot's position + segment + goal + lead mode + submode, and the
  key's position + segment + distance. The recorded flight is the ground
  truth for the bot's route.

## Lineage

- Base: OLMod `trapdoor-animated` branch, HEAD `451ae74` ("Trapdoor
  animated: TrapdoorMotion.cs"), pushed; the live DLL `c3d743ed` was
  built from it. This job branched from `451ae74` in a fresh worktree
  (`D:\combined-probe-wt`, branch `combined-probe`) and changed nothing
  else: `git log` was checked first, no newer commit was reverted, no
  baseline was restored.
- Changed files (this job only):
  - `GameMod/CombinedProbe.cs` (new, 21,235 B) — both probes.
  - `GameMod/GameMod.csproj` — one line: `<Compile Include="CombinedProbe.cs" />`.
  - `tools/verify_combined_probe.py` (new) — the verifier below.
  - `docs/reports/combined-probe-2026-11-29.md` (this report).
- Build: MSBuild 17 (BuildTools 2022), `/t:Restore` then `/t:Rebuild`,
  Release. **0 errors; only the 2 known pre-existing warnings**
  (CS0162 GuidebotSteering.cs:2890, CS0414 MPLevelSelect.cs:14).
- Staged DLL: `C:\Users\admin\staging\combined-probe\GameMod.dll`,
  **MD5 `fda28fff1eb3bf736eae2c71aa2c58cc`, 1,962,496 bytes**,
  byte-identical to the worktree build output
  (`D:\combined-probe-wt\GameMod\bin\Release\GameMod.dll`).

## Design (what the code does)

### Hooks (Harmony, auto-registered by `harmony.PatchAll`)

- `[HarmonyPatch(typeof(GameplayManager), "StartLevel")]` —
  `GameplayManager_StartLevel_CombinedProbe`: postfix calls
  `CombinedProbeManager.Start()`, which finds the KEY_SECURITY item,
  logs the load-time state, and creates the probe's own manager
  GameObject (`CombinedProbeManager`) with a `CombinedProbeBehaviour`
  (destroyed and recreated per level load, mirroring
  Room79PokeFixManager). Fail-open: any exception is logged, the level
  loads and plays unchanged.
- `[HarmonyPatch(typeof(Item), "OnTriggerEnter")]` —
  `Item_OnTriggerEnter_CombinedProbe`: prefix stashes the pre-call gate
  state, postfix logs the outcome. Fires for every Item in the level;
  both methods return immediately unless the item is a KEY_SECURITY
  item (exactly one in D3 L1). Prefix and postfix are paired per call
  and physics callbacks are serialized on the main thread, so the static
  stash is safe. Neither method skips or alters the original call.

### Key identification

`FindKeyItem()` scans `Object.FindObjectsOfType<Item>()` for
`m_type == ItemType.KEY_SECURITY`. It matches on `m_type` only — no
name or prefab assumption, so a renamed or rebuilt key is still found.
The load-time line also logs the distance from the expected D3 key
position (736.65, 37.04, 420.54) as a confirmation.

### API access (all verified against the decompile before writing)

- `Item.m_type`, `Item.m_active`, `Item.m_current_segment`,
  `Item.c_player_trigger`, `Item.c_transform`, `Item.c_go`,
  `Item.c_rigidbody` — all public.
- Light: `Item.c_light` is **private**, so the probe uses
  `GetComponentInChildren<Light>()` — exactly what `Item.Awake` uses
  to bind it.
- `Item.ItemIsReachable` is **private**, so the reachability test is
  reimplemented exactly as the decompile has it (L53819-53826): same
  segment → true, else
  `Pathfinding.SegmentsAreConnected(playerSeg, keySeg, -1, 3f)`
  (public static).
- Segments: `GameManager.m_level_data.FindSegmentContainingWorldPosition`
  (public; the same call the game uses), with the previous segment as
  the hint.
- Key count: `GameManager.m_local_player.m_unlock_level` (public
  `DoorLock`, logged as int) before vs after the trigger call — this
  is the `AddKey()` return value (the `KEY_SECURITY` case does
  `flag = c_player.AddKey()`).
- Player position: `GameManager.m_local_player.c_player_ship` transform,
  else `m_local_player.transform.position` (same helper as
  TrapdoorMotion).
- GuideBot: `Robot.m_guidebot` (public static `Robot`, decompile L89614),
  `Robot.GuidebotAlive`, `Robot.m_guidebot_goal_segment`,
  `Robot.m_guidebot_special_goal_segment`,
  `Robot.m_guidebot_lead_mode`, `Robot.AI_guidebot_submode`.
- `PlayerShip.m_dying` is an `ObscuredBool`, not a `bool` — the first
  build failed on it (CS8957) and the fix is the explicit cast
  `(bool)ship.m_dying`, matching the decompile's own
  `(bool)component.m_dying` at L53840.

### Behaviour notes

- The 1 Hz ticker is a `MonoBehaviour.Update` (`CombinedProbeBehaviour`).
  If the key is destroyed (picked up), the ticker logs
  `[KEY PROBE] key gone (picked up or destroyed)` once and keeps the
  position logger running.
- The probe runs on any loaded level (not only D3 L1): the start line
  names the scene and whether the key was found, so the log stays
  interpretable. The key lines only appear when a KEY_SECURITY item
  exists.
- Nothing is changed at runtime: the probe only reads state and logs.
  It never writes a material, texture, Item field, trigger radius,
  layer, or Light. The only GameObject created is the probe's own
  manager host.

## Exact log line formats

(All lines are `Debug.Log` to the game output log. Positions are
`(x, y, z)` with 1 decimal; radii/distances with 2 decimals.)

### Load time (once per level load)

```
[KEY PROBE] level loaded: scene=<scene name> key=found name=<GameObject name> pos=(x, y, z) dist_from_expected=<F2> type=<int, 25 for KEY_SECURITY> active=<bool> seg_stored=<int> seg_fresh=<int> trigger_enabled=<bool> trigger_radius=<F2> light=<present|ABSENT> light_intensity=<F2> light_range=<F2> rb_mass=<F2> rb_gravity=<bool> rb_kinematic=<bool>
[KEY PROBE] level loaded: scene=<scene name> key=NOT FOUND (no KEY_SECURITY Item in the scene)
[POS LOG] started: interval=1.0s scene=<scene name> key=<found|NOT FOUND>
```

`seg_stored` is the Item's `m_current_segment` field (may be -1 until
`UpdateDynamic` runs); `seg_fresh` is a fresh
`FindSegmentContainingWorldPosition` lookup at the key's runtime
position. `light` is the `GetComponentInChildren<Light>()` result.

### Position logger (once per second while a level is loaded)

```
[POS LOG] t=<seconds>F1 player pos=(x, y, z) seg=<int> bot pos=(x, y, z) seg=<int> goal=<int> special_goal=<int> lead=<mode> submode=<mode> key pos=(x, y, z) seg=<int> seg_stored=<int> active=<bool> dist=<F2>
```

`bot=absent` when the GuideBot is not alive; `player=absent` when there
is no local player; `key=absent` when no KEY_SECURITY item exists (or
after it is picked up).

### Key proximity (once per second, only while the player is within 5 m of the key)

```
[KEY PROBE] proximity: dist=<F2> trigger_radius=<F2> inside_trigger_volume=<bool> player_seg=<int> key_seg=<int> reachable=<bool>
```

`inside_trigger_volume` is `dist < trigger_radius + 1.875`, where 1.875
is the ship mesh collider's effective radius (investigation §4:
`_ship_mesh_collider` r=0.75 × scale 2.5). This is the line that
decides outcome (b): if `inside_trigger_volume=true` here and no
`OnTriggerEnter` pair ever fires, the physics event is not being
delivered.

### Trigger events (on any OnTriggerEnter on the key, any collider)

```
[KEY PROBE] OnTriggerEnter: collider=<name> layer=<int> rb=<present|NULL> ship=<present|NULL> dying=<bool> player_seg=<int> key_seg=<int> reachable=<bool> unlock_before=<int> mp=<bool>
[KEY PROBE] OnTriggerEnter result: unlock_after=<int> addkey=<true|false> item_gone=<bool> item_active=<bool> (was: player_seg=<int> key_seg=<int> reachable=<bool>)
```

`addkey` is `unlock_after > unlock_before` — the `AddKey()` return
value. `item_gone` is `c_go == null` (Unity reports a destroyed
object as null). `dying` is the entering ship's `m_dying`.

### Key pickup

```
[KEY PROBE] key gone (picked up or destroyed) at t=<seconds>F1
```

Logged once by the ticker when the key Item is no longer in the scene.

## Decisive reading (for the flight log)

- **(a) The `OnTriggerEnter` pair fires and the prefix line names the
  failing gate** (`rb=NULL`, `ship=NULL`, `dying=true`, or
  `reachable=false`) → the fix targets that gate.
- **(a2) The pair fires, all gates pass, but `addkey=false`** → the
  fix targets `AddKey()` / the unlock level.
- **(b) The proximity lines show `inside_trigger_volume=true` but no
  `OnTriggerEnter` pair ever fires** → event-delivery failure; the fix
  targets the event delivery (e.g. a kinematic Rigidbody, a larger
  trigger, or a layer change — but only after the probe proves it).
- **Pickup confirmed:** `[KEY PROBE] key gone` + `addkey=true` +
  `item_gone=true` on the trigger pair.
- **Bot route:** the `[POS LOG]` lines give the flown path (player)
  against the bot's path (bot pos/seg/goal) — the difference pinpoints
  where the bot stalls.

## Verification

`tools/verify_combined_probe.py` (run on DarkCort against the staged
DLL). Result: **40 passed, 0 failed** (full output in
`~/workspace/flight-video/combined-probe-work/verify_combined_probe.log`).
Checks:

- Staged DLL exists (1,962,496 B, MD5
  `fda28fff1eb3bf736eae2c71aa2c58cc`) and is byte-identical to the
  worktree build output.
- All 17 probe log literals present in the DLL as UTF-16LE strings
  (`[KEY PROBE]`, `[POS LOG]`, ` OnTriggerEnter: collider=`,
  ` OnTriggerEnter result: unlock_after=`, ` level loaded: scene=`,
  ` proximity: dist=`, ` key gone (picked up or destroyed) at t=`,
  ` started: interval=1.0s scene=`, ` inside_trigger_volume=`,
  ` reachable=`, ` seg_fresh=`, ` trigger_radius=`, ` seg_stored=`,
  ` light_intensity=`, ` dist_from_expected=`, ` special_goal=`,
  ` submode=`).
- All 4 probe type names present as UTF-8 metadata
  (`CombinedProbeManager`, `CombinedProbeBehaviour`,
  `Item_OnTriggerEnter_CombinedProbe`,
  `GameplayManager_StartLevel_CombinedProbe`).
- Regression: the trapdoor + earlier lineage is still in the DLL —
  `[Trapdoor]`, `[ConsoleMotion]`, `[DataClawMotion]`, `[Room79Poke]`
  literals and `TrapdoorMotion`, `ConsoleMotion`, `DataClawMotion`,
  `Room79PokeFix` type names all present.
- `.csproj` includes `CombinedProbe.cs`.
- This report documents all 7 log-line formats and states the staged
  MD5.

## One-flight list (for Jason, after Bob deploys the staged DLL)

1. Start D3 Level 1 (PTMC Data Retention Center) with the GuideBot
   following (ask it to lead to the key if it offers).
2. Fly straight to the key in room 86 (the green passkey at the Left
   console) and try to grab it, exactly as before. Fly around it / bump
   it if the first pass doesn't take it.
3. Then fly around the level a little (tower complex, matcen area) so
   the position logger records the bot following you.
4. Quit to the menu. Bob fetches the log himself.

What the log will settle: whether the key's trigger event fires at all
and which gate fails (or never fires), and where the GuideBot actually
goes vs where you fly.

## Action Split Footer

- **You (Jason):** nothing to do until Bob deploys the staged DLL —
  then the one-flight list above. Do not re-fly the current build
  expecting a different grab result; the data says the current build
  *should* work, so another flight on it would not add information.
- **Coding agent:** (this job) — done. Staged only; do not deploy.
- **Muse:** verify the staged DLL on disk (done — verifier 40/0
  above), deploy it (DLL only, both game locations, no `.sp`/poc
  change), hand Jason the one-flight list, fetch the log myself
  afterwards, and report which suspect the probe proves. Then scope the
  targeted grab fix and the next GuideBot steering fix from the probe
  result.
