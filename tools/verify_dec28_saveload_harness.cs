using System;
using System.Reflection;

// Dec 28 2026 save/load identity harness. Drives the
// exact DLL pure decisions. Key case: stock respawn
// renamed by ObjectMapping to the saved D3 prefab name,
// no graft child -> must decide GRAFT (2), never
// already-d3 (1). Live 99461A73 returns 1 (bad control).
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }
    static int Main(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        BindingFlags bf = BindingFlags.Static |
            BindingFlags.NonPublic |
            BindingFlags.Public;
        Type rec = asm.GetType("GameMod.D3LoadReconciler");
        Check("D3LoadReconciler present", rec != null);
        Type sri = asm.GetType(
            "GameMod.D3SaveRobotIdentity");
        Check("D3SaveRobotIdentity present", sri != null);
        if (sri != null)
        {
            MethodInfo decide = sri.GetMethod(
                "DecideRestore", bf);
            Check("DecideRestore present", decide != null);
            if (decide != null)
            {
                // Renamed stock respawn (the Dec 28 bug):
                // live name == saved prefab, no graft.
                int d = (int)decide.Invoke(null,
                    new object[] { "entity_enemy_bladesa",
                        "entity_enemy_bladesa", false,
                        false });
                Check("renamed respawn grafts (d=" + d +
                    ")", d == 2);
                int d2 = (int)decide.Invoke(null,
                    new object[] { "entity_enemy_bladesa",
                        "entity_enemy_BladesA(Clone)",
                        false, false });
                Check("stock clone grafts", d2 == 2);
                int d3 = (int)decide.Invoke(null,
                    new object[] { "entity_enemy_bladesa",
                        "entity_enemy_bladesa", false,
                        true });
                Check("dressed body latch-only", d3 == 1);
                int d4 = (int)decide.Invoke(null,
                    new object[] { "entity_enemy_bladesa",
                        "entity_enemy_bladesa", true,
                        false });
                Check("guidebot skipped", d4 == 0);
            }
        }
        if (rec != null)
        {
            MethodInfo db = rec.GetMethod("DecideBody", bf);
            Check("DecideBody present", db != null);
            if (db != null)
            {
                Check("undressed grafts", (int)db.Invoke(
                    null, new object[] { false, true,
                        false, false, false }) == 2);
                Check("gname graft dressed", (int)db.Invoke(
                    null, new object[] { false, true,
                        true, false, false }) == 1);
                Check("carrier graft dressed",
                    (int)db.Invoke(null, new object[] {
                        false, true, false, true,
                        false }) == 1);
                Check("placed poc dressed", (int)db.Invoke(
                    null, new object[] { false, true,
                        false, false, true }) == 1);
                Check("no identity skipped", (int)db.Invoke(
                    null, new object[] { false, false,
                        false, false, false }) == 0);
                Check("guidebot skipped", (int)db.Invoke(
                    null, new object[] { true, true,
                        false, false, false }) == 0);
            }
            foreach (string m in new string[] {
                "BodyDressed", "ReconcileRobot",
                "SweepUndressed", "HasPlacedBody" })
                Check("D3LoadReconciler." + m + " present",
                    rec.GetMethod(m, bf) != null);
        }
        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
