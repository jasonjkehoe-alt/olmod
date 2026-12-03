#!/usr/bin/env python3
"""
tools/inspect_sp_binary.py
--------------------------
Direct binary parser and inspector for compiled Overload (.sp) level files.

Features:
  1. Complete command stream deserializer (Commands 0 to 35).
  2. Proof case verification: decompiles sp_training.sp and diffs against sp_training.overload.
  3. Bounding box & room footprint queries (triangle counts, surface area, geometric normal distribution).
  4. Ceiling winding, stored vs geometric normals, facing direction, and doubled/reversed copy checks.
  5. Vertical raycast escape check (grid of upward rays testing downward ceiling vs upward/culled/escaping).
  6. Terrain penetration check across indoor rooms and tubes.
  7. Entity inspection (e.g. PROP:FORCE_FIELD at seg 420).
"""

import argparse
from collections import Counter
import io
import json
import math
from pathlib import Path
import struct
import sys

REPO_ROOT = Path(r"D:\descent3-overload-converter")

COMMAND_NAMES = {
    0: "CmdDone",
    1: "CmdCreateAssetFile",
    2: "CmdAddAssetToAssetFile",
    3: "CmdInitializeGameManager",
    4: "CmdCreateNewGameObject",
    5: "CmdTransformSetParent",
    6: "CmdGameObjectSetName",
    7: "CmdGameObjectSetTag",
    8: "CmdGameObjectSetLayer",
    9: "CmdGameObjectAddComponent",
    10: "CmdGameObjectSetComponentProperty",
    11: "CmdAssetRegisterMaterial",
    12: "CmdFindPrefabReference",
    13: "CmdInstantiatePrefab",
    14: "CmdGetComponentAtRuntime",
    15: "CmdSaveAsset",
    16: "CmdLoadAssetBundle",
    17: "CmdLoadAssetFromAssetBundle",
    18: "CmdCreateMaterial",
    19: "CmdMaterialDisableKeyword",
    20: "CmdMaterialEnableKeyword",
    21: "CmdMaterialSetColor",
    22: "CmdMaterialSetColorArray",
    23: "CmdMaterialSetFloat",
    24: "CmdMaterialSetFloatArray",
    25: "CmdMaterialSetInt",
    26: "CmdMaterialSetMatrix",
    27: "CmdMaterialSetMatrixArray",
    28: "CmdMaterialSetOverrideTag",
    29: "CmdMaterialSetTexture",
    30: "CmdMaterialSetTextureOffset",
    31: "CmdMaterialSetVector",
    32: "CmdMaterialSetVectorArray",
    33: "CmdCreateTexture2D",
    34: "CmdLoadAssemblyFromAssetBundle",
    35: "CmdCreateInlinePrefab",
}

# ---------------------------------------------------------------------------
# 1. Binary Stream Deserializer
# ---------------------------------------------------------------------------

class BinaryReader:
    def __init__(self, data: bytes):
        self.data = data
        self.pos = 0

    def read_bytes(self, n: int) -> bytes:
        res = self.data[self.pos : self.pos + n]
        if len(res) < n:
            raise EOFError(f"Wanted {n} bytes at {self.pos}, got {len(res)}")
        self.pos += n
        return res

    def read_u8(self) -> int:
        return self.read_bytes(1)[0]

    def read_i8(self) -> int:
        return struct.unpack("<b", self.read_bytes(1))[0]

    def read_bool(self) -> bool:
        return self.read_u8() != 0

    def read_u16(self) -> int:
        return struct.unpack("<H", self.read_bytes(2))[0]

    def read_i16(self) -> int:
        return struct.unpack("<h", self.read_bytes(2))[0]

    def read_u32(self) -> int:
        return struct.unpack("<I", self.read_bytes(4))[0]

    def read_i32(self) -> int:
        return struct.unpack("<i", self.read_bytes(4))[0]

    def read_u64(self) -> int:
        return struct.unpack("<Q", self.read_bytes(8))[0]

    def read_i64(self) -> int:
        return struct.unpack("<q", self.read_bytes(8))[0]

    def read_float(self) -> float:
        return struct.unpack("<f", self.read_bytes(4))[0]

    def read_double(self) -> float:
        return struct.unpack("<d", self.read_bytes(8))[0]

    def read_guid(self) -> str:
        return self.read_bytes(16).hex()

    def read_string(self) -> str:
        length = self.read_i32()
        if length == -1:
            return None
        if length == 0:
            return ""
        raw = self.read_bytes(length)
        return raw.decode("utf-8", errors="replace")

    def read_vec2(self):
        return struct.unpack("<ff", self.read_bytes(8))

    def read_vec3(self):
        return struct.unpack("<fff", self.read_bytes(12))

    def read_vec4(self):
        return struct.unpack("<ffff", self.read_bytes(16))

    def read_color(self):
        return struct.unpack("<ffff", self.read_bytes(16))

    def read_color32(self):
        return struct.unpack("<BBBB", self.read_bytes(4))

    def read_quat(self):
        return struct.unpack("<ffff", self.read_bytes(16))

    def read_mat4x4(self):
        return struct.unpack("<16f", self.read_bytes(64))

    def read_boneweight(self):
        indices = struct.unpack("<4i", self.read_bytes(16))
        weights = struct.unpack("<4f", self.read_bytes(16))
        return {"indices": indices, "weights": weights}

    def read_array(self, read_elem_fn):
        count = self.read_i32()
        if count == -1:
            return None
        if count == 0:
            return []
        return [read_elem_fn() for _ in range(count)]

    def read_unknown(self):
        b = self.read_u8()
        is_array = (b & 0x80) != 0
        type_id = b & 0x7F

        type_map = {
            0: self.read_string,
            1: self.read_bool,
            2: self.read_u8,
            3: self.read_i8,
            4: lambda: self.read_bytes(2).decode("utf-16le", errors="replace"),
            5: self.read_u16,
            6: self.read_i16,
            7: self.read_u32,
            8: self.read_i32,
            9: self.read_u64,
            10: self.read_i64,
            11: self.read_float,
            12: self.read_double,
            13: self.read_guid,
            14: self.read_vec2,
            15: self.read_vec3,
            16: self.read_vec4,
            17: self.read_color,
            18: self.read_quat,
            21: self.read_vec3,
            22: self.read_mat4x4,
            23: self.read_color32,
            24: self.read_boneweight,
        }

        if type_id == 19:  # Enum
            enum_type_name = self.read_string()
            val = self.read_i32()
            return {"__enum__": enum_type_name, "value": val}

        if type_id == 20:  # Registered Object
            obj_type_name = self.read_string()

            def read_obj():
                oflag = self.read_u8()
                if oflag == 0:
                    return None
                if "SegmentLightInfo" in obj_type_name:
                    ltype = self.read_i32()
                    idx_offset = self.pos
                    idx = self.read_i32()
                    uid = self.read_guid()
                    return {"type": ltype, "index": idx, "uid": uid, "index_offset": idx_offset}
                elif "SegmentReflectionProbeInfo" in obj_type_name:
                    ptype = self.read_i32()
                    idx = self.read_i32()
                    uid = self.read_guid()
                    return {"type": ptype, "index": idx, "uid": uid}
                elif "PortalDoorConnection" in obj_type_name:
                    idx = self.read_i32()
                    uid = self.read_guid()
                    return {"index": idx, "uid": uid}
                elif "SpawnPoint" in obj_type_name:
                    pos = self.read_vec3()
                    rot = self.read_quat()
                    seg = self.read_i32()
                    num = self.read_i32()
                    return {"pos": pos, "rot": rot, "segment": seg, "num": num}
                else:
                    raise NotImplementedError(f"Unknown Object type: {obj_type_name}")

            if is_array:
                return self.read_array(read_obj)
            else:
                return read_obj()

        if type_id not in type_map:
            raise ValueError(f"Unknown unknown-type ID: {type_id} at {self.pos}")

        elem_reader = type_map[type_id]
        if is_array:
            return self.read_array(elem_reader)
        else:
            return elem_reader()


