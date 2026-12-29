using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // Scripted room-fog transitions (Dec 13, 2026): D3 Dallas
    // scripts set/change a room's fog colour+depth over time
    // (aRoomSetFog / aRoomChangeFog, DallasFuncs.cpp; the engine
    // interpolates colour and depth linearly from the current
    // state over the given seconds -- DoRoomChangeFrame in
    // room.cpp, re-triggering restarts from the current values).
    // The converter emits every such call as a scripted_lighting[]
    // room_fog record; a record is consumer_active only when its
    // rooms, carrier particles and trigger(s) all resolve in the
    // level's own data. This consumer drives those records: no
    // level, room, trigger or position is hardcoded here.
    //
    // Rendering: the poc fog carriers the converter already
    // places in fog-coloured rooms (PROP:N0000_MINE particle
    // systems whose prefab colour is the fog colour). The sidecar
    // record carries their exact positions; this consumer claims
    // the particle systems there and scales emission rate +
    // particle cap together (the BlackSteamDouble cap trap: rate
    // alone saturates) by the fog density, and tints startColor
    // to the scripted colour (alpha preserved from the prefab).
    // Density is proportional to 1/depth -- D3's own fog alpha is
    // distance-into-fog / fog_depth (render.cpp RenderFogFaces) --
    // normalised so the thickest scripted state in the room set
    // is density 1 (today's always-on carrier look) and anything
    // at or below 0.10 is clear (emission off, particles cleared).
    //
    // Triggers, all from sidecar data:
    //   level_start -- the initial aRoomSetFog state.
    //   single      -- a trigger volume (TriggerBase.OnTrigger
    //                  prefix, position match) or one attached
    //                  object shot (Destroyable.ApplyDamage
    //                  prefix, position match).
    //   all_of      -- the fog call was guarded by
    //                  qUserFlag(n)==true conjunctions; the
    //                  change fires only when every object whose
    //                  script sets one of those flags has been
    //                  shot. Identical transitions emitted by
    //                  several scripts (one per guard flag) are
    //                  deduplicated into one.
    //
    // Save/load: at StartLevel, a transition whose trigger
    // already fired before the reload (one-time trigger box
    // m_has_triggered, or a ScriptBase at a switch position with
    // did_activate set) applies its target state immediately, in
    // script order -- the ScriptedFaceSwaps final-stage restore
    // pattern. A save taken mid-transition therefore restores
    // the transition's end state, not its mid-point.
    //
    // Fail-open: no bound sidecar, no active records, or no
    // carriers found leaves the level exactly as it is today
    // (carriers always-on) and logs why. Carrier scans repeat
    // every few seconds (late-loading chunks, the
    // BlackSteamDouble re-scan lesson) and claim by position
    // only, so no other particle system is ever touched.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRoomFog)]
    public class GameplayManager_StartLevel_RoomFog
    {
        static void Postfix()
        {
            try { RoomFog.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[RoomFog] StartLevel postfix failed: " +
                    ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(TriggerBase), "OnTrigger")]
    public class TriggerBase_OnTrigger_RoomFog
    {
        static void Prefix(TriggerBase __instance, Collider other,
            bool ___m_has_triggered)
        {
            try
            {
                RoomFog.OnTriggerPrefix(__instance, other,
                    ___m_has_triggered);
            }
            catch (Exception ex)
            {
                Debug.Log("[RoomFog] trigger prefix failed: " +
                    ex.ToString());
            }
        }
    }

    // Runs before the switch-twist prefix (default priority) so
    // the shot is recorded even though that patch swallows the
    // damage; this prefix never swallows anything itself.
    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(800)]
    public class Destroyable_ApplyDamage_RoomFog
    {
        static void Prefix(Destroyable __instance)
        {
            try { RoomFog.OnDestroyableDamage(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[RoomFog] damage prefix failed: " +
                    ex.ToString());
            }
        }
    }

    // Pure fog math (no Unity types): the verifier harness drives
    // this exact shipped code via reflection. A fog state is
    // float[4] = {r, g, b, depth_d3}.
    public static class RoomFogMath
    {
        // D3 DoRoomChangeFrame: linear interpolation of colour
        // and depth, norm clamped to [0,1]. Duration <= 0 is an
        // instant set (aRoomSetFog).
        public static void Sample(float[] from, float[] to,
            float elapsed, float duration, float[] result)
        {
            float norm = duration <= 0f ? 1f : elapsed / duration;
            if (norm < 0f) norm = 0f;
            if (norm > 1f) norm = 1f;
            for (int i = 0; i < 4; i++)
                result[i] = from[i] + (to[i] - from[i]) * norm;
        }

        // Carrier density for a fog depth: proportional to
        // 1/depth (D3 fog alpha = distance / depth), normalised
        // to 1 at the room set's thickest scripted depth, and
        // exactly 0 at or below the clear floor so a cleared
        // room is actually clear, not faintly hazed forever.
        public const float ClearFloor = 0.10f;
        public static float Density(float depth, float referenceDepth)
        {
            if (depth <= 0f || referenceDepth <= 0f)
                return 0f;
            float d = referenceDepth / depth;
            if (d > 1f) d = 1f;
            if (d <= ClearFloor) d = 0f;
            return d;
        }

        // All-of trigger gate: fires exactly once, when every
        // required member has fired at least once.
        public class FogGate
        {
            private readonly HashSet<string> m_required =
                new HashSet<string>();
            private readonly HashSet<string> m_fired =
                new HashSet<string>();
            public bool Complete { get; private set; }

            public FogGate(IEnumerable<string> required)
            {
                foreach (string name in required)
                    m_required.Add(name);
                Complete = m_required.Count == 0;
            }

            // Returns true only on the call that completes it.
            public bool TryFire(string name)
            {
                if (Complete || !m_required.Contains(name))
                    return false;
                m_fired.Add(name);
                if (m_fired.Count >= m_required.Count)
                {
                    Complete = true;
                    return true;
                }
                return false;
            }

            public int FiredCount { get { return m_fired.Count; } }
            public int RequiredCount
            {
                get { return m_required.Count; }
            }
        }
    }

    public static class RoomFog
    {
        private const float kTriggerRadius = 3.0f;
        private const float kObjectRadius = 2.5f;
        private const float kCarrierRadius = 1.0f;
        private const float kRescanInterval = 5.0f;

        internal class Carrier
        {
            public ParticleSystem Ps;
            public float BaseRate;
            public int BaseCap;
            public float BaseAlpha;
            public float LastDensity = -1f;
            // FPS slice B distance gate (ranked 4):
            // GateNear is the hysteresis decision,
            // GateApplied the emission state last pushed
            // to the carrier. The gate composes with the
            // scripted density/Enabled state (rate 0 =
            // scripted clear) and never rewrites it: a
            // fog transition while gated far updates
            // rate/cap/colour exactly as today and only
            // becomes visible on gate resume.
            public bool GateNear = true;
            public bool GateApplied = true;
        }

        internal class FogTransition
        {
            public int Script;
            public string Mode; // single | all_of
            public List<D3Sidecar.FogTrigger> TriggerSet;
            public float[] Target; // r,g,b,depth; null = state-only
            public int EnabledTarget = -1; // aRoomFogSetState
            public float Duration;
            public RoomFogMath.FogGate Gate;
            public bool Fired;
        }

        internal class FogGroup
        {
            public string Key;
            public int RoomNum = -1;
            // aRoomFogSetState (Dec 15 2026): false = fog off in
            // this room regardless of colour/depth.
            public bool Enabled = true;
            public List<Vector3> CarrierPositions =
                new List<Vector3>();
            public List<Carrier> Carriers = new List<Carrier>();
            public HashSet<int> ClaimedIds = new HashSet<int>();
            public List<FogTransition> Transitions =
                new List<FogTransition>();
            public float[] Current; // r,g,b,depth
            public float[] From;
            public float[] To;
            public float Elapsed;
            public float Duration;
            public bool Transitioning;
            public float ReferenceDepth;
            public float LastAppliedDensity = -1f;
            public Color LastAppliedColour;
        }

        private static readonly List<FogGroup> s_groups =
            new List<FogGroup>();
        private static GameObject s_driver;
        private static float s_rescanTimer;
        private static float s_gateTimer;

        internal static void StartLevel()
        {
            s_groups.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                Debug.Log("[RoomFog] no bound sidecar; room fog OFF.");
                return;
            }
            var byKey = new Dictionary<string, FogGroup>();
            int inactive = 0;
            foreach (D3Sidecar.ScriptedLightingRecord rec in
                    data.ScriptedLighting)
            {
                if (rec.Kind != "room_fog")
                    continue;
                if (!rec.ConsumerActive)
                {
                    inactive++;
                    continue;
                }
                // Per-room groups (Dec 15 2026 universal
                // animation): D3 fog is per room; a record's
                // stages may target rooms differently (L2 acid
                // wave, fog_state off list). L1 rooms 44/45 get
                // separate groups with identical targets -- the
                // same look, now honestly per room.
                foreach (D3Sidecar.FogRoom room in rec.FogRooms)
                {
                    string key = room.Num.ToString();
                    FogGroup group;
                    if (!byKey.TryGetValue(key, out group))
                    {
                        group = new FogGroup
                        {
                            Key = key,
                            RoomNum = room.Num,
                        };
                        byKey[key] = group;
                        s_groups.Add(group);
                    }
                    foreach (Vector3 cp in room.CarrierPositions)
                        if (!group.CarrierPositions.Contains(cp))
                            group.CarrierPositions.Add(cp);
                    // This room's stages, in emitted order.
                    float[] target = null;
                    float duration = 0f;
                    int enabledTarget = -1;
                    foreach (D3Sidecar.FogStage st in rec.FogStages)
                    {
                        if (st.RoomNum >= 0 && st.RoomNum != room.Num)
                            continue;
                        if (st.FogState >= 0)
                            enabledTarget = st.FogState;
                        else if (st.Parsed)
                        {
                            target = new float[]
                                { st.R, st.G, st.B, st.DepthD3 };
                            duration = st.DurationS;
                        }
                    }
                    if (rec.TriggerMode == "level_start")
                    {
                        if (target != null)
                            group.Current = target;
                        if (enabledTarget >= 0)
                            group.Enabled = enabledTarget != 0;
                        Debug.Log("[RoomFog] room " + key +
                            " initial fog " +
                            (group.Enabled ? "on" : "OFF") +
                            (target != null
                                ? " depth " + target[3] + " colour (" +
                                  target[0] + "," + target[1] + "," +
                                  target[2] + ")"
                                : "") + ".");
                        continue;
                    }
                    bool duplicate = false;
                    foreach (FogTransition existing in group.Transitions)
                    {
                        if (SameTransition(existing, rec, target,
                                duration, enabledTarget))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (duplicate)
                        continue;
                    var names = new List<string>();
                    foreach (D3Sidecar.FogTrigger ft in rec.TriggerSet)
                        names.Add(ft.Name ?? ("script" + ft.Script));
                    group.Transitions.Add(new FogTransition
                    {
                        Script = rec.TriggerSet.Count > 0
                            ? rec.TriggerSet[0].Script : -1,
                        Mode = rec.TriggerMode,
                        TriggerSet = rec.TriggerSet,
                        Target = target,
                        EnabledTarget = enabledTarget,
                        Duration = duration,
                        Gate = new RoomFogMath.FogGate(names),
                    });
                }
            }
            if (s_groups.Count == 0)
            {
                Debug.Log("[RoomFog] StartLevel: no active room-fog " +
                    "records (" + inactive + " inactive census).");
                return;
            }
            foreach (FogGroup group in s_groups)
            {
                group.Transitions.Sort(
                    delegate(FogTransition a, FogTransition b)
                    { return a.Script.CompareTo(b.Script); });
                // Reference depth = thickest scripted state.
                float reference = float.MaxValue;
                if (group.Current != null)
                    reference = Math.Min(reference, group.Current[3]);
                foreach (FogTransition tr in group.Transitions)
                    if (tr.Target != null)
                        reference = Math.Min(reference, tr.Target[3]);
                group.ReferenceDepth = reference == float.MaxValue
                    ? 0f : reference;
                if (group.Current == null)
                {
                    // No level-start colour: start at the clearest
                    // scripted state (largest depth), or neutral
                    // white when only fog_state stages exist.
                    float[] clearest = null;
                    foreach (FogTransition tr in group.Transitions)
                        if (tr.Target != null &&
                            (clearest == null ||
                             tr.Target[3] > clearest[3]))
                            clearest = tr.Target;
                    group.Current = clearest ??
                        new float[] { 1f, 1f, 1f, 0f };
                }
                Debug.Log("[RoomFog] rooms " + group.Key + ": " +
                    group.CarrierPositions.Count + " carrier(s), " +
                    group.Transitions.Count + " transition(s), " +
                    "initial depth " + group.Current[3] +
                    " enabled " + group.Enabled +
                    ", reference depth " + group.ReferenceDepth + ".");
            }
            s_driver = new GameObject("RoomFogDriver");
            s_driver.AddComponent<RoomFogDriver>();
            s_rescanTimer = 0f;
            // Phase offset vs StaticFog/SpewerState gate
            // ticks so flip native calls do not stack.
            s_gateTimer = 0.12f;
            RestoreFiredTransitions();
            ScanCarriers();
            ApplyAll(true);
        }

        private static string GroupKey(
            D3Sidecar.ScriptedLightingRecord rec)
        {
            var nums = new List<int>();
            foreach (D3Sidecar.FogRoom room in rec.FogRooms)
                nums.Add(room.Num);
            nums.Sort();
            var parts = new List<string>();
            foreach (int n in nums)
                parts.Add(n.ToString());
            return string.Join("+", parts.ToArray());
        }

        private static float[] TargetOf(
            D3Sidecar.ScriptedLightingRecord rec)
        {
            D3Sidecar.FogStage st = rec.FogStages[0];
            return new float[] { st.R, st.G, st.B, st.DepthD3 };
        }

        private static bool SameTransition(FogTransition existing,
            D3Sidecar.ScriptedLightingRecord rec, float[] target,
            float duration, int enabledTarget)
        {
            if (existing.Mode != rec.TriggerMode ||
                existing.Duration != duration ||
                existing.EnabledTarget != enabledTarget)
                return false;
            if ((existing.Target == null) != (target == null))
                return false;
            if (target != null)
                for (int i = 0; i < 4; i++)
                    if (existing.Target[i] != target[i])
                        return false;
            if (existing.TriggerSet.Count != rec.TriggerSet.Count)
                return false;
            foreach (D3Sidecar.FogTrigger ft in rec.TriggerSet)
            {
                bool found = false;
                foreach (D3Sidecar.FogTrigger other in
                        existing.TriggerSet)
                    if (other.Name == ft.Name &&
                        other.Kind == ft.Kind)
                        found = true;
                if (!found)
                    return false;
            }
            return true;
        }

        internal static void OnTriggerPrefix(TriggerBase instance,
            Collider other, bool hasTriggered)
        {
            if (instance == null || other == null ||
                s_groups.Count == 0)
                return;
            if ((instance.m_one_time && hasTriggered) ||
                (other.gameObject.layer == 12 &&
                 !instance.m_player_weapons))
                return;
            Vector3 pos = instance.transform.position;
            foreach (FogGroup group in s_groups)
                foreach (FogTransition tr in group.Transitions)
                {
                    if (tr.Fired)
                        continue;
                    foreach (D3Sidecar.FogTrigger ft in tr.TriggerSet)
                    {
                        if (ft.Kind != "trigger" || !ft.HasPos)
                            continue;
                        if (Vector3.Distance(pos, ft.Pos) >
                                kTriggerRadius)
                            continue;
                        FireMember(group, tr, ft.Name);
                    }
                }
        }

        // External trigger-volume route (Dec 18 2026): an
        // actor chain that owns a Dallas trigger volume
        // (VatChain's chemical ball) fires it by name; the
        // converter only activates such fog records when the
        // chain exists in the same sidecar.
        internal static void StartExternalTrigger(string name)
        {
            if (string.IsNullOrEmpty(name) || s_groups.Count == 0)
                return;
            foreach (FogGroup group in s_groups)
                foreach (FogTransition tr in group.Transitions)
                {
                    if (tr.Fired)
                        continue;
                    foreach (D3Sidecar.FogTrigger ft in tr.TriggerSet)
                        if (ft.Kind == "trigger" && ft.Name == name)
                            FireMember(group, tr, ft.Name);
                }
        }

        internal static void OnDestroyableDamage(Destroyable instance)
        {
            if (instance == null || s_groups.Count == 0)
                return;
            if (instance.m_explode_type !=
                    Destroyable.ExplodeType.SWITCH)
                return;
            Vector3 pos = instance.transform.position;
            foreach (FogGroup group in s_groups)
                foreach (FogTransition tr in group.Transitions)
                {
                    if (tr.Fired)
                        continue;
                    foreach (D3Sidecar.FogTrigger ft in tr.TriggerSet)
                    {
                        if (ft.Kind != "object" || !ft.HasPos)
                            continue;
                        if (Vector3.Distance(pos, ft.Pos) >
                                kObjectRadius)
                            continue;
                        FireMember(group, tr, ft.Name);
                    }
                }
        }

        private static void FireMember(FogGroup group,
            FogTransition tr, string name)
        {
            if (!tr.Gate.TryFire(name))
            {
                Debug.Log("[RoomFog] rooms " + group.Key + ": " +
                    name + " fired (" + tr.Gate.FiredCount + "/" +
                    tr.Gate.RequiredCount + "); fog change pending.");
                return;
            }
            BeginTransition(group, tr);
        }

        private static void BeginTransition(FogGroup group,
            FogTransition tr)
        {
            tr.Fired = true;
            if (tr.EnabledTarget >= 0)
                group.Enabled = tr.EnabledTarget != 0;
            if (tr.Target == null)
            {
                Debug.Log("[RoomFog] room " + group.Key +
                    ": fog " + (group.Enabled ? "ON" : "OFF") +
                    " (aRoomFogSetState).");
                ApplyGroup(group, true);
                return;
            }
            // D3 SetRoomChangeOverTime restarts from the current
            // interpolated state, even mid-transition.
            group.From = (float[])group.Current.Clone();
            group.To = tr.Target;
            group.Elapsed = 0f;
            group.Duration = tr.Duration;
            group.Transitioning = true;
            Debug.Log("[RoomFog] room " + group.Key +
                ": fog -> depth " + tr.Target[3] + " colour (" +
                tr.Target[0] + "," + tr.Target[1] + "," +
                tr.Target[2] + ") over " + tr.Duration + "s.");
            TickGroup(group, 0f);
        }

        // Post-reload restore: transitions whose triggers already
        // fired apply their target immediately, in script order.
        private static void RestoreFiredTransitions()
        {
            try
            {
                TriggerBase[] triggers =
                    UnityEngine.Object.FindObjectsOfType<TriggerBase>();
                ScriptBase[] scripts =
                    UnityEngine.Object.FindObjectsOfType<ScriptBase>();
                foreach (FogGroup group in s_groups)
                {
                    foreach (FogTransition tr in group.Transitions)
                    {
                        bool allFired = tr.TriggerSet.Count > 0;
                        foreach (D3Sidecar.FogTrigger ft in
                                tr.TriggerSet)
                        {
                            bool fired = ft.Kind == "trigger"
                                ? TriggerAlreadyFired(triggers, ft)
                                : ObjectAlreadyFired(scripts, ft);
                            if (!fired)
                                allFired = false;
                        }
                        if (!allFired)
                            continue;
                        tr.Fired = true;
                        if (tr.Target != null)
                            group.Current = (float[])tr.Target.Clone();
                        if (tr.EnabledTarget >= 0)
                            group.Enabled = tr.EnabledTarget != 0;
                        group.Transitioning = false;
                        Debug.Log("[RoomFog] restore: room " +
                            group.Key + " transition (script " +
                            tr.Script + ") already fired; " +
                            (tr.Target != null
                                ? "depth " + tr.Target[3]
                                : "fog " + (group.Enabled
                                    ? "ON" : "OFF")) + " applied.");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[RoomFog] restore failed: " + ex.Message);
            }
        }

        private static bool TriggerAlreadyFired(
            TriggerBase[] triggers, D3Sidecar.FogTrigger ft)
        {
            if (!ft.HasPos)
                return false;
            FieldInfo field = typeof(TriggerBase).GetField(
                "m_has_triggered",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
                return false;
            foreach (TriggerBase tb in triggers)
            {
                if (tb == null || !tb.m_one_time)
                    continue;
                if (Vector3.Distance(tb.transform.position, ft.Pos) >
                        kTriggerRadius)
                    continue;
                if ((bool)field.GetValue(tb))
                    return true;
            }
            return false;
        }

        private static bool ObjectAlreadyFired(ScriptBase[] scripts,
            D3Sidecar.FogTrigger ft)
        {
            if (!ft.HasPos)
                return false;
            FieldInfo field = null;
            for (Type t = typeof(ScriptBase); t != null && field == null;
                    t = t.BaseType)
                field = t.GetField("did_activate",
                    BindingFlags.NonPublic | BindingFlags.Public |
                    BindingFlags.Instance);
            if (field == null)
                return false;
            foreach (ScriptBase sb in scripts)
            {
                if (sb == null)
                    continue;
                if (Vector3.Distance(sb.transform.position, ft.Pos) >
                        kObjectRadius)
                    continue;
                if ((bool)field.GetValue(sb))
                    return true;
            }
            return false;
        }

        private static void ScanCarriers()
        {
            ParticleSystem[] all =
                UnityEngine.Object.FindObjectsOfType<ParticleSystem>();
            foreach (FogGroup group in s_groups)
            {
                int claimed = 0;
                foreach (ParticleSystem ps in all)
                {
                    if (ps == null ||
                        group.ClaimedIds.Contains(ps.GetInstanceID()))
                        continue;
                    Vector3 pos = ps.transform.position;
                    bool near = false;
                    foreach (Vector3 carrierPos in
                            group.CarrierPositions)
                        if (Vector3.Distance(pos, carrierPos) <=
                                kCarrierRadius)
                            near = true;
                    if (!near && ps.transform.parent != null)
                    {
                        Vector3 parentPos =
                            ps.transform.parent.position;
                        foreach (Vector3 carrierPos in
                                group.CarrierPositions)
                            if (Vector3.Distance(parentPos,
                                    carrierPos) <= kCarrierRadius)
                                near = true;
                    }
                    if (!near)
                        continue;
                    group.ClaimedIds.Add(ps.GetInstanceID());
                    var carrier = new Carrier
                    {
                        Ps = ps,
                        BaseRate = ps.emission.rateOverTime.constant,
                        BaseCap = ps.main.maxParticles,
                        BaseAlpha = ps.main.startColor.color.a,
                    };
                    if (carrier.BaseRate <= 0f)
                        carrier.BaseRate = 10f;
                    if (carrier.BaseCap <= 0)
                        carrier.BaseCap = 60;
                    carrier.GateNear =
                        ParticleDistanceGate.DecideAtClaim(pos);
                    group.Carriers.Add(carrier);
                    claimed++;
                }
                if (claimed > 0)
                    Debug.Log("[RoomFog] rooms " + group.Key +
                        ": claimed " + claimed + " carrier(s), " +
                        group.Carriers.Count + "/" +
                        group.CarrierPositions.Count + " total.");
                else if (group.Carriers.Count == 0)
                    Debug.Log("[RoomFog] rooms " + group.Key +
                        ": no carriers found yet (will re-scan).");
            }
        }

        // Dallas aRoomSetFog/aRoomChangeFog/
        // aRoomFogSetState direct dispatch (Dec 26 2026):
        // script-state observed the root; transition the
        // room group to the exact Dallas target. The fog
        // carrier group is the sibling proof the converter
        // credited; no group = log + stock stands.
        internal static bool ApplyDallas(int roomNum,
            float[] rgb, float depth, float durationS,
            int enabledTarget)
        {
            FogGroup group = null;
            foreach (FogGroup g in s_groups)
                if (g.RoomNum == roomNum)
                {
                    group = g;
                    break;
                }
            if (group == null)
            {
                Debug.Log("[RoomFog] ApplyDallas no carrier " +
                    "group room " + roomNum +
                    "; stock stands.");
                return false;
            }
            if (enabledTarget >= 0)
                group.Enabled = enabledTarget != 0;
            if (rgb != null && rgb.Length == 3)
            {
                group.From = (float[])group.Current.Clone();
                group.To = new float[]
                    { rgb[0], rgb[1], rgb[2], depth };
                group.Elapsed = 0f;
                group.Duration = Math.Max(0f, durationS);
                group.Transitioning = group.Duration > 0f;
                if (!group.Transitioning)
                    group.Current =
                        (float[])group.To.Clone();
                if (group.ReferenceDepth <= 0f ||
                    depth < group.ReferenceDepth)
                    group.ReferenceDepth = depth;
            }
            ApplyGroup(group, true);
            Debug.Log("[RoomFog] ApplyDallas room " + roomNum +
                " enabled=" + group.Enabled +
                (rgb != null
                    ? " depth=" + depth + " over " +
                      durationS + "s"
                    : " (state only)") + ".");
            return true;
        }

        // FPS slice B gate tick, riding the existing
        // driver Update at 4 Hz: per-carrier hysteresis
        // decision, native state touched only on flips,
        // one summary log line per flip tick. Scripted
        // group state (Current/Enabled/transitions) is
        // never touched here. Fail-open near with no
        // player ship.
        private static void TickGate(float dt)
        {
            s_gateTimer += dt;
            if (s_gateTimer <
                    ParticleDistanceGate.TickIntervalS)
                return;
            s_gateTimer = 0f;
            Vector3 playerPos;
            bool havePlayer =
                ParticleDistanceGate.TryGetPlayerPos(
                    out playerPos);
            int gatedOff = 0, resumed = 0;
            int near = 0, total = 0;
            foreach (FogGroup group in s_groups)
                foreach (Carrier carrier in group.Carriers)
                {
                    if (carrier.Ps == null)
                        continue;
                    total++;
                    bool wasNear = carrier.GateNear;
                    bool nowNear = havePlayer
                        ? ParticleDistanceGate.DecideForPos(
                            wasNear,
                            carrier.Ps.transform.position,
                            playerPos)
                        : true;
                    if (nowNear)
                        near++;
                    if (nowNear == wasNear &&
                        carrier.GateApplied == nowNear)
                        continue;
                    carrier.GateNear = nowNear;
                    ApplyGate(carrier);
                    if (nowNear && !wasNear) resumed++;
                    else if (!nowNear && wasNear) gatedOff++;
                }
            if (gatedOff > 0 || resumed > 0)
                Debug.Log("[RoomFog] particle gate: " +
                    gatedOff + " gated off, " + resumed +
                    " resumed, near " + near + "/" + total +
                    " (off>" +
                    ParticleDistanceGate.OffRadiusM +
                    "m resume<" +
                    ParticleDistanceGate.ResumeRadiusM +
                    "m).");
        }

        private static void ApplyGate(Carrier carrier)
        {
            ParticleDistanceGate.ApplyCarrierGate(
                carrier.Ps, carrier.GateNear);
            carrier.GateApplied = carrier.GateNear;
        }

        internal static void TickAll(float dt)
        {
            TickGate(dt);
            s_rescanTimer += dt;
            bool needScan = false;
            foreach (FogGroup group in s_groups)
                if (group.Carriers.Count <
                        group.CarrierPositions.Count)
                    needScan = true;
            if (needScan && s_rescanTimer >= kRescanInterval)
            {
                s_rescanTimer = 0f;
                ScanCarriers();
                ApplyAll(true);
            }
            foreach (FogGroup group in s_groups)
                TickGroup(group, dt);
        }

        private static void TickGroup(FogGroup group, float dt)
        {
            if (group.Transitioning)
            {
                group.Elapsed += dt;
                RoomFogMath.Sample(group.From, group.To,
                    group.Elapsed, group.Duration, group.Current);
                if (group.Elapsed >= group.Duration)
                {
                    group.Transitioning = false;
                    Debug.Log("[RoomFog] rooms " + group.Key +
                        ": fog settled at depth " +
                        group.Current[3] + ".");
                }
            }
            ApplyGroup(group, false);
        }

        private static void ApplyAll(bool force)
        {
            foreach (FogGroup group in s_groups)
                ApplyGroup(group, force);
        }

        private static void ApplyGroup(FogGroup group, bool force)
        {
            // Dec 29 2026: absolute D3-alpha density
            // (StaticFogMath law), not normalised to
            // the group's thickest scripted depth --
            // that delivered full rate at depth 300
            // where D3 alpha at 20 m is 0.33. Clear
            // floor kept: at/below it the room is
            // actually clear.
            float density = !group.Enabled ? 0f
                : StaticFogMath.Density(
                    group.Current[3]);
            if (density <= RoomFogMath.ClearFloor &&
                group.Current[3] > 1000f)
                density = 0f;
            Color colour = new Color(group.Current[0],
                group.Current[1], group.Current[2]);
            if (!force &&
                Math.Abs(density - group.LastAppliedDensity) < 0.001f &&
                colour == group.LastAppliedColour)
                return;
            group.LastAppliedDensity = density;
            group.LastAppliedColour = colour;
            foreach (Carrier carrier in group.Carriers)
            {
                if (carrier.Ps == null)
                    continue;
                bool gateFlip = carrier.GateNear !=
                    carrier.GateApplied;
                if (!force && !gateFlip &&
                    Math.Abs(density - carrier.LastDensity) < 0.001f)
                    continue;
                if (force ||
                    Math.Abs(density - carrier.LastDensity) >=
                        0.001f)
                {
                    bool wasClear =
                        carrier.LastDensity == 0f;
                    carrier.LastDensity = density;
                    var emission = carrier.Ps.emission;
                    emission.rateOverTime =
                        carrier.BaseRate * density;
                    var main = carrier.Ps.main;
                    main.maxParticles = Math.Max(1,
                        (int)Math.Round(
                            carrier.BaseCap * density));
                    main.startColor =
                        new ParticleSystem.MinMaxGradient(
                            new Color(colour.r, colour.g,
                                colour.b, carrier.BaseAlpha));
                    if (density == 0f && !wasClear)
                        carrier.Ps.Clear();
                }
                // Gate last: far Stop+Clear wins over the
                // scripted rate above; resume Play emits
                // at the current scripted density (0 =
                // scripted clear stays clear).
                if (gateFlip)
                    ApplyGate(carrier);
            }
        }
    }

    public class RoomFogDriver : MonoBehaviour
    {
        private void Update()
        {
            try { RoomFog.TickAll(Time.deltaTime); }
            catch (Exception ex)
            {
                Debug.Log("[RoomFog] driver failed: " + ex.ToString());
                enabled = false;
            }
        }
    }
}
