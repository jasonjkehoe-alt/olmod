# BENCHMARK: D3 Covert D prop door — DLL half (hide + mirror), staged

Dec 1 2026. Jason's go Dec 1 ~15:20. **Nothing deployed. Live is untouched
(DLL `1fc4acc0`, `.sp` `e2c98714`).**

This is the DLL half of the combined converter + DLL benchmark job. The
converter half (in parallel) builds the visible D3 prop from covertd.OOF
and emits it in a new staged `.sp`. This half hides the first door's stock
FACTORY1 renderers and animates the prop leaf to mirror the stock door's
motion with D3's timing. Scope: FIRST DOOR ONLY (Covert D, room 20,
Portal 91, (444.54, 51.09, 530.41)).

## Flight / Bug Diagnosis Header

- **Log verified:** no flight log exists for this job (staged only, nothing
  flown). Verification is on disk: `tools/verify_door_skin_hook.py`
  **44/44 PASS** (Dec 1 ~15:35, run on DarkCort) — build, git scope,
  staging/live parity, C# harness 212/212 on built AND staged DLLs
  (byte-identical output), source-shape guards, sign regression 62/62.
  Live state verified by certutil immediately before the job ran and
  again after staging: live DLL MD5
  `1fc4acc0dcfe6b2e572899b48d0c88b3`, live `.sp`
  `e2c98714c7cf6898fbba17f562adf946` at BOTH ProgramData and Steam DLC,
  both zips' in-zip `.sp` `e2c98714` (zip MD5 `8dda2d1b`).
- **Trigger anchor:** Jason Dec 1 ~15:20, go on the custom-D3-door-prop
  benchmark for the first door only (chewing the fat → go): invisible
  stock door + visible D3 prop, first door only (Covert D, room 20).
  If the benchmark works on the first door, it is the template for the
  other door types; if not, the stock doors stay.
- **Control check:** the live sidecar (`d3_sp_level01-doorskin.txt`, 9
  entries) is the control for what the converter mapped at the spot; the
  door audit (`docs/reports/door-audit-2026-11-30.md`) is the control for
  the D3 timing (open 1.0 s / close 1.0 s / stay 3.0 s, single panel
  slides +X 3.54 m) and the stock clip (FACTORY1 `door_factory1_open` /
  `door_factory1_close`, 0.5 s each, close is the exact reverse of open).
  The decompile (`Assembly-CSharp.decompiled.cs`) is the control for the
  door open/close path (`DoorAnimating`, `RobotManager.SetDoorRenderers`).
  The trapdoor (`TrapdoorMotion.cs`) is the control for animating a D3
  prop from the DLL.
- **Proven vs Open:**
  - Proven: the timing mechanism (Animator.speed 0.5 + prop slaved to
    normalizedTime — see §1); the hide needs a `SetDoorRenderers` patch
    to survive chunk re-activation (see §2); the prop lookup (see §3);
    the staged DLL passes verifier 44/44, harness 212/212, sign 62/62;
    live is untouched.
  - Open: the flight check (needs the converter's new `.sp` deployed
    WITH this DLL — §6); whether the doorway light (if any) needs
    hiding (see §5); the stock mid-close re-open visual jump (see §1).

## 1. Timing investigation — the mechanism chosen and why

**Chosen: slow the stock door's Animator to 0.5x speed AND drive the prop
leaf from the Animator's normalizedTime every frame.**

Findings from the decompile + the Nov 30 door audit:

- The stock motion is a baked Animator clip. `DoorAnimating` plays
  constant clip names (`door_open` / `door_close` / `door_close_rev`)
  at 1x speed, with NO speed or travel parameter (audit §2.1). The ONLY
  runtime handle on the clip's wall-clock duration is `Animator.speed`
  — a public, settable property (verified by reflection against the
  real `Assembly-CSharp.dll`, 29/29 probe checks, before any code was
  written).
