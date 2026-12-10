import sys
path = sys.argv[1]
data = open(path, 'rb').read()
def found_raw(m):
    # UTF-16LE bytes
    b16 = m.encode('utf-16-le')
    b8 = m.encode('utf-8')
    return (b16 in data) or (b8 in data)
markers = ['ENGAGED funnel','RELEASED funnel','GuidebotAutopilot','bolt swap',
           'SuperLaser','YellowLaser','bluelaser','D3LaserLook','TeleportForward',
           'm_sound_effects','holdingFinal','beeline']
for m in markers:
    print(('FOUND ' if found_raw(m) else 'MISSING ') + m)
print('DLL bytes:', len(data))
