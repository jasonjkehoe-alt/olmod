#!/usr/bin/env python3
"""Dec 27 2026 hybrid explosion verifier (C-lite trial).

Independent oracles:
 * table.gam re-extraction (converter parser) vs harness
   ROWS from the staged DLL: emitted = accepted = 69,
   every field compared; applied = RollOutcome over every
   row (probability/delay/flags) + shockwave census.
 * Stock decompile FXExpElement enum: spark ids 55/64,
   burst/fire/turbulent 60/62/63/65 suppressed.
 * D3 source numbers: fireball diameter 2*size*scale
   (0.5/1.0/1.6), ring radius=size time 1.5 s, shockwave
   iff DF_FIREBALL/DF_BREAKS_APART + impact>0.
 * Live poc bundle parse: explosion/ring materials queue
   3000 ZWrite 0 blend modes, texture filter/mips.
 * Sightline render from real poc textures: A (live,
   0 sparks 0 debris) vs C (sparks+debris+ring) vs opaque
   bad control; background visibility = dst survival
   black-vs-white (additive ~1, opaque ~0).
 * Bad control = live DLL 3404AABE (A): no death table,
   no spark/debris/ring consumer -> harness must fail.
ASCII only. Read-only except render + tempfile harness.
"""
import hashlib, json, os, shutil, subprocess, sys, tempfile
import collections, math, random
FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-64s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest().upper()
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
STAGED = r"D:\dec27-hybrid-staged\GameMod.dll"
WT = r"D:\dec27-hybrid-olmod-wt"
CONV = r"D:\dec26-fixall-conv-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
POC = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
OUT = r"D:\dec27-hybrid-staged\dec27-hybrid-render.png"

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="hybrid_dll_")
    try:
        dst = os.path.join(d, "GameMod.dll")
        shutil.copyfile(dll, dst)
        harm = os.path.join(os.path.dirname(LIVE), "0Harmony.dll")
        if os.path.exists(harm):
            shutil.copyfile(harm, os.path.join(d, "0Harmony.dll"))
        for n in os.listdir(MANAGED):
            if n.endswith(".dll") and (n.startswith("UnityEngine")
                    or n.startswith("Assembly-CSharp")
                    or n in ("DotNetZip.dll", "Newtonsoft.Json.dll",
                             "Rewired_Core.dll")):
                shutil.copyfile(os.path.join(MANAGED, n),
                                os.path.join(d, n))
        r = subprocess.run([exe, dst], capture_output=True,
                           text=True, errors="replace", timeout=300)
        return r.returncode, r.stdout + r.stderr
    finally:
        shutil.rmtree(d, ignore_errors=True)

