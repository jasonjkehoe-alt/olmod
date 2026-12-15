"""Bolt/ring round 4 verifier (Dec 14 2026).

Hard gate: material colour neutral white on the DEPLOYED DLL code
path, inspected in IL by reflection (harness), not source grep.
Old live DLL d0450783 is the FAILING control (no NeutralBoltMats,
ApplyTint before ApplyVisual, HideStockMesh ContainsKey
early-return); player laser (blue poc set + LaserLookSound
ApplyD3BoltVisual) is the known-good control, same measurement.
Plus poc material census (all bolt colours + ring neutral, glass
guard), sidecar recipes, diff scope vs live.
"""
import argparse, hashlib, json, os, subprocess, sys, tempfile
fails = []
def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name +
          (" " + detail if detail else ""))
    if not cond: fails.append(name)

ap = argparse.ArgumentParser()
ap.add_argument("--root", default=r"D:\bolt-ring4-olmod-wt")
ap.add_argument("--dll", default=None)
ap.add_argument("--old-dll", default=r"C:\Program Files (x86)\Steam"
                r"\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
ap.add_argument("--poc", default=r"C:\ProgramData\Revival\Overload"
                r"\poc\windows\poc")
ap.add_argument("--base", default="live")
a = ap.parse_args()
dll = a.dll or os.path.join(a.root, "GameMod", "bin", "Release",
                            "GameMod.dll")
MANAGED = (r"C:\Program Files (x86)\Steam\steamapps\common"
           r"\Overload\Overload_Data\Managed")
HARMONY_DIR = os.path.join(a.root, "GameMod")

# ---------- 1. IL probe on new + old DLL ----------
def find_csc():
    for p in (r"C:\Program Files (x86)\Microsoft Visual Studio\2022"
              r"\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
              r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
              r"\csc.exe"):
        if os.path.exists(p): return p
    return None

def probe(dll_path, exe):
    out = subprocess.run([exe, dll_path, MANAGED, HARMONY_DIR],
                         capture_output=True, text=True)
    kv = {}
    for line in out.stdout.splitlines():
        if "=" in line:
            k, v = line.split("=", 1)
            kv[k.strip()] = v.strip()
    if out.returncode != 0:
        print("probe rc", out.returncode, out.stdout[-500:],
              out.stderr[-500:])
    return kv

csc = find_csc()
check("csc found", csc is not None, str(csc))
new = old = {}
if csc:
    exe = os.path.join(tempfile.gettempdir(),
                       "verify_bolt_ring_round4_harness.exe")
    src = os.path.join(a.root, "tools",
                       "verify_bolt_ring_round4_harness.cs")
    r = subprocess.run([csc, "/nologo", "/out:" + exe, src],
                       capture_output=True, text=True)
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-300:])
    if r.returncode == 0:
        new = probe(dll, exe)
        old = probe(a.old_dll, exe)
        print("NEW probe:", {k: new[k] for k in sorted(new)
                             if k != "PostfixCalls"})
        print("OLD probe:", {k: old[k] for k in sorted(old)
                             if k != "PostfixCalls"})

def white_assertion(kv):
    """The round-4 white/neutral assertion on a DLL's IL."""
    strs = kv.get("NeutralStrings", "")
    floats = kv.get("NeutralFloats", "")
    return (kv.get("HasNeutralBoltMats") == "True"
            and "_TintColor" in strs and "_Color" in strs
            and "_EmissionColor" in strs
            and "Material.SetColor" in kv.get("NeutralCalls", "")
            and "0.5" in floats.split(";")
            and "1" in floats.split(";")
            and "1.4" in floats.split(";")
            and "BotWeapons.NeutralBoltMats"
                in kv.get("ApplyBoltCalls", ""))

check("IL new DLL white/neutral assertion PASS",
      white_assertion(new))
check("IL FAILING CONTROL old DLL d0450783 white assertion FAILS",
      not white_assertion(old)
      and old.get("HasNeutralBoltMats") == "False",
      "old HasNeutralBoltMats=%s" % old.get("HasNeutralBoltMats"))
check("IL new ApplyBoltVisual returns Boolean (fail-open signal)",
      new.get("ApplyBoltVisualReturn") == "Boolean"
      and new.get("ApplyVisualReturn") == "Boolean",
      "%s/%s old=%s" % (new.get("ApplyBoltVisualReturn"),
                        new.get("ApplyVisualReturn"),
                        old.get("ApplyBoltVisualReturn")))
check("IL new log prints neutral tint + actual matColours",
      "tint=RGBA(1.000, 1.000, 1.000, 1.000)"
          in new.get("ApplyBoltStrings", "")
      and "matColours=" in new.get("ApplyBoltStrings", "")
      and "recipeTint=" in new.get("ApplyBoltStrings", ""))
check("IL FAILING CONTROL old log printed recipe tint only",
      "matColours=" not in old.get("ApplyBoltStrings", ""))
try:
    nv = int(new.get("PostfixLastApplyVisualOffset", "-1"))
    nt = int(new.get("PostfixLastApplyTintOffset", "-1"))
    ov = int(old.get("PostfixLastApplyVisualOffset", "-1"))
    ot = int(old.get("PostfixLastApplyTintOffset", "-1"))
except ValueError:
    nv = nt = ov = ot = -1
check("IL new Fire postfix ApplyVisual BEFORE ApplyTint",
      0 <= nv < nt, "visual@%d tint@%d" % (nv, nt))
check("IL FAILING CONTROL old postfix ApplyTint before visual",
      0 <= ot < ov, "tint@%d visual@%d" % (ot, ov))
