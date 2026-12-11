#!/usr/bin/env python3
"""Faithful stock-semantics data verifier for the arrow door-flag fix (v4).

Promoted from probe_nav_arrow_v3_doors.py (v3 flight diagnosis section 3/8.2).
Runs on the VM against the live L1 .sp (paths overridable via
NAV_ARROW_SP / NAV_ARROW_BNODES env vars).
Door model corrected: RobotCanUse getter == HasBeenOpened (decompile:30503).
At fresh SP load unopened doors => RobotCanUse false. Door portals from
SegmentData.DoorFlags bits (11). GuidebotCantPass modeled with known
LockType table (portal 1294 lock=1, others in table lock=0; 1351 unknown,
tested both ways). Unlock level assumed 0 before key.
"""
import sys,struct,json,math,collections,os
sys.path.insert(0,'/home/hatch/workspace/pathfinding');import sp_parser
SP=os.environ.get('NAV_ARROW_SP','/home/hatch/workspace/flight-video/live-d3_sp_level01.sp')
BN=os.environ.get('NAV_ARROW_BNODES','/home/hatch/workspace/flight-video/d3_sp_level01-bnodes.json')
_,_,_,cmds=sp_parser._sp_read_all_commands(SP);segs=portals=None
for cid,raw,args in cmds:
 for a in args:
  if isinstance(a,list) and len(a)==18 and isinstance(a[2],list) and a[2] and isinstance(a[2][0],list) and len(a[2][0])==14:
   segs,portals=a[2],a[3];break
 if segs:break
N=len(segs)
def v3(b):return struct.unpack('<3f',b)
def center(s):return v3(segs[s][1])
def mn(s):return v3(segs[s][2])
def mx(s):return v3(segs[s][3])
def size(s):return tuple(mx(s)[i]-mn(s)[i] for i in range(3))
def ports(s):return segs[s][5] or [-1]*6
def warp(s):return segs[s][13] or [-1]*6
def pf0(s):return segs[s][10]
def other(p,cur):
 m,ms,s,ss=portals[p][:4];return (s,ss) if m==cur else (m,ms)
def is_tc(s):
 z=size(s);return 15<=z[0]<=17 and 7<=z[1]<=9 and 15<=z[2]<=17
bn=json.load(open(BN));rooms={h['outdoor']['room'] for h in bn['handoffs']};ob=[]
for r in rooms:
 for nd in bn['slots'].get(str(r),[]):ob.append(tuple(nd['pos']))
def overlap(a,b):
 v=1
 for i in range(3):
  o=min(a[1][i],b[1][i])-max(a[0][i],b[0][i])
  if o<=0:return 0
  v*=o
 return v
OUT=set()
for i in range(N):
 if not is_tc(i):continue
 bb=(mn(i),mx(i))
 if any(all(bb[0][k]<=p[k]<=bb[1][k] for k in range(3)) for p in ob):OUT.add(i);continue
 if max([overlap(bb,(mn(j),mx(j))) for j in range(N) if j!=i and not is_tc(j)]+[0])<=1:OUT.add(i)
DOORS=set()
for s in range(N):
 for i,p in enumerate(ports(s)):
  if p>=0 and (segs[s][8]>>i)&1:DOORS.add(p)
LOCK={91:0,95:0,102:0,107:0,111:0,450:0,1294:1,1336:0,1340:0,1345:0,1351:0}
FF={954,1709,1706}
print(f'segs={N} portals={len(portals)} outdoor={len(OUT)} doorportals={sorted(DOORS)} pfcounts={collections.Counter(pf0(s) for s in range(N))}')
def opp(i):return {0:2,2:0,1:3,3:1,4:5,5:4}.get(i,4)
def legal(cur,p):
 num,num2=other(p,cur);pf=pf0(num)
 if pf<3 or pf>8:return True
 return opp(pf-3)==num2
