using System;
using HarmonyLib;
using UnityEngine;

namespace GameMod
{
    // Track D (Dec 16 2026 L2 flight): 37 NullReferenceExceptions
    // in Destroyable.PrepareForDamage <- Destroyable.Start, all
    // before gameplay. Stock PrepareForDamage clones every
    // renderer sharedMaterial slot with new Material(slot); a
    // null slot throws, aborting Start (damage glow/material
    // list never built). The 37 are exactly the prisoner guys
    // (Sittingguy x21 + Cornerguy x16): poc entity_mine_46/47
    // carry many {fileID: 0} null material slots (submeshes
    // with no D3 texture), while controls mine48-52/14/19 have
    // real material GUIDs in every slot. The Dec 15 universal
    // destroyable-clutter marking put a root Destroyable on
    // the guys, exposing the null slots to stock code.
    //
    // Universal guard, not a guy special case: before any
    // Destroyable.Start, replace null sharedMaterial slots in
    // its hierarchy with one shared invisible material
    // (Particles/Alpha Blended, tint alpha 0 -- a shader the
    // stock game already ships, so no stripping risk). Null
    // slots render nothing today; alpha 0 preserves that.
    // Stock PrepareForDamage then clones/reassigns normally,
    // including its name-based GetMaterialIndex (the dummy
    // name is unique). Fail open: any error leaves stock
    // behaviour untouched and logs once.
    [HarmonyPatch(typeof(Destroyable), "Start")]
    public static class Destroyable_Start_NullMaterialFix
    {
        private const string kTag = "[DestroyableNullMat]";
        private static Material s_invisible;
        private static bool s_loggedFail;
        private static int s_repairedObjects;
        private static int s_repairedSlots;

        private static Material Invisible()
        {
            if (s_invisible != null)
                return s_invisible;
            Shader shader = PocPreload.ShaderFor(
                "Particles/Alpha Blended");
            if (shader == null)
                return null;
            s_invisible = new Material(shader);
            s_invisible.name = "d3_null_slot_invisible";
            if (s_invisible.HasProperty("_TintColor"))
                s_invisible.SetColor("_TintColor",
                    new Color(0f, 0f, 0f, 0f));
            return s_invisible;
        }

        static void Prefix(Destroyable __instance)
        {
            try
            {
                if (__instance == null)
                    return;
                Renderer[] renderers =
                    __instance.GetComponentsInChildren<Renderer>(true);
                int fixedHere = 0;
                foreach (Renderer renderer in renderers)
                {
                    if (renderer == null)
                        continue;
                    Material[] shared = renderer.sharedMaterials;
                    if (shared == null || shared.Length == 0)
                        continue;
                    bool dirty = false;
                    for (int i = 0; i < shared.Length; i++)
                    {
                        if (shared[i] == null)
                        {
                            Material dummy = Invisible();
                            if (dummy == null)
                                return;
                            shared[i] = dummy;
                            dirty = true;
                            fixedHere++;
                        }
                    }
                    if (dirty)
                        renderer.sharedMaterials = shared;
                }
                if (fixedHere > 0)
                {
                    s_repairedObjects++;
                    s_repairedSlots += fixedHere;
                    if (s_repairedObjects == 1 ||
                        s_repairedObjects % 25 == 0)
                        Debug.Log(kTag + " repaired null material" +
                            " slot(s) on " + __instance.name +
                            " (+" + fixedHere + " slot(s); total " +
                            s_repairedObjects + " object(s), " +
                            s_repairedSlots + " slot(s))");
                }
            }
            catch (Exception ex)
            {
                if (!s_loggedFail)
                {
                    s_loggedFail = true;
                    Debug.Log(kTag + " repair failed (fail open): " +
                        ex.Message);
                }
            }
        }
    }
}
