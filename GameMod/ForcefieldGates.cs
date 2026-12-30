using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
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
            // Dec 26: v2-restore initial_down with no
            // recorded state -- reconcile from stock
            // m_active until this time.
            public float RestoreCheckUntil;
            // Dec 29 anti-trap: script raise delayed
            // while the player is inside this gate's
            // room slab (between its two portal faces).
            public bool PendingRaise;
        }
        private static Dictionary<string, string>
            s_pendingRecorded;
        // Dec 27 L6 flight2: portal renders arriving
        // before gates exist (level-start script 28
        // BPuzz1 DOWN, Priest init) queue + replay
        // after MatchGates; recorded save state wins.
        private class PendingRender
        {
            public string Room;
            public int Portal;
            public bool Up;
        }
        private static readonly List<PendingRender>
            s_pendingRenders = new List<PendingRender>();
        private static bool s_gatesBuilt;
        internal static void ClearPendingPortalRenders()
        {
            s_pendingRenders.Clear();
            s_portalToggleState.Clear();
            s_gatesBuilt = false;
        }
        // Pure (verifier): alias identity match.
        internal static bool AliasMatches(
            string room, int portal, string[] aliases,
            string wantRoom, int wantPortal)
        {
            if (wantRoom == null) return false;
            if (portal == wantPortal && room != null
                && (room == wantRoom
                    || room.StartsWith(wantRoom)
                    || wantRoom.StartsWith(room)))
                return true;
            if (aliases != null)
                foreach (string a in aliases)
                {
                    if (a == null) continue;
                    int bar = a.LastIndexOf('|');
                    if (bar <= 0) continue;
                    int ap;
                    if (!int.TryParse(
                            a.Substring(bar + 1), out ap)
                        || ap != wantPortal)
                        continue;
                    string ar = a.Substring(0, bar);
                    if (ar == wantRoom
                        || ar.StartsWith(wantRoom)
                        || wantRoom.StartsWith(ar))
                        return true;
                }
            return false;
        }
        internal static bool IsScriptKind(string kind)
        {
            return kind == "script";
        }

        // ---- Dec 29 2026 shape + anti-trap (pure) ----
        // Polygon area / bbox area in the field plane.
        // Square field = 1.0; hexagonal hoop ~0.83,
        // cut-corner D3 portals 0.71-0.96 (census: 92 of
        // 126 openings non-rectangular, all 15 levels).
        internal static float PolyAreaRatio(
            Vector3[] poly, Vector3 normal)
        {
            if (poly == null || poly.Length < 3)
                return 0f;
            Vector3 n = normal.normalized;
            Vector3 up = Vector3.up -
                n * Vector3.Dot(Vector3.up, n);
            if (up.sqrMagnitude < 1e-6f)
                up = Vector3.forward -
                    n * Vector3.Dot(Vector3.forward, n);
            up.Normalize();
            Vector3 right = Vector3.Cross(up, n);
            float area = 0f;
            float minW = float.MaxValue, maxW = float.MinValue;
            float minH = float.MaxValue, maxH = float.MinValue;
            for (int i = 0; i < poly.Length; i++)
            {
                Vector3 a = poly[i];
                Vector3 b = poly[(i + 1) % poly.Length];
                float aw = Vector3.Dot(a, right);
                float ah = Vector3.Dot(a, up);
                float bw = Vector3.Dot(b, right);
                float bh = Vector3.Dot(b, up);
                area += aw * bh - bw * ah;
                if (aw < minW) minW = aw;
                if (aw > maxW) maxW = aw;
                if (ah < minH) minH = ah;
                if (ah > maxH) maxH = ah;
            }
            float bbox = (maxW - minW) * (maxH - minH);
            return bbox <= 0f ? 0f
                : Math.Abs(area) * 0.5f / bbox;
        }

        // Player between a room's two portal faces: on
        // the inner side of both face planes (face
        // normals point out of the room) and laterally
        // within radius of the face-centre axis.
        internal static bool PlayerInsideSlab(
            Vector3 player, Vector3 aPos, Vector3 aNormal,
            Vector3 bPos, Vector3 bNormal, float radius)
        {
            if (Vector3.Dot(player - aPos,
                    aNormal.normalized) > 0.5f)
                return false;
            if (Vector3.Dot(player - bPos,
                    bNormal.normalized) > 0.5f)
                return false;
            Vector3 ab = bPos - aPos;
            float len2 = ab.sqrMagnitude;
            float t = len2 <= 0f ? 0f : Mathf.Clamp01(
                Vector3.Dot(player - aPos, ab) / len2);
            Vector3 q = aPos + ab * t;
            return Vector3.Distance(player, q) <= radius;
        }

        internal static bool ShouldDelayRaise(
            string kind, bool playerInside)
        {
            return kind == "script" && playerInside;
        }

        // Sealed between sequence fields: up fields on
        // opposite sides within range and no down field
        // within range to escape through. Jason Dec 29:
        // timer expire raised BPuzz5 ahead while BPuzz4
        // stood up behind; D3 ejects (aFadeAndMovePlayer,
        // now consumed) and this is the safety net for
        // any seal path D3's room guard misses.
        internal static bool IsSealedBetween(
            Vector3 player, Vector3[] upPos,
            Vector3[] downPos, float range)
        {
            if (upPos == null || upPos.Length < 2)
                return false;
            if (downPos != null)
                foreach (Vector3 d in downPos)
                    if (Vector3.Distance(player, d) <= range)
                        return false;
            for (int i = 0; i < upPos.Length; i++)
            {
                Vector3 di = upPos[i] - player;
                if (di.magnitude > range ||
                    di.magnitude < 0.01f)
                    continue;
                di.Normalize();
                for (int j = i + 1; j < upPos.Length; j++)
                {
                    Vector3 dj = upPos[j] - player;
                    if (dj.magnitude > range ||
                        dj.magnitude < 0.01f)
                        continue;
                    dj.Normalize();
                    if (Vector3.Dot(di, dj) < -0.5f)
                        return true;
                }
            }
            return false;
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
        internal static int StateRevision;

        // True when an active kind=="pass" forcefield near pos accepts a
        // security pass the player ALREADY holds (so Pass 1 BFS lets
        // GuideBot lead the player through to open it).
        internal static bool IsPassOwnedForcefieldAt(Vector3 pos, float radius = 3.5f)
        {
            if (!s_active || s_gates.Count == 0 || s_ownedPasses.Count == 0)
                return false;
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec == null || gate.Rec.Kind != "pass" ||
                    gate.Rec.PassOwners == null)
                    continue;
                if (Vector3.Distance(gate.Rec.Pos, pos) <= radius &&
                    PassGateShouldDrop(gate.Rec.PassOwners, s_ownedPasses, 0f, 1f))
                    return true;
            }
            return false;
        }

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

        // Pass possession by security code (Dec 18 2026
        // scripted-lighting EVT_USE route): the checkpoint
        // screen consumer asks whether the player owns the
        // pass a Dallas EVT_USE script is attached to.
        internal static bool OwnsPassCode(string code)
        {
            if (string.IsNullOrEmpty(code))
                return false;
            foreach (string have in s_ownedPasses)
                if (PassCode(have) == code)
                    return true;
            return false;
        }

        // Pass-gate census for one security code (Dec 20
        // HUD key strip): how many pass gates accept this
        // code and how many have already dropped. total=0
        // when no gate accepts it (L1/L3 keys, X-1 old
        // pass) -- the key then stays valid all level.
        internal static void PassGateCounts(string code,
            out int total, out int done)
        {
            total = 0;
            done = 0;
            if (string.IsNullOrEmpty(code))
                return;
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec == null || gate.Rec.Kind != "pass" ||
                    gate.Rec.PassOwners == null)
                    continue;
                foreach (string owner in gate.Rec.PassOwners)
                {
                    if (PassCode(owner) == code)
                    {
                        total++;
                        if (gate.Done) done++;
                        break;
                    }
                }
            }
        }

        // Pure (verifier): stable gate identity.
        internal static string GateKey(string room,
            int portal, float x, float y, float z)
        {
            return (room ?? "?") + "|" + portal + "|" +
                x.ToString("0.0") + "," +
                y.ToString("0.0") + "," +
                z.ToString("0.0");
        }
        // Pure (verifier) Dec 26 S1: initial_down action
        // at StartLevel. 0=down, 1=up, 2=leave+reconcile
        // from stock m_active (v2 restore, no recorded
        // state: stomping down lost a raised field;
        // stock PropBase m_active is the only witness
        // in old saves). Recorded state always wins.
        internal static int InitialDownAction(
            bool v2Restore, bool hasRecorded,
            bool recordedUp)
        {
            if (hasRecorded) return recordedUp ? 1 : 0;
            if (v2Restore) return 2;
            return 0;
        }
        // Recorded gate state for store_text ffgate
        // lines: key -> "up,done".
        internal static Dictionary<string, string>
            ExportRecorded()
        {
            var outDict = new Dictionary<string, string>();
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec == null || gate.Go == null)
                    continue;
                string key = GateKey(gate.Rec.Room,
                    gate.Rec.Portal, gate.Rec.Pos.x,
                    gate.Rec.Pos.y, gate.Rec.Pos.z);
                outDict[key] =
                    (gate.Go.activeSelf ? "1" : "0") + "," +
                    (gate.Done ? "1" : "0");
            }
            return outDict;
        }
        // Dec 28 unit2 S5: explicit forcefield phase
        // section (same up/done truth as store_text
        // ffgate lines; section wins last, checkpoint
        // assertable). Script/timer/permanent-alias
        // gates included via ExportRecorded.
        internal static JObject SnapshotJson()
        {
            try
            {
                Dictionary<string, string> rec =
                    ExportRecorded();
                if (rec.Count == 0) return null;
                var o = new JObject();
                var gates = new JObject();
                foreach (KeyValuePair<string, string> kv
                         in rec)
                    gates[kv.Key] = kv.Value;
                o["forcefields"] = gates;
                return o;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }
        internal static void RestoreJson(JObject o,
            out int restored, out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) { degraded = 1; return; }
            try
            {
                JObject gates = o["forcefields"]
                    as JObject;
                if (gates == null) return;
                var rec =
                    new Dictionary<string, string>();
                foreach (JProperty prop in gates
                             .Properties())
                    rec[prop.Name] =
                        prop.Value.ToString();
                if (rec.Count == 0) return;
                RestoreRecorded(rec);
                restored = Math.Min(rec.Count,
                    s_gates.Count);
                degraded = rec.Count - restored;
                if (degraded < 0) degraded = 0;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded++;
            }
        }
        internal static void ClearPendingRecorded()
        {
            s_pendingRecorded = null;
        }
        internal static void RestoreRecorded(
            Dictionary<string, string> recorded)
        {
            if (recorded == null || recorded.Count == 0)
                return;
            s_pendingRecorded =
                new Dictionary<string, string>(recorded);
            if (s_gates.Count > 0)
                ApplyRecorded("restore-reapply");
        }
        private static int ApplyRecorded(string why)
        {
            if (s_pendingRecorded == null) return 0;
            int applied = 0;
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec == null || gate.Go == null)
                    continue;
                string key = GateKey(gate.Rec.Room,
                    gate.Rec.Portal, gate.Rec.Pos.x,
                    gate.Rec.Pos.y, gate.Rec.Pos.z);
                string val;
                if (!s_pendingRecorded.TryGetValue(key,
                        out val) || val == null)
                {
                    // Old saves keyed by alias room.
                    val = null;
                    if (gate.Rec.Aliases != null)
                        foreach (string a in
                                 gate.Rec.Aliases)
                        {
                            int bar = a == null ? -1
                                : a.LastIndexOf('|');
                            if (bar <= 0) continue;
                            string ak = GateKey(
                                a.Substring(0, bar),
                                gate.Rec.Portal,
                                gate.Rec.Pos.x,
                                gate.Rec.Pos.y,
                                gate.Rec.Pos.z);
                            if (s_pendingRecorded
                                    .TryGetValue(ak, out val)
                                && val != null)
                                break;
                            val = null;
                        }
                    if (val == null)
                        continue;
                }
                string[] parts = val.Split(',');
                bool up = parts.Length > 0 &&
                          parts[0] == "1";
                gate.Done = parts.Length > 1 &&
                            parts[1] == "1";
                gate.RestoreCheckUntil = 0f;
                SetField(gate, up,
                    "recorded gate state (" + why + ")");
                applied++;
            }
            if (applied > 0)
                Debug.Log(kTag + " [D3Reconcile] " +
                    "forcefields restored=" + applied +
                    " degraded=" +
                    (s_pendingRecorded.Count - applied) +
                    " (" + why + ").");
            return applied;
        }

        internal static void StartLevel()
        {
            StateRevision++;
            s_active = false;
            s_gatesBuilt = false;
            s_data = null;
            s_gates.Clear();
            s_ownedPasses.Clear();
            s_trappedSince = -1f;
            s_rescueCooldownUntil = 0f;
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
            RefreshSegments();
            MatchGates(data);
            s_gatesBuilt = true;
            // Initial state from EVT_LEVELSTART events
            // on every kind (script BPuzz1 DOWN, Priest
            // DOWN via queued render below), then replay
            // queued pre-Start renders, then recorded
            // save state wins over both.
            foreach (Gate gate in s_gates)
            {
                if (gate.Go == null) continue;
                if (gate.Rec.InitialDown
                    && gate.Rec.Kind != "initial_down")
                    SetField(gate, false,
                        "initial_state down");
                else if (gate.Rec.InitialUp)
                    SetField(gate, true,
                        "initial_state up");
            }
            ReplayPendingRenders();
            // Dec 26 S1: recorded gate state wins; on a
            // v2 restore with no recorded state an
            // initial_down field is NOT stomped (a field
            // raised mid-level dropped on every reload)
            // -- reconcile from stock m_active in Tick.
            int recordedApplied =
                ApplyRecorded("startlevel");
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec.Kind != "initial_down" ||
                    gate.Go == null)
                    continue;
                string key = GateKey(gate.Rec.Room,
                    gate.Rec.Portal, gate.Rec.Pos.x,
                    gate.Rec.Pos.y, gate.Rec.Pos.z);
                bool hasRec = s_pendingRecorded != null &&
                    s_pendingRecorded.ContainsKey(key);
                int action = InitialDownAction(
                    ScriptState.V2RestoreThisLevel,
                    hasRec, gate.Go.activeSelf);
                if (action == 0)
                    SetField(gate, false,
                        "initial_down at StartLevel");
                else if (action == 2)
                {
                    gate.RestoreCheckUntil =
                        Time.time + 5f;
                    Debug.Log(kTag + " initial_down " +
                        (gate.Rec.Room ?? "?") +
                        " v2-restore no recorded state; " +
                        "not stomped, reconciling from " +
                        "stock m_active (activeSelf=" +
                        gate.Go.activeSelf + ").");
                }
            }
            if (recordedApplied > 0)
                s_pendingRecorded = null;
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

        // Returns the sidecar pass name at pos, or null.
        // Dec 17 2026 evening (L2 flight 14:37-15:20 CT):
        // D3 passes ride stock KEY_SECURITY items, but
        // stock AddKey caps at the level's unlock levels
        // (LEVEL1/2/3) -- the 4th pass (Y-1) logged
        // "Player already has all the keys for this level"
        // x7 and its item was never destroyed, so it sat
        // visible and ungrabbable forever even though the
        // pass was recorded collected here. The postfix
        // below removes a recorded pass item stock left
        // behind; passes stock did destroy are untouched.
        internal static string NotePassPickup(Vector3 pos)
        {
            if (!s_active || s_data == null)
                return null;
            foreach (var rec in s_data.Pickups)
            {
                if (rec.Role != "security_key" ||
                    string.IsNullOrEmpty(rec.D3Name))
                    continue;
                if (Vector3.Distance(pos, rec.Pos) <= 2.0f)
                {
                    if (s_ownedPasses.Add(rec.D3Name))
                    {
                        StateRevision++;
                        Debug.Log(kTag + " pass collected: " +
                            rec.D3Name);
                    }
                    return rec.D3Name;
                }
            }
            return null;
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
                    if (rec.Poly != null &&
                        rec.Poly.Length >= 3)
                        ClipFieldToPoly(best, rec);
                    else
                    {
                        // Old sidecar: square bbox field,
                        // named so a stale sidecar is
                        // visible in the log, not silent.
                        Debug.Log(kTag + " WARNING: field " +
                            (rec.Room ?? "?") + " at " +
                            rec.Pos + " has no poly; " +
                            "square bbox fallback.");
                        ScaleField(best, rec.WidthM,
                            rec.HeightM, rec.Room, rec.Pos);
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " scale failed at " +
                        rec.Pos + ": " + ex.Message);
                }
            }
        }

        // Projected in-plane extents of the field's renderers
        // on its own right/up axes, from each renderer's LOCAL
        // mesh bounds corners transformed to world (Dec 16
        // 2026 Track C). The old measure projected the world
        // AABB corners: for a field whose plane is rotated off
        // the world axes the AABB is fatter than the plane, so
        // curW/curH read large and the field under-scaled --
        // a rectangle short of the portal edges. Mesh bounds
        // are exact for the plane whatever its rotation.
        // Falls back to world-bounds corners for a renderer
        // with no MeshFilter (old behaviour for that part).
        private static bool MeasureField(GameObject go,
            Vector3 right, Vector3 up,
            out float minW, out float maxW,
            out float minH, out float maxH)
        {
            minW = minH = float.MaxValue;
            maxW = maxH = float.MinValue;
            Renderer[] rends =
                go.GetComponentsInChildren<Renderer>(true);
            bool any = false;
            foreach (Renderer rend in rends)
            {
                if (rend == null)
                    continue;
                MeshFilter mf =
                    rend.GetComponent<MeshFilter>();
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner;
                    if (mf != null && mf.sharedMesh != null)
                    {
                        Bounds lb = mf.sharedMesh.bounds;
                        corner = rend.transform.TransformPoint(
                            lb.center + new Vector3(
                                (i & 1) == 0 ? -lb.extents.x
                                             : lb.extents.x,
                                (i & 2) == 0 ? -lb.extents.y
                                             : lb.extents.y,
                                (i & 4) == 0 ? -lb.extents.z
                                             : lb.extents.z));
                    }
                    else
                    {
                        Bounds b = rend.bounds;
                        corner = b.center + new Vector3(
                            (i & 1) == 0 ? -b.extents.x
                                         : b.extents.x,
                            (i & 2) == 0 ? -b.extents.y
                                         : b.extents.y,
                            (i & 4) == 0 ? -b.extents.z
                                         : b.extents.z);
                    }
                    float w = Vector3.Dot(corner, right);
                    float h = Vector3.Dot(corner, up);
                    if (w < minW) minW = w;
                    if (w > maxW) maxW = w;
                    if (h < minH) minH = h;
                    if (h > maxH) maxH = h;
                    any = true;
                }
            }
            return any;
        }

        private static void ScaleField(GameObject go,
            float targetW, float targetH, string room,
            Vector3 targetCentre)
        {
            Vector3 right = go.transform.right;
            Vector3 up = go.transform.up;
            float minW, maxW, minH, maxH;
            if (!MeasureField(go, right, up,
                    out minW, out maxW, out minH, out maxH))
                return;
            float curW = maxW - minW;
            float curH = maxH - minH;
            if (curW < 0.05f || curH < 0.05f)
                return;
            float rawSx = targetW / curW;
            float rawSy = targetH / curH;
            float sx = Mathf.Clamp(rawSx, 0.2f, 8f);
            float sy = Mathf.Clamp(rawSy, 0.2f, 8f);
            if (sx != rawSx || sy != rawSy)
                Debug.Log(kTag + " WARNING: scale clamp at " +
                    go.transform.position + " (" +
                    (room ?? "?") + "): wanted x" +
                    rawSx.ToString("0.00") + "/x" +
                    rawSy.ToString("0.00") + " clamped to x" +
                    sx.ToString("0.00") + "/x" +
                    sy.ToString("0.00") +
                    " -- field will NOT cover the portal.");
            Vector3 ls = go.transform.localScale;
            go.transform.localScale = new Vector3(
                ls.x * sx, ls.y * sy, ls.z);
            // Recentre on the portal (Dec 16 2026 Track C):
            // scaling about the prop origin leaves the plane
            // shifted whenever the renderer centre is offset
            // from the origin, opening a gap on one side.
            // Shift in-plane so the measured bounds centre
            // lands on the sidecar portal centre; depth along
            // the normal is untouched.
            float fMinW, fMaxW, fMinH, fMaxH;
            string finalNote = "";
            if (MeasureField(go, right, up,
                    out fMinW, out fMaxW, out fMinH, out fMaxH))
            {
                float shiftW = Vector3.Dot(targetCentre, right)
                    - (fMinW + fMaxW) * 0.5f;
                float shiftH = Vector3.Dot(targetCentre, up)
                    - (fMinH + fMaxH) * 0.5f;
                if (Math.Abs(shiftW) > 0.001f ||
                    Math.Abs(shiftH) > 0.001f)
                    go.transform.position +=
                        right * shiftW + up * shiftH;
                finalNote = " final " +
                    (fMaxW - fMinW).ToString("0.00") + "x" +
                    (fMaxH - fMinH).ToString("0.00") +
                    " m centreShift " +
                    shiftW.ToString("+0.00;-0.00") + "/" +
                    shiftH.ToString("+0.00;-0.00") + " m";
            }
            Debug.Log(kTag + " scaled field " + (room ?? "?") +
                " at " + go.transform.position + ": " +
                curW.ToString("0.0") + "x" +
                curH.ToString("0.0") + " -> " +
                targetW.ToString("0.0") + "x" +
                targetH.ToString("0.0") + " m (x" +
                sx.ToString("0.00") + "/x" +
                sy.ToString("0.00") + ")" + finalNote);
        }

        // Dec 29 2026 shape fix: build the field mesh
        // from the exact D3 portal polygon instead of
        // scaling the stock square prop to the portal
        // bbox (hexagonal Builders hoops got a square
        // field sticking out past the hoop edges, Jason
        // L6 flight; census 92/126 openings across all
        // 15 levels are non-rectangular). Visual = fan
        // over the polygon hull (both windings); collider
        // = closed prism extruded along the normal, so
        // collision matches the visual shape too.
        private static Vector3[] HullOfPoly(
            Vector3[] poly, Vector3 normal)
        {
            Vector3 n = normal.normalized;
            Vector3 up = Vector3.up -
                n * Vector3.Dot(Vector3.up, n);
            if (up.sqrMagnitude < 1e-6f)
                up = Vector3.forward -
                    n * Vector3.Dot(Vector3.forward, n);
            up.Normalize();
            Vector3 right = Vector3.Cross(up, n);
            var pts = new List<Vector3>(poly);
            pts.Sort((a, b) =>
            {
                float aw = Vector3.Dot(a, right);
                float bw = Vector3.Dot(b, right);
                if (Math.Abs(aw - bw) > 1e-4f)
                    return aw.CompareTo(bw);
                return Vector3.Dot(a, up).CompareTo(
                    Vector3.Dot(b, up));
            });
            var uniq = new List<Vector3>();
            foreach (Vector3 pt in pts)
                if (uniq.Count == 0 ||
                    Vector3.Distance(uniq[uniq.Count - 1],
                        pt) > 1e-4f)
                    uniq.Add(pt);
            if (uniq.Count <= 2)
                return uniq.ToArray();
            Func<Vector3, Vector3, Vector3, float> cr =
                (o, a, b) =>
                {
                    float ow = Vector3.Dot(o, right);
                    float oh = Vector3.Dot(o, up);
                    return (Vector3.Dot(a, right) - ow) *
                           (Vector3.Dot(b, up) - oh) -
                           (Vector3.Dot(a, up) - oh) *
                           (Vector3.Dot(b, right) - ow);
                };
            var lower = new List<Vector3>();
            foreach (Vector3 pt in uniq)
            {
                while (lower.Count >= 2 &&
                    cr(lower[lower.Count - 2],
                       lower[lower.Count - 1], pt) <= 1e-9f)
                    lower.RemoveAt(lower.Count - 1);
                lower.Add(pt);
            }
            var upper = new List<Vector3>();
            for (int i = uniq.Count - 1; i >= 0; i--)
            {
                Vector3 pt = uniq[i];
                while (upper.Count >= 2 &&
                    cr(upper[upper.Count - 2],
                       upper[upper.Count - 1], pt) <= 1e-9f)
                    upper.RemoveAt(upper.Count - 1);
                upper.Add(pt);
            }
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            lower.AddRange(upper);
            return lower.ToArray();
        }

        private static void ClipFieldToPoly(
            GameObject go, D3Sidecar.ForcefieldRecord rec)
        {
            Vector3 normal = rec.HasNormal
                ? rec.Normal : go.transform.forward;
            Vector3[] hull = HullOfPoly(rec.Poly, normal);
            if (hull.Length < 3)
                throw new InvalidOperationException(
                    "poly hull < 3 verts");
            // World-space polygon mesh: parent scale reset
            // so local verts are exact world offsets.
            go.transform.localScale = Vector3.one;
            go.transform.position = rec.Pos;
            Forcefield ff = go.GetComponent<Forcefield>();
            Renderer glow = ff != null
                ? ff.m_glow_mesh_renderer : null;
            if (glow == null)
            {
                Renderer[] rends =
                    go.GetComponentsInChildren<Renderer>(true);
                if (rends.Length > 0) glow = rends[0];
            }
            if (glow == null)
                throw new InvalidOperationException(
                    "no renderer to clip");
            // Any other renderer is stock square dressing
            // (frame/plane); hide it, name it in the log.
            foreach (Renderer rend in
                go.GetComponentsInChildren<Renderer>(true))
            {
                if (rend != glow && rend.enabled)
                {
                    rend.enabled = false;
                    Debug.Log(kTag + " shape " +
                        (rec.Room ?? "?") +
                        ": hid stock renderer " +
                        rend.gameObject.name + ".");
                }
            }
            Transform gt = glow.transform;
            var verts = new Vector3[hull.Length];
            var uvs = new Vector2[hull.Length];
            var norms = new Vector3[hull.Length];
            Vector3 localNormal =
                gt.InverseTransformDirection(normal)
                    .normalized;
            // UV from bbox in field plane (texture stretch
            // matches the old scaled-square look).
            Vector3 up = Vector3.up -
                normal * Vector3.Dot(Vector3.up, normal);
            if (up.sqrMagnitude < 1e-6f)
                up = Vector3.forward - normal *
                    Vector3.Dot(Vector3.forward, normal);
            up.Normalize();
            Vector3 right = Vector3.Cross(up, normal);
            float minW = float.MaxValue, maxW = float.MinValue;
            float minH = float.MaxValue, maxH = float.MinValue;
            foreach (Vector3 pt in hull)
            {
                float w = Vector3.Dot(pt, right);
                float h = Vector3.Dot(pt, up);
                if (w < minW) minW = w;
                if (w > maxW) maxW = w;
                if (h < minH) minH = h;
                if (h > maxH) maxH = h;
            }
            for (int i = 0; i < hull.Length; i++)
            {
                verts[i] = gt.InverseTransformPoint(hull[i]);
                norms[i] = localNormal;
                uvs[i] = new Vector2(
                    (Vector3.Dot(hull[i], right) - minW) /
                        Math.Max(0.01f, maxW - minW),
                    (Vector3.Dot(hull[i], up) - minH) /
                        Math.Max(0.01f, maxH - minH));
            }
            var tris = new List<int>();
            for (int i = 1; i + 1 < hull.Length; i++)
            {
                tris.Add(0); tris.Add(i); tris.Add(i + 1);
                tris.Add(0); tris.Add(i + 1); tris.Add(i);
            }
            Mesh mesh = new Mesh();
            mesh.name = "D3ForcefieldPoly_" +
                (rec.Room ?? "field");
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.normals = norms;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            MeshFilter mf = glow.GetComponent<MeshFilter>();
            if (mf == null)
                mf = glow.gameObject.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            // Collider prism on the object that held the
            // stock collider (collision events keep their
            // route to Forcefield.OnCollisionEnter).
            Collider[] cols =
                go.GetComponentsInChildren<Collider>(true);
            GameObject colGo = cols.Length > 0
                ? cols[0].gameObject : go;
            foreach (Collider col in cols)
                col.enabled = false;
            int nv = hull.Length;
            var pv = new Vector3[nv * 2];
            for (int i = 0; i < nv; i++)
            {
                pv[i] = colGo.transform.InverseTransformPoint(
                    hull[i] - normal * 0.15f);
                pv[i + nv] =
                    colGo.transform.InverseTransformPoint(
                        hull[i] + normal * 0.15f);
            }
            var pt2 = new List<int>();
            for (int i = 1; i + 1 < nv; i++)
            {
                pt2.Add(0); pt2.Add(i + 1); pt2.Add(i);
                pt2.Add(nv); pt2.Add(nv + i);
                pt2.Add(nv + i + 1);
            }
            for (int i = 0; i < nv; i++)
            {
                int j = (i + 1) % nv;
                pt2.Add(i); pt2.Add(j); pt2.Add(nv + j);
                pt2.Add(i); pt2.Add(nv + j); pt2.Add(nv + i);
            }
            Mesh prism = new Mesh();
            prism.name = mesh.name + "_prism";
            prism.vertices = pv;
            prism.triangles = pt2.ToArray();
            prism.RecalculateBounds();
            MeshCollider mc =
                colGo.AddComponent<MeshCollider>();
            mc.sharedMesh = prism;
            mc.convex = false;
            Debug.Log(kTag + " shape field " +
                (rec.Room ?? "?") + " portal " + rec.Portal +
                " at " + rec.Pos + ": poly verts=" +
                hull.Length + " areaRatio=" +
                PolyAreaRatio(hull, normal)
                    .ToString("0.000") +
                " (1.000 = square) collider=prism.");
        }

        private static void MatchGates(
            D3Sidecar.SidecarData data)
        {
            Forcefield[] scene =
                UnityEngine.Object.FindObjectsOfType<Forcefield>();
            foreach (var rec in data.Forcefields)
            {
                if (rec.Kind != "pass" && rec.Kind != "trigger" &&
                    rec.Kind != "initial_down" &&
                    rec.Kind != "timer" &&
                    rec.Kind != "script" &&
                    !(rec.Kind == "permanent"
                      && rec.Aliases != null
                      && rec.Aliases.Length > 0))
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

        private static bool PlayerPos(out Vector3 pos)
        {
            pos = Vector3.zero;
            Player player = GameManager.m_local_player;
            if (player == null ||
                player.c_player_ship == null)
                return false;
            pos = player.c_player_ship.transform.position;
            return true;
        }

        // Anti-trap (Dec 29): is the player inside the
        // slab between this gate's room pair faces?
        private static bool PlayerInsideGateSlab(Gate gate)
        {
            Vector3 ppos;
            if (!PlayerPos(out ppos))
                return false;
            foreach (Gate other in s_gates)
            {
                if (other == gate ||
                    other.Rec.Room == null ||
                    other.Rec.Room != gate.Rec.Room)
                    continue;
                float radius = Math.Max(
                    gate.Rec.WidthM, gate.Rec.HeightM) * 0.75f;
                if (radius < 2f) radius = 2f;
                Vector3 na = gate.Rec.HasNormal
                    ? gate.Rec.Normal
                    : gate.Go.transform.forward;
                Vector3 nb = other.Rec.HasNormal
                    ? other.Rec.Normal
                    : other.Go.transform.forward;
                return PlayerInsideSlab(ppos,
                    gate.Rec.Pos, na,
                    other.Rec.Pos, nb, radius);
            }
            return false;
        }

        // Wave D hangar timer pure gate rule.
        internal static bool TimerGateKeepsDriver(
            string kind, bool done)
        {
            return kind == "timer" && !done;
        }

        private static void SetField(Gate gate, bool up,
                                     string why)
        {
            if (gate.Go == null)
                return;
            // Never seal the player inside a sequence
            // hoop: a script raise while the player is
            // between the pair faces waits until Tick
            // sees the player clear (Dec 29 trap).
            if (up && why != null &&
                why.IndexOf("aPortalRenderSet") >= 0 &&
                ShouldDelayRaise(gate.Rec.Kind,
                    PlayerInsideGateSlab(gate)))
            {
                gate.PendingRaise = true;
                Debug.Log(kTag + " field " +
                    (gate.Rec.Room ?? "?") +
                    " raise DELAYED: player inside hoop" +
                    " slab; will raise when clear.");
                return;
            }
            if (!up)
                gate.PendingRaise = false;
            // Dec 26: stock PropBase.Serialize carries
            // m_active; keep it truthful so stock save
            // state agrees with the gate (it never did:
            // SetActive alone left m_active=true).
            try
            {
                Forcefield ff =
                    gate.Go.GetComponent<Forcefield>();
                if (ff != null) ff.m_active = up;
            }
            catch (Exception) { }
            if (!up && gate.Rec.Kind == "timer")
                gate.Done = true; // hangar timer drop applied
            if (gate.Go.activeSelf != up)
            {
                gate.Go.SetActive(up);
                StateRevision++;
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

        // External actor observation (Dec 17 2026 Child C):
        // drop/raise trigger gates evaluated at the capsule
        // position, not the player's.
        internal static void ObserveExternal(Vector3 pos)
        {
            if (!s_active)
                return;
            foreach (Gate gate in s_gates)
            {
                if (gate.Done)
                    continue;
                var rec = gate.Rec;
                if (rec.Kind == "trigger" && rec.HasDropTrigger &&
                    Vector3.Distance(pos, rec.DropTriggerCentre) <=
                        Math.Max(rec.DropTriggerRadius, 1.0f))
                {
                    SetField(gate, false, "external drop trigger");
                    gate.Done = true;
                }
                else if (rec.Kind == "initial_down" &&
                         rec.HasRaiseTrigger &&
                         Vector3.Distance(pos,
                             rec.RaiseTriggerCentre) <=
                             Math.Max(rec.RaiseTriggerRadius, 1.0f))
                {
                    SetField(gate, true, "external raise trigger");
                    gate.Done = true;
                }
            }
        }

        // aPortalRenderSet consumer (Dec 17 2026 tower hangar
        // FF): Dallas script 114 (timer16 chain off the Upper
        // switch) drops the PrisonerTransferHangar field --
        // kind=timer, no stock wiring, so it stood forever.
        // Match the gate by D3 room name (exact-or-prefix, D3
        // truncates script names) + portal index. Fields with
        // no gate here (switch/destroy_count stock-wired in
        // the .sp) report done: their wiring owns them.
        // Dec 28 2026 unit4: aPortalBlockageSet(state,
        // portal, room) MSAFE_ROOM_PORTAL_BLOCK (L3 x1).
        // Blockage on a portal is the same physical gate
        // the render consumer drives; state 1 = blocked
        // (field up), 0 = clear (field down).
        internal static bool SetPortalBlockage(
            string roomName, int portal, bool blocked)
        {
            Debug.Log(kTag + " aPortalBlockageSet room " +
                (roomName ?? "?") + " portal " + portal +
                " -> " + (blocked ? "BLOCKED" : "CLEAR") +
                " (portal gate consumer).");
            return SetPortalRender(roomName, portal, blocked);
        }

        // Dec 29 2026 triage census: aPortalRenderToggle
        // (portal, room, doublesided) L12 x5. Toggle the
        // tracked render state for that portal (initial
        // ON, D3 default) through the same gate consumer.
        private static readonly Dictionary<string, bool>
            s_portalToggleState =
                new Dictionary<string, bool>();
        internal static bool ToggleNext(bool current)
        {
            return !current;
        }
        internal static bool TogglePortalRender(
            string roomName, int portal)
        {
            string key = (roomName ?? "?") + "|" + portal;
            bool cur;
            if (!s_portalToggleState.TryGetValue(key,
                    out cur))
                cur = true;
            bool next = ToggleNext(cur);
            s_portalToggleState[key] = next;
            Debug.Log(kTag + " aPortalRenderToggle room " +
                (roomName ?? "?") + " portal " + portal +
                " -> " + (next ? "UP" : "DOWN") + ".");
            return SetPortalRender(roomName, portal, next);
        }

        internal static bool SetPortalRender(string roomName,
            int portal, bool up)
        {
            foreach (Gate gate in s_gates)
            {
                var rec = gate.Rec;
                if (!AliasMatches(rec.Room, rec.Portal,
                        rec.Aliases, roomName, portal))
                    continue;
                SetField(gate, up, "aPortalRenderSet script");
                return true;
            }
            // Known sidecar field with no gate here
            // (switch/destroy_count stock-wired): stock
            // wiring owns it, report done truthfully.
            D3Sidecar.SidecarData data = s_data
                ?? D3Sidecar.Get();
            bool known = false;
            if (data != null)
                foreach (var rec in data.Forcefields)
                    if (AliasMatches(rec.Room, rec.Portal,
                            rec.Aliases, roomName, portal))
                    { known = true; break; }
            if (!s_gatesBuilt && known)
            {
                // Level-start render before gates exist:
                // queue + replay after MatchGates.
                s_pendingRenders.Add(new PendingRender
                {
                    Room = roomName, Portal = portal,
                    Up = up,
                });
                Debug.Log(kTag + " aPortalRenderSet room "
                    + (roomName ?? "?") + " portal "
                    + portal + " -> " + (up ? "UP" : "DOWN")
                    + ": queued pre-Start ("
                    + s_pendingRenders.Count + " pending).");
                return true;
            }
            if (known)
            {
                Debug.Log(kTag + " aPortalRenderSet room "
                    + (roomName ?? "?") + " portal "
                    + portal + " -> " + (up ? "UP" : "DOWN")
                    + ": stock-wired field, no gate.");
                return true;
            }
            Debug.Log(kTag + " aPortalRenderSet room " +
                (roomName ?? "?") + " portal " + portal +
                " -> " + (up ? "UP" : "DOWN") +
                ": no gate matched (" + s_gates.Count +
                " gates); FALSE.");
            return false;
        }

        private static void ReplayPendingRenders()
        {
            if (s_pendingRenders.Count == 0)
                return;
            var pending = new List<PendingRender>(
                s_pendingRenders);
            s_pendingRenders.Clear();
            int applied = 0;
            foreach (PendingRender pr in pending)
                if (SetPortalRender(pr.Room, pr.Portal,
                        pr.Up))
                    applied++;
            Debug.Log(kTag + " replayed " + applied + "/"
                + pending.Count
                + " queued portal render(s).");
        }

        // External actor drop (Dec 18 2026 lightning tower):
        // a destroy_count field whose owner is a scripted
        // actor (LT) has no stock wiring and no gate here.
        // Drop the scene Forcefield nearest the sidecar
        // record position for the named room/portal.
        internal static bool DropExternal(string roomName,
            int portal, Vector3 pos)
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data != null)
                foreach (var rec in data.Forcefields)
                {
                    if (!AliasMatches(rec.Room, rec.Portal,
                            rec.Aliases, roomName, portal))
                        continue;
                    pos = rec.Pos;
                    break;
                }
            Forcefield[] scene =
                UnityEngine.Object.FindObjectsOfType<Forcefield>();
            Forcefield best = null;
            float bestDist = float.MaxValue;
            foreach (Forcefield ff in scene)
            {
                if (ff == null || ff.gameObject == null)
                    continue;
                float d = Vector3.Distance(
                    ff.transform.position, pos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = ff;
                }
            }
            if (best == null || bestDist > kMatchRadius)
            {
                Debug.Log(kTag + " DropExternal room " +
                    (roomName ?? "?") + " portal " + portal +
                    ": no scene Forcefield within " +
                    kMatchRadius + " m of " + pos +
                    " (nearest " + bestDist.ToString("0.00") +
                    " m).");
                return false;
            }
            if (best.gameObject.activeSelf)
            {
                best.gameObject.SetActive(false);
                StateRevision++;
                RefreshSegments();
            }
            Debug.Log(kTag + " field " + (roomName ?? "?") +
                " DOWN (external actor drop, matchDist=" +
                bestDist.ToString("0.00") + ").");
            return true;
        }

        private static float s_trappedSince = -1f;
        private static float s_rescueCooldownUntil;
        // Safety net (Dec 29): sealed between sequence
        // fields for >2 s with no down field in range ->
        // reopen the nearest up pair. D3's own eject
        // (aFadeAndMovePlayer on timer expire) is the
        // primary path; this covers seals its room
        // guard misses (player between hoops, not in a
        // named room). Script-kind only: pass/trigger/
        // prison fields are never reopened here.
        private static void TrappedRescueTick(Vector3 ppos)
        {
            var upPos = new List<Vector3>();
            var downPos = new List<Vector3>();
            Gate nearestUp = null;
            float nearestDist = float.MaxValue;
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec.Kind != "script" ||
                    gate.Go == null)
                    continue;
                if (gate.Go.activeSelf)
                {
                    upPos.Add(gate.Rec.Pos);
                    float d = Vector3.Distance(
                        ppos, gate.Rec.Pos);
                    if (d < nearestDist)
                    {
                        nearestDist = d;
                        nearestUp = gate;
                    }
                }
                else
                    downPos.Add(gate.Rec.Pos);
            }
            bool sealedNow = IsSealedBetween(ppos,
                upPos.ToArray(), downPos.ToArray(), 12f);
            if (!sealedNow)
            {
                s_trappedSince = -1f;
                return;
            }
            if (s_trappedSince < 0f)
            {
                s_trappedSince = Time.time;
                return;
            }
            if (Time.time - s_trappedSince < 2f ||
                Time.time < s_rescueCooldownUntil ||
                nearestUp == null)
                return;
            s_trappedSince = -1f;
            s_rescueCooldownUntil = Time.time + 5f;
            Debug.Log(kTag + " TRAPPED rescue: player " +
                "sealed between sequence fields at " +
                ppos + "; reopening nearest pair " +
                (nearestUp.Rec.Room ?? "?") + ".");
            Hud("FORCEFIELD REOPENED");
            foreach (Gate gate in s_gates)
                if (gate.Rec.Kind == "script" &&
                    gate.Rec.Room == nearestUp.Rec.Room)
                    SetField(gate, false,
                        "trapped rescue reopen");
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
            // Delayed raises + sealed-player rescue run
            // for script-kind sequence fields; the driver
            // must stay alive while any exist.
            foreach (Gate gate in s_gates)
            {
                if (gate.Rec.Kind != "script" ||
                    gate.Go == null)
                    continue;
                if (gate.PendingRaise &&
                    !PlayerInsideGateSlab(gate))
                {
                    gate.PendingRaise = false;
                    SetField(gate, true,
                        "delayed raise, player clear");
                }
            }
            TrappedRescueTick(ppos);
            bool allDone = true;
            foreach (Gate gate in s_gates)
            {
                // Dec 26 restore reconcile: stock
                // Deserialize sets m_active after
                // StartLevel; if it says down, drop.
                if (gate.RestoreCheckUntil > 0f &&
                    gate.Go != null)
                {
                    allDone = false;
                    try
                    {
                        Forcefield ff = gate.Go
                            .GetComponent<Forcefield>();
                        if (ff != null && !ff.m_active &&
                            gate.Go.activeSelf)
                        {
                            SetField(gate, false,
                                "stock m_active=false " +
                                "on restore");
                            gate.RestoreCheckUntil = 0f;
                        }
                        else if (Time.time >
                                 gate.RestoreCheckUntil)
                        {
                            gate.RestoreCheckUntil = 0f;
                            Debug.Log(kTag +
                                " initial_down " +
                                (gate.Rec.Room ?? "?") +
                                " restore reconcile: " +
                                "stock m_active up/absent;" +
                                " field left " +
                                (gate.Go.activeSelf
                                    ? "UP" : "DOWN") +
                                " (old-save ambiguity, " +
                                "named).");
                        }
                    }
                    catch (Exception)
                    {
                        gate.RestoreCheckUntil = 0f;
                    }
                }
                // Script-kind fields: Dallas
                // portal_render_set is sole driver, Tick
                // never drops/raises (no one-shot Done).
                if (gate.Rec.Kind == "script")
                {
                    allDone = false;
                    continue;
                }
                if (gate.Rec.Kind == "timer"
                    && !gate.Done)
                {
                    // Dec 30 Wave D hangar timer: the
                    // timer-kind field (L2 Prisoner
                    // Transfer, drop_timer 16) drops via
                    // script114 aPortalRenderSet; keep
                    // the driver alive until that script
                    // drop lands instead of allDone
                    // destroying it first.
                    allDone = false;
                    continue;
                }
                if (gate.Done
                    || gate.Rec.Kind == "permanent")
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

    // Observe pass pickups: prefix notes identity, stock
    // always runs. Postfix removes a recorded D3 pass item
    // stock left behind when AddKey refused it (key cap,
    // see NotePassPickup) so it cannot sit ungrabbable.
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class ForcefieldGates_Item_OnTriggerEnter
    {
        private static string s_passName;

        static void Prefix(Item __instance)
        {
            s_passName = null;
            try
            {
                if (__instance != null &&
                    __instance.m_type == ItemType.KEY_SECURITY &&
                    __instance.transform != null)
                    s_passName =
                        ForcefieldGates.NotePassPickup(
                            __instance.transform.position);
            }
            catch (Exception ex)
            {
                Debug.Log("[ForcefieldGates] pass note " +
                    "failed: " + ex.Message);
            }
        }

        static void Postfix(Item __instance)
        {
            try
            {
                if (s_passName == null || __instance == null ||
                    __instance.gameObject == null)
                    return;
                // Stock Destroy is deferred, so a successful
                // AddKey item still reads non-null here;
                // removing/destroying again is a no-op, and
                // a refused pass (key cap) is the one this
                // actually clears from the world.
                Debug.Log("[ForcefieldGates] recorded pass " +
                    "item removed: " + s_passName);
                RobotManager.RemoveItemFromList(__instance);
                UnityEngine.Object.Destroy(
                    __instance.gameObject);
            }
            catch (Exception ex)
            {
                Debug.Log("[ForcefieldGates] pass remove " +
                    "failed: " + ex.Message);
            }
            finally
            {
                s_passName = null;
            }
        }
    }
}