def fsp(start,end,blocked,is_guide_bot,door_block,guide_block):
 pf=[pf0(i) for i in range(N)]
 for i in blocked:
  if i not in (start,end):pf[i]=2
 if pf[end]==2:return False,[],-1,0
 nodes=[{'segnum':-1,'distance':0,'parent':-1} for _ in range(6*N)]
 vis=[False]*N;nodes[0]={'segnum':end,'distance':0,'parent':-1};vis[end]=True
 num=1;num2=1;num4=0;end_index=-1;found=0
 while True:
  if num4<num2+1:
   if nodes[num4]['segnum']!=-1:
    cur=nodes[num4]['segnum'];c=center(cur);num5=0;hit=False
    for i in range(6):
     p=ports(cur)[i];w=warp(cur)[i]
     if p!=-1 or w!=-1:
      if w!=-1:num7=w
      else:
       if (segs[cur][7]>>i)&1:continue
       if p in door_block and not is_guide_bot:continue
       if p in guide_block and is_guide_bot:continue
       if pf[cur]==2 and num4!=0:continue
       if pf[cur]==1 and not is_guide_bot:continue
       if not legal(cur,p):continue
       num7,_=other(p,cur)
      if not vis[num7]:
       c7=center(num7);nd=nodes[num4]['distance']+math.dist(c,c7)
       if nd<9999:
        nodes[num+num5]={'segnum':num7,'distance':nd,'parent':num4};vis[num7]=True;num5+=1;num2=num+num5
       else:nodes[num+num5]={'segnum':-1,'distance':0,'parent':-1}
      else:nodes[num+num5]={'segnum':-1,'distance':0,'parent':-1}
      if num7==start:
       end_index=num+num5-1;found=nodes[end_index]['distance'];hit=True;break
     else:nodes[num+num5]={'segnum':-1,'distance':0,'parent':-1}
    if hit:break
    num+=num5
   num4+=1;continue
  end_index=-1;break
 if num4>num2 or end_index==-1:return False,[],-1,0
 path=[];n=end_index
 while n!=0:
  path.append(nodes[n]['segnum']);n=nodes[n]['parent']
  if len(path)>=1000:return False,[],-1,0
 path.append(end);return True,path,len(path),found
def doors_on(path):
 out=[]
 for a,b in zip(path,path[1:]):
  shared=set(x for x in ports(a) if x>=0)&set(x for x in ports(b) if x>=0)
  out += [p for p in shared if p in DOORS]
 return out
def run(label,start,end,blocked,guide,door_block,guide_block):
 ok,path,ln,dist=fsp(start,end,blocked,guide,door_block,guide_block)
 print(f'{label}: ok={ok} len={ln} dist={dist:.1f} head={path[:5]} doors_on_path={doors_on(path)}')
 return ok,path,ln,dist

# ---- Required cases (diagnosis section 8.2) ----
# Fresh-load door state is the DEFAULT: every door unopened, so
# RobotCanUse == HasBeenOpened == False for all door portals.
# GuidebotCantPass at unlock level 0 blocks only lock>0 doors.
GB={p for p in DOORS if LOCK.get(p,0)>0}
print('guidebot-cant-pass at unlock0:',sorted(GB))
fails=[]
def expect(label,got,want_ok,want_len=None):
    ok,path,ln,dist=got
    good=(ok==want_ok) and (want_len is None or ln==want_len)
    print('  %-58s %s ok=%s len=%d head=%s doors=%s' % (label,'PASS' if good else 'FAIL',ok,ln,path[:3],doors_on(path)))
    if not good: fails.append(label)
    return got

# The old deployed call must FAIL (this is the v3 flight failure).
expect('old tier-b 220->752 guide=False unopened FAILS',
       run('old-b',220,752,set(),False,DOORS,set()),False)
expect('old tier-a 220->752 guide=False unopened FAILS',
       run('old-a',220,752,FF|OUT,False,DOORS,set()),False)
# The fix: guide=True both tiers.
expect('fixed tier-b 220->752 guide=True passes len120',
       run('fix-b',220,752,set(),True,DOORS,GB),True,120)
expect('fixed tier-a 220->752 guide=True FAILS (Forcefield #1 up)',
       run('fix-a',220,752,FF|OUT,True,DOORS,GB),False)
# Controls, same check.
expect('control tier-a 220->764 guide=False passes len5 (flight log)',
       run('ctl-764',220,764,FF|OUT,False,DOORS,set()),True,5)
expect('control fixed tier-a 263->752 guide=True passes len113',
       run('ctl-263',263,752,FF|OUT,True,DOORS,GB),True,113)
expect('control old tier-a 263->752 guide=False FAILS (old sim refuted)',
       run('ctl-263-old',263,752,FF|OUT,False,DOORS,set()),False)
# No-path rule preserved: unreachable goal fails BOTH fixed tiers.
expect('unreachable tier-a 220->233 guide=True FAILS',
       run('unr-a',220,233,FF|OUT,True,DOORS,GB),False)
expect('unreachable tier-b 220->233 guide=True FAILS',
       run('unr-b',220,233,set(),True,DOORS,GB),False)
# State dependence: old flag works only once doors are opened.
expect('state tier-b 220->752 guide=False all-doors-opened passes len120',
       run('state',220,752,set(),False,set(),set()),True,120)
# Sensitivity: portal 1351 lock unknown; locked too must not break route.
expect('sensitivity fixed tier-b 220->752 cantpass+1351 passes len120',
       run('sens',220,752,set(),True,DOORS,GB|{1351}),True,120)
# Exit route under fix (post-key goal).
expect('fixed tier-b 220->775 guide=True passes len80',
       run('fix-exit',220,775,set(),True,DOORS,GB),True,80)

print('FAILURES: %d %s' % (len(fails),fails))
sys.exit(1 if fails else 0)
