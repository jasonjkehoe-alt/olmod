# Dec 25 L5 probe (Phase A) — instrumented DLL b-lite

Jason approved Dec 25, 2026 ~19:49 CT. Instrumentation only, no behaviour fix.
Branch `dec25-l5probe-olmod-2026-12-25` on Leap0 `a5f3c78` (round-2 `ee72ca7`).
Push: private `origin` only; `olmod-d3` push held.

## Delta (GameMod/ScriptState.cs only)
- Arg-gated `-d3probe`, env fallback `D3PROBE=1` (args reach GameMod via
  `Core.GameMod.FindArg` / `Environment.GetCommandLineArgs`, same path as `-modded`).
- 5 s `[D3PROBE]` header: bots/active, arrived/damage/stuck counters,
  door attempt/refused, damage-skip-invuln, player pos/armor/state/deaths,
  reactor hp+shields per distinct objective target (plus store Reactor keys).
- 5 s per-bot line: id, name, matcen, path, target, dist_target, dist_surface,
  disp5s (displacement since last probe), mode, segment, pos, dest, node, route,
  arrived, stuck_age, vel, hp, activeSelf.
- Door open-attempt / invoked / REFUSED (locked+!RobotCanUse, no OpenDoor
  method, exception) logging, probe-gated, rate-limited per door 5 s; counters always.
- Loud objective DAMAGE-SKIP invulnerable logging, rate-limited per bot 5 s, always on.
- No steering/door/damage/activation behaviour change.

## Verification
- Build Release RESTORE_EXIT=0 REBUILD_EXIT=0 (one CS0165 fix during build).
- Staged `D:\dec25-l5probe-staged\GameMod.dll` SHA-256
  `ABF615BB8989D4CC19572B50B9E5EC7D42F9966F183783DC25803E23744EF9D6`, 5,170,176 B,
  re-measured on disk; D3PROBE/-d3probe strings present in binary.
- Harmony reflection: TARGETS 879 FAILS 0.
- Harness `tools/verify_dec25_l5probe_harness.cs`: staged FAILS 0;
  bad control Leap0 staged DLL FAILS 6 (probe absent), objective controls pass both.

Bad-control engine run: see workspace report dec25-l5probe-badcontrol.md.
