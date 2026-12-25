using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

// Dec 24 L5 matcen/bots/GuideBot/save harness: drives
// shipped pure cores. Bad control live 04FDF7ED lacks
// these decisions; missing method = FAIL exact symptom.
class Harness
{
    static int fails;
    static Assembly A;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }
    static Type Find(string suffix)
    {
        try
        {
            foreach (Type x in A.GetTypes())
                if (x.FullName != null &&
                    x.FullName.EndsWith(suffix)) return x;
        }
        catch (ReflectionTypeLoadException ex)
        {
            foreach (Type x in ex.Types)
                if (x != null && x.FullName != null &&
                    x.FullName.EndsWith(suffix)) return x;
        }
        return null;
    }
    static MethodInfo M(Type t, string name)
    {
        if (t == null) return null;
        foreach (MethodInfo mi in t.GetMethods(
                     BindingFlags.Public |
                     BindingFlags.NonPublic |
                     BindingFlags.Static |
                     BindingFlags.Instance))
            if (mi.Name == name) return mi;
        return null;
    }
    static object CallS(Type t, string name,
        params object[] args)
    {
        MethodInfo m = M(t, name);
        return m == null ? null : m.Invoke(null, args);
    }
    static bool B(object o) { return o != null && (bool)o; }

    static Assembly Resolve(object s, ResolveEventArgs e)
    {
        string n = new AssemblyName(e.Name).Name;
        string[] dirs = {
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14" };
        foreach (string d in dirs)
        {
            string p = Path.Combine(d, n + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        return null;
    }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(@"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
        A = Assembly.LoadFrom(args[0]);
        // 1 ambiguous rotation identity
        Type prod = Find(".MatcenProduction");
        bool rotOk = prod != null &&
            M(prod, "ShouldRotateAmbiguous") != null;
        Check("rotation ShouldRotateAmbiguous exists " +
            "(bad: stock bots, ambiguous prods)", rotOk);
        if (rotOk)
        {
            Check("L5 squid(CED)/Squidnew null types rotate",
                B(CallS(prod, "ShouldRotateAmbiguous",
                    "squid(CED)", "Squidnew", null, null)));
            Check("same EnemyType RECOILB rotates",
                B(CallS(prod, "ShouldRotateAmbiguous",
                    "squid(CED)", "Squidnew",
                    "RECOILB", "RECOILB")));
            Check("L2 mixed types keep stock path",
                !B(CallS(prod, "ShouldRotateAmbiguous",
                    "Gyro", "RAS1", "GRUNTA", "DRONEA")));
            Check("same gname pair no rotation",
                !B(CallS(prod, "ShouldRotateAmbiguous",
                    "Squidnew", "Squidnew", null, null)));
            Check("one null type rotates (L14 stinger)",
                B(CallS(prod, "ShouldRotateAmbiguous",
                    "squid(CED)", "stinger(CED)",
                    "RECOILB", null)));
            // slot carrier: stock fallback
            object v = CallS(prod, "SlotEnemyTypeInt",
                null, 7);
            Check("slot type stock fallback",
                v != null && (int)v == 7);
            // priority weighting 50/30 squid split
            object idx0 = CallS(prod, "ChooseSlotIndex",
                new int[]{50,30}, new int[]{0,0},
                new int[]{-1,-1}, true, 0, 0.1f);
            object idx1 = CallS(prod, "ChooseSlotIndex",
                new int[]{50,30}, new int[]{0,0},
                new int[]{-1,-1}, true, 0, 0.9f);
            Check("priority roll picks both squid prods",
                idx0 != null && (int)idx0 == 0 &&
                idx1 != null && (int)idx1 == 1);
        }
        // 2 GuideBot defend objective
        Type router = Find(".GuidebotGoalRouter");
        bool gbOk = router != null &&
            M(router, "MayRoutePastNotLoc") != null;
        Check("guidebot MayRoutePastNotLoc exists " +
            "(bad: led to Escape during defend)", gbOk);
        if (gbOk)
        {
            Check("L5 Escape prio3 blocked past Keep3 prio2",
                !B(CallS(router, "MayRoutePastNotLoc",
                    2, true, 3)));
            Check("equal-prio sub-goal routes",
                B(CallS(router, "MayRoutePastNotLoc",
                    2, true, 2)));
            Check("ahead sub-goal routes",
                B(CallS(router, "MayRoutePastNotLoc",
                    2, true, 1)));
            Check("L10 top location unaffected",
                B(CallS(router, "MayRoutePastNotLoc",
                    0, false, 2)));
            Check("L14 NotLoc last, top location routes",
                B(CallS(router, "MayRoutePastNotLoc",
                    0, false, 12)));
        }
        // 3 objective damage due
        Type ss = Find(".ScriptState");
        bool dmgOk = ss != null &&
            M(ss, "ObjectiveDamageDue") != null;
        Check("driver ObjectiveDamageDue exists " +
            "(bad: no identity, recorded only)", dmgOk);
        if (dmgOk)
        {
            Check("damage due arrived+entity+time",
                B(CallS(ss, "ObjectiveDamageDue",
                    true, true, 10f, 9f)));
            Check("no entity no fake damage",
                !B(CallS(ss, "ObjectiveDamageDue",
                    true, false, 10f, 9f)));
            Check("cadence held",
                !B(CallS(ss, "ObjectiveDamageDue",
                    true, true, 8f, 9f)));
        }
        // 4 save serialize roundtrip matcen/goal enabled
        Type core = Find(".ScriptStateCore");
        bool serOk = core != null &&
            M(core, "Serialize") != null;
        Check("save Serialize exists", serOk);
        if (serOk)
        {
            Type storeT = Find("ScriptStateCore+Store");
            object store = Activator.CreateInstance(storeT);
            var me = (IDictionary)storeT
                .GetField("MatcenEnabled").GetValue(store);
            me["Matcen5"] = true;
            me["BossRoomMatcen1"] = false;
            object ge = storeT
                .GetField("GoalsEnabled").GetValue(store);
            ge.GetType().GetMethod("Add")
                .Invoke(ge, new object[]{"Escape"});
            string text = (string)CallS(core,
                "Serialize", store);
            object back = CallS(core, "Restore", text);
            var me2 = (IDictionary)storeT
                .GetField("MatcenEnabled").GetValue(back);
            object ge2 = storeT
                .GetField("GoalsEnabled").GetValue(back);
            int ge2Count = (int)ge2.GetType()
                .GetProperty("Count").GetValue(ge2, null);
            Check("matcenenabled roundtrip (bad: lost)",
                me2.Count == 2 &&
                (bool)me2["Matcen5"] &&
                !(bool)me2["BossRoomMatcen1"]);
            Check("goalenabled roundtrip (bad: lost)",
                ge2Count == 1);
        }
        Console.WriteLine("HARNESS FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
}