- FACTORY1's clips are `door_factory1_open` / `door_factory1_close`,
  0.5 s each; `door_close` is the exact reverse of `door_open`, same
  duration, on every prefab decoded (audit §2.2, line 115). D3's Covert D
  needs open 1.0 s / close 1.0 s / stay 3.0 s (audit line 47). So
  `Animator.speed = 0.5` makes BOTH clips 1.0 s — exactly D3's open and
  close. The stay needs no change: `DoorAnimating.m_door_stay_open_time`
  defaults to 3.0 s, which IS D3's stay (audit line 175).
- The CLOSING state machine (`DoorAnimating.UpdateStatic`) holds the
  CLOSING state for `m_close_timer = 1.0 s` and keeps `m_door_open`
  true until it expires. At stock speed the 0.5 s close clip finishes
  0.5 s BEFORE the flag flips (a stock flag/visual skew); at 0.5x speed
  the 1.0 s visual close ends exactly when the flag flips — the slowdown
  makes the flag and the visual agree.
- The prop leaf is slaved to the stock Animator's normalizedTime every
  frame (`DoorPropMirrorMotion.Update`), so the prop fraction EQUALS the
  stock fraction at every frame BY CONSTRUCTION — no timer drift, no
  frame-hitch desync, and it survives save/load (`Deserialize` re-plays
  the clip at its saved normalizedTime). The mapping (`OpenFraction`,
  pure, harness-tested): state `door_open` → f = t; `door_close` or
  `door_close_rev` → f = 1 − t; `m_anim_state == CLOSED` → f = 0
  (also the load state, before any clip has played); unknown motion name
  while OPEN → 1, while CLOSING → hold last fraction (never snaps).
- BLOCKING: physical blocking is the stock panels' colliders
  (`DoorAnimatingPart`), which move with the clip — so at 0.5x they
  clear over exactly the same 1.0 s the prop takes. The visible opening
  (prop leaf, 3.54 m × fraction) is always ≥ the physical opening
  (stock panels, 1.85 m × fraction) at every fraction, so the player can
  never pass while the prop still looks closed, and the prop can never
  lag the stock door. The nav/visibility layer (`ChunkManager`
  `m_door_open` flag, `DoorAnimating.IsOpen()`) is untouched stock
  behavior: the flag goes true the frame the door starts opening and
  false 1.0 s after close starts — GuideBot pathing sees the same timing
  it always did.
- The `door_close_rev` mapping (f = 1 − t) is the reversed-clip reading:
  the state plays the `door_close` clip BACKWARDS (it is a state name,
  not a separate clip — audit §2.2), so at state time u the displayed
  frame is the close clip's frame at u, i.e. visual fraction 1 − u.
  The prop tracks the stock visual exactly, even through the stock
  mid-close re-open jump: `OpenDoor` from CLOSING computes the restart
  time as `length − normalizedTime` (decompile L45548), which mixes
  clip seconds (0.5) with normalized time — only continuous when the
  close was interrupted at normalizedTime 0.25 for FACTORY1. That is a
  STOCK quirk, not something this job introduces: the prop jumps WITH
  the stock door (and its colliders), so blocking stays in sync.

Alternatives considered and rejected:

- (a) Leave the stock clip at 0.5 s and run the prop on its own 1.0 s
  timer — REJECTED: the doorway would be physically open (colliders
  clear in 0.5 s) while the prop still looks half-closed for another
  0.5 s; the player could fly through a visibly-closed door. This is the
  exact violation the job forbids.
