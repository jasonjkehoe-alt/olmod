import sys
path = sys.argv[1]
data = open(path, 'rb').read()
def found_raw(m):
    return (m.encode('utf-16-le') in data) or (m.encode('utf-8') in data)
markers = ['mesh_laser_blue','mesh_laser_yellow','mesh_superlaser_item',
           'mat_laser_blue_0','mat_laser_yellow_0','mat_superlaser_item_0',
           'laser1','LASER UPGRADED','LaserPickupUpgrade','LaserLookSound',
           'm_sound_effects','bolt swap','D3LaserLook']
for m in markers:
    print(('FOUND ' if found_raw(m) else 'MISSING ') + m)
