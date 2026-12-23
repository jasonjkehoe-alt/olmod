using System;
using System.IO;
using System.Reflection;

// Harness: Dec 22 2026 countermeasure default bindings
// (Jason 20:40 CT: shouldn't hunt bindings for
// Gunboy/chaff). Drives the exact built GameMod.dll
// pure decision core CountermeasureDefaultBindings:
// slot classification (valid / deliberate-clear
// sentinel / never-bound), joy candidate conflict
// scan (menu actions excluded, stock D-Pad sharing),
// keyboard candidate scan, DROP-first/WHEEL-second
// template choice with fallback, preserve-existing.
// Bad control = pre-fix base DLL (type absent -> FAIL).
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }

    static Type core;
    static MethodInfo classify, joyFree, kbFree,
        decideJoy, decideKb;

    static int Classify(int c, int t, int n)
    {
        return (int)classify.Invoke(null,
            new object[] { c, t, n });
    }
    static bool JoyFree(int[] a, int[] c, int[] t,
        int[] n, int self, int controller, int control)
    {
        return (bool)joyFree.Invoke(null, new object[]
            { a, c, t, n, self, controller, control });
    }
    static bool KbFree(int[] a, int[] k, int self,
        int candidate)
    {
        return (bool)kbFree.Invoke(null, new object[]
            { a, k, self, candidate });
    }
    static int DecideJoy(int s0, int s1, int[] cand,
        bool[] mapped, bool[] free)
    {
        return (int)decideJoy.Invoke(null, new object[]
            { s0, s1, cand, mapped, free });
    }
    static bool DecideKb(int kc0, int kc1, bool free)
    {
        return (bool)decideKb.Invoke(null,
            new object[] { kc0, kc1, free });
    }

    // Stock gamepad defaults snapshot (template ->
    // physical assumed identity for the sim; controller
    // 0): gameplay buttons A4 B5 X7 Y8 LB10 LT11 RB12
    // RT13 LS17 RS18 DPadUp19 DPadRight20 DPadDown21,
    // menu MENU_LEFT47=DPadLeft22, MENU_RIGHT48=20,
    // MENU_UP45=19, MENU_DOWN46=21, PAUSE58=Start15.
    static void StockSnapshot(out int[] a, out int[] c,
        out int[] t, out int[] n)
    {
        int[] acts = { 12, 13, 16, 17, 10, 11, 15, 14,
            19, 18, 20, 22, 21, 47, 48, 45, 46, 58 };
        int[] btns = { 7, 4, 5, 8, 10, 11, 12, 13,
            17, 18, 19, 20, 21, 22, 20, 19, 21, 15 };
        a = acts;
        c = new int[acts.Length];
        t = new int[acts.Length];
        n = btns;
        for (int i = 0; i < acts.Length; i++)
        {
            c[i] = 0;
            t[i] = 1;
        }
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
        classify = core.GetMethod("ClassifyJoySlot", bf);
        joyFree = core.GetMethod("JoyCandidateFree", bf);
        kbFree = core.GetMethod(
            "KeyboardCandidateFree", bf);
        decideJoy = core.GetMethod("DecideJoyTemplate",
            bf);
        decideKb = core.GetMethod("DecideKeyboard", bf);
        Check("core methods present", classify != null &&
            joyFree != null && kbFree != null &&
            decideJoy != null && decideKb != null);
        Check("template constants Back=14 DPadLeft=22",
            (int)core.GetField("TemplateBackView", bf)
                .GetValue(null) == 14 &&
            (int)core.GetField("TemplateDPadLeft", bf)
                .GetValue(null) == 22);

        // Slot classification.
        Check("classify never-bound zero (soup CM)",
            Classify(0, 0, 0) == 0);
        Check("classify deliberate clear sentinel",
            Classify(-1, 0, -1) == 2);
        Check("classify valid button",
            Classify(0, 1, 22) == 1);
        Check("classify valid axis",
            Classify(0, 2, 0) == 1);
        Check("classify unmapped attempt retryable",
            Classify(0, 1, -1) == 0);

        // Conflict scan vs stock defaults.
        int[] a, c, t, n;
        StockSnapshot(out a, out c, out t, out n);
        Check("DPadLeft free vs stock (menu excluded)",
            JoyFree(a, c, t, n, 68, 0, 22));
        Check("Back free vs stock",
            JoyFree(a, c, t, n, 67, 0, 14));
        Check("DPadRight taken by HOLOGUIDE",
            !JoyFree(a, c, t, n, 68, 0, 20));
        Check("A taken by ROLL_RIGHT_90",
            !JoyFree(a, c, t, n, 68, 0, 4));
        Check("Start free in gameplay scan (menu PAUSE)",
            JoyFree(a, c, t, n, 68, 0, 15));
        Check("other controller button free",
            JoyFree(a, c, t, n, 68, 1, 20));

        // Fresh pilot (soup zero / soupist absent):
        // DROP first -> DPadLeft, then WHEEL -> Back.
        int drop = DecideJoy(0, 0,
            new int[] { 22, 14 },
            new bool[] { true, true },
            new bool[] {
                JoyFree(a, c, t, n, 68, 0, 22),
                JoyFree(a, c, t, n, 68, 0, 14) });
        Check("fresh DROP = DPadLeft 22", drop == 22);
        // Snapshot now includes DROP=22.
        int[] a2 = new int[a.Length + 1];
        int[] c2 = new int[a.Length + 1];
        int[] t2 = new int[a.Length + 1];
        int[] n2 = new int[a.Length + 1];
        Array.Copy(a, a2, a.Length);
        Array.Copy(c, c2, a.Length);
        Array.Copy(t, t2, a.Length);
        Array.Copy(n, n2, a.Length);
        a2[a.Length] = 68; c2[a.Length] = 0;
        t2[a.Length] = 1; n2[a.Length] = 22;
        int wheel = DecideJoy(0, 0,
            new int[] { 14, 22 },
            new bool[] { true, true },
            new bool[] {
                JoyFree(a2, c2, t2, n2, 67, 0, 14),
                JoyFree(a2, c2, t2, n2, 67, 0, 22) });
        Check("fresh WHEEL = Back 14", wheel == 14);

        // Preserve existing user bindings.
        Check("user-bound DROP preserved",
            DecideJoy(1, 0, new int[] { 22, 14 },
                new bool[] { true, true },
                new bool[] { true, true }) == -1);
        Check("user-bound alt slot preserved",
            DecideJoy(0, 1, new int[] { 14, 22 },
                new bool[] { true, true },
                new bool[] { true, true }) == -1);
        // Deliberate clear respected (either slot).
        Check("cleared DROP respected",
            DecideJoy(2, 0, new int[] { 22, 14 },
                new bool[] { true, true },
                new bool[] { true, true }) == -2);
        Check("cleared alt slot respected",
            DecideJoy(0, 2, new int[] { 14, 22 },
                new bool[] { true, true },
                new bool[] { true, true }) == -2);
        // Fallbacks.
        Check("DPadLeft taken -> DROP falls back Back",
            DecideJoy(0, 0, new int[] { 22, 14 },
                new bool[] { true, true },
                new bool[] { false, true }) == 14);
        Check("Back unmapped -> WHEEL falls back DPadLeft",
            DecideJoy(0, 0, new int[] { 14, 22 },
                new bool[] { false, true },
                new bool[] { false, true }) == 22);
        Check("both taken/unmapped -> unbound -3",
            DecideJoy(0, 0, new int[] { 22, 14 },
                new bool[] { true, false },
                new bool[] { false, false }) == -3);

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