check("IL new HideStockMesh re-hides (TryGetValue, no ContainsKey"
      " early-return, sets enabled)",
      "Dictionary`2.TryGetValue" in new.get("HideCalls", "")
      and "ContainsKey" not in new.get("HideCalls", "")
      and "Renderer.set_enabled" in new.get("HideCalls", ""),
      new.get("HideCalls", "")[:200])
check("IL FAILING CONTROL old HideStockMesh ContainsKey gate",
      "ContainsKey" in old.get("HideCalls", ""))
check("IL ring VisualMaterial neutral 0.5 grey + matTint log",
      "0.5" in new.get("VisualMatFloats", "").split(";")
      and "matTint=" in new.get("VisualMatStrings", "")
      and "trueTex=MicrowaveRing" in new.get("VisualMatStrings", ""))
check("IL CONTROL player laser ApplyD3BoltVisual sets no colour",
      new.get("HasPlayerControl") == "True"
      and "SetColor" not in new.get("PlayerCalls", ""),
      new.get("PlayerCalls", "")[:200])

# ---------- 2. Poc materials: control + bot sets + ring + glass --
import UnityPy
env = UnityPy.load(a.poc)
mats = {}
for obj in env.objects:
    if obj.type.name == "Material":
        try: d = obj.read()
        except Exception: continue
        mats[d.m_Name] = d
def cols(m):
    return dict((k, (v.r, v.g, v.b, v.a))
                for k, v in m.m_SavedProperties.m_Colors)
def floats(m): return dict(m.m_SavedProperties.m_Floats)
for colour in ("blue", "red", "green", "purple"):
    tag = "CONTROL" if colour == "blue" else "NEW"
    for i in (0, 2):
        m = mats.get("mat_laser_%s_%d" % (colour, i))
        check("%s mat_laser_%s_%d _TintColor neutral 0.5 grey"
              % (tag, colour, i),
              m is not None
              and cols(m).get("_TintColor") == (0.5, 0.5, 0.5, 1.0),
              str(cols(m).get("_TintColor")) if m else "missing")
    m = mats.get("mat_laser_%s_1" % colour)
    c = cols(m) if m else {}
    check("%s mat_laser_%s_1 _Color white, _EmissionColor 1.4 white"
          % (tag, colour),
          c.get("_Color") == (1.0, 1.0, 1.0, 1.0)
          and all(abs(v - 1.4) < 0.001
                  for v in c.get("_EmissionColor", (0, 0, 0))[:3]),
          str(c))
ring = mats.get("mat_microwave_ring")
check("NEW ring _TintColor neutral grey (0.5,0.5,0.5,0.4)",
      ring is not None and all(
          abs(x - y) < 0.001 for x, y in
          zip(cols(ring).get("_TintColor", ()), (0.5, 0.5, 0.5, 0.4))),
      str(cols(ring).get("_TintColor")) if ring else "missing")
glass = mats.get("mat_prop_lev0orbottube_13")
check("GLASS guard transparent recipe in poc",
      glass is not None and glass.m_CustomRenderQueue == 3000
      and "_ALPHABLEND_ON" in (glass.m_ShaderKeywords or "")
      and floats(glass).get("_Mode") == 3.0
      and floats(glass).get("_SrcBlend") == 5.0
      and floats(glass).get("_DstBlend") == 10.0
      and floats(glass).get("_ZWrite") == 0.0
      and abs(cols(glass)["_Color"][3] - 0.35) < 0.001,
      str(cols(glass).get("_Color")) if glass else "missing")

# ---------- 3. Sidecar recipes ----------
sc = json.load(open(r"C:\ProgramData\Revival\Overload"
                    r"\d3_sp_level01-sidecar.json"))
vis = []
def walk(o):
    if isinstance(o, dict):
        if o.get("kind") in ("bolt", "planar_ring"):
            vis.append(o)
        for v in o.values(): walk(v)
    elif isinstance(o, list):
        for v in o: walk(v)
walk(sc.get("bot_weapons", []))
bolts = [v for v in vis if v["kind"] == "bolt"]
rings = [v for v in vis if v["kind"] == "planar_ring"]
check("SIDECAR bolts hide_stock_mesh, colours red/green/purple",
      bolts and all(v.get("hide_stock_mesh") for v in bolts)
      and {tuple(v["color"]) for v in bolts}
          >= {(1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (1.0, 0.0, 1.0)},
      str(sorted({tuple(v["color"]) for v in bolts})))
check("SIDECAR rings hide_stock_mesh diameter 0.8 alpha 0.8",
      rings and all(v.get("hide_stock_mesh")
                    and v["diameter_m"] == 0.8
                    and v["alpha"] == 0.8 for v in rings))

# ---------- 4. Diff scope + hashes ----------
out = subprocess.run(["git", "-C", a.root, "diff", "--name-only",
                      a.base], capture_output=True,
                     text=True).stdout.split()
out += subprocess.run(["git", "-C", a.root, "diff", "--name-only",
                       "--cached"], capture_output=True,
                      text=True).stdout.split()
allowed = {"GameMod/BotWeapons.cs",
           "tools/verify_bolt_ring_round4.py",
           "tools/verify_bolt_ring_round4_harness.cs"}
check("SRC diff scope confined (player laser/microwave, "
      "afterburner, trapdoor, consoles, glass untouched)",
      set(out) <= allowed, str(sorted(set(out))))
bw = open(os.path.join(a.root, "GameMod", "BotWeapons.cs"),
          encoding="utf-8").read()
check("SRC trails suppression retained",
      "SuppressTrails(__instance)" in bw)
for label, p in (("DLL", dll), ("OLD DLL", a.old_dll),
                 ("POC", a.poc)):
    if os.path.exists(p):
        data = open(p, "rb").read()
        print(label, "sha256", hashlib.sha256(data).hexdigest(),
              len(data), p)
print("FAILURES:", fails if fails else "none")
sys.exit(1 if fails else 0)
