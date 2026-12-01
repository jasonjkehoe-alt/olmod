# Door pink, real-clone flight: the pink is the FACTORY1 null slot — fix built, verified, staged

## Flight / Bug Diagnosis Header

- **Log verified:** `~/workspace/flight-video/output_log_2026-12-01_door-realclone-flight.txt` (14,143 lines), fetched Dec 1 ~06:57. Live DLL `b5d97b4a` (real-clone fix, deployed Nov 30 ~20:36), live `.sp` `e2c98714` at both locations. `[DoorSkin] real-clone built for PTMC Covert 1: alien_door_02 shader=Standard tex=D_1top` (line 11960); `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert 1, PTMC Covert D]` (line 11961); `[CustomMatClone] cloned=56` (line 11959 — sign PASS). Covert 1 trans-panels: shared AND inst are `[alien_door_02 shader=Standard color=(1.00,1.00,1.00,1.00) tex=D_1top | same]` in both slots. FACTORY1 sliding doors: shared `[metalbeam_01 shader=Standard color=(1,1,1,1) tex=covertd | <null> | stripewarning_01 ...]`, inst `[skipped (shared has null slot -- .materials not read)]`. NO when=30s dump ran for DoorProbe or DoorProbe2 (127/213 when=load, 0 when=30s).
- **Trigger anchor:** Jason's Dec 1 ~06:57 morning flight: "the doors are the same I think they're pink I mean it does have some it has the hazard strips and everything it's the panels that aren't rendering." Dec 1 ~06:59 clarification: he can't get a screenshot, but the pink door is the EXACT SAME door from the Nov 30 ~20:14 screenshot and the Nov 30 ~20:32 video — the FACTORY1 door (hazard stripes, white panels then, pink now).
- **Control check:** UnityPy on stock `resources.assets` (run on DarkCort, Dec 1): the FACTORY1 prefab `entity_door_factory1` sliding doors (`rust_door1_sliding1/2`) have slot 1 as a PPtr with `m_PathID == 0` — a NULL material reference in the STOCK prefab. The sliding-door mesh (272 verts, 960 indices, 3 submeshes): submesh 0 = 62 tris, 2.00 x 4.00 m body; **submesh 1 = 10 tris, X[-2.00,0.00] Y[-0.12,0.16] Z[-2.00,2.00], size (2.00, 0.28, 4.00)** — a full 2.00 x 4.00 m face plate; submesh 2 = 88 tris, the hazard-stripe trim (Y[0.16,0.25]). D_1top is NOT in `resources.assets` (it is a D3 texture, not stock), so its pixels could not be dumped there — but the Covert 1 leaves render dark metal with the IDENTICAL clone (same material, same D_1top texture), so the texture is not magenta.
- **Proven vs. Open:**
  - PROVEN — the real-clone fix RAN and WORKED: the Covert 1 clone is a real Standard-shader copy of stock `alien_door_02` (white, D_1top), the green Legacy Shaders/Diffuse fallback is gone (0 shared lines show Legacy/Diffuse; 63 show `alien_door_02 shader=Standard`), and the trans-panels hold it in both shared and inst.
  - PROVEN — the pink Jason reports is the FACTORY1 door's sliding panels, not a Covert 1 door (his Dec 1 ~06:59 clarification + hazard stripes, which are `stripewarning_01`, FACTORY1 only).
  - PROVEN — the null slot is STOCK: the prefab's slot-1 PPtr has `m_PathID == 0`. Neither the hook nor the converter created it.
  - PROVEN — a null material slot renders error-magenta (pink) in this game, by a controlled A/B on the SAME door: probe-2's `.materials` read instantiated the null into a white Standard material and the panels rendered WHITE (Nov 30 screenshot + video); the real-clone fix's skip left the null as null and the same panels render PINK (Dec 1 flight). The panels' color tracked the null slot's state exactly.
  - PROVEN — submesh 1 (slot 1, the null) is the 2.00 x 4.00 m face plate, the whole visible door face. That is the pink Jason sees; the hazard-stripe trim (submesh 2) and the body (submesh 0, the clone) render textured — exactly "it has the hazard strips and everything, it's the panels that aren't rendering."
  - PROVEN — the FACTORY1 doors never looked fully textured: the earliest flight reports already said "some texture and some pink" on the doors as a whole. The pink on the FACTORY1 door was conflated with the Covert 1 trans-panel pink; there was no flight where the FACTORY1 sliding face was confirmed textured.
  - PROVEN — the fix works on disk: the null-fill fills slot 1 with the Covert D clone (slot 0 + nulls only; the `stripewarning_01` hazard trim is preserved). Verifier 33/33 PASS, harness 137/137 PASS, sign regression 62/62 PASS. Staged DLL `704c1368` (SHA-256 `1056ad26cb9458b1cabb453e694bbda5a666717cb88ee13267ed82cbe02fa202`, 1,993,728 B) at `C:\Users\admin\staging\door-skin-pink-fix-5\GameMod.dll`. NOT deployed. Live untouched (DLL `b5d97b4a`, `.sp` `e2c98714`).
  - OPEN — whether the Covert 1 trans-panels still render pink. That is a SEPARATE question: Jason has not looked at a Covert 1 door since the real-clone fix. The trans-panels hold the real clone now, and the leaves render dark metal with the identical clone, so the texture is not magenta; if the trans-panels still render pink, the cause is a shader/mesh issue with the stock material itself, not the assignment. A Covert 1 door screenshot + a 30 s probe dump would settle it.
  - OPEN — flight verification of the null-fill (staged only; the flight check below is owed after deploy).

