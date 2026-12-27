using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Bot radius/collider consumer (Dec 26 2026
    // engine-fix slice 6, final). D3 truth: generic
    // page size is the object collision radius in D3
    // units (loadstate obji->size; AImain melee/dodge/
    // circle distances subtract obj+target sizes,
    // aipath pathfind radius = size). Delivered target
    // = size x level scale. Census all 69 sidecar
    // types from table.gam (extra.hog): size 0.95-112.2
    // D3 units = 0.19-22.44 m; squid(CED) 10.81 units
    // = 2.16 m (the audit's 9.17 was the OOF OHDR
    // model radius, not the generic size -- corrected
    // here). Visual check vs OOF OHDR radius x scale:
    // size/visual median 1.15, range 0.66-1.82, so the
    // D3 hit sphere is deliberately larger than the
    // model bounding sphere for most bots; matching
    // the visual instead would under-deliver D3 hits.
    //
    // Before: carrier collider for all 69. Poc prefab
    // census (29 entity_enemy_*): body SphereCollider
    // layer 11 (Enemy_Mesh, the Player_Proj hitbox)
    // + _level_collider SphereCollider layer 15, same
    // radius, root scale 1. Most carriers are the
    // 0.77 m default (Dragontorso delivered ratio
    // 0.77/9.11 = 0.08, Jugg 0.03, Stinger 0.31,
    // squid(CED) 0.36); a few poc prefabs already
    // carry true size (Repeater 7.59, Tank1 5.68,
    // Turret2 2.24, SpecialSwatter 2.83).
    //
    // Consumer, per latched D3 identity (RobotAi /
    // BotWeapons latch sites; never enemy_type alone,
    // GuideBot excluded, vanilla/MP never latched):
    //   hitbox: every non-trigger SphereCollider on
    //     layer 11 is resized to the D3 radius (local
    //     radius divided by lossy scale, so matcen
    //     stock-root scale 1.08 etc. still delivers
    //     exact world radius). Centre/layer/trigger
    //     untouched. No layer-11 sphere (stock part
    //     boxes only) -> one sphere added on the root;
    //     part boxes stand as named residual shape.
    //   level: _level_collider sphere (layer 15)
    //     resized to D3 radius when size <= 3 m, or
    //     when the carrier already carries ~true size
    //     (poc precedent stands). Huge walkers/boss
    //     whose carrier level sphere is the 0.77
    //     default (Jugg 22.4 m, Dragontorso 9.1 m,
    //     Tracker 5.5 m) keep the carrier level sphere:
    //     growing it at spawn inside level geometry
    //     risks physics ejection/sealed spawn, so
    //     movement clearance for those three is a
    //     named earmark with ratio reported, while
    //     their hitbox is exact. Stock capsule level
    //     colliders (matcen spawns) stand, named
    //     shape earmark; their hitbox sphere is exact.
    // A 0.5 s ticker reapplies while latched, because
    // graft paths (RobotBodyGraft/MatcenD3BotFix) can
    // add a carrier-radius sphere after the first
    // latch; reapply is idempotent and logs changes.
    // Fail-open: unknown gname / no size / exception
    // leaves carrier colliders standing, logged.
    internal static class D3BotRadius
    {
        internal const string kTag = "[D3BotRadius]";
        internal const int kHitboxLayer = 11;
        internal const int kLevelLayer = 15;
        // Level-sphere growth ceiling (header earmark).
        internal const float kLevelGrowCapM = 3.0f;
        // Scale fallback only when the ai record cannot
        // recover it (older sidecar); census scale is
        // exactly this on L1-L15.
        internal const float kFallbackScale = 0.20f;

        private class Entry
        {
            public Robot Robot;
            public string Gname;
            public float SizeM;
            public string LastShape;
        }

        private static readonly Dictionary<int, Entry>
            s_entries = new Dictionary<int, Entry>();
        private static GameObject s_driver;

        // Pure decisions (offline-verifier driven).
        internal static float? SizeD3For(string gname)
        {
            if (string.IsNullOrEmpty(gname))
                return null;
            float v;
            return D3BotRadiusData.SizeD3ByGname
                       .TryGetValue(gname, out v)
                ? (float?)v : null;
        }

        internal static float TargetRadiusM(float sizeD3,
            float scale)
        {
            return sizeD3 * scale;
        }

        // Unity sphere world radius = local radius x
        // max lossy-scale component.
        internal static float LocalRadius(float worldM,
            float lossyScaleMax)
        {
            if (lossyScaleMax <= 0.0001f)
                return worldM;
            return worldM / lossyScaleMax;
        }

        internal static bool IsHitboxCollider(int layer,
            bool isTrigger, string goName)
        {
            return layer == kHitboxLayer && !isTrigger &&
                   goName != "_level_collider";
        }

        internal static bool IsLevelCollider(int layer,
            bool isTrigger, string goName)
        {
            return layer == kLevelLayer && !isTrigger &&
                   goName == "_level_collider";
        }

        // Level sphere target (header safe rule). Pure:
        // exact at/below the grow cap, carrier stands
        // when already ~true-size or when growing a
        // default carrier to a huge radius would risk
        // spawn ejection (named earmark, ratio < 1).
        internal static float LevelTargetM(float sizeM,
            float carrierWorldM)
        {
            if (sizeM <= kLevelGrowCapM)
                return sizeM;
            if (carrierWorldM >= 0.95f * sizeM)
                return carrierWorldM;
            return carrierWorldM;
        }

        internal static float DeliveredRatio(
            float deliveredM, float targetM)
        {
            if (targetM <= 0f)
                return 1f;
            return deliveredM / targetM;
        }

        // D3 size in metres for a latched robot, or
        // null (Evader contact/dodge size source).
        internal static float? SizeFor(Robot robot)
        {
            if (robot == null)
                return null;
            Entry e;
            if (s_entries.TryGetValue(
                    robot.GetInstanceID(), out e) &&
                e.Robot == robot)
                return e.SizeM;
            return null;
        }

        // Latched D3 gname for a robot, or null (Dec 27
        // 2026 hybrid bot death identity; never enemy_type).
        internal static string GnameFor(Robot robot)
        {
            if (robot == null)
                return null;
            Entry e;
            if (s_entries.TryGetValue(
                    robot.GetInstanceID(), out e)
                && e.Robot == robot)
                return e.Gname;
            return null;
        }

        internal static void OnLatched(Robot robot,
            string gname)
        {
            OnLatched(robot, gname, null);
        }

        internal static void OnLatched(Robot robot,
            string gname,
            D3Sidecar.RobotAiRecord ai)
        {
            try
            {
                if (robot == null || robot.m_is_guide_bot ||
                    string.IsNullOrEmpty(gname) ||
                    gname == "latched")
                    return;
                float? sizeD3 = SizeD3For(gname);
                if (!sizeD3.HasValue)
                {
                    Debug.Log(kTag + " " + gname +
                        " no D3 size row; carrier " +
                        "collider stands");
                    return;
                }
                if (ai == null)
                    RobotAi.TryGetAi(robot, out ai);
                float? scale = ai != null
                    ? D3BotSpeed.RecordScale(ai) : null;
                float sizeM = TargetRadiusM(sizeD3.Value,
                    scale.HasValue ? scale.Value
                                   : kFallbackScale);
                int id = robot.GetInstanceID();
                Entry e;
                if (!s_entries.TryGetValue(id, out e) ||
                    e.Robot != robot)
                {
                    e = new Entry();
                    s_entries[id] = e;
                }
                e.Robot = robot;
                e.Gname = gname;
                e.SizeM = sizeM;
                ApplyEntry(e, true);
                EnsureDriver();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " OnLatched failed " +
                    "(fail open, carrier stands): " +
                    ex.Message);
            }
        }

        private static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject("D3BotRadiusDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3BotRadiusTicker>();
        }

        internal static void Tick()
        {
            if (s_entries.Count == 0)
                return;
            var dead = new List<int>();
            foreach (KeyValuePair<int, Entry> kv in
                     s_entries)
            {
                Entry e = kv.Value;
                if (e.Robot == null ||
                    e.Robot.transform == null)
                {
                    dead.Add(kv.Key);
                    continue;
                }
                try { ApplyEntry(e, false); }
                catch (Exception) { /* fail open */ }
            }
            foreach (int id in dead)
                s_entries.Remove(id);
        }

        private static void ApplyEntry(Entry e, bool log)
        {
            Robot robot = e.Robot;
            int hitboxes = 0;
            int levelSpheres = 0;
            float hitboxBefore = -1f;
            float levelBefore = -1f;
            float levelAfter = -1f;
            bool changed = false;
            foreach (SphereCollider col in
                     robot.GetComponentsInChildren<
                         SphereCollider>(true))
            {
                if (col == null || col.gameObject == null)
                    continue;
                float lossy = LossyMax(col.transform);
                float world = col.radius * lossy;
                if (IsHitboxCollider(
                        col.gameObject.layer, col.isTrigger,
                        col.gameObject.name))
                {
                    hitboxes++;
                    if (hitboxBefore < 0f)
                        hitboxBefore = world;
                    float want = LocalRadius(e.SizeM, lossy);
                    if (Math.Abs(col.radius - want) > 0.001f)
                    {
                        col.radius = want;
                        changed = true;
                    }
                }
                else if (IsLevelCollider(
                             col.gameObject.layer,
                             col.isTrigger,
                             col.gameObject.name))
                {
                    levelSpheres++;
                    if (levelBefore < 0f)
                        levelBefore = world;
                    float target = LevelTargetM(e.SizeM,
                                                world);
                    float want = LocalRadius(target, lossy);
                    if (Math.Abs(col.radius - want) > 0.001f)
                    {
                        col.radius = want;
                        changed = true;
                    }
                    levelAfter = target;
                }
            }
            string shape;
            if (hitboxes == 0)
            {
                // Stock part-box shape only: add the D3
                // hit sphere on the root (header).
                SphereCollider col = robot.gameObject
                    .AddComponent<SphereCollider>();
                col.isTrigger = false;
                col.enabled = true;
                col.center = Vector3.zero;
                col.radius = LocalRadius(e.SizeM,
                    LossyMax(robot.transform));
                hitboxes = 1;
                hitboxBefore = 0f;
                shape = "added_sphere";
                changed = true;
            }
            else
            {
                shape = "sphere";
            }
            string state = shape + " hit=" + hitboxes +
                " lvl=" + levelSpheres;
            if (log || changed || e.LastShape != state)
            {
                Debug.Log(kTag + " " + e.Gname +
                    " size_m=" + e.SizeM.ToString("F3") +
                    " hitbox " +
                    (hitboxBefore >= 0f
                        ? hitboxBefore.ToString("F2")
                        : "?") +
                    "->" + e.SizeM.ToString("F2") +
                    " level " +
                    (levelBefore >= 0f
                        ? levelBefore.ToString("F2")
                        : "none") +
                    "->" +
                    (levelAfter >= 0f
                        ? levelAfter.ToString("F2")
                        : "none") +
                    " shape=" + state +
                    " type=" + robot.robot_type);
            }
            e.LastShape = state;
        }

        private static float LossyMax(Transform t)
        {
            if (t == null)
                return 1f;
            Vector3 s = t.lossyScale;
            float m = Math.Max(Math.Abs(s.x),
                        Math.Max(Math.Abs(s.y),
                                 Math.Abs(s.z)));
            return m > 0.0001f ? m : 1f;
        }
    }

    internal class D3BotRadiusTicker : MonoBehaviour
    {
        private float m_next;

        private void Update()
        {
            if (Time.time < m_next)
                return;
            m_next = Time.time + 0.5f;
            D3BotRadius.Tick();
        }
    }
}
