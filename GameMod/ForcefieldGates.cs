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
            public bool Warned;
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

        // Pass identity is the leading security code
        // (Dec 15 2026, L2 flight-2 defect 10 -- PROVEN root
        // cause): sidecar pass_owners are script owner names
        // ("G-1MinimumSecurity") while owned passes are
        // pickup d3_names ("G-1 Security Pass"), so the old
        // exact-string Contains never matched and no pass
        // gate ever dropped. Normalize both sides to the
        // [A-Z]-[0-9] code; names without a code fall back
        // to their trimmed upper-case form.
        internal static string PassCode(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            for (int i = 0; i + 2 < name.Length; i++)
            {
                char a = name[i];
                if (a >= 'A' && a <= 'Z' && name[i + 1] == '-' &&
                    name[i + 2] >= '0' && name[i + 2] <= '9')
                    return name.Substring(i, 3);
            }
            return name.Trim().ToUpperInvariant();
        }

        // Pure pass-gate decision (offline-verifier driven):
        // drop when the player is within radius and owns any
        // pass the D3 script accepts for this portal,
        // compared by security code (see PassCode).
        internal static bool PassGateShouldDrop(
            string[] passOwners, ICollection<string> owned,
            float playerDist, float radius)
        {
            if (passOwners == null || owned == null)
                return false;
            if (playerDist > radius)
                return false;
            foreach (string owner in passOwners)
            {
                string code = PassCode(owner);
                if (code.Length == 0)
                    continue;
                foreach (string have in owned)
                    if (PassCode(have) == code)
                        return true;
            }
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
            if (data.Forcefields.Count == 0)
            {
                Debug.Log(kTag + " no forcefield records;" +
                    " stock wiring stands.");
                return;
            }
            s_data = data;
            DeriveOwnedPasses(data);
            // Scale EVERY field to its portal first (Dec 15
            // 2026 defect 6: stock prop is door-sized, the
            // Supply Hangar portal is 14.3x6.1 m -- Jason
            // flew around the sides). Stock-wired kinds
            // (switch/destroy_count/timer/none) get scaled
            // too; only pass/trigger/initial_down become
            // gates below.
            ScaleAllFields(data);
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
            if (s_active || s_gates.Count > 0)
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

        // Scale each scene Forcefield so its visible plane
        // covers the whole D3 portal (sidecar width/height
        // from the portal face geometry). Self-calibrating:
        // measure current renderer bounds projected on the
        // field's own right/up axes, scale local x/y by
        // target/current -- no hardcoded prefab size, works
        // for any stock prop. Records without dimensions
        // (old sidecars) are left exactly as-is.
        private static void ScaleAllFields(
            D3Sidecar.SidecarData data)
        {
            Forcefield[] scene =
                UnityEngine.Object.FindObjectsOfType<Forcefield>();
            var used = new HashSet<GameObject>();
            foreach (var rec in data.Forcefields)
            {
                if (rec.WidthM <= 0.1f || rec.HeightM <= 0.1f)
                    continue;
                GameObject best = null;
                float bestDist = float.MaxValue;
                foreach (Forcefield ff in scene)
                {
                    if (ff == null || ff.gameObject == null ||
                        used.Contains(ff.gameObject))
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
                    Debug.Log(kTag + " WARNING: scale: field" +
                        " at " + rec.Pos + " (" +
                        (rec.Room ?? "?") +
                        ") unmatched (nearest " +
                        bestDist.ToString("0.00") + " m).");
                    continue;
                }
                used.Add(best);
                try
                {
                    ScaleField(best, rec.WidthM, rec.HeightM,
                        rec.Room);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " scale failed at " +
                        rec.Pos + ": " + ex.Message);
                }
            }
        }

        private static void ScaleField(GameObject go,
            float targetW, float targetH, string room)
        {
            Renderer[] rends =
                go.GetComponentsInChildren<Renderer>(true);
            if (rends.Length == 0)
                return;
            Bounds b = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++)
                b.Encapsulate(rends[i].bounds);
            Vector3 right = go.transform.right;
            Vector3 up = go.transform.up;
            // Project AABB extents on the field axes.
            float curW = 0f, curH = 0f;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.center + new Vector3(
                    (i & 1) == 0 ? -b.extents.x : b.extents.x,
                    (i & 2) == 0 ? -b.extents.y : b.extents.y,
                    (i & 4) == 0 ? -b.extents.z : b.extents.z);
                Vector3 rel = corner - go.transform.position;
                curW = Math.Max(curW,
                    Math.Abs(Vector3.Dot(rel, right)) * 2f);
                curH = Math.Max(curH,
                    Math.Abs(Vector3.Dot(rel, up)) * 2f);
            }
            if (curW < 0.05f || curH < 0.05f)
                return;
            float sx = Mathf.Clamp(targetW / curW, 0.2f, 8f);
            float sy = Mathf.Clamp(targetH / curH, 0.2f, 8f);
            Vector3 ls = go.transform.localScale;
            go.transform.localScale = new Vector3(
                ls.x * sx, ls.y * sy, ls.z);
            Debug.Log(kTag + " scaled field " + (room ?? "?") +
                " at " + go.transform.position + ": " +
                curW.ToString("0.0") + "x" +
                curH.ToString("0.0") + " -> " +
                targetW.ToString("0.0") + "x" +
                targetH.ToString("0.0") + " m (x" +
                sx.ToString("0.00") + "/x" +
                sy.ToString("0.00") + ")");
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

        private static void Hud(string msg)
        {
            try
            {
                GameplayManager.AddHUDMessage(msg, -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " HUD failed: " + ex.Message);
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
                    if (dist > kPassRadius + 3f)
                        gate.Warned = false;
                    if (PassGateShouldDrop(rec.PassOwners,
                            s_ownedPasses, dist, kPassRadius))
                    {
                        SetField(gate, false,
                            "pass proximity+possession");
                        gate.Done = true;
                        Hud("SECURITY PASS ACCEPTED");
                    }
                    else if (dist <= kPassRadius &&
                             !gate.Warned)
                    {
                        // Feedback Jason asked for (defect
                        // 10): say what the checkpoint wants
                        // instead of silently doing nothing.
                        // Wrong-pass D3 script branches
                        // (alarm/matcen) remain unwired --
                        // named in the report; HUD + log is
                        // the shipped slice.
                        gate.Warned = true;
                        string need = "";
                        if (rec.PassOwners != null)
                            foreach (string o in rec.PassOwners)
                            {
                                string c = PassCode(o);
                                if (c.Length > 0)
                                    need += (need.Length > 0
                                        ? " / " : "") + c;
                            }
                        string msg = s_ownedPasses.Count > 0
                            ? "WRONG SECURITY PASS - NEEDS " +
                              need
                            : "SECURITY PASS REQUIRED - " +
                              need;
                        Hud(msg);
                        Debug.Log(kTag + " pass gate " +
                            (rec.Room ?? "?") + ": " + msg +
                            " owned=" + string.Join(",",
                                new List<string>(
                                    s_ownedPasses).ToArray()));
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