def parse_sp_binary(sp_path: Path) -> dict:
    with open(sp_path, "rb") as f:
        data = f.read()

    reader = BinaryReader(data)
    magic = reader.read_u32()
    assert magic == 1382381105, f"Invalid magic in {sp_path}: {magic} (expected 1382381105 / '1veR')"
    version = reader.read_u32()
    assert version in (3, 4), f"Unsupported version in {sp_path}: {version}"
    export_type = reader.read_u32()

    asset_files = {}   # guid -> rel_path
    asset_types = {}   # guid -> type_name
    assets = {}        # guid -> asset_dict
    materials = {}     # guid -> mat_dict
    textures = {}      # guid -> tex_dict
    game_objects = {}  # guid -> go_dict
    components = {}    # guid -> comp_dict
    transforms = {}    # guid -> tr_dict
    prefabs = {}       # guid -> prefab_name
    cmd_counts = Counter()
    cmd_count = 0

    while reader.pos < len(reader.data):
        cmd_id = reader.read_u16()
        cmd_count += 1
        cmd_counts[cmd_id] += 1

        if cmd_id == 0:  # CmdDone
            break

        elif cmd_id == 1:  # CmdCreateAssetFile
            rel_path = reader.read_string()
            asset_file_guid = reader.read_guid()
            asset_files[asset_file_guid] = rel_path

        elif cmd_id == 2:  # CmdAddAssetToAssetFile
            asset_file_guid = reader.read_guid()
            asset_guid = reader.read_guid()
            obj_type = reader.read_string()
            asset_types[asset_guid] = obj_type

        elif cmd_id == 3:  # CmdInitializeGameManager
            gm_name = reader.read_string()
            init_comp_guid = reader.read_guid()

        elif cmd_id == 4:  # CmdCreateNewGameObject
            go_guid = reader.read_guid()
            tr_guid = reader.read_guid()
            go = {
                "guid": go_guid,
                "transform_guid": tr_guid,
                "name": "",
                "tag": "",
                "layer": 0,
                "parent_guid": None,
                "components": [],
            }
            game_objects[go_guid] = go
            transforms[tr_guid] = {"go_guid": go_guid, "properties": {}}

        elif cmd_id == 5:  # CmdTransformSetParent
            child_guid = reader.read_guid()
            parent_guid = reader.read_guid()
            if child_guid in transforms:
                transforms[child_guid]["parent_guid"] = parent_guid

        elif cmd_id == 6:  # CmdGameObjectSetName
            go_guid = reader.read_guid()
            name = reader.read_string()
            if go_guid in game_objects:
                game_objects[go_guid]["name"] = name

        elif cmd_id == 7:  # CmdGameObjectSetTag
            go_guid = reader.read_guid()
            tag = reader.read_string()
            if go_guid in game_objects:
                game_objects[go_guid]["tag"] = tag

        elif cmd_id == 8:  # CmdGameObjectSetLayer
            go_guid = reader.read_guid()
            layer = reader.read_i32()
            if go_guid in game_objects:
                game_objects[go_guid]["layer"] = layer

        elif cmd_id == 9:  # CmdGameObjectAddComponent
            go_guid = reader.read_guid()
            comp_guid = reader.read_guid()
            comp_type = reader.read_string()
            comp_data = {
                "guid": comp_guid,
                "type": comp_type,
                "go_guid": go_guid,
                "properties": {},
            }
            components[comp_guid] = comp_data
            if go_guid in game_objects:
                game_objects[go_guid]["components"].append(comp_guid)

        elif cmd_id == 10:  # CmdGameObjectSetComponentProperty
            comp_guid = reader.read_guid()
            prop_name = reader.read_string()
            prop_ns = reader.read_u8()
            target_type = reader.read_u8()
            val = reader.read_unknown()
            if comp_guid in components:
                components[comp_guid]["properties"][prop_name] = {
                    "value": val,
                    "namespace": prop_ns,
                    "target_type": target_type,
                }
            if comp_guid in transforms:
                transforms[comp_guid]["properties"][prop_name] = {
                    "value": val,
                    "namespace": prop_ns,
                    "target_type": target_type,
                }

        elif cmd_id == 11:  # CmdAssetRegisterMaterial
            asset_guid = reader.read_guid()
            submesh_idx = reader.read_i32()
            mat_name = reader.read_string()

        elif cmd_id == 12:  # CmdFindPrefabReference
            prefab_name = reader.read_string()
            ref_guid = reader.read_guid()
            prefabs[ref_guid] = prefab_name

        elif cmd_id == 13:  # CmdInstantiatePrefab
            prefab_ref_guid = reader.read_guid()
            result_go_guid = reader.read_guid()
            result_tr_guid = reader.read_guid()
            pname = prefabs.get(prefab_ref_guid, prefab_ref_guid)
            go = {
                "guid": result_go_guid,
                "transform_guid": result_tr_guid,
                "name": pname,
                "tag": "",
                "layer": 0,
                "parent_guid": None,
                "prefab": pname,
                "components": [],
            }
            game_objects[result_go_guid] = go
            transforms[result_tr_guid] = {"go_guid": result_go_guid, "properties": {}}

        elif cmd_id == 14:  # CmdGetComponentAtRuntime
            include_children = reader.read_bool()
            comp_name = reader.read_string()
            go_guid = reader.read_guid()
            res_guid = reader.read_guid()
            # Runtime-obtained components (e.g. EntityPropsItem on a
            # prefab instance) are real components: register them, or
            # a later CmdGameObjectSetComponentProperty (cmd 10)
            # targeting res_guid is silently dropped. Without this,
            # every prefab-instance component property is invisible to
            # the parser -- including the item m_secret flag (105
            # occurrences in the live 9261f500 .sp bytes, 0 visible).
            if res_guid not in components:
                components[res_guid] = {
                    "guid": res_guid,
                    "type": comp_name,
                    "go_guid": go_guid,
                    "properties": {},
                }
            if go_guid in game_objects and res_guid not in game_objects[go_guid]["components"]:
                game_objects[go_guid]["components"].append(res_guid)

        elif cmd_id == 15:  # CmdSaveAsset
            asset_guid = reader.read_guid()
            asset_type = asset_types.get(asset_guid, "UnityEngine.Mesh")
            if "Mesh" in asset_type:
                flags = 1 if version <= 3 else reader.read_i32()
                name = reader.read_string()
                v_count = reader.read_i32()
                verts = [reader.read_vec3() for _ in range(v_count)]
                uv_count = reader.read_i32()
                uvs = [reader.read_vec2() for _ in range(uv_count)] if uv_count > 0 else []
                uv2_count = reader.read_i32()
                uv2 = [reader.read_vec2() for _ in range(uv2_count)] if uv2_count > 0 else []
                uv3_count = reader.read_i32()
                uv3 = [reader.read_vec2() for _ in range(uv3_count)] if uv3_count > 0 else []
                n_count = reader.read_i32()
                normals = [reader.read_vec3() for _ in range(n_count)] if n_count > 0 else []
                t_count = reader.read_i32()
                tangents = [reader.read_vec4() for _ in range(t_count)] if t_count > 0 else []
                colors = []
                colors32 = []
                if (flags & 1) != 0:
                    c_count = reader.read_i32()
                    colors = [reader.read_color() for _ in range(c_count)] if c_count > 0 else []
                if (flags & 2) != 0:
                    c32_count = reader.read_i32()
                    colors32 = [reader.read_color32() for _ in range(c32_count)] if c32_count > 0 else []
                if version > 3:
                    bw_count = reader.read_i32()
                    bone_weights = [reader.read_boneweight() for _ in range(bw_count)] if bw_count > 0 else []
                    bp_count = reader.read_i32()
                    bindposes = [reader.read_mat4x4() for _ in range(bp_count)] if bp_count > 0 else []

                submesh_count = reader.read_i32()
                submeshes = []
                for _ in range(submesh_count):
                    tri_count = reader.read_i32()
                    if tri_count > 0:
                        raw = reader.read_bytes(tri_count * 4)
                        indices = list(struct.unpack(f"<{tri_count}i", raw))
                        submeshes.append(indices)
                    else:
                        submeshes.append([])

                assets[asset_guid] = {
                    "type": "Mesh",
                    "name": name,
                    "flags": flags,
                    "verts": verts,
                    "normals": normals,
                    "submeshes": submeshes,
                }

            elif "LevelGeometry" in asset_type:
                name = reader.read_string()
                filename = reader.read_string()

                # SegmentData[]
                seg_count = reader.read_i32()
                segments = []
                for s_i in range(seg_count):
                    seg_flag = reader.read_u8()
                    vert_indices = reader.read_array(reader.read_i32)
                    center = reader.read_vec3()
                    min_xyz = reader.read_vec3()
                    max_xyz = reader.read_vec3()
                    planes = reader.read_array(reader.read_vec4)
                    portals = reader.read_array(reader.read_i32)
                    chunk_num = reader.read_i32()
                    flags_val = reader.read_u32()
                    dark_flags = reader.read_u32()
                    submerged = reader.read_bool()
                    pathfinding = reader.read_i32()
                    exit_segment = reader.read_i32()
                    float_arr = reader.read_array(reader.read_float)
                    lights = reader.read_array(reader.read_i32)
                    segments.append({
                        "index": s_i,
                        "vert_indices": vert_indices,
                        "center": center,
                        "min": min_xyz,
                        "max": max_xyz,
                        "planes": planes,
                        "portals": portals,
                        "chunk_num": chunk_num,
                        "flags": flags_val,
                        "decal_flags": flags_val,
                        "dark_flags": dark_flags,
                        "door_flags": dark_flags,
                        "submerged": submerged,
                        "dark": submerged,
                        "pathfinding": pathfinding,
                        "exit_segment": exit_segment,
                        "float_arr": float_arr,
                        "deformation_heights": float_arr,
                        "lights": lights,
                        "warp_destination_segs": lights,
                    })

                # PortalData[]
                portal_count = reader.read_i32()
                portals = []
                for p_i in range(portal_count):
                    p_flag = reader.read_u8()
                    p1 = reader.read_i32()
                    p2 = reader.read_i32()
                    p3 = reader.read_i32()
                    p4 = reader.read_i32()
                    poly_count = reader.read_i32()
                    polys = []
                    for _ in range(poly_count):
                        poly_flag = reader.read_u8()
                        norm = reader.read_vec3()
                        peq_d = reader.read_float()
                        poly_verts = reader.read_array(reader.read_i32)
                        polys.append({"normal": norm, "plane_d": peq_d, "verts": poly_verts})
                    portals.append({"p1": p1, "p2": p2, "p3": p3, "p4": p4, "polys": polys})

                segment_verts = reader.read_array(reader.read_vec3)
                int_arr1 = reader.read_array(reader.read_i32)

                # BSPTreeNode[]
                bsp_count = reader.read_i32()
                bsp_nodes = []
                for _ in range(bsp_count):
                    b_flag = reader.read_u8()
                    peq = reader.read_vec4()
                    b_idx = reader.read_i32()
                    f_idx = reader.read_i32()
                    bsp_nodes.append((peq, b_idx, f_idx))

                # AABBTreeNode[]
                aabb_count = reader.read_i32()
                aabb_nodes = []
                for _ in range(aabb_count):
                    a_flag = reader.read_u8()
                    bounds_flag = reader.read_u8()
                    min_b = reader.read_vec3()
                    max_b = reader.read_vec3()
                    min_c = reader.read_i32()
                    max_c = reader.read_i32()
                    seg_idx = reader.read_i32()
                    aabb_nodes.append((min_b, max_b, min_c, max_c, seg_idx))

                # ChunkData[]
                chunk_count = reader.read_i32()
                chunks = []
                for _ in range(chunk_count):
                    c_flag = reader.read_u8()
                    c_arr1 = reader.read_array(reader.read_i32)
                    c_arr2 = reader.read_array(reader.read_i32)
                    c_b = reader.read_bool()
                    chunks.append((c_arr1, c_arr2, c_b))

                # ChunkPortal[]
                cp_count = reader.read_i32()
                chunk_portals = []
                for _ in range(cp_count):
                    cp_flag = reader.read_u8()
                    cp_vals = [reader.read_i32() for _ in range(7)]
                    chunk_portals.append(cp_vals)

                vec3_arr = reader.read_array(reader.read_vec3)

                # PortalGeomTriangle[]
                pgt_count = reader.read_i32()
                portal_geom_tris = []
                if pgt_count > 0:
                    for _ in range(pgt_count):
                        pgt_flag = reader.read_u8()
                        portal_geom_tris.append(reader.read_i32())

                # PortalGeomData[]
                pgd_count = reader.read_i32()
                portal_geom_data = []
                if pgd_count > 0:
                    for _ in range(pgd_count):
                        pgd_flag = reader.read_u8()
                        portal_geom_data.append((reader.read_i32(), reader.read_i32()))

                str1 = reader.read_string()
                int_arr2 = reader.read_array(reader.read_i32)
                # SegmentToSegmentVisibility: int[N*N] (N = segment count),
                # row-major, 1 = directly visible. The editor's
                # ComputeSegmentVisibility hardcodes res = 1 for every pair
                # (Segment2SegmentVis.cs L179), so a shipped .sp is 100%
                # 1s and Automap.GenerateDoorBlockers overflows its
                # 100,000-element array. Record the byte offset of the
                # array data so the converter can post-patch it (see
                # _patch_sp_visibility) and the verifier can read it
                # (CHECK 14). Validated by the caller: len == N*N.
                vis_data_start = reader.pos - 4 * len(int_arr2)
                vis_count = len(int_arr2)

                # PathDistanceData[]
                pdd_count = reader.read_i32()
                path_distances = []
                if pdd_count > 0:
                    for _ in range(pdd_count):
                        pdd_flag = reader.read_u8()
                        dist = reader.read_float()
                        pl = reader.read_i32()
                        s2 = reader.read_i32()
                        sl2 = reader.read_i32()
                        path_distances.append((dist, pl, s2, sl2))

                str2 = reader.read_string()
                str3 = reader.read_string()

                assets[asset_guid] = {
                    "type": "LevelGeometry",
                    "name": name,
                    "filename": filename,
                    "segments": segments,
                    "portals": portals,
                    "segment_verts": segment_verts,
                    "chunks": chunks,
                    "chunk_portals": chunk_portals,
                    "visibility_data_start": vis_data_start,
                    "visibility_count": vis_count,
                }
            else:
                raise NotImplementedError(f"CmdSaveAsset for unknown type: {asset_type} at {reader.pos}")

        elif cmd_id == 16:  # CmdLoadAssetBundle
            folder = reader.read_string()
            name = reader.read_string()
            guid = reader.read_guid()

        elif cmd_id == 17:  # CmdLoadAssetFromAssetBundle
            asset_name = reader.read_string()
            bundle_guid = reader.read_guid()
            loaded_guid = reader.read_guid()

        elif cmd_id == 18:  # CmdCreateMaterial
            shader_guid = reader.read_guid()
            mat_guid = reader.read_guid()
            color = reader.read_color()
            instancing = reader.read_bool()
            tex_guid = reader.read_guid()
            scale = reader.read_vec2()
            offset = reader.read_vec2()
            queue = reader.read_i32()
            keywords = reader.read_array(reader.read_string)
            name = reader.read_string()
            materials[mat_guid] = {
                "name": name,
                "shader_guid": shader_guid,
                "color": color,
                "texture_guid": tex_guid,
                "scale": scale,
                "offset": offset,
            }

        elif cmd_id == 19:  # CmdMaterialDisableKeyword
            mat_guid = reader.read_guid()
            kw = reader.read_string()

        elif cmd_id == 20:  # CmdMaterialEnableKeyword
            mat_guid = reader.read_guid()
            kw = reader.read_string()

        elif cmd_id == 21:  # CmdMaterialSetColor
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            col = reader.read_color()

        elif cmd_id == 22:  # CmdMaterialSetColorArray
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            cols = reader.read_array(reader.read_color)

        elif cmd_id == 23:  # CmdMaterialSetFloat
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            val = reader.read_float()

        elif cmd_id == 24:  # CmdMaterialSetFloatArray
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            vals = reader.read_array(reader.read_float)

        elif cmd_id == 25:  # CmdMaterialSetInt
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            val = reader.read_i32()

        elif cmd_id == 26:  # CmdMaterialSetMatrix
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            mat = reader.read_mat4x4()

        elif cmd_id == 27:  # CmdMaterialSetMatrixArray
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            mats = reader.read_array(reader.read_mat4x4)

        elif cmd_id == 28:  # CmdMaterialSetOverrideTag
            mat_guid = reader.read_guid()
            tag = reader.read_string()
            val = reader.read_string()

        elif cmd_id == 29:  # CmdMaterialSetTexture
            mat_guid = reader.read_guid()
            name = reader.read_string()
            val_guid = reader.read_guid()

        elif cmd_id == 30:  # CmdMaterialSetTextureOffset / Scale
            mat_guid = reader.read_guid()
            name = reader.read_string()
            val_vec2 = reader.read_vec2()

        elif cmd_id == 31:  # CmdMaterialSetVector
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            val_vec4 = reader.read_vec4()

        elif cmd_id == 32:  # CmdMaterialSetVectorArray
            mat_guid = reader.read_guid()
            pname = reader.read_string()
            vals_vec4 = reader.read_array(reader.read_vec4)

        elif cmd_id == 33:  # CmdCreateTexture2D
            tex_guid = reader.read_guid()
            w = reader.read_i32()
            h = reader.read_i32()
            fmt = reader.read_string()
            mips = reader.read_bool()
            filter_mode = reader.read_string()
            tname = reader.read_string()
            pixels = reader.read_array(reader.read_color32)
            textures[tex_guid] = {
                "name": tname,
                "width": w,
                "height": h,
                "format": fmt,
            }

        elif cmd_id == 34:  # CmdLoadAssemblyFromAssetBundle
            assembly_name = reader.read_string()
            bundle_guid = reader.read_guid()

        elif cmd_id == 35:  # CmdCreateInlinePrefab
            go_guid = reader.read_guid()
            prefab_guid = reader.read_guid()

        else:
            raise ValueError(f"Unknown command ID: {cmd_id} at pos {reader.pos}")

    return {
        "version": version,
        "export_type": export_type,
        "assets": assets,
        "materials": materials,
        "textures": textures,
        "game_objects": game_objects,
        "components": components,
        "transforms": transforms,
        "prefabs": prefabs,
        "cmd_count": cmd_count,
        "cmd_counts": cmd_counts,
        "bytes_read": reader.pos,
        "total_bytes": len(data),
    }