- (b) Gate the stock colliders by prop fraction — REJECTED: more invasive
  (touching `DoorAnimatingPart` colliders risks the proximity-trigger
  path and the GuideBot's collision-open) and unnecessary, since the
  slowdown keeps stock blocking exactly on the prop's clock.
- (c) Replace the Animator controller / rewrite the clip — REJECTED: the
  clips are baked prefab assets; replacing the controller at runtime is
  fragile and would break the state names the decompile relies on.
- (d) Set `m_door_stay_open_time` — NOT NEEDED: already 3.0 s.

## 2. The hide — and why it needs its own patch

A one-time `renderer.enabled = false` at load does NOT stick. This was
found in the decompile during this job (not assumed):

- `RobotManager.SetDoorRenderers(DoorBase, bool)` — called by
  `ActivateDoor` on every chunk update — sets `renderer.enabled = state`
  on ALL of a door's renderers (via `DoorBase.m_renderer_list`,
  decompile L103427–103439). When the player approaches, the chunk
  manager re-ENABLES the door's renderers, and the invisible stock door
  would come back — double doors (stock FACTORY1 + D3 prop).
- Props do NOT get this treatment (`ActivateProp` only toggles the GO's
  active state), which is why the matcen-hide one-time hide sticks but a
  door hide does not.
- So `KeepHiddenPatch` (`GameMod/DoorPropMirror.cs`) is a Postfix on
  `RobotManager.SetDoorRenderers`: whenever the game re-enables the
  mirrored door's renderers, the patch re-disables exactly the
  renderers the setup hid, synchronously inside the same call — no flash
  frame possible. It touches ONLY the one mirrored door (registry set by
  `TrySetupForFirstDoor`, cleared at the start of every setup so a stale
  level can never match). The first re-hide is logged once
  (`[DoorPropMirror] chunk manager re-enabled the hidden first door...`).
- The patch target was verified by reflection against the real
  `Assembly-CSharp.dll` (private static `void(DoorBase, bool)`) in the
  harness, not just trusted from the decompile. No existing patch
  targets `SetDoorRenderers` (checked — no conflict).

## 3. Prop lookup (exact — the contract with the converter)

- **Position:** the prop carrier sits at EXACTLY (444.54, 51.09, 530.41);
  found within 0.05 m (the same tolerance the door-skin hook uses). The
  stock door root sits at the same position, so door-side candidates are
  excluded (`IsDoorSide`: a `DoorBase` on the transform, in its subtree,
  or on any ancestor — the subtree check is what excludes the door root,
  since the `DoorBase` sits on the `_frame` child, not the root).
