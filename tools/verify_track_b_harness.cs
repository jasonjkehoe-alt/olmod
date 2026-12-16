using System;
using System.Reflection;

// Track B harness: drives the SHIPPED pure helpers in a GameMod.dll
// (live = failing control, helpers missing; staged = fixed).
// No Unity icalls: only static pure math / name predicates.
public static class VerifyTrackBHarness
{
    private static object Call(Type t, string name, params object[] args)
    {
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        if (m == null) return null;
        return m.Invoke(null, args);
    }

    public static int Main(string[] args)
    {
        try
        {
            Assembly asm = Assembly.LoadFrom(args[0]);
            Type face = asm.GetType("GameMod.FaceSwapScheduleMath");
            Type matcen = asm.GetType("GameMod.MatcenD3BotFix");
            bool faceHelpers = face != null &&
                face.GetMethod("ShouldApplyStage",
                    BindingFlags.Public | BindingFlags.Static) != null &&
                face.GetMethod("ScrollStageIndex",
                    BindingFlags.Public | BindingFlags.Static) != null;
            bool matcenHelpers = matcen != null &&
                matcen.GetMethod("GraftPlanValid",
                    BindingFlags.NonPublic | BindingFlags.Static) != null &&
                matcen.GetMethod("IsPocBodyName",
                    BindingFlags.NonPublic | BindingFlags.Static) != null;
            Console.WriteLine("HELPER face=" + faceHelpers +
                " matcen=" + matcenHelpers);
            if (faceHelpers)
            {
                Console.WriteLine("APPLY entry=" +
                    Call(face, "ShouldApplyStage", -1, 0, true) +
                    " sameGuardFlipped=" +
                    Call(face, "ShouldApplyStage", 0, 0, false) +
                    " dueHeld=" +
                    Call(face, "ShouldApplyStage", 0, 1, false) +
                    " duePass=" +
                    Call(face, "ShouldApplyStage", 0, 1, true));
                Console.WriteLine("SCROLLIDX appliedGuardFlipped=" +
                    Call(face, "ScrollStageIndex", 0, 0, false) +
                    " noneAppliedHeld=" +
                    Call(face, "ScrollStageIndex", -1, 0, false) +
                    " holdPrevious=" +
                    Call(face, "ScrollStageIndex", 0, 1, false) +
                    " duePass=" +
                    Call(face, "ScrollStageIndex", 0, 1, true));
                // Console simulation: stage 0 DataScroll slide_v=1,
                // guard true only at t=0 (script flips its flag
                // right after entry), due stage 0 until t=6.
                int applied = -1;
                string offsets = "";
                for (int i = 0; i <= 12; i++)
                {
                    float t = i * 0.5f;
                    int due = t < 6f ? 0 : 1;
                    bool guard = t == 0f || due == 1;
                    if ((bool)Call(face, "ShouldApplyStage",
                            applied, due, guard))
                        applied = due;
                    int scrollIdx = (int)Call(face,
                        "ScrollStageIndex", applied, due, guard);
                    float offset = scrollIdx == 0
                        ? (float)Call(face, "ScrollOffset",
                            1f, 1f, t)
                        : 0f;
                    offsets += offset.ToString("0.00") + " ";
                }
                Console.WriteLine("OFFSETS " + offsets.Trim());
            }
            if (matcenHelpers)
            {
                Console.WriteLine("GRAFTPLAN rig=" +
                    Call(matcen, "GraftPlanValid", true, 16, 0, true) +
                    " noCollider=" +
                    Call(matcen, "GraftPlanValid", true, 16, 0, false) +
                    " noRenderers=" +
                    Call(matcen, "GraftPlanValid", true, 0, 0, true) +
                    " badRenderer=" +
                    Call(matcen, "GraftPlanValid", true, 16, 1, true) +
                    " noBody=" +
                    Call(matcen, "GraftPlanValid", false, 16, 0, true));
                Console.WriteLine("NAMES body=" +
                    Call(matcen, "IsPocBodyName", "body") +
                    " moving=" +
                    Call(matcen, "IsPocBodyName", "moving_sm0") +
                    " track=" +
                    Call(matcen, "IsTrackChildName", "moving_sm13") +
                    " graftNew=" +
                    Call(matcen, "IsGraftChildName", "D3MatcenBody") +
                    " graftLegacy=" +
                    Call(matcen, "IsGraftChildName", "D3SquidBody") +
                    " stock=" +
                    Call(matcen, "IsGraftChildName", "bot_Recoil_B"));
            }
            Console.WriteLine("DONE");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("THREW " + ex);
            return 1;
        }
    }
}
