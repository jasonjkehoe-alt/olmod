import sys
path = sys.argv[1]
data = open(path, 'rb').read()
text16 = data.decode('utf-16-le', errors='ignore')
text8 = data.decode('utf-8', errors='ignore')
def found(m):
    return m in text16 or m in text8
# Method names (UTF-8 #Strings heap) and string literals (UTF-16 #US heap)
markers = ['GuidebotAutopilot','TryAutopilotDestination','ReassertAutopilotDestination',
           'TryEngageAutopilot','PlanAutopilotRoute','DijkstraOutdoor','EnsureAutopilotData',
           'SelectAutopilotFunnel','ReleaseAutopilot','ClearAutopilot',
           'ENGAGED funnel','RELEASED funnel',
           'D3LaserLook','bolt swap','SuperLaser','YellowLaser','bluelaser',
           'TeleportForward','GuidebotStuckReturn','m_sound_effects',
           'TryBNodeOutsideDestination','IsBNodeLineClear']
for m in markers:
    print(('FOUND ' if found(m) else 'MISSING ') + m)
for m in ['holdingFinal']:
    print(('PRESENT ' if found(m) else 'ABSENT ') + m + ' (want ABSENT)')
print('DLL bytes:', len(data))
