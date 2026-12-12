using HarmonyLib;
using Overload;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Black steam double (Nov 29, 2026; gate fixed Nov 30, 2026) +
    // white steam halve (Dec 1, 2026): double the BLACK steam from the
    // steam pipes, HALVE the white steam. Jason's Nov 29 request:
    // "double the black [steam] coming from the steam pipes -- there's
    // white but there's also black, in two areas above doors. I want
    // that just to be doubled, the amount that it's spraying out.
    // Remember, it's only the black." His Dec 1 request: "1/2 the
    // white steam again. there is to much."
    //
    // WHY THE WHITE IS BACK TO FULL STRENGTH (the history that made
    // this a DLL job, not another poc edit): the white steam was halved
    // repeatedly as direct poc-bundle edits -- Nov 11 (rate 20 -> 10),
    // Nov 19 (halved again), Nov 22 (rate 5.0 with 15 particles, then
    // halved again to rate 2.5 with 7 particles). Those were one-off
    // poc edits, NOT a converter rule and NOT a DLL gate, so every poc
    // rebuild since has reverted them. The Nov 30 poc dump (live poc
    // bb4d6f23, UnityPy) proves it: entity_mine_4 white was back at
    // rate 10.0 cap 31. Re-dumped Dec 1 against the live poc 71dcc478:
    // STILL rate 10.0 cap 31. That is why Jason sees too much white
    // steam again. This job puts the halving in THIS gate (like the
    // black doubling) so it survives poc rebuilds. Do NOT edit the poc.
    //
    // The two areas (investigation
    // black-steam-double-investigation-2026-11-29.md, measured from the
    // live poc bb4d6f23 + level1.d3l v127 + the spewer census):
    //   room 25 south door (the ribbed tube): FirstDoubleSpewerA/B
    //   room 36 north door (the second ribbed tube): 2ndDoubleSpewerA/B
    // 4 black spewers total. The white steam is 2 spewers
    // (entity_mine_4: both in the start area, room 27, beside the pink
    // fog) and is HALVED by this gate (Dec 1): rate 10 -> 5 AND cap
    // 31 -> 15, then halved AGAIN Dec 10 (Jason): rate 5 -> 2.5 AND
    // cap 15 -> 7 (the Nov 22 precedent of halving 15 to 7).
    // CORRECTION Dec 10: an earlier version of this comment said 6 white
    // spewers (2 start + 4 fire room). That was wrong: the .overload
    // census (index 4 count 2) and the Flight 21/22 runtime logs
    // ("halved (white): 2") prove only 2 mine_4 systems exist, both
    // room 27. The fire-room spewers are the mine_3 flame jets below.
    // The flame jets are 4 more mine prefabs (entity_mine_3) and must
    // NOT change either.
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
    // alive -- 2x the current 31). The same trap applies in reverse to
    // the white halving: rate 10 -> 5 alone would leave ~17 alive
    // (5 x 3.5), so the cap must halve with it -- cap 31 -> 15 makes
    // the halving exact (~15 alive, half the current 31).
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
    //   white mine_4: startColor (0.75-0.96, all channels bright) -> HALVED
    //     (Dec 1; halved again Dec 10): rate 10 -> 2.5 AND cap 31 -> 7.
    //     White uses MIN RGB
    //     >= 0.75, NOT max: the flame's max RGB is 1.0, so a max-based
    //     bright test would count flames as white.
    //   flame mine_3: startColor orange (R 1.0, G 0.35-0.85, B 0.05-0.15)
    //     -> counted separately as flame/other, never modified.
    // A mine-named system matching none of the three colour signatures
    // is logged as a MISMATCH and left alone, never doubled or halved. Only
    // rateOverTime and maxParticles are touched -- never startColor,
    // startLifetime, startSpeed, startSize, or the shape.
    //
    // Fail-open: any exception logs and leaves the particle systems as
    // they are (today's behavior). On a level without the mine systems
    // (any level but D3 L1) the manager does not start. A one-shot scan
    // at StartLevel is fragile (the scene may still be settling), so
    // when the first scan finds no mine system at all it retries for a
    // few seconds, exactly like Room79PokeFixManager.
    //
    // RE-SCAN (Dec 1, 2026 -- Jason Dec 1 ~17:15: "Is only the white
    // steam at the beginning"): the gate was one-shot at StartLevel --
    // if the first scan found ANY mine system it returned and never
    // looked again. The start-area whites (2, room 27) exist at load
    // and were halved; systems in chunks unloaded at spawn were never
    // scanned. (Dec 1 believed the missing ones were 4 fire-room
    // whites; Dec 10 proved there are none -- only 2 mine_4 exist --
    // but the re-scan still stands: any mine system in a late-loading
    // chunk is caught as it appears.) The manager now re-scans every 5 s
    // for the whole level, and every system it has already processed
    // is remembered by instance ID so it is never doubled/halved (or
    // re-counted) a second time. Instance IDs, not names: every spewer
    // shares the runtime name "entity_prop_n0000_mine", so a name
    // cannot tell them apart. The re-scan is silent when it finds
    // nothing new, and logs one re-scan line (with cumulative totals)
    // when it catches late systems.
    // LEVEL GATE (Dec 11 2026, universal B9): the tuning above is
    // Jason's L1 measurement (black pipes above the room 25/36
    // doors, white beside the room 27 pink fog). It was applied
    // by colour on EVERY level, so L2's 3 white spewers would be
    // quartered on first flight, unproven and unasked. Now the
    // tuning applies ONLY on the measured level
    // (d3_sp_level01, GameplayManager.Level.FileName -- the same
    // level identity D3Sidecar/GuidebotBnodes use); every other
    // level keeps poc defaults (1.0x) with a loud log line, and
    // flame/mismatch counting is unchanged everywhere. A sidecar
    // density table is the eventual home for per-level factors;
    // until then the measured-level list in code is the honest
    // interim -- adding a level means measuring it in flight
    // first, then adding its name here. If the level name cannot
    // be read yet, systems are left unclaimed and the re-scan
    // retries (never tune a level we cannot name).
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelBlackSteam)]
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

        // Processed-system registry (re-scan, Dec 1): every mine-named
        // ParticleSystem this gate has ever seen this level, by instance
        // ID -- never by name (all spewers share one runtime name).
        // A re-scan skips every ID in this set, so a system is doubled /
        // halved / counted exactly once no matter how many scans see it.
        // A chunk that unloads and reloads creates NEW instances with
        // new IDs, so its systems are (correctly) processed again --
        // they are back at their poc defaults.
        private static readonly HashSet<int> s_processedIds = new HashSet<int>();
        // Cumulative totals across all scans this level (the log's
        // "doubled: 4 / halved (white): 2 / skipped (flame): 4" is the
        // whole level, not one scan -- late-chunk systems arrive late).
        private static int s_totalDoubled;
        private static int s_totalHalvedWhite;
        private static int s_totalSkippedFlame;
        private static int s_totalMismatched;
        private static int s_totalUnmeasured;
        // B9 level gate state, reset every StartLevel.
        private static string s_levelName;
        private static bool s_unknownNameLogged;

        // The one level where the density tuning was measured
        // in flight (Jason, Nov 29 / Dec 1 / Dec 10). See header.
        private const string kMeasuredSteamLevel = "d3_sp_level01";

        // Pure gate (harness-tested mirror): tuning applies
        // only on a measured level; unknown/empty/other names
        // are unmeasured and keep poc defaults (1.0x).
        internal static bool TuningAppliesToLevel(string levelName)
        {
            return levelName != null
                && levelName.ToLowerInvariant() == kMeasuredSteamLevel;
        }

        private static string ResolveLevelName()
        {
            try { return GameplayManager.Level.FileName; }
            catch (System.Exception) { return null; }
        }

        // Poc-measured old values (live poc bb4d6f23, entity_mine_7;
        // re-verified Dec 1 on the live poc 71dcc478: entity_mine_4
        // white is ALSO rate 10.0 cap 31 -- identical in every
        // output-controlling field, only startColor differs).
        // The black new values are exactly 2x: rate 10 -> 20, cap 31 -> 62.
        private const float kNewRate = 20f;
        private const int kNewMaxParticles = 62;
        // The white new values: halved Dec 1 (Jason), rate 10 -> 5, cap
        // 31 -> 15 (cap rounded DOWN, 31 / 2 = 15.5 -> 15); halved AGAIN
        // Dec 10 (Jason -- the start-area white beside the pink fog):
        // rate 5 -> 2.5, cap 15 -> 7 (the Nov 22 precedent of halving
        // 15 particles to 7). The gate ASSIGNS these constants; it never
        // halves the current value, so re-scans cannot decay them.
        private const float kWhiteNewRate = 2.5f;
        private const int kWhiteNewMaxParticles = 7;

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
            // A new level means new particle-system instances: forget
            // every processed ID and every total from the last level.
            s_processedIds.Clear();
            s_totalDoubled = 0;
            s_totalHalvedWhite = 0;
            s_totalSkippedFlame = 0;
            s_totalMismatched = 0;
            s_totalUnmeasured = 0;
            s_levelName = ResolveLevelName();
            s_unknownNameLogged = false;

            // If any mine system is in the scene, the scan applies the
            // fix (doubles black, halves white, counts flames) and logs
            // the result -- then the re-scan behaviour keeps watching
            // for mine systems that load later (other chunks).
            if (ScanAndApply(false))
            {
                StartRescan();
                return;
            }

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

        // Starts the periodic re-scan after mine systems have been
        // found (first scan or retry): late-loading chunks are caught
        // as the player reaches them. The re-scan GameObject takes the
        // manager slot, so the next StartLevel destroys it with the
        // old manager.
        public static void StartRescan()
        {
            GameObject go = new GameObject(kManagerObjectName);
            BlackSteamDoubleRescanBehaviour rescan = go.AddComponent<BlackSteamDoubleRescanBehaviour>();
            rescan.Init();
            s_manager = go;
            Debug.Log("[BlackSteam] re-scan started: mine systems in late-loading chunks will be caught as they appear.");
        }

        // Dedup primitive (pure -- harness-tested): claim an instance
        // ID for processing. Returns false when this exact system was
        // already claimed, so a re-scan never touches it (or counts it)
        // a second time. The set is keyed by instance ID, never by
        // name: all spewers share one runtime name.
        internal static bool ClaimSystemId(HashSet<int> processedIds, int instanceId)
        {
            if (processedIds.Contains(instanceId))
                return false;
            processedIds.Add(instanceId);
            return true;
        }

        // Value-level idempotency (pure -- harness-tested): a dark /
        // bright system already sitting at its target values was
        // already processed (e.g. the processed set was rebuilt) --
        // applying again would be a no-op in value but would inflate
        // the log counts, so it counts as already done. A half-state
        // (rate changed, cap not, or vice versa) is NOT done: it still
        // gets the full fix. Flame / mismatch systems are never
        // "already done" (the gate never modifies them).
        internal static bool IsAlreadyAtTarget(bool isDark, bool isBright, float curRate, int curCap)
        {
            if (isDark && curRate == kNewRate && curCap == kNewMaxParticles)
                return true;
            if (isBright && curRate == kWhiteNewRate && curCap == kWhiteNewMaxParticles)
                return true;
            return false;
        }

        // Scans every ParticleSystem in the scene, doubles the black
        // steam (mine name + dark colour), HALVES the white steam (mine
        // name + bright colour) and counts the flame jets (mine name +
        // orange colour). Logs the result lines. Returns true iff at
        // least one mine-named particle system was found (black, white,
        // flame, or mismatched); false means the scene has no mine
        // systems at all and the caller should retry / give up.
        // isRescan: true when called by the periodic re-scan (logs one
        // re-scan line with cumulative totals when it catches new
        // systems, and nothing at all when it finds nothing new);
        // false for the first scan / retry (logs the three summary
        // lines). Systems already processed (by instance ID, or already
        // at their target values) are skipped, never modified and never
        // re-counted -- a re-scan can only ADD to the totals.
        internal static bool ScanAndApply(bool isRescan)
        {
            int doubled = 0;
            int halvedWhite = 0;
            int skippedFlame = 0;
            int mismatched = 0;
            int unmeasured = 0;
            bool foundAnyMine = false;
            // B9: re-resolve the level name until it reads; a
            // level we cannot name is never tuned (systems stay
            // unclaimed below so a later re-scan can apply).
            if (string.IsNullOrEmpty(s_levelName))
                s_levelName = ResolveLevelName();
            bool nameKnown = !string.IsNullOrEmpty(s_levelName);
            bool tuningApplies = TuningAppliesToLevel(s_levelName);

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

                if (!nameKnown)
                {
                    // Do not claim: once the name reads, the
                    // re-scan processes this system for real.
                    if (!s_unknownNameLogged)
                    {
                        s_unknownNameLogged = true;
                        Debug.Log("[BlackSteam] level name not readable yet; steam tuning deferred to re-scan (never tune an unnamed level).");
                    }
                    continue;
                }

                // First idempotency layer: this exact instance was
                // already seen (first scan or an earlier re-scan) --
                // skip it entirely, do not count it again.
                if (!ClaimSystemId(s_processedIds, ps.GetInstanceID()))
                {
                    continue;
                }

                ParticleSystem.MainModule main = ps.main;
                Color c = main.startColor.color;
                float maxChannel = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                float minChannel = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
                bool isDark = maxChannel <= kDarkMaxChannel;
                // MIN channel, not max: the flame's max RGB is 1.0, so
                // a max-based bright test would count flames as white.
                bool isBright = minChannel >= kBrightMinChannel;
                bool isFlameLike = c.r >= kFlameMinRed && c.b <= kFlameMaxBlue;

                // Second idempotency layer: a dark / bright system
                // already sitting at its target values was processed
                // before the registry was (re)built. Leave it alone
                // and do not count it again. (The poc systems use
                // constant rates, so .constant is the rate; the gate
                // only ever writes constant rates, so a system WE
                // processed always reads back its target here.)
                if ((isDark || isBright) && IsAlreadyAtTarget(isDark, isBright,
                        ps.emission.rateOverTime.constant, (int)ps.main.maxParticles))
                {
                    continue;
                }

                if (!tuningApplies && (isDark || isBright))
                {
                    // B9: unmeasured level -- poc defaults stay
                    // (1.0x). Counted and logged loud below;
                    // never silently quartered/doubled.
                    unmeasured++;
                    s_totalUnmeasured++;
                }
                else if (isDark)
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
                    s_totalDoubled++;
                }
                else if (isBright)
                {
                    // HALVE HERE (Dec 1, Jason; halved AGAIN Dec 10):
                    // rate 10 -> 2.5 AND cap 31 -> 7. Same cap-trap
                    // rule as the doubling: the cap must change with
                    // the rate or the halving is not exact (rate 2.5
                    // alone leaves ~9 alive; capped at 7 it is half
                    // the Dec-1 15).
                    var emission = ps.emission;
                    emission.rateOverTime = kWhiteNewRate;
                    var mainModule = ps.main;
                    mainModule.maxParticles = kWhiteNewMaxParticles;
                    halvedWhite++;
                    s_totalHalvedWhite++;
                }
                else if (isFlameLike)
                {
                    // Flame jet (entity_mine_3): counted separately,
                    // never modified.
                    skippedFlame++;
                    s_totalSkippedFlame++;
                }
                else
                {
                    // Mine-named but matches no known mine colour:
                    // log it and leave it alone, never double or halve it.
                    mismatched++;
                    s_totalMismatched++;
                    Debug.Log("[BlackSteam] MISMATCH (not doubled): '" + n +
                        "' isDark=" + isDark + " isBright=" + isBright +
                        " isFlameLike=" + isFlameLike +
                        " startColor=(" + c.r.ToString("F2") + ", " + c.g.ToString("F2") +
                        ", " + c.b.ToString("F2") + ")");
                }
            }

            if (!foundAnyMine)
                return false;

            // Nothing new this scan (a re-scan that only re-saw
            // already-processed systems): stay silent, do not re-log
            // the totals.
            if (doubled == 0 && halvedWhite == 0 && skippedFlame == 0 && mismatched == 0 && unmeasured == 0)
                return true;

            if (isRescan)
            {
                // One line, with the cumulative totals -- this is the
                // line the flight check greps for ("halved (white): 2"
                // -- the only two whites, both room 27).
                Debug.Log("[BlackSteam] re-scan: " + doubled + " black doubled, " +
                    halvedWhite + " white halved, " + skippedFlame +
                    " flame skipped (late chunk load); totals doubled: " + s_totalDoubled +
                    ", halved (white): " + s_totalHalvedWhite + ", skipped (flame): " +
                    s_totalSkippedFlame + ", mismatched: " + s_totalMismatched +
                    ", unmeasured (1.0x): " + s_totalUnmeasured + ".");
                return true;
            }

            Debug.Log("[BlackSteam] doubled: " + s_totalDoubled +
                " black mine particle system(s): rate 10 -> 20, maxParticles 31 -> 62.");
            Debug.Log("[BlackSteam] halved (white): " + s_totalHalvedWhite +
                " white mine particle system(s): rate 10 -> 2.5, maxParticles 31 -> 7.");
            Debug.Log("[BlackSteam] skipped (flame/other, unchanged): " + s_totalSkippedFlame +
                " flame/other mine particle system(s).");
            if (s_totalMismatched > 0)
                Debug.Log("[BlackSteam] mismatched (not doubled): " + s_totalMismatched + " system(s).");
            if (s_totalUnmeasured > 0)
                Debug.Log("[BlackSteam] level '" + s_levelName + "' has no measured steam tuning; " +
                    s_totalUnmeasured + " black/white mine system(s) left at poc defaults (1.0x, rate 10, cap 31).");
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
            if (BlackSteamDoubleManager.ScanAndApply(false))
            {
                Debug.Log("[BlackSteam] mine particle systems found on retry.");
                BlackSteamDoubleManager.StartRescan();
                Destroy(gameObject);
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

    // Re-scans the mine gate every few seconds for the whole level
    // (Dec 1, 2026 -- the fire-room white steam stayed full strength):
    // chunks load as the player moves, so mine systems appear long
    // after StartLevel. Each re-scan only touches systems it has never
    // seen (the manager's processed-ID set); a re-scan that finds
    // nothing new logs nothing. Uses wall-clock time (realtimeSinceStartup)
    // so a paused timeScale cannot stall it. Fail-open: if it never
    // runs, the first-scan systems are still fixed; only late chunks
    // stay full strength (today's behaviour). The behaviour lives on
    // the manager GameObject, so the next StartLevel destroys it with
    // the old manager.
    public class BlackSteamDoubleRescanBehaviour : MonoBehaviour
    {
        private const float kRescanIntervalSeconds = 5.0f;
        private float m_nextScan;

        public void Init()
        {
            m_nextScan = Time.realtimeSinceStartup + kRescanIntervalSeconds;
        }

        void Update()
        {
            if (Time.realtimeSinceStartup < m_nextScan)
                return;
            m_nextScan = Time.realtimeSinceStartup + kRescanIntervalSeconds;
            BlackSteamDoubleManager.ScanAndApply(true);
        }
    }
}
