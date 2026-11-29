# GuideBot seg-1389 outdoor stall — steering fix (Nov 29, 2026)

**STAGED ONLY — live untouched.** Staged DLL `058718dec83634d5fa2501581897d23e`
(Release, built on HEAD `009fd1e` + this fix) at
`C:\Users\admin\staging\guidebot-seg1389-steering-fix\GameMod.dll`.
Live DLL is still `294b5aa2` (matcen ping-pong). **NOT deployed.**

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-11-28_flight-mismatch.txt`
  (Nov 28, 2026 flight; live DLL at the time was the combined build with the
  seg-8 chute). 6,226 GuideBot lines. Deployed file hashes from the log's
  flight: live L1.sp `04d7de88` (tower build) at both game locations at the
  time; live L1.sp is now `28ed89b3` (passkey build, Nov 29) — the slab
  below is verified in `04d7de88`; it has NOT yet been re-checked in
  `28ed89b3` (same converter output, expected to persist — open check).
- **Trigger anchor:** L21673–L22405 stuck-watch: bot pins at
  `(568.0, 66.9, 552.0)` in seg 1389, vel exactly `(0.0, 0.0, 0.0)`,
  `stay` 635 → 9280, `goal=GO_TO_KEY/-1`, `leg=off-route`,
  `nearest-doorway=1442->1437 30.1m`, dest `(568.0, 70.5, 552.0)`,
  index=25. Approach (L21639): bot in seg 1389, dest `(568.0, 70.5, 552.0)`,
  from `(560.4, 66.7, 550.6)`, vel `(17.5, -0.1, 0.3)` — flying fast
  eastward into 1389, then pinned 3.6 m below its aim. Bot NEVER leaves
  1389 in that play.
- **Control check:** steering sim, pristine (dmesh world), `spawn_key`:
  STUCK t=31.1 seg 8 idx 50 at `(488.68, 46.5, 553.47)` — reproduces the
  known seg-8 stall exactly. With the seg-8 chute: STUCK t=44.0 seg 1249
  idx 62 at `(535.62, 46.22, 541.7)` — reproduces the Nov 28 fixed run
  exactly (clears seg 8, stalls at 1249). The method distinguishes a
  clean leg from a stall. The live route (1257 → 1322 → 1387, all `All`
  cells) is verified continuous with zero non-`All` segments; 1389 is on
  NO route — the bot drifted there off-route.
- **Proven vs. Open:**
  - **Proven:** the 1389 pin is a collision-ceiling pin (geometry), NOT a
    pathfinding=None stall — the STOP gate in the prompt does not trigger.
    The bot has a valid all-`All` route; the flag does not cause the pin.
  - **Proven:** the descent stall at 1354/1353 (buried cells) is real and
    is fixed by the descent chute in this job (sim).
  - **Proven:** the fix clears 1389 and the descent and reaches the
    tower-complex entrance (seg 1711) in the sim — see §6 below.
  - **Open:** the key room (seg 752) is NOT reached — the bot stalls at
    seg 268/269 inside the tower complex (solid-wall / maze blockage,
    found only because this fix let the bot reach the tower for the first
    time). Separate job: tower-complex route proving.
  - **Open:** the chunk-11 slab has not been re-checked in the current
    live .sp `28ed89b3` (verified only in `04d7de88`).
  - **Open:** the return leg (key room → tube) keeps stock behaviour and
    is unproven — the same buried cells likely block the climb back.
  - **Open:** the live DLL is `294b5aa2` (matcen ping-pong); this staged
    DLL needs Jason's go before any deploy. Flight owed on the staged
    build once deployed.

## Phase 0 pin-down — the 1389 pin (geometry, not a None-flag cell)

**Blocking geometry (verified in the LIVE .sp binary, `live_L1_04d7de88.sp`,
parsed with `inspect_sp_binary.py`):** chunk 11 collision mesh
(`d3_sp_level01__CollisionMesh0011_000`) holds a **0.5 m thick horizontal
slab**: up-facing face at **y = 68.00**, normal (0, 1, 0), area 46,701 m²,
verts (365.12, 68.0, 368.1), (675.5, 68.0, 669.03), (675.5, 68.0, 368.1);
down-facing face at **y = 67.50**, normal (0, -1, 0), same footprint;
footprint **x[365.1, 675.5], z[368.1, 669.0]** — the entire outdoor area.
A second plate at y 75.0–75.5 covers the eastern part (key-room area).
Bot centre y=66.9 + radius 0.60 = **67.5 = the slab underside exactly**.
The bot is wedged UNDER the slab; its aim (70.5) is ABOVE it. Exact
constant position and exactly-zero velocity (no jitter, no sliding)
match a flat-ceiling pin.

**Mechanism — terrain-lift misreads a ceiling as ground (Fix C, Nov 23):**
`GuidebotSteering.cs` `LiftDestinationForTerrain` (~L1655): when the
destination sits in an outdoor terrain cube, a downward raycast from
40 m above it takes the FIRST hit and lifts the dest to hit + 2.5 m
(only up, cap +20 m). The guard comment assumes "a terrain cube is
open-top, so the first hit below the ray start IS the ground — there is
no ceiling above the dest to confuse it." That assumption is FALSE: the
downward ray from (568, 92, 552) hits the slab's top face at **y=68.0**
(live .sp collision raycast), NOT the terrain at y=42.96. So the lift
sets the dest to 68.0 + 2.5 = **70.5 — above the slab** — while the bot
is below it. The lift fires on EVERY outdoor dest below y=68 in the
slab's rectangle, so it is broken for the entire outdoor area, not just
seg 1389. The lift runs AFTER HoldPortalLine (which contains the chute)
in the DoPathFollow postfix, so a pure waypoint sequence CANNOT work —
the lift would lift the chute's waypoints to 70.5 too. Any fix must
address the lift itself.

**Sim reproduction (corrected live-collision world):** the Nov 19 dmesh
(rooms + terrain tiles only) does NOT contain the chunk-11 slab, so the
first pindown run did not reproduce 1389 (the lift's ray hit terrain at
42.96, no lift, bot flew low and stalled at seg 1354 instead). With the
live-collision world (`live_collision_dmesh.py`, 83,373 tris from the
live .sp): baseline still reproduces the seg-8 stall exactly, and the
pindown (live route + chute + lift) stalls at seg **1367** idx 66 at
(568.0, 66.9, 488.0), aim (568.0, 70.5, 488.0), contact tri the slab's
down-face, normal (0, -1, 0), contact_dist 0.6. Same mechanism (pin at
y=66.9, aim 70.5, slab down-face), different segment than the live
flight (1367 at z=488 vs 1389 at z=552): the sim's lookahead lets the aim
drift south under the slab while the bot slides along it, whereas the
live DLL's off-route path re-creation froze the aim at 1387's lifted
dest. The mechanism — and the fix — is the same.

## Second stall on the same route — descent (seg 1354/1353), also Phase 1

After the lift is fixed (bot stays low), the sim stalls at the vertical
descent 1355 → 1354 → 1353 → 1352 (x=568, z=456), at (568.0, 42.57, 455.99),
idx 70 (route seg 1353), aim (568, 42.58, 456). The route descends into
cell 1353 (y[32,40]), but the terrain at (568,456) is at **y=40.08**
(verified in BOTH the dmesh and the live .sp collision terrain, chunk 34)
— 0.08 m ABOVE the cell top (40.0), so the whole cell is buried. The bot
(radius 0.6) cannot get its centre below ~40.68, so it can never enter
1353. The lift raises the buried dest (568,36,456) to terrain+2.5 =
**42.58**, which sits in the WRONG segment (1354, y[40,48]) — the bot
flies to it, arrives, but the index cannot advance (bot is not in 1353),
so it deadlocks at its own aim. The DLL's ResyncPathIndex would make the
bot bob between (568,44,456) and (568,42.58,456) in the game, not
progress. The descent is blocked with or without the lift. Cells 1352
(568,28,456) and 1414 (584,28,456) are also buried at their centres
(terrain 40.08 and 30.33 vs centres 28). The bot must bypass 1353/1352
and rejoin the route further along.

**Terrain (live .sp chunks 33/34, authoritative):** z=456: 40.1 (568) →
34.5 (576) → 30.3 (584) → 27.5 (592) → 24.8 (600) → 24.7 (608) → 26.2
(616). Tower entrance (z 440–452, x 576–600): 23–30. A diagonal descent
from (568,52,456) to (582.3,29.2,446) clears the LIVE terrain by
3.8–11.5 m throughout. (The Nov 19 dmesh has phantom spikes the live
.sp's hole-cuts removed: 48.0 at (592,456), 50.3 at (584,448), 49.7 at
(580,448), 43.1 at (584,440) — hence the sim must use the
live-collision world, not the dmesh.)

## Phase 1 fix (DLL only, no geometry change, no .sp change)

File: `GameMod/GuidebotSteering.cs` (+136 lines, pure insertions, BOM +
CRLF preserved). Baseline at build time: OLMod `guidebot-combined` HEAD
`009fd1e` (the DataClaw pilot commit — the 1389 work was rebased onto it
per the prompt: preserve every newer commit, work on top of HEAD; the
original baseline `66aee23` is an ancestor of `009fd1e`).

**Edit 1 — lift reachability guard in `LiftDestinationForTerrain`:** after
computing `liftedDest`, raycast from the bot's current position toward
it; if blocked within `distToLifted`, return (do NOT lift). Same mask
`~(1 << 11)` (everything except the robot layer),
`QueryTriggerInteraction.Ignore`; guarded by `distToLifted > 0.05f`.
Fail-open: a blocked ray (or any exception) leaves the dest alone — not
lifting can never pin the bot under a ceiling. Header comment corrected:
the "open-top terrain cube" assumption is FALSE (chunk-11 slab).
Hand-verified: bot→(568,70.5,552) ray passes through the slab (enters at
y=67.5, exits at 68.0) → blocked → no lift; bot→hill dest (568,57.68,472)
ray clears the terrain by ~1.3 m → lift allowed (Fix C preserved).

**Edit 2 — descent chute:** `kDescentWaypoints` (4 points, heights from
the LIVE .sp terrain): (568.0, 52.0, 456.0), (576.0, 44.0, 452.0),
(582.0, 36.0, 449.0), (582.3, 29.2, 446.0) — the last is 1711's centre
(handoff to stock). `TryDescentDestination` mirrors `TryChuteDestination`
(IsPassed + forward guard, `kWaypointReach` = 2.0). Wired into
HoldPortalLine (PrefixInner) right after the seg-8 chute call, logging as
`"descent-chute " + fromSeg + "->" + toSeg`. Forward legs only; return leg
keeps stock behaviour (unproven — separate job if it stalls).

**Leg gate — order-based:** `DescentOrderIndex` (1355:0, 1354:1, 1353:2,
1352:3, 1414:4, 1711:5): fire when both leg ends are descent segments and
fromIdx < toIdx. (An adjacent-leg-only gate failed in the sim because the
stock lookahead skips a segment — leg (1354,1352) when 1353's centre is
ray-visible.) The return leg runs the order backwards, so it falls
through to stock.

**Sim fidelity note (ResyncPathIndex):** the sim models the DLL's resync
(PORTAL-AWARE: while the bot aims at a portal centre the target is
pos+1, not pos). A non-portal-aware resync breaks the tube portal advance
(bot stalls at seg 790 aiming at its own segment centre). With the
portal-aware resync the bot clears the tube, the descent, and reaches
1711.

**Seg-8 chute (unchanged):** 8 waypoints (458,52,540) … (514,52,566.5);
fires only on legs 790→789, 789→8, 8→791; return leg keeps stock.

## Verification — new verifier, full PASS

Verifier: `tools/verify_guidebot_seg1389_steering_fix.py` (new file; the
Nov 28 `tools/verify_guidebot_steering_fix.py` was NOT edited). It parses
both waypoint sets FROM the .cs, rebuilds the DLL, checks the built DLL
strings, the git scope vs baseline `009fd1e`, staged == built, live
untouched, and runs the sim (baseline control + fix run) against the
live-collision world.

**Build:** MSBuild 17, standalone `/t:Restore` then `/t:Rebuild`,
`/p:Configuration=Release`, in a clean worktree
(`D:\guidebot-1389-wt`, detached HEAD `009fd1e` + only
`GuidebotSteering.cs` modified — the main tree carries the concurrent
side-chat hostages WIP, which must not leak into this build). Build
succeeded, 0 errors, 2 warnings — only the two acceptable pre-existing
ones: CS0162 at `GuidebotSteering.cs(2890,21)` (test-flight hold,
`return true` after `if (!kHoldGuidebotToGoal_TestFlight)`) and CS0414 at
`MPLevelSelect.cs(14,29)`. **Correction:** the first build used the
default (Debug) config and staged DLL `50a75a5f…` (2,023,936 B); that was
wrong — the project's staged DLLs are Release. Rebuilt Release and
re-staged; the Debug DLL is superseded and must not be flown.

**Staged DLL (Release):** `C:\Users\admin\staging\guidebot-seg1389-steering-fix\GameMod.dll`,
MD5 **`058718dec83634d5fa2501581897d23e`**, SHA-256
`58dd43290c4d6d59f42ef99ee34b98138d14a6bba47b63013cc057b707431348`,
1,946,112 B. Strings verified in the DLL: `descent-chute`,
`LiftDestinationForTerrain`, `TryDescentDestination`, `kDescentWaypoints`,
`TryChuteDestination` (seg-8), `FrameCycle`, `AnimatedDef`,
`matcen_frame23` (cycling regression — matcen/pillar/datapani code
present), `DataClawMotion` (committed in HEAD `009fd1e`, expected
present). `HostageBillboard` absent (side-chat WIP correctly excluded).
Live DLL still `294b5aa250189aa49bb67438fc43c64c` (matcen ping-pong) —
untouched.

**Verifier bug, fixed honestly:** the first §3 run FAILED
("built DLL missing utf-16le string: 'descent-chute'") even though the
bytes ARE in the DLL. Root cause: the verifier decoded the whole DLL as
utf-16le and substring-matched — an alignment-dependent check. A string
stored at an odd byte offset misaligns the decode and the substring
silently vanishes. Fixed §3 to search for the UTF-16LE BYTES directly
(alignment-independent) and re-ran: §3 PASS. The DLL was never wrong;
the check was.

**Verifier output (full run):**
```
== §1 build (MSBuild Restore + Rebuild, Release) ==
  ok: Restore rc=0
  ok: Rebuild rc=0, no errors, warnings only ['CS0162', 'CS0414']
  built DLL: .../GameMod/bin/Release/GameMod.dll  MD5 058718dec83634d5fa2501581897d23e
      SHA-256 58dd43290c4d6d59f42ef99ee34b98138d14a6bba47b63013cc057b707431348
