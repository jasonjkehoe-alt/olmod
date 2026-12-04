// FireDamage.cs -- D3 fire-room flame damage (L1 Room 45, and any level
// with flame jets). DLL-side proximity damage: every 0.5 s, if the player
// ship is inside a flame jet's column, apply 6.0 damage per jet.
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
//     -> damage cylinder radius 1.2, height 12.0 above the jet base.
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
// no L1 room-45 coordinates anywhere.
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
//   serialized flag only, not a fire-state signal.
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
        public const float kDamageRadius = 1.2f;   // D3 spew size 6.0 * 0.20
        public const float kDamageHeight = 12.0f;  // D3 speed 30 * lifetime 2.0 * 0.20
        public const float kDamagePerTick = 6.0f;  // Table.gam Napalm player_damage 2.0 x3 (Jason tuning Dec 3 2026)
        public const float kTickInterval = 0.5f;   // D3 damaging-spew interval

        private static GameObject s_tickerGo = null;
        private static readonly List<Vector3> s_jetBases = new List<Vector3>();
        private static readonly List<GameObject> s_jetGos = new List<GameObject>();
        // Per-jet "was active last tick" -- for the one-time log line when
        // a jet's fire goes out (or comes back). Kept in sync with
        // s_jetBases / s_jetGos by ScanJets (all three cleared together).
        private static readonly List<bool> s_jetWasActive = new List<bool>();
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

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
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

        // Find every active flame jet in the loaded level. Runs at level
        // load and (once) on the first damage tick if the load-time scan
        // found none -- covers a StartLevel ordering edge without paying
        // for a scene scan every tick.
        internal static void ScanJets()
        {
            s_jetBases.Clear();
            s_jetGos.Clear();
            s_jetWasActive.Clear();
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
                    s_jetWasActive.Add(true); // found by FindObjectsOfType => active at scan time
                }
                catch (Exception) { }
            }
            if (s_jetBases.Count > 0)
            {
                string positions = "";
                for (int i = 0; i < s_jetBases.Count; i++)
                    positions += (i > 0 ? ", " : "") + s_jetBases[i].ToString();
                Debug.Log(kTag + " armed: " + s_jetBases.Count + " flame jet(s) at " + positions
                    + " (radius " + kDamageRadius + ", height " + kDamageHeight
                    + ", " + kDamagePerTick + " dmg / " + kTickInterval + " s per jet)");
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

        // One 0.5 s tick: 6.0 damage per jet whose column contains the
        // player. Jets whose GO is inactive (fire out) are skipped -- the
        // gate is re-checked every tick (Dec 3 fix). Called by the ticker;
        // fail-open (never throws).
        internal static void ApplyTickDamage()
        {
            try
            {
                if (s_jetBases.Count == 0 && !s_rescanDone)
                {
                    s_rescanDone = true;
                    ScanJets();
                }
                if (s_jetBases.Count == 0)
                    return;
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return;
                Vector3 playerPos = ship.transform.position;
                for (int i = 0; i < s_jetBases.Count; i++)
                {
                    GameObject jetGo = (i < s_jetGos.Count) ? s_jetGos[i] : null;
                    if (jetGo == null)
                        continue;
                    // FIRE-OUT GATE (Dec 3): the fire switches deactivate the
                    // jet GO (ScriptDeactivateObject -> SetActive(false)).
                    // A deactivated GO is NOT null, so the null check above
                    // cannot see it -- check activeSelf every tick and skip
                    // damage for jets whose fire is out. activeSelf (not
                    // activeInHierarchy) is the signal: it is exactly the
                    // flag the script flips, and chunk-visibility culling
                    // cannot false-negative it. Logged once per transition.
                    bool wasActive = (i < s_jetWasActive.Count) ? s_jetWasActive[i] : true;
                    if (!jetGo.activeSelf)
                    {
                        if (wasActive)
                        {
                            if (i < s_jetWasActive.Count)
                                s_jetWasActive[i] = false;
                            Debug.Log(kTag + " jet " + i + " off (fire out) -- damage stopped");
                        }
                        continue;
                    }
                    if (!wasActive)
                    {
                        if (i < s_jetWasActive.Count)
                            s_jetWasActive[i] = true;
                        Debug.Log(kTag + " jet " + i + " back on -- damage resumed");
                    }
                    if (!IsInColumn(playerPos, s_jetBases[i], kDamageRadius, kDamageHeight))
                        continue;
                    try
                    {
                        var di = new DamageInfo
                        {
                            damage = kDamagePerTick,
                            owner = jetGo,
                            pos = s_jetBases[i],
                            type = DamageType.GENERIC,
                            weapon = ProjPrefab.none
                        };
                        ship.ApplyDamage(di);
                        Debug.Log(kTag + " jet " + i + " hit player at " + playerPos.ToString("F2")
                            + " (" + kDamagePerTick + " dmg, GENERIC)");
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " ApplyDamage failed for jet " + i + " (fail open): " + ex.ToString());
                    }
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
