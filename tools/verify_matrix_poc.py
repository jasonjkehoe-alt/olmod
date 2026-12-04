r"""V6 evidence re-run for the matcen squid collider verifier: read the
SHIPPED files (not memory) and assert the facts the fix rests on.
  - globalgamemanagers TagManager: layer 11=Enemy_Mesh, 12=Player_Proj,
    13=Enemy_Proj, 15=Enemy_Level.
  - globalgamemanagers PhysicsManager m_LayerCollisionMatrix: row 12
    (Player_Proj) collides with 11, NOT with 15, NOT with 0; row 11
    collides with 12; row 13 does NOT collide with 11.
  - poc bundle entity_enemy_RecoilB body GO: layer 11, SphereCollider
    center=(0.0193,-0.7085,-0.0075) r=0.77 isTrigger=False.
  - stock resources.assets entity_enemy_RecoilB _level_collider GO:
    layer 15, capsule+sphere, both isTrigger=False.
Prints CHECK lines; exit 0 iff all pass.
Usage: C:\Python314\python.exe D:\temp\verify_matrix_poc.py
"""
import sys
import UnityPy

GGM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\globalgamemanagers"
RES = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\resources.assets"
POC = r"C:\ProgramData\Revival\Overload\poc\windows\poc"

fails = []

def check(label, ok, detail=""):
    print("  [%s] %s%s" % ("PASS" if ok else "FAIL", label, (" -- " + str(detail)) if detail else ""))
    if not ok:
        fails.append(label)

env = UnityPy.load(GGM)
layers = None
matrix = None
for obj in env.objects:
    if obj.type.name == "TagManager":
        layers = obj.read().layers
    elif obj.type.name == "PhysicsManager":
        matrix = obj.read().m_LayerCollisionMatrix
check("TagManager layers found", layers is not None)
check("PhysicsManager matrix found (32 rows)", matrix is not None and len(matrix) == 32)
if layers is not None:
    check("layer 11 == Enemy_Mesh", layers[11] == "Enemy_Mesh", layers[11])
    check("layer 12 == Player_Proj", layers[12] == "Player_Proj", layers[12])
    check("layer 13 == Enemy_Proj", layers[13] == "Enemy_Proj", layers[13])
    check("layer 15 == Enemy_Level", layers[15] == "Enemy_Level", layers[15])
if matrix is not None:
    def collides(a, b):
        return (matrix[a] >> b) & 1 == 1
    check("matrix[12] collides with 11 (Player_Proj vs Enemy_Mesh)", collides(12, 11))
    check("matrix[12] does NOT collide with 15 (Player_Proj vs Enemy_Level)", not collides(12, 15))
    check("matrix[12] does NOT collide with 0 (Player_Proj vs Default)", not collides(12, 0))
    check("matrix[11] collides with 12 (symmetric)", collides(11, 12))
    check("matrix[15] does NOT collide with 12 (symmetric)", not collides(15, 12))
    check("matrix[13] does NOT collide with 11 (Enemy_Proj vs Enemy_Mesh)", not collides(13, 11))

env2 = UnityPy.load(POC)
found_body = False
for obj in env2.objects:
    if obj.type.name == "GameObject":
        try:
            d = obj.read()
            if d.m_Name == "entity_enemy_RecoilB":
                t = d.m_Transform.read()
                for child in t.m_Children:
                    cd = child.read()
                    g = cd.m_GameObject.read()
                    if g.m_Name == "body":
                        check("poc body GO layer == 11", g.m_Layer == 11, g.m_Layer)
                        for comp in g.m_Components:
                            try:
                                c = comp.read()
                                if type(c).__name__ == "SphereCollider":
                                    found_body = True
                                    ctr = (round(c.m_Center.x, 4), round(c.m_Center.y, 4), round(c.m_Center.z, 4))
                                    check("poc body collider center == (0.0193,-0.7085,-0.0075)",
                                          ctr == (0.0193, -0.7085, -0.0075), ctr)
                                    check("poc body collider radius == 0.77", abs(c.m_Radius - 0.77) < 1e-4, c.m_Radius)
                                    check("poc body collider isTrigger == False", c.m_IsTrigger is False, c.m_IsTrigger)
                            except Exception:
                                pass
        except Exception:
            pass
check("poc body SphereCollider found", found_body)

env3 = UnityPy.load(RES)
found_lc = False
for obj in env3.objects:
    if obj.type.name == "GameObject":
        try:
            d = obj.read()
            if d.m_Name == "entity_enemy_RecoilB":
                t = d.m_Transform.read()
                for child in t.m_Children:
                    cd = child.read()
                    g = cd.m_GameObject.read()
                    if g.m_Name == "_level_collider":
                        found_lc = True
                        check("stock _level_collider GO layer == 15", g.m_Layer == 15, g.m_Layer)
                        n = 0
                        for comp in g.m_Components:
                            try:
                                c = comp.read()
                                if type(c).__name__ in ("CapsuleCollider", "SphereCollider"):
                                    n += 1
                                    check("stock _level_collider %s isTrigger == False" % type(c).__name__,
                                          c.m_IsTrigger is False, c.m_IsTrigger)
                            except Exception:
                                pass
                        check("stock _level_collider has capsule+sphere (2 colliders)", n == 2, n)
        except Exception:
            pass
check("stock _level_collider GO found", found_lc)

print("V6: %s (%d checks)" % ("PASS" if not fails else "FAIL", 16))
sys.exit(0 if not fails else 1)
