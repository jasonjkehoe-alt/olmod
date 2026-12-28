// Dec 28 unit4 cheap-ready harness: pure decisions +
// consumer presence in staged DLL. Bad controls: unit3
// staged A4443943 + live A94BCCEC (expect FAILS > 0).
using System;
using System.IO;
using System.Reflection;
using System.Text;

class Harness
{
    static int fails;
    static void Check(string name, bool ok, object detail)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name +
            " " + detail);
        if (!ok) fails++;
    }
    static object Call(Assembly a, string type,
        string method, params object[] args)
    {
        Type t = a.GetType(type);
        if (t == null) return null;
        MethodInfo m = t.GetMethod(method,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        if (m == null) return null;
        try { return m.Invoke(null, args); }
        catch (Exception ex)
        {
            Console.WriteLine("CALLFAIL " + type + "." +
                method + " " + ex.InnerException);
            return null;
        }
    }
    static bool IsTrue(object v)
    {
        return v is bool && (bool)v;
    }
    static void Main(string[] args)
    {
        string path = args[0];
        byte[] bytes = File.ReadAllBytes(path);
        byte[] shifted = new byte[bytes.Length - 1];
        Array.Copy(bytes, 1, shifted, 0, shifted.Length);
        string text = Encoding.ASCII.GetString(bytes) +
            Encoding.Unicode.GetString(bytes) +
            Encoding.Unicode.GetString(shifted);
        Assembly a = Assembly.Load(bytes);

        // GuideBot powerups pure decisions.
        Check("rtype fires assist+held+due",
            IsTrue(Call(a, "GameMod.GuideBotCommands",
                "RTypeShouldFire", true, true, 10f, 9f)), "");
        Check("rtype no assist no fire",
            !IsTrue(Call(a, "GameMod.GuideBotCommands",
                "RTypeShouldFire", false, true, 10f, 9f)), "");
        Check("rtype not held no fire",
            !IsTrue(Call(a, "GameMod.GuideBotCommands",
                "RTypeShouldFire", true, false, 10f, 9f)), "");
        Check("rtype cadence gate",
            !IsTrue(Call(a, "GameMod.GuideBotCommands",
                "RTypeShouldFire", true, true, 9f, 10f)), "");
        Check("extinguish ready 1.5s spray in range",
            IsTrue(Call(a, "GameMod.GuideBotCommands",
                "ExtinguishReady", true, true, 3f, 1.5f)), "");
        Check("extinguish too far",
            !IsTrue(Call(a, "GameMod.GuideBotCommands",
                "ExtinguishReady", true, true, 5f, 2f)), "");
        Check("extinguish spray too short",
            !IsTrue(Call(a, "GameMod.GuideBotCommands",
                "ExtinguishReady", true, true, 3f, 1f)), "");

        // Consumer presence strings.
        string[] needles = {
            "obj_count_type", "room_damage",
            "portal_blockage_set", "obj_fire_weapon",
            "ai_goto_room", "roomdmg",
            "aPortalBlockageSet", "R-Type mimic",
            "GUIDEBOT EXTINGUISHED FIRE",
            "CountLiveByGname", "TickRoomDamage",
        };
        foreach (string n in needles)
            Check("consumer string " + n,
                text.Contains(n), "");
        // Wheel sector 8 remap: Energy Center label gone.
        Check("wheel Energy Center label gone",
            !text.Contains("Energy Center"), "");
        // Sound double-start: transpiler gone is a source
        // fact (comments do not reach the DLL); verified
        // on disk in MPSoundOcclusion.cs 598146e.
        Console.WriteLine("FAILS: " + fails);
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
