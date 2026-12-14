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
// so per-shot overrides are pool-safe), and zeroes homing for the
// dumbfire concussion. Damage is the D3 player_damage; stock
// difficulty scaling still applies hit-side (PlayerShip x
// dl_player_damage -- the override never removed it, Wave 1C
// control finding; D3 Diff_player_damage is unused in D3
// source and deliberately not applied, see D3Difficulty.cs).
// Speed is D3 velocity x converter SCALE x D3
// Diff_ai_weapon_speed[difficulty] (Wave 1C; Hotshot 1.0 =
// the flight-proven baseline), homing likewise x
// Diff_homing_strength when the recipe carries homing.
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

        // ---- Pure visual logic (offline-verifier driven) ----

        // Ring texture profile, measured off MicrowaveRing.ogf
        // (64x64, converter decode_ogf, Dec 14 round 2 re-measure):
        // alpha 255 everywhere inside the disc; RGB black for
        // r<0.40 of the half-extent, mean blue rising 10/255 at
        // r0.45-0.50, 49 at 0.55-0.60, 134 at 0.65-0.70, 173 at
        // 0.70-0.75, rim mean ~(77,58,165) at r0.85-0.95 with
        // jagged 255 peaks, corners black. D3 draws it saturate
        // (additive, alpha value 0.8): contribution is RGB x alpha,
        // so the black centre adds nothing. This profile therefore
        // returns a brightness-shaped colour that is BLACK in the
        // centre and an alpha that follows the same brightness --
        // never bright RGB at low alpha (the round-1 wash disc).
        // rNorm is radius / quad half-extent, angleRad direction
        // around the ring. Returns alpha 0..1 before recipe alpha.
        internal static float RingProfile(float rNorm, float angleRad,
            out float cr, out float cg, out float cb)
        {
            // Deterministic angular jaggedness (the D3 rim is
            // torn, not a smooth torus): two incommensurate
            // harmonics shift the rim radius and brightness.
            float jag = 0.045f * (float)Math.Sin(angleRad * 7f + 1.7f)
                      + 0.03f * (float)Math.Sin(angleRad * 13f + 0.4f)
                      + 0.018f * (float)Math.Sin(angleRad * 23f + 4.1f);
            float r = rNorm - jag;
            // Brightness ramp fitted to the measured radial means:
            // 0 inside r0.42, ~0.15 at 0.58, ~0.55 at 0.72,
            // 1.0 at the r0.90 rim, falling to 0 at the quad edge.
            float b;
            if (r < 0.42f)
                b = 0f;
            else if (r < 0.90f)
            {
                float s = (r - 0.42f) / 0.48f;
                b = s * s * (0.35f + 0.65f * s);
            }
            else if (r < 1.02f)
            {
                float s = (r - 0.90f) / 0.12f;
                b = 1f - s * s;
            }
            else
                b = 0f;
            float bright = 0.80f
                + 0.20f * (float)Math.Sin(angleRad * 11f + 2.3f);
            b *= bright;
            if (b > 1f) b = 1f;
            if (b < 0f) b = 0f;
            // Deep blue inner rim -> violet-pale peak, scaled BY
            // brightness so the centre is truly black: ogf mean
            // (13,27,134) at r0.65-0.70, (77,58,165) at the rim,
            // brightest pixels (198,173,255)-class pale violet.
            float mix = b * b;
            cr = (0.03f + 0.62f * mix) * b;
            cg = (0.08f + 0.42f * mix) * b;
            cb = (0.75f + 0.25f * mix) * b;
            // Alpha follows brightness (additive contribution is
            // RGB x alpha; both small inside = transparent centre).
            float alpha = b * 1.35f;
            if (alpha > 1f) alpha = 1f;
            return alpha;
        }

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

        // ---- Structured bolt texture profiles (round 2) ----
        // Pure pixel functions, offline-verifier driven, modelled
        // on the measured poc/ogf profiles (see header): white-hot
        // core, tint sheath, shaped alpha. Tint is baked into the
        // generated texture; materials stay neutral like the
        // player laser control, so the core survives any tint.
        private static float Clamp01(float x)
        {
            return x < 0f ? 0f : (x > 1f ? 1f : x);
        }

        // Star fins (submesh 0, RedBlueLaser): fin UV u spans
        // 0.5..1.0 across the fin with the core stripe at u=0.75
        // (measured near-white (247,235,247) at u0.75 mid-length,
        // dark blue (8,36,66) at the u0.5 edge), v along the bolt
        // (v=1 tail, v=0 head; core white strongest v0.24-0.51,
        // dark at both ends, alpha shaped to the fin edges/ends).
        // Left half mirrors (core stripe u=0.25) so a flipped UV
        // still lands on a core.
        internal static void BoltStarPixel(float u, float v,
            float tr, float tg, float tb,
            out float cr, out float cg, out float cb, out float ca)
        {
            float coreU = u < 0.5f ? 0.25f : 0.75f;
            float du = Math.Abs(u - coreU) / 0.25f; // 0 core, 1 edge
            float dv = (v - 0.38f) / 0.55f;
            float env = 1.15f - dv * dv;
            if (env < 0.18f) env = 0.18f;
            if (env > 1f) env = 1f;
            float core = (float)Math.Exp(-(du / 0.30f) * (du / 0.30f))
                * env;
            float sheath = (float)Math.Exp(-(du / 0.85f) * (du / 0.85f))
                * (0.35f + 0.65f * env);
            float white = core * core * (0.35f + 0.65f * core);
            cr = Clamp01(tr * sheath + white);
            cg = Clamp01(tg * sheath + white);
            cb = Clamp01(tb * sheath + white);
            ca = Clamp01(1.10f - du * 0.55f)
                * Clamp01(0.35f + env);
        }

        // Head blob (submesh 2, BlueLaserBlob): radial quad, full
        // UV. Measured: white centre (255,251,255), blue sheath
        // (16,89,255) at r~0.75, alpha 255 inside r~0.88 and 0 at
        // the corners/edge r=1.
        internal static void BoltBlobPixel(float u, float v,
            float tr, float tg, float tb,
            out float cr, out float cg, out float cb, out float ca)
        {
            float dx = u * 2f - 1f;
            float dy = v * 2f - 1f;
            float r = (float)Math.Sqrt(dx * dx + dy * dy);
            float core = (float)Math.Exp(-(r / 0.42f) * (r / 0.42f));
            float sheath = (float)Math.Exp(-(r / 0.80f) * (r / 0.80f));
            float white = core * core * (0.35f + 0.65f * core);
            cr = Clamp01(tr * sheath * 0.95f + white);
            cg = Clamp01(tg * sheath * 0.95f + white);
            cb = Clamp01(tb * sheath * 0.95f + white);
            ca = Clamp01((1.0f - r) / 0.10f);
        }

        // Body (submesh 1, bluelaserbody): opaque mottled map,
        // measured mean (10,47,141) with no white core -- structure
        // is luminance mottle. Tileable value noise (body v wraps
        // -0.576..1.576, so the texture must repeat seamlessly):
        // dark tint -> bright tint, near-white flecks at the peaks
        // so the body is not one flat colour under the star/blob.
        private static float BoltHash(int x, int y)
        {
            int h = x * 374761393 + y * 668265263;
            h = (h ^ (h >> 13)) * 1274126177;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
        }

        private static float BoltNoise(float u, float v, int period)
        {
            float x = u * period;
            float y = v * period;
            int xi = (int)Math.Floor(x);
            int yi = (int)Math.Floor(y);
            float xf = x - xi;
            float yf = y - yi;
            float sx = xf * xf * (3f - 2f * xf);
            float sy = yf * yf * (3f - 2f * yf);
            int x0 = ((xi % period) + period) % period;
            int x1 = (x0 + 1) % period;
            int y0 = ((yi % period) + period) % period;
            int y1 = (y0 + 1) % period;
            float a = BoltHash(x0, y0);
            float b = BoltHash(x1, y0);
            float c = BoltHash(x0, y1);
            float d = BoltHash(x1, y1);
            return a + (b - a) * sx + (c - a) * sy
                + (a - b - c + d) * sx * sy;
        }

        internal static void BoltBodyPixel(float u, float v,
            float tr, float tg, float tb,
            out float cr, out float cg, out float cb, out float ca)
        {
            float n = 0.65f * BoltNoise(u, v, 6)
                + 0.35f * BoltNoise(u, v, 13);
            float level = 0.22f + 0.82f * n;
            float fleck = n > 0.82f ? (n - 0.82f) * 1.6f : 0f;
            cr = Clamp01(tr * level + fleck);
            cg = Clamp01(tg * level + fleck);
            cb = Clamp01(tb * level + fleck);
            ca = 1f;
        }

        // ---- Runtime state ----

        private class BatteryState
        {
            public D3Sidecar.BotWeaponBatteryRecord Record;
            public ProjPrefab Proj;
            public float NextReady;
            public int MaskIndex;
            public bool LoggedFirstShot;
        }

        private class BotState
        {
            public D3Sidecar.BotWeaponsRecord Record;
            public List<BatteryState> Batteries =
                new List<BatteryState>();
        }

        // Latched bots by robot instance ID; claimed sidecar
        // instances ("gname#index") so two same-type bots never
        // claim one record instance.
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
            List<KeyValuePair<MeshRenderer, bool>>> s_hiddenRenderers =
            new Dictionary<int,
                List<KeyValuePair<MeshRenderer, bool>>>();
        private static Mesh s_quadMesh;
        // D3 bolt mesh/materials from the poc bundle (bolt
        // visual, Dec 14, 2026), loaded lazily like the clips.
        private static Mesh s_boltMesh;
        private static Material[] s_boltMats;
        private static bool s_boltLogged;
        private static bool s_boltMissingLogged;
        private static readonly Dictionary<string, Material>
            s_visualMats = new Dictionary<string, Material>();
        // Generated structured bolt textures per (kind, tint).
        private static readonly Dictionary<string, Texture2D>
            s_boltTexCache = new Dictionary<string, Texture2D>();
        private static bool s_visualLogged;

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

        private static void ClearAll(string why)
        {
            if (s_bots.Count > 0 || s_lifecycleD3Applied)
                Debug.Log(kTag + " clearing bot weapons state (" + why +
                    "), latched bots=" + s_bots.Count);
            s_bots.Clear();
            s_claimed.Clear();
            s_rejected.Clear();
            s_pendingRobotId = -1;
            s_pendingBattery = null;
            s_pendingBot = null;
            s_cueCapture = null;
            s_clips.Clear();
            s_clipsLoaded = false;
            s_boltMesh = null;
            s_boltMats = null;
            s_boltLogged = false;
            s_boltMissingLogged = false;
            s_tintCache.Clear();
            s_boltTexCache.Clear();
            s_visualMats.Clear();
            s_visualLogged = false;
            s_origMats.Clear();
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
                    Debug.Log(kTag + " unknown proj '" + bat.Proj +
                        "' for " + record.Gname + " " + bat.Weapon +
                        " -- record not driven");
                    return null;
                }
                int mask;
                float ready = InitialReady(bat.Waits, bat.RandomOrder,
                    now, UnityEngine.Random.value, out mask);
                state.Batteries.Add(new BatteryState
                {
                    Record = bat,
                    Proj = proj,
                    NextReady = ready,
                    MaskIndex = mask,
                });
            }
            return state;
        }

        private static bool RobotEligible(Robot robot,
            D3Sidecar.BotWeaponsRecord record)
        {
            bool typeMatches = record.EnemyType == null ||
                robot.robot_type.ToString() == record.EnemyType;
            return GateDecision(true, record.ConsumerActive, typeMatches,
                robot.m_variant, robot.m_super, robot.m_alien,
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
                if (!record.ConsumerActive)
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
            s_bots[id] = state;
            Debug.Log(kTag + " latched " + bestRecord.Gname + " (" +
                bestRecord.Instances[bestIndex].Source + ") type=" +
                robot.robot_type + " dist=" +
                bestDist.ToString("0.00") + " batteries=" +
                state.Batteries.Count);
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
                        if (!record.ConsumerActive)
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
        // poc clip + converter recipe.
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
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClip " + name +
                    " failed (fail open): " + ex.Message);
            }
            return false;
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
                        if (!record.ConsumerActive)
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
                if (!s_pendingBattery.Record.HasTint &&
                    string.IsNullOrEmpty(ClipForStep(
                        s_pendingBattery.Record.Clip,
                        s_pendingBattery.Record.Clips,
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
        private static void SwapCue(Projectile proj, string clipName)
        {
            try
            {
                s_cueCapture = null;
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
                    }
                }
                if (capture.Count > 0)
                    s_cueCapture = capture;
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

        // Bolt material clone, round 2 (Dec 14 2026): neutral
        // materials + generated structured textures, mirroring
        // the player laser control field-exact (poc 2bead0a2):
        // additive star/blob _TintColor 0.5 grey (Particles/
        // Additive multiplies 2.0 x _TintColor x tex, so 0.5 =
        // faithful 1.0x), body Standard _Color white,
        // _EmissionColor white HDR 1.4, _MainTex == _EmissionMap.
        // The tint lives in the texture (white core + tint
        // sheath), never as a material multiplier -- round 1
        // multiplied a pure tint into the poc textures and
        // collapsed core+sheath to one flat colour, and emitted
        // the body as flat tint with no map. subIndex selects the
        // profile: 0 star fins, 1 body, 2 head blob.
        internal const float kBoltEmissionGain = 1.4f;

        private static Texture2D BoltTexture(int subIndex,
            Color tint)
        {
            string kind = subIndex == 1 ? "body"
                : (subIndex == 2 ? "blob" : "star");
            string key = kind + ":" +
                tint.r.ToString("0.00") + "," +
                tint.g.ToString("0.00") + "," +
                tint.b.ToString("0.00");
            Texture2D tex;
            if (s_boltTexCache.TryGetValue(key, out tex)
                && tex != null)
                return tex;
            const int size = 64;
            tex = new Texture2D(size, size,
                TextureFormat.RGBA32, true);
            tex.name = "D3BotBoltTex_" + kind;
            // Body v wraps past 1 (mesh UV -0.576..1.576): repeat.
            // Star/blob UVs stay inside 0..1: clamp the shaped edge.
            tex.wrapMode = subIndex == 1
                ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float v = (y + 0.5f) / size;
                    float cr, cg, cb, ca;
                    if (subIndex == 1)
                        BoltBodyPixel(u, v, tint.r, tint.g, tint.b,
                            out cr, out cg, out cb, out ca);
                    else if (subIndex == 2)
                        BoltBlobPixel(u, v, tint.r, tint.g, tint.b,
                            out cr, out cg, out cb, out ca);
                    else
                        BoltStarPixel(u, v, tint.r, tint.g, tint.b,
                            out cr, out cg, out cb, out ca);
                    pixels[y * size + x] = new Color(cr, cg, cb, ca);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(true);
            s_boltTexCache[key] = tex;
            return tex;
        }

        private static Material BoltTintClone(Material src,
            Color tint, int subIndex)
        {
            if (src == null) return null;
            bool additive = src.shader != null &&
                src.shader.name.IndexOf("Additive",
                    System.StringComparison.OrdinalIgnoreCase)
                    >= 0;
            string key = "bolt2:" + src.GetInstanceID() + ":" +
                subIndex + ":" +
                tint.r.ToString("0.00") + "," +
                tint.g.ToString("0.00") + "," +
                tint.b.ToString("0.00");
            Material clone;
            if (s_tintCache.TryGetValue(key, out clone) &&
                clone != null)
                return clone;
            clone = new Material(src);
            Texture2D tex = BoltTexture(subIndex, tint);
            if (additive)
            {
                // Structured texture carries colour; neutral 0.5
                // grey tint = player control (1.0x faithful).
                clone.mainTexture = tex;
                if (clone.HasProperty("_MainTex"))
                    clone.SetTexture("_MainTex", tex);
                if (clone.HasProperty("_TintColor"))
                    clone.SetColor("_TintColor",
                        new Color(0.5f, 0.5f, 0.5f, 1f));
                if (clone.HasProperty("_Color"))
                    clone.SetColor("_Color",
                        new Color(0.5f, 0.5f, 0.5f, 1f));
            }
            else
            {
                // Mottled body map as albedo AND emission, white
                // HDR emission -- player control values exactly.
                if (clone.HasProperty("_MainTex"))
                    clone.SetTexture("_MainTex", tex);
                if (clone.HasProperty("_EmissionMap"))
                    clone.SetTexture("_EmissionMap", tex);
                clone.EnableKeyword("_EMISSION");
                if (clone.HasProperty("_Color"))
                    clone.SetColor("_Color", Color.white);
                if (clone.HasProperty("_EmissionColor"))
                    clone.SetColor("_EmissionColor",
                        new Color(kBoltEmissionGain,
                            kBoltEmissionGain,
                            kBoltEmissionGain, 1f));
                if (clone.HasProperty("_TintColor"))
                    clone.SetColor("_TintColor",
                        new Color(0.5f, 0.5f, 0.5f, 1f));
            }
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
            // Procedural ring texture from the measured ogf
            // profile (RingProfile). 128 px, no mips needed at
            // 0.80 m; bilinear like D3 TT_LINEAR.
            const int size = 128;
            var tex = new Texture2D(size, size,
                TextureFormat.RGBA32, false);
            tex.name = "D3BotWeaponRingTex";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) / size * 2f - 1f;
                    float dy = (y + 0.5f) / size * 2f - 1f;
                    float r = (float)Math.Sqrt(dx * dx + dy * dy);
                    float ang = (float)Math.Atan2(dy, dx);
                    float cr, cg, cb;
                    float a = RingProfile(r, ang,
                        out cr, out cg, out cb);
                    // Tint the ramp toward the recipe colour
                    // (D3 light RGB) without losing the violet
                    // peak: blue channel follows the recipe.
                    pixels[y * size + x] = new Color(
                        cr, cg,
                        cb * (0.35f + 0.65f * record.VisualColor.b),
                        a * record.VisualAlpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            // Round 2: D3 WF_SATURATE is additive (GL_SRC_ALPHA,
            // GL_ONE) -- exactly Particles/Additive's blend. Clone
            // the poc bolt additive material (shader proven in
            // this build; Shader.Find cannot see bundle shaders)
            // so the black-centre texture adds nothing in the
            // middle. _TintColor 0.5 grey = 1.0x faithful, alpha
            // factor 1 (texture alpha already carries recipe 0.8).
            // Fallback Sprites/Default alpha-blend still reads
            // transparent-centre because the texture centre is
            // black with alpha 0 (round-1 bright-RGB ramp is gone).
            if (LoadBoltAssets() && s_boltMats != null
                && s_boltMats.Length > 0 && s_boltMats[0] != null
                && s_boltMats[0].shader != null
                && s_boltMats[0].shader.name.IndexOf("Additive",
                    System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                mat = new Material(s_boltMats[0]);
                if (mat.HasProperty("_TintColor"))
                    mat.SetColor("_TintColor",
                        new Color(0.5f, 0.5f, 0.5f, 0.5f));
            }
            Shader shader = mat == null
                ? Shader.Find("Sprites/Default") : null;
            if (mat == null && shader != null)
            {
                mat = new Material(shader);
            }
            else if (mat == null)
            {
                // Fallback: clone a stock projectile material so
                // we inherit a shader the game actually ships.
                MeshRenderer mr = proj.GetComponentInChildren<
                    MeshRenderer>(true);
                if (mr == null || mr.sharedMaterial == null)
                    return null;
                mat = new Material(mr.sharedMaterial);
                if (mat.HasProperty("_CoreColor"))
                    mat.SetColor("_CoreColor", Color.white);
            }
            mat.name = "D3BotWeaponVisualMat";
            mat.mainTexture = tex;
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", Color.white);
            mat.renderQueue = 3000;
            s_visualMats[key] = mat;
            if (!s_visualLogged)
            {
                s_visualLogged = true;
                Debug.Log(kTag + " visual material shader=" +
                    mat.shader.name + " kind=" + record.VisualKind +
                    " saturate=additive centre=black");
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
        // (RemoveVisual restores them).
        private static void HideStockMesh(
            Projectile proj, GameObject visual,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            int instId = proj.GetInstanceID();
            if (!record.VisualHideStockMesh ||
                s_hiddenRenderers.ContainsKey(instId))
                return;
            var hidden = new List<
                KeyValuePair<MeshRenderer, bool>>();
            foreach (MeshRenderer mr in
                     proj.GetComponentsInChildren<
                         MeshRenderer>(true))
            {
                if (mr == null ||
                    mr.gameObject == visual)
                    continue;
                hidden.Add(new KeyValuePair<
                    MeshRenderer, bool>(mr, mr.enabled));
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
            if (s_boltMesh != null && s_boltMats != null)
                return true;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (s_boltMesh == null)
                        s_boltMesh = bundle.LoadAsset<Mesh>(
                            "mesh_laser_blue");
                    if (s_boltMats == null)
                    {
                        Material m0 = bundle.LoadAsset<Material>(
                            "mat_laser_blue_0");
                        Material m1 = bundle.LoadAsset<Material>(
                            "mat_laser_blue_1");
                        Material m2 = bundle.LoadAsset<Material>(
                            "mat_laser_blue_2");
                        if (m0 != null && m1 != null && m2 != null)
                            s_boltMats = new Material[]
                                { m0, m1, m2 };
                    }
                    if (s_boltMesh != null && s_boltMats != null)
                        break;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadBoltAssets failed " +
                    "(fail open): " + ex.Message);
            }
            if ((s_boltMesh == null || s_boltMats == null) &&
                !s_boltMissingLogged)
            {
                s_boltMissingLogged = true;
                Debug.Log(kTag + " bolt assets missing " +
                    "(mesh=" + (s_boltMesh != null) + " mats=" +
                    (s_boltMats != null) +
                    "); driven lasers keep tinted stock core");
            }
            if (s_boltMesh != null && s_boltMats != null)
                Debug.Log(kTag + " bolt assets loaded mesh=" +
                    s_boltMesh.name + " mats=" +
                    s_boltMats.Length);
            return s_boltMesh != null && s_boltMats != null;
        }

        // Solid D3 bolt form for a driven laser shot (see
        // header): poc bolt mesh (1.871 m x 0.144 m, opaque
        // Standard body + additive star/blob) via BoltTintClone
        // round 2: neutral materials + generated structured
        // textures (white core, tint sheath, shaped alpha,
        // mottled body), mirroring the player laser control.
        // Identity local rotation: the mesh is Z-long and the
        // projectile transform's forward is its travel axis
        // (stock _mesh length also lies along Z). Scale is
        // recipe length over the mesh's authored length,
        // compensated for parent lossy scale like the ring.
        private const float kBoltMeshLengthM = 1.871f;

        private static void ApplyBoltVisual(Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            if (!LoadBoltAssets())
                return;
            GameObject visual = EnsureVisualChild(proj);
            visual.GetComponent<MeshFilter>().sharedMesh =
                s_boltMesh;
            Color tint = record.HasTint
                ? record.Tint : record.VisualColor;
            Material[] mats = new Material[s_boltMats.Length];
            for (int i = 0; i < mats.Length; i++)
                mats[i] = BoltTintClone(s_boltMats[i], tint, i);
            visual.GetComponent<MeshRenderer>().sharedMaterials =
                mats;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            float f = record.VisualLengthM > 0f
                ? record.VisualLengthM / kBoltMeshLengthM : 1f;
            Vector3 lossy = proj.transform.lossyScale;
            visual.transform.localScale = new Vector3(
                f / Mathf.Max(0.0001f, Mathf.Abs(lossy.x)),
                f / Mathf.Max(0.0001f, Mathf.Abs(lossy.y)),
                f / Mathf.Max(0.0001f, Mathf.Abs(lossy.z)));
            HideStockMesh(proj, visual, record);
            if (!s_boltLogged)
            {
                s_boltLogged = true;
                Debug.Log(kTag + " bolt visual: mesh=" +
                    s_boltMesh.name + " mats=" + mats.Length +
                    " length=" + record.VisualLengthM +
                    "m tint=" + tint +
                    " emissionGain=" + kBoltEmissionGain +
                    " structuredTex=core+sheath" +
                    " additiveTint=neutral");
            }
        }

        private static void ApplyVisual(Projectile proj,
            D3Sidecar.BotWeaponBatteryRecord record)
        {
            try
            {
                if (record.VisualKind == "bolt")
                {
                    ApplyBoltVisual(proj, record);
                    return;
                }
                Material mat = VisualMaterial(record, proj);
                if (mat == null)
                    return;
                GameObject visual = EnsureVisualChild(proj);
                visual.GetComponent<MeshFilter>().sharedMesh =
                    QuadMesh();
                visual.GetComponent<MeshRenderer>().sharedMaterial =
                    mat;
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
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyVisual failed (fail open): " +
                    ex.Message);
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
                List<KeyValuePair<MeshRenderer, bool>> hidden;
                if (s_hiddenRenderers.TryGetValue(instId, out hidden))
                {
                    foreach (KeyValuePair<MeshRenderer, bool> kv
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

                    __instance.m_fire_projectile = due.Proj;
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
                    SwapCue(__instance, ClipForStep(
                        s_pendingBattery.Record.Clip,
                        s_pendingBattery.Record.Clips,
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
                        RemoveVisual(__instance);
                        return;
                    }
                    RestoreCue();
                    BatteryState bat = s_pendingBattery;
                    BotState bot = s_pendingBot;
                    if (s_pendingExtraShots > 0)
                    {
                        // Stock fired more than the one configured
                        // shot inside this MaybeFire; clock already
                        // advanced on the first. Counted for the
                        // log. Visual still applies: it is the
                        // same battery's shot.
                        Debug.Log(kTag + " extra stock shot inside " +
                            "battery MaybeFire (" + bot.Record.Gname +
                            " " + bat.Record.Weapon + ")");
                        SuppressTrails(__instance);
                        if (bat.Record.HasVisual)
                            ApplyVisual(__instance, bat.Record);
                        else
                            RemoveVisual(__instance);
                        return;
                    }
                    s_pendingExtraShots++;

                    SuppressTrails(__instance);
                    if (bat.Record.HasTint)
                        ApplyTint(__instance, bat.Record.Tint);
                    else
                        // Untinted driven shot (concussion):
                        // hand the pool slot back stock-clean
                        // before LaserLookSound captures its
                        // originals at lower priority, so a slot
                        // previously tinted purple/plasma never
                        // becomes the Gyro "original".
                        RestoreOrigMats(__instance);
                    if (bat.Record.HasVisual)
                        ApplyVisual(__instance, bat.Record);
                    else
                        RemoveVisual(__instance);
                    // Per-shot recipe overrides. Projectile.Fire
                    // recomputes damage/speed/lifetime/homing from
                    // the prefab every shot (IL-verified), so these
                    // writes cannot leak into pooled stock shots.
                    SetPrivateFloat(__instance, "m_damage",
                        bat.Record.Damage);
                    if (bat.Record.LifeS > 0f)
                        SetPrivateFloat(__instance, "m_lifetime",
                            bat.Record.LifeS);
                    int difficulty =
                        D3Difficulty.CurrentDifficulty();
                    if (bat.Record.HasHoming)
                    {
                        float homing = D3Difficulty.DrivenHoming(
                            bat.Record.Homing, difficulty);
                        __instance.m_homing_strength = homing;
                        SetPrivateFloat(__instance,
                            "m_homing_cur_strength", homing);
                    }
                    if (bat.Record.SpeedMps > 0f &&
                        __instance.c_rigidbody != null)
                    {
                        Vector3 vel = __instance.c_rigidbody.velocity;
                        if (vel.sqrMagnitude > 0.0001f)
                            __instance.c_rigidbody.velocity =
                                vel.normalized *
                                D3Difficulty.DrivenSpeed(
                                    bat.Record.SpeedMps, difficulty);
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
                            bat.Record.Index + " " + bat.Record.Weapon +
                            " proj=" + __instance.m_type + " clip=" +
                            (bat.Record.Clip ?? "stock") +
                            (bat.Record.Clips != null
                                ? " clips=" + string.Join(",",
                                    bat.Record.Clips)
                                : "") + " damage=" +
                            bat.Record.Damage + " speed=" +
                            D3Difficulty.DrivenSpeed(
                                bat.Record.SpeedMps, difficulty) +
                            " (recipe " + bat.Record.SpeedMps +
                            " difficulty " + difficulty +
                            ") visual=" +
                            (bat.Record.HasVisual
                                ? bat.Record.VisualKind +
                                  (bat.Record.VisualKind == "bolt"
                                      ? " len=" +
                                        bat.Record.VisualLengthM
                                      : " d=" +
                                        bat.Record.VisualDiameterM) +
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
                    string prod = null;
                    if (best.Prod1 != null && best.Prod1 == best.Prod2)
                        prod = best.Prod1;
                    if (prod == null)
                        return; // ambiguous two-prod matcen: stock
                    D3Sidecar.BotWeaponsRecord record = null;
                    foreach (D3Sidecar.BotWeaponsRecord rec in
                             data.BotWeapons)
                    {
                        if (rec.Gname == prod && rec.MatcenProd &&
                            rec.ConsumerActive)
                            record = rec;
                    }
                    if (record == null)
                        return;
                    // Find the spawned robot: nearest unlatched
                    // robot to the spawn position.
                    Robot[] robots =
                        UnityEngine.Object.FindObjectsOfType<Robot>();
                    Robot spawned = null;
                    float sd = float.MaxValue;
                    foreach (Robot robot in robots)
                    {
                        if (robot == null ||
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
                    if (!RobotEligible(spawned, record))
                        return;
                    BotState state = MakeState(record, Time.time);
                    if (state == null)
                        return;
                    s_bots[spawned.GetInstanceID()] = state;
                    Debug.Log(kTag + " latched matcen spawn " + prod +
                        " type=" + spawned.robot_type);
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
                if (tag != s_latchedLevelTag)
                    ClearAll("new D3 level " + tag);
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
}
