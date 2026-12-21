#!/usr/bin/env python3
"""Generate GameMod/Resources/d3hud_data.bin from real D3 assets.

Inputs (private D3 data, never redistributed beyond Jason's install):
  cockpit.OOF + tex/*.ogf from the Slice-0 work dir, HUD icon .ogf
  files and CockpitSequenceTest.wav from D:\\d3 on DarkCort (copied
  to the art dir). Output is a compact binary embedded in GameMod.dll:
  textures as PNG, cockpit submodel triangle soup with baked diffuse
  vertex colours, PANI position keys, cumulative RANI quaternions,
  and the raw cockpit-sequence WAV.

Format v1 (little endian):
  magic 'D3HUD1'
  u32 texCount; per tex: u8 nameLen, name, u32 pngLen, png bytes
  u32 subCount; per sub: u8 nameLen, name, i32 parent, 3f offset,
    u32 vertCount, verts(3f), uvs(2f), colours(3B),
    u32 triCount, per tri i32 texIndex (-1 = vertex colour only),
    u32 paniCount, per key f32 t + 3f pos,
    u32 raniCount, per key f32 t + 4f quat xyzw (cumulative)
  u32 wavLen, wav bytes
"""
import io, math, struct, sys
from pathlib import Path

WORK = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(
    '/home/hatch/workspace/flight-video/d3-hud-work')
ART = Path(sys.argv[2]) if len(sys.argv) > 2 else Path('/tmp/hudwork/d3art')
OUT = Path(sys.argv[3]) if len(sys.argv) > 3 else Path('/tmp/hudwork/d3hud_data.bin')
sys.path.insert(0, str(WORK))
sys.path.insert(0, str(WORK.parent))
from oof_parser import parse_oof_bytes          # noqa: E402
from dataclaw_oof_scan import chunks, decode_pani, decode_rani  # noqa: E402
from d3_decode import decode_ogf               # noqa: E402

data = (WORK / 'cockpit.OOF').read_bytes()
M = parse_oof_bytes(data)
by = {c: data[s:s + l] for c, l, s in chunks(data)}
PANI, RANI = decode_pani(by['PANI']), decode_rani(by['RANI'])

# TXTR name -> ogf stem (runtime gauge surfaces get real D3 HUD art)
TEXMAP = {
    'bubble': ('tex', 'bubble'), 'CockptiCylinder': ('tex', 'CockptiCylinder'),
    'Cylinderface': ('tex', 'Cylinderface'),
    'Cylinderfacedot': ('tex', 'Cylinderface'),
    'armtube': ('tex', 'armtube'), 'glare': ('tex', 'glare'),
    'monitorhousing': ('tex', 'monitorhousing'),
    'BlueMetalfacemap': ('tex', 'BlueMetalfacemap'),
    'BlueMetalfacemapbright': ('tex', 'BlueMetalfacemapbright'),
    'BlueMetalfacemapdark': ('tex', 'BlueMetalfacemapdark'),
    'Cockpitbar': ('tex', 'Cockpitbar'),
    'CockpitBarfacemap': ('tex', 'CockpitBarfacemap'),
    'ShieldRing': ('art', 'Hudship'), 'pyroHUD': ('art', 'Hudship'),
    'energy bar': ('art', 'hudenergy'),
    'AfterburnerRing2': ('art', 'hudburn'),
}
# Primary identity order (PlayerWeapons): Laser Vauss Microwave Plasma
# Fusion SuperLaser MassDriver Napalm EMD Omega.
PRIM = ['SuperLaserHUD', 'VaussCannonHUD', 'MicrowaveHUD', 'PlasmaHUD',
        'FusionHUD', 'SuperlaseryellowHUD', 'MassDriverHUD',
        'NapalmGunHUD', 'EMDHUD', 'OmegaHUD']
