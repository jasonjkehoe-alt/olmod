#!/usr/bin/env python3
"""Verify Dec 21 HUD weapon-image fix (laser/concussion invisible).

Usage:
  verify_hud_weapon_images_2026_12_21.py [dll] [repo_root]

Defaults: dll = <repo>/GameMod/bin/Release/GameMod.dll,
repo_root = parent of this script's tools/ dir.
Bad control: point dll at the live Dec 21 build
(b10003fd...) -- must FAIL (no WeaponIconRect/OpaqueBBox,
old 0.42-aspect sill strip). Staged fixed build must PASS.

Independent measure: the embedded d3hud_data.bin icons are
flood-keyed here in Python (border flood through near-black
+ largest opaque component, mirroring the flight log keyed
counts), cropped to their opaque box, and the panel fit is
recomputed from first principles at 1920x1080. The shipped
DLL is then driven through a reflection harness for its own
WeaponIconRect/OpaqueBBox pure helpers and must agree.
"""
import collections, io, os, struct, subprocess, sys, tempfile
from pathlib import Path
from PIL import Image

script_dir = Path(__file__).resolve().parent
repo = Path(sys.argv[2]) if len(sys.argv) > 2 else script_dir.parent
dll = Path(sys.argv[1]) if len(sys.argv) > 1 else \
    repo / 'GameMod' / 'bin' / 'Release' / 'GameMod.dll'
fails = []
def check(name, ok, detail=''):
    print(('PASS ' if ok else 'FAIL ') + name +
          (' ' + detail if detail else ''))
    if not ok:
        fails.append(name)

src = (repo / 'GameMod' / 'D3Hud.cs').read_text(errors='ignore')
check('src: no old sill strip (0.42 aspect)',
      'iw * 0.42f' not in src)
check('src: WeaponIconRect fit used in draw',
      'WeaponIconRect(px, py, pw, ph' in src)
check('src: icons cropped to opaque box at load',
      'CropToOpaque(tex, px)' in src)
check('src: housing/key art not cropped',
      'kv.Key.StartsWith("prim")' in src and
      'kv.Key.StartsWith("sec")' in src)
check('src: selection log line', 'weapon icon ' in src and
      'LogIconChoice' in src)
check('src: flood key preserved (transparency)',
      'FloodKeyBackdrop' in src and 'KeyOutBackgrounds();' in src)

# ---- embedded art: key, crop, fit (independent geometry) ----
data = (repo / 'GameMod' / 'Resources' /
        'd3hud_data.bin').read_bytes()
check('bin: magic', data[:6] == b'D3HUD1')
pos = 6
count = struct.unpack_from('<I', data, pos)[0]
pos += 4
tex = {}
for _ in range(count):
    ln = data[pos]; pos += 1
    name = data[pos:pos + ln].decode(); pos += ln
    plen = struct.unpack_from('<I', data, pos)[0]; pos += 4
    tex[name] = Image.open(
        io.BytesIO(data[pos:pos + plen])).convert('RGBA')
    pos += plen
# Dec 21 merge: missile-full-reticle appended 20 reticle
# element textures (57 -> 77, existing byte-identical,
# proven by verify_missile_full_reticle). Exact count:
check('bin: 77 textures (57 + reticle tail)', count == 77, str(count))

def flood_key(im):
    im = im.copy(); w, h = im.size; px = im.load()
    def isb(c):
        return c[3] > 2 and max(c[:3]) <= 24
    seen = set(); dq = collections.deque()
    def seed(x, y):
        if (x, y) not in seen and isb(px[x, y]):
            seen.add((x, y)); dq.append((x, y))
    for x in range(w):
        seed(x, 0); seed(x, h - 1)
    for y in range(h):
        seed(0, y); seed(w - 1, y)
    keyed = 0
    while dq:
        x, y = dq.popleft()
        r, g, b, a = px[x, y]; px[x, y] = (r, g, b, 0)
        keyed += 1
        for nx, ny in ((x+1,y),(x-1,y),(x,y+1),(x,y-1)):
            if 0 <= nx < w and 0 <= ny < h:
                seed(nx, ny)
    vis = set(); best = []
    for sy in range(h):
        for sx in range(w):
            if (sx, sy) in vis or px[sx, sy][3] <= 2:
                continue
            comp = []; q = collections.deque([(sx, sy)])
            vis.add((sx, sy))
            while q:
                x, y = q.popleft(); comp.append((x, y))
                for nx, ny in ((x+1,y),(x-1,y),(x,y+1),(x,y-1)):
                    if 0 <= nx < w and 0 <= ny < h and \
                       (nx, ny) not in vis and px[nx, ny][3] > 2:
                        vis.add((nx, ny)); q.append((nx, ny))
            if len(comp) > len(best):
                best = comp
    keep = set(best)
    for y in range(h):
        for x in range(w):
            if px[x, y][3] > 2 and (x, y) not in keep:
                r, g, b, a = px[x, y]; px[x, y] = (r, g, b, 0)
                keyed += 1
    return im, keyed

