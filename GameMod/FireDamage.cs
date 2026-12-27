// FireDamage.cs -- D3 fire-room flame damage (L1 Room 45, and any level
// with flame jets). DLL-side proximity damage: every 0.5 s, if the player
// ship is inside the fire zone, apply 6.0 damage.
//
// ZONE MODEL (Dec 4 2026, Jason's go -- supersedes the Dec 2/3 per-jet
// columns): ONE big damage zone covering the whole round area the four
// flame jets surround, plus a little past the jets -- so the player
// starts hurting on approach, hurts inside the flames (including the
// middle BETWEEN jets, which the old per-jet columns missed), and stops
// hurting when they fly out. The zone geometry is DERIVED at runtime
// from the jets' positions, never hand-fed: center = centroid of the
// jet bases; radius = max horizontal distance from the centroid to any
// jet base + kZoneMargin. Same rate (6.0 dmg / 0.5 s), ONE hit per tick
// (not per jet), same player-only rule, same stop-when-fire-out rule.
// GATE (Dec 27 2026): zone live iff any tracked fire spewer at the
// jets is ON (SpewerState -- the same state that drives the visible
// flames). Jet activeSelf is only the fallback when no fire spewers
// are tracked: since the Dec 24 spewer consumer claimed the jets,
// emission toggles without SetActive, and the jet GO stays active
// from load until the stock DEACTIVATE wiring fires on both fire
// switches -- so activeSelf alone burned the player with the flames
// visibly gone (before the trap, and after switch proximity).
//
// D3 NUMBERS (all read from D3 data on disk, Dec 2 2026 -- see the
// fire-damage report for the full sourcing):
//   * D3 fires a Napalm weapon from each spew (SpewCreate with isreal=1,
//     level1.cpp "Fire Sphere Room", SpewHandles 10-13). Table.gam Napalm:
//     player_damage = 2.0, impact_size = 0, impact_time = 0 -- a direct
//     hit deals exactly 2.0, no blast. -> D3 kDamagePerTick = 2.0; Jason 3x tuning Dec 3 2026 -> 6.0.
//   * The damaging spew layer's interval is 0.5 s (aTurnOnSpew ... 0.5 ...
//     in the same script). -> kTickInterval = 0.5 s (12.0 HP/s per jet).
//   * Spew size 6.0 (D3 units) -> 6.0 * 0.20 = 1.2 m radius.
//     Speed 30 (D3) * lifetime 2.0 s = 60 D3 = 12.0 m rise.
//     -> the OLD per-jet damage cylinder (radius 1.2, height 12.0 above
//     the jet base) is superseded by the zone: the 1.2 m radius was the
//     per-jet column; the zone keeps the 12.0 m height and replaces the
//     radius with the derived zone radius (centroid + margin).
//   * Visual corroboration (poc entity_mine_3 ParticleSystem): particles
//     0.9-1.8 size, 5-7 m/s, 0.6-1.3 s lifetime, gravity -0.35, cone
//     radius 0.5 / angle 8 deg -- the visible flame is a ~0.9 m radius
//     column rising to ~12 m, i.e. the damage cylinder sits inside the
//     visible flame (radius 1.2 also covers the ship's own extent).
//   * DamageType: GENERIC (0) -- the game's own environmental-hazard type
//     (SingularityPull.OnTriggerStay builds the same DamageInfo with
//     type = 0; Forcefield uses ENERGY = 2 for its energy field).
//     No push, no stun, weapon = ProjPrefab.none (environmental, not a
//     weapon hit). PlayerShip.ApplyDamage applies directly in SP -- it is
//     the same method the game's own hazards call (Forcefield,
//     SingularityPull, Explosion).
//
// KEYING: jets are found at runtime as PropGeneric components with
// m_index == 3 -- the same objects the flame visuals use (the .sp flame
// jets are PropGeneric m_index 3 GOs; the poc entity_mine_3 particle
// system is the visual on the same jet). Generic: any level's flame jets,
// no L1 room-45 coordinates anywhere. The zone is computed over ALL jets
// found in the level (L1 has exactly 4, all in the one fire room); a
// level with jets in two separate rooms would get one merged zone --
// out of scope (L1-only in practice, same as the old per-jet model).
//   FIRE-OUT GATE (Dec 3 fix -- v1 got this wrong): the ticker caches the
//   jet GOs + positions at level load and MUST re-check, every tick,
//   whether each jet's GO is still active. The switch-off path is
//   SCRIPT:DEACTIVATE_OBJECT (converter: deact_flames, fired by the fire
//   switches ON_COUNT(2) or the hatch switch), and the game's
//   ScriptDeactivateObject.ActivateScript calls go.SetActive(false) on
//   every linked GO (proven by IL decode of Assembly-CSharp.dll
//   v1.1.1886.0, Dec 3) -- so "fire out" IS the jet GO deactivated. But
//   v1 only checked jetGo == null, and a deactivated GO is NOT null, so
//   damage kept applying at 2.0 HP / 0.5 s forever after the switches
//   were shot (Jason's Dec 3 flight). The per-tick gate is
//   jetGo.activeSelf -- exactly the flag the script flips, and immune to
//   chunk-visibility culling (which only affects activeInHierarchy via
//   parents). PropGeneric.m_active is NOT used: DEACTIVATE_OBJECT never
//   writes it (IL shows no m_active store), so it is a load-time
//   serialized flag only, not a fire-state signal. The zone gate is the
//   same flag at zone level: ANY jet activeSelf (Dec 4 -- the jets are
//   deactivated together, so per-jet gating and ANY-gating agree on the
//   fire-out transition; ANY is what keeps the zone hot while any jet
//   still burns).
//
// SCOPE: L1 fire room only in practice (only L1 has flame jets today).
// Player only -- D3's Napalm also has generic_damage 4.0 vs robots,
// deliberately NOT built here (player-damage job; robot damage is a
// separate decision for Jason).
//
// Fail-open throughout: any failure is logged and the level plays
// unchanged (no damage). The ticker re-arms on every level load.

