using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // D3 room pulse / strobe / flicker lighting (grind class
    // 12 geometry, Dec 22 2026). D3 rooms carry pulse_time /
    // pulse_offset bytes and RF_STROBE / RF_FLICKER flags;
    // render.cpp ComputeRoomPulseLight scales every face's
    // vertex light in the room by Room_light_val:
    //   pulse: triangle 0..1, half-period =
    //     pulse_time * WALL_PULSE_INCREMENT (0.01 s), phase
    //     shifted by pulse_offset * 0.01 s;
    //   strobe: 0 on alternate 0.1 s steps,
    //     ((int)(Gametime * 10) + roomnum) % 2;
    //   flicker: 0 on a per-frame coin flip (ps_rand() % 2).
    // Every converter ROOM walker read these fields and
    // dropped them, so L1's 3 flicker rooms, L2's 4 pulse
    // rooms and L4's 9 flicker rooms lit steady. The
    // converter now emits them as sidecar geometry_rooms[]
    // records (converters/d3_geometry_rooms.py); this
    // consumer drives the consumer_active ones. Mirror-only
    // records stay census (no planar-reflection consumer).
    //
    // Rendering approximation (named, flight-tunable): D3
    // multiplies baked vertex light, which Overload bakes
    // into vertex colours we cannot rescale per room. This
    // consumer claims the existing point/spot Lights whose
    // position sits inside the room AABB (the converter's
    // decal/fixture lights for that room) and scales their
    // intensity by the exact D3 scalar, so a flicker room's
    // fixture lights really do cut out. Lights owned by
    // other consumers (clutter_light_*, rotating/alarm
    // fixtures by name) are never claimed. A room with no
    // claimable light gets one spawned point light at the
    // room centre (intensity kSpawnIntensity, range = room
    // diagonal) driven by the same scalar -- additive where
    // D3 is multiplicative, so the room breathes/flickers
    // but never goes darker than its baked base. That gap
    // is the named earmark; Jason's flight judges it.
    //
    // Flicker coin flip is a seeded integer hash of
    // (frame, room) instead of ps_rand: deterministic,
    // ~50% duty, no RNG state (class-18 CI pattern).
    // Fail-open throughout.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRoomPulse)]
    public class GameplayManager_StartLevel_RoomPulseLights
    {
        static void Postfix()
        {
            try { RoomPulseLights.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[RoomPulseLights] StartLevel " +
                    "postfix failed: " + ex.ToString());
            }
        }
    }

    // Pure D3 scalar math (no Unity types): the verifier
    // harness drives this exact shipped code by reflection.
    public static class RoomPulseMath
    {
        public const float kWallPulseIncrement = 0.01f;

        // render.cpp ComputeRoomPulseLight, verbatim logic.
        // t = seconds since level start (Gametime analogue),
        // frame = render frame counter for the flicker flip.
        public static float Scalar(int pulseTime,
            int pulseOffset, bool strobe, bool flicker,
            float t, int roomNum, int frame)
        {
            float val;
            if (pulseTime == 0)
            {
                val = 1f;
            }
            else
            {
                float ptime = pulseTime *
                    kWallPulseIncrement;
                float addTime = pulseOffset *
                    kWallPulseIncrement;
                int intTime = (int)((t + addTime) /
                    (ptime * 2f));
                float leftTime = (t + addTime) -
                    (intTime * ptime * 2f);
                float normTime = leftTime / ptime;
                val = normTime > 1f
                    ? 1f - (normTime - 1f)
                    : normTime;
            }
            if (strobe)
            {
                int v = (int)(t * 10f) + roomNum;
                if ((v % 2) != 0)
                    val = 0f;
            }
            if (flicker)
            {
                if (FlickerCoin(frame, roomNum))
                    val = 0f;
            }
            if (val < 0f) val = 0f;
            if (val > 1f) val = 1f;
            return val;
        }

        // Seeded coin flip, ~50% duty (ps_rand() % 2
        // analogue; deterministic per frame+room).
        public static bool FlickerCoin(int frame, int roomNum)
        {
            uint x = (uint)(frame * 2654435761u) ^
                (uint)(roomNum * 2246822519u);
            x ^= x >> 13;
            x *= 3266489917u;
            x ^= x >> 16;
            return (x & 1u) != 0u;
        }

        public static bool IsActive(int pulseTime,
            bool strobe, bool flicker)
        {
            return pulseTime > 0 || strobe || flicker;
        }
    }

    public static class RoomPulseLights
    {
        internal const float kSpawnIntensity = 0.8f;
        internal const int kMaxRooms = 64;

        internal class Bound
        {
            public D3Sidecar.GeometryRoomRecord Record;
            public List<Light> Claimed =
                new List<Light>();
            public List<float> BaseIntensity =
                new List<float>();
            public Light Spawned;
        }

        private static readonly List<Bound> s_bound =
            new List<Bound>();
        private static GameObject s_driver;
        private static float s_startTime;

        internal static void StartLevel()
        {
            s_bound.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null ||
                data.GeometryRooms.Count == 0)
            {
                Debug.Log("[RoomPulseLights] no bound " +
                    "sidecar geometry_rooms; room pulse OFF.");
                return;
            }
            s_startTime = Time.time;
            Light[] allLights =
                UnityEngine.Object.FindObjectsOfType<Light>();
            var claimedIds = new HashSet<int>();
            int active = 0, claimedTotal = 0, spawned = 0;
            foreach (D3Sidecar.GeometryRoomRecord rec
                in data.GeometryRooms)
            {
                if (!rec.ConsumerActive)
                    continue;
                if (s_bound.Count >= kMaxRooms)
                {
                    Debug.Log("[RoomPulseLights] cap " +
                        kMaxRooms + " reached; remaining " +
                        "rooms skipped loud.");
                    break;
                }
                active++;
                var bound = new Bound { Record = rec };
                foreach (Light light in allLights)
                {
                    if (light == null ||
                        claimedIds.Contains(
                            light.GetInstanceID()))
                        continue;
                    if (light.type != LightType.Point &&
                        light.type != LightType.Spot)
                        continue;
                    string name = light.gameObject.name ??
                        string.Empty;
                    if (name.StartsWith("clutter_light_") ||
                        name.StartsWith("room_pulse_"))
                        continue;
                    Vector3 p = light.transform.position;
                    if (Math.Abs(p.x - rec.Centre.x) >
                            rec.Extents.x ||
                        Math.Abs(p.y - rec.Centre.y) >
                            rec.Extents.y ||
                        Math.Abs(p.z - rec.Centre.z) >
                            rec.Extents.z)
                        continue;
                    claimedIds.Add(light.GetInstanceID());
                    bound.Claimed.Add(light);
                    bound.BaseIntensity.Add(light.intensity);
                }
                claimedTotal += bound.Claimed.Count;
                if (bound.Claimed.Count == 0)
                {
                    var go = new GameObject(
                        "room_pulse_" + rec.RoomNum);
                    go.transform.position = rec.Centre;
                    Light light = go.AddComponent<Light>();
                    light.type = LightType.Point;
                    light.color = Color.white;
                    // FPS slice C light budget: clamp
                    // spawned range from room diagonal to
                    // room max dimension (footprint).
                    light.range = LightBudget
                        .ClampRoomPulseRange(rec.Extents);
                    light.intensity = kSpawnIntensity;
                    light.shadows = LightShadows.None;
                    bound.Spawned = light;
                    spawned++;
                }
                s_bound.Add(bound);
            }
            Debug.Log("[RoomPulseLights] bound " + active +
                " active geometry room(s), claimed " +
                claimedTotal + " existing light(s), spawned " +
                spawned + " centre light(s); " +
                data.GeometryRooms.Count +
                " geometry_rooms record(s) total.");
            if (s_bound.Count == 0)
                return;
            s_driver = new GameObject(
                "RoomPulseLightsDriver");
            s_driver.AddComponent<RoomPulseLightsDriver>();
            Tick();
        }

        internal static void Tick()
        {
            float t = Time.time - s_startTime;
            int frame = Time.frameCount;
            foreach (Bound b in s_bound)
            {
                float scalar = RoomPulseMath.Scalar(
                    b.Record.PulseTime, b.Record.PulseOffset,
                    b.Record.Strobe, b.Record.Flicker,
                    t, b.Record.RoomNum, frame);
                for (int i = 0; i < b.Claimed.Count; i++)
                {
                    if (b.Claimed[i] != null)
                        b.Claimed[i].intensity =
                            b.BaseIntensity[i] * scalar;
                }
                if (b.Spawned != null)
                {
                    b.Spawned.intensity =
                        kSpawnIntensity * scalar;
                    // FPS slice C: spawned light is ours;
                    // scalar-0 (strobe/flicker off) disables
                    // it. Claimed lights stay intensity-
                    // only above: DisableLights owns their
                    // enabled flag.
                    b.Spawned.enabled = LightBudget
                        .DecideOwnedLightEnabled(
                            b.Spawned.intensity, true);
                }
            }
        }
    }

    public class RoomPulseLightsDriver : MonoBehaviour
    {
        void Update()
        {
            try { RoomPulseLights.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[RoomPulseLights] driver " +
                    "failed: " + ex.ToString());
                enabled = false;
            }
        }
    }
}
