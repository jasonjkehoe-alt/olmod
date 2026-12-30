// D3Graft.cs -- Dec 24 2026 L4 comb: runtime graft of real
// D3 .oof models (wide doors, trains, cars) from generated
// DoorGraftData/VehicleGraftData (converter
// tools/gen_door_vehicle_graft_dec24.py). Same pattern as
// SwitchGraft: new Mesh per part, submeshes by texture,
// poc prop_tex_<name> harvested by SwitchGraft.Preload,
// donor material untextured + loud log when a texture is
// not in the poc (named earmark, geometry stays real D3).
// Parts keep D3 hierarchy: moving_sm<i> child, parent chain,
// local Offset. Untextured shell/frontface/glow submodels
// were dropped by the generator (D3 does not render them).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    internal static class D3Graft
    {
        internal const string kTag = "[D3Graft]";

        internal class PartDef
        {
            public int Parent;
            public float[] Offset;
            public float[] Verts;
            public float[] Normals;
            public float[] Uvs;
            public int[] SubTex;
            public int[] SubTriCounts;
            public int[] Tris;
        }

        internal class ModelDef
        {
            public string Name;
            public string[] Textures;
            public PartDef[] Parts;
        }

        private static readonly Dictionary<string, ModelDef>
            s_models = new Dictionary<string, ModelDef>();
        private static readonly Dictionary<string, Mesh>
            s_meshes = new Dictionary<string, Mesh>();
        private static bool s_indexed;
        private static readonly HashSet<string>
            s_censusLogged = new HashSet<string>();

        private static void Index()
        {
            if (s_indexed) return;
            s_indexed = true;
            foreach (DoorGraftData.Model m in DoorGraftData.Models)
            {
                var def = new ModelDef
                {
                    Name = m.Name, Textures = m.Textures,
                    Parts = new PartDef[m.Parts.Length],
                };
                for (int i = 0; i < m.Parts.Length; i++)
                {
                    DoorGraftData.Part p = m.Parts[i];
                    def.Parts[i] = new PartDef
                    {
                        Parent = p.Parent, Offset = p.Offset,
                        Verts = p.Verts, Normals = p.Normals,
                        Uvs = p.Uvs, SubTex = p.SubTex,
                        SubTriCounts = p.SubTriCounts,
                        Tris = p.Tris,
                    };
                }
                s_models[m.Name.ToLowerInvariant()] = def;
            }
            foreach (VehicleGraftData.Model m in
                     VehicleGraftData.Models)
            {
                var def = new ModelDef
                {
                    Name = m.Name, Textures = m.Textures,
                    Parts = new PartDef[m.Parts.Length],
                };
                for (int i = 0; i < m.Parts.Length; i++)
                {
                    VehicleGraftData.Part p = m.Parts[i];
                    def.Parts[i] = new PartDef
                    {
                        Parent = p.Parent, Offset = p.Offset,
                        Verts = p.Verts, Normals = p.Normals,
                        Uvs = p.Uvs, SubTex = p.SubTex,
                        SubTriCounts = p.SubTriCounts,
                        Tris = p.Tris,
                    };
                }
                s_models[m.Name.ToLowerInvariant()] = def;
            }
            foreach (RobotGraftData.Model m in
                     RobotGraftData.Models)
            {
                var def = new ModelDef
                {
                    Name = m.Name, Textures = m.Textures,
                    Parts = new PartDef[m.Parts.Length],
                };
                for (int i = 0; i < m.Parts.Length; i++)
                {
                    RobotGraftData.Part part = m.Parts[i];
                    def.Parts[i] = new PartDef
                    {
                        Parent = part.Parent,
                        Offset = part.Offset,
                        Verts = part.Verts,
                        Normals = part.Normals,
                        Uvs = part.Uvs, SubTex = part.SubTex,
                        SubTriCounts = part.SubTriCounts,
                        Tris = part.Tris,
                    };
                }
                s_models[m.Name.ToLowerInvariant()] = def;
            }
            foreach (D3BossGraftData.Model m in
                     D3BossGraftData.Models)
            {
                var def = new ModelDef
                {
                    Name = m.Name, Textures = m.Textures,
                    Parts = new PartDef[m.Parts.Length],
                };
                for (int i = 0; i < m.Parts.Length; i++)
                {
                    D3BossGraftData.Part part =
                        m.Parts[i];
                    def.Parts[i] = new PartDef
                    {
                        Parent = part.Parent,
                        Offset = part.Offset,
                        Verts = part.Verts,
                        Normals = part.Normals,
                        Uvs = part.Uvs,
                        SubTex = part.SubTex,
                        SubTriCounts =
                            part.SubTriCounts,
                        Tris = part.Tris,
                    };
                }
                s_models[m.Name.ToLowerInvariant()] =
                    def;
            }
            foreach (ReactorGraftData.Model m in
                     ReactorGraftData.Models)
            {
                var def = new ModelDef
                {
                    Name = m.Name, Textures = m.Textures,
                    Parts = new PartDef[m.Parts.Length],
                };
                for (int i = 0; i < m.Parts.Length; i++)
                {
                    ReactorGraftData.Part part = m.Parts[i];
                    def.Parts[i] = new PartDef
                    {
                        Parent = part.Parent,
                        Offset = part.Offset,
                        Verts = part.Verts,
                        Normals = part.Normals,
                        Uvs = part.Uvs, SubTex = part.SubTex,
                        SubTriCounts = part.SubTriCounts,
                        Tris = part.Tris,
                    };
                }
                s_models[m.Name.ToLowerInvariant()] = def;
            }
        }

        // Pure lookup (offline verifier driven).
        internal static ModelDef ModelFor(string modelName)
        {
            Index();
            if (string.IsNullOrEmpty(modelName)) return null;
            ModelDef def;
            return s_models.TryGetValue(
                modelName.ToLowerInvariant(), out def)
                ? def : null;
        }

        internal static string[] AllTextures()
        {
            Index();
            var set = new HashSet<string>();
            foreach (ModelDef m in s_models.Values)
                foreach (string t in m.Textures)
                    set.Add(t);
            var list = new List<string>(set);
            return list.ToArray();
        }

        private static Mesh MeshFor(ModelDef model, int partIndex)
        {
            string key = model.Name + "#" + partIndex;
            Mesh mesh;
            if (s_meshes.TryGetValue(key, out mesh))
                return mesh;
            PartDef part = model.Parts[partIndex];
            mesh = new Mesh();
            mesh.name = "mesh_d3graft_" + key;
            int n = part.Verts.Length / 3;
            var verts = new Vector3[n];
            var norms = new Vector3[n];
            var uvs = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                verts[i] = new Vector3(part.Verts[i * 3],
                    part.Verts[i * 3 + 1], part.Verts[i * 3 + 2]);
                norms[i] = new Vector3(part.Normals[i * 3],
                    part.Normals[i * 3 + 1],
                    part.Normals[i * 3 + 2]);
                uvs[i] = new Vector2(part.Uvs[i * 2],
                    part.Uvs[i * 2 + 1]);
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.subMeshCount = Math.Max(1, part.SubTex.Length);
            int offset = 0;
            for (int s = 0; s < part.SubTex.Length; s++)
            {
                int count = part.SubTriCounts[s];
                var tris = new int[count];
                Array.Copy(part.Tris, offset, tris, 0, count);
                mesh.SetTriangles(tris, s);
                offset += count;
            }
            // Bounds from the real verts, padded for travel:
            // leaves travel, vehicles are 57 m long, and the
            // L15 lava/volcano planes are 162/135 m wide --
            // the old fixed 80 m bounds frustum-culled the
            // finale planes whenever their centre left the
            // screen (Dec 30 Wave B: building_objects active,
            // graft data present, nothing rendered).
            // Frustum culling must never drop a part
            // mid-travel (CircularDoor iris lesson).
            mesh.RecalculateBounds();
            Bounds b = mesh.bounds;
            b.Expand(80f);
            mesh.bounds = b;
            s_meshes[key] = mesh;
            return mesh;
        }

        // Pure: padded bounds size for a part whose real
        // vert extent is extentM (offline harness).
        internal static float PaddedBoundsSize(float extentM)
        {
            return Math.Max(0f, extentM) + 80f;
        }

        // D3 .oof faces are single-winding; flat scenery
        // (lava/volcano planes) can face away from the
        // player approach and vanish under backface
        // culling. Graft materials are clones with culling
        // off -- geometry stays real D3, both sides draw
        // (Dec 30 Wave B). Cached per source material.
        private static readonly Dictionary<Material, Material>
            s_doubleSided =
                new Dictionary<Material, Material>();

        private static Material DoubleSided(Material src)
        {
            if (src == null) return null;
            Material clone;
            if (s_doubleSided.TryGetValue(src, out clone))
                return clone;
            clone = new Material(src);
            if (clone.HasProperty("_Cull"))
                clone.SetInt("_Cull", 0);
            s_doubleSided[src] = clone;
            return clone;
        }

        // Build the model hierarchy under a new root.
        // Returns root; parts named moving_sm<i>.
        internal static GameObject Build(string modelName,
            string rootName)
        {
            ModelDef model = ModelFor(modelName);
            if (model == null)
            {
                Debug.Log(kTag + " no graft model '" + modelName +
                    "' (named earmark; nothing built)");
                return null;
            }
            // Material census, first build per model:
            // every distinct texture -> resolved material
            // (source logged per texture by MaterialFor).
            if (!s_censusLogged.Contains(model.Name))
            {
                s_censusLogged.Add(model.Name);
                int resolved = 0;
                foreach (string t in model.Textures)
                    if (SwitchGraft.MaterialFor(t) != null)
                        resolved++;
                Debug.Log(kTag + " model " + model.Name +
                    " textures " + resolved + "/" +
                    model.Textures.Length + " resolved [" +
                    string.Join(",", model.Textures) + "]");
            }
            var root = new GameObject(rootName);
            var parts = new Transform[model.Parts.Length];
            for (int i = 0; i < model.Parts.Length; i++)
            {
                PartDef part = model.Parts[i];
                var go = new GameObject("moving_sm" + i);
                Transform parent = root.transform;
                if (part.Parent >= 0 &&
                    part.Parent < parts.Length &&
                    parts[part.Parent] != null)
                    parent = parts[part.Parent];
                go.transform.SetParent(parent, false);
                go.transform.localPosition = new Vector3(
                    part.Offset[0], part.Offset[1],
                    part.Offset[2]);
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                parts[i] = go.transform;
                if (part.Verts.Length == 0)
                    continue;
                MeshFilter mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = MeshFor(model, i);
                MeshRenderer mr =
                    go.AddComponent<MeshRenderer>();
                var mats = new Material[Math.Max(1,
                    part.SubTex.Length)];
                for (int s = 0; s < part.SubTex.Length; s++)
                {
                    int texIdx = part.SubTex[s];
                    string tex = texIdx >= 0 &&
                        texIdx < model.Textures.Length
                        ? model.Textures[texIdx] : null;
                    mats[s] = tex != null
                        ? DoubleSided(
                            SwitchGraft.MaterialFor(tex))
                        : null;
                }
                mr.sharedMaterials = mats;
            }
            return root;
        }
    }
}
