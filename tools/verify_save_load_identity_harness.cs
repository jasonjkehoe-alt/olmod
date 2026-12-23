using System;
using System.Collections;
using System.IO;
using System.Reflection;

// Harness: Dec 22 2026 save-load robot identity (Jason
// slot-6 L3 dome load gave default Overload bots).
// Drives the exact built GameMod.dll pure decisions in
// D3SaveRobotIdentity against a slot-6-equivalent save
// JSON: parse saved robot identity, match respawned
// stock clones (type + saved position, as stock
// deserialize produces) back to saved entries, decide
// graft/rename/latch, embedded-gname enrichment,
// per-record degrade. Bad control = deployed DLL
// b2616f80 (D3SaveRobotIdentity absent -> FAIL).
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }

    static object Get(object o, string field)
    {
        return o.GetType().GetField(field).GetValue(o);
    }

    static int Main(string[] args)
    {
        string dll = args[0];
        string newton = args[1];
        string saveJsonPath = args[2];
        Assembly.LoadFrom(newton);
        Assembly asm = Assembly.LoadFrom(dll);
        Type t = asm.GetType("GameMod.D3SaveRobotIdentity");
        Check("D3SaveRobotIdentity present", t != null);
        if (t == null)
        {
            Console.WriteLine("FAILS: " + fails);
            return 1;
        }
        BindingFlags bf = BindingFlags.Static |
            BindingFlags.NonPublic;
        MethodInfo parse = t.GetMethod("ParseSavedRobots", bf);
        MethodInfo match = t.GetMethod("MatchGreedy", bf);
        MethodInfo decide = t.GetMethod("DecideRestore", bf);
        MethodInfo isClone = t.GetMethod(
            "IsStockCloneName", bf);
        MethodInfo prefab = t.GetMethod(
            "PrefabNameFromSavedName", bf);
        Check("pure methods present", parse != null &&
            match != null && decide != null &&
            isClone != null && prefab != null);

        // Force-latch surfaces on the D3 consumers.
        string[][] surfaces = new string[][] {
            new string[] { "GameMod.BotWeapons",
                "ForceLatchSaveLoad" },
            new string[] { "GameMod.RobotAi",
                "ForceApplySaveLoad" },
            new string[] { "GameMod.RobotHp",
                "ForceRestoreSaveLoad" },
            new string[] { "GameMod.DoorBotSounds",
                "ForceLatchSaveLoad" },
            new string[] { "GameMod.MatcenD3BotFix",
                "TryGetPrefab" },
            new string[] { "GameMod.MatcenD3BotFix",
                "HasGraft" },
            new string[] { "GameMod.MatcenD3BotFix",
                "GraftD3Body" },
        };
        foreach (string[] s in surfaces)
        {
            Type st = asm.GetType(s[0]);
            Check(s[0] + "." + s[1] + " present",
                st != null && st.GetMethod(s[1], bf) != null);
        }

        // Slot-6-equivalent save: 14 robots incl GuideBot,
        // D3 prefab names, player at the dome.
        string json = File.ReadAllText(saveJsonPath);
        IList saved = (IList)parse.Invoke(null,
            new object[] { json });
        Check("saved robots parsed >= 13",
            saved != null && saved.Count >= 13);
        int d3Names = 0, guidebots = 0;
        foreach (object sr in saved)
        {
            string name = (string)Get(sr, "Name");
            if (name.StartsWith("entity_enemy_") &&
                !name.EndsWith("(Clone)"))
                d3Names++;
            if (name.IndexOf("Guidebot",
                    StringComparison.OrdinalIgnoreCase) >= 0)
                guidebots++;
        }
        Check("saved names are D3 prefabs (not clones)",
            d3Names >= 13);
        Check("guidebot present in save census",
            guidebots == 1);

        // Simulate stock deserialize respawn: live robots
        // are stock clones at the saved positions with the
        // saved types. Every non-guidebot saved entry must
        // match exactly one live clone, and the restore
        // decision must be graft (2) for each.
        int n = saved.Count;
        int[] sTypes = new int[n];
        float[][] sPos = new float[n][];
        int[] lTypes = new int[n];
        float[][] lPos = new float[n][];
        for (int i = 0; i < n; i++)
        {
            sTypes[i] = (int)Get(saved[i], "Type");
            sPos[i] = (float[])Get(saved[i], "Pos");
            lTypes[i] = sTypes[i];
            lPos[i] = sPos[i];
        }
        int[] assign = (int[])match.Invoke(null,
            new object[] { sTypes, sPos, lTypes, lPos, 30f });
        int matched = 0;
        var used = new System.Collections.Generic
            .HashSet<int>();
        bool unique = true;
        for (int i = 0; i < n; i++)
        {
            if (assign[i] >= 0)
            {
                matched++;
                if (!used.Add(assign[i])) unique = false;
            }
        }
        Check("all saved robots match a respawned clone",
            matched == n && unique);

        // Stock clone naming / decision table.
        Check("stock clone detected",
            (bool)isClone.Invoke(null, new object[] {
                "entity_enemy_BladesA(Clone)" }));
        Check("placed D3 name is not a stock clone",
            !(bool)isClone.Invoke(null, new object[] {
                "entity_enemy_bladesa" }));
        Check("prefab name from saved name",
            (string)prefab.Invoke(null, new object[] {
                "entity_enemy_bladesa" }) ==
                "entity_enemy_bladesa");
        Check("prefab name strips clone suffix",
            (string)prefab.Invoke(null, new object[] {
                "entity_enemy_RecoilB(Clone)" }) ==
                "entity_enemy_RecoilB");
        Check("decide graft for stock clone",
            (int)decide.Invoke(null, new object[] {
                "entity_enemy_bladesa",
                "entity_enemy_BladesA(Clone)",
                false, false }) == 2);
        Check("decide latch-only when already D3",
            (int)decide.Invoke(null, new object[] {
                "entity_enemy_bladesa",
                "entity_enemy_bladesa",
                false, false }) == 1);
        Check("decide latch-only when grafted",
            (int)decide.Invoke(null, new object[] {
                "entity_enemy_bladesa",
                "entity_enemy_BladesA(Clone)",
                false, true }) == 1);
        Check("decide skip guidebot",
            (int)decide.Invoke(null, new object[] {
                "entity_enemy_Guidebot(Clone)",
                "entity_enemy_Guidebot(Clone)",
                true, false }) == 0);

        // Type gate: a same-position wrong-type live robot
        // must not claim the saved entry.
        int[] wrong = (int[])match.Invoke(null,
            new object[] {
                new int[] { 10 },
                new float[][] { new float[] { 0, 0, 0 } },
                new int[] { 3 },
                new float[][] { new float[] { 0, 0, 0 } },
                30f });
        Check("type mismatch does not match",
            wrong[0] == -1);

        // Moved bot: live clone 20 m from saved pos still
        // matches inside the respawn cap; 40 m does not.
        int[] moved = (int[])match.Invoke(null,
            new object[] {
                new int[] { 10, 10 },
                new float[][] {
                    new float[] { 0, 0, 0 },
                    new float[] { 100, 0, 0 } },
                new int[] { 10, 10 },
                new float[][] {
                    new float[] { 20, 0, 0 },
                    new float[] { 140, 0, 0 } },
                30f });
        Check("moved-within-cap matches, beyond does not",
            moved[0] == 0 && moved[1] == -1);

        // Embedded gname enrichment (future saves).
        string embedded =
            "{\"Game\":{\"Robots\":[" +
            "{\"gameObject\":{\"name\":" +
            "\"entity_enemy_bladesa\",\"transform\":{" +
            "\"localPosition\":[1,2,3]}}," +
            "\"Robot\":{\"type\":10,\"hp\":190}}]}," +
            "\"D3Identity\":{\"robots\":[" +
            "{\"name\":\"entity_enemy_bladesa\"," +
            "\"gname\":\"Tubbs\",\"type\":10,\"hp\":190," +
            "\"pos\":[1,2,3]}]}}";
        IList e = (IList)parse.Invoke(null,
            new object[] { embedded });
        Check("embedded gname enriches saved robot",
            e.Count == 1 &&
            (string)Get(e[0], "Gname") == "Tubbs" &&
            Math.Abs((float)Get(e[0], "Hp") - 190f) < 0.01f);

        // Per-record degrade: malformed entries skipped
        // alone, good entry survives; garbage text -> empty.
        string mixed =
            "{\"Game\":{\"Robots\":[{\"bogus\":1}," +
            "{\"gameObject\":{\"name\":" +
            "\"entity_enemy_dronea\",\"transform\":{" +
            "\"localPosition\":[4,5,6]}}," +
            "\"Robot\":{\"type\":11,\"hp\":20}},null]}}";
        IList m = (IList)parse.Invoke(null,
            new object[] { mixed });
        Check("malformed robot skipped alone",
            m.Count == 1 &&
            (string)Get(m[0], "Name") ==
                "entity_enemy_dronea");
        IList g = (IList)parse.Invoke(null,
            new object[] { "not json" });
        Check("garbage save text -> empty, no throw",
            g != null && g.Count == 0);

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
