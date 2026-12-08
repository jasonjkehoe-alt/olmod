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
    // the mesh mesh_prop_<modelKey>). No converter change, no .sp change,
    // no hardcoded positions -- any level with these fixtures gets
    // rotating lights (universal, like the Swatter rule). The patch runs
    // at level start (same GameplayManager.StartLevel postfix pattern as
    // TextureMotionManager) and attaches a RotatingLight MonoBehaviour to
    // each carrier.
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
    //     the .sp cannot tell them apart; the DLL does, by position --
    //     the outdoor unit sits at x=580.5 while the 14 indoor rotators
    //     are all x>=707.7 (D3 positions, stable across reconverts).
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
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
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
                    // NB: IsOutdoor is set in Start() (next frame), so
                    // classify from the carrier position here, not from
                    // the component.
                    if (RotatingLight.IsOutdoorAt(carrier.transform.position))
                        outdoor++;
                }
            }
            Debug.Log("[RotatingLights] attached to " + attached + " fixture(s), skipped " + skipped + " already-rotating, outdoor " + outdoor + ".");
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
        // The outdoor fixture is the only one west of this x (it sits at
        // x=580.5; the 14 indoor rotators are all x>=707.7).
        internal const float kOutdoorMaxX = 650.0f;

        internal bool IsOutdoor { get; private set; }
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

        internal static bool IsOutdoorAt(Vector3 pos)
        {
            return pos.x < kOutdoorMaxX;
        }

        void Start()
        {
            try
            {
                IsOutdoor = IsOutdoorAt(transform.position);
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
                        m_light.intensity = 0f;
                    return;
                }
                m_time += Time.deltaTime;
                transform.Rotate(Vector3.up * kDegreesPerSecond * Time.deltaTime);
                if (m_light != null)
                {
                    // Pulse: indoor fixtures breathe 0 -> full -> 0 over
                    // 2 s (OLF_PULSE); the outdoor unit is steady
                    // (OLF_DIRECTIONAL, fixed cone).
                    m_light.intensity = IsOutdoor
                        ? kLightIntensity
                        : kLightIntensity * LoginAlarmState.PulseTriangle(m_time);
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
