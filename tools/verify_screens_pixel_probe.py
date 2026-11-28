#!/usr/bin/env python3
"""Verifier for the OLMod screens pixel probe (Nov 28, 2026).

Proves the DLL-only pixel probe in GameMod/ScreenProbe.cs -- a
level-load runtime probe that reads the ACTUAL PIXELS of each screen
material's mainTexture (the [SCREEN PROBE] before it read names
only, and all 78 verdicts were OK while the dead twin still renders
purple; the conversion was exonerated on disk, so the purple is
introduced at runtime). The probe logs, per screen object, mean
RGBA + MD5 of the raw pixel bytes + sample pixels + a
PURPLE-TINT / PIXEL-OK / PIXEL-UNKNOWN verdict, plus a per-material
agree summary, plus a ~30 s delayed re-read (RESAMPLE) that reports
whether the pixels changed after load:
  1. rebuilds the DLL from source (MSBuild Restore + Rebuild) and
     checks the build log for errors / unexpected warnings;
  2. parses the probe's pixel code FROM the shipped .cs (never a
     copy) -- the pixel-read paths (direct GetPixels32 / blit
     fallback), the verdict heuristic, the formatters, the resampler
     -- and proves the probe is read-only (sharedMaterials only, no
     SetTexture/SetColor/EnableKeyword, no material instantiation,
     no assignment to mainTexture; the only GameObject created is
     the resampler timer host, mirroring TextureMotionManager's
     manager object, and the only Destroy calls are that host's own
     teardown and the blit path's scratch Texture2D) and hooks the
     same StartLevel point TextureMotionManager.Scan runs;
  3. checks the built DLL carries the pixel-probe code and the
     "[PIXEL PROBE]" prefix, the [SCREEN PROBE] code, the cycling
     fix (cba1120) and the GlobalFog fix strings, and that
     SwatterFire is still absent;
  4. checks the git scope vs the d7ae9af baseline (only the probe
     .cs, this verifier + its harness, and the report may differ)
     and that d7ae9af, cba1120 and 43e31f0 are ancestors;
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not an older staged DLL, and that the live DLL
     is still 754b6f9d and live L1.sp still fcd7da23 (stage-only);
  6. RUNTIME HARNESS: compiles the C# harness and runs it against
     the REAL built DLL -- it invokes the shipped probe's own pure
     pixel methods (PixelVerdict / AnalyzePixels / SamplesString /
     Md5Hex / FormatPixelLine / FormatPixelMatLine /
     FormatResampleLine) via reflection over the live .sp's own
     Cmd 33 bytes (the dataplogo MD5 must equal the MD5 computed
     from the .sp in this verifier -- never hardcoded),
     purple/magenta textures (must report PURPLE-TINT), a
     non-readable simulation (AnalyzePixels with readable=False
     must report PIXEL-UNKNOWN without throwing), identical pixel
     arrays (identical MD5s), and byte-exact formatter lines. The
     same run is repeated against the STAGED DLL and must give
     byte-identical output. A static byte-presence check alone is
     NOT sufficient -- this section is the verdict on the pixel
     logic. LIMITATION (proven, not assumed): ReadTexturePixels
     itself cannot be invoked outside the engine -- its body calls
     Unity ECalls (GetPixels32 / Graphics.Blit / ReadPixels) and
     the runtime refuses to JIT a method containing ECall
     references unless the caller is a Unity system module
     ("ECall methods must be packaged into a system module"; the
     harness reproduces this SecurityException for a null
     argument before any of its code runs). The harness therefore
     checks the method's PRESENCE only. The blit path's SUCCESS
     (a real non-readable Texture2D returning pixels) and the
     null fail-open can only be proven by the flight log -- a
     path=blit line with real pixels, or a PIXEL-UNKNOWN line
     for a null texture. What the harness DOES prove: the pure
     analysis the blit path feeds into is correct, the shipped
     verdict rule flags matcen + magenta and clears the healthy
     screens, and the method the game calls is present in the
     DLL. Code inspection (this verifier's section 2) proves the
     null check precedes any Unity call in ReadTexturePixels,
     so in the game a null texture returns PIXEL-UNKNOWN
     without throwing;
  7. HOOK: proves the probe hooks the level-load point -- the
     nested HarmonyPatch type + its Postfix method exist in the
     compiled built AND staged DLLs, the source attribute line is
     identical to SkyProbe's (flight-proven) and to
     TextureMotionManager's (the point Scan runs), and the DLL
     metadata carries the GameplayManager/StartLevel names; the
     PixelProbeResampler type + its Update method exist in both
     DLLs. The per-object enumeration and the 30 s timer firing
     over a live scene cannot run outside the engine; the flight
     log is the final proof -- but the harness proves the pixel
     math, the formatters and the hook that drive them, on the
     real DLL;
  8. EXISTING PROBE UNCHANGED: re-runs the existing screens-probe
     verifier's HARNESS (§6) + HOOK (§7) logic -- its own harness
     source + cases, unmodified -- against the NEW built DLL and
     the OLD staged DLL (screens-runtime-probe, 754b6f9d); the
     output must be byte-identical and all 51 cases correct, so
     the [SCREEN PROBE] lines are byte-identical to before. (The
     old verifier's §2 source-marker check is NOT re-run: it bans
     `new GameObject` outright, and the pixel probe legitimately
     adds one resampler timer host -- the pattern
     TextureMotionManager uses. This verifier's §2 supersedes it
     with the scoped allowance: exactly one `new GameObject`,
     the PixelProbeResampler host, and exactly two Destroy calls,
     the host teardown and the blit scratch texture.)

Byte order (the MD5's meaning): the canonical MD5 is over the raw
RGBA bytes in the order Unity's GetPixels32 returns them
(row-major, bottom row first). The .sp Cmd 33 blob is stored in
exactly that order -- byte-proven Nov 28 (blob == baked PNG
flipped vertically, blob != PNG top-down). So the expected MD5 in
§6 is the MD5 of the .sp blob bytes directly, with no flip. The
samples in §6 are computed in image terms over that bottom-up
array (center, TL, TR, BL, BL/BR as the shipped SamplesString
defines them).

Verdict heuristic (shipped, see ScreenProbe.cs header): PURPLE-TINT
if meanB > meanG + 30 AND meanR > meanG + 20. This is a deliberate
correction to the prompt's literal formula (meanB > meanR + 20),
which FAILS both of the prompt's own required cases (matcen mean
(128.6,76.4,146.0): 146 > 148.6 is false; pure magenta (255,0,255):
255 > 275 is false) and nearly false-flags healthy datapani
(B-R=+20.0, margin 0.1). The shipped rule flags matcen and magenta
and clears the 6 healthy screen means from the live .sp.

Modes:
  default        all sections.
  --skip-harness sections 1-5 + 7-source only; verdict is PASS
                 (harness skipped) -- the harness must then be
                 proven separately with --harness-only.
  --harness-only sections 2 (parse) + 6 + 7 + 8 only.

Exit codes: 0 = PASS, 1 = FAIL, 2 = usage error.

Runs on DarkCort (all sections).
"""
import argparse
import base64
import hashlib
import os
import re
import shutil
import struct
import subprocess
import sys

# Never write bytecode for the imported old verifier (section 8):
# a .pyc next to it would show up in the section-4 git diff.
sys.dont_write_bytecode = True

BASELINE = "d7ae9af"
RESOURCE_READ_FIX = "cba1120"
GLOBALFOG_FIX = "43e31f0"
BRANCH = "guidebot-combined"
OLD_STAGED_MD5_PREFIXES = ("5134ee52", "0a5feab3", "09942743", "52561f7f",
                           "d1a91466", "754b6f9d")
LIVE_DLL_MD5 = "754b6f9d7e3e79df0aa977f49a6534fc"  # full; prefix 754b6f9d
LIVE_L1_SP_MD5 = "fcd7da2381e2b1c0739ae8fc6e668edb"
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSC_CANDIDATES = [
    r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe",
]
CSPROJ = "GameMod.csproj"
CSPROJ_DIR = "GameMod"  # the .csproj lives in <repo>/GameMod/, not the root
DLL_REL = os.path.join("GameMod", "bin", "Release", "GameMod.dll")
STAGING_DIR = r"C:\Users\admin\staging\screens-pixel-probe"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
HARNESS_SRC = "verify_screens_pixel_probe_harness.cs"
HARNESS_EXE = os.path.join(STAGING_DIR, "harness.exe")
CASES_FILE = os.path.join(STAGING_DIR, "harness-cases.txt")
OLD_STAGING_DIR = r"C:\Users\admin\staging\screens-runtime-probe"
OLD_STAGED_DLL = os.path.join(OLD_STAGING_DIR, "GameMod.dll")
LIVE_DLL_CANDIDATES = [
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll",
]
LIVE_L1_SP_CANDIDATES = [
    r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp",
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp",
]
ALLOWED_DIFF = {
    "GameMod/ScreenProbe.cs",
    "tools/verify_screens_pixel_probe.py",
    "tools/verify_screens_pixel_probe_harness.cs",
    "docs/reports/screens-pixel-probe-2026-11-28.md",
    "docs/reports/screens-pixel-probe-2026-11-28.md.md5",
}
REQUIRED_DIFF = {
    "GameMod/ScreenProbe.cs",
    "tools/verify_screens_pixel_probe.py",
    "tools/verify_screens_pixel_probe_harness.cs",
}
# Only these pre-existing warnings are acceptable in the build log.
ALLOWED_WARNINGS = {"CS0162", "CS0414"}
HOOK_ATTR = '[HarmonyPatch(typeof(GameplayManager), "StartLevel")]'
# The 7 screen textures (from the dead-twin diagnosis + the probe).
SCREEN_TEXTURES = {"dataplogo", "datalogon", "lwpiltop", "datascroll",
                   "datapani", "energycenter1", "matcen"}


def log(msg):
    print(msg, flush=True)


def fail(msg):
    log("  FAIL: " + msg)
    return False


def ok(msg):
    log("  ok: " + msg)
    return True


def run(cmd, cwd=None, timeout=1200, env=None):
    return subprocess.run(cmd, cwd=cwd, timeout=timeout, env=env,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, errors="replace")