## What the fix is

`GameMod/DoorSkinFix.cs` (OLMod worktree `D:\door-skin-hook-olmod-wt`, branch `door-skin-hook`, commit `548cace` + this fix, LOCAL ONLY):

- **The cause:** the FACTORY1 sliding doors (`rust_door1_sliding1/2`) carry `[metalbeam_01a, null, stripewarning_01]`. Slot 1 is null in the STOCK prefab (UnityPy: `m_PathID == 0`). A null material slot renders error-magenta in this game. The hook deliberately never wrote into the null slot (the old rule, written when the concern was not to BREAK it) — so the face plate stayed pink through every fix.
- **The fix (null-slot fill, Dec 1):** when a SKINNED renderer has a null slot, fill the null(s) with the clone via a `sharedMaterials` array write confined to the new helper `TryFillNullSlots`. Pure helpers `ShouldFillNullSlots` + `BuildNullFillReplacement` (harness-testable): slot 0 (the decided stock slot) and null slots are replaced; every other slot is preserved — so the `stripewarning_01` hazard trim stays, even though it is in the entry's stock list. The Skin case calls `TryFillNullSlots` first and falls back to the single-slot `sharedMaterial` assignment when there is no null. New counter `filledNull`, surfaced as `filled_null=` in the `[DoorSkin]` summary line (expected: `filled_null=4` — 4 sliding doors x 1 null slot each).
- **What changed in the guards (deliberate, disclosed — IS the job):** the §5 source-shape guard now allows TWO `sharedMaterials` array writes — `TrySkinGlowRenderer` (trans-panels, nulls preserved) and `TryFillNullSlots` (nulls filled via `BuildNullFillReplacement`). Both helpers live in the nested `ApplyDoorSkinsPatch` class, so their methods close at 12 spaces — the span regexes use 12 spaces (the old 8-space regex silently spanned the glow helper through the class close). The stale comments saying "the factory1 null slot is never written into" are corrected: the glow helper still preserves nulls; the null-fill is the only place a null slot is ever written into, deliberately. The verifier's live constants were updated to the current live DLL `b5d97b4a` (disclosed) and the staging dir to `door-skin-pink-fix-5`.

## Verification (staged only)

- MSBuild Restore + Rebuild: clean, only the two pre-existing acceptable warnings (CS0162, CS0414).
- **Verifier `tools/verify_door_skin_hook.py`: 33/33 PASS** (was 30/30; +2 new §5 guards for the null-fill + the two-write guard). Live DLL untouched `b5d97b4a`, live `.sp` untouched `e2c98714` at both locations, live zip `8dda2d1b`.
- **Harness: 137/137 PASS** on both built and staged DLLs, byte-identical (was 128/128; +8 new `ShouldFillNullSlots`/`BuildNullFillReplacement` checks +1 mock `filled_null == 4` check; the mock now simulates the null-fill and asserts the sliding doors are array-written with slot-1 null FILLED with the Covert D clone and slot-2 hazard trim preserved).
- **Sign regression: 62/62 PASS** on the new staged DLL.
- **Staged DLL:** `C:\Users\admin\staging\door-skin-pink-fix-5\GameMod.dll` — MD5 `704c13685030ed40402be1a3597874b4`, SHA-256 `1056ad26cb9458b1cabb453e694bbda5a666717cb88ee13267ed82cbe02fa202`, 1,993,728 B. NOT deployed.
- **Commit:** on OLMod branch `door-skin-hook` (parent `548cace`), LOCAL ONLY, never pushed. Working tree clean except the three intended files.

## What is NOT the cause (disproven — do not re-blame)

- The Covert 1 clone (it is now a REAL Standard-shader copy of `alien_door_02`, white, D_1top — the trans-panels hold it in both shared and inst).
- The assignment (matched=9, skinned=69, the expected line).
- A stale instance (inst == shared == real clone for the trans-panels).
- The green Diffuse fallback (gone — 0 Legacy/Diffuse in shared).
- The probe side effect (fixed — FACTORY1 inst is skipped, no white instance created).
- The trans-panels being skipped (they are skinned; the pink Jason reports is the FACTORY1 door).

## Flight check for after Bob deploys

FACTORY1 door (the same one from the Nov 30 screenshot/video): sliding panels fully textured dark metal with the hazard stripes, NO pink; log must read `[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 filled_null=4 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert 1, PTMC Covert D]` + the `[DoorSkin] real-clone built for PTMC Covert 1` line; 0 NREs; stay past 30 s (the last three flights had no 30 s dump). Separately, a Covert 1 door look + screenshot would settle whether the trans-panels still render pink (open question above).

## Action Split Footer

- **You:** fly to the FACTORY1 door (the same one from the screenshot/video) and confirm the sliding panels are textured, no pink; stay past 30 s; a Covert 1 door screenshot would also settle the open trans-panel question.
- **Coding agent:** the fix is built, verified, staged, and committed (see above). Nothing further unless the flight shows an issue. Do NOT deploy — staging only.
- **Muse:** deploy the staged DLL `704c1368` (DLL-only; `.sp` `e2c98714` untouched) when Jason gives the go, verify the live hash, then fetch the log after his flight and check for `filled_null=4`.
