using HarmonyLib;
using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    // D3 Campaign level-transition carry (Dec 20 2026, Jason go:
    // L1 -> L2 -> L3 mission pack, loadout carries, shield full).
    //
    // What stock already does (decompile-verified, Assembly-CSharp
    // 1.1.1886.0): GameplayManager.AdvanceLevel serializes the
    // player, SetPendingLevelLoad -> Player.InitializeForNewLevel
    // then applies, per level loadout entry, MAX semantics --
    // weapon/missile unlock = max(current, loadout), missile ammo
    // = max(current, loadout), ship ammo = max(current, level
    // ammo), shield = max(shield, 100), energy = max(energy,
    // 100). So stock carriers, stock ammo pools, shield refill
    // and energy refill already carry/refill across a mission
    // level transition. CreateNewGame (menu start / restart /
    // load) is the only path that resets to the level loadout
    // (InitializeForNewGame).
    //
    // What stock cannot carry is the D3 identity layer, which
    // lives in our statics and is re-derived from the world at
    // every StartLevel: D3 primary ammo pools (Vauss/Napalm),
    // D3 secondary identity ownership + ammo (shared carriers
    // are ambiguous from the stock save), Gunboy count, and the
    // afterburner collected flag (re-derived from the new
    // level's placed pickup, so collecting it in L1 was lost at
    // L2's placed copy). Quad already carries (Dec 18
    // QuadCarryDecision); this file snapshots the rest at
    // AdvanceLevel and restores it once, after the consumers'
    // StartLevel derivation, on the next D3 level.
    //
    // Rules (universal, no level literals):
    // - Snapshot only on AdvanceLevel (the campaign transition).
    //   Death restart / save load / menu start never snapshot,
    //   so world derivation stays the truth there (a collected
    //   item cannot resurrect after death).
    // - Restore only on a different level tag with the sidecar
    //   bound; merge is max/union, never a downgrade of what
    //   the new level derived (save loaded into a later level).
    // - CreateNewGame clears the snapshot and the quad carry:
    //   quitting to menu and starting fresh in the same process
    //   no longer leaks quad/loadout into the first level (the
    //   Dec 18 named menu-leak earmark).
    // - Sidecar deferred at StartLevel (Dec 18 stale-geometry
    //   defer): restore retries for a few seconds instead of
    //   dropping the carry; the refusal/deferral itself stays
    //   loud in the D3Sidecar log.
    // - Rapidfire is timed (30 s) and does not carry across the
    //   briefing; named limit, same as its save/load rule.
    // - In-process only: quitting between levels and loading a
    //   between-levels save restores stock loadout/shield/energy
    //   but D3 identity ammo/afterburner re-derive from the
    //   world (named earmark; no save-format hook exists yet).
    internal static class CampaignCarry
    {
        private const string kTag = "[CampaignCarry]";
        private const float kRetrySeconds = 15f;

        private static bool s_hasSnapshot;
        private static string s_snapshotTag;
        private static bool[] s_primOwned;
        private static int[] s_primAmmo;
        private static int s_primSelected;
        private static bool s_quad;
        private static int s_gunboy;
        private static bool[] s_secOwned;
        private static int[] s_secAmmo;
        private static int s_secSelected;
        private static bool s_afterburner;
        // Countermeasure counters (Dec 22 2026): chaff/
        // prox/seeker/betty counts in D3PickupCoverage
        // kCounterIds order. Gunboy count already rides
        // s_gunboy above. Deployed objects never carry.
        private static int[] s_counters;
        private static GameObject s_driver;
        private static float s_retryUntil;
        // Post-derive gate (Dec 20 2026 flight: restore ran
        // BEFORE PlayerWeapons' StartLevel derivation in the
        // same postfix chain despite priority 822 > 700, and
        // derivation wiped owned=[0,5] selected=5 back to
        // owned=[0] selected=0 -- yellow Super Laser reverted
        // blue L1->L2). Restore now waits until every identity
        // consumer has marked its derivation settled for the
        // current level tag, whatever order hooks run in.
        internal const int DerivedPlayerWeapons = 1;
        internal const int DerivedPlayerSecondaries = 2;
        internal const int DerivedAfterburner = 4;
        // D3PickupCoverage counter derivation (Dec 22
        // 2026). Coverage marks derived on every settled
        // StartLevel path (MP/non-addon/data-bound); the
        // unbound-add-on path defers to the rebind
        // re-assert, same as PlayerWeapons, so restore
        // cannot run before counters derive and then be
        // wiped by the derivation.
        internal const int DerivedCountermeasures = 8;
        private const int kDerivedAll =
            DerivedPlayerWeapons | DerivedPlayerSecondaries |
            DerivedAfterburner | DerivedCountermeasures;
        private static string s_derivedTag;
        private static int s_derivedMask;

        // ---- Pure decisions (offline verifier driven) ----

        internal static bool MergeOwned(bool carryOwned,
            bool derivedOwned)
        {
            return carryOwned || derivedOwned;
        }

        // Ammo merge: max of the carried pool (only when the
        // identity was carried) and the derived pool, capped
        // at the identity max when one is known (> 0).
        internal static int MergeAmmo(bool carryOwned,
            int carryAmmo, bool derivedOwned, int derivedAmmo,
            int maxAmmo)
        {
            int pool = derivedOwned ? Math.Max(0, derivedAmmo) : 0;
            if (carryOwned)
                pool = Math.Max(pool, Math.Max(0, carryAmmo));
            if (maxAmmo > 0)
                pool = Math.Min(pool, maxAmmo);
            return pool;
        }

        internal static bool DerivedComplete(int mask)
        {
            return (mask & kDerivedAll) == kDerivedAll;
        }

        // Consumer derivation settled for the current level.
        // Candidate-but-unbound derivations do NOT call this:
        // the rebind re-assert derivation marks instead, so a
        // late bind cannot wipe a restored carry either.
        internal static void NoteDerived(int bit, string name)
        {
            string tag = CurrentTag();
            if (tag != s_derivedTag)
            {
                s_derivedTag = tag;
                s_derivedMask = 0;
            }
            s_derivedMask |= bit;
            if (s_hasSnapshot)
                TryRestore("post-derive " + name);
        }

        internal static bool ShouldRestore(bool hasSnapshot,
            string snapshotTag, string currentTag,
            bool sidecarBound)
        {
            return hasSnapshot && sidecarBound &&
                !string.IsNullOrEmpty(snapshotTag) &&
                !string.IsNullOrEmpty(currentTag) &&
                snapshotTag != currentTag;
        }

        // Stock InitializeForNewLevel refill semantics, mirrored
        // for the verifier: shield/energy floor at 100, never
        // reduced (over-100 pickups survive the transition).
        internal static float RefillFloor(float current)
        {
            return Math.Max(current, 100f);
        }

        // ---- Snapshot / clear / restore ----

        internal static void Snapshot(string why)
        {
            try
            {
                string tag = CurrentTag();
                bool[] po; int[] pa; int psel; bool quad;
                int gunboy;
                PlayerWeapons.CampaignSnapshot(out po, out pa,
                    out psel, out quad, out gunboy);
                bool[] so; int[] sa; int ssel;
                PlayerSecondaries.CampaignSnapshot(out so,
                    out sa, out ssel);
                s_primOwned = po; s_primAmmo = pa;
                s_primSelected = psel; s_quad = quad;
                s_gunboy = gunboy;
                s_secOwned = so; s_secAmmo = sa;
                s_secSelected = ssel;
                s_afterburner =
                    AfterburnerPickup.CampaignCollected;
                s_counters =
                    D3PickupCoverage
                        .CampaignSnapshotCounters();
                s_snapshotTag = tag;
                s_hasSnapshot = !string.IsNullOrEmpty(tag);
                s_derivedTag = null;
                s_derivedMask = 0;
                Debug.Log(kTag + " snapshot (" + why +
                    ") level=" + tag +
                    " primaries=[" + Describe(po, pa) + "]" +
                    " secondaries=[" + Describe(so, sa) + "]" +
                    " quad=" + quad + " gunboy=" + gunboy +
                    " afterburner=" + s_afterburner +
                    " counters=[" + DescribeCounters() + "]");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed: " + ex);
            }
        }

        internal static void Clear(string why)
        {
            if (s_hasSnapshot)
                Debug.Log(kTag + " clear (" + why +
                    ") snapshot level=" + s_snapshotTag);
            s_hasSnapshot = false;
            s_snapshotTag = null;
            s_derivedTag = null;
            s_derivedMask = 0;
            PlayerWeapons.CampaignClearCarry();
        }

        private static string CurrentTag()
        {
            try
            {
                return GameplayManager.Level == null
                    ? null : GameplayManager.Level.FileName;
            }
            catch (Exception) { return null; }
        }

        private static string DescribeCounters()
        {
            if (s_counters == null)
                return "";
            var parts = new System.Collections.Generic
                .List<string>();
            for (int i = 0; i < s_counters.Length &&
                     i < D3PickupCoverage.kCounterIds.Length;
                 i++)
                parts.Add(D3PickupCoverage.kCounterIds[i] +
                    "=" + s_counters[i]);
            return string.Join(" ", parts.ToArray());
        }

        private static string Describe(bool[] owned, int[] ammo)
        {
            if (owned == null)
                return "";
            var parts = new System.Collections.Generic
                .List<string>();
            for (int i = 0; i < owned.Length; i++)
                if (owned[i])
                    parts.Add(i + ":" +
                        (ammo != null && i < ammo.Length
                            ? ammo[i] : 0));
            return string.Join(",", parts.ToArray());
        }

        // One restore attempt. Returns true when settled
        // (restored, or nothing to restore); false to retry.
        internal static bool TryRestore(string why)
        {
            string tag = CurrentTag();
            bool bound = false;
            try { bound = D3Sidecar.Get() != null; }
            catch (Exception) { }
            if (!s_hasSnapshot)
            {
                LogTransition(tag, bound, "no snapshot");
                return true;
            }
            if (!ShouldRestore(s_hasSnapshot, s_snapshotTag,
                    tag, bound))
            {
                if (tag != null && tag == s_snapshotTag)
                {
                    // Same level again (restart/load after an
                    // advance that never left): derivation is
                    // truth, drop the snapshot.
                    Clear("same-level StartLevel");
                    LogTransition(tag, bound, "same level");
                    return true;
                }
                Debug.Log(kTag + " restore deferred (" + why +
                    ") snapshot=" + s_snapshotTag +
                    " level=" + tag + " sidecarBound=" + bound);
                return false;
            }
            if (tag != s_derivedTag ||
                !DerivedComplete(s_derivedMask))
            {
                Debug.Log(kTag + " restore deferred (" + why +
                    ") awaiting consumer derivation level=" +
                    tag + " derivedMask=" + s_derivedMask);
                return false;
            }
            bool primOk = PlayerWeapons.CampaignRestore(
                s_primOwned, s_primAmmo, s_primSelected,
                s_quad, s_gunboy);
            bool secOk = PlayerSecondaries.CampaignRestore(
                s_secOwned, s_secAmmo, s_secSelected);
            bool abOk = AfterburnerPickup.CampaignRestore(
                s_afterburner);
            // Counters merge max(derived, carried) capped
            // (D3PickupCoverage); derivation already settled
            // (DerivedCountermeasures gate above).
            string countersMerged =
                D3PickupCoverage.CampaignRestoreCounters(
                    s_counters);
            if (!primOk || !secOk)
            {
                Debug.Log(kTag + " restore waiting (" + why +
                    ") primaries=" + primOk +
                    " secondaries=" + secOk +
                    " afterburner=" + abOk);
                return false;
            }
            Debug.Log(kTag + " restored " + s_snapshotTag +
                " -> " + tag + " (" + why + ")" +
                " primaries=[" +
                Describe(s_primOwned, s_primAmmo) + "]" +
                " secondaries=[" +
                Describe(s_secOwned, s_secAmmo) + "]" +
                " quad=" + s_quad + " gunboy=" + s_gunboy +
                " afterburner=" + s_afterburner +
                " (afterburner applied=" + abOk + ")" +
                " counters=[" + countersMerged + "]");
            s_hasSnapshot = false;
            s_snapshotTag = null;
            LogTransition(tag, bound, "carry restored");
            return true;
        }

        private static void LogTransition(string tag, bool bound,
            string note)
        {
            try
            {
                Player p = GameManager.m_local_player;
                string shield = p == null ? "?"
                    : ((float)p.m_hitpoints).ToString("0");
                string energy = p == null ? "?"
                    : ((float)p.m_energy).ToString("0");
                Debug.Log(kTag + " level=" + tag +
                    " sidecarBound=" + bound +
                    " shield=" + shield + " energy=" + energy +
                    " (" + note + ")");
            }
            catch (Exception) { }
        }

        internal static void StartLevel()
        {
            if (GameplayManager.IsMultiplayer)
                return;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return;
            if (TryRestore("StartLevel"))
                return;
            // Sidecar/consumers not ready yet: retry briefly
            // rather than dropping the carry (Dec 18 defer).
            s_retryUntil = Time.time + kRetrySeconds;
            if (s_driver != null)
                UnityEngine.Object.Destroy(s_driver);
            s_driver = new GameObject("CampaignCarryDriver");
            s_driver.AddComponent<CampaignCarryDriver>();
        }

        internal static void Tick()
        {
            if (!s_hasSnapshot || Time.time > s_retryUntil)
            {
                if (s_hasSnapshot)
                {
                    Debug.Log(kTag + " restore gave up after " +
                        kRetrySeconds + "s; snapshot level=" +
                        s_snapshotTag + " dropped (world " +
                        "derivation stands).");
                    s_hasSnapshot = false;
                    s_snapshotTag = null;
                }
                if (s_driver != null)
                {
                    UnityEngine.Object.Destroy(s_driver);
                    s_driver = null;
                }
                return;
            }
            if (TryRestore("retry"))
            {
                if (s_driver != null)
                {
                    UnityEngine.Object.Destroy(s_driver);
                    s_driver = null;
                }
            }
        }
    }

    public class CampaignCarryDriver : MonoBehaviour
    {
        private float m_timer;
        private void Update()
        {
            try
            {
                m_timer += Time.deltaTime;
                if (m_timer < 0.25f)
                    return;
                m_timer = 0f;
                CampaignCarry.Tick();
            }
            catch (Exception ex)
            {
                Debug.Log("[CampaignCarry] driver failed: " + ex);
                enabled = false;
            }
        }
    }

    // Campaign transition: snapshot the D3 identity layer
    // before stock serializes the player for the next level.
    [HarmonyPatch(typeof(GameplayManager), "AdvanceLevel")]
    internal static class CampaignCarry_AdvanceLevel
    {
        static void Prefix()
        {
            // Double-advance gate (LevelSession, priority
            // 900) already ran: on a refused repeat the
            // stock original is skipped but this prefix
            // still runs. Snapshotting then would retag
            // the carry to the pending level and restore
            // (tag != current) would drop it. First
            // advance snapshots; repeats do nothing.
            if (LevelSessionCore.LastAdvanceRefused)
            {
                Debug.Log("[CampaignCarry] snapshot" +
                    " skipped: AdvanceLevel refused" +
                    " (double-advance guard); carry" +
                    " snapshot stands.");
                return;
            }
            CampaignCarry.Snapshot("AdvanceLevel");
        }
    }

    // Menu start / restart / load: no carry leak into a fresh
    // game (also clears the Dec 18 quad menu leak).
    [HarmonyPatch(typeof(GameplayManager), "CreateNewGame")]
    internal static class CampaignCarry_CreateNewGame
    {
        static void Prefix()
        {
            CampaignCarry.Clear("CreateNewGame");
        }
    }

    // After every D3 consumer's StartLevel derivation
    // (priorities 812..900), before GuideBot (400).
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(700)]
    internal static class CampaignCarry_StartLevel
    {
        static void Postfix()
        {
            try { CampaignCarry.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[CampaignCarry] StartLevel failed: " +
                    ex);
            }
        }
    }
}
