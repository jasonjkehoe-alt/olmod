"""L1 visual fixes verifier (Dec 14 2026 evening).

Controls first: live DLL is the failing control (bolt visual via
TintClone, no BoltTintClone/emissionGain), poc bolt materials are
re-measured from the deployed bundle (additive star/blob shaped
texture, body blue emission map) -- the exact inputs the old
TintClone mishandled. Ring control: Sprites/Default + RingProfile
transparent centre unchanged (ring material was never the opaque
part; the bolt additive quads were).
"""
import argparse, hashlib, os, re, subprocess, sys
fails=[]
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ")+name+(" "+detail if detail else ""))
    if not cond: fails.append(name)
ap=argparse.ArgumentParser()
ap.add_argument("--root", default=r"D:\l1-visual-fixes-olmod-wt")
ap.add_argument("--dll", default=None)
ap.add_argument("--live-dll", default=r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
ap.add_argument("--poc", default=r"C:\ProgramData\Revival\Overload\poc\windows\poc")
ap.add_argument("--base", default="live")
a=ap.parse_args()
dll=a.dll or os.path.join(a.root,"GameMod","bin","Release","GameMod.dll")
def src(f): return open(os.path.join(a.root,"GameMod",f),encoding="utf-8").read()
bw,ab,td=src("BotWeapons.cs"),src("AfterburnerPickup.cs"),src("TrapdoorMotion.cs")

# --- poc control measurements (independent of fix logic) ---
import UnityPy
env=UnityPy.load(a.poc); mats={}; texs={}
for obj in env.objects:
    if obj.type.name in ("Material","Texture2D"):
        try: d=obj.read()
        except Exception: continue
        if obj.type.name=="Material": mats[d.m_Name]=d
        else: texs[d.m_Name]=d
for n in ("mat_laser_blue_0","mat_laser_blue_2"):
    m=mats.get(n); cols=dict((k,(v.r,v.g,v.b,v.a)) for k,v in m.m_SavedProperties.m_Colors)
    tex=dict((k,v.m_Texture.m_PathID) for k,v in m.m_SavedProperties.m_TexEnvs)
    check(n+" additive-shaped control", cols.get("_TintColor")==(0.5,0.5,0.5,1.0) and tex.get("_MainTex",0)!=0, str(cols))
m=mats["mat_laser_blue_1"]
cols=dict((k,(v.r,v.g,v.b,v.a)) for k,v in m.m_SavedProperties.m_Colors)
tex=dict((k,v.m_Texture.m_PathID) for k,v in m.m_SavedProperties.m_TexEnvs)
check("body blue emission-map control", tex.get("_EmissionMap",0)!=0 and tex.get("_MainTex")==tex.get("_EmissionMap")
      and abs(cols["_EmissionColor"][0]-1.4)<0.01, str(cols.get("_EmissionColor")))
blob=texs["BlueLaserBlob"].image.convert("RGBA"); w,h=blob.size
check("blob texture alpha shape control", blob.getpixel((0,0))[3]==0 and blob.getpixel((w//2,h//2))[0]>200,
      "corner=%s centre=%s"%(blob.getpixel((0,0)),blob.getpixel((w//2,h//2))))

# --- bolt fix source ---
body=re.search(r"private static Material BoltTintClone.*?\n        private static void ApplyTint",bw,re.S)
check("BoltTintClone exists", body is not None)
b=body.group(0) if body else ""
add=b.split("else")[0]
check("additive branch keeps _MainTex", 'SetTexture("_MainTex", null)' not in add and '"Additive"' in b)
check("body branch drops blue emission map", 'SetTexture("_EmissionMap", null)' in b)
gain=re.search(r"kBoltEmissionGain = ([0-9.]+)f",bw)
check("HDR emission gain >=2", gain is not None and float(gain.group(1))>=2.0, gain.group(1) if gain else "")
check("ApplyBoltVisual uses BoltTintClone", "BoltTintClone(s_boltMats[i], tint)" in bw
      and re.search(r"(?<!Bolt)TintClone\(s_boltMats", bw) is None)
check("trails still suppressed", "SuppressTrails(__instance)" in bw and "m_trail_effect_pe" in bw)
check("ring material/profile unchanged control", 'Shader.Find("Sprites/Default")' in bw
      and "if (r < 0.52f)" in bw and "alpha = 0f;" in bw)
check("bolt assets load at latch retained", "bolt assets loaded" in bw and "LoadBoltAssets" in bw)

# --- afterburner 2x ---
sc=re.search(r"kVisualScale = ([0-9.]+)f",ab)
check("afterburner visual scale 2x", sc is not None and float(sc.group(1))==2.0
      and "Vector3.one * kVisualScale" in ab)
check("afterburner spin/light/graft retained", "SpinDegreesPerSecond" in ab
      and "visual grafted" in ab and "PreloadVisualAssets" in ab or "poc afterburner visual" in ab)

# --- trapdoor hand tables, sounds kept, keyframe player intact ---
check("trapdoor does not bind keyframes", "motion.Keyframes = null;" in td
      and "KeyframePlayer.IsPlayable(kf)" not in td)
check("trapdoor hand bounce tables intact", "0f, 90f, 79f, 90f, 85f, 90f" in td
      and "90f, 85f, 90f, 79f, 90f, 0f" in td)
check("trapdoor sounds retained", "PlayDoorRecordSound" in td)
kf=src("KeyframePlayer.cs")
check("keyframe player stays for other carriers", "class KeyframePlayer" in kf and "IsPlayable" in kf)

# --- DLL markers + live failing control ---
def dll_bytes(p): return open(p,'rb').read()
new=dll_bytes(dll)
for marker in (b"BoltTintClone",b"additiveTex=kept",b"emissionGain=",b"ApplyBoltVisual",
               b"SuppressTrails",b"bolt assets loaded",b"mesh_laser_blue",
               b"visual grafted",b"visualScale=",b"D3Keyframes"):
    check("new DLL marker "+marker.decode(),
          marker in new or marker.decode().encode("utf-16le") in new)
live=dll_bytes(a.live_dll)
check("live DLL failing control (no BoltTintClone)", b"BoltTintClone" not in live
      and "additiveTex=kept".encode("utf-16le") not in live and b"ApplyBoltVisual" in live,
      hashlib.sha256(live).hexdigest()[:12])
# glass guard regression: orbottube glass material stays transparent in poc
gm=[m for n,m in mats.items() if "orbottube" in n.lower()]
gcols=[dict((k,(v.r,v.g,v.b,v.a)) for k,v in m.m_SavedProperties.m_Colors) for m in gm]
gfloats=[dict(m.m_SavedProperties.m_Floats) for m in gm]
check("glass guard: orbottube glass transparent in poc",
      any(abs(c.get("_Color",(0,0,0,1))[3]-0.35)<0.02 for c in gcols)
      and any(f.get("_Mode")==3.0 for f in gfloats),
      str([(c.get("_Color"),f.get("_Mode")) for c,f in zip(gcols,gfloats)]))

# --- diff scope vs base ---
out=subprocess.run(["git","-C",a.root,"diff","--name-only",a.base],capture_output=True,text=True).stdout.split()
allowed={"GameMod/BotWeapons.cs","GameMod/AfterburnerPickup.cs","GameMod/TrapdoorMotion.cs",
         "tools/verify_l1_visual_fixes.py"}
check("diff scope confined", set(out)<=allowed, ",".join(out))
print("FAILURES:", fails if fails else "none")
sys.exit(1 if fails else 0)
