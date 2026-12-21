#!/usr/bin/env python3
"""Append shield-ring + key-icon textures to d3hud_data.bin.

Preserves every existing texture byte-for-byte (parse + rewrite
with the same records, texCount grows). New art is real D3 ogf
decoded with d3_decode.decode_ogf, same as gen_d3hud_data.py:
  shieldring0..4  ShieldRing01..05.ogf (cockpit.cpp defaults)
  key_level0      level0key.ogf    key_g1  keycardgreen.ogf
  key_r1          keycardred.ogf   key_y1  keycardyellow.ogf
  key_x1          keycardbad.ogf   key_bivouac bivouacmain.ogf
  key_dam         damkeymain.ogf   key_builders builderskey.ogf
  key_collectors  collectorskey.ogf key_priests priestskey.ogf
  key_bad         badkey.ogf
Usage: append_hud_art.py <bin_in> <art_dir_with_ogf> <bin_out>
"""
import io, struct, sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).parent))
sys.path.insert(0, '/home/hatch/workspace/flight-video')
from d3_decode import decode_ogf

NEW = [
    ('shieldring0', 'ShieldRing01'), ('shieldring1', 'ShieldRing02'),
    ('shieldring2', 'ShieldRing03'), ('shieldring3', 'ShieldRing04'),
    ('shieldring4', 'ShieldRing05'),
    ('key_level0', 'level0key'), ('key_g1', 'keycardgreen'),
    ('key_r1', 'keycardred'), ('key_y1', 'keycardyellow'),
    ('key_x1', 'keycardbad'), ('key_bivouac', 'bivouacmain'),
    ('key_dam', 'damkeymain'), ('key_builders', 'builderskey'),
    ('key_collectors', 'collectorskey'),
    ('key_priests', 'priestskey'), ('key_bad', 'badkey'),
]

def main():
    bin_in, art, bin_out = Path(sys.argv[1]), Path(sys.argv[2]), Path(sys.argv[3])
    data = bin_in.read_bytes()
    assert data[:6] == b'D3HUD1', data[:6]
    pos = 6
    count = struct.unpack_from('<I', data, pos)[0]; pos += 4
    textures = []
    for _ in range(count):
        ln = data[pos]; pos += 1
        name = data[pos:pos+ln].decode(); pos += ln
        plen = struct.unpack_from('<I', data, pos)[0]; pos += 4
        textures.append((name, data[pos:pos+plen])); pos += plen
    rest = data[pos:]
    have = {n for n, _ in textures}
    added = []
    for name, stem in NEW:
        if name in have:
            continue
        img = decode_ogf((art / (stem + '.ogf')).read_bytes()).convert('RGBA')
        buf = io.BytesIO(); img.save(buf, 'PNG')
        textures.append((name, buf.getvalue())); added.append(name)
    out = io.BytesIO()
    out.write(b'D3HUD1')
    out.write(struct.pack('<I', len(textures)))
    for name, png in textures:
        nb = name.encode()
        out.write(struct.pack('<B', len(nb))); out.write(nb)
        out.write(struct.pack('<I', len(png))); out.write(png)
    out.write(rest)
    bin_out.write_bytes(out.getvalue())
    print(f'{bin_in} {len(data)} B {count} tex -> {bin_out} '
          f'{out.tell()} B {len(textures)} tex, added {added}')

if __name__ == '__main__':
    main()