def md5(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def find_repo_root(start):
    d = os.path.abspath(start)
    while True:
        if os.path.isdir(os.path.join(d, ".git")) and os.path.isfile(
                os.path.join(d, CSPROJ_DIR, CSPROJ)):
            return d
        parent = os.path.dirname(d)
        if parent == d:
            return None
        d = parent


# ------------------------------------------- inline .sp Cmd 33 reader
# A minimal port of the .sp command walker (d3_sp.py's
# _sp_read_all_commands / _SPStreamCursor), sufficient to walk the
# whole command stream and extract Cmd 33 (CreateTexture2D) blobs.
# Ported faithfully (same VT constants, same framing); validated by
# the verifier itself (§6 asserts 59 Cmd 33 textures / 59 distinct
# names, and the dataplogo MD5 must equal the MD5 computed here).
_SP_VT_STRING = 0
_SP_VT_BOOL = 1
_SP_VT_BYTE = 2
_SP_VT_UINT = 7
_SP_VT_INT = 8
_SP_VT_FLOAT = 11
_SP_VT_GUID = 13
_SP_VT_VECTOR2 = 14
_SP_VT_VECTOR3 = 15
_SP_VT_VECTOR4 = 16
_SP_VT_COLOR = 17
_SP_VT_QUATERNION = 18
_SP_VT_ENUM = 19
_SP_VT_OBJECT = 20
_SP_VT_VECTOR3B = 21
_SP_VT_MATRIX4X4 = 22
_SP_VT_COLOR32 = 23
_SP_VT_BONEWEIGHT = 24
_SP_VT_EXISTING_OBJECT_FLAG = 32
_SP_VT_FROM_ASSET = 62
_SP_VT_UNKNOWN = 63
_SP_VT_OBJECT_FLAG = 64
_SP_VT_ARRAY_FLAG = 128
_SP_VT_INT_ARRAY = _SP_VT_INT | _SP_VT_ARRAY_FLAG
_SP_VT_FLOAT_ARRAY = _SP_VT_FLOAT | _SP_VT_ARRAY_FLAG
_SP_VT_STRING_ARRAY = _SP_VT_STRING | _SP_VT_ARRAY_FLAG
_SP_VT_VECTOR2_ARRAY = _SP_VT_VECTOR2 | _SP_VT_ARRAY_FLAG
_SP_VT_VECTOR3_ARRAY = _SP_VT_VECTOR3 | _SP_VT_ARRAY_FLAG
_SP_VT_VECTOR4_ARRAY = _SP_VT_VECTOR4 | _SP_VT_ARRAY_FLAG
_SP_VT_COLOR_ARRAY = _SP_VT_COLOR | _SP_VT_ARRAY_FLAG
_SP_VT_COLOR32_ARRAY = _SP_VT_COLOR32 | _SP_VT_ARRAY_FLAG
_SP_VT_BONEWEIGHT_ARRAY = _SP_VT_BONEWEIGHT | _SP_VT_ARRAY_FLAG
_SP_VT_MATRIX4X4_ARRAY = _SP_VT_MATRIX4X4 | _SP_VT_ARRAY_FLAG
_SP_VT_INT_ARRAY_ARRAY = 255
_SP_VT_SEGMENT_LIGHT_INFO = _SP_VT_OBJECT_FLAG + 1
_SP_VT_SEGMENT_REFLECTION_PROBE_INFO = _SP_VT_OBJECT_FLAG + 2
_SP_VT_LEVEL_DATA__PORTAL_DOOR_CONNECTION = _SP_VT_OBJECT_FLAG + 3
_SP_VT_LEVEL_DATA__SPAWN_POINT = _SP_VT_OBJECT_FLAG + 4
_SP_VT_LEVEL_GEOMETRY = _SP_VT_OBJECT_FLAG + 5
_SP_VT_MESH = _SP_VT_OBJECT_FLAG + 6
_SP_VT_PORTAL_POLYGON_DATA = _SP_VT_OBJECT_FLAG + 7
_SP_VT_PORTAL_DATA = _SP_VT_OBJECT_FLAG + 8
_SP_VT_SEGMENT_DATA = _SP_VT_OBJECT_FLAG + 9
_SP_VT_BSP_TREE_NODE = _SP_VT_OBJECT_FLAG + 10
_SP_VT_AABB = _SP_VT_OBJECT_FLAG + 11
_SP_VT_AABB_TREE_NODE = _SP_VT_OBJECT_FLAG + 12
_SP_VT_CHUNK_DATA = _SP_VT_OBJECT_FLAG + 13
_SP_VT_CHUNK_PORTAL = _SP_VT_OBJECT_FLAG + 14
_SP_VT_PORTAL_GEOM_TRIANGLE = _SP_VT_OBJECT_FLAG + 15
_SP_VT_PORTAL_GEOM_DATA = _SP_VT_OBJECT_FLAG + 16
_SP_VT_PATH_DISTANCE_DATA = _SP_VT_OBJECT_FLAG + 17
_SP_OBJ_TYPES = {
    _SP_VT_SEGMENT_LIGHT_INFO: [_SP_VT_INT, _SP_VT_INT, _SP_VT_GUID],
    _SP_VT_SEGMENT_REFLECTION_PROBE_INFO: [_SP_VT_INT, _SP_VT_INT, _SP_VT_GUID],
    _SP_VT_LEVEL_DATA__PORTAL_DOOR_CONNECTION: [_SP_VT_INT, _SP_VT_GUID],
    _SP_VT_LEVEL_DATA__SPAWN_POINT: [_SP_VT_VECTOR3, _SP_VT_QUATERNION,
                                     _SP_VT_INT, _SP_VT_INT],
    _SP_VT_PORTAL_POLYGON_DATA: [_SP_VT_VECTOR3, _SP_VT_FLOAT, _SP_VT_INT_ARRAY],
    _SP_VT_PORTAL_DATA: [_SP_VT_INT, _SP_VT_INT, _SP_VT_INT, _SP_VT_INT,
                         _SP_VT_PORTAL_POLYGON_DATA | _SP_VT_ARRAY_FLAG],
    _SP_VT_SEGMENT_DATA: [
        _SP_VT_INT_ARRAY, _SP_VT_VECTOR3, _SP_VT_VECTOR3, _SP_VT_VECTOR3,
        _SP_VT_VECTOR4_ARRAY, _SP_VT_INT_ARRAY, _SP_VT_INT, _SP_VT_UINT,
        _SP_VT_UINT, _SP_VT_BOOL, _SP_VT_INT, _SP_VT_INT,
        _SP_VT_FLOAT_ARRAY, _SP_VT_INT_ARRAY],
    _SP_VT_BSP_TREE_NODE: [_SP_VT_VECTOR4, _SP_VT_INT, _SP_VT_INT],
    _SP_VT_AABB: [_SP_VT_VECTOR3, _SP_VT_VECTOR3],
    _SP_VT_AABB_TREE_NODE: [_SP_VT_AABB, _SP_VT_INT, _SP_VT_INT, _SP_VT_INT],
    _SP_VT_CHUNK_DATA: [_SP_VT_INT_ARRAY, _SP_VT_INT_ARRAY, _SP_VT_BOOL],
    _SP_VT_CHUNK_PORTAL: [_SP_VT_INT, _SP_VT_INT, _SP_VT_INT, _SP_VT_INT,
                          _SP_VT_INT, _SP_VT_INT, _SP_VT_INT],
    _SP_VT_PORTAL_GEOM_TRIANGLE: [_SP_VT_INT],
    _SP_VT_PORTAL_GEOM_DATA: [_SP_VT_INT, _SP_VT_INT],
    _SP_VT_PATH_DISTANCE_DATA: [_SP_VT_FLOAT, _SP_VT_INT, _SP_VT_INT,
                                _SP_VT_INT],
    _SP_VT_LEVEL_GEOMETRY: [
        _SP_VT_STRING, _SP_VT_STRING,
        _SP_VT_SEGMENT_DATA | _SP_VT_ARRAY_FLAG,
        _SP_VT_PORTAL_DATA | _SP_VT_ARRAY_FLAG,
        _SP_VT_VECTOR3_ARRAY, _SP_VT_INT_ARRAY,
        _SP_VT_BSP_TREE_NODE | _SP_VT_ARRAY_FLAG,
        _SP_VT_AABB_TREE_NODE | _SP_VT_ARRAY_FLAG,
        _SP_VT_CHUNK_DATA | _SP_VT_ARRAY_FLAG,
        _SP_VT_CHUNK_PORTAL | _SP_VT_ARRAY_FLAG,
        _SP_VT_VECTOR3_ARRAY,
        _SP_VT_PORTAL_GEOM_TRIANGLE | _SP_VT_ARRAY_FLAG,
        _SP_VT_PORTAL_GEOM_DATA | _SP_VT_ARRAY_FLAG,
        _SP_VT_STRING, _SP_VT_INT_ARRAY,
        _SP_VT_PATH_DISTANCE_DATA | _SP_VT_ARRAY_FLAG,
        _SP_VT_STRING, _SP_VT_STRING],
    _SP_VT_VECTOR2: [_SP_VT_FLOAT, _SP_VT_FLOAT],
    _SP_VT_VECTOR3: [_SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT],
    _SP_VT_VECTOR3B: [_SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT],
    _SP_VT_VECTOR4: [_SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT],
    _SP_VT_COLOR: [_SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT],
    _SP_VT_QUATERNION: [_SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT],
    _SP_VT_MATRIX4X4: [_SP_VT_VECTOR4, _SP_VT_VECTOR4, _SP_VT_VECTOR4,
                       _SP_VT_VECTOR4],
    _SP_VT_BONEWEIGHT: [_SP_VT_INT, _SP_VT_INT, _SP_VT_INT, _SP_VT_INT,
                        _SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT, _SP_VT_FLOAT],
}
_SP_NAME_TO_OBJ_VT = {
    "SegmentLightInfo": _SP_VT_SEGMENT_LIGHT_INFO,
    "SegmentReflectionProbeInfo": _SP_VT_SEGMENT_REFLECTION_PROBE_INFO,
    "LevelData__PortalDoorConnection": _SP_VT_LEVEL_DATA__PORTAL_DOOR_CONNECTION,
    "LevelData__SpawnPoint": _SP_VT_LEVEL_DATA__SPAWN_POINT,
    "LevelGeometry": _SP_VT_LEVEL_GEOMETRY,
    "Mesh": _SP_VT_MESH,
    "PortalPolygonData": _SP_VT_PORTAL_POLYGON_DATA,
    "PortalData": _SP_VT_PORTAL_DATA,
    "SegmentData": _SP_VT_SEGMENT_DATA,
    "BSPTreeNode": _SP_VT_BSP_TREE_NODE,
    "AABB": _SP_VT_AABB,
    "AABBTreeNode": _SP_VT_AABB_TREE_NODE,
    "ChunkData": _SP_VT_CHUNK_DATA,
    "ChunkPortal": _SP_VT_CHUNK_PORTAL,
    "PortalGeomTriangle": _SP_VT_PORTAL_GEOM_TRIANGLE,
    "PortalGeomData": _SP_VT_PORTAL_GEOM_DATA,
    "PathDistanceData": _SP_VT_PATH_DISTANCE_DATA,
}
_SP_CMD_FIELD_TYPES = {
    1: [_SP_VT_STRING, _SP_VT_GUID],
    2: [_SP_VT_GUID, _SP_VT_GUID, _SP_VT_STRING],
    3: [_SP_VT_STRING, _SP_VT_GUID],
    4: [_SP_VT_GUID, _SP_VT_GUID],
    5: [_SP_VT_GUID, _SP_VT_GUID],
    6: [_SP_VT_GUID, _SP_VT_STRING],
    7: [_SP_VT_GUID, _SP_VT_STRING],
    8: [_SP_VT_GUID, _SP_VT_INT],
    9: [_SP_VT_GUID, _SP_VT_GUID, _SP_VT_STRING],
    10: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_BYTE, _SP_VT_BYTE, _SP_VT_UNKNOWN],
    11: [_SP_VT_GUID, _SP_VT_INT, _SP_VT_STRING],
    12: [_SP_VT_STRING, _SP_VT_GUID],
    13: [_SP_VT_GUID, _SP_VT_GUID, _SP_VT_GUID],
    14: [_SP_VT_BOOL, _SP_VT_STRING, _SP_VT_GUID, _SP_VT_GUID],
    15: [_SP_VT_GUID, _SP_VT_FROM_ASSET],
    16: [_SP_VT_STRING, _SP_VT_STRING, _SP_VT_GUID],
    17: [_SP_VT_STRING, _SP_VT_GUID, _SP_VT_GUID],
    18: [_SP_VT_GUID, _SP_VT_GUID, _SP_VT_COLOR, _SP_VT_BOOL, _SP_VT_GUID,
          _SP_VT_VECTOR2, _SP_VT_VECTOR2, _SP_VT_INT, _SP_VT_STRING_ARRAY,
          _SP_VT_STRING],
    19: [_SP_VT_GUID, _SP_VT_STRING],
    20: [_SP_VT_GUID, _SP_VT_STRING],
    21: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_COLOR],
    22: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_COLOR_ARRAY],
    23: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_FLOAT],
    24: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_FLOAT_ARRAY],
    25: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_INT],
    26: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_MATRIX4X4],
    27: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_MATRIX4X4_ARRAY],
    28: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_STRING],
    29: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_GUID],
    30: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_VECTOR2],
    31: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_VECTOR4],
    32: [_SP_VT_GUID, _SP_VT_STRING, _SP_VT_VECTOR4_ARRAY],
    33: [_SP_VT_GUID, _SP_VT_INT, _SP_VT_INT, _SP_VT_STRING, _SP_VT_BOOL,
          _SP_VT_STRING, _SP_VT_STRING, _SP_VT_COLOR32_ARRAY],
    0: [],
}
_SP_HEADER_MAGIC = 0x52657631


