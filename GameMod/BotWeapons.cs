// BotWeapons.cs -- D3 bot weapon batteries (Orbot build, Dec 13, 2026).
//
// Jason: the Orbot fired Overload green (stock proj_reflex). D3's
// Orbot (generic D3bot20) runs three independent weapon batteries
// (table.gam static_wb): Robot Purple Laser burst 5x0.4s + 3.0s
// pause (magenta, laser1.wav), Robot Microwave single shots on
// random waits {5,10,13,22,23,25,30}s (blue, WpnRbtMicrowave.wav),
// Concussion missile every 7s. Batteries are independent clocks,
// not alternation (D3 ai_fire loops every battery each frame).
//
// Mechanism (general, sidecar-driven): the converter emits
// bot_weapons[] (docs/sidecar-contract.md section 4) for every D3
// robot gname present; this consumer drives a bot only when its
// record is consumer_active (every armed battery has an Overload
// recipe). Identity is per-instance (sidecar instance positions
// latched at level load / first MaybeFire, matcen-prod naming for
// spawns) -- never enemy_type alone, DRONEA is shared by 19 D3
// bots. Variant/super/alien robots are excluded (stock variant
// behaviour stands).
//
// Firing: Robot.MaybeFire Prefix suppresses stock firing while no
// battery is ready; when one is ready it configures the robot for
// exactly one stock shot of the battery's projectile (burst 1,
// refire 0, SEQUENTIAL) and lets MaybeFire run, so stock aim/LOS/
// angle/dist checks still decide whether the shot actually leaves.
// The battery clock advances only when Projectile.Fire actually
// fires (Postfix), never on a declined MaybeFire. Robot fields are
// restored in the MaybeFire Postfix, so no other system ever sees
// the mutated state. Projectile.Fire Prefix/Postfix bracket the
// fire-sound cue swap (Gyro LaserLookSound pattern); Postfix tints
// the bolt (_CoreColor, streak texture kept -- dropping it was the
// Dec 11 orange blob), sets damage/speed/lifetime from the recipe
// (Projectile.Fire recomputes all three per shot, verified in IL,
// so per-shot overrides are pool-safe), and applies the recipe
// homing EXPLICITLY on every driven shot (Dec 27 2026 L7
// Hood/shop turret Cyclone flight: homing=None meant
// leave-stock, so a dumbfire D3 weapon could inherit stock
// carrier homing; now a missing/null recipe homing zeroes
// both homing fields, and the converter emits an explicit
// value on every recipe). Damage is the D3 player_damage; stock
// difficulty scaling still applies hit-side (PlayerShip x
// dl_player_damage -- the override never removed it, Wave 1C
// control finding; D3 Diff_player_damage is unused in D3
// source and deliberately not applied, see D3Difficulty.cs).
// Speed is D3 velocity x converter SCALE x D3
// Diff_ai_weapon_speed[difficulty] (Wave 1C; Hotshot 1.0 =
// the flight-proven baseline), homing likewise x
// Diff_homing_strength (0 stays 0 at every difficulty).
//
// Microwave ring (Dec 13 2026, closing the v1 earmark): D3
// Robot Microwave is a WF_IMAGE_BITMAP+WF_PLANAR+WF_SATURATE
// weapon -- MicrowaveRing.ogf drawn as a quad in the plane
// normal to velocity, diameter 2*custom_size (2.0) = 4.0 D3
// units = 0.80 m at SCALE 0.20, alpha 0.8, rotvel.z 0 (no
// spin; WF_RING unset, so no expansion), MicrowaveTrail smoke
// + bluespark particles behind it. The converter derives a
// general overload.visual recipe from those weapon-page flags
// (model-image weapons get none); this consumer attaches a
// textured quad child to the pooled projectile for visual
// shots, hides the stock bolt mesh (trail/light kept, the D3
// trail/spark analogue), and removes/restores both on pool
// reuse by any non-visual shot.
//
// All-bots migration (Dec 13, 2026, Jason go): Gyro/RAS1
// (Laser Level 1 - Red, burst 4x0.2s + 2.4s pause) and
// Squidnew (Robot Plasma, two identical batteries, green
// tint, plasmaNEW clip) are now battery-driven too.
// DrivenShotOwnsLook shields tinted/clipped driven shots
// from LaserLookSound's pool-restore branch, which would
// otherwise overwrite the battery tint with captured stock
// materials.
//
// Gyro authentic sounds (Wave 1B, Dec 13, 2026, Jason go):
// the red recipe now carries tint [1,0,0] (weapon-page light
// RGB) and per-step clips from the fm fire sounds -- RAS1
// LaserBlueD x3 then Laser-n2, Lev0specialRAS Laser-n2 x4 --
// so BotWeapons owns driven red look+sound like every other
// tinted/clipped battery. LaserLookSound's GRUNTA red +
// laser1 branch stays the no-sidecar/inactive fallback. A
// missing poc clip fails open to the stock beam cue.
//
// Swatter migration (Dec 13, 2026, Jason go: Swatters look/
// sound D3, earlier green exclusion obsolete). Mask-aware
// table.gam reading (converter) proves the Swatter battery is
// NOT Cyclone Pack: gp0 names Cyclone but no firing mask
// selects it; masks [0,2,4,128,64,32,8,16] fire gp1..gp7,
// all Laser Level 4 - Green -- 7 green shots 0.1 s apart with
// a 1.6 s gap (silent mask-0 wait merged), tint [0,1,0],
// damage 8.25, speed 34 m/s. D3 fire sounds are per mask
// step (fm_fire_sound_index[cur]): steps 1-4 LaserBlueD.wav,
// steps 5-7 WpnRbtMicrowave.wav, carried as overload.clips
// aligned with waits and swapped per step (ClipForStep).
// LaserLookSound's no-move gate stays as the stock fallback:
// driven Swatter shots are tinted/clipped, so
// DrivenShotOwnsLook shields them from the red branch; with
// no/inactive sidecar the Swatter keeps stock green proj_beam.
//
// Restore: stock (non-D3) level load clears all latched state,
// LONG TRAILS FIX (Dec 13, 2026, Jason flight): every driven
// battery fires stock proj_beam -- the Lancer bolt, the only
// bot-usable prefab with BOTH a particle trail (trail_beam,
// glow life 0.7-1.1 s) and a ribbon (trail_renderer_lancer,
// 0.35 s), tuned for 100-200 m/s. At D3 speeds (24-40 m/s)
// that is a 14-44 m wake per shot, several refire spacings
// long: continual beams. D3 laser/plasma/concussion pages
// have NO smoke/streamer trail at all -- the visual is the
// ~1.86 m bolt model alone. SuppressTrails destroys both
// stock trail ParticleElements on every driven shot (the
// microwave ring keeps its quad; its D3 smoke-ring trail is
// a faint-trail earmark, not the beam). Stock/player shots
// are untouched: Fire respawns fresh trail elements.
//
// BOLT FORM (Dec 14, 2026, Jason flight): with the trail gone
// every driven laser was see-through formless colour. Cause
// measured in resources.assets: stock proj_beam has NO
// cross-quads -- its only mesh is _mesh core001 scaled
// (10, 0.5, 0.5), a 1.19 m x 0.06 m additive core
// (emissive_hdr_lancer, _CoreColor alpha 0.5, _CoreStrength
// 1, _EmissionGain 0.23). The Lancer's visible form was its
// trail. Controls: old Gyro proj_enemy_vulcan = two 3 m
// streak quads at _CoreStrength 89; player proj_impulse =
// two quads at 8 plus a longer core (and on D3 levels
// LaserLookSound swaps in the solid D3 bolt mesh). D3 laser
// pages are alpha 1.0 solid OOF bolts (~1.87 m x 0.144 m),
// no trail. Fix: the converter emits visual kind "bolt" for
// *Laser.OOF weapons; ApplyBoltVisual attaches the poc D3
// bolt mesh (mesh_laser_blue + mat_laser_blue_0/1/2, the
// player laser's solid form) tinted per recipe along the
// projectile axis and hides the stock core. Trails stay
// suppressed; stock/player shots never enter this path
// (driven battery shots only, pool restore in RemoveVisual).
// LOAD TIMING (Dec 14 click-through, Jason: bolts still
// formless): LoadBoltAssets was only called lazily at the
// first driven shot, after PostLoadCleanup's body had
// unloaded the poc bundle -- log "bolt assets missing
// (mesh=False mats=False)", fail-open kept the tinted stock
// core, HideStockMesh never ran. The assets themselves were
// fine (LaserLookSound loaded the same names in its
// PostLoadCleanup Prefix: blueMesh=True blueMats=True).
// Fix: load bolt assets in OnLevelLoad alongside LoadClips,
// inside the same bundle-still-loaded window; the lazy call
// in ApplyBoltVisual stays as a fallback. ClearAll resets
// the cached mesh/materials/log flags like the clips.
        // BOLT/RING ROUND 2 (Dec 14 2026, Jason flight after
        // 84c42c20): bolts brighter but flat -- red glow in bolt
        // shape, no internal structure; ring centre not
        // transparent. Causes measured field-exact vs the player
        // laser control (poc 2bead0a2): (a) a pure tint multiplied
        // into the additive star/blob textures turns their
        // white-hot core pure tint (white x red = red, blue sheath
        // x red = black) and the body emitted flat tint x 2.2 with
        // no map, so every layer collapsed to one colour. The
        // player bolt keeps structure because its materials are
        // neutral (_TintColor 0.5 grey, white HDR emission 1.4)
        // and the TEXTURE carries white core + coloured sheath.
        // Fix: generate structured textures per tint (white core,
        // tint sheath, shaped alpha; mottled body map) and clone
        // the poc materials neutral, exactly like the player
        // control. Poc textures are not runtime-readable
        // (m_IsReadable false), so the profiles are procedural,
        // modelled on the measured ogf/poc pixel profiles and the
        // mesh UV layout (star fins u 0.5..1 core stripe u=0.75,
        // body v wraps, blob quad full UV). (b) Ring: D3
        // WF_SATURATE is additive (WeaponFire.cpp DrawWeaponObject
        // AT_SATURATE_TEXTURE, GL_SRC_ALPHA/GL_ONE) over an ogf
        // whose alpha is 255 inside and whose RGB is BLACK for
        // r<0.4 -- black adds nothing, centre transparent. Our
        // alpha-blend conversion invented an alpha ramp with
        // bright blue RGB at every alpha level, painting a blue
        // wash disc inside the rim. Fix: additive clone of the
        // poc bolt material (Particles/Additive, same blend) with
        // a black-centre measured-ramp texture; Sprites/Default
        // fallback keeps the dark centre, so it stays transparent
        // either way.
        // BOLT/RING ROUND 3 (Dec 14 2026, Jason flight after
        // 22bd5c27 + D3 screenshots): procedural still flat -- the
        // generated sheath was pure tint with a narrow white core
        // and the blob a tint disc with a small white centre,
        // where D3's true textures carry a BROAD white-hot core
        // inside an orange/pink/mint sheath (RedBlueLaser /
        // PurpleGreenLaser star halves, per-colour body/blob ogf).
        // Fix: poc now carries the true D3 red/green/purple bolt
        // sets + MicrowaveRing saturate material (converter
        // export_bot_laser_assets.py); this consumer selects the
        // set by recipe tint and uses the poc materials as-is,
        // exactly like the blue player control. No procedural
        // bolt/ring textures remain; missing poc assets fail open
        // to the tinted stock core, loudly logged.
        // BOLT/RING ROUND 4 (Dec 14 2026, Jason flight after
        // d0450783: no visible change; log tint=RGBA(1,0,0) red /
        // RGBA(1,0,1) purple). Measured on disk: the poc bolt/ring
        // materials are ALREADY neutral (star/blob _TintColor 0.5
        // grey, body _Color white + _EmissionColor 1.4 white, ring
        // 0.5 grey -- field-identical to the blue player control),
        // and ApplyBoltVisual never tinted the visual child. The
        // surviving pure-tint multiply was the STOCK core:
        // ApplyTint pure-tinted every stock renderer on every
        // driven shot, and HideStockMesh early-returned on repeat
        // pool slots (s_hiddenRenderers already captured) without
        // re-hiding -- so a stock renderer the game re-enabled on
        // Fire showed the flat pure-tint core over the true bolt.
        // Fix: visual first; when the visual applied and hides the
        // stock mesh, the stock renderers are NOT tinted at all
        // (light colour only), HideStockMesh re-hides on EVERY
        // shot, and the bolt materials are neutral clones with
        // colour forced white/neutral exactly like the player
        // control (texture carries the colour), logged with their
        // actual material colours. Ring audited: _TintColor
        // (0.5,0.5,0.5,alpha/2) neutral grey, now logged actual.
        // Fail-open unchanged: no poc assets = tinted stock core.
        // SQUID PLASMA + RING (Dec 14 2026 evening, Jason
        // round-5 flight: laser bolts GOOD, untouched here).
        // (1) Squid Robot Plasma had NO visual: the tinted
        // stock proj_beam Lancer core (1.19 m streak,
        // _CoreColor/_Color/_EmissionColor/_TintColor all
        // [0.25,1,0.25], green light range 8) -- too bright/
        // green. D3 page: plasma.OOF, WF_SATURATE, alpha 0.8,
        // light [0.25,1,0.25] dist 10 (=2 m). Fix: attach the
        // true D3 plasma.OOF quad already in poc for the
        // player gun (mesh_plasma/mat_plasma_0, 0.271 m),
        // hide stock, alpha folded into tint RGB (below),
        // light half intensity range 2. Converter now emits
        // visual kind "plasma"; the deployed sidecar predates
        // it, so Weapon=="Robot Plasma" is the transitional
        // fallback until the next reconvert.
        // (2) Ring centre filled in game though texture/
        // material measured correct offline: Unity
        // Particles/Additive blends One/One, so _TintColor
        // ALPHA never dims RGB -- the D3 0.8 saturate factor
        // was lost (rim at full 1.0), and the stock blue
        // light (range 8, full intensity) washed the wall
        // behind the hole blue; bloom did the rest. Fix:
        // fold alpha into tint RGB (0.5*alpha grey), light
        // half intensity range 5 (D3 dist 25 x SCALE 0.20),
        // ring texture mipMapBias -1 so minification mips
        // stop bleeding rim colour into the black centre.
        // Bolt visuals/materials/light are NOT changed:
        // bolt shots restore stock light intensity/range.
        // BOLT/RING ROUND 5 (Dec 14 2026, Jason flight after
        // e45db49b: still flat, log neutral): offline render of
        // the deployed poc proved the root cause rounds 1-4
        // missed -- the bolt BODY material was Standard OPAQUE
        // and the body prism (0.144 m) is wider than the star
        // fins (0.107 m) and blob quad (0.112 m) inside it, so
        // the white-hot core/sheath was depth-occluded and only
        // the flat saturated body surface showed (blue player
        // control has the same defect). Fix is in the poc
        // (SetupPropAssets: all three submeshes Particles/
        // Additive, body included -- D3 glow object); this DLL
        // logs bodyShader= as flight proof and HideStockMesh
        // now hides every stock Renderer type. Ring texture/
        // material measured correct offline (black centre,
        // additive); no ring material change.
        // WEAPON VISUAL PIPELINE (Dec 14, 2026, Jason: lots of
        // weapons, shouldn't hand-hold each one; do one, do
        // them all). Audit found the same failure classes
        // outside the bolts: Squid Robot Plasma had NO visual
        // recipe ("tinted stock already is their look") so it
        // fired a pure-green tinted Lancer core with the stock
        // 8 m light wash (D3: plasma.OOF blob, alpha 0.8,
        // light [0.25,1,0.25] dist 10 = 2 m); concussion was a
        // stock missile_pod; every driven shot kept the stock
        // carrier light range; the player Microwave ring was
        // procedural. The pipeline gates (converter
        // _visual_recipe + tools/verify_weapon_visual_pipeline.py):
        // real D3 art only, blend from D3 flags, neutral
        // material (alpha = page/2), Clamp+no-mip quad
        // textures, light from the page (colour light_rgb,
        // range light_dist*0.2, intensity 0.5), stock carrier
        // hidden whole. This consumer derives kind "model"
        // from weapon_fields.fire_image so deployed sidecars
        // (visual null for plasma/concussion) work unchanged;
        // new sidecars carry the recipe explicitly. Bolts are
        // locked (Jason flight-proven Dec 14): mesh/material
        // untouched, only their light range follows gate 5.
        // clips and material caches (Phase 3 lifecycle pattern); pooled
