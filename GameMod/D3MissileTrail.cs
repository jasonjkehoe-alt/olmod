using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Missile trail desync fix (Dec 29 2026, Jason flight:
    // homing trail streaks higher/north to the wall while
    // the missile curves to the bot). Overload trails only
    // (Dec 28 reversal: D3 rsa smoke stays off, bot bolts
    // locked -- suppressed bolt trails are destroyed and
    // nulled before this runs, so they stay suppressed).
    //
    // Proven defects (dec29-guided-smart-trail.md):
    // A) grafts hid EVERY child Renderer, including the
    //    stock trail ParticleElement renderers parented
    //    at Fire -- trail visibility depended on pool
    //    restore order at equal Harmony priority.
    // B) pooled trail PE reuse never clears: stock
    //    StartParticleTrailRenderer calls
    //    ResetTrailRenderer (Clear) only for a newly
    //    created element; a pooled element keeps the
    //    previous shot's ribbon points and the emitter
    //    teleports -- a stale streak along the old path.
    //    The trail particle PE likewise replays uncleared.
    //
    // Fix, class-wide (player secondaries, Smart minis,
    // Swarm, bot missile-class, stock): graft hides
    // exclude trail PE renderers (IsTrailChild), and a
    // Fire postfix AFTER the grafts (priority 450 < 500)
    // enables + Clears both trail PEs, identity-syncs the
    // emitter under the projectile, forces world-space
    // simulation and inherit-velocity off.

    // Plain pure core (harness-loadable, no Unity fields).
    internal static class D3TrailSyncCore
    {
        // Graft hide decision: hide a stock renderer only
        // when it is neither the D3 visual nor a trail PE
        // child. Trail renderers always survive the graft.
        public static bool HideRenderer(bool isVisual,
            bool isTrailChild)
        {
            return !isVisual && !isTrailChild;
        }

        // Fire sync decision: sync a trail PE that stock
        // Fire left attached (non-null). Suppressed bot
        // bolt trails are destroyed + nulled upstream, so
        // a null PE must stay untouched (bolts locked).
        public static bool SyncTrail(bool pePresent)
        {
            return pePresent;
        }

        // Smart burst cap (Dec 29): stock Nova Explode
        // spawns 5 azimuth x bomblet angles = 15 minis
        // (18 at LEVEL_2B); D3 Smart spawns exactly the
        // sidecar spawn_count (5) green homers. While a
        // burst is armed, keep minis until the cap, kill
        // the rest. Unarmed (stock/other) minis keep.
        // Returns 1 keep, 0 kill.
        public static int SmartMiniDecision(bool armed,
            int remaining)
        {
            if (!armed)
                return 1;
            return remaining > 0 ? 1 : 0;
        }

        // Burst arm window: minis fire synchronously
        // inside Explode; 1 s covers any deferred spawn
        // without swallowing a later unrelated mini.
        public const float kSmartBurstWindowS = 1f;
        public static bool BurstArmed(float now,
            float armedUntil)
        {
            return armedUntil > 0f && now <= armedUntil;
        }
    }

    internal static class D3MissileTrail
    {
        private const string kTag = "[D3MissileTrail]";
        private static readonly string[] kTrailFields = {
            "m_trail_effect_pe", "m_trail_renderer_pe" };
        private static readonly HashSet<string> s_logged =
            new HashSet<string>();

        private static FieldInfo Field(Type t, string name)
        {
            return t.GetField(name,
                BindingFlags.NonPublic |
                BindingFlags.Public |
                BindingFlags.Instance);
        }

        private static ParticleElement TrailPe(
            Projectile proj, string fieldName)
        {
            FieldInfo f = Field(typeof(Projectile),
                fieldName);
            if (f == null)
                return null;
            return f.GetValue(proj) as ParticleElement;
        }

        private static Transform PeTransform(
            ParticleElement pe)
        {
            if (pe == null)
                return null;
            FieldInfo f = Field(typeof(ParticleElement),
                "c_transform");
            if (f == null)
                return null;
            return f.GetValue(pe) as Transform;
        }

        // True when the renderer lives under either stock
        // trail PE of this projectile. Graft hides call
        // this so the Overload trail survives the graft
        // (defect A) regardless of postfix order.
        internal static bool IsTrailChild(Projectile proj,
            Renderer mr)
        {
            if (proj == null || mr == null)
                return false;
            try
            {
                foreach (string name in kTrailFields)
                {
                    Transform peT = PeTransform(
                        TrailPe(proj, name));
                    if (peT != null &&
                        mr.transform.IsChildOf(peT))
                        return true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " IsTrailChild failed " +
                    "(fail open): " + ex.Message);
            }
            return false;
        }

        // Enable + Clear + identity-sync both trail PEs
        // on Fire (defect B: pooled reuse streak). Fail
        // open per PE; never throws into Fire.
        internal static void SyncOnFire(Projectile proj)
        {
            if (proj == null)
                return;
            try
            {
                int synced = 0;
                foreach (string name in kTrailFields)
                {
                    ParticleElement pe =
                        TrailPe(proj, name);
                    if (!D3TrailSyncCore.SyncTrail(
                            pe != null))
                        continue;
                    Transform peT = PeTransform(pe);
                    if (peT == null)
                        continue;
                    // Identity-sync the emitter under the
                    // projectile: pooled reuse may carry a
                    // detached/offset transform.
                    if (proj.c_transform != null &&
                        peT.parent != proj.c_transform)
                        peT.SetParent(proj.c_transform,
                            false);
                    peT.localPosition = Vector3.zero;
                    peT.localRotation = Quaternion.identity;
                    peT.localScale = Vector3.one;
                    peT.gameObject.SetActive(true);
                    foreach (Renderer mr in
                             peT.GetComponentsInChildren<
                                 Renderer>(true))
                        if (mr != null)
                            mr.enabled = true;
                    // Ribbon: drop the previous shot's
                    // points (stock only clears new PEs).
                    pe.ResetTrailRenderer();
                    foreach (TrailRenderer tr in
                             peT.GetComponentsInChildren<
                                 TrailRenderer>(true))
                        if (tr != null)
                            tr.Clear();
                    // Particles: drop pooled leftovers,
                    // world space so emitted points stay
                    // on the flown path, no velocity
                    // inheritance pushing them off it.
                    foreach (ParticleSystem ps in
                             peT.GetComponentsInChildren<
                                 ParticleSystem>(true))
                    {
                        if (ps == null)
                            continue;
                        ps.Clear(true);
                        ParticleSystem.MainModule main =
                            ps.main;
                        main.simulationSpace =
                            ParticleSystemSimulationSpace
                                .World;
                        ParticleSystem
                            .InheritVelocityModule iv =
                            ps.inheritVelocity;
                        iv.mode =
                            ParticleSystemInheritVelocityMode
                                .Initial;
                        iv.curveMultiplier = 0f;
                        if (!ps.isPlaying)
                            ps.Play(true);
                    }
                    synced++;
                }
                if (synced > 0)
                {
                    string key = proj.m_type.ToString();
                    if (s_logged.Add(key))
                        Debug.Log(kTag + " trail synced " +
                            key + " pes=" + synced +
                            " cleared+identity+world");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SyncOnFire failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // Kill both trail PEs outright (Smart burst extras
        // over the D3 cap): clear, destroy, null the
        // fields so DieNoExplode cannot detach a stale
        // streak into the world.
        internal static void KillTrails(Projectile proj)
        {
            if (proj == null)
                return;
            try
            {
                foreach (string name in kTrailFields)
                {
                    FieldInfo f = Field(
                        typeof(Projectile), name);
                    if (f == null)
                        continue;
                    ParticleElement pe =
                        f.GetValue(proj) as ParticleElement;
                    if (pe != null)
                    {
                        Transform peT = PeTransform(pe);
                        if (peT != null)
                        {
                            foreach (TrailRenderer tr in
                                     peT
                                     .GetComponentsInChildren<
                                         TrailRenderer>(
                                             true))
                                if (tr != null)
                                    tr.Clear();
                            foreach (ParticleSystem ps in
                                     peT
                                     .GetComponentsInChildren<
                                         ParticleSystem>(
                                             true))
                                if (ps != null)
                                    ps.Clear(true);
                        }
                        pe.Destroy();
                        f.SetValue(proj, null);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " KillTrails failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    // After every graft/suppression postfix (500) and
    // before the Gyro tint capture (400): whatever trail
    // PEs stock Fire left attached get enabled + cleared
    // + identity-synced. Suppressed bot-bolt trails are
    // null here and stay suppressed (bolts locked).
    [HarmonyPatch(typeof(Projectile), "Fire")]
    public class D3MissileTrail_ProjectileFire
    {
        [HarmonyPriority(450)]
        static void Postfix(Projectile __instance)
        {
            D3MissileTrail.SyncOnFire(__instance);
        }
    }
}
