# GuideBot seg-87 stall fix (Nov 29-30, 2026)

**Status: STAGED ONLY — DLL `03a6f0fa`, NOT deployed. Live DLL is still the
matcen wash-out fix `53c6d193`. Flight test owed.**

## Flight / Bug Diagnosis Header

- **Log verified:** probe flight Nov 29 ~22:30 (`output_log_2026-11-29_probe-flight.txt`),
  live DLL `53c6d193` (matcen wash-out fix), live L1 `.sp` `05ea2bd8`
  (27,932,779 B), poc `bb4d6f23`. Deployed file hashes from disk/log.
- **Trigger anchor:** GuideBot enters seg 87 (room 26) at t=19.3 s through the
  west portal at (438.6, 55.0, 502.0) moving east at 18.08 m/s
  (logline 14090, `vel (17.5, -0.1, -4.5)`), goal seg 752 (the key).
  It stalls at seg 87 for 126 s (t=20.3 s → 146.8 s) at
  (440.2, 54.9, 504.0), velocity ~0, `stay=0` throughout.
- **Control check:** the seg-8 chute, the 1389 descent chute, and the
  217→213 doorway hold are all still present in the source and the DLL
  (§2/§3); the steering sim's baseline (stock + resync + Case C, no
  chute) reproduces the stall at the flight-log position, and the fix
  clears it — see §6 below.
- **Proven vs. Open:**
  - **Proven:** the stall is a geometric pin against the chunk-129 rib
    face + a destination flip (see "Root cause, corrected" below). The
    chute path is clear end-to-end in the live collision world, and the
    sim proves the fix clears 87→88→89→828 from both the entry point
    and the stall point.
  - **Open:** flight test (the bot flying the 87→88 leg live, and the
    P0 log lines confirming the Case B gate values in flight). The sim
    is kinematic and cannot reproduce the 50/50 AddForce flip itself.

## Root cause, corrected (the pin-down was wrong in two details)

The pin-down report (`guidebot-seg87-pindown-2026-11-29.md`) got the
mechanism broadly right (rib pin + destination flip) but misidentified
both poles of the flip and why Case B never fired. Re-checked against
the live `.sp` collision mesh (83,373 tris — the game's actual physics
world, not the stale Nov 19 dmesh) and the flight log itself:

1. **The portal=False pole is NOT seg 88's centre.** Seg 88's centre is
   (440.09, 54.9, 505.84) → log `(440.1, 54.9, 505.8)`. The logged
   portal=False dest is `(440.1, 54.9, 505.6)` — that is the **Case C
   far-centre clamp point** (`pc + portalNormal × 1.5`). The flip is
   portal-centre (504.1) ↔ Case C clamp point (505.6), 1.5 m apart,
   7,515 / 7,515 dest lines in the stall window — not portal-centre ↔
   seg-88-centre as the pin-down claimed.
2. **Case B never fires because the dest is never seg 88's centre when
   HoldPortalLine runs.** `MaybeAdvanceSegment` sees seg 89's centre by
   thin ray from the bot's west-side position and advances the dest to
   seg 89's centre (444.4, 54.9, 505.8) — proven by the log:
   logline 14092 (and 14097, 14101, 14105):
   `stale portal flag cleared: dest (444.4, 54.9, 505.8) is not the
   87->88 portal/next centre (bot at path pos 33)`, and loglines
   14093/14098/14102: `resync path index 35 -> 33`. So Case B's gate
   `Distance(dest, seg88centre) < 0.5` fails (4.34 m) and Case C fires
   instead — logline 14094, the only one:
   `overriding destination -> (440.1, 54.9, 505.6) (portal-crossing
   far-centre clamp 87->88)`. Case B's `SetDestination` tag
   (`portal-crossing 87->88`) appears 0 times, correctly.
3. **`GetPortalCentre(87, 88)` works.** Verified from the live `.sp`'s
   raw `Portals` arrays: seg 87 side 0 → portal 122, seg 88 side 2 →
   portal 122; the shared quad averages to (440.09, 54.9, 504.1).
   It is NOT the reason Case B never fired. The P0 instrumentation
   below confirms this in flight.
4. **The rib pin is real.** At the stall point the bot is 0.563 m from
   the chunk-129 rib face (`RenderMesh0129_004` / `CollisionMesh0129_000`),
   under its 0.60 m radius. Sphere-sweeps (0.6 m) in the live collision
   world: stall→88 centre **0.019 m BLOCKED**, portal centre→88 centre
   0.020 m BLOCKED, stall→89 centre 0.113 m BLOCKED. Every held point
   north of the stall is unreachable — which is why P1 options (a)
   (push-through at the portal's x) and (b) (hold seg 88's centre) from
   the prompt were both sim-DISPROVEN and are NOT the fix.
