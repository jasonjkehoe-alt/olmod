# Countermeasure default bindings (Dec 22 2026, Jason 20:40 CT)

> **SUPERSEDED Dec 22 21:45 CT -- KEYBOARD ONLY.** Jason:
> "key shortcuts should be keyboard only." The controller
> defaults below (DROP D-Pad Left, WHEEL Back/View) were
> removed from the bundle branch before that build ever
> deployed, so no pilot file carries them and no
> migration/clearing is needed. Current defaults:
> **DROP = tap V, WHEEL = hold F7** (F8 stays stock
> QUICKSAVE), applied if unbound + conflict-free,
> existing user bindings (incl. a pad binding set by
> hand in Controls -> Additional Controls) preserved.
> Log proof: `[D3Countermeasure] default bindings
> entry=... keyboard-only wheel_kb=default:F7
> drop_kb=default:V`. The 20:40 text below is kept as
> the census record only; do not brief its pad keys.

Branch `dec22-countermeasure-default-bindings-2026-12-22`
off evening bundle `90ec296`, worktree
`D:\dec22-cmbind-olmod-wt`. NOT deployed, NOT pushed
(push held). Live DLL untouched `b2616f80...`
(evening bundle), staged DLL `2771afc2...` at
`C:\dec22-cmbind-stage\GameMod.dll` (3,679,744 B).

## Exact defaults (flight brief)

- **DROP Gunboy/chaff/mines: tap D-Pad Left**
  (keyboard **V** tap).
- **WHEEL pick: hold Back/View** (small left-centre
  button; DualSense Create, 8BitDo minus/select),
  right stick to sector, release to confirm
  (keyboard **F7** hold).
- No binding hunt: applied automatically on pilot
  load if unbound; visible/rebindable in Controls ->
  Additional Controls. D-Pad Left still does
  menu-left in menus (stock D-Pad sharing).
- Log proof line: `[D3Countermeasure] default
  bindings entry=... controller=... wheel_joy=
  default:...(template14) drop_joy=default:...
  (template22) wheel_kb=default:F7 drop_kb=default:V`

## Census (why these two)

Stock Assembly-CSharp IL `SetGamepadDefaults` /
`SetGamepadDefaultsMenu` / `SetKBMouseDefaults`
(probed on the real DLL, not decompile): gameplay
pad buttons used = A/B/X/Y (roll-90/switch), LB/LT/
RB/RT (slide/fire), stick clicks (boost/flare),
D-Pad Up/Right/Down (headlight/hologuide wheel/map).
Exactly two standard pad buttons are free in
gameplay: D-Pad Left (template 22, menu-left only)
and Back/View (template 14, unused gameplay+menu).
No sacrifice/remap needed; Start (15) stays PAUSE.
Keyboard stock+D3 hardcoded (F3 HUD, F4 GuideBot,
F5 nav, F6 legs, F9 probe, Shift+digits) leave F7
and V free. **F8 is stock QUICKSAVE** -- the old
hardcoded F8 drop fallback quicksaved on every
drop; removed, along with hardcoded F7 (defaults
are real, visible, rebindable bindings now).
Jason soup pilot: countermeasure entries in
`Soup.xconfigmod` are all-zero (never bound), so
defaults apply on first load after deploy; soupist
has no countermeasure entries, also applies.

## Preserve-existing rule

Default applies only if the action has no valid
binding in either slot, and the candidate button/
key is conflict-free against all live bindings
(joystick scan excludes menu actions 45-58 per
stock D-Pad sharing; keyboard scan includes menu).
Joystick deliberate clear is distinguishable --
`RWInput.Clear()` writes (-1,0,-1), never-bound is
(0,0,0) -- a clear sentinel in either slot is
respected. Fallback: DROP tries D-Pad Left then
Back, WHEEL tries Back then D-Pad Left (DROP
first, it is the urgent one); if neither mapped+
free, stays unbound and the log says why. Applied
idempotently after InitControl, pilot Select
(stock .xconfig + OLMod .xconfigmod loaded), and
controller connect; persists via normal
.xconfigmod save.

## Files

- `GameMod/ControlsExt.cs` -- Countermeasure
  DefaultBindings pure core + ApplyDefaults + 3
  postfix hooks; enum comment.
- `GameMod/D3Countermeasures.cs` -- header; removed
  hardcoded F7/F8 fallback.
- `GameMod/Menus.cs` -- Additional Controls comment.
- `tools/verify_countermeasure_default_bindings_
  2026_12_22.py` + `_harness.cs` -- new verifier.
- `tools/verify_countermeasure_deploy_2026_12_22.py`
  -- F7/F8 check updated to no-hardcoded-fallback.
- `tools/build-dec22-cmbind.bat` -- build script.

## Verification

- Build foreground MSBuild Release:
  RESTORE_EXIT=0, REBUILD_EXIT=0, DLL fresh
  12/22/2026 8:48 PM, SHA256 `2771afc20fdd089b
  609ddbddb2f48dc9d033b2719c701e7fcfe5a448bafffc20`.
- `verify_countermeasure_default_bindings_2026_
  12_22.py --dll <built> --bad-dll <evening/live
  b2616f80>`: **FAILS: 0** (source, census sim,
  DLL strings, harness binding-resolution sims:
  fresh DROP=22/WHEEL=14, preserve user, respect
  clear, fallbacks, F8-taken). Bad control (unbound
  evening DLL) FAILS strings + harness as required.
- `verify_countermeasure_deploy_2026_12_22.py`
  (bad = pre-countermeasure 8f4fd850): **FAILS: 0**.
- `verify_guidebot_reskin_wheel.py`: **FAILS: 0**.
- Smoke gate built DLL: L1 **LIVE SMOKE FAILS: 0**,
  L3 **0**. NOT flight-proven.

## Earmarks

- Keyboard deliberate clear resurrects F7/V next
  pilot load (KeyCode.None has no clear sentinel;
  joystick clear is respected). Fix would need a
  persisted marker (ExtendedConfig section).
- Flight-stick (template type 2) primaries get
  keyboard defaults only; stick button defaults
  not chosen (per-stick free buttons unknown).
- Valid binding on a stale/disconnected controller
  index is preserved (stock behaviour for all
  actions); log line names the controller.
- Back/View hold ergonomics are Jason's eye-call;
  swapping wheel/drop buttons is a candidate-order
  swap if he hates it (drop urgency argues current).
