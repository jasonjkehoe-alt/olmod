using System;
using System.IO;
using System.Reflection;

// Harness: Dec 22 2026 countermeasure default bindings,
// KEYBOARD ONLY (Jason 21:45 CT). Drives the exact built
// GameMod.dll pure decision core
// CountermeasureDefaultBindings: keyboard candidate
// scan + decide (F7 wheel / V drop, F8 = QUICKSAVE),
// and proves the controller-default machinery is
// ABSENT (no template constants, no joy decision core).
// Bad control = pre-removal bundle DLL (controller
// defaults present) or evening DLL (core absent):
// either must FAIL.
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }

    static Type core;
    static MethodInfo kbFree, decideKb;

    static bool KbFree(int[] a, int[] k, int self,
        int candidate)
    {
        return (bool)kbFree.Invoke(null, new object[]
            { a, k, self, candidate });
    }
    static bool DecideKb(int kc0, int kc1, bool free)
    {
        return (bool)decideKb.Invoke(null,
            new object[] { kc0, kc1, free });
    }

    static int Main(string[] args)
    {
        string dll = args.Length > 0 ? args[0] : "";
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve +=
            (s, e) =>
            {
                string p = Path.Combine(dir,
                    new AssemblyName(e.Name).Name +
                    ".dll");
                return File.Exists(p)
                    ? Assembly.LoadFrom(p) : null;
            };
        Assembly asm = Assembly.LoadFrom(dll);
        core = asm.GetType(
            "GameMod.CountermeasureDefaultBindings");
        Check("core type present", core != null);
        if (core == null)
        {
            Console.WriteLine("FAILS: " + fails);
            return 1;
        }
        BindingFlags bf = BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;
        kbFree = core.GetMethod(
            "KeyboardCandidateFree", bf);
        decideKb = core.GetMethod("DecideKeyboard", bf);
        Check("keyboard core methods present",
            kbFree != null && decideKb != null);

        // Controller defaults ABSENT (Jason 21:45 CT
        // keyboard only): no template constants, no
        // joy decision/apply machinery in the DLL.
        Check("no TemplateBackView field",
            core.GetField("TemplateBackView", bf) == null);
        Check("no TemplateDPadLeft field",
            core.GetField("TemplateDPadLeft", bf) == null);
        Check("no ClassifyJoySlot method",
            core.GetMethod("ClassifyJoySlot", bf) == null);
        Check("no JoyCandidateFree method",
            core.GetMethod("JoyCandidateFree", bf) == null);
        Check("no DecideJoyTemplate method",
            core.GetMethod("DecideJoyTemplate", bf) == null);
        Check("no ApplyJoyDefault method",
            core.GetMethod("ApplyJoyDefault", bf) == null);
        Check("no controller-connected hook type",
            asm.GetType("GameMod.CountermeasureDefaults" +
                "_Connected") == null);

        // Keyboard: F7=288, V=118, F8=289 QUICKSAVE.
        int[] ka = { 28, 32, 29, 31, 30, 18, 22, 21 };
        int[] kk = { 289, 286, 290, 291, 98, 102, 122, 9 };
        Check("F7 free vs stock kb",
            KbFree(ka, kk, 67, 288));
        Check("V free vs stock kb",
            KbFree(ka, kk, 68, 118));
        Check("F8 taken by QUICKSAVE (old fallback bug)",
            !KbFree(ka, kk, 68, 289));
        Check("kb default when unbound+free",
            DecideKb(0, 0, true));
        Check("kb preserved when bound",
            !DecideKb(288, 0, true) &&
            !DecideKb(0, 118, true));
        Check("kb skipped when candidate taken",
            !DecideKb(0, 0, false));

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