# Secondary identity order (PlayerSecondaries keys): concussion homing
# impactmortar smart mega frag guided napalmrocket cyclone blackshark.
SEC = ['ConcussionHUD', 'HomingHUD', 'ImpactHUD', 'SmartHUD', 'MegaHUD',
       'FragHUD', 'GuidedHUD', 'NapalmHUD', 'CycloneHUD', 'BlackSharkHUD']

textures = []          # (name, png bytes)
tex_index = {}

def add_tex(name, src_dir, stem):
    if name in tex_index:
        return tex_index[name]
    path = (WORK / 'tex' / (stem + '.ogf')) if src_dir == 'tex' \
        else (ART / (stem + '.ogf'))
    img = decode_ogf(path.read_bytes()).convert('RGBA')
    buf = io.BytesIO()
    img.save(buf, 'PNG')
    tex_index[name] = len(textures)
    textures.append((name, buf.getvalue()))
    return tex_index[name]

for txtr_name in M['textures']:
    src, stem = TEXMAP[txtr_name]
    add_tex(txtr_name, src, stem)
for i, stem in enumerate(PRIM):
    add_tex('prim%d' % i, 'art', stem)
for i, stem in enumerate(SEC):
    add_tex('sec%d' % i, 'art', stem)
add_tex('hudship', 'art', 'Hudship')
add_tex('hudenergy', 'art', 'hudenergy')
add_tex('hudburn', 'art', 'hudburn')
# Real D3 reticle art (Dec 20 final-state HUD): quadrant +
# centre pieces, mirrored/composited at runtime.
# Shield ring frames + key/pass inventory icons (Dec 20
# evening): cockpit.cpp shieldring01-05 defaults; key
# bitmaps are the real D3 key face art per identity.
for i in range(5):
    add_tex('shieldring%d' % i, 'art', 'ShieldRing0%d' % (i + 1))
for name, stem in [('key_level0', 'level0key'),
                   ('key_g1', 'keycardgreen'),
                   ('key_r1', 'keycardred'),
                   ('key_y1', 'keycardyellow'),
                   ('key_x1', 'keycardbad'),
                   ('key_bivouac', 'bivouacmain'),
                   ('key_dam', 'damkeymain'),
                   ('key_builders', 'builderskey'),
                   ('key_collectors', 'collectorskey'),
                   ('key_priests', 'priestskey'),
                   ('key_bad', 'badkey')]:
    add_tex(name, 'art', stem)
add_tex('retquad', 'art', 'Ret_pr1b')
add_tex('retcenter', 'art', 'ret_pr5b')
# D3 reticle element set (Dec 21 2026, hud.cpp
# Reticle_image_names): per-gunpoint off/on elements +
# gunsights. ret_pr0a/b absent in shipped hogs (D3 draws
# nothing at centre primary except Mass Driver pr5).
for _name, _stem in [
        ('ret_pr13a', 'ret_pr13a'), ('ret_pr1b', 'Ret_pr1b'),
        ('ret_pr24a', 'ret_pr24a'), ('ret_pr2b', 'Ret_pr2b'),
        ('ret_pr3b', 'Ret_pr3b'), ('ret_pr4b', 'Ret_pr4b'),
        ('ret_pr5a', 'ret_pr5a'), ('ret_pr5b', 'ret_pr5b'),
        ('ret_se0a', 'Ret_se0a'), ('ret_se0b', 'Ret_se0b'),
        ('ret_se1a', 'Ret_se1a'), ('ret_se1b', 'Ret_se1b'),
        ('ret_se2a', 'Ret_se2a'), ('ret_se2b', 'Ret_se2b'),
        ('ret_se3a', 'Ret_se3a'), ('ret_se3b', 'Ret_se3b'),
        ('ret_se4a', 'Ret_se4a'), ('ret_se4b', 'Ret_se4b'),
        ('ret_lguna', 'Ret_lguna'), ('ret_rguna', 'ret_rguna')]:
    add_tex(_name, 'art', _stem)

