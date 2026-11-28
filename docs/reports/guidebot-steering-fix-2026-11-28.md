# GuideBot seg-8 chute steering fix — Nov 28, 2026

- **Log verified:** OLMod repo `C:\Users\admin\olmod\`, branch
  `guidebot-combined`, HEAD `43e31f0` (includes the GlobalFog reload
  fix) before this job; this change commits on top of it. Built DLL
  MD5 `0a5feab38d4e6345a1a94c87e7064d17` (1,230,848 B), SHA-256
  `17dad8e2634d3a07c2966c441a0832c97c1d4165c3d005d975aa132afa3ec95b`,
  staged at `C:\Users\admin\staging\guidebot-steering\GameMod.dll`.
  Live DLL untouched: MD5 `de90eca8798a2d35174ba0884489855a`
  (1,230,336 B) in `olmod-0.5.14` only. Live L1.sp `5079e693`
  untouched. No converter, .sp, poc, or L2 change.
- **Trigger anchor:** the stall from pin-down v2 — GuideBot stalls in
  Room 2's tube, seg 8, route idx 50 of 188, at
  (488.68, 46.5, 553.47), t≈31 s into the spawn→key run. Jason's call
  (Nov 28 ~11:49): "Steer the bot.... Don't change the shape of the
  level we are supposed to see."
- **Control check:** steering sim `steer_sim.py spawn_key` (game-faithful:
  portal-centre aiming, stuck reset, 8 m/s, 0.60 m sliding sphere)
  reproduces the stall exactly — STUCK t=31.1 s, seg 8, idx 50, at
  (488.68, 46.5, 553.47), 0.00 m from the known stall point.
  The verifier re-runs this baseline before every fixed run, so a
  passing fixed run can never be vacuous.
- **Proven vs. Open:**
  - Proven: the 8-point chute sequence (below) clears seg 8 in the
    sim — the bot flies 791 → 792 → 22 → 25–28 → 1706 → 1707 →
    1257 → 1250. Downstream §4 faces (792→22, 22→23, 23→24/24→27,
    27→28) are tested-clear, not stalls. Build is clean (only the
    two known pre-existing warnings CS0162, CS0414); rebuilt hash
    == staged hash; stall + sky strings present, SwatterFire absent.
  - Open: the bot stalls next at seg 1249, idx 62, t=44.0 s, at
    (535.62, 46.22, 541.7) against a vertical-drop face on the
    1250→1249 leg — a NEW downstream item, not §4 and not 1709.
    Do NOT fix it here. Also open: the outdoor None-flag routing
    fix (separate job, untouched here), and the seg-8 return leg
    (791→8 / 8→789) keeps stock behaviour and is unproven.

## Mechanism — targeted 8-point chute sequence (NOT a general rule)

The tube's ceiling sags diagonally across seg 8 as a blade (room_10
tri 182 + room_2 tris 100/101, ceiling y ~47.1–47.4 down to y ~43.2
at x ~492, z ~555). The stock centre aim (488.85, 48.98, 553.11)
slides the bot down the blade until it pins under it at
(488.68, 46.5, 553.47); the stuck reset re-aims at the same blocked
centre and cannot self-recover.

The blade does NOT block the whole tube: a 0.60 m sphere can thread
it by following the diagonal chute the blade's own faces form — down
from the entry along the chute floor, then back up the north side to
the 8→791 portal. The fix is an 8-point waypoint sequence, played in
order with the ridge `IsPassed` / forward-guard pattern:

    (458, 52, 540), (466, 50.5, 543.5), (474, 47.5, 547),
    (482, 45, 551), (490, 45, 554.5), (498, 46.5, 558.5),
    (506, 49.5, 562.5), (514, 52, 566.5)

It fires only on the three forward legs into / through seg 8
(790→789 staging, 789→8, 8→791); the return leg falls through to
stock. The waypoints are hard-coded in `GuidebotSteering.cs`
(`kChuteWaypoints`, `TryChuteDestination`), NOT baked into the
crossings table — this job is DLL-only and the converter is owned by
the video-fix coder right now; a future converter job may move them
into the table like the ridge waypoints.

Why a sequence, not a single aim (all sim-disproven, do not retry
as-is):

- Low aim y≈44 at the seg-8 centre: the bot reaches it and parks
  (stock logic has no waypoint-consumption step), and aiming east
  from there runs it into the blade's low edge (the blade dips to
  y 43.2 at x≈492, only 0.2 m above the tube floor).
- Z-offset aims (z=543 / z=564.5 at centre height): the blade's west
  faces funnel the bot north and down into the same pocket.
- Dense A* waypoints on the high-south lane (y 52–53, z 541): the bot
  clips a knife-edge gate at (465.5, 52.5, 541.5) and funnels north.

The waypoints were found by a 0.5 m clearance grid over the tube
(every point inside the free-space component, ≥0.61 m clearance for
the 0.60 m sphere) and proven end-to-end in the sim.

## Sim before / after

- Before (baseline, `steer_sim_spawn_key`): STUCK t=31.1 s, seg 8,
  idx 50, (488.68, 46.5, 553.47).
- After (waypoints parsed FROM the shipped `.cs`, not a copy):
  STUCK t=44.0 s, seg 1249, idx 62, (535.62, 46.22, 541.7) — seg 8,
  791, 792, 22–28, 1706, 1707, 1257, 1250 all cleared. The 1249
  stall is the next downstream item, not a failure of this fix.

## What changed (git scope vs 43e31f0 — exactly 3 files)

- `GameMod/GuidebotSteering.cs` (+128 lines, 0 deletions):
  `kChuteWaypoints`, `TryChuteDestination`, call site in
  `PrefixInner` after the doorway/ridge blocks, header documentation.
- `tools/verify_guidebot_steering_fix.py` (new): rebuilds the DLL
  and checks rebuilt hash == staged hash; checks steering strings
  present, stall + sky strings present, SwatterFire absent; checks
  the git scope; checks the live DLL is still de90eca8; and RUNS the
  steering sim with the waypoints parsed from the `.cs` (baseline
  stall must reproduce, fixed run must clear seg 8). Run it with
  `--skip-sim` on DarkCort and `--sim-only` on the VM (the 95 MB
  dmesh must not go into git).
- `docs/reports/guidebot-steering-fix-2026-11-28.md` (this file).

Nothing else changed. No converter, .sp, poc, L2, FF1, forcefield-wait
guard, or P1 stall-sensor change.

## Staging (stage only — NOT deployed)

- Staged: `C:\Users\admin\staging\guidebot-steering\GameMod.dll`
  MD5 `0a5feab38d4e6345a1a94c87e7064d17`, SHA-256
  `17dad8e2634d3a07c2966c441a0832c97c1d4165c3d005d975aa132afa3ec95b`.
  This DLL includes the GlobalFog reload fix (43e31f0) and supersedes
  the staged globalfog DLL `5134ee52`.
- Live DLL backup (copy, not move):
  `C:\Users\admin\staging\guidebot-steering\GameMod.dll.de90eca8_live.bak`
  (MD5 `de90eca8798a2d35174ba0884489855a`, verified == the live DLL).
- Verifier: `tools/verify_guidebot_steering_fix.py` — DarkCort
  `--skip-sim` PASS (build/source/dll/git/staged); VM `--sim-only`
  PASS (baseline STUCK seg 8 t=31.1; fixed run clears seg 8 to
  idx 62 / seg 1249). Rebuild is deterministic (same MD5 on re-run).

## Flight check (when Jason gives the go to deploy)

1. Deploy the staged DLL to `olmod-0.5.14` only (deploy scripts do
   NOT back up overwritten files — the live backup above is the
   rollback).
2. Fly the spawn→key route. Watch the sag at x≈488 in the Room 2
   tube: the bot should dip down the chute and come back up the
   north side, passing seg 8 into 791 → 792 → 22 → 25–28 → 1706 →
   1707 → 1257 → 1250.
3. EXPECTED: the bot will still stall later at seg 1249 (outdoor
   approach, t≈44 s in the sim) and will still be lost outdoors
   until the separate outdoor None-flag routing job lands. Neither
   is a failure of this fix — do not re-open seg 8 on their account.
4. The return leg (key→exit through seg 8) is unproven in the sim
   and keeps stock behaviour; note if it stalls on the way back.

## Downstream open items (do not fold into this job)

- Seg-1249 stall: vertical-drop face on the 1250→1249 leg, stall at
  (535.62, 46.22, 541.7), face normal (−0.06, 0.36, 0.93). Needs its
  own steering job.
- Outdoor None-flag routing fix: separate job, untouched here.
- Seg-8 return leg: stock behaviour, unproven.

---

- **You:** deploy the staged DLL to `olmod-0.5.14` only when you say
  go (the live backup is at
  `C:\Users\admin\staging\guidebot-steering\GameMod.dll.de90eca8_live.bak`
  if it needs rolling back); then fly the spawn→key route and watch
  the sag at x≈488 plus the 1249 stall (expected — see flight check).
- **Coding agent:** job done — DLL-only chute fix, staged, verified,
  committed on `guidebot-combined`. Do not touch: converter, .sp,
  poc, L2, FF1, forcefield-wait guard, P1 stall sensors.
- **Muse:** after Jason says it's deployed, I will re-check the
  deployed DLL hash == `0a5feab3…`, confirm the live L1.sp is still
  `5079e693`, and take his flight verdict on the sag pass and the
  1249 stall.
