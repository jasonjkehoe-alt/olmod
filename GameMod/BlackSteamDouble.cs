using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Black steam double (Nov 29, 2026; gate fixed Nov 30, 2026):
    // double the BLACK steam from the steam pipes, leave the white
    // steam alone. Jason's request: "double the black [steam] coming
    // from the steam pipes -- there's white but there's also black, in
    // two areas above doors. I want that just to be doubled, the amount
    // that it's spraying out. Remember, it's only the black."
    //
    // The two areas (investigation
    // black-steam-double-investigation-2026-11-29.md, measured from the
    // live poc bb4d6f23 + level1.d3l v127 + the spewer census):
    //   room 25 south door (the ribbed tube): FirstDoubleSpewerA/B
    //   room 36 north door (the second ribbed tube): 2ndDoubleSpewerA/B
    // 4 black spewers total. The white control is 6 spewers
    // (entity_mine_4: 2 in the start area, 4 in the fire room) and must
    // NOT change. The flame jets are 4 more mine prefabs
    // (entity_mine_3) and must NOT change either.
    //
    // Output is controlled by the poc prefab entity_mine_7's
    // ParticleSystem: EmissionModule.rateOverTime = 10.0/s and
    // InitialModule.maxNumParticles = 31 (UnityPy dump of the live poc;
    // the white prefab entity_mine_4 is identical in every
    // output-controlling field -- only startColor differs). The .sp only
    // selects which mine prefab (index 7 black / 4 white / 3 flame) and
    // where it goes; it has no field for the rate or the cap, and the
    // game never overrides the mine prefabs' rate at runtime (no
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
    // GATE (fixed Nov 30 -- the first build's gate never fired in
    // flight, Nov 30 ~07:30: the log shows only "no mine particle
    // systems on first scan" + "manager not started", no "doubled"
    // line, so the black steam Jason saw was the UNCHANGED steam).
    // The runtime GameObject name is "entity_prop_n0000_mine" for
    // EVERY spewer (129 occurrences in the live .sp 5884ce64); the .sp
    // selects the prefab by properties.index (7 black / 4 white /
    // 3 flame) and "mine_7" / "mine_4" occur once each in the .sp (the
    // prefab table), NEVER in a runtime GameObject name. So the old
    // gate (name Contains "mine_7" / "mine_4") matched nothing and the
    // manager gave up after its retry. The new gate matches the name
    // the runtime actually uses (Contains "mine") and lets the
    // startColor separate the three mine prefabs (poc-measured, live
    // poc bb4d6f23 -- UnityPy dump, black-steam-gate-fix-2026-11-30.md):
    //   black mine_7: startColor (0.04-0.08, all channels dark) -> DOUBLE.
    //   white mine_4: startColor (0.75-0.96, all channels bright) -> counted
    //     as skipped, never modified. White uses MIN RGB >= 0.75, NOT
    //     max: the flame's max RGB is 1.0, so a max-based bright test
    //     would count flames as white.
    //   flame mine_3: startColor orange (R 1.0, G 0.35-0.85, B 0.05-0.15)
    //     -> counted separately as flame/other, never modified.
    // A mine-named system matching none of the three colour signatures
    // is logged as a MISMATCH and left alone, never doubled. Only
    // rateOverTime and maxParticles are touched -- never startColor,
    // startLifetime, startSpeed, startSize, or the shape.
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

        // Colour gates on main.startColor.color. The startColor is a
        // random-between-two-colours range, but both ends sit on the
        // same side of every threshold below, so the classification is
        // the same whichever end (or draw) .color returns: black max
        // 0.08, white MIN 0.75, flame B max 0.15 with R always 1.0.
        private const float kDarkMaxChannel = 0.2f;
        private const float kBrightMinChannel = 0.75f;
        // Flame signature (poc-measured entity_mine_3): R is 1.0, B is
        // 0.05-0.15. A mine-named system that is neither dark nor
        // bright but matches this is a flame jet, not an anomaly.
        private const float kFlameMinRed = 0.9f;
        private const float kFlameMaxBlue = 0.2f;

        public static void Start()
        {
            // Destroy a stale manager from an earlier StartLevel in this
            // scene (e.g. StartLevel called twice without a scene reload).
            if (s_manager != null)
                GameObject.Destroy(s_manager);
            s_manager = null;

            // If any mine system is in the scene, the scan applies the
            // fix (or counts the white control / flames) and logs the result.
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
        // steam (mine name + dark colour), counts the white control
        // (mine name + bright colour) and the flame jets (mine name +
        // orange colour). Logs the result lines. Returns true iff at
        // least one mine-named particle system was found (black, white,
        // flame, or mismatched); false means the scene has no mine
        // systems at all and the caller should retry / give up.
        internal static bool ScanAndApply()
        {
            int doubled = 0;
            int skippedWhite = 0;
            int skippedFlame = 0;
            int mismatched = 0;
            bool foundAnyMine = false;

            ParticleSystem[] all = Object.FindObjectsOfType<ParticleSystem>();
            foreach (ParticleSystem ps in all)
            {
                if (ps == null || ps.gameObject == null)
                    continue;
                string n = ps.gameObject.name;
                // The runtime name is "entity_prop_n0000_mine" for
                // every spewer (black, white, and flame alike) -- match
                // on "mine" and let the colour separate them. Do NOT
                // match on "mine_7" / "mine_4": those strings never
                // appear in a runtime GameObject name (see the header).
                if (!n.Contains("mine"))
                    continue; // Not a steam-pipe / flame mine system.
                foundAnyMine = true;

                ParticleSystem.MainModule main = ps.main;
                Color c = main.startColor.color;
                float maxChannel = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                float minChannel = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
                bool isDark = maxChannel <= kDarkMaxChannel;
                // MIN channel, not max: the flame's max RGB is 1.0, so
                // a max-based bright test would count flames as white.
                bool isBright = minChannel >= kBrightMinChannel;
                bool isFlameLike = c.r >= kFlameMinRed && c.b <= kFlameMaxBlue;

                if (isDark)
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
                else if (isBright)
                {
                    // White control (entity_mine_4): counted, never
                    // modified.
                    skippedWhite++;
                }
                else if (isFlameLike)
                {
                    // Flame jet (entity_mine_3): counted separately,
                    // never modified.
                    skippedFlame++;
                }
                else
                {
                    // Mine-named but matches no known mine colour:
                    // log it and leave it alone, never double it.
                    mismatched++;
                    Debug.Log("[BlackSteam] MISMATCH (not doubled): '" + n +
                        "' isDark=" + isDark + " isBright=" + isBright +
                        " isFlameLike=" + isFlameLike +
                        " startColor=(" + c.r.ToString("F2") + ", " + c.g.ToString("F2") +
                        ", " + c.b.ToString("F2") + ")");
                }
            }

            if (!foundAnyMine)
                return false;

            Debug.Log("[BlackSteam] doubled: " + doubled +
                " black mine particle system(s): rate 10 -> 20, maxParticles 31 -> 62.");
            Debug.Log("[BlackSteam] skipped (white, unchanged): " + skippedWhite +
                " white mine particle system(s).");
            Debug.Log("[BlackSteam] skipped (flame/other, unchanged): " + skippedFlame +
                " flame/other mine particle system(s).");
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
