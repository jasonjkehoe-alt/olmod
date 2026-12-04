r"""Poc proof for the rotator lens (V6 of verify_rotator_lens.py).

Reads the LIVE poc bundle (not the fix, not the DLL) and prints the
entity_mine_15 (fixedrotatinglight02) prefab's mesh + material slots.
Machine-readable output, one line per fact:

  MESH name=<mesh> submeshes=<n>
  SLOT <i> mat=<name> tex=<main texture> emission=<r>,<g>,<b> keyword=<kw or ->

Run on DarkCort: C:\Python314\python.exe tools\probe_rotator_lens_poc.py
"""
import UnityPy

BUNDLE = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PREFAB_PATH_ID = -8189112577879875270  # assets/prefabs/entity_mine_15.prefab

env = UnityPy.load(BUNDLE)
by_id = {o.path_id: o for o in env.objects}


def tt(path_id):
    o = by_id.get(path_id)
    if o is None:
        return None, None
    try:
        return o.type.name, o.read_typetree()
    except Exception as e:
        return o.type.name, {"ERR": str(e)[:120]}


root_t, root_d = tt(PREFAB_PATH_ID)
assert root_t == "GameObject", "prefab root is not a GameObject: %r" % (root_t,)
for c in root_d.get("m_Component", []):
    ct, cd = tt(c["component"]["m_PathID"])
    if ct == "MeshFilter":
        mf = cd.get("m_Mesh", {})
        _, mfd = tt(mf.get("m_PathID"))
        print("MESH name=%s submeshes=%d" % (mfd.get("m_Name"), len(mfd.get("m_SubMeshes", []))))
    if ct == "MeshRenderer":
        for i, m in enumerate(cd.get("m_Materials", [])):
            _, md = tt(m["m_PathID"])
            sp = md.get("m_SavedProperties", {})
            colors = dict(sp.get("m_Colors") or [])
            em = colors.get("_EmissionColor", {})
            maintex = "-"
            for k, v in (sp.get("m_TexEnvs") or []):
                if k == "_MainTex":
                    t = v.get("m_Texture", {})
                    _, td = tt(t.get("m_PathID"))
                    maintex = td.get("m_Name") if isinstance(td, dict) else "?"
            kw = md.get("m_ShaderKeywords") or "-"
            print("SLOT %d mat=%s tex=%s emission=%s,%s,%s keyword=%s" % (
                i, md.get("m_Name"), maintex,
                em.get("r"), em.get("g"), em.get("b"), kw))