class _SPCursor(object):
    def __init__(self, data, version):
        self.data = data
        self.pos = 0
        self.version = version
        self.asset_types = {}

    def read_bytes(self, n):
        res = self.data[self.pos:self.pos + n]
        if len(res) != n:
            raise EOFError("Expected %d bytes at %d, got %d"
                           % (n, self.pos, len(res)))
        self.pos += n
        return res

    def read_byte(self):
        return struct.unpack("<B", self.read_bytes(1))[0]

    def read_int16(self):
        return struct.unpack("<h", self.read_bytes(2))[0]

    def read_int32(self):
        return struct.unpack("<i", self.read_bytes(4))[0]

    def read_uint32(self):
        return struct.unpack("<I", self.read_bytes(4))[0]

    def read_float(self):
        return struct.unpack("<f", self.read_bytes(4))[0]

    def read_string(self):
        n = self.read_int32()
        if n == -1:
            return None
        return self.read_bytes(n).decode("utf-8")

    def read_mesh(self):
        flags = 1 if self.version == 3 else self.read_int32()
        self.read_string()
        self.read_field(_SP_VT_VECTOR3_ARRAY)
        self.read_field(_SP_VT_VECTOR2_ARRAY)
        self.read_field(_SP_VT_VECTOR2_ARRAY)
        self.read_field(_SP_VT_VECTOR2_ARRAY)
        self.read_field(_SP_VT_VECTOR3_ARRAY)
        self.read_field(_SP_VT_VECTOR4_ARRAY)
        if flags & 1:
            self.read_field(_SP_VT_COLOR_ARRAY)
        if flags & 2:
            self.read_field(_SP_VT_COLOR32_ARRAY)
        if self.version >= 4:
            self.read_field(_SP_VT_BONEWEIGHT_ARRAY)
            self.read_field(_SP_VT_MATRIX4X4_ARRAY)
        self.read_field(_SP_VT_INT_ARRAY_ARRAY)
        return None

    def read_field(self, vt):
        if vt & _SP_VT_ARRAY_FLAG:
            n = self.read_int32()
            if n == -1:
                return None
            if vt == _SP_VT_COLOR32_ARRAY:
                return self.read_bytes(n * 4)
            elem_type = (_SP_VT_INT_ARRAY if vt == _SP_VT_INT_ARRAY_ARRAY
                         else (vt & ~_SP_VT_ARRAY_FLAG))
            return [self.read_field(elem_type) for _ in range(n)]
        if vt == _SP_VT_GUID:
            return self.read_bytes(16)
        elif vt == _SP_VT_INT:
            return self.read_int32()
        elif vt == _SP_VT_UINT:
            return self.read_uint32()
        elif vt == _SP_VT_FLOAT:
            return self.read_float()
        elif vt == _SP_VT_STRING:
            return self.read_string()
        elif vt == _SP_VT_BOOL:
            return self.read_byte() != 0
        elif vt == _SP_VT_BYTE:
            return self.read_byte()
        elif vt == _SP_VT_VECTOR3:
            return self.read_bytes(12)
        elif vt == _SP_VT_VECTOR4:
            return self.read_bytes(16)
        elif vt == _SP_VT_UNKNOWN:
            tp = self.read_byte()
            stp = tp & ~_SP_VT_ARRAY_FLAG
            atp = tp & _SP_VT_ARRAY_FLAG
            if stp == _SP_VT_ENUM:
                enum_name = self.read_string()
                enum_val = self.read_field(_SP_VT_INT | atp)
                return ("enum", enum_name, enum_val)
            if stp == _SP_VT_OBJECT:
                type_name = self.read_string().replace("+", "__")
                tp = _SP_NAME_TO_OBJ_VT[type_name] | atp
            return self.read_field(tp)
        elif vt == (_SP_VT_MESH | _SP_VT_OBJECT_FLAG):
            exists = self.read_byte()
            return None if exists == 0 else self.read_mesh()
        elif vt == (_SP_VT_MESH | _SP_VT_OBJECT_FLAG
                    | _SP_VT_EXISTING_OBJECT_FLAG):
            return self.read_mesh()
        else:
            if vt & _SP_VT_OBJECT_FLAG:
                if (vt & _SP_VT_EXISTING_OBJECT_FLAG) == 0:
                    exists = self.read_byte()
                    if exists == 0:
                        return None
                else:
                    vt &= ~_SP_VT_EXISTING_OBJECT_FLAG
            if vt not in _SP_OBJ_TYPES:
                raise ValueError("Unknown VT %d" % vt)
            return [self.read_field(ft) for ft in _SP_OBJ_TYPES[vt]]

    def read_command(self):
        cmd_id = self.read_int16()
        start_pos = self.pos
        if cmd_id not in _SP_CMD_FIELD_TYPES:
            raise ValueError("Unknown command ID %d at offset %d"
                             % (cmd_id, start_pos - 2))
        fld_types = _SP_CMD_FIELD_TYPES[cmd_id]
        args = []
        for i, ft in enumerate(fld_types):
            if ft == _SP_VT_FROM_ASSET:
                asset_guid = args[i - 1]
                tname = self.asset_types[asset_guid]
                if tname.startswith("UnityEngine."):
                    tname = tname[12:]
                ft = _SP_NAME_TO_OBJ_VT[tname] | _SP_VT_EXISTING_OBJECT_FLAG
            args.append(self.read_field(ft))
        if cmd_id == 2:  # ADD_ASSET_TO_ASSET_FILE
            self.asset_types[args[1]] = args[2]
        return (cmd_id, args)


def read_sp_cmd33(sp_path):
    """name -> (width, height, pixel bytes) for every Cmd 33 in the .sp."""
    with open(sp_path, "rb") as f:
        data = f.read()
    magic, version, level_type = struct.unpack("<iii", data[:12])
    if magic != _SP_HEADER_MAGIC:
        raise ValueError("Invalid header magic: %s" % hex(magic))
    cur = _SPCursor(data, version)
    cur.pos = 12
    out = {}
    while True:
        cmd_id, args = cur.read_command()
        if cmd_id == 33:
            out[args[6]] = (args[1], args[2], bytes(args[7]))
        if cmd_id == 0:
            break
    return out


def pixel_stats(rgba, width, height):
    """(mean F1 string, samples string) for a bottom-up RGBA byte
    array, mirroring the shipped SamplesString / FmtMean exactly:
    mean over all pixels; samples are center, TL, TR, BL, BR in
    IMAGE terms (array row 0 is the image bottom row)."""
    n = width * height
    sr = sum(rgba[i * 4] for i in range(n))
    sg = sum(rgba[i * 4 + 1] for i in range(n))
    sb = sum(rgba[i * 4 + 2] for i in range(n))
    sa = sum(rgba[i * 4 + 3] for i in range(n))
    mean = "(%.1f,%.1f,%.1f,%.1f)" % (sr / n, sg / n, sb / n, sa / n)

    def px(x, y):
        idx = (y * width + x) * 4
        return "(%d,%d,%d,%d)" % (rgba[idx], rgba[idx + 1],
                                  rgba[idx + 2], rgba[idx + 3])
    cx, cy = width // 2, height // 2
    samples = "|".join([px(cx, cy), px(0, height - 1), px(width - 1, height - 1),
                        px(0, 0), px(width - 1, 0)])
    return mean, samples


def mean_floats(rgba, width, height):
    n = width * height
    return (sum(rgba[i * 4] for i in range(n)) / n,
            sum(rgba[i * 4 + 1] for i in range(n)) / n,
            sum(rgba[i * 4 + 2] for i in range(n)) / n,
            sum(rgba[i * 4 + 3] for i in range(n)) / n)


def fmt_mean_1dp(r, g, b, a):
    return "(%.1f,%.1f,%.1f,%.1f)" % (r, g, b, a)


def parse_mean(s):
    """Parse a "(R,G,B,A)" mean string to floats; None if unparsable."""
    m = re.match(r"\(([\d.]+),([\d.]+),([\d.]+),([\d.]+)\)$", s.strip())
    if not m:
        return None
    return tuple(float(x) for x in m.groups())


