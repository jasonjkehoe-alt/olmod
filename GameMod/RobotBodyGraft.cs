using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Per-gname robot body graft (Dec 26 2026, asset census
    // root class). A robot's body used to be decided by its
    // carrier enemy_type: the poc has 29 entity_enemy_* prefabs
    // with one baked D3 model each, so every D3 type sharing a
    // carrier wore that carrier's model -- 510 placed bots in a
    // donor body, 199 in a variant-donor body (CED/white/orange/
    // sewer/boss variants wearing the base). Jason's Dec 26 D3
    // L5 flight: the reactor matcen Squids are squid(CED) (red
    // CED model) in D3 and wore the blue Squidnew body in ours;
    // the placed stinger(CED) x11 wore base stinger.
    //
    // Fix, general: body by gname, not carrier. RobotGraftData
    // (converter tools/gen_robot_graft_dec26.py) embeds the real
    // D3 .oof geometry per gname; D3Graft.Build constructs the
    // moving_smN hierarchy (textures via SwitchGraft.MaterialFor:
    // poc prop_tex -> embedded graft_tex PNG -> cleared donor,
    // loud log; real D3 art only, no procedural substitute).
    // Identity is the BotWeapons latch (per-instance, matcen-
    // aware, never enemy_type alone): OnLatched runs BEFORE
    // BotKeyframeDriver.OnLatched at every latch site, so the
    // sidecar keyframe tracks (stock_fallback records) bind to
    // the graft's exact moving_smN rig -- BotKeyframeDriver
    // accepts stock_fallback only when HasBody, and
    // KeyframeMotion.Bind is all-or-nothing per track.
    //
    // Carrier shapes, all fail-open (carrier body stands
    // visible/hittable on any failure; validation and graft
    // build happen before anything is hidden):
    //   placed poc bot: disable+rename carrier renderers
    //     (D3StockHidden_ prefix, ThiefSteal precedent --
    //     ScriptState.SetVisible skips them, so unghost never
    //     resurrects the carrier body), rename carrier
    //     moving_smN so tracks bind the graft; carrier body
    //     collider stays = hitbox.
    //   matcen spawn, carrier graft already applied
    //     (D3MatcenBody child): same renderer hide/rename on
    //     that subtree; its poc collider stays.
    //   matcen/container spawn, stock robot (latch ran before
    //     MatcenD3BotFix): hide stock visuals exactly as
    //     MatcenD3BotFix does (CollectStockVisuals +
    //     SetActive(false)), add a SphereCollider copied from
    //     the poc carrier prefab body (proven hitbox) on the
    //     robot layer, fire_pos=[root,root] placed parity.
    //     MatcenD3BotFix then skips its carrier graft
    //     (HasBody guard) so bodies never stack.
    // Ghost state preserved: graft renderers copy the carrier's
    // pre-graft visibility. Weapon/audio/AI records are the
    // latch's existing sidecar records, untouched.
    internal static class RobotBodyGraft
    {
        internal const string kTag = "[D3BodyGraft]";
        internal const string kGraftChildName = "D3GnameBody";
        internal const string kStockHiddenPrefix =
            "D3StockHidden_";

        private static Dictionary<string, string> s_byGname;

        private static Dictionary<string, string> ByGname()
        {
            if (s_byGname == null)
            {
                s_byGname = new Dictionary<string, string>();
                foreach (RobotGraftData.Model m in
                         RobotGraftData.Models)
                    s_byGname[m.Gname] = m.Name;
            }
            return s_byGname;
        }

        // Pure lookup (offline verifier driven).
        internal static string ModelForGname(string gname)
        {
            if (string.IsNullOrEmpty(gname))
                return null;
            string model;
            return ByGname().TryGetValue(gname, out model)
                ? model : null;
        }

        internal static bool HasBody(Robot robot)
        {
            if (robot == null || robot.transform == null)
                return false;
            for (int i = 0; i < robot.transform.childCount; i++)
            {
                Transform child = robot.transform.GetChild(i);
                if (child != null
                    && child.name == kGraftChildName)
                    return true;
            }
            return false;
        }

        internal static void OnLatched(Robot robot, string gname)
        {
            try
            {
                string model = ModelForGname(gname);
                if (robot == null || model == null)
                    return;
                if (HasBody(robot))
                    return;
                Graft(robot, gname, model);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " OnLatched failed (fail open, "
                    + "carrier body stands): " + ex.Message);
            }
        }

        private static void Graft(Robot robot, string gname,
            string model)
        {
            // Build + validate BEFORE hiding anything.
            GameObject graft = D3Graft.Build(model,
                kGraftChildName);
            if (graft == null)
            {
                Debug.Log(kTag + " " + gname + " model " + model
                    + " not in graft data; carrier body stands");
                return;
            }
            graft.SetActive(false);
            int renderers = 0;
            int badMaterials = 0;
            foreach (MeshRenderer r in graft
                         .GetComponentsInChildren<MeshRenderer>(
                             true))
            {
                if (r == null)
                    continue;
                renderers++;
                Material[] mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0)
                    badMaterials++;
                else
                    foreach (Material m in mats)
                        if (m == null)
                            badMaterials++;
            }
            int parts = 0;
            foreach (Transform t in graft
                         .GetComponentsInChildren<Transform>(true))
                if (t != null && t.name.StartsWith("moving_sm"))
                    parts++;
            if (renderers == 0 || badMaterials > 0)
            {
                Debug.Log(kTag + " " + gname + " graft invalid "
                    + "(renderers=" + renderers
                    + " badMaterials=" + badMaterials
                    + "); carrier body stands");
                UnityEngine.Object.DestroyImmediate(graft);
                return;
            }

            bool wasVisible = false;
            foreach (Renderer r in robot
                         .GetComponentsInChildren<Renderer>(true))
            {
                if (r != null && r.enabled
                    && !r.gameObject.name.StartsWith(
                        kStockHiddenPrefix))
                {
                    wasVisible = true;
                    break;
                }
            }

            graft.transform.SetParent(robot.transform, false);
            graft.transform.localPosition = Vector3.zero;
            graft.transform.localRotation = Quaternion.identity;
            graft.transform.localScale = Vector3.one;
            SetLayerRecursive(graft,
                robot.transform.gameObject.layer);

            string carrier;
            int hidden;
            string collider;
            Transform matcenBody = FindChild(robot,
                "D3MatcenBody");
            if (matcenBody == null)
                matcenBody = FindChild(robot, "D3SquidBody");
            if (matcenBody != null)
            {
                carrier = "matcen_graft";
                hidden = HideCarrierRenderers(robot, graft);
                collider = "kept_matcen";
            }
            else if (FindChild(robot, "body") != null)
            {
                carrier = "placed_poc";
                hidden = HideCarrierRenderers(robot, graft);
                collider = "kept_placed";
            }
            else
            {
                carrier = "stock";
                MatcenD3BotFix.GraftCounts counts;
                List<GameObject> visuals = MatcenD3BotFix
                    .CollectStockVisuals(robot, out counts);
                hidden = visuals.Count;
                if (hidden == 0)
                {
                    Debug.Log(kTag + " " + gname
                        + " no stock visuals to hide; "
                        + "carrier body stands");
                    UnityEngine.Object.DestroyImmediate(graft);
                    return;
                }
                foreach (GameObject go in visuals)
                    if (go != null)
                        go.SetActive(false);
                float radius = CarrierColliderRadius(robot,
                    model);
                SphereCollider col =
                    graft.AddComponent<SphereCollider>();
                col.radius = radius;
                col.isTrigger = false;
                col.enabled = true;
                collider = "added_sphere_r"
                    + radius.ToString("0.00");
                try
                {
                    // Dec 30 Wave C gunpoint origins:
                    // was [root,root] (shots from bot
                    // centre). Muzzles at the real D3
                    // graft bounds forward face, lateral
                    // half-extents -- geometry-derived
                    // until sidecar carries exact D3
                    // submodel gunpoints (named earmark).
                    Vector3 mz = MuzzleLocal(model);
                    Transform[] fps = new Transform[2];
                    for (int i = 0; i < 2; i++)
                    {
                        GameObject mgo = new GameObject(
                            "_d3_fire_pos" + i);
                        mgo.transform.SetParent(
                            graft.transform, false);
                        mgo.transform.localPosition =
                            new Vector3(
                                mz.x * (i == 0 ? -1f : 1f),
                                mz.y, mz.z);
                        mgo.transform.localRotation =
                            Quaternion.identity;
                        fps[i] = mgo.transform;
                    }
                    robot.fire_pos = fps;
                    MaybeFireIndexFix.ResetFirePosIndex(robot);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " fire_pos set failed "
                        + "(fail open): " + ex.Message);
                }
            }

            foreach (Renderer r in graft
                         .GetComponentsInChildren<Renderer>(true))
                if (r != null)
                    r.enabled = wasVisible;
            graft.SetActive(true);
            Debug.Log(kTag + " gname=" + gname + " model=" + model
                + " carrier=" + carrier
                + " renderers=" + renderers + " parts=" + parts
                + " hidden=" + hidden
                + " collider=" + collider
                + " visible=" + wasVisible
                + " type=" + robot.robot_type);
        }

        // Placed/matcen-graft carrier: disable + rename every
        // non-graft renderer, rename carrier moving_smN so
        // keyframe Bind finds only the graft rig. Colliders
        // untouched (carrier hitbox stays).
        private static int HideCarrierRenderers(Robot robot,
            GameObject graft)
        {
            int hidden = 0;
            foreach (Transform t in robot
                         .GetComponentsInChildren<Transform>(true))
            {
                if (t == null || t == robot.transform
                    || t.IsChildOf(graft.transform))
                    continue;
                if (t.name.StartsWith("moving_sm"))
                    t.name = kStockHiddenPrefix + t.name;
            }
            foreach (Renderer r in robot
                         .GetComponentsInChildren<Renderer>(true))
            {
                if (r == null
                    || r.transform.IsChildOf(graft.transform))
                    continue;
                r.enabled = false;
                if (!r.gameObject.name.StartsWith(
                        kStockHiddenPrefix))
                    r.gameObject.name = kStockHiddenPrefix
                        + r.gameObject.name;
                hidden++;
            }
            return hidden;
        }

        // Graft-model local muzzle from embedded D3
        // verts (part offset + vert): x half lateral
        // extent, y centre, z forward face. Pure over
        // graft data; fallback centre-forward.
        internal static Vector3 MuzzleLocal(string model)
        {
            D3Graft.ModelDef def = D3Graft.ModelFor(model);
            if (def == null)
                return new Vector3(0.15f, 0f, 0.5f);
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float maxZ = float.MinValue;
            bool any = false;
            foreach (D3Graft.PartDef part in def.Parts)
            {
                if (part.Verts == null ||
                    part.Offset == null) continue;
                for (int i = 0; i + 2 < part.Verts.Length;
                     i += 3)
                {
                    float x = part.Verts[i] + part.Offset[0];
                    float y = part.Verts[i + 1] +
                        part.Offset[1];
                    float z = part.Verts[i + 2] +
                        part.Offset[2];
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    if (z > maxZ) maxZ = z;
                    any = true;
                }
            }
            if (!any)
                return new Vector3(0.15f, 0f, 0.5f);
            return new Vector3(
                Mathf.Max(0.05f, (maxX - minX) * 0.25f),
                (minY + maxY) * 0.5f, maxZ);
        }

        private static Transform FindChild(Robot robot,
            string name)
        {
            for (int i = 0; i < robot.transform.childCount; i++)
            {
                Transform child = robot.transform.GetChild(i);
                if (child != null && child.name == name)
                    return child;
            }
            return null;
        }

        // Stock-spawn hitbox: poc carrier prefab body collider
        // radius (MatcenD3BotFix proven shape); fallback to the
        // graft model's own bounds so the bot is never
        // unhittable.
        private static float CarrierColliderRadius(Robot robot,
            string model)
        {
            try
            {
                GameObject prefab;
                if (MatcenD3BotFix.TryGetPrefab(
                        MatcenD3BotFix.PrefabNameFor(
                            robot.robot_type), out prefab)
                    && prefab != null)
                {
                    foreach (Transform t in prefab
                                 .GetComponentsInChildren<
                                     Transform>(true))
                    {
                        if (t == null
                            || !MatcenD3BotFix.IsPocBodyName(
                                t.name))
                            continue;
                        SphereCollider sphere = t.gameObject
                            .GetComponent<SphereCollider>();
                        if (sphere != null && sphere.radius > 0f)
                            return sphere.radius;
                    }
                }
            }
            catch (Exception)
            {
                // fall through to model bounds
            }
            D3Graft.ModelDef def = D3Graft.ModelFor(model);
            float best = 0.5f;
            if (def != null)
            {
                foreach (D3Graft.PartDef part in def.Parts)
                {
                    for (int i = 0; i + 2 < part.Verts.Length;
                         i += 3)
                    {
                        float x = part.Verts[i] + part.Offset[0];
                        float y = part.Verts[i + 1]
                            + part.Offset[1];
                        float z = part.Verts[i + 2]
                            + part.Offset[2];
                        float d = (float)Math.Sqrt(
                            x * x + y * y + z * z);
                        if (d > best)
                            best = d;
                    }
                }
            }
            return best;
        }

        private static void SetLayerRecursive(GameObject go,
            int layer)
        {
            foreach (Transform t in go
                         .GetComponentsInChildren<Transform>(true))
                if (t != null && t.gameObject != null)
                    t.gameObject.layer = layer;
        }
    }
}