# ---------------------------------------------------------------------------
# 2. Geometry Extraction Helpers
# ---------------------------------------------------------------------------

def extract_all_triangles(sp_data: dict) -> list:
    """
    Extracts all triangles from all Mesh assets in the compiled .sp stream.
    Each triangle dict contains:
      - v0, v1, v2: 3D coordinates
      - mname: Mesh name (e.g. 'd3_sp_level01__RenderMesh0097_017')
      - flags: Mesh flags
      - stored_n: Average stored vertex normal
      - geom_n: Geometric normal derived from vertex winding (v1-v0) x (v2-v0)
      - area: Triangle surface area in m^2
      - bounds: min_x, max_x, min_y, max_y, min_z, max_z
      - is_render: True if RenderMesh, False if CollisionMesh
      - chunk_num: Parsed chunk number from mesh name
    """
    tris = []
    for asset in sp_data.get("assets", {}).values():
        if asset.get("type") != "Mesh":
            continue
        mname = asset.get("name", "")
        flags = asset.get("flags", 0)
        verts = asset.get("verts", [])
        normals = asset.get("normals", [])
        is_render = "RenderMesh" in mname
        chunk_num = -1
        if "__RenderMesh" in mname:
            try:
                chunk_num = int(mname.split("__RenderMesh")[1].split("_")[0])
            except (IndexError, ValueError):
                pass
        elif "__CollisionMesh" in mname:
            try:
                chunk_num = int(mname.split("__CollisionMesh")[1].split("_")[0])
            except (IndexError, ValueError):
                pass

        for submesh in asset.get("submeshes", []):
            for i in range(0, len(submesh), 3):
                i0, i1, i2 = submesh[i], submesh[i + 1], submesh[i + 2]
                v0, v1, v2 = verts[i0], verts[i1], verts[i2]

                # Stored normal average
                n0 = normals[i0] if normals and i0 < len(normals) else (0.0, 0.0, 0.0)
                n1 = normals[i1] if normals and i1 < len(normals) else (0.0, 0.0, 0.0)
                n2 = normals[i2] if normals and i2 < len(normals) else (0.0, 0.0, 0.0)
                sn = (
                    (n0[0] + n1[0] + n2[0]) / 3.0,
                    (n0[1] + n1[1] + n2[1]) / 3.0,
                    (n0[2] + n1[2] + n2[2]) / 3.0,
                )

                # Geometric normal & area from winding
                e1 = (v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2])
                e2 = (v2[0] - v0[0], v2[1] - v0[1], v2[2] - v0[2])
                nx = e1[1] * e2[2] - e1[2] * e2[1]
                ny = e1[2] * e2[0] - e1[0] * e2[2]
                nz = e1[0] * e2[1] - e1[1] * e2[0]
                length = math.sqrt(nx * nx + ny * ny + nz * nz)
                gn = (nx / length, ny / length, nz / length) if length > 1e-9 else (0.0, 0.0, 0.0)
                area = 0.5 * length

                tris.append({
                    "v0": v0,
                    "v1": v1,
                    "v2": v2,
                    "mname": mname,
                    "flags": flags,
                    "stored_n": sn,
                    "geom_n": gn,
                    "area": area,
                    "min_x": min(v0[0], v1[0], v2[0]),
                    "max_x": max(v0[0], v1[0], v2[0]),
                    "min_y": min(v0[1], v1[1], v2[1]),
                    "max_y": max(v0[1], v1[1], v2[1]),
                    "min_z": min(v0[2], v1[2], v2[2]),
                    "max_z": max(v0[2], v1[2], v2[2]),
                    "is_render": is_render,
                    "chunk_num": chunk_num,
                })
    return tris


