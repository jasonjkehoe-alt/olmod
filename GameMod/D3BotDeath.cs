using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 bot-death fireball (Dec 26 2026, Jason L5 flight:
    // "some bots explode into a thousand particles that fill
    // the room and fade"; slice dec26-particles-slice.md).
    //
    // Root: bot death visual was never converted. Props die
    // with the D3 fireball (D3DeathExplosion, Dec 20), bots
    // kept stock Robot.ExplodeNow: instant burst ids
    // 55/60/62/63/64/65 (RECOILB Squid FIREY case-0 alone
    // ~254-390 by the stock formula, m_explosion_size 1.15),
    // ExplosionManager flash/core/exit elements, alien/super
    // StartParticleInstant 29/61, then ExplodeProcessMain-
    // Children turns every stock child-prop into RobotDebris
    // with fire/smoke/spark trails (0.2-5 s) plus shatter
    // emits (ids 13-18). Total plausibly 700-1500 particles
    // per Squid death; 79 of 80 logged L5 deaths were Squid.
    //
    // D3 truth: generic/robot death with DF_FIREBALL +
    // DF_BREAKS_APART is one fireball sprite animation
    // (~1 s, sized to the object) + explode sound. No burst,
    // no trails. This consumer is that, for every bot type:
    //
    //   * D3 sidecar-bound SP only (D3UpgradeScreen.IsD3Level,
    //     the trichord gate): vanilla / MP / CM untouched.
    //   * GuideBot excluded (its death/respawn is not
    //     converted; protecting the flight-proven route).
    //     Boss carriers included -- all bot types -- only
    //     the particle visual changes; boss split / lockdown
    //     / blur in ExplodeNow run stock.
    //   * Prefix on Robot.ExplodeNow captures position +
    //     visible-bounds diameter and raises a suppression
    //     frame for the call duration (stack, nested deaths
    //     safe). While a frame is up, the stock death-visual
    //     entry points below are suppressed and debris
    //     assignment is forced to INSTANT_DISAPPEAR (stock
    //     child-props vanish: no RobotDebris, no trails, no
    //     shatter -- ShatterPieceEffect itself is suppressed,
    //     INSTANT_DISAPPEAR alone still shatters ids 14-18).
    //   * Everything else in ExplodeNow runs stock: sounds
    //     (DoorBotSounds death-cue swap stands, so the
    //     fireball spawns silent -- one explode sound, not
    //     two), drops, master-list removal, boss handling,
    //     destroy timer. triggered_on_death is StartExploding,
    //     outside the frame, untouched.
    //   * Finalizer spawns D3DeathExplosion at the captured
    //     position, diameter = bot bounds (fallback
    //     m_explosion_size x 2 m), and logs one
    //     [D3BotDeath] line per death with the suppressed
    //     count so the next flight log proves it per kill.
    //   * Robot carriers already bound by BarrelBlast
    //     (tank/turret generic deaths) already get their D3
    //     fireball + shockwave there, possibly at a D3 death
    //     delay: suppression still applies, spawn does not
    //     double. Props (Destroyable path) are never inside
    //     a frame: prop control unchanged.
    //
    // Named earmarks: D3 breaks-apart submodel debris is not
    // recreated (fireball + vanish, like props today);
    // robot-page death_types/delay/shockwave table is not in
    // the sidecar yet (BarrelBlast covers bound carriers);
    // dying-trail particle elements already alive at
    // ExplodeNow keep stock DelayedDestroy detach.
    internal static class D3BotDeath
    {
        private const string kTag = "[D3BotDeath]";

        // Pure decisions (verifier reflection).
        public static bool ShouldConvert(bool isD3Level,
            bool isGuideBot)
        {
            return isD3Level && !isGuideBot;
        }

        // StartAndEmitParticleInstant ids ExplodeNow emits:
        // burst 55/60/62/63/64/65, plus 56/59 (child-prop
        // break-off bursts in the same stock family).
        public static bool SuppressInstantEmitId(int ppIdx)
        {
            return ppIdx == 55 || ppIdx == 56 || ppIdx == 59
                || ppIdx == 60 || ppIdx == 62 || ppIdx == 63
                || ppIdx == 64 || ppIdx == 65;
        }

        // StartAndEmitParticle ids: shatter 14/16/17/18,
        // alien dissolve 15.
        public static bool SuppressEmitId(int ppIdx)
        {
            return ppIdx >= 14 && ppIdx <= 18;
        }

        // StartParticleInstant ids: alien 29, boss-stage
        // 57/58, super 61.
        public static bool SuppressInstantParticleId(int ppIdx)
        {
            return ppIdx == 29 || ppIdx == 57 || ppIdx == 58
                || ppIdx == 61;
        }

        // Fireball diameter: bot bounds when measured, else
        // stock explosion size x 2 m; clamped to the prop
        // fireball range.
        public static float DiameterM(float boundsMaxDimM,
            float explosionSize)
        {
            float d = boundsMaxDimM > 0f
                ? boundsMaxDimM
                : explosionSize * 2f;
            if (d <= 0f)
                d = 2f;
            if (d < 0.5f)
                d = 0.5f;
            if (d > 18f)
                d = 18f;
            return d;
        }

        private class Frame
        {
            public int RobotId;
            public Vector3 Pos;
            public float Diameter;
            public string Label;
            public bool BarrelOwnsFireball;
            public int SuppressedAtStart;
        }

        private static readonly List<Frame> s_frames =
            new List<Frame>();
        private static int s_suppressedTotal;

        internal static bool SuppressionActive
        {
            get { return s_frames.Count > 0; }
        }

        internal static void CountSuppressed(int n)
        {
            s_suppressedTotal += n;
        }

        // Visible mesh bounds diameter, captured before
        // ExplodeNow hides/detaches anything. Grafted D3
        // parts render; hidden stock carrier parts do not.
        private static float BoundsMaxDim(Robot robot)
        {
            try
            {
                Renderer[] rends = robot
                    .GetComponentsInChildren<Renderer>(true);
                bool have = false;
                Bounds bb = new Bounds();
                foreach (Renderer r in rends)
                {
                    if (r == null || !r.enabled
                        || !r.gameObject.activeInHierarchy)
                        continue;
                    if (!(r is MeshRenderer)
                        && !(r is SkinnedMeshRenderer))
                        continue;
                    if (!have)
                    {
                        bb = r.bounds;
                        have = true;
                    }
                    else
                        bb.Encapsulate(r.bounds);
                }
                if (!have)
                    return 0f;
                return Mathf.Max(bb.size.x,
                    Mathf.Max(bb.size.y, bb.size.z));
            }
            catch
            {
                return 0f;
            }
        }

        internal static void BeginDeath(Robot robot)
        {
            if (robot == null)
                return;
            bool guide = robot.robot_type
                == EnemyType.GUIDEBOT;
            if (!ShouldConvert(
                    D3UpgradeScreen.IsD3Level(), guide))
                return;
            float maxDim = BoundsMaxDim(robot);
            s_frames.Add(new Frame
            {
                RobotId = robot.GetInstanceID(),
                Pos = robot.transform.position,
                Diameter = DiameterM(maxDim,
                    robot.m_explosion_size),
                Label = robot.robot_type.ToString(),
                BarrelOwnsFireball =
                    BarrelBlast.HasRobotDeathFireball(robot),
                SuppressedAtStart = s_suppressedTotal,
            });
        }

        internal static void EndDeath(Robot robot)
        {
            if (s_frames.Count == 0)
                return;
            Frame frame = s_frames[s_frames.Count - 1];
            // Only pop our own frame; a mismatched top means
            // BeginDeath declined (vanilla/GuideBot) or an
            // inner death already closed.
            if (robot != null
                && frame.RobotId != robot.GetInstanceID())
                return;
            s_frames.RemoveAt(s_frames.Count - 1);
            int suppressed = s_suppressedTotal
                - frame.SuppressedAtStart;
            if (!frame.BarrelOwnsFireball)
                D3DeathExplosion.Spawn(frame.Pos,
                    frame.Diameter, frame.Label,
                    playSound: false);
            Debug.Log(kTag + " " + frame.Label
                + " diameter="
                + frame.Diameter.ToString("0.0")
                + "m suppressed=" + suppressed
                + (frame.BarrelOwnsFireball
                    ? " fireball=BarrelBlast" : " fireball=D3"));
        }
    }

    [HarmonyPatch(typeof(Robot), "ExplodeNow")]
    public class Robot_ExplodeNow_D3BotDeath
    {
        static void Prefix(Robot __instance)
        {
            try { D3BotDeath.BeginDeath(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3BotDeath] begin failed"
                    + " (fail open): " + ex.Message);
            }
        }

        static Exception Finalizer(Exception __exception,
            Robot __instance)
        {
            try { D3BotDeath.EndDeath(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3BotDeath] end failed"
                    + " (fail open): " + ex.Message);
            }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ParticleSubManager),
        "StartAndEmitParticleInstant")]
    public class ParticleSubManager_InstantEmit_D3BotDeath
    {
        static bool Prefix(int pp_idx, int emit_count)
        {
            if (D3BotDeath.SuppressionActive
                && D3BotDeath.SuppressInstantEmitId(pp_idx))
            {
                D3BotDeath.CountSuppressed(emit_count);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ParticleSubManager),
        "StartAndEmitParticle")]
    public class ParticleSubManager_Emit_D3BotDeath
    {
        static bool Prefix(int pp_idx, int emit_count,
            ref ParticleElement __result)
        {
            if (D3BotDeath.SuppressionActive
                && D3BotDeath.SuppressEmitId(pp_idx))
            {
                D3BotDeath.CountSuppressed(emit_count);
                __result = null;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ParticleSubManager),
        "StartParticleInstant")]
    public class ParticleSubManager_Instant_D3BotDeath
    {
        static bool Prefix(int pp_idx)
        {
            if (D3BotDeath.SuppressionActive
                && D3BotDeath.SuppressInstantParticleId(pp_idx))
            {
                D3BotDeath.CountSuppressed(1);
                return false;
            }
            return true;
        }
    }

    // ExplosionManager flash/core/exit elements are the
    // stock fireball core; the D3 sprite replaces them.
    [HarmonyPatch(typeof(ExplosionManager),
        "CreateRandomExplosionFlash")]
    public class ExplosionManager_Flash_D3BotDeath
    {
        static bool Prefix()
        {
            if (!D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }

    [HarmonyPatch(typeof(ExplosionManager),
        "CreateRandomExplosionCore",
        new Type[] { typeof(Transform), typeof(float),
            typeof(float) })]
    public class ExplosionManager_Core_D3BotDeath
    {
        static bool Prefix()
        {
            if (!D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }

    [HarmonyPatch(typeof(ExplosionManager),
        "CreateExitExplosion2")]
    public class ExplosionManager_Exit_D3BotDeath
    {
        static bool Prefix()
        {
            if (!D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }

    // Debris: force vanish, and suppress the shatter emit
    // INSTANT_DISAPPEAR would otherwise still fire.
    [HarmonyPatch(typeof(DebrisManager),
        "AssignDebrisPropsExecute")]
    public class DebrisManager_Execute_D3BotDeath
    {
        static void Prefix(ref DebrisType dt)
        {
            if (D3BotDeath.SuppressionActive)
                dt = DebrisType.INSTANT_DISAPPEAR;
        }
    }

    [HarmonyPatch(typeof(DebrisManager),
        "ShatterPieceEffect")]
    public class DebrisManager_Shatter_D3BotDeath
    {
        static bool Prefix()
        {
            if (!D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }
}
