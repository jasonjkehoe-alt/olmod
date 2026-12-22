"""Independent verifier: napalm donor-shader fix (Dec 22 2026).

Audit being fixed: Shader.Find("Particles/Additive") is null in
game (shader only inside poc bundle), so SaturateInPlace failed
open and alpha-blended napalm stood opaque; spray preload was
lazy after bundle unload.

Checks (independent of the fix's own assumptions where it
matters):
 1. Parse the LIVE poc bundle: donor materials
    mat_laser_*_1/_2 carry Particles/Additive, blend
    SrcAlpha(5)/One(1), ZWrite off; napalm frames 13x
    Particles/Alpha Blended SrcAlpha/OneMinusSrcAlpha(10),
    tint (0.5,0.5,0.5,0.5); explosion AA 14 / BB 13 alpha.
 2. Source: donor scan + name verify + cache, tint
    (0.5,0.5,0.5,0.45*val), eager PreloadAssets calls from
    PlayerWeapons.PreloadAssets and BotWeapons.LoadBoltAssets,
    loud ERROR logs, donor/spray frame logs.
 3. Render proof from player viewpoint: real poc napalm frame
    textures stacked as a stream (12 quads, growing, D3 fade)
    over a checker wall + bot target. BAD CONTROL = old
    alpha blend; FIXED = SrcAlpha/One additive with the new
    tint. Background visibility measured by rendering the
    same stack over black vs white (float, unclipped): dst
    coefficient survives additive (visibility ~1) and is
    killed by stacked alpha (visibility ~0).
 4. Built DLL: exists, sha256, donor log strings present;
    reflection harness on pure SaturateTint/SprayAlpha/
    FadeBucket/AdditiveTintGrey + SaturateInPlace guards.

Usage: python verify_napalm_shader_donor_2026_12_22.py
  [--poc PATH] [--dll PATH] [--out PNG] [--root WORKTREE]
"""
import argparse, hashlib, os, re, subprocess, sys

import numpy as np
from PIL import Image, ImageDraw

PASS = FAIL = 0
def check(name, cond, detail=""):
    global PASS, FAIL
    if cond:
        PASS += 1; print("PASS %s %s" % (name, detail))
    else:
        FAIL += 1; print("FAIL %s %s" % (name, detail))