# ---------------------------------------------------------------------------
# 3. Job 1: Verification Against Stock Proof Case (sp_training)
# ---------------------------------------------------------------------------

def verify_sp_training_proof(sp_path: Path = None, overload_path: Path = None) -> dict:
    """
    Decompiles sp_training.sp and diffs the result against known sp_training.overload.
    Verifies segment count, entity count, and vertex count.
    """
    if sp_path is None:
        sp_path = REPO_ROOT / "scratch" / "sp_training.sp"
    if overload_path is None:
        candidates = [
            Path(r"D:\OverloadLevelEditor\Sample Levels\sp_training.overload"),
            Path(r"D:\InfernoGit\Inferno\Sample Levels\sp_training.overload"),
            REPO_ROOT / "scratch" / "Sample Levels" / "sp_training.overload",
        ]
        for c in candidates:
            if c.exists():
                overload_path = c
                break

    if not sp_path.exists():
        raise FileNotFoundError(f"Proof file missing: {sp_path}")
    if not overload_path or not overload_path.exists():
        raise FileNotFoundError(f"Proof reference missing: {overload_path}")

    # Parse .overload JSON
    with open(overload_path, "r", encoding="utf-8") as f:
        ov = json.load(f)

    ov_segs = ov.get("segments", {})
    ov_verts = ov.get("verts", {})
    ov_entities = ov.get("entities", {})

    # Parse compiled .sp
    sp = parse_sp_binary(sp_path)
    lg = [a for a in sp["assets"].values() if a.get("type") == "LevelGeometry"][0]
    sp_segs = lg["segments"]
    sp_verts = lg["segment_verts"]
    sp_entities = [go for go in sp["game_objects"].values() if go.get("prefab")]

    seg_match = len(ov_segs) == len(sp_segs)
    vert_match = len(ov_verts) == len(sp_verts)
    ent_match = len(ov_entities) == len(sp_entities)

    diffs = [
        "Vertex dictionary keys: .overload stores sparse string IDs ('0', '1641'); .sp packs active vertices contiguously into compact 0..N-1 array.",
        "Editor metadata omitted from .sp runtime binary: 'marked', 'deformation_preset', 'tex_name', and editor camera settings.",
        "Runtime geometry compilation: High-level JSON faces and decal references in .overload are baked into chunk render and collision meshes in .sp.",
        "Entity representation: High-level JSON entities in .overload are instantiated via CmdInstantiatePrefab and configured via CmdGameObjectSetComponentProperty in .sp.",
    ]

    return {
        "pass": seg_match and vert_match and ent_match,
        "segments": {"overload": len(ov_segs), "sp": len(sp_segs), "match": seg_match},
        "vertices": {"overload": len(ov_verts), "sp": len(sp_verts), "match": vert_match},
        "entities": {"overload": len(ov_entities), "sp": len(sp_entities), "match": ent_match},
        "non_round_tripping_fields": diffs,
    }