// projectile materials restore on the next non-bot-weapons shot
// reusing the slot, before LaserLookSound's postfix runs
// (HarmonyPriority), so a Gyro shot never captures a magenta bolt
// as its "original".
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Plain pure core (harness-loadable, no Unity fields).
    internal static class D3MissileTrailCore
    {
        public static bool IsMissileClassWeapon(
            string weapon)
        {
            if (string.IsNullOrEmpty(weapon)) return false;
            string w = weapon.ToLowerInvariant();
            return w.Contains("missile") ||
                w.Contains("cyclone") || w.Contains("swarm") ||
                w.Contains("homing") || w.Contains("concussion") ||
                w.Contains("mega") || w.Contains("smart") ||
                w.Contains("napalm rocket") ||
                w.Contains("black shark") ||
                w.Contains("guided") || w.Contains("stinger") ||
                w.Contains("frag");
        }
    }

    public static class BotWeapons
    {
        private const string kTag = "[D3BotWeapons]";

        // ---- Pure schedule / gate logic (offline-verifier driven) ----

        // D3 battery clock: a battery fires when
        // last_fire + waits[cur] < gametime; cur advances after the
        // shot (random pick when WBF_RANDOM_FIRE_ORDER). Given the
        // shot time, the wait index that governed it, and a [0,1)
        // random value, return the next ready time and next index.
        internal static float ScheduleNext(float[] waits, bool randomOrder,
            int maskIndex, float shotTime, float rng01, out int nextMask)
        {
            if (randomOrder)
            {
                int pick = (int)(rng01 * waits.Length);
                if (pick < 0) pick = 0;
                if (pick >= waits.Length) pick = waits.Length - 1;
                nextMask = pick;
            }
            else
            {
                nextMask = (maskIndex + 1) % waits.Length;
            }
            return shotTime + waits[nextMask];
        }

        // First ready time after latching: D3 inits last_fire at
        // spawn with cur_mask 0, so the first shot waits waits[0]
        // (random order: a random pick from the set). Latching
        // happens at level load, so by first contact the battery is
        // simply ready; readiness never expires.
        internal static float InitialReady(float[] waits, bool randomOrder,
            float latchTime, float rng01, out int maskIndex)
        {
            if (randomOrder)
            {
                int pick = (int)(rng01 * waits.Length);
                if (pick < 0) pick = 0;
                if (pick >= waits.Length) pick = waits.Length - 1;
                maskIndex = pick;
            }
            else
            {
                maskIndex = 0;
            }
            return latchTime + waits[maskIndex];
        }

        // Pure identity gate: drive this robot's firing only when a
        // bound sidecar record matched it, the record is
        // consumer-active, the enemy type agrees (when the record
        // names one), and the robot is not a stock variant/super/
        // alien/guidebot.
        internal static bool GateDecision(bool hasRecord,
            bool consumerActive, bool enemyTypeMatches, bool isVariant,
            bool isSuper, bool isAlien, bool isGuidebot)
        {
            return hasRecord && consumerActive && enemyTypeMatches &&
                   !isVariant && !isSuper && !isAlien && !isGuidebot;
        }

        // Per-step fire clip: overload.clips[maskIndex] when the
        // recipe carries per-step clips (Swatter), else the
        // single recipe clip. Pure, offline-verifier driven.
        internal static string ClipForStep(string clip,
            string[] clips, int maskIndex)
        {
            if (clips != null && maskIndex >= 0 &&
                maskIndex < clips.Length)
                return clips[maskIndex];
            return clip;
        }

        // Per-step fire-sound import_volume (Dec 17 2026
        // audio volumes): null = no fire_sounds[] in the
        // sidecar, stock cue volumes stand. Pure.
        internal static float? VolumeForStep(float[] volumes,
            int maskIndex)
        {
            if (volumes == null || maskIndex < 0 ||
                maskIndex >= volumes.Length)
                return null;
            return volumes[maskIndex];
        }

        // Level-load lifecycle: 1 = (re)latch for this D3 level,
        // -1 = clear all state (stock level), 0 = no-op. Mirrors
        // LaserLookSound.LifecycleDecision.
        internal static int LifecycleDecision(bool known, bool d3Applied,
            bool isD3, bool authoritative)
        {
            if (authoritative)
                return isD3 ? 1 : -1;
            if (isD3)
                return (known && d3Applied) ? 0 : 1;
            return (known && !d3Applied) ? 0 : -1;
        }

        // Pure matcen-prod choice (offline-verifier driven),
        // mirroring RobotHp.ChooseProd: both slots the same
        // gname wins; differing slots win only when exactly
        // one prod's enemy_type matches the spawned robot
        // type; otherwise null (ambiguous -- stock weapons,
        // never guess). Dec 14 overnight: L2 has 7/11 mixed
        // two-prod matcens and the old Prod1==Prod2 gate
        // skipped every one, reverting matcen D3bot20 /
        // Squidnew / RAS1 spawns to stock weapons. All 7 L2
        // pairs have distinct enemy types, so the spawned
        // type disambiguates them exactly.
        internal static string ChooseMatcenProd(string prod1,
            string prod2, string prod1EnemyType,
            string prod2EnemyType, string spawnedEnemyType)
        {
            return RobotHp.ChooseProd(prod1, prod2,
                prod1EnemyType, prod2EnemyType, spawnedEnemyType);
        }

        // ---- Pure visual logic (offline-verifier driven) ----

        // On-screen diameter in pixels for a ring of diameterM
        // at distM, vertical fovDeg, screen height px. The
        // arrow lesson: a visual under ~10 px is invisible;
        // 0.80 m at 10 m / 1080p / 90 deg fov is ~43 px.
        internal static float RingDiameterPx(float diameterM,
            float distM, float screenH, float fovDeg)
        {
            if (distM <= 0f || diameterM <= 0f)
                return 0f;
            float halfFovRad = fovDeg * 0.5f * (float)Math.PI / 180f;
            float pxPerRad = (screenH * 0.5f) /
                (float)Math.Tan(halfFovRad);
            return diameterM / distM * pxPerRad;
        }

        // Bolt colour set selection (round 3, pure, offline-
        // verifier driven): recipe tint -> poc asset suffix.
        // D3 tints are pure: red (1,0,0) Gyro/RAS1, green (0,1,0)
        // Swatter, purple (1,0,1) Orbot; anything else falls back
        // to the blue player-control set.
        internal static string BoltColourKey(float r, float g, float b)
        {
            if (r > 0.5f && b > 0.5f && g < 0.5f) return "purple";
            if (r > 0.5f && r >= g && r >= b) return "red";
            if (g > 0.5f && g >= r && g >= b) return "green";
            return "blue";
        }

        // Authored bolt mesh length per colour (OOF bounds at
        // SCALE 0.20): red/purple 1.856 m, green/blue 1.871 m.
        internal static float BoltMeshLengthM(string colour)
        {
            return (colour == "red" || colour == "purple")
                ? 1.856f : 1.871f;
        }

        // Squid/ring pure logic (offline-verifier driven).
        // Particles/Additive is Blend One/One: tint alpha
        // does not dim RGB, so the D3 saturate alpha must
        // fold into the tint RGB (0.5 grey = 1.0x in this
        // shader, so 0.5*alpha = alpha x brightness).
        internal static float AdditiveTintGrey(float alpha)
        {
            return 0.5f * alpha;
        }

        internal static bool IsPlasmaVisual(string kind,
            string weapon)
        {
            return kind == "plasma"
                || weapon == "Robot Plasma";
        }

        // Stock-light recipe per visual kind: (intensity
        // factor, range m; range <0 = stock range).
        // Ring D3 light_dist 25 x 0.20 = 5 m, plasma
        // 10 x 0.20 = 2 m; bolts keep stock exactly.
        internal static float VisualLightRangeM(string kind)
        {
            if (kind == "planar_ring") return 5f;
            if (kind == "plasma") return 2f;
            return -1f;
        }

        internal static float VisualLightIntensityFactor(
            string kind)
        {
            return (kind == "planar_ring"
                || kind == "plasma") ? 0.5f : 1f;
        }

        // ---- Runtime state ----

        private class BatteryState
        {
            public D3Sidecar.BotWeaponBatteryRecord Record;
            public ProjPrefab Proj;
            // Per-step projectiles aligned with Record.Steps
            // (Dec 20 2026 tank/turret); null = battery Proj
            // governs every step.
            public List<ProjPrefab> StepProjs;
            public float NextReady;
            public int MaskIndex;
            public bool LoggedFirstShot;

            // Recipe governing the current step.
            public D3Sidecar.BotWeaponBatteryRecord StepRecord()
            {
                if (Record.Steps != null && MaskIndex >= 0 &&
                    MaskIndex < Record.Steps.Count)
                    return Record.Steps[MaskIndex];
                return Record;
            }

            public ProjPrefab StepProj()
            {
                if (StepProjs != null && MaskIndex >= 0 &&
                    MaskIndex < StepProjs.Count)
                    return StepProjs[MaskIndex];
                return Proj;
            }
        }

        private class BotState
        {
            public Robot RobotRef;
            public D3Sidecar.BotWeaponsRecord Record;
            public List<BatteryState> Batteries =
                new List<BatteryState>();
        }

        // Latched bots by robot instance ID; claimed sidecar
        // instances ("gname#index") so two same-type bots never
        // claim one record instance.
        // D3 identity name for a latched robot (kill-feed
        // relabel, Dec 20 2026). Null = unknown, stock
        // label stands.
        // Dec 28 2026 unit4 L13 count feed: live latched
        // robots by lowercased D3 gname (qObjCountTypeID).
        // Dead robots are destroyed objects (Unity fake
        // null); unlatched placed bots are not counted --
        // latch runs on Robot.Start for placed bots, and
        // the guard root is a level timer, so the feed is
        // complete before it can fire. Save-load force
        // latch also sets RobotRef below.
        internal static System.Collections.Generic.
            Dictionary<string, int> CountLiveByGname()
        {
            var counts = new System.Collections.Generic.
                Dictionary<string, int>();
            foreach (BotState state in s_bots.Values)
            {
                if (state == null || state.Record == null ||
                    state.RobotRef == null)
                    continue;
                string g = (state.Record.Gname ?? "")
                    .ToLowerInvariant();
                int n;
                counts[g] = counts.TryGetValue(g, out n)
                    ? n + 1 : 1;
            }
            return counts;
        }

        internal static string D3NameFor(Robot robot)
        {
            if (robot == null) return null;
            BotState state;
            if (s_bots.TryGetValue(robot.GetInstanceID(),
                    out state) && state.Record != null)
                return state.Record.Gname;
            return null;
        }

        private static readonly Dictionary<int, BotState> s_bots =
            new Dictionary<int, BotState>();
        private static readonly HashSet<string> s_claimed =
            new HashSet<string>();
        private static readonly HashSet<int> s_rejected =
            new HashSet<int>();

        // In-flight shot: robot instance ID -> battery being fired
        // inside the current MaybeFire call.
        private static int s_pendingRobotId = -1;
        private static BatteryState s_pendingBattery;
        private static BotState s_pendingBot;
        private static int s_pendingExtraShots;
        // Declined-fire probe throttle, per robot instance.
        private static readonly Dictionary<int, float>
            s_declinedLogAt = new Dictionary<int, float>();

        // Robot fields mutated for the pending shot, restored in the
        // MaybeFire postfix.
        private static bool s_savedValid;
        private static ProjPrefab s_savedProj;
        private static WeaponUnlock s_savedProjLevel;
        private static int s_savedBurstMin;
        private static int s_savedBurstMax;
        private static float s_savedRefireMin;
        private static float s_savedRefireMax;
        private static float s_savedBurstDelayMin;
        private static float s_savedBurstDelayMax;
        private static FiringDistribution s_savedDistribution;
        private static float s_savedRefireTime;

        // Cue-slot capture for the in-flight shot (Gyro pattern).
        private static List<KeyValuePair<int, AudioClip>> s_cueCapture;
        // Captured cue element volumes for the in-flight
        // shot (Dec 17 2026 audio volumes), restored with
        // the clips in RestoreCue.
        private static List<KeyValuePair<SFXCueElement,
            float[]>> s_cueVolCapture;
        private static readonly Dictionary<string, AudioClip> s_clips =
            new Dictionary<string, AudioClip>();
        private static bool s_clipsLoaded;

        // Bolt tint: clones cached per (source material, tint),
        // originals per pooled projectile instance.
        private static readonly Dictionary<string, Material> s_tintCache =
            new Dictionary<string, Material>();
        private static readonly Dictionary<int,
            List<KeyValuePair<MeshRenderer, Material[]>>> s_origMats =
            new Dictionary<int,
                List<KeyValuePair<MeshRenderer, Material[]>>>();

        // Attached visual quads, by pooled projectile instance
        // ID, plus stock renderer enabled-states captured while
        // a visual shot hides the bolt mesh. Both restore on
        // pool reuse by a non-visual shot (see RemoveVisual).
        private const string kVisualName = "D3BotWeaponVisual";
        private static readonly Dictionary<int, GameObject> s_visuals =
            new Dictionary<int, GameObject>();
        private static readonly Dictionary<int,
            List<KeyValuePair<Renderer, bool>>> s_hiddenRenderers =
            new Dictionary<int,
                List<KeyValuePair<Renderer, bool>>>();
        private static Mesh s_quadMesh;
        // D3 bolt mesh/materials from the poc bundle (bolt
        // visual, Dec 14, 2026), loaded lazily like the clips.
        // True D3 bolt sets by colour (round 3) + ring material.
        private static readonly Dictionary<string, Mesh>
            s_boltMeshes = new Dictionary<string, Mesh>();
        private static readonly Dictionary<string, Material[]>
            s_boltMatSets = new Dictionary<string, Material[]>();
        private static Material s_ringMat;
        // Napalm blob frame materials (Dec 15 2026):
        // mat_napalm_blob_0..12, NapalmGunBlob.oaf frames.
        private static readonly List<Material> s_napalmMats =
            new List<Material>();
        // Neutral clones of the poc bolt sets (round 4), cached
        // per colour; colour forced white/neutral so no tint
        // multiply can collapse the true D3 texture.
        private static readonly Dictionary<string, Material[]>
            s_boltNeutralMatSets =
                new Dictionary<string, Material[]>();
        private static readonly HashSet<string>
            s_boltLoggedColours = new HashSet<string>();
        private static bool s_boltMissingLogged;
        private static readonly Dictionary<string, Material>
            s_visualMats = new Dictionary<string, Material>();
        private static bool s_visualLogged;
        // Model-kind visuals (plasma blob, concussion missile)
        // + original carrier light per pool slot (gate 5
        // rewrites colour/range/intensity; pool restore hands
        // the stock light back).
        private static readonly Dictionary<string, Mesh>
            s_modelMeshes = new Dictionary<string, Mesh>();
        private static readonly Dictionary<string, Material[]>
            s_modelMatSets =
                new Dictionary<string, Material[]>();
        private static readonly HashSet<string>
            s_modelLogged = new HashSet<string>();
        private class OrigLight
        {
            public Color Color;
            public float Range;
            public float Intensity;
        }
        private static readonly Dictionary<int, OrigLight>
            s_origLights = new Dictionary<int, OrigLight>();

        private static bool s_lifecycleKnown;
        private static bool s_lifecycleD3Applied;
        private static string s_latchedLevelTag;

        private static bool IsD3Level()
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return false;
                if (GameplayManager.Level == null ||
                    !GameplayManager.Level.IsAddOn)
                    return false;
                return D3Sidecar.Get() != null;
            }
            catch
            {
                return false;
            }
        }

        // Per-level-instance latch state ONLY (bots, claimed
        // instances, pending shot, tracked visuals). Asset
        // caches (clips, bolt/ring/model meshes+materials)
        // deliberately survive: they are loaded poc assets
        // that outlive the bundle unload, and clearing them
        // on a StartLevel-only detection (bundle already
        // unloaded) would lose the true bolt/ring visuals
        // for the whole level. Dec 14 overnight reload fix:
        // this clear now runs on EVERY D3 level load,
        // including a same-level restart/reload/quickload --
        // the old tag-unchanged skip left s_claimed full, so
        // 0 placed armed bots re-latched and every bot fell
        // back to stock weapons after a restart.
        private static void ClearLatchState(string why)
        {
            if (s_bots.Count > 0 || s_claimed.Count > 0)
                Debug.Log(kTag + " clearing bot latch state (" +
                    why + "), latched bots=" + s_bots.Count +
                    " claimed=" + s_claimed.Count);
            s_bots.Clear();
            s_claimed.Clear();
            s_rejected.Clear();
            s_pendingRobotId = -1;
            s_pendingBattery = null;
            s_pendingBot = null;
            RestoreCue();
            // Pooled projectiles die with the level; any visual
            // child still tracked is stale. Destroy what we can
            // still reach so a stock level never shows a ring.
            foreach (KeyValuePair<int, GameObject> kv in s_visuals)
            {
                if (kv.Value != null)
                    UnityEngine.Object.Destroy(kv.Value);
            }
            s_visuals.Clear();
            s_hiddenRenderers.Clear();
            BotKeyframeDriver.ClearAll(why);
            ThiefSteal.ClearAll(why);
            BotMelee.ClearAll(why);
        }

        private static void ClearAll(string why)
        {
            if (s_bots.Count > 0 || s_lifecycleD3Applied)
                Debug.Log(kTag + " clearing bot weapons state (" + why +
                    "), latched bots=" + s_bots.Count);
            ClearLatchState(why);
            s_clips.Clear();
            s_clipsLoaded = false;
            s_boltMeshes.Clear();
            s_boltMatSets.Clear();
            s_boltNeutralMatSets.Clear();
            s_ringMat = null;
            s_boltLoggedColours.Clear();
            s_boltMissingLogged = false;
            s_tintCache.Clear();
            s_visualMats.Clear();
            s_visualLogged = false;
            s_modelMeshes.Clear();
            s_modelMatSets.Clear();
            s_napalmMats.Clear();
            s_modelLogged.Clear();
            s_origLights.Clear();
            s_origMats.Clear();
            s_latchedLevelTag = null;
        }

        // ---- Identity latching ----

        private static BotState MakeState(
            D3Sidecar.BotWeaponsRecord record, float now)
        {
            var state = new BotState { Record = record };
            foreach (D3Sidecar.BotWeaponBatteryRecord bat in
                     record.Batteries)
            {
                ProjPrefab proj;
                try
                {
                    proj = (ProjPrefab)Enum.Parse(
                        typeof(ProjPrefab), bat.Proj);
                }
                catch
                {
                    proj = ProjPrefab.none;
                }
                if (proj == ProjPrefab.none ||
                    !Enum.IsDefined(typeof(ProjPrefab), proj))
                {
                    // Dec 22 2026 superthief: one unrepresentable
                    // battery (Laser Level 5, no Overload recipe)
                    // must not drop the whole record -- the
                    // representable homing battery, steal, skin
                    // and keyframes still drive. Named earmark:
                    // that battery stays silent until a recipe
                    // exists (converter side).
                    Debug.Log(kTag + " unknown proj '" + bat.Proj +
                        "' for " + record.Gname + " " + bat.Weapon +
                        " -- battery skipped (named earmark), " +
                        "record still driven");
                    continue;
                }
                List<ProjPrefab> stepProjs = null;
                if (bat.Steps != null)
                {
                    stepProjs = new List<ProjPrefab>();
                    foreach (D3Sidecar.BotWeaponBatteryRecord
                                 step in bat.Steps)
                    {
                        ProjPrefab sp;
                        try
                        {
                            sp = (ProjPrefab)Enum.Parse(
                                typeof(ProjPrefab), step.Proj);
                        }
                        catch { sp = ProjPrefab.none; }
                        if (sp == ProjPrefab.none ||
                            !Enum.IsDefined(typeof(ProjPrefab), sp))
                        {
                            Debug.Log(kTag + " unknown step proj '"
                                + step.Proj + "' for "
                                + record.Gname + " " + step.Weapon
                                + " -- record not driven");
                            return null;
                        }
                        stepProjs.Add(sp);
                    }
                }
                int mask;
                float ready = InitialReady(bat.Waits, bat.RandomOrder,
                    now, UnityEngine.Random.value, out mask);
                state.Batteries.Add(new BatteryState
                {
                    Record = bat,
                    Proj = proj,
                    StepProjs = stepProjs,
                    NextReady = ready,
                    MaskIndex = mask,
                });
            }
            return state;
        }

        // Thief identities latch even when the converter marked
        // the record consumer-inactive (Dec 22 2026 L3 flight:
        // superthief consumer_active=false because its Laser
        // Level 5 battery has no recipe, so NOTHING latched --
        // no steal tracking, no keyframes, no D3 skin; the
        // ghosted stock CLAWBOTB roamed audible + invisible).
        // Steal/skin/keyframes are identity mechanics, not
        // weapon recipes. Pure, verifier-driven.
        internal static bool RecordLatchable(string gname,
            bool consumerActive)
        {
            return consumerActive || gname == "Thiefbot" ||
                gname == "superthief";
        }

        private static bool RobotEligible(Robot robot,
            D3Sidecar.BotWeaponsRecord record)
        {
            bool typeMatches = record.EnemyType == null ||
                robot.robot_type.ToString() == record.EnemyType;
            bool thief = record.Gname == "Thiefbot" ||
                record.Gname == "superthief";
            return GateDecision(true,
                RecordLatchable(record.Gname,
                    record.ConsumerActive),
                typeMatches,
                robot.m_variant,
                // A thief identity proven by sidecar instance
                // position is not a stock super variant.
                thief ? false : robot.m_super,
                robot.m_alien,
                robot.m_is_guide_bot);
        }

        // Match one robot to the nearest unclaimed sidecar instance
        // of a consumer-active record with a matching enemy type.
        // Returns true when latched (or already latched/rejected).
        private static bool TryLatch(Robot robot, float maxDist)
        {
            int id = robot.GetInstanceID();
            if (s_bots.ContainsKey(id) || s_rejected.Contains(id))
                return s_bots.ContainsKey(id);
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return false;
            Vector3 pos = robot.transform.position;
            D3Sidecar.BotWeaponsRecord bestRecord = null;
            int bestIndex = -1;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.BotWeaponsRecord record in data.BotWeapons)
            {
                if (!RecordLatchable(record.Gname,
                        record.ConsumerActive))
                    continue;
                if (record.EnemyType != null &&
                    robot.robot_type.ToString() != record.EnemyType)
                    continue;
                for (int i = 0; i < record.Instances.Count; i++)
                {
                    string key = record.Gname + "#" + i;
                    if (s_claimed.Contains(key))
                        continue;
                    float d = Vector3.Distance(pos,
                        record.Instances[i].Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestRecord = record;
                        bestIndex = i;
                    }
                }
            }
            if (bestRecord == null || bestDist > maxDist)
                return false;
            if (!RobotEligible(robot, bestRecord))
            {
                s_rejected.Add(id);
                Debug.Log(kTag + " not driving " + bestRecord.Gname +
                    " instance (variant/super/alien/guidebot) type=" +
                    robot.robot_type);
                return false;
            }
            BotState state = MakeState(bestRecord, Time.time);
            if (state == null)
            {
                s_rejected.Add(id);
                return false;
            }
            s_claimed.Add(bestRecord.Gname + "#" + bestIndex);
            state.RobotRef = robot;
            s_bots[id] = state;
            Debug.Log(kTag + " latched " + bestRecord.Gname + " (" +
                bestRecord.Instances[bestIndex].Source + ") type=" +
                robot.robot_type + " dist=" +
                bestDist.ToString("0.00") + " batteries=" +
                state.Batteries.Count
                + (bestRecord.Unarmed ? " UNARMED (stock fire "
                   + "suppressed)" : ""));
            // Thief first: the superthief skin graft renames
            // the stock moving_sm hierarchy so the keyframe
            // driver binds the real superthief rig (22 tracks),
            // not the ClawbotB/thiefbot carrier (16).
            ThiefSteal.OnLatched(robot, bestRecord.Gname);
            // Body by gname before keyframes bind (Dec 26 CED
            // graft): tracks must bind the graft rig, not the
            // carrier's.
            RobotBodyGraft.OnLatched(robot, bestRecord.Gname);
            BotKeyframeDriver.OnLatched(robot, bestRecord.Gname);
            BotMelee.OnLatched(robot, bestRecord.Gname);
            return true;
        }

        // Save-load restore (D3SaveRobotIdentity): latch a
        // respawned robot under its known D3 gname. The
        // placed-instance claim set is already full (the
        // placed robots deserialize replaced claimed them)
        // and the bot may have moved far from its instance,
        // so neither TryLatch gate applies; eligibility
        // (variant/super/alien/guidebot) still does, so a
        // restored bot is driven exactly as a placed one.
        internal static bool ForceLatchSaveLoad(Robot robot,
            string gname)
        {
            if (robot == null || string.IsNullOrEmpty(gname))
                return false;
            int id = robot.GetInstanceID();
            BotState existing;
            if (s_bots.TryGetValue(id, out existing) &&
                existing.Record != null &&
                existing.Record.Gname == gname)
                return true;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return false;
            D3Sidecar.BotWeaponsRecord record = null;
            foreach (D3Sidecar.BotWeaponsRecord rec in
                     data.BotWeapons)
            {
                // RecordLatchable, not ConsumerActive (Dec 22
                // 2026 cartridge/thief slice): superthief is
                // consumer_active=false (Laser-5 battery has
                // no recipe), so a save-load superthief never
                // latched here -- no ThiefSteal tracking, no
                // skin graft, no identity for ScriptState
                // ghost/cloak/clipboard binding, and the intro
                // physical applies gave up on the roamed
                // invisible bot. TryLatch already uses
                // RecordLatchable; the save-load path must too.
                if (RecordLatchable(rec.Gname,
                        rec.ConsumerActive) &&
                    rec.Gname == gname)
                {
                    record = rec;
                    break;
                }
            }
            if (record == null ||
                !RobotEligible(robot, record))
                return false;
            BotState state = MakeState(record, Time.time);
            if (state == null)
                return false;
            // Claim the nearest instance (stealing the claim
            // from the destroyed placed robot) so later
            // matcen/container latching stays consistent.
            int bestIndex = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < record.Instances.Count; i++)
            {
                float d = Vector3.Distance(
                    robot.transform.position,
                    record.Instances[i].Pos);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIndex = i;
                }
            }
            if (bestIndex >= 0)
                s_claimed.Add(gname + "#" + bestIndex);
            s_rejected.Remove(id);
            state.RobotRef = robot;
            s_bots[id] = state;
            Debug.Log(kTag + " latched " + gname +
                " (save-load) type=" + robot.robot_type +
                " batteries=" + state.Batteries.Count +
                (record.Unarmed
                    ? " UNARMED (stock fire suppressed)"
                    : ""));
            // Thief first, as in TryLatch: the superthief
            // skin graft renames the stock moving_sm
            // hierarchy so the keyframe driver binds the
            // real superthief rig, not the carrier.
            ThiefSteal.OnLatched(robot, gname);
            RobotBodyGraft.OnLatched(robot, gname);
            BotKeyframeDriver.OnLatched(robot, gname);
            BotMelee.OnLatched(robot, gname);
            return true;
        }

        // Level-load scan: latch every placed robot sitting on a
        // sidecar instance before anyone moves. Greedy by distance
        // so a close pair (L1 Orbots 2.2 m apart) claims correctly.
        private static void LatchLevelRobots()
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return;
                Robot[] robots = UnityEngine.Object.FindObjectsOfType<Robot>();
                var pairs = new List<KeyValuePair<float, Robot>>();
                foreach (Robot robot in robots)
                {
                    if (robot == null)
                        continue;
                    float best = float.MaxValue;
                    foreach (D3Sidecar.BotWeaponsRecord record in
                             data.BotWeapons)
                    {
                        if (!RecordLatchable(record.Gname,
                                record.ConsumerActive))
                            continue;
                        if (record.EnemyType != null &&
                            robot.robot_type.ToString() != record.EnemyType)
                            continue;
                        foreach (D3Sidecar.BotWeaponInstanceRecord inst in
                                 record.Instances)
                        {
                            float d = Vector3.Distance(
                                robot.transform.position, inst.Pos);
                            if (d < best) best = d;
                        }
                    }
                    if (best <= 6f)
                        pairs.Add(new KeyValuePair<float, Robot>(
                            best, robot));
                }
                pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
                foreach (KeyValuePair<float, Robot> pair in pairs)
                    TryLatch(pair.Value, 6f);
                Debug.Log(kTag + " level latch: " + s_bots.Count +
                    " bot(s) driven on " + data.LevelTag);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LatchLevelRobots failed (fail open): " +
                    ex.Message);
            }
        }

        // ---- Clips (poc bundle, Gyro LoadAssets pattern) ----

        // Clip names come from the sidecar recipes themselves
        // (laser1, WpnRbtMicrowave, plasmaNEW, ...), never a
        // hardcoded list: a new mapped weapon needs only its
        // poc clip + converter recipe. Dec 26 L4 slice: when
        // the poc bundle has no such clip, fall back to an
        // embedded real D3 .wav (Resources/botclip_<lower>.wav,
        // graft_tex precedent, no poc rebuild) -- Declas4 /
        // Laser04 / RbtSixShot for the Laser 5/4-step/6 rows.
        // Still fail-open: no clip anywhere = stock cue.
        private static bool LoadClip(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            if (s_clips.ContainsKey(name))
                return true;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    AudioClip clip =
                        bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                    {
                        s_clips[name] = clip;
                        return true;
                    }
                }
                AudioClip embedded = LoadEmbeddedClip(name);
                if (embedded != null)
                {
                    s_clips[name] = embedded;
                    Debug.Log(kTag + " clip " + name +
                        " from embedded D3 wav");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClip " + name +
                    " failed (fail open): " + ex.Message);
            }
            return false;
        }

        // Dec 26 overnight slice B: shared embedded
        // D3 clip loader (voice/anim/melee consumers
        // fall back here when the poc lacks the clip).
        internal static AudioClip LoadEmbeddedClip(string name)
        {
            string res = "GameMod.Resources.botclip_" +
                name.ToLowerInvariant() + ".wav";
            using (System.IO.Stream stream = Assembly
                .GetExecutingAssembly()
                .GetManifestResourceStream(res))
            {
                if (stream == null)
                    return null;
                byte[] raw = new byte[stream.Length];
                int read = 0;
                while (read < raw.Length)
                {
                    int n = stream.Read(raw, read,
                        raw.Length - read);
                    if (n <= 0)
                        break;
                    read += n;
                }
                int channels, rate;
                float[] samples = ParseWavPcm16(raw,
                    out channels, out rate);
                if (samples == null || channels <= 0 ||
                    rate <= 0)
                    return null;
                AudioClip clip = AudioClip.Create(name,
                    samples.Length / channels, channels,
                    rate, false);
                clip.SetData(samples, 0);
                return clip;
            }
        }

        // Pure RIFF/WAVE PCM16 decode (offline-verifier
        // driven): walks chunks (D3 wavs carry a PAD chunk
        // before data), returns interleaved samples in
        // -1..1, or null on anything that is not PCM16.
        internal static float[] ParseWavPcm16(byte[] raw,
            out int channels, out int rate)
        {
            channels = 0;
            rate = 0;
            if (raw == null || raw.Length < 44 ||
                raw[0] != (byte)'R' || raw[1] != (byte)'I' ||
                raw[2] != (byte)'F' || raw[3] != (byte)'F' ||
                raw[8] != (byte)'W' || raw[9] != (byte)'A' ||
                raw[10] != (byte)'V' || raw[11] != (byte)'E')
                return null;
            int pos = 12;
            int fmtChannels = 0, fmtRate = 0;
            bool fmtPcm16 = false;
            while (pos + 8 <= raw.Length)
            {
                string id = System.Text.Encoding.ASCII
                    .GetString(raw, pos, 4);
                long size = BitConverter.ToUInt32(raw,
                    pos + 4);
                long body = pos + 8;
                if (body + size > raw.Length)
                    return null;
                if (id == "fmt " && size >= 16)
                {
                    int audioFmt = BitConverter.ToUInt16(
                        raw, (int)body);
                    fmtChannels = BitConverter.ToUInt16(
                        raw, (int)body + 2);
                    fmtRate = (int)BitConverter.ToUInt32(
                        raw, (int)body + 4);
                    int bits = BitConverter.ToUInt16(raw,
                        (int)body + 14);
                    fmtPcm16 = audioFmt == 1 && bits == 16;
                }
                else if (id == "data")
                {
                    if (!fmtPcm16 || fmtChannels <= 0 ||
                        fmtRate <= 0)
                        return null;
                    int count = (int)(size / 2);
                    float[] samples = new float[count];
                    for (int i = 0; i < count; i++)
                    {
                        short v = BitConverter.ToInt16(raw,
                            (int)body + i * 2);
                        samples[i] = v / 32768f;
                    }
                    channels = fmtChannels;
                    rate = fmtRate;
                    return samples;
                }
                pos = (int)(body + size + (size & 1));
            }
            return null;
        }

        private static void LoadClips()
        {
            if (s_clipsLoaded)
                return;
            try
            {
                var wanted = new List<string>();
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data != null)
                {
                    foreach (D3Sidecar.BotWeaponsRecord record in
                             data.BotWeapons)
                    {
                        if (!RecordLatchable(record.Gname,
                                record.ConsumerActive))
                            continue;
                        foreach (D3Sidecar.BotWeaponBatteryRecord bat
                                 in record.Batteries)
                        {
                            if (!string.IsNullOrEmpty(bat.Clip) &&
                                !wanted.Contains(bat.Clip))
                                wanted.Add(bat.Clip);
                            if (bat.Clips != null)
                                foreach (string stepClip in bat.Clips)
                                    if (!string.IsNullOrEmpty(stepClip) &&
                                        !wanted.Contains(stepClip))
                                        wanted.Add(stepClip);
                        }
                    }
                }
                var report = new List<string>();
                foreach (string name in wanted)
                    report.Add(name + "=" + LoadClip(name));
                s_clipsLoaded = true;
                Debug.Log(kTag + " clips: " +
                    string.Join(" ", report.ToArray()));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClips failed (fail open): " +
                    ex.Message);
            }
        }

        // True when the shot inside the current MaybeFire is a
        // battery shot whose recipe owns the bolt look/sound
        // (tint and/or clip: red, purple, microwave, plasma,
        // green). LaserLookSound must not touch those (its
        // pool-restore branch would overwrite the battery
        // tint, its cue capture would double-swap). Driven
        // shots with neither (concussion) return false.
        internal static bool DrivenShotOwnsLook(GameObject owner)
        {
            try
            {
                if (s_pendingBattery == null || owner == null)
                    return false;
                var stepRec = s_pendingBattery.StepRecord();
                if (!stepRec.HasTint &&
                    string.IsNullOrEmpty(ClipForStep(
                        stepRec.Clip, stepRec.Clips,
                        s_pendingBattery.MaskIndex)))
                    return false;
                Robot robot = owner.GetComponent<Robot>();
                if (robot == null)
                    robot = owner.GetComponentInParent<Robot>();
                return robot != null &&
                    robot.GetInstanceID() == s_pendingRobotId;
            }
            catch
            {
                return false;
            }
        }

        private static AudioClip[] SoundEffectsArray()
        {
            try
            {
                UnityAudio audio = GameManager.m_audio;
                if (audio == null)
                    return null;
                FieldInfo f = typeof(UnityAudio).GetField(
                    "m_sound_effects",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null)
                    return null;
                return (AudioClip[])f.GetValue(audio);
            }
            catch
            {
                return null;
            }
        }

        // Private stock fields (refire_time, m_damage, m_lifetime,
        // m_homing_cur_strength are private in Assembly-CSharp;
        // IL-verified present). Cached FieldInfo, fail-open.
        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        private static FieldInfo PrivateField(Type type, string name)
        {
            string key = type.FullName + "." + name;
            FieldInfo f;
            if (s_fieldCache.TryGetValue(key, out f))
                return f;
            f = type.GetField(name, BindingFlags.NonPublic |
                BindingFlags.Public | BindingFlags.Instance);
            s_fieldCache[key] = f;
            if (f == null)
                Debug.Log(kTag + " private field not found: " + key);
            return f;
        }

        private static float GetPrivateFloat(object obj, string name,
            float fallback)
        {
            try
            {
                FieldInfo f = PrivateField(obj.GetType(), name);
                return f == null ? fallback : (float)f.GetValue(obj);
            }
            catch
            {
                return fallback;
            }
        }

        private static void SetPrivateFloat(object obj, string name,
            float value)
        {
            try
            {
                FieldInfo f = PrivateField(obj.GetType(), name);
                if (f != null)
                    f.SetValue(obj, value);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SetPrivateFloat " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // Install the battery clip into every SoundEffect slot the
        // firing cue reads, capturing originals for restore (the
        // sound plays inside Projectile.Fire, so the swap brackets
        // it; restoring after cannot affect the started source).
        private static void SwapCue(Projectile proj,
            string clipName, float? volume)
        {
            try
            {
                s_cueCapture = null;
                s_cueVolCapture = null;
                if (string.IsNullOrEmpty(clipName))
                    return;
                AudioClip clip;
                if (!s_clips.TryGetValue(clipName, out clip) ||
                    clip == null)
                {
                    // Bundle may have loaded after LoadClips ran.
                    if (!LoadClip(clipName) ||
                        !s_clips.TryGetValue(clipName, out clip) ||
                        clip == null)
                        return;
                }
                AudioClip[] arr = SoundEffectsArray();
                if (arr == null)
                    return;
                SFXCue cue = proj.m_firing_sfx;
                if (cue == SFXCue.none)
                    return;
                if (SFXCueManager.cue_data == null ||
                    (int)cue >= SFXCueManager.cue_data.Count)
                    return;
                SFXCueData data = SFXCueManager.cue_data[(int)cue];
                if (data == null)
                    return;
                var capture = new List<KeyValuePair<int, AudioClip>>();
                var volCapture = new List<KeyValuePair<
                    SFXCueElement, float[]>>();
                for (int i = 0; i < data.num_layers &&
                     i < data.layers.Length; i++)
                {
                    SFXCueLayer layer = data.layers[i];
                    if (layer == null) continue;
                    for (int j = 0; j < layer.num_elements &&
                         j < layer.elements.Length; j++)
                    {
                        SFXCueElement el = layer.elements[j];
                        if (el == null) continue;
                        int slot = (int)el.effect;
                        if (slot < 0 || slot >= arr.Length) continue;
                        bool seen = false;
                        foreach (KeyValuePair<int, AudioClip> kv in capture)
                            if (kv.Key == slot) { seen = true; break; }
                        if (!seen)
                            capture.Add(new KeyValuePair<int, AudioClip>(
                                slot, arr[slot]));
                        arr[slot] = clip;
                        if (volume.HasValue)
                        {
                            // D3-true gain (Dec 17 2026):
                            // D3 scales the sample by
                            // import_volume at load; the
                            // stock cue layers each play
                            // one element, so installing
                            // the D3 clip in every layer
                            // at stock volumes both
                            // duplicated it and dropped
                            // the D3 scale. Layer 0 plays
                            // at import_volume, the rest
                            // are silenced for this shot.
                            volCapture.Add(new KeyValuePair<
                                SFXCueElement, float[]>(el,
                                new float[] { el.vol_min,
                                    el.vol_max }));
                            float v = i == 0
                                ? volume.Value : 0f;
                            el.vol_min = v;
                            el.vol_max = v;
                        }
                    }
                }
                if (capture.Count > 0)
                    s_cueCapture = capture;
                if (volCapture.Count > 0)
                    s_cueVolCapture = volCapture;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapCue failed (fail open): " +
                    ex.Message);
            }
        }

        private static void RestoreCue()
        {
            try
            {
                if (s_cueVolCapture != null)
                {
                    foreach (KeyValuePair<SFXCueElement,
                                 float[]> kv in s_cueVolCapture)
                    {
                        kv.Key.vol_min = kv.Value[0];
                        kv.Key.vol_max = kv.Value[1];
                    }
                    s_cueVolCapture = null;
                }
                if (s_cueCapture == null)
                    return;
                AudioClip[] arr = SoundEffectsArray();
                if (arr != null)
                {
                    foreach (KeyValuePair<int, AudioClip> kv in
                             s_cueCapture)
                    {
                        if (kv.Key >= 0 && kv.Key < arr.Length)
                            arr[kv.Key] = kv.Value;
                    }
                }
                s_cueCapture = null;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreCue failed (fail open): " +
                    ex.Message);
            }
        }

        // Destroy the stock trail particle + trail renderer
        // elements Fire just spawned for this driven shot (see
        // header). Fields nulled so projectile death does not
        // DelayedDestroy an already-destroyed element, and so
        // LaserLookSound's TintTrail (Gyro path, lower priority)
        // sees no element to tint. Fail-open.
        // Dec 28 2026 Jason reversal: missile trails are
        // Overload defaults only, D3 smoke removed. Bolt/
        // ring primaries keep the Dec 13/14 suppression
        // (locked); missile-class weapons keep the stock
        // Overload trail particle/renderer.
        internal static bool IsMissileClassWeapon(
            string weapon)
        {
            return D3MissileTrailCore.IsMissileClassWeapon(
                weapon);
        }
        private static void SuppressTrails(Projectile proj)
        {
            try
            {
                foreach (string name in new string[] {
                    "m_trail_effect_pe", "m_trail_renderer_pe" })
                {
                    FieldInfo f = PrivateField(typeof(Projectile),
                        name);
                    if (f == null)
                        continue;
                    ParticleElement pe =
                        f.GetValue(proj) as ParticleElement;
                    if (pe != null)
                    {
                        pe.Destroy();
                        f.SetValue(proj, null);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SuppressTrails failed " +
                    "(fail open): " + ex.Message);
            }
        }


        // ---- Weapon visual pipeline: effective kind + light ----

        // Poc mesh key for a model-image weapon, by fire_image
        // stem (converter POC_MODEL_MESH_KEYS is the same map).
        internal static string ModelMeshKey(string fireImage)
        {
            if (string.IsNullOrEmpty(fireImage))
                return null;
            switch (fireImage.ToLowerInvariant())
            {
                case "plasma.oof": return "plasma";
                case "concussionmissile.oof":
                    return "concussion";
                case "fusionblobnewj.oof": return "fusion";
                case "vausstracer.oof": return "vauss";
                case "massdrivertracer.oof":
                    return "massdriver";
                case "emdspinner.oof": return "emd";
                // Dec 28 unit3: CycloneProjectile.OOF is
                // mesh_cyclone in poc (player preload);
                // BotWeapons never loaded it, so Hood
                // Cyclone fired a tinted proj_beam streak.
                case "cycloneprojectile.oof":
                    return "cyclone";
                case "swarm.oof": return "swarm";
                default: return null;
            }
        }

        // Effective visual kind: the sidecar recipe when it
        // carries one, else derived from the weapon page
        // fire_image (deployed sidecars predate kind "model";
        // plasma/concussion carried visual null and fell back
        // to tinted stock -- the Squid brightness bug).
        internal static string EffectiveVisualKind(
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            if (record.HasVisual
                && !string.IsNullOrEmpty(record.VisualKind))
                return record.VisualKind == "plasma"
                    ? "model" : record.VisualKind;
            if (IsPlasmaVisual(record.VisualKind,
                    record.Weapon))
                return "model";
            string key = ModelMeshKey(record.WeaponFireImage);
            return key != null ? "model" : null;
        }

        internal static string EffectiveMeshKey(
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            if (!string.IsNullOrEmpty(record.VisualMeshKey))
                return record.VisualMeshKey;
            string key = ModelMeshKey(record.WeaponFireImage);
            if (key != null)
                return key;
            return IsPlasmaVisual(record.VisualKind,
                record.Weapon) ? "plasma" : null;
        }

        // Gate 5 light: colour = page light_rgb, range =
        // light_dist * 0.2, intensity 0.5 (flight-proven bot
        // bolt value). Never the stock carrier light (proj_beam
        // 0.5/8 m purple washed every driven shot, Squid worst:
        // D3 range 2 m). Original captured once per pool slot
        // and restored on non-driven reuse.
        private static void ApplyWeaponLight(Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            if (proj.c_light == null)
                return;
            int instId = proj.GetInstanceID();
            if (!s_origLights.ContainsKey(instId))
                s_origLights[instId] = new OrigLight
                {
                    Color = proj.c_light.color,
                    Range = proj.c_light.range,
                    Intensity = proj.c_light.intensity,
                };
            proj.c_light.color = record.LightColor;
            if (record.LightRangeM > 0f)
                proj.c_light.range = record.LightRangeM;
            proj.c_light.intensity = 0.5f;
        }

        private static void RestoreOrigLight(Projectile proj)
        {
            OrigLight orig;
            if (proj.c_light != null
                && s_origLights.TryGetValue(
                    proj.GetInstanceID(), out orig))
            {
                proj.c_light.color = orig.Color;
                proj.c_light.range = orig.Range;
                proj.c_light.intensity = orig.Intensity;
                s_origLights.Remove(proj.GetInstanceID());
            }
        }

        // ---- Bolt tint (Gyro RedClone generalized) ----

        private static Material TintClone(Material src, Color tint)
        {
            if (src == null) return null;
            string key = src.GetInstanceID() + ":" +
                tint.r.ToString("0.00") + "," +
                tint.g.ToString("0.00") + "," +
                tint.b.ToString("0.00");
            Material clone;
            if (s_tintCache.TryGetValue(key, out clone) && clone != null)
                return clone;
            clone = new Material(src);
            if (clone.HasProperty("_CoreColor"))
            {
                // Keep the streak texture: dropping it was the
                // Dec 11 orange-blob flight.
                clone.SetColor("_CoreColor", tint);
            }
            else if (clone.HasProperty("_MainTex"))
            {
                clone.SetTexture("_MainTex", null);
            }
            if (clone.HasProperty("_Color"))
                clone.SetColor("_Color", tint);
            if (clone.HasProperty("_EmissionColor"))
                clone.SetColor("_EmissionColor", tint);
            if (clone.HasProperty("_TintColor"))
                clone.SetColor("_TintColor", tint);
            s_tintCache[key] = clone;
            return clone;
        }

        private static void ApplyTint(Projectile proj, Color tint)
        {
            int instId = proj.GetInstanceID();
            if (!s_origMats.ContainsKey(instId))
            {
                var orig = new List<KeyValuePair<MeshRenderer,
                    Material[]>>();
                foreach (MeshRenderer mr in
                         proj.GetComponentsInChildren<MeshRenderer>(true))
                {
                    // Never capture/tint our own visual child:
                    // its materials are recipe-owned and
                    // restored by RemoveVisual, not here.
                    if (mr != null &&
                        mr.gameObject.name != kVisualName)
                        orig.Add(new KeyValuePair<MeshRenderer,
                            Material[]>(mr, mr.sharedMaterials));
                }
                s_origMats[instId] = orig;
            }
            foreach (MeshRenderer mr in
                     proj.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null ||
                    mr.gameObject.name == kVisualName) continue;
                Material[] cur = mr.sharedMaterials;
                Material[] tinted = new Material[cur.Length];
                for (int i = 0; i < cur.Length; i++)
                    tinted[i] = TintClone(cur[i], tint);
                mr.sharedMaterials = tinted;
            }
            if (proj.c_light != null)
                proj.c_light.color = tint;
        }

        private static void RestoreOrigMats(Projectile proj)
        {
            try
            {
                List<KeyValuePair<MeshRenderer, Material[]>> orig;
                if (!s_origMats.TryGetValue(proj.GetInstanceID(),
                        out orig))
                    return;
                foreach (KeyValuePair<MeshRenderer, Material[]> kv in
                         orig)
                {
                    if (kv.Key != null)
                        kv.Key.sharedMaterials = kv.Value;
                }
                s_origMats.Remove(proj.GetInstanceID());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreOrigMats failed (fail open): " +
                    ex.Message);
            }
        }

        // ---- Per-weapon visual (planar ring quad) ----

        private static Mesh QuadMesh()
        {
            if (s_quadMesh != null)
                return s_quadMesh;
            var mesh = new Mesh();
            mesh.name = "D3BotWeaponVisualQuad";
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(1f, 1f), new Vector2(0f, 1f),
            };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            // Generous bounds: the parent projectile transform
            // moves/scales under us; never frustum-cull the ring
            // while its centre is on screen.
            mesh.bounds = new Bounds(Vector3.zero,
                new Vector3(4f, 4f, 4f));
            s_quadMesh = mesh;
            return mesh;
        }

        private static Material VisualMaterial(
            D3Sidecar.BotWeaponBatteryRecord record, Projectile proj)
        {
            string key = record.VisualKind + ":" +
                record.VisualColor.r.ToString("0.00") + "," +
                record.VisualColor.g.ToString("0.00") + "," +
                record.VisualColor.b.ToString("0.00") + ":" +
                record.VisualAlpha.ToString("0.00");
            Material mat = null;
            if (s_visualMats.TryGetValue(key, out mat) && mat != null)
                return mat;
            // Ring archaeology (Dec 14 2026): Dec 13 flight-passed
            // ring was alpha-blend, transparent centre; round 2
            // eed6fa1 switched to additive and Jason's centre
            // complaint never cleared. Poc material is
            // alpha-blend again, true MicrowaveRing RGB with
            // texture alpha = max(R,G,B) (centre/corners 0).
            // Ring shader fix (Dec 14 eve): archaeology poc used
            // Sprites/Default, the only external built-in shader
            // reference in the bundle -- it resolved to
            // Hidden/InternalErrorShader in Overload and the ring
            // was invisible (Jason's long flight: missiles and
            // lasers, no ring). Poc now uses Particles/Alpha
            // Blended, embedded in the bundle like the
            // fog/steam mat_poc_particle control. It multiplies
            // 2.0 * _TintColor * tex, so tint is 0.5 grey with
            // alpha/2. Clone so recipe alpha can be set without
            // mutating the poc asset. Missing poc asset or an
            // unresolved shader fails open (null -> stock core
            // stands) but logs LOUDLY, never silently.
            LoadBoltAssets();
            if (s_ringMat == null)
                return null;
            mat = new Material(s_ringMat);
            mat.name = "D3BotWeaponVisualMat";
            if (mat.shader == null ||
                mat.shader.name.Contains("InternalErrorShader"))
            {
                Debug.LogError(kTag + " RING SHADER UNRESOLVED: " +
                    (mat.shader == null ? "null" : mat.shader.name) +
                    " kind=" + record.VisualKind +
                    " -- ring visual NOT applied, stock stands");
                return null;
            }
            if (mat.HasProperty("_TintColor"))
                mat.SetColor("_TintColor", new Color(0.5f, 0.5f,
                    0.5f, record.VisualAlpha * 0.5f));
            mat.renderQueue = 3000;
            s_visualMats[key] = mat;
            if (!s_visualLogged)
            {
                s_visualLogged = true;
                Debug.Log(kTag + " visual material shader=" +
                    mat.shader.name + " kind=" + record.VisualKind +
                    " alphaBlend=dec13 trueTex=MicrowaveRing" +
                    " centre=transparent alpha=" +
                    record.VisualAlpha +
                    " matTint=" + (mat.HasProperty("_TintColor")
                        ? mat.GetColor("_TintColor").ToString()
                        : "none"));
            }
            return mat;
        }

        // Shared visual child (ring quad or bolt mesh) on a
        // pooled projectile, created once per pool slot and
        // re-meshed per shot so a slot can alternate kinds.
        private static GameObject EnsureVisualChild(
            Projectile proj)
        {
            int instId = proj.GetInstanceID();
            GameObject visual;
            if (!s_visuals.TryGetValue(instId, out visual) ||
                visual == null)
            {
                visual = new GameObject(kVisualName);
                visual.transform.SetParent(proj.transform, false);
                visual.AddComponent<MeshFilter>();
                MeshRenderer mr =
                    visual.AddComponent<MeshRenderer>();
                mr.shadowCastingMode = UnityEngine.Rendering
                    .ShadowCastingMode.Off;
                mr.receiveShadows = false;
                s_visuals[instId] = visual;
            }
            visual.SetActive(true);
            return visual;
        }

        // Hide the stock bolt mesh renderers for a visual
        // shot, capturing enabled-states once per pool slot
        // (RemoveVisual restores them). Round 4: re-hide on
        // EVERY shot, not just the first on a slot -- the game
        // can re-enable stock renderers when a pooled projectile
        // refires, and the old early-return left the pure-tint
        // stock core visible over the true D3 bolt.
        private static void HideStockMesh(
            Projectile proj, GameObject visual,
            D3Sidecar.BotWeaponBatteryRecord record,
            bool force = false)
        {
            if (!record.VisualHideStockMesh && !force
                && EffectiveVisualKind(record) == null)
                return;
            int instId = proj.GetInstanceID();
            List<KeyValuePair<Renderer, bool>> hidden;
            bool captured =
                s_hiddenRenderers.TryGetValue(instId, out hidden);
            if (!captured)
                hidden = new List<
                    KeyValuePair<Renderer, bool>>();
            // Round 5: hide EVERY stock Renderer type, not just
            // MeshRenderer -- a stock sprite/particle/trail glow
            // would paint over the D3 bolt/ring exactly like the
            // old stock core did. (proj_beam measured: only _mesh
            // + Light, but other carriers differ.)
            foreach (Renderer mr in
                     proj.GetComponentsInChildren<
                         Renderer>(true))
            {
                if (mr == null ||
                    mr.gameObject == visual ||
                    D3MissileTrail.IsTrailChild(proj, mr))
                    continue;
                if (!captured)
                    hidden.Add(new KeyValuePair<
                        Renderer, bool>(mr, mr.enabled));
                mr.enabled = false;
            }
            s_hiddenRenderers[instId] = hidden;
        }

        // Load the D3 bolt mesh/materials from the poc bundle
        // (LaserLookSound.LoadAssets pattern: scan loaded
        // bundles by asset name). MUST run while the bundle is
        // still loaded -- OnLevelLoad in the PostLoadCleanup
        // Prefix, alongside LoadClips; by the first shot the
        // bundle is unloaded and this finds nothing (Dec 14).
        // Fail-open: no assets = the tinted stock core stands,
        // loudly logged once.
        private static bool LoadBoltAssets()
        {
            // Eager napalm spray preload inside the
            // bundle window, even when bolt assets are
            // already complete (lazy first-shot preload
            // found the bundle unloaded, Dec 22 audit).
            NapalmStream.PreloadAssets();
            if (s_boltMeshes.Count >= 4 && s_ringMat != null
                && s_modelMeshes.Count >= 2)
                return true;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    foreach (string colour in new string[]
                        { "blue", "red", "green", "purple" })
                    {
                        if (!s_boltMeshes.ContainsKey(colour))
                        {
                            Mesh mesh = bundle.LoadAsset<Mesh>(
                                "mesh_laser_" + colour);
                            if (mesh != null)
                                s_boltMeshes[colour] = mesh;
                        }
                        if (!s_boltMatSets.ContainsKey(colour))
                        {
                            Material m0 = bundle.LoadAsset<Material>(
                                "mat_laser_" + colour + "_0");
                            Material m1 = bundle.LoadAsset<Material>(
                                "mat_laser_" + colour + "_1");
                            Material m2 = bundle.LoadAsset<Material>(
                                "mat_laser_" + colour + "_2");
                            if (m0 != null && m1 != null && m2 != null)
                                s_boltMatSets[colour] =
                                    new Material[] { m0, m1, m2 };
                        }
                    }
                    if (s_ringMat == null)
                        s_ringMat = bundle.LoadAsset<Material>(
                            "mat_microwave_ring");
                    if (s_napalmMats.Count == 0)
                    {
                        for (int i = 0; i < 13; i++)
                        {
                            Material nm =
                                bundle.LoadAsset<Material>(
                                    "mat_napalm_blob_" + i);
                            if (nm == null)
                                break;
                            s_napalmMats.Add(nm);
                        }
                        // Dec 22: D3 saturate/additive
                        // clones (see NapalmStream).
                        NapalmStream.SaturateInPlace(
                            s_napalmMats);
                    }
                    foreach (string key in new string[]
                        { "plasma", "concussion", "cyclone",
                          "swarm" })
                    {
                        if (s_modelMeshes.ContainsKey(key))
                            continue;
                        Mesh mm = bundle.LoadAsset<Mesh>(
                            "mesh_" + key);
                        if (mm == null)
                            continue;
                        var mats = new List<Material>();
                        for (int i = 0; i < mm.subMeshCount; i++)
                        {
                            Material mat =
                                bundle.LoadAsset<Material>(
                                    "mat_" + key + "_" + i);
                            if (mat == null)
                                break;
                            mats.Add(mat);
                        }
                        if (mats.Count == mm.subMeshCount)
                        {
                            s_modelMeshes[key] = mm;
                            s_modelMatSets[key] = mats.ToArray();
                        }
                    }
                    if (s_boltMeshes.Count >= 4 && s_ringMat != null
                        && s_modelMeshes.Count >= 2)
                        break;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadBoltAssets failed " +
                    "(fail open): " + ex.Message);
            }
            // Retry saturate if an earlier preload ran
            // without a donor shader (idempotent).
            NapalmStream.SaturateInPlace(s_napalmMats);
            bool complete = s_boltMeshes.Count >= 4
                && s_boltMatSets.Count >= 4 && s_ringMat != null
                && s_modelMeshes.Count >= 2;
            if (!complete && !s_boltMissingLogged)
            {
                s_boltMissingLogged = true;
                Debug.Log(kTag + " bolt assets missing (meshes=" +
                    s_boltMeshes.Count + " matSets=" +
                    s_boltMatSets.Count + " ring=" +
                    (s_ringMat != null) + " models=" +
                    s_modelMeshes.Count +
                    "); driven lasers keep tinted stock core");
            }
            if (complete)
                Debug.Log(kTag + " bolt assets loaded trueTex=d3-ogf" +
                    " colours=blue,red,green,purple ring=" +
                    s_ringMat.name + " models=" +
                    s_modelMeshes.Count);
            return complete;
        }

        // Neutral clones of a poc bolt material set (round 4):
        // every colour property forced white/neutral exactly
        // like the blue player-laser control -- additive
        // star/blob _TintColor 0.5 grey (= 1.0x RGB in the
        // Particles/Additive shader), body _Color white and
        // _EmissionColor 1.4 white HDR. The true D3 texture
        // carries the colour; no recipe tint ever multiplies
        // it. Cloned (not the shared poc assets) so nothing
        // else can mutate the bolt's colours under us.
        private static Material[] NeutralBoltMats(
            string colour, Material[] src)
        {
            Material[] mats;
            if (s_boltNeutralMatSets.TryGetValue(colour, out mats)
                && mats != null && mats.Length == src.Length)
            {
                bool alive = true;
                foreach (Material m in mats)
                    if (m == null) alive = false;
                if (alive) return mats;
            }
            mats = new Material[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                Material clone = new Material(src[i]);
                clone.name = src[i].name + "_neutral";
                if (clone.HasProperty("_TintColor"))
                    clone.SetColor("_TintColor",
                        new Color(0.5f, 0.5f, 0.5f, 1f));
                if (clone.HasProperty("_Color"))
                    clone.SetColor("_Color",
                        new Color(1f, 1f, 1f, 1f));
                if (clone.HasProperty("_EmissionColor"))
                    clone.SetColor("_EmissionColor",
                        new Color(1.4f, 1.4f, 1.4f, 1.4f));
                if (clone.HasProperty("_CoreColor"))
                    clone.SetColor("_CoreColor",
                        new Color(1f, 1f, 1f, 1f));
                mats[i] = clone;
            }
            s_boltNeutralMatSets[colour] = mats;
            return mats;
        }

        // Actual colour properties of a material set, for the
        // bolt-visual log line (round 4: the log must prove the
        // material colour, not print the recipe tint).
        private static string MatColoursString(Material[] mats)
        {
            var parts = new List<string>();
            foreach (Material m in mats)
            {
                if (m == null) { parts.Add("null"); continue; }
                string s = m.name + ":";
                if (m.HasProperty("_TintColor"))
                    s += "_TintColor=" +
                        m.GetColor("_TintColor");
                if (m.HasProperty("_Color"))
                    s += "_Color=" + m.GetColor("_Color");
                if (m.HasProperty("_EmissionColor"))
                    s += "_EmissionColor=" +
                        m.GetColor("_EmissionColor");
                parts.Add(s);
            }
            return "[" + string.Join(" ", parts.ToArray()) + "]";
        }

        // Solid D3 bolt form for a driven laser shot (round 3,
        // neutralised round 4): the true D3 bolt mesh for the
        // recipe tint's colour with neutral-clone materials
        // exactly like the blue player control. Identity local
        // rotation: the mesh is Z-long and the projectile
        // transform's forward is its travel axis. Scale is
        // recipe length over the colour's authored mesh length,
        // compensated for parent lossy scale. Returns false on
        // missing assets (fail open: tinted stock core stands).
        private static bool ApplyBoltVisual(Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            LoadBoltAssets();
            Color tint = record.HasTint
                ? record.Tint : record.VisualColor;
            string colour = BoltColourKey(tint.r, tint.g, tint.b);
            Mesh mesh;
            Material[] srcMats;
            if (!s_boltMeshes.TryGetValue(colour, out mesh)
                || mesh == null
                || !s_boltMatSets.TryGetValue(colour, out srcMats)
                || srcMats == null)
                return false; // fail open: tinted stock core
            Material[] mats = NeutralBoltMats(colour, srcMats);
            GameObject visual = EnsureVisualChild(proj);
            visual.GetComponent<MeshFilter>().sharedMesh = mesh;
            visual.GetComponent<MeshRenderer>().sharedMaterials =
                mats;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            float f = record.VisualLengthM > 0f
                ? record.VisualLengthM / BoltMeshLengthM(colour)
                : 1f;
            Vector3 lossy = proj.transform.lossyScale;
            visual.transform.localScale = new Vector3(
                f / Mathf.Max(0.0001f, Mathf.Abs(lossy.x)),
                f / Mathf.Max(0.0001f, Mathf.Abs(lossy.y)),
                f / Mathf.Max(0.0001f, Mathf.Abs(lossy.z)));
            HideStockMesh(proj, visual, record);
            if (!s_boltLoggedColours.Contains(colour))
            {
                s_boltLoggedColours.Add(colour);
                Debug.Log(kTag + " bolt visual: mesh=" + mesh.name +
                    " mats=" + mats.Length +
                    " length=" + record.VisualLengthM +
                    "m tint=RGBA(1.000, 1.000, 1.000, 1.000)" +
                    " recipeTint=" + tint +
                    " matColours=" + MatColoursString(mats) +
                    " bodyShader=" + (mats.Length > 1 && mats[1] != null
                        ? mats[1].shader.name : "none") +
                    " trueTex=d3-ogf colour=" + colour);
            }
            return true;
        }


        // Model-kind visual (pipeline gate 1): the exported D3
        // model (plasma blob quad, concussion missile) at
        // authored scale, poc materials as-is (neutral, gate
        // 3), stock carrier hidden whole (gate 6). Missing poc
        // asset fails open to tinted stock, logged once --
        // never a silent approximation.
        private static bool ApplyModelVisual(Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            LoadBoltAssets();
            string key = EffectiveMeshKey(record);
            Mesh mesh;
            Material[] mats;
            if (key == null
                || !s_modelMeshes.TryGetValue(key, out mesh)
                || mesh == null
                || !s_modelMatSets.TryGetValue(key, out mats)
                || mats == null)
            {
                if (s_modelLogged.Add("missing:" + key))
                    Debug.Log(kTag + " model visual missing key="
                        + (key ?? "none") + " weapon="
                        + record.Weapon
                        + "; tinted stock stands (earmark)");
                return false;
            }
            GameObject visual = EnsureVisualChild(proj);
            visual.GetComponent<MeshFilter>().sharedMesh = mesh;
            visual.GetComponent<MeshRenderer>().sharedMaterials =
                mats;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            Vector3 lossy = proj.transform.lossyScale;
            visual.transform.localScale = new Vector3(
                1f / Mathf.Max(0.0001f, Mathf.Abs(lossy.x)),
                1f / Mathf.Max(0.0001f, Mathf.Abs(lossy.y)),
                1f / Mathf.Max(0.0001f, Mathf.Abs(lossy.z)));
            HideStockMesh(proj, visual, record);
            if (s_modelLogged.Add(key))
                Debug.Log(kTag + " model visual: mesh=" + mesh.name
                    + " mats=" + mats.Length + " weapon="
                    + record.Weapon + " alpha="
                    + record.WeaponAlpha + " lightRange="
                    + record.LightRangeM + "m trueTex=d3-ogf");
            return true;
        }

        // Bitmap visual (FlameRAS Napalm, Dec 15 2026): D3
        // WF_IMAGE_VCLIP|WF_SPRAY|WF_INVISIBLE -- the
        // projectile itself is invisible, the sprayed
        // NapalmGunBlob.oaf frames are the visual. Camera-
        // facing quad at the page diameter (2*custom_size
        // x 0.2 = 0.8 m), frames cycled at the .oaf
        // frametime 0.07 s by NapalmBlobAnimator, stock
        // carrier hidden whole, page light via
        // ApplyWeaponLight. Missing poc frames fail open to
        // tinted stock, logged once.
        private static bool ApplyBitmapVisual(Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            LoadBoltAssets();
            if (s_napalmMats.Count == 0)
            {
                if (s_modelLogged.Add("missing:napalm"))
                    Debug.Log(kTag + " napalm blob materials "
                        + "missing; tinted stock stands (earmark)");
                return false;
            }
            GameObject visual = EnsureVisualChild(proj);
            visual.GetComponent<MeshFilter>().sharedMesh =
                QuadMesh();
            MeshRenderer mr =
                visual.GetComponent<MeshRenderer>();
            mr.sharedMaterials = new Material[]
                { s_napalmMats[0] };
            mr.enabled = true;
            visual.transform.localPosition = Vector3.zero;
            Vector3 lossy = proj.transform.lossyScale;
            float d = record.VisualDiameterM > 0f
                ? record.VisualDiameterM : 0.8f;
            visual.transform.localScale = new Vector3(
                d / Mathf.Max(0.0001f, Mathf.Abs(lossy.x)),
                d / Mathf.Max(0.0001f, Mathf.Abs(lossy.y)),
                d / Mathf.Max(0.0001f, Mathf.Abs(lossy.z)));
            NapalmBlobAnimator anim =
                visual.GetComponent<NapalmBlobAnimator>();
            if (anim == null)
                anim = visual.AddComponent<NapalmBlobAnimator>();
            anim.Begin(s_napalmMats.ToArray(), 0.07f);
            HideStockMesh(proj, visual, record, true);
            if (s_modelLogged.Add("napalm"))
                Debug.Log(kTag + " napalm visual: frames="
                    + s_napalmMats.Count + " diameter=" + d
                    + "m alpha=" + record.VisualAlpha
                    + " lightRange=" + record.LightRangeM
                    + "m trueTex=NapalmGunBlob.oaf");
            return true;
        }

        // Returns true when the visual actually applied (round
        // 4: the Fire postfix uses this to skip the stock tint
        // when the visual hides the stock mesh; false = fail
        // open, tinted stock core stands).
        private static bool ApplyVisual(Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            try
            {
                string kind = EffectiveVisualKind(record);
                if (kind == "bolt")
                    return ApplyBoltVisual(proj, record);
                if (kind == "model")
                    return ApplyModelVisual(proj, record);
                if (kind == "bitmap")
                    return ApplyBitmapVisual(proj, record);
                if (kind != "planar_ring")
                    return false;
                Material mat = VisualMaterial(record, proj);
                if (mat == null)
                    return false;
                GameObject visual = EnsureVisualChild(proj);
                visual.GetComponent<MeshFilter>().sharedMesh =
                    QuadMesh();
                // Explicit array reset: a pool slot that last
                // fired a bolt carries 3 bolt materials on this
                // shared visual child; sharedMaterial alone is
                // not trusted to drop them (ring archaeology).
                MeshRenderer ringMr =
                    visual.GetComponent<MeshRenderer>();
                ringMr.sharedMaterials = new Material[] { mat };
                ringMr.enabled = true;
                // Orient the quad normal to travel (WF_PLANAR),
                // centred on the projectile, diameter in metres
                // regardless of parent scale.
                Vector3 vel = proj.c_rigidbody != null
                    ? proj.c_rigidbody.velocity : Vector3.zero;
                visual.transform.position = proj.transform.position;
                if (vel.sqrMagnitude > 0.0001f)
                    visual.transform.rotation =
                        Quaternion.LookRotation(vel.normalized);
                Vector3 lossy = proj.transform.lossyScale;
                float d = record.VisualDiameterM;
                visual.transform.localScale = new Vector3(
                    d / Mathf.Max(0.0001f, Mathf.Abs(lossy.x)),
                    d / Mathf.Max(0.0001f, Mathf.Abs(lossy.y)),
                    d / Mathf.Max(0.0001f, Mathf.Abs(lossy.z)));
                HideStockMesh(proj, visual, record);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyVisual failed (fail open): " +
                    ex.Message);
                return false;
            }
        }

        // Pool restore for the visual: remove the ring quad and
        // re-enable any stock renderers it hid. Called for every
        // non-visual shot reusing the slot (stock/Gyro/player/
        // player, and our own purple/missile shots).
        private static void RemoveVisual(Projectile proj)
        {
            try
            {
                int instId = proj.GetInstanceID();
                GameObject visual;
                if (s_visuals.TryGetValue(instId, out visual) &&
                    visual != null)
                {
                    // Deactivate, do not Destroy: Destroy is
                    // deferred to end of frame, so a Gyro tint
                    // capture later in this same Projectile.Fire
                    // would still enumerate the ring renderer.
                    // The inactive child is pool-safe and reused
                    // by the next visual shot on this slot;
                    // ClearAll destroys it at level change.
                    visual.SetActive(false);
                }
                List<KeyValuePair<Renderer, bool>> hidden;
                if (s_hiddenRenderers.TryGetValue(instId, out hidden))
                {
                    foreach (KeyValuePair<Renderer, bool> kv
                             in hidden)
                    {
                        if (kv.Key != null)
                            kv.Key.enabled = kv.Value;
                    }
                    s_hiddenRenderers.Remove(instId);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RemoveVisual failed (fail open): " +
                    ex.Message);
            }
        }

        // Explicit homing (Dec 27 2026): every driven shot
        // gets its recipe homing, never the stock carrier's.
        // A recipe with no homing value (older sidecar null)
        // is dumbfire 0, not leave-stock. Pure decision for
        // the offline verifier; Apply writes both fields
        // Projectile.Fire recomputes per shot (pool-safe).
        internal static float HomingForRecipe(bool hasHoming,
            float recipeHoming, int difficulty)
        {
            if (!hasHoming)
                return 0f;
            return D3Difficulty.DrivenHoming(recipeHoming,
                difficulty);
        }

        private static void ApplyRecipeHoming(
            Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord rec, int difficulty)
        {
            float homing = HomingForRecipe(rec.HasHoming,
                rec.Homing, difficulty);
            proj.m_homing_strength = homing;
            SetPrivateFloat(proj, "m_homing_cur_strength",
                homing);
        }

        // Enemy Cyclone main (Dec 28 unit3, reversing
        // Dec 27 dumbfire): stock homing stays zeroed by
        // ApplyRecipeHoming; D3Homing enemy-team mode
        // acquires the player ship at the D3 page rate
        // and D3Cyclone spawns Swarm x6 on timeout --
        // same page/consumer as the player Cyclone.
        // Missing page = fail open dumbfire, logged.
        private static void TrackCycloneMain(
            Projectile proj, GameObject owner,
            D3Sidecar.BotWeaponBatteryRecord rec)
        {
            if (rec == null || rec.Weapon != "Cyclone Pack")
                return;
            D3Sidecar.PlayerSecondaryRecord page =
                D3Cyclone.Page();
            if (page == null)
            {
                Debug.Log(kTag + " Cyclone page missing; " +
                    "enemy main dumbfire (fail open)");
                return;
            }
            D3Homing.Track(proj, "Cyclone",
                page.HasHoming
                    ? page.HomingFovDot
                    : page.PageHomingFov,
                page.HasHoming
                    ? page.HomingMaxDistM : 100f,
                page.HomingThrustTimeS > 0f
                    ? page.HomingThrustTimeS
                    : page.PageThrustTimeS,
                page.SpeedMps,
                page.PhysFullRotthrust,
                page.PhysRotdrag,
                page.PhysMass,
                page.PhysDrag,
                page.PhysFullThrust,
                true);
            D3Cyclone.TrackMain(proj, true, owner, page);
        }

        // Hide stock carrier renderers for an enemy
        // Swarm shot, captured for pool restore by
        // RemoveVisual (mesh_swarm poc earmark).
        internal static void HideSwarmStock(Projectile proj)
        {
            int instId = proj.GetInstanceID();
            List<KeyValuePair<Renderer, bool>> hidden;
            bool captured =
                s_hiddenRenderers.TryGetValue(instId,
                    out hidden);
            if (!captured)
                hidden = new List<
                    KeyValuePair<Renderer, bool>>();
            foreach (Renderer mr in
                     proj.GetComponentsInChildren<
                         Renderer>(true))
            {
                if (mr == null ||
                    D3MissileTrail.IsTrailChild(proj, mr))
                    continue;
                if (!captured)
                    hidden.Add(new KeyValuePair<
                        Renderer, bool>(mr, mr.enabled));
                mr.enabled = false;
            }
            s_hiddenRenderers[instId] = hidden;
        }

        // Dec 30 Wave D exact gunpoint consumer: install
        // GPNT fire_pos transforms (model-local metres,
        // parented to the parent submodel node when the
        // graft hierarchy carries it, else robot root --
        // rest pose exact either way) and select the
        // slot this battery step's mask bit maps to
        // (WBAT gp_index). Pure slot math for harness.
        internal static int ExactGunpointSlot(
            int[] batteryGpIndex, int maskBit,
            int gunpointCount)
        {
            if (batteryGpIndex == null || maskBit < 0
                || maskBit >= batteryGpIndex.Length)
                return -1;
            int slot = batteryGpIndex[maskBit];
            return slot >= 0 && slot < gunpointCount
                ? slot : -1;
        }

        private static readonly HashSet<int>
            s_exactGunpointInstalled = new HashSet<int>();
        internal static int ExactGunpointInstalledCount
        {
            get { return s_exactGunpointInstalled.Count; }
        }

        private static void ApplyExactGunpoint(Robot robot,
            BotState state, BatteryState due)
        {
            try
            {
                var rec = state.Record;
                if (rec.GunpointPointsM == null
                    || rec.BatteryGpIndex == null)
                    return;
                int id = robot.GetInstanceID();
                if (!s_exactGunpointInstalled.Contains(id))
                {
                    var fps = new Transform[
                        rec.GunpointPointsM.Length];
                    for (int i = 0;
                         i < rec.GunpointPointsM.Length; i++)
                    {
                        float[] pt = rec.GunpointPointsM[i];
                        var go = new GameObject(
                            "_d3_exact_fire_pos" + i);
                        Transform parentNode = null;
                        int parentSm = rec.GunpointParents
                            != null && i
                            < rec.GunpointParents.Length
                            ? rec.GunpointParents[i] : -1;
                        if (parentSm > 0)
                            foreach (Transform t in robot
                                .GetComponentsInChildren
                                    <Transform>(true))
                                if (t != null && t.name
                                    == "moving_sm" + parentSm)
                                { parentNode = t; break; }
                        if (parentNode != null
                            && parentNode.parent
                                == robot.transform)
                        {
                            go.transform.SetParent(
                                parentNode, false);
                            go.transform.localPosition =
                                new Vector3(pt[0], pt[1],
                                    pt[2])
                                - parentNode.localPosition;
                        }
                        else
                        {
                            go.transform.SetParent(
                                robot.transform, false);
                            go.transform.localPosition =
                                new Vector3(pt[0], pt[1],
                                    pt[2]);
                        }
                        go.transform.localRotation =
                            Quaternion.identity;
                        fps[i] = go.transform;
                    }
                    robot.fire_pos = fps;
                    s_exactGunpointInstalled.Add(id);
                    Debug.Log(kTag + " exact gunpoints "
                        + rec.Gname + " model="
                        + rec.GunpointModel + " count="
                        + fps.Length + ".");
                }
                int batIdx = due.Record.Index;
                int maskBit = due.Record.Gunpoints != null
                    && due.MaskIndex >= 0
                    && due.MaskIndex
                        < due.Record.Gunpoints.Length
                    ? due.Record.Gunpoints[due.MaskIndex]
                    : -1;
                int[] map = batIdx >= 0
                    && batIdx < rec.BatteryGpIndex.Length
                    ? rec.BatteryGpIndex[batIdx] : null;
                int slot = ExactGunpointSlot(map, maskBit,
                    rec.GunpointPointsM.Length);
                if (slot >= 0)
                    MaybeFireIndexFix.SetExactFirePosIndex(
                        robot, slot);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " exact gunpoint failed "
                    + "(fail open): " + ex.Message);
            }
        }

        // ---- MaybeFire gate ----

        [HarmonyPatch(typeof(Robot), "MaybeFire")]
        public static class MaybeFirePatch
        {
            public static bool Prefix(Robot __instance)
            {
                try
                {
                    if (!IsD3Level())
                        return true;
                    // Dallas-ghosted robot is not in the
                    // world: no stock or battery fire
                    // (Dec 23 2026 invisible plaza
                    // mercenary Vauss fire). Before latch
                    // so unlatched ghosted bots are gated
                    // too. Cloaked bots still fire.
                    if (ScriptState.IsGhostedRobot(
                            __instance))
                        return false;
                    // Dec 28 bundle5: rebel/neutral team,
                    // neutral-until-shot, disable-firing
                    // (D3AiFlags) -- no stock/battery fire
                    // at the player while suppressed.
                    if (D3AiFlags.SuppressFire(__instance))
                        return false;
                    int id = __instance.GetInstanceID();
                    BotState state;
                    if (!s_bots.TryGetValue(id, out state))
                    {
                        // Fallback latch (level-load scan missed it:
                        // container release, late spawn). 8 m window;
                        // claimed instances are never re-claimed.
                        if (!TryLatch(__instance, 8f))
                            return true;
                        state = s_bots[id];
                    }
                    float now = Time.time;
                    BatteryState due = null;
                    foreach (BatteryState bat in state.Batteries)
                    {
                        if (now >= bat.NextReady &&
                            (due == null ||
                             bat.NextReady < due.NextReady))
                            due = bat;
                    }
                    if (due == null)
                        return false; // no battery ready: no stock fire
                    // Configure exactly one stock shot of the due
                    // battery's projectile; stock aim/LOS still
                    // decides. Fields restored in Postfix.
                    s_savedProj = __instance.m_fire_projectile;
                    s_savedProjLevel = __instance.m_fire_proj_level;
                    s_savedBurstMin = __instance.m_burst_fire_min;
                    s_savedBurstMax = __instance.m_burst_fire_max;
                    s_savedRefireMin = __instance.m_refire_time_min;
                    s_savedRefireMax = __instance.m_refire_time_max;
                    s_savedBurstDelayMin =
                        __instance.m_burst_delay_time_min;
                    s_savedBurstDelayMax =
                        __instance.m_burst_delay_time_max;
                    s_savedDistribution =
                        __instance.m_firing_distribution;
                    s_savedRefireTime = GetPrivateFloat(__instance,
                        "refire_time", 0f);
                    s_savedValid = true;

                    ApplyExactGunpoint(__instance, state, due);
                    __instance.m_fire_projectile = due.StepProj();
                    __instance.m_fire_proj_level = WeaponUnlock.LEVEL_0;
                    __instance.m_burst_fire_min = 1;
                    __instance.m_burst_fire_max = 1;
                    __instance.m_refire_time_min = 0f;
                    __instance.m_refire_time_max = 0f;
                    __instance.m_burst_delay_time_min = 0f;
                    __instance.m_burst_delay_time_max = 0f;
                    __instance.m_firing_distribution =
                        FiringDistribution.SEQUENTIAL;
                    SetPrivateFloat(__instance, "refire_time", 0f);

                    s_pendingRobotId = id;
                    s_pendingBattery = due;
                    s_pendingBot = state;
                    s_pendingExtraShots = 0;
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " MaybeFire prefix failed " +
                        "(fail open): " + ex.Message);
                    return true;
                }
            }

            public static void Postfix(Robot __instance)
            {
                try
                {
                    if (s_pendingRobotId == __instance.GetInstanceID())
                    {
                        // Stock declined the shot (no LOS/angle/dist):
                        // battery stays ready, clock does not advance.
                        // Probe (Dec 20 2026 derelict Squid):
                        // throttled 2 s/robot, player inside
                        // fire range only. LOS raycast uses
                        // the stock mask; facing dot separates
                        // angle from occlusion in the log.
                        try
                        {
                            int rid = __instance.GetInstanceID();
                            float lastLog;
                            PlayerShip ship =
                                GameManager.m_player_ship;
                            if (ship != null &&
                                s_pendingBot != null &&
                                (!s_declinedLogAt.TryGetValue(
                                     rid, out lastLog) ||
                                 Time.time - lastLog >= 2f))
                            {
                                Vector3 toPlayer =
                                    ship.transform.position -
                                    __instance.transform.position;
                                float dist = toPlayer.magnitude;
                                if (dist <=
                                    __instance.AI_fire_dist)
                                {
                                    s_declinedLogAt[rid] =
                                        Time.time;
                                    float facing = dist > 0.01f
                                        ? Vector3.Dot(
                                            __instance.transform
                                                .forward,
                                            toPlayer / dist)
                                        : 1f;
                                    bool los = !Physics.Raycast(
                                        __instance.transform
                                            .position,
                                        toPlayer.normalized,
                                        dist, 67256320);
                                    // Dec 29 turret slice:
                                    // vis/angle/refire name
                                    // WHICH stock gate
                                    // declined (visibility
                                    // stale vs angle cone
                                    // vs last-seen refire
                                    // trap) -- losClear
                                    // alone could not.
                                    Debug.Log(kTag +
                                        " declined-fire probe " +
                                        s_pendingBot.Record.Gname +
                                        " mode=" +
                                        __instance.AI_mode +
                                        " dist=" +
                                        dist.ToString("F1") +
                                        " facingDot=" +
                                        facing.ToString("F2") +
                                        " vis=" +
                                        __instance.target_visible +
                                        " angleDiff=" +
                                        GetPrivateFloat(
                                            __instance,
                                            "m_target_angle_diff",
                                            -1f).ToString("F1") +
                                        " fireAngle=" +
                                        __instance.AI_fire_angle +
                                        " refire=" +
                                        GetPrivateFloat(
                                            __instance,
                                            "refire_time",
                                            -1f).ToString("F2") +
                                        " losClear=" + los +
                                        " awaken=" +
                                        __instance.AI_awaken_dist +
                                        " fire=" +
                                        __instance.AI_fire_dist +
                                        " fov=" +
                                        __instance.AI_fov +
                                        " pos=" +
                                        __instance.transform
                                            .position);
                                }
                            }
                        }
                        catch (Exception) { }
                        s_pendingRobotId = -1;
                        s_pendingBattery = null;
                        s_pendingBot = null;
                    }
                    if (s_savedValid)
                    {
                        __instance.m_fire_projectile = s_savedProj;
                        __instance.m_fire_proj_level = s_savedProjLevel;
                        __instance.m_burst_fire_min = s_savedBurstMin;
                        __instance.m_burst_fire_max = s_savedBurstMax;
                        __instance.m_refire_time_min = s_savedRefireMin;
                        __instance.m_refire_time_max = s_savedRefireMax;
                        __instance.m_burst_delay_time_min =
                            s_savedBurstDelayMin;
                        __instance.m_burst_delay_time_max =
                            s_savedBurstDelayMax;
                        __instance.m_firing_distribution =
                            s_savedDistribution;
                        SetPrivateFloat(__instance, "refire_time",
                            s_savedRefireTime);
                        s_savedValid = false;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " MaybeFire postfix failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }

        // ---- Projectile.Fire bracket ----

        [HarmonyPatch(typeof(Projectile), "Fire")]
        public static class ProjectileFirePatch
        {
            public static void Prefix(Projectile __instance,
                GameObject owner, ProjTeam team)
            {
                try
                {
                    if (s_pendingBattery == null || owner == null ||
                        team != ProjTeam.ENEMY)
                        return;
                    Robot robot = owner.GetComponent<Robot>();
                    if (robot == null)
                        robot = owner.GetComponentInParent<Robot>();
                    if (robot == null ||
                        robot.GetInstanceID() != s_pendingRobotId)
                        return;
                    var stepRec = s_pendingBattery.StepRecord();
                    SwapCue(__instance, ClipForStep(
                        stepRec.Clip, stepRec.Clips,
                        s_pendingBattery.MaskIndex),
                        VolumeForStep(
                            s_pendingBattery.Record
                                .FireSoundVolumes,
                            s_pendingBattery.MaskIndex));
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Projectile.Fire prefix failed " +
                        "(fail open): " + ex.Message);
                }
            }

            // Priority above LaserLookSound's postfix (default 400)
            // so our pool restore lands before the Gyro tint capture.
            [HarmonyPriority(500)]
            public static void Postfix(Projectile __instance,
                GameObject owner, ProjTeam team)
            {
                try
                {
                    if (__instance == null)
                        return;
                    // Enemy Swarm shot (unit3 shared
                    // D3Cyclone consumer): graft + hide
                    // stock, pool restore via RemoveVisual
                    // on reuse.
                    if (team == ProjTeam.ENEMY &&
                        D3Cyclone.TryApplySwarmShot(
                            __instance, team))
                    {
                        // Missile class: keep Overload
                        // stock trail (Dec 28 reversal).
                        HideSwarmStock(__instance);
                        return;
                    }
                    bool ours = false;
                    if (s_pendingBattery != null && owner != null &&
                        team == ProjTeam.ENEMY)
                    {
                        Robot robot = owner.GetComponent<Robot>();
                        if (robot == null)
                            robot = owner.GetComponentInParent<Robot>();
                        ours = robot != null &&
                            robot.GetInstanceID() == s_pendingRobotId;
                    }
                    if (!ours)
                    {
                        // A stock/Gyro/player shot reusing a
                        // pool slot we tinted: restore originals
                        // and strip any ring visual it carried.
                        RestoreOrigMats(__instance);
                        RestoreOrigLight(__instance);
                        RemoveVisual(__instance);
                        return;
                    }
                    RestoreCue();
                    BatteryState bat = s_pendingBattery;
                    BotState bot = s_pendingBot;
                    // Per-step recipe (Dec 20 2026):
                    // captured before ScheduleNext
                    // advances MaskIndex.
                    var rec = bat.StepRecord();
                    if (s_pendingExtraShots > 0)
                    {
                        // Stock fired more than the one configured
                        // shot inside this MaybeFire; clock already
                        // advanced on the first. Counted for the
                        // log. Visual still applies: it is the
                        // same battery's shot.
                        Debug.Log(kTag + " extra stock shot inside " +
                            "battery MaybeFire (" + bot.Record.Gname +
                            " " + rec.Weapon + ")");
                        if (!IsMissileClassWeapon(rec.Weapon))
                            SuppressTrails(__instance);
                        if (EffectiveVisualKind(bat.Record)
                                != null)
                            ApplyVisual(__instance, bat.Record);
                        else
                            RemoveVisual(__instance);
                        ApplyWeaponLight(__instance, bat.Record);
                        // Same battery, same recipe: an extra
                        // stock shot must not keep stock
                        // damage/life/speed/homing either
                        // (Dec 27 2026 explicit-homing fix;
                        // this branch used to return with
                        // stock homing intact).
                        int extraDifficulty =
                            D3Difficulty.CurrentDifficulty();
                        SetPrivateFloat(__instance, "m_damage",
                            rec.Damage);
                        if (rec.LifeS > 0f)
                            SetPrivateFloat(__instance,
                                "m_lifetime", rec.LifeS);
                        ApplyRecipeHoming(__instance, rec,
                            extraDifficulty);
                        TrackCycloneMain(__instance, owner,
                            rec);
                        if (rec.SpeedMps > 0f &&
                            __instance.c_rigidbody != null)
                        {
                            Vector3 extraVel =
                                __instance.c_rigidbody.velocity;
                            if (extraVel.sqrMagnitude > 0.0001f)
                                __instance.c_rigidbody.velocity =
                                    extraVel.normalized *
                                    D3Difficulty.DrivenSpeed(
                                        rec.SpeedMps,
                                        extraDifficulty);
                        }
                        return;
                    }
                    s_pendingExtraShots++;

                    if (!IsMissileClassWeapon(rec.Weapon))
                        SuppressTrails(__instance);
                    // Round 4: visual FIRST. When the visual
                    // applied and hides the stock mesh, the
                    // stock renderers are not tinted at all --
                    // the pure recipe tint multiplying the
                    // stock core was the flat colour Jason kept
                    // seeing over the true D3 bolt/ring. Only
                    // the light keeps the recipe colour. Tint
                    // still applies when there is no visual,
                    // the visual failed open (missing poc
                    // assets), or it does not hide the stock.
                    // Continuous napalm spray (Dec 20 2026,
                    // D3 DoSprayEffect per-frame): bot
                    // FlameRAS/Stormtrooper stream emits
                    // between damage bolts, same consumer
                    // as player. Emitter at robot origin
                    // toward projectile velocity.
                    if (rec.Weapon == "Napalm" &&
                        owner != null)
                    {
                        try
                        {
                            Vector3 vel =
                                __instance.c_rigidbody != null
                                ? __instance.c_rigidbody
                                    .velocity
                                : Vector3.forward;
                            Vector3 dirW = vel.sqrMagnitude >
                                0.01f ? vel.normalized
                                : owner.transform.forward;
                            NapalmStream.NoteFiring(
                                owner.transform,
                                owner.transform
                                    .InverseTransformPoint(
                                        __instance.transform
                                            .position),
                                owner.transform
                                    .InverseTransformDirection(
                                        dirW),
                                0.2f,
                                rec.SpeedMps,
                                rec.LifeS,
                                rec.VisualDiameterM,
                                false);
                        }
                        catch (Exception) { }
                    }
                    string effKind =
                        EffectiveVisualKind(bat.Record);
                    bool visualApplied = effKind != null
                        && ApplyVisual(__instance, bat.Record);
                    if (effKind == null)
                        RemoveVisual(__instance);
                    if (visualApplied)
                    {
                        RestoreOrigMats(__instance);
                    }
                    else if (rec.HasTint)
                    {
                        ApplyTint(__instance, rec.Tint);
                    }
                    else
                        // Untinted driven shot (concussion):
                        // hand the pool slot back stock-clean
                        // before LaserLookSound captures its
                        // originals at lower priority, so a slot
                        // previously tinted purple/plasma never
                        // becomes the Gyro "original".
                        RestoreOrigMats(__instance);
                    // Gate 5: every driven shot's light comes
                    // from the D3 page, whatever the visual.
                    ApplyWeaponLight(__instance, bat.Record);
                    // Per-shot recipe overrides. Projectile.Fire
                    // recomputes damage/speed/lifetime/homing from
                    // the prefab every shot (IL-verified), so these
                    // writes cannot leak into pooled stock shots.
                    SetPrivateFloat(__instance, "m_damage",
                        rec.Damage);
                    if (rec.LifeS > 0f)
                        SetPrivateFloat(__instance, "m_lifetime",
                            rec.LifeS);
                    int difficulty =
                        D3Difficulty.CurrentDifficulty();
                    // Explicit homing on EVERY driven shot:
                    // dumbfire recipes (and older sidecars
                    // with homing null) zero the stock
                    // carrier homing instead of inheriting
                    // it (Dec 27 2026 L7 Cyclone flight).
                    ApplyRecipeHoming(__instance, rec,
                        difficulty);
                    TrackCycloneMain(__instance, owner, rec);
                    if (rec.SpeedMps > 0f &&
                        __instance.c_rigidbody != null)
                    {
                        Vector3 vel = __instance.c_rigidbody.velocity;
                        if (vel.sqrMagnitude > 0.0001f)
                            __instance.c_rigidbody.velocity =
                                vel.normalized *
                                D3Difficulty.DrivenSpeed(
                                    rec.SpeedMps, difficulty);
                    }

                    int nextMask;
                    bat.NextReady = ScheduleNext(bat.Record.Waits,
                        bat.Record.RandomOrder, bat.MaskIndex, Time.time,
                        UnityEngine.Random.value, out nextMask);
                    bat.MaskIndex = nextMask;
                    if (!bat.LoggedFirstShot)
                    {
                        bat.LoggedFirstShot = true;
                        Debug.Log(kTag + " first shot " +
                            bot.Record.Gname + " battery " +
                            bat.Record.Index + " " + rec.Weapon +
                            " proj=" + __instance.m_type + " clip=" +
                            (rec.Clip ?? "stock") +
                            (rec.Clips != null
                                ? " clips=" + string.Join(",",
                                    rec.Clips)
                                : "") + " damage=" +
                            rec.Damage + " speed=" +
                            D3Difficulty.DrivenSpeed(
                                rec.SpeedMps, difficulty) +
                            " (recipe " + rec.SpeedMps +
                            " difficulty " + difficulty +
                            ") homing=" +
                            HomingForRecipe(rec.HasHoming,
                                rec.Homing, difficulty) +
                            " visual=" +
                            (effKind != null
                                ? effKind +
                                  (effKind == "bolt"
                                      ? " len=" +
                                        rec.VisualLengthM
                                      : " d=" +
                                        (effKind == "plasma"
                                            && bat.Record
                                                .VisualDiameterM
                                                <= 0f
                                            ? 0.271f
                                            : bat.Record
                                                .VisualDiameterM)) +
                                  "m"
                                : "none"));
                    }
                    // Pending clears in MaybeFire postfix; extra
                    // shots in the same call are counted above.
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Projectile.Fire postfix failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }

        // ---- Matcen spawn identity ----

        [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
        public static class SpawnRobotFromMatcenPatch
        {
            public static void Postfix(Vector3 spawn_position,
                RobotMatcen matcen)
            {
                try
                {
                    if (!IsD3Level() || matcen == null)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null)
                        return;
                    // Which D3 prods can this matcen spawn? The
                    // sidecar matcens[] record nearest the matcen
                    // names them; only an unambiguous consumer-active
                    // prod (both slots the same gname, or one slot
                    // consumer-active and the spawn type matching
                    // only it) latches.
                    Vector3 mpos = matcen.transform != null
                        ? matcen.transform.position : spawn_position;
                    D3Sidecar.MatcenRecord best = null;
                    float bestDist = float.MaxValue;
                    foreach (D3Sidecar.MatcenRecord rec in data.Matcens)
                    {
                        float d = Vector3.Distance(mpos, rec.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = rec;
                        }
                    }
                    if (best == null || bestDist > 6f)
                        return;
                    // Find the spawned robot FIRST: nearest
                    // unlatched robot to the spawn position.
                    // Its enemy type disambiguates a mixed
                    // two-prod matcen (Dec 14 overnight; the
                    // old Prod1==Prod2 gate skipped all 7 of
                    // L2's mixed matcens).
                    Robot[] robots =
                        UnityEngine.Object.FindObjectsOfType<Robot>();
                    Robot spawned = null;
                    float sd = float.MaxValue;
                    foreach (Robot robot in robots)
                    {
                        if (robot == null || robot.m_is_guide_bot ||
                            s_bots.ContainsKey(robot.GetInstanceID()))
                            continue;
                        float d = Vector3.Distance(
                            robot.transform.position, spawn_position);
                        if (d < sd)
                        {
                            sd = d;
                            spawned = robot;
                        }
                    }
                    if (spawned == null || sd > 6f)
                        return;
                    // Enemy types of the two prods, from the
                    // bot_weapons records (armed prods) or the
                    // robots records (unarmed prods such as
                    // Tubbs, which have no bot_weapons record).
                    string type1 = null, type2 = null;
                    foreach (D3Sidecar.BotWeaponsRecord rec in
                             data.BotWeapons)
                    {
                        if (rec.Gname == best.Prod1)
                            type1 = rec.EnemyType;
                        if (rec.Gname == best.Prod2)
                            type2 = rec.EnemyType;
                    }
                    foreach (D3Sidecar.RobotRecord rec in data.Robots)
                    {
                        if (type1 == null && rec.Gname == best.Prod1)
                            type1 = rec.EnemyType;
                        if (type2 == null && rec.Gname == best.Prod2)
                            type2 = rec.EnemyType;
                    }
                    // Dec 22 2026: >2-slot rotation prod
                    // wins; identity follows the spawn.
                    string prod = MatcenProduction
                        .RotationProdFor(matcen) ??
                        ChooseMatcenProd(best.Prod1,
                        best.Prod2, type1, type2,
                        spawned.robot_type.ToString());
                    if (prod == null)
                    {
                        Debug.Log(kTag + " matcen spawn not driven: " +
                            "ambiguous prods " + best.Prod1 + "/" +
                            best.Prod2 + " spawned type=" +
                            spawned.robot_type);
                        return;
                    }
                    D3Sidecar.BotWeaponsRecord record = null;
                    foreach (D3Sidecar.BotWeaponsRecord rec in
                             data.BotWeapons)
                    {
                        if (rec.Gname == prod && rec.MatcenProd &&
                            rec.ConsumerActive)
                            record = rec;
                    }
                    if (record == null)
                    {
                        Debug.Log(kTag + " matcen spawn not driven: " +
                            prod + " has no consumer-active " +
                            "bot_weapons record (unarmed in D3)");
                        return;
                    }
                    if (!RobotEligible(spawned, record))
                        return;
                    BotState state = MakeState(record, Time.time);
                    if (state == null)
                        return;
                    s_bots[spawned.GetInstanceID()] = state;
                    Debug.Log(kTag + " latched matcen spawn " + prod +
                        " type=" + spawned.robot_type);
                    RobotBodyGraft.OnLatched(spawned, prod);
                    BotKeyframeDriver.OnLatched(spawned, prod);
                    ThiefSteal.OnLatched(spawned, prod);
                    BotMelee.OnLatched(spawned, prod);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " SpawnRobotFromMatcen postfix " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        // ---- Lifecycle ----

        private static void OnLevelLoad(bool authoritative, string source)
        {
            bool isD3 = IsD3Level();
            int decision = LifecycleDecision(s_lifecycleKnown,
                s_lifecycleD3Applied, isD3, authoritative);
            if (decision == 0)
            {
                // Same-state reload/respawn: re-scan for container
                // bots released since, keep existing clocks.
                if (isD3)
                {
                    // Retry in case the first load missed the
                    // bundle window; no-op once cached.
                    LoadBoltAssets();
                    LatchLevelRobots();
                }
                return;
            }
            if (decision > 0)
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                string tag = data != null ? data.LevelTag : null;
                // EVERY authoritative/transition D3 load is a
                // new level instance -- including a same-level
                // restart, reload or quickload, where the tag
                // is unchanged. Clear the latch state
                // unconditionally (asset caches survive; see
                // ClearLatchState) or s_claimed stays full and
                // no placed bot re-latches (Dec 14 overnight).
                ClearLatchState("D3 level load " + tag +
                    " via " + source +
                    (tag == s_latchedLevelTag
                        ? " (same-level reload)" : ""));
                s_latchedLevelTag = tag;
                LoadClips();
                // Same bundle-still-loaded window as the clips:
                // PostLoadCleanup's body unloads the poc bundle
                // afterwards (loaded assets survive, the bundle
                // lookup does not).
                LoadBoltAssets();
                LatchLevelRobots();
                s_lifecycleKnown = true;
                s_lifecycleD3Applied = true;
            }
            else
            {
                ClearAll("non-D3 level load via " + source);
                s_lifecycleKnown = true;
                s_lifecycleD3Applied = false;
            }
        }

        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        public static class PostLoadCleanupPatch
        {
            public static void Prefix()
            {
                try
                {
                    // Bundle still loaded here: clips load now.
                    OnLevelLoad(true, "PostLoadCleanup");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup prefix failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        public static class StartLevelPatch
        {
            public static void Postfix()
            {
                try
                {
                    OnLevelLoad(false, "StartLevel");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartLevel postfix failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }
    }

    // Napalm blob frame cycler + billboard (Dec 15 2026).
    public class NapalmBlobAnimator : MonoBehaviour
    {
        private Material[] m_frames;
        private float m_frametime = 0.07f;
        private float m_started;
        private MeshRenderer m_mr;

        internal void Begin(Material[] frames, float frametime)
        {
            m_frames = frames;
            m_frametime = frametime;
            m_started = Time.time;
            m_mr = GetComponent<MeshRenderer>();
        }

        private void LateUpdate()
        {
            if (m_frames == null || m_frames.Length == 0)
                return;
            Camera cam = Camera.main;
            if (cam != null)
                transform.rotation = cam.transform.rotation;
            if (m_mr != null && m_frametime > 0f)
            {
                int idx = (int)((Time.time - m_started)
                    / m_frametime) % m_frames.Length;
                Material[] cur = m_mr.sharedMaterials;
                if (cur.Length != 1 || cur[0] != m_frames[idx])
                    m_mr.sharedMaterials =
                        new Material[] { m_frames[idx] };
            }
        }
    }
}