== §2 source markers ==
  ok: kChuteWaypoints: 8 points parsed from the shipped source
  ok: kDescentWaypoints: 4 points parsed from the shipped source
    (568.0, 52.0, 456.0)  (576.0, 44.0, 452.0)  (582.0, 36.0, 449.0)  (582.3, 29.2, 446.0)
  ok: descent call site, order gate, lift guard and log tag present
  ok: FrameCycle/AnimatedDef absent from GuidebotSteering.cs (cycling code untouched)
== §3 built-DLL strings ==
  ok: new + seg-8 chute utf-16le strings present: ['descent-chute', 'seg8-chute']
  ok: method/field/cycling/DataClaw names present
  ok: HostageBillboard absent (clean worktree build, no WIP leak)
== §4 git scope vs baseline 009fd1e ==
  ok: branch HEAD (detached worktree)
  ok: baseline 009fd1e is an ancestor of HEAD
  ok: diff vs 009fd1e touches only: GameMod/GuidebotSteering.cs,
      docs/reports/guidebot-seg1389-steering-fix-2026-11-29.md,
      tools/verify_guidebot_seg1389_steering_fix.py
== §5 staged DLL == built DLL; live untouched ==
  ok: staged MD5 == built MD5: 058718dec83634d5fa2501581897d23e
  ok: staged DLL is not the old matcen DLL 294b5aa2
  ok: live DLL untouched (MD5 294b5aa250189aa49bb67438fc43c64c)