# ---------------------------------------------------------------------------
# 4. Bounding Box & Room Footprint Queries
# ---------------------------------------------------------------------------

def query_bounding_box(tris: list, box_min: tuple, box_max: tuple) -> dict:
    """
    Computes exact triangle count, surface area, and normal distribution inside a bounding box.
    """
    bx0, by0, bz0 = box_min
    bx1, by1, bz1 = box_max

    in_box = [
        t for t in tris
        if (t["max_x"] >= bx0 and t["min_x"] <= bx1 and
            t["max_y"] >= by0 and t["min_y"] <= by1 and
            t["max_z"] >= bz0 and t["min_z"] <= bz1)
    ]

    total_area = sum(t["area"] for t in in_box)
    up = [t for t in in_box if t["geom_n"][1] > 0.7]
    down = [t for t in in_box if t["geom_n"][1] < -0.7]
    side = [t for t in in_box if -0.7 <= t["geom_n"][1] <= 0.7]

    return {
        "total_triangles": len(in_box),
        "total_area": total_area,
        "up_triangles": len(up),
        "up_area": sum(t["area"] for t in up),
        "down_triangles": len(down),
        "down_area": sum(t["area"] for t in down),
        "side_triangles": len(side),
        "side_area": sum(t["area"] for t in side),
    }


