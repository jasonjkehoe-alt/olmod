"""Collider + layer inventory for the matcen squid collider fix.

For the STOCK RECOILB prefab (resources.assets) and the POC
entity_enemy_RecoilB prefab (poc bundle), print for EVERY GameObject:
name, m_Layer, and every collider (type, isTrigger, center/size/radius/
height). Also root Rigidbody + MonoBehaviour script names on collider GOs.
Question: why do primaries miss the root _level_collider? Layer and
isTrigger are the two candidate answers.
Usage: C:\Python314\python.exe D:\temp\collider_layer_inventory.py
"""
import UnityPy

RES = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\resources.assets"
POC = r"C:\ProgramData\Revival\Overload\poc\windows\poc"

COLLIDER_TYPES = ("BoxCollider", "SphereCollider", "CapsuleCollider", "MeshCollider")

def fmt_vec(v):
    try:
        return "(%.4f, %.4f, %.4f)" % (v.x, v.y, v.z)
    except Exception:
        return str(v)

def dump_go(go, depth=0):
    pad = "  " * depth
    try:
        layer = go.m_Layer
    except Exception:
        layer = "?"
    print("%sGO %s layer=%s" % (pad, go.m_Name, layer))
    for comp in go.m_Components:
        try:
            c = comp.read()
            tname = type(c).__name__
        except Exception as e:
            print("%s  - <unreadable> %s" % (pad, e))
            continue
        if tname in COLLIDER_TYPES:
            parts = []
            for a in ("m_Center", "m_Size", "m_Radius", "m_Height", "m_Convex", "m_IsTrigger"):
                if hasattr(c, a):
                    v = getattr(c, a)
                    try:
                        parts.append("%s=%s" % (a, fmt_vec(v)))
                    except Exception:
                        parts.append("%s=%s" % (a, v))
            print("%s  - %s %s" % (pad, tname, " ".join(parts)))
        elif tname == "Rigidbody":
            print("%s  - Rigidbody mass=%s isKinematic=%s useGravity=%s" % (
                pad, getattr(c, "m_Mass", "?"), getattr(c, "m_IsKinematic", "?"),
                getattr(c, "m_UseGravity", "?")))
        elif tname == "MonoBehaviour":
            try:
                print("%s  - MonoBehaviour script=%s" % (pad, c.m_Script.read().m_Name))
            except Exception:
                print("%s  - MonoBehaviour script=?" % pad)
    try:
        t = go.m_Transform.read()
        for child in t.m_Children:
            try:
                dump_go(child.read().m_GameObject.read(), depth + 1)
            except Exception as e:
                print("%s  child ERR %s" % (pad, e))
    except Exception as e:
        print("%s  children ERR %s" % (pad, e))

print("=" * 70)
print("STOCK RECOILB (resources.assets)")
env = UnityPy.load(RES)
found = 0
for obj in env.objects:
    if obj.type.name == "GameObject":
        try:
            d = obj.read()
            if d.m_Name == "entity_enemy_RecoilB":
                dump_go(d)
                found += 1
        except Exception:
            pass
print("stock entity_enemy_RecoilB count:", found)

print("=" * 70)
print("POC RECOILB (poc bundle)")
env2 = UnityPy.load(POC)
found = 0
for obj in env2.objects:
    if obj.type.name == "GameObject":
        try:
            d = obj.read()
            if d.m_Name == "entity_enemy_RecoilB":
                dump_go(d)
                found += 1
        except Exception:
            pass
print("poc entity_enemy_RecoilB count:", found)
