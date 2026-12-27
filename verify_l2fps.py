import re,sys
# Independent decision model: visible = stock45 OR exempt OR no-bounds OR boundsDist<=radius
def visible(stock,exempt,has_bounds,dist,radius):
    return stock or exempt or (not has_bounds) or dist<=radius
# Bad control: old code radius 2000 + all-visible oracle => stock=True always
old=[visible(True,False,True,d,2000) for d in (10,100,300,470)]
new=[visible(False,False,True,d,140) for d in (10,100,300,470)]
print("bad control old visible@10/100/300/470m:",old)
print("fixed visible@10/100/300/470m (non-stock chunk):",new)
assert all(old) and new==[True,True,False,False]
assert visible(False,True,True,470,140)  # terrain exempt
assert visible(True,False,True,470,140)  # stock oracle force-on
assert visible(False,False,False,470,140) # no-bounds fail-open
src=open(sys.argv[1],errors='replace').read()
checks={
 "radius140":"kWaferRenderRadiusD3 = 140f" in src,
 "no2000":"2000f" not in src,
 "chunk oracle 45m":"SparseSegmentVisibility.VisibleOrStock" in src,
 "entity oracle untouched in this file":"RenderVisibleOrStock" not in src.split("ActivateChunks")[1].split("ForceActivateAll")[0] if "ForceActivateAll" in src else False,
 "early-out":"s_lastSegment == segmentIndex" in src,
 "exempt preserved":"s_cachedExempt[l]" in src,
}
for k,v in checks.items(): print(k,"PASS" if v else "FAIL")
assert all(checks.values())
# L2 census from sidecar (independent of code)
import json,math
d=json.load(open('/tmp/l2fps/l2-sidecar.json'))
tower=(525,50,718); start=(765.8,19,305.8)
for label,p in [('start',start),('tower',tower)]:
    n=sum(1 for o in d['objects'] if math.dist(p,o['pos'])<=120)
    e=sum(1 for o in d['objects'] if math.dist(p,o['pos'])<=120 and o['type']=='ENEMY')
    print(label,"objects<=120m",n,"enemies",e)
print("VERIFY PASS")
