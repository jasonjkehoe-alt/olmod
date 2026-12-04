"""Layer names + physics collision matrix + projectile prefab layers.

1. globalgamemanagers: TagManager (layer names) + PhysicsManager
   (m_LayerCollisionMatrix) -- the matrix decides which layers' colliders
   can ever generate trigger/collision events with each other.
2. resources.assets: GameObjects with 'proj' in the name (projectile
   prefabs) + their layers, and any GO named _level_collider.
3. poc bundle: body GO local position + mesh bounds (to place the graft
   collider exactly where the poc body collider sits in root space).
Usage: C:\Python314\python.exe D:\temp\layer_matrix_inventory.py
"""
import UnityPy

GGM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\globalgamemanagers"
RES = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\resources.assets"
POC = r"C:\ProgramData\Revival\Overload\poc\windows\poc"

print("=" * 70)
print("globalgamemanagers object types:")
env = UnityPy.load(GGM)
types = {}
for obj in env.objects:
    types[obj.type.name] = types.get(obj.type.name, 0) + 1
for k in sorted(types):
    print("  ", k, types[k])

for obj in env.objects:
    if obj.type.name in ("TagManager", "PhysicsManager", "Physics2DSettings"):
        try:
            d = obj.read()
            print("-" * 60)
            print(obj.type.name)
            for attr in ("m_Layers", "layers", "m_LayerCollisionMatrix",
                         "m_LayerCollisionMatrixArray", "layerCollisionMatrix"):
                if hasattr(d, attr):
                    v = getattr(d, attr)
                    print("  ", attr, "=", v)
            # dump all public attrs that look relevant
            try:
                for k in dir(d):
                    if "ayer" in k or "ollision" in k or "ag" in k:
                        print("   attr", k, "=", getattr(d, k))
            except Exception as e:
                print("   dir ERR", e)
        except Exception as e:
            print(obj.type.name, "ERR", e)

print("=" * 70)
print("resources.assets: proj GameObjects + _level_collider GOs")
env2 = UnityPy.load(RES)
for obj in env2.objects:
    if obj.type.name == "GameObject":
        try:
            d = obj.read()
            n = d.m_Name.lower()
            if "proj" in n or n == "_level_collider":
                print("  GO %s layer=%s" % (d.m_Name, d.m_Layer))
        except Exception:
            pass

print("=" * 70)
print("poc: body GO local position + mesh bounds + body collider")
env3 = UnityPy.load(POC)
for obj in env3.objects:
    if obj.type.name == "GameObject":
        try:
            d = obj.read()
            if d.m_Name == "entity_enemy_RecoilB":
                t = d.m_Transform.read()
                for child in t.m_Children:
                    cd = child.read()
                    g = cd.m_GameObject.read()
                    if g.m_Name == "body":
                        lp = cd.m_LocalPosition
                        print("  body localPosition=(%.4f, %.4f, %.4f) layer=%s" % (lp.x, lp.y, lp.z, g.m_Layer))
        except Exception as e:
            print("  ERR", e)
for obj in env3.objects:
    if obj.type.name == "Mesh":
        try:
            d = obj.read()
            if d.m_Name == "mesh_enemy_squid":
                b = d.m_Bounds
                print("  mesh_enemy_squid bounds center=(%.4f, %.4f, %.4f) extent=(%.4f, %.4f, %.4f)" % (
                    b.m_Center.x, b.m_Center.y, b.m_Center.z,
                    b.m_Extent.x, b.m_Extent.y, b.m_Extent.z))
        except Exception:
            pass
for obj in env3.objects:
    if obj.type.name == "SphereCollider":
        try:
            d = obj.read()
            goname = d.m_GameObject.read().m_Name
            if goname in ("body", "_level_collider"):
                print("  SphereCollider go=%s center=(%.4f, %.4f, %.4f) r=%.4f isTrigger=%s" % (
                    goname, d.m_Center.x, d.m_Center.y, d.m_Center.z,
                    d.m_Radius, d.m_IsTrigger))
        except Exception:
            pass
