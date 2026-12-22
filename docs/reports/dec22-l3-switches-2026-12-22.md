# L3 switches stock+dead — Dec 22 2026 (Jason flight)

STAGED, NOT deployed, NOT flight-proven. Branch
dec22-l3-switches-2026-12-22 on 44ca62c (staged bundle).
Staged DLL C:\dec22-l3sw-stage\GameMod.dll 3,645,440 B
SHA-256 f697630ec1fa6af8e8e9092602b220a44e79c3250d8a9b3cd0950b7f3b232da8.
DLL only; no converter change, no poc rebuild, no reconvert;
works on live sidecars.

## Root cause (flight log)
OnSwitchHit dispatch DID fire: RadioDoorSwitch1 root 17 at
log 16444, door unlock guard-held for switch2 (correct).
But carrier is stock SWITCH_ONETIME button (no poc model for
lukeleverswitch/handleswitch/forcefieldswitch etc, converter
taxonomy carrier "stock" placeholder), play_anim
physical_active=false/no_carrier so lever never moved, and
AmbSwitch3 clip lookup failed (poc bundle unloaded before
the shot; ScriptSounds searched loaded bundles only).
No look + no motion + no sound = reads dead. No Switch2 hit
in the session log; player never sampled within 42 m of it.

## Fix
- SwitchGraft.cs + SwitchGraftData.cs (generated exact D3
  .oof geometry, 11 stock switch models, scale 0.20):
  graft onto stock carriers at StartLevel, hide stock
  renderers, poc prop_tex textures preloaded in
  PostLoadCleanup prefix. Missing poc textures (blueplasma,
  cedlogobiege, metalpanel02/06/07x, p-covfloor3) donor
  untextured, logged earmark. Cooling controls (model null)
  stay stock, earmark.
- Dallas play_anim drives graft moving_smN hierarchy
  (KeyframePlayer.PlayOnGraft); graft play_anim marked
  physical at StartLevel.
- ScriptSounds preloads clips in PostLoadCleanup prefix;
  Reset keeps cache. AmbSwitch sounds play.
- Bump/touch: proximity edge dispatch. Dallas guard text
  distinguishes qObjIsPlayerOrPlayerWeapon (Goodie bump or
  shoot) from qObjIsPlayerWeapon (RadioDoor/Toggle shoot
  only); converter collapsed both to event_is_player.
  Weapon-only roots guard-hold on bump, not consumed.
  Goodie bump now implemented (was shoot-only).

## Verify
- tools/verify_l3_switches_dec22.py --dll built
  --base-dll C:\dec22-cm-stage\GameMod.dll: FAILS 0.
  Harness: bump held, shoot1 anim/no unlock, shoot2 unlock,
  toggle var; BAD base 44ca62c FAILS.
- Smoke L1/L2/L3 staged DLL: LIVE SMOKE FAILS 0 each.
- Render dec22-l3-switches-render.png (exact geometry,
  poc texture avg colours).