# flight-log keyed counts (Dec 21 session) must reproduce
for name, want in [('prim0', 2977), ('sec0', 2700),
                   ('prim5', 2977), ('sec4', 2244)]:
    _, keyed = flood_key(tex[name])
    check('art: %s keyed count matches flight log' % name,
          keyed == want, '%d vs %d' % (keyed, want))

def fit_rect(px_, py_, pw, ph, aspect, lines):
    extra = max(0, lines - 1)
    box_w = pw * 0.49
    top = py_ + ph * (0.30 + 0.11 * extra)
    bottom = py_ + ph * 0.84
    box_h = max(1.0, bottom - top)
    w = box_w; h = w / aspect
    if h > box_h:
        h = box_h; w = h * aspect
    cx = px_ + pw * 0.565
    cy = (top + bottom) * 0.5
    return cx - w / 2, cy - h / 2, w, h

W, H = 1920.0, 1080.0
pw, ph = 0.24 * W, 0.32 * H
px_, py_ = 0.035 * W, 0.68 * H
all_ok = True
detail = []
for i in range(10):
    for prefix, lines in [('prim', 1), ('sec', 2)]:
        name = '%s%d' % (prefix, i)
        keyed_im, _ = flood_key(tex[name])
        bb = keyed_im.split()[3].getbbox()
        cw = min(keyed_im.width, bb[2] + 1) - max(0, bb[0] - 1)
        ch = min(keyed_im.height, bb[3] + 1) - max(0, bb[1] - 1)
        x, y, w, h = fit_rect(px_, py_, pw, ph, cw / ch, lines)
        inside = (x >= px_ + pw * 0.28 and
                  x + w <= px_ + pw * 0.85 and
                  y >= py_ + ph * 0.28 and
                  y + h <= py_ + ph * 0.85 and h >= 55)
        if not inside:
            all_ok = False
            detail.append('%s crop %dx%d rect %.0f,%.0f %.0fx%.0f'
                          % (name, cw, ch, x, y, w, h))
check('geom: all 20 icons fit inside window, h>=55px @1080p',
      all_ok, '; '.join(detail))

# the exact flight symptom: laser + concussion heights
for name, lines in [('prim0', 1), ('sec0', 2)]:
    keyed_im, _ = flood_key(tex[name])
    bb = keyed_im.split()[3].getbbox()
    cw = min(keyed_im.width, bb[2] + 1) - max(0, bb[0] - 1)
    ch = min(keyed_im.height, bb[3] + 1) - max(0, bb[1] - 1)
    _, _, w, h = fit_rect(px_, py_, pw, ph, cw / ch, lines)
    # live build: whole square into iw x iw*0.42 strip, so the
    # weapon band height on screen was bbox_h/64 of the strip
    live_h = (bb[3] - bb[1]) / keyed_im.height * \
        (pw * 0.50 * 0.96 * 0.42)
    check('geom: %s fixed height >> live sill sliver' % name,
          h >= 80 and h > 2.2 * live_h,
          'fixed %.0fx%.0f live weapon h %.0f' % (w, h, live_h))

# ---- shipped DLL: strings + reflection harness ----
check('dll: exists', dll.exists(), str(dll))
if dll.exists():
    blob = dll.read_bytes()
    # string literals are UTF-16LE in the DLL; method
    # names are ASCII metadata
    for needle in ['weapon icon ', 'cropped ']:
        check('dll: contains %r' % needle,
              needle.encode('utf-16-le') in blob)
    for needle in [b'WeaponIconRect', b'OpaqueBBox']:
        check('dll: contains %r' % needle, needle in blob)

