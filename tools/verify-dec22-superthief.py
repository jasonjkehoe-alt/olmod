import json, io, sys
fails=[]; passes=0
def check(name,cond):
    global passes
    print(('PASS ' if cond else 'FAIL ')+name)
    if cond: passes+=1
    else: fails.append(name)

# sidecar truth
j=json.load(io.open(r'C:\ProgramData\Revival\Overload\d3_sp_level03-sidecar.json',encoding='utf-8'))
bw=[r for r in j['bot_weapons'] if r['gname']=='superthief'][0]
check('sidecar superthief consumer_active=False (root cause)', bw['consumer_active']==False)
check('skin_prefab entity_enemy_Superthief', bw['skin_prefab']=='entity_enemy_Superthief')
check('homing representable, laser5 not', bw['batteries'][0]['representable'] and not bw['batteries'][1]['representable'])
kf=[k for k in j['keyframes'] if k['gname']=='superthief'][0]
check('keyframes 22 tracks 9 anims', len(kf['tracks'])==22 and len(kf['anims'])==9)
acts=j['script_state']['actions']
def has(script,op):
    return any(a['script']==script and a['op']==op for a in acts)
check('script0 ghost superthief', has(0,'ghost'))
check('script72 ghost0+cloak+clipboard_move', has(72,'ghost') and has(72,'cloak') and has(72,'clipboard_move'))
check('script91 uncloak', has(91,'uncloak'))
check('script48 flag_set+clipboard_store', has(48,'flag_set') and has(48,'clipboard_store'))
check('script60 level_timer', has(60,'level_timer'))

# poc prefab census + render data
import UnityPy
env=UnityPy.load(r'C:\ProgramData\Revival\Overload\poc\windows\poc')
gos={}; meshes={}; mats=set()
for o in env.objects:
    try: d=o.read()
    except Exception: continue
    n=getattr(d,'m_Name','') or ''
    if o.type.name=='GameObject': gos[o.path_id]=d
    if o.type.name=='Mesh' and 'superthief' in n: meshes[n]=d
    if o.type.name=='Material' and 'superthief' in n: mats.add(n)
prefab=[d for d in gos.values() if d.m_Name=='entity_enemy_Superthief']
check('poc entity_enemy_Superthief prefab exists', len(prefab)==1)
check('poc superthief meshes >=18', len(meshes)>=18)
check('poc superthief materials >=10', len(mats)>=10)
verts=[]
for n,d in meshes.items():
    try:
        for line in d.export().splitlines():
            if line.startswith('v '):
                p=line.split(); verts.append((float(p[1]),float(p[2]),float(p[3])))
    except Exception as e:
        print('mesh verts fail',n,e)
check('render verts >500', len(verts)>500)
if verts:
    xs=[v[0] for v in verts]; ys=[v[1] for v in verts]; zs=[v[2] for v in verts]
    print('bounds x %.2f..%.2f y %.2f..%.2f z %.2f..%.2f verts %d'%(
        min(xs),max(xs),min(ys),max(ys),min(zs),max(zs),len(verts)))
    check('bounds non-degenerate', max(xs)-min(xs)>0.3 and max(ys)-min(ys)>0.3)
    # render PNG front (x,y) + side (z,y) scatter
    try:
        from PIL import Image, ImageDraw
        img=Image.new('RGB',(800,400),(20,20,30)); dr=ImageDraw.Draw(img)
        for (a,b,ox) in [(0,1,0),(2,1,400)]:
            av=[v[a] for v in verts]; bv=[v[b] for v in verts]
            amin,amax,bmin,bmax=min(av),max(av),min(bv),max(bv)
            for v in verts:
                x=ox+20+(v[a]-amin)/max(amax-amin,1e-6)*360
                y=380-(v[b]-bmin)/max(bmax-bmin,1e-6)*360
                dr.point((x,y),(255,80,80))
        img.save(r'D:\dec22-superthief-olmod-wt\tools\superthief-render.png')
        print('render saved')
    except Exception as e:
        print('render fail',e)

# source checks fixed vs bad control (evening wt)
def src(root,f):
    return io.open(root+'\\GameMod\\'+f,encoding='utf-8').read()
fixed=r'D:\dec22-superthief-olmod-wt'; bad=r'D:\dec22-evening-olmod-wt'
needles=[
 ('BotWeapons.cs','RecordLatchable'),
 ('BotWeapons.cs','battery skipped (named earmark)'),
 ('ThiefSteal.cs','GraftSuperSkin'),
 ('ThiefSteal.cs','entity_enemy_Superthief'),
 ('ThiefSteal.cs','AnnounceIntro'),
 ('ThiefSteal.cs','RobotForGname'),
 ('ScriptState.cs','clipboard_move " +'),
 ('ScriptState.cs','AddInventoryExternal'),
 ('D3PickupCoverage.cs','Original Cartridge'),
 ('DoorBotSounds.cs','ThiefSteal.IsVisible(robot)'),
]
for f,n in needles:
    check('fixed %s has %s'%(f,n), n in src(fixed,f))
    check('BADCONTROL evening %s lacks %s'%(f,n), n not in src(bad,f))

# DLL strings fixed vs live bad control
def dll_has(path,s):
    data=io.open(path,'rb').read()
    return s.encode('utf-16le') in data
newdll=fixed+r'\GameMod\bin\Release\GameMod.dll'
livedll=r'C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll'
for s in ['superthief skin grafted','superthief intro reveal','clipboard_move ','external inventory']:
    check('new DLL string '+s, dll_has(newdll,s))
    check('BADCONTROL live DLL lacks '+s, not dll_has(livedll,s))

# pure logic mirrors
def latchable(g,ca): return ca or g in ('Thiefbot','superthief')
check('latchable superthief inactive', latchable('superthief',False))
check('latchable other inactive false', not latchable('D3bot20',False))
def counts(name,en): return en and not name.startswith('D3StockHidden_')
check('visible graft renderer', counts('moving_sm0',True))
check('invisible stock-hidden', not counts('D3StockHidden_moving_sm0',True))
check('invisible ghosted graft', not counts('moving_sm0',False))

print('PASSES %d FAILS %d'%(passes,len(fails)))
if fails: print('FAILED:',fails); sys.exit(1)
