# Job A — DLL: matcen stock lights disabled (Rank 3); door-glow fix BLOCKED (Rank 1A disproven)

> Build + stage only. NOTHING deployed. Branch `glow-matcen-fix`, local only, never pushed.
> Staged DLL: `D:\staging\glow-matcen-fix\GameMod.dll`, MD5 `1dcc8854e9410948ec8818f121122881`,
> SHA-256 `0b985bf46de413182598e4cab463317b3132892a34a6760ad59921f560f9ec9f`.

## Flight / Bug Diagnosis Header

- **Log verified:** live L1 build — GameMod.dll `f3a3a2c6` (SHA-256 `3eaa7fe39160daba20fa8f749b52e2bdb28b422fdb5c6979b6c1a4192d750e77`, re-measured on disk), L1 `.sp cbfcfe87` + zip `82e033aa`. Dec 3 morning flight log (`output_log.txt` 07:03, 1.2 MB, 17,439 lines).
- **Trigger anchor:** Jason's flight Dec 3 ~07:05 — exit doors still purple; Antigravity audit Dec 3 ~08:00 blamed `alien_door_01_glow`.
- **Control check:** Door 20 (`entity_DOOR_FACTORY1`, hidden behind COB_DOOR prop) has 0 glow panels and reads neutral. Every check below was also run against a second ALIEN2 door (Door 23) — same result as Doors 94/95.
- **Proven vs. Open:** Rank 3 (matcen lights) proven and implemented. Rank 1A (door glow) DISPROVEN as the runtime cause — see below. The purple doors' true cause is OPEN.

## Baseline gate — PASS (byte-exact)

- Branch/worktree reproducing live: `D:\swatter-redo-olmod-wt @ 36106d8 [swatter-redo-hp500-firedamage]` (HEAD is exactly the baseline; no newer commits to preserve).
- Baseline rebuild (MSBuild Restore + Rebuild, Release; only the 2 pre-existing warnings CS0162/CS0414) reproduces live byte-exact: SHA-256 `3eaa7fe3…e77`, MD5 `f3a3a2c6ded7513c8207d4039d68f244`, 2,043,392 bytes.
- Exemption verified present in the baseline source before any edit: `DoorSkinFix.cs:101` ("alien_door_01_glow is NEVER touched"), `:172` (`kGlowMaterialName`), `:450`.

## Rank 1A — BLOCKED: the audit's root cause is wrong at runtime

The audit measured the STOCK prefab (`resources.assets`) and the `.sp` and concluded the purple on Doors 94/95 comes from `alien_door_01_glow` on the trans panels, preserved by the `DoorSkinFix.cs` exemption. The Dec 3 flight log — the very log the prompt cites — proves the opposite at runtime:

- `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 filled_null=4 filled_stock=4 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0` — **skipped_glow=0**: no glow renderer was skipped on any door.
- Every trans panel on all 7 ALIEN2 doors holds the neutral clone at load AND at 30 s, e.g. Door 94: `renderer=alien_door_4x6_trans_panel_R001 slots=[alien_door_02 tex=D_1top | alien_door_02 tex=D_1top]`; DoorProbe2 confirms `shader=Standard color=(1.00,1.00,1.00,1.00) tex=D_1top` on both shared and instance materials. Same for Door 95 and Door 23 (control second door).
- The string `alien_door_01_glow` appears **0 times** in the entire 17,439-line flight log.
- The Nov 30 trans-panel fix (`TrySkinGlowRenderer`, `DoorSkinFix.cs`) already replaces slot 0 (glow) with the clone whenever a later slot holds a stock material — the exemption is a routing decision, not a preservation: the glow is gone from every panel before the first frame renders.

