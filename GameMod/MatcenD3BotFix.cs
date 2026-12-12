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
        private const string kGraftChildName = "D3SquidBody";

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
                    Debug.Log(kTag + " prefab snapshot: " + s_prefabSnapshot.Count + " GameObjects");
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
            public int subMeshes;
            public int materials;
            public int colliderLayer;
            public float colliderRadius;
        }

        // Hide the stock visual set by GameObject deactivation (see the
        // header: renderer.enabled would be undone by UnhideMesh 2 frames
        // later). The graft child must be created AFTER this runs (its
        // name does not start with fx_ and it HAS a MeshRenderer, so this
        // pass would deactivate it). Returns counts for the log line.
        // Every GO is guarded individually -- one bad GO never aborts the
        // rest.
        internal static GraftCounts HideStockVisuals(Robot robot)
        {
            GraftCounts c = new GraftCounts();
            if (robot == null || robot.transform == null)
                return c;
            Transform[] all = robot.GetComponentsInChildren<Transform>(true);
            if (all == null)
                return c;
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t == robot.transform)
                    continue;
                GameObject go = t.gameObject;
                if (go == null)
                    continue;
                bool hasRenderer = false;
                bool hasLight = false;
                try { hasRenderer = go.GetComponent<MeshRenderer>() != null; } catch { }
                try { hasLight = go.GetComponent<Light>() != null; } catch { }
                bool hide = false;
                if (ShouldHideBody(go.name, hasRenderer))
                    hide = true;
                else if (ShouldHideFx(go.name, hasRenderer, hasLight))
                    hide = true;
                if (!hide)
                    continue;
                try
                {
                    go.SetActive(false);
                    if (ShouldHideBody(go.name, hasRenderer))
                        c.hiddenBody++;
                    else
                        c.hiddenFx++;
                }
                catch (Exception)
                {
                    // One GO failing to deactivate never aborts the rest.
                }
            }
            return c;
        }

        // Graft the poc squid visuals onto the spawned stock robot.
        // Returns null on any validation failure (caller keeps the v1 skin).
        // On success returns the graft details for the log line.
        internal static GraftCounts? GraftSquidBody(Robot robot, GameObject pocPrefab)
        {
            if (robot == null || robot.transform == null || pocPrefab == null)
                return null;
            MeshFilter pocFilter = null;
            MeshFilter[] filters = pocPrefab.GetComponentsInChildren<MeshFilter>(true);
            if (filters != null)
            {
                for (int i = 0; i < filters.Length; i++)
                {
                    if (filters[i] != null && filters[i].sharedMesh != null)
                    {
                        pocFilter = filters[i];
                        break;
                    }
                }
            }
            if (pocFilter == null || pocFilter.sharedMesh == null)
                return null;
            MeshRenderer pocRenderer = pocFilter.GetComponent<MeshRenderer>();
            if (pocRenderer == null)
                return null;
            Material[] pocMats = pocRenderer.sharedMaterials;
            Mesh squidMesh = pocFilter.sharedMesh;
            if (!MaterialsMatchMesh(squidMesh.subMeshCount, pocMats))
                return null;
            GraftCounts c = HideStockVisuals(robot);
            c.subMeshes = squidMesh.subMeshCount;
            c.materials = pocMats.Length;
            GameObject body = new GameObject(kGraftChildName);
            try
            {
                body.transform.SetParent(robot.transform, false);
                body.transform.localPosition = Vector3.zero;
                body.transform.localRotation = Quaternion.identity;
                body.transform.localScale = Vector3.one;
                MeshFilter mf = body.AddComponent<MeshFilter>();
                mf.sharedMesh = squidMesh;
                MeshRenderer mr = body.AddComponent<MeshRenderer>();
                mr.sharedMaterials = pocMats;
                // shadowCastingMode (not the obsolete castShadows) --
                // same value as the poc body renderer.
                mr.shadowCastingMode = pocRenderer.shadowCastingMode;
                mr.receiveShadows = pocRenderer.receiveShadows;
                mr.lightProbeUsage = pocRenderer.lightProbeUsage;
                mr.reflectionProbeUsage = pocRenderer.reflectionProbeUsage;
                // Hitbox (Dec 3 collider fix): copy the poc body's own
                // SphereCollider onto the graft child. The poc body GO
                // is layer Enemy_Mesh (11) and its collider is the one
                // primaries hit on placed squids. Two things MUST both
                // happen: (a) a solid collider on the graft, and (b)
                // the child's layer set to the robot root's layer -- a
                // fresh GameObject is Default (0), which the shipped
                // matrix also never collides with Player_Proj (12).
                // No poc body collider -> fail the graft (v1 skin
                // stands, its part colliders still work) rather than
                // grafting an unhittable squid.
                SphereCollider pocCollider = pocRenderer.GetComponent<SphereCollider>();
                if (pocCollider == null)
                {
                    Debug.Log(kTag + " graft failed (no poc body collider) -- v1 skin stands");
                    try { UnityEngine.Object.Destroy(body); } catch { }
                    return null;
                }
                body.layer = robot.transform.gameObject.layer;
                SphereCollider sc = body.AddComponent<SphereCollider>();
                sc.center = pocCollider.center;
                sc.radius = pocCollider.radius;
                sc.isTrigger = pocCollider.isTrigger;
                c.colliderLayer = body.layer;
                c.colliderRadius = sc.radius;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " graft child build failed (fail open): " + ex.Message);
                try { UnityEngine.Object.Destroy(body); } catch { }
                return null;
            }
            // fire_pos = [root, root] (placed-bot parity -- see header).
            // The stock 4 gun-tip positions sit ~1.7 m ahead of the
            // squid's nose; placed poc bots fire from the root Transform
            // (converter Cmd 10) and fire cleanly with it.
            try
            {
                robot.fire_pos = new Transform[] { robot.transform, robot.transform };
                // Reset fire_pos_index to 0 with the array: the index
                // may be 2 from InitFirePosIndex's num=4 draw
                // (Random.Range(0,2)*2) during spawn, when the array
                // was still the stock length 4 (Robot.Start runs
                // synchronously inside SpawnRobotFromMatcen via the
                // virtual-dispatch callvirt SaveLoadBase.Start, before
                // this graft runs). The array is now length 2, so a
                // stale 2 is out of range and MaybeFire's bare read
                // would throw every frame. Defence in depth for the
                // shrink path; the MaybeFire Prefix is the primary
                // fix (see MaybeFireIndexFix.cs). Fail-open: the
                // reset returns false if the field is unreadable.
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
                    string prod = (slot == 0) ? entry.prod1 : entry.prod2;
                    GameObject pocPrefab = null;
                    if (!s_prefabSnapshot.TryGetValue(PrefabNameFor(robot.robot_type), out pocPrefab) || pocPrefab == null)
                    {
                        Debug.Log(kTag + " skipped (no poc prefab " + PrefabNameFor(robot.robot_type) + ") matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod + " -- v1 skin stands");
                        return;
                    }
                    GraftCounts? graft = GraftSquidBody(robot, pocPrefab);
                    if (graft == null)
                    {
                        Debug.Log(kTag + " graft failed (validation) matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod + " -- v1 skin stands");
                        return;
                    }
                    GraftCounts g = graft.Value;
                    Debug.Log(kTag + " matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod
                        + " slot=" + (slot + 1) + " d3mesh=1 mesh=mesh_enemy_squid"
                        + " submeshes=" + g.subMeshes + " materials=" + g.materials
                        + " hidden_body=" + g.hiddenBody + " hidden_fx=" + g.hiddenFx
                        + " collider=sphere r=" + g.colliderRadius + " layer=" + g.colliderLayer
                        + " fire_pos=root");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " postfix failed (fail open): " + ex.Message);
                }
            }
        }
    }
}
