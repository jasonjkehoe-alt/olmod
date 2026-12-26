# Dec 25 L5 objective-attack fix (Phase B, staged only)

Bad control: probe DLL 9BE98ED8 idle t=181.7 bots35 arrived0 damage0
stuck28/35 HP30000x5 (dec25-l5probe-badcontrol2.md).
Candidate staged D:\dec25-l5fix-staged\GameMod.dll
A98C437C0604F93A22D23F370B22D09A2304D26B30049F19F56D117F7D5D15C8.
Live 70DE0FBD untouched; olmod-d3 push held.

Fix (general objective-attack class, ScriptState.cs + GlassGuard.cs):
- Primary route = D3 nav graph (GuidebotBnodes sidecar.nav) Dijkstra
  direct to Dallas target; follow-path-only (L6 Nomad) sequential
  node anchors. Segment-portal graph fallback when nav absent or
  nearest connected nav node >25 m (L6 NomadMainRoom 34 m; isolated
  singleton nodes penalized out).
- Passability: learned-blocked / locked door (stock + prop) /
  active forcefield / unbroken glass edges = INFINITE cost, never
  relaxed through (was +1000/+500, portal 34 re-chosen 183x).
  Closed unlocked door passable +5, opened early at 14 m.
- Displacement stuck (no destDist>4 blind spot), waypoint advance
  radius 4 m or passed-plane, bot separation, escape ladder
  1 block-edge+replan / 2 retreat prev waypoint / 3 advance anchor /
  4 validated nudge to route waypoint; counter resets only on
  >12 m progress so every rung is reachable. Stuck log names raycast
  blocker collider.
- Door binding census logged on change (portal-bound / position-
  bound / unbound / locked / circ / forcefields / glass); door
  attempt vs invoked/refused separate rate-limit keys + portal/bound
  in log; locked prop doors never Activate()d by objective bots.
- Placed wake: inactive ASLEEP/COWARD bot with player in awaken
  range + LOS SetActive+ActivateRobot -> APPROACH (was activeSelf-
  gated, fired 0x).
- Loud invulnerable damage-skip retained (rate-limited, counted).

Checks: build REBUILD_EXIT=0; harness
tools/verify_dec25_l5fix_harness.cs bad control probe DLL
FAILS 13, fixed FAILS 0; Harmony targets 879 FAILS 0.
Offline nav oracle: L5 all 8 matcen paths route (cost 655-1719);
L6 Nomad paths route via connected nav except NomadMainRoom entry
34 m -> segment fallback by design (V2 matcen-outside class named).
Fixed idle proof: see workspace slice dec25-l5probe-fixedproof.md.
