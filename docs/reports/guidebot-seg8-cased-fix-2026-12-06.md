# GuideBot seg-8 Case E fix — Dec 6, 2026

**Status: DONE + VERIFIED + DEPLOYED.** The GuideBot seg-8 stall (flight 2,
Dec 6 ~10:34–10:36) is fixed by a general navigation rule, not a seg-8 hack.
The deployed DLL is live at
`C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`.
**Flight check owed** (bot leaves seg 8, crosses 8→791 near the north edge,
travels north through the 0.5 m slit, exits via 792 into seg 22/23, chain
engages) — not invited here; the disk checks are all that is claimed.

## Log verified

- **Launcher / build:** OLMod repo `C:\Users\admin\olmod\`, branch `live`,
  HEAD `3504ec3` (this job: `38ad8c4` fix + `a95d804` build + `3504ec3`
  verifier, on top of the seg-8 fix `19e6123`). Working tree clean except
  pre-existing untracked files (see §7).
- **Deployed DLL:** SHA-256
  `60fab0bc87f5b2dcf78536f891f23f793687d0e7d34813f1d9c8764f4d864a49`,
  2,112,000 B, re-measured on disk after deploy (== built DLL).
- **Base (pre-deploy) DLL:** SHA-256
  `1cf2381c0d29e39a0d4a67e60181c2d99496d587045866f48ad7872be9be5353`,
  2,109,952 B (the seg-8 fix build, commit `19e6123`). Backup at
  `D:\covertd-prop-door-deploy-backup\guidebot-seg8-cased-fix-2026-12-06\GameMod.dll`
  (hash verified).
- **Level data unchanged:** `.sp` `c528cc22…` and `.zip` `67a0a421…` at both
  game locations; bnodes sidecar `3aa2c27a…` valid at both locations
  (390 nodes / 1,214 edges, 4 chains match).

## Trigger anchor

Flight 2, Dec 6 ~10:34–10:36, log
`~/workspace/flight-video/output_log-2026-12-06-guidebot-flight2.txt`.
The bot froze at seg 8, (514.3, 51.9, 564.8), 13.4 m from the 8→791
portal, for ~57 s. Destination flipped portal centre ↔ own centre
(limit cycle). Case D fired 20× on other legs, 0× on 8→791.
No-progress recovery fired once (log line 16699) and did not unstick it.
0 `[GuidebotBnodes]` lines — the chain never engaged.

## Control check

Case D works: it fired 20× on other legs in flight 2 where the
destination genuinely was the bot's own segment centre (e.g. 16→790).
The gate is not broken in general — this leg never presents a
destination that satisfies it (see §1).

## 1. Exact cause — why Case D never fires on 8→791

**File:** `GameMod/GuidebotSteering.cs`, class
`Robot_DoPathfindMovement_GuidebotSteering`.

**Failing condition:** Case D's gate (line 2017) is
`Vector3.Distance(dest, ownCentre) < 0.5f` — it tests whether the
destination is the bot's own segment centre. On the 8→791 leg the
destination is the seg-8 chute's last waypoint **(514.0, 52.0, 566.5)**,
which is **28.65 m** from the true seg-8 centre **(488.851, 48.983,
553.112)** (computed from the converter intermediate
`output/d3_sp_level01/d3_sp_level01_sp.overload`). The gate can never
be satisfied. The earlier analysis mislabelled the chute waypoint as
"the seg-8 centre"; it is not — it sits at the NE corner of seg 8.

**And even if Case D fired, it would aim at the wrong point.** The
8→791 portal centre is (520.12, 48.98, 553.11), but the only exit out
of the 0.5 m seg-791 slab is the 791→792 doorway at (520.62, 52.81,
569.44) — **16.77 m north** of the portal centre. Aiming at the portal
centre points the bot 16.8 m south of the exit. Case D's own-centre
hold would hold the bot at the portal centre, which is the wrong
place. The fix therefore does not depend on the destination at all.

**Geometry (exact, from the `.overload` intermediate):**

| Quantity | Value |
|---|---|
| Seg-8 centre | (488.85, 48.98, 553.11) |
| Chute last waypoint | (514.0, 52.0, 566.5) |
| Dist waypoint → seg-8 centre | 28.65 m (gate needs < 0.5 m) |
| Portal centre 8→791 | (520.12, 48.98, 553.11) |
| Exit centre 791→792 | (520.62, 52.81, 569.44) |
| Exit projected onto portal plane | (520.12, 52.81, 569.44) |
| Offset (proj − portal centre) | **16.77 m** |
| Seg 791 | 0.5 m thick (X 520.12–520.62), only exit at far north end |

## 2. The general rule — Case E (exit-aligned portal aim)

**File:** `GameMod/GuidebotSteering.cs`. Constants lines 480/485,
Case E block lines 1927–2006 (inserted between Case C and Case D, so
Cases A–C keep precedence and Case E takes precedence over Case D),
helpers lines 2314/2373/2424.

**Rule:** when the onward exit (toSeg→nextSeg portal centre) projected
onto the current portal's plane is offset from the portal centre by
more than `kExitAlignThreshold = 2.0f`, aim at the point on the
portal's face that lines up with the exit (the projection, clamped
inside the portal quad with `kExitAlignInset = 0.75f`, just over the
0.60 m bot radius), pushed 1.5 m beyond the plane along the portal
normal. Re-asserted every frame until the segment changes, so the
re-aim HOLDS persistently.

**Fires when:** `haveNormal` true; `pos + 2 < len` (an onward segment
exists); `GetPortalCentre(toSeg, nextSeg)` succeeds; the bot is not
within push-through range of the portal centre
(`Distance(botPos, pc) > 1.5 m`); no chute is active (guard calling
`TryChuteDestination` / `TrySeg87ChuteDestination` /
`TryDescentDestination` / `TryTowerMazeDestination` — the chute owns
the destination while it applies, for blade avoidance); and the offset
exceeds 2.0 m.

**General, not a hack:** reads only the route, the portal quads, and
the portal normal. No segment numbers or coordinates are hardcoded.
The 2.0 m threshold sits well above aligned-portal noise (~1 m) and
well below the misaligned cases (~16 m).

**Helpers:** `TryGetPortalQuad` (the four vertices of the shared
portal, same side-finding as `GetPortalCentre`),
`TryClampPointToPortalQuad` (centroid-pull binary search with a
half-plane inside test, margin-inset — the quad is convex, so the
inside set is convex and the search is monotonic),
`IsPointInsidePortalQuad` (point at least `margin` inside every
edge's half-plane toward the centroid). All fail-open on any exception
(return false, so the rule silently no-ops and the old behaviour
applies).

## 3. New aim points

Computed independently from the `.overload` geometry (the verifier
re-computes them; see §5). Note: the investigation's first estimate
of the 8→791 aim was (521.62, 52.81, 567.13), from an axis-aligned
clamp. The code's centroid-pull clamp gives **(521.62, 52.21,
566.88)** — the authoritative aim, 0.6 m lower in Y and 0.25 m
further south in Z. Both are valid exit-aligned aims near the north
edge; the code's is the one the DLL actually produces, and the
verifier proves it.

| Leg | Offset | Fires? | Aim point |
|---|---|---|---|
| **8→791** (next 792) | 16.77 m | **yes** | **(521.62, 52.21, 566.88)** |
| **790→789** (next 8) | 15.80 m | **yes** | **(455.58, 52.54, 538.84)** |
| 16→790 (next 789) | 0.98 m | no (aligned) | — |
| 789→8 (next 791) | 0.00 m | no (aligned) | — |
| 789→790 (next 16) | 0.98 m | no (aligned) | — |

Notes:
- The 8→791 aim is 14.22 m from the portal centre (not the portal
  centre), 1.5 m beyond the portal plane (X = 520.12 + 1.5 = 521.62,
  past seg 791's east face at 520.62, i.e. inside seg 792), and its
  Z (566.88) is 2.55 m south of the 791→792 doorway centre (569.44).
  The ray from the frozen bot (514.3, 51.9, 564.8) toward the aim
  crosses the portal plane at (520.12, 52.14, 566.46), inside the
  quad (0.75 m inset), north of the portal centre — the bot crosses
  near the north edge, lined up with the exit.
- The prompt named the west-side leg as "789→790"; that leg is
  actually ALIGNED (offset 0.98 m, correctly no-ops). The genuine
  second firing case on the west side is the forward leg **790→789**
  (offset 15.80 m), which the verifier proves with the same rule.
  Its portal quad is small (a doorway), so the clamped aim lands
  1.09 m from the portal centre — the best point on that face toward
  the exit.
- Case D is unchanged and still present (line 2007, gate line 2017);
  it works as before on aligned legs.

## 4. Build

- `tools/build-guidebot-seg8-cased-fix.bat` (new, same pattern as the
  seg-8 fix build script) → `tools/build-guidebot-seg8-cased-fix.log`.
- **Build succeeded, 0 errors**, restore + rebuild rc=0. Two warnings,
  both pre-existing: CS0162 unreachable code in `GuidebotSteering.cs`
  (line 4592 = the old line 4361 + 231 added lines) and CS0414
  `MPLevelSelect.filterNotFound` (unrelated file).
- Built DLL: SHA-256
  `60fab0bc87f5b2dcf78536f891f23f793687d0e7d34813f1d9c8764f4d864a49`,
  2,112,000 B. Differs from the base build (as expected: +231 lines,
  0 deletions, `GuidebotSteering.cs` only).

## 5. Verifier result

**Verifier:** `tools/verify_guidebot_seg8_cased_fix.py` (one named
reusable artifact), `--phase pre` and `--phase post`.
Read-only; never edits, builds, or deploys.

- **Pre: 30 PASS, 0 FAIL.**
- **Post: 16 PASS, 0 FAIL.**

Decisive checks (all independent of the fix's own code — the geometry
is computed from the `.overload` intermediate, and the gate is a
faithful Python port fed by the flight-2 log):

- **P5a** — 8→791 offset 16.77 m > 2.0 (fires); aim
  (521.62, 52.21, 566.88), 14.22 m from the portal centre.
- **P5b** — 790→789 offset 15.80 m > 2.0 (fires); aim
  (455.58, 52.54, 538.84).
- **P5c** — aligned legs correctly no-op (16→790 0.98 m, 789→8
  0.00 m, 789→790 0.98 m, all ≤ 2.0).
- **P5d** — Case D gate provably cannot fire on 8→791: chute
  waypoint 28.65 m from the true seg-8 centre (gate needs < 0.5 m).
- **P5e** — ray from the frozen bot through the Case E aim crosses
  the portal plane inside the quad (0.75 m inset), 2.98 m from the
  exit doorway centre Z, north of the portal centre.
- **P5f** — gate replay over all 65 flight-2 POS LOG samples: the
  gate fires iff the chute is inactive (59 fires, 6 chute-blocks,
  0 contradictions); all fire aims within 0.05 m of
  (521.62, 52.21, 566.88); first fire t=558.1 (the moment the bot
  reaches the last chute waypoint and the chute hands back), last
  fire t=619.3; early approach (t<558) chute-blocked 3/3.
- **P5g** — the gate fires on EVERY steady-state frozen frame
  (51/51 at the frozen position) — the re-aim HOLDS persistently.
- **P5h** — gate correctly no-ops on aligned leg 16→790 and when the
  bot is already at the portal.

The other pre checks: build log clean, built DLL differs from base,
Case E markers (7) + Case D markers (12) + probes (MaybeFire Prefix
4, Finalizer 5, light 4) + MaybeFire fix (6) + purple/fire/reflection
(7) + scaffolding/fix #1/fix #2/beams (55) + HoldPortalLine A/B/C (4)
all present in the built DLL; branch `live`, HEAD descends from
`19e6123`; Case E shape + order (A<B<C<E<D) in source; protected
files untouched; no unexpected repo changes; sidecar valid at both
locations; `.sp`/`.zip` unchanged; live DLL still the base build;
game not running.

Post checks: backup DLL is the base build; deployed DLL == built DLL
(hash + size); `.sp`/`.zip` unchanged; all markers present in the
DEPLOYED DLL; sidecar valid at both locations; game not running.

## 6. Deploy

- Backup: `D:\covertd-prop-door-deploy-backup\guidebot-seg8-cased-fix-2026-12-06\GameMod.dll`
  — base build `1cf2381c…`, 2,109,952 B (hash verified).
- Deployed to `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`
  ONLY (no other location). Verified on disk after deploy:
  SHA-256 `60fab0bc87f5b2dcf78536f891f23f793687d0e7d34813f1d9c8764f4d864a49`,
  2,112,000 B — identical to the built DLL.

## 7. What was NOT touched

- The 9 diagnostic probes (MaybeFire Prefix/Finalizer, LiveLightProbe,
  DoorProbe3, etc.) — all still in the DLL (markers verified).
- The matcen-lights disable, fire zone, purple fix, MaybeFire fix,
  door logic, converter, and editor repos — untouched.
- The `.sp`, `.zip`, and bnodes sidecar — unchanged at both locations.
- OLMod is LOCAL ONLY — committed at every verified state, **never
  pushed**. Commits: `38ad8c4` (fix), `a95d804` (build script + log),
  `3504ec3` (verifier), plus this report.
- Pre-existing untracked files left alone (not in the diff):
  `GameMod/HostageBillboard.cs`, two guidebot reports,
  `tools/__pycache__/`, `tools/verify_reflection_probe_fix.py`.

## Proven vs. Open

**Proven (on disk):**
- Why Case D never fires on 8→791 (28.65 m vs the 0.5 m gate).
- The Case E rule fires on 8→791 and 790→789, no-ops on the three
  aligned legs, and its aim points are the exit-aligned points
  computed independently from the `.overload` geometry.
- The gate fires on every steady-state frozen frame (the re-aim
  holds) and does not fire while a chute is active.
- The built DLL is clean (0 errors), contains Case E + all prior
  fixes/probes, and is the DLL now deployed (hash + size verified).

**Open (needs flight, not claimed here):**
- Whether the bot, aimed at (521.62, 52.21, 566.88), actually crosses
  8→791, travels north through the 0.5 m slit, and exits via 792 —
  the geometry says the ray crosses the portal face inside the quad
  near the north edge, but only a flight proves the bot follows it.
- Whether the west-side leg 790→789 (aim 1.09 m from the portal
  centre on a small portal) behaves in flight — the rule fires there,
  but the improvement over the portal-centre aim is small.
- The bnode chain still has to engage after the bot exits 792
  (0 `[GuidebotBnodes]` lines in flight 2 — the chain never engaged
  because the bot never got outside).

## Flight check owed (when Jason says go)

Bot leaves seg 8, crosses 8→791 near the north edge, travels north
through the 0.5 m slit, exits via 792 into seg 22/23, chain engages.
Watch the log for the `portal-crossing exit-aligned aim 8->791` line
and confirm the destination is (521.62, 52.21, 566.88), not the portal
centre (520.1, 49.0, 553.1).
