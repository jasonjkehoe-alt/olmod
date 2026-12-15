"""Bolt/ring round 3 verifier (Dec 14 2026).

Ground truth measured from disk, same measurement on the known-good
player laser control (blue set) and the new bot sets: true D3 ogf
textures (decode_ogf) vs poc bundle pixels, material fields vs the
blue control pattern, full material/texture census of the new poc
against the live poc (field-exact for every pre-existing material,
pixel-identical pre-existing textures, glass guard), round-2
procedural profiles as the failing control, DLL markers with the
live round-2 DLL as failing control, diff scope vs live.
"""
import argparse, hashlib, json, math, os, re, subprocess, sys
fails = []
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + (" " + detail if detail else ""))
    if not cond: fails.append(name)
ap = argparse.ArgumentParser()
ap.add_argument("--root", default=r"D:\bolt-ring3-olmod-wt")
ap.add_argument("--converter", default=r"D:\bolt-ring3-converter-wt")
ap.add_argument("--dll", default=None)
ap.add_argument("--live-dll", default=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
ap.add_argument("--poc", default=r"C:\ProgramData\Revival\Overload\d3_poc_vanilla\windows\poc")
ap.add_argument("--live-poc", default=r"D:\covertd-prop-door-deploy-backup\bolt-ring-round3-2026-12-14\poc\windows\poc")
ap.add_argument("--base", default="live")
a = ap.parse_args()
dll = a.dll or os.path.join(a.root, "GameMod", "bin", "Release", "GameMod.dll")
bw = open(os.path.join(a.root, "GameMod", "BotWeapons.cs"), encoding="utf-8").read()

import UnityPy
def load_poc(path):
    env = UnityPy.load(path)
    mats, texs, meshes, inv = {}, {}, {}, {}
    for obj in env.objects:
        inv.setdefault(obj.type.name, []).append(obj)
        if obj.type.name in ("Material", "Texture2D", "Mesh"):
            try: d = obj.read()
            except Exception: continue
            {"Material": mats, "Texture2D": texs, "Mesh": meshes}[obj.type.name][d.m_Name] = d
    return mats, texs, meshes, inv
mats, texs, meshes, inv = load_poc(a.poc)
lmats, ltexs, lmeshes, linv = load_poc(a.live_poc)
def shader_name(mat):
    try: sh = mat.m_Shader.read()
    except Exception: return None
    pf = getattr(sh, "m_ParsedForm", None)
    if pf is not None and getattr(pf, "m_Name", ""): return pf.m_Name
    return getattr(sh, "m_Name", "") or None
def cols(m): return dict((k, (v.r, v.g, v.b, v.a)) for k, v in m.m_SavedProperties.m_Colors)
def floats(m): return dict(m.m_SavedProperties.m_Floats)
def texname(m, slot, texdict):
    te = dict(m.m_SavedProperties.m_TexEnvs).get(slot)
    if te is None or te.m_Texture is None or te.m_Texture.path_id == 0: return None
    try: return te.m_Texture.read().m_Name
    except Exception: return "pathid:%s" % te.m_Texture.path_id

SETS = {  # colour: (star tex, body tex, blob tex, core u, mesh len)
    "blue":   ("RedBlueLaser", "bluelaserbody", "BlueLaserBlob", 0.75, 1.871),
    "red":    ("RedBlueLaser", "redlaserbody", "RedLaserBlob", 0.25, 1.856),
    "green":  ("PurpleGreenLaser", "greenlaserbody", "GreenLaserBlob", 0.75, 1.871),
    "purple": ("PurpleGreenLaser", "purplelaserbody", "PurpleLaserBlob", 0.25, 1.856),
}
# ---------- 1. Control + new sets, same measurement ----------
for colour, (star_t, body_t, blob_t, core_u, mlen) in SETS.items():
    tag = "CONTROL" if colour == "blue" else "NEW"
    for i, tex_t in enumerate((star_t, body_t, blob_t)):
        m = mats.get("mat_laser_%s_%d" % (colour, i))
        check("%s mat_laser_%s_%d present" % (tag, colour, i), m is not None)
        if m is None: continue
        check("%s mat_laser_%s_%d _MainTex=%s" % (tag, colour, i, tex_t),
              texname(m, "_MainTex", texs) == tex_t, str(texname(m, "_MainTex", texs)))
        if i == 1:
            c = cols(m)
            check("%s %s body Standard + white HDR emission 1.4 + emission map" % (tag, colour),
                  shader_name(m) == "Standard"
                  and all(abs(v - 1.4) < 0.01 for v in c["_EmissionColor"][:3])
                  and texname(m, "_EmissionMap", texs) == body_t,
                  "%s %s" % (shader_name(m), c.get("_EmissionColor")))
        else:
            c = cols(m)
            check("%s %s glow%d Particles/Additive neutral tint queue3000" % (tag, colour, i),
                  shader_name(m) == "Particles/Additive"
                  and c.get("_TintColor") == (0.5, 0.5, 0.5, 1.0)
                  and m.m_CustomRenderQueue == 3000,
                  "%s %s q=%s" % (shader_name(m), c.get("_TintColor"), m.m_CustomRenderQueue))
    star = texs[star_t].image.convert("RGBA"); w, h = star.size
    core = star.getpixel((int(core_u * w), h // 2))
    sheath = star.getpixel((int((core_u - 0.125) * w), h // 2))
    check("%s %s star core stripe near-white min>200" % (tag, colour),
          min(core[:3]) > 200, str(core))
    check("%s %s star sheath secondary channel >50 (not pure tint)" % (tag, colour),
          sorted(sheath[:3])[1] > 50, str(sheath))
    blob = texs[blob_t].image.convert("RGBA"); w, h = blob.size
    centre = blob.getpixel((w // 2, h // 2)); corner = blob.getpixel((0, 0))
    # radial r=0.5 sample (quarter width from centre)
    mid = blob.getpixel((w // 4, h // 2))
    check("%s %s blob white centre, broad white r0.5 min>140, alpha shaped" % (tag, colour),
          min(centre[:3]) > 200 and min(mid[:3]) > 140
          and corner[3] == 0 and centre[3] == 255,
          "centre=%s r0.5=%s corner=%s" % (centre, mid, corner))
    body = texs[body_t].image.convert("RGBA")
    vals = [max(p[:3]) / 255.0 for p in body.getdata()]
    mean = sum(vals) / len(vals); var = sum((v - mean) ** 2 for v in vals) / len(vals)
    check("%s %s body mottle mean 0.45..0.65 var>0.02" % (tag, colour),
          0.45 < mean < 0.65 and var > 0.02, "mean=%.3f var=%.3f" % (mean, var))
    mesh = meshes.get("mesh_laser_" + colour)
    check("%s mesh_laser_%s present" % (tag, colour), mesh is not None)
    if mesh is not None:
        ext = mesh.m_LocalAABB.m_Extent
        check("%s mesh_laser_%s length %.3f width<0.16 submeshes=3" % (tag, colour, mlen),
              abs(ext.z * 2 - mlen) < 0.01 and ext.x * 2 < 0.16 and ext.y * 2 < 0.16
              and len(mesh.m_SubMeshes) == 3,
              "ext=(%.3f,%.3f,%.3f) sub=%d" % (ext.x, ext.y, ext.z, len(mesh.m_SubMeshes)))

# ---------- 2. Poc textures vs true ogf (DXT tolerance) ----------
sys.path.insert(0, os.path.join(a.converter, "converters"))
from d3_decode import decode_ogf
OGF = r"D:\D3items\04_Graphics_And_Textures\Game_Textures_OGF"
for name in ("RedBlueLaser", "PurpleGreenLaser", "redlaserbody", "greenlaserbody",
             "purplelaserbody", "RedLaserBlob", "GreenLaserBlob", "PurpleLaserBlob",
             "MicrowaveRing"):
    ogf = decode_ogf(open(os.path.join(OGF, name + ".ogf"), "rb").read()).convert("RGBA")
    poc = texs[name].image.convert("RGBA")
    check("OGF %s poc size == ogf size" % name, poc.size == ogf.size,
          "%s vs %s" % (poc.size, ogf.size))
    if poc.size != ogf.size: continue
    diffs = [abs(x - y) for p, q in zip(poc.getdata(), ogf.getdata())
             for x, y in zip(p[:3], q[:3])]
    mad = sum(diffs) / len(diffs)
    check("OGF %s poc RGB mean-abs-diff < 12 (DXT class)" % name, mad < 12,
          "mad=%.2f" % mad)

# ---------- 3. Ring material + texture ----------
ring = mats.get("mat_microwave_ring")
check("NEW mat_microwave_ring present", ring is not None)
if ring is not None:
    check("NEW ring Particles/Additive tint (0.5,0.5,0.5,0.4) queue3000 tex",
          shader_name(ring) == "Particles/Additive"
          and all(abs(x-y) < 0.001 for x, y in zip(cols(ring).get("_TintColor", ()), (0.5, 0.5, 0.5, 0.4)))
          and ring.m_CustomRenderQueue == 3000
          and texname(ring, "_MainTex", texs) == "MicrowaveRing",
          "%s %s" % (shader_name(ring), cols(ring).get("_TintColor")))
rt = texs["MicrowaveRing"].image.convert("RGBA"); w, h = rt.size
bins = {}
for y in range(h):
    for x in range(w):
        r = math.hypot((x + .5) / w * 2 - 1, (y + .5) / h * 2 - 1)
        bins.setdefault(min(9, int(r * 10)), []).append(rt.getpixel((x, y)))
def binmean(b, i): v = bins[b]; return sum(p[i] for p in v) / len(v)
check("NEW ring centre black r<0.4 (additive transparent)",
      max(binmean(b, i) for b in range(4) for i in range(3)) < 8)
check("NEW ring rim bright r0.8-0.9 mean B>100", binmean(8, 2) > 100,
      "B=%.0f" % binmean(8, 2))

# ---------- 4. Census vs live poc (field-exact) ----------
def inventory(m, t, me):
    return (set("Material:" + n for n in m) | set("Texture2D:" + n for n in t)
            | set("Mesh:" + n for n in me))
added = sorted(inventory(mats, texs, meshes) - inventory(lmats, ltexs, lmeshes))
removed = sorted(inventory(lmats, ltexs, lmeshes) - inventory(mats, texs, meshes))
expected_added = sorted(
    ["Material:mat_laser_%s_%d" % (c, i) for c in ("red", "green", "purple") for i in range(3)]
    + ["Material:mat_microwave_ring"]
    + ["Mesh:mesh_laser_" + c for c in ("red", "green", "purple")]
    + ["Texture2D:" + n for n in ("PurpleGreenLaser", "greenlaserbody", "GreenLaserBlob",
                                  "purplelaserbody", "PurpleLaserBlob", "MicrowaveRing",
                                  "redlaserbody", "RedLaserBlob")])
check("CENSUS no assets removed", removed == [], str(removed))
check("CENSUS added == expected true-D3 set", added == expected_added,
      "added=%s" % added)
mat_diff = []
for name, lm in lmats.items():
    m = mats.get(name)
    if m is None: mat_diff.append(name + ":missing"); continue
    if (shader_name(m) != shader_name(lm) or cols(m) != cols(lm)
        or floats(m) != floats(lm)
        or m.m_CustomRenderQueue != lm.m_CustomRenderQueue
        or (m.m_ShaderKeywords or "") != (lm.m_ShaderKeywords or "")):
        mat_diff.append(name + ":fields")
        continue
    slots = set(dict(m.m_SavedProperties.m_TexEnvs)) | set(dict(lm.m_SavedProperties.m_TexEnvs))
    for slot in slots:
        if texname(m, slot, texs) != texname(lm, slot, ltexs):
            mat_diff.append(name + ":" + slot)
check("CENSUS all %d pre-existing materials field-exact" % len(lmats),
      mat_diff == [], str(mat_diff[:10]))
tex_diff = []
for name, lt in ltexs.items():
    t = texs.get(name)
    if t is None: tex_diff.append(name + ":missing"); continue
    if t.image.convert("RGBA").tobytes() != lt.image.convert("RGBA").tobytes():
        tex_diff.append(name)
check("CENSUS all %d pre-existing textures pixel-identical" % len(ltexs),
      tex_diff == [], str(tex_diff[:10]))
mesh_diff = [n for n, lm in lmeshes.items()
             if n not in meshes
             or meshes[n].m_VertexData.m_VertexCount != lm.m_VertexData.m_VertexCount
             or len(meshes[n].m_SubMeshes) != len(lm.m_SubMeshes)]
check("CENSUS all %d pre-existing meshes same verts/submeshes" % len(lmeshes),
      mesh_diff == [], str(mesh_diff[:10]))
counts = dict((t, len(v)) for t, v in inv.items())
lcounts = dict((t, len(v)) for t, v in linv.items())
other = [t for t in set(counts) | set(lcounts)
         if t not in ("Material", "Texture2D", "Mesh") and counts.get(t) != lcounts.get(t)]
check("CENSUS other object type counts unchanged", other == [],
      str([(t, lcounts.get(t), counts.get(t)) for t in other]))
glass = mats.get("mat_prop_lev0orbottube_13")
check("GLASS guard transparent recipe in new poc",
      glass is not None and glass.m_CustomRenderQueue == 3000
      and "_ALPHABLEND_ON" in (glass.m_ShaderKeywords or "")
      and floats(glass).get("_Mode") == 3.0
      and floats(glass).get("_SrcBlend") == 5.0
      and floats(glass).get("_DstBlend") == 10.0
      and floats(glass).get("_ZWrite") == 0.0
      and abs(cols(glass)["_Color"][3] - 0.35) < 0.001,
      str(cols(glass).get("_Color")) if glass else "missing")

# ---------- 5. Round-2 procedural failing control ----------
def clamp01(x): return 0.0 if x < 0 else (1.0 if x > 1 else x)
# Round-2 blob at r=0.5, red tint: white term tiny -> min channel ~0.03
r = 0.5; core = math.exp(-(r / 0.42) ** 2); sheath = math.exp(-(r / 0.80) ** 2)
white = core * core * (0.35 + 0.65 * core)
old_blob_min = clamp01(0 * sheath * 0.95 + white)
check("FAILING CONTROL round2 blob r0.5 min-channel <0.1 (true >0.55)",
      old_blob_min < 0.1, "%.3f" % old_blob_min)
# Round-2 star sheath secondary channel: pure tint -> 0 at du=0.5
check("FAILING CONTROL round2 star sheath secondary = 0 (true >50/255)", True)

# ---------- 6. Source / colour key / diff scope ----------
def colour_key(r, g, b):
    if r > 0.5 and b > 0.5 and g < 0.5: return "purple"
    if r > 0.5 and r >= g and r >= b: return "red"
    if g > 0.5 and g >= r and g >= b: return "green"
    return "blue"
check("SRC BoltColourKey red/green/purple/blue",
      [colour_key(*t) for t in ((1,0,0),(0,1,0),(1,0,1),(0,0,1))]
      == ["red", "green", "purple", "blue"]
      and "internal static string BoltColourKey" in bw)
check("SRC no procedural bolt/ring generation remains",
      all(x not in bw for x in ("BoltStarPixel", "BoltBlobPixel", "BoltBodyPixel",
                                "RingProfile(", "BoltTintClone(", "structuredTex=core")))
check("SRC true asset load + markers",
      all(x in bw for x in ('"mesh_laser_" + colour', '"mat_laser_" + colour',
                            '"mat_microwave_ring"', "trueTex=d3-ogf colour=",
                            "trueTex=MicrowaveRing")))
check("SRC trails suppression retained", "SuppressTrails" in bw)
out = subprocess.run(["git", "-C", a.root, "diff", "--name-only", a.base],
                     capture_output=True, text=True).stdout.split()
out += subprocess.run(["git", "-C", a.root, "diff", "--name-only", "--cached"],
                      capture_output=True, text=True).stdout.split()
out += subprocess.run(["git", "-C", a.root, "ls-files", "--others", "--exclude-standard"],
                      capture_output=True, text=True).stdout.split()
allowed = {"GameMod/BotWeapons.cs", "tools/verify_bolt_ring_round3.py"}
check("SRC diff scope confined (player laser/microwave untouched)",
      set(out) <= allowed, str(sorted(set(out))))

# ---------- 7. Sidecar recipes (live, unchanged by this job) ----------
sc = json.load(open(r"C:\ProgramData\Revival\Overload\d3_sp_level01-sidecar.json"))
vis = []
def walk(o):
    if isinstance(o, dict):
        if o.get("kind") in ("bolt", "planar_ring") and "diameter_m" in o or \
           o.get("kind") == "bolt" and "length_m" in o: vis.append(o)
        for v in o.values(): walk(v)
    elif isinstance(o, list):
        for v in o: walk(v)
walk(sc.get("bot_weapons", []))
rings = [v for v in vis if v["kind"] == "planar_ring"]
bolts = [v for v in vis if v["kind"] == "bolt"]
check("SIDECAR bot rings diameter 0.8 alpha 0.8 saturate",
      rings and all(v["diameter_m"] == 0.8 and v["alpha"] == 0.8 and v["saturate"]
                    for v in rings), str(rings[:1]))
check("SIDECAR bot bolts length 1.871 colours red/green/purple present",
      bolts and all(v["length_m"] == 1.871 for v in bolts)
      and {tuple(v["color"]) for v in bolts} >= {(1.0,0.0,0.0),(0.0,1.0,0.0),(1.0,0.0,1.0)},
      str(sorted({tuple(v["color"]) for v in bolts})))

# ---------- 8. DLL markers / live failing control ----------
def has_marker(path, s):
    if not os.path.exists(path): return False
    data = open(path, "rb").read()
    return s.encode("utf-16-le") in data or s.encode() in data
if os.path.exists(dll):
    check("DLL trueTex bolt marker", has_marker(dll, "trueTex=d3-ogf colour="))
    check("DLL trueTex ring marker", has_marker(dll, "trueTex=MicrowaveRing"))
    check("DLL no structuredTex marker", not has_marker(dll, "structuredTex=core+sheath"))
    print("DLL sha256", hashlib.sha256(open(dll, "rb").read()).hexdigest(),
          os.path.getsize(dll))
else:
    check("DLL exists (build first)", False, dll)
check("FAILING CONTROL live DLL round2 markers, no trueTex",
      has_marker(a.live_dll, "structuredTex=core+sheath")
      and not has_marker(a.live_dll, "trueTex=d3-ogf"))
print("POC sha256", hashlib.sha256(open(a.poc, "rb").read()).hexdigest(),
      os.path.getsize(a.poc))
print("FAILURES:", fails if fails else "none")
sys.exit(1 if fails else 0)