- **Leaf:** pass 1 finds it by name — case-insensitive contains
  `COB_DOOR` (covers the trapdoor-style `moving_COB_DOOR` prefix);
  carrier = the leaf's parent, whose position must match. Pass 2
  (fallback): the carrier at the target position, leaf by
  `FindLeafIndex` over its direct children — contains `DOOR` (but not
  `SLIDING`: the stock FACTORY1 panels are named
  `rust_door1_sliding1/2`, so without that exclusion a fallback run over
  the stock door's own children would misfire on a panel), else the ONLY
  child that is not the shell / latch / frontface / automap. Ambiguous
  or absent → −1: fail-open, no mirror, no hide.
- **"Most vertices" is deliberately NOT used:** the shell has 120 verts
  vs `COB_DOOR`'s 40, so it would pick the frame.
- **Slide axis:** the leaf slides along its LOCAL +X axis (the `.oof`
  frame, preserved by the poc prop builder — the trapdoor precedent:
  children sit at their `.oof` chain offsets with identity rotation,
  RANI rotations about `.oof` axes). D3's slide is +X in that frame
  (audit line 47). The closed local position is recorded at attach time,
  so any chain offset is honored. The root's world yaw is irrelevant —
  the slide is defined in the prop's own frame.
- **Atomicity:** the stock door is hidden ONLY if the prop is found. If
  the prop is absent (the live `.sp` has no prop yet), the stock door
  stays fully visible and skinned, exactly as live behaves today — a
  missing prop can never produce an invisible doorway. A failed setup
  after hiding rolls the renderers back to their exact prior state.

## 4. Implementation (OLMod worktree `D:\door-skin-hook-olmod-wt\`, branch `door-skin-hook`, LOCAL ONLY)

New file `GameMod/DoorPropMirror.cs`:

- `DoorPropMirror` (static): constants (first-door position, D3 timing
  open/close 1.0 s, stay 3.0 s, travel 3.54 m, stock clip 0.5 s, Animator
  speed 0.5), pure helpers (`IsFirstDoor`, `FindLeafIndex`, `OpenFraction`,
  `Clamp01`, `LeafOffset`, `AnimatorSpeedFor`), runtime setup
  (`TrySetupForFirstDoor`, `FindProp`, `IsDoorSide`,
  `HideDoorRenderers`), the hide registry, and the nested
  `KeepHiddenPatch` Postfix on `RobotManager.SetDoorRenderers`.
- `DoorPropMirrorMotion : MonoBehaviour`: attached to the prop CARRIER at
  setup (trapdoor precedent); each `Update` reads the stock
  `DoorAnimating.m_anim_state` + the Animator's current state/clip name
  + normalizedTime, computes the fraction, and sets
  `leaf.localPosition = closedLocalPos + (3.54 × f)` along local +X.
  Fail-open: any exception logs and disables the component (prop frozen
  at its last fraction — the same house pattern as `TrapdoorMotion`).
- The hide uses the door-skin hook's enumeration
  (`GetComponentsInChildren<MeshRenderer>(true)`) and skips the `_automap`
  child (same guard as the skin hook — the automap glyph still works).
  Lights are NOT hidden (out of scope — the task is renderers only);
  their count is logged at setup (expected 0 — the FACTORY1 model in
  the harness carries no lights).

Changed files:

- `GameMod/DoorSkinFix.cs`: `ApplySkinToDoor` now returns the door root
  on the first-door happy path (matched + clone resolved + skinned),
  null otherwise; the Postfix captures it and calls
  `DoorPropMirror.TrySetupForFirstDoor` AFTER the skin loop, so the
  `[DoorSkin]` counts are final and unchanged. The skin path itself is
  otherwise byte-identical in behavior (all previously-guarded strings
  preserved — the verifier re-checks them).
- `GameMod/GameMod.csproj`: added `<Compile Include="DoorPropMirror.cs" />`
  plus a `UnityEngine.AnimationModule` reference (same HintPath pattern
  as the other modules) — no existing code in the project used the
  `Animator` type, so the module was unreferenced; the DLL exists in the
  Overload Managed dir. Without it the build fails with CS1069.
- `tools/verify_door_skin_hook.py`: live constants updated to the CURRENT
  verified live state (DLL `1fc4acc0` — the covertd-no-stripes DLL,
  deployed Dec 1 after the previous job; `.sp` `e2c98714` unchanged),
  staging dir `C:\Users\admin\staging\covertd-prop-door`, allowed diff
  extended (`GameMod/DoorPropMirror.cs`,
  `docs/reports/covertd-prop-door-dll-2026-12-01.md`), +9 prop-mirror
  source-shape guards in §5.
- `tools/verify_door_skin_hook_harness.cs`: +71 prop-mirror checks
  (Part 1 reflection + Part 4 pure helpers + mock setup).

Do NOT touch (untouched): the door table's `overload_prefab` (FACTORY1
stays), the portal geometry, `CustomMaterialCloneFix.cs`, the matcen-hide
patch, the converter repo. No push was run (OLMod pushes are BANNED);
branch has no upstream remote.

## 5. Verification (all on the staged DLL, on disk)

- **Build:** MSBuild standalone Restore + Rebuild, 0 errors, only
  CS0162/CS0414 warnings.
- **Verifier `tools/verify_door_skin_hook.py`: 44/44 PASS** (was 35/35;
  +9 new prop-mirror guards). Live constants updated to the current
  verified live state (DLL `1fc4acc0`, `.sp` `e2c98714` — both
  re-verified by certutil before the job ran, and again after staging).
