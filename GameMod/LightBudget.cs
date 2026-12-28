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
    // it turned off with base still true. Consumer-
    // owned lights (clutter/room-pulse/rotating/console
    // by name, anything under a Robot/Door/Prop/Item/
    // Forcefield/PlayerShip root) are excluded here --
    // their owners gate them (item 1) or stock does.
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

        private class Entry
        {
            public Light Light;
            public bool Near = true;
            public bool GateEnabled; // unmanaged
            public bool GateShadows; // shadow-casting
            public bool BaseEnabled;
            public bool EnabledGatedOff;
            public LightShadows BaseShadows;
            public bool ShadowsGatedOff;
        }

        private static readonly List<Entry> s_entries =
            new List<Entry>();
        private static bool s_active;

        internal static void StartLevel()
        {
            s_entries.Clear();
            s_active = SparseSegmentVisibility
                .RenderAllActive();
            if (!s_active)
                return;
            var managed = new HashSet<int>();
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
            int ownedSkipped = 0;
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
                if (isManaged && !castsShadow)
                    continue; // DisableLights owns it
                if (!isManaged && IsConsumerOwned(light))
                {
                    ownedSkipped++;
                    continue;
                }
                s_entries.Add(new Entry
                {
                    Light = light,
                    Near = true,
                    GateEnabled = !isManaged,
                    GateShadows = castsShadow,
                    BaseEnabled = light.enabled,
                    BaseShadows = light.shadows,
                });
                if (!isManaged) unmanaged++;
                if (castsShadow) shadow++;
            }
            Debug.Log(kTag + " registered unmanaged=" +
                unmanaged + " shadow=" + shadow +
                " managed=" + managed.Count +
                " skyRigSkipped=" + skySkipped +
                " consumerOwnedSkipped=" + ownedSkipped +
                " (gate off>185m+range, sky rig left " +
                "alone named).");
            Tick();
        }

        private static bool IsConsumerOwned(Light light)
        {
            string name = light.gameObject.name ?? "";
            if (name.StartsWith("clutter_light_") ||
                name.StartsWith("room_pulse_") ||
                name.StartsWith("rotating_light") ||
                name == "console_light" ||
                name == "D3BuildingGlow")
                return true;
            Transform t = light.transform;
            return t.GetComponentInParent<Robot>() != null ||
                   t.GetComponentInParent<DoorBase>() != null ||
                   t.GetComponentInParent<PropGeneric>() != null ||
                   t.GetComponentInParent<Item>() != null ||
                   t.GetComponentInParent<Forcefield>() != null ||
                   t.GetComponentInParent<PlayerShip>() != null;
        }

        internal static void Tick()
        {
            if (!s_active || s_entries.Count == 0)
                return;
            Vector3 playerPos;
            bool havePlayer = ParticleDistanceGate
                .TryGetPlayerPos(out playerPos);
            int flippedOff = 0, flippedOn = 0;
            int gatedOff = 0;
            for (int i = s_entries.Count - 1; i >= 0; i--)
            {
                Entry e = s_entries[i];
                if (e.Light == null)
                {
                    s_entries.RemoveAt(i);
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
                    if (e.GateEnabled)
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
            if (flippedOff > 0 || flippedOn > 0)
                Debug.Log(kTag + " gate: " + flippedOff +
                    " gated off, " + flippedOn + " resumed, " +
                    gatedOff + " unmanaged held off / " +
                    s_entries.Count + " registered.");
        }
    }
}
