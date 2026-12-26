using System;
using System.Collections;
using System.Reflection;

// Dec 26 2026 L5 fail-state harness. Drives shipped
// GoalTracker + LevelSessionCore + ScriptStateCore on
// the DLL under test. Bad control = live 314E7CE1:
// ForceComplete after ForceFail returns true (OBJECTIVE
// COMPLETE for a failed goal) and no fail latch /
// reload decision exists (fail routed through the
// success ExitSequenceStart). Fixed DLL must pass all.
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
        Type t = A.GetType("GameMod." + suffix);
        if (t != null) return t;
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
    static MethodInfo M(Type t, string name, int argc)
    {
        if (t == null) return null;
        foreach (MethodInfo mi in t.GetMethods(
                     BindingFlags.Public |
                     BindingFlags.NonPublic |
                     BindingFlags.Static |
                     BindingFlags.Instance))
            if (mi.Name == name &&
                mi.GetParameters().Length == argc) return mi;
        return null;
    }
    static object CallS(Type t, string name,
        params object[] a)
    {
        MethodInfo m = M(t, name, a.Length);
        return m == null ? null : m.Invoke(null, a);
    }
    static object CallI(object o, string name,
        params object[] a)
    {
        MethodInfo m = M(o.GetType(), name, a.Length);
        return m == null ? null : m.Invoke(o, a);
    }
    static bool Bool(object o)
    {
        return o is bool && (bool)o;
    }
    static void Set(object o, string f, object v)
    {
        FieldInfo fi = o.GetType().GetField(f);
        if (fi != null) fi.SetValue(o, v);
    }
    static object Get(object o, string f)
    {
        FieldInfo fi = o.GetType().GetField(f);
        return fi == null ? null : fi.GetValue(o);
    }
    static object Goal(Type gsT, int idx, string title)
    {
        object g = Activator.CreateInstance(gsT);
        Set(g, "Index", idx);
        Set(g, "Title", title);
        Set(g, "Enabled", true);
        Set(g, "ConsumerActive", true);
        Set(g, "ItemCount", 1);
        Set(g, "RequiredEventCount", 1);
        return g;
    }
    static int Main(string[] args)
    {
        A = Assembly.LoadFrom(args[0]);
        Type trackerT = Find("GoalTracker+Tracker") ??
            Find("Tracker");
        Type goalT = Find("GoalTracker+GoalState") ??
            Find("GoalState");
        Type sessionT = Find("LevelSessionCore");
        Check("core types present", trackerT != null &&
            goalT != null && sessionT != null);
        if (trackerT == null || goalT == null) return 1;

        // --- tracker: failed goal never completes ---
        object tr = Activator.CreateInstance(trackerT);
        IList goals = (IList)Get(tr, "Goals");
        object keep3 = Goal(goalT, 6, "Keep 3 alive");
        object escape = Goal(goalT, 7, "Escape");
        goals.Add(keep3); goals.Add(escape);
        Check("ForceFail keep3",
            Bool(CallI(tr, "ForceFail", 6)));
        Check("ForceComplete after fail refused",
            !Bool(CallI(tr, "ForceComplete", 6)) &&
            !Bool(Get(keep3, "Completed")) &&
            Bool(Get(keep3, "Failed")));
        Check("FireEvent after fail refused",
            !Bool(CallI(tr, "FireEvent", 6, "pos")) &&
            !Bool(Get(keep3, "Completed")));
        Check("FireItem after fail refused",
            !Bool(CallI(tr, "FireItem", 6, 0)) &&
            !Bool(Get(keep3, "Completed")));
        // control: unfailed goal still completes;
        // completed goal cannot then fail.
        Check("control ForceComplete escape",
            Bool(CallI(tr, "ForceComplete", 7)));
        Check("ForceFail after complete refused",
            !Bool(CallI(tr, "ForceFail", 7)) &&
            Bool(Get(escape, "Completed")) &&
            !Bool(Get(escape, "Failed")));

        // --- session fail latch + ending decision ---
        CallS(sessionT, "ResetForTest");
        Check("FailEndAction is reload (not exit/advance)",
            "reload".Equals(
                CallS(sessionT, "FailEndAction") as string));
        Check("TryBeginFail first wins",
            Bool(CallS(sessionT, "TryBeginFail")));
        PropertyInfo lf = sessionT == null ? null :
            sessionT.GetProperty("LevelFailed");
        Check("LevelFailed latch stands",
            lf != null && Bool(lf.GetValue(null, null)));
        Check("end_level exit refused after fail",
            !Bool(CallS(sessionT, "TryBeginExit")));
        Check("second fail refused",
            !Bool(CallS(sessionT, "TryBeginFail")));
        // success-first control: exit claimed, fail refused
        CallS(sessionT, "ResetForTest");
        Check("control TryBeginExit first wins",
            Bool(CallS(sessionT, "TryBeginExit")));
        Check("fail refused after success exit",
            !Bool(CallS(sessionT, "TryBeginFail")));
        // fresh instance resets
        CallS(sessionT, "ResetForTest");
        CallS(sessionT, "Begin");
        Check("fresh Begin clears fail latch",
            lf != null && !Bool(lf.GetValue(null, null)) &&
            Bool(CallS(sessionT, "TryBeginFail")));

        Console.WriteLine("HARNESS FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
