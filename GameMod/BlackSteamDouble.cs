using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Black steam double (Nov 29, 2026): double the BLACK steam from the
    // steam pipes, leave the white steam alone. Jason's request:
    // "double the black [steam] coming from the steam pipes -- there's
    // white but there's also black, in two areas above doors. I want
    // that just to be doubled, the amount that it's spraying out.
    // Remember, it's only the black."
    //
    // The two areas (investigation
    // black-steam-double-investigation-2026-11-29.md, measured from the
    // live poc bb4d6f23 + level1.d3l v127 + the spewer census):
    //   room 25 south door (the ribbed tube): FirstDoubleSpewerA/B
    //   room 36 north door (the second ribbed tube): 2ndDoubleSpewerA/B
    // 4 black spewers total. The white control is 6 spewers
    // (entity_mine_4: 2 in the start area, 4 in the fire room) and must
    // NOT change.
    //
    // Output is controlled by the poc prefab entity_mine_7's
    // ParticleSystem: EmissionModule.rateOverTime = 10.0/s and
    // InitialModule.maxNumParticles = 31 (UnityPy dump of the live poc;
    // the white prefab entity_mine_4 is identical in every
    // output-controlling field -- only startColor differs). The .sp only
    // selects which mine prefab (index 7 black / 4 white) and where it
    // goes; it has no field for the rate or the cap, and the game never
    // overrides the mine prefabs' rate at runtime (no
    // TriggerAmbientParticles on them), so this is a DLL change, not a
    // .sp or converter change. The poc re-export is the heavier
    // alternative and was NOT chosen -- do not do both.
    //
    // THE CAP TRAP (the single most important fact): the system is
    // already saturated at 31 alive particles (rate 10/s x mean
    // lifetime 3.5 s = ~35, capped at 31), so doubling the rate alone
    // would show NO visible change. BOTH fields must change together:
    // rate 10 -> 20 AND cap 31 -> 62 (equilibrium ~70, capped at 62
    // alive -- 2x the current 31).
    //
    // Gate (primary): the runtime GameObject name contains "mine_7"
    // (the .sp instantiates the entity_mine_7 prefab; Unity names the
    // instance "entity_mine_7" or "entity_mine_7(Clone)" -- Contains,
    // not an exact match). Confirmatory gate: main.startColor.color is
    // dark (max RGB <= 0.2 -- black smoke max is (0.08, 0.08, 0.08);
    // white steam min is (0.75, 0.78, 0.82)). A system that passes one
    // gate but not the other is logged as a MISMATCH and left alone,
    // never doubled. The white control (name contains "mine_4" and a
    // bright startColor) is counted and logged as skipped, never
    // modified. Only rateOverTime and maxParticles are touched -- never
    // startColor, startLifetime, startSpeed, startSize, or the shape.
    //
    // Fail-open: any exception logs and leaves the particle systems as
    // they are (today's behavior). On a level without the mine systems
    // (any level but D3 L1) the manager does not start. A one-shot scan
    // at StartLevel is fragile (the scene may still be settling), so
    // when the first scan finds no mine system at all it retries for a
    // few seconds, exactly like Room79PokeFixManager.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public class GameplayManager_StartLevel_BlackSteamDouble
    {
        static void Postfix()
        {
            try { BlackSteamDoubleManager.Start(); }
            catch (System.Exception ex)
            {
                Debug.Log("[BlackSteam] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    public static class BlackSteamDoubleManager
    {
        private const string kManagerObjectName = "BlackSteamDoubleManager";
        private static GameObject s_manager;

        // Poc-measured old values (live poc bb4d6f23, entity_mine_7).
        // The new values are exactly 2x: rate 10 -> 20, cap 31 -> 62.
        private const float kNewRate = 20f;
        private const int kNewMaxParticles = 62;

        // Confirmatory colour gates on main.startColor.color (the
        // startColor is a random-between-two-colours range, but both ends
        // sit on the same side of these thresholds: black max 0.08,
        // white min 0.82 on the max channel).
        private const float kDarkMaxChannel = 0.2f;
        private const float kBrightMinChannel = 0.75f;

        public static void Start()
        {
            // Destroy a stale manager from an earlier StartLevel in this
            // scene (e.g. StartLevel called twice without a scene reload).
            if (s_manager != null)
                GameObject.Destroy(s_manager);
            s_manager = null;

            // If any mine system is in the scene, the scan applies the
            // fix (or counts the white control) and logs the result.
            if (ScanAndApply())
                return;

            // No mine systems on the first scan: do NOT conclude
            // "not D3 L1" yet. Retry for a few seconds and only give up
            // after the retry window expires.
            GameObject go = new GameObject(kManagerObjectName);
            BlackSteamDoubleRetryBehaviour retry = go.AddComponent<BlackSteamDoubleRetryBehaviour>();
            retry.Init();
            s_manager = go;
            Debug.Log("[BlackSteam] no mine particle systems on first scan; retrying for a few seconds.");
        }

        // Called by the retry behaviour when the retry window expires
        // with no mine systems found: clear the manager slot (the retry
        // GameObject destroys itself).
        public static void Abandon()
        {
            s_manager = null;
        }

        // Scans every ParticleSystem in the scene, doubles the black
        // steam (mine_7 + dark) and counts the white control (mine_4 +
        // bright). Logs the result lines. Returns true iff at least one
        // mine-named particle system was found (black, white, or
        // mismatched); false means the scene has no mine systems at all
        // and the caller should retry / give up.
        internal static bool ScanAndApply()
        {
            int doubled = 0;
            int skippedWhite = 0;
            int mismatched = 0;
            bool foundAnyMine = false;

            ParticleSystem[] all = Object.FindObjectsOfType<ParticleSystem>();
            foreach (ParticleSystem ps in all)
            {
                if (ps == null || ps.gameObject == null)
                    continue;
                string n = ps.gameObject.name;
                bool nameBlack = n.Contains("mine_7");
                bool nameWhite = n.Contains("mine_4");
                if (!nameBlack && !nameWhite)
                    continue; // Not a steam-pipe mine system (flames, fog, ...).
                foundAnyMine = true;

                ParticleSystem.MainModule main = ps.main;
                Color c = main.startColor.color;
                float maxChannel = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                bool isDark = maxChannel <= kDarkMaxChannel;
                bool isBright = maxChannel >= kBrightMinChannel;

                if (nameBlack && isDark)
                {
                    // DOUBLE ONLY HERE: rate 10 -> 20 AND cap 31 -> 62.
                    // The cap must change with the rate (the cap trap:
                    // rate alone shows nothing -- the system is already
                    // saturated at 31 alive particles).
                    var emission = ps.emission;
                    emission.rateOverTime = kNewRate;
                    var mainModule = ps.main;
                    mainModule.maxParticles = kNewMaxParticles;
                    doubled++;
                }
                else if (nameWhite && isBright)
                {
                    // White control (entity_mine_4): counted, never
                    // modified.
                    skippedWhite++;
                }
                else
                {
                    // Passes one gate but not the other: log it and
                    // leave it alone, never double it.
                    mismatched++;
                    Debug.Log("[BlackSteam] MISMATCH (not doubled): '" + n +
                        "' nameBlack=" + nameBlack + " nameWhite=" + nameWhite +
                        " startColor=(" + c.r.ToString("F2") + ", " + c.g.ToString("F2") +
                        ", " + c.b.ToString("F2") + ")");
                }
            }

            if (!foundAnyMine)
                return false;

            Debug.Log("[BlackSteam] doubled: " + doubled +
                " mine_7 particle system(s): rate 10 -> 20, maxParticles 31 -> 62.");
            Debug.Log("[BlackSteam] skipped (white, unchanged): " + skippedWhite +
                " mine_4 particle system(s).");
            if (mismatched > 0)
                Debug.Log("[BlackSteam] mismatched (not doubled): " + mismatched + " system(s).");
            return true;
        }
    }

    // Retries the mine scan for a few seconds after StartLevel when the
    // first scan finds nothing. The scene may still be settling at
    // StartLevel; concluding "not D3 L1" on a single attempt is fragile
    // by construction. Uses wall-clock time (realtimeSinceStartup) so a
    // paused timeScale cannot stall the retry. Fail-open: the particle
    // systems stay as they are until the manager starts.
    public class BlackSteamDoubleRetryBehaviour : MonoBehaviour
    {
        private const float kRetryWindowSeconds = 5.0f;
        private const float kRetryIntervalSeconds = 0.5f;
        private float m_deadline;
        private float m_nextScan;

        public void Init()
        {
            m_deadline = Time.realtimeSinceStartup + kRetryWindowSeconds;
            m_nextScan = Time.realtimeSinceStartup + kRetryIntervalSeconds;
        }

        void Update()
        {
            if (Time.realtimeSinceStartup < m_nextScan)
                return;
            m_nextScan = Time.realtimeSinceStartup + kRetryIntervalSeconds;
            if (BlackSteamDoubleManager.ScanAndApply())
            {
                Debug.Log("[BlackSteam] mine particle systems found on retry.");
                Destroy(this);
                return;
            }
            if (Time.realtimeSinceStartup >= m_deadline)
            {
                Debug.Log("[BlackSteam] no mine particle systems in the scene (not D3 L1); manager not started.");
                BlackSteamDoubleManager.Abandon();
                Destroy(gameObject);
            }
        }
    }
}