# ---------------------------------------------------------------------------
# 5. Room Ceiling Winding & Doubled/Reversed Copy Check
# ---------------------------------------------------------------------------

def query_room_ceilings(tris: list) -> dict:
    """
    Analyzes horizontal ceiling triangles in Rooms 45, 86, 87, 88:
    - Vertex winding order and geometric normal vs stored normal
    - Visible side facing direction (DOWN into room vs UP into void)
    - Whether stored normal points down while winding faces up
    - Doubled / reversed copy presence in RenderMesh vs CollisionMesh
    """
    # Build spatial lookup of vertex triples to check for reversed/doubled copies
    render_tris = [t for t in tris if t["is_render"]]
    collision_tris = [t for t in tris if not t["is_render"]]

    r_set = {}
    for idx, t in enumerate(render_tris):
        k = frozenset([
            (round(t["v0"][0], 2), round(t["v0"][1], 2), round(t["v0"][2], 2)),
            (round(t["v1"][0], 2), round(t["v1"][1], 2), round(t["v1"][2], 2)),
            (round(t["v2"][0], 2), round(t["v2"][1], 2), round(t["v2"][2], 2)),
        ])
        r_set.setdefault(k, []).append(idx)

    c_set = {}
    for idx, t in enumerate(collision_tris):
        k = frozenset([
            (round(t["v0"][0], 2), round(t["v0"][1], 2), round(t["v0"][2], 2)),
            (round(t["v1"][0], 2), round(t["v1"][1], 2), round(t["v1"][2], 2)),
            (round(t["v2"][0], 2), round(t["v2"][1], 2), round(t["v2"][2], 2)),
        ])
        c_set.setdefault(k, []).append(idx)

    rooms = [
        ("Room 45 (Fire Room)", 530.32, 637.47, 15.0, 49.0, 51.5),
        ("Room 86 (Key Room)", 735.85, 419.33, 6.0, 32.5, 34.0),
        ("Room 87 (Switch Room)", 800.93, 451.18, 6.0, 22.0, 24.0),
        ("Room 88 (Right Alcove)", 735.94, 482.90, 6.0, 32.5, 34.0),
    ]

    results = {}
    for rlabel, cx, cz, rad, y_min, y_max in rooms:
        r_in = [
            t for t in render_tris
            if (abs(t["geom_n"][1]) > 0.7 and
                y_min <= min(t["v0"][1], t["v1"][1], t["v2"][1]) <= y_max and
                (t["v0"][0] - cx)**2 + (t["v0"][2] - cz)**2 <= rad * rad)
        ]
        c_in = [
            t for t in collision_tris
            if (abs(t["geom_n"][1]) > 0.7 and
                y_min <= min(t["v0"][1], t["v1"][1], t["v2"][1]) <= y_max and
                (t["v0"][0] - cx)**2 + (t["v0"][2] - cz)**2 <= rad * rad)
        ]

        r_up = [t for t in r_in if t["geom_n"][1] > 0.7]
        r_down = [t for t in r_in if t["geom_n"][1] < -0.7]
        c_up = [t for t in c_in if t["geom_n"][1] > 0.7]
        c_down = [t for t in c_in if t["geom_n"][1] < -0.7]

        # Check for doubled copies in RenderMesh
        r_up_doubled = sum(
            1 for t in r_up
            if len(r_set.get(frozenset([
                (round(t["v0"][0], 2), round(t["v0"][1], 2), round(t["v0"][2], 2)),
                (round(t["v1"][0], 2), round(t["v1"][1], 2), round(t["v1"][2], 2)),
                (round(t["v2"][0], 2), round(t["v2"][1], 2), round(t["v2"][2], 2)),
            ]), [])) > 1
        )

        # Check whether stored normal points down while geometric normal points up
        stored_mismatches = sum(1 for t in r_up if t["stored_n"][1] < -0.7)

        results[rlabel] = {
            "render_up": len(r_up),
            "render_down": len(r_down),
            "collision_up": len(c_up),
            "collision_down": len(c_down),
            "render_up_doubled": r_up_doubled,
            "stored_down_geom_up_mismatch": stored_mismatches,
            "visible_facing_side": "DOWN (visible from below)" if len(r_down) > len(r_up) else "UP (culled from below)",
        }
    return results


# ---------------------------------------------------------------------------
# 6. Vertical Raycast Escape Check
# ---------------------------------------------------------------------------

