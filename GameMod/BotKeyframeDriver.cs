using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Bot keyframe driver (bot completion, Dec 15 2026):
    // poses the hierarchical moving_smN enemy prefabs
    // (tools/export_bot_rig.py + SetupPropAssets rig branch)
    // from sidecar keyframes[] anim ranges, so L1/L2 bots
    // move with their D3 animation instead of riding a flat
    // mesh. Identity is BotWeapons' latch (per-instance,
    // matcen-aware; never enemy_type alone) -- this driver
    // is notified on latch/spawn and binds the gname's
    // keyframe record to the robot's own hierarchy.
    //
    // Anim selection (D3 aistruct_external.h enum, verified
    // in source): AS_ALERT 0, AS_DEATH 1, AS_MELEE1 6,
    // AS_IDLE 10, AS_QUIRK 11, AS_FLINCH 12. Class index =
    // movement type (standing 0 / flying 1 / rolling 2 /
    // walking 3); the record's ranges are searched by
    // (anim) preferring the class the record carries most
    // ranges for, so no per-bot table is hardcoded.
    // Selector inputs are observable stock state: dying,
    // hp drop (flinch), player distance vs AI_awaken_dist
    // (alert), melee range, else idle. Death keeps the
    // stock explosion (named: AS_DEATH pose not driven).
    //
    // Fail-open: no record / playback not general / carrier
    // lacks a track child = stock stands, logged once.
    // Swatter never latches here (turret driver owns it; its
    // record has 0 anim ranges). GuideBot excluded by the
    // BotWeapons eligibility gate upstream.
    internal static class BotKeyframeDriver
    {
        internal const string kTag = "[D3BotKeyframes]";

        internal const int AS_ALERT = 0;
        internal const int AS_DEATH = 1;
        internal const int AS_MELEE1 = 6;
        internal const int AS_IDLE = 10;
        internal const int AS_QUIRK = 11;
        internal const int AS_FLINCH = 12;

        private static readonly Dictionary<int, BotKeyframeMotion>
            s_drivers = new Dictionary<int, BotKeyframeMotion>();
        private static readonly HashSet<string> s_logged =
            new HashSet<string>();

        // Pure selector (offline-verifier driven): which D3
        // anim index for this observable state.
        internal static int SelectAnim(bool dying, bool flinching,
            bool alert, bool meleeRange, bool hasMelee,
            bool hasAlert, bool hasIdle)
        {
            if (dying)
                return -1; // stock explosion stands
            if (flinching)
                return AS_FLINCH;
            if (alert && meleeRange && hasMelee)
                return AS_MELEE1;
            if (alert && hasAlert)
                return AS_ALERT;
            if (hasIdle)
                return AS_IDLE;
            if (hasAlert)
                return AS_ALERT;
            return -1;
        }

        // Best range for an anim index: prefer the movement
        // class with the most ranges in the record (the
        // bot's own class), then any class.
        internal static D3Sidecar.KeyframeAnimRecord RangeFor(
            D3Sidecar.KeyframeRecord rec, int anim)
        {
            if (rec == null)
                return null;
            var classCount = new Dictionary<int, int>();
            foreach (D3Sidecar.KeyframeAnimRecord a in rec.Anims)
            {
                int n;
                classCount.TryGetValue(a.Class, out n);
                classCount[a.Class] = n + 1;
            }
            int bestClass = -1, bestCount = -1;
            foreach (KeyValuePair<int, int> kv in classCount)
                if (kv.Value > bestCount)
                {
                    bestCount = kv.Value;
                    bestClass = kv.Key;
                }
            D3Sidecar.KeyframeAnimRecord fallback = null;
            foreach (D3Sidecar.KeyframeAnimRecord a in rec.Anims)
            {
                if (a.Anim != anim)
                    continue;
                if (a.Class == bestClass)
                    return a;
                if (fallback == null)
                    fallback = a;
            }
            return fallback;
        }

        internal static void OnLatched(Robot robot, string gname)
        {
            try
            {
                if (robot == null || gname == null)
                    return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                D3Sidecar.KeyframeRecord rec =
                    KeyframePlayer.RecordForGname(data, gname);
                if (!KeyframePlayer.IsPlayable(rec)
                    || rec.Anims.Count == 0)
                {
                    if (s_logged.Add("noplay:" + gname))
                        Debug.Log(kTag + " " + gname
                            + " not keyframe-driven ("
                            + (rec == null ? "no record"
                               : rec.Playback + ", "
                                 + rec.Anims.Count + " ranges")
                            + "); stock stands");
                    return;
                }
                int id = robot.GetInstanceID();
                BotKeyframeMotion motion;
                if (!s_drivers.TryGetValue(id, out motion)
                    || motion == null)
                {
                    motion = robot.gameObject
                        .GetComponent<BotKeyframeMotion>();
                    if (motion == null)
                        motion = robot.gameObject
                            .AddComponent<BotKeyframeMotion>();
                    s_drivers[id] = motion;
                }
                motion.Bind(robot, rec, gname);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " OnLatched failed (fail open): "
                    + ex.Message);
            }
        }

        internal static void ClearAll(string why)
        {
            foreach (KeyValuePair<int, BotKeyframeMotion> kv
                     in s_drivers)
                if (kv.Value != null)
                    kv.Value.ResetPose();
            s_drivers.Clear();
            s_logged.Clear();
        }
    }

    // Per-robot animator: owns one KeyframeMotion bind and
    // the state->range selection loop. Pose blend: range
    // switches restart the cycle (D3 ai_do_animation shape);
    // the bracket sampler keeps sparse tracks smooth.
    public class BotKeyframeMotion : MonoBehaviour
    {
        private Robot m_robot;
        private D3Sidecar.KeyframeRecord m_rec;
        private string m_gname;
        private KeyframeMotion m_motion;
        private int m_currentAnim = -2;
        private float m_lastHp = -1f;
        private float m_flinchUntil;
        private bool m_bound;

        internal void Bind(Robot robot,
            D3Sidecar.KeyframeRecord rec, string gname)
        {
            m_robot = robot;
            m_rec = rec;
            m_gname = gname;
            m_currentAnim = -2;
            m_lastHp = robot.m_hp;
            m_flinchUntil = 0f;
            if (m_motion == null)
                m_motion = gameObject.GetComponent<KeyframeMotion>();
            if (m_motion == null)
                m_motion = gameObject.AddComponent<KeyframeMotion>();
            // Bind captures base localPositions: must happen
            // before any pose is applied (latch time, identity
            // pose from the prefab / pool reset).
            m_bound = m_motion.Bind(rec);
            if (!m_bound)
                Debug.Log(BotKeyframeDriver.kTag + " " + gname
                    + " carrier lacks a track child; stock stands");
            else
                Debug.Log(BotKeyframeDriver.kTag + " driving "
                    + gname + " (" + rec.Tracks.Count
                    + " tracks, " + rec.Anims.Count + " ranges)");
        }

        internal void ResetPose()
        {
            if (m_motion != null)
                m_motion.Stop();
            m_currentAnim = -2;
        }

        private void Update()
        {
            try
            {
                if (!m_bound || m_robot == null || m_rec == null)
                    return;
                if (m_robot.m_dying)
                {
                    if (m_currentAnim != -1)
                    {
                        m_currentAnim = -1;
                        m_motion.Stop();
                    }
                    return;
                }
                float hp = m_robot.m_hp;
                if (m_lastHp >= 0f && hp < m_lastHp - 0.01f)
                    m_flinchUntil = Time.time + 0.35f;
                m_lastHp = hp;

                Player player = GameManager.m_local_player;
                Vector3 playerPos = player != null
                    && player.c_player_ship != null
                    ? player.c_player_ship.transform.position
                    : transform.position + Vector3.forward * 999f;
                float dist = Vector3.Distance(
                    transform.position, playerPos);
                bool alert = dist <= m_robot.AI_awaken_dist
                    || hp < m_robot.m_hp_starting - 0.01f;
                bool meleeRange = dist <= 3.5f;
                int anim = BotKeyframeDriver.SelectAnim(
                    false, Time.time < m_flinchUntil, alert,
                    meleeRange,
                    BotKeyframeDriver.RangeFor(m_rec,
                        BotKeyframeDriver.AS_MELEE1) != null,
                    BotKeyframeDriver.RangeFor(m_rec,
                        BotKeyframeDriver.AS_ALERT) != null,
                    BotKeyframeDriver.RangeFor(m_rec,
                        BotKeyframeDriver.AS_IDLE) != null);
                if (anim == m_currentAnim)
                    return;
                D3Sidecar.KeyframeAnimRecord range =
                    BotKeyframeDriver.RangeFor(m_rec, anim);
                if (range == null)
                {
                    // Flinch/melee range missing: fall back to
                    // alert/idle rather than freezing.
                    range = BotKeyframeDriver.RangeFor(m_rec,
                        alert ? BotKeyframeDriver.AS_ALERT
                              : BotKeyframeDriver.AS_IDLE);
                    if (range == null)
                        return;
                    anim = range.Anim;
                    if (anim == m_currentAnim)
                        return;
                }
                m_currentAnim = anim;
                bool loop = anim != BotKeyframeDriver.AS_FLINCH;
                m_motion.Play(range.Start, range.End,
                    range.CycleS, loop);
            }
            catch (Exception ex)
            {
                Debug.Log(BotKeyframeDriver.kTag
                    + " Update failed (fail open): " + ex.Message);
                m_bound = false;
            }
        }
    }
}
