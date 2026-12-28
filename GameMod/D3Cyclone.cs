using System;
using System.Collections.Generic;
using System.Reflection;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Cyclone main pod + Swarm spawn, shared player/enemy
    // consumer (Dec 28 2026 unit3, Jason go reversing the
    // Dec 27 dumbfire call; weapon-renders audit).
    //
    // D3 truth (Cyclone Pack page, same player/enemy):
    // main pod CycloneProjectile.OOF, speed 16 m/s, life
    // 0.6 s, damage 10+10, PF_HOMING fov_dot 0.4, thrust
    // 2 s, phys mass 0.5 drag 1 full_thrust 80 rotdrag
    // 0.05 full_rotthrust 13000 (terminal turn 1428 deg/s
    // bang-bang, tau mass/rotdrag = 10 s, so delivered
    // heading change over the 0.6 s / 9.6 m flight is
    // small -- why Dec 27 read dumbfire; the visible
    // homing is the Swarm). On TIMEOUT only (not impact)
    // it spawns Swarm x6: 1 centre + 5 ring at 22.5 deg.
    // Swarm page: damage 18, life 10 s, thrust 15 s,
    // speed 2.2 -> terminal 18 m/s (full_thrust 90 /
    // drag 1 x 0.2), homing fov 0.4, phys mass 0.3 drag
    // 1 rotdrag 0.12 full_rotthrust 10000 (terminal turn
    // 458 deg/s, tau 2.5 s), smoke rsa trail. Every
    // number rides the sidecar player_secondaries
    // Cyclone record (index 8) + its spawn block, read
    // by BOTH sides: one page, one consumer, no second
    // copy of the numbers for bots.
    //
    // Before unit3: player main homed (D3Homing) with no
    // spawn; enemy main was explicit dumbfire 0.0 with
    // no spawn, no cyclone preload in BotWeapons (tinted
    // proj_beam streak, trails suppressed). Now: enemy
    // main tracks in D3Homing enemy-team mode (acquires
    // the player ship, chaff pre-lock), both mains spawn
    // the Swarm ring on timeout, Swarm shots track in
    // D3Homing (player team -> robots, enemy -> player)
    // with rsa trails. mesh_swarm is NOT in poc (poc
    // rebuild unsafe, named earmark): Swarm visual is
    // stock carrier hidden (player) / stock flak body
    // (enemy, pool-restore captured) + rsa trail + light
    // until swarm.OOF is exported to poc.
    internal static class D3Cyclone
    {
        private const string kTag = "[D3Cyclone]";

        // Pure ring geometry (offline-verifier driven):
        // index 0 = centre (0 deg), 1..5 = ring at
        // 22.5 deg, azimuth (index-1)*72 deg.
        internal static float SwarmRingAngleDeg(int index)
        {
            return index <= 0 ? 0f : 22.5f;
        }

        internal static float SwarmAzimuthDeg(int index)
        {
            return index <= 0 ? 0f : (index - 1) * 72f;
        }

        // Pure spawn gate: D3 spawns on timeout only.
        internal static bool SpawnOnDeath(float ageS,
            float lifeS)
        {
            return lifeS > 0f && ageS >= lifeS - 0.15f;
        }

        private class MainState
        {
            public Projectile Proj;
            public bool EnemyTeam;
            public GameObject OwnerGo;
            public D3Sidecar.PlayerSecondaryRecord Rec;
            public float BornAt;
            public Vector3 LastPos;
            public Vector3 LastDir;
            public bool Spawned;
        }

        private static readonly Dictionary<int, MainState>
            s_mains = new Dictionary<int, MainState>();
        private static MainState s_pendingSwarm;
        private static bool s_swarmLogged;
        private static bool s_meshMissingLogged;
        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        internal static void Clear()
        {
            s_mains.Clear();
            s_pendingSwarm = null;
        }

        // Cyclone page from the sidecar (index 8), the
        // shared truth for both sides. Null = no page,
        // caller keeps dumbfire/no-spawn fail-open.
        internal static D3Sidecar.PlayerSecondaryRecord
            Page()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            D3Sidecar.PlayerSecondaryRecord rec =
                PlayerSecondaries.Record(data, 8);
            if (rec == null || rec.SpawnCount <= 0)
                return null;
            return rec;
        }

        internal static void TrackMain(Projectile proj,
            bool enemyTeam, GameObject ownerGo,
            D3Sidecar.PlayerSecondaryRecord rec)
        {
            if (proj == null || rec == null)
                return;
            Vector3 dir = Vector3.forward;
            if (proj.c_rigidbody != null &&
                proj.c_rigidbody.velocity.sqrMagnitude >
                    0.0001f)
                dir = proj.c_rigidbody.velocity.normalized;
            s_mains[proj.GetInstanceID()] = new MainState
            {
                Proj = proj,
                EnemyTeam = enemyTeam,
                OwnerGo = ownerGo,
                Rec = rec,
                BornAt = Time.time,
                LastPos = proj.transform.position,
                LastDir = dir,
            };
            Debug.Log(kTag + " main tracked team=" +
                (enemyTeam ? "enemy" : "player") +
                " life=" + rec.LifeS + " spawn=" +
                rec.SpawnName + " x" + rec.SpawnCount);
        }

        // Per-frame: remember pos/dir so a timeout death
        // between Explode calls still spawns at the
        // burst point; lifetime expiry without Explode
        // spawns here.
        internal static void Tick()
        {
            if (s_mains.Count == 0)
                return;
            var dead = new List<int>();
            foreach (KeyValuePair<int, MainState> kv in
                     s_mains)
            {
                MainState st = kv.Value;
                Projectile proj = st.Proj;
                if (proj == null || !proj.m_alive)
                {
                    dead.Add(kv.Key);
                    float age = Time.time - st.BornAt;
                    if (!st.Spawned &&
                        SpawnOnDeath(age, st.Rec.LifeS))
                    {
                        st.Spawned = true;
                        SpawnSwarm(st, st.LastPos,
                            st.LastDir);
                    }
                    continue;
                }
                st.LastPos = proj.transform.position;
                if (proj.c_rigidbody != null &&
                    proj.c_rigidbody.velocity
                        .sqrMagnitude > 0.0001f)
                    st.LastDir = proj.c_rigidbody.velocity
                        .normalized;
            }
            foreach (int id in dead)
                s_mains.Remove(id);
        }

        // Explode postfix (both teams): timeout explode
        // spawns the ring; impact explode does not (D3).
        internal static bool AfterExplode(Projectile proj)
        {
            if (proj == null)
                return false;
            MainState st;
            if (!s_mains.TryGetValue(proj.GetInstanceID(),
                    out st))
                return false;
            s_mains.Remove(proj.GetInstanceID());
            float age = Time.time - st.BornAt;
            Vector3 pos = proj.c_transform != null
                ? proj.c_transform.position
                : st.LastPos;
            if (!st.Spawned &&
                SpawnOnDeath(age, st.Rec.LifeS))
            {
                st.Spawned = true;
                SpawnSwarm(st, pos, st.LastDir);
            }
            else
            {
                Debug.Log(kTag + " main impact age=" +
                    age.ToString("0.00") + " life=" +
                    st.Rec.LifeS +
                    " no swarm (timeout only)");
            }
            return true;
        }

        private static void SpawnSwarm(MainState st,
            Vector3 pos, Vector3 dir)
        {
            D3Sidecar.PlayerSecondaryRecord rec = st.Rec;
            int count = rec.SpawnCount;
            Vector3 fwd = dir.sqrMagnitude > 0.0001f
                ? dir.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            if (right.sqrMagnitude < 0.0001f)
                right = Vector3.Cross(Vector3.right, fwd);
            right.Normalize();
            Vector3 up = Vector3.Cross(fwd, right);
            Player player = GameManager.m_local_player;
            int fired = 0;
            for (int i = 0; i < count; i++)
            {
                float ring = SwarmRingAngleDeg(i) *
                    Mathf.Deg2Rad;
                float az = SwarmAzimuthDeg(i) *
                    Mathf.Deg2Rad;
                Vector3 d = fwd * Mathf.Cos(ring) +
                    (right * Mathf.Cos(az) +
                     up * Mathf.Sin(az)) *
                    Mathf.Sin(ring);
                d.Normalize();
                s_pendingSwarm = st;
                try
                {
                    if (st.EnemyTeam)
                    {
                        ProjectileManager.FireProjectile(
                            ProjPrefab.proj_flak_cannon,
                            pos, Quaternion.LookRotation(d),
                            st.OwnerGo, 0f, ProjTeam.ENEMY,
                            WeaponUnlock.LEVEL_0, true,
                            -1, -1);
                    }
                    else
                    {
                        if (player == null)
                            break;
                        ProjectileManager.PlayerFire(
                            player,
                            ProjPrefab.proj_flak_cannon,
                            pos, Quaternion.LookRotation(d),
                            0f, WeaponUnlock.LEVEL_0, true,
                            0);
                    }
                    fired++;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " swarm fire failed " +
                        "(fail open): " + ex.Message);
                }
                finally
                {
                    s_pendingSwarm = null;
                }
            }
            Debug.Log(kTag + " swarm spawn team=" +
                (st.EnemyTeam ? "enemy" : "player") +
                " count=" + fired + "/" + count +
                " dmg=" + rec.SpawnGenericDamage +
                " speed=" + rec.SpawnSpeedMps +
                "->terminal life=" + rec.SpawnLifeS +
                " trail=" + (rec.SpawnSmoke ?? "rsa"));
        }

        // Swarm shot graft, called synchronously from
        // the Projectile.Fire postfix of the owning
        // consumer (PlayerSecondaries player side,
        // BotWeapons enemy side) while s_pendingSwarm
        // is set. Returns false when not our shot.
        internal static bool TryApplySwarmShot(
            Projectile proj, ProjTeam team)
        {
            MainState st = s_pendingSwarm;
            if (st == null || proj == null)
                return false;
            if (st.EnemyTeam != (team == ProjTeam.ENEMY))
                return false;
            D3Sidecar.PlayerSecondaryRecord rec = st.Rec;
            SetPrivateFloat(proj, "m_damage",
                rec.SpawnGenericDamage);
            proj.m_damage_robot = rec.SpawnGenericDamage;
            proj.m_damage_player = rec.SpawnGenericDamage;
            if (rec.SpawnLifeS > 0f)
                SetPrivateFloat(proj, "m_lifetime",
                    rec.SpawnLifeS);
            if (proj.c_rigidbody != null)
            {
                Vector3 vel = proj.c_rigidbody.velocity;
                if (vel.sqrMagnitude > 0.0001f &&
                    rec.SpawnSpeedMps > 0f)
                    proj.c_rigidbody.velocity =
                        vel.normalized * rec.SpawnSpeedMps;
                proj.c_rigidbody.drag = 0f;
                proj.c_rigidbody.angularVelocity =
                    Vector3.zero;
            }
            proj.m_acceleration = 0f;
            proj.m_lockon_sound = !st.EnemyTeam;
            D3Homing.Track(proj,
                rec.SpawnName ?? "Swarm",
                rec.SpawnHomingFov, 100f,
                rec.SpawnThrustTimeS,
                rec.SpawnSpeedMps,
                rec.SpawnPhysFullRotthrust,
                rec.SpawnPhysRotdrag,
                rec.SpawnPhysMass,
                rec.SpawnPhysDrag,
                rec.SpawnPhysFullThrust,
                st.EnemyTeam);
            D3WeaponTrail.Track(proj,
                !string.IsNullOrEmpty(rec.SpawnSmoke)
                    ? rec.SpawnSmoke : "rsa",
                rec.SpawnName ?? "Swarm");
            if (!s_meshMissingLogged)
            {
                s_meshMissingLogged = true;
                Debug.Log(kTag + " mesh_swarm not in poc " +
                    "(earmark: swarm.OOF export); swarm " +
                    "visual = rsa trail + light + carrier");
            }
            if (!s_swarmLogged)
            {
                s_swarmLogged = true;
                Debug.Log(kTag + " swarm shot grafted dmg=" +
                    rec.SpawnGenericDamage + " life=" +
                    rec.SpawnLifeS + " fov=" +
                    rec.SpawnHomingFov);
            }
            return true;
        }

        private static void SetPrivateFloat(object obj,
            string name, float value)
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
    }
}
