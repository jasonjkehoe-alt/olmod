using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace GameMod
{
    // Variant shader fix (Nov 28, 2026):
    // When MenuManager.gfx_shaders_simpler == 1 ("Simpler/Reduced Shaders"),
    // Robot.MakeRobotVariant() unconditionally sets:
    //   m_materials[i].shader = UIManager.gm.m_simple_robot_shader[0];
    // unlike sibling Robot.MaybeReplaceShader(), which exempts "fi*" materials:
    //   if (!RUtility.StringStartsWith(m_materials[i].name, "fi"))
    // Classic-bot materials are named "fi_mat_*", so the unconditional swap
    // replaces their Standard shader with m_simple_robot_shader[0] and renders
    // every variant classic bot solid bright pink.
    //
    // This transpiler replaces the single Material.set_shader call inside
    // Robot.MakeRobotVariant() with SetVariantShaderIfAllowed(), adding ONLY
    // the matching !RUtility.StringStartsWith(mat.name, "fi") guard.
    // All variant colors, stats, weapons, m_variant_texture handling, and
    // non-"fi" stock Overload bots remain completely untouched.
    [HarmonyPatch(typeof(Robot), "MakeRobotVariant")]
    public class Robot_MakeRobotVariant_VariantShaderFix
    {
        private static readonly MethodInfo kSetShader =
            AccessTools.Method(typeof(Material), "set_shader", new[] { typeof(Shader) });
        private static readonly MethodInfo kSetVariantShaderIfAllowed =
            AccessTools.Method(typeof(Robot_MakeRobotVariant_VariantShaderFix), "SetVariantShaderIfAllowed");

        public static void SetVariantShaderIfAllowed(Material mat, Shader shader)
        {
            if (mat == null)
            {
                return;
            }
            string name = mat.name;
            if (name == null || !RUtility.StringStartsWith(name, "fi"))
            {
                mat.shader = shader;
            }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> codes)
        {
            int replaced = 0;
            foreach (CodeInstruction code in codes)
            {
                if (code.opcode == OpCodes.Callvirt && kSetShader != null && kSetShader.Equals(code.operand))
                {
                    code.opcode = OpCodes.Call;
                    code.operand = kSetVariantShaderIfAllowed;
                    replaced++;
                }
                yield return code;
            }
            if (replaced != 1)
            {
                Debug.LogError("[VariantShaderFix] Expected 1 Material.set_shader call in Robot.MakeRobotVariant, found " + replaced);
            }
        }
    }
}