== §6 steering sim (mandatory: executes the changed path) ==
  ok: baseline reproduces the stall: STUCK t=31.1 seg 8 idx 50 at
      [488.68, 46.5, 553.47] (0.00 m from the known stall point)
  fix sim SUMMARY: reached_1711=True max_idx=85 (idx_1711=73)
      seg8_cleared=True slab_pin=False final_stall_seg=268
      final_stall_pos=[572.21, 34.5, 393.55]
  ok: bot CLEARS seg 8, clears 1389 (no slab pin), flies the descent
      chute and REACHES seg 1711 (tower-complex entrance) with the
      shipped waypoints
  NOTE: fixed run then stalls at seg 268 -- the known downstream
      seg-268/269 indoor-wall item, NOT this fix; it is an open item,
      not a verifier failure
VERDICT: PASS
```
(§1–§5 run on DarkCort in the clean worktree; §6 runs on the VM with
`--sim-only`. The §1–§5 output above is the worktree run; §6 is the VM
run. Both PASS.)

## New finding — seg 268/269 indoor wall (separate job, NOT this fix)

The bot reaches the tower-complex entrance (1711) and winds through
1710 → 263 → 889 → 890 → 264 → 891 → 892 → 266 → 893 → 894, then stalls
in seg 268 at (572.21, 34.5, 393.55), idx 85 (route seg 269), aiming at
269's centre (585.8, 35.6, 390.2), contact_dist 0.6 against a sloped
surface (normal (-0.81, -0.15, -0.57), RenderMesh0095_004).

- Seg 268 bbox x[571.26, 580.99], y[30.02, 41.12], z[385.25, 395.07];
  seg 269 bbox x[580.99, 590.53], same y/z. Shared face at x=580.99 is
  the FULL rectangle (11.1 m tall, 9.8 m wide); its centre
  (580.99, 35.57, 390.16) is the sim's portal point.
- The doorway IS open at (y 32–36, z 390) — rays there pass clean — but
  the face CENTRE is blocked by a surface at x=580.51 (0.48 m inside
  268), and the bot is wedged on a DIFFERENT sloped surface in the
  northwest corner (572–573, 34–35, 393–396) right at the 894 entry.
  The bot enters 268 at the west side (x≈572.5, from 894's centre) and
  the straight line to the east portal clips that surface.
- A free-air grid scan of 268 (y=35) shows a maze: the northwest is
  blocked, a corridor runs along z=388–391, but candidate bypass
  waypoints (576,35,392) and (578,35,390.5) sit INSIDE collision
  geometry (min_tri_dist 0.58 and 0.18 < bot radius 0.6), and the path
  from the doorway (580.5,33,390) into 269's centre is blocked by
  another surface at (582,33.7,390). A single waypoint does not fix it;
  the room needs a threaded multi-waypoint route.
- This is a tower-complex route-proving job (~115 indoor segments, never
  flown, each potentially a maze), NOT a targeted chute. It needs its
  own pin-down (which portals are actually open, which rooms have
  blocking protrusions, whether a different route to the key room
  exists). It is recorded here as OPEN, not as a Phase 1 failure.

## Secondary (diagnose + report only)

Both plays start with the bot stuck in terrain cube seg 1041 at
~(445.6, 54, 513–518). Not investigated in this job (out of scope);
noted for the record.

## Action Split Footer

- **You:** deploy the staged DLL `058718dec83634d5fa2501581897d23e` ONLY
  when you say go (staged only now; live is still `294b5aa2`). Flight
  check once deployed: direct the bot with Q out of the tube — it should
  clear the outdoor area (no pin at 1389 / y≈66.9), fly the descent
  (x≈568–582, z≈456→446), and reach the tower complex; it will then
  stall at seg 268/269 (known open item — do not report that as a
  regression of this fix). Also re-check the chunk-11 slab in the
  current live .sp `28ed89b3` if you want it confirmed there.
- **Coding agent:** (no further coding in this job) — the next job is
  the tower-complex route proving (seg 268/269 indoor wall). Do not
  touch: live game files, live DLL, live .sp/.zip/.mission/`_EN.txt`;
  `RotatingLights.cs`; ScreenProbe / pixel-probe code; the matcen
  FrameCycle / ping-pong code.
- **Muse:** after Jason's go + deploy, fetch the game log and confirm:
  no slab pin outdoors, descent flown, bot reaches the tower complex;
  record the 268/269 stall as the next job's starting point.