Consequence: implementing Rank 1A as specified would be a runtime no-op for L1 (no glow slot left to neutralize) and would change only the `[DoorSkin]` counts (the Skin path via `TryFillSlots` would count the panels' stock slot 1 as `filled_stock`, 4 → 18) while changing zero pixels — and for other levels it would alter null-slot handling on glow renderers (`TryFillSlots` fills nulls; `TrySkinGlowRenderer` preserves them) with no proven benefit. **No `DoorSkinFix.cs` change was made.** The verifier's V7 re-checks all of the above from the log on every run.

**Open (needs a corrected diagnosis, not this job):** the purple doors' true cause is still unknown. Leading pointers from the evidence already in hand: the `D_1top` texture itself (every panel renders with it — its own pixels are the next thing to check); the lighting falling on the cloned panels; the matcen `_shield` (`forcefield6`) material (not touched here). Do NOT re-dispatch Rank 1A as written.

## Rank 3 — IMPLEMENTED: matcen stock lights disabled

The audit's matcen claim was independently verified on disk (UnityPy 1.25.4 on `resources.assets`, script `D:\temp\dump_matcen_lights.py`): the stock `entity_special_matcen` prefab carries 3 enabled lights — `matcen_fill (001)` RGB(219,113,255) int 8.0 range 9.0 (Spot), `matcen_key (001)` RGB(209,153,255) int 3.38 range 9.12 (Spot), `matcen_kicker (001)` RGB(219,113,255) int 8.0 range 1.33 (Point). (Minor correction to the audit: two are Spot lights, not Point lights; the disable is type-agnostic.) `MatcenSkinFix.cs` never touched them (verified in source).

Change (`GameMod/MatcenSkinFix.cs` only, +110/-0):

- `DisableMatcenLights(RobotMatcen)` — disables every enabled `Light` under a sidecar-matched matcen's root (same rule as `DoorPropMirror.HideDoorLights`: ALL lights, not just purple ones), atomic rollback on exception, one log line: `[MatcenSkin] matcen lights disabled: N (names) at (x, y, z)`.
- `ShouldDisableMatcenLight(bool enabled)` — pure decision (`return enabled`), harness-testable by IL.
- Called from `LoadSidecarPatch.Postfix` after the sidecar parses, gated per matcen by the existing `FindMatch` (0.05 m) against the sidecar entries — general, never position-gated, stock levels / unmatched matcens untouched, fail-open everywhere.
- The matcen `_shield` material was NOT touched (out of scope for this job).

## The change (files touched)

- `GameMod/MatcenSkinFix.cs` — +110 lines, 0 deletions.
- `tools/verify_glow_matcen_fix.py` + `tools/verify_glow_matcen_fix_probe.ps1` — the verifier (new).
- `docs/reports/glow-matcen-fix-2026-12-03.md` — this report (new).
- `GameMod/DoorSkinFix.cs` — NOT touched. Converter repo — NOT touched. Live game folders — NOT touched.

## Verifier — PASS (0 failures)

`tools/verify_glow_matcen_fix.py` — V1 staged DLL; V2 reflection (new methods present, Swatter HP 500, FireDamage D3 numbers, DoorSkinFix exemption unchanged); V3 token-normalized IL diff vs live; V3b IL text behavior; V4 live untouched; V5 git scope/local-only; V6 FireDoor wiring in live `.sp`; V7 Rank 1A blocked-evidence from the flight log. Full log: `D:\temp\verify_glow_matcen_fix.log`.

- IL diff vs live `f3a3a2c6`: live methods 4065 → staged 4067 (+2); **0 only-in-live; 0 IL-differing except `GameMod.MatcenSkinFix+LoadSidecarPatch::Postfix`; only-in-staged exactly the 2 new methods** (`DisableMatcenLights`, `ShouldDisableMatcenLight`, both `GameMod.MatcenSkinFix`).
- IL text: `DisableMatcenLights` calls `GetComponentsInChildren` + `Light.set_enabled(false)` and logs "matcen lights disabled"; `ShouldDisableMatcenLight` is `ldarg.0; ret`; Postfix IL calls `DisableMatcenLights` + `FindMatch`.
- Verifier-fix note: the first run failed 3 checks while the build was independently proven good by the raw V3 output. All 3 were check-implementation errors, criteria unchanged: (1) `TrySkinGlowRenderer` lives on nested `DoorSkinFix+ApplyDoorSkinsPatch`, not on `DoorSkinFix` — the probe looked on the wrong type; (2)/(3) the expected IL signature strings carried an `Overload.` namespace prefix the nilhash dumper does not emit. Documented in the verifier header; the build was not touched between runs.

## Preservation baseline (repeated from measurement, not copied)

- Swatter: HP 500 (`kSwatterHp = 500f`, reflection-measured); redo aim + Goblins 55 HP + kinematic — unchanged by IL diff (no method outside `MatcenSkinFix` differs).
- FireDamage: 2.0 HP/jet/0.5 s (`kDamagePerTick = 2`, `kTickInterval = 0.5`, reflection-measured), player only, FireDoor untouched.
- Door stay 3.0 s / key mirror / matcen Squidnew skin / white-steam re-scan gate / door skin matched=9 skinned=69 — unchanged by IL diff; live `.sp` byte-identical (`cbfcfe87` at both locations).
- FireDoor wiring: exactly 1 `entity_SCRIPT_DOOR_OPEN` GO in the live `.sp`, linked to a door GO (parsed, V6).
- 0 NREs: flight property, not yet re-flown with this DLL.

## Staging / branch / commit

- Staged DLL: `D:\staging\glow-matcen-fix\GameMod.dll` — MD5 `1dcc8854e9410948ec8818f121122881`, SHA-256 `0b985bf46de413182598e4cab463317b3132892a34a6760ad59921f560f9ec9f`, 2,044,928 bytes (live was 2,043,392; +1,536). Staged copy hash-verified identical to the built DLL.
- Branch: `glow-matcen-fix` (from `36106d8`), worktree `D:\swatter-redo-olmod-wt`. Committed locally; NEVER pushed (no upstream).
- Live backup of `f3a3a2c6` already exists at `D:\covertd-prop-door-deploy-backup\2026-12-02-swatter-hp500-firedamage\` (not overwritten).

## Flight owed (after deploy — NOT deployed by this job)

- Room 77 matcen alcove: the 3 purple stock lights are off (new log line `[MatcenSkin] matcen lights disabled: 3 (matcen_fill, matcen_key, matcen_kicker)`); the alcove is lit only by the D3-fitted lights + emissive matcen wall material. Matcen spawns still work (11 Squidnew, kill-feed KRAKEN). 0 NREs.
- **This DLL does NOT fix the purple doors.** Do not flight it expecting the doors neutral — the door cause is still open (see Rank 1A above).

## Open items

1. Door-purple true cause unknown — needs a corrected diagnosis (leading pointer: `D_1top` texture pixels).
2. Matcen `_shield` (`forcefield6`, purple edge/glow) untouched — separate decision.
3. Rank 1A as written must NOT be re-dispatched — it is a proven no-op for L1.