5. **P2 (cool the 18 m/s entry) is NOT needed.** The chute's first
   waypoint is in the bot's direction of travel (east), so the entry
   speed helps; the westward drift into the ribs was caused by the
   north-west aim (portal centre / seg-88 centre), which the chute
   removes. No P2 change was made.

## The fix (GuidebotSteering.cs only, DLL-only, staged only)

Base: OLMod `matcen-washout-fix` HEAD `8a9f81d` (live DLL `53c6d193`).
Branch: `guidebot-seg87-fix`, worktree `D:/guidebot-seg87-fix-wt`.
No push to any remote (Jason Nov 29 ~22:56 — DLL work stays local).

**P0 — Case B gate instrumentation (HoldPortalLine, non-doorway branch).**
On the 87→88 leg only, logs `GetPortalCentre`'s result (`pc`; reaching
the branch proves it returned true) plus the four Case B gate inputs —
`dest`, `toCentre`, `d(dest,toCentre)`, `m_target_is_portal`,
`d(bot,pc)` — throttled to once per 50 frames (~1 s) so a stall does
not spam the log. Tag: `seg87 Case B gate`. This settles in flight why
Case B never fired (expected: `d(dest,toCentre)` ≈ 4.34 m, dest =
seg 89's centre).

**P1 — seg-87 waypoint chute (the seg-8 pattern).** `TrySeg87ChuteDestination`,
called from the `DoPathfindMovement` prefix after the seg-8 chute and
before the descent chute. Forward leg 87→88 only; the return leg keeps
stock behaviour. Waypoints (verified against the live `.sp` collision
mesh; all legs > 0.60 m radius):

| waypoint | position | min clearance |
|---|---|---|
| W1 (east staging) | (441.2, 54.9, 503.75) | entry→W1 0.736 m |
| W2 (portal east side) | (442.45, 54.9, 505.0) | W1→W2 0.708 m |
| W3 (seg 89 centre) | (444.43, 54.9, 505.84) | W2→W3 0.916 m |

The waypoints are 1.77 m / 2.15 m apart, closer than the standard
`kWaypointReach` (2.0 m) — which would skip W2 outright — so the reach
here is `kCrossingReach` (0.75 m), with the same `IsPassed` /
forward-guard pattern as the seg-8 chute. W3 is seg 89's centre (the
descent chute's precedent: it ends at 1711's centre). The chute's dest
is set by the movement prefix, which the game runs before `DoPathFollow`,
so `HoldPortalLine` Case C never sees a chute waypoint and cannot
clamp it. BSP trace of the chute legs: entry→W1 all seg 87;
W1→W2 seg 87 → 88 → 89 (crosses seg 88 diagonally through the
portal's east side); W2→W3 all seg 89.

**Not touched:** the route, the segment graph, the portal geometry,
the `.sp`, the crossings table, the resync, the room-79 fix, the
wash-out fix, the trapdoor/DataClaw/probe code, or any other manager.
87→88 was NOT added as a doorway; the room was NOT widened; the ribs
were NOT moved.

## Verification

Verifier: `tools/verify_guidebot_seg87_steering_fix.py` (§1–5 on
DarkCort, §6 sim on the VM). Sim driver:
`~/workspace/flight-video/seg87-fix-work/seg87_sim_test.py`
(waypoints parsed FROM the shipped `.cs`, live collision world).

- **§1 build:** MSBuild 17 Restore rc=0, Rebuild rc=0, 0 errors,
  warnings only `CS0162`, `CS0414` (the 2 known warnings).
- **§2 source:** `kSeg87ChuteWaypoints` 3 points (exact expected values),
  seg-8 chute 8 points still present, descent chute 4 points still
  present, P0 `seg87 Case B gate` log present, `FrameCycle`/`AnimatedDef`
  absent (cycling code untouched).
- **§3 DLL strings:** `seg87-chute` / `seg8-chute` / `descent-chute`
  (utf-16le) present; `TrySeg87ChuteDestination`, `kSeg87ChuteWaypoints`,
  `FrameCycle`, `AnimatedDef`, `matcen_frame23`, `pillar_frame7`,
  `datapani_frame3`, `DataClawMotion` present; `HostageBillboard` absent
  (clean worktree build, no WIP leak).
- **§4 git scope:** branch `guidebot-seg87-fix`, baseline `8a9f81d` is an
  ancestor, diff touches only `GameMod/GuidebotSteering.cs`,
  `tools/verify_guidebot_seg87_steering_fix.py`, and this report.
- **§5 staged:** staged MD5 == built MD5 `03a6f0fabed736fe02c584effbd2ee6e`,
  SHA-256 `64aab30ac51953a75f50fb7c21761431ffcc5aa860fc12598d05203fb3af399b`,
  1,965,056 B. Not the old wash-out DLL `53c6d193`. Live DLL untouched
  (MD5 `53c6d1936fda57cbf4c1634f18b971bb`).
- **§6 sim (mandatory):** baseline (stock + resync + Case C, no chute)
  **STUCKs at seg 87** — from the flight-log entry point
  (438.6, 55.0, 502.0): STUCK t=5.4 s at (440.34, 54.83, 504.01), on the
  chunk-129 rib face (contact normal (-0.71, 0, -0.70)); from the
  flight-log stall point (440.2, 54.9, 504.0): STUCK t=5.0 s at the same
  position, aim the Case C clamp point (440.1, 54.9, 505.6). The fix
  **REACHES seg 828** from both starts (entry t=1.0 s, stall point
  t=0.8 s), passing through seg 88 → 89. The fix-from-entry run has
  zero rib contacts; the fix-from-stall-point run grazes the rib once
  on the way out (the bot starts pinned against it) and then clears.
  **VERDICT: PASS** (all six sections).

**Sim honesty note:** the pristine `steer_sim.py` does NOT reproduce
this stall (it REACHES seg 828 from the entry in 1.1 s) — it lacks
both the 18 m/s entry momentum and the Case C clamp. The control here
is the sim driver's own baseline mode (stock + resync + Case C), which
reproduces the stall at the flight-log position on the rib face; if
the fixture could not produce a stall, the fix run would be vacuous.
The sim is kinematic and cannot reproduce the 50/50 AddForce flip
(proven by the flight log, not the sim). Case C is the piece that
makes the baseline stall: without it, `MaybeAdvance` leaves the aim
at seg 89's centre (visible by thin ray from the stall point) and the
kinematic bot slides east around the rib and escapes — but the game
clamps that aim back north, so the real bot stalls.

## Delivery

- **Staged DLL:** `C:\Users\admin\staging\guidebot-seg87-fix\GameMod.dll`
  — MD5 `03a6f0fabed736fe02c584effbd2ee6e`
  (SHA-256 `64aab30ac51953a75f50fb7c21761431ffcc5aa860fc12598d05203fb3af399b`),
  1,965,056 B. **NOT deployed; live is still `53c6d193`.**
- **Branch/commit:** `guidebot-seg87-fix` on `D:/guidebot-seg87-fix-wt`,
  on top of `matcen-washout-fix` HEAD `8a9f81d`. Committed locally at
  the verified state. **No push was made to any remote.**
- **Report:** `docs/reports/guidebot-seg87-fix-2026-11-29.md` (this file);
  local copy `~/workspace/flight-video/guidebot-seg87-fix-2026-11-29.md`.
- **Verifier:** `tools/verify_guidebot_seg87_steering_fix.py`.
- **Sim driver + results:** `~/workspace/flight-video/seg87-fix-work/`
  (`seg87_sim_test.py`, `seg87_sim_results.json`).

## Flight test owed (what to look for)

1. Fly the spawn→key route with the bot leading (TO_GOAL hold is on).
   Watch the bot through room 26 / seg 87: it should stage east
   (toward x≈441, z≈503.75), turn north through the portal's east
   side (x≈442.5, z≈505), and continue into seg 89 / 828 without
   stopping. It should NOT park at (440.2, 54.9, 504.0).
2. In the log, look for `seg87-chute 87->88` lines (the three
   waypoints) and `seg87 Case B gate` lines — the gate log should show
   `dest (444.4, 54.9, 505.8)` with `d(dest,toCentre)` ≈ 4.34 m,
   confirming Case B never fires because the dest is seg 89's centre.
3. The bot should then reach the key (seg 752). If it stalls
   downstream, that is a separate item (the known seg-268/269 tower
   blockage is downstream of this leg, not this fix).

## Action Split Footer

- **You:** flight-test the staged DLL (deploy it when ready — Bob
  verifies and deploys; do not fly a staged build expecting it live).
  Watch room 26 / seg 87 and report whether the bot clears it, plus
  whether the `seg87 Case B gate` lines show the expected values.
- **Coding agent:** no further work on this leg unless the flight
  shows a stall — then the P0 gate log + the stall position scope the
  next fix. Do not touch `GuidebotSteering.cs` for other jobs without
  checking this chute first (the 87→88 leg is now chute-routed).
- **Muse:** once Jason says it is deployed, pull the game log and check
  for `seg87-chute 87->88` lines, the `seg87 Case B gate` values, and
  whether the bot reached seg 752 (or where it stalled next).