HARNESS = r'''
using System;
using System.Reflection;
class H {
  static int pass=0, fail=0;
  static void Check(string n, bool c){
    if(c){pass++;Console.WriteLine("PASS "+n);}
    else {fail++;Console.WriteLine("FAIL "+n);} }
  static object Call(Type t,string m,params object[] a){
    var mi=t.GetMethod(m,BindingFlags.Static|
      BindingFlags.NonPublic|BindingFlags.Public);
    if(mi==null) return null;
    return mi.Invoke(null,a);
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var t=asm.GetType("GameMod.D3Hud");
    Check("D3Hud type exists", t!=null);
    // laser crop 62x24, 1 label line, panel at 1920x1080
    var r=(float[])Call(t,"WeaponIconRect",
      0.035f*1920f,0.68f*1080f,0.24f*1920f,0.32f*1080f,
      62f/24f,1);
    Check("laser rect present", r!=null && r.Length==4);
    if(r!=null){
      Console.WriteLine("laser rect "+r[0]+","+r[1]+" "+
        r[2]+"x"+r[3]);
      Check("laser h>=80", r[3]>=80f);
      Check("laser inside window y",
        r[1]>=0.68f*1080f+0.28f*0.32f*1080f &&
        r[1]+r[3]<=0.68f*1080f+0.85f*0.32f*1080f);
      Check("laser aspect kept",
        Math.Abs(r[2]/r[3]-62f/24f)<0.01f);
    }
    // concussion crop 64x31, 2 label lines
    r=(float[])Call(t,"WeaponIconRect",
      0.035f*1920f,0.68f*1080f,0.24f*1920f,0.32f*1080f,
      64f/31f,2);
    Check("concussion rect present", r!=null);
    if(r!=null){
      Console.WriteLine("concussion rect "+r[0]+","+r[1]+
        " "+r[2]+"x"+r[3]);
      Check("concussion h>=80", r[3]>=80f);
      Check("concussion below 2-line label",
        r[1]>=0.68f*1080f+0.38f*0.32f*1080f);
    }
    // tall icon aspect 0.8 must height-fit, not overflow
    r=(float[])Call(t,"WeaponIconRect",
      0f,0f,460.8f,345.6f,0.8f,1);
    Check("tall icon height-fits box",
      r!=null && r[3]<=0.54f*345.6f+0.5f &&
      Math.Abs(r[2]/r[3]-0.8f)<0.01f);
    // bbox: alpha plane 8x6, opaque x2..5 y1..3 (row0 bottom)
    float[] a=new float[48];
    for(int y=1;y<=3;y++) for(int x=2;x<=5;x++) a[y*8+x]=1f;
    var bb=(int[])Call(t,"OpaqueBBox",a,8,6);
    Check("bbox exact", bb!=null && bb[0]==2 && bb[1]==1 &&
      bb[2]==5 && bb[3]==3);
    Check("bbox empty null",
      Call(t,"OpaqueBBox",new float[48],8,6)==null);
    Console.WriteLine("HARNESS PASS="+pass+" FAIL="+fail);
    Environment.Exit(fail==0?0:1);
  }
}
'''
csc = Path(r'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe')
if dll.exists() and csc.exists():
    with tempfile.TemporaryDirectory() as td:
        hs = Path(td) / 'H.cs'
        he = Path(td) / 'H.exe'
        hs.write_text(HARNESS)
        c = subprocess.run([str(csc), '/nologo', '/out:' + str(he),
                            str(hs)], capture_output=True, text=True)
        check('harness: compiles', c.returncode == 0,
              c.stdout.strip()[:200])
        if c.returncode == 0:
            r = subprocess.run([str(he), str(dll)],
                               capture_output=True, text=True)
            print(r.stdout.strip())
            if r.stderr.strip():
                print(r.stderr.strip()[:500])
            check('harness: shipped DLL helpers pass',
                  r.returncode == 0, 'rc=%d' % r.returncode)
elif dll.exists():
    check('harness: csc present', False, str(csc))

print('VERIFY FAILS:', len(fails), fails)
sys.exit(1 if fails else 0)
