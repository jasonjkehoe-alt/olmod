# Session leak (Task E) — Dec 22 2026

- **Log verified:** olmod 0.5.14, game 1.1.1886.0,
  `olmod-0.5.14\olmod.exe -modded`; live log
  `output_log.txt` 28,132,480 B, 1,094,180 lines,
  2026-12-22 08:51:02–09:18:36. That session ran the
  pre-09:29 DLL; current live DLL (deployed 09:29:49,
  MD5 477f0072) is the c98782e build. Spam code paths
  below are identical in both.
- **Trigger anchor:** Jason: play level → quit to menu →
  play another → molasses, button lag, must quit app.
  Log tail L1094155 stale-geometry L1 attempt after L3,
  L1094169 `[D3Fps] frames=35 avgMs=301.6`.
- **Control check:** first session in log is ONE level
  (L3, D3Bind L12993/L16332, segments 10314). D3Fps
  avgMs 13–20 throughout (worst ~70 ms) — already paying
  spam tax, not yet molasses. Spam model 145 slots ×
  1 scan/s × 1530 s = 221,850 vs log 221,679 _MainTex
  warnings. Verifier bad control at base c98782e fails
  every predicate (see below).
- **Proven vs. Open:** proven = log counts, code paths,
  DLL-core simulation, build. Open = flight proof;
  SwitchToMenu exit semantics and menu frame time are
  unflown. DoModeCoward NRE (below) not fixed here.

## Root causes

1. **No level-exit cleanup existed.** Lifecycle ordered
   only PostLoadCleanup + StartLevel. 31 files create
   DontDestroyOnLoad drivers; 1 s rescans kept running in
   the menu against dead-level `s_data`; instance-ID /
   level-tag caches survived into the next level.
2. **GlassGuard 1 s all-renderer scan** touched
   `material.mainTexture` unguarded: 221,679 Unity
   warnings (~145/s, ~2.4/frame, 4 log lines each — most
   of the 28 MB log), stack capture + file I/O per warning.
3. **D3PickupCoverage** re-probed every bundle for 8
   permanently-missing specs and re-logged its summary
   every 1 s rescan: 1,539 lines.
4. **ScriptState** logged every guard-skip: script 63
   alone 3,600 lines. **GuidebotSteering** destination
   log: 6,250 lines.
5. Audited, not leaking: event subscriptions (none —
   Harmony only, no `sceneLoaded +=`), coroutines (MP
   stock only), driver creation (all destroy-before-create
   or null-guarded), bundle unload (poc assets cached by
   design, survive unload; re-probe was the cost, now
   attempt-cached).

## Fix (branch dec22-session-leak-cleanup-2026-12-22, base c98782e)

- New `GameMod/LevelSession.cs`: generation + active
  gate, idempotent Begin (PostLoad/StartLevel) / End
  (SwitchToMenu ×2, LoadLevel, ReloadLevel), per-generation
  bind registry (`TryBind` once/key/gen, menu binds
  refused), log-throttle core. End runs SessionReset on
  GlassGuard, D3PickupCoverage, D3GlobePickups,
  D3KeyPickups, PickupVisualScale, D3Rebind (fail-open).
- Rescan/tick gates (`LevelSession.InGameplay()` =
  session active AND `GameManager.m_game_state ==
  GAMEPLAY`, fail-open): GlassGuard, pickup/globe/key
  rescans, PickupVisualScale rescan, D3BotProbe census,
  ItemNanGuard scan, RobotAi alert scan. StartLevel
  binds ungated.
- `HasProperty("_MainTex")` guards: GlassGuard,
  TextureMotionManager (×2), ConsoleMotion. GlassGuard
  quiet re-assert 1 s → 5 s.
- PickupCoverage load-attempt cache keyed by loaded-bundle
  count; summary logs only on count change.
- ScriptState guard-skip log throttled 30 s/key with
  suppressed count; GuideBot destination log 5 s.

## Verifier / build

- `tools/verify_session_leak_2026_12_22.py`: 50/50 PASS.
  Real DLL core via reflection, bind/unbind twice: gen1
  5 binds once each, menu bind/tick refused, throttle
  100→1+99 suppressed, End idempotent + clears, gen2
  rebinds once each, totals exact (10 binds, 2 ends).
  Bad control at c98782e fails all predicates; old-model
  registry leaks (0 rebinds, stale set).
- Release build: 0 errors, 18 pre-existing warnings.
  DLL MD5 44e52435765c49b46e3b12156dfcb780 (staged in
  worktree only, NOT deployed).

## Earmarks / open

- **Robot.DoModeCoward NRE ×9,440** from L748815
  (frame ~85k, escalating): stock AI exception spam,
  likely a latched BLADESA with null coward target.
  Separate job; not touched here.
- Other DontDestroy tickers (HUD, NapalmStream,
  FireDamage, BarrelBlast, BotMelee, DoorBotSounds,
  MatcenD3Consumer, ThiefSteal, Nav*, Sky*) not yet
  session-gated — gate on flight evidence, one class
  at a time.
- Flight gate: quit/relaunch, play L3 → menu (buttons
  responsive, log shows `[D3Session] end ... cleaning`)
  → play L1 (frame time back to ~15 ms, no _MainTex
  spam, pickup summary once). Not flight-proven.
- Disk: D: 3.53 GB free at start; worktree placed on
  C: (`C:\Users\admin\session-leak-wt`) to avoid D:.
