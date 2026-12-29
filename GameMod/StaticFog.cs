using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Static room-fog tints, all colours (Wave 2A, Dec 13,
    // 2026): the converter places a poc vehicle carrier (mine
    // index 5 orange / 6 pink prefab) in every RF_FOG room at
    // depth <= 4000, whatever the room's fog colour, and the
    // sidecar fog_carriers[] record carries the true colour,
    // depth and density. This consumer claims the carrier
    // particle systems by exact position (the RoomFog claim
    // pattern) and tints startColor to the room colour (alpha
    // preserved from the prefab), scaling emission rate +
    // particle cap together by density -- rate alone saturates
    // (the BlackSteamDouble cap trap).
    //
    // Density is proportional to 1/depth (D3 fog alpha =
    // distance-into-fog / fog_depth, render.cpp RenderFogFaces),
    // normalised to 1 at depth 400: L1's proven orange/pink
    // carriers (depth 200-400) keep today's full-rate look, L2's
    // green rooms (depth 2000) run at 0.2, depth 4000 at the
    // 0.1 floor. The converter mirrors this rule in
    // converters.d3_fog.fog_density; the verifier asserts both.
    //
    // Rooms an active scripted room_fog record owns are marked
    // scripted in the sidecar and skipped here -- RoomFog drives
    // those carriers over time and the two consumers must never
    // fight over one particle system.
    //
    // Fail-open: no bound sidecar / no active records leaves the
    // carriers exactly as placed (prefab tint, full rate) and
    // logs why. Carrier scans repeat every few seconds
    // (late-loading chunks) and claim by position only, so no
    // other particle system is ever touched.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelStaticFog)]
    public class GameplayManager_StartLevel_StaticFog
    {
        static void Postfix()
        {
            try { StaticFog.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[StaticFog] StartLevel postfix failed: " +
                    ex.ToString());
            }
        }
    }

    // Pure density math (no Unity types): the verifier harness
    // drives this exact shipped code via reflection.
    public static class StaticFogMath
    {
        // Dec 29 2026 (Jason L6 energy-centre whiteout,
        // many levels too thick): D3 fog alpha =
        // clamp(distance_into_fog / fog_depth)
        // (render.cpp RenderFogFaces), distance in D3
        // units (5 per Overload metre at SCALE 0.20).
        // The old law min(1,400/depth) delivered full
        // carrier rate for every depth <= 400 -- the
        // L6 energy centre (depth 300, room ~6 m
        // across) ran 4 full-rate carriers where D3
        // alpha across the whole room is at most
        // 31/300 = 0.10. New law: density = D3 alpha
        // at a 20 m reference sightline (100 D3 units),
        // capped by the alpha at the room's own
        // diameter (no in-room sightline is longer):
        //   density = min(1, min(100, diam_u)/depth)
        // Depth 70/100 stay 1 (D3 alpha at 20 m is 1,
        // genuinely thick); 300 large -> 0.333, 300 in
        // a 6 m room -> 0.105, 2000 -> 0.05, 4000 ->
        // 0.025. Converter mirror: d3_fog.fog_density.
        public const float ReferenceDepth = 100f;
        public const float D3UnitsPerMetre = 5f;

        public static float Density(float depthD3)
        {
            return Density(depthD3, 0f);
        }

        // roomDiameterM <= 0 = unknown/large room: the
        // 20 m reference sightline alone caps density.
        public static float Density(float depthD3,
            float roomDiameterM)
        {
            if (depthD3 <= 0f)
                return 0f;
            float sightU = ReferenceDepth;
            if (roomDiameterM > 0f)
            {
                float diamU = roomDiameterM *
                    D3UnitsPerMetre;
                if (diamU < sightU)
                    sightU = diamU;
            }
            float d = sightU / depthD3;
            return d > 1f ? 1f : d;
        }

        // Room diameter from sidecar extents (half
        // extents, metres): longest horizontal axis.
        public static float RoomDiameterM(float extX,
            float extZ)
        {
            float d = 2f * (extX > extZ ? extX : extZ);
            return d > 0f ? d : 0f;
        }

        // Dec 24 2026 black fog (L4: 16 rooms colour
        // (0,0,0) depth 700, carrier alpha 0.055 x density
        // 0.571 = invisible). Dark colours need alpha to
        // read as fog at all; bright L1 control unchanged.
        // Tuning earmark: flight verdict required.
        public static float AlphaFor(float r, float g,
            float b, float baseAlpha, float density)
        {
            float lum = 0.2126f * r + 0.7152f * g +
                0.0722f * b;
            if (lum >= 0.25f)
                return baseAlpha;
            float dark = 1f - lum / 0.25f;
            float target = 0.35f * density;
            float alpha = baseAlpha +
                dark * (target - baseAlpha);
            return alpha > baseAlpha ? alpha : baseAlpha;
        }
    }

    public static class StaticFog
    {
        private const float kCarrierRadius = 1.0f;
        private const float kRescanInterval = 5.0f;

        internal class Carrier
        {
            public ParticleSystem Ps;
            public float BaseRate;
            public int BaseCap;
            public float BaseAlpha;
            // FPS slice B distance gate (ranked 4):
            // gate-owned emission state, composed with
            // the static density tuning above, which the
            // gate never rewrites.
            public bool GateNear = true;
        }

        internal class FogRoomState
        {
            public D3Sidecar.FogCarrierRecord Record;
            public List<Carrier> Carriers = new List<Carrier>();
            public HashSet<int> ClaimedIds = new HashSet<int>();
        }

        private static readonly List<FogRoomState> s_rooms =
            new List<FogRoomState>();
        private static GameObject s_driver;
        private static float s_rescanTimer;
        private static float s_gateTimer;

        internal static void StartLevel()
        {
            s_rooms.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.FogCarriers.Count == 0)
            {
                Debug.Log("[StaticFog] no bound sidecar " +
                    "fog_carriers; static fog tint OFF.");
                return;
            }
            int scripted = 0;
            foreach (D3Sidecar.FogCarrierRecord rec in
                    data.FogCarriers)
            {
                if (!rec.ConsumerActive)
                    continue;
                if (rec.Scripted)
                {
                    scripted++;
                    continue;
                }
                s_rooms.Add(new FogRoomState { Record = rec });
            }
            if (s_rooms.Count == 0)
            {
                Debug.Log("[StaticFog] StartLevel: no static fog " +
                    "rooms (" + scripted +
                    " scripted room(s) owned by RoomFog).");
                return;
            }
            Debug.Log("[StaticFog] StartLevel: " + s_rooms.Count +
                " static fog room(s), " + scripted +
                " scripted skipped.");
            s_driver = new GameObject("StaticFogDriver");
            s_driver.AddComponent<StaticFogDriver>();
            s_rescanTimer = 0f;
            s_gateTimer = 0f;
            ScanCarriers();
        }

        private static void ScanCarriers()
        {
            ParticleSystem[] all =
                UnityEngine.Object.FindObjectsOfType<ParticleSystem>();
            foreach (FogRoomState room in s_rooms)
            {
                int claimed = 0;
                foreach (ParticleSystem ps in all)
                {
                    if (ps == null ||
                        room.ClaimedIds.Contains(ps.GetInstanceID()))
                        continue;
                    Vector3 pos = ps.transform.position;
                    bool near = false;
                    foreach (Vector3 carrierPos in
                            room.Record.CarrierPositions)
                        if (Vector3.Distance(pos, carrierPos) <=
                                kCarrierRadius)
                            near = true;
                    if (!near && ps.transform.parent != null)
                    {
                        Vector3 parentPos =
                            ps.transform.parent.position;
                        foreach (Vector3 carrierPos in
                                room.Record.CarrierPositions)
                            if (Vector3.Distance(parentPos,
                                    carrierPos) <= kCarrierRadius)
                                near = true;
                    }
                    if (!near)
                        continue;
                    room.ClaimedIds.Add(ps.GetInstanceID());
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
                    room.Carriers.Add(carrier);
                    claimed++;
                    ApplyCarrier(room.Record, carrier);
                    ParticleDistanceGate.ApplyCarrierGate(
                        carrier.Ps, carrier.GateNear);
                }
                if (claimed > 0)
                    Debug.Log("[StaticFog] room " +
                        room.Record.RoomNum + " colour (" +
                        room.Record.R + "," + room.Record.G + "," +
                        room.Record.B + ") depth " +
                        room.Record.DepthD3 + " density " +
                        room.Record.Density + ": claimed " +
                        claimed + " carrier(s), " +
                        room.Carriers.Count + "/" +
                        room.Record.CarrierPositions.Count +
                        " total.");
                else if (room.Carriers.Count == 0)
                    Debug.Log("[StaticFog] room " +
                        room.Record.RoomNum +
                        ": no carriers found yet (will re-scan).");
            }
        }

        private static void ApplyCarrier(
            D3Sidecar.FogCarrierRecord rec, Carrier carrier)
        {
            float density = StaticFogMath.Density(
                rec.DepthD3,
                StaticFogMath.RoomDiameterM(
                    rec.Extents.x, rec.Extents.z));
            var emission = carrier.Ps.emission;
            emission.rateOverTime = carrier.BaseRate * density;
            var main = carrier.Ps.main;
            main.maxParticles = Math.Max(1,
                (int)Math.Round(carrier.BaseCap * density));
            main.startColor =
                new ParticleSystem.MinMaxGradient(new Color(
                    rec.R, rec.G, rec.B,
                    StaticFogMath.AlphaFor(rec.R, rec.G,
                        rec.B, carrier.BaseAlpha, density)));
        }

        // FPS slice B gate tick, riding the existing
        // driver Update at 4 Hz: per-carrier hysteresis
        // decision, native state touched only on flips,
        // one summary log line per flip tick (never per
        // carrier). Fail-open near with no player ship.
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
            foreach (FogRoomState room in s_rooms)
                foreach (Carrier carrier in room.Carriers)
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
                    if (nowNear == wasNear)
                        continue;
                    carrier.GateNear = nowNear;
                    ParticleDistanceGate.ApplyCarrierGate(
                        carrier.Ps, nowNear);
                    if (nowNear) resumed++;
                    else gatedOff++;
                }
            if (gatedOff > 0 || resumed > 0)
                Debug.Log("[StaticFog] particle gate: " +
                    gatedOff + " gated off, " + resumed +
                    " resumed, near " + near + "/" + total +
                    " (off>" +
                    ParticleDistanceGate.OffRadiusM +
                    "m resume<" +
                    ParticleDistanceGate.ResumeRadiusM +
                    "m).");
        }

        internal static void Tick(float dt)
        {
            TickGate(dt);
            s_rescanTimer += dt;
            bool needScan = false;
            foreach (FogRoomState room in s_rooms)
                if (room.Carriers.Count <
                        room.Record.CarrierPositions.Count)
                    needScan = true;
            if (needScan && s_rescanTimer >= kRescanInterval)
            {
                s_rescanTimer = 0f;
                ScanCarriers();
            }
        }
    }

    public class StaticFogDriver : MonoBehaviour
    {
        private void Update()
        {
            try { StaticFog.Tick(Time.deltaTime); }
            catch (Exception ex)
            {
                Debug.Log("[StaticFog] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }
}