using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    public static class FireDamagePatch
    {
        private const string kTag = "[FIRE DAMAGE]";

        // D3-grounded tunables (see header). Public const so the verifier /
        // harness can read them off the built DLL by reflection.
        public const int kFlamePropIndex = 3;      // PropGeneric m_index of flame jets
        public const float kDamageHeight = 12.0f;  // D3 speed 30 * lifetime 2.0 * 0.20
        public const float kDamagePerTick = 6.0f;  // Table.gam Napalm player_damage 2.0 x3 (Jason tuning Dec 3 2026)
        public const float kTickInterval = 0.5f;   // D3 damaging-spew interval
        // Zone margin (Dec 4, Jason's go): the damage zone extends this far
        // PAST the outermost flame jet, so the player starts hurting on
        // approach before touching a jet. Zone radius = max horizontal
        // distance from the jet centroid to any jet + kZoneMargin.
        // (kDamageRadius 1.2 -- the old per-jet column radius -- is gone:
        // the zone supersedes the per-jet columns, Dec 4.)
        public const float kZoneMargin = 2.0f;

        private static GameObject s_tickerGo = null;
        private static readonly List<Vector3> s_jetBases = new List<Vector3>();
        private static readonly List<GameObject> s_jetGos = new List<GameObject>();
        // Zone geometry, derived from s_jetBases by ScanJets (ComputeZone)
        // and re-derived nowhere else -- the jets never move.
        private static Vector3 s_zoneCenter = Vector3.zero;
        private static float s_zoneRadius = 0f;
        private static bool s_zoneValid = false;
        // Zone "was live last tick" -- for the one-time log line when the
        // fire goes out (or comes back). The zone is live iff at least one
        // jet GO is activeSelf.
        private static bool s_zoneWasActive = false;
        private static bool s_rescanDone = false;

        // Pure math: is the player centre inside the damage cylinder above
        // a jet base? Horizontal distance <= radius AND height within
        // [base.y, base.y + height]. No Unity engine calls -- safe to call
        // from the harness outside the game.
        public static bool IsInColumn(Vector3 playerPos, Vector3 jetBase, float radius, float height)
        {
            float dx = playerPos.x - jetBase.x;
            float dz = playerPos.z - jetBase.z;
            if (dx * dx + dz * dz > radius * radius)
                return false;
            if (playerPos.y < jetBase.y || playerPos.y > jetBase.y + height)
                return false;
            return true;
        }

        // Pure math: derive the single damage zone from the jet bases.
        // center = centroid of the bases (average x/y/z); radius = max
        // horizontal distance from the centroid to any base + kZoneMargin.
        // Returns false (center zero, radius 0) when there are no bases.
        // No Unity engine calls -- safe to call from the harness outside
        // the game. The zone test itself is IsInColumn with the center as
        // the base (see IsInZone).
        public static bool ComputeZone(IList<Vector3> bases, out Vector3 center, out float radius)
        {
            center = Vector3.zero;
            radius = 0f;
            if (bases == null || bases.Count == 0)
                return false;
            float sx = 0f, sy = 0f, sz = 0f;
            for (int i = 0; i < bases.Count; i++)
            {
                sx += bases[i].x;
                sy += bases[i].y;
                sz += bases[i].z;
            }
            center = new Vector3(sx / bases.Count, sy / bases.Count, sz / bases.Count);
            float maxDistSq = 0f;
            for (int i = 0; i < bases.Count; i++)
            {
                float dx = bases[i].x - center.x;
                float dz = bases[i].z - center.z;
                float dSq = dx * dx + dz * dz;
                if (dSq > maxDistSq)
                    maxDistSq = dSq;
            }
            radius = Mathf.Sqrt(maxDistSq) + kZoneMargin;
            return true;
        }

        // Pure math: is the player centre inside the single damage zone?
        // Same cylinder test as IsInColumn, with the zone center as the
        // base -- the zone IS one column, centered on the jet centroid.
        public static bool IsInZone(Vector3 playerPos, Vector3 center, float radius, float height)
        {
            return IsInColumn(playerPos, center, radius, height);
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelFireDamage)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    FireDamagePatch.OnLevelLoaded();
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " level-load arm failed (fail open): " + ex.ToString());
                }
            }
        }

        private static void OnLevelLoaded()
        {
            s_rescanDone = false;
            ScanJets();
            EnsureTicker();
        }

        // Find every active flame jet in the loaded level and derive the
        // single damage zone from their positions. Runs at level load and
        // (once) on the first damage tick if the load-time scan found
        // none -- covers a StartLevel ordering edge without paying for a
        // scene scan every tick.
        internal static void ScanJets()
        {
            s_jetBases.Clear();
            s_jetGos.Clear();
            s_zoneValid = false;
            s_zoneWasActive = false;
            PropGeneric[] all = null;
            try
            {
                all = UnityEngine.Object.FindObjectsOfType<PropGeneric>();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " jet scan failed (fail open): " + ex.ToString());
                return;
            }
            if (all == null)
                return;
            for (int i = 0; i < all.Length; i++)
            {
                PropGeneric pg = all[i];
                if (pg == null)
                    continue;
                try
                {
                    if (pg.m_index != kFlamePropIndex)
                        continue;
                    GameObject go = pg.gameObject;
                    if (go == null || !go.scene.IsValid())
                        continue;
                    s_jetBases.Add(go.transform.position);
                    s_jetGos.Add(go);
                }
                catch (Exception) { }
            }
            if (s_jetBases.Count > 0)
            {
                string positions = "";
                for (int i = 0; i < s_jetBases.Count; i++)
                    positions += (i > 0 ? ", " : "") + s_jetBases[i].ToString();
                s_zoneValid = ComputeZone(s_jetBases, out s_zoneCenter, out s_zoneRadius);
                s_zoneWasActive = true; // found by FindObjectsOfType => active at scan time
                Debug.Log(kTag + " armed: " + s_jetBases.Count + " flame jet(s) at " + positions
                    + " (ONE zone center " + s_zoneCenter.ToString()
                    + " radius " + s_zoneRadius.ToString("F2") + " = maxJetDist + margin " + kZoneMargin
                    + ", height " + kDamageHeight
                    + ", " + kDamagePerTick + " dmg / " + kTickInterval + " s, one hit per tick)");
            }
            else
            {
                Debug.Log(kTag + " armed: no flame jets in this level (no damage)");
            }
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            try
            {
                s_tickerGo = new GameObject("FireDamageTicker");
                s_tickerGo.AddComponent<FireDamageTicker>();
                UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ticker create failed: " + ex.ToString());
            }
        }

        // One 0.5 s tick: 6.0 damage if the player is inside the single
        // fire zone. The zone is live iff AT LEAST ONE jet GO is still
        // activeSelf (fire out = every jet deactivated -- the gate is
        // re-checked every tick, Dec 3 fix, now at zone level). Called by
        // the ticker; fail-open (never throws).
        internal static void ApplyTickDamage()
        {
            try
            {
                if (s_jetBases.Count == 0 && !s_rescanDone)
                {
                    s_rescanDone = true;
                    ScanJets();
                }
                if (s_jetBases.Count == 0 || !s_zoneValid)
                    return;
                // FIRE-OUT GATE (Dec 3, zone-level Dec 4): the fire
                // switches deactivate the jet GOs (ScriptDeactivateObject
                // -> SetActive(false)). A deactivated GO is NOT null, so
                // a null check cannot see it -- check activeSelf every
                // tick. activeSelf (not activeInHierarchy) is the signal:
                // it is exactly the flag the script flips, and
                // chunk-visibility culling cannot false-negative it.
                // Logged once per transition.
                int activeCount = 0;
                for (int i = 0; i < s_jetGos.Count; i++)
                {
                    GameObject jetGo = s_jetGos[i];
                    if (jetGo != null && jetGo.activeSelf)
                        activeCount++;
                }
                bool anyFireOn;
                bool hasTrackedFire =
                    SpewerState.TryGetFireStateNear(
                        s_zoneCenter, s_zoneRadius,
                        out anyFireOn);
                bool zoneActive = SpewerState.FireZoneLive(
                    hasTrackedFire, anyFireOn,
                    activeCount > 0);
                if (!zoneActive)
                {
                    if (s_zoneWasActive)
                    {
                        s_zoneWasActive = false;
                        Debug.Log(kTag + " fire out (" + (hasTrackedFire ? "fire spewers OFF" : "all " + s_jetGos.Count + " jets off") + ") -- damage stopped");
                    }
                    return;
                }
                if (!s_zoneWasActive)
                {
                    s_zoneWasActive = true;
                    Debug.Log(kTag + " fire back on (" + (hasTrackedFire ? "fire spewers ON" : activeCount + "/" + s_jetGos.Count + " jets on") + ") -- damage resumed");
                }
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return;
                Vector3 playerPos = ship.transform.position;
                if (!IsInZone(playerPos, s_zoneCenter, s_zoneRadius, kDamageHeight))
                    return;
                try
                {
                    // Owner = the first jet still burning (an active GO);
                    // attribution only, the damage is the zone's, not a jet's.
                    GameObject ownerGo = null;
                    for (int i = 0; i < s_jetGos.Count; i++)
                    {
                        if (s_jetGos[i] != null && s_jetGos[i].activeSelf)
                        {
                            ownerGo = s_jetGos[i];
                            break;
                        }
                    }
                    if (ownerGo == null && s_jetGos.Count > 0)
                        ownerGo = s_jetGos[0];
                    var di = new DamageInfo
                    {
                        damage = kDamagePerTick,
                        owner = ownerGo,
                        pos = s_zoneCenter,
                        type = DamageType.GENERIC,
                        weapon = ProjPrefab.none
                    };
                    ship.ApplyDamage(di);
                    Debug.Log(kTag + " zone hit player at " + playerPos.ToString("F2")
                        + " (" + kDamagePerTick + " dmg, GENERIC)");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ApplyDamage failed (fail open): " + ex.ToString());
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " tick failed (fail open): " + ex.ToString());
            }
        }
    }

    // Ticks the damage check every 0.5 s while a level is loaded. Created
    // once (DontDestroyOnLoad) and re-armed per level by the StartLevel
    // postfix. Silent when there are no flame jets or no player ship.
    public class FireDamageTicker : MonoBehaviour
    {
        private float m_nextTick = 0f;

        void Update()
        {
            try
            {
                if (Time.time < m_nextTick)
                    return;
                m_nextTick = Time.time + FireDamagePatch.kTickInterval;
                FireDamagePatch.ApplyTickDamage();
            }
            catch (Exception ex)
            {
                Debug.Log("[FIRE DAMAGE] tick failed: " + ex.ToString());
            }
        }
    }
}
