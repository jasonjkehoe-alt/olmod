using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Rotating warning lights (Nov 21, 2026; alarm update Dec 3, 2026):
    // the D3 fixedrotatinglight02 (mine_15) fixtures rotate in D3, but the
    // conversion leaves them static -- the lens glows (yellowligthcc
    // emission) but the fixture never turns and casts no real light.
    // Jason: "they must ROTATE, GLOW, and CAST LIGHT -- all three."
    //
    // Geometry (fixedrotatinglight02.oof, single submodel Light02, offset
    // 0; 1 .oof unit = 0.2 m): the fixture hangs from its mount at the
    // origin (bounds y[-0.90, 0.02] m) and the 2 lens faces sit on the +Z
    // side (centroids (0.11, -0.51, 0.57) and (-0.10, -0.36, 0.59) m,
    // normal (0, -0.135, 0.991) -- outward and slightly down). So the
    // fixture rotates about its own local Y (the mount axis): the lens
    // sweeps horizontally around the room, exactly a warning beacon.
    //
    // Identification: the carrier's MeshFilter wears the mesh
    // "mesh_prop_fixedrotatinglight02" (the generic prop builder names
    // the mesh mesh_prop_<modelKey>). No hardcoded positions. The patch
    // runs at level start (same GameplayManager.StartLevel postfix
    // pattern as TextureMotionManager) and attaches a RotatingLight
    // MonoBehaviour to each carrier.
    //
    // Outdoor classification (Universalization Phase 2b-7, Dec 11,
    // 2026): the deleted level literal was an x threshold separating
    // the one outdoor fixture from the indoor ones on L1. It is
    // replaced by terrain-segment containment gated on the sidecar's
    // terrain_bounds (contract sections 2/5/10): a fixture is outdoor
    // iff its position lies inside terrain_bounds AND every level
    // segment whose AABB contains it is a terrain cube (the
    // 16x8x16 m size test, SkyLightGate.IsTerrainCubeSize). Bounds
    // alone are NOT sufficient -- on L1 the terrain AABB overlaps the
    // building and two indoor fixtures sit inside it; the segment
    // clause is what keeps them indoor (proven on disk against all
    // 15 L1 fixtures: exactly the same one outdoor, 14 indoor, as
    // the deleted threshold). No bound sidecar (absent/refused) =
    // feature off, loud log, no literal fallback, never crash. A
    // sidecar with terrain_bounds null (level has no terrain) means
    // no fixture is outdoor; indoor fixtures still rotate/pulse --
    // the outdoor sub-classification is off, the lights stay.
    //
    // The light (Dec 3, from D3's table.gam generic pages, decoded and
    // verified -- see the login-alarm report):
    //   Rotatinglight3 (oid 458, the 14 indoor fixtures): pure red
    //     (1.0, 0.0, 0.0), light_distance 70.0, OLF_PULSE with
    //     time_interval 1.0 s (a smooth 2 s breathe 0 -> full -> 0).
    //     The lens TEXTURE is yellow (yellowligthcc) but the light it
    //     casts is pure red -- both are right about different things,
    //     so the lens material is NOT touched here.
    //   Rotatinglight2 (oid 448, the ONE outdoor fixture): D3's generic
    //     is orange-red (1.0, 0.2, 0.0), light_distance 70.0,
    //     OLF_DIRECTIONAL -- but Jason (Dec 3 flight on merge #2) wants
    //     this one WHITE (1,1,1) at all times, spinning at all times:
    //     the red outdoor beam was a leftover nobody looks at closely,
    //     and it reads wrong next to the white lens. Deliberate
    //     override of the D3 generic, not a data error.
    //     The converter maps both generics to fixedrotatinglight02, so
    //     the .sp cannot tell them apart; the DLL does, by terrain
    //     containment (see the classification note above).
    //   The light is a runtime SpotLight, child of the carrier at the
    //   lens position, aimed along the lens normal -- it rotates WITH
    //   the fixture, so the beam sweeps the room. The Spot is kept (the
    //   established sweeping-beacon look); D3's light is omnidirectional,
    //   so a PointLight is a one-line change if Jason wants the full
    //   red wash instead.
    //
    // Login gating (Dec 3, the alarm): D3 Script 033 sets the 14 indoor
    // rotators' lighting distance to 0.0 at level start (dark), and
    // Script 004 (Primary Login Switch, room 87) sets it to 70.0 and
    // plays the siren on every rotator. So on the login level (L1) the
    // indoor fixtures are STATIC and DARK until the login event, then
    // they spin and pulse red. The outdoor fixture is NOT in Script
    // 033/004's handle list, so it is on from level start (white,
    // steady, 70 m, spinning at 120 deg/s from t=0). On other levels
    // (no Primary console) the indoor
    // fixtures use the D3 generic light from level start -- the gating
    // is L1-script-specific, the light itself is not.
    //
    // The lens (Dec 3 flight finding on the merged DLL): the fixtures
    // spun and projected the red light, but the lens on the turning
    // fixture still glowed WHITE while doing it. Proven on disk
    // (UnityPy probe of the live poc bundle, entity_mine_15 prefab):
    // the mesh has 4 submeshes; slot 3 is the lens material
    // "mat_prop_fixedrotatinglight02_6", _MainTex
    // "prop_tex_yellowligthcc", _EmissionColor (0.8, 0.8, 0.8), keyword
    // _EMISSION, no emission map. The glow is a FLAT near-white
    // emission -- that is why the lens reads white, not yellow (the
    // yellow texture is only the diffuse albedo; the emissive part is
    // the flat 0.8 gray). Slots 0-2 have black emission (caution
    // stripe, grey cap, juggtoe).
    //   Jason: "it should be white and not moving and then when it's
    //   triggered it should turn red and then start moving and do that
    //   cool red light that it's doing." So the lens follows the alarm
    //   state: white + still before the trigger, red + spinning after.
    //   The switch is per-fixture (renderer.materials clones the
    //   shared materials per carrier), driven every frame off the same
    //   state the Spot uses, so save/load restore and the alarm reset
    //   both work. The OUTDOOR fixture's lens is untouched by this job
    //   (its light is on from t=0 and it was never part of the
    //   finding) -- and its Spot is now WHITE too (Dec 3 flight
    //   finding on merge #2: Jason wants the outdoor unit white at all
    //   times, spinning at all times; see kOutdoorColor).
    //
    // The alarm state lives in LoginAlarmState (LoginAlarm.cs); the
    // components read it every frame, so StartLevel postfix order and
    // the save/load restore both work. The siren starts from here too
    // (one looping AudioSource per indoor fixture, created once when
    // the alarm fires -- see LoginAlarmAudio.StartSirenOn).
    //
    // Fail-open: any exception logs and the fixtures stay static (the
    // level never depends on this patch to load). A carrier that already
    // has a RotatingLight (StartLevel called twice in one scene) is
    // skipped, so a restart never doubles the speed or the lights.
    // The one deliberate non-fail-open case is sidecar refusal: no
    // bound sidecar = no classification data = feature off (the
    // loader already logged the refusal loudly).
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRotatingLights)]
    public class GameplayManager_StartLevel_RotatingLights
    {
        private const string kRotatingLightMesh = "mesh_prop_fixedrotatinglight02";

        static void Postfix()
        {
            try { PostfixInner(); }
            catch (System.Exception ex)
            {
                Debug.Log("[RotatingLights] StartLevel postfix failed: " + ex.ToString());
            }
        }

        static void PostfixInner()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                Debug.Log("[RotatingLights] no bound D3 sidecar; rotating lights OFF for this level (no literal fallback).");
                return;
            }
            MeshFilter[] filters = Object.FindObjectsOfType<MeshFilter>();
            int attached = 0;
            int skipped = 0;
            int outdoor = 0;
            foreach (MeshFilter mf in filters)
            {
                if (mf == null || mf.sharedMesh == null)
                    continue;
                if (mf.sharedMesh.name != kRotatingLightMesh)
                    continue;
                GameObject carrier = mf.gameObject;
                if (carrier == null)
                    continue;
                if (carrier.GetComponent<RotatingLight>() != null)
                {
                    skipped++;
                    continue;
                }
                RotatingLight rl = carrier.AddComponent<RotatingLight>();
                if (rl != null)
                {
                    attached++;
                    // Classify now, before Start() runs next frame:
                    // terrain_bounds + containing-segment sizes.
                    Vector3 pos = carrier.transform.position;
                    rl.IsOutdoor = RotatingLight.ClassifyOutdoor(
                        data, pos,
                        RotatingLight.ContainingSegmentSizes(pos));
                    if (rl.IsOutdoor)
                        outdoor++;
                }
            }
            Debug.Log("[RotatingLights] attached to " + attached + " fixture(s), skipped " + skipped + " already-rotating, outdoor " + outdoor + " (terrain_bounds " + (data.TerrainBounds == null ? "none" : data.TerrainBounds.TerrainCubeCount + " cubes") + ").");
        }
    }

    // The per-fixture rotator. Added to the carrier at level start.
    // Rotates the whole fixture about its local Y (the mount axis) and
    // carries a SpotLight through the lens, so the beam sweeps the room.
    // Time.deltaTime respects pause; the pulse clock only advances while
    // the fixture is active, so the pulse starts at 0 at login.
    public class RotatingLight : MonoBehaviour
    {
        // One revolution per 3 s -- a calm warning-beacon sweep. Tunable;
        // D3's exact rate was not recovered from local data (frames 0-64
        // in a 1.0 s loop; the RANI reader is not in the local source).
        private const float kDegreesPerSecond = 120f;
        // Lens position / aim in the fixture's local frame (metres,
        // from fixedrotatinglight02.oof): the average of the 2 lens-face
        // centroids, and their shared normal.
        private static readonly Vector3 kLensLocalPos = new Vector3(0f, -0.44f, 0.58f);
        private static readonly Vector3 kLensNormal = new Vector3(0f, -0.135f, 0.991f);
        // D3 generic light values (table.gam, verified Dec 3).
        private const float kLightRange = 14.0f;
        private const float kLightSpotAngle = 60.0f;
        private const float kLightIntensity = 2.0f;
        private static readonly Color kLightColor = new Color(1.0f, 0.0f, 0.0f);
        private static readonly Color kOutdoorColor = new Color(1.0f, 1.0f, 1.0f);
        // Lens emission when the alarm is on: pure red, the same red
        // as the Spot (kLightColor). Untriggered the lens keeps its
        // stock near-white emission (0.8 gray, recorded per fixture).
        private static readonly Color kLensRed = new Color(1.0f, 0.0f, 0.0f);

        // Set by the StartLevel postfix from ClassifyOutdoor before
        // Start() runs; default indoor if a component is ever added
        // any other way.
        internal bool IsOutdoor { get; set; }
        private Light m_light;
        private bool m_sirenStarted;
        private float m_time;
        // The lens material instance (slot 3, mat_prop_..._6) and its
        // stock emission, recorded at Start. Null / not-found means
        // the lens is left exactly as the prefab built it.
        private Material m_lensMaterial;
        private Color m_lensOriginalEmission;
        private bool m_lensRed;
        private bool m_lensFound;

        // Pure outdoor classification (unit-testable; the verifier
        // harness drives this exact method against live + synthetic
        // sidecars). Outdoor iff ALL of:
        //   - a bound sidecar with terrain_bounds present,
        //   - pos inside terrain_bounds (inclusive),
        //   - at least one level segment contains pos, and every
        //     containing segment is a terrain cube by AABB size.
        // The segment clause is load-bearing: terrain_bounds is an
        // AABB over all terrain cubes and overlaps indoor space on
        // L1, so bounds alone would call indoor fixtures outdoor.
        // Null data / null bounds / no containing segment / any
        // indoor containing segment = indoor. Never throws.
        internal static bool ClassifyOutdoor(
            D3Sidecar.SidecarData data, Vector3 pos,
            Vector3[] containingSegmentSizes)
        {
            if (data == null || !data.IsInsideTerrainBounds(pos))
                return false;
            if (containingSegmentSizes == null ||
                containingSegmentSizes.Length == 0)
                return false;
            foreach (Vector3 size in containingSegmentSizes)
            {
                if (!SkyLightGate.IsTerrainCubeSize(size))
                    return false;
            }
            return true;
        }

        // AABB sizes of every level segment containing pos, scanned
        // directly from LevelData (once per fixture at level start;
        // the segment count is in the low thousands). A direct scan,
        // not FindSegmentContainingWorldPosition: that lookup is
        // documented unreliable inside the big terrain cubes and
        // returns a single segment, while the classification needs
        // the full containing set (a fixture overlapped by both a
        // terrain cube and an indoor segment is indoor). Any
        // failure returns an empty array = indoor, never a crash.
        internal static Vector3[] ContainingSegmentSizes(Vector3 pos)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return new Vector3[0];
                System.Collections.Generic.List<Vector3> sizes =
                    new System.Collections.Generic.List<Vector3>();
                foreach (SegmentData seg in ld.Segments)
                {
                    if (seg == null)
                        continue;
                    Vector3 mn = seg.MinCornerPos;
                    Vector3 mx = seg.MaxCornerPos;
                    if (pos.x >= mn.x && pos.x <= mx.x &&
                        pos.y >= mn.y && pos.y <= mx.y &&
                        pos.z >= mn.z && pos.z <= mx.z)
                        sizes.Add(mx - mn);
                }
                return sizes.ToArray();
            }
            catch (System.Exception ex)
            {
                Debug.Log("[RotatingLights] containing-segment scan failed: " + ex.ToString());
                return new Vector3[0];
            }
        }

        void Start()
        {
            try
            {
                GameObject lightGO = new GameObject("rotating_light");
                lightGO.transform.SetParent(transform, false);
                lightGO.transform.localPosition = kLensLocalPos;
                lightGO.transform.localRotation = Quaternion.LookRotation(kLensNormal);
                Light light = lightGO.AddComponent<Light>();
                light.type = LightType.Spot;
                light.color = IsOutdoor ? kOutdoorColor : kLightColor;
                light.range = kLightRange;
                light.spotAngle = kLightSpotAngle;
                light.intensity = IsActiveNow() ? kLightIntensity : 0f;
                // FPS slice C light budget: idle
                // intensity-0 fixture light starts disabled.
                light.enabled = light.intensity > 0.001f;
                light.shadows = LightShadows.None;
                m_light = light;
                m_time = 0f;
                FindLensMaterial();
                // Apply the lens state now (Update re-applies it
                // every frame, so postfix order and save/load
                // restore cannot leave it stale).
                SetLens(WantLensRed());
            }
            catch (System.Exception ex)
            {
                Debug.Log("[RotatingLights] Start failed: " + ex.ToString());
                enabled = false;
            }
        }

        void Update()
        {
            try
            {
                // Lens first: it must go white again on the inactive
                // branch too (the early return below skips the rest).
                SetLens(WantLensRed());
                if (!IsActiveNow())
                {
                    if (m_light != null)
                    {
                        m_light.intensity = 0f;
                        m_light.enabled = false;
                    }
                    return;
                }
                m_time += Time.deltaTime;
                // Dec 26 2026: Dallas aObjPlayAnim drives the
                // fixture at the D3 rate (0-64 frames / 1 s)
                // via KeyframePlayer prop-transform; the hand
                // 120 deg/s sweep stands only until that
                // dispatch lands.
                if (!KeyframePlayer.IsDriven(transform))
                    transform.Rotate(Vector3.up * kDegreesPerSecond * Time.deltaTime);
                if (m_light != null)
                {
                    // Pulse: indoor fixtures breathe 0 -> full -> 0 over
                    // 2 s (OLF_PULSE); the outdoor unit is steady
                    // (OLF_DIRECTIONAL, fixed cone).
                    m_light.intensity = IsOutdoor
                        ? kLightIntensity
                        : kLightIntensity * LoginAlarmState.PulseTriangle(m_time);
                    // FPS slice C: pulse-zero / far fixture
                    // light disabled, not merely dark.
                    // Safe bound: 185m + range (LightBudget).
                    Vector3 playerPos;
                    bool near = !ParticleDistanceGate
                        .TryGetPlayerPos(out playerPos) ||
                        LightBudget.DecideLightGate(true,
                            Vector3.Distance(
                                transform.position, playerPos),
                            m_light.range);
                    m_light.enabled =
                        LightBudget.DecideOwnedLightEnabled(
                            m_light.intensity, near);
                }
                // Siren: indoor fixtures start their looping siren once
                // the alarm fires. State-driven (checked every frame),
                // so postfix order and the save/load restore both work.
                if (!IsOutdoor && LoginAlarmState.AlarmOn && !m_sirenStarted)
                {
                    m_sirenStarted = true;
                    LoginAlarmAudio.StartSirenOn(gameObject);
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[RotatingLights] Update failed: " + ex.ToString());
                enabled = false;
            }
        }

        // Dallas aObjSetLightingDist (Dec 26 2026): D3
        // light_distance in D3 units; 70 = the table.gam
        // generic value (14 m at 0.20 scale), 0 = dark.
        // ScriptState binds the fixture at the target pos.
        internal void SetLightingDist(float distD3)
        {
            float rangeM = distD3 * 0.2f;
            if (m_light != null)
            {
                m_light.range = rangeM > 0f
                    ? rangeM : 0.01f;
                if (distD3 <= 0f)
                {
                    m_light.intensity = 0f;
                    m_light.enabled = false;
                }
            }
            Debug.Log("[RotatingLights] lighting dist " +
                distD3 + " -> range " + rangeM + "m at " +
                transform.position + ".");
        }

        internal static bool ApplyLightingDist(Vector3 pos,
            float distD3)
        {
            RotatingLight best = null;
            float bestDist = 3.5f;
            foreach (RotatingLight rl in
                     UnityEngine.Object
                         .FindObjectsOfType<RotatingLight>())
            {
                if (rl == null)
                    continue;
                float d = Vector3.Distance(
                    rl.transform.position, pos);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = rl;
                }
            }
            if (best == null)
                return false;
            best.SetLightingDist(distD3);
            return true;
        }

        // Is this fixture's light on right now? Outdoor: always (it is
        // not in D3 Scripts 033/004). Indoor on the login level: only
        // after the alarm. Indoor elsewhere: always -- the gating is
        // L1-script-specific, the D3 generic light is not.
        private bool IsActiveNow()
        {
            if (IsOutdoor)
                return true;
            if (!LoginAlarmState.LoginLevel)
                return true;
            return LoginAlarmState.AlarmOn;
        }

        // Pure lens decision (unit-testable): the lens is red exactly
        // when this fixture's alarm light is on. Outdoor fixtures are
        // excluded -- their lens is untouched by this job. On a
        // non-login level the indoor fixtures are on from level start,
        // so their lens is red from level start.
        internal static bool LensShouldBeRed(bool isOutdoor, bool loginLevel, bool alarmOn)
        {
            if (isOutdoor)
                return false;
            if (!loginLevel)
                return true;
            return alarmOn;
        }

        private bool WantLensRed()
        {
            return LensShouldBeRed(IsOutdoor, LoginAlarmState.LoginLevel, LoginAlarmState.AlarmOn);
        }

        // Find the lens material: the one slot with a non-black
        // emission color (slot 3, mat_prop_fixedrotatinglight02_6 in
        // the live poc). renderer.materials clones the shared
        // materials per carrier, so switching this fixture's lens
        // never touches the other 14. Inner try/catch: a lens failure
        // must never kill the light or the spin (fail-open).
        private void FindLensMaterial()
        {
            try
            {
                MeshRenderer rend = GetComponent<MeshRenderer>();
                if (rend == null)
                {
                    Debug.Log("[RotatingLights] no MeshRenderer on fixture at " + transform.position + " (lens stays as-is)");
                    return;
                }
                Material[] mats = rend.materials;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null || !m.HasProperty("_EmissionColor"))
                        continue;
                    Color e = m.GetColor("_EmissionColor");
                    if (e.r <= 0f && e.g <= 0f && e.b <= 0f)
                        continue;
                    if (!m.IsKeywordEnabled("_EMISSION"))
                        m.EnableKeyword("_EMISSION");
                    m_lensMaterial = m;
                    m_lensOriginalEmission = e;
                    m_lensFound = true;
                    Debug.Log("[RotatingLights] lens material slot " + i + " (" + m.name + ") emission " + e + " on fixture at " + transform.position);
                    return;
                }
                Debug.Log("[RotatingLights] no emissive lens material on fixture at " + transform.position + " (lens stays as-is)");
            }
            catch (System.Exception ex)
            {
                Debug.Log("[RotatingLights] FindLensMaterial failed: " + ex.ToString());
                m_lensFound = false;
                m_lensMaterial = null;
            }
        }

        // Switch the lens emission, on state change only. No-op when
        // no lens material was found (the fixture keeps its stock
        // white lens) or when the state did not change.
        internal void SetLens(bool red)
        {
            if (!m_lensFound || m_lensMaterial == null || m_lensRed == red)
                return;
            m_lensRed = red;
            m_lensMaterial.SetColor("_EmissionColor", red ? kLensRed : m_lensOriginalEmission);
            Debug.Log("[RotatingLights] lens " + (red ? "RED" : "WHITE") + " on fixture at " + transform.position);
        }
    }
}
