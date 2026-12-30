using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 countermeasure deploy (Dec 22 2026, Jason go:
    // WHEEL TO PICK, BUTTON TO DROP; controller player,
    // cannot type in-game).
    //
    // Hold COUNTERMEASURE_WHEEL (CCInputExt 67; DEFAULT
    // keyboard F7 hold only, no controller default --
    // Jason Dec 22 21:45 CT; rebindable in Controls ->
    // Additional Controls): 5-sector wheel
    // Gunboy / Chaff / Proximity
    // Mine / Seeker Mine / Bouncing Betty with counts,
    // greyed at 0, right-stick sector pick (stock WHEEL_*
    // axes, GuideBot wheel math generalised to 5), release
    // confirms. Tap COUNTERMEASURE_DROP (68; DEFAULT
    // keyboard V tap only): deploy the
    // selected type at the player, count-1. Defaults are
    // applied if-unbound by CountermeasureDefaultBindings
    // (ControlsExt.cs); no hardcoded F7/F8 fallback (F8
    // is stock QUICKSAVE).
    // Selection auto-advances when the selected type hits
    // 0 and another type has stock. Dev grant: d3cm.
    //
    // D3 numbers (audit dec22-cm-audit-d3truth.md; sources
    // multisafe.cpp HandleCounterMeasurePowerups,
    // scripts/AIGame.cpp, table.gam generics; metres =
    // D3 units x 0.20): grants/caps chaff +4/12, prox
    // +4/12, seeker +3/12, betty +4/12, gunboy +1/4
    // (grant/cap live in D3PickupCoverage/PlayerWeapons).
    // Gunboy HP 50, life 160 s, stationary, battery waits
    // from the sidecar gunboy section. Prox blast 10 dmg
    // linear to 18 m. Seeker speed 4.0 m/s, blast 19 to
    // 6.4 m, HP 10. Betty 1 drop -> 3 children, gravity +
    // bounce restitution 1.1, speed cap 24 m/s, life 15 s,
    // player-collide blast 10/18 m + direct |vel|/4 (vel
    // in D3 units/s). Chaff 1 drop -> 10 chunks, life
    // 30 s. Owner grace 3.0 s (WeaponFire.cpp
    // ObjectsAreRelated parent-child non-collide).
    //
    // Named deviations / tuning (not silent):
    // - No sidecar countermeasure section exists yet;
    //   numbers are named constants here. Earmark:
    //   converter sidecar emission (like gunboy section)
    //   so levels/table.gam own them.
    // - Deployed visuals reuse pickup item meshes
    //   (D3PickupCoverage accessor); deployed D3 models
    //   ProxMine.OOF/Seeker.oof/Betty.OOF/Chaff.oof are
    //   not in the poc bundle. Earmark: poc slice.
    //   Gunboy uses the real deployed mesh_gunboy.
    // - Prox trigger is robot-within-2.5 m (playable
    //   tuning); D3 is collide-only (mine size 0.38 m).
    // - Gunboy fire range 60 m playable tuning (D3 sight
    //   100 m, bolt life 5 s at 24.2 m/s = 121 m travel;
    //   exact D3 fire gate unknown).
    // - Betty/chaff initial velocity uses the AUTHORED
    //   spread, not the D3 stacked-velocity overwrite bug
    //   (AIGame.cpp EVT_CREATED overwrites spawn vel).
    // - Chaff breaks established homing lock (clears
    //   stock target fields while chunks live); D3 only
    //   pre-empts acquisition (25%/chunk scan pick).
    // - Robot AI does not target deployed Gunboys (they
    //   aim at the player); turrets are destructible by
    //   crossfire via trigger collider + HP. Earmark.
    // - Deployed mines/chaff shootable (Dec 30):
    //   trigger colliders + HP (seeker 10 / betty 15
    //   D3; prox 10 / chaff 1 named tuning), shot mine
    //   detonates its blast. Owner grace 3 s pass-
    //   through, then own shots count (Jason museum:
    //   could not shoot own mines).
    // - Counts derive-from-world + campaign carry are
    //   generous (spent items return on save-load if the
    //   pickup is gone), same named rule as gun ammo.
    // - Betty floor bounce is a raycast reflect (crude,
    //   no rigidbody); chaff chunks drift through walls.
    //
    // Full-tick trace (stacked hooks): our driver Update
    // polls input + ticks deployed objects; PlayerWeapons
    // Tick no longer ticks Gunboy (removed Dec 22, no
    // double spawn); pickup intercept (D3PickupCoverage
    // prefix) grants counts, this file only consumes;
    // CampaignCarry restore waits for the
    // DerivedCountermeasures bit (coverage derivation)
    // before merging counters; GuideBot wheel state
    // suppresses this wheel (stock wheel wins); bot bolt
    // visuals/damage untouched (gunboy bolt patch is the
    // pre-existing ApplyShot branch).
    internal static class D3Countermeasures
    {
        private const string kTag = "[D3Countermeasure]";

        // Type indices (wheel order).
        internal const int kGunboy = 0;
        internal const int kChaff = 1;
        internal const int kProx = 2;
        internal const int kSeeker = 3;
        internal const int kBetty = 4;
        internal const int kTypeCount = 5;

        internal static readonly string[] kNames =
        {
            "Gunboy", "Chaff", "Proximity Mine",
            "Seeker Mine", "Bouncing Betty",
        };
        private static readonly string[] kLogNames =
        {
            "gunboy", "chaff", "prox", "seeker", "betty",
        };
        // D3PickupCoverage spec ids (gunboy visual/count
        // live in PlayerWeapons; id kept for symmetry).
        private static readonly string[] kSpecIds =
        {
            "gunboy", "chaff", "proxminepowerup",
            "seeker3pack", "betty4pack",
        };

        // D3 caps: chaff/prox/seeker/betty 12
        // (multisafe.cpp:2803-2956). Gunboy cap 4 rides
        // the sidecar gunboy section (PlayerWeapons).
        internal const int kCounterCap = 12;
        internal const int kGunboyCapFallback = 4;

        // Owner grace: parent-child non-weapon objects do
        // not collide for 3.0 s (WeaponFire.cpp:1001-1006).
        internal const float kOwnerGraceS = 3.0f;

        // Gunboy (table.gam generic Gunboy; AIGame.cpp
        // 11140-11168 lifetime script).
        internal const float kGunboyLifeS = 160f;
        internal const float kGunboyHp = 50f;
        internal const float kGunboyRadiusM = 0.48f;
        // Playable tuning (named): D3 sight 100 m, bolt
        // travel 121 m; 60 m keeps turrets room-scale.
        internal const float kGunboyRangeM = 60f;
        // D3 battery waits when sidecar section absent
        // (masks [2,4,8,2,4,8], waits below, 1.6 s cycle).
        private static readonly float[] kGunboyWaitsFallback =
            { 1.0f, 0.1f, 0.1f, 0.2f, 0.1f, 0.1f };
        // Deploy offset in front of the ship (playable
        // tuning: turret collider at the exact ship pos
        // would eat the player's own bolts; clamped by
        // wall raycast).
        internal const float kGunboyDeployOffsetM = 1.2f;

        // Proximity mine (TubbsHitBlast: 10 dmg, 18 m).
        internal const float kProxBlastDamage = 10f;
        internal const float kProxBlastRadiusM = 18f;
        // Playable tuning (named): D3 collide-only.
        internal const float kProxTriggerM = 2.5f;

        // Seeker mine (max_vel 20 D3/s = 4.0 m/s;
        // SeekerExplosion 19 dmg, 6.4 m).
        internal const float kSeekerSpeedMps = 4.0f;
        internal const float kSeekerBlastDamage = 19f;
        internal const float kSeekerBlastRadiusM = 6.4f;
        internal const float kSeekerContactM = 1.5f;
        // Steering accel: D3 max_delta_vel 10 raw, units
        // unproven; named tuning in m/s^2.
        internal const float kSeekerAccelMps2 = 10f;

        // Bouncing Betty (3 children, restitution 1.1,
        // speed cap 120 D3/s = 24 m/s, life 15 s,
        // TubbsHitBlast 10/18 m + direct |vel|/4).
        internal const int kBettyChildren = 3;
        internal const float kBettyRestitution = 1.1f;
        internal const float kBettySpeedCapMps = 24f;
        internal const float kBettyLifeS = 15f;
        internal const float kBettyBlastDamage = 10f;
        internal const float kBettyBlastRadiusM = 18f;
        internal const float kBettyRadiusM = 0.25f;
        // Authored spread speed 30 D3/s = 6 m/s
        // (AIGame.cpp:10766-10794 directions).
        internal const float kBettySpreadMps = 6f;
        // Named tuning: D3 gravity constant not audited.
        internal const float kBettyGravityMps2 = 9.8f;
        internal const float kBettyPlayerHitM = 1.0f;

        // Chaff (10 chunks, life 30 s, AIGame.cpp
        // 10928-11073). Authored spread +/-15 D3/s per
        // axis = +/-3 m/s.
        internal const int kChaffChunks = 10;
        internal const float kChaffLifeS = 30f;
        internal const float kChaffSpreadMps = 3f;

        // Level-geometry LOS mask (BarrelBlast kLosMask:
        // robot AI turret alert / sound occlusion layers).
        private const int kLosMask = 67256320;
        // Deployed visual scale: D3 size (pickups wear 2x
        // for visibility; deployed objects are real size).
        private const float kDeployedVisualScale = 1.0f;

        // ---- Pure decisions (offline-verifier driven) ----

        // Angle -> sector, 0 = top, clockwise, generalised
        // from GuideBotCommands.SectorForAngle (12 -> N).
        // Deadzone r^2 < 0.04 = centre (no pick).
        internal static int SectorForAngle(float x, float y,
            int sectors)
        {
            if (sectors <= 0 || x * x + y * y < 0.04f)
                return -1;
            double deg = Math.Atan2(x, y) * 180.0 / Math.PI;
            if (deg < 0) deg += 360.0;
            double step = 360.0 / sectors;
            return (int)((deg + step / 2.0) / step) % sectors;
        }

        // Betty bounce: reflect velocity about the surface
        // normal, restitution 1.1 (gains energy), then cap
        // speed at 24 m/s (AIGame.cpp:10887-10912 check).
        internal static Vector3 BettyBounce(Vector3 vel,
            Vector3 normal)
        {
            Vector3 v = Vector3.Reflect(vel, normal) *
                kBettyRestitution;
            float speed = v.magnitude;
            if (speed > kBettySpeedCapMps)
                v = v * (kBettySpeedCapMps / speed);
            return v;
        }

        internal static Vector3 CapSpeed(Vector3 vel,
            float capMps)
        {
            float speed = vel.magnitude;
            if (speed > capMps && speed > 0.0001f)
                return vel * (capMps / speed);
            return vel;
        }

        // Betty direct player damage: |vel|/4 with vel in
        // D3 units/s; metres/s x 5 (SCALE 0.20 inverse).
        internal static float BettyDirectDamage(
            float speedMps)
        {
            return speedMps * 5f / 4f;
        }

        // Seeker steering step: velocity moves toward the
        // desired velocity (dir x speed) by at most
        // accel*dt. Zero dir = brake to a stop (wait).
        internal static Vector3 SeekerStep(Vector3 vel,
            Vector3 toTarget, float dt)
        {
            Vector3 desired = toTarget.sqrMagnitude > 0.0001f
                ? toTarget.normalized * kSeekerSpeedMps
                : Vector3.zero;
            Vector3 delta = desired - vel;
            float maxDelta = kSeekerAccelMps2 * dt;
            if (delta.magnitude > maxDelta)
                delta = delta.normalized * maxDelta;
            return vel + delta;
        }

        // Deployed HP (Dec 30 shootable mines).
        internal static float DeployedHp(int type)
        {
            switch (type)
            {
                case kSeeker: return 10f;
                case kBetty: return 15f;
                case kProx: return 10f;
                case kChaff: return 1f;
                default: return 0f;
            }
        }
        internal static bool ShootableType(int type)
        {
            return type == kProx || type == kSeeker ||
                type == kBetty || type == kChaff;
        }
        // Wheel input (Dec 30 F7 highlight/gyro): stick
        // wins; else accumulated mouse/turn vector picks
        // the sector, so gyro-as-mouse and down+right
        // diagonals reach every sector. Pure.
        internal static int WheelSector(float stickX,
            float stickY, float mouseX, float mouseY)
        {
            int sector = SectorForAngle(stickX, stickY,
                kTypeCount);
            if (sector >= 0)
                return sector;
            return SectorForAngle(mouseX, mouseY,
                kTypeCount);
        }

        // Next type with stock after current (auto-advance
        // order = wheel order, wrapping). -1 = none.
        internal static int NextWithStock(int current,
            int[] counts)
        {
            for (int step = 1; step <= kTypeCount; step++)
            {
                int idx = (current + step) % kTypeCount;
                if (counts != null && idx < counts.Length &&
                    counts[idx] > 0)
                    return idx;
            }
            return -1;
        }

        // ---- State ----

        private class Deployed
        {
            public int Type;
            public GameObject Go;
            public float BornAt;
            public float ExpiresAt; // 0 = no expiry
            public Vector3 Vel;
            public float Hp;
            public float FireAt;
            public int Step;
            public int GroupId; // chaff group, else 0
        }

        private static readonly List<Deployed> s_deployed =
            new List<Deployed>();
        private static GameObject s_driver;
        private static int s_selected = kGunboy;
        private static bool s_wheelOpen;
        private static int s_wheelSector = -1;
        private static float s_wheelMouseX;
        private static float s_wheelMouseY;
        private static readonly float[] s_refusalAt =
            { -10f, -10f, -10f, -10f, -10f };
        private static int s_nextGroupId = 1;
        // Chaff group id -> decoy clears / live chunks.
        private static readonly Dictionary<int, int>
            s_chaffClears = new Dictionary<int, int>();
        private static readonly Dictionary<int, int>
            s_chaffLive = new Dictionary<int, int>();
        private static readonly HashSet<string> s_missLogged =
            new HashSet<string>();

        // Gunboy bolt registry for hit attribution:
        // projectile instance id -> damage / fired-at /
        // target name (set just before PlayerFire).
        private class BoltInfo
        {
            public float Damage;
            public float FiredAt;
            public string TargetName;
        }
        private static readonly Dictionary<int, BoltInfo>
            s_bolts = new Dictionary<int, BoltInfo>();
        private static string s_nextBoltTarget;
        private static float s_nextBoltTargetAt;
        // Hit log aggregation (flush 1/s).
        private static int s_hitCount;
        private static float s_hitDamage;
        private static string s_hitTarget;
        private static float s_hitFirstAt;

        internal static int CountOf(int type)
        {
            if (type == kGunboy)
                return PlayerWeapons.GunboyCount;
            if (type < 0 || type >= kTypeCount)
                return 0;
            return D3PickupCoverage.CounterCount(
                kSpecIds[type]);
        }

        private static int[] AllCounts()
        {
            int[] counts = new int[kTypeCount];
            for (int i = 0; i < kTypeCount; i++)
                counts[i] = CountOf(i);
            return counts;
        }

        private static bool TryConsume(int type)
        {
            if (type == kGunboy)
                return PlayerWeapons.TryConsumeGunboy();
            return D3PickupCoverage.TryConsumeCounter(
                kSpecIds[type]);
        }

        // ---- Lifecycle ----

        internal static void StartLevel()
        {
            ClearDeployed("StartLevel");
            s_wheelOpen = false;
            s_wheelSector = -1;
            EnsureDriver();
            Debug.Log(kTag + " ready selected=" +
                kLogNames[s_selected] + " counts=" +
                CountsSummary());
        }

        internal static void SessionReset()
        {
            ClearDeployed("SessionReset");
            s_wheelOpen = false;
            s_wheelSector = -1;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
        }

        private static void ClearDeployed(string why)
        {
            int n = s_deployed.Count;
            foreach (Deployed d in s_deployed)
                if (d.Go != null)
                    UnityEngine.Object.Destroy(d.Go);
            s_deployed.Clear();
            s_bolts.Clear();
            s_chaffClears.Clear();
            s_chaffLive.Clear();
            s_hitCount = 0;
            s_hitDamage = 0f;
            if (n > 0)
                Debug.Log(kTag + " cleared " + n +
                    " deployed object(s) (" + why + ")");
        }

        private static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject(
                "D3CountermeasuresDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3CountermeasuresDriver>();
        }

        private static string CountsSummary()
        {
            string s = "";
            for (int i = 0; i < kTypeCount; i++)
                s += kLogNames[i] + "=" + CountOf(i) + " ";
            return s.Trim();
        }

        // ---- Gate ----

        // SP D3 sidecar level, in gameplay, alive, no stock
        // wheel up, not typing chat. Same consumer gate as
        // D3PickupCoverage + audit suppressions.
        private static bool GameplayGate(out Player player,
            out PlayerShip ship)
        {
            player = GameManager.m_local_player;
            ship = player == null ? null : player.c_player_ship;
            if (ship == null || ship.m_dying)
                return false;
            if (GameplayManager.IsMultiplayer)
                return false;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return false;
            if (D3Sidecar.Get() == null)
                return false;
            if (!LevelSession.InGameplay())
                return false;
            if (ship.m_wheel_select_state !=
                    WheelSelectState.NONE)
                return false;
            if (PlayerShip.m_typing_in_chat)
                return false;
            return true;
        }

        // ---- Input + tick ----

        internal static void Tick()
        {
            try
            {
                TickInner();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " tick failed (fail " +
                    "open): " + ex.Message);
            }
        }

        private static void TickInner()
        {
            float dt = Time.deltaTime;
            Player player;
            PlayerShip ship;
            bool gate = GameplayGate(out player, out ship);

            // Wheel hold/release.
            bool wheelHeld = gate &&
                Controls.IsPressed((CCInput)
                    CCInputExt.COUNTERMEASURE_WHEEL);
            if (wheelHeld && !s_wheelOpen)
            {
                s_wheelOpen = true;
                s_wheelSector = -1;
                s_wheelMouseX = 0f;
                s_wheelMouseY = 0f;
                Debug.Log(kTag + " wheel open counts=" +
                    CountsSummary());
            }
            if (s_wheelOpen && wheelHeld)
            {
                float x = Controls.AnalogValue(
                    CCInput.WHEEL_LEFT, CCInput.WHEEL_RIGHT,
                    false);
                float y = Controls.AnalogValue(
                    CCInput.WHEEL_DOWN, CCInput.WHEEL_UP,
                    false);
                // Mouse/gyro + turn axes fallback (Dec
                // 30): accumulate raw mouse and turn/
                // pitch analog so down+right diagonals
                // and gyro-as-mouse select sectors.
                if (ship != null && ship.c_player != null)
                {
                    Vector2 mouse =
                        ship.c_player.cc_mouse_raw;
                    s_wheelMouseX += mouse.x * 0.02f;
                    s_wheelMouseY += mouse.y * 0.02f;
                }
                float turnX = Controls.AnalogValue(
                    CCInput.TURN_LEFT, CCInput.TURN_RIGHT,
                    false);
                float turnY = Controls.AnalogValue(
                    CCInput.PITCH_DOWN, CCInput.PITCH_UP,
                    false);
                int sector = WheelSector(x, y,
                    s_wheelMouseX + turnX,
                    s_wheelMouseY + turnY);
                if (sector >= 0)
                    s_wheelSector = sector;
            }
            else if (s_wheelOpen && !wheelHeld)
            {
                s_wheelOpen = false;
                if (gate)
                {
                    // Release confirms; centre/no-stick
                    // release keeps the previous selection.
                    if (s_wheelSector >= 0)
                        s_selected = s_wheelSector;
                    Hud("COUNTERMEASURE: " +
                        kNames[s_selected].ToUpperInvariant() +
                        " x" + CountOf(s_selected));
                    Debug.Log(kTag + " select type=" +
                        kLogNames[s_selected] + " count=" +
                        CountOf(s_selected));
                }
                else
                {
                    Debug.Log(kTag + " wheel cancelled " +
                        "(gate closed, selection kept " +
                        kLogNames[s_selected] + ")");
                }
                s_wheelSector = -1;
            }

            // Drop tap (not while the wheel is up).
            if (gate && !s_wheelOpen &&
                Controls.JustPressed((CCInput)
                    CCInputExt.COUNTERMEASURE_DROP))
                DeploySelected(player, ship);

            // Deployed objects tick even if the input gate
            // closed (menu/automap pauses via InGameplay;
            // dying/menu still lets turrets/mines finish).
            if (LevelSession.InGameplay() &&
                !GameplayManager.IsMultiplayer)
                TickDeployed(dt, player, ship);
            FlushHits(false);
            PruneBolts();
        }

        private static void Hud(string msg)
        {
            try
            {
                GameplayManager.AddHUDMessage(msg, -1, true);
            }
            catch (Exception) { }
        }

        // ---- Deploy ----

        private static void DeploySelected(Player player,
            PlayerShip ship)
        {
            int type = s_selected;
            if (CountOf(type) <= 0)
            {
                float now = Time.time;
                if (now - s_refusalAt[type] >= 5f)
                {
                    s_refusalAt[type] = now;
                    Hud("NO " +
                        kNames[type].ToUpperInvariant() +
                        " LEFT");
                }
                Debug.Log(kTag + " deploy refused type=" +
                    kLogNames[type] + " count=0 counts=" +
                    CountsSummary());
                return;
            }
            if (!TryConsume(type))
                return;
            Vector3 pos = ship.c_transform.position;
            switch (type)
            {
                case kGunboy:
                    DeployGunboy(player, ship);
                    break;
                case kChaff:
                    DeployChaff(ship);
                    break;
                case kProx:
                    SpawnDeployed(type, pos, Vector3.zero,
                        0f);
                    break;
                case kSeeker:
                    SpawnDeployed(type, pos, Vector3.zero,
                        0f);
                    break;
                case kBetty:
                    DeployBetty(ship);
                    break;
            }
            int left = CountOf(type);
            Hud(kNames[type].ToUpperInvariant() +
                " DEPLOYED x" + left);
            Debug.Log(kTag + " deploy type=" +
                kLogNames[type] + " count_left=" + left +
                " pos=" + pos.ToString("F1"));
            // Auto-advance when the selected type empties.
            if (left <= 0)
            {
                int next = NextWithStock(type, AllCounts());
                if (next >= 0)
                {
                    s_selected = next;
                    Hud("COUNTERMEASURE: " +
                        kNames[next].ToUpperInvariant() +
                        " x" + CountOf(next));
                    Debug.Log(kTag + " auto-advance " +
                        kLogNames[type] + " empty -> " +
                        kLogNames[next] + " x" +
                        CountOf(next));
                }
            }
        }

        private static Deployed SpawnDeployed(int type,
            Vector3 pos, Vector3 vel, float lifeS)
        {
            GameObject go = new GameObject(
                "D3Countermeasure_" + kLogNames[type]);
            go.transform.position = pos;
            BuildVisual(go, type);
            var d = new Deployed
            {
                Type = type,
                Go = go,
                BornAt = Time.time,
                ExpiresAt = lifeS > 0f
                    ? Time.time + lifeS : 0f,
                Vel = vel,
                Hp = type == kGunboy ? GunboyHp()
                    : DeployedHp(type),
                FireAt = Time.time,
                Step = 0,
            };
            if (ShootableType(type))
            {
                SphereCollider col =
                    go.AddComponent<SphereCollider>();
                col.radius = type == kBetty
                    ? kBettyRadiusM : 0.4f;
                col.isTrigger = true;
            }
            s_deployed.Add(d);
            return d;
        }

        private static float GunboyHp()
        {
            D3Sidecar.GunboyRecord gb =
                PlayerWeapons.GunboySidecar;
            return gb != null && gb.HitPoints > 0
                ? gb.HitPoints : kGunboyHp;
        }

        private static void DeployGunboy(Player player,
            PlayerShip ship)
        {
            Transform tr = ship.c_transform;
            Vector3 pos = tr.position;
            // Offset in front, clamped off walls.
            float offset = kGunboyDeployOffsetM;
            RaycastHit hit;
            if (Physics.Raycast(pos, tr.forward, out hit,
                    kGunboyDeployOffsetM + kGunboyRadiusM,
                    kLosMask))
                offset = Math.Max(0.3f,
                    hit.distance - kGunboyRadiusM);
            pos = pos + tr.forward * offset;
            Deployed d = SpawnDeployed(kGunboy, pos,
                Vector3.zero, kGunboyLifeS);
            d.Go.transform.rotation = tr.rotation;
            // Destructible: trigger collider (no physical
            // push on the ship; bot bolts in crossfire
            // register via ProcessCollision). Robot AI
            // targeting it is a named earmark.
            SphereCollider col =
                d.Go.AddComponent<SphereCollider>();
            col.radius = kGunboyRadiusM;
            col.isTrigger = true;
            Debug.Log(kTag + " gunboy turret deployed pos=" +
                pos.ToString("F1") + " hp=" + d.Hp +
                " life=" + kGunboyLifeS + "s active=" +
                CountActive(kGunboy));
        }

        private static int CountActive(int type)
        {
            int n = 0;
            foreach (Deployed d in s_deployed)
                if (d.Type == type)
                    n++;
            return n;
        }

        private static void DeployBetty(PlayerShip ship)
        {
            Transform tr = ship.c_transform;
            // Authored spread directions (AIGame.cpp
            // 10766-10794): -fvec+rvec-uvec,
            // -fvec+0.3rvec-uvec, -fvec-0.3rvec-uvec at
            // 6 m/s, plus half ship velocity so a moving
            // drop carries (named tuning; D3 actual was
            // -0.5x player vel stacked, the bug we do not
            // replicate).
            Vector3[] dirs =
            {
                -tr.forward + tr.right - tr.up,
                -tr.forward + tr.right * 0.3f - tr.up,
                -tr.forward - tr.right * 0.3f - tr.up,
            };
            Vector3 shipVel = ship.c_rigidbody != null
                ? ship.c_rigidbody.velocity : Vector3.zero;
            for (int i = 0; i < kBettyChildren; i++)
            {
                Vector3 vel = dirs[i].normalized *
                    kBettySpreadMps + shipVel * 0.5f;
                SpawnDeployed(kBetty, tr.position,
                    CapSpeed(vel, kBettySpeedCapMps),
                    kBettyLifeS);
            }
            Debug.Log(kTag + " betty children=" +
                kBettyChildren + " spread=" +
                kBettySpreadMps + "m/s life=" +
                kBettyLifeS + "s");
        }

        private static void DeployChaff(PlayerShip ship)
        {
            Transform tr = ship.c_transform;
            int group = s_nextGroupId++;
            s_chaffClears[group] = 0;
            s_chaffLive[group] = kChaffChunks;
            Vector3 shipVel = ship.c_rigidbody != null
                ? ship.c_rigidbody.velocity : Vector3.zero;
            for (int i = 0; i < kChaffChunks; i++)
            {
                // Authored spread: ship vel + random
                // +/-3 m/s per axis (D3 authored
                // -player_vel +/-15 D3/s; named tuning).
                Vector3 vel = shipVel + new Vector3(
                    UnityEngine.Random.Range(
                        -kChaffSpreadMps, kChaffSpreadMps),
                    UnityEngine.Random.Range(
                        -kChaffSpreadMps, kChaffSpreadMps),
                    UnityEngine.Random.Range(
                        -kChaffSpreadMps, kChaffSpreadMps));
                Deployed d = SpawnDeployed(kChaff,
                    tr.position, vel, kChaffLifeS);
                d.GroupId = group;
            }
            Debug.Log(kTag + " chaff chunks=" +
                kChaffChunks + " life=" + kChaffLifeS +
                "s group=" + group);
        }

        // Visual: real D3 pickup item mesh (gunboy: real
        // deployed mesh), sphere fallback + MISS log.
        private static void BuildVisual(GameObject go,
            int type)
        {
            try
            {
                if (type == kGunboy &&
                    PlayerWeapons.TryBuildGunboyVisual(go))
                    return;
                Mesh[] meshes;
                Material[][] mats;
                if (type != kGunboy &&
                    D3PickupCoverage.TryGetDeployedVisual(
                        kSpecIds[type], out meshes, out mats))
                {
                    GameObject visual = new GameObject(
                        "D3CountermeasureVisual");
                    visual.transform.SetParent(
                        go.transform, false);
                    visual.transform.localScale =
                        Vector3.one * kDeployedVisualScale;
                    for (int s = 0; s < meshes.Length; s++)
                    {
                        GameObject sub = new GameObject(
                            "sub" + s);
                        sub.transform.SetParent(
                            visual.transform, false);
                        sub.AddComponent<MeshFilter>()
                            .sharedMesh = meshes[s];
                        sub.AddComponent<MeshRenderer>()
                            .sharedMaterials = mats[s];
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " visual build failed " +
                    kLogNames[type] + ": " + ex.Message);
            }
            GameObject ball = GameObject.CreatePrimitive(
                PrimitiveType.Sphere);
            ball.transform.SetParent(go.transform, false);
            ball.transform.localScale = Vector3.one * 0.5f;
            Collider col = ball.GetComponent<Collider>();
            if (col != null)
                UnityEngine.Object.Destroy(col);
            if (s_missLogged.Add(kLogNames[type]))
                Debug.Log(kTag + " MISS visual " +
                    kLogNames[type] +
                    " (poc mesh missing; sphere fallback)");
        }

        // ---- Deployed tick ----

        private static void TickDeployed(float dt,
            Player player, PlayerShip ship)
        {
            float now = Time.time;
            bool chaffAlive = false;
            for (int i = s_deployed.Count - 1; i >= 0; i--)
            {
                Deployed d = s_deployed[i];
                if (d.Go == null)
                {
                    s_deployed.RemoveAt(i);
                    continue;
                }
                if (d.ExpiresAt > 0f && now >= d.ExpiresAt)
                {
                    ExpireDeployed(d, i);
                    continue;
                }
                // Deployed animation (Dec 30): mines/
                // chaff spin so dropped objects read as
                // live D3 devices, not pickup images.
                // Deployed D3 models remain poc earmark.
                if (ShootableType(d.Type) &&
                    d.Type != kSeeker)
                    d.Go.transform.Rotate(0f,
                        120f * dt, 0f);
                switch (d.Type)
                {
                    case kGunboy:
                        TickGunboyTurret(d, player);
                        break;
                    case kProx:
                        if (TickProx(d, player, ship))
                        {
                            RemoveDeployed(i);
                            continue;
                        }
                        break;
                    case kSeeker:
                        if (TickSeeker(d, dt, player, ship))
                        {
                            RemoveDeployed(i);
                            continue;
                        }
                        break;
                    case kBetty:
                        if (TickBetty(d, dt, player, ship))
                        {
                            RemoveDeployed(i);
                            continue;
                        }
                        break;
                    case kChaff:
                        chaffAlive = true;
                        // Drift + drag (D3 drag 1.0; named
                        // tuning decay, no gravity, no wall
                        // collision v1).
                        d.Vel *= Mathf.Exp(-0.5f * dt);
                        d.Go.transform.position +=
                            d.Vel * dt;
                        break;
                }
            }
            if (chaffAlive)
                TickChaffDecoy(ship);
        }

        private static void RemoveDeployed(int index)
        {
            Deployed d = s_deployed[index];
            if (d.Go != null)
                UnityEngine.Object.Destroy(d.Go);
            s_deployed.RemoveAt(index);
        }

        private static void ExpireDeployed(Deployed d,
            int index)
        {
            if (d.Type == kGunboy)
                Debug.Log(kTag + " gunboy expired pos=" +
                    d.Go.transform.position.ToString("F1") +
                    " hp_left=" + d.Hp.ToString("F0"));
            else if (d.Type == kBetty)
                Debug.Log(kTag + " betty expired (no blast) " +
                    "pos=" +
                    d.Go.transform.position.ToString("F1"));
            else if (d.Type == kChaff)
            {
                int live;
                if (s_chaffLive.TryGetValue(d.GroupId,
                        out live))
                {
                    live--;
                    s_chaffLive[d.GroupId] = live;
                    if (live <= 0)
                    {
                        int clears;
                        s_chaffClears.TryGetValue(
                            d.GroupId, out clears);
                        Debug.Log(kTag + " chaff expired " +
                            "group=" + d.GroupId +
                            " decoy_clears=" + clears);
                        s_chaffLive.Remove(d.GroupId);
                        s_chaffClears.Remove(d.GroupId);
                    }
                }
            }
            RemoveDeployed(index);
        }

        // ---- Gunboy turret ----

        private static void TickGunboyTurret(Deployed d,
            Player player)
        {
            if (player == null)
                return;
            Vector3 pos = d.Go.transform.position;
            Robot best = null;
            float bestDist = kGunboyRangeM;
            // Dec 26 2026: placed+matcen (master list
            // is matcen-only in SP; Gunboy never targeted
            // placed bots).
            foreach (Robot robot in
                     RobotAi.AllRobotsCached())
            {
                if (robot == null || robot.m_dying ||
                    robot.m_is_guide_bot ||
                    robot.m_cloaked_robot)
                        continue;
                    float dist = Vector3.Distance(pos,
                        robot.c_transform.position);
                    if (dist >= bestDist)
                        continue;
                    if (Physics.Linecast(pos,
                            robot.c_transform.position,
                            kLosMask))
                        continue;
                    best = robot;
                    bestDist = dist;
                }
            if (best == null)
                return;
            d.Go.transform.LookAt(
                best.c_transform.position);
            if (Time.time < d.FireAt)
                return;
            D3Sidecar.GunboyRecord gb =
                PlayerWeapons.GunboySidecar;
            float[] waits = gb != null &&
                gb.Waits != null && gb.Waits.Length > 0
                ? gb.Waits : kGunboyWaitsFallback;
            int step = d.Step % waits.Length;
            d.FireAt = Time.time + waits[step];
            d.Step++;
            s_nextBoltTarget = best.gameObject.name;
            s_nextBoltTargetAt = Time.time;
            // Spawn just outside the turret trigger
            // collider so the bolt cannot collide with its
            // own turret on the first physics step.
            Vector3 muzzle = pos +
                d.Go.transform.forward *
                (kGunboyRadiusM + 0.15f);
            PlayerWeapons.FireGunboyBolt(player, muzzle,
                d.Go.transform.rotation);
            Debug.Log(kTag + " gunboy fire target=" +
                best.gameObject.name + " dist=" +
                bestDist.ToString("F1"));
        }

        // Called from PlayerWeapons.ApplyShot gunboy
        // branch with the exact bolt instance.
        internal static void NoteGunboyBolt(Projectile proj,
            float damage)
        {
            if (proj == null)
                return;
            string target =
                Time.time - s_nextBoltTargetAt <= 1f
                ? s_nextBoltTarget : "?";
            s_bolts[proj.GetInstanceID()] = new BoltInfo
            {
                Damage = damage,
                FiredAt = Time.time,
                TargetName = target,
            };
        }

        private static void PruneBolts()
        {
            if (s_bolts.Count == 0)
                return;
            float now = Time.time;
            var stale = new List<int>();
            foreach (KeyValuePair<int, BoltInfo> kv
                     in s_bolts)
                if (now - kv.Value.FiredAt > 6f)
                    stale.Add(kv.Key);
            foreach (int id in stale)
                s_bolts.Remove(id);
        }

        private static void FlushHits(bool force)
        {
            if (s_hitCount <= 0)
                return;
            if (!force && s_hitCount < 10 &&
                Time.time - s_hitFirstAt < 1f)
                return;
            Debug.Log(kTag + " gunboy hit target=" +
                s_hitTarget + " dmg=" +
                s_hitDamage.ToString("F1") + " hits=" +
                s_hitCount);
            s_hitCount = 0;
            s_hitDamage = 0f;
        }

        // Projectile collision hook: (1) gunboy bolt hit
        // attribution by exact instance, (2) bot bolts
        // damaging deployed Gunboy turrets. Returns false
        // only to let player-owned projectiles pass
        // through their own turret trigger (friendly
        // pass-through, named); stock handling stands
        // otherwise.
        internal static bool OnProjectileCollision(
            Projectile proj, GameObject collider)
        {
            try
            {
                if (proj == null || collider == null)
                    return true;
                BoltInfo bolt;
                if (s_bolts.TryGetValue(
                        proj.GetInstanceID(), out bolt))
                {
                    s_bolts.Remove(proj.GetInstanceID());
                    Robot robot = collider
                        .GetComponentInParent<Robot>();
                    if (robot != null &&
                        !robot.m_is_guide_bot)
                    {
                        if (s_hitCount == 0)
                            s_hitFirstAt = Time.time;
                        s_hitCount++;
                        s_hitDamage += bolt.Damage;
                        s_hitTarget =
                            robot.gameObject.name;
                    }
                    // Own turret trigger: pass through.
                    if (IsGunboyTurret(collider))
                        return false;
                    return true;
                }
                // Shot vs deployed object (Dec 30:
                // mines/chaff shootable, Jason could not
                // shoot own mines). Gunboy keeps own-shot
                // pass-through; mines pass own shots only
                // inside owner grace, then detonate when
                // HP runs out.
                Deployed hit = FindDeployed(collider);
                if (hit == null)
                    return true;
                GameObject owner = GetPrivateObject(
                    proj, "m_owner") as GameObject;
                Player local = GameManager.m_local_player;
                bool ownShot = owner != null &&
                    local != null &&
                    local.c_player_ship != null &&
                    owner ==
                        local.c_player_ship.gameObject;
                if (hit.Type == kGunboy && ownShot)
                    return false;
                if (ownShot && ShootableType(hit.Type) &&
                    Time.time - hit.BornAt < kOwnerGraceS)
                    return false; // grace pass-through
                float dmg = GetPrivateFloat(proj,
                    "m_damage");
                if (dmg <= 0f)
                    dmg = 1f;
                hit.Hp -= dmg;
                Debug.Log(kTag + " " +
                    kLogNames[hit.Type] + " shot dmg=" +
                    dmg.ToString("F1") + " hp_left=" +
                    hit.Hp.ToString("F0") + " own=" +
                    ownShot);
                if (hit.Hp <= 0f)
                {
                    Vector3 pos =
                        hit.Go.transform.position;
                    Debug.Log(kTag + " " +
                        kLogNames[hit.Type] +
                        " destroyed by shot pos=" +
                        pos.ToString("F1"));
                    s_deployed.Remove(hit);
                    UnityEngine.Object.Destroy(hit.Go);
                    PlayerShip ship = local == null
                        ? null : local.c_player_ship;
                    if (hit.Type == kProx)
                        Blast(pos, kProxBlastDamage,
                            kProxBlastRadiusM, "prox",
                            local, ship, 0f);
                    else if (hit.Type == kSeeker)
                        Blast(pos, kSeekerBlastDamage,
                            kSeekerBlastRadiusM, "seeker",
                            local, ship, 0f);
                    else if (hit.Type == kBetty)
                        Blast(pos, kBettyBlastDamage,
                            kBettyBlastRadiusM, "betty",
                            local, ship, 0f);
                    else
                        ExplosionArt(pos);
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " collision hook failed " +
                    "(fail open): " + ex.Message);
                return true;
            }
        }

        private static Deployed FindDeployed(
            GameObject collider)
        {
            foreach (Deployed d in s_deployed)
                if (d.Go != null &&
                    (collider == d.Go ||
                     collider.transform.IsChildOf(
                         d.Go.transform)))
                    return d;
            return null;
        }

        private static Deployed FindGunboyTurret(
            GameObject collider)
        {
            foreach (Deployed d in s_deployed)
                if (d.Type == kGunboy && d.Go != null &&
                    (collider == d.Go ||
                     collider.transform.IsChildOf(
                         d.Go.transform)))
                    return d;
            return null;
        }

        private static bool IsGunboyTurret(
            GameObject collider)
        {
            return FindGunboyTurret(collider) != null;
        }

        // ---- Mines / chaff ----

        private static Robot NearestRobot(Vector3 pos,
            float maxDist, out float bestDist)
        {
            Robot best = null;
            bestDist = maxDist;
            // Dec 26 2026: placed+matcen (mine/chaff
            // proximity was blind to placed bots).
            foreach (Robot robot in
                     RobotAi.AllRobotsCached())
            {
                if (robot == null || robot.m_dying ||
                    robot.m_is_guide_bot)
                    continue;
                float dist = Vector3.Distance(pos,
                    robot.c_transform.position);
                if (dist < bestDist)
                {
                    best = robot;
                    bestDist = dist;
                }
            }
            return best;
        }

        // Returns true when detonated (remove).
        private static bool TickProx(Deployed d,
            Player player, PlayerShip ship)
        {
            if (Time.time - d.BornAt < kOwnerGraceS)
                return false;
            Vector3 pos = d.Go.transform.position;
            float dist;
            Robot robot = NearestRobot(pos, kProxTriggerM,
                out dist);
            if (robot == null ||
                !BlastLos(pos, robot.c_transform.position))
                return false; // no through-wall trigger
            Debug.Log(kTag + " prox trigger target=" +
                robot.gameObject.name + " dist=" +
                dist.ToString("F1"));
            Blast(pos, kProxBlastDamage,
                kProxBlastRadiusM, "prox", player, ship,
                0f);
            return true;
        }

        private static bool TickSeeker(Deployed d, float dt,
            Player player, PlayerShip ship)
        {
            Vector3 pos = d.Go.transform.position;
            float dist;
            Robot robot = NearestRobot(pos, 1000f, out dist);
            Vector3 toTarget = robot != null
                ? robot.c_transform.position - pos
                : Vector3.zero;
            d.Vel = SeekerStep(d.Vel, toTarget, dt);
            Vector3 next = pos + d.Vel * dt;
            // D3 seeker explodes on any collide
            // (AIGame.cpp:10639-10667): wall hit = blast
            // there, never phase through geometry.
            RaycastHit wall;
            float stepDist = Vector3.Distance(pos, next);
            if (stepDist > 0.001f &&
                Physics.Raycast(pos, (next - pos).normalized,
                    out wall, stepDist, kLosMask))
            {
                d.Go.transform.position = wall.point;
                Debug.Log(kTag + " seeker wall collide");
                Blast(wall.point, kSeekerBlastDamage,
                    kSeekerBlastRadiusM, "seeker", player,
                    ship, 0f);
                return true;
            }
            pos = next;
            d.Go.transform.position = pos;
            if (d.Vel.sqrMagnitude > 0.01f)
                d.Go.transform.rotation =
                    Quaternion.LookRotation(d.Vel);
            if (robot != null &&
                Time.time - d.BornAt >= kOwnerGraceS &&
                Vector3.Distance(pos,
                    robot.c_transform.position) <
                    kSeekerContactM)
            {
                Debug.Log(kTag + " seeker contact target=" +
                    robot.gameObject.name);
                Blast(pos, kSeekerBlastDamage,
                    kSeekerBlastRadiusM, "seeker", player,
                    ship, 0f);
                return true;
            }
            return false;
        }

        private static bool TickBetty(Deployed d, float dt,
            Player player, PlayerShip ship)
        {
            Vector3 pos = d.Go.transform.position;
            d.Vel += Vector3.down *
                (kBettyGravityMps2 * dt);
            d.Vel = CapSpeed(d.Vel, kBettySpeedCapMps);
            // Raycast bounce (crude, named): step, reflect
            // off level geometry, up to 3 bounces/frame.
            float remaining = dt;
            for (int bounce = 0; bounce < 3; bounce++)
            {
                float stepDist = d.Vel.magnitude * remaining;
                if (stepDist < 0.0001f)
                    break;
                RaycastHit hit;
                if (Physics.Raycast(pos,
                        d.Vel.normalized, out hit,
                        stepDist + kBettyRadiusM, kLosMask))
                {
                    float travel = Math.Max(0f,
                        hit.distance - kBettyRadiusM);
                    pos += d.Vel.normalized * travel;
                    float frac = stepDist > 0f
                        ? travel / stepDist : 0f;
                    remaining *= (1f - frac);
                    d.Vel = BettyBounce(d.Vel, hit.normal);
                    if (remaining <= 0f)
                        break;
                }
                else
                {
                    pos += d.Vel * remaining;
                    break;
                }
            }
            d.Go.transform.position = pos;
            // Player-collide only, after owner grace (D3
            // AIGame.cpp:10857-10886).
            if (ship != null && !ship.m_dying &&
                Time.time - d.BornAt >= kOwnerGraceS &&
                Vector3.Distance(pos,
                    ship.c_transform.position) <
                    kBettyPlayerHitM)
            {
                float direct = BettyDirectDamage(
                    d.Vel.magnitude);
                Debug.Log(kTag + " betty player collide " +
                    "speed=" + d.Vel.magnitude.ToString("F1") +
                    " direct_dmg=" + direct.ToString("F1"));
                Blast(pos, kBettyBlastDamage,
                    kBettyBlastRadiusM, "betty", player,
                    ship, direct);
                return true;
            }
            return false;
        }

        // Live chaff chunk positions (Dec 28 unit3):
        // D3Homing enemy acquire rolls the D3 pre-lock
        // chance per chunk in cone. Established D3Homing
        // locks are never stolen (roll is acquire-only);
        // the stock-field clear below remains for stock
        // carrier homers (Stinger class), named deviation.
        internal static List<Vector3> ChaffChunkPositions()
        {
            var outPos = new List<Vector3>();
            foreach (Deployed d in s_deployed)
                if (d.Type == kChaff && d.Go != null)
                    outPos.Add(d.Go.transform.position);
            return outPos;
        }

        // Chaff decoy: clear stock homing target fields on
        // live non-player homing projectiles while any
        // chunk lives. Named deviation: breaks lock (D3
        // only pre-empts acquisition). Player homing is
        // never decoyed (owner check).
        private static void TickChaffDecoy(PlayerShip ship)
        {
            if (ProjectileManager.proj_list == null)
                return;
            GameObject shipGo = ship == null
                ? null : ship.gameObject;
            int clearedNow = 0;
            foreach (var pool in ProjectileManager.proj_list)
            {
                if (pool == null)
                    continue;
                foreach (ProjElement pe in pool)
                {
                    if (pe == null || pe.c_proj == null)
                        continue;
                    Projectile proj = pe.c_proj;
                    if (!proj.m_alive ||
                        proj.m_homing_strength <= 0f)
                        continue;
                    GameObject owner = GetPrivateObject(
                        proj, "m_owner") as GameObject;
                    if (owner != null && shipGo != null &&
                        owner == shipGo)
                        continue;
                    object curTarget = GetPrivateObject(
                        proj, "m_cur_target");
                    float curStrength = GetPrivateFloat(
                        proj, "m_homing_cur_strength");
                    if (curTarget == null &&
                        curStrength <= 0f)
                        continue;
                    SetPrivateObject(proj, "m_cur_target",
                        null);
                    SetPrivateObject(proj,
                        "m_cur_target_robot", null);
                    SetPrivateObject(proj,
                        "m_cur_target_player", null);
                    SetPrivateFloat(proj,
                        "m_homing_cur_strength", 0f);
                    SetPrivateFloat(proj, "m_target_timer",
                        0.2f);
                    clearedNow++;
                }
            }
            if (clearedNow > 0)
            {
                // Attribute to the oldest live chaff group
                // (named approximation with stacked chaff).
                int group = -1;
                foreach (Deployed d in s_deployed)
                    if (d.Type == kChaff &&
                        (group < 0 || d.GroupId < group))
                        group = d.GroupId;
                if (group >= 0)
                {
                    int total;
                    s_chaffClears.TryGetValue(group,
                        out total);
                    if (total == 0)
                        Debug.Log(kTag + " chaff decoy " +
                            "first clear group=" + group +
                            " projectiles=" + clearedNow);
                    s_chaffClears[group] = total + clearedNow;
                }
            }
        }

        // Instant blast: linear falloff, LOS-gated
        // (BarrelBlast shape/mask), owner = player ship
        // for kill credit. GuideBot excluded (route
        // protection, BarrelBlast precedent).
        private static void Blast(Vector3 center,
            float maxDamage, float radiusM, string label,
            Player player, PlayerShip ship,
            float playerDirectDamage)
        {
            ExplosionArt(center);
            GameObject owner = ship != null
                ? ship.gameObject : null;
            int victims = 0;
            // Dec 26 2026: placed+matcen (blast victims
            // were matcen-only; BarrelBlast precedent).
            foreach (Robot robot in
                     RobotAi.AllRobotsCached())
                {
                    if (robot == null || robot.m_dying ||
                        robot.m_is_guide_bot)
                        continue;
                    float dist = Vector3.Distance(center,
                        robot.c_transform.position);
                    float dmg = BarrelBlast.BlastDamage(
                        maxDamage, dist, radiusM);
                    if (dmg <= 0f || !BlastLos(center,
                            robot.c_transform.position))
                        continue;
                    robot.ApplyDamage(MakeBlastInfo(owner,
                        dmg, center,
                        robot.c_transform.position));
                    victims++;
                    Debug.Log(kTag + " " + label + " blast " +
                        "hit target=" + robot.gameObject.name +
                        " dist=" + dist.ToString("F1") +
                        " dmg=" + dmg.ToString("F1"));
                }
            if (ship != null && !ship.m_dying)
            {
                float dist = Vector3.Distance(center,
                    ship.c_transform.position);
                float dmg = BarrelBlast.BlastDamage(
                    maxDamage, dist, radiusM) +
                    playerDirectDamage;
                if (dmg > 0f && BlastLos(center,
                        ship.c_transform.position))
                {
                    ship.ApplyDamage(MakeBlastInfo(owner,
                        dmg, center,
                        ship.c_transform.position));
                    victims++;
                    Debug.Log(kTag + " " + label + " blast " +
                        "hit target=player dist=" +
                        dist.ToString("F1") + " dmg=" +
                        dmg.ToString("F1"));
                }
            }
            try
            {
                float correction = D3Difficulty
                    .DestroyableDamageCorrection(
                        D3Difficulty.CurrentDifficulty());
                foreach (Destroyable dest in
                         UnityEngine.Object
                             .FindObjectsOfType<Destroyable>())
                {
                    if (dest == null || dest.m_dying ||
                        !dest.m_alive || dest.m_invulnerable)
                        continue;
                    if (dest.m_explode_type !=
                            Destroyable.ExplodeType.ALIEN_POD &&
                        dest.m_explode_type !=
                            Destroyable.ExplodeType.REACTOR &&
                        dest.m_explode_type !=
                            Destroyable.ExplodeType.NONE)
                        continue;
                    float dist = Vector3.Distance(center,
                        dest.transform.position);
                    float dmg = BarrelBlast.BlastDamage(
                        maxDamage, dist, radiusM) *
                        correction;
                    if (dmg <= 0f || !BlastLos(center,
                            dest.transform.position))
                        continue;
                    dest.ApplyDamage(MakeBlastInfo(owner,
                        dmg, center, dest.transform.position));
                    victims++;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " blast destroyables " +
                    "failed (fail open): " + ex.Message);
            }
            Debug.Log(kTag + " " + label + " blast pos=" +
                center.ToString("F1") + " radius=" +
                radiusM + "m victims=" + victims);
        }

        private static bool BlastLos(Vector3 center,
            Vector3 targetPos)
        {
            float dist = Vector3.Distance(center, targetPos);
            if (dist <= 0.05f)
                return true;
            Vector3 start = center +
                (targetPos - center).normalized * 0.05f;
            return !Physics.Linecast(start, targetPos,
                kLosMask);
        }

        private static DamageInfo MakeBlastInfo(
            GameObject owner, float damage, Vector3 center,
            Vector3 targetPos)
        {
            Vector3 dir = targetPos - center;
            if (dir.sqrMagnitude > 0.0001f)
                dir.Normalize();
            else
                dir = Vector3.up;
            return new DamageInfo
            {
                owner = owner,
                damage = damage,
                stun_multiplier = 0f,
                push_force = 0f,
                push_torque = 0f,
                pos = center,
                push_dir = dir,
                type = DamageType.EXPLOSIVE,
                weapon = ProjPrefab.none,
            };
        }

        private static void ExplosionArt(Vector3 pos)
        {
            try
            {
                ExplosionManager.CreateMinorExplosion(pos);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " explosion art failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // ---- Reflection helpers (D3Homing precedent) ----

        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        private static FieldInfo ProjField(string name)
        {
            FieldInfo f;
            if (!s_fieldCache.TryGetValue(name, out f))
            {
                f = typeof(Projectile).GetField(name,
                    BindingFlags.NonPublic |
                    BindingFlags.Public |
                    BindingFlags.Instance);
                s_fieldCache[name] = f;
            }
            return f;
        }

        private static object GetPrivateObject(
            Projectile proj, string name)
        {
            try
            {
                FieldInfo f = ProjField(name);
                return f == null ? null : f.GetValue(proj);
            }
            catch (Exception) { return null; }
        }

        private static float GetPrivateFloat(
            Projectile proj, string name)
        {
            try
            {
                FieldInfo f = ProjField(name);
                return f == null ? 0f
                    : (float)f.GetValue(proj);
            }
            catch (Exception) { return 0f; }
        }

        private static void SetPrivateObject(
            Projectile proj, string name, object value)
        {
            try
            {
                FieldInfo f = ProjField(name);
                if (f != null)
                    f.SetValue(proj, value);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " set " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        private static void SetPrivateFloat(
            Projectile proj, string name, float value)
        {
            try
            {
                FieldInfo f = ProjField(name);
                if (f != null)
                    f.SetValue(proj, value);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " set " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // ---- Wheel draw ----

        internal static void DrawWheel()
        {
            if (!s_wheelOpen)
                return;
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            float radius = Mathf.Min(Screen.width,
                Screen.height) * 0.23f;
            // Highlight (Dec 30, Jason: hard to see
            // down+right): dark panel, selected sector
            // gets a filled yellow box + black bold
            // large text, centre repeats selection big.
            Color oldColor = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(cx - radius - 150,
                cy - radius - 60, radius * 2 + 300,
                radius * 2 + 120),
                Texture2D.whiteTexture);
            GUI.color = oldColor;
            var style = new GUIStyle(GUI.skin.label);
            style.alignment = TextAnchor.MiddleCenter;
            style.fontSize = 19;
            for (int i = 0; i < kTypeCount; i++)
            {
                double a = i * 2.0 * Math.PI / kTypeCount;
                float x = cx + (float)Math.Sin(a) * radius;
                float y = cy - (float)Math.Cos(a) * radius;
                int count = CountOf(i);
                bool selected = i == s_wheelSector;
                if (selected)
                {
                    GUI.color = Color.yellow;
                    GUI.DrawTexture(
                        new Rect(x - 130, y - 24, 260, 48),
                        Texture2D.whiteTexture);
                    GUI.color = oldColor;
                }
                style.fontSize = selected ? 24 : 19;
                style.fontStyle = selected
                    ? FontStyle.Bold : FontStyle.Normal;
                style.normal.textColor = selected
                    ? Color.black
                    : count <= 0
                        ? new Color(0.6f, 0.6f, 0.6f)
                        : Color.white;
                GUI.Label(new Rect(x - 130, y - 24, 260, 48),
                    (selected ? "> " : "") +
                    kNames[i] + " x" + count, style);
            }
            style.fontSize = 26;
            style.fontStyle = FontStyle.Bold;
            style.normal.textColor = Color.cyan;
            int centre = s_wheelSector >= 0
                ? s_wheelSector : s_selected;
            GUI.Label(new Rect(cx - 200, cy - 20, 400, 40),
                kNames[centre] + " x" + CountOf(centre),
                style);
            GUI.color = oldColor;
        }

        // ---- Dev grant ----

        // uConsole "d3cm <gunboy|chaff|prox|seeker|betty|
        // all>": set counts to cap for flight proof on
        // levels with no countermeasure pickups (L1/L2).
        internal static void DevGrantCommand()
        {
            try
            {
                if (GameplayManager.IsMultiplayer ||
                    GameplayManager.Level == null ||
                    !GameplayManager.Level.IsAddOn ||
                    D3Sidecar.Get() == null)
                {
                    Debug.Log(kTag + " d3cm: not a D3 " +
                        "sidecar level.");
                    uConsole.Log("d3cm: not a D3 sidecar " +
                        "level");
                    return;
                }
                string arg = uConsole.GetNumParameters() > 0
                    ? uConsole.GetString() : "all";
                arg = arg.ToLowerInvariant();
                for (int i = 0; i < kTypeCount; i++)
                {
                    if (arg != "all" && arg != kLogNames[i])
                        continue;
                    if (i == kGunboy)
                    {
                        D3Sidecar.GunboyRecord gb =
                            PlayerWeapons.GunboySidecar;
                        PlayerWeapons.SetGunboyCount(
                            gb != null ? gb.Cap
                                : kGunboyCapFallback);
                    }
                    else
                    {
                        D3PickupCoverage.SetCounter(
                            kSpecIds[i], kCounterCap);
                    }
                }
                Debug.Log(kTag + " dev grant " + arg +
                    " counts=" + CountsSummary());
                uConsole.Log("d3cm " + arg + ": " +
                    CountsSummary());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " d3cm failed: " +
                    ex.Message);
            }
        }
    }

    public class D3CountermeasuresDriver : MonoBehaviour
    {
        private void Update() { D3Countermeasures.Tick(); }
        private void OnGUI()
        {
            D3Countermeasures.DrawWheel();
        }
    }

    // StartLevel: clear deployed objects, spawn driver.
    // Postfix priority 805 (lower runs first in the
    // postfix chain): after CampaignCarry (700), before
    // D3PickupCoverage derivation (812) and PlayerWeapons
    // (822) -- deployed clear/driver spawn depend on
    // neither derivation, and input tick gates on the
    // bound sidecar every frame.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(805)]
    internal static class D3Countermeasures_StartLevel
    {
        static void Postfix()
        {
            try { D3Countermeasures.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Countermeasure] StartLevel " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    // Gunboy bolt hit attribution + turret damage.
    [HarmonyPatch(typeof(Projectile), "ProcessCollision")]
    internal static class D3Countermeasures_ProcessCollision
    {
        static bool Prefix(Projectile __instance,
            GameObject collider)
        {
            return D3Countermeasures
                .OnProjectileCollision(__instance, collider);
        }
    }
}