- **C# harness: 212/212 PASS** (was 141/141; +71 new prop-mirror
  checks), byte-identical output on built vs staged DLL. Mock asserts:
  prop found by position + leaf `moving_COB_DOOR` via rule 1, 3 stock
  renderers hidden (`_frame` + 2 sliding doors, `_automap` kept),
  stock open takes 1.0 s at speed 0.5, leaf at +3.54 m when fully open,
  renamed leaf via rule 2, no prop (live `.sp`) → 0 hidden (atomicity),
  prop at the second Covert D door → not the first door, skin counts
  unchanged (skinned=69 filled_null=4 filled_stock=4).
- **Sign regression: 62/62 PASS** on the new staged DLL.
- **Timing-mechanism probe (pre-code, against the real
  `Assembly-CSharp.dll`): 29/29 PASS** — `RobotManager.SetDoorRenderers`
  resolves (private static `void(DoorBase, bool)`), `DoorAnimating`
  `.m_anim_state` is public with `CLOSED=0 / OPEN=1 / CLOSING=2`,
  `Animator.speed` is settable, `GetCurrentAnimatorStateInfo` +
  `IsName` + `normalizedTime` + `length` all resolve. (One-off probe,
  not shipped; source kept in the local work notes.)

## 6. Staging (NOT deployed)

- **Staged DLL:** `C:\Users\admin\staging\covertd-prop-door\GameMod.dll`
  (2,001,920 B)
  - MD5: `5fed365095beeb673a382451ddd2964e`
  - SHA-256:
    `3dd5c16903bf3a048bb03c80d21fce213e6478ac9e8b03b12bc2cc4247688cd5`
  - Built == staged (verifier §3); independently re-checked with
    certutil after staging.
- **Commit (LOCAL ONLY, never pushed):** on branch `door-skin-hook`
  (HEAD was `215ad31`; new commit on top — see `git log`). Branch has
  no upstream remote; working tree clean after commit; no push was run.
- **Live untouched, verified after staging:** live DLL MD5
  `1fc4acc0dcfe6b2e572899b48d0c88b3`, live `.sp`
  `e2c98714c7cf6898fbba17f562adf946` at both ProgramData and Steam DLC
  locations, both zips' in-zip `.sp` `e2c98714`.
- **No reconvert was run by this half** (converter half owns the `.sp`).
  The staged `.sp` is the live `.sp` `e2c98714` itself for the
  verifier's hide/skin checks; the prop-presence check is the
  converter's verification.

## 7. Flight check for after Bob deploys (DLL + new converter .sp TOGETHER)

Deploy the staged DLL (`5fed3650`) WITH the converter's new staged
`.sp` (the one carrying the Covert D prop). The DLL alone is safe
against the live `.sp` (it logs `prop NOT found` and leaves the stock
door visible), but the prop only appears with the new `.sp`.

First door (room 20, (444.54, 51.09, 530.41)):

- The stock FACTORY1 door is INVISIBLE (no panels, no frame, no hazard
  stripes, no pink); the visible door is the D3 Covert D prop (gray
  metal shell + sliding `COB_DOOR` leaf + latch, D3 textures).
- Approach: the prop leaf slides +X, taking 1.0 s to open (visibly
  slower than the stock 0.5 s), holds 3.0 s, takes 1.0 s to close.
  The doorway must never be passable while the leaf still looks closed,
  and never blocked while the leaf looks open — walk through as it
  opens and as it closes.
- The door still blocks when closed (fly into it), still opens on
  proximity, still lets the GuideBot through, still plays its sounds.
