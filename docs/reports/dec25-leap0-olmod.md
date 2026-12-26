# Dec 25 Leap 0 slice B -- OLMod GuideBot exception + V-checks (staged only)

Base ee72ca7 (live DLL 70DE0FBDAC98AF6E0C2B0E4E3438CA849F5F4781A3686B2E5CBB2C3D478268AD).
Branch dec25-leap0-olmod-2026-12-25. NOT deployed; push held.

## Root cause (log output_log_20261225_184741_17bd846e.txt)
1,583 IndexOutOfRange exceptions (3,166 log mentions, each
logged twice) in Robot.GuideBotLeadPlayer after Find
Objective on L3 save load (goal 0, targetSeg 3552, bot seg
346, phase Waiting). Stock GuideBotLeadPlayer trusts a true
CreatePathToSegment/CreatePathToPlayer and indexes
Segments[Global_path[0]] / Global_path[Global_path_length-1]
unchecked. Our BnodeNav skip returned true without building
a stock path while Global_path_length was 0 (stock BFS
347 -> 323 had just found no path; stock failure zeroes the
length), so the caller read Global_path[-1], threw before
sub_move_timer = 3f, and re-threw every FixedUpdate until
Escort deactivated the router.

## Fix (GameMod/GuidebotSteering.cs, +165/-3)
- EnsureStockPathInvariant: every CreatePathToSegment skip
  that reports success (BnodeNav owns-travel, kept-path)
  first ensures 1 <= length <= array length and both end
  segments valid; seeds a 1-seg path at the bot segment
  when stale; reports failure instead of success when no
  valid seed exists. Stale-length guard on kept-path.
- GuideBotLeadPlayer finalizer backstop: swallows only
  IndexOutOfRange, heals invariant, restores hold inputs,
  resets sub_move_timer = 3f, rate-limited logging
  (1st + every 300th). Seed logging likewise rate-limited.

## Verification (executed, no source grep)
- tools/verify_dec25_leap0_olmod.py --dll staged:
  guidebot harness FAILS 0 (19 checks, incl. reproducing
  the stock caller fault on the log state); bad control
  live 70DE0FBD FAILS 11.
- V4 reflection audit: 879 patch classes, 139 stacked
  methods, targets resolve FAILS 0; StartLevel x72,
  PostLoadCleanup x32 priority contract printed; 12 WARN
  lifecycle patches without explicit priority (named in
  harness output; ordering fix is Leap 3 lifecycle scope).
- V1 sidecar bind all 15 (live_sidecar_smoke_gate.py,
  staged DLL): all 15 bind, no REFUSED, 145 PASS, 3 FAIL
  identical on live-DLL control (L1 pickups baseline
  108 vs deployed 105; L4/L5 forcefields n=0 gate
  assumption) -- pre-existing, not this change.
- Build Release RESTORE_EXIT=0 REBUILD_EXIT=0, game
  closed checked before compile.
Staged: D:\dec25-leap0-staged\GameMod.dll
SHA256 3FEDD8647B53A914E40AD0F44200F78F3700DEDCBCB3280EBEFD826BE483E606
(5,164,032 B) + hashes.txt. No sidecar/.sp changes.

## Deferred
- V3 headless Dallas simulator: next step is a harness
  driving ScriptState event dispatch on real sidecars
  (goals reachable, end_level once, zero blocker
  unknowns) -- ~2 d audit estimate, Leap 1.
- V5 30 s live-game smoke: needs game launch automation
  + log assertions; must not run while Jason may fly.
  Next step: scripted launch/load/checkpoint on a
  throwaway profile, assert 0 exceptions/refused/OOW.
- V6 two-process save/load contract: overlaps save/load
  slices; next step is save-write -> fresh-process load
  harness over the 14 invariants. Leap 1/3.
- V4 WARN 12: assign explicit LevelLifecycle priorities
  to the named lifecycle patches (Leap 3), with the
  contract list from this harness as the before-state.
- Earmark: CreatePathToSegment postfix logs "new path
  built" even when stock BFS failed (it does not read
  __result); misleading in this very log. Fix with a
  __result-aware postfix in a later slice.
