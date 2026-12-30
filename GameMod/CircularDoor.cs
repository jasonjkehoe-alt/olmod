// CircularDoor.cs -- GameMod-driven circular slab for D3 round doors.
//
// D3 builds some doors as round openings (an octagonal portal face --
// e.g. the PTMC Covert H door behind the L1 spawn, room 35, 7.33 m).
// The native Overload DOOR frame is rectangular and cannot fill a round
// opening, so the converter emits these doors as a PROP:N0000_MINE on the
// existing mine_26 trapdoor carrier, and transform_sp_for_flames adds a
// Destroyable marker (ExplodeType SWITCH, HP 20, m_special_index 33) +
// kinematic Rigidbody at load. This patch finds the markers at level
// start, hides the carrier's flat trapdoor mesh, builds a cylinder disc
// that fills the round opening, and slides it open on player proximity.
//
// Real-model iris (Dec 19 2026, Jason L2 flight): when the
// sidecar record carries a door model + PANI tracks and the
// carrier prefab has moving_smN children (TransferDoor.OOF:
// SHELL housing + 16 ring arcs in the poc, mine 73), the door
// IS the D3 model at its D3 origin -- rings telescope radially
// by the model's own PANI keys (hierarchical, staggered), and
// a fill collider spans the shell thickness while closed,
// clearing when open. The 4 procedural sectors below remain
// only as the legacy fallback for circular doors with no
// poc model prefab.
//
// Motion (Dec 17 2026 tower iris): with a sidecar portal normal
// + in-plane basis, four quadrant sectors slide radially outward
// in the portal plane -- the D3 TransferDoor PANI motion (ring
// quadrants telescope outward, tiny rings first; no rotation,
// no flip, no single-slab sideways slide). Timings are the D3
// door page open/close/stay; initial lock is DF_LOCKED from the
// doorway flags. Legacy sidecars (no basis) keep the old slab:
// SLIDE UP (world +Y), ~1.0 s smoothstep. Why up: the disc
// exactly fills the round opening, so any in-plane slide would clip the
// frame; up is the only clean direction, and it matches the blast-door
// look. For a vertical door the disc slides in-plane into the lintel
// above the opening; for a horizontal door (floor hatch) up is the
// opening normal, so the disc lifts straight out like a hatch. D3 doors
// slide (they do not swing), and the converter does not read door flags,
// so the trigger is proximity (D3 DF_AUTO): open within 3.0 m
// of the door SURFACE, close beyond 4.5 m from the surface.
// Surface, not centre plane (Dec 21 2026 L2 iris: the model
// fill is 4.064 m thick on layer 17, so its face sits 2.032 m
// from the centre plane; with the ship's 1.0 m collider radius
// the ship centre can never get closer than 3.032 m to the
// plane -- a centre-plane 3.0 m test can never fire from
// either side, and Jason was stuck underneath an unlocked
// iris. Pre-layer-17 the fill did not block the ship, so he
// could fly into the bore and trip the plane test; making
// the fill solid exposed the bad trigger geometry.)
//
// LOCK (Nov 23, Step 3 fix option A -- D3 DF_LOCKED model, see
// MATCEN_UPDATE_NOV23.md section 2.1): the controller carries a
// `Locked` flag (the DF_LOCKED equivalent), consulted in the
// proximity-open decision -- a locked slab never opens on player
// proximity. The lock does NOT force-close by itself (D3's
// DoorwayLockUnlock does not move the door); the separate ForceClose()
// is the DoorwaySetPosition equivalent, called by the lock path to shut
// an already-open slab (stock ScriptDoorLock does exactly this:
// LockType = LOCKED + ForceClose() on a DoorAnimating).
// Bridge: Overload's door scripts speak only DoorBase
// (ScriptDoorLock/Unlock GetComponentInChildren<DoorBase>), and the
// slab has none -- so a Harmony postfix on ScriptDoorLock.ActivateScript
// (and ScriptDoorUnlock) translates to the controller: the postfix
// finds the CircularDoorController on each linked carrier GO and sets
// the flag (+ force-close on lock). A DoorBase adapter was rejected:
// DoorBase is abstract with engine-side registration (segment, renderers,
// chunking) and the adapter would NOT be a DoorAnimating, so stock
// ForceClose would never fire on it -- the postfix is smaller and exact.
// GB-IGNORE (D3 DF_GB_IGNORE_LOCKED): the GuideBot routes through locked
// doors by design -- its key route goes through rooms 23/24. A locked
// slab still opens on GuideBot proximity (Robot.m_guidebot); the player
// alone can never open it. The player could follow the bot through while
// it is open for the bot -- the same trade-off D3 accepts.
//
// SHOOT-TO-OPEN (Dec 26 2026, Jason L5 flight): D3 doors open on
// ANY collide except clutter when openable -- GenericDoor
// EVT_COLLIDE (scripts/generic.cpp:361-414), weapon-door collision
// enabled (physics/Collide.cpp:2110,2222), DoorwayOpenable
// resolves a weapon opener to its parent for keys
// (Descent3/doorway.cpp:482-487); locked doors refuse. Native
// stock doors already do this in Overload (DoorAnimatingPart ->
// CanObjectOpenDoor layer 12 player projectile / 9 ship), and
// trapdoors got it Nov 29, but these custom prop/circular slabs
// were proximity-only: a shot hit the layer-17 fill and died.
// CircularDoorHitReceiver on every fill/part GO now forwards
// collide/trigger hits (layers 9/11/12/13/15, GuideBot 21) to
// TryCollideOpen; locked slabs refuse, open slabs reset stay.
// Marker damage (hitscan route) opens the same way, still
// swallowed (non-blastable doors are never destroyed by shooting).
//
// Fail-open: no marker in the .sp (the prop lands with the later batch
// reconvert) -> nothing is built and the level loads unchanged. A marker
// with an invalid diameter, or any build error, is logged and skipped.
// The marker's damage is swallowed (D3 doors are not destroyed by
// shooting), via the ApplyDamage prefix below. If the lock state is
// unreadable (no controller on a linked GO, no GuideBot yet, any
// exception in the postfix), the slab behaves exactly as it does today.

using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using UnityEngine;

namespace GameMod
{
    public static class CircularDoorPatch
    {
        // Must match CIRCULAR_DOOR_SPECIAL_INDEX in converters/d3_mp_converter.py.
        // 33 is free: 0 = hatch handle/default, 2 = matcen marker, 31 = mine_31 switches.
        public const int kCircularDoorSpecialIndex = 33;

        // Proximity trigger (D3's default for doors) + animation.
        internal const float kOpenDistance = 3.0f;    // open when the player centre is this close to the door surface (m)
        internal const float kCloseDistance = 4.5f;   // close only once the player centre is this far from the door surface (m)
        internal const float kCloseDelay = 2.0f;      // ... and stays that far this long (s)
        internal const float kSlideDuration = 1.0f;   // open/close animation time (s)
        internal const float kThickness = 0.25f;     // disc thickness (m)
        private const float kCoverageMargin = 1.02f; // disc diameter = opening * 1.02 (covers the octagon's vertices; the rim hides in the jamb)
        private const float kMinDiameter = 1.0f;     // sanity range for the converter's diameter (m)
        // Dec 24 2026: L10 Datavault 27.36 m was rejected
        // here; vault-class doors are real D3 doors.
        private const float kMaxDiameter = 40.0f;
        internal const float kOpenClearance = 0.2f;   // disc bottom edge clears the opening top by this much (m)

        // D3 GenericDoor EVT_COLLIDE decision, pure for the
        // verifier harness: openable (not DF_LOCKED) + a collider
        // that is ship/robot/weapon. Layers: 9 PLAYER_LEVEL,
        // 11 ENEMY_MESH, 12 PLAYER_PROJ, 13 ENEMY_PROJ,
        // 15 ENEMY_LEVEL; 21 ITEM_LEVEL only for the GuideBot
        // (stock CanObjectOpenDoor set + enemy projectile, which
        // D3 also opens for -- robot keys are Global_keys).
        // Debris/clutter/item layers never open (D3 clutter
        // exclusion, generic.cpp:375-378).
        internal static bool CollideOpenDecision(int layer,
            bool locked, bool guidebot)
        {
            if (locked) return false;
            if (layer == 21) return guidebot;
            return layer == 9 || layer == 11 || layer == 12
                || layer == 13 || layer == 15;
        }

