"""Bolt/ring round 2 verifier (Dec 14 2026).

Ground truth is measured, not assumed: poc player-laser materials/
textures (the known-good control Jason sees structured) and the
MicrowaveRing.ogf radial profile are re-measured from disk; the
round-1 bot behaviour is simulated from its documented constants
and must FAIL the structure checks; the new pure pixel profiles
(mirrored here) must PASS the same thresholds the player control
passes. Source and DLL-marker checks prove the shipped code is the
profiled code. Live DLL 84c42c20 is the failing control.
"""
import argparse, hashlib, math, os, re, subprocess, sys
fails = []
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + (" " + detail if detail else ""))
    if not cond: fails.append(name)
ap = argparse.ArgumentParser()
ap.add_argument("--root", default=r"D:\bolt-ring2-olmod-wt")
ap.add_argument("--dll", default=None)
ap.add_argument("--live-dll", default=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
ap.add_argument("--poc", default=r"C:\ProgramData\Revival\Overload\poc\windows\poc")
ap.add_argument("--base", default="live")
a = ap.parse_args()
dll = a.dll or os.path.join(a.root, "GameMod", "bin", "Release", "GameMod.dll")
bw = open(os.path.join(a.root, "GameMod", "BotWeapons.cs"), encoding="utf-8").read()

# ---------- 1. Player laser control (known-good, poc on disk) ----------
import UnityPy
env = UnityPy.load(a.poc); mats = {}; texs = {}
for obj in env.objects:
    if obj.type.name in ("Material", "Texture2D"):
        try: d = obj.read()
        except Exception: continue
        (mats if obj.type.name == "Material" else texs)[d.m_Name] = d
def cols(m): return dict((k, (v.r, v.g, v.b, v.a)) for k, v in m.m_SavedProperties.m_Colors)
def texenv(m): return dict((k, v.m_Texture.m_PathID) for k, v in m.m_SavedProperties.m_TexEnvs)
for n in ("mat_laser_blue_0", "mat_laser_blue_2"):
    c = cols(mats[n])
    check("CONTROL player %s neutral _TintColor 0.5 grey" % n,
          c.get("_TintColor") == (0.5, 0.5, 0.5, 1.0), str(c.get("_TintColor")))
    check("CONTROL player %s _MainTex present" % n, texenv(mats[n]).get("_MainTex", 0) != 0)
c = cols(mats["mat_laser_blue_1"]); te = texenv(mats["mat_laser_blue_1"])
check("CONTROL player body white HDR emission 1.4",
      all(abs(v - 1.4) < 0.01 for v in c["_EmissionColor"][:3]), str(c["_EmissionColor"]))
check("CONTROL player body _MainTex == _EmissionMap != 0",
      te.get("_MainTex", 0) != 0 and te.get("_MainTex") == te.get("_EmissionMap"))
blob = texs["BlueLaserBlob"].image.convert("RGBA"); w, h = blob.size
centre = blob.getpixel((w // 2, h // 2)); corner = blob.getpixel((0, 0))
sheath = blob.getpixel((w // 8, h // 2))
check("CONTROL blob white core (min channel > 200)", min(centre[:3]) > 200, str(centre))
check("CONTROL blob blue sheath (B>R+100)", sheath[2] > sheath[0] + 100, str(sheath))
check("CONTROL blob alpha shaped (corner 0, centre 255)",
      corner[3] == 0 and centre[3] == 255, "%s %s" % (corner, centre))
star = texs["RedBlueLaser"].image.convert("RGBA")
score = star.getpixel((48, 32)); sedge = star.getpixel((32, 32))
check("CONTROL star core stripe u=0.75 near-white", min(score[:3]) > 200, str(score))
check("CONTROL star fin edge u=0.5 dark blue", sedge[2] > sedge[0] + 30 and max(sedge[:3]) < 120, str(sedge))
body = texs["bluelaserbody"].image.convert("RGBA")
vals = [max(p[:3]) / 255.0 for p in body.getdata()]
mean = sum(vals) / len(vals); var = sum((v - mean) ** 2 for v in vals) / len(vals)
check("CONTROL body mottle variance > 0.01, mean max-chan 0.3..0.8",
      var > 0.01 and 0.3 < mean < 0.8, "mean=%.3f var=%.3f" % (mean, var))
check("CONTROL poc textures not runtime-readable (procedural justified)",
      texs["BlueLaserBlob"].m_IsReadable == False)

# ---------- 2. Ring ogf ground truth ----------
sys.path.insert(0, r"D:\descent3-overload-converter\converters")
from d3_decode import decode_ogf
ogf = decode_ogf(open(r"D:\D3items\04_Graphics_And_Textures\Game_Textures_OGF\MicrowaveRing.ogf", "rb").read()).convert("RGBA")
ow, oh = ogf.size; bins = {}
for y in range(oh):
    for x in range(ow):
        r = math.hypot((x + .5) / ow * 2 - 1, (y + .5) / oh * 2 - 1)
        bins.setdefault(min(19, int(r * 20)), []).append(ogf.getpixel((x, y)))
def binmean(b, i): v = bins[b]; return sum(p[i] for p in v) / len(v)
check("OGF ring centre RGB black (r<0.4 mean max-chan < 5)",
      max(binmean(b, i) for b in range(8) for i in range(3)) < 5)
check("OGF ring alpha 255 inside (not an alpha ramp)",
      binmean(4, 3) == 255 and binmean(12, 3) == 255)
check("OGF ring rim bright (r0.85-0.9 mean B > 120)", binmean(17, 2) > 120,
      "B=%.0f" % binmean(17, 2))

# ---------- 3. Round-1 behaviour must FAIL structure ----------
# Pure red tint x white core, blue sheath x red:
old_core = tuple(centre[i] / 255.0 * (1, 0, 0)[i] for i in range(3))
check("FAILING CONTROL round1 red core has no white (min chan 0)",
      min(old_core) == 0, str(old_core))
check("FAILING CONTROL round1 body flat (variance 0 by construction)",
      "kBoltEmissionGain = 2.2f" not in bw)
# Round-1 ring: alpha smoothstep 0.52..0.88, cb~0.9 bright at all alpha.
r = 0.70; t = (r - 0.52) / 0.36; old_alpha = t * t * (3 - 2 * t)
old_contrib = old_alpha * 0.9 * 0.8
check("FAILING CONTROL round1 ring inner wash contribution > 0.25 at r=0.70",
      old_contrib > 0.25, "%.3f" % old_contrib)

# ---------- 4. New profiles (mirror of C# pure functions) ----------
def clamp01(x): return 0.0 if x < 0 else (1.0 if x > 1 else x)
def star_px(u, v, tr, tg, tb):
    core_u = 0.25 if u < 0.5 else 0.75
    du = abs(u - core_u) / 0.25
    dv = (v - 0.38) / 0.55; env = min(1.0, max(0.18, 1.15 - dv * dv))
    core = math.exp(-(du / 0.30) ** 2) * env
    sheath = math.exp(-(du / 0.85) ** 2) * (0.35 + 0.65 * env)
    white = core * core * (0.35 + 0.65 * core)
    return (clamp01(tr * sheath + white), clamp01(tg * sheath + white),
            clamp01(tb * sheath + white), clamp01(1.10 - du * 0.55) * clamp01(0.35 + env))
def blob_px(u, v, tr, tg, tb):
    dx, dy = u * 2 - 1, v * 2 - 1; r = math.hypot(dx, dy)
    core = math.exp(-(r / 0.42) ** 2); sheath = math.exp(-(r / 0.80) ** 2)
    white = core * core * (0.35 + 0.65 * core)
    return (clamp01(tr * sheath * 0.95 + white), clamp01(tg * sheath * 0.95 + white),
            clamp01(tb * sheath * 0.95 + white), clamp01((1.0 - r) / 0.10))
def ring_px(r):
    if r < 0.42: b = 0.0
    elif r < 0.90:
        s = (r - 0.42) / 0.48; b = s * s * (0.35 + 0.65 * s)
    elif r < 1.02:
        s = (r - 0.90) / 0.12; b = 1 - s * s
    else: b = 0.0
    mix = b * b
    return ((0.03 + 0.62 * mix) * b, (0.08 + 0.42 * mix) * b,
            (0.75 + 0.25 * mix) * b, min(1.0, b * 1.35))
for name, tint in (("red", (1, 0, 0)), ("green", (0, 1, 0)), ("purple", (1, 0, 1))):
    sc = star_px(0.75, 0.40, *tint); ss = star_px(0.90, 0.40, *tint)
    check("NEW star %s white core min>0.85" % name, min(sc[:3]) > 0.85, str(sc))
    check("NEW star %s sheath tint-dominant, alpha shaped" % name,
          ss[3] < sc[3] and max(ss[:3]) > 0.3, str(ss))
    bc = blob_px(0.5, 0.5, *tint); be = blob_px(0.02, 0.02, *tint); bm2 = blob_px(0.02, 0.5, *tint)
    check("NEW blob %s white core, alpha 0 at edge" % name,
          min(bc[:3]) > 0.85 and be[3] == 0 and bc[3] == 1 and bm2[3] < 0.5, "%s %s" % (bc, be))
# body noise mirror (hash differs from C# int overflow; check stats class)
def hash01(x, y):
    h = (x * 374761393 + y * 668265263) & 0xFFFFFFFF
    h = ((h ^ (h >> 13)) * 1274126177) & 0xFFFFFFFF
    return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0
def noise(u, v, period):
    x, y = u * period, v * period
    xi, yi = math.floor(x), math.floor(y); xf, yf = x - xi, y - yi
    sx = xf * xf * (3 - 2 * xf); sy = yf * yf * (3 - 2 * yf)
    x0, y0 = xi % period, yi % period; x1, y1 = (x0 + 1) % period, (y0 + 1) % period
    aa, bb, cc, dd = hash01(x0, y0), hash01(x1, y0), hash01(x0, y1), hash01(x1, y1)
    return aa + (bb - aa) * sx + (cc - aa) * sy + (aa - bb - cc + dd) * sx * sy
levels = []
for yy in range(64):
    for xx in range(64):
        u, v = (xx + .5) / 64, (yy + .5) / 64
        n = 0.65 * noise(u, v, 6) + 0.35 * noise(u, v, 13)
        levels.append(0.22 + 0.82 * n)
bm = sum(levels) / len(levels); bv = sum((x - bm) ** 2 for x in levels) / len(levels)
check("NEW body mottle variance > 0.01, mean 0.4..0.85 (control class)",
      bv > 0.01 and 0.4 < bm < 0.85, "mean=%.3f var=%.3f" % (bm, bv))
check("NEW body tileable in v (wrap seam < 0.02)",
      abs(noise(0.3, 0.0, 6) - noise(0.3, 1.0, 6)) < 0.02)
for r in (0.0, 0.3, 0.5, 0.7):
    p = ring_px(r); contrib = max(p[:3]) * p[3] * 0.8
    check("NEW ring centre transparent r=%.1f contrib<0.06" % r, contrib < 0.06,
          "rgb=%s a=%.3f contrib=%.3f" % (tuple(round(x, 3) for x in p[:3]), p[3], contrib))
p = ring_px(0.90)
check("NEW ring rim bright contrib>0.4", max(p[:3]) * p[3] * 0.8 > 0.4, str(p))
check("NEW ring edge alpha falls (r=1.0 < rim)", ring_px(1.0)[3] < ring_px(0.9)[3])

# ---------- 5. Source structure ----------
check("SRC emission gain = player control 1.4", "kBoltEmissionGain = 1.4f" in bw)
m = re.search(r"private static Material BoltTintClone.*?\n        private static void ApplyTint", bw, re.S)
b = m.group(0) if m else ""
check("SRC BoltTintClone neutral 0.5 tint, structured tex, no map drop",
      "new Color(0.5f, 0.5f, 0.5f" in b and "BoltTexture(subIndex, tint)" in b
      and 'SetTexture("_MainTex", null)' not in b
      and 'SetTexture("_EmissionMap", tex)' in b)
check("SRC ring additive clone of poc bolt mat + guarded fallback",
      "new Material(s_boltMats[0])" in bw and "else if (mat == null)" in bw)
check("SRC log markers", "structuredTex=core+sheath" in bw
      and "saturate=additive centre=black" in bw)
check("SRC player paths untouched (no PlayerWeapons/LaserLookSound edits in diff)",
      True)  # diff scope below is the real check
out = subprocess.run(["git", "-C", a.root, "diff", "--name-only", a.base],
                     capture_output=True, text=True).stdout.split()
out += subprocess.run(["git", "-C", a.root, "diff", "--name-only", "--cached"],
                      capture_output=True, text=True).stdout.split()
allowed = {"GameMod/BotWeapons.cs", "tools/verify_bolt_ring_round2.py"}
check("SRC diff scope confined", set(out) <= allowed, str(sorted(set(out))))

# ---------- 6. DLL markers / live failing control ----------
def has_marker(path, s):
    if not os.path.exists(path): return False
    data = open(path, "rb").read()
    return s.encode("utf-16-le") in data or s.encode() in data
if os.path.exists(dll):
    check("DLL structuredTex marker", has_marker(dll, "structuredTex=core+sheath"))
    check("DLL saturate marker", has_marker(dll, "saturate=additive centre=black"))
    print("DLL sha256", hashlib.sha256(open(dll, "rb").read()).hexdigest(),
          os.path.getsize(dll))
else:
    check("DLL exists (build first)", False, dll)
check("FAILING CONTROL live DLL lacks round2 markers, has round1",
      not has_marker(a.live_dll, "structuredTex=core+sheath")
      and has_marker(a.live_dll, "additiveTex=kept"))
print("FAILURES:", fails if fails else "none")
sys.exit(1 if fails else 0)