def main():
    ap = argparse.ArgumentParser()
    here = os.path.dirname(os.path.abspath(__file__))
    ap.add_argument("--root", default=os.path.dirname(here))
    ap.add_argument("--poc", default=r"C:\ProgramData\Revival\Overload\poc\windows\poc")
    ap.add_argument("--dll", default=None)
    ap.add_argument("--out", default=None)
    a = ap.parse_args()
    dll = a.dll or os.path.join(a.root, "GameMod", "bin", "Release", "GameMod.dll")
    out = a.out or os.path.join(a.root, "docs", "reports",
                                "dec22-napalm-shader-donor-render.png")

    # ---------- source checks ----------
    def src(f):
        with open(os.path.join(a.root, "GameMod", f), "r",
                  encoding="ascii", errors="replace") as fh:
            return fh.read()
    ns, pw, bw, de = (src("NapalmStream.cs"), src("PlayerWeapons.cs"),
                      src("BotWeapons.cs"), src("D3DeathExplosion.cs"))
    check("src donor candidates", '"mat_laser_red_1"' in ns
          and '"mat_laser_blue_1"' in ns)
    check("src donor name verified",
          'donor.shader.name !=' in ns and '"Particles/Additive"' in ns)
    check("src donor cached", "s_additiveShader = donor.shader" in ns
          and "s_donorName = name" in ns)
    check("src donor scan before Shader.Find fallback",
          0 < ns.index("LoadAsset<Material>(name)")
          < ns.index('Shader found = Shader.Find'))
    check("src saturate uses donor shader",
          "Shader sh = AdditiveShader();" in ns
          and "clone.shader = sh;" in ns)
    check("src tint 0.5,0.5,0.5,0.45*val",
          "new Color(0.5f, 0.5f, 0.5f," in ns
          and "AdditiveTintGrey(kFireballAlpha) * v" in ns
          and "SaturateTint(1f - b / 8f)" in ns)
    check("src no old grey-all-channels tint",
          "new Color(grey, grey, grey, grey)" not in ns)
    # eager calls inside the named methods (slice to next method)
    def method_slice(text, start_marker, length=9000):
        i = text.index(start_marker)
        return text[i:i + length]
    pw_pre = method_slice(pw, "internal static void PreloadAssets()")
    check("src eager spray from PlayerWeapons.PreloadAssets",
          "NapalmStream.PreloadAssets();" in pw_pre)
    bw_load = method_slice(bw, "private static bool LoadBoltAssets()",
                           700)
    check("src eager spray from BotWeapons.LoadBoltAssets (before early return)",
          "NapalmStream.PreloadAssets();" in bw_load
          and bw_load.index("NapalmStream.PreloadAssets();")
          < bw_load.index("if (s_boltMeshes.Count >= 4"))
    check("src loud donor-missing log",
          "ERROR donor shader" in ns and "stand OPAQUE" in ns)
    check("src loud spray-frames=0 log",
          "ERROR spray" in ns and "frames=0" in ns)
    check("src donor+spray frames log",
          "donor shader cached donor=" in ns
          and '" spray frames="' in ns and '" donor="' in ns)
    check("src saturate retry player/bot/explosion",
          len(re.findall(r"SaturateInPlace\(\s*s_napalmMats", pw)) >= 1
          and len(re.findall(r"SaturateInPlace\(\s*s_napalmMats", bw)) >= 2
          and "NapalmStream.SaturateInPlace(list)" in de)

    # ---------- poc parse ----------
    import UnityPy
    data = open(a.poc, "rb").read()
    print("poc %s bytes=%d sha256=%s" % (a.poc, len(data),
          hashlib.sha256(data).hexdigest()))
    env = UnityPy.load(a.poc)
    shaders = {}   # path_id -> (name, src, dst, zwrite)
    mats = {}      # name -> (shader_path_id, tint, tex_path_id)
    textures = {}  # path_id -> PIL image
    for o in env.objects:
        if o.type.name == "Shader":
            d = o.read(); pf = d.m_ParsedForm
            st = pf.m_SubShaders[0].m_Passes[0].m_State
            shaders[o.path_id] = (pf.m_Name, st.rtBlend0.srcBlend.val,
                                  st.rtBlend0.destBlend.val,
                                  st.zWrite.val)
        elif o.type.name == "Material":
            d = o.read()
            tint = None; tex = None
            for k, v in d.m_SavedProperties.m_Colors:
                if k == "_TintColor":
                    tint = (v.r, v.g, v.b, v.a)
            for k, v in d.m_SavedProperties.m_TexEnvs:
                if k == "_MainTex" and v.m_Texture:
                    tex = v.m_Texture.path_id
            mats[d.m_Name] = (d.m_Shader.path_id, tint, tex)
        elif o.type.name == "Texture2D":
            textures[o.path_id] = o
    print("poc shaders:", sorted(set(v[0] for v in shaders.values())))
    donors = ["mat_laser_%s_%d" % (c, i)
              for c in ("red", "blue", "green", "purple", "yellow")
              for i in (1, 2)]
    for name in donors:
        sid, tint, _ = mats[name]
        sname, ssrc, sdst, zw = shaders[sid]
        check("poc donor %s additive SrcAlpha/One" % name,
              sname == "Particles/Additive" and ssrc == 5.0
              and sdst == 1.0 and zw == 0.0,
              "shader=%s src=%s dst=%s zWrite=%s tint=%s"
              % (sname, ssrc, sdst, zw, tint))
    frames = []
    for i in range(13):
        sid, tint, tex = mats["mat_napalm_blob_%d" % i]
        sname, ssrc, sdst, zw = shaders[sid]
        check("poc napalm frame %d alpha-blended" % i,
              sname == "Particles/Alpha Blended" and ssrc == 5.0
              and sdst == 10.0 and tint == (0.5, 0.5, 0.5, 0.5),
              "shader=%s src=%s dst=%s tint=%s" % (sname, ssrc, sdst, tint))
        img = textures[tex].read().image.convert("RGBA")
        frames.append(np.asarray(img).astype(np.float64) / 255.0)
    alpha_vals = sorted(set(np.unique(
        np.concatenate([f[:, :, 3].ravel() for f in frames])).tolist()))
    check("poc napalm texA binary mask", alpha_vals == [0.0, 1.0],
          "alpha values=%s frame sizes=%s"
          % (alpha_vals, [f.shape for f in frames[:1]]))
    for setname, count in (("aa", 14), ("bb", 13), ("smoke", 9)):
        ok = True
        for i in range(count):
            sid, tint, _ = mats["mat_explosion_%s_%d" % (setname, i)]
            if shaders[sid][0] != "Particles/Alpha Blended":
                ok = False
        check("poc explosion %s %d frames alpha (saturate at runtime)"
              % (setname, count), ok)

    # ---------- render: player viewpoint stacked stream ----------
    W, H = 640, 480
    def background(kind):
        yy, xx = np.mgrid[0:H, 0:W]
        if kind == "black":
            return np.zeros((H, W, 3))
        if kind == "white":
            return np.ones((H, W, 3))
        checker = (((xx // 40) + (yy // 40)) % 2).astype(np.float64)
        img = np.stack([0.25 + 0.5 * checker,
                        0.30 + 0.45 * checker,
                        0.38 + 0.40 * checker], axis=2)
        # bot target silhouette centre (what Jason must see)
        bot = ((xx - W // 2) ** 2 / 55 ** 2
               + (yy - H // 2) ** 2 / 75 ** 2) < 1.0
        eye = ((xx - W // 2) ** 2 + (yy - H // 2 + 20) ** 2) < 14 ** 2
        img[bot] = (0.10, 0.12, 0.16)
        img[eye] = (1.0, 0.15, 0.10)
        return img
    # stream geometry: 12 quads from gunpoint (bottom centre)
    # toward centre, growing 90->300 px, D3 val fade by norm life
    quads = []
    for n in range(12):
        t = n / 11.0
        cx = W // 2 + int(46 * np.sin(n * 1.7))
        cy = int(H - 40 - t * (H // 2 - 10))
        size = int(90 + t * 230)
        val = 1.0 if t <= 0.5 else 1.0 - (t - 0.5) / 0.5
        quads.append((cx, cy, size, n % 13, val))
    def render(bg, mode):
        out = bg.copy()
        for cx, cy, size, fi, val in quads:
            tex = frames[fi]
            pil = Image.fromarray(
                (tex * 255).astype(np.uint8)).resize(
                    (size, size), Image.BILINEAR)
            arr = np.asarray(pil).astype(np.float64) / 255.0
            x0, y0 = cx - size // 2, cy - size // 2
            x1, y1 = min(W, x0 + size), min(H, y0 + size)
            sx0, sy0 = max(0, -x0), max(0, -y0)
            sub = arr[sy0:sy0 + (y1 - max(0, y0)),
                      sx0:sx0 + (x1 - max(0, x0))]
            dst = out[max(0, y0):y1, max(0, x0):x1]
            src_rgb = sub[:, :, :3]          # 2*tintRGB(0.5)=1
            tex_a = sub[:, :, 3:4]
            if mode == "alpha":              # OLD: tintA 0.5
                frag_a = np.clip(2 * 0.5 * tex_a, 0, 1)
                out[max(0, y0):y1, max(0, x0):x1] = \
                    src_rgb * frag_a + dst * (1 - frag_a)
            else:                            # FIXED SrcAlpha/One
                frag_a = 2 * (0.45 * val) * tex_a
                out[max(0, y0):y1, max(0, x0):x1] = \
                    dst + src_rgb * frag_a
        return out
    # visibility: dst coefficient via black/white pair (float)
    for mode in ("alpha", "additive"):
        rb = render(background("black"), mode)
        rw = render(background("white"), mode)
        vis = np.abs(rw - rb).mean(axis=2)
        # flame region: centre column where stream stacks
        region = vis[H // 4:3 * H // 4, W // 2 - 90:W // 2 + 90]
        mean_vis = float(region.mean())
        if mode == "alpha":
            check("BAD CONTROL alpha stack occludes background",
                  mean_vis < 0.35,
                  "background visibility=%.3f (want low)" % mean_vis)
        else:
            check("FIXED additive stack keeps background",
                  mean_vis > 0.95,
                  "background visibility=%.3f (want ~1)" % mean_vis)
    panels = []
    for mode, label in (("alpha", "BAD CONTROL: alpha blend stack (old, opaque)"),
                        ("additive", "FIXED: donor Particles/Additive SrcAlpha/One tint (0.5,0.5,0.5,0.45*val)")):
        img = np.clip(render(background("room"), mode), 0, 1)
        pil = Image.fromarray((img * 255).astype(np.uint8))
        d = ImageDraw.Draw(pil)
        d.rectangle([0, 0, W, 34], fill=(0, 0, 0))
        d.text((8, 10), label, fill=(255, 255, 0))
        d.text((8, H - 22), "player viewpoint, 12 stacked real "
               "NapalmGunBlob frames over checker wall + bot",
               fill=(255, 255, 255))
        panels.append(pil)
    sheet = Image.new("RGB", (W * 2 + 8, H), (0, 0, 0))
    sheet.paste(panels[0], (0, 0)); sheet.paste(panels[1], (W + 8, 0))
    os.makedirs(os.path.dirname(out), exist_ok=True)
    sheet.save(out)
    print("render %s sha256=%s" % (out, hashlib.sha256(
        open(out, "rb").read()).hexdigest()))
    check("render written", os.path.getsize(out) > 10000)

    # ---------- DLL + harness ----------
    check("dll exists", os.path.isfile(dll), dll)
    if os.path.isfile(dll):
        raw = open(dll, "rb").read()
        print("dll bytes=%d sha256=%s" % (len(raw),
              hashlib.sha256(raw).hexdigest()))
        for s in ("donor shader cached donor=",
                  "ERROR donor shader",
                  "ERROR spray",
                  "spray frames=",
                  "mat_laser_red_1"):
            check("dll string %r" % s,
                  s.encode("utf-16-le") in raw)
        harness = os.path.join(here, "verify_napalm_shader_donor_harness.cs")
        exe = os.path.join(os.environ.get("TEMP", here),
                           "verify_napalm_shader_donor_harness.exe")
        csc = (r"C:\Program Files (x86)\Microsoft Visual Studio\2022"
               r"\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe")
        managed = (r"C:\Program Files (x86)\Steam\steamapps\common"
                   r"\Overload\Overload_Data\Managed")
        # 0Harmony must sit next to GameMod.dll for type load
        harmony_dst = os.path.join(os.path.dirname(dll), "0Harmony.dll")
        harmony_src = os.path.join(a.root, "GameMod", "0Harmony.dll")
        copied = False
        if not os.path.isfile(harmony_dst) and os.path.isfile(harmony_src):
            import shutil; shutil.copyfile(harmony_src, harmony_dst)
            copied = True
        try:
            r = subprocess.run(
                [csc, "/nologo", "/out:" + exe,
                 "/reference:" + os.path.join(
                     managed, "UnityEngine.CoreModule.dll"),
                 harness], capture_output=True, text=True)
            check("harness compiles", r.returncode == 0,
                  (r.stdout + r.stderr)[:400])
            if r.returncode == 0:
                r2 = subprocess.run([exe, dll, managed],
                                    capture_output=True, text=True)
                print(r2.stdout)
                if r2.stderr:
                    print("harness stderr:", r2.stderr[:800])
                check("harness pure logic", r2.returncode == 0
                      and "FAIL=0" in r2.stdout)
        finally:
            if copied:
                os.remove(harmony_dst)
    print("PASS=%d FAIL=%d" % (PASS, FAIL))
    return 0 if FAIL == 0 else 1

if __name__ == "__main__":
    sys.exit(main())