# ---------------------------------------------------------------- §1 build
def section_build(repo):
    log("== §1 build (MSBuild Restore + Rebuild) ==")
    if not os.path.isfile(MSBUILD):
        return fail("MSBuild not found at " + MSBUILD)
    os.makedirs(STAGING_DIR, exist_ok=True)
    restore_log = os.path.join(STAGING_DIR, "build-restore.log")
    build_log = os.path.join(STAGING_DIR, "build.log")
    r = run([MSBUILD, CSPROJ, "/t:Restore", "/p:Configuration=Release",
             "/v:minimal"],
            cwd=os.path.join(repo, CSPROJ_DIR), timeout=900)
    with open(restore_log, "w", encoding="utf-8", errors="replace") as f:
        f.write(r.stdout)
    if r.returncode != 0:
        return fail("Restore failed (rc=%d); see %s" % (r.returncode,
                                                        restore_log))
    ok("Restore rc=0")
    r = run([MSBUILD, CSPROJ, "/t:Rebuild", "/p:Configuration=Release",
             "/v:minimal"],
            cwd=os.path.join(repo, CSPROJ_DIR), timeout=900)
    with open(build_log, "w", encoding="utf-8", errors="replace") as f:
        f.write(r.stdout)
    if r.returncode != 0:
        return fail("Rebuild failed (rc=%d); see %s" % (r.returncode,
                                                        build_log))
    if ": error" in r.stdout:
        return fail("Rebuild rc=0 but error lines in log; see " + build_log)
    dll = os.path.join(repo, DLL_REL)
    if not os.path.isfile(dll):
        return fail("built DLL missing: " + dll)
    warns = sorted(set(re.findall(r"warning (CS\d+)", r.stdout)))
    bad = [w for w in warns if w not in ALLOWED_WARNINGS]
    if bad:
        return fail("unexpected build warnings: %s (allowed: %s); see %s"
                    % (bad, sorted(ALLOWED_WARNINGS), build_log))
    ok("Rebuild rc=0, no errors, warnings only %s"
       % (warns or "none",))
    log("  built DLL: %s  MD5 %s  SHA-256 %s  (%d bytes)"
        % (dll, md5(dll), sha256(dll), os.path.getsize(dll)))
    return True