        // Dec 29 2026 (Jason L6 BossDoor fly-through):
        // prop-door models do not all share one plane.
        // lvl5bossdoorway.oof frontface is YZ (normal
        // = model X, width = model Z +-14 m, height
        // Y). Dec 29 flight (ABD9FADE): a yaw90 remap
        // flipped the BossDoor 90 deg side-on. Root
        // cause: the D3 object basis in the record
        // ALREADY maps model axes to world (model
        // X->right, Y->up, Z->fwd; for an axis-0 door
        // right IS the portal normal, fwd is the
        // width direction). LookRotation(fwd, up)
        // reconstructs that basis exactly for every
        // plane axis -- the visual was correct before
        // the remap. The original fly-through was the
        // FILL box: sized (width,height,thick) in
        // door-plane axes, so an axis-0 door got a
        // 28 m deep, 1 m wide fill strip and the
        // rest of the doorway was open. Fix class:
        // no root remap ever; fill size permuted
        // back into model axes; proximity normal =
        // the plane axis vector (right/up/fwd).
        // Pure (verifier): thinnest axis 0/1/2.
        internal static int PropDoorPlaneAxis(
            float dx, float dy, float dz)
        {
            if (dx <= dy && dx <= dz) return 0;
            if (dy <= dx && dy <= dz) return 1;
            return 2;
        }
        // Pure (verifier): NO root remap for any
        // plane axis (see above; the ABD9FADE yaw90
        // is the bad control Jason flew into).
        internal static float PropDoorRemapYawDeg(
            int planeAxis)
        {
            return 0f;
        }
        internal static float PropDoorRemapPitchDeg(
            int planeAxis)
        {
            return 0f;
        }
        // Pure (verifier): fill box size in MODEL
        // axes (x=right, y=up, z=fwd of the object
        // basis). width/height/thick are door-plane
        // dims: axis0 normal X -> (thick,height,
        // width); axis1 normal Y (hatch) ->
        // (width,thick,height); axis2 normal Z ->
        // (width,height,thick).
        internal static float PropDoorFillSizeX(
            int planeAxis, float w, float h, float t)
        {
            return planeAxis == 0 ? t : w;
        }
        internal static float PropDoorFillSizeY(
            int planeAxis, float w, float h, float t)
        {
            return planeAxis == 1 ? t : h;
        }
        internal static float PropDoorFillSizeZ(
            int planeAxis, float w, float h, float t)
        {
            if (planeAxis == 0) return w;
            if (planeAxis == 1) return h;
            return t;
        }
        // Pure (verifier): script-set-open door holds
        // open until the player has actually been
        // near (D3 aDoorSetPos(1) during the boss
        // cinematic; auto-close slammed it 0.3 s
        // after the 8 s stay, long before arrival).
        internal static bool ScriptHeldOpenBlocksClose(
            bool scriptHeld, bool playerBeenNear)
        {
            return scriptHeld && !playerBeenNear;
        }

        // Dec 30 boss reveal door: aDoorSetPos must
        // DRIVE to the fraction at the door's own D3
        // open/close timing, never snap. Snapping
        // f=1 teleported the 28 m boss slab up its
        // full PANI travel in one frame -- Jason:
        // door disappears instead of opening. D3
        // sequence (sidecar scripts 23/24): unlock,
        // 1 s timer, cinematic 14 s + aDoorSetPos
        // (BossDoor,1); door page open_s=8, so the
        // slab slides open over 8 s, boss rises at
        // the 8 s door wait, combat at 14 s. Door
        // timing is the door page's, NOT stretched
        // to fill the cinematic. Pure for harness.
        internal static int DoorSetPosState(float f,
            float target)
        {
            if (target > f + 0.001f) return 1;
            if (target < f - 0.001f) return 3;
            return target >= 1f ? 2 :
                target <= 0f ? 0 : 2;
        }
        internal static float DoorSetPosStep(float f,
            float target, float dt, float openS,
            float closeS)
        {
            if (dt <= 0f) return f;
            if (target > f)
            {
                float step = dt / System.Math.Max(
                    0.05f, openS);
                return System.Math.Min(target,
                    f + step);
            }
            if (target < f)
            {
                float step = dt / System.Math.Max(
                    0.05f, closeS);
                return System.Math.Max(target,
                    f - step);
            }
            return f;
        }

        internal static void AttachHitReceiver(GameObject go,
            CircularDoorController ctl)
        {
            if (go == null || ctl == null) return;
            CircularDoorHitReceiver rx =
                go.GetComponent<CircularDoorHitReceiver>();
            if (rx == null)
                rx = go.AddComponent<CircularDoorHitReceiver>();
            rx.Controller = ctl;
        }

        // Dynamic GuideBot pathfinding state (Dec 21 2026): bumped on
        // level load and any circular-door lock/unlock/activate change.
        internal static int StateRevision;

        internal static System.Collections.Generic.List<int> ActiveLockedGuidebotSegments()
        {
            var segs = new System.Collections.Generic.List<int>();
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return segs;
                CircularDoorController[] all =
                    UnityEngine.Object.FindObjectsOfType<CircularDoorController>();
                if (all == null)
                    return segs;
                foreach (CircularDoorController ctl in all)
                {
                    if (ctl == null || !ctl.BlocksGuidebot)
                        continue;
                    int seg = ld.FindSegmentContainingWorldPosition(ctl.ClosedPosition);
                    if (seg >= 0 && seg < ld.Segments.Length && !segs.Contains(seg))
                        segs.Add(seg);
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] ActiveLockedGuidebotSegments failed: " + ex.Message);
            }
            return segs;
        }

