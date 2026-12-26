using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GameMod
{
    // Matcen D3-bot hook (Dec 3, 2026 -- matcen spawns REAL D3 squid models,
    // DLL track; see ~/workspace/flight-video/matcen-d3bots-2026-12-03.md
    // and the Dec 3 investigation
    // ~/workspace/flight-video/matcen-destructible-and-real-d3-bots-2026-12-03.md).
    //
    // Why: the v1 skin hook (MatcenSkinFix.cs) re-textures the STOCK RECOILB
    // mesh with the D3 squid's body texture. The real D3 squid MODEL
    // (mesh_enemy_squid, 9 submeshes, 9 fi_mat_squid_* materials) is already
    // baked in the poc bundle and placed bots already ARE D3 squids
    // (flight-proven Nov 13/15). This hook makes matcen spawns real squids
    // too -- same hook point as v1 (Postfix on Robot.SpawnRobotFromMatcen),
    // running AFTER the v1 postfix (HarmonyAfter), so the v1 skin is the
    // fallback when the graft cannot run.
    //
    // Why a GRAFT, not a MeshFilter.sharedMesh swap (the spec's approach A
    // as literally written): the stock RECOILB has NO single body
    // MeshFilter. It is a 29-part hierarchy (core, arms, guns, armor,
    // head, wings -- every part 1 submesh, all mat_recoil_1r) under
    // bot_Recoil_B, plus 4 fx thrusters and a headlight. There is no one
    // mesh to swap. The graft instead hides the whole stock visual set
    // and adds ONE child (D3SquidBody) carrying the poc mesh + materials.
    // Proven on disk (Dec 3, UnityPy inventories of the deployed poc
    // SHA-256 3bd7bbd0... and the stock resources.assets):
    //   - poc entity_enemy_RecoilB: root (Robot, Rigidbody mass 40) +
    //     _level_collider (Sphere r=0.77) + _fire_pos0/1 at
    //     (0.3222, -0.0111, 0.3207) + GEO (5 lights) + body
    //     (MeshFilter mesh_enemy_squid, 9 submeshes, 235 tris;
    //     MeshRenderer 9x fi_mat_squid_0..8; SphereCollider r=0.77 at
    //     the mesh bounds center). Root scale 1.0. NO Animator.
    //   - stock entity_enemy_RecoilB: root scale 1.08, Rigidbody mass 90,
    //     bot_Recoil_B (Animator) -> recoil_root -> 25 body parts
    //     (each 1 submesh, mat_recoil_1r, own BoxCollider) + 4 _fire_pos
    //     (under armL/armR) + _level_collider (Capsule r=0.93 h=2.62 AND
    //     Sphere r=1.15, root child) + 4 fx thrusters (thruster_glow1) +
    //     fx_headlight1 (Light + ProFlare).
    //
    // How the graft works (all in the SpawnRobotFromMatcen Postfix, after
    // v1 has skinned as fallback):
    //   1. Resolve the poc prefab from the PostLoadCleanup snapshot
    //      (GameObject assets by name -- the prefab is in
    //      m_assetDatabaseAssets because the level's placed squids load
    //      it via Cmd 13; the .sp carries entity_enemy_RecoilB exactly
    //      once, the Cmd 13 load -- the mesh itself is NOT loaded
    //      separately, so it is taken FROM the prefab's body MeshFilter).
    //   2. Hide the stock visual set by GameObject deactivation (NOT
    //      renderer.enabled -- Robot.UnhideMesh re-enables every renderer
    //      in RobotHelper.m_renderers 2 frames after spawn, so
    //      renderer.enabled=false would NOT stick):
    //        - every descendant GO with a MeshRenderer whose name does
    //          NOT start with "fx_" (the 25 body parts) -> SetActive(false)
    //        - every descendant GO whose name starts with "fx_" and has a
    //          MeshRenderer or Light (4 thrusters + headlight) ->
    //          SetActive(false) (the rear thruster floats above the
    //          squid, the headlight floats in front of it)
    //      Colliders: the part BoxColliders deactivate with their GOs,
    //      and the root _level_collider is layer Enemy_Level (15), which
    //      the shipped physics matrix NEVER collides with Player_Proj
    //      (12) -- so a graft with no collider of its own is unhittable
    //      by primaries (flight Dec 3: 8 grafted squids, 0 primary kills,
    //      missiles only). The graft child therefore gets a SphereCollider
    //      copied from the poc body's own collider (r=0.77 for RECOILB)
    //      AND its layer set to the robot root's layer (Enemy_Mesh, 11 --
    //      a fresh GameObject is Default (0), which also never collides
    //      with Player_Proj). The Animator stays (inactive
    //      parent, c_anim non-null -- no NRE risk, unlike a missing
    //      Animator). The Rigidbody (mass 90), Robot state, and
    //      RobotHelper.m_renderers/m_materials stay stock.
    //   3. Add child D3SquidBody (MeshFilter sharedMesh=mesh_enemy_squid,
    //      MeshRenderer sharedMaterials=the 9 poc materials, shadow/probe
    //      flags copied from the poc body renderer) PLUS a SphereCollider
    //      copied from the poc body's own collider, with the child's layer
    //      set to the robot root's layer (Enemy_Mesh) -- this is the
    //      graft's hitbox; without it primaries pass through (see above).
    //      The child inherits
    //      the stock root's 1.08 scale, so the squid renders 8% larger
    //      than placed squids (scale 1.0) -- accepted: visual == hitbox
    //      (stock colliders are also 1.08x), and 8% is invisible in
    //      flight. The graft renderer is deliberately NOT added to
    //      RobotHelper.m_renderers (HideMesh/UnhideMesh/ChangeMaterial
    //      then cannot touch it; the squid stays visible through the
    //      2-frame spawn hide -- 33 ms, imperceptible -- and takes no
    //      damage flash, same as placed squids' shared materials).
    //   4. fire_pos = [root, root] -- placed-bot parity. The stock
    //      fire_pos (4 gun tips at ~(+/-1.29, -1.17, +2.04) in root
    //      space) sit ~1.7 m ahead of the squid's nose; the converter
    //      sets placed poc bots' fire_pos to the root Transform (Cmd 10,
    //      d3_post.py) because the bundle's serialised fire_pos is empty,
    //      and placed squids fire cleanly with it. The %= 6 indexing in
    //      DoBoss1Firing is boss-only; RECOILB never calls it (placed
    //      bots already prove length-2 fire_pos is safe for this type).
    //   5. m_materials is LEFT as v1 set it (per-spawn D3 clones on the
    //      hidden stock renderers). The graft renderer's poc materials
    //      are SHARED bundle assets and must never be pointed at by
    //      m_materials (the per-frame damage-flash writes would then
    //      mutate materials shared with every placed squid).
    //
    // Dec 16 2026 flight (invisible, unhittable matcen Squids
    // shooting green plasma): the poc prefabs are no longer a
    // single body mesh. Bot-completion rigs split every enemy
    // into body (SphereCollider, no renderer) -> moving_smN
    // mesh parts (renderers, no colliders) -- census of the
    // deployed poc ab539b34: 19/20 entity_enemy_* prefabs have
    // exactly that shape (Swatter excepted). The old graft took
    // the FIRST MeshFilter (moving_sm0), found no SphereCollider
    // on it, and failed -- but only AFTER HideStockVisuals had
    // deactivated the stock body, and failure never restored
    // it. Result: no visible mesh, part colliders inactive,
    // only the Enemy_Level collider left (never collides with
    // Player_Proj), robot logic/weapons unaffected. The graft
    // now (a) validates the poc body subtree BEFORE touching
    // the stock robot, (b) clones the whole body subtree
    // (rig + collider, so BotKeyframeDriver can bind the
    // moving_smN tracks exactly as on placed bots), and
    // (c) restores every hidden stock GO on any failure after
    // hiding. Fail-open means the v1 skin stands VISIBLE and
    // hittable, never invisible.
    //
    // Scope: m_special_props == NONE only (same as v1). SUPER/VARIANT
    // spawns are left stock. Fail-open everywhere: no prefab snapshot /
    // no sidecar match / graft validation failure -> the v1 skin stands
    // and one log line says why. This hook changes NO gameplay state
    // (Robot, Rigidbody, colliders, fire logic all stay stock); it
    // changes only which meshes render and where shots originate.
    public static class MatcenD3BotFix
    {
        public const string kTag = "[MatcenD3Bot]";
        private const float kMatchToleranceM = 0.05f; // same as MatcenSkinFix
        private const string kGraftChildName = "D3MatcenBody";
        private const string kLegacyGraftChildName = "D3SquidBody";

        // Snapshot of the poc prefabs (GameObject assets by name, case-
        // insensitive), taken by the Prefix on PostLoadCleanup BEFORE the
        // original body clears m_assetDatabaseAssets. Kept for the level's
        // lifetime; re-populated fresh on each load.
        private static readonly Dictionary<string, GameObject> s_prefabSnapshot =
            new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

        // Sidecar entries (my own copy -- MatcenSkinFix keeps its own
        // private list; this hook re-parses the same file once per level
        // so MatcenSkinFix.cs stays byte-identical).
        private static readonly List<MatcenSkinFix.MatcenSkinEntry> s_entries =
            new List<MatcenSkinFix.MatcenSkinEntry>();

        // ---- Pure helpers (harness-testable, no Unity runtime) ----

        // Poc prefab name for a robot type: "entity_enemy_" + the enum
        // name. The poc names differ only in case (RECOILB ->
        // entity_enemy_RecoilB), so the lookup is case-insensitive.
        internal static string PrefabNameFor(EnemyType robotType)
        {
            return "entity_enemy_" + robotType.ToString();
        }

        // Save-load restore (D3SaveRobotIdentity): poc
        // prefab by saved D3 name from the PostLoadCleanup
        // snapshot (case-insensitive: saved names are
        // lowercase, poc names capitalised).
        internal static bool TryGetPrefab(string name,
            out GameObject prefab)
        {
            prefab = null;
            if (string.IsNullOrEmpty(name))
                return false;
            return s_prefabSnapshot.TryGetValue(name,
                out prefab) && prefab != null;
        }

        // True when this robot already carries a grafted
        // D3 body child (matcen spawn or save-load restore).
        internal static bool HasGraft(Robot robot)
        {
            if (robot == null || robot.transform == null)
                return false;
            for (int i = 0; i < robot.transform.childCount;
                 i++)
            {
                Transform child =
                    robot.transform.GetChild(i);
                if (child != null &&
                    IsGraftChildName(child.name))
                    return true;
            }
            return false;
        }

        internal static bool IsFxName(string name)
        {
            return !string.IsNullOrEmpty(name) &&
                name.StartsWith("fx_", StringComparison.Ordinal);
        }

        // Hide rule, body pass: a descendant GO with a MeshRenderer whose
        // name is NOT fx_ (a stock body part).
        internal static bool ShouldHideBody(string goName, bool hasRenderer)
        {
            return hasRenderer && !IsFxName(goName);
        }

        // Hide rule, fx pass: a descendant GO named fx_* with a
        // MeshRenderer or a Light (thruster glow / thruster light /
        // headlight + flare).
        internal static bool ShouldHideFx(string goName, bool hasRenderer, bool hasLight)
        {
            return IsFxName(goName) && (hasRenderer || hasLight);
        }

        // Graft validation: the poc materials must line up 1:1 with the
        // mesh's submeshes, with no null slot (a null would render a
        // submesh with the wrong material or crash the assignment).
        internal static bool MaterialsMatchMesh(int subMeshCount, Material[] mats)
        {
            if (subMeshCount <= 0 || mats == null || mats.Length != subMeshCount)
                return false;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null)
                    return false;
            }
            return true;
        }

        // Poc body subtree identification (Dec 16 rig shape):
        // the direct child named "body" carries the solid
        // collider; its moving_smN descendants carry the
        // renderers and the keyframe tracks.
        internal static bool IsPocBodyName(string name)
        {
            return string.Equals(name, "body",
                StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsTrackChildName(string name)
        {
            return !string.IsNullOrEmpty(name) &&
                name.StartsWith("moving_sm", StringComparison.Ordinal);
        }

        internal static bool IsGraftChildName(string name)
        {
            return name == kGraftChildName ||
                name == kLegacyGraftChildName;
        }

        // Graft plan gate, evaluated BEFORE the stock robot is
        // touched: a body subtree with at least one renderer,
        // every renderer mesh/material-matched, and a solid
        // (non-trigger) collider on the body root. Anything
        // less leaves the v1 skin standing, visible/hittable.
        internal static bool GraftPlanValid(bool bodyFound,
            int rendererCount, int badRendererCount,
            bool hasSolidCollider)
        {
            return bodyFound && rendererCount > 0 &&
                badRendererCount == 0 && hasSolidCollider;
        }

        // ---- Runtime: prefab snapshot ----

        // Prefix: snapshot the GameObject assets (poc prefabs) BEFORE the
        // original PostLoadCleanup body clears m_assetDatabaseAssets.
        // Runs before the original method body; independent of the v1
        // material snapshot (different dictionary, no ordering dependency).
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixMatcenD3Bot)]
        public static class SnapshotPrefabsPatch
        {
            private static void Prefix(
                UserLevelLoader __instance,
                Dictionary<Guid, UnityEngine.Object> ___m_assetDatabaseAssets)
            {
                try
                {
                    s_prefabSnapshot.Clear();
                    if (__instance == null || ___m_assetDatabaseAssets == null)
                        return;
                    foreach (KeyValuePair<Guid, UnityEngine.Object> kv in ___m_assetDatabaseAssets)
                    {
                        GameObject go = kv.Value as GameObject;
                        if (go != null && !string.IsNullOrEmpty(go.name))
                            s_prefabSnapshot[go.name] = go;
                    }
                    int levelRefs = s_prefabSnapshot.Count;
                    // Dec 24 2026 L5 addendum (Jason: matcen
                    // bots pushing out but stock, not D3):
                    // m_assetDatabaseAssets only carries
                    // prefabs the level .sp references (L5
                    // snapshot 14, no entity_enemy_RecoilB
                    // because no placed squid), while the
                    // poc bundle itself HAS
                    // entity_enemy_RecoilB (UnityPy census).
                    // Same asset-reachability class as the
                    // train hazard texture. Merge poc bundle
                    // prefabs while the bundle is still
                    // loaded (SwitchGraft.Preload precedent:
                    // LoadAllAssets<GameObject> on poc).
                    // Fail-open: any failure leaves the
                    // level-ref snapshot standing.
                    int bundleAdded = 0;
                    try
                    {
                        foreach (AssetBundle bundle in
                                 AssetBundle
                                     .GetAllLoadedAssetBundles())
                        {
                            if (bundle == null ||
                                bundle.name == null ||
                                !bundle.name.ToLowerInvariant()
                                    .Contains("poc"))
                                continue;
                            foreach (GameObject go in
                                     bundle
                                     .LoadAllAssets<GameObject>())
                            {
                                if (go == null ||
                                    string.IsNullOrEmpty(go.name))
                                    continue;
                                if (!s_prefabSnapshot
                                        .ContainsKey(go.name))
                                {
                                    s_prefabSnapshot[go.name] = go;
                                    bundleAdded++;
                                }
                            }
                        }
                    }
                    catch (Exception ex2)
                    {
                        Debug.Log(kTag + " poc prefab merge" +
                            " failed (fail open): " +
                            ex2.Message);
                    }
                    Debug.Log(kTag + " prefab snapshot: " + s_prefabSnapshot.Count + " GameObjects (level refs " + levelRefs + ", poc bundle +" + bundleAdded + ")");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " prefab snapshot failed (fail open): " + ex.Message);
                    s_prefabSnapshot.Clear();
                }
            }
        }

        // Postfix: load + parse the sidecar once per level load (same file
        // v1 reads, via v1's own loader/parser -- one extra parse, no
        // drift, MatcenSkinFix.cs untouched).
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPostfixMatcenD3Bot)]
        public static class LoadSidecarPatch2
        {
            private static void Postfix(UserLevelLoader __instance)
            {
                try
                {
                    s_entries.Clear();
                    if (__instance == null)
                        return;
                    string text = MatcenSkinFix.LoadMatcenSkinData();
                    if (string.IsNullOrEmpty(text))
                        return;
                    List<MatcenSkinFix.MatcenSkinEntry> parsed = MatcenSkinFix.ParseSidecar(text);
                    s_entries.AddRange(parsed);
                    Debug.Log(kTag + " sidecar: " + s_entries.Count + " matcen(s)");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " sidecar load failed (fail open): " + ex.Message);
                    s_entries.Clear();
                }
            }
        }

        // ---- Runtime: per-spawn graft ----

        internal struct GraftCounts
        {
            public int hiddenBody;
            public int hiddenFx;
            public int renderers;
            public int tracks;
            public int subMeshes;
            public int materials;
            public int colliderLayer;
            public float colliderRadius;
            public string colliderKind;
        }

        // Collect the stock visual GOs the graft would hide
        // (body pass + fx pass, see header). Collected BEFORE
        // the graft clone is parented so the clone's own
        // moving_smN renderers can never enter the list, and
        // kept so any later failure can restore every GO --
        // the Dec 16 invisible-Squid bug was hiding first and
        // validating after, with no restore.
        internal static List<GameObject> CollectStockVisuals(
            Robot robot, out GraftCounts counts)
        {
            counts = new GraftCounts();
            List<GameObject> hide = new List<GameObject>();
            if (robot == null || robot.transform == null)
                return hide;
            Transform[] all = robot.GetComponentsInChildren<Transform>(true);
            if (all == null)
                return hide;
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t == robot.transform)
                    continue;
                // Never collect a previous graft's subtree
                // (pooled robot reuse): walk ancestors.
                bool inGraft = false;
                for (Transform a = t; a != null && a != robot.transform;
                     a = a.parent)
                {
                    if (IsGraftChildName(a.name)) { inGraft = true; break; }
                }
                if (inGraft)
                    continue;
                GameObject go = t.gameObject;
                if (go == null)
                    continue;
                bool hasRenderer = false;
                bool hasLight = false;
                try { hasRenderer = go.GetComponent<MeshRenderer>() != null; } catch { }
                try { hasLight = go.GetComponent<Light>() != null; } catch { }
                if (ShouldHideBody(go.name, hasRenderer))
                {
                    hide.Add(go);
                    counts.hiddenBody++;
                }
                else if (ShouldHideFx(go.name, hasRenderer, hasLight))
                {
                    hide.Add(go);
                    counts.hiddenFx++;
                }
            }
            return hide;
        }

        private static void SetStockVisualsActive(
            List<GameObject> visuals, bool active)
        {
            if (visuals == null)
                return;
            for (int i = 0; i < visuals.Count; i++)
            {
                try
                {
                    if (visuals[i] != null)
                        visuals[i].SetActive(active);
                }
                catch (Exception)
                {
                    // One GO failing never aborts the rest.
                }
            }
        }

        // Resolve the poc body subtree: direct child named
        // "body" (the rig shape), else any descendant so named.
        private static Transform ResolvePocBody(GameObject pocPrefab)
        {
            if (pocPrefab == null || pocPrefab.transform == null)
                return null;
            Transform root = pocPrefab.transform;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child != null && IsPocBodyName(child.name))
                    return child;
            }
            Transform[] all =
                pocPrefab.GetComponentsInChildren<Transform>(true);
            if (all != null)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i] != root &&
                        IsPocBodyName(all[i].name))
                        return all[i];
                }
            }
            return null;
        }

        // Validate a poc body subtree and count what the graft
        // would carry. Pure read: touches nothing.
        private static bool ValidatePocBody(Transform body,
            out GraftCounts counts, out string reason)
        {
            counts = new GraftCounts();
            reason = null;
            if (body == null)
            {
                reason = "no poc body";
                return false;
            }
            MeshRenderer[] renderers =
                body.GetComponentsInChildren<MeshRenderer>(true);
            int bad = 0;
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    MeshRenderer r = renderers[i];
                    MeshFilter mf = r == null
                        ? null : r.GetComponent<MeshFilter>();
                    if (r == null || mf == null || mf.sharedMesh == null ||
                        !MaterialsMatchMesh(mf.sharedMesh.subMeshCount,
                            r.sharedMaterials))
                    {
                        bad++;
                        continue;
                    }
                    counts.renderers++;
                    counts.subMeshes += mf.sharedMesh.subMeshCount;
                    counts.materials += r.sharedMaterials.Length;
                }
            }
            Transform[] all =
                body.GetComponentsInChildren<Transform>(true);
            if (all != null)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && IsTrackChildName(all[i].name))
                        counts.tracks++;
                }
            }
            Collider col = body.GetComponent<Collider>();
            bool solid = col != null && col.enabled && !col.isTrigger;
            if (solid)
            {
                counts.colliderKind = col.GetType().Name;
                SphereCollider sphere = col as SphereCollider;
                CapsuleCollider capsule = col as CapsuleCollider;
                BoxCollider box = col as BoxCollider;
                if (sphere != null)
                    counts.colliderRadius = sphere.radius;
                else if (capsule != null)
                    counts.colliderRadius = capsule.radius;
                else if (box != null)
                    counts.colliderRadius = box.size.magnitude * 0.5f;
            }
            int rendererTotal = renderers == null ? 0 : renderers.Length;
            if (!GraftPlanValid(true, rendererTotal, bad, solid))
            {
                reason = !solid
                    ? "no poc body collider"
                    : "poc body renderer mismatch " + bad + "/" +
                      rendererTotal;
                return false;
            }
            return true;
        }

        // Strip anything non-visual from the clone defensively
        // (census of the deployed poc: body subtrees carry no
        // MonoBehaviour/Rigidbody/Light today; a future poc
        // must not smuggle a second Robot/AI/light in).
        private static void StripNonVisual(GameObject clone)
        {
            Component[] comps =
                clone.GetComponentsInChildren<Component>(true);
            if (comps == null)
                return;
            for (int i = 0; i < comps.Length; i++)
            {
                Component c = comps[i];
                if (c == null || c is Transform || c is MeshFilter ||
                    c is MeshRenderer || c is Collider)
                    continue;
                try { UnityEngine.Object.DestroyImmediate(c); }
                catch (Exception) { }
            }
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            Transform[] all = go.GetComponentsInChildren<Transform>(true);
            if (all == null)
                return;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].gameObject != null)
                    all[i].gameObject.layer = layer;
            }
        }

        // Graft the poc D3 body subtree onto the spawned stock
        // robot. Validation and clone build happen BEFORE the
        // stock visuals are hidden; any failure restores them
        // and returns null (v1 skin stands, visible/hittable).
        internal static GraftCounts? GraftD3Body(Robot robot,
            GameObject pocPrefab, out string failReason)
        {
            failReason = null;
            if (robot == null || robot.transform == null ||
                pocPrefab == null)
            {
                failReason = "no robot/prefab";
                return null;
            }
            Transform pocBody = ResolvePocBody(pocPrefab);
            GraftCounts c;
            string reason;
            if (!ValidatePocBody(pocBody, out c, out reason))
            {
                failReason = reason;
                return null;
            }
            // Pooled reuse: drop any previous graft first so
            // spawns never stack bodies/colliders.
            for (int i = robot.transform.childCount - 1; i >= 0; i--)
            {
                Transform child = robot.transform.GetChild(i);
                if (child != null && IsGraftChildName(child.name))
                {
                    try
                    {
                        UnityEngine.Object.DestroyImmediate(
                            child.gameObject);
                    }
                    catch (Exception) { }
                }
            }
            GraftCounts hideCounts;
            List<GameObject> stockVisuals =
                CollectStockVisuals(robot, out hideCounts);
            GameObject clone = null;
            bool stockHidden = false;
            try
            {
                clone = UnityEngine.Object.Instantiate(
                    pocBody.gameObject);
                clone.SetActive(false);
                clone.name = kGraftChildName;
                StripNonVisual(clone);
                Collider col = clone.GetComponent<Collider>();
                if (col == null || col.isTrigger)
                {
                    failReason = "no poc body collider";
                    UnityEngine.Object.DestroyImmediate(clone);
                    return null;
                }
                clone.transform.SetParent(robot.transform, false);
                clone.transform.localPosition =
                    pocBody.localPosition;
                clone.transform.localRotation =
                    pocBody.localRotation;
                clone.transform.localScale = pocBody.localScale;
                // Hitbox layer: robot root layer (Enemy_Mesh 11).
                // A fresh clone subtree keeps poc layers (also
                // 11 today); force the robot's so primaries
                // (Player_Proj 12) collide on every type.
                SetLayerRecursive(clone,
                    robot.transform.gameObject.layer);
                col.enabled = true;
                c.colliderLayer = clone.layer;
                if (hideCounts.hiddenBody == 0)
                {
                    // Nothing to hide means the stock visual set
                    // was not found; grafting would double-render.
                    failReason = "no stock visuals to hide";
                    UnityEngine.Object.DestroyImmediate(clone);
                    return null;
                }
                SetStockVisualsActive(stockVisuals, false);
                stockHidden = true;
                clone.SetActive(true);
            }
            catch (Exception ex)
            {
                failReason = "graft build failed: " + ex.Message;
                if (stockHidden)
                    SetStockVisualsActive(stockVisuals, true);
                if (clone != null)
                {
                    try
                    {
                        UnityEngine.Object.DestroyImmediate(clone);
                    }
                    catch (Exception) { }
                }
                return null;
            }
            c.hiddenBody = hideCounts.hiddenBody;
            c.hiddenFx = hideCounts.hiddenFx;
            // fire_pos = [root, root] (placed-bot parity -- see
            // header), index reset with the shrink.
            try
            {
                robot.fire_pos = new Transform[]
                    { robot.transform, robot.transform };
                MaybeFireIndexFix.ResetFirePosIndex(robot);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " fire_pos set failed (fail open, stock positions kept): " + ex.Message);
            }
            return c;
        }

        // Postfix on Robot.SpawnRobotFromMatcen -- runs AFTER the v1 skin
        // postfix (HarmonyAfter) so the v1 skin is applied first as the
        // fallback, then the graft replaces the visuals. Same scope as
        // v1 (NONE only, sidecar match, slot from the robot's actual
        // robot_type).
        [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
        [HarmonyAfter("GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch")]
        public static class SpawnRobotFromMatcenPatch
        {
            private static void Postfix(Vector3 spawn_position, Quaternion spawn_orient, int robot_type_1, int robot_type_2, RobotMatcen matcen)
            {
                try
                {
                    if (matcen == null)
                        return;
                    if (s_entries == null || s_entries.Count == 0)
                        return;
                    Vector3 mpos = (matcen.transform != null) ? matcen.transform.position : spawn_position;
                    if (matcen.m_special_props != MatcenSpecialProperties.NONE)
                    {
                        Debug.Log(kTag + " skipped (special_props=" + matcen.m_special_props + ") matcen=" + mpos);
                        return;
                    }
                    Robot robot = MatcenSkinFix.FindSpawnedRobot(matcen);
                    if (robot == null)
                    {
                        Debug.Log(kTag + " skipped (no robot found) matcen=" + mpos);
                        return;
                    }
                    int idx = MatcenSkinFix.FindMatch(mpos, s_entries, kMatchToleranceM);
                    if (idx < 0)
                    {
                        Debug.Log(kTag + " skipped (no sidecar entry) matcen=" + mpos + " type=" + robot.robot_type);
                        return;
                    }
                    MatcenSkinFix.MatcenSkinEntry entry = s_entries[idx];
                    int slot = MatcenSkinFix.PickSlot((int)robot.robot_type, matcen.m_spawnable_robot_1, matcen.m_spawnable_robot_2);
                    if (slot < 0)
                    {
                        Debug.Log(kTag + " skipped (no slot for type) matcen=" + mpos + " type=" + robot.robot_type);
                        return;
                    }
                    string prod = MatcenProduction
                        .RotationProdFor(matcen) ??
                        ((slot == 0) ? entry.prod1 : entry.prod2);
                    // Dec 26 CED graft: BotWeapons latch may
                    // have already grafted the per-gname body;
                    // never stack the carrier body over it.
                    if (RobotBodyGraft.HasBody(robot))
                    {
                        Debug.Log(kTag + " skipped (per-gname "
                            + "body graft present) matcen=" + mpos
                            + " type=" + robot.robot_type
                            + " d3=" + prod);
                        return;
                    }
                    GameObject pocPrefab = null;
                    if (!s_prefabSnapshot.TryGetValue(PrefabNameFor(robot.robot_type), out pocPrefab) || pocPrefab == null)
                    {
                        Debug.Log(kTag + " skipped (no poc prefab " + PrefabNameFor(robot.robot_type) + ") matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod + " -- v1 skin stands");
                        return;
                    }
                    string failReason;
                    GraftCounts? graft = GraftD3Body(robot, pocPrefab,
                        out failReason);
                    if (graft == null)
                    {
                        Debug.Log(kTag + " graft failed (" + failReason
                            + ") matcen=" + mpos + " type="
                            + robot.robot_type + " d3=" + prod
                            + " -- v1 skin stands (stock untouched)");
                        return;
                    }
                    GraftCounts g = graft.Value;
                    Debug.Log(kTag + " matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod
                        + " slot=" + (slot + 1) + " d3body=1"
                        + " renderers=" + g.renderers
                        + " tracks=" + g.tracks
                        + " submeshes=" + g.subMeshes + " materials=" + g.materials
                        + " hidden_body=" + g.hiddenBody + " hidden_fx=" + g.hiddenFx
                        + " collider=" + g.colliderKind + " r=" + g.colliderRadius + " layer=" + g.colliderLayer
                        + " fire_pos=root");
                    // Bind D3 keyframes to the cloned rig now.
                    // BotWeapons' matcen latch also calls this,
                    // but postfix order between the two hooks is
                    // not guaranteed, and an unarmed prod (Tubbs)
                    // never reaches that latch at all. Re-bind
                    // in the same spawn call is identity-pose
                    // safe (no Update has run yet).
                    try { BotKeyframeDriver.OnLatched(robot, prod); }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " keyframe latch failed (fail open): " + ex.Message);
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " postfix failed (fail open): " + ex.Message);
                }
            }
        }
    }
}
