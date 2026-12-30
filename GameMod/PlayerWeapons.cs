using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 player guns identity core (Wave 3 slice 0 + Vauss
    // slice 1, Dec 14 2026). Census:
    // wave3-player-guns-census-2026-12-14.md sections 5/8.
    //
    // The sidecar player_weapons[] table (extra.hog SHIP page,
    // Pyro-GL) carries 10 D3 primaries; Laser+Super Laser merge
    // on IMPULSE tiers (flight-proven LaserLookSound), leaving
    // 9 identities for 8 Overload slots. Carrier map:
    // Vauss DRILLER, Plasma CYCLONE, Microwave REFLEX, Fusion
    // THUNDERBOLT, MassDriver LANCER, Napalm FLAK, EMD+Omega
    // CRUSHER shared -- the identity layer below distinguishes
    // the shared pair; cycling walks D3 identities, not
    // carriers, so re-selecting CRUSHER toggles EMD<->Omega.
    //
    // This build owns: pickup grant (D3 already-owned
    // semantics), per-gun ammo pools (Vauss/MassDriver/Napalm),
    // quad flag, HUD name, identity cycling, carrier level
    // pinning (LEVEL_0, IMPULSE tier untouched -- stock
    // LEVEL_2A/2B primary patterns never fight D3 identity in
    // a D3 level), save/death/restart re-derivation from item
    // presence (afterburner precedent), a dev grant console
    // command (d3gun) for flight proof on gunless L1, and the
    // Vauss (slice 1), Napalm stream+burn (slice 2), Plasma
    // (slice 3), and the rest guns (Wave 3 rest, Dec 14):
    // Microwave ring volley, Fusion charge-release, MassDriver
    // zoom-release, EMD homing volley, Omega electrical arc,
    // quad laser pattern, Gunboy countermeasure inventory
    // (deploy owned by D3Countermeasures since Dec 22
    // 2026: wheel to pick, button to drop, stationary
    // turret -- no auto-deploy, no trailing companion).
    // All 10 primaries are fire_built. Laser/Super Laser
    // fire (quad and non-quad) is owned here for SPAWN
    // GEOMETRY only when the sidecar carries
    // player_ship_gunpoints (Dec 20 2026 quad spacing:
    // mask bits used to map to Overload muzzles, and
    // gp3/gp4 landed on the stock missile launchers --
    // upper/behind -- instead of the D3 outer guns,
    // lower/forward). Visual/sound stay LaserLookSound's,
    // but its DAMAGE is patched here (Dec 16 2026 evening):
    // stock IMPULSE dealt 13/bolt vs D3 Laser 7.5 / Super
    // 9.0, so every bot died at 1.73x the D3 rate. The
    // Projectile.Fire postfix sets m_damage from the sidecar
    // record for proj_impulse player shots with no pending
    // identity; bolt visual, cadence, speed and life stay
    // stock/LaserLookSound exactly as flight-proven
    // (non-quad laser keeps stock energy/speed/wait; only
    // the spawn points move to the D3 gunpoints). Input
    // shapes are
    // carrier-driven (ProcessFiringControls): THUNDERBOLT
    // fires on release (Fusion fits), LANCER/CRUSHER are
    // semi-auto JustPressed (MassDriver release and EMD/Omega
    // hold-fire are driven from Tick), REFLEX/IMPULSE repeat
    // while held (Microwave/quad ride MaybeFireWeapon).
    //
    // Gate: SP addon level with a bound sidecar carrying
    // player_weapons[]. No/refused/older sidecar = stock
    // weapons whole (converter .sp item types are the old map,
    // which is the stock fallback). MP untouched.
    //
    // Poc load timing (Dec 14 lesson): poc clips are
    // PRELOADED in the PostLoadCleanup Prefix while the bundle
    // is still loaded; first-shot lazy loading fails open to
    // stock visuals silently, so it is never the only path.
    // Loop clips (Vauss steady, Napalm) are loop-baked wavs
    // staged in the poc bundle; when a clip is missing the
    // carrier stock cue stands and the miss logs once (named
    // debt, never silent). Projectile visuals are the carrier
    // stock prefabs (DRILLER/FLAK/CYCLONE) with D3 damage/
    // speed/life/cadence/cost until poc meshes are staged.
    //
    // Napalm burn (D3 damage.cpp SetNapalmDamageEffect): a
    // player proj_flak_cannon hit in a D3 level IS a Napalm
    // hit (FLAK only fires as Napalm identity here), so burn
    // attribution rides DamageInfo.weapon+owner; seconds/
    // cap/tick/DPS are sidecar data (burn block), tick damage
    // is guard-flagged so it cannot re-add burn seconds. The
    // tracker is the shared consumer the FlameRAS bot slice
    // reuses. Plasma energy dry does not auto-switch (D3 has
    // no energy regen -- Dec 26 slice 3 economy; whether D3
    // auto-switches on energy-dry is unproven, named earmark;
    // ammo-dry Vauss/Napalm switch to Laser).
    internal static class PlayerWeapons
    {
        private const string kTag = "[D3PlayerWeapons]";
        internal const float kGateRadius = 2.0f;
        private const float kEnforceSeconds = 10f;
        // D3 already-owned energy-gun pickup grant. D3 source
        // gives energy when ammo_count is 0 (multisafe.cpp);
        // 20 is the stock owned-energy-weapon amount the Super
        // Laser path already uses. Named tuning, flight-tunable.
        internal const float kOwnedEnergyGrant = 20f;

        private static bool s_active;
        private static D3Sidecar.SidecarData s_data;
        private static readonly bool[] s_owned = new bool[10];
        private static readonly int[] s_ammo = new int[10];
        private static int s_selected; // D3 primary index
        private static bool s_quad;
        // D3 quad persistence (Dec 18 2026): quad is a
        // LEVELLAST inventory flag in D3 -- it carries
        // across a level change, death spews/loses it, the
        // thief steals it. s_quadCarry is the cross-level
        // flag; s_lastLevelTag tells a level change apart
        // from a same-level death restart / save load
        // (where world derivation is the truth).
        private static bool s_quadCarry;
        private static string s_lastLevelTag;
        private static bool s_superLaser;
        private static int s_vaussStep;
        private static int s_pendingIdentity = -1;
        // Non-quad laser spawn-geometry ownership (Dec 20
        // 2026): pending shot gets damage patch only, stock
        // speed/life/visual stand.
        private static bool s_pendingSpacingOnly;
        private static bool s_gunpointPatternLogged;
        private static float s_enforceUntil;
        private static GameObject s_driver;
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly HashSet<string> s_clipMissLogged =
            new HashSet<string>();
        private static AudioSource s_loopSource;
        private static AudioSource s_oneShotSource;
        private static float s_loopStopAt;
        private static bool s_plasmaDryLogged;
        private static bool s_applyingBurn;
        private static bool s_ownNapalmBlockedLogged;
        private static bool s_laserDamageLogged;
        // Rest-guns state (Dec 14): per-identity mask step,
        // charge/zoom hold tracking, Omega arc, Gunboy.
        private static readonly int[] s_step = new int[10];
        private static readonly HashSet<int> s_dryLogged =
            new HashSet<int>();
        private static bool s_holding;
        private static float s_holdStart;
        private static float s_pendingScalar = 1f;
        private static bool s_pendingGunboy;
        private static float s_zoomRestoreAt;
        private static bool s_omegaFiring;
        private static bool s_fusionFullLogged;
        private static readonly HashSet<int>
            s_trailKillLogged = new HashSet<int>();
        private static LineRenderer s_arc;
        private static LineRenderer s_arcHalo1;
        private static LineRenderer s_arcHalo2;
        private static Light s_arcLight;
        private static GameObject s_arcGo;
        private static int s_gunboyCount;
        // Deployed Gunboy turrets live in D3Countermeasures
        // (Dec 22 2026); this file owns only the inventory
        // count, pickup grant, derive/carry, bolt patch.
        private static readonly Dictionary<string, Mesh>
            s_meshes = new Dictionary<string, Mesh>();
        private static readonly Dictionary<string, Material[]>
            s_meshMats = new Dictionary<string, Material[]>();
        private static Material s_ringMat;
        private static Mesh s_ringMesh;
        // Napalm stream visual (Dec 20 2026, Jason: fire
        // visual missing): identity 7 had no mesh key, so
        // ApplyGunVisual hid the visual and stock flak stood
        // alone. The real D3 art is already in poc for the
        // bot FlameRAS battery: NapalmGunBlob.oaf frames
        // mat_napalm_blob_0..12 (Dec 15). Player stream now
        // draws the same frames (pipeline gates: real art,
        // alpha-blend bot-proven, neutral 0.5-grey fold,
        // clamp/no-mip 64x64, page light, stock hidden).
        private static readonly List<Material> s_napalmMats =
            new List<Material>();
        private static bool s_napalmLogged;
        // EMD spinner rate: D3 rotvel is not carried in the
        // sidecar (full_rotthrust 4000 / rotdrag 0 on the
        // page); 540 deg/s is named tuning, flight-tunable.
        private const float kEmdSpinDegS = 540f;
        private static bool s_ringLogged;
        private static Material s_ringMatClone;
        // Original carrier light per pool slot (pipeline gate
        // 5 rewrites it; pool restore hands stock back).
        private class OrigLight
        {
            public Color Color;
            public float Range;
            public float Intensity;
        }
        private static readonly Dictionary<int, OrigLight>
            s_origLights = new Dictionary<int, OrigLight>();

        private class BurnState
        {
            public Component Target; // Robot or Destroyable
            public float SecondsLeft;
            public float NextTickAt;
            // Burn visual quad on the victim (Dec 20): real
            // NapalmGunBlob.oaf frames, removed with the burn.
            public GameObject Visual;
        }

        private static readonly Dictionary<int, BurnState> s_burn =
            new Dictionary<int, BurnState>();

        // ---- pure decisions (offline-verifier driven) ----

        // D3 pickup grant: returns the ammo pool after the
        // grant; energyGrant is set when an already-owned
        // energy gun (ammo_count 0) converts to energy.
        // accepted=false = full pool, item stays (stock refusal
        // shape). New gun with ammo_count>0 grants that ammo;
        // new energy gun grants no pool.
        internal static int GrantDecision(bool owned, int pool,
            int maxAmmo, int ammoCount, out bool accepted,
            out float energyGrant)
        {
            energyGrant = 0f;
            if (ammoCount > 0)
            {
                int capped = maxAmmo > 0
                    ? Math.Min(maxAmmo, pool + ammoCount)
                    : pool + ammoCount;
                accepted = !owned || capped > pool;
                return capped;
            }
            accepted = true;
            if (owned)
                energyGrant = kOwnedEnergyGrant;
            return pool;
        }

        // Ammo pickup: pool after, accepted=false when full.
        internal static int AmmoDecision(int pool, int maxAmmo,
            int ammoCount, out bool accepted)
        {
            int capped = maxAmmo > 0
                ? Math.Min(maxAmmo, pool + Math.Max(0, ammoCount))
                : pool + Math.Max(0, ammoCount);
            accepted = capped > pool;
            return capped;
        }

        // Super Laser replaces Laser (Dec 22 2026, Jason
        // flight: cycle went Laser -> ... -> Super Laser,
        // weaker gun still in the rotation). D3 truth
        // (Descent3-src weapon.cpp): Laser (0) and Super
        // Laser (5) share primary slot 0 (index % 5) and
        // the quad flag; AddWeaponToPlayer keeps both
        // weapon_flags, and the raw SwitchPlayerWeapon
        // list includes both unless the pilot marks Laser
        // WPNSEL_SKIP in the autoselect config. Jason's
        // call: Super takes Laser's place in the cycle.
        // owned[0] stays true internally (always-owned
        // fallback, derive/carry/thief truth unchanged);
        // only selection skips it while Super is owned.
        // The other slot pairs (Vauss/MassDriver,
        // Microwave/Napalm, Plasma/EMD, Fusion/Omega) are
        // distinct guns, not upgrades -- both cycle.
        internal static bool CycleVisible(bool[] owned, int idx)
        {
            return idx != 0 || owned == null
                || owned.Length <= 5 || !owned[5];
        }

        // Fallback identity for dry-switch / thief-stole-
        // selected: Super when owned, else Laser. If the
        // thief took Super itself, owned[5] is already
        // false and Laser is the fallback again.
        internal static int FallbackIdentity(bool[] owned)
        {
            return owned != null && owned.Length > 5
                && owned[5] ? 5 : 0;
        }

        // A restored/derived selection of Laser while Super
        // is owned promotes to Super (legacy save/carry).
        internal static int PromoteSelected(bool[] owned,
            int selected)
        {
            return selected == 0
                ? FallbackIdentity(owned) : selected;
        }

        // Identity cycle: next owned identity that can fire,
        // walking D3 index order (shared carrier toggles
        // naturally). Returns current when nothing else can
        // fire. Laser (0) is always owned by the caller but
        // is skipped while Super Laser (5) is owned.
        internal static int CycleNext(bool[] owned, bool[] canFire,
            int current, bool prev)
        {
            for (int step = 1; step <= 10; step++)
            {
                int idx = ((current + (prev ? -step : step)) % 10
                    + 10) % 10;
                if (owned[idx] && canFire[idx]
                    && CycleVisible(owned, idx))
                    return idx;
            }
            return current;
        }

        // D3 auto-select (weapon.cpp AutoSelectWeapon): a new
        // gun is selected only if it outranks the current
        // identity AND the current cannot fire. (Whose rule
        // wins vs Overload autoswitch is Jason's open call,
        // census section 10; D3 rule is the default.)
        internal static bool AutoSelect(int newIndex,
            int currentIndex, bool currentCanFire)
        {
            return newIndex > currentIndex && !currentCanFire;
        }

        // HUD ammo text: tenths guns (SFF_TENTHS, Napalm)
        // display pool/10 with one decimal; plain pools show
        // rounds; energy guns show nothing here (stock energy
        // readout stands).
        internal static string HudAmmoText(int pool, int fireFlags,
            float ammoUsage)
        {
            if (ammoUsage <= 0f)
                return null;
            if ((fireFlags & 8) != 0)
                return (pool / 10f).ToString("0.0");
            return pool.ToString();
        }

        // Save/death re-derivation: a gun is owned when at
        // least one of its placed pickups is absent from the
        // world (collected), or when no pickup is placed but
        // the carrier was unlocked in the save. All pickups
        // present = not collected yet. Ammo re-grants the
        // collected pickups' full amounts capped at max --
        // spent ammo is not recoverable from item presence, so
        // reload is generous, never fail-open to zero/stock.
        internal static bool DeriveOwned(int placed, int present,
            bool carrierUnlockedInSave)
        {
            if (placed > 0)
                return present < placed;
            return carrierUnlockedInSave;
        }


        // Napalm burn stack (damage.cpp): each hit adds
        // seconds_per_hit, total capped; tick damage is DPS x
        // tick_s x damage_factor, applied once per tick_s
        // (object.cpp applies damage_per_second once a second).
        internal static float BurnAdd(float current,
            float secondsPerHit, float capS)
        {
            return Math.Min(capS, current + secondsPerHit);
        }

        // Omega arc strand offsets (Dec 20): core + two
        // halo strands; pure so the verifier can pin shape.
        internal static float ArcStrandOffset(int strand,
            float widthM)
        {
            if (strand == 0) return 0f;
            return (strand == 1 ? 1f : -1f) * widthM * 1.5f;
        }

        // Napalm ignition owner rule (Dec 22 2026, Jason:
        // firing napalm immediately hurt himself). D3
        // damage.cpp SetNapalmDamageEffect ignites on a
        // WF_NAPALM weapon-object collision, lava contact
        // (collide.cpp) or contact with a burning object;
        // the Napalm page impact_size is 0 (no blast /
        // splash radius), so there is no firing-time
        // self-splash. Owner immunity: the player's own
        // stream never ignites the player. Bot stream on
        // player, player stream on robots and bot-on-bot
        // still ignite; contact/environment paths call
        // Ignite directly and are untouched. Earmark:
        // flying back through a lingering own blob does
        // not re-ignite (D3 collide_player_and_weapon has
        // no parent exemption; owner immunity wins per
        // Jason Dec 22, revisit only on his word).
        internal static bool NapalmIgnites(
            bool ownerIsPlayer, bool ownerIsBot,
            bool targetIsPlayer)
        {
            if (ownerIsPlayer && targetIsPlayer)
                return false;
            return ownerIsPlayer || ownerIsBot;
        }

        internal static float BurnTickDamage(float dps,
            float tickS, float damageFactor)
        {
            return dps * tickS * damageFactor;
        }

        // Plasma volley energy gate: exact D3 energy_usage per
        // volley (mask 6 = two bolts, one cost).
        internal static bool EnergyDecision(float energy,
            float energyUsage)
        {
            return energyUsage <= 0f || energy >= energyUsage;
        }

        // Fusion charge scalar (WeaponFire.cpp:2889):
        // 1 + (hold / ramp_time) * ramp_mult, cap only when
        // the sidecar carries one (D3 has none).
        internal static float FusionScalar(float holdS,
            float rampTimeS, float rampMult, float cap)
        {
            if (rampTimeS <= 0f)
                return 1f;
            float scalar = 1f + (Math.Max(0f, holdS) /
                rampTimeS) * rampMult;
            return cap > 0f ? Math.Min(cap, scalar) : scalar;
        }

        // Fusion charge audio ramp (Dec 30, Jason:
        // charge ramp + full-charge sounds missing).
        // Poc VCwhirl clip is loop-baked from loop_start
        // 40320, so the D3 pre-loop ramp samples are not
        // staged (named earmark: poc slice). Delivered
        // ramp: loop pitch/volume rise with charge
        // fraction to full at ramp_time, full-charge
        // cue logged + pitch pinned at 1.
        internal static float FusionChargeFrac(float holdS,
            float rampTimeS)
        {
            if (rampTimeS <= 0f)
                return 1f;
            float f = Math.Max(0f, holdS) / rampTimeS;
            return f > 1f ? 1f : f;
        }
        internal static float FusionChargePitch(float frac)
        {
            float f = frac < 0f ? 0f : frac > 1f ? 1f : frac;
            return 0.65f + 0.35f * f;
        }
        internal static float FusionChargeVolume(float frac,
            float baseVolume)
        {
            float f = frac < 0f ? 0f : frac > 1f ? 1f : frac;
            return baseVolume * (0.55f + 0.45f * f);
        }
        // Tracer guns whose stock carrier trail colour
        // is wrong (Dec 30: Vauss green DRILLER trail,
        // MassDriver purple LANCER trail re-enabled by
        // trail sync after graft hide). D3 tracer mesh
        // is the visual; carrier trail dies.
        internal static bool KillCarrierTrail(int identity)
        {
            return identity == 1 || identity == 6;
        }

        // MassDriver zoom FOV (DoZoomEffect): base until
        // delay, linear to target at full, target after.
        internal static float ZoomFov(float holdS, float delayS,
            float fullS, float target, float baseFov)
        {
            if (holdS < delayS)
                return baseFov;
            if (holdS >= fullS || fullS <= delayS)
                return target;
            float norm = (holdS - delayS) / (fullS - delayS);
            return target * norm + (1f - norm) * baseFov;
        }

        // Quad scalars (ammo/energy x2, wait +25%): sidecar
        // data, applied only on quad-mask identities.
        internal static float QuadCost(float cost, bool quad,
            float scalar)
        {
            return quad ? cost * scalar : cost;
        }
        // Dec 29 2026 triage laser drift: non-quad kept
        // stock IMPULSE energy 0.4 while quad paid D3
        // 0.15x2=0.3 -- quad was CHEAPER than non-quad
        // (inversion), and both were off D3 (Laser 0.15,
        // Super 0.25 per volley). Cost is D3 energy_usage
        // from the sidecar, quad scalar on top.
        internal static float LaserEnergyCost(
            float energyUsage, bool quad, float quadScalar)
        {
            return QuadCost(energyUsage, quad, quadScalar);
        }

        // Quad ownership at StartLevel (pure, verifier
        // driven). First level this process (prevTag null):
        // world derivation only (save load mid-level).
        // Same tag (death restart / save load): derivation
        // only -- the fresh world has the quad pickup back
        // if it was collected, so a pre-death carry can
        // never resurrect it. Different tag (level change):
        // D3 LEVELLAST carry wins, derivation can only add
        // (save loaded into a later level after collecting
        // that level's quad in an earlier session).
        internal static bool QuadCarryDecision(
            string prevTag, string newTag, bool carry,
            bool derived)
        {
            if (string.IsNullOrEmpty(prevTag) ||
                prevTag == newTag)
                return derived;
            return carry || derived;
        }

        // D3 quad+rapidfire wait is additive, not
        // multiplicative: quad recharge scalar 1.25 and
        // rapidfire 0.7 combine as 1 + 0.25 - 0.30 = 0.95
        // of base. Our rapidfire accelerates the refire
        // countdown by 1/0.7, so the wait we set must be
        // base * 0.95 / 0.7 for the effective wait to land
        // at 0.95x (multiplicative stacking gave 0.875x).
        internal static float QuadWait(float baseWait,
            float quadScalar, bool rapidActive,
            float rapidScalar)
        {
            if (!rapidActive || rapidScalar <= 0f)
                return baseWait * quadScalar;
            float additive = quadScalar - (1f - rapidScalar);
            return baseWait * additive / rapidScalar;
        }

        // Already-have quad (D3 truth): refuse, leave the
        // pickup, HUD -- never consume as energy. Pure.
        internal static bool QuadGrantAccepted(bool hasQuad)
        {
            return !hasQuad;
        }

        // Omega per-second damage/leech (generic_damage per
        // second, leech 10% of damage dealt).
        internal static float OmegaDamage(float dps, float dtS,
            float damageFactor)
        {
            return dps * Math.Max(0f, dtS) * damageFactor;
        }

        internal static float OmegaLeech(float damage,
            float leechFrac)
        {
            return Math.Max(0f, damage) * leechFrac;
        }

        // Omega target gate: cone dot + range (50 D3 units
        // at SCALE, sidecar range_m).
        internal static bool OmegaInCone(float dot, float coneDot,
            float distM, float rangeM)
        {
            return dot >= coneDot && distM <= rangeM;
        }

        // Gunboy pickup grant (multisafe.cpp: +1, cap 4).
        internal static int GunboyGrant(int count, int cap,
            int grant, out bool accepted)
        {
            int next = Math.Min(cap, count + Math.Max(0, grant));
            accepted = next > count;
            return next;
        }

        // Bolts in a firing mask (mask 6 = 2, quad 30 = 4).
        internal static int MaskBolts(int mask)
        {
            int n = 0;
            for (int i = 0; i < 8; i++)
                if ((mask & (1 << i)) != 0)
                    n++;
            return n;
        }

        // Laser firing mask (pure, verifier driven): quad
        // replaces the normal mask whole (robotfire.cpp
        // WBFireBattery fire_mask selection), never adds.
        internal static int LaserMask(bool quad, int mask,
            int quadMask)
        {
            return quad ? quadMask : mask;
        }

        // Mask bit -> model gunpoint index via the WBAT map
        // (pure, verifier driven). False = no geometry for
        // this bit, caller falls back to the stock muzzle.
        internal static bool GunpointForBit(int[] map, int bit,
            out int gunpoint)
        {
            gunpoint = -1;
            if (map == null || bit < 0 || bit >= map.Length)
                return false;
            gunpoint = map[bit];
            return gunpoint >= 0;
        }

        internal static bool TryCarrier(string name,
            out WeaponType carrier)
        {
            switch (name)
            {
                case "IMPULSE": carrier = WeaponType.IMPULSE; return true;
                case "CYCLONE": carrier = WeaponType.CYCLONE; return true;
                case "REFLEX": carrier = WeaponType.REFLEX; return true;
                case "CRUSHER": carrier = WeaponType.CRUSHER; return true;
                case "DRILLER": carrier = WeaponType.DRILLER; return true;
                case "FLAK": carrier = WeaponType.FLAK; return true;
                case "THUNDERBOLT":
                    carrier = WeaponType.THUNDERBOLT; return true;
                case "LANCER": carrier = WeaponType.LANCER; return true;
                default: carrier = WeaponType.IMPULSE; return false;
            }
        }

        internal static D3Sidecar.PlayerWeaponRecord Record(
            D3Sidecar.SidecarData data, int index)
        {
            if (data == null)
                return null;
            foreach (D3Sidecar.PlayerWeaponRecord rec
                     in data.PlayerWeapons)
                if (rec.Index == index)
                    return rec;
            return null;
        }

        internal static bool CanFireIndex(int index, float energy)
        {
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, index);
            if (rec == null)
                return index == 0;
            if (rec.AmmoUsage > 0f)
                return s_ammo[index] >= (int)Math.Ceiling(
                    rec.AmmoUsage);
            return energy > 0f;
        }

        // ---- lifecycle ----

        // Poc clip names by identity: Vauss/Napalm firing
        // loops (loop-baked to the sound-page loop region),
        // Plasma per-gunpoint one-shot (sits on unfired gp0
        // in the SHIP page; it is the gun's named fire sound).
        // Stems of the sidecar sound-record files, staged by
        // tools/stage_player_gun_clips.py; preload runs before
        // StartLevel binds the sidecar, so they are named
        // here.
        private static readonly string[] kClipNames =
        {
            "MicrowaveSQ_loop",
            "DragonNapalm3_loop",
            "Lazor1HitB",
            // Rest guns (Dec 14): loop-baked charge/loop
            // layers + byte-exact release/fire one-shots,
            // staged by tools/stage_player_gun_clips.py.
            "TmpMicrowaveloop6_loop",
            "tmpMicroEndC",
            "VCwhirl_loop",
            "FUSionBLAST",
            "MDzoomtestB",
            "MDfireB",
            "WpnEMDDTrigger_loop",
            "WpnEMDCRelease",
            "new22",
            "WpnOmegaFire_loop",
            "WpnOmegaRelease",
        };

        // Poc gun meshes (export_player_gun_meshes.py ->
        // SetupPropAssets BuildPlayerGunAssets): mesh_<key> +
        // mat_<key>_<i> per submesh. Identity -> key below.
        private static readonly string[] kMeshKeys =
        {
            "fusion", "massdriver", "emd", "vauss", "plasma",
            "gunboy", "quadlaser_item",
        };

        private static string MeshKeyForIdentity(int identity)
        {
            switch (identity)
            {
                case 1: return "vauss";
                case 3: return "plasma";
                case 4: return "fusion";
                case 6: return "massdriver";
                case 8: return "emd";
                default: return null;
            }
        }

        // Dec 29 2026: clear miss-log latches before the
        // explicit-poc-load preload rerun (LevelLifecycle),
        // so a miss cached against the unloaded bundle is
        // retried and re-logged honestly. Asset caches are
        // NOT cleared: preload merges into them.
        internal static void ClearMissLatches()
        {
            s_clipMissLogged.Clear();
            s_quadVisualMissingLogged = false;
        }

        internal static void PreloadAssets()
        {
            // PostLoadCleanup Prefix: bundle still loaded.
            try
            {
                foreach (string name in kClipNames)
                {
                    if (s_clips.ContainsKey(name))
                        continue;
                    foreach (AssetBundle bundle in
                             AssetBundle.GetAllLoadedAssetBundles())
                    {
                        if (bundle == null)
                            continue;
                        AudioClip clip =
                            bundle.LoadAsset<AudioClip>(name);
                        if (clip != null)
                        {
                            s_clips[name] = clip;
                            Debug.Log(kTag + " preloaded clip " +
                                clip.name);
                            break;
                        }
                    }
                }
                foreach (string key in kMeshKeys)
                {
                    if (s_meshes.ContainsKey(key))
                        continue;
                    foreach (AssetBundle bundle in
                             AssetBundle.GetAllLoadedAssetBundles())
                    {
                        if (bundle == null)
                            continue;
                        Mesh mesh = bundle.LoadAsset<Mesh>(
                            "mesh_" + key);
                        if (mesh == null)
                            continue;
                        var mats = new List<Material>();
                        for (int i = 0; i < mesh.subMeshCount; i++)
                        {
                            Material mat =
                                bundle.LoadAsset<Material>(
                                    "mat_" + key + "_" + i);
                            if (mat == null)
                                break;
                            mats.Add(mat);
                        }
                        if (mats.Count == mesh.subMeshCount)
                        {
                            s_meshes[key] = mesh;
                            s_meshMats[key] = mats.ToArray();
                            Debug.Log(kTag + " preloaded mesh " +
                                mesh.name + " mats=" + mats.Count);
                        }
                        else
                        {
                            Debug.Log(kTag + " mesh " + key +
                                " mats " + mats.Count + "/" +
                                mesh.subMeshCount +
                                "; stock visual stands.");
                        }
                        break;
                    }
                }
                // Weapon pipeline: true MicrowaveRing material
                // (player ring was a procedural annulus) + red
                // bolt set for Gunboy shots (robot lazer page
                // fires RedLaser.OOF).
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (bundle == null)
                        continue;
                    if (s_ringMat == null)
                        s_ringMat = bundle.LoadAsset<Material>(
                            "mat_microwave_ring");
                    if (!s_meshes.ContainsKey("laser_red"))
                    {
                        Mesh mesh = bundle.LoadAsset<Mesh>(
                            "mesh_laser_red");
                        if (mesh != null)
                        {
                            var mats = new List<Material>();
                            for (int i = 0;
                                 i < mesh.subMeshCount; i++)
                            {
                                Material mat =
                                    bundle.LoadAsset<Material>(
                                        "mat_laser_red_" + i);
                                if (mat == null)
                                    break;
                                mats.Add(mat);
                            }
                            if (mats.Count == mesh.subMeshCount)
                            {
                                s_meshes["laser_red"] = mesh;
                                s_meshMats["laser_red"] =
                                    mats.ToArray();
                            }
                        }
                    }
                }
                Debug.Log(kTag + " preloaded ringMat=" +
                    (s_ringMat != null) + " redBolt=" +
                    s_meshes.ContainsKey("laser_red"));
                if (s_napalmMats.Count == 0)
                {
                    foreach (AssetBundle bundle in
                             AssetBundle.GetAllLoadedAssetBundles())
                    {
                        if (bundle == null)
                            continue;
                        for (int i = 0; i < 13; i++)
                        {
                            Material nm =
                                bundle.LoadAsset<Material>(
                                    "mat_napalm_blob_" + i);
                            if (nm == null)
                                break;
                            s_napalmMats.Add(nm);
                        }
                        if (s_napalmMats.Count > 0)
                            break;
                    }
                    Debug.Log(kTag + " preloaded napalm blob" +
                        " frames=" + s_napalmMats.Count);
                }
                // Dec 22: D3 saturate/additive clones via
                // poc donor shader (see NapalmStream);
                // outside the count guard so a failed
                // first attempt retries next preload.
                NapalmStream.SaturateInPlace(s_napalmMats);
                // Eager spray preload inside the bundle
                // window (lazy first-shot preload found
                // the bundle unloaded, Dec 22 audit).
                NapalmStream.PreloadAssets();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " preload failed (fail open): " +
                    ex.Message);
            }
        }

        private static AudioClip ClipOrLogMiss(string name,
            string stockCue)
        {
            AudioClip clip;
            if (s_clips.TryGetValue(name, out clip) &&
                clip != null)
                return clip;
            if (s_clipMissLogged.Add(name))
                Debug.Log(kTag + " poc clip " + name +
                    " not staged; " + stockCue +
                    " stands (named debt).");
            return null;
        }

        private static void EnsureAudioSources()
        {
            if (s_driver == null)
                return;
            if (s_loopSource == null)
            {
                s_loopSource =
                    s_driver.AddComponent<AudioSource>();
                s_loopSource.loop = true;
                s_loopSource.playOnAwake = false;
                s_loopSource.spatialBlend = 0f;
            }
            if (s_oneShotSource == null)
            {
                s_oneShotSource =
                    s_driver.AddComponent<AudioSource>();
                s_oneShotSource.playOnAwake = false;
                s_oneShotSource.spatialBlend = 0f;
            }
        }

        // ON_OFF loop layer: start/refresh on each volley,
        // Tick stops it when volleys cease (trigger released,
        // dry, switch). Returns true when the D3 loop is
        // carrying the sound (stock cue suppressed).
        // volume = D3 sound-page import_volume for this
        // slot (Dec 17 2026 audio volumes; Jason: Vauss way
        // too loud). D3 scales sample data by import_volume
        // at load; our staged wavs are byte-exact, so the
        // gain belongs here. Before this every D3 gun loop/
        // one-shot played at 1.0 (Vauss 0.75, Plasma 0.5,
        // Microwave 0.5, EMD 0.3/0.61, Omega 0.65/0.6).
        private static bool PlayLoop(string clipName,
            string stockCue, float wait, float volume)
        {
            AudioClip clip = ClipOrLogMiss(clipName, stockCue);
            if (clip == null)
                return false;
            EnsureAudioSources();
            if (s_loopSource == null)
                return false;
            if (s_loopSource.clip != clip)
            {
                s_loopSource.clip = clip;
                s_loopSource.Stop();
            }
            s_loopSource.volume = volume;
            if (!s_loopSource.isPlaying)
                s_loopSource.Play();
            s_loopStopAt = Time.time + wait * 1.6f + 0.05f;
            return true;
        }

        private static void StopLoop()
        {
            if (s_loopSource != null && s_loopSource.isPlaying)
                s_loopSource.Stop();
            if (s_loopSource != null)
                s_loopSource.pitch = 1f;
            s_loopStopAt = 0f;
        }

        private static bool PlayOneShot(string clipName,
            string stockCue, float volume)
        {
            AudioClip clip = ClipOrLogMiss(clipName, stockCue);
            if (clip == null)
                return false;
            EnsureAudioSources();
            if (s_oneShotSource == null)
                return false;
            s_oneShotSource.PlayOneShot(clip, volume);
            return true;
        }

        internal static void StartLevel()
        {
            s_active = false;
            s_data = null;
            s_selected = 0;
            s_quad = false; // carry decided in DeriveFromWorld
            s_superLaser = false;
            s_vaussStep = 0;
            s_pendingIdentity = -1;
            s_pendingSpacingOnly = false;
            s_gunpointPatternLogged = false;
            s_plasmaDryLogged = false;
            s_burn.Clear();
            s_dryLogged.Clear();
            for (int i = 0; i < 10; i++)
                s_step[i] = 0;
            s_holding = false;
            s_pendingScalar = 1f;
            s_pendingGunboy = false;
            s_zoomRestoreAt = 0f;
            s_omegaFiring = false;
            s_gunboyCount = 0;
            if (s_arcGo != null)
            {
                UnityEngine.Object.Destroy(s_arcGo);
                s_arcGo = null;
                s_arc = null;
            }
            StopLoop();
            s_loopSource = null;
            s_oneShotSource = null;
            for (int i = 0; i < 10; i++)
            {
                s_owned[i] = false;
                s_ammo[i] = 0;
            }
            s_owned[0] = true; // Laser always
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer ||
                GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
            {
                CampaignCarry.NoteDerived(
                    CampaignCarry.DerivedPlayerWeapons,
                    "PlayerWeapons");
                return;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.PlayerWeapons.Count == 0)
            {
                Debug.Log(kTag + " no player_weapons section; " +
                    "stock weapons stand.");
                // Bound but sectionless = settled. Unbound on
                // an add-on level = not settled; the rebind
                // re-assert derivation marks instead.
                if (data != null)
                    CampaignCarry.NoteDerived(
                        CampaignCarry.DerivedPlayerWeapons,
                        "PlayerWeapons");
                return;
            }
            s_data = data;
            s_active = true;
            string levelTag = null;
            try { levelTag = GameplayManager.Level.FileName; }
            catch (Exception) { }
            // Identity binds to placed item instances
            // before any derive/graft/grant reads it
            // (Dec 21 2026 displaced-quad flight).
            PickupIdentity.BindAll(data, levelTag);
            DeriveFromWorld(data, levelTag);
            if (!string.IsNullOrEmpty(levelTag))
                s_lastLevelTag = levelTag;
            ApplyCarrierState("StartLevel");
            s_enforceUntil = Time.time + kEnforceSeconds;
            s_driver = new GameObject("PlayerWeaponsDriver");
            s_driver.AddComponent<PlayerWeaponsDriver>();
            ApplyQuadVisuals(data);
            CorrectPickupSegments(data);
            Debug.Log(kTag + " active: owned=[" +
                OwnedList() + "] selected=" + s_selected +
                " quad=" + s_quad + " super=" + s_superLaser);
            CampaignCarry.NoteDerived(
                CampaignCarry.DerivedPlayerWeapons,
                "PlayerWeapons");
        }

        // Campaign carry (Dec 20 2026): snapshot/restore of
        // the D3 primary identity layer across a mission
        // level transition. Restore merges max/union over
        // the StartLevel world derivation, never downgrades.
        internal static void CampaignSnapshot(
            out bool[] owned, out int[] ammo,
            out int selected, out bool quad, out int gunboy)
        {
            owned = (bool[])s_owned.Clone();
            ammo = (int[])s_ammo.Clone();
            selected = s_selected;
            quad = s_quad;
            gunboy = s_gunboyCount;
        }

        internal static bool CampaignRestore(bool[] owned,
            int[] ammo, int selected, bool quad, int gunboy)
        {
            if (!s_active || s_data == null || owned == null)
                return false;
            for (int i = 0; i < 10 && i < owned.Length; i++)
            {
                D3Sidecar.PlayerWeaponRecord rec =
                    Record(s_data, i);
                int maxAmmo = rec == null ? 0 : rec.MaxAmmo;
                int carryAmmo = ammo != null && i < ammo.Length
                    ? ammo[i] : 0;
                s_ammo[i] = CampaignCarry.MergeAmmo(owned[i],
                    carryAmmo, s_owned[i], s_ammo[i], maxAmmo);
                s_owned[i] = CampaignCarry.MergeOwned(owned[i],
                    s_owned[i]);
            }
            s_owned[0] = true; // Laser always
            s_superLaser = s_owned[5];
            s_quad = s_quad || quad;
            s_quadCarry = s_quad;
            int cap = s_data.Gunboy == null
                ? gunboy : s_data.Gunboy.Cap;
            s_gunboyCount = Math.Min(cap,
                Math.Max(s_gunboyCount, gunboy));
            if (selected >= 0 && selected < 10 &&
                s_owned[selected])
                s_selected = PromoteSelected(s_owned,
                    selected);
            ApplyCarrierState("campaign carry");
            s_enforceUntil = Time.time + kEnforceSeconds;
            Debug.Log(kTag + " campaign carry restored: " +
                "owned=[" + OwnedList() + "] selected=" +
                s_selected + " quad=" + s_quad +
                " gunboy=" + s_gunboyCount);
            return true;
        }

        // Menu/new-game reset: no quad leak into a fresh
        // game started in the same process (Dec 18 earmark).
        internal static void CampaignClearCarry()
        {
            s_quadCarry = false;
            s_lastLevelTag = null;
        }

        private static string OwnedList()
        {
            var names = new List<string>();
            for (int i = 0; i < 10; i++)
                if (s_owned[i])
                    names.Add(i.ToString());
            return string.Join(",", names.ToArray());
        }

        // Quad Laser pickup visual (Dec 15 2026, L2 flight):
        // the D3 QuadLaser powerup object (table.gam generic
        // "QuadLaser", QuadLaser.OOF; poc mesh_quadlaser_item)
        // replaces the stock IMPULSE orb the converter carrier
        // spawns -- Jason read that orb as a power-boost /
        // fire-rate item. Same graft as the afterburner globe
        // swap: hide stock renderers/particles, graft the D3
        // mesh at the item origin; trigger, light, pickup
        // logic and item-presence derive are untouched.
        // Fail-open: missing poc assets leave the orb, logic
        // unaffected, logged once per StartLevel.
        private static bool s_quadVisualMissingLogged;
        // Quad findability light (Dec 21 2026): neutral
        // warm white, offset above the model. Pink/magenta
        // here is the Dec 21 defect; the verifier asserts
        // |R-B| stays small (no pink cast) on the built DLL.
        internal const float kQuadLightR = 1.0f;
        internal const float kQuadLightG = 0.96f;
        internal const float kQuadLightB = 0.90f;
        internal const float kQuadLightRange = 5.0f;
        internal const float kQuadLightIntensity = 0.5f;
        internal const float kQuadLightOffsetY = 0.6f;
        // Pure pink-cast decision (verifier driven): a
        // light/emission colour reads pink when red and
        // blue both dominate green by a wide margin.
        internal static bool IsPinkCast(float r, float g,
            float b)
        {
            return r - g > 0.25f && b - g > 0.25f;
        }

        private static void ApplyQuadVisuals(
            D3Sidecar.SidecarData data)
        {
            s_quadVisualMissingLogged = false;
            try
            {
                Mesh mesh;
                Material[] mats;
                if (!s_meshes.TryGetValue("quadlaser_item",
                        out mesh) || mesh == null ||
                    !s_meshMats.TryGetValue("quadlaser_item",
                        out mats) || mats == null)
                {
                    if (!s_quadVisualMissingLogged)
                    {
                        s_quadVisualMissingLogged = true;
                        Debug.Log(kTag + " quad visual assets " +
                            "missing (mesh_quadlaser_item not " +
                            "preloaded); stock orb stands " +
                            "(fail open).");
                    }
                    return;
                }
                foreach (Item item in
                         UnityEngine.Object.FindObjectsOfType<Item>())
                {
                    if (item == null || item.transform == null)
                        continue;
                    D3Sidecar.PickupRecord rec =
                        MatchItem(data, item);
                    if (rec == null || rec.Role != "quad")
                        continue;
                    GraftQuadVisual(item);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyQuadVisuals failed " +
                    "(fail open): " + ex.Message);
            }
        }


        // One quad graft, shared by placed pickups and
        // thief death drops (Dec 21 2026: a stolen quad
        // spewed wearing the rapid carrier). Fail-open.
        internal static bool GraftQuadVisual(Item item)
        {
            try
            {
                Mesh mesh;
                Material[] mats;
                if (item == null || item.transform == null ||
                    !s_meshes.TryGetValue("quadlaser_item",
                        out mesh) || mesh == null ||
                    !s_meshMats.TryGetValue("quadlaser_item",
                        out mats) || mats == null)
                    return false;
                Transform root = item.transform;
                if (root.Find("D3QuadLaserVisual") != null)
                    return true;
                int hidden = 0;
                foreach (MeshRenderer mr in
                         item.GetComponentsInChildren<
                             MeshRenderer>(true))
                {
                    if (mr != null && mr.enabled)
                    {
                        mr.enabled = false;
                        hidden++;
                    }
                }
                foreach (ParticleSystem ps in
                         item.GetComponentsInChildren<
                             ParticleSystem>(true))
                {
                    if (ps != null &&
                        ps.gameObject.activeSelf)
                        ps.gameObject.SetActive(false);
                }
                GameObject visual =
                    new GameObject("D3QuadLaserVisual");
                visual.layer = item.gameObject.layer;
                visual.transform.SetParent(root, false);
                visual.transform.localPosition = Vector3.zero;
                visual.transform.localRotation =
                    Quaternion.identity;
                visual.transform.localScale =
                    Vector3.one *
                    PickupVisualScale.kScale;
                MeshFilter filter =
                    visual.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                MeshRenderer renderer =
                    visual.AddComponent<MeshRenderer>();
                // Visibility (Dec 20 2026 flight: quad
                // present but never found): spin via
                // the stock item rotator (Afterburner
                // pattern; named tuning 2 s/rev, the
                // D3 powerup $rotate convention) plus
                // a findability light. Dec 21 2026
                // flight: the Dec 20 pink point light
                // at the model origin + magenta
                // emission on every material tinted
                // the WHOLE model pink -- Jason read
                // it as a pink powerup, not the D3
                // QuadLaser (real art: grey barrels/
                // back, pink accent panels only,
                // Quadpink/Quadback/Quadbarrel).
                // Findability without recolor: NO
                // emission tint (shared poc mats
                // untouched, D3 art stands) and a
                // neutral warm-white light offset
                // above the model, so it lights the
                // quad and its surroundings without
                // dyeing it. Colour constants are
                // verifier-read fields above.
                renderer.sharedMaterials = mats;
                item.m_rotate_speed = 180f;
                GameObject quadLight =
                    new GameObject("D3QuadLaserLight");
                quadLight.transform.SetParent(root, false);
                quadLight.transform.localPosition =
                    new Vector3(0f, kQuadLightOffsetY, 0f);
                Light pl = quadLight.AddComponent<Light>();
                pl.type = LightType.Point;
                pl.color = new Color(kQuadLightR,
                    kQuadLightG, kQuadLightB);
                pl.range = kQuadLightRange;
                pl.intensity = kQuadLightIntensity;
                Debug.Log(kTag + " quad visual grafted at " +
                    item.transform.position +
                    " (hidden renderers=" + hidden +
                    ", spin=180 deg/s, neutral light " +
                    "range=" + kQuadLightRange +
                    " intensity=" + kQuadLightIntensity +
                    ", no emission tint).");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " GraftQuadVisual failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        // Pickup segment correction (Dec 20 2026, L2 quad
        // hunt): the converter's stored entity segnum can
        // point at a segment that does not contain the
        // item (L2: both QuadLasers -- room 193 stored
        // 2112, exact containing 2109; room 188 stored
        // 2894, exact containing 4374; 12/98 L2 ITEMs in
        // the live .sp). ItemIsReachable and relevance
        // read m_current_segment, so re-derive it from the
        // position for every matched identity pickup at
        // StartLevel. Universal, data-driven, no literals.
        private static void CorrectPickupSegments(
            D3Sidecar.SidecarData data)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null)
                    return;
                int checkedCount = 0, corrected = 0;
                foreach (Item item in
                         UnityEngine.Object
                             .FindObjectsOfType<Item>())
                {
                    if (item == null ||
                        item.transform == null)
                        continue;
                    D3Sidecar.PickupRecord rec =
                        MatchItem(data, item);
                    if (rec == null)
                        continue;
                    checkedCount++;
                    int fresh = ld
                        .FindSegmentContainingWorldPosition(
                            item.transform.position,
                            item.m_current_segment);
                    if (fresh >= 0 &&
                        fresh != item.m_current_segment)
                    {
                        Debug.Log(kTag +
                            " pickup segment corrected role=" +
                            rec.Role + " pos=" +
                            PickupReach.Fmt(
                                item.transform.position) +
                            " seg " + item.m_current_segment +
                            " -> " + fresh);
                        item.m_current_segment = fresh;
                        corrected++;
                    }
                }
                Debug.Log(kTag +
                    " pickup segment correction checked=" +
                    checkedCount + " corrected=" + corrected);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag +
                    " CorrectPickupSegments failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void DeriveFromWorld(
            D3Sidecar.SidecarData data, string levelTag)
        {
            Player player = GameManager.m_local_player;
            // Count placed vs present per identity/quad/super.
            int[] placed = new int[10];
            int[] present = new int[10];
            int[] collectedAmmo = new int[10];
            int quadPlaced = 0, quadPresent = 0;
            int gunboyPlaced = 0, gunboyPresent = 0;
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (rec.Role == "quad")
                    quadPlaced++;
                else if (rec.Role == "gunboy")
                    gunboyPlaced++;
                else if (rec.PlayerWeaponIndex >= 0 &&
                         (rec.Role == "player_gun" ||
                          rec.Role == "super_laser"))
                    placed[rec.PlayerWeaponIndex]++;
            }
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                D3Sidecar.PickupRecord rec =
                    MatchItem(data, item);
                if (rec == null)
                    continue;
                if (rec.Role == "quad")
                    quadPresent++;
                else if (rec.Role == "gunboy")
                    gunboyPresent++;
                else if (rec.PlayerWeaponIndex >= 0 &&
                         (rec.Role == "player_gun" ||
                          rec.Role == "super_laser"))
                    present[rec.PlayerWeaponIndex]++;
            }
            for (int i = 1; i < 10; i++)
            {
                D3Sidecar.PlayerWeaponRecord rec = Record(data, i);
                bool carrierUnlocked = false;
                if (player != null && rec != null)
                {
                    WeaponType carrier;
                    if (TryCarrier(rec.Carrier, out carrier))
                        carrierUnlocked =
                            player.m_weapon_level[(int)carrier] !=
                            WeaponUnlock.LOCKED &&
                            carrier != WeaponType.IMPULSE;
                }
                s_owned[i] = DeriveOwned(placed[i], present[i],
                    carrierUnlocked);
                if (s_owned[i] && rec != null &&
                    rec.PickupAmmoCount > 0)
                {
                    int collected = Math.Max(0,
                        placed[i] - present[i]);
                    collectedAmmo[i] = collected *
                        rec.PickupAmmoCount;
                    // Ammo pickups collected add their amounts.
                    foreach (D3Sidecar.PickupRecord p in
                             data.Pickups)
                        if (p.Role == "player_ammo" &&
                            p.PlayerWeaponIndex == i &&
                            p.D3AmmoCount > 0 &&
                            !ItemPresentAt(data, p.Pos))
                            collectedAmmo[i] += p.D3AmmoCount;
                    s_ammo[i] = rec.MaxAmmo > 0
                        ? Math.Min(rec.MaxAmmo, collectedAmmo[i])
                        : collectedAmmo[i];
                }
            }
            s_superLaser = s_owned[5];
            bool quadDerived = DeriveOwned(quadPlaced,
                quadPresent, false);
            s_quad = QuadCarryDecision(s_lastLevelTag,
                levelTag, s_quadCarry, quadDerived);
            s_quadCarry = s_quad;
            Debug.Log(kTag + " quad state: level=" + levelTag +
                " prev=" + s_lastLevelTag + " placed=" +
                quadPlaced + " present=" + quadPresent +
                " derived=" + quadDerived + " quad=" + s_quad);
            // Gunboy count re-derived like ammo: collected
            // pickups grant, capped (generous on reload, same
            // named rule as gun ammo). The count sits in
            // inventory until Jason drops it with the
            // countermeasure button (D3Countermeasures);
            // deployed turrets do not survive StartLevel.
            if (data.Gunboy != null)
                s_gunboyCount = Math.Min(data.Gunboy.Cap,
                    Math.Max(0, gunboyPlaced - gunboyPresent) *
                    data.Gunboy.Grant);
            // Selected identity from the saved carrier; shared
            // CRUSHER defaults to EMD (named: identity is not
            // in the stock save).
            s_selected = 0;
            if (player != null)
            {
                for (int i = 9; i >= 1; i--)
                {
                    D3Sidecar.PlayerWeaponRecord rec =
                        Record(data, i);
                    WeaponType carrier;
                    if (rec != null && s_owned[i] &&
                        TryCarrier(rec.Carrier, out carrier) &&
                        carrier == player.m_weapon_type &&
                        carrier != WeaponType.CRUSHER &&
                        (i != 5 ||
                         player.m_weapon_level[
                             (int)WeaponType.IMPULSE] >=
                             WeaponUnlock.LEVEL_1))
                    {
                        s_selected = i;
                        break;
                    }
                }
                if (player.m_weapon_type == WeaponType.CRUSHER)
                    s_selected = s_owned[8] ? 8
                        : (s_owned[9] ? 9 : 0);
            }
            if (!s_owned[s_selected])
                s_selected = 0;
            s_selected = PromoteSelected(s_owned, s_selected);
        }

        private static bool ItemPresentAt(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            // Bound instance presence (Dec 21 2026): a
            // displaced-but-alive identity item is present,
            // not collected; proximity is the fallback.
            if (data != null)
                foreach (D3Sidecar.PickupRecord rec
                         in data.Pickups)
                    if (Vector3.Distance(rec.Pos, pos) <=
                            kGateRadius &&
                        PickupIdentity.RecordPresent(rec))
                        return true;
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                if (Vector3.Distance(item.transform.position, pos)
                        <= kGateRadius)
                    return true;
            }
            return false;
        }

        // Carrier-typed match (Dec 16 2026 evening): the
        // stock item type must equal the record's carrier
        // item_type, so proximity alone can never skin or
        // grant from a neighbouring Energy/Vauss item.
        // Records with no item_type (older sidecar) match
        // on proximity as before.
        // Sidecar item_type is the converter sub_type
        // (carrier name space: FALCON, HUNTER, ENERGY,
        // REFLEX...), stock ItemType is prefixed
        // (MISSILE_FALCON, MISSILE_HUNTER, POWERUP_ENERGY).
        // Exact compare never matched: Dec 16 2026 evening
        // flight grafted 0 of 41 secondaries, stock Falcon
        // vessels stood and the 2x pickup scale made them
        // huge. Match exact or underscore-suffix; a
        // neighbouring item (WEAPON_*, POWERUP_*) still
        // cannot wear a missile identity. Pure.
        // Stock ItemType alias (Dec 29 2026 Smart/
        // Cyclone): the converter sub_type space names
        // the Smart carrier NOVA and the Cyclone pack
        // CYCLONE, but the stock items the level spawns
        // are MISSILE_SMART / MISSILE_POD -- exact/suffix
        // matching never matched (census: 92 of 610
        // secondary pickups, Smart 45 + Cyclone 47), so
        // the stock Nova pack stood, granted 3, and fired
        // stock. Pure; converter now also emits the stock
        // enum names for future reconverts. CYCLONE is
        // also the plasma/vauss weapon sub_type: its
        // stock WEAPON_CYCLONE still matches by suffix,
        // and role+proximity+ambiguity gates keep a
        // neighbouring pod item from wearing a gun graft.
        internal static string CarrierAlias(
            string sidecarItemType)
        {
            if (sidecarItemType == "NOVA")
                return "MISSILE_SMART";
            if (sidecarItemType == "CYCLONE")
                return "MISSILE_POD";
            return sidecarItemType;
        }

        internal static bool CarrierNameMatches(
            string sidecarItemType, string stockItemType)
        {
            if (string.IsNullOrEmpty(sidecarItemType) ||
                string.IsNullOrEmpty(stockItemType))
                return true;
            string alias = CarrierAlias(sidecarItemType);
            return sidecarItemType == stockItemType ||
                   alias == stockItemType ||
                   stockItemType.EndsWith(
                       "_" + sidecarItemType) ||
                   stockItemType.EndsWith("_" + alias);
        }

        internal static bool CarrierMatches(
            D3Sidecar.PickupRecord rec, ItemType itemType)
        {
            return rec == null ||
                   CarrierNameMatches(rec.ItemType,
                       itemType.ToString());
        }

        internal static D3Sidecar.PickupRecord MatchPickup(
            D3Sidecar.SidecarData data, Vector3 pos,
            ItemType itemType)
        {
            D3Sidecar.PickupRecord best = null;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (rec.Role != "player_gun" &&
                    rec.Role != "player_ammo" &&
                    rec.Role != "quad" &&
                    rec.Role != "gunboy" &&
                    rec.Role != "super_laser")
                    continue;
                if (!CarrierMatches(rec, itemType))
                    continue;
                float d = Vector3.Distance(pos, rec.Pos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = rec;
                }
            }
            return bestDist <= kGateRadius ? best : null;
        }

        // Identity of a concrete item instance (Dec 21
        // 2026): bound instance first, proximity fallback.
        // Consumer roles are the identity-core classes;
        // afterburner/super have their own consumers but
        // super also routes here for derive/segment work.
        internal static D3Sidecar.PickupRecord MatchItem(
            D3Sidecar.SidecarData data, Item item)
        {
            return PickupIdentity.MatchItem(data, item,
                rec => rec.Role == "player_gun" ||
                       rec.Role == "player_ammo" ||
                       rec.Role == "quad" ||
                       rec.Role == "gunboy" ||
                       rec.Role == "super_laser");
        }

        // Pin carrier unlocks to identity ownership: owned
        // carriers LEVEL_0 (IMPULSE keeps its laser tier),
        // unowned carriers LOCKED so stock cycling/upgrade
        // patterns cannot surface a gun D3 has not granted.
        private static void ApplyCarrierState(string why)
        {
            Player player = GameManager.m_local_player;
            if (player == null || s_data == null)
                return;
            var carrierOwned = new Dictionary<WeaponType, bool>();
            for (int i = 1; i < 10; i++)
            {
                D3Sidecar.PlayerWeaponRecord rec =
                    Record(s_data, i);
                WeaponType carrier;
                if (rec == null ||
                    !TryCarrier(rec.Carrier, out carrier) ||
                    carrier == WeaponType.IMPULSE)
                    continue;
                bool cur;
                carrierOwned.TryGetValue(carrier, out cur);
                carrierOwned[carrier] = cur || s_owned[i];
            }
            foreach (KeyValuePair<WeaponType, bool> kv
                     in carrierOwned)
            {
                player.m_weapon_level[(int)kv.Key] = kv.Value
                    ? WeaponUnlock.LEVEL_0
                    : WeaponUnlock.LOCKED;
            }
            // Laser colour tier follows the selected
            // identity: Super Laser (5) is LEVEL_1 yellow,
            // Laser (0) is LEVEL_0 blue. This also colours
            // the stock fire path on older sidecars with no
            // gunpoint geometry. (Dec 20 2026: the Super
            // Laser pickup set this tier but never entered
            // the identity layer, so fire stayed blue.)
            player.m_weapon_level[(int)WeaponType.IMPULSE] =
                LaserTierForIdentity(s_selected) == 1
                    ? WeaponUnlock.LEVEL_1
                    : WeaponUnlock.LEVEL_0;
            D3Sidecar.PlayerWeaponRecord sel =
                Record(s_data, s_selected);
            WeaponType selCarrier;
            if (sel != null &&
                TryCarrier(sel.Carrier, out selCarrier))
                player.Networkm_weapon_type = selCarrier;
            player.UpdateCurrentWeaponName();
            SyncStockAmmo(player);
        }

        // Stock m_ammo is the HUD pool for ammo carriers; mirror
        // the selected identity's pool scaled into the stock
        // 0-500 range so the readout moves with D3 ammo. The
        // exact D3 count rides the HUD name (UpdateCurrent-
        // WeaponName postfix). Named approximation.
        private static void SyncStockAmmo(Player player)
        {
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null || rec.AmmoUsage <= 0f ||
                rec.MaxAmmo <= 0)
                return;
            player.m_ammo = Math.Min(500,
                (int)Math.Round(500f * s_ammo[s_selected] /
                    rec.MaxAmmo));
        }

        internal static void Tick()
        {
            if (!s_active)
                return;
            // D3 death spews/loses quad (Dec 18 2026).
            // Clear on the dying edge state itself; the
            // same-level restart then derives from the
            // fresh world (quad pickup present again), and
            // carry cannot resurrect it across the restart.
            if (s_quad)
            {
                Player dp = GameManager.m_local_player;
                if (dp != null && dp.c_player_ship != null &&
                    dp.c_player_ship.m_dying)
                {
                    s_quad = false;
                    s_quadCarry = false;
                    Debug.Log(kTag + " quad lost (death)");
                }
            }
            if (Time.time <= s_enforceUntil)
            {
                // Re-assert against late Deserialize/Initialize
                // order (afterburner pattern): a save load that
                // restores stock unlocks cannot fail open.
                ApplyCarrierState("ticker");
            }
            if (s_loopSource != null && s_loopSource.isPlaying &&
                Time.time > s_loopStopAt)
                StopLoop();
            TickBurn();
            TickRestGuns();
            // No Gunboy tick here: deployed turrets tick in
            // D3Countermeasures (Dec 22 2026). Nothing in
            // this file spawns a Gunboy on pickup/derive.
        }

        // ---- Napalm burn tracker (shared FlameRAS consumer) ----

        internal static void NoteNapalmHit(Component target,
            DamageInfo di)
        {
            if (!s_active || s_applyingBurn || target == null ||
                di.damage <= 0f ||
                di.weapon != ProjPrefab.proj_flak_cannon ||
                di.owner == null)
                return;
            // Player napalm burns robots/destroyables; bot
            // napalm (FlameRAS, Dec 15 2026) burns the player
            // ship at dps_player. Anything else is not ours.
            bool playerShot = di.owner.tag == "PlayerShip";
            bool botShot = di.owner.GetComponent<Robot>()
                != null;
            // D3: WF_NAPALM ignites whatever it touches --
            // player stream on bots, bot stream on player,
            // bot stream on bots. The player's own stream
            // never ignites the player (Dec 22 2026 owner
            // immunity; the Dec 20 own-splash read hurt
            // Jason on the trigger pull). GuideBot exempt
            // below (D3 scripts never kill it; burn would
            // soft-lock guidance).
            if (!NapalmIgnites(playerShot, botShot,
                    target is PlayerShip))
            {
                if (playerShot && target is PlayerShip &&
                    !s_ownNapalmBlockedLogged)
                {
                    s_ownNapalmBlockedLogged = true;
                    Debug.Log(kTag + " own napalm hit on" +
                        " player ignored (owner immunity)");
                }
                return;
            }
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 7);
            if (rec == null || rec.BurnSecondsPerHit <= 0f)
                return;
            Robot robot = target as Robot;
            if (robot != null &&
                (robot.m_is_guide_bot || robot.m_dying))
                return;
            Destroyable dest = target as Destroyable;
            if (dest != null && (dest.m_invulnerable ||
                dest.m_dying))
                return;
            int id = target.GetInstanceID();
            BurnState state;
            if (!s_burn.TryGetValue(id, out state))
            {
                state = new BurnState
                {
                    Target = target,
                    SecondsLeft = 0f,
                    NextTickAt = Time.time + rec.BurnTickS,
                };
                s_burn[id] = state;
                Debug.Log(kTag + " burn start on " +
                    target.gameObject.name);
            }
            state.SecondsLeft = BurnAdd(state.SecondsLeft,
                rec.BurnSecondsPerHit, rec.BurnCapS);
            // Burn visual (Dec 20): victim wears the real
            // NapalmGunBlob.oaf frames while burning --
            // engulfed, not one quad: three offset quads
            // (centre + two random-ish offsets) at 1.6 m.
            // Player: canopy overlay (NapalmStream) --
            // flames block vision at screen edges, centre
            // playable (Jason Dec 20).
            if (target is PlayerShip)
                NapalmStream.NotePlayerBurning(
                    state.SecondsLeft);
            if (!(target is PlayerShip)
                && s_napalmMats.Count > 0
                && (state.Visual == null
                    || !state.Visual.activeSelf))
            {
                try
                {
                    GameObject go = state.Visual;
                    if (go == null)
                    {
                        go = new GameObject("D3NapalmBurn");
                        go.transform.SetParent(
                            target.transform, false);
                        go.AddComponent<MeshFilter>();
                        go.AddComponent<MeshRenderer>();
                        state.Visual = go;
                    }
                    go.GetComponent<MeshFilter>().sharedMesh =
                        QuadMesh();
                    MeshRenderer mr =
                        go.GetComponent<MeshRenderer>();
                    mr.sharedMaterials = new Material[]
                        { s_napalmMats[0] };
                    mr.enabled = true;
                    Vector3 lossy =
                        target.transform.lossyScale;
                    float d = 1.7f;
                    go.transform.localPosition = Vector3.zero;
                    go.transform.localScale = new Vector3(
                        d / Mathf.Max(0.0001f,
                            Mathf.Abs(lossy.x)),
                        d / Mathf.Max(0.0001f,
                            Mathf.Abs(lossy.y)),
                        d / Mathf.Max(0.0001f,
                            Mathf.Abs(lossy.z)));
                    NapalmBlobAnimator anim =
                        go.GetComponent<NapalmBlobAnimator>();
                    if (anim == null)
                        anim = go.AddComponent<
                            NapalmBlobAnimator>();
                    anim.enabled = true;
                    anim.Begin(s_napalmMats.ToArray(), 0.07f);
                    go.SetActive(true);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " burn visual failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }

        internal static bool PlayerBurning
        {
            get
            {
                foreach (BurnState st in s_burn.Values)
                    if (st.Target is PlayerShip &&
                        st.SecondsLeft > 0f)
                        return true;
                return false;
            }
        }

        // GuideBot extinguisher / script clear (D3
        // MSAFE_OBJECT_SETONFIRE longevity 0).
        internal static void ExtinguishPlayerBurn(
            string why)
        {
            var done = new List<int>();
            foreach (KeyValuePair<int, BurnState> kv
                     in s_burn)
                if (kv.Value.Target is PlayerShip)
                    done.Add(kv.Key);
            foreach (int id in done) s_burn.Remove(id);
            Debug.Log(kTag + " player burn extinguished (" +
                why + ")");
        }

        // Direct ignition (self-splash / contact): adds
        // D3 seconds_per_hit to the target's burn.
        internal static void Ignite(Component target,
            string why)
        {
            if (!s_active || target == null) return;
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, 7);
            if (rec == null ||
                rec.BurnSecondsPerHit <= 0f) return;
            Robot robot = target as Robot;
            if (robot != null && (robot.m_is_guide_bot ||
                robot.m_dying)) return;
            int id = target.GetInstanceID();
            BurnState state;
            if (!s_burn.TryGetValue(id, out state))
            {
                state = new BurnState
                {
                    Target = target,
                    SecondsLeft = 0f,
                    NextTickAt = Time.time + rec.BurnTickS,
                };
                s_burn[id] = state;
                Debug.Log(kTag + " burn start on " +
                    target.gameObject.name + " (" + why +
                    ")");
            }
            state.SecondsLeft = BurnAdd(state.SecondsLeft,
                rec.BurnSecondsPerHit, rec.BurnCapS);
            if (target is PlayerShip)
                NapalmStream.NotePlayerBurning(
                    state.SecondsLeft);
        }

        private static void TickBurn()
        {
            if (s_burn.Count == 0)
                return;
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 7);
            if (rec == null)
            {
                s_burn.Clear();
                return;
            }
            Player player = GameManager.m_local_player;
            GameObject owner = player != null &&
                player.c_player_ship != null
                ? player.c_player_ship.gameObject : null;
            var done = new List<int>();
            foreach (KeyValuePair<int, BurnState> kv in s_burn)
            {
                BurnState state = kv.Value;
                Component target = state.Target;
                Robot robot = target as Robot;
                Destroyable dest = target as Destroyable;
                if (target == null ||
                    (robot != null && robot.m_dying) ||
                    (dest != null && dest.m_dying))
                {
                    if (state.Visual != null)
                        UnityEngine.Object.Destroy(
                            state.Visual);
                    done.Add(kv.Key);
                    continue;
                }
                state.SecondsLeft -= Time.deltaTime;
                if (target is PlayerShip &&
                    state.SecondsLeft > 0f)
                    NapalmStream.NotePlayerBurning(
                        state.SecondsLeft);
                // Contact ignition (D3: burning robots set
                // fire to what they collide with): burning
                // robot within 2.2 m of player ignites
                // player; burning player near robot
                // ignites it. 1 s cadence via NextTickAt
                // proximity check is cheap at burn counts.
                if (robot != null && owner != null &&
                    state.SecondsLeft > 0f &&
                    Vector3.Distance(
                        robot.transform.position,
                        owner.transform.position) < 2.2f &&
                    UnityEngine.Random.value <
                        Time.deltaTime)
                {
                    Player pl = GameManager.m_local_player;
                    if (pl != null && pl.c_player_ship != null)
                        Ignite(pl.c_player_ship,
                            "contact with burning " +
                            robot.gameObject.name);
                }
                if (Time.time >= state.NextTickAt &&
                    state.SecondsLeft > -rec.BurnTickS)
                {
                    state.NextTickAt = Time.time + rec.BurnTickS;
                    var di = new DamageInfo
                    {
                        owner = owner,
                        damage = BurnTickDamage(
                            target is PlayerShip
                                ? rec.BurnDpsPlayer
                                : rec.BurnDpsGeneric,
                            rec.BurnTickS,
                            rec.DamageFactor),
                        stun_multiplier = 0f,
                        push_force = 0f,
                        push_torque = 0f,
                        pos = target.transform.position,
                        push_dir = Vector3.zero,
                        type = DamageType.GENERIC,
                        weapon = ProjPrefab.proj_flak_cannon,
                    };
                    s_applyingBurn = true;
                    try
                    {
                        if (robot != null)
                            robot.ApplyDamage(di);
                        else if (dest != null)
                            dest.ApplyDamage(di);
                        else if (target is PlayerShip)
                            ((PlayerShip)target).ApplyDamage(di);
                    }
                    finally
                    {
                        s_applyingBurn = false;
                    }
                }
                if (state.SecondsLeft <= 0f)
                {
                    if (state.Visual != null)
                        UnityEngine.Object.Destroy(
                            state.Visual);
                    done.Add(kv.Key);
                }
            }
            foreach (int id in done)
                s_burn.Remove(id);
        }


        // ---- Thief inventory API (bot completion, Dec 15
        // 2026) ---- ThiefSteal drives these; D3 rules live
        // there. Primaries are D3 indices 0-9; StealPrimary
        // refuses index 0 (Laser) and the last owned primary
        // (soft-lock guard, named deviation from D3).
        internal static bool ThiefActive
        { get { return s_active; } }

        internal static bool ThiefOwnsPrimary(int index)
        {
            return s_active && index >= 0 && index <= 9
                && s_owned[index];
        }

        internal static int ThiefPrimaryAmmo(int index)
        {
            return index >= 0 && index <= 9 ? s_ammo[index] : 0;
        }

        internal static bool ThiefStealPrimary(int index,
            out int ammoTaken)
        {
            ammoTaken = 0;
            if (!ThiefOwnsPrimary(index) || index == 0)
                return false;
            int owned = 0;
            for (int i = 0; i < 10; i++)
                if (s_owned[i]) owned++;
            if (owned <= 1)
                return false;
            ammoTaken = s_ammo[index];
            s_owned[index] = false;
            s_ammo[index] = 0;
            if (index == 5)
                s_superLaser = false;
            if (s_selected == index)
                SelectIdentity(FallbackIdentity(s_owned),
                    "thief stole selected");
            Debug.Log(kTag + " thief stole primary " + index
                + " ammo=" + ammoTaken);
            return true;
        }

        internal static void ThiefReturnPrimary(int index,
            int ammo)
        {
            if (index < 0 || index > 9)
                return;
            s_owned[index] = true;
            s_ammo[index] = Math.Max(s_ammo[index], ammo);
            if (index == 5)
                s_superLaser = true;
            Debug.Log(kTag + " thief returned primary " + index);
        }

        internal static bool ThiefHasQuad
        { get { return s_quad; } }

        internal static bool ThiefStealQuad()
        {
            if (!s_active || !s_quad)
                return false;
            s_quad = false;
            s_quadCarry = false;
            Debug.Log(kTag + " thief stole quad");
            return true;
        }

        internal static void ThiefReturnQuad()
        {
            s_quad = true;
            s_quadCarry = true;
            Debug.Log(kTag + " thief returned quad");
        }

        internal static string ThiefPrimaryName(int index)
        {
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, index);
            return rec != null && rec.Name != null
                ? rec.Name : "primary " + index;
        }

        // Laser colour decision (pure, harness-driven):
        // identity 5 Super Laser = tier 1 (yellow, D3
        // "Laser Level 5 -Yellow"), identity 0 Laser =
        // tier 0 (blue, "Laser Level 2 - Blue").
        internal static int LaserTierForIdentity(int identity)
        {
            return identity == 5 ? 1 : 0;
        }

        // Super Laser grant selection (pure): a first
        // grant auto-selects identity 5 (like every other
        // D3 gun pickup); an already-owned grant keeps the
        // current selection and pays energy in the caller.
        internal static int SuperGrantSelect(bool wasOwned,
            int selected)
        {
            // Already-owned grant keeps the selection,
            // except the weaker Laser promotes to Super.
            return wasOwned && selected != 0 ? selected : 5;
        }

        // Super Laser pickup grant (Dec 20 2026 fix):
        // LaserPickupUpgrade owns the touch, but the grant
        // must land in the identity layer -- owned[5],
        // super flag, auto-select -- or TryFireLaser
        // (upgrade by selected identity), HudName and the
        // campaign snapshot all keep seeing plain Laser
        // and the bolt stays blue. Returns wasOwned.
        internal static bool GrantSuperLaser(string why)
        {
            bool wasOwned = s_owned[5];
            s_owned[5] = true;
            s_superLaser = true;
            int want = SuperGrantSelect(wasOwned, s_selected);
            if (s_active && want != s_selected)
                SelectIdentity(want, why);
            else if (s_active)
                ApplyCarrierState(why);
            Debug.Log(kTag + " super laser grant wasOwned=" +
                wasOwned + " owned=[" + OwnedList() +
                "] selected=" + s_selected + " quad=" + s_quad +
                " active=" + s_active);
            return wasOwned;
        }

        internal static void SelectIdentity(int index, string why)
        {
            if (!s_active || index < 0 || index > 9 ||
                !s_owned[index])
                return;
            s_selected = index;
            StopLoop();
            s_holding = false;
            StopOmega(false);
            RestoreZoom();
            Player player = GameManager.m_local_player;
            ApplyCarrierState(why);
            if (player != null && player.c_player_ship != null)
                player.c_player_ship.WeaponSelectFX();
            Debug.Log(kTag + " selected " + index + " (" + why +
                ") ammo=" + s_ammo[index]);
        }

        // Dev grant for flight proof (L1 has no non-laser gun,
        // L2 parked): uConsole "d3gun <index|name|all|quad>".
        // Gated to an active D3 identity level; never MP.
        internal static void DevGrantCommand()
        {
            try
            {
                if (!s_active)
                {
                    Debug.Log(kTag + " d3gun: identity core not " +
                        "active on this level.");
                    return;
                }
                string arg = uConsole.GetNumParameters() > 0
                    ? uConsole.GetString() : "all";
                if (arg == "quad")
                {
                    s_quad = true;
                    s_quadCarry = true;
                    Debug.Log(kTag + " dev grant quad");
                    return;
                }
                if (arg == "gunboy")
                {
                    if (s_data.Gunboy != null)
                        s_gunboyCount = s_data.Gunboy.Cap;
                    Debug.Log(kTag + " dev grant gunboy count=" +
                        s_gunboyCount);
                    return;
                }
                for (int i = 1; i < 10; i++)
                {
                    D3Sidecar.PlayerWeaponRecord rec =
                        Record(s_data, i);
                    if (rec == null)
                        continue;
                    if (arg != "all" && arg != i.ToString() &&
                        !string.Equals(arg, rec.Name,
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    s_owned[i] = true;
                    if (rec.MaxAmmo > 0)
                        s_ammo[i] = rec.MaxAmmo;
                    if (i == 5)
                        s_superLaser = true;
                    Debug.Log(kTag + " dev grant " + i + " " +
                        rec.Name + " ammo=" + s_ammo[i]);
                    if (arg != "all")
                        SelectIdentity(i, "dev grant");
                }
                ApplyCarrierState("dev grant");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " d3gun failed: " + ex.Message);
            }
        }

        // ---- pickup grant ----

        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX",
                BindingFlags.NonPublic | BindingFlags.Instance);

        // Nearest quad record distance (instrumentation for
        // a quad-carrier touch that matched nothing: the
        // carrier was touched but no quad record was within
        // the match gate -- displaced placement class).
        internal static float NearestQuadDist(
            D3Sidecar.SidecarData data, Vector3 pos,
            ItemType itemType)
        {
            float best = float.MaxValue;
            if (data == null)
                return best;
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (rec.Role != "quad" ||
                    !CarrierMatches(rec, itemType))
                    continue;
                float d = Vector3.Distance(pos, rec.Pos);
                if (d < best)
                    best = d;
            }
            return best;
        }

        internal static bool TryGrantPickup(Item item,
            Collider other)
        {
            // Returns true when we own the pickup (original
            // skipped), false to let stock run. Dec 18 2026
            // quad fix: a MATCHED identity pickup is never
            // silently rejected and never handed to stock
            // (stock consumed the carrier as energy). See
            // PickupReach for the shared gate.
            if (item == null)
                return false;
            if (!s_active)
            {
                // Refused/missing sidecar class: if this
                // touch is at a placed identity pickup, say
                // so loudly before stock consumes it.
                try
                {
                    if (!GameplayManager.IsMultiplayer &&
                        GameplayManager.Level != null &&
                        GameplayManager.Level.IsAddOn)
                    {
                        D3Sidecar.SidecarData data =
                            D3Sidecar.Get();
                        D3Sidecar.PickupRecord m = data == null
                            ? null : MatchItem(data, item);
                        if (m != null &&
                            PickupReach.ShouldLog(item))
                            Debug.Log(kTag + " pickup touch " +
                                "role=" + m.Role + " type=" +
                                item.m_type + " at " +
                                PickupReach.Fmt(
                                    item.transform.position) +
                                " but identity core NOT active" +
                                " (sidecar refused/missing?)" +
                                " -- stock will consume it");
                    }
                }
                catch (Exception) { }
                return false;
            }
            D3Sidecar.PickupRecord rec =
                MatchItem(s_data, item);
            if (rec != null)
            {
                float displaced = Vector3.Distance(
                    item.transform.position, rec.Pos);
                if (displaced > kGateRadius &&
                    PickupReach.ShouldLog(item))
                    Debug.Log(kTag + " pickup identity " +
                        "grant role=" + rec.Role +
                        " bound instance displaced " +
                        displaced.ToString("F2") +
                        "m from placed pos (identity " +
                        "travels with the item)");
            }
            if (rec == null)
            {
                float nd = NearestQuadDist(s_data,
                    item.transform.position, item.m_type);
                if (nd != float.MaxValue &&
                    PickupReach.ShouldLog(item))
                    Debug.Log(kTag + " quad-carrier touch " +
                        "type=" + item.m_type + " at " +
                        PickupReach.Fmt(
                            item.transform.position) +
                        " matched NO quad record; nearest " +
                        "quad dist=" + nd.ToString("F2") +
                        " (match gate " + kGateRadius +
                        "m) -- stock stands");
                return false;
            }
            if (rec.Role == "super_laser")
                return false; // LaserPickupUpgrade owns super
            PlayerShip ship = other == null ||
                other.attachedRigidbody == null ? null
                : other.attachedRigidbody
                    .GetComponent<PlayerShip>();
            if (ship == null || ship.c_player == null)
            {
                PickupReach.LogRefuse(kTag, rec.Role, item,
                    other != null ? other.transform.position
                        : item.transform.position,
                    false, false, "no-player-ship");
                return true; // matched: never stock-consume
            }
            Vector3 playerPos = ship.transform.position;
            float dist = Vector3.Distance(playerPos,
                item.transform.position);
            bool reachable = PickupReach.IsReachable(item,
                other);
            int gate = PickupReach.Decide(true, reachable,
                ship.m_dying, dist);
            if (gate == PickupReach.kRefuseLog)
            {
                PickupReach.LogRefuse(kTag, rec.Role, item,
                    playerPos, reachable, ship.m_dying,
                    ship.m_dying ? "dying"
                        : "unreachable-beyond-" +
                          PickupReach.kBypassRadius + "m");
                return true; // item left, stock skipped
            }
            if (!reachable)
                PickupReach.LogBypass(kTag, rec.Role, item,
                    playerPos);
            Player player = ship.c_player;
            bool accepted;
            string hud = null;
            if (rec.Role == "quad")
            {
                accepted = QuadGrantAccepted(s_quad);
                if (accepted)
                {
                    s_quad = true;
                    s_quadCarry = true;
                    hud = "QUAD LASER";
                }
                else
                {
                    // D3: already-have refuses, pickup stays.
                    // D3.STR 639 exact text (was invented
                    // "QUAD LASER ALREADY INSTALLED").
                    D3PickupFull.Show(player,
                        D3PickupFull.kQuadHave);
                    Debug.Log(kTag + " pickup quad REFUSED " +
                        "already-have (item left in place)");
                    return true;
                }
            }
            else if (rec.Role == "gunboy")
            {
                if (s_data.Gunboy == null)
                {
                    PickupReach.LogRefuse(kTag, rec.Role,
                        item, playerPos, reachable, false,
                        "no-gunboy-sidecar-record");
                    return true;
                }
                s_gunboyCount = GunboyGrant(s_gunboyCount,
                    s_data.Gunboy.Cap, s_data.Gunboy.Grant,
                    out accepted);
                if (accepted)
                    hud = "GUNBOY " + s_gunboyCount;
            }
            else if (rec.Role == "player_ammo")
            {
                int idx = rec.PlayerWeaponIndex;
                D3Sidecar.PlayerWeaponRecord gun =
                    Record(s_data, idx);
                int pool = AmmoDecision(s_ammo[idx],
                    gun != null ? gun.MaxAmmo : 0,
                    Math.Max(0, rec.D3AmmoCount), out accepted);
                if (accepted)
                {
                    s_ammo[idx] = pool;
                    hud = (gun != null ? gun.Name : "AMMO") +
                        " AMMO " + pool;
                }
            }
            else // player_gun
            {
                int idx = rec.PlayerWeaponIndex;
                D3Sidecar.PlayerWeaponRecord gun =
                    Record(s_data, idx);
                if (gun == null)
                {
                    PickupReach.LogRefuse(kTag, rec.Role,
                        item, playerPos, reachable, false,
                        "no-weapon-record-idx-" + idx);
                    return true;
                }
                bool wasOwned = s_owned[idx];
                float energyGrant;
                int pool = GrantDecision(wasOwned, s_ammo[idx],
                    gun.MaxAmmo, Math.Max(0, rec.D3AmmoCount),
                    out accepted, out energyGrant);
                if (!accepted)
                {
                    Debug.Log(kTag + " pickup " + rec.Role +
                        " idx=" + idx + " REFUSED full " +
                        "(item left in place)");
                    D3PickupFull.Show(player,
                        D3PickupFull.PrimaryMessage(idx));
                    return true; // full: leave item, skip stock
                }
                s_ammo[idx] = pool;
                s_owned[idx] = true;
                if (energyGrant > 0f)
                    player.AddEnergy(energyGrant);
                hud = gun.Name.ToUpperInvariant() +
                    (wasOwned ? " AMMO " + pool : " ACQUIRED");
                float energy = (float)player.m_energy;
                if (!wasOwned && AutoSelect(idx, s_selected,
                        CanFireIndex(s_selected, energy)))
                    SelectIdentity(idx, "auto-select");
            }
            if (!accepted)
            {
                Debug.Log(kTag + " pickup " + rec.Role +
                    " REFUSED full/at-cap (item left in " +
                    "place)");
                // D3 full/at-cap HUD text: ammo pickups
                // share the gun's full message, GunBoy has
                // its own (D3.STR 656, D3PickupFull).
                D3PickupFull.Show(player,
                    rec.Role == "gunboy"
                        ? D3PickupFull.kGunboyFull
                        : D3PickupFull.PrimaryMessage(
                            rec.PlayerWeaponIndex));
                return true;
            }
            // Stock pickup tail (LaserPickupUpgrade template).
            if (Robot.m_guidebot_powerup_goal == ItemType.NUM ||
                item.m_type == Robot.m_guidebot_powerup_goal)
                Robot.m_player_picked_up_guidebot_powerup = true;
            player.AddXP(1);
            if (item.m_secret)
                player.AddXP(2);
            GameplayManager.AddStatsPowerup(item.m_type,
                item.m_secret);
            s_playItemPickupFX.Invoke(item,
                new object[] { player });
            foreach (ScriptBase script in item.triggered_on_pickup)
                script.SendMessage("ActivateScriptLink", null,
                    SendMessageOptions.DontRequireReceiver);
            if (item.m_spawn_point > -1 &&
                item.m_spawn_point < Item.HasLiveItem.Length)
                Item.HasLiveItem[item.m_spawn_point] = false;
            RobotManager.RemoveItemFromList(item);
            UnityEngine.Object.Destroy(item.c_go);
            ApplyCarrierState("pickup");
            if (hud != null)
                player.CallTargetAddHUDMessage(
                    player.connectionToClient, hud, -1,
                    priority: false);
            Debug.Log(kTag + " pickup " + rec.Role + " idx=" +
                rec.PlayerWeaponIndex + " owned=[" + OwnedList() +
                "] selected=" + s_selected + " quad=" + s_quad);
            return true;
        }

        // ---- fire consumers (Vauss 1, Napalm 2, Plasma 3) ----

        internal static bool TryFire(PlayerShip ship)
        {
            if (!s_active || ship == null ||
                ship.c_player == null)
                return false;
            switch (s_selected)
            {
                case 0:
                case 5:
                    // Laser/Super Laser: D3 gunpoint spawn
                    // geometry when the sidecar carries it;
                    // older sidecar = stock non-quad fire +
                    // muzzle-mapped quad, exactly as before.
                    return TryFireLaser(ship);
                case 1: return TryFireVauss(ship);
                case 2:
                    return TryFireVolley(ship, 2,
                        ProjPrefab.proj_reflex,
                        "TmpMicrowaveloop6_loop", null);
                case 3: return TryFirePlasma(ship);
                case 4:
                    // THUNDERBOLT fires on release; hold was
                    // tracked in Tick.
                    return TryFireFusion(ship);
                case 6:
                    // LANCER JustPressed semi-auto: own the
                    // press (zoom hold), fire on release in
                    // Tick. Never a stock shot.
                    BeginHold("MDzoomtestB",
                        Record(s_data, 6) != null
                            ? Record(s_data, 6)
                                .FiringSoundVolume : 1f);
                    return true;
                case 7: return TryFireNapalm(ship);
                case 8:
                    // CRUSHER JustPressed: first volley now,
                    // Tick continues while held.
                    BeginHold(null);
                    return TryFireVolley(ship, 8,
                        ProjPrefab.proj_shotgun,
                        "WpnEMDDTrigger_loop", "new22");
                case 9:
                    BeginHold(null);
                    return true;
                default: return false;
            }
        }

        private static bool OwnCadence(PlayerShip ship)
        {
            return ship.m_refire_time > 0f ||
                ship.c_player.m_spectator;
        }

        private static void FireBolt(PlayerShip ship,
            ProjPrefab prefab, Transform muzzle, Quaternion rot,
            int identity, bool noSound, int slot)
        {
            FireBolt(ship, prefab, muzzle, rot, identity,
                noSound, slot, WeaponUnlock.LEVEL_0);
        }

        private static void FireBolt(PlayerShip ship,
            ProjPrefab prefab, Transform muzzle, Quaternion rot,
            int identity, bool noSound, int slot,
            WeaponUnlock upgrade)
        {
            s_pendingIdentity = identity;
            try
            {
                ProjectileManager.PlayerFire(ship.c_player,
                    prefab, muzzle.position, rot, 0f,
                    upgrade, noSound, slot);
            }
            finally
            {
                s_pendingIdentity = -1;
            }
        }

        private static void FireBoltAt(PlayerShip ship,
            ProjPrefab prefab, Vector3 pos, Quaternion rot,
            int identity, bool noSound, int slot,
            WeaponUnlock upgrade, bool spacingOnly)
        {
            s_pendingIdentity = identity;
            s_pendingSpacingOnly = spacingOnly;
            try
            {
                ProjectileManager.PlayerFire(ship.c_player,
                    prefab, pos, rot, 0f, upgrade, noSound,
                    slot);
            }
            finally
            {
                s_pendingIdentity = -1;
                s_pendingSpacingOnly = false;
            }
        }

        // Fire one bolt from a D3 ship gunpoint (Dec 20 2026
        // quad spacing). D3 truth (robotfire.cpp
        // WBFireBattery + WeaponFire.cpp FireWeaponFromObject
        // / WeaponCalcGun): mask bit b spawns at model
        // gunpoint WBAT gp_index[b], direction = that
        // gunpoint's GPNT normal (no WBF_FIRE_FVEC on these
        // batteries), so bolts fly parallel and spacing is
        // constant downrange -- no convergence. Geometry
        // rides the sidecar (player_ship_gunpoints, metres
        // ship-local); absent/malformed = stock muzzle
        // fallback whole, the pre-fix behaviour.
        private static void FireFromGunpoint(PlayerShip ship,
            ProjPrefab prefab, int maskBit, Quaternion shipRot,
            int identity, bool noSound, int slot,
            WeaponUnlock upgrade, bool spacingOnly,
            float spreadDeg)
        {
            D3Sidecar.PlayerShipGunpointsRecord gps =
                s_data == null ? null
                    : s_data.PlayerShipGunpoints;
            int gp;
            if (gps != null &&
                GunpointForBit(gps.MaskBitGunpoint, maskBit,
                    out gp) &&
                gp < gps.PointsM.Length)
            {
                float[] pm = gps.PointsM[gp];
                float[] nm = gps.Normals[gp];
                Vector3 pos = ship.c_transform.position +
                    shipRot * new Vector3(pm[0], pm[1], pm[2]);
                Quaternion rot = shipRot *
                    Quaternion.LookRotation(
                        new Vector3(nm[0], nm[1], nm[2]),
                        Vector3.up);
                if (spreadDeg > 0f)
                    rot = Spread(rot, spreadDeg);
                FireBoltAt(ship, prefab, pos, rot, identity,
                    noSound, slot, upgrade, spacingOnly);
                return;
            }
            Quaternion fallbackRot = spreadDeg > 0f
                ? Spread(shipRot, spreadDeg) : shipRot;
            FireBolt(ship, prefab,
                MuzzleForGunpoint(ship, maskBit), fallbackRot,
                identity, noSound, slot, upgrade);
        }

        private static Transform MuzzleForGunpoint(
            PlayerShip ship, int gunpoint)
        {
            // Stock-muzzle FALLBACK for older sidecars with
            // no player_ship_gunpoints section (Dec 20 2026):
            // gp0 centre, gp1 right, gp2 left, gp3 right2,
            // gp4 left2. right2/left2 are the missile
            // launchers (upper/behind) -- the quad-spacing
            // bug -- so this path must never run when the
            // sidecar carries real gunpoint geometry.
            switch (gunpoint)
            {
                case 1: return ship.m_muzzle_right;
                case 2: return ship.m_muzzle_left;
                case 3: return ship.m_muzzle_right2;
                case 4: return ship.m_muzzle_left2;
                default: return ship.m_muzzle_center;
            }
        }

        private static void BeginHold(string startClip,
            float volume = 1f)
        {
            if (s_holding)
                return;
            s_holding = true;
            s_holdStart = Time.time;
            if (startClip != null)
                PlayOneShot(startClip, "stock cue", volume);
        }

        // Per-gunpoint import_volume with the older-sidecar
        // default (1) when the array is absent/short.
        private static float PerGpVolume(
            D3Sidecar.PlayerWeaponRecord rec, int gp)
        {
            if (rec == null ||
                rec.PerGunpointSoundVolumes == null ||
                gp < 0 ||
                gp >= rec.PerGunpointSoundVolumes.Length)
                return 1f;
            return rec.PerGunpointSoundVolumes[gp];
        }

        internal static bool TryFireVauss(PlayerShip ship)
        {
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 1);
            if (rec == null)
                return false;
            if (OwnCadence(ship))
                return true; // own the cadence, skip stock
            int cost = (int)Math.Ceiling(rec.AmmoUsage);
            if (s_ammo[1] < cost)
            {
                ship.m_refire_time = 0.5f;
                StopLoop();
                Debug.Log(kTag + " Vauss dry (ammo " + s_ammo[1] +
                    "); selecting Laser");
                SelectIdentity(FallbackIdentity(s_owned),
                    "vauss dry");
                return true;
            }
            s_ammo[1] -= cost;
            float wait = rec.Waits.Length > 0 ? rec.Waits[0] : 0.1f;
            bool loop = PlayLoop("MicrowaveSQ_loop",
                "stock DRILLER cue", wait,
                rec.FiringSoundVolume);
            // Masks [4,2] alternate gunpoints (bit2 then
            // bit1); spawn at the D3 gunpoint for the bit.
            int step = rec.Masks.Length > 0
                ? s_vaussStep % rec.Masks.Length : 0;
            int mask = rec.Masks.Length > 0
                ? rec.Masks[step] : 4;
            int bit = 1;
            for (int b = 0; b < 8; b++)
                if ((mask & (1 << b)) != 0) { bit = b; break; }
            s_vaussStep++;
            FireFromGunpoint(ship, ProjPrefab.proj_driller,
                bit, ship.c_transform.localRotation, 1, loop,
                s_vaussStep % 2, WeaponUnlock.LEVEL_0, false,
                0f);
            ship.m_refire_time += wait;
            ship.c_player.PlayCameraShake(
                CameraShakeType.FIRE_DRILLER, 0.7f, 0.7f);
            SyncStockAmmo(ship.c_player);
            return true;
        }

        // Napalm: mask 6 = two spray bolts per volley, 0.15 s,
        // 7 ammo/volley (tenths HUD), 34 m/s, 0.6 s life
        // (~20 m stream), generic 4/bolt + burn (tracker
        // above). Spread is named tuning: D3 spray spread is
        // visual (DoSprayEffect); 2.5 deg cone keeps the
        // stream coherent at stream range, flight-tunable.
        private const float kNapalmSpreadDeg = 2.5f;

        internal static bool TryFireNapalm(PlayerShip ship)
        {
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 7);
            if (rec == null)
                return false;
            if (OwnCadence(ship))
                return true;
            int cost = (int)Math.Ceiling(rec.AmmoUsage);
            if (s_ammo[7] < cost)
            {
                ship.m_refire_time = 0.5f;
                StopLoop();
                Debug.Log(kTag + " Napalm dry (ammo " + s_ammo[7] +
                    "); selecting Laser");
                SelectIdentity(FallbackIdentity(s_owned),
                    "napalm dry");
                return true;
            }
            s_ammo[7] -= cost;
            float wait = rec.Waits.Length > 0 ? rec.Waits[0] : 0.15f;
            bool loop = PlayLoop("DragonNapalm3_loop",
                "stock FLAK cue", wait,
                rec.FiringSoundVolume);
            Quaternion rot = ship.c_transform.localRotation;
            FireFromGunpoint(ship, ProjPrefab.proj_flak_cannon,
                1, rot, 7, true, 0, WeaponUnlock.LEVEL_0,
                false, kNapalmSpreadDeg);
            FireFromGunpoint(ship, ProjPrefab.proj_flak_cannon,
                2, rot, 7, loop, 1, WeaponUnlock.LEVEL_0,
                false, kNapalmSpreadDeg);
            ship.m_refire_time += wait;
            // Continuous spray (D3 DoSprayEffect): emitters
            // at both D3 gunpoints, refreshed per volley,
            // emitting per frame between volleys.
            try
            {
                float spd = rec.AppliedSpeedMps > 0f
                    ? rec.AppliedSpeedMps : rec.SpeedMps;
                float life = rec.AppliedLifeS > 0f
                    ? rec.AppliedLifeS : rec.LifeS;
                float dia = rec.VisualDiameterM > 0f
                    ? rec.VisualDiameterM : 0.8f;
                D3Sidecar.PlayerShipGunpointsRecord gps =
                    s_data == null ? null
                        : s_data.PlayerShipGunpoints;
                foreach (int bit in new[] { 1, 2 })
                {
                    int gp;
                    Vector3 localPos = Vector3.zero;
                    Vector3 localDir = Vector3.forward;
                    if (gps != null && GunpointForBit(
                            gps.MaskBitGunpoint, bit,
                            out gp) &&
                        gp < gps.PointsM.Length)
                    {
                        float[] pm = gps.PointsM[gp];
                        float[] nm = gps.Normals[gp];
                        localPos = new Vector3(
                            pm[0], pm[1], pm[2]);
                        localDir = new Vector3(
                            nm[0], nm[1], nm[2]);
                    }
                    NapalmStream.NoteFiring(
                        ship.c_transform, localPos,
                        localDir, wait + 0.05f, spd, life,
                        dia, true);
                }
                // No self-splash ignition (Dec 22 2026):
                // the old unmasked 2.5 m forward raycast
                // ignited Jason on the trigger pull (log:
                // own splash at 0.7 m, L3 cave) -- any
                // collider ahead counted as wall splash.
                // D3 Napalm impact_size=0: no blast, no
                // splash radius, no firing-time self-burn.
                // Bot flames, burning-object contact and
                // environmental fire still burn the player
                // through their own paths.
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " napalm spray failed " +
                    "(fail open): " + ex.Message);
            }
            ship.c_player.PlayCameraShake(
                CameraShakeType.FIRE_FLAK, 0.6f, 1f);
            SyncStockAmmo(ship.c_player);
            return true;
        }

        // Plasma: mask 6 = two bolts, 0.15 s, 0.1 energy/volley
        // (UseEnergy applies the stock upgrade scalar -- named
        // approximation, same economy path as stock guns),
        // 34 m/s, 5 s life, generic 9/bolt. Energy dry holds
        // the identity (no energy regen in D3; slice 3
        // economy), unlike ammo guns.
        internal static bool TryFirePlasma(PlayerShip ship)
        {
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 3);
            if (rec == null)
                return false;
            if (OwnCadence(ship))
                return true;
            float energy = (float)ship.c_player.m_energy;
            if (!EnergyDecision(energy, rec.EnergyUsage))
            {
                ship.m_refire_time = 0.25f;
                if (!s_plasmaDryLogged)
                {
                    s_plasmaDryLogged = true;
                    Debug.Log(kTag + " Plasma energy dry (" +
                        energy + "); holding identity");
                }
                return true;
            }
            s_plasmaDryLogged = false;
            ship.c_player.UseEnergy(rec.EnergyUsage);
            float wait = rec.Waits.Length > 0 ? rec.Waits[0] : 0.15f;
            bool shot = PlayOneShot("Lazor1HitB",
                "stock CYCLONE cue", PerGpVolume(rec, 0));
            Quaternion rot = ship.c_transform.localRotation;
            FireFromGunpoint(ship, ProjPrefab.proj_vortex,
                1, rot, 3, true, 0, WeaponUnlock.LEVEL_0,
                false, 0f);
            FireFromGunpoint(ship, ProjPrefab.proj_vortex,
                2, rot, 3, shot, 1, WeaponUnlock.LEVEL_0,
                false, 0f);
            ship.m_refire_time += wait;
            ship.c_player.PlayCameraShake(
                CameraShakeType.FIRE_CYCLONE, 0.8f, 0.8f);
            return true;
        }

        private static Quaternion Spread(Quaternion rot,
            float degrees)
        {
            Vector3 axis = UnityEngine.Random.onUnitSphere;
            float angle = UnityEngine.Random.Range(0f, degrees);
            return rot * Quaternion.AngleAxis(angle, axis);
        }


        // Pipeline gate 5 light (Dec 14): colour = page
        // light_rgb, range = light_dist*0.2, intensity 0.5.
        // Carriers with no light (driller/flak/shotgun) keep
        // none -- named approximation, no pooled Light added.
        private static void ApplyWeaponLight(Projectile proj,
            Color color, float rangeM)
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
            proj.c_light.color = color;
            if (rangeM > 0f)
                proj.c_light.range = rangeM;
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

        internal static void ApplyShot(Projectile proj,
            GameObject owner, ProjTeam team)
        {
            if (proj == null)
                return;
            // Non-quad laser spacing-only ownership (Dec 20
            // 2026): spawn moved to the D3 gunpoints, but
            // speed/life/visual/light stay stock exactly as
            // flight-proven -- damage patch only, same value
            // the no-pending-identity path below applies.
            if (s_pendingSpacingOnly &&
                s_pendingIdentity >= 0 &&
                team == ProjTeam.PLAYER &&
                proj.m_type == ProjPrefab.proj_impulse)
            {
                HideGunVisual(proj);
                RestoreOrigLight(proj);
                D3Sidecar.PlayerWeaponRecord laserRec =
                    Record(s_data, s_pendingIdentity);
                if (laserRec != null)
                {
                    SetPrivateFloat(proj, "m_damage",
                        laserRec.GenericDamage *
                        laserRec.DamageFactor);
                    // Dec 29 triage: D3 bolt speed/life
                    // (Laser 45, Super 50 m/s), not stock
                    // IMPULSE 35.
                    if (laserRec.AppliedLifeS > 0f)
                        SetPrivateFloat(proj, "m_lifetime",
                            laserRec.AppliedLifeS);
                    if (laserRec.AppliedSpeedMps > 0f &&
                        proj.c_rigidbody != null &&
                        proj.c_rigidbody.velocity
                            .sqrMagnitude > 0.0001f)
                        proj.c_rigidbody.velocity =
                            proj.c_rigidbody.velocity
                                .normalized *
                            laserRec.AppliedSpeedMps;
                }
                return;
            }
            // Pool restore first: a slot wearing our gun
            // visual reused by stock/bot/other fire sheds it
            // on every Fire, before any early return.
            if ((s_pendingIdentity < 0 && !s_pendingGunboy) ||
                team != ProjTeam.PLAYER)
            {
                HideGunVisual(proj);
                RestoreOrigLight(proj);
                // Non-quad Laser/Super Laser damage (Dec 16
                // 2026 evening): stock fire never reaches
                // the identity path, so m_damage stayed the
                // stock IMPULSE 13. Patch damage ONLY --
                // visual/sound/cadence/speed/life untouched.
                // proj_impulse + laser identity selected +
                // bound D3 level is the exact gate; missile
                // submunitions are other prefabs, and the
                // secondaries postfix (priority 500, runs
                // after this 510) overwrites m_damage for
                // real missile shots regardless.
                if (s_active && team == ProjTeam.PLAYER &&
                    (s_selected == 0 || s_selected == 5) &&
                    proj.m_type == ProjPrefab.proj_impulse)
                {
                    D3Sidecar.PlayerWeaponRecord laser =
                        Record(s_data, s_selected);
                    if (laser != null)
                    {
                        SetPrivateFloat(proj, "m_damage",
                            laser.GenericDamage *
                            laser.DamageFactor);
                        if (laser.AppliedLifeS > 0f)
                            SetPrivateFloat(proj,
                                "m_lifetime",
                                laser.AppliedLifeS);
                        if (laser.AppliedSpeedMps > 0f &&
                            proj.c_rigidbody != null &&
                            proj.c_rigidbody.velocity
                                .sqrMagnitude > 0.0001f)
                            proj.c_rigidbody.velocity =
                                proj.c_rigidbody.velocity
                                    .normalized *
                                laser.AppliedSpeedMps;
                        if (!s_laserDamageLogged)
                        {
                            s_laserDamageLogged = true;
                            Debug.Log(kTag +
                                " non-quad laser damage " +
                                "patched raw_damage=" +
                                (laser.GenericDamage *
                                 laser.DamageFactor) +
                                " identity=" + s_selected);
                        }
                    }
                }
                return;
            }
            if (s_pendingGunboy)
            {
                D3Sidecar.GunboyRecord gb = s_data == null
                    ? null : s_data.Gunboy;
                if (gb == null)
                    return;
                SetPrivateFloat(proj, "m_damage",
                    gb.GenericDamage * gb.DamageFactor);
                SetPrivateFloat(proj, "m_lifetime", gb.LifeS);
                // Hit attribution (Dec 22 2026): register the
                // exact bolt instance so D3Countermeasures
                // can log gunboy hits from ProcessCollision
                // (weapon+owner alone cannot: MassDriver also
                // fires proj_beam as the player).
                D3Countermeasures.NoteGunboyBolt(proj,
                    gb.GenericDamage * gb.DamageFactor);
                if (gb.AppliedSpeedMps > 0f &&
                    proj.c_rigidbody != null &&
                    proj.c_rigidbody.velocity.sqrMagnitude >
                        0.0001f)
                    proj.c_rigidbody.velocity =
                        proj.c_rigidbody.velocity.normalized *
                        gb.AppliedSpeedMps;
                // Gunboy fires RedLaser.OOF (robot lazer
                // page): graft the true red bolt, hide the
                // stock beam core, red gate-5 light (dist 15
                // = 3 m). Missing poc set fails open stock.
                ApplyMeshVisual(proj, "laser_red");
                ApplyWeaponLight(proj,
                    new Color(1f, 0f, 0f, 1f), 3.0f);
                return;
            }
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_pendingIdentity);
            if (rec == null)
                return;
            SetPrivateFloat(proj, "m_damage",
                rec.GenericDamage * rec.DamageFactor *
                s_pendingScalar);
            if (rec.HasHoming)
            {
                // D3 homing consumer (Dec 20 2026): EMD
                // turn is full_rotthrust 4000 angle
                // units/s = 22 deg/s, not stock strength
                // 2.0 (= 240 deg/s at 120 Hz fixed).
                proj.m_lockon_sound = !rec.HomingSilent;
                D3Homing.Track(proj, rec.Name,
                    rec.HomingFovDot,
                    rec.HomingMaxDistM,
                    rec.HomingThrustTimeS,
                    rec.AppliedSpeedMps > 0f
                        ? rec.AppliedSpeedMps
                        : rec.SpeedMps,
                    rec.PhysFullRotthrust,
                    rec.PhysRotdrag,
                    rec.PhysMass,
                    rec.PhysDrag,
                    rec.PhysFullThrust);
            }
            else if (proj.m_homing_strength > 0f)
            {
                proj.m_homing_strength = 0f;
                SetPrivateFloat(proj, "m_homing_cur_strength",
                    0f);
            }
            ApplyGunVisual(proj, s_pendingIdentity, rec);
            if (KillCarrierTrail(s_pendingIdentity))
            {
                D3MissileTrail.KillTrails(proj);
                if (s_trailKillLogged.Add(s_pendingIdentity))
                    Debug.Log(kTag + " " + rec.Name +
                        " carrier trail killed" +
                        " (D3 tracer only, no stock" +
                        " green/purple trail)");
            }
            ApplyWeaponLight(proj, rec.LightColor,
                rec.LightRangeM);
            if (rec.AppliedLifeS > 0f)
                SetPrivateFloat(proj, "m_lifetime",
                    rec.AppliedLifeS);
            if (rec.AppliedSpeedMps > 0f &&
                proj.c_rigidbody != null)
            {
                Vector3 vel = proj.c_rigidbody.velocity;
                if (vel.sqrMagnitude > 0.0001f)
                    proj.c_rigidbody.velocity =
                        vel.normalized * rec.AppliedSpeedMps;
            }
        }

        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        private static void SetPrivateFloat(object obj, string name,
            float value)
        {
            try
            {
                FieldInfo f;
                if (!s_fieldCache.TryGetValue(name, out f))
                {
                    f = obj.GetType().GetField(name,
                        BindingFlags.NonPublic |
                        BindingFlags.Public |
                        BindingFlags.Instance);
                    s_fieldCache[name] = f;
                }
                if (f != null)
                    f.SetValue(obj, value);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SetPrivateFloat " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // ---- rest guns (Dec 14) ----

        private static bool EnergyDry(PlayerShip ship,
            D3Sidecar.PlayerWeaponRecord rec, int identity)
        {
            float energy = (float)ship.c_player.m_energy;
            if (EnergyDecision(energy, rec.EnergyUsage))
            {
                s_dryLogged.Remove(identity);
                return false;
            }
            ship.m_refire_time = 0.25f;
            StopLoop();
            if (s_dryLogged.Add(identity))
                Debug.Log(kTag + " " + rec.Name +
                    " energy dry (" + energy +
                    "); holding identity");
            return true;
        }

        // Generic mask-step volley: Microwave (2, REFLEX
        // repeat) and EMD (8, CRUSHER + Tick hold). Bolts =
        // mask bits at mapped muzzles; wait = this step's
        // battery wait; energy once per volley (UseEnergy
        // upgrade scalar = named approximation).
        internal static bool TryFireVolley(PlayerShip ship,
            int identity, ProjPrefab prefab, string loopClip,
            string shotClip)
        {
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, identity);
            if (rec == null)
                return false;
            if (OwnCadence(ship))
                return true;
            if (EnergyDry(ship, rec, identity))
                return true;
            ship.c_player.UseEnergy(rec.EnergyUsage);
            int step = rec.Masks.Length > 0
                ? s_step[identity] % rec.Masks.Length : 0;
            int mask = rec.Masks.Length > 0 ? rec.Masks[step] : 6;
            float wait = rec.Waits.Length > step
                ? rec.Waits[step] : 0.1f;
            bool loop = loopClip != null && PlayLoop(loopClip,
                "stock cue", Math.Max(wait, 0.2f),
                rec.FiringSoundVolume);
            bool shot = shotClip != null &&
                PlayOneShot(shotClip, "stock cue",
                    PerGpVolume(rec, 1));
            Quaternion rot = ship.c_transform.localRotation;
            int slot = 0;
            for (int gp = 0; gp < 8; gp++)
            {
                if ((mask & (1 << gp)) == 0)
                    continue;
                FireFromGunpoint(ship, prefab, gp, rot,
                    identity, loop || shot, slot++,
                    WeaponUnlock.LEVEL_0, false, 0f);
            }
            s_step[identity]++;
            ship.m_refire_time += wait;
            ship.c_player.PlayCameraShake(
                identity == 8 ? CameraShakeType.FIRE_CRUSHER
                    : CameraShakeType.FIRE_REFLEX, 0.6f, 0.6f);
            return true;
        }

        // Fusion: charge in Tick, fire on release (stock
        // THUNDERBOLT MaybeFireWeapon release call, or Tick
        // release edge -- first one wins, holding flag
        // guards the double). Damage scalar from hold time;
        // energy once on release (D3 deducts on release).
        internal static bool TryFireFusion(PlayerShip ship)
        {
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 4);
            if (rec == null)
                return false;
            float hold = s_holding
                ? Time.time - s_holdStart : 0f;
            s_holding = false;
            StopLoop();
            ship.m_thunder_power = 0f;
            if (OwnCadence(ship))
                return true;
            if (EnergyDry(ship, rec, 4))
                return true;
            ship.c_player.UseEnergy(rec.EnergyUsage);
            float scalar = FusionScalar(hold,
                rec.ChargeRampTimeS, rec.ChargeRampMult,
                rec.ChargeScalarCap);
            bool shot = PlayOneShot("FUSionBLAST",
                "stock THUNDERBOLT cue",
                rec.ReleaseSoundVolume);
            Quaternion rot = ship.c_transform.localRotation;
            int mask = rec.Masks.Length > 0 ? rec.Masks[0] : 6;
            s_pendingScalar = scalar;
            try
            {
                int slot = 0;
                for (int gp = 0; gp < 8; gp++)
                {
                    if ((mask & (1 << gp)) == 0)
                        continue;
                    FireFromGunpoint(ship,
                        ProjPrefab.proj_thunderbolt, gp, rot, 4,
                        shot, slot++, WeaponUnlock.LEVEL_0,
                        false, 0f);
                }
            }
            finally
            {
                s_pendingScalar = 1f;
            }
            float wait = rec.Waits.Length > 0 ? rec.Waits[0]
                : 0.66f;
            ship.m_refire_time += wait;
            ship.c_player.PlayCameraShake(
                CameraShakeType.FIRE_THUNDER,
                Math.Min(1.5f, 0.6f + 0.3f * scalar), 1f);
            Debug.Log(kTag + " Fusion release hold=" +
                hold.ToString("0.00") + " scalar=" +
                scalar.ToString("0.00"));
            return true;
        }

        // MassDriver release fire (Tick edge): single centre
        // bolt, 1 ammo, recoil shake. Zoom FOV in Tick.
        private static void FireMassDriver(PlayerShip ship)
        {
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 6);
            if (rec == null)
                return;
            if (ship.m_refire_time > 0f)
                return;
            int cost = Math.Max(1,
                (int)Math.Ceiling(rec.AmmoUsage));
            if (s_ammo[6] < cost)
            {
                ship.m_refire_time = 0.5f;
                Debug.Log(kTag + " MassDriver dry (ammo " +
                    s_ammo[6] + "); selecting Laser");
                SelectIdentity(FallbackIdentity(s_owned),
                    "massdriver dry");
                return;
            }
            s_ammo[6] -= cost;
            bool shot = PlayOneShot("MDfireB",
                "stock LANCER cue", rec.ReleaseSoundVolume);
            FireFromGunpoint(ship, ProjPrefab.proj_beam, 0,
                ship.c_transform.localRotation, 6, shot, 0,
                WeaponUnlock.LEVEL_0, false, 0f);
            float wait = rec.Waits.Length > 0 ? rec.Waits[0]
                : 1.5f;
            ship.m_refire_time += wait;
            // D3 recoil_force 1500 + zoom shake: named tuning
            // conversion to stock shake (no force-unit map).
            ship.c_player.PlayCameraShake(
                CameraShakeType.FIRE_LANCER, 1.2f, 1f);
            SyncStockAmmo(ship.c_player);
        }

        // Laser/Super Laser fire (Dec 20 2026 quad spacing).
        // Spawn geometry is D3-true when the sidecar carries
        // player_ship_gunpoints: normal mask 6 = inner pair
        // gp1/gp2, quad mask 30 adds outer pair gp3/gp4
        // (lower + forward), all normals +Z so bolts fly
        // parallel, spacing constant downrange (D3 has no
        // convergence here). Older sidecar: non-quad stock
        // fire stands, quad keeps the muzzle-mapped pattern.
        // Economy/speed preserved per mode: non-quad keeps
        // stock IMPULSE energy/wait/speed (spacing-only
        // ownership, damage patched in ApplyShot); quad
        // keeps the Dec 14 consumer (D3 energy x2, wait
        // x1.25 with additive rapidfire, D3 bolt speed/life
        // via the pending-identity path).
        private const float kStockImpulseEnergy = 0.4f;

        internal static bool TryFireLaser(PlayerShip ship)
        {
            D3Sidecar.PlayerShipGunpointsRecord gps =
                s_data == null ? null
                    : s_data.PlayerShipGunpoints;
            if (gps == null)
                return s_quad && TryFireQuadFallback(ship);
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null)
                return false;
            int mask = LaserMask(s_quad,
                rec.Masks.Length > 0 ? rec.Masks[0] : 6,
                rec.QuadMask);
            if (mask <= 0)
                return false;
            if (OwnCadence(ship))
                return true;
            float cost = LaserEnergyCost(rec.EnergyUsage,
                s_quad, rec.QuadAmmoScalar);
            float energy = (float)ship.c_player.m_energy;
            if (!EnergyDecision(energy, cost))
            {
                ship.m_refire_time = 0.25f;
                if (s_dryLogged.Add(s_selected))
                    Debug.Log(kTag + " Laser energy dry (" +
                        energy + "); holding identity");
                return true;
            }
            s_dryLogged.Remove(s_selected);
            ship.c_player.UseEnergy(cost);
            Quaternion rot = ship.c_transform.localRotation;
            WeaponUnlock upgrade =
                LaserTierForIdentity(s_selected) == 1
                    ? WeaponUnlock.LEVEL_1
                    : WeaponUnlock.LEVEL_0;
            int slot = 0;
            for (int bit = 0; bit < 8; bit++)
            {
                if ((mask & (1 << bit)) == 0)
                    continue;
                // Stock non-quad slot/sound shape: gp1 slot
                // 0 silent, gp2 slot 2 sounding. Quad keeps
                // sequential slots, all sounding (Dec 14).
                int boltSlot = s_quad ? slot++
                    : (bit == 1 ? 0 : 2);
                bool noSound = !s_quad && bit == 1;
                FireFromGunpoint(ship,
                    ProjPrefab.proj_impulse, bit, rot,
                    s_selected, noSound, boltSlot, upgrade,
                    !s_quad, 0f);
            }
            float baseWait = rec.Waits.Length > 0
                ? rec.Waits[0] : 0.25f;
            ship.m_refire_time += s_quad
                ? QuadWait(baseWait, rec.QuadWaitScalar,
                    D3Rapidfire.IsActive,
                    D3Rapidfire.kRechargeScalar)
                : baseWait;
            if (s_quad)
                ship.c_player.PlayCameraShake(
                    CameraShakeType.FIRE_IMPULSE, 0.8f, 0.8f);
            else
                ship.c_player.PlayCameraShake(
                    CameraShakeType.FIRE_IMPULSE, 1f, 1f);
            if (!s_gunpointPatternLogged)
            {
                s_gunpointPatternLogged = true;
                Debug.Log(kTag + " laser gunpoint pattern" +
                    " identity=" + s_selected + " quad=" +
                    s_quad + " mask=" + mask + " ship=" +
                    gps.Ship + " model=" + gps.Model);
            }
            return true;
        }

        // Pre-Dec-20 quad pattern, kept ONLY as the older-
        // sidecar fallback (no player_ship_gunpoints):
        // 4 impulse bolts at quad-mask stock muzzles.
        internal static bool TryFireQuadFallback(
            PlayerShip ship)
        {
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null || rec.QuadMask <= 0)
                return false;
            if (OwnCadence(ship))
                return true;
            float cost = QuadCost(rec.EnergyUsage, true,
                rec.QuadAmmoScalar);
            float energy = (float)ship.c_player.m_energy;
            if (!EnergyDecision(energy, cost))
            {
                ship.m_refire_time = 0.25f;
                if (s_dryLogged.Add(s_selected))
                    Debug.Log(kTag + " Quad energy dry (" +
                        energy + "); holding identity");
                return true;
            }
            s_dryLogged.Remove(s_selected);
            ship.c_player.UseEnergy(cost);
            Quaternion rot = ship.c_transform.localRotation;
            WeaponUnlock upgrade =
                LaserTierForIdentity(s_selected) == 1
                    ? WeaponUnlock.LEVEL_1
                    : WeaponUnlock.LEVEL_0;
            int slot = 0;
            for (int gp = 0; gp < 8; gp++)
            {
                if ((rec.QuadMask & (1 << gp)) == 0)
                    continue;
                FireBolt(ship, ProjPrefab.proj_impulse,
                    MuzzleForGunpoint(ship, gp), rot, s_selected,
                    false, slot++, upgrade);
            }
            float wait = QuadWait(
                rec.Waits.Length > 0 ? rec.Waits[0] : 0.25f,
                rec.QuadWaitScalar, D3Rapidfire.IsActive,
                D3Rapidfire.kRechargeScalar);
            ship.m_refire_time += wait;
            ship.c_player.PlayCameraShake(
                CameraShakeType.FIRE_IMPULSE, 0.8f, 0.8f);
            return true;
        }

        private static void RestoreZoom()
        {
            Player player = GameManager.m_local_player;
            if (player != null && player.c_player_ship != null &&
                player.c_player_ship.c_viewer != null &&
                player.c_player_ship.c_viewer.c_camera != null)
                player.c_player_ship.c_viewer.c_camera
                    .fieldOfView = Viewer.SCREEN_FOV;
            s_zoomRestoreAt = 0f;
        }

        private static void StopOmega(bool releaseSound)
        {
            if (s_omegaFiring && releaseSound)
                PlayOneShot("WpnOmegaRelease",
                    "stock CRUSHER cue",
                    Record(s_data, 9) != null
                        ? Record(s_data, 9)
                            .ReleaseSoundVolume : 1f);
            s_omegaFiring = false;
            if (s_arcGo != null)
                s_arcGo.SetActive(false);
        }

        // Tick driver for hold-shaped consumers. Trigger
        // state from Controls (stock ProcessFiringControls
        // input source).
        private static void TickRestGuns()
        {
            Player player = GameManager.m_local_player;
            PlayerShip ship = player == null ? null
                : player.c_player_ship;
            if (ship == null)
                return;
            bool held = Controls.IsPressed(
                CCInput.FIRE_WEAPON);
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (s_zoomRestoreAt > 0f &&
                Time.time >= s_zoomRestoreAt && s_selected != 6)
                RestoreZoom();
            switch (s_selected)
            {
                case 2:
                    if (!held && s_holding)
                    {
                        s_holding = false;
                        StopLoop();
                        PlayOneShot("tmpMicroEndC",
                            "stock REFLEX cue",
                            rec != null
                                ? rec.ReleaseSoundVolume
                                : 1f);
                    }
                    else if (held)
                        BeginHold(null);
                    break;
                case 4:
                    // Suppress stock ThunderCharge overcharge
                    // self-damage: D3 Fusion has no overcharge.
                    ship.m_thunder_power = 0f;
                    if (held)
                    {
                        if (!s_holding)
                            s_fusionFullLogged = false;
                        BeginHold(null);
                        if (ship.m_refire_time <= 0f)
                        {
                            float holdS = Time.time -
                                s_holdStart;
                            float frac = FusionChargeFrac(
                                holdS, rec != null
                                    ? rec.ChargeRampTimeS
                                    : 0f);
                            float baseVol = rec != null
                                ? rec.FiringSoundVolume
                                : 1f;
                            PlayLoop("VCwhirl_loop",
                                "stock THUNDERBOLT cue",
                                0.25f,
                                FusionChargeVolume(frac,
                                    baseVol));
                            if (s_loopSource != null)
                                s_loopSource.pitch =
                                    FusionChargePitch(frac);
                            if (frac >= 1f &&
                                !s_fusionFullLogged)
                            {
                                s_fusionFullLogged = true;
                                Debug.Log(kTag +
                                    " Fusion FULL CHARGE" +
                                    " hold=" +
                                    holdS.ToString("0.00") +
                                    "s pitch=1.00" +
                                    " scalar=" +
                                    FusionScalar(holdS,
                                        rec != null
                                            ? rec
                                                .ChargeRampTimeS
                                            : 0f,
                                        rec != null
                                            ? rec
                                                .ChargeRampMult
                                            : 0f,
                                        rec != null
                                            ? rec
                                                .ChargeScalarCap
                                            : -1f)
                                        .ToString("0.00"));
                            }
                        }
                    }
                    else if (s_holding)
                        TryFireFusion(ship);
                    break;
                case 6:
                    if (rec == null)
                        break;
                    if (held)
                    {
                        BeginHold("MDzoomtestB");
                        float fov = ZoomFov(
                            Time.time - s_holdStart,
                            rec.ZoomDelayS, rec.ZoomFullS,
                            rec.ZoomFovTarget, Viewer.SCREEN_FOV);
                        if (ship.c_viewer != null &&
                            ship.c_viewer.c_camera != null)
                            ship.c_viewer.c_camera.fieldOfView =
                                fov;
                    }
                    else if (s_holding)
                    {
                        s_holding = false;
                        FireMassDriver(ship);
                        // D3 zoom stay: hold target FOV 0.25 s
                        // after a full zoom, then restore.
                        s_zoomRestoreAt = Time.time +
                            rec.ZoomStayS;
                    }
                    else if (s_zoomRestoreAt > 0f &&
                             Time.time >= s_zoomRestoreAt)
                        RestoreZoom();
                    break;
                case 8:
                    if (held)
                    {
                        BeginHold(null);
                        if (ship.m_refire_time <= 0f)
                            TryFireVolley(ship, 8,
                                ProjPrefab.proj_shotgun,
                                "WpnEMDDTrigger_loop", "new22");
                    }
                    else if (s_holding)
                    {
                        s_holding = false;
                        StopLoop();
                        PlayOneShot("WpnEMDCRelease",
                            "stock CRUSHER cue",
                            rec != null
                                ? rec.ReleaseSoundVolume
                                : 1f);
                    }
                    break;
                case 9:
                    if (held)
                    {
                        BeginHold(null);
                        TickOmega(ship, rec);
                    }
                    else if (s_holding)
                    {
                        s_holding = false;
                        StopLoop();
                        StopOmega(true);
                    }
                    break;
                default:
                    if (s_omegaFiring)
                        StopOmega(false);
                    break;
            }
        }

        // Omega electrical: no projectile. Closest robot in
        // cone/range takes dps*dt; leech 10% to shields;
        // energy drains per second; jagged arc line to the
        // target (or forward range point, wall-clipped).
        private static void TickOmega(PlayerShip ship,
            D3Sidecar.PlayerWeaponRecord rec)
        {
            if (rec == null)
                return;
            float dt = Time.deltaTime;
            float energy = (float)ship.c_player.m_energy;
            if (energy <= 0f)
            {
                if (s_dryLogged.Add(9))
                    Debug.Log(kTag + " Omega energy dry; " +
                        "holding identity");
                StopLoop();
                StopOmega(false);
                return;
            }
            s_dryLogged.Remove(9);
            ship.c_player.UseEnergy(rec.ElecEnergyPerS * dt);
            PlayLoop("WpnOmegaFire_loop", "stock CRUSHER cue",
                0.25f, rec != null
                    ? rec.FiringSoundVolume : 1f);
            s_omegaFiring = true;
            Vector3 origin = ship.m_muzzle_center != null
                ? ship.m_muzzle_center.position
                : ship.c_transform.position;
            Vector3 forward = ship.c_transform.forward;
            Robot best = null;
            float bestDist = float.MaxValue;
            Vector3 bestPos = origin + forward * rec.ElecRangeM;
            // Dec 26 2026: placed+matcen (Omega cone
            // target was blind to placed bots).
            foreach (Robot robot in
                     RobotAi.AllRobotsCached())
            {
                if (robot == null || robot.m_dying ||
                    robot.m_is_guide_bot)
                    continue;
                Vector3 pos = robot.c_transform.position;
                Vector3 to = pos - origin;
                float dist = to.magnitude;
                if (dist < 0.001f || dist >= bestDist)
                    continue;
                float dot = Vector3.Dot(forward, to / dist);
                if (!OmegaInCone(dot, rec.ElecConeDot, dist,
                        rec.ElecRangeM))
                    continue;
                best = robot;
                bestDist = dist;
                bestPos = pos;
            }
            if (best != null)
            {
                float damage = OmegaDamage(rec.ElecDpsGeneric,
                    dt, rec.DamageFactor);
                var di = new DamageInfo
                {
                    owner = ship.gameObject,
                    damage = damage,
                    stun_multiplier = 0f,
                    push_force = 0f,
                    push_torque = 0f,
                    pos = bestPos,
                    push_dir = forward,
                    type = DamageType.GENERIC,
                    weapon = ProjPrefab.proj_shotgun,
                };
                best.ApplyDamage(di);
                ship.c_player.AddArmor(
                    OmegaLeech(damage, rec.ElecLeechFrac),
                    silent: true, do_pickup_flash: false);
            }
            else
            {
                RaycastHit hit;
                if (Physics.Raycast(origin, forward, out hit,
                        rec.ElecRangeM))
                    bestPos = hit.point;
            }
            DrawArc(origin, bestPos, rec);
        }

        private static LineRenderer MakeArcStrand(
            string name, float widthScale, Color col)
        {
            var go = new GameObject(name);
            go.transform.SetParent(s_arcGo.transform, false);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            // Pipeline gate 2: glow is additive, not
            // alpha-blended (arc shape itself remains a
            // named approximation of D3 electrical; the
            // D3 IceCap119.ogf art is not staged in poc).
            Shader arcShader = PocPreload.ShaderFor(
                    "Particles/Additive") ??
                Shader.Find("Sprites/Default");
            lr.material = new Material(arcShader);
            lr.useWorldSpace = true;
            lr.startColor = col;
            lr.endColor = col;
            return lr;
        }

        private static void DrawArc(Vector3 from, Vector3 to,
            D3Sidecar.PlayerWeaponRecord rec)
        {
            if (s_arcGo == null)
            {
                s_arcGo = new GameObject("D3OmegaArc");
                Color core = rec.LightColor;
                core.a = 0.95f;
                Color halo = rec.LightColor;
                halo.a = 0.35f;
                s_arc = MakeArcStrand("core", 1f, core);
                s_arcHalo1 = MakeArcStrand("halo1", 2.5f, halo);
                s_arcHalo2 = MakeArcStrand("halo2", 2.5f, halo);
                // Gate 5 light at the strike point: page
                // light_dist 40 x 0.2 = 8 m, intensity 0.5.
                // Omega had no light at all before Dec 20.
                var lgo = new GameObject("arcLight");
                lgo.transform.SetParent(
                    s_arcGo.transform, false);
                s_arcLight = lgo.AddComponent<Light>();
                s_arcLight.type = LightType.Point;
                s_arcLight.intensity = 0.5f;
            }
            s_arcGo.SetActive(true);
            const int segments = 20;
            float width = Math.Max(0.01f, rec.ElecArcWidthM);
            Vector3 dir = to - from;
            float len = dir.magnitude;
            Vector3 side = len > 0.001f
                ? Vector3.Cross(dir / len, Vector3.up) : Vector3.right;
            if (side.sqrMagnitude < 0.001f)
                side = Vector3.right;
            side.Normalize();
            var pts = new Vector3[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float tt = (float)i / segments;
                Vector3 p = from + dir * tt;
                if (i > 0 && i < segments)
                    p += UnityEngine.Random.insideUnitSphere *
                        (0.05f * len) *
                        Mathf.Sin(tt * Mathf.PI);
                pts[i] = p;
            }
            LineRenderer[] strands =
                { s_arc, s_arcHalo1, s_arcHalo2 };
            for (int s = 0; s < strands.Length; s++)
            {
                LineRenderer lr = strands[s];
                lr.positionCount = segments + 1;
                float w = s == 0 ? width : width * 2.5f;
                lr.startWidth = w;
                lr.endWidth = w * 0.4f;
                float off = ArcStrandOffset(s, width);
                for (int i = 0; i <= segments; i++)
                {
                    float tt = (float)i / segments;
                    lr.SetPosition(i, pts[i] + side * off *
                        Mathf.Sin(tt * Mathf.PI));
                }
            }
            if (s_arcLight != null)
            {
                s_arcLight.transform.position = to;
                s_arcLight.color = rec.LightColor;
                s_arcLight.range = rec.LightRangeM > 0f
                    ? rec.LightRangeM : 8f;
            }
        }

        // ---- Gunboy inventory (deploy: D3Countermeasures) ----

        // Dec 22 2026 (Jason go: wheel to pick, button to
        // drop): the auto-deploying trailing companion is
        // gone. Pickup/derive only add inventory; Jason
        // drops a stationary turret with the countermeasure
        // button. D3Countermeasures owns deployed turrets,
        // lifetime/HP/fire/hit logging; this file keeps the
        // count, grant, derive/carry and the bolt patch
        // (ApplyShot gunboy branch, proj_beam + red laser).

        internal static int GunboyCount
        {
            get { return s_gunboyCount; }
        }

        internal static bool TryConsumeGunboy()
        {
            if (s_gunboyCount <= 0)
                return false;
            s_gunboyCount--;
            return true;
        }

        internal static void SetGunboyCount(int count)
        {
            int cap = s_data != null && s_data.Gunboy != null
                ? s_data.Gunboy.Cap : 4;
            s_gunboyCount = Math.Min(cap, Math.Max(0, count));
        }

        internal static D3Sidecar.GunboyRecord GunboySidecar
        {
            get { return s_data == null ? null : s_data.Gunboy; }
        }

        // Fire one turret bolt: proj_beam from the turret
        // transform, bracketed by s_pendingGunboy so the
        // Projectile.Fire postfix (ApplyShot) patches D3
        // damage/life/speed + red laser visual exactly as
        // the companion did. Owner = player (kill credit).
        internal static void FireGunboyBolt(Player player,
            Vector3 pos, Quaternion rot)
        {
            s_pendingGunboy = true;
            try
            {
                ProjectileManager.PlayerFire(player,
                    ProjPrefab.proj_beam, pos, rot, 0f,
                    WeaponUnlock.LEVEL_0, false, 0);
            }
            finally
            {
                s_pendingGunboy = false;
            }
        }

        // Real D3 GunboyTiny.OOF mesh from poc (mesh_gunboy,
        // preloaded with the gun meshes). False = caller
        // sphere-fallbacks and logs MISS.
        internal static bool TryBuildGunboyVisual(
            GameObject go)
        {
            Mesh mesh;
            Material[] mats;
            if (!s_meshes.TryGetValue("gunboy", out mesh) ||
                !s_meshMats.TryGetValue("gunboy", out mats))
                return false;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            return true;
        }

        // ---- projectile visuals (pool-safe graft) ----

        private const string kVisualName = "D3PlayerGunVisual";

        private static void HideGunVisual(Projectile proj)
        {
            Transform child =
                proj.transform.Find(kVisualName);
            if (child == null)
                return;
            // Pool restore: napalm/EMD animators and the
            // napalm child light must not fight the next
            // identity reusing this slot.
            NapalmBlobAnimator na =
                child.GetComponent<NapalmBlobAnimator>();
            if (na != null) na.enabled = false;
            D3SpinAnimator sa =
                child.GetComponent<D3SpinAnimator>();
            if (sa != null) sa.enabled = false;
            Light li = child.GetComponent<Light>();
            if (li != null) li.enabled = false;
            if (!child.gameObject.activeSelf)
                return;
            child.gameObject.SetActive(false);
            foreach (Renderer mr in
                     proj.GetComponentsInChildren<Renderer>(true))
                if (mr.transform != child)
                    mr.enabled = true;
        }

        private static void ApplyGunVisual(Projectile proj,
            int identity, D3Sidecar.PlayerWeaponRecord rec)
        {
            try
            {
                if (identity == 2)
                {
                    ApplyRingVisual(proj, rec);
                    return;
                }
                if (identity == 7)
                {
                    ApplyNapalmVisual(proj, rec);
                    return;
                }
                string key = MeshKeyForIdentity(identity);
                if (key == null
                    || !ApplyMeshVisual(proj, key))
                    HideGunVisual(proj);
                else if (identity == 8)
                {
                    // EMD spinner (Dec 20): rotate the true
                    // EMDspinner.OOF mesh about its forward
                    // axis. Rate is named tuning (above).
                    Transform child = proj.transform.Find(
                        kVisualName);
                    if (child != null)
                    {
                        D3SpinAnimator spin = child
                            .GetComponent<D3SpinAnimator>();
                        if (spin == null)
                            spin = child.gameObject
                                .AddComponent<D3SpinAnimator>();
                        spin.enabled = true;
                        spin.Begin(kEmdSpinDegS);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " gun visual failed (fail " +
                    "open): " + ex.Message);
            }
        }

        // Graft a poc D3 model onto the carrier and hide the
        // stock carrier whole (gate 6: every Renderer type --
        // fusion's glow particles and the vortex mesh used to
        // survive the MeshRenderer-only hide). Returns false
        // when the poc set is missing (fail open, named).
        private static bool ApplyMeshVisual(Projectile proj,
            string key)
        {
            Mesh mesh;
            Material[] mats;
            if (!s_meshes.TryGetValue(key, out mesh)
                || !s_meshMats.TryGetValue(key, out mats))
                return false;
            Transform child =
                proj.transform.Find(kVisualName);
            GameObject go;
            if (child == null)
            {
                go = new GameObject(kVisualName);
                go.transform.SetParent(proj.transform,
                    false);
                go.AddComponent<MeshFilter>();
                go.AddComponent<MeshRenderer>();
            }
            else
                go = child.gameObject;
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            go.GetComponent<MeshRenderer>().sharedMaterials =
                mats;
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            NapalmBlobAnimator na =
                go.GetComponent<NapalmBlobAnimator>();
            if (na != null) na.enabled = false;
            Light li = go.GetComponent<Light>();
            if (li != null) li.enabled = false;
            go.SetActive(true);
            foreach (Renderer mr in
                     proj.GetComponentsInChildren<Renderer>(true))
                if (mr.gameObject != go)
                    mr.enabled = false;
            return true;
        }

        // Shared unit quad for ring/napalm/burn visuals.
        private static Mesh QuadMesh()
        {
            if (s_ringMesh == null)
            {
                s_ringMesh = new Mesh();
                s_ringMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(0.5f, 0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f),
                };
                s_ringMesh.uv = new[]
                {
                    new Vector2(0f, 0f), new Vector2(1f, 0f),
                    new Vector2(1f, 1f), new Vector2(0f, 1f),
                };
                s_ringMesh.triangles =
                    new[] { 0, 2, 1, 0, 3, 2 };
                s_ringMesh.bounds = new Bounds(Vector3.zero,
                    new Vector3(4f, 4f, 4f));
            }
            return s_ringMesh;
        }

        // Player Napalm stream visual (Dec 20 2026): the
        // bot FlameRAS bitmap path, player side. Billboard
        // quad at the page diameter (recipe diameter_m
        // 0.8 = 2*custom_size 2.0 x 0.2), NapalmGunBlob.oaf
        // frames cycled at the .oaf frametime 0.07 s, stock
        // flak carrier hidden whole (gate 6), page light
        // (light_rgb [1,0.75,0.25], range 20x0.2=4 m,
        // intensity 0.5) as a child Light because the flak
        // carrier has no light of its own. Missing poc
        // frames fail open to stock flak, logged once.
        private static void ApplyNapalmVisual(
            Projectile proj,
            D3Sidecar.PlayerWeaponRecord rec)
        {
            if (s_napalmMats.Count == 0)
            {
                if (!s_napalmLogged)
                {
                    s_napalmLogged = true;
                    Debug.Log(kTag + " napalm blob materials" +
                        " missing; stock flak stands" +
                        " (earmark)");
                }
                HideGunVisual(proj);
                return;
            }
            Transform child =
                proj.transform.Find(kVisualName);
            GameObject go;
            if (child == null)
            {
                go = new GameObject(kVisualName);
                go.transform.SetParent(proj.transform,
                    false);
                go.AddComponent<MeshFilter>();
                go.AddComponent<MeshRenderer>();
            }
            else
                go = child.gameObject;
            go.GetComponent<MeshFilter>().sharedMesh =
                QuadMesh();
            MeshRenderer mr =
                go.GetComponent<MeshRenderer>();
            mr.sharedMaterials = new Material[]
                { s_napalmMats[0] };
            mr.enabled = true;
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            Vector3 lossy = proj.transform.lossyScale;
            float d = rec.VisualDiameterM > 0f
                ? rec.VisualDiameterM : 0.8f;
            go.transform.localScale = new Vector3(
                d / Mathf.Max(0.0001f, Mathf.Abs(lossy.x)),
                d / Mathf.Max(0.0001f, Mathf.Abs(lossy.y)),
                d / Mathf.Max(0.0001f, Mathf.Abs(lossy.z)));
            D3SpinAnimator spin =
                go.GetComponent<D3SpinAnimator>();
            if (spin != null) spin.enabled = false;
            NapalmBlobAnimator anim =
                go.GetComponent<NapalmBlobAnimator>();
            if (anim == null)
                anim = go.AddComponent<NapalmBlobAnimator>();
            anim.enabled = true;
            anim.Begin(s_napalmMats.ToArray(), 0.07f);
            Light li = go.GetComponent<Light>();
            if (li == null)
                li = go.AddComponent<Light>();
            li.type = LightType.Point;
            li.color = rec.LightColor;
            li.range = rec.LightRangeM > 0f
                ? rec.LightRangeM : 4f;
            li.intensity = 0.5f;
            li.enabled = true;
            go.SetActive(true);
            foreach (Renderer r in
                     proj.GetComponentsInChildren<Renderer>(true))
                if (r.gameObject != go)
                    r.enabled = false;
            if (!s_napalmLogged)
            {
                s_napalmLogged = true;
                Debug.Log(kTag + " player napalm visual: frames=" +
                    s_napalmMats.Count + " diameter=" + d +
                    "m lightRange=" + li.range +
                    "m trueTex=NapalmGunBlob.oaf");
            }
        }

        // Microwave planar ring (weapon pipeline Dec 14):
        // the TRUE MicrowaveRing.ogf material from poc, same
        // as the Orbot ring -- the procedural annulus texture
        // generated here before was exactly the fake-art class
        // Jason banned. Diameter/alpha from the recipe
        // (Raygun: 0.48 m, alpha 0.8); _TintColor 0.5 grey,
        // alpha/2 (gate 3). Missing poc material fails open
        // to the stock reflex visual, logged once.
        private static void ApplyRingVisual(Projectile proj,
            D3Sidecar.PlayerWeaponRecord rec)
        {
            if (s_ringMat == null)
            {
                if (!s_ringLogged)
                {
                    s_ringLogged = true;
                    Debug.Log(kTag + " ring material missing; "
                        + "stock reflex stands (earmark)");
                }
                HideGunVisual(proj);
                return;
            }
            QuadMesh();
            float alpha = rec.VisualAlpha > 0f
                ? rec.VisualAlpha : 0.8f;
            if (s_ringMatClone == null)
            {
                s_ringMatClone = new Material(s_ringMat);
                // Dec 13 alpha-blend restoration (ring
                // archaeology) + ring shader fix (Dec 14 eve):
                // poc ring material is Particles/Alpha Blended
                // embedded in the bundle (Sprites/Default bundle
                // reference resolved to InternalErrorShader in
                // Overload), texture alpha = max(R,G,B). The
                // shader multiplies 2.0 * _TintColor * tex, so
                // tint is 0.5 grey, alpha/2.
                if (s_ringMatClone.shader == null ||
                    s_ringMatClone.shader.name.Contains(
                        "InternalErrorShader"))
                {
                    Debug.LogError(kTag +
                        " RING SHADER UNRESOLVED: " +
                        (s_ringMatClone.shader == null ? "null"
                            : s_ringMatClone.shader.name) +
                        " -- player ring visual NOT applied");
                    s_ringMatClone = null;
                    s_ringMat = null;
                    HideGunVisual(proj);
                    return;
                }
                if (s_ringMatClone.HasProperty("_TintColor"))
                    s_ringMatClone.SetColor("_TintColor",
                        new Color(0.5f, 0.5f, 0.5f, alpha * 0.5f));
                Debug.Log(kTag + " ring visual shader=" +
                    s_ringMatClone.shader.name +
                    " alphaBlend=dec13 centre=transparent");
                s_ringMatClone.renderQueue = 3000;
            }
            Material mat = s_ringMatClone;
            Transform child = proj.transform.Find(kVisualName);
            GameObject go;
            if (child == null)
            {
                go = new GameObject(kVisualName);
                go.transform.SetParent(proj.transform, false);
                go.AddComponent<MeshFilter>();
                go.AddComponent<MeshRenderer>();
            }
            else
                go = child.gameObject;
            NapalmBlobAnimator na =
                go.GetComponent<NapalmBlobAnimator>();
            if (na != null) na.enabled = false;
            D3SpinAnimator sa =
                go.GetComponent<D3SpinAnimator>();
            if (sa != null) sa.enabled = false;
            Light li = go.GetComponent<Light>();
            if (li != null) li.enabled = false;
            go.GetComponent<MeshFilter>().sharedMesh = s_ringMesh;
            go.GetComponent<MeshRenderer>().sharedMaterials =
                new Material[] { mat };
            float d = rec.VisualDiameterM > 0f
                ? rec.VisualDiameterM : 0.48f;
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = new Vector3(d, d, 1f);
            go.SetActive(true);
            foreach (Renderer mr in
                     proj.GetComponentsInChildren<Renderer>(true))
                if (mr.gameObject != go)
                    mr.enabled = false;
            if (!s_ringLogged)
            {
                s_ringLogged = true;
                Debug.Log(kTag + " ring visual trueTex="
                    + "MicrowaveRing d=" + d + " alpha=" + alpha
                    + " shader=" + mat.shader.name);
            }
        }

        internal static string HudName()
        {
            if (!s_active)
                return null;
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null)
                return null;
            // Name follows the selected identity (record
            // name is "Super Laser" for identity 5); the
            // old selected-0 + super-flag rename named a
            // blue-firing Laser "SUPER LASER".
            string name = rec.Name.ToUpperInvariant();
            if ((s_selected == 0 || s_selected == 5) && s_quad)
                name += " QUAD";
            string ammo = HudAmmoText(s_ammo[s_selected],
                rec.FireFlags, rec.AmmoUsage);
            return ammo == null ? name : name + " " + ammo;
        }

        // Dec 29 2026 weapon-template banner: stock
        // WeaponSelectFX names the CARRIER ("CYCLONE
        // SELECTED" for Plasma, whose carrier is CYCLONE;
        // "DRILLER" for Vauss, "CRUSHER" for EMD/Omega).
        // The postfix below relabels with the selected D3
        // identity. Pure form, harness-driven for all 10
        // primaries; quad laser carries its QUAD suffix
        // like HudName.
        internal static string SelectedBanner(string d3Name,
            bool quad)
        {
            if (string.IsNullOrEmpty(d3Name))
                return null;
            return d3Name.ToUpperInvariant() +
                (quad ? " QUAD" : "") + " SELECTED";
        }

        internal static string BannerName()
        {
            if (!s_active)
                return null;
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null)
                return null;
            return SelectedBanner(rec.Name,
                (s_selected == 0 || s_selected == 5) && s_quad);
        }

        internal static bool IsActive
        {
            get { return s_active; }
        }

        internal static int Selected
        {
            get { return s_selected; }
        }

        // D3 reticle battery state (Dec 21 2026): gpMask =
        // gunpoints the selected primary occupies (union
        // of battery masks, + quad mask when quad), onMask
        // = gunpoints lit now (current firing mask when
        // battery ready and ammo/energy suffices; D3
        // reticle_mask hud.cpp:1762, battery-ready
        // approximated by the stock refire timer).
        // Mass Driver centre gunpoint maps to bit 8, the
        // pr5 centre element (hud.cpp:1739).
        internal static void ReticleMasks(out int gpMask,
            out int onMask)
        {
            gpMask = 0;
            onMask = 0;
            if (!s_active)
                return;
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null || rec.Masks == null ||
                rec.Masks.Length == 0)
                return;
            foreach (int m in rec.Masks)
                gpMask |= m;
            if (s_quad)
                gpMask |= rec.QuadMask;
            Player player = GameManager.m_local_player;
            PlayerShip ship = GameManager.m_player_ship;
            float energy = player != null
                ? (float)player.m_energy : 100f;
            bool canFire = rec.AmmoUsage > 0f
                ? s_ammo[s_selected] > 0
                : energy >= rec.EnergyUsage;
            bool ready = ship == null ||
                ship.m_refire_time <= 0f;
            if (canFire && ready)
            {
                int step = s_selected == 1
                    ? s_vaussStep : s_step[s_selected];
                onMask = rec.Masks[step % rec.Masks.Length];
                if (s_quad)
                    onMask |= rec.QuadMask;
            }
            if (s_selected == 6)
            {
                if ((gpMask & 1) != 0)
                    gpMask = (gpMask & ~1) | (1 << 8);
                if ((onMask & 1) != 0)
                    onMask = (onMask & ~1) | (1 << 8);
            }
            onMask &= gpMask;
        }

        internal static bool Cycle(bool prev)
        {
            if (!s_active)
                return false;
            Player player = GameManager.m_local_player;
            float energy = player != null
                ? (float)player.m_energy : 100f;
            bool[] canFire = new bool[10];
            for (int i = 0; i < 10; i++)
                canFire[i] = CanFireIndex(i, energy);
            int next = CycleNext(s_owned, canFire, s_selected,
                prev);
            if (next != s_selected)
                SelectIdentity(next, prev ? "cycle prev"
                    : "cycle next");
            return true; // identity layer owns cycling here
        }
    }

    public class PlayerWeaponsDriver : MonoBehaviour
    {
        private void Update()
        {
            PlayerWeapons.Tick();
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixPlayerWeapons)]
    public class PlayerWeapons_PostLoadCleanup
    {
        static void Prefix()
        {
            try { PlayerWeapons.PreloadAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] PostLoadCleanup " +
                    "prefix failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelPlayerWeapons)]
    public class GameplayManager_StartLevel_PlayerWeapons
    {
        static void Postfix()
        {
            try { PlayerWeapons.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] StartLevel postfix " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    [HarmonyPriority(450)]
    public class PlayerWeapons_Item_OnTriggerEnter
    {
        static bool Prefix(Item __instance, Collider other)
        {
            try
            {
                return !PlayerWeapons.TryGrantPickup(__instance,
                    other);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] pickup prefix " +
                    "failed (fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Player), "NextWeapon")]
    public class PlayerWeapons_NextWeapon
    {
        static bool Prefix(bool prev)
        {
            try { return !PlayerWeapons.Cycle(prev); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] NextWeapon prefix " +
                    "failed (fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateCurrentWeaponName")]
    public class PlayerWeapons_UpdateCurrentWeaponName
    {
        static void Postfix(Player __instance)
        {
            try
            {
                string hud = PlayerWeapons.HudName();
                if (hud != null && __instance != null &&
                    __instance == GameManager.m_local_player)
                    __instance.CurrentWeaponName = hud;
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] HUD postfix failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    // Dec 29 2026: relabel the stock select banner with
    // the D3 identity name (all 10 primaries). Postfix so
    // stock flash/sound/refire behaviour stands untouched;
    // inactive identity layer (stock/MP) = banner stands.
    // Cyclone guard: Plasma (carrier CYCLONE) must read
    // PLASMA SELECTED, never CYCLONE -- that name belongs
    // to the Cyclone secondary (PlayerSecondaries patch).
    [HarmonyPatch(typeof(PlayerShip), "WeaponSelectFX")]
    public class PlayerWeapons_WeaponSelectFX
    {
        static void Postfix(PlayerShip __instance)
        {
            try
            {
                if (__instance == null ||
                    !__instance.isLocalPlayer)
                    return;
                string banner = PlayerWeapons.BannerName();
                if (banner != null)
                    UIElement.WEAPON_SELECT_NAME = banner;
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] banner postfix " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerShip), "MaybeFireWeapon")]
    public class PlayerWeapons_MaybeFireWeapon
    {
        static bool Prefix(PlayerShip __instance)
        {
            try { return !PlayerWeapons.TryFire(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] MaybeFire prefix " +
                    "failed (fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Projectile), "Fire")]
    public class PlayerWeapons_ProjectileFire
    {
        [HarmonyPriority(510)]
        static void Postfix(Projectile __instance,
            GameObject owner, ProjTeam team)
        {
            try
            {
                PlayerWeapons.ApplyShot(__instance, owner,
                    team);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] Projectile.Fire " +
                    "postfix failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "ApplyDamage")]
    public class PlayerWeapons_Robot_ApplyDamage
    {
        static void Postfix(Robot __instance, DamageInfo di)
        {
            try { PlayerWeapons.NoteNapalmHit(__instance, di); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] burn robot hook " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerShip), "ApplyDamage")]
    public class PlayerWeapons_PlayerShip_ApplyDamage
    {
        static void Postfix(PlayerShip __instance, DamageInfo di)
        {
            try { PlayerWeapons.NoteNapalmHit(__instance, di); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] burn player hook " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    public class PlayerWeapons_Destroyable_ApplyDamage
    {
        static void Postfix(Destroyable __instance,
            DamageInfo di)
        {
            try { PlayerWeapons.NoteNapalmHit(__instance, di); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] burn destroyable " +
                    "hook failed (fail open): " + ex.Message);
            }
        }
    }

    // EMD spinner rotation (Dec 20 2026): rotates the
    // grafted EMDspinner.OOF visual about its local
    // forward axis. Pool-safe: disabled on visual hide.
    public class D3SpinAnimator : MonoBehaviour
    {
        private float m_degPerSec;

        internal void Begin(float degPerSec)
        {
            m_degPerSec = degPerSec;
        }

        private void LateUpdate()
        {
            if (m_degPerSec != 0f)
                transform.localRotation *=
                    Quaternion.AngleAxis(
                        m_degPerSec * Time.deltaTime,
                        Vector3.forward);
        }
    }
}