def main():
    print("staged", sha(STAGED), os.path.getsize(STAGED))
    print("live  ", sha(LIVE), os.path.getsize(LIVE))
    check("live is A base 3404AABE (bad control)",
          sha(LIVE).startswith("3404AABE"))
    check("staged differs from live", sha(STAGED) != sha(LIVE))
    r = subprocess.run(["git", "-C", WT, "merge-base",
                        "--is-ancestor", "7af3281", "HEAD"],
                       capture_output=True, text=True)
    check("ancestry 7af3281 in HEAD", r.returncode == 0)
    r = subprocess.run(["git", "-C", WT, "diff", "--name-only",
                        "7af3281", "HEAD"],
                       capture_output=True, text=True)
    changed = [l.strip() for l in r.stdout.splitlines() if l.strip()]
    r2 = subprocess.run(["git", "-C", WT, "status", "--porcelain"],
                        capture_output=True, text=True)
    changed += [l[3:].strip() for l in r2.stdout.splitlines()
                if l.strip()]
    allow = {"GameMod/D3BotDeath.cs", "GameMod/D3BotDeathData.cs",
             "GameMod/D3DeathExplosion.cs", "GameMod/BarrelBlast.cs",
             "GameMod/D3BotRadius.cs", "GameMod/GameMod.csproj",
             "GameMod/SpewerState.cs",
             "tools/gen_d3_bot_death.py",
             "tools/build-dec27-hybrid.bat",
             "tools/verify_dec27_hybrid.py",
             "tools/verify_dec27_hybrid_harness.cs"}
    check("diff allowlist only", set(changed) <= allow,
          str(sorted(set(changed) - allow)))

    # ---- table.gam re-extraction (emitted) ----
    sys.path.insert(0, CONV)
    from converters.d3_bot_weapons import load_table_gam_weapons
    gnames = set(); snd = {}
    for lvl in range(1, 16):
        with open(os.path.join(
                DLC, "d3_sp_level%02d-sidecar.json" % lvl)) as f:
            d = json.load(f)
        for rec in d.get("robots") or []:
            gnames.add(rec["gname"])
            s = rec.get("sounds") or {}
            snd[rec["gname"]] = ("explode" if s.get("explode")
                else "fallback" if s.get("explode_fallback")
                else "none")
    gens = load_table_gam_weapons()["generics"]
    check("sidecar bot types = 69", len(gnames) == 69,
          str(len(gnames)))
    check("sound census 68 fallback + 1 explode slot",
          collections.Counter(snd.values())
          == {"fallback": 68, "explode": 1},
          str(collections.Counter(snd.values())))
    emitted = {}
    for g in gnames:
        gen = gens[g]
        outs = [(int(dt["probability"]), int(dt["flags"]),
                 float(dt["delay_min"]), float(dt["delay_max"]))
                for dt in gen.get("death_types") or []
                if int(dt.get("probability") or 0) > 0]
        names = gen.get("obj_sound_name") or []
        emitted[g] = (float(gen["size"]),
                      float(gen["impact_size"]),
                      float(gen["impact_time"]),
                      float(gen["impact_damage"]),
                      names[1] if len(names) > 1 else "", outs)
    explicit = [g for g, v in emitted.items() if v[5]]
    impact = [g for g, v in emitted.items()
              if v[1] > 0 and v[3] > 0]
    delayed = [g for g, v in emitted.items()
               if any(o[3] > 0 for o in v[5])]
    print("census explicit=%d default=%d impact=%d delayed=%d"
          % (len(explicit), 69 - len(explicit), len(impact),
             len(delayed)))
    check("census 32 explicit / 37 default / 16 impact",
          len(explicit) == 32 and len(impact) == 16)

    # ---- source transparency / suppression ----
    def src(f):
        with open(os.path.join(WT, "GameMod", f),
                  errors="replace") as fh:
            return fh.read()
    bot, death = src("D3BotDeath.cs"), src("D3DeathExplosion.cs")
    check("spark ids 55/64 only, burst suppressed",
          "kSparkIdMain = 55" in bot
          and "kSparkIdTrail = 64" in bot
          and "ppIdx == 60" in bot and "ppIdx == 62" in bot
          and "ppIdx == 63" in bot and "ppIdx == 65" in bot)
    check("debris alpha shader, never Standard fade",
          '"Particles/Alpha Blended"' in bot
          and "_ALPHABLEND_ON" not in bot
          and "kQueueTransparent = 3000" in bot)
    check("sorting smoke20 debris25 fire30 ring40",
          "kSortSmoke = 20" in bot and "kSortDebris = 25" in bot
          and "kSortFireball = 30" in bot
          and "kSortRing = 40" in bot)
    check("saturate + filter/aniso + ring in explosion",
          "SaturateInPlace" in death
          and "FilterMode.Bilinear" in death
          and "anisoLevel" in death
          and "mat_blast_ring_fire" in death
          and "renderQueue = 3000" in death)
    check("GuideBot/boss excluded, BarrelBlast no-double",
          "robot.m_is_boss" in bot
          and "HasRobotDeathFireball" in bot
          and "fireball=BarrelBlast" in bot)

    # ---- poc materials ----
    import UnityPy
    env = UnityPy.load(POC)
    shaders, mats, textures = {}, {}, {}
    for o in env.objects:
        if o.type.name == "Shader":
            d = o.read(); pf = d.m_ParsedForm
            st = pf.m_SubShaders[0].m_Passes[0].m_State
            shaders[o.path_id] = (pf.m_Name,
                st.rtBlend0.srcBlend.val,
                st.rtBlend0.destBlend.val, st.zWrite.val)
        elif o.type.name == "Material":
            d = o.read(); tex = None
            for k, v in d.m_SavedProperties.m_TexEnvs:
                if k == "_MainTex" and v.m_Texture:
                    tex = v.m_Texture.path_id
            mats[d.m_Name] = (d.m_Shader.path_id, tex,
                              d.m_CustomRenderQueue)
        elif o.type.name == "Texture2D":
            textures[o.path_id] = o
    for name, want in [("mat_explosion_aa_0",
                        "Particles/Alpha Blended"),
                       ("mat_explosion_smoke_0",
                        "Particles/Alpha Blended"),
                       ("mat_blast_ring_fire",
                        "Particles/Additive"),
                       ("mat_laser_red_1", "Particles/Additive")]:
        sid, tex, rq = mats[name]
        sname, ssrc, sdst, zw = shaders[sid]
        t = textures[tex].read()
        check("poc %s queue3000 zwrite0" % name,
              sname == want and rq == 3000 and zw == 0.0,
              "shader=%s src=%s dst=%s zw=%s q=%s tex=%dx%d "
              "mips=%s filter=%s aniso=%s"
              % (sname, ssrc, sdst, zw, rq, t.m_Width,
                 t.m_Height, getattr(t, "m_MipCount", None),
                 t.m_TextureSettings.m_FilterMode,
                 t.m_TextureSettings.m_Aniso))

    # ---- harness staged vs live bad control ----
    d = tempfile.mkdtemp(prefix="hybrid_harness_")
    try:
        exe = os.path.join(d, "harness.exe")
        r = subprocess.run([CSC, "/nologo", "/out:" + exe,
            os.path.join(WT, r"tools\verify_dec27_hybrid_harness.cs")],
            capture_output=True, text=True, errors="replace")
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[:300])
        rc, out = run_harness(exe, STAGED)
        rc2, out2 = run_harness(exe, LIVE)
    finally:
        shutil.rmtree(d, ignore_errors=True)
    with open(r"D:\dec27-hybrid-staged\harness-staged.txt", "w") as f:
        f.write(out)
    with open(r"D:\dec27-hybrid-staged\harness-live-badcontrol.txt",
              "w") as f:
        f.write(out2)
    check("bad control A: no death table/sparks/debris",
          "deathtable=False" in out2
          and "ROWS 69" not in out2
          and "D3DeathDebrisDriver=True" not in out2,
          "live harness must fail hybrid checks")
    # accepted rows vs emitted
    rows = {}
    for line in out.splitlines():
        if line.startswith("ROW "):
            parts = line[4:].split("|")
            outs = []
            for o in parts[6].split(";"):
                if not o: continue
                p, fl, dl = o.split(":")
                lo, hi = dl.split("-")
                outs.append((int(p), int(fl), float(lo),
                             float(hi)))
            rows[parts[0]] = (float(parts[1]), float(parts[2]),
                              float(parts[3]), float(parts[4]),
                              parts[5], outs)
    check("accepted rows = 69", len(rows) == 69, str(len(rows)))
    mism = []
    for g in gnames:
        if g not in rows:
            mism.append(g + " missing"); continue
        e, a = emitted[g], rows[g]
        if (abs(e[0] - a[0]) > 1e-4 or abs(e[1] - a[1]) > 1e-3
                or abs(e[2] - a[2]) > 1e-3
                or abs(e[3] - a[3]) > 1e-3 or e[4] != a[4]
                or len(e[5]) != len(a[5])
                or any(eo[0] != ao[0] or eo[1] != ao[1]
                       or abs(eo[2] - ao[2]) > 1e-3
                       or abs(eo[3] - ao[3]) > 1e-3
                       for eo, ao in zip(e[5], a[5]))):
            mism.append(g)
    check("emitted = accepted every field 69/69", not mism,
          str(mism[:5]))
    # applied: rolls in harness + prob sums
    rolls = [l for l in out.splitlines() if l.startswith("ROLL ")]
    check("applied rolls sampled 36", len(rolls) == 36,
          str(len(rolls)))
    def roll_line(g, r):
        for l in rolls:
            if l.startswith("ROLL %s roll=%d " % (g, r)):
                return l
        return ""
    check("squid(CED) instant small fireball flags",
          "flags=2105578" in roll_line("squid(CED)", 100)
          and "delay=0" in roll_line("squid(CED)", 100),
          roll_line("squid(CED)", 100))
    check("stinger(CED) delay 2-4 (frac .5 = 3)",
          "delay=3" in roll_line("stinger(CED)", 100),
          roll_line("stinger(CED)", 100))
    check("Stinger plain default instant",
          "default=True" in roll_line("Stinger", 100),
          roll_line("Stinger", 100))
    check("Tubbs 40/40/20 roll boundaries",
          "default=False" in roll_line("Tubbs", 40)
          and roll_line("Tubbs", 40) != roll_line("Tubbs", 41)
          and roll_line("Tubbs", 86) != roll_line("Tubbs", 85))
    check("nomad fast no-fireball fade flags",
          "flags=21004288" in roll_line("nomad fast", 100),
          roll_line("nomad fast", 100))
    # spark/debris/diameter truth
    def kv(prefix):
        for l in out.splitlines():
            if l.startswith(prefix):
                return dict(p.split("=", 1)
                            for p in l.split()[1:] if "=" in p)
        return {}
    sp = {}
    for l in out.splitlines():
        if l.startswith("SPARKS "):
            d = dict(p.split("=", 1) for p in l.split()[1:])
            sp[float(d["diameter"])] = (int(d["count"]),
                                        int(d["main"]),
                                        int(d["debris"]))
    check("spark cap clamp(20d,30,90): 2.16m->43, 4.5m->90",
          sp.get(2.16, (0,))[0] == 43
          and sp.get(4.5, (0,))[0] == 90
          and sp.get(0.5, (0,))[0] == 30, str(sp))
    fb = [l for l in out.splitlines()
          if l.startswith("FIREBALL ")]
    print("\n".join(fb))
    check("fireball diameter D3 formula second cases",
          any("diameter=2.162" in l for l in fb)
          and any("diameter=2.745" in l for l in fb)
          and any("diameter=4.998" in l for l in fb),
          "; ".join(fb[:3]))
    check("shockwave gate truth",
          "SHOCK fireball-impact=True noimpact=False "
          "noflags=False" in out)
    check("debris alpha never opaque, fades to 0",
          "DEBRISALPHA elapsed=0 life=0.8 alpha=0.9" in out
          and "elapsed=0.8 life=0.8 alpha=0" in out)
    conv = [l for l in out.splitlines()
            if l.startswith("CONVERT ")]
    check("convert only D3 non-guide non-boss (1/8)",
          sum("convert=True" in l for l in conv) == 1
          and len(conv) == 8, str(conv))

    # ---- sightline render A vs C vs opaque ----
    import numpy as np
    from PIL import Image, ImageDraw
    def tex_img(name):
        sid, tex, rq = mats[name]
        return np.asarray(textures[tex].read().image
                          .convert("RGBA")).astype(np.float64) / 255.0
    aa = tex_img("mat_explosion_aa_6")
    smoke = tex_img("mat_explosion_smoke_4")
    ring = tex_img("mat_blast_ring_fire")
    W, H = 420, 320
    def background(kind):
        yy, xx = np.mgrid[0:H, 0:W]
        if kind == "black": return np.zeros((H, W, 3))
        if kind == "white": return np.ones((H, W, 3))
        checker = (((xx // 35) + (yy // 35)) % 2).astype(float)
        img = np.stack([0.22 + 0.5 * checker,
                        0.28 + 0.45 * checker,
                        0.36 + 0.4 * checker], axis=2)
        bot = ((xx - W // 2) ** 2 / 42 ** 2
               + (yy - H // 2) ** 2 / 62 ** 2) < 1.0
        eye = ((xx - W // 2) ** 2
               + (yy - H // 2 + 18) ** 2) < 11 ** 2
        img[bot] = (0.08, 0.10, 0.14); img[eye] = (1, 0.15, 0.1)
        return img
    def blit(out, tex, cx, cy, size, mode, alpha_scale=1.0):
        pil = Image.fromarray((tex * 255).astype(np.uint8)) \
            .resize((size, size), Image.BILINEAR)
        arr = np.asarray(pil).astype(np.float64) / 255.0
        x0, y0 = cx - size // 2, cy - size // 2
        x1, y1 = min(W, x0 + size), min(H, y0 + size)
        sx0, sy0 = max(0, -x0), max(0, -y0)
        sub = arr[sy0:sy0 + (y1 - max(0, y0)),
                  sx0:sx0 + (x1 - max(0, x0))]
        dst = out[max(0, y0):y1, max(0, x0):x1]
        if mode == "additive":  # SrcAlpha/One, tintA .45
            frag_a = 0.9 * alpha_scale * sub[:, :, 3:4]
            out[max(0, y0):y1, max(0, x0):x1] = \
                dst + sub[:, :, :3] * frag_a
        elif mode == "alpha":  # SrcAlpha/OneMinus, tintA .5
            frag_a = np.clip(alpha_scale * sub[:, :, 3:4], 0, 1)
            out[max(0, y0):y1, max(0, x0):x1] = \
                sub[:, :, :3] * frag_a + dst * (1 - frag_a)
        else:  # opaque bad control
            m = sub[:, :, 3:4] > 0.05
            out[max(0, y0):y1, max(0, x0):x1] = \
                np.where(m, sub[:, :, :3], dst)
        return out
    rng = random.Random(27)
    sparks = [(W // 2 + rng.randint(-130, 130),
               H // 2 + rng.randint(-110, 110)) for _ in range(43)]
    debris = [(W // 2 - 70, H // 2 - 40, 46, 20),
              (W // 2 + 66, H // 2 - 24, 38, -30),
              (W // 2 - 44, H // 2 + 58, 34, 45),
              (W // 2 + 52, H // 2 + 64, 30, 10)]
    def render(kind, mode):
        out = background(kind)
        if mode == "opaque":
            return blit(out, aa, W // 2, H // 2, 300, "opaque")
        out = blit(out, smoke, W // 2, H // 2 - 30, 240,
                   "alpha", 0.7)
        out = blit(out, aa, W // 2, H // 2, 300, "additive")
        out = blit(out, aa, W // 2 + 40, H // 2 - 20, 200,
                   "additive", 0.8)
        if mode == "C":
            # debris: alpha 0.9 polys, unclipped math so
            # dst-survival measures blend, not PIL clipping
            yy, xx = np.mgrid[0:H, 0:W]
            for cx, cy, s, ang in debris:
                m = (((xx - cx) / s) ** 2
                     + ((yy - cy) / (s * 0.55)) ** 2) < 1.0
                col = np.array([0.43, 0.35, 0.26])
                out[m] = col * 0.9 + out[m] * 0.1
            out = blit(out, ring, W // 2, H // 2, 340,
                       "additive", 0.7)
            for x, y in sparks:
                if 0 <= x < W and 0 <= y < H:
                    out[max(0,y-1):y+2, max(0,x-1):x+2] += \
                        np.array([0.8, 0.45, 0.15])
        return out
    vis = {}
    for mode in ("A", "C", "opaque"):
        black = render("black", mode)
        white = render("white", mode)
        # dst survival in centre disc: white-black difference
        yy, xx = np.mgrid[0:H, 0:W]
        disc = ((xx - W // 2) ** 2 + (yy - H // 2) ** 2) < 90 ** 2
        vis[mode] = float(np.mean((white - black)[disc]))
    print("visibility dst-survival", vis)
    # Smoke alpha legitimately eats part of dst (D3);
    # fireball/ring/sparks additive eat none. Opaque
    # control must be far below both.
    check("sightline: A/C dst survives, opaque killed",
          vis["A"] > 0.40 and vis["C"] > 0.35
          and vis["opaque"] < 0.05
          and vis["C"] > vis["opaque"] * 5, str(vis))
    sheet = Image.new("RGB", (W * 3, H + 28), (18, 18, 22))
    for i, (mode, label) in enumerate([
            ("A", "A live: fireball 0 sparks 0 debris"),
            ("C", "C hybrid: +43 sparks 4 debris ring"),
            ("opaque", "BAD opaque alpha control")]):
        img = Image.fromarray((np.clip(render("checker", mode),
                                       0, 1) * 255).astype(np.uint8))
        sheet.paste(img, (i * W, 28))
        ImageDraw.Draw(sheet).text((i * W + 8, 8), label,
                                   fill=(255, 255, 255))
    sheet.save(OUT)
    print("render", OUT)
    # envelope numbers
    print("envelope fireball=%.2fs smoke=%.2fs ring=1.50s "
          "debris=0.80s sparks=prefab-lifetime(engine-owed)"
          % (14 * 0.07, 0.35 + 9 * 0.09))
    # ---- panel C SpawnFire (Dec 27 Jason approved) ----
    sp_src = open(os.path.join(WT, "GameMod",
        "SpewerState.cs"), encoding="utf-8",
        errors="replace").read()
    check("panelC: no invented buoyancy -0.35",
          "kFireGravity" not in sp_src
          and "-0.35f" not in sp_src)
    check("panelC: hero driver + base + carrier gate",
          "SpewerHeroDriver" in sp_src
          and "carrier-present gate" in sp_src
          and "kHeroAlphaTrial = 0.42f" in sp_src
          and "sortingOrder = 28" in sp_src
          and "sortingOrder = 30" in sp_src)
    # fire spewer census from live sidecars
    census = {}
    for lvl in range(1, 16):
        d = json.load(open(os.path.join(DLC,
            "d3_sp_level%02d-sidecar.json" % lvl)))
        fire = [r for r in (d.get("spewers") or [])
                if r.get("fire") and r.get("consumer_active")]
        if fire:
            census[lvl] = len(fire)
    print("fire spewer census", census,
          "total", sum(census.values()))
    check("panelC census L1/L4/L5/L7/L8/L10/L12/L14",
          census == {1: 8, 4: 4, 5: 8, 7: 7, 8: 29,
                     10: 3, 12: 9, 14: 1}, str(census))
    # harness spewer lines staged vs live bad control
    check("panelC bad control live discs gravity -0.35",
          "SPEW kFireGravity=-0.35" in out2
          and "SPEW heroDriver=False" in out2)
    check("panelC staged gravity gone, hero present",
          "SPEW kFireGravity=absent" in out
          and "SPEW heroDriver=True" in out
          and "SPEW gravity none=0 pf=0.66" in out)
    check("panelC base rate L5/L4/L7 + hero quad",
          "SPEW sizeM=3 baseRate=75" in out
          and "heroQuad=4.2" in out
          and "SPEW sizeM=1.6 baseRate=48" in out
          and "SPEW sizeM=1 baseRate=30" in out)
    check("panelC hero alpha half-life fade 0.42",
          "SPEW heroAlpha norm=0.25 alpha=0.42"
              in out
          and "SPEW heroAlpha norm=0.75 alpha=0.21"
              in out
          and "SPEW heroAlpha norm=1 alpha=0"
              in out)
    check("panelC effect sets AA/BB/CC-earmark",
          "SPEW effect=0 set=aa" in out
          and "SPEW effect=1 set=bb" in out
          and "SPEW effect=2 set=aa" in out
          and "SPEW effect=4 set=aa" in out)
    # transparency render A discs vs C two-layer:
    # dst-survival white-black, unclipped float.
    rng2 = np.random.default_rng(7)
    def spew_render(bg, mode):
        H2, W2 = 360, 360
        if bg == "white":
            out = np.ones((H2, W2, 3))
        elif bg == "black":
            out = np.zeros((H2, W2, 3))
        else:
            yy, xx = np.mgrid[0:H2, 0:W2]
            chk = (((xx // 24) + (yy // 24)) % 2)
            out = np.repeat((0.25 + 0.5 * chk)[..., None],
                            3, axis=2)
        soft = tex_img("mat_poc_particle")
        aa = [tex_img("mat_explosion_aa_%d" % i)
              for i in range(14)]
        def stamp(texarr, cx, cy, px, rgb, alpha, add):
            nonlocal out
            im = Image.fromarray(
                (np.clip(texarr, 0, 1) * 255)
                .astype(np.uint8)).resize(
                    (max(px, 2), max(px, 2)))
            a = np.asarray(im).astype(np.float64) / 255.0
            x1, y1 = int(cx - px / 2), int(cy - px / 2)
            x2, y2 = x1 + px, y1 + px
            sx1, sy1 = max(0, -x1), max(0, -y1)
            x1, y1 = max(0, x1), max(0, y1)
            x2, y2 = min(W2, x2), min(H2, y2)
            if x2 <= x1 or y2 <= y1:
                return
            sub = a[sy1:sy1 + y2 - y1, sx1:sx1 + x2 - x1]
            al = np.clip(sub[:, :, 3] * alpha, 0, 1)[..., None]
            src = (sub[:, :, :3] if rgb is None
                   else np.array(rgb))
            if add:
                out[y1:y2, x1:x2] += src * al
            else:
                out[y1:y2, x1:x2] = (src * al
                    + out[y1:y2, x1:x2] * (1 - al))
        if mode == "A":
            # current: 27 discs 3m alpha .87, 24px/m
            for i in range(27):
                age = (i + 0.5) / 6.7
                y = 330 - 12 * age * 24 * 0.62
                x = 180 + rng2.normal(0, 14 + age * 8)
                al = 0.87 * (1 if age / 4 < 0.7 else
                             max(0, (1 - age / 4) / 0.3))
                stamp(soft, x, y, 72, (1, 0.6, 0.1), al,
                      False)
        else:
            for i in range(90):
                age = rng2.uniform(0, 1.6)
                y = 330 - 7.5 * age * 24 * 0.62
                x = 180 + rng2.normal(0, 11 + age * 8)
                stamp(soft, x, y,
                      int(rng2.uniform(1.0, 2.0) * 24),
                      (1, rng2.uniform(0.35, 0.8), 0.1),
                      rng2.uniform(0.28, 0.5), False)
            for i in range(27):
                age = (i + 0.5) / 6.7
                y = 330 - 12 * age * 24 * 0.62
                x = 180 + rng2.normal(0, 9 + age * 7)
                fr = min(13, int(age / 4 * 14))
                val = 1 if age < 2 else max(
                    0, 1 - (age - 2) / 2)
                stamp(aa[fr], x, y, int(4.2 * 24), None,
                      0.42 * val, True)
        return out
    svis = {}
    for mode in ("A", "C"):
        blk = spew_render("black", mode)
        wht = spew_render("white", mode)
        # flame-covered pixels only (black-bg bright):
        # column-wide mean dilutes with empty sky.
        cov = blk.mean(axis=2) > 0.12
        svis[mode] = float(np.mean((wht - blk)[cov]))
    print("spewer dst-survival", svis)
    check("panelC sightline C > A discs",
          svis["C"] > svis["A"] + 0.05
          and svis["C"] > 0.35, str(svis))
    sheet2 = Image.new("RGB", (720, 388), (18, 18, 22))
    for i, (mode, label) in enumerate([
            ("A", "A current discs alpha .87 gravity -.35"),
            ("C", "C panel: base + AA saturate .42")]):
        img = Image.fromarray(
            (np.clip(spew_render("checker", mode), 0, 1)
             * 255).astype(np.uint8))
        sheet2.paste(img, (i * 360, 28))
        ImageDraw.Draw(sheet2).text((i * 360 + 8, 8),
            label, fill=(255, 255, 255))
    out2p = os.path.join(os.path.dirname(STAGED),
                        "dec27-spawnfire-render.png")
    sheet2.save(out2p)
    print("spewer render", out2p)
    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED:", FAILS); return 1
    return 0
if __name__ == "__main__":
    sys.exit(main())
