using System;
using System.Collections.Generic;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 27 2026 FPS slice C (ranked 6, general):
    // light budget -- every D3 light stays, merge/gate
    // not cut (lighting philosophy). Census: 5,753
    // lights L1-L15, 5,529 managed (stock DisableLights
    // segment-culls them on the 45 m oracle), 224
    // unmanaged always-on (normally the 7-light sky rig,
    // but L5 52 / L6 39), shadow spots L2 35 / L5 17 /
    // L6 13. Forward cost = enabled lights x footprint;
    // an intensity-0 enabled light still pays.
    //
    // What this slice does, all compose-safe:
    //  1. Idle intensity-0 -> enabled=false in the
    //     consumers that own the light (RotatingLights
    //     pre-alarm/pulse-zero, ClutterLights pulse-zero
    //     + distance, RoomPulse spawned centre light at
    //     scalar 0, ConsoleMotion ramp start, Dallas
    //     obj_lighting_dist 0). Claimed RoomPulse lights
    //     stay intensity-only: DisableLights owns their
    //     enabled flag and must not be fought.
    //  2. Room-pulse spawned range clamped from room
    //     diagonal to room max dimension (footprint).
    //  3. Unmanaged scene lights (not in LevelData
    //     .m_level_lights, not consumer-owned, not the
    //     sky rig) distance-gated enabled, and every
    //     shadow-casting light distance-gated shadows,
    //     by the safe bound below.
    //
    // Safe bound proof: a light can only change a
    // rendered surface within its range. Non-terrain
    // geometry renders <=155 m (chunk hysteresis),
    // entities <=185 m (entity gate). So a light farther
    // than 185 m + range from the player cannot change
    // any rendered non-terrain surface; gating it (or
    // its shadow map) there is invisible, and resume at
    // <=185 m + range restores it before it can matter.
    // Hysteresis band 25 m. Named exception: exempt
    // terrain/sky chunks render at any distance, so a
    // far unmanaged light spilling onto distant terrain
    // could dim that patch -- the sky rig itself (the
    // terrain light) is excluded, and the flight A/B
    // screenshot pair at the boundary is the verdict.
    //
    // Sky rig: LEFT ALONE, named. Dec 4 pop lesson --
    // fade only with no-pop proof + Jason go; no engine
    // proof exists in this slice, so SkyLightGate stays
    // disabled exactly as live.
    //
    // Compose: base enabled/shadows re-observed while
    // near; external on while far is captured as base
    // and gated back off; the gate only restores what
    // it turned off with base still true. Owner-driven
    // lights (clutter/room-pulse/rotating/console by
    // name, D3BuildingGlow, PlayerShip) are excluded
    // here -- their owners gate them (item 1).
    //
    // DEC 27 OVERNIGHT FPS (on Priest 0effc05, live
    // 26173EC2): Jason Priest-puzzle ~10 fps report;
    // first [D3Fps] session (olmod 0.5.14, RTX 3060)
    // L6 avg 12.4-17.2 ms p95 20.7-29.3, then L8 avg
    // 21.4-33.4 ms p95 58.2-67.3 -- sustained 10 fps
    // NOT in the 10 s windows, but lightsOn stayed
    // 763-957 (L6) / 965-1088 (L8) while this budget
    // registered only 54 / 276: consumerOwnedSkipped
    // 876 / 1025. Root class: the Dec 19 all-visible
    // render oracle means stock relevance never
    // disables entity lights (SetDoorRenderers even
    // re-enables them), EntityGate re-gated entity
    // RENDERERS at 160/185 m, but entity LIGHTS under
    // Robot/Door/Prop/Item/Forcefield roots stayed
    // enabled at any distance. This slice gates those
    // entity lights at the same safe 185 m + range
    // bound (invisible proof above), composing base
    // exactly like unmanaged lights, plus the idle
    // rule: an entity light at intensity ~0 stays
    // disabled even near (hidden-door / matcen lights
    // must never be resurrected by a gate restore --
    // DoorPropMirror re-hide reads enabled+intensity).
    // Spawned entity lights register through
    // EntityGate.RegisterRoot (no scene scan added).
    // Every D3 light stays; gate, never cut.
    public static class LightBudget
    {
        public const float VisibleBoundM = 185f;
        public const float HysteresisM = 25f;
        private const string kTag = "[LightBudget]";

        // Pure gate decision (verifier-driven): on at
        // <=185+range, off at >=210+range, held between.
        public static bool DecideLightGate(
            bool wasNear, float distM, float rangeM)
        {
            float on = VisibleBoundM + Math.Max(rangeM, 0f);
            if (distM >= on + HysteresisM)
                return false;
            if (distM <= on)
                return true;
            return wasNear;
        }

        // Pure compose decision (verifier-driven).
        public static bool ComposeLightEnabled(
            bool baseEnabled, bool gateNear)
        {
            return baseEnabled && gateNear;
        }

        // Pure room-pulse range clamp (verifier-driven):
        // room max dimension, not diagonal; floor 1 m.
        public static float ClampRoomPulseRange(
            Vector3 extents)
        {
            float maxDim = 2f * Math.Max(extents.x,
                Math.Max(extents.y, extents.z));
            return maxDim > 1f ? maxDim : 1f;
        }

        // Pure idle decision (verifier-driven): an owned
        // light at intensity ~0 must be disabled, not
        // merely dark; near gate composes on top.
        public static bool DecideOwnedLightEnabled(
            float intensity, bool gateNear)
        {
            return intensity > 0.001f && gateNear;
        }

        // Pure entity-light compose (verifier-driven):
        // enabled iff base on, gate near, and intensity
        // above idle. The idle term is what keeps a
        // hidden-door/matcen light (intensity 0) from
        // being resurrected by a near restore.
        public static bool ComposeEntityLightEnabled(
            bool baseEnabled, bool gateNear,
            float intensity)
        {
            return baseEnabled && gateNear &&
                intensity > 0.001f;
        }

        private class Entry
        {
            public Light Light;
            public bool Near = true;
            public bool GateEnabled; // unmanaged/entity
            public bool GateShadows; // shadow-casting
            public bool Entity; // under entity root
            public bool BaseEnabled;
            public bool EnabledGatedOff;
            public bool IdleGatedOff; // entity, intensity~0
            public LightShadows BaseShadows;
            public bool ShadowsGatedOff;
        }

        private static readonly List<Entry> s_entries =
            new List<Entry>();
        private static readonly HashSet<int> s_known =
            new HashSet<int>();
        private static HashSet<int> s_managed =
            new HashSet<int>();
        private static bool s_active;
        private static int s_gatedOffCount;

        // Lights currently held off by this budget
        // (far gate + entity idle), for [D3Fps].
        internal static int GatedOffCount
        {
            get { return s_gatedOffCount; }
        }

        internal static void StartLevel()
        {
            s_entries.Clear();
            s_known.Clear();
            s_managed = new HashSet<int>();
            s_gatedOffCount = 0;
            s_active = SparseSegmentVisibility
                .RenderAllActive();
            if (!s_active)
                return;
            var managed = s_managed;
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld != null && ld.m_level_lights != null)
                    foreach (SegmentLightInfo info in
                             ld.m_level_lights)
                        if (info != null &&
                            info.LightComp != null)
                            managed.Add(info.LightComp
                                .GetInstanceID());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " managed-light read " +
                    "failed (fail open, unmanaged gate " +
                    "off): " + ex.Message);
                return;
            }
            int unmanaged = 0, shadow = 0, skySkipped = 0;
            int managedGated = 0;
            int ownedSkipped = 0, entity = 0;
            foreach (Light light in UnityEngine.Object
                         .FindObjectsOfType<Light>())
            {
                if (light == null ||
                    light.gameObject == null)
                    continue;
                if (SkyLightGate.IsSkyRigLight(
                        light.gameObject.name, light.range,
                        light.intensity, light.shadows,
                        light.color))
                {
                    skySkipped++;
                    continue;
                }
                bool isManaged = managed.Contains(
                    light.GetInstanceID());
                bool castsShadow =
                    light.shadows != LightShadows.None;
                // Dec 28 squeeze2: managed segment lights
                // were skipped trusting stock DisableLights,
                // but census L6 shows 682/929 lights ON
                // (gated only 213) -- the all-visible oracle
                // defeats segment culling. Gate managed
                // lights at the same proven-invisible bound
                // (185 m + range). Compose re-observes base
                // while near and not gated, so DisableLights
                // still owns near state; far state is
                // invisible by the bound proof above.
                // Flight-eye verdict owed; named earmark.
                bool isEntity = false;
                if (!isManaged)
                {
                    if (IsOwnerDriven(light))
                    {
                        ownedSkipped++;
                        continue;
                    }
                    isEntity = IsEntityLight(light);
                }
                s_entries.Add(new Entry
                {
                    Light = light,
                    Near = true,
                    GateEnabled = true,
                    GateShadows = castsShadow,
                    Entity = isEntity,
                    BaseEnabled = light.enabled,
                    BaseShadows = light.shadows,
                });
                s_known.Add(light.GetInstanceID());
                if (!isManaged) unmanaged++;
                else managedGated++;
                if (isEntity) entity++;
                if (castsShadow) shadow++;
            }
            Debug.Log(kTag + " registered unmanaged=" +
                unmanaged + " entity=" + entity +
                " shadow=" + shadow +
                " managed=" + managed.Count +
                " managedGated=" + managedGated +
                " skyRigSkipped=" + skySkipped +
                " ownerDrivenSkipped=" + ownedSkipped +
                " (gate off>185m+range, entity idle " +
                "intensity~0 disabled, sky rig left " +
                "alone named).");
            Tick();
        }

        // Owner-driven lights: a named consumer toggles
        // enabled/intensity on its own tick (slice C
        // item 1); gating them here would fight it.
        private static bool IsOwnerDriven(Light light)
        {
            string name = light.gameObject.name ?? "";
            if (name.StartsWith("clutter_light_") ||
                name.StartsWith("room_pulse_") ||
                name.StartsWith("rotating_light") ||
                name == "console_light" ||
                name == "D3BuildingGlow")
                return true;
            return light.transform
                .GetComponentInParent<PlayerShip>() != null;
        }

        // Prefab lights under an entity root. Stock
        // relevance would toggle these, but the Dec 19
        // all-visible render oracle keeps relevance
        // always on, so nothing ever disables them.
        // GuideBot is exempt, matching EntityGate.
        private static bool IsEntityLight(Light light)
        {
            Transform t = light.transform;
            Robot robot = t.GetComponentInParent<Robot>();
            if (robot != null)
                return !robot.m_is_guide_bot;
            return t.GetComponentInParent<DoorBase>() != null ||
                   t.GetComponentInParent<PropGeneric>() != null ||
                   t.GetComponentInParent<Item>() != null ||
                   t.GetComponentInParent<Forcefield>() != null;
        }

        // Spawned entity lights (matcen bots, grafted
        // props/doors): EntityGate.RegisterRoot calls
        // this for every root it registers after
        // StartLevel, so no scene scan is added. At
        // StartLevel itself s_active is still false
        // (LightBudget starts after EntityGate) and
        // the StartLevel scan above catches those.
        internal static void RegisterRootLights(
            Transform root)
        {
            if (!s_active || root == null)
                return;
            foreach (Light light in root
                         .GetComponentsInChildren<Light>(true))
            {
                if (light == null ||
                    light.gameObject == null)
                    continue;
                int id = light.GetInstanceID();
                if (s_known.Contains(id) ||
                    s_managed.Contains(id))
                    continue;
                if (SkyLightGate.IsSkyRigLight(
                        light.gameObject.name, light.range,
                        light.intensity, light.shadows,
                        light.color))
                    continue;
                if (IsOwnerDriven(light) ||
                    !IsEntityLight(light))
                    continue;
                s_entries.Add(new Entry
                {
                    Light = light,
                    Near = true,
                    GateEnabled = true,
                    GateShadows = light.shadows !=
                        LightShadows.None,
                    Entity = true,
                    BaseEnabled = light.enabled,
                    BaseShadows = light.shadows,
                });
                s_known.Add(id);
            }
        }

        private static int s_hotCursor;

        internal static void Tick()
        { TickChunk(int.MaxValue); }

        internal static void TickChunk(int maxEntries)
        {
            if (!s_active || s_entries.Count == 0)
                return;
            Vector3 playerPos;
            bool havePlayer = ParticleDistanceGate
                .TryGetPlayerPos(out playerPos);
            int flippedOff = 0, flippedOn = 0;
            int gatedOff = 0;
            // Bundle B: bounded chunk per frame over
            // compact entry index; cold light records
            // touched only in-chunk.
            int total = s_entries.Count;
            int scan = Math.Min(maxEntries, total);
            if (maxEntries < int.MaxValue)
                D3HotCold.NoteLightChunk(scan, total);
            var deadEntries = new List<Entry>();
            for (int n = 0; n < scan; n++)
            {
                int i = (s_hotCursor + n) % total;
                Entry e = s_entries[i];
                if (e.Light == null)
                {
                    deadEntries.Add(e);
                    continue;
                }
                bool near = true;
                if (havePlayer)
                {
                    float dist = Vector3.Distance(
                        e.Light.transform.position,
                        playerPos);
                    near = DecideLightGate(e.Near, dist,
                        e.Light.range);
                }
                if (near != e.Near)
                {
                    if (near) flippedOn++;
                    else flippedOff++;
                    e.Near = near;
                }
                if (near)
                {
                    if (e.GateEnabled && e.Entity)
                    {
                        // Entity compose: base && near &&
                        // intensity above idle. Base is
                        // re-observed only when neither
                        // gate is holding the light off,
                        // so an idle-held light keeps its
                        // base for when intensity returns,
                        // and a hidden-door light at
                        // intensity 0 is never restored.
                        if (!e.EnabledGatedOff &&
                            !e.IdleGatedOff)
                            e.BaseEnabled = e.Light.enabled;
                        bool want = ComposeEntityLightEnabled(
                            e.BaseEnabled, true,
                            e.Light.intensity);
                        if (e.Light.enabled != want)
                            e.Light.enabled = want;
                        e.EnabledGatedOff = false;
                        e.IdleGatedOff = e.BaseEnabled &&
                            e.Light.intensity <= 0.001f;
                        if (e.IdleGatedOff)
                            gatedOff++;
                    }
                    else if (e.GateEnabled)
                    {
                        if (e.EnabledGatedOff)
                        {
                            if (e.BaseEnabled &&
                                !e.Light.enabled)
                                e.Light.enabled = true;
                            e.EnabledGatedOff = false;
                        }
                        e.BaseEnabled = e.Light.enabled;
                    }
                    if (e.GateShadows)
                    {
                        if (e.ShadowsGatedOff)
                        {
                            if (e.Light.shadows ==
                                    LightShadows.None &&
                                e.BaseShadows !=
                                    LightShadows.None)
                                e.Light.shadows =
                                    e.BaseShadows;
                            e.ShadowsGatedOff = false;
                        }
                        e.BaseShadows = e.Light.shadows;
                    }
                }
                else
                {
                    if (e.GateEnabled)
                    {
                        if (e.Light.enabled)
                        {
                            e.BaseEnabled = true;
                            e.Light.enabled = false;
                            e.EnabledGatedOff = true;
                        }
                        else if (!e.EnabledGatedOff)
                        {
                            e.BaseEnabled = false;
                        }
                        if (e.EnabledGatedOff &&
                            e.BaseEnabled)
                            gatedOff++;
                        if (e.Entity)
                            e.IdleGatedOff = false;
                    }
                    if (e.GateShadows)
                    {
                        if (e.Light.shadows !=
                                LightShadows.None)
                        {
                            e.BaseShadows = e.Light.shadows;
                            e.Light.shadows =
                                LightShadows.None;
                            e.ShadowsGatedOff = true;
                        }
                        else if (!e.ShadowsGatedOff)
                        {
                            e.BaseShadows =
                                LightShadows.None;
                        }
                    }
                }
            }
            if (total > 0)
                s_hotCursor = (s_hotCursor + scan) % total;
            foreach (Entry d in deadEntries)
                s_entries.Remove(d);
            s_gatedOffCount = gatedOff;
            if (flippedOff > 0 || flippedOn > 0)
                Debug.Log(kTag + " gate: " + flippedOff +
                    " gated off, " + flippedOn + " resumed, " +
                    gatedOff + " lights held off / " +
                    s_entries.Count + " registered.");
        }
    }
}
