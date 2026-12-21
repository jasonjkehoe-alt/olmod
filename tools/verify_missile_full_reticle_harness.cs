using System;
using System.Reflection;
class H {
    static int fails = 0;
    static void Check(bool ok, string label) {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
        if (!ok) fails++;
    }
    static object Call(Type t, string name, params object[] args) {
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public);
        return m.Invoke(null, args);
    }
    static int Main(string[] argv) {
        Assembly a = Assembly.LoadFrom(argv[0]);
        Type full = a.GetType("GameMod.D3PickupFull");
        Type ret = a.GetType("GameMod.D3Reticle");
        Type sec = a.GetType("GameMod.PlayerSecondaries");
        Check(full != null && ret != null && sec != null,
            "types present");
        string[] expect = {
            "Concussion Missiles Full", "Homing Missiles Full",
            "Impact Mortars Full", "Smart Missiles Full",
            "Mega Missiles Full", "Frag Missiles Full",
            "Guided Missiles Full", "Napalm Rockets Full",
            "Cyclone Missiles Full",
            "Black Shark Missiles Full" };
        for (int i = 0; i < 10; i++)
            Check(expect[i] == (string)Call(full,
                "SecondaryMessage", i),
                "secondary full msg " + i);
        Check("Vauss Cannon full" == (string)Call(full,
            "PrimaryMessage", 1), "vauss full msg");
        Check("Mass Driver full" == (string)Call(full,
            "PrimaryMessage", 6), "massdriver full msg");
        Check("Napalm Cannon full" == (string)Call(full,
            "PrimaryMessage", 7), "napalm full msg");
        Check(null == Call(full, "PrimaryMessage", 3),
            "plasma no full msg (energy gun)");
        Check((bool)Call(full, "ShouldShow", -1f, 100f),
            "throttle first show");
        Check(!(bool)Call(full, "ShouldShow", 100f, 104.9f),
            "throttle suppress <5s");
        Check((bool)Call(full, "ShouldShow", 100f, 105f),
            "throttle show at 5s");
        // GrantDecision: owned+full refuses, partial accepts
        object[] g = { true, 15, 15, 4, null };
        MethodInfo gd = sec.GetMethod("GrantDecision",
            BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public);
        gd.Invoke(null, g);
        Check(!(bool)g[4], "concussion full grant refused");
        object[] g2 = { true, 14, 15, 4, null };
        object pool = gd.Invoke(null, g2);
        Check((bool)g2[4] && (int)pool == 15,
            "partial grant accepted capped at 15");
        // Reticle elements
        Check("ret_pr1b" == (string)Call(ret, "ElementName",
            true, 1, true), "prim gp1 on");
        Check("ret_pr13a" == (string)Call(ret, "ElementName",
            true, 3, false), "prim gp3 off");
        Check(null == Call(ret, "ElementName", true, 0, true),
            "prim gp0 absent (ret_pr0 not in hogs)");
        Check("ret_pr5b" == (string)Call(ret, "ElementName",
            true, 8, true), "massdriver centre on");
        Check("ret_se0b" == (string)Call(ret, "ElementName",
            false, 0, true), "sec gp0 on");
        Check(0 == (int)Call(ret, "ElementX", true, 1, 128),
            "align l x=0");
        Check(128 == (int)Call(ret, "ElementX", true, 2, 128),
            "align r x=quad");
        Check(64 == (int)Call(ret, "ElementX", false, 0, 128),
            "align c x=half quad");
        Console.WriteLine("HARNESS FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
