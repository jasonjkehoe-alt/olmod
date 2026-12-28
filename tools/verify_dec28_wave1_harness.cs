// Dec 28 wave1 flight-blockers harness: pure decisions +
// consumer presence. Bad controls: unit4 staged B0C178EF
// + live A94BCCEC (expect FAILS > 0).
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
    static bool IsTrue(object v) { return v is bool && (bool)v; }
    static float AsFloat(object v)
    {
        return v is float ? (float)v : float.NaN;
    }
    static void Main(string[] args)
    {
        byte[] bytes = File.ReadAllBytes(args[0]);
        byte[] shifted = new byte[bytes.Length - 1];
        Array.Copy(bytes, 1, shifted, 0, shifted.Length);
        string text = Encoding.ASCII.GetString(bytes) +
            Encoding.Unicode.GetString(bytes) +
            Encoding.Unicode.GetString(shifted);
        Assembly a = Assembly.Load(bytes);

        // Wind force: terminal 30*0.2=6 m/s, approach only.
        float d0 = AsFloat(Call(a, "GameMod.D3WindCore",
            "WindVelocityDelta", 0f, 30f, 1f));
        Check("wind delta from rest toward 6m/s",
            d0 > 4f && d0 < 6f, d0);
        float d1 = AsFloat(Call(a, "GameMod.D3WindCore",
            "WindVelocityDelta", 6f, 30f, 1f));
        Check("wind delta zero at terminal",
            Math.Abs(d1) < 0.01f, d1);
        float d2 = AsFloat(Call(a, "GameMod.D3WindCore",
            "WindVelocityDelta", -10f, 30f, 0.016f));
        Check("wind delta opposes escape, small per frame",
            d2 > 0f && d2 < 1f, d2);

        // Trails: D3 smoke never tracked; missile class.
        Check("trail rsa not tracked",
            !IsTrue(Call(a, "GameMod.D3WeaponTrail",
                "ShouldTrack", "rsa")), "");
        Check("trail empty not tracked",
            !IsTrue(Call(a, "GameMod.D3WeaponTrail",
                "ShouldTrack", "")), "");
        Check("missile class cyclone",
            IsTrue(Call(a, "GameMod.D3MissileTrailCore",
                "IsMissileClassWeapon", "Cyclone Pack")), "");
        Check("missile class homing",
            IsTrue(Call(a, "GameMod.D3MissileTrailCore",
                "IsMissileClassWeapon", "Homing Missile")), "");
        Check("bolt not missile class",
            !IsTrue(Call(a, "GameMod.D3MissileTrailCore",
                "IsMissileClassWeapon", "Laser")), "");
        Check("plasma not missile class",
            !IsTrue(Call(a, "GameMod.D3MissileTrailCore",
                "IsMissileClassWeapon", "Robot Plasma")), "");

        // GuideBot plan rate limit.
        Check("plan due forced",
            IsTrue(Call(a, "GameMod.GuidebotBnodeNavCore",
                "PlanDue", 10f, 10f, true)), "");
        Check("plan not due inside interval",
            !IsTrue(Call(a, "GameMod.GuidebotBnodeNavCore",
                "PlanDue", 10.2f, 10f, false)), "");
        Check("plan due after interval",
            IsTrue(Call(a, "GameMod.GuidebotBnodeNavCore",
                "PlanDue", 10.5f, 10f, false)), "");
        // Wheel sectors all selectable (pure angle map).
        bool sectors = true;
        for (int i = 0; i < 12; i++)
        {
            double ang = i * Math.PI / 6.0;
            object v = Call(a, "GameMod.GuideBotCommands",
                "SectorForAngle", (float)Math.Sin(ang),
                (float)Math.Cos(ang));
            if (!(v is int) || (int)v != i) sectors = false;
        }
        Check("wheel 12 sectors map", sectors, "");

        // Automap explored + outside return.
        Check("automap mark near",
            IsTrue(Call(a, "GameMod.AutomapExplored",
                "ShouldMark", 10f, false)), "");
        Check("automap no mark far",
            !IsTrue(Call(a, "GameMod.AutomapExplored",
                "ShouldMark", 100f, false)), "");
        Check("automap no remark visible",
            !IsTrue(Call(a, "GameMod.AutomapExplored",
                "ShouldMark", 10f, true)), "");
        Check("outside return after 3s",
            IsTrue(Call(a, "GameMod.D3OutsideWorldGuard",
                "ShouldReturn", 3.5f, 42)), "");
        Check("outside no return early",
            !IsTrue(Call(a, "GameMod.D3OutsideWorldGuard",
                "ShouldReturn", 1f, 42)), "");
        Check("outside no return no last seg",
            !IsTrue(Call(a, "GameMod.D3OutsideWorldGuard",
                "ShouldReturn", 9f, -1)), "");

        foreach (string s in new string[] {
            "room wind force", "energy_centers",
            "GUIDEBOT GOING AWAY", "open analog",
            "explored marking live",
            "robot returned", "FindEnergyCenter" })
            Check("consumer string " + s,
                text.Contains(s), "");
        Console.WriteLine("FAILS: " + fails);
    }
}