- Log must read `[DoorSkin] doors=10 matched=9 unmatched=1
  missing_clone=0 skinned=69 filled_null=4 filled_stock=4
  skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0
  types=[PTMC Covert 1, PTMC Covert D]` (UNCHANGED — the mirror does not
  touch the skin counts) PLUS
  `[DoorPropMirror] first door (444.54, 51.09, 530.41): prop found
  (leaf '...' via ...), 3 renderers hidden (_automap kept), stock
  Animator speed 1 -> 0.5 (0.5 s clip -> 1 s open/close, D3 timing),
  slide +X 3.54 m, stay 3 s, lights on door: 0 (left enabled).`
  If the player leaves and comes back, the log may add one line:
  `[DoorPropMirror] chunk manager re-enabled the hidden first door;
  renderers re-hidden (...)` — that is the KeepHidden patch proving
  the hide survived chunk re-activation. 0 NREs; stay past 30 s.
- The SECOND Covert D door (room 21, (530.16, 51.09, 576.81)) must look
  exactly as live does today (skinned FACTORY1, no stripes) — it has no
  prop and is never hidden or mirrored.
- If the log instead reads `[DoorPropMirror] prop NOT found at ...` the
  DLL is running against a `.sp` without the prop (live `.sp`) — the
  stock door stays visible and skinned; that is the fail-open path, not
  a bug, and it means the new `.sp` did not deploy.

## Action Split Footer

- **You (Jason):** nothing to decide — you already gave the go (Dec 1
  ~15:20). When you fly next (after Bob deploys DLL + new `.sp`
  together), check the first door per §7: D3 prop visible, stock door
  invisible, 1.0 s open / 3.0 s stay / 1.0 s close, blocking in sync
  with the leaf.
- **Coding agent (DLL half):** DONE. `GameMod/DoorPropMirror.cs` (new) +
  `DoorSkinFix.cs` (Postfix wiring + `ApplySkinToDoor` return) +
  `GameMod.csproj` (new file + AnimationModule reference) +
  verifier/harness extensions; commit on branch `door-skin-hook`,
  LOCAL ONLY, never pushed; staged DLL `5fed3650` at
  `C:\Users\admin\staging\covertd-prop-door\GameMod.dll`. Do not touch:
  the door table's `overload_prefab` (FACTORY1 stays), the portal
  geometry, `CustomMaterialCloneFix.cs`, the matcen-hide patch, the
  converter repo.
- **Converter half (parallel):** owns the prop build + new staged `.sp`
  + the prop-presence verification. The DLL half's contract is fixed:
  prop at exactly (444.54, 51.09, 530.41), moving leaf a distinct child
  named after the `.oof` submodel (`COB_DOOR`, `moving_` prefix OK).
- **Muse:** once both halves are staged, deploy the staged DLL
  (`5fed3650`) + the converter's new staged `.sp` to BOTH locations
  with hash verification, then hand Jason the flight check (§7).
  Rollback is the live DLL `1fc4acc0` + live `.sp` `e2c98714` (back
  both up before deploying). The DLL alone is safe to deploy without
  the new `.sp` (fail-open: stock door stays visible), but the
  benchmark only shows with both.

## Open items / known limitations

- **Door lights:** the hide targets MeshRenderers only (per the task).
  The setup logs the light count on the door (expected 0 — the
  FACTORY1 model carries no lights per the harness model). If the flight
  shows a glow with no visible door, that is a door light left enabled —
  a follow-up, not a blocker.
- **Stock sounds:** the stock FACTORY1 open/close sounds keep playing
  (triggered once at `OpenDoor`, not stretched by the slowdown). D3's
  `DorPTMCCovertDOpenB` / `DorPTMCCovertDCloseC` are not wired — out of
  scope for this benchmark.
- **Mid-close re-open jump:** stock quirk (see §1) — the prop jumps with
  the stock door, so blocking stays in sync; the visual jump itself is
  stock behavior, not introduced here.
- **The mirror is driven by the stock Animator, so it inherits the
  stock door's state machine exactly** — including the escape-sequence
  open-forever path (prop stays open, correct) and save/load resume
  (prop resumes mid-clip, correct).
