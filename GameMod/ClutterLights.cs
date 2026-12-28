using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Clutter / building set-piece lights (grind class 10,
    // Dec 22 2026): D3 generic pages carry a placed-object
    // light (light_dist, rgb, OLF_* flags, time_interval,
    // flicker) for lit clutter -- city neon signs, blinking
    // beacons, Rotatinglight1 fixtures, flash lights, genlights,
    // BossCrystals. The converter has emitted those records as
    // scripted_lighting kind=placed_object_light census entries
    // since Dec 13 with no consumer, so the fixtures glowed by
    // texture emission only and cast no light. This consumer
    // drives them from the sidecar alone (no reconvert needed:
    // deployed L1-L10 sidecars already carry the records plus
    // objects[] gname/type/pos; L11-L15 light up when their
    // sidecars deploy).
    //
    // Scope, universal by gname/type, no per-level literals:
    //   - object type PROP_CLUTTER only (pickups, switches and
    //     GuideBot spewer carriers keep their own consumers);
    //   - light_dist_m > 0 (dist 0 = D3 casts no light; the
    //     flicker-only neon types stay texture-emission, named
    //     earmark in the class-10 report);
    //   - Rotatinglight2/3 excluded: RotatingLights already
    //     owns the fixedrotatinglight02 fixtures (spin, spot,
    //     L1 login-alarm gating, Jason's white outdoor unit).
    //     Double-lighting them would break that flight-proven
    //     behaviour.
    // Census Dec 22: 55 eligible instances live L1-L10
    // (L3 5, L4 23 city neon, L6 1, L7 6, L9 12, L10 8) +
    // 40 parse-level L11-L15 = 95.
    //
    // Behaviour from the D3 generic fields:
    //   OLF_PULSE (4): triangle breathe, period 2*time_interval
    //     (same reading as LoginAlarm PulseTriangle: interval
    //     1.0 = 2 s cycle 0->full->0).
    //   OLF_PULSE_TO_SECOND (8): colour lerps rgb -> rgb2 on
    //     the same triangle (BossCrystals, Flash Light L6-2).
    //   OLF_FLICKERING (1) / OLF_FLICKER_SLIGHTLY (16):
    //     deterministic bounded variation. D3's exact flicker
    //     waveform was not recovered from local data (flicker
    //     field 23-56 on city neon, 0 on Genlight), so the
    //     depth/cadence here is a named approximation, not a
    //     silent claim of D3 truth; Jason's flight judges it.
    //   OLF_TIMEBITS (2): only seen with OLF_PULSE (Cityneoneye)
    //     in eligible types; pulse drives it, timebits alone
    //     would be steady (earmark).
    //   OLF_DIRECTIONAL (32): Rotatinglight1. Sidecar objects[]
    //     carries no rotation, so this is a point light at the
    //     fixture, not D3's directional cone (earmark: emit
    //     object rotation, spot along fixture forward).
    // Intensity 1.0 point / range = light_dist_m: between the
    // bot-weapon point precedent (0.5) and the rotating spot
    // (2.0, range 14). Tunable on flight evidence.
    //
    // Carrier claim: nearest distinct prop carrier (mesh_prop_*
    // MeshFilter or moving_sm* hierarchy root) within 2 m, so
    // a destroyed/deactivated prop takes its light with it.
    // No carrier = standalone light at the D3 position, logged.
    // Fail-open throughout: any failure leaves the level as-is.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelClutterLights)]
    public class GameplayManager_StartLevel_ClutterLights
    {
        static void Postfix()
        {
            try { ClutterLights.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[ClutterLights] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    public static class ClutterLights
    {
        internal const int kOlfFlickering = 1;
        internal const int kOlfTimebits = 2;
        internal const int kOlfPulse = 4;
        internal const int kOlfPulseToSecond = 8;
        internal const int kOlfFlickerSlightly = 16;
        internal const int kOlfDirectional = 32;
        internal const float kBaseIntensity = 1.0f;
        internal const float kClaimRadius = 2.0f;
        internal const int kMaxLights = 256;

        internal class Bound
        {
            public Light Light;
            public D3Sidecar.ScriptedLightingRecord Record;
            public float PhaseS;
            public int Seed;
        }

        private static readonly List<Bound> s_bound =
            new List<Bound>();
        private static GameObject s_driver;
        private static float s_startTime;

        // Pure eligibility (verifier harness drives this exact
        // method). clutterCount < 0 = unknown (pre-Dec22
        // sidecar without the field; objects[] join decides).
        internal static bool IsEligible(string gname,
            float lightDistM, int clutterCount)
        {
            if (string.IsNullOrEmpty(gname))
                return false;
            if (gname == "Rotatinglight2" ||
                gname == "Rotatinglight3")
                return false;
            if (!(lightDistM > 0f) || float.IsNaN(lightDistM) ||
                float.IsInfinity(lightDistM))
                return false;
            if (clutterCount == 0)
                return false;
            return true;
        }

        // Pure intensity factor 0..1 (harness-driven).
        internal static float IntensityFactor(int flags,
            float timeInterval, float t, int seed)
        {
            float factor = 1f;
            if ((flags & kOlfPulse) != 0)
            {
                float interval = timeInterval > 0.01f
                    ? timeInterval : 1f;
                float period = 2f * interval;
                float phase = (t % period) / period;
                if (phase < 0f) phase += 1f;
                factor *= phase < 0.5f
                    ? phase * 2f : 2f - phase * 2f;
            }
            if ((flags & kOlfFlickering) != 0)
            {
                // Deterministic step hash, ~8 steps/s, depth
                // 0.65..1.0. Approximation (see header).
                int step = (int)Math.Floor(t * 8f) + seed * 131;
                factor *= 0.65f + 0.35f * Hash01(step);
            }
            else if ((flags & kOlfFlickerSlightly) != 0)
            {
                int step = (int)Math.Floor(t * 8f) + seed * 131;
                factor *= 0.88f + 0.12f * Hash01(step);
            }
            if (factor < 0f) factor = 0f;
            if (factor > 1f) factor = 1f;
            return factor;
        }

        // Pure colour-lerp factor toward rgb2 (harness-driven):
        // triangle on the pulse period when PULSE_TO_SECOND,
        // else 0 (stay on rgb).
        internal static float SecondColourFactor(int flags,
            float timeInterval, float t)
        {
            if ((flags & kOlfPulseToSecond) == 0)
                return 0f;
            float interval = timeInterval > 0.01f
                ? timeInterval : 1f;
            float period = 2f * interval;
            float phase = (t % period) / period;
            if (phase < 0f) phase += 1f;
            return phase < 0.5f ? phase * 2f : 2f - phase * 2f;
        }

        private static float Hash01(int n)
        {
            // xorshift-ish integer hash -> [0,1).
            uint x = (uint)(n * 2654435761u);
            x ^= x >> 13;
            x *= 2246822519u;
            x ^= x >> 16;
            return (x & 0xFFFFFF) / 16777216f;
        }

        internal static void StartLevel()
        {
            s_bound.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                Debug.Log("[ClutterLights] no bound sidecar; " +
                    "clutter lights OFF.");
                return;
            }
            s_startTime = Time.time;

            // Carrier candidates, scanned once.
            var carriers = new List<Transform>();
            foreach (MeshFilter mf in
                UnityEngine.Object.FindObjectsOfType<MeshFilter>())
            {
                if (mf == null || mf.sharedMesh == null)
                    continue;
                if (mf.sharedMesh.name.StartsWith("mesh_prop_"))
                    carriers.Add(mf.transform);
            }
            foreach (Transform tr in
                UnityEngine.Object.FindObjectsOfType<Transform>())
            {
                if (tr != null && tr.parent != null &&
                    tr.name.StartsWith("moving_sm"))
                {
                    Transform root = tr.parent;
                    if (!carriers.Contains(root))
                        carriers.Add(root);
                }
            }
            var claimed = new HashSet<int>();

            int eligible = 0, attached = 0, standalone = 0;
            var perGname = new Dictionary<string, int>();
            foreach (D3Sidecar.ScriptedLightingRecord rec in
                data.ScriptedLighting)
            {
                if (rec.Kind != "placed_object_light")
                    continue;
                if (!IsEligible(rec.Gname, rec.LightDistM,
                        rec.ClutterCount))
                    continue;
                int boundHere = 0;
                foreach (D3Sidecar.ObjectRecord obj in data.Objects)
                {
                    if (obj.Type != "PROP_CLUTTER" ||
                        obj.Gname != rec.Gname || !obj.HasPos)
                        continue;
                    eligible++;
                    if (s_bound.Count >= kMaxLights)
                    {
                        Debug.Log("[ClutterLights] cap " +
                            kMaxLights + " reached; remaining " +
                            "eligible lights skipped loud.");
                        break;
                    }
                    Transform best = null;
                    float bestDist = float.MaxValue;
                    foreach (Transform c in carriers)
                    {
                        if (c == null ||
                            claimed.Contains(c.GetInstanceID()))
                            continue;
                        float d = Vector3.Distance(
                            c.position, obj.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = c;
                        }
                    }
                    GameObject go = new GameObject(
                        "clutter_light_" + rec.Gname);
                    if (best != null && bestDist <= kClaimRadius)
                    {
                        claimed.Add(best.GetInstanceID());
                        go.transform.SetParent(best, false);
                        go.transform.position = obj.Pos;
                        attached++;
                    }
                    else
                    {
                        go.transform.position = obj.Pos;
                        standalone++;
                        Debug.Log("[ClutterLights] no carrier " +
                            "within " + kClaimRadius + " m of " +
                            rec.Gname + " at " + obj.Pos +
                            " (nearest " +
                            (best == null ? "none"
                                : bestDist.ToString("F2") + " m") +
                            "); standalone light.");
                    }
                    Light light = go.AddComponent<Light>();
                    light.type = LightType.Point;
                    light.color = BaseColour(rec, 0f);
                    light.range = rec.LightDistM;
                    light.intensity = kBaseIntensity;
                    light.shadows = LightShadows.None;
                    s_bound.Add(new Bound
                    {
                        Light = light,
                        Record = rec,
                        PhaseS = (Math.Abs(obj.Handle) % 97) /
                            97f * 2f,
                        Seed = obj.Handle,
                    });
                    boundHere++;
                }
                if (rec.ClutterCount >= 0 &&
                    boundHere != rec.ClutterCount)
                {
                    Debug.Log("[ClutterLights] " + rec.Gname +
                        ": bound " + boundHere + " but sidecar " +
                        "clutter_count=" + rec.ClutterCount +
                        " (objects[] is position authority).");
                }
                if (boundHere > 0)
                    perGname[rec.Gname] = boundHere;
            }
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> kv in perGname)
                parts.Add(kv.Key + " x" + kv.Value);
            Debug.Log("[ClutterLights] bound " + s_bound.Count +
                "/" + eligible + " eligible clutter light(s), " +
                attached + " carrier-claimed, " + standalone +
                " standalone: " + string.Join(", ", parts.ToArray()));
            if (s_bound.Count == 0)
                return;
            s_driver = new GameObject("ClutterLightsDriver");
            s_driver.AddComponent<ClutterLightsDriver>();
            Tick();
        }

        private static Color BaseColour(
            D3Sidecar.ScriptedLightingRecord rec, float t)
        {
            float f = SecondColourFactor(rec.LightFlags,
                rec.TimeInterval, t);
            return new Color(
                Clamp01(rec.LightR + (rec.LightR2 - rec.LightR) * f),
                Clamp01(rec.LightG + (rec.LightG2 - rec.LightG) * f),
                Clamp01(rec.LightB + (rec.LightB2 - rec.LightB) * f));
        }

        private static float Clamp01(float v)
        {
            if (float.IsNaN(v) || v < 0f) return 0f;
            return v > 1f ? 1f : v;
        }

        internal static void Tick()
        {
            float t = Time.time - s_startTime;
            // FPS slice C light budget: owned clutter
            // lights disable at pulse-zero and beyond the
            // safe bound (185m + range); fail-open near
            // with no player ship.
            Vector3 playerPos;
            bool havePlayer = ParticleDistanceGate
                .TryGetPlayerPos(out playerPos);
            foreach (Bound b in s_bound)
            {
                if (b.Light == null)
                    continue;
                float lt = t + b.PhaseS;
                b.Light.intensity = kBaseIntensity *
                    IntensityFactor(b.Record.LightFlags,
                        b.Record.TimeInterval, lt, b.Seed);
                bool near = !havePlayer ||
                    LightBudget.DecideLightGate(true,
                        Vector3.Distance(
                            b.Light.transform.position,
                            playerPos),
                        b.Light.range);
                b.Light.enabled =
                    LightBudget.DecideOwnedLightEnabled(
                        b.Light.intensity, near);
                if ((b.Record.LightFlags &
                        kOlfPulseToSecond) != 0)
                    b.Light.color = BaseColour(b.Record, lt);
            }
        }
    }

    public class ClutterLightsDriver : MonoBehaviour
    {
        void Update()
        {
            try { ClutterLights.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[ClutterLights] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }
}