# ------------------------------------------------------- §2 source markers
def section_source(cs_path, repo):
    log("== §2 source markers (parsed from the shipped .cs) ==")
    if not os.path.isfile(cs_path):
        return fail("ScreenProbe.cs not found: " + cs_path)
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    need = [
        "[SCREEN PROBE]",  # the existing probe lines must survive
        "[PIXEL PROBE]",
        "PixelVerdict", "AnalyzePixels", "SamplesString", "Md5Hex",
        "FormatPixelLine", "FormatPixelMatLine", "FormatResampleLine",
        "ReadTexturePixels", "SerializePixels", "PixelProbeScan",
        "ResamplePixels", "ArmPixelResampler", "PixelProbeResampler",
        "GetPixels32", "RenderTexture.GetTemporary",
        "Graphics.Blit", "ReadPixels", "ReleaseTemporary",
        "PIXEL-OK", "PURPLE-TINT", "PIXEL-UNKNOWN",
        "RESAMPLE t=30s", "PixelProbeScan()",
        "MD5CryptoServiceProvider",
        "FindObjectsOfTypeAll<MeshRenderer>",
        "sharedMaterials",
        "DecisiveReading", "FormatScreenLine", "FormatMatLine",
        "IsScreenMaterial", "ExpectedTexture",
        "NOT-FOUND", "LEVEL-LOAD screen objects found",
        "ScreenProbePatch.OnLevelLoaded()",
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("pixel-probe methods, read paths, verdicts, formatters, "
       "resampler and the existing [SCREEN PROBE] markers present")
    # The verdict heuristic: the shipped rule (red AND blue both
    # elevated over green). The prompt's literal formula (meanB >
    # meanR + 20) must NOT appear in code -- it fails matcen and
    # magenta (see the header comment). Strip //-comments first
    # (the header documents the rejected formula in words).
    code_lines = []
    for ln in src.splitlines():
        if "//" in ln:
            ln = ln.split("//", 1)[0]
        code_lines.append(ln)
    code = "\n".join(code_lines)
    if "meanB > meanR + 20" in code or "meanB>meanR+20" in code:
        return fail("the rejected literal verdict formula "
                    "(meanB > meanR + 20) is in the code -- it fails "
                    "matcen and magenta; see the header comment")
    if "meanB > meanG + 30" not in code or "meanR > meanG + 20" not in code:
        return fail("shipped verdict rule (meanB > meanG + 30 AND "
                    "meanR > meanG + 20) not found in code")
    ok("shipped verdict rule present; the rejected literal formula "
       "is not in the code")
    # Unity 2017.4 has NO Texture.isReadable property (added in a
    # later Unity) -- the direct path is attempted and a throw
    # falls through to the blit path. The property name must not
    # appear in code at all (it does not compile against the
    # 2017.4 UnityEngine assemblies).
    if ".isReadable" in code:
        return fail("Texture.isReadable is used in code -- it does "
                    "not exist in Unity 2017.4 and does not compile")
    ok("no isReadable use (Unity 2017.4 has no such property; "
       "readability is determined by attempting GetPixels32)")
    # Byte-order contract: the canonical MD5 is over the
    # GetPixels32 order (bottom-up), the same order the .sp blob
    # is stored in. The source must document it, and must NOT flip
    # the bytes anywhere (no vertical flip / reverse in the pixel
    # path).
    if "bottom row first" not in src or "blob == PNG-flippedud" not in src:
        return fail("byte-order contract comment missing in source")
    if "FlipRows" in src or "Array.Reverse" in src:
        return fail("a byte flip exists in the pixel path -- the "
                    "MD5 would no longer match the .sp blob")
    ok("byte-order contract documented; no flip in the pixel path")
    # READ-ONLY, scoped: the probe must not mutate anything. Strip
    # //-comments, strip the read-only sharedMaterial(s) accesses,
    # then no `.material` (instantiating) access may remain, and no
    # mutation call or mainTexture assignment may appear at all.
    # ALLOWED (and counted exactly): one `new GameObject` -- the
    # PixelProbeResampler timer host, mirroring
    # TextureMotionManager's manager object; two Destroy calls --
    # GameObject.Destroy(s_resamplerHost) (host teardown) and
    # Object.Destroy(scratch) (the blit path's own scratch
    # Texture2D). Anything else that creates or destroys is a fail.
    scrubbed = code.replace("sharedMaterials", "").replace("sharedMaterial", "")
    if re.search(r"\.material\b", scrubbed, re.I):
        return fail("probe reads a non-shared .material -- that "
                    "instantiates a copy (see the Nov 21 fix comment)")
    for s in ["SetTexture", "SetColor", "EnableKeyword", "new Material",
              "mainTexture ="]:
        if s in code:
            return fail("probe is not read-only: found %r in source" % s)
    new_go = re.findall(r"new GameObject\(([^)]*)\)", code)
    if len(new_go) != 1 or "PixelProbeResampler" not in new_go[0]:
        return fail("expected exactly one new GameObject (the "
                    "PixelProbeResampler host), found: %r" % (new_go,))
    destroys = re.findall(r"(?:GameObject|Object|UnityEngine\.Object)"
                          r"\.Destroy\(([^)]*)\)", code)
    if sorted(destroys) != sorted(["s_resamplerHost", "scratch"]):
        return fail("expected exactly two Destroy calls "
                    "(s_resamplerHost + scratch), found: %r" % (destroys,))
    if "GameObject.Destroy(s_manager)" in code:
        return fail("probe destroys TextureMotionManager's manager "
                    "(wrong variable -- s_resamplerHost only)")
    ok("probe is read-only: sharedMaterials only; one resampler "
       "host GameObject; Destroy only for that host + the blit "
       "scratch texture; no Set*/new Material/mainTexture assignment")
    # HOOK: the attribute line must be exactly the flight-proven
    # SkyProbe shape, and the postfix must call OnLevelLoaded.
    if HOOK_ATTR not in src:
        return fail("hook attribute missing: %r" % HOOK_ATTR)
    sky_path = os.path.join(repo, "GameMod", "SkyProbe.cs")
    with open(sky_path, encoding="utf-8-sig") as f:
        sky = f.read()
    if HOOK_ATTR not in sky:
        return fail("SkyProbe.cs no longer carries the hook attribute "
                    "-- the flight-proven reference is gone")
    ok("hook attribute identical to SkyProbe's flight-proven line: %s"
       % HOOK_ATTR)
    if "static void Postfix()" not in src:
        return fail("StartLevelPatch Postfix missing in ScreenProbe.cs")
    ok("StartLevelPatch Postfix present, calls "
       "ScreenProbePatch.OnLevelLoaded()")
    # The 30 s timer: the resampler fires once at >= 30 s.
    if ">= 30f" not in src or "kResampleDelaySec = 30f" not in src:
        return fail("30 s resample delay not found in source")
    ok("30 s resample delay present (kResampleDelaySec = 30f, "
       "fires at Time.time - start >= 30f, once)")
    # The .csproj must compile the file (explicit <Compile Include>
    # list -- a file on disk alone is not built).
    csproj_path = os.path.join(repo, "GameMod", "GameMod.csproj")
    with open(csproj_path, encoding="utf-8-sig") as f:
        csproj = f.read()
    if '<Compile Include="ScreenProbe.cs" />' not in csproj:
        return fail("ScreenProbe.cs not in GameMod.csproj <Compile> list")
    ok("ScreenProbe.cs in GameMod.csproj <Compile> list")
    # PRESERVATION: the cycling fix (cba1120) and the GlobalFog fix
    # must still be present in their files (the staged DLL must be
    # pixel probe PLUS probe PLUS cycling fix -- one DLL).
    tm_path = os.path.join(repo, "GameMod", "TextureMotionManager.cs")
    with open(tm_path, encoding="utf-8-sig") as f:
        tm = f.read()
    for s in ["read += n;", "BEGIN RUNTIME-READ LOOP", "frame cycling",
              "AttachFrames", "LoadFrameTexture"]:
        if s not in tm:
            return fail("cycling fix missing in TextureMotionManager.cs: "
                        "%r" % s)
    ok("cycling fix (cba1120) strings present in TextureMotionManager.cs")
    skyfar_path = os.path.join(repo, "GameMod", "SkyFarClip.cs")
    with open(skyfar_path, encoding="utf-8-sig") as f:
        skyfar = f.read()
    for s in ["s_globalFogHandled = false;", "DisableGlobalFogIfSky",
              "s_globalFogHandled = true"]:
        if s not in skyfar:
            return fail("GlobalFog fix missing in SkyFarClip.cs: %r" % s)
    ok("GlobalFog reload fix strings present in SkyFarClip.cs")
    return True


# ---------------------------------------------------------- §3 DLL strings
def section_dll(repo):
    log("== §3 built-DLL strings ==")
    dll = os.path.join(repo, DLL_REL)
    if not os.path.isfile(dll):
        return fail("built DLL missing: " + dll)
    data = open(dll, "rb").read()
    # NOTE: do NOT decode the whole file as utf-16le and substring-search
    # it -- a user string starting at an ODD byte offset decodes
    # misaligned and is missed even though its bytes are present.
    # Search for the utf-16le byte sequence directly instead.
    ascii_s = data.decode("ascii", errors="ignore")

    def has_u16(s):
        return s.encode("utf-16le") in data

    def has_ascii(s):
        return s in ascii_s

    need_u16 = ["[SCREEN PROBE]", "[PIXEL PROBE]", "dataplogo", "datalogon",
                "lwpiltop", "matcen_wall_01a", "cc_wall_04a",
                "cc_floor_01b", "alien_walls_02c", "alien_walls_02a",
                "NOT-FOUND", "LEVEL-LOAD screen objects found",
                "PIXEL-OK", "PURPLE-TINT", "PIXEL-UNKNOWN",
                "frame cycling", "sharedMaterials-only",
                "frame resource short read", "StartLevel",
                "RESAMPLE t=30s"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("pixel-probe + screen-probe prefixes, verdicts, textures/"
       "materials, cycling-fix strings present (utf-16le)")
    need_ascii = ["ScreenProbePatch", "StartLevelPatch", "OnLevelLoaded",
                  "IsScreenMaterial", "ExpectedTexture", "DecisiveReading",
                  "FormatScreenLine", "FormatMatLine",
                  "PixelProbeResampler", "ResamplePixels", "PixelProbeScan",
                  "AnalyzePixels", "PixelVerdict", "ReadTexturePixels",
                  "FormatPixelLine", "FormatPixelMatLine",
                  "FormatResampleLine", "SamplesString", "Md5Hex",
                  "TextureMotionManager", "AttachFrames",
                  "LoadFrameTexture", "SkyFarClip", "DisableGlobalFogIfSky",
                  "s_globalFogHandled", "GameplayManager"]
    for s in need_ascii:
        if not has_ascii(s):
            return fail("built DLL missing ascii string: %r" % s)
    ok("pixel-probe / probe / hook / cycling / GlobalFog method/"
       "class names present: %s" % need_ascii)
    if has_ascii("SwatterFire") or has_u16("[SwatterFire]"):
        return fail("built DLL still contains SwatterFire")
    ok("SwatterFire still absent")
    return True


# ------------------------------------------------------------- §4 git scope
def section_git(repo):
    log("== §4 git scope vs baseline %s (resource-read fix %s, "
        "GlobalFog fix %s) ==" % (BASELINE, RESOURCE_READ_FIX, GLOBALFOG_FIX))
    r = run(["git", "rev-parse", "--abbrev-ref", "HEAD"], cwd=repo)
    if r.stdout.strip() != BRANCH:
        return fail("branch is %r, expected %r"
                    % (r.stdout.strip(), BRANCH))
    ok("branch %s" % BRANCH)
    for base in (BASELINE, RESOURCE_READ_FIX, GLOBALFOG_FIX):
        r = run(["git", "merge-base", "--is-ancestor", base, "HEAD"],
                cwd=repo)
        if r.returncode != 0:
            return fail("baseline %s is NOT an ancestor of HEAD "
                        "(history was rewritten?)" % base)
    ok("baselines %s, %s and %s are ancestors of HEAD"
       % (BASELINE, RESOURCE_READ_FIX, GLOBALFOG_FIX))
    r1 = run(["git", "diff", "--name-only", BASELINE, "HEAD"], cwd=repo)
    r2 = run(["git", "status", "--porcelain", "-uall"], cwd=repo)
    names = set(r1.stdout.split())
    for line in r2.stdout.splitlines():
        # status lines are "XY <path>" (or "XY <old> -> <new>")
        parts = line[3:].split(" -> ")
        names.add(parts[-1].strip().strip('"'))
    names.discard("")
    if not REQUIRED_DIFF <= names:
        return fail("required files missing from diff: %s (have %s)"
                    % (sorted(REQUIRED_DIFF - names), sorted(names)))
    extra = names - ALLOWED_DIFF
    if extra:
        return fail("diff touches files outside the allowed set: %s"
                    % sorted(extra))
    ok("diff vs %s touches only: %s" % (BASELINE, sorted(names)))
    return True


# ----------------------------------------------- §5 staged == built + live
def section_staged(repo):
    log("== §5 staged DLL == built DLL; live untouched ==")
    built = os.path.join(repo, DLL_REL)
    if not os.path.isfile(built):
        return fail("built DLL missing: " + built)
    if not os.path.isfile(STAGED_DLL):
        return fail("staged DLL missing: %s (stage it first: copy the "
                    "built DLL there)" % STAGED_DLL)
    bm, sm = md5(built), md5(STAGED_DLL)
    if bm != sm:
        return fail("staged MD5 %s != built MD5 %s" % (sm, bm))
    ok("staged MD5 == built MD5: %s" % bm)
    log("  staged SHA-256: %s" % sha256(STAGED_DLL))
    for old in OLD_STAGED_MD5_PREFIXES:
        if sm.startswith(old):
            return fail("staged DLL is an OLD staged DLL (%s)" % old)
    ok("staged DLL is not an older staged DLL %s"
       % (OLD_STAGED_MD5_PREFIXES,))
    found = []
    for cand in LIVE_DLL_CANDIDATES:
        if os.path.isfile(cand):
            found.append((cand, md5(cand)))
    if not found:
        return fail("no live DLL found at any candidate path %s -- "
                    "verify the live DLL by hand before staging"
                    % LIVE_DLL_CANDIDATES)
    for path, h in found:
        if h != LIVE_DLL_MD5:
            return fail("live DLL at %s has MD5 %s, expected %s "
                        "-- it may have been deployed over!"
                        % (path, h, LIVE_DLL_MD5))
    ok("live DLL untouched (MD5 %s) at: %s"
       % (LIVE_DLL_MD5, [p for p, _ in found]))
    found_sp = []
    for cand in LIVE_L1_SP_CANDIDATES:
        if os.path.isfile(cand):
            found_sp.append((cand, md5(cand)))
    if not found_sp:
        return fail("no live L1.sp found at %s -- verify by hand"
                    % LIVE_L1_SP_CANDIDATES)
    for path, h in found_sp:
        if h != LIVE_L1_SP_MD5:
            return fail("live L1.sp at %s has MD5 %s, expected %s -- "
                        "it changed outside the video-problems deploy!"
                        % (path, h, LIVE_L1_SP_MD5))
    ok("live L1.sp untouched (MD5 %s) at: %s"
       % (LIVE_L1_SP_MD5, [p for p, _ in found_sp]))
    return True


# --------------------------------- §6 harness (pixel logic on the real DLL)
def format_expected_pixel_line(obj, mat, tex, size, readable, path,
                               mean, md5, samples, verdict):
    """The [PIXEL PROBE] PIXELS line FormatPixelLine must assemble."""
    return ("[PIXEL PROBE] PIXELS obj=" + obj
            + " mat=" + mat
            + " tex=" + tex
            + " size=" + size
            + " readable=" + readable
            + " path=" + path
            + " mean=" + mean
            + " md5=" + md5
            + " samples=" + samples
            + " verdict=" + verdict)


def format_expected_pixel_mat_line(mat, tex, objects, agree, md5):
    return ("[PIXEL PROBE] MAT mat=" + mat
            + " tex=" + tex
            + " objects=" + str(objects)
            + " agree=" + agree
            + " md5=" + md5)


def format_expected_resample_line(mat, tex, size, readable, path,
                                  mean, md5, samples, verdict, changed):
    return ("[PIXEL PROBE] RESAMPLE t=30s mat=" + mat
            + " tex=" + tex
            + " size=" + size
            + " readable=" + readable
            + " path=" + path
            + " mean=" + mean
            + " md5=" + md5
            + " samples=" + samples
            + " verdict=" + verdict
            + " changed=" + changed)


def shipped_verdict(mean_r, mean_g, mean_b):
    """The shipped PIXEL-OK / PURPLE-TINT rule, mirrored in Python
    for the expected values (the harness proves the shipped C#
    implements it)."""
    if mean_b > mean_g + 30.0 and mean_r > mean_g + 20.0:
        return "PURPLE-TINT"
    return "PIXEL-OK"


def build_pixel_cases(sp_textures):
    """Cases for the harness. Returns (cases, expectations) where
    expectations carries, in order, the expected PIXELS results
    (one per P case), the expected VERDICT2 map, the expected
    SAMPLES string, the expected MD5 map, the expected LINE2 /
    MATLINE / RESAMPLELINE strings, and the NULLREAD expectation.
    sp_textures: name -> (width, height, bytes) from the live .sp.
    """
    cases = []
    px_expect = []  # one per P case, in order
    for name in ("dataplogo", "datascroll", "datalogon", "datapani"):
        w, h, blob = sp_textures[name]
        mean_s, samples = pixel_stats(blob, w, h)
        mr, mg, mb, _ma = mean_floats(blob, w, h)
        cases.append(("P", base64.b64encode(blob).decode("ascii"),
                      str(w), str(h), "True", "direct"))
        px_expect.append({"md5": hashlib.md5(blob).hexdigest(),
                          "mean": (mr, mg, mb),
                          "samples": samples, "verdict": "PIXEL-OK",
                          "ok": "True", "readable": "True",
                          "path": "direct", "w": w, "h": h})
    # The dataplogo bytes again (identical pair -> identical MD5)
    # and once via the blit label (path must not change the math).
    w, h, blob = sp_textures["dataplogo"]
    mean_s, samples = pixel_stats(blob, w, h)
    mr, mg, mb, _ma = mean_floats(blob, w, h)
    cases.append(("P", base64.b64encode(blob).decode("ascii"),
                  str(w), str(h), "True", "direct"))
    px_expect.append({"md5": hashlib.md5(blob).hexdigest(),
                      "mean": (mr, mg, mb), "samples": samples,
                      "verdict": "PIXEL-OK", "ok": "True",
                      "readable": "True", "path": "direct", "w": w, "h": h})
    cases.append(("P", base64.b64encode(blob).decode("ascii"),
                  str(w), str(h), "False", "blit"))
    px_expect.append({"md5": hashlib.md5(blob).hexdigest(),
                      "mean": (mr, mg, mb), "samples": samples,
                      "verdict": "PIXEL-OK", "ok": "True",
                      "readable": "False", "path": "blit", "w": w, "h": h})

    def solid(r, g, b, a=255, w=128, h=128):
        return bytes([r, g, b, a]) * (w * h)

    for (r, g, b, verdict) in (
            (129, 76, 146, "PURPLE-TINT"),   # matcen-like
            (255, 0, 255, "PURPLE-TINT"),    # pure magenta
            (255, 255, 255, "PIXEL-OK"),     # white
            (0, 0, 255, "PIXEL-OK"),         # pure blue is not purple
            (255, 150, 200, "PURPLE-TINT"),  # pink is purple-family
            (100, 90, 130, "PIXEL-OK")):     # B>G but R not > G+20
        blob = solid(r, g, b)
        cases.append(("P", base64.b64encode(blob).decode("ascii"),
                      "128", "128", "True", "direct"))
        px_expect.append({"md5": hashlib.md5(blob).hexdigest(),
                          "mean": (float(r), float(g), float(b)),
                          "samples": "(%d,%d,%d,255)|(%d,%d,%d,255)|"
                                     "(%d,%d,%d,255)|(%d,%d,%d,255)|"
                                     "(%d,%d,%d,255)"
                                     % (r, g, b, r, g, b, r, g, b,
                                        r, g, b, r, g, b),
                          "verdict": verdict, "ok": "True",
                          "readable": "True", "path": "direct",
                          "w": 128, "h": 128})
    # Empty / null pixels -> PIXEL-UNKNOWN, never throws.
    cases.append(("P", base64.b64encode(b"").decode("ascii"),
                  "0", "0", "True", "direct"))
    px_expect.append({"md5": "none", "mean": None, "samples": "none",
                      "verdict": "PIXEL-UNKNOWN", "ok": "False",
                      "readable": "True", "path": "direct", "w": 0, "h": 0})
    # V2: the shipped verdict rule over the 7 real .sp means (the
    # 6 healthy screens must clear; matcen -- itself purple -- must
    # report PURPLE-TINT) + the required purple cases + edge cases.
    # Keyed by the exact strings in the case line.
    verdict_expect = {}
    for name in sorted(SCREEN_TEXTURES):
        w, h, blob = sp_textures[name]
        mr, mg, mb, _ma = mean_floats(blob, w, h)
        key = (repr(mr), repr(mg), repr(mb))
        exp = shipped_verdict(mr, mg, mb)
        verdict_expect[key] = exp
        cases.append(("V2", repr(mr), repr(mg), repr(mb), exp))
    extra_v2 = [
        ((255.0, 0.0, 255.0), "PURPLE-TINT"),   # pure magenta
        ((128.6, 76.4, 146.0), "PURPLE-TINT"),  # matcen mean
        ((0.0, 0.0, 0.0), "PIXEL-OK"),
        ((200.0, 200.0, 200.0), "PIXEL-OK"),
        ((0.0, 0.0, 255.0), "PIXEL-OK"),       # pure blue
        ((255.0, 150.0, 200.0), "PURPLE-TINT"),
        ((100.0, 90.0, 130.0), "PIXEL-OK"),
    ]
    for (mr, mg, mb), exp in extra_v2:
        key = (repr(mr), repr(mg), repr(mb))
        verdict_expect[key] = exp
        cases.append(("V2", repr(mr), repr(mg), repr(mb), exp))
    # S: a 2x2 pattern with distinct pixels, bottom-up array order
    # [BL, BR, TL, TR]. Center (1,1) is the TR pixel.
    s_bytes = bytes([10, 20, 30, 40,     # BL (array row 0, col 0)
                     50, 60, 70, 80,     # BR (array row 0, col 1)
                     90, 100, 110, 120,  # TL (array row 1, col 0)
                     130, 140, 150, 160])  # TR (array row 1, col 1)
    cases.append(("S", base64.b64encode(s_bytes).decode("ascii"), "2", "2"))
    samples_expect = ("(130,140,150,160)|(90,100,110,120)|"
                      "(130,140,150,160)|(10,20,30,40)|(50,60,70,80)")
    # H: Md5Hex over known bytes.
    cases.append(("H", base64.b64encode(b"abc").decode("ascii")))
    md5_expect = {"abc": "900150983cd24fb0d6963f7d28e17f72"}
    cases.append(("H", base64.b64encode(b"").decode("ascii")))
    md5_expect[""] = "none"
    # F2 / M2 / R: byte-exact formatter lines. The samples field
    # uses ';' as the pixel separator in the case file (the harness
    # converts it to '|' -- '|' cannot appear in a case line).
    w, h, blob = sp_textures["dataplogo"]
    mean_s, samples = pixel_stats(blob, w, h)
    blob_md5 = hashlib.md5(blob).hexdigest()
    samples_case = samples.replace("|", ";")
    f2_ok = ("sm_0057_013", "matcen_wall_01a", "dataplogo", "128x128",
             "True", "direct", mean_s, blob_md5, samples, "PIXEL-OK")
    f2_unknown = ("sm_0057_013", "matcen_wall_01a", "dataplogo", "128x128",
                  "False", "none", "(0.0,0.0,0.0,0.0)", "none", "none",
                  "PIXEL-UNKNOWN")
    for f in (f2_ok, f2_unknown):
        cases.append(("F2", f[0], f[1], f[2], f[3], f[4], f[5], f[6],
                      f[7], f[8].replace("|", ";"), f[9]))
    line2_expect = [format_expected_pixel_line(*f2_ok),
                    format_expected_pixel_line(*f2_unknown)]
    m2_agree = ("matcen_wall_01a", "dataplogo", "11", "True", blob_md5)
    m2_mixed = ("matcen_wall_01a", "dataplogo", "11", "False", "mixed")
    for m in (m2_agree, m2_mixed):
        cases.append(("M2",) + m)
    matline_expect = [format_expected_pixel_mat_line(*m2_agree),
                      format_expected_pixel_mat_line(*m2_mixed)]
    r_changed = ("matcen_wall_01a", "dataplogo", "128x128", "True", "direct",
                 mean_s, blob_md5, samples, "PIXEL-OK", "True")
    r_same = ("matcen_wall_01a", "dataplogo", "128x128", "True", "direct",
              mean_s, blob_md5, samples, "PIXEL-OK", "False")
    for r in (r_changed, r_same):
        cases.append(("R", r[0], r[1], r[2], r[3], r[4], r[5], r[6],
                      r[7].replace("|", ";"), r[8], r[9]))
    resample_expect = [format_expected_resample_line(*r_changed),
                       format_expected_resample_line(*r_same)]
    return (cases, px_expect, verdict_expect, samples_expect,
            md5_expect, line2_expect, matline_expect, resample_expect)


def run_pixel_harness(csc, dll_path, cases_path):
    r = run([csc, "/nologo", "/out:" + HARNESS_EXE,
             os.path.join(os.path.dirname(os.path.abspath(__file__)),
                          HARNESS_SRC)],
            cwd=STAGING_DIR, timeout=300)
    if r.returncode != 0 or not os.path.isfile(HARNESS_EXE):
        return None, "harness compile failed (rc=%d): %s" % (
            r.returncode, r.stdout[-2000:])
    r = run([HARNESS_EXE, dll_path, cases_path], timeout=600)
    return r, None


def parse_pixel_harness_output(text):
    out = {"hook": {}, "resampler": {}, "readtex": None, "verdict": {}, "pixels": [],
           "samples": [], "md5": {}, "lines": [], "matlines": [],
           "resamplelines": [], "nullread": None, "attr": None,
           "raw": text}
    px_re = re.compile(r"^PIXELS ok=(\w+) readable=(\w+) path=(\S+) "
                       r"w=(\d+) h=(\d+) md5=(\S+) mean=(\S+) "
                       r"samples=(\S+) verdict=(\S+)$")
    for line in text.splitlines():
        if line.startswith("HOOK patchType="):
            m = re.match(r"HOOK patchType=(\w+) postfix=(\w+)$",
                         line.strip())
            if m:
                out["hook"] = {"patchType": m.group(1),
                               "postfix": m.group(2)}
        elif line.startswith("HOOK attrData="):
            out["attr"] = line[len("HOOK attrData="):]
        elif line.startswith("RESAMPLER "):
            m = re.match(r"RESAMPLER type=(\w+) update=(\w+)$",
                         line.strip())
            if m:
                out["resampler"] = {"type": m.group(1),
                                    "update": m.group(2)}
        elif line.startswith("READTEX "):
            m = re.match(r"READTEX method=(\w+)$", line.strip())
            if m:
                out["readtex"] = m.group(1)
        elif line.startswith("VERDICT2 "):
            m = re.match(r"VERDICT2 (.*)\|(.*)\|(.*) => (.*)$", line)
            if m:
                out["verdict"][(m.group(1), m.group(2), m.group(3))] = \
                    m.group(4)
        elif line.startswith("PIXELS "):
            m = px_re.match(line.strip())
            if m:
                out["pixels"].append({
                    "ok": m.group(1), "readable": m.group(2),
                    "path": m.group(3), "w": int(m.group(4)),
                    "h": int(m.group(5)), "md5": m.group(6),
                    "mean": m.group(7), "samples": m.group(8),
                    "verdict": m.group(9)})
        elif line.startswith("SAMPLES "):
            out["samples"].append(line[len("SAMPLES "):])
        elif line.startswith("MD5 "):
            out["md5"][line[len("MD5 "):]] = True
        elif line.startswith("LINE2 "):
            out["lines"].append(line[6:])
        elif line.startswith("MATLINE "):
            out["matlines"].append(line[8:])
        elif line.startswith("RESAMPLELINE "):
            out["resamplelines"].append(line[13:])
        elif line.startswith("NULLREAD "):
            m = re.match(r"NULLREAD verdict=(\S+) ok=(\w+) "
                         r"readable=(\w+) path=(\S+)$", line.strip())
            if m:
                out["nullread"] = {"verdict": m.group(1),
                                   "ok": m.group(2),
                                   "readable": m.group(3),
                                   "path": m.group(4)}
    return out


def section_harness(cs_path, repo):
    log("== §6 runtime harness (shipped pixel logic, real DLL) ==")
    csc = None
    for cand in CSC_CANDIDATES:
        if os.path.isfile(cand):
            csc = cand
            break
    if csc is None:
        return fail("no csc.exe found at any of %s" % CSC_CANDIDATES), None, None
    ok("csc found: %s" % csc)
    harness_src = os.path.join(repo, "tools", HARNESS_SRC)
    if not os.path.isfile(harness_src):
        return fail("harness source missing: " + harness_src), None, None
    # The harness reads the HarmonyPatch attribute data off the patch
    # type, which requires resolving 0Harmony.dll (the attribute's
    # type) and Assembly-CSharp.dll (the GameplayManager type
    # argument), plus UnityEngine.CoreModule.dll (the Texture2D
    # parameter type of ReadTexturePixels, resolved when the method
    # is looked up). The build output dir has them; the staging dir
    # has none -- copy every referenced *.dll EXCEPT GameMod.dll
    # itself next to harness.exe. (GameMod.dll is deliberately
    # never copied here -- §5's staged==built check must stay
    # independent.)
    build_out = os.path.join(repo, "GameMod", "bin", "Release")
    copied = []
    for name in sorted(os.listdir(build_out)):
        if not name.lower().endswith(".dll"):
            continue
        if name.lower() == "gamemod.dll":
            continue
        shutil.copyfile(os.path.join(build_out, name),
                        os.path.join(STAGING_DIR, name))
        copied.append(name)
    if "0Harmony.dll" not in copied or "Assembly-CSharp.dll" not in copied:
        return fail("referenced DLLs missing from the build output "
                    "(copied %s)" % (copied,)), None, None
    ok("referenced DLLs copied next to harness.exe (%d files, incl. "
       "0Harmony.dll + Assembly-CSharp.dll) so both runs resolve "
       "the HarmonyPatch attribute and the Texture2D parameter type"
       % len(copied))
    # The live .sp, read on DarkCort: the expected MD5s/means are
    # computed from it HERE, at verify time -- never hardcoded.
    sp_path = None
    for cand in LIVE_L1_SP_CANDIDATES:
        if os.path.isfile(cand):
            if md5(cand) == LIVE_L1_SP_MD5:
                sp_path = cand
                break
            return fail("live L1.sp at %s has MD5 %s, expected %s"
                        % (cand, md5(cand), LIVE_L1_SP_MD5)), None, None
    if sp_path is None:
        return fail("no live L1.sp found at %s -- verify by hand"
                    % LIVE_L1_SP_CANDIDATES), None, None
    ok("live L1.sp MD5 %s at %s" % (LIVE_L1_SP_MD5, sp_path))
    try:
        sp_textures = read_sp_cmd33(sp_path)
    except Exception as ex:
        return fail("inline .sp Cmd 33 reader failed on %s: %s"
                    % (sp_path, ex)), None, None
    if len(sp_textures) != 59 or len(set(sp_textures)) != 59:
        return fail("Cmd 33 census wrong: %d textures / %d distinct "
                    "names (expected 59 / 59) -- the inline .sp "
                    "reader is broken" % (len(sp_textures),
                                          len(set(sp_textures)))), None, None
    ok("inline .sp reader: 59 Cmd 33 textures / 59 distinct names")
    missing = SCREEN_TEXTURES - set(sp_textures)
    if missing:
        return fail("screen textures missing from the live .sp: %s"
                    % sorted(missing)), None, None
    ok("all 7 screen textures present in the live .sp")
    for name in ("dataplogo", "datascroll", "datalogon", "datapani"):
        w, h, blob = sp_textures[name]
        mean_s, _samples = pixel_stats(blob, w, h)
        log("  .sp %-12s %dx%d MD5 %s mean %s"
            % (name, w, h, hashlib.md5(blob).hexdigest(), mean_s))
    (cases, px_expect, verdict_expect, samples_expect, md5_expect,
     line2_expect, matline_expect, resample_expect) = \
        build_pixel_cases(sp_textures)
    with open(CASES_FILE, "w", encoding="utf-8") as f:
        for c in cases:
            f.write("|".join(c) + "\n")
    log("  cases file: %d cases (%d P, %d V2, %d S, %d H, %d F2, "
        "%d M2, %d R)"
        % (len(cases),
           sum(1 for c in cases if c[0] == "P"),
           sum(1 for c in cases if c[0] == "V2"),
           sum(1 for c in cases if c[0] == "S"),
           sum(1 for c in cases if c[0] == "H"),
           sum(1 for c in cases if c[0] == "F2"),
           sum(1 for c in cases if c[0] == "M2"),
           sum(1 for c in cases if c[0] == "R")))

    dll = os.path.join(repo, DLL_REL)
    r, err = run_pixel_harness(csc, dll, CASES_FILE)
    if err is not None:
        return fail(err), None, None
    if r.returncode != 0:
        return fail("harness (built DLL) rc=%d: %s" % (r.returncode,
                                                       r.stdout[-2000:])), None, None
    if "CASE FAILED" in r.stdout or "CASE SKIPPED" in r.stdout:
        return fail("harness reported a failed/skipped case: %s"
                    % r.stdout[-2000:]), None, None
    built = parse_pixel_harness_output(r.stdout)
    if built["hook"] != {"patchType": "found", "postfix": "found"}:
        return fail("harness HOOK lines wrong on built DLL: %r"
                    % (built["hook"],)), None, None
    ok("HOOK: nested StartLevelPatch type + Postfix method exist in "
       "the built DLL")
    if built["attr"] is not None:
        log("  HOOK attrData: %s" % built["attr"])
    if built["resampler"] != {"type": "found", "update": "found"}:
        return fail("RESAMPLER lines wrong on built DLL: %r"
                    % (built["resampler"],)), None, None
    ok("RESAMPLER: PixelProbeResampler type + Update method exist "
       "in the built DLL")
    if built["readtex"] != "found":
        return fail("READTEX line wrong on built DLL: %r"
                    % (built["readtex"],)), None, None
    ok("READTEX: ReadTexturePixels method present in the built DLL "
       "(presence only -- it cannot be invoked outside the engine: "
       "its body calls Unity ECalls and the runtime refuses to JIT "
       "it, see the harness comment)")
    # V2: the verdict rule over the 7 real .sp means + the required
    # purple cases + edge cases.
    for key, exp in verdict_expect.items():
        got = built["verdict"].get(key)
        if got != exp:
            return fail("VERDICT2 %s: harness says %r, expected %s"
                        % (key, got, exp)), None, None
    ok("verdict rule correct on the real DLL: the 6 healthy .sp "
       "screen means -> PIXEL-OK, matcen -> PURPLE-TINT, pure "
       "magenta -> PURPLE-TINT (%d V2 cases)" % len(verdict_expect))
    # P: the pixel analysis over the .sp bytes + synthetics. Mean
    # is compared with a 0.06-per-channel tolerance (C# F1 vs
    # Python %.1f can round an exact half differently); MD5,
    # samples and verdict are exact.
    if len(built["pixels"]) != len(px_expect):
        return fail("PIXELS line count %d, expected %d (cases)"
                    % (len(built["pixels"]), len(px_expect))), None, None
    for i, exp in enumerate(px_expect):
        got = built["pixels"][i]
        if got["md5"] != exp["md5"]:
            return fail("PIXELS case %d: MD5 %s, expected %s"
                        % (i, got["md5"], exp["md5"])), None, None
        if got["verdict"] != exp["verdict"]:
            return fail("PIXELS case %d: verdict %s, expected %s"
                        % (i, got["verdict"], exp["verdict"])), None, None
        if got["ok"] != exp["ok"] or got["readable"] != exp["readable"] \
                or got["path"] != exp["path"] \
                or got["w"] != exp["w"] or got["h"] != exp["h"]:
            return fail("PIXELS case %d: fields %r, expected ok=%s "
                        "readable=%s path=%s w=%d h=%d"
                        % (i, got, exp["ok"], exp["readable"],
                           exp["path"], exp["w"], exp["h"])), None, None
        if got["samples"] != exp["samples"]:
            return fail("PIXELS case %d: samples %s, expected %s"
                        % (i, got["samples"], exp["samples"])), None, None
        if exp["mean"] is not None:
            got_mean = parse_mean(got["mean"])
            if got_mean is None:
                return fail("PIXELS case %d: unparsable mean %r"
                            % (i, got["mean"])), None, None
            for ch, (g, e) in enumerate(zip(got_mean,
                                           (exp["mean"][0], exp["mean"][1],
                                            exp["mean"][2], 255.0))):
                if abs(g - e) > 0.06:
                    return fail("PIXELS case %d: mean channel %d is "
                                "%s, expected %s (tolerance 0.06)"
                                % (i, ch, got["mean"], exp["mean"])), None, None
    # (a) is the headline: the dataplogo MD5 the shipped code
    # reports must equal the MD5 of the live .sp's blob, computed
    # in this verifier at verify time.
    w, h, blob = sp_textures["dataplogo"]
    blob_md5 = hashlib.md5(blob).hexdigest()
    if built["pixels"][0]["md5"] != blob_md5:
        return fail("dataplogo MD5 mismatch: shipped code reports %s, "
                    ".sp blob MD5 is %s"
                    % (built["pixels"][0]["md5"], blob_md5)), None, None
    ok("dataplogo MD5 from the shipped code == MD5 of the live .sp "
       "Cmd 33 blob: %s" % blob_md5)
    # Identical pixel arrays -> identical MD5s (the per-material
    # agree check is meaningful), and the blit label does not
    # change the math.
    if built["pixels"][0]["md5"] != built["pixels"][4]["md5"]:
        return fail("identical dataplogo arrays gave different MD5s: "
                    "%s vs %s" % (built["pixels"][0]["md5"],
                                  built["pixels"][4]["md5"])), None, None
    if built["pixels"][5]["md5"] != built["pixels"][0]["md5"]:
        return fail("blit-labelled dataplogo MD5 %s != direct %s"
                    % (built["pixels"][5]["md5"],
                       built["pixels"][0]["md5"])), None, None
    ok("identical pixel arrays -> identical MD5s; path label does "
       "not change the analysis (%d P cases)" % len(px_expect))
    # S + H.
    if built["samples"] != [samples_expect]:
        return fail("SAMPLES mismatch: harness says %r, expected %r"
                    % (built["samples"], samples_expect)), None, None
    ok("SamplesString correct on the 2x2 bottom-up pattern "
       "(center/TL/TR/BL/BR)")
    for h_md5 in md5_expect.values():
        if h_md5 not in built["md5"]:
            return fail("MD5 case missing: expected %s in %r"
                        % (h_md5, built["md5"])), None, None
    ok("Md5Hex correct (b\"abc\" + empty -> none)")
    # F2 / M2 / R: byte-exact formatter lines.
    if built["lines"] != line2_expect:
        return fail("LINE2 output differs from the spec:\n--- spec ---\n%s"
                    "\n--- harness ---\n%s"
                    % ("\n".join(line2_expect),
                       "\n".join(built["lines"]))), None, None
    if built["matlines"] != matline_expect:
        return fail("MATLINE output differs from the spec:\n--- spec ---\n%s"
                    "\n--- harness ---\n%s"
                    % ("\n".join(matline_expect),
                       "\n".join(built["matlines"]))), None, None
    if built["resamplelines"] != resample_expect:
        return fail("RESAMPLELINE output differs from the spec:\n"
                    "--- spec ---\n%s\n--- harness ---\n%s"
                    % ("\n".join(resample_expect),
                       "\n".join(built["resamplelines"]))), None, None
    ok("PIXELS / MAT / RESAMPLE formatter lines byte-exact "
       "(OK + UNKNOWN, agree + mixed, changed + unchanged)")
    log("  PIXELS line: %s" % built["lines"][0])
    log("  RESAMPLE line: %s" % built["resamplelines"][0])

    # Same harness run against the STAGED dll: identical output.
    r2, err = run_pixel_harness(csc, STAGED_DLL, CASES_FILE)
    if err is not None:
        return fail(err), None, None
    if r2.returncode != 0:
        return fail("harness (staged DLL) rc=%d: %s" % (r2.returncode,
                                                        r2.stdout[-2000:])), None, None
    staged = parse_pixel_harness_output(r2.stdout)
    if staged["raw"] != built["raw"]:
        return fail("staged-DLL harness output differs from built-DLL "
                    "output:\n--- built ---\n%s\n--- staged ---\n%s"
                    % (built["raw"], staged["raw"])), None, None
    ok("staged DLL gives byte-identical harness evidence")
    return True, built, staged


# ------------------------------------------------------- §7 hook (level-load)
def section_hook(cs_path, repo, built, staged):
    log("== §7 hook: probe fires at level load ==")
    if built is None or staged is None:
        return fail("no harness output to check the hook against "
                    "(run §6 first)")
    for name, out in (("built", built), ("staged", staged)):
        if out["hook"] != {"patchType": "found", "postfix": "found"}:
            return fail("%s DLL hook missing: %r" % (name, out["hook"]))
        if out["resampler"] != {"type": "found", "update": "found"}:
            return fail("%s DLL resampler missing: %r"
                        % (name, out["resampler"]))
    ok("nested StartLevelPatch + Postfix AND PixelProbeResampler + "
       "Update in BOTH built and staged DLLs")
    for name, out in (("built", built), ("staged", staged)):
        attr = out["attr"]
        if attr is None:
            log("  %s DLL: no attrData line (harness could not read "
                "attribute data -- metadata gates apply)" % name)
        elif "GameplayManager" in attr and "StartLevel" in attr:
            ok("%s DLL attribute data names GameplayManager.StartLevel "
               "directly: %s" % (name, attr))
        else:
            log("  %s DLL attrData (not decisive on its own): %s"
                % (name, attr))
    tm_path = os.path.join(repo, "GameMod", "TextureMotionManager.cs")
    with open(tm_path, encoding="utf-8-sig") as f:
        tm = f.read()
    if HOOK_ATTR not in tm:
        return fail("TextureMotionManager.cs no longer carries the "
                    "StartLevel hook -- the shared hook point is gone")
    ok("probe and TextureMotionManager share the identical hook line: "
       "%s" % HOOK_ATTR)
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    if "FindObjectsOfTypeAll<MeshRenderer>" not in src:
        return fail("probe enumeration (FindObjectsOfTypeAll) missing")
    ok("enumeration markers present (FindObjectsOfTypeAll + sm_ "
       "filter + sharedMaterials); per-object firing over a live "
       "scene and the 30 s timer are proven only by the flight log "
       "(see report §6)")
    return True


# --------------------------- §8 existing [SCREEN PROBE] behaviour unchanged
def section_existing_probe(repo):
    log("== §8 existing [SCREEN PROBE] behaviour unchanged ==")
    log("  (re-runs the existing screens-probe verifier's HARNESS "
       "(§6) + HOOK (§7) logic -- its own harness source + cases, "
       "unmodified -- against the NEW built DLL and the OLD staged "
       "DLL. Its §2 source-marker check is not re-run: it bans "
       "`new GameObject` outright, and the pixel probe legitimately "
       "adds one resampler timer host; this verifier's §2 "
       "supersedes it with the scoped allowance.)")
    tools_dir = os.path.join(repo, "tools")
    if tools_dir not in sys.path:
        sys.path.insert(0, tools_dir)
    try:
        import verify_screens_runtime_probe as old
    except Exception as ex:
        return fail("cannot import verify_screens_runtime_probe: %s" % ex)
    csc = None
    for cand in CSC_CANDIDATES:
        if os.path.isfile(cand):
            csc = cand
            break
    if csc is None:
        return fail("no csc.exe found at any of %s" % CSC_CANDIDATES)
    if not os.path.isfile(OLD_STAGED_DLL):
        return fail("old staged DLL missing: %s" % OLD_STAGED_DLL)
    # The old harness needs the referenced DLLs next to it (see
    # its §6 comment) -- copy them into the OLD staging dir.
    build_out = os.path.join(repo, "GameMod", "bin", "Release")
    for name in sorted(os.listdir(build_out)):
        if not name.lower().endswith(".dll"):
            continue
        if name.lower() == "gamemod.dll":
            continue
        shutil.copyfile(os.path.join(build_out, name),
                        os.path.join(OLD_STAGING_DIR, name))
    cases, f_ok, f_fail = old.build_cases()
    with open(old.CASES_FILE, "w", encoding="utf-8") as f:
        for c in cases:
            f.write("|".join(c) + "\n")
    log("  old cases file: %d cases" % len(cases))
    dll = os.path.join(repo, DLL_REL)
    r, err = old.run_harness(csc, dll, old.CASES_FILE)
    if err is not None:
        return fail("old harness (new built DLL): %s" % err)
    if r.returncode != 0:
        return fail("old harness (new built DLL) rc=%d: %s"
                    % (r.returncode, r.stdout[-2000:]))
    if "CASE FAILED" in r.stdout or "CASE SKIPPED" in r.stdout:
        return fail("old harness reported a failed/skipped case on "
                    "the new DLL: %s" % r.stdout[-2000:])
    built = old.parse_harness_output(r.stdout)
    if built["hook"] != {"patchType": "found", "postfix": "found"}:
        return fail("old harness HOOK wrong on new built DLL: %r"
                    % (built["hook"],))
    for c in cases:
        if c[0] == "M":
            got = built["match"].get((c[1], c[2]))
            if got != c[3]:
                return fail("old MATCH %s|%s: harness says %r, "
                            "expected %s" % (c[1], c[2], got, c[3]))
        elif c[0] == "E":
            got = built["expected"].get((c[1], c[2]))
            if got != c[3]:
                return fail("old EXPECTED %s|%s: harness says %r, "
                            "expected %s" % (c[1], c[2], got, c[3]))
        elif c[0] == "V":
            got = built["verdict"].get((c[1], c[2]))
            if got != c[3]:
                return fail("old VERDICT %s|%s: harness says %r, "
                            "expected %s" % (c[1], c[2], got, c[3]))
    expect_lines = [old.format_expected_line(*f_ok),
                    old.format_expected_line(*f_fail)]
    if built["lines"] != expect_lines:
        return fail("old LINE output differs on the new DLL:\n"
                    "--- spec ---\n%s\n--- harness ---\n%s"
                    % ("\n".join(expect_lines),
                       "\n".join(built["lines"])))
    ok("all %d old probe cases correct on the NEW built DLL "
       "(predicate + expected-texture + decisive-verdict + both "
       "full [SCREEN PROBE] lines byte-exact)" % len(cases))
    r2, err = old.run_harness(csc, OLD_STAGED_DLL, old.CASES_FILE)
    if err is not None:
        return fail("old harness (old staged DLL): %s" % err)
    if r2.returncode != 0:
        return fail("old harness (old staged DLL) rc=%d: %s"
                    % (r2.returncode, r2.stdout[-2000:]))
    staged = old.parse_harness_output(r2.stdout)
    if staged["raw"] != built["raw"]:
        return fail("old-harness output differs between the NEW "
                    "built DLL and the OLD staged DLL:\n--- new ---\n%s"
                    "\n--- old staged ---\n%s"
                    % (built["raw"], staged["raw"]))
    ok("old harness gives byte-identical output on the new DLL "
       "and the old staged DLL -- [SCREEN PROBE] behaviour "
       "unchanged")
    return True


# -------------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--cs-path", default=None)
    ap.add_argument("--skip-harness", action="store_true")
    ap.add_argument("--harness-only", action="store_true")
    args = ap.parse_args()

    repo = find_repo_root(os.path.abspath(__file__))
    cs_path = args.cs_path
    if cs_path is None:
        cs_path = (os.path.join(repo, "GameMod", "ScreenProbe.cs")
                   if repo else None)

    if args.harness_only:
        if not cs_path or not os.path.isfile(cs_path):
            print("FAIL: --cs-path required for --harness-only", file=sys.stderr)
            return 2
        good = section_source(cs_path, repo)
        if good:
            h_good, built, staged = section_harness(cs_path, repo)
            good = h_good
            if good:
                good = section_hook(cs_path, repo, built, staged)
            if good:
                good = section_existing_probe(repo)
        print("VERDICT: %s (harness-only)" % ("PASS" if good else "FAIL"))
        return 0 if good else 1

    if repo is None:
        print("FAIL: could not find the OLMod repo root", file=sys.stderr)
        return 2
    if not cs_path or not os.path.isfile(cs_path):
        print("FAIL: ScreenProbe.cs not found", file=sys.stderr)
        return 2

    results = []
    results.append(("build", section_build(repo)))
    results.append(("source", section_source(cs_path, repo)))
    results.append(("dll", section_dll(repo)))
    results.append(("git", section_git(repo)))
    results.append(("staged", section_staged(repo)))
    harness_skipped = False
    built = staged = None
    if args.skip_harness:
        log("== §6 runtime harness SKIPPED (--skip-harness) -- run "
            "--harness-only on DarkCort ==")
        harness_skipped = True
    else:
        h_good, built, staged = section_harness(cs_path, repo)
        results.append(("harness", h_good))
    results.append(("hook", section_hook(cs_path, repo, built, staged)
                    if not harness_skipped else True))
    if not harness_skipped:
        results.append(("existing-probe", section_existing_probe(repo)))

    bad = [name for name, good in results if not good]
    print()
    print("Section results: %s"
          % ", ".join("%s=%s" % (n, "PASS" if g else "FAIL")
                      for n, g in results))
    if bad:
        print("VERDICT: FAIL (%s)" % ", ".join(bad))
        return 1
    if harness_skipped:
        print("VERDICT: PASS (harness skipped -- prove it with "
              "--harness-only before calling this probe verified)")
        return 0
    print("VERDICT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