def _ray_tri_intersect(orig: tuple, direction: tuple, v0: tuple, v1: tuple, v2: tuple):
    EPSILON = 1e-7
    e1 = (v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2])
    e2 = (v2[0] - v0[0], v2[1] - v0[1], v2[2] - v0[2])
    pvec = (
        direction[1] * e2[2] - direction[2] * e2[1],
        direction[2] * e2[0] - direction[0] * e2[2],
        direction[0] * e2[1] - direction[1] * e2[0],
    )
    det = e1[0] * pvec[0] + e1[1] * pvec[1] + e1[2] * pvec[2]
    if -EPSILON < det < EPSILON:
        return None
    inv_det = 1.0 / det
    tvec = (orig[0] - v0[0], orig[1] - v0[1], orig[2] - v0[2])
    u = (tvec[0] * pvec[0] + tvec[1] * pvec[1] + tvec[2] * pvec[2]) * inv_det
    if u < 0.0 or u > 1.0:
        return None
    qvec = (
        tvec[1] * e1[2] - tvec[2] * e1[1],
        tvec[2] * e1[0] - tvec[0] * e1[2],
        tvec[0] * e1[1] - tvec[1] * e1[0],
    )
    v = (direction[0] * qvec[0] + direction[1] * qvec[1] + direction[2] * qvec[2]) * inv_det
    if v < 0.0 or u + v > 1.0:
        return None
    t = (e2[0] * qvec[0] + e2[1] * qvec[1] + e2[2] * qvec[2]) * inv_det
    if t > EPSILON:
        return t
    return None


def query_raycast_escape(tris: list) -> dict:
    """
    Casts a grid of vertical rays upward (0, 1, 0) from inside Rooms 45, 86, 87, 88.
    Reports:
      - Rays hitting a downward-facing ceiling triangle (geom_ny < -0.7)
      - Rays hitting an upward/culled triangle (geom_ny >= -0.7)
      - Rays completely escaping to the sky/terrain
    """
    rooms = [
        ("Room 45 (Fire Room)", 530.32, 637.47, 8.0, 44.0),
        ("Room 86 (Key Room)", 735.85, 419.33, 4.0, 25.5),
        ("Room 87 (Switch Room)", 800.93, 451.18, 4.0, 24.5),
        ("Room 88 (Right Alcove)", 735.94, 482.90, 4.0, 25.5),
    ]

    results = {}
    for rlabel, cx, cz, rad, y_start in rooms:
        candidates = [
            t for t in tris
            if (t["max_x"] >= cx - rad and t["min_x"] <= cx + rad and
                t["max_z"] >= cz - rad and t["min_z"] <= cz + rad and
                t["max_y"] >= y_start)
        ]

        total_rays = 0
        hit_downward = 0
        hit_upward_culled = 0
        escaped_completely = 0
        step = 0.5
        steps = int(rad / step)

        for ix in range(-steps, steps + 1):
            for iz in range(-steps, steps + 1):
                dx = ix * step
                dz = iz * step
                if dx * dx + dz * dz <= rad * rad:
                    total_rays += 1
                    orig = (cx + dx, y_start, cz + dz)
                    closest_t = 1e9
                    closest_tri = None
                    for t in candidates:
                        if t["max_x"] < orig[0] or t["min_x"] > orig[0]:
                            continue
                        if t["max_z"] < orig[2] or t["min_z"] > orig[2]:
                            continue
                        dist = _ray_tri_intersect(orig, (0.0, 1.0, 0.0), t["v0"], t["v1"], t["v2"])
                        if dist is not None and dist < closest_t:
                            closest_t = dist
                            closest_tri = t

                    if closest_tri is None:
                        escaped_completely += 1
                    elif closest_tri["geom_n"][1] < -0.7:
                        hit_downward += 1
                    else:
                        hit_upward_culled += 1

        results[rlabel] = {
            "total_rays": total_rays,
            "hit_downward_ceiling": hit_downward,
            "hit_upward_or_culled": hit_upward_culled,
            "escaped_completely": escaped_completely,
            "total_escaping_or_culled": hit_upward_culled + escaped_completely,
        }
    return results


# ---------------------------------------------------------------------------
# 7. Terrain Penetration Check
# ---------------------------------------------------------------------------

def query_terrain_penetration(tris: list) -> dict:
    """
    Checks whether terrain triangles (outdoor chunks 113 to 142) penetrate indoor volumes:
    shredder tube, matcen approach tubes, matcen exit approach, and R86/R87.
    """
    terrain_chunks = set(range(113, 143))
    terrain_tris = [t for t in tris if t["chunk_num"] in terrain_chunks]

    volumes = [
        ("Shredder tube interior (seg 563)", (442.5, 53.8, 509.0), (446.5, 56.5, 524.0)),
        ("Matcen approach tube (seg 293)", (697.0, 57.5, 421.0), (706.5, 61.0, 435.0)),
        ("Matcen approach tube (seg 311)", (697.0, 57.5, 467.0), (706.5, 61.0, 481.0)),
        ("Matcen exit approach (Room 77->76)", (730.0, 48.0, 438.0), (760.0, 56.0, 464.0)),
        ("Room 86 interior (Key Room)", (717.49, 32.97, 399.75), (751.62, 43.95, 434.81)),
        ("Room 87 interior (Switch Room)", (784.65, 22.81, 435.94), (814.54, 33.78, 466.42)),
    ]

    results = {}
    for label, bmin, bmax in volumes:
        cnt = 0
        for t in terrain_tris:
            if (t["max_x"] >= bmin[0] and t["min_x"] <= bmax[0] and
                t["max_y"] >= bmin[1] and t["min_y"] <= bmax[1] and
                t["max_z"] >= bmin[2] and t["min_z"] <= bmax[2]):
                cnt += 1
        results[label] = {
            "penetrating_triangles": cnt,
            "clean": cnt == 0,
        }
    return results


# ---------------------------------------------------------------------------
# 8. Entity Queries (Exit Force Field at Seg 420)
# ---------------------------------------------------------------------------

def query_entity_by_position(sp_data: dict, near_pos: tuple, tol: float = 3.0, prefab_filter: str = None) -> list:
    """
    Finds entities in compiled .sp within tol distance of near_pos.
    """
    matches = []
    transforms = sp_data.get("transforms", {})
    game_objects = sp_data.get("game_objects", {})

    for tr_guid, tr in transforms.items():
        props = tr.get("properties", {})
        pos_val = props.get("position", {}).get("value")
        rot_val = props.get("rotation", {}).get("value")
        if pos_val and len(pos_val) == 3:
            dist = math.dist(pos_val, near_pos)
            if dist <= tol:
                go = game_objects.get(tr.get("go_guid", ""), {})
                prefab = go.get("prefab")
                if prefab_filter and prefab_filter.lower() not in (prefab or "").lower():
                    continue
                matches.append({
                    "go_guid": go.get("guid"),
                    "tr_guid": tr_guid,
                    "name": go.get("name"),
                    "prefab": prefab,
                    "position": pos_val,
                    "rotation": rot_val,
                    "distance": dist,
                })
    return matches


