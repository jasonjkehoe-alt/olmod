using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 forcefield gates stock scripts cannot express
    // (Dec 15 2026, L2 flight): the converter now emits every
    // TF_FORCEFIELD portal on every level (before this job the
    // emission sat after the L1-only early return, so L2 had
    // ZERO forcefields -- Supply Hangar, main tower, checkpoint
    // and prison-cell fields all missing). Switch-shoot and
    // destroy-count gates are wired with stock ON_DESTROY /
    // ON_COUNT / FORCEFIELD_DISABLE scripts in the .sp. This
    // consumer handles the rest from sidecar forcefields[]
    // kind/spec (converter classification of the level .cpp
    // aPortalRenderSet events):
    //
    //   pass         D3: player USEs the named security pass at
    //                the checkpoint (EVT_USE on the pass
    //                object). Approximation, named: proximity
    //                (6 m) + possession of any pass the script
    //                accepts for that portal. Possession is
    //                derived from the world like the
    //                afterburner/quad: a pass item absent at
    //                StartLevel was collected (save/checkpoint
    //                after pickup); touching a pass item
    //                during play adds it. Pass identity is the
    //                sidecar pickups[role=security_key] d3_name,
    //                matched to the script owner name.
    //   trigger      D3: a trigger volume drops the field
    //                (L2 prison cells when the player enters
    //                the acid vat). Player inside the sidecar
    //                trigger centre/radius drops it, once.
    //   initial_down D3 level-start script drops it; a later
    //                trigger raises it (L2 acid vat fields).
    //                Disabled at StartLevel, re-enabled when
    //                the player enters the raise volume, once.
    //
    // Fields are matched to scene Forcefield components by
    // nearest position to the sidecar record (the emitted prop
    // position). Toggling is gameObject.SetActive (stock
    // Forcefield.Deactivate does exactly that), followed by
    // the stock segment-flag refresh when present.
    //
    // Fail-open: no/refused sidecar, no kind records (L1), or
    // multiplayer leaves every field exactly as stock wired
    // it. A pass/trigger field whose scene component cannot
    // be matched stays up and is logged loudly -- it never
    // silently vanishes.
    internal static class ForcefieldGates
    {
        private const string kTag = "[ForcefieldGates]";
        internal const float kPassRadius = 6.0f;
        internal const float kMatchRadius = 3.0f;

        private class Gate
        {
            public D3Sidecar.ForcefieldRecord Rec;
            public GameObject Go;
            public bool Done;
        }

        private static bool s_active;
        private static GameObject s_driver;
        private static readonly List<Gate> s_gates =
            new List<Gate>();
        private static readonly HashSet<string> s_ownedPasses =
            new HashSet<string>();
        private static D3Sidecar.SidecarData s_data;
        private static MethodInfo s_updateSegments;
        private static bool s_updateSegmentsSearched;

        // Pure pass-gate decision (offline-verifier driven):
        // drop when the player is within radius and owns any
        // pass the D3 script accepts for this portal.
        internal static bool PassGateShouldDrop(
            string[] passOwners, ICollection<string> owned,
            float playerDist, float radius)
        {
            if (passOwners == null || owned == null)
                return false;
            if (playerDist > radius)
                return false;
            foreach (string owner in passOwners)
                if (owner != null && owned.Contains(owner))
                    return true;
            return false;
        }

        internal static void StartLevel()
        {
            s_active = false;
            s_data = null;
            s_gates.Clear();
            s_ownedPasses.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer)
                return;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return;
            bool any = false;
            foreach (var rec in data.Forcefields)
                if (rec.Kind == "pass" || rec.Kind == "trigger" ||
                    rec.Kind == "initial_down")
                    any = true;
            if (!any)
            {
                Debug.Log(kTag + " no pass/trigger/initial_down" +
                    " forcefield records; stock wiring stands.");
                return;
            }
            s_data = data;
            DeriveOwnedPasses(data);
            MatchGates(data);
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec.Kind == "initial_down" &&
                    gate.Go != null)
                    SetField(gate, false,
                        "initial_down at StartLevel");
            }
            s_active = s_gates.Count > 0;
            Debug.Log(kTag + " active gates=" + s_gates.Count +
                " ownedPasses=" +
                string.Join(",", new List<string>(
                    s_ownedPasses).ToArray()));
            if (s_active)
            {
                s_driver = new GameObject("ForcefieldGatesDriver");
                s_driver.AddComponent<ForcefieldGatesDriver>();
            }
        }

        private static void DeriveOwnedPasses(
            D3Sidecar.SidecarData data)
        {
            // Placed-vs-present, the afterburner/quad rule: a
            // security pass item absent at StartLevel was
            // already collected.
            var present = new List<Vector3>();
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                if (item.m_type == ItemType.KEY_SECURITY)
                    present.Add(item.transform.position);
            }
            foreach (var rec in data.Pickups)
            {
                if (rec.Role != "security_key" ||
                    string.IsNullOrEmpty(rec.D3Name))
                    continue;
                bool isPresent = false;
                foreach (Vector3 p in present)
                    if (Vector3.Distance(p, rec.Pos) <= 2.0f)
                        isPresent = true;
                if (!isPresent)
                    s_ownedPasses.Add(rec.D3Name);
            }
        }

        internal static void NotePassPickup(Vector3 pos)
        {
            if (!s_active || s_data == null)
                return;
            foreach (var rec in s_data.Pickups)
            {
                if (rec.Role != "security_key" ||
                    string.IsNullOrEmpty(rec.D3Name))
                    continue;
                if (Vector3.Distance(pos, rec.Pos) <= 2.0f &&
                    s_ownedPasses.Add(rec.D3Name))
                    Debug.Log(kTag + " pass collected: " +
                        rec.D3Name);
            }
        }

        private static void MatchGates(
            D3Sidecar.SidecarData data)
        {
            Forcefield[] scene =
                UnityEngine.Object.FindObjectsOfType<Forcefield>();
            foreach (var rec in data.Forcefields)
            {
                if (rec.Kind != "pass" && rec.Kind != "trigger" &&
                    rec.Kind != "initial_down")
                    continue;
                GameObject best = null;
                float bestDist = float.MaxValue;
                foreach (Forcefield ff in scene)
                {
                    if (ff == null || ff.gameObject == null)
                        continue;
                    float d = Vector3.Distance(
                        ff.transform.position, rec.Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = ff.gameObject;
                    }
                }
                if (best == null || bestDist > kMatchRadius)
                {
                    Debug.Log(kTag + " WARNING: " + rec.Kind +
                        " field at " + rec.Pos + " (" +
                        (rec.Room ?? "?") +
                        ") has no scene Forcefield within " +
                        kMatchRadius + " m (nearest " +
                        bestDist.ToString("0.00") +
                        " m); field left as-is.");
                    continue;
                }
                s_gates.Add(new Gate { Rec = rec, Go = best });
                Debug.Log(kTag + " gate " + rec.Kind + " " +
                    (rec.Room ?? "?") + " pos=" + rec.Pos +
                    " matchDist=" + bestDist.ToString("0.00"));
            }
        }

        private static void SetField(Gate gate, bool up,
                                     string why)
        {
            if (gate.Go == null)
                return;
            if (gate.Go.activeSelf != up)
            {
                gate.Go.SetActive(up);
                RefreshSegments();
                Debug.Log(kTag + " field " +
                    (gate.Rec.Room ?? "?") + " " +
                    (up ? "UP" : "DOWN") + " (" + why + ")");
            }
        }

        private static void RefreshSegments()
        {
            try
            {
                if (!s_updateSegmentsSearched)
                {
                    s_updateSegmentsSearched = true;
                    s_updateSegments = typeof(Forcefield).GetMethod(
                        "UpdateSegmentsForForcefields",
                        BindingFlags.Public |
                        BindingFlags.NonPublic |
                        BindingFlags.Static);
                }
                if (s_updateSegments != null)
                    s_updateSegments.Invoke(null, null);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " segment refresh failed: " +
                    ex.Message);
            }
        }

        internal static void Tick()
        {
            if (!s_active)
                return;
            Player player = GameManager.m_local_player;
            if (player == null || player.c_player_ship == null)
                return;
            Vector3 ppos =
                player.c_player_ship.transform.position;
            bool allDone = true;
            foreach (Gate gate in s_gates)
            {
                if (gate.Done)
                    continue;
                allDone = false;
                var rec = gate.Rec;
                if (rec.Kind == "pass")
                {
                    float dist = Vector3.Distance(ppos, rec.Pos);
                    if (PassGateShouldDrop(rec.PassOwners,
                            s_ownedPasses, dist, kPassRadius))
                    {
                        SetField(gate, false,
                            "pass proximity+possession");
                        gate.Done = true;
                    }
                }
                else if (rec.Kind == "trigger" &&
                         rec.HasDropTrigger)
                {
                    if (Vector3.Distance(ppos,
                            rec.DropTriggerCentre) <=
                        Math.Max(rec.DropTriggerRadius, 1.0f))
                    {
                        SetField(gate, false, "drop trigger");
                        gate.Done = true;
                    }
                }
                else if (rec.Kind == "initial_down" &&
                         rec.HasRaiseTrigger)
                {
                    if (Vector3.Distance(ppos,
                            rec.RaiseTriggerCentre) <=
                        Math.Max(rec.RaiseTriggerRadius, 1.0f))
                    {
                        SetField(gate, true, "raise trigger");
                        gate.Done = true;
                    }
                }
            }
            if (allDone && s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
        }
    }

    internal class ForcefieldGatesDriver : MonoBehaviour
    {
        private float m_next;

        private void Update()
        {
            if (Time.time < m_next)
                return;
            m_next = Time.time + 0.25f;
            try { ForcefieldGates.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[ForcefieldGates] tick failed: " +
                    ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public class GameplayManager_StartLevel_ForcefieldGates
    {
        static void Postfix()
        {
            try { ForcefieldGates.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[ForcefieldGates] StartLevel " +
                    "postfix failed: " + ex.ToString());
            }
        }
    }

    // Observe pass pickups without touching stock pickup
    // behaviour: prefix only notes identity, always runs stock.
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class ForcefieldGates_Item_OnTriggerEnter
    {
        static void Prefix(Item __instance)
        {
            try
            {
                if (__instance != null &&
                    __instance.m_type == ItemType.KEY_SECURITY &&
                    __instance.transform != null)
                    ForcefieldGates.NotePassPickup(
                        __instance.transform.position);
            }
            catch (Exception ex)
            {
                Debug.Log("[ForcefieldGates] pass note " +
                    "failed: " + ex.Message);
            }
        }
    }
}
