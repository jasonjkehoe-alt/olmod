using System;
using System.Globalization;
using System.Reflection;

// Dec 26 2026 no-shift harness: dumps D3Difficulty pure
// values per Overload tier 0..5 from the DLL under test.
// Python verifier compares against D3 difficulty.cpp
// parsed independently. ASCII only.
class Harness
{
    static string F(object o)
    {
        return Convert.ToDouble(o).ToString("R",
            CultureInfo.InvariantCulture);
    }
    static int Main(string[] args)
    {
        Assembly a = Assembly.LoadFrom(args[0]);
        Type t = a.GetType("GameMod.D3Difficulty");
        if (t == null) { Console.WriteLine("NO TYPE"); return 2; }
        string[] one = { "MapLevel", "RobotDamageScalar",
            "AiSpeed", "AiWeaponSpeed", "AiDodgePercent",
            "AiDodgeSpeed", "DodgeGoalScalar", "AiCircleDist",
            "AiVisDist", "HomingStrength",
            "ShieldEnergyScalar", "RobotDamageCorrection",
            "DestroyableDamageCorrection" };
        for (int d = 0; d <= 5; d++)
        {
            Console.Write("TIER " + d);
            foreach (string n in one)
            {
                MethodInfo m = t.GetMethod(n,
                    BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Static);
                object v = m.Invoke(null, new object[] { d });
                Console.Write(" " + n + "=" + F(v));
            }
            MethodInfo ds = t.GetMethod("DrivenSpeed",
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static);
            Console.Write(" DrivenSpeed100=" + F(ds.Invoke(null,
                new object[] { 100f, d })));
            MethodInfo cf = t.GetMethod("CombatFieldSpeed",
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static);
            Console.Write(" CombatField100=" + F(cf.Invoke(null,
                new object[] { 100f, d })));
            Console.WriteLine();
        }
        return 0;
    }
}