# ---------------------------------------------------------------------------
# 9. CLI & High-Level Inspection Suite
# ---------------------------------------------------------------------------

def run_inspection(sp_path: Path, verbose: bool = True) -> dict:
    if verbose:
        print("=" * 80)
        print(f"COMPILED .SP BINARY INSPECTION: {sp_path.name}")
        print("=" * 80)

    sp_data = parse_sp_binary(sp_path)
    tris = extract_all_triangles(sp_data)

    if verbose:
        print(f"Stream version: {sp_data['version']} | Export type: {sp_data['export_type']}")
        print(f"Total commands: {sp_data['cmd_count']:,} | Total bytes: {sp_data['total_bytes']:,}")
        print(f"Compiled triangles: {len(tris):,} (RenderMesh: {sum(1 for t in tris if t['is_render']):,}, CollisionMesh: {sum(1 for t in tris if not t['is_render']):,})")

    # 1. Bounding Boxes
    boxes = {
        "Room 45 (Fire Room)": ((515.26, 42.48, 622.41), (545.38, 50.40, 652.53)),
        "Room 86 (Key Room)": ((717.49, 32.97, 399.75), (751.62, 43.95, 434.81)),
        "Room 87 (Switch Room)": ((784.65, 22.81, 435.94), (814.54, 33.78, 466.42)),
        "Room 88 (Right Alcove)": ((717.49, 32.97, 467.54), (751.62, 43.94, 502.59)),
    }
    box_res = {label: query_bounding_box(tris, bmin, bmax) for label, (bmin, bmax) in boxes.items()}

    # 2. Ceiling Winding & Doubled Copies
    ceil_res = query_room_ceilings(tris)

    # 3. Raycast Escape Check
    ray_res = query_raycast_escape(tris)

    # 4. Terrain Penetration
    terrain_res = query_terrain_penetration(tris)

    # 5. Exit Force Field at Seg 420
    ff_matches = query_entity_by_position(sp_data, (699.77, 59.17, 451.17), tol=2.0, prefab_filter="force_field")

    if verbose:
        print("\n--- 1. World-Space Room Footprints & Normals ---")
        for label, b in box_res.items():
            print(f"  {label}: {b['total_triangles']} tris, Area={b['total_area']:.2f} m^2 | UP={b['up_triangles']} ({b['up_area']:.2f} m^2), DOWN={b['down_triangles']} ({b['down_area']:.2f} m^2), SIDE={b['side_triangles']} ({b['side_area']:.2f} m^2)")

        print("\n--- 2. Ceiling Winding, Facing Side & Doubled Copies ---")
        for label, c in ceil_res.items():
            print(f"  {label}:")
            print(f"    RenderMesh: UP={c['render_up']} | DOWN={c['render_down']} | Doubled copies in RenderMesh={c['render_up_doubled']}")
            print(f"    CollisionMesh: UP={c['collision_up']} | DOWN={c['collision_down']}")
            print(f"    Stored normal mismatches: {c['stored_down_geom_up_mismatch']}")
            print(f"    Visible facing side (by winding): {c['visible_facing_side']}")

        print("\n--- 3. Vertical Raycast Escape Check (Floor upward grid) ---")
        for label, r in ray_res.items():
            pct_culled = 100.0 * r['total_escaping_or_culled'] / r['total_rays'] if r['total_rays'] else 0.0
            print(f"  {label}: {r['total_rays']} rays -> {r['hit_downward_ceiling']} hit downward ceiling (ny < -0.7), {r['hit_upward_or_culled']} hit upward/culled surface, {r['escaped_completely']} escaped completely (Escaping/Fly-through: {r['total_escaping_or_culled']} = {pct_culled:.1f}%)")

        print("\n--- 4. Terrain Penetration Check ---")
        for label, t in terrain_res.items():
            status = "PASS (0 penetrating tris)" if t['clean'] else f"FAIL ({t['penetrating_triangles']} penetrating tris)"
            print(f"  {label}: {status}")

        print("\n--- 5. Exit Force Field at Seg 420 ([699.77, 59.17, 451.17]) ---")
        if ff_matches:
            for m in ff_matches:
                print(f"  Found {m['name']} (prefab: {m['prefab']}):")
                print(f"    GameObject GUID: {m['go_guid']}")
                print(f"    Transform GUID: {m['tr_guid']}")
                print(f"    Position: {[round(x, 4) for x in m['position']]}")
                rot_str = [round(x, 6) for x in m['rotation']] if m['rotation'] else "None"
                print(f"    Rotation (quaternion): {rot_str}")
        else:
            print("  MISSING! No force field entity near seg 420!")

    return {
        "stream_info": {
            "version": sp_data["version"],
            "export_type": sp_data["export_type"],
            "cmd_count": sp_data["cmd_count"],
            "total_bytes": sp_data["total_bytes"],
            "total_triangles": len(tris),
        },
        "bounding_boxes": box_res,
        "ceilings": ceil_res,
        "raycasts": ray_res,
        "terrain": terrain_res,
        "force_field": ff_matches,
    }


def main():
    parser = argparse.ArgumentParser(description="Inspect Overload compiled .sp binary files.")
    parser.add_argument("sp_path", nargs="?", default=str(REPO_ROOT / "output" / "d3_sp_level01" / "d3_sp_level01.sp"), help="Path to .sp file")
    parser.add_argument("--proof", action="store_true", help="Run sp_training proof case verification")
    parser.add_argument("--all", action="store_true", help="Run full inspection suite")
    args = parser.parse_args()

    if args.proof:
        print("=" * 80)
        print("RUNNING PROOF CASE VERIFICATION (sp_training.sp vs sp_training.overload)")
        print("=" * 80)
        res = verify_sp_training_proof()
        print(f"Proof Result: {'PASS' if res['pass'] else 'FAIL'}")
        print(f"  Segments: {res['segments']['sp']} in .sp vs {res['segments']['overload']} in .overload (match: {res['segments']['match']})")
        print(f"  Vertices: {res['vertices']['sp']} in .sp vs {res['vertices']['overload']} in .overload (match: {res['vertices']['match']})")
        print(f"  Entities: {res['entities']['sp']} in .sp vs {res['entities']['overload']} in .overload (match: {res['entities']['match']})")
        print("Non-round-tripping fields:")
        for d in res["non_round_tripping_fields"]:
            print(f"  - {d}")
        if not res["pass"]:
            sys.exit(1)

    sp_file = Path(args.sp_path)
    if not sp_file.exists():
        print(f"Error: {sp_file} does not exist.")
        sys.exit(1)

    run_inspection(sp_file, verbose=True)


if __name__ == "__main__":
    main()