# Monitor submodels wear live weapon/gauge art at runtime; seed them
# with representative real art so first frame is never black.
MON_SEED = {9: 'prim0', 6: 'sec0', 16: 'hudship', 17: 'hudship',
            18: 'hudenergy', 19: 'hudburn', 20: 'hudship'}

def quat(axis, ang):
    n = math.sqrt(sum(a * a for a in axis))
    if n < 1e-9 or abs(ang) < 1e-12:
        return (1.0, 0.0, 0.0, 0.0)
    s = math.sin(ang / 2) / n
    return (math.cos(ang / 2), axis[0] * s, axis[1] * s, axis[2] * s)

def qmul(a, b):
    w1, x1, y1, z1 = a; w2, x2, y2, z2 = b
    return (w1*w2 - x1*x2 - y1*y2 - z1*z2,
            w1*x2 + x1*w2 + y1*z2 - z1*y2,
            w1*y2 - x1*z2 + y1*w2 + z1*x2,
            w1*z2 + x1*y2 - y1*x2 + z1*w2)

out = io.BytesIO()
out.write(b'D3HUD1')
out.write(struct.pack('<I', len(textures)))
for name, png in textures:
    nb = name.encode()
    out.write(struct.pack('<B', len(nb))); out.write(nb)
    out.write(struct.pack('<I', len(png))); out.write(png)

out.write(struct.pack('<I', len(M['submodels'])))
for i, sm in enumerate(M['submodels']):
    nb = sm['name'].encode()
    out.write(struct.pack('<B', len(nb))); out.write(nb)
    out.write(struct.pack('<i3f', sm['parent'], *sm['offset']))
    verts, uvs, cols, tris = [], [], [], []
    for face in sm['faces']:
        idx = face['vertnums']
        if i in MON_SEED:
            ti = tex_index[MON_SEED[i]]
        elif face['textured'] and face['texnum'] >= 0:
            ti = tex_index[M['textures'][face['texnum']]]
        else:
            ti = -1
        n = face['normal']
        # baked diffuse: light from up-front in model space
        diff = 0.55 + 0.45 * abs(n[1]) if n else 0.7
        base = face['color'] if face['color'] else (255, 255, 255)
        col = tuple(max(0, min(255, int(c * diff))) for c in base) \
            if ti < 0 else tuple([int(255 * diff)] * 3)
        for k in range(1, len(idx) - 1):
            for j in (0, k, k + 1):
                verts.append(sm['verts'][idx[j]])
                uvs.append((face['u'][j], 1.0 + face['v'][j]))
                cols.append(col)
            tris.append(ti)
    out.write(struct.pack('<I', len(verts)))
    for v in verts:
        out.write(struct.pack('<3f', *v))
    for uv in uvs:
        out.write(struct.pack('<2f', *uv))
    for c in cols:
        out.write(struct.pack('<3B', *c))
    out.write(struct.pack('<I', len(tris)))
    for ti in tris:
        out.write(struct.pack('<i', ti))
    pani = PANI.get(i, {}).get('keys', [])
    out.write(struct.pack('<I', len(pani)))
    for t, pos in pani:
        out.write(struct.pack('<f3f', float(t), *pos))
    # cumulative RANI quaternions (keys are delta rotations)
    cum, q = [], (1.0, 0.0, 0.0, 0.0)
    for (t, axis, ang) in RANI.get(i, {}).get('keys', []):
        q = qmul(quat(axis, ang * 2 * math.pi / 65536.0), q)
        cum.append((float(t), q))
    out.write(struct.pack('<I', len(cum)))
    for t, q in cum:
        w, x, y, z = q
        out.write(struct.pack('<f4f', t, x, y, z, w))

wav = (ART / 'CockpitSequenceTest.wav').read_bytes()
out.write(struct.pack('<I', len(wav)))
out.write(wav)
OUT.write_bytes(out.getvalue())
print('wrote %s %d bytes, %d textures, %d submodels' %
      (OUT, OUT.stat().st_size, len(textures), len(M['submodels'])))