        internal static bool IsLockedForGuidebotNear(Vector3 pos, float radius)
        {
            try
            {
                CircularDoorController[] all =
                    UnityEngine.Object.FindObjectsOfType<CircularDoorController>();
                if (all == null)
                    return false;
                foreach (CircularDoorController ctl in all)
                {
                    if (ctl != null && ctl.BlocksGuidebot &&
                        Vector3.Distance(ctl.ClosedPosition, pos) <= radius)
                        return true;
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] IsLockedForGuidebotNear failed: " + ex.Message);
            }
            return false;
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelCircularDoor)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                StateRevision++;
                try
                {
                    Destroyable[] all = UnityEngine.Object.FindObjectsOfType<Destroyable>();
                    int found = 0;
                    foreach (Destroyable d in all)
                    {
                        if (d == null) continue;
                        if (d.m_explode_type == Destroyable.ExplodeType.SWITCH
                            && d.m_special_index == kCircularDoorSpecialIndex)
                        {
                            found++;
                            try { BuildDoor(d); }
                            catch (System.Exception ex)
                            {
                                Debug.Log("[CircularDoor] BuildDoor failed for marker at "
                                    + d.transform.position + " (fail open, doorway stays open): " + ex.ToString());
                            }
                        }
                    }
                    if (found > 0)
                        Debug.Log("[CircularDoor] StartLevel: found " + found + " circular-door marker(s).");
                    SpawnPropDoors();
                }
                catch (System.Exception ex)
                {
                    // Never break level load: no disc is better than no level.
                    Debug.Log("[CircularDoor] StartLevel scan failed (fail open): " + ex.ToString());
                }
            }
        }


        // Dec 28 unit2 S5: prop/circular door phase.
        // Identity = name + closed pos; frac/state/
        // locked/stay-timer restore exact (lock also
        // rides script door_locked; this wins last).
        internal static Newtonsoft.Json.Linq.JObject
            SnapshotJson()
        {
            try
            {
                CircularDoorController[] all =
                    UnityEngine.Object.FindObjectsOfType<
                        CircularDoorController>();
                if (all == null || all.Length == 0)
                    return null;
                var o = new Newtonsoft.Json.Linq.JObject();
                o["v"] = 1;
                var arr =
                    new Newtonsoft.Json.Linq.JArray();
                foreach (CircularDoorController ctl in all)
                {
                    if (ctl == null ||
                        ctl.gameObject == null)
                        continue;
                    var e =
                        new Newtonsoft.Json.Linq.JObject();
                    e["name"] = ctl.gameObject.name;
                    Vector3 pos = ctl.ClosedPosition;
                    e["pos"] =
                        new Newtonsoft.Json.Linq.JArray(
                            pos.x, pos.y, pos.z);
                    e["frac"] = ctl.Fraction;
                    e["state"] = ctl.DoorState;
                    e["locked"] = ctl.Locked;
                    e["far_timer_s"] = ctl.FarTimer;
                    arr.Add(e);
                }
                o["doors"] = arr;
                return o;
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] snapshot " +
                    "failed (fail open): " + ex.Message);
                return null;
            }
        }
        internal static void RestoreJson(
            Newtonsoft.Json.Linq.JObject o,
            out int restored, out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) { degraded = 1; return; }
            try
            {
                var arr = o["doors"] as
                    Newtonsoft.Json.Linq.JArray;
                if (arr == null) return;
                CircularDoorController[] all =
                    UnityEngine.Object.FindObjectsOfType<
                        CircularDoorController>();
                foreach (Newtonsoft.Json.Linq.JToken tok
                         in arr)
                {
                    var e = tok as
                        Newtonsoft.Json.Linq.JObject;
                    if (e == null) { degraded++; continue; }
                    var pa = e["pos"] as
                        Newtonsoft.Json.Linq.JArray;
                    if (pa == null || pa.Count < 3)
                    {
                        degraded++;
                        continue;
                    }
                    Vector3 pos = new Vector3(
                        pa[0].Value<float>(),
                        pa[1].Value<float>(),
                        pa[2].Value<float>());
                    string name = (string)e["name"];
                    CircularDoorController best = null;
                    float bestDist = 3.0f;
                    if (all != null)
                        foreach (CircularDoorController ctl
                                 in all)
                        {
                            if (ctl == null) continue;
                            float d = Vector3.Distance(
                                ctl.ClosedPosition, pos);
                            if (name != null &&
                                ctl.gameObject.name == name)
                                d -= 0.5f;
                            if (d < bestDist)
                            {
                                bestDist = d;
                                best = ctl;
                            }
                        }
                    if (best == null)
                    {
                        degraded++;
                        continue;
                    }
                    best.RestoreSaveState(
                        e["frac"] == null ? 0f
                            : e["frac"].Value<float>(),
                        e["state"] == null ? -1
                            : e["state"].Value<int>(),
                        e["locked"] != null &&
                            e["locked"].Value<bool>(),
                        e["far_timer_s"] == null ? 0f
                            : e["far_timer_s"]
                                .Value<float>());
                    restored++;
                }
                Debug.Log("[CircularDoor] " +
                    "[D3Reconcile] doors restored=" +
                    restored + " degraded=" + degraded);
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] restore " +
                    "failed (fail open): " + ex.Message);
                degraded++;
            }
        }

        // Dec 24 2026 L4 comb: wide prop doors from sidecar
        // prop_doors[] (the old [DOOR SKIP] set: L4
        // PlazaEntrance + 2, L5 Big Door x7, L13 x62...).
        // Real .oof graft (D3Graft), PANI+RANI leaves,
        // rectangular fill collider layer 17, same
        // controller state machine (lock/stay/GuideBot/
        // sounds). A reconvert marker controller near the
        // record dedupes the spawn (marker hidden).
        private static void SpawnPropDoors()
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Root == null) return;
                var arr = data.Root["prop_doors"] as
                    Newtonsoft.Json.Linq.JArray;
                if (arr == null || arr.Count == 0) return;
                int built = 0, deduped = 0;
                foreach (Newtonsoft.Json.Linq.JObject rec in arr)
                {
                    try
                    {
                        if (BuildPropDoor(rec)) built++;
                        else deduped++;
                    }
                    catch (System.Exception ex)
                    {
                        Debug.Log("[CircularDoor] prop door " +
                            "build failed (fail open): " +
                            ex.Message);
                    }
                }
                Debug.Log("[CircularDoor] prop doors built " +
                    built + " deduped/missing " + deduped +
                    " of " + arr.Count + ".");
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] SpawnPropDoors " +
                    "failed (fail open): " + ex.Message);
            }
        }

        private static Vector3 JPos(
            Newtonsoft.Json.Linq.JToken t)
        {
            var a = t as Newtonsoft.Json.Linq.JArray;
            if (a == null || a.Count < 3) return Vector3.zero;
            return new Vector3((float)a[0], (float)a[1],
                (float)a[2]);
        }

        private static bool BuildPropDoor(
            Newtonsoft.Json.Linq.JObject rec)
        {
            Vector3 pos = JPos(rec["pos"]);
            string model = (string)rec["model"];
            float width = rec["width_m"] != null
                ? (float)rec["width_m"] : 0f;
            float height = rec["height_m"] != null
                ? (float)rec["height_m"] : 0f;
            if (model == null || width <= 0f || height <= 0f)
                return false;
            // Dedupe vs reconvert marker controller.
            foreach (CircularDoorController existing in
                     UnityEngine.Object
                         .FindObjectsOfType<
                             CircularDoorController>())
            {
                if (existing != null &&
                    Vector3.Distance(existing.ClosedPosition, pos)
                        < 3.0f)
                {
                    Debug.Log("[CircularDoor] prop door " +
                        model + " at " + pos +
                        " deduped vs marker controller.");
                    return false;
                }
            }
            GameObject root = D3Graft.Build(model,
                "D3PropDoor_" + ((string)rec["d3_name"] ??
                    (string)rec["d3_type"] ?? model));
            if (root == null) return false;
            root.transform.position = pos;
            // D3 rotation mat4 rows: right/up/forward axes
            // at [0..2]/[4..6]/[8..10] (converter order).
            var rot = rec["rotation"] as
                Newtonsoft.Json.Linq.JArray;
            Vector3 right = Vector3.right, up = Vector3.up,
                fwd = Vector3.forward;
            if (rot != null && rot.Count >= 11)
            {
                right = new Vector3((float)rot[0],
                    (float)rot[1], (float)rot[2]);
                up = new Vector3((float)rot[4],
                    (float)rot[5], (float)rot[6]);
                fwd = new Vector3((float)rot[8],
                    (float)rot[9], (float)rot[10]);
            }
            if (fwd.sqrMagnitude < 0.25f) fwd = Vector3.forward;
            if (up.sqrMagnitude < 0.25f) up = Vector3.up;
            // Model plane axis: converter record
            // (model_dims_m raw frontface dims) first,
            // graft geometry extents for old sidecars.
            int planeAxis = 2;
            var mdims = rec["model_dims_m"] as
                Newtonsoft.Json.Linq.JArray;
            if (mdims != null && mdims.Count >= 3)
                planeAxis = PropDoorPlaneAxis(
                    (float)mdims[0], (float)mdims[1],
                    (float)mdims[2]);
            else
            {
                Bounds bb = new Bounds(pos, Vector3.zero);
                bool have = false;
                foreach (MeshFilter mf in root
                    .GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf == null || mf.sharedMesh == null)
                        continue;
                    // Raw mesh extents (mesh.bounds is
                    // the generous 80 m culling box).
                    Vector3[] vs = mf.sharedMesh.vertices;
                    for (int vi = 0; vi < vs.Length; vi++)
                    {
                        Vector3 w = vs[vi] +
                            mf.transform.localPosition;
                        if (!have) { bb = new Bounds(w, Vector3.zero); have = true; }
                        else bb.Encapsulate(w);
                    }
                }
                if (have)
                    planeAxis = PropDoorPlaneAxis(
                        bb.size.x, bb.size.y, bb.size.z);
            }
            // Object basis as-is: model X->right,
            // Y->up, Z->fwd (no remap, see header).
            root.transform.rotation = Quaternion.LookRotation(
                fwd.normalized, up.normalized);
            Vector3 portalNormal = planeAxis == 0
                ? right.normalized
                : planeAxis == 1
                    ? up.normalized : fwd.normalized;
            // Fill collider: rectangular, layer 17, cleared
            // at f>=0.9 by the controller.
            float thick = rec["thickness_m"] != null
                ? (float)rec["thickness_m"] : 0f;
            if (thick < 0.5f) thick = 1.0f;
            var fill = new GameObject("PropDoorFill");
            fill.layer = 17;
            fill.transform.position = pos;
            fill.transform.rotation = Quaternion.LookRotation(
                fwd.normalized, up.normalized);
            BoxCollider bc = fill.AddComponent<BoxCollider>();
            bc.center = Vector3.zero;
            bc.size = new Vector3(
                PropDoorFillSizeX(planeAxis, width,
                    height, thick),
                PropDoorFillSizeY(planeAxis, width,
                    height, thick),
                PropDoorFillSizeZ(planeAxis, width,
                    height, thick));
            Debug.Log("[CircularDoor] prop door " + model +
                " plane_axis=" + planeAxis +
                " (0=YZ 1=XZ 2=XY) fill layer=17 size=" +
                bc.size + " normal=" + portalNormal +
                " door " + width.ToString("F2") + "x" +
                height.ToString("F2") + "m.");
            // Leaves by moving_sm<i>.
            var byName = new System.Collections.Generic
                .Dictionary<string, Transform>();
            foreach (Transform tr in
                     root.GetComponentsInChildren<Transform>(true))
                if (tr != null && !byName.ContainsKey(tr.name))
                    byName[tr.name] = tr;
            var pani = ParseTracks(rec["pani"] as
                Newtonsoft.Json.Linq.JArray, byName, false);
            var rani = ParseTracks(rec["rani"] as
                Newtonsoft.Json.Linq.JArray, byName, true);
            var timings = rec["timings"] as
                Newtonsoft.Json.Linq.JObject;
            float openS = timings != null &&
                timings["open_s"] != null
                ? (float)timings["open_s"] : 1f;
            float closeS = timings != null &&
                timings["close_s"] != null
                ? (float)timings["close_s"] : 1f;
            float stayS = timings != null &&
                timings["stay_s"] != null
                ? (float)timings["stay_s"] : 2f;
            bool locked = rec["initial_locked"] != null &&
                (bool)rec["initial_locked"];
            bool gbIgnore = rec["gb_ignore_locked"] == null ||
                (bool)rec["gb_ignore_locked"];
            float frames = rec["anim_frames"] != null
                ? (float)rec["anim_frames"] : 0f;
            CircularDoorController ctl =
                root.AddComponent<CircularDoorController>();
            ctl.InitPropDoor(pani, rani, fill, pos, width,
                height, thick, portalNormal, openS, closeS,
                stayS, locked, gbIgnore, frames);
            Debug.Log("[CircularDoor] Built prop door " +
                ((string)rec["d3_name"] ?? "") + " " +
                (string)rec["d3_type"] + " model " + model +
                " at " + pos + " " + width.ToString("F2") +
                "x" + height.ToString("F2") + "m locked " +
                locked + " open/close/stay " + openS + "/" +
                closeS + "/" + stayS + "s pani " + pani.Count +
                " rani " + rani.Count + ".");
            return true;
        }

        internal class PropTrack
        {
            public Transform Leaf;
            public float[] Frames;
            public Vector3[] Pos;
            public Quaternion[] Quats;
        }

        private static System.Collections.Generic.List<PropTrack>
            ParseTracks(Newtonsoft.Json.Linq.JArray arr,
                System.Collections.Generic
                    .Dictionary<string, Transform> byName,
                bool rani)
        {
            var outList = new System.Collections.Generic
                .List<PropTrack>();
            if (arr == null) return outList;
            foreach (Newtonsoft.Json.Linq.JObject t in arr)
            {
                int sm = t["sm"] != null ? (int)t["sm"] : -1;
                Transform leaf;
                if (!byName.TryGetValue("moving_sm" + sm,
                        out leaf))
                    continue;
                var keys = t["keys"] as
                    Newtonsoft.Json.Linq.JArray;
                if (keys == null || keys.Count == 0) continue;
                var track = new PropTrack
                {
                    Leaf = leaf,
                    Frames = new float[keys.Count],
                    Pos = new Vector3[keys.Count],
                    Quats = new Quaternion[keys.Count],
                };
                for (int i = 0; i < keys.Count; i++)
                {
                    var k = keys[i] as
                        Newtonsoft.Json.Linq.JArray;
                    track.Frames[i] = (float)k[0];
                    var v = k[1] as
                        Newtonsoft.Json.Linq.JArray;
                    if (rani && v.Count >= 4)
                        track.Quats[i] = new Quaternion(
                            (float)v[0], (float)v[1],
                            (float)v[2], (float)v[3]);
                    else
                        track.Pos[i] = JPos(v);
                }
                outList.Add(track);
            }
            return outList;
        }

        private static void BuildDoor(Destroyable marker)
        {
            // Sidecar record (identity by position) carries the
            // portal-plane normal + door sounds + (real-model
            // doors) diameter/PANI. Match BEFORE building:
            // orientation and diameter depend on it. Real-model
            // carriers sit at scale 1 (true D3 size), so their
            // diameter comes from the sidecar, not localScale.
            D3Sidecar.CircularDoorRecord best = null;
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data != null)
                {
                    float bestDist = float.MaxValue;
                    foreach (D3Sidecar.CircularDoorRecord rec in
                             data.CircularDoors)
                    {
                        float d = Vector3.Distance(
                            marker.transform.position, rec.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = rec;
                        }
                    }
                    if (bestDist > 3.0f) best = null;
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] sidecar record match " +
                    "failed (fail open): " + ex.Message);
                best = null;
            }

            // The opening diameter rides the carrier's localScale.x (set by
            // transform_sp_for_flames from the intermediate door_diameter),
            // or the sidecar kinematics for real-model doors.
            float opening = (best != null && best.DiameterM > 0f)
                ? best.DiameterM
                : marker.transform.localScale.x;
            if (opening < kMinDiameter || opening > kMaxDiameter)
            {
                Debug.Log("[CircularDoor] Marker at " + marker.transform.position
                    + " has invalid diameter " + opening + " (expected " + kMinDiameter
                    + "-" + kMaxDiameter + " m); skipping (fail open).");
                return;
            }
            float diameter = opening * kCoverageMargin;

            // Grab the carrier's material BEFORE hiding it, so the disc
            // wears the same trapdoor look.
            Material carrierMat = null;
            MeshRenderer[] renderers = marker.GetComponentsInChildren<MeshRenderer>();
            foreach (MeshRenderer r in renderers)
            {
                if (r != null && r.sharedMaterial != null) { carrierMat = r.sharedMaterial; break; }
            }
            // Carrier colliders OFF (Dec 17 2026 tower): the
            // mine_26 carrier's _stump BoxCollider rides the
            // carrier localScale = diameter (15.24 m), so its
            // 5.66 x 0.30 x 5.06 box becomes ~86 x 4.6 x 77 m
            // centred on the portal (bottom y46.2 on the L2
            // hatch) -- an invisible slab blocking the shaft
            // even with the iris open; Jason could not fly
            // above y45 from below. The carrier is a marker
            // only; the iris sectors / slab own collision.
            int collidersOff = 0;
            foreach (Collider c in marker.GetComponentsInChildren<Collider>(true))
            {
                if (c != null && c.enabled)
                {
                    c.enabled = false;
                    collidersOff++;
                }
            }
            if (collidersOff > 0)
                Debug.Log("[CircularDoor] disabled " + collidersOff
                    + " carrier collider(s) at "
                    + marker.transform.position
                    + " (marker only; iris/slab own collision).");

            // Real-model iris: carrier prefab carries the D3
            // model (SHELL + moving_smN rings); keep its
            // renderers, animate PANI, fill-collide the shell.
            if (best != null && best.HasNormal && best.HasBasis
                && best.Pani != null && best.Pani.Count > 0
                && BuildModelIris(marker, opening, best))
            {
                return;
            }

            // Hide the flat trapdoor mesh (the carrier is only a marker now).
            int hidden = 0;
            foreach (MeshRenderer r in renderers)
            {
                if (r != null) { r.enabled = false; hidden++; }
            }
            foreach (SkinnedMeshRenderer r in marker.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (r != null) { r.enabled = false; hidden++; }
            }

            if (best != null && best.HasNormal && best.HasBasis)
            {
                BuildIris(marker, diameter, carrierMat, best);
                return;
            }

            // Build the disc top-level (NOT a child of the carrier: the
            // carrier's localScale is (d, d, d) and would pollute a child).
            // Cylinder primitive: height 2 along local Y, radius 0.5.
            GameObject slab = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            slab.name = "CircularDoorSlab";
            slab.layer = 17; // stock Door layer
            slab.transform.position = marker.transform.position;
            // Disc axis (cylinder Y) along the PORTAL NORMAL from
            // the sidecar. Legacy fallback (no normal): carrier Z
            // was assumed to be the opening normal -- true for a
            // vertical door, FALSE for a floor hatch, whose
            // identity-rotation carrier built a 15.5 m vertical
            // wall in the L2 tower shaft (Jason, Dec 17 2026).
            Vector3 slideDir;
            if (best != null && best.HasNormal)
            {
                Vector3 n = best.Normal.normalized;
                slab.transform.rotation =
                    Quaternion.FromToRotation(Vector3.up, n);
                // Slide IN the portal plane: world-up projected
                // into the plane (vertical door slides up, as
                // before); a horizontal hatch slides sideways
                // into the floor structure instead of lifting
                // a 15 m disc up the shaft.
                slideDir = Vector3.up -
                    n * Vector3.Dot(Vector3.up, n);
                if (slideDir.sqrMagnitude < 0.01f)
                    slideDir = Vector3.Cross(n, Vector3.forward);
                slideDir = slideDir.normalized;
            }
            else
            {
                slab.transform.rotation = marker.transform.rotation * Quaternion.Euler(90f, 0f, 0f);
                slideDir = Vector3.up;
            }
            slab.transform.localScale = new Vector3(diameter, kThickness * 0.5f, diameter);
            if (carrierMat != null)
                slab.GetComponent<MeshRenderer>().sharedMaterial = carrierMat;
            // Replace the capsule collider with a box that fills the
            // opening: size (1, 2, 1) in the slab's local units, scaled by
            // (D, T/2, D), gives world (D, T, D) in the slab's local axes --
            // D wide and D tall across the opening, T thick along the normal.
            UnityEngine.Object.Destroy(slab.GetComponent<CapsuleCollider>());
            BoxCollider bc = slab.AddComponent<BoxCollider>();
            bc.size = new Vector3(1f, 2f, 1f);
            bc.center = Vector3.zero;

            CircularDoorController ctl = marker.gameObject.AddComponent<CircularDoorController>();
            ctl.Init(new[] { slab }, diameter, slideDir, best);
            if (best != null)
                ctl.Sounds = best.Sounds;
            Debug.Log("[CircularDoor] Built slab at " + marker.transform.position
                + " diameter " + diameter.ToString("F2") + " m (opening " + opening.ToString("F2")
                + " m), hid " + hidden + " carrier renderer(s).");
        }

        // Real-model iris build (Dec 19 2026): the carrier
        // prefab IS the D3 door model at its D3 origin
        // (SHELL housing + moving_smN PANI leaves). Bind every
        // PANI track to its moving_smN child; if any leaf is
        // missing, return false and the caller falls back to
        // the legacy sectors (fail open, never a half door).
        // Collision: one fill box spanning the shell
        // thickness (sidecar thickness_m) across the opening
        // diameter, centred on the origin; the controller clears
        // it when the rings have telescoped open.
        private static bool BuildModelIris(Destroyable marker,
            float opening,
            D3Sidecar.CircularDoorRecord rec)
        {
            var byName = new System.Collections.Generic
                .Dictionary<string, Transform>();
            foreach (Transform tr in
                     marker.GetComponentsInChildren<Transform>(true))
            {
                if (tr != null && !byName.ContainsKey(tr.name))
                    byName[tr.name] = tr;
            }
            int n = rec.Pani.Count;
            Transform[] leaves = new Transform[n];
            for (int i = 0; i < n; i++)
            {
                Transform leaf;
                if (!byName.TryGetValue(
                        "moving_sm" + rec.Pani[i].Sm, out leaf))
                {
                    Debug.Log("[CircularDoor] model iris at "
                        + marker.transform.position
                        + " missing moving_sm" + rec.Pani[i].Sm
                        + " (falling back to legacy sectors).");
                    return false;
                }
                leaves[i] = leaf;
            }
            float thick = rec.ThicknessM > 0f
                ? rec.ThicknessM : kThickness;
            // Shell visibility (Dec 20 2026 flight: iris
            // invisible from above): shell top faces wind
            // down, material Cull Back, near-black texture.
            // Universal circular-door rule: clone part
            // materials and set Cull Off so housing renders
            // from both sides (poc shell winding fix is the
            // named follow-up; runtime clone touches no
            // shared material). Renderer bounds expanded
            // to the opening so frustum culling never drops
            // leaves mid-travel.
            int cullOff = 0;
            foreach (MeshRenderer mr in
                     marker.GetComponentsInChildren<
                         MeshRenderer>(true))
            {
                if (mr == null) continue;
                Material[] mats = mr.sharedMaterials;
                Material[] clones = new Material[mats.Length];
                for (int mi = 0; mi < mats.Length; mi++)
                {
                    clones[mi] = mats[mi] == null ? null
                        : new Material(mats[mi]);
                    if (clones[mi] != null &&
                        clones[mi].HasProperty("_Cull"))
                    {
                        clones[mi].SetFloat("_Cull", 0f);
                        cullOff++;
                    }
                }
                mr.sharedMaterials = clones;
                // Renderer.bounds is read-only in Unity
                // 2017; expand a cloned mesh's bounds
                // (shared poc mesh untouched).
                MeshFilter mf = mr.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    Mesh clone = UnityEngine.Object.Instantiate(
                        mf.sharedMesh);
                    clone.bounds = new Bounds(Vector3.zero,
                        Vector3.one * opening * 1.5f);
                    mf.sharedMesh = clone;
                }
            }
            GameObject fill = new GameObject("CircularDoorFill");
            // Stock Door layer 17 (was default 0: bot LOS /
            // projectile / ship collision matrices against
            // layer 0 unverified; match stock doors).
            fill.layer = 17;
            fill.transform.position = marker.transform.position;
            fill.transform.rotation = Quaternion.LookRotation(
                rec.Up.normalized, rec.Normal.normalized);
            BoxCollider bc = fill.AddComponent<BoxCollider>();
            bc.center = Vector3.zero;
            bc.size = new Vector3(opening, thick, opening);
            CircularDoorController ctl = marker.gameObject
                .AddComponent<CircularDoorController>();
            ctl.InitModel(leaves, rec, fill, opening);
            ctl.Sounds = rec.Sounds;
            Debug.Log("[CircularDoor] Built model iris ("
                + (rec.Model ?? "?") + ") at "
                + marker.transform.position
                + " opening " + opening.ToString("F2")
                + " m thickness " + thick.ToString("F2")
                + " m leaves " + n
                + " frames " + rec.AnimFrames
                + " locked " + rec.InitialLocked
                + " open/close/stay " + rec.OpenS + "/"
                + rec.CloseS + "/" + rec.StayS + "s"
                + " fillLayer=17 fillSize=" + bc.size
                + " cullOffMats=" + cullOff
                + " openSurfDist="
                + CircularDoorPatch.kOpenDistance.ToString("F2")
                + "m halfThick=" + (thick * 0.5f).ToString("F3")
                + "m.");
            return true;
        }

        // Iris build: 4 quadrant sectors in the portal plane.
        // Local X/Z span the disc, local Y is the portal normal;
        // quadrant signs are symmetric, so basis handedness does
        // not matter. Each sector slides along its local diagonal
        // (world-mapped) by 0.62*diameter: the inner corner then
        // sits 0.62D from centre, clearing a 0.12D-radius centre
        // circle plus the cross arms -- the player flies through
        // the middle, as in D3, instead of waiting for a whole
        // 15 m slab to slide sideways into the tower wall.
        private static void BuildIris(Destroyable marker,
            float diameter, Material carrierMat,
            D3Sidecar.CircularDoorRecord rec)
        {
            Vector3 centre = marker.transform.position;
            Vector3 n = rec.Normal.normalized;
            Quaternion rot = Quaternion.LookRotation(
                rec.Up.normalized, n);
            float r = diameter * 0.5f;
            GameObject[] parts = new GameObject[4];
            Vector3[] openPos = new Vector3[4];
            int q = 0;
            foreach (int sx in new[] { 1, -1 })
            foreach (int sz in new[] { 1, -1 })
            {
                GameObject part = new GameObject(
                    "CircularDoorIris" + q);
                part.layer = 17; // stock Door layer
                part.transform.position = centre;
                part.transform.rotation = rot;
                MeshFilter mf = part.AddComponent<MeshFilter>();
                mf.sharedMesh = SectorMesh(sx, sz, r, kThickness);
                MeshRenderer mr =
                    part.AddComponent<MeshRenderer>();
                if (carrierMat != null)
                    mr.sharedMaterial = carrierMat;
                BoxCollider bc = part.AddComponent<BoxCollider>();
                bc.center = new Vector3(sx * r * 0.5f, 0f,
                                        sz * r * 0.5f);
                bc.size = new Vector3(r, kThickness, r);
                Vector3 diag = (rot * new Vector3(sx, 0f, sz))
                    .normalized;
                openPos[q] = centre + diag * (diameter * 0.62f);
                parts[q] = part;
                q++;
            }
            CircularDoorController ctl = marker.gameObject
                .AddComponent<CircularDoorController>();
            ctl.Init(parts, openPos, diameter, rec);
            ctl.Sounds = rec.Sounds;
            Debug.Log("[CircularDoor] Built iris at " + centre
                + " diameter " + diameter.ToString("F2")
                + " m normal " + n + " right " + rec.Right
                + " up " + rec.Up + " locked "
                + rec.InitialLocked + " open/close/stay "
                + rec.OpenS + "/" + rec.CloseS + "/"
                + rec.StayS + "s.");
        }

        // Quarter-disc sector: fan top/bottom + rim + two radial
        // cut faces, in local XZ plane, thickness along Y.
        private static Mesh SectorMesh(int sx, int sz, float r,
                                       float thick)
        {
            const int kSeg = 8;
            float h = thick * 0.5f;
            System.Collections.Generic.List<Vector3> verts =
                new System.Collections.Generic.List<Vector3>();
            System.Collections.Generic.List<int> tris =
                new System.Collections.Generic.List<int>();
            // centre top/bottom, then arc top/bottom
            verts.Add(new Vector3(0f, h, 0f));
            verts.Add(new Vector3(0f, -h, 0f));
            for (int i = 0; i <= kSeg; i++)
            {
                float a = (i / (float)kSeg) * Mathf.PI * 0.5f;
                float x = sx * r * Mathf.Cos(a);
                float z = sz * r * Mathf.Sin(a);
                verts.Add(new Vector3(x, h, z));
                verts.Add(new Vector3(x, -h, z));
            }
            for (int i = 0; i < kSeg; i++)
            {
                int t0 = 2 + i * 2, b0 = t0 + 1;
                int t1 = t0 + 2, b1 = t0 + 3;
                tris.AddRange(new[] { 0, t1, t0 });       // top
                tris.AddRange(new[] { 1, b0, b1 });       // bottom
                tris.AddRange(new[] { t0, t1, b0 });      // rim
                tris.AddRange(new[] { t1, b1, b0 });
            }
            int lastT = 2 + kSeg * 2, lastB = lastT + 1;
            tris.AddRange(new[] { 0, 2, 1 });             // cut x
            tris.AddRange(new[] { 2, 3, 1 });
            tris.AddRange(new[] { 0, 1, lastT });         // cut z
            tris.AddRange(new[] { lastT, 1, lastB });
            Mesh mesh = new Mesh();
            mesh.vertices = verts.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }


    // Slides one circular-door slab up on player proximity. Lives on the
    // marker (the carrier); holds the top-level slab by reference.
    // LOCK (option A): Locked is the D3 DF_LOCKED equivalent -- a locked
    // slab never opens on player proximity (checked in ShouldOpen).
    // ForceClose() is the separate D3 DoorwaySetPosition equivalent:
    // drive the slab to position 0 from wherever it is.
    public class CircularDoorController : MonoBehaviour
    {
        private GameObject[] m_parts;
        private Vector3[] m_closedParts;
        private Vector3[] m_openParts;
        private Vector3 m_closedPos;
        private float m_diameter;
        private float m_f; // 0 closed .. 1 open
        private int m_state; // 0 closed, 1 opening, 2 open, 3 closing
        private float m_farTimer;
        private bool m_iris;
        // Half the door's collision thickness along the normal:
        // proximity is measured from the door face (centre
        // plane minus this), never from the centre plane.
        private float m_halfThick =
            CircularDoorPatch.kThickness * 0.5f;
        private bool m_lockedNearLogged;
        private Vector3 m_normal = Vector3.up;
        private float m_openS = 1f;
        private float m_closeS = 1f;
        private float m_stayS = 2f;
        private bool m_gbIgnore = true;
        // Real-model PANI mode (Dec 19 2026 iris).
        private Transform[] m_leaves;
        private Vector3[] m_leafClosed;
        private D3Sidecar.CircularDoorRecord m_rec;
        private GameObject m_fill;
        // Dec 24 2026 prop door (rectangular graft).
        private System.Collections.Generic
            .List<CircularDoorPatch.PropTrack> m_pani;
        private System.Collections.Generic
            .List<CircularDoorPatch.PropTrack> m_rani;
        private float m_rectW, m_rectH, m_animFrames;
        private bool m_scriptHeldOpen;
        private float m_targetF; // script/proximity drive target
        private bool m_playerBeenNear;
        public float Fraction { get { return m_f; } }
        // Dec 28 unit2 S5 save state.
        public int DoorState { get { return m_state; } }
        public float FarTimer { get { return m_farTimer; } }
        internal void RestoreSaveState(float frac,
            int state, bool locked, float farTimer)
        {
            m_f = D3SaveSectionsCore.ClampFrac(frac);
            m_targetF = m_f;
            m_state = D3SaveSectionsCore.DoorStateFor(
                m_f, state);
            m_farTimer = farTimer < 0f ? 0f : farTimer;
            Locked = locked;
            ApplyF();
            CircularDoorPatch.StateRevision++;
        }

        // D3 DF_LOCKED equivalent. Set only via SetLocked (script bridge).
        public bool Locked { get; private set; }
        public bool BlocksGuidebot { get { return Locked && !m_gbIgnore && m_f < 0.9f; } }

        // Wave 2B door-page open/close sounds (sidecar
        // circular_doors[] record matched at build); null =
        // silent slab, as before.
        internal D3Sidecar.DoorSoundsRecord Sounds;

        public Vector3 ClosedPosition { get { return m_closedPos; } }

        internal void Init(GameObject[] parts, float diameter,
                         Vector3 slideDir,
                         D3Sidecar.CircularDoorRecord rec)
        {
            Vector3[] open = new Vector3[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                open[i] = parts[i].transform.position +
                    slideDir.normalized *
                    (diameter + CircularDoorPatch.kOpenClearance);
            InitCommon(parts, open, diameter, rec, false);
        }

        internal void Init(GameObject[] parts, Vector3[] openPos,
                         float diameter,
                         D3Sidecar.CircularDoorRecord rec)
        {
            InitCommon(parts, openPos, diameter, rec, true);
        }

        private void InitCommon(GameObject[] parts,
            Vector3[] openPos, float diameter,
            D3Sidecar.CircularDoorRecord rec, bool iris)
        {
            m_parts = parts;
            m_openParts = openPos;
            m_closedParts = new Vector3[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                m_closedParts[i] = parts[i].transform.position;
            m_closedPos = m_closedParts[0];
            m_diameter = diameter;
            // Plane/radial proximity whenever the portal
            // normal is known (model iris, legacy iris, and
            // normal-known slabs); centre distance only as
            // the no-sidecar fallback.
            m_iris = iris || (rec != null && rec.HasNormal);
            if (rec != null && rec.ThicknessM > 0f)
                m_halfThick = rec.ThicknessM * 0.5f;
            if (rec != null)
            {
                if (rec.HasNormal) m_normal = rec.Normal.normalized;
                m_openS = Mathf.Max(0.05f, rec.OpenS);
                m_closeS = Mathf.Max(0.05f, rec.CloseS);
                m_stayS = Mathf.Max(0f, rec.StayS);
                m_gbIgnore = rec.GbIgnoreLocked;
                Locked = rec.InitialLocked;
            }
            m_state = 0;
            m_f = 0f;
            m_targetF = 0f;
            m_farTimer = 0f;
            for (int i = 0; i < m_parts.Length; i++)
                CircularDoorPatch.AttachHitReceiver(m_parts[i],
                    this);
        }

        internal void InitModel(Transform[] leaves,
            D3Sidecar.CircularDoorRecord rec,
            GameObject fill, float opening)
        {
            m_leaves = leaves;
            m_rec = rec;
            m_fill = fill;
            m_leafClosed = new Vector3[leaves.Length];
            for (int i = 0; i < leaves.Length; i++)
                m_leafClosed[i] = leaves[i].localPosition;
            // m_parts/m_closedParts carry the fill box so the
            // shared state machine + NearDoor work unchanged.
            InitCommon(new[] { fill },
                new[] { fill.transform.position },
                opening, rec, true);
            ApplyF();
        }

        internal void InitPropDoor(
            System.Collections.Generic
                .List<CircularDoorPatch.PropTrack> pani,
            System.Collections.Generic
                .List<CircularDoorPatch.PropTrack> rani,
            GameObject fill, Vector3 pos, float width,
            float height, float thick, Vector3 normal,
            float openS, float closeS, float stayS,
            bool locked, bool gbIgnore, float animFrames)
        {
            m_pani = pani;
            m_rani = rani;
            m_fill = fill;
            m_rectW = width;
            m_rectH = height;
            m_animFrames = animFrames;
            m_leafClosed = new Vector3[pani.Count];
            for (int i = 0; i < pani.Count; i++)
                m_leafClosed[i] = pani[i].Leaf.localPosition;
            m_parts = new[] { fill };
            m_openParts = new[] { pos };
            m_closedParts = new[] { pos };
            m_closedPos = pos;
            m_diameter = Mathf.Max(width, height);
            m_iris = true;
            m_halfThick = thick * 0.5f;
            m_normal = normal;
            m_openS = Mathf.Max(0.05f, openS);
            m_closeS = Mathf.Max(0.05f, closeS);
            m_stayS = Mathf.Max(0f, stayS);
            m_gbIgnore = gbIgnore;
            Locked = locked;
            m_state = 0;
            m_f = 0f;
            m_targetF = 0f;
            m_farTimer = 0f;
            CircularDoorPatch.AttachHitReceiver(fill, this);
            ApplyF();
        }

        // D3 aDoorSetPos: drive to fraction (0 closed
        // .. 1 open) at the door page open/close
        // timing (Dec 30: was an instant snap; the
        // boss reveal slab vanished instead of
        // sliding open over its D3 8 s). State
        // follows the drive; Update steps f.
        public void SetPositionF(float f)
        {
            m_targetF = Mathf.Clamp01(f);
            m_state = CircularDoorPatch
                .DoorSetPosState(m_f, m_targetF);
            // Script-set position holds until the
            // player has been near (arrival).
            m_scriptHeldOpen = m_targetF > 0f;
            m_playerBeenNear = false;
            m_farTimer = 0f;
            if (m_state == 1 || m_state == 3)
                DoorBotSounds.PlayDoorRecordSound(
                    Sounds, m_state == 1, m_closedPos);
            ApplyF();
            CircularDoorPatch.StateRevision++;
            Debug.Log("[CircularDoor] SetPosition drive f=" +
                m_f + " -> " + m_targetF + " over " +
                (m_targetF >= m_f ? m_openS : m_closeS) +
                "s (D3 door timing, no snap) at " +
                m_closedPos + ".");
        }

        private void ApplyF()
        {
            if (m_pani != null)
            {
                float frame = m_f * m_animFrames;
                for (int i = 0; i < m_pani.Count; i++)
                {
                    var track = m_pani[i];
                    if (track.Leaf == null) continue;
                    Vector3 pos = SamplePos(track, frame);
                    track.Leaf.localPosition =
                        m_leafClosed[i] + pos;
                }
                if (m_rani != null)
                    foreach (var track in m_rani)
                    {
                        if (track.Leaf == null) continue;
                        track.Leaf.localRotation =
                            SampleQuat(track, frame);
                    }
                if (m_fill != null)
                {
                    Collider c =
                        m_fill.GetComponent<Collider>();
                    if (c != null) c.enabled = m_f < 0.9f;
                }
                return;
            }
            if (m_leaves != null && m_rec != null)
            {
                // D3 PANI: frame = f * anim_frames, keys are
                // staggered per ring (tiny first), hierarchy
                // makes offsets cumulative. Linear in f: the
                // stagger IS the easing.
                float frame = m_f * m_rec.AnimFrames;
                for (int i = 0; i < m_leaves.Length; i++)
                {
                    if (m_leaves[i] == null) continue;
                    var track = m_rec.Pani[i];
                    Vector3 pos = track.Pos[track.Pos.Length - 1];
                    if (frame <= track.Frames[0])
                        pos = track.Pos[0];
                    else
                    {
                        for (int k = 1; k < track.Frames.Length; k++)
                        {
                            if (frame <= track.Frames[k])
                            {
                                float span = track.Frames[k]
                                    - track.Frames[k - 1];
                                float a = span > 0f
                                    ? (frame - track.Frames[k - 1])
                                        / span
                                    : 1f;
                                pos = Vector3.Lerp(
                                    track.Pos[k - 1],
                                    track.Pos[k], a);
                                break;
                            }
                        }
                    }
                    m_leaves[i].localPosition =
                        m_leafClosed[i] + pos;
                }
                // Fill collision: solid while the rings cover
                // the bore, clear once telescoped open.
                if (m_fill != null)
                {
                    Collider c =
                        m_fill.GetComponent<Collider>();
                    if (c != null) c.enabled = m_f < 0.9f;
                }
                return;
            }
            // Ease-out: D3 tiny rings move first, centre opens
            // early in the 4 s TransferDoor travel.
            float e = 1f - (1f - m_f) * (1f - m_f);
            for (int i = 0; i < m_parts.Length; i++)
                if (m_parts[i] != null)
                    m_parts[i].transform.position = Vector3.Lerp(
                        m_closedParts[i], m_openParts[i], e);
        }

        private static Vector3 SamplePos(
            CircularDoorPatch.PropTrack track, float frame)
        {
            if (frame <= track.Frames[0]) return track.Pos[0];
            for (int k = 1; k < track.Frames.Length; k++)
            {
                if (frame <= track.Frames[k])
                {
                    float span = track.Frames[k] -
                        track.Frames[k - 1];
                    float a = span > 0f
                        ? (frame - track.Frames[k - 1]) / span
                        : 1f;
                    return Vector3.Lerp(track.Pos[k - 1],
                        track.Pos[k], a);
                }
            }
            return track.Pos[track.Pos.Length - 1];
        }

        private static Quaternion SampleQuat(
            CircularDoorPatch.PropTrack track, float frame)
        {
            if (frame <= track.Frames[0])
                return track.Quats[0];
            for (int k = 1; k < track.Frames.Length; k++)
            {
                if (frame <= track.Frames[k])
                {
                    float span = track.Frames[k] -
                        track.Frames[k - 1];
                    float a = span > 0f
                        ? (frame - track.Frames[k - 1]) / span
                        : 1f;
                    return Quaternion.Slerp(
                        track.Quats[k - 1], track.Quats[k], a);
                }
            }
            return track.Quats[track.Quats.Length - 1];
        }

        // D3 aDoorActivate equivalent: DoorwayActivate does not
        // check the lock (doorway.cpp); script 114 timer16
        // activates the DockingDoor for the shuttle.
        public void Activate()
        {
            if (m_parts == null || m_state == 1 || m_state == 2)
                return;
            m_targetF = 1f;
            m_state = 1;
            CircularDoorPatch.StateRevision++;
            DoorBotSounds.PlayDoorRecordSound(Sounds, true,
                m_closedPos);
            Debug.Log("[CircularDoor] Activate (script) iris/slab at "
                + m_closedPos + ".");
        }

        // D3 EVT_COLLIDE open (Dec 26 2026): a weapon/ship/robot
        // hit on the fill opens an unlocked slab from closed or
        // closing, and resets the stay timer while open (stock
        // OpenDoor timer reset). Locked refuses (DF_LOCKED).
        internal bool TryCollideOpen(int layer, bool guidebot)
        {
            if (m_parts == null) return false;
            if (!CircularDoorPatch.CollideOpenDecision(layer,
                    Locked, guidebot))
                return false;
            if (m_state == 2) { m_farTimer = 0f; return true; }
            if (m_state == 1) return true;
            m_targetF = 1f;
            m_state = 1;
            m_farTimer = 0f;
            CircularDoorPatch.StateRevision++;
            DoorBotSounds.PlayDoorRecordSound(Sounds, true,
                m_closedPos);
            Debug.Log("[CircularDoor] Collide-open slab at "
                + m_closedPos + " layer " + layer
                + " (D3 EVT_COLLIDE).");
            return true;
        }

        // D3 DoorwayLockUnlock equivalent: set the flag only, do not move
        // the slab. The lock path (ScriptDoorLock postfix) calls
        // ForceClose() separately, mirroring stock ScriptDoorLock
        // (LockType = LOCKED + ForceClose() on a DoorAnimating).
        public void SetLocked(bool locked)
        {
            if (Locked == locked) return;
            Locked = locked;
            CircularDoorPatch.StateRevision++;
            Debug.Log("[CircularDoor] " + (locked ? "Locked" : "Unlocked")
                + " slab at " + m_closedPos + ".");
        }

        // D3 DoorwaySetPosition equivalent: drive the slab to position 0
        // (closed) from wherever it is, reversing a mid-open smoothly.
        // No-op when already closed. Does not check for a ship in the
        // doorway (D3's auto-close does; ours does not -- small polish
        // gap, same as a stock DoorAnimating ForceClose()).
        public void ForceClose()
        {
            if (m_parts == null) return;
            if (m_state == 0) return;
            if (m_f <= 0.001f)
            {
                m_f = 0f; ApplyF();
                m_state = 0; m_farTimer = 0f;
                return;
            }
            if (m_state == 1 || m_state == 2)
                DoorBotSounds.PlayDoorRecordSound(Sounds, false,
                    m_closedPos);
            m_targetF = 0f;
            m_state = 3;
            m_farTimer = 0f;
            Debug.Log("[CircularDoor] Force-closing slab at "
                + m_closedPos + ".");
        }

        // D3 DF_GB_IGNORE_LOCKED equivalent: the GuideBot routes through
        // locked doors by design. Fail-open: no bot (null / destroyed /
        // any exception) means "no bot near", stock behaviour.
        // Near the disc, not just its centre: SURFACE plane
        // distance < planeMax and radial distance within the
        // disc + radialExtra. Surface = centre-plane distance
        // minus half the collision thickness, so a thick
        // model door (L2 TransferDoor fill 4.064 m) triggers
        // before the ship bumps its face, exactly like a thin
        // slab. Centre-plane distance made the trigger
        // unreachable once the fill went solid on layer 17
        // (face 2.032 m + ship radius 1.0 m > 3.0 m test).
        private bool NearDoor(Vector3 pos, float planeMax,
                              float radialExtra)
        {
            if (!m_iris)
                return Vector3.Distance(pos, m_closedPos) <
                    planeMax + m_halfThick;
            Vector3 rel = pos - m_closedPos;
            float plane = Mathf.Abs(Vector3.Dot(rel, m_normal));
            float surface = Mathf.Max(0f, plane - m_halfThick);
            float radial = Mathf.Sqrt(Mathf.Max(0f,
                rel.sqrMagnitude - plane * plane));
            return surface < planeMax &&
                radial < m_diameter * 0.5f + radialExtra;
        }

        private bool GuideBotNear()
        {
            try
            {
                Robot bot = Robot.m_guidebot;
                if (bot == null) return false;
                return NearDoor(bot.transform.position,
                    CircularDoorPatch.kOpenDistance, 1.5f);
            }
            catch (System.Exception)
            {
                return false;
            }
        }

        private bool ShouldOpen(Vector3 playerPos)
        {
            bool playerNear = NearDoor(playerPos,
                CircularDoorPatch.kOpenDistance, 1.5f);
            if (!playerNear) m_lockedNearLogged = false;
            if (playerNear && Locked && !m_lockedNearLogged)
            {
                // Diagnosis only (Dec 21 2026: an unlocked iris
                // that never opened looked exactly like a
                // locked one from underneath). One line per
                // approach; no gameplay effect.
                m_lockedNearLogged = true;
                Debug.Log("[CircularDoor] Player near LOCKED "
                    + "slab at " + m_closedPos
                    + " (proximity will not open it).");
            }
            if (playerNear && !Locked) return true;
            if (Locked && !m_gbIgnore) return false;
            return GuideBotNear();
        }

        void Update()
        {
            if (m_parts == null) return;
            // Animation sync (Dec 20 2026: intermittent
            // iris animation): leaves+fill always match
            // state, even after chunk/relevance toggles or
            // save/load rebind interrupted a transition.
            ApplyF();
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null) return;
            Vector3 pos = ship.transform.position;

            if (m_state == 0) // closed
            {
                if (ShouldOpen(pos))
                {
                    m_targetF = 1f;
                    m_state = 1;
                    DoorBotSounds.PlayDoorRecordSound(Sounds,
                        true, m_closedPos);
                    Debug.Log("[CircularDoor] Opening slab at "
                        + m_closedPos + " f=" + m_f + ".");
                }
            }
            else if (m_state == 1) // opening
            {
                m_f = CircularDoorPatch.DoorSetPosStep(
                    m_f, m_targetF, Time.deltaTime,
                    m_openS, m_closeS);
                ApplyF();
                if (m_f >= m_targetF - 0.001f)
                {
                    m_state = 2; m_farTimer = 0f;
                    Debug.Log("[CircularDoor] Open slab at "
                        + m_closedPos + " f=" + m_f + ".");
                }
            }
            else if (m_state == 2) // open
            {
                bool near = NearDoor(pos,
                    CircularDoorPatch.kCloseDistance, 3.0f) ||
                    GuideBotNear();
                if (near) m_playerBeenNear = true;
                if (CircularDoorPatch
                        .ScriptHeldOpenBlocksClose(
                            m_scriptHeldOpen,
                            m_playerBeenNear))
                {
                    m_farTimer = 0f;
                }
                else if (!near)
                {
                    m_farTimer += Time.deltaTime;
                    if (m_farTimer >= m_stayS)
                    {
                        m_targetF = 0f;
                        m_state = 3;
                        DoorBotSounds.PlayDoorRecordSound(
                            Sounds, false, m_closedPos);
                        Debug.Log("[CircularDoor] Closing slab at "
                            + m_closedPos + " f=" + m_f + ".");
                    }
                }
                else m_farTimer = 0f;
            }
            else // closing
            {
                if (ShouldOpen(pos))
                {
                    m_targetF = 1f;
                    m_state = 1;
                    DoorBotSounds.PlayDoorRecordSound(Sounds,
                        true, m_closedPos);
                    return;
                }
                m_f = CircularDoorPatch.DoorSetPosStep(
                    m_f, m_targetF, Time.deltaTime,
                    m_openS, m_closeS);
                ApplyF();
                if (m_f <= m_targetF + 0.001f)
                {
                    m_state = m_targetF <= 0f ? 0 : 2;
                    Debug.Log("[CircularDoor] Closed slab at "
                        + m_closedPos + " f=" + m_f + ".");
                }
            }
        }

        private static float SmoothStep(float t)
        {
            return t * t * (3f - 2f * t);
        }
    }

    // Forwards fill/part collide+trigger hits to the controller
    // (Dec 26 2026 shoot-to-open). The projectile carries the
    // rigidbody; Unity delivers OnCollisionEnter to both GOs,
    // the same path stock DoorAnimatingPart relies on.
    public class CircularDoorHitReceiver : MonoBehaviour
    {
        internal CircularDoorController Controller;

        private void Forward(GameObject other)
        {
            try
            {
                if (Controller == null || other == null) return;
                Controller.TryCollideOpen(other.layer,
                    other.CompareTag("GuideBot"));
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] hit receiver failed "
                    + "(fail open): " + ex.Message);
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (collision != null && collision.collider != null)
                Forward(collision.collider.gameObject);
        }

        private void OnTriggerEnter(Collider other)
        {
            if (other != null) Forward(other.gameObject);
        }
    }

    // D3 doors are not destroyed by shooting: swallow all damage on a
    // circular-door marker. Fail-open to stock on any exception.
    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    public static class CircularDoorDamagePatch
    {
        static bool Prefix(Destroyable __instance, DamageInfo di)
        {
            try
            {
                if (__instance != null
                    && __instance.m_explode_type == Destroyable.ExplodeType.SWITCH
                    && __instance.m_special_index == CircularDoorPatch.kCircularDoorSpecialIndex)
                {
                    // Hitscan/damage route (Dec 26 2026): a
                    // player/robot weapon hit opens the slab
                    // (D3 EVT_COLLIDE), damage still swallowed.
                    CircularDoorController ctl = __instance
                        .GetComponent<CircularDoorController>();
                    if (ctl != null && di.owner != null
                        && (di.owner.GetComponent<PlayerShip>()
                                != null
                            || di.owner.GetComponent<Robot>()
                                != null))
                        ctl.TryCollideOpen(
                            di.owner.GetComponent<PlayerShip>()
                                != null ? 12 : 13, false);
                    Debug.Log("[CircularDoor] Swallowed damage on circular-door marker (doors are not destroyed by shooting).");
                    return false;
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] ApplyDamage prefix failed (fail open to stock): " + ex.ToString());
            }
            return true;
        }
    }

    // Step 3 lock bridge (option A): the door scripts speak only DoorBase
    // (ScriptDoorLock/Unlock do GetComponentInChildren<DoorBase> on each
    // linked GO; a circular carrier has none, so stock silently skips
    // it). These postfixes translate the script to the slab: for each
    // linked GO that carries a CircularDoorController (i.e. a circular
    // marker), drive the controller. Chosen over a DoorBase adapter:
    // DoorBase is abstract with engine-side registration (segment,
    // renderers, chunking) and an adapter would not be a DoorAnimating,
    // so stock ForceClose() would never fire on it -- the postfix calls
    // the controller's lock + force-close directly, and touches nothing
    // in the engine's door system. Fail-open everywhere: a linked GO
    // without a controller is ignored (stock behaviour), and any
    // exception leaves the slab exactly as it is.
    //
    // Semantics mirror stock exactly:
    // - Lock (DOOR_LOCK): SetLocked(true) + ForceClose() -- stock
    //   ScriptDoorLock sets LockType = LOCKED and calls ForceClose()
    //   on a DoorAnimating. This is the login sequence's close: the
    //   slab shuts and stays shut.
    // - Unlock (DOOR_CLOSE, which the editor maps to
    //   entity_script_door_unlock): SetLocked(false) only -- stock
    //   ScriptDoorUnlock sets LockType = NONE and does not move the
    //   door. NOTE the DOOR_CLOSE entities never fire in the base game
    //   either: ScriptDoorLock never forwards ActivateScriptLink to its
    //   link1/link3, so they are dormant wiring kept for completeness;
    //   the actual close in the login sequence is the lock's
    //   ForceClose() above, not these scripts.
    [HarmonyPatch(typeof(ScriptDoorLock), "ActivateScript")]
    public static class CircularDoorLockPatch
    {
        static void Postfix(ScriptDoorLock __instance)
        {
            try
            {
                if (__instance == null) return;
                foreach (GameObject go in __instance.c_go_link)
                {
                    if (go == null) continue;
                    CircularDoorController ctl = go.GetComponent<CircularDoorController>();
                    if (ctl == null) continue;
                    ctl.SetLocked(true);
                    ctl.ForceClose();
                    Debug.Log("[CircularDoor] Lock script locked + force-closed slab at "
                        + ctl.ClosedPosition + ".");
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] ScriptDoorLock postfix failed (fail open, slab unchanged): " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(ScriptDoorUnlock), "ActivateScript")]
    public static class CircularDoorUnlockPatch
    {
        static void Postfix(ScriptDoorUnlock __instance)
        {
            try
            {
                if (__instance == null) return;
                foreach (GameObject go in __instance.c_go_link)
                {
                    if (go == null) continue;
                    CircularDoorController ctl = go.GetComponent<CircularDoorController>();
                    if (ctl == null) continue;
                    ctl.SetLocked(false);
                    Debug.Log("[CircularDoor] Unlock script unlocked slab at "
                        + ctl.ClosedPosition + ".");
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[CircularDoor] ScriptDoorUnlock postfix failed (fail open, slab unchanged): " + ex.ToString());
            }
        }
    }
}
