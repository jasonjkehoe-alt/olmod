using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

// Dec 24 2026 L5/L6 comb harness. Drives shipped
// ScriptStateCore.Apply on constructed records for the
// new families: goal_fail + qGoalFailed guard, fail_level
// store latch, matcen_state/enable store, spew_on/off
// store, ai_set_target record-only, serialize/restore.
// Bad control = deployed 1daf8c99: no such ops/cond, the
// guard fails closed and the store stays empty.
class Harness
{
    static int fails;
    static Assembly A;
    static Type Core, Rec, Cond, StoreT, PendingT;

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
                     BindingFlags.Static))
            if (mi.Name == name &&
                mi.GetParameters().Length == argc) return mi;
        return null;
    }
    static object Call(Type t, string name, params object[] a)
    {
        MethodInfo m = M(t, name, a.Length);
        return m == null ? null : m.Invoke(null, a);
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
    static object Action(string op, string goalName,
        float value, string guardKind, string guardName)
    {
        object a = Activator.CreateInstance(Rec);
        Set(a, "Op", op);
        Set(a, "Family", "test");
        Set(a, "Fn", "aTest");
        Set(a, "Index", -1);
        Set(a, "Value", value);
        Set(a, "HasValue", true);
        Set(a, "TimerId", -1);
        Set(a, "TargetKind", "none");
        Set(a, "Route", "level_start");
        Set(a, "GuardSupported", true);
        Set(a, "GuardGroup", op + Guid.NewGuid());
        Set(a, "ConsumerActive", true);
        Set(a, "PhysicalActive", true);
        Set(a, "GoalName", goalName);
        Set(a, "MatcenName", "Matcen34");
        if (guardKind != null)
        {
            object c = Activator.CreateInstance(Cond);
            Set(c, "Kind", guardKind);
            Set(c, "Index", -1);
            Set(c, "Op", "==");
            Set(c, "Value", 1f);
            Set(c, "Name", guardName);
            IList list = (IList)Get(a, "GuardConditions");
            if (list != null) list.Add(c);
        }
        return a;
    }
    static string Apply(object store, object action)
    {
        object p = Activator.CreateInstance(PendingT);
        Set(p, "Action", action);
        Set(p, "Due", 0f);
        object r = Call(Core, "Apply", store, p, 0f);
        return r as string;
    }
    static bool DictBool(object store, string field, string key)
    {
        IDictionary d = Get(store, field) as IDictionary;
        if (d != null)
            return d.Contains(key) && d[key] is bool &&
                (bool)d[key];
        IEnumerable c = Get(store, field) as IEnumerable;
        if (c != null)
            foreach (object x in c)
                if (key.Equals(x)) return true;
        return false;
    }
    static int Main(string[] args)
    {
        A = Assembly.LoadFrom(args[0]);
        Core = Find("ScriptStateCore");
        Rec = Find("ScriptStateActionRecord");
        Cond = Find("GuardConditionRecord");
        StoreT = Core == null ? null :
            Core.GetNestedType("Store");
        PendingT = Core == null ? null :
            Core.GetNestedType("Pending");
        Check("core types present", Core != null &&
            Rec != null && StoreT != null && PendingT != null);
        if (Core == null) return 1;
        object store = Activator.CreateInstance(StoreT);

        // qGoalFailed guard must fail before the fail.
        string eff = Apply(store, Action("hud_message",
            null, 0f, "goal_failed", "Keep Reactor 5 Alive"));
        Check("qGoalFailed guard closed before fail",
            eff == null);

        eff = Apply(store, Action("goal_fail",
            "Keep Reactor 5 Alive", 1f, null, null));
        Check("goal_fail applies", eff != null &&
            eff.Contains("failed"));
        Check("goal_fail store recorded",
            DictBool(store, "GoalsFailed",
                "Keep Reactor 5 Alive"));

        eff = Apply(store, Action("hud_message",
            null, 0f, "goal_failed", "Keep Reactor 5 Alive"));
        Check("qGoalFailed guard passes after fail",
            eff != null);

        eff = Apply(store, Action("matcen_state",
            null, 1f, null, null));
        Check("matcen_state applies + store", eff != null &&
            DictBool(store, "MatcenStates", "Matcen34"));
        eff = Apply(store, Action("matcen_enable",
            null, 0f, null, null));
        Check("matcen_enable off store", eff != null &&
            !DictBool(store, "MatcenStates", "Matcen34"));

        object spew = Action("spew_on", null, 7f, null, null);
        Set(spew, "TargetKind", "object");
        Set(spew, "TargetName", "Flame01");
        eff = Apply(store, spew);
        Check("spew_on applies + store", eff != null &&
            DictBool(store, "SpewStates", "Flame01"));
        object spewOff = Action("spew_off", null, 7f,
            null, null);
        Set(spewOff, "TargetName", "Flame01");
        Set(spewOff, "SpewHandle", 6);
        eff = Apply(store, spewOff);
        Check("spew_off applies + store", eff != null &&
            !DictBool(store, "SpewStates", "Flame01"));

        object ai = Action("ai_set_target", null, 0f,
            null, null);
        Set(ai, "TargetName", "Reactor5");
        eff = Apply(store, ai);
        Check("ai_set_target record-only applies",
            eff != null && eff.Contains("ai_set_target"));

        eff = Apply(store, Action("fail_level",
            null, 0f, null, null));
        Check("fail_level applies + latch", eff != null &&
            Get(store, "LevelFailed") is bool &&
            (bool)Get(store, "LevelFailed"));

        object lines = Call(Core, "Serialize", store);
        string text = lines as string ?? "";
        Check("serialize carries new state",
            text.Contains("goalfailed") &&
            text.Contains("levelfailed") &&
            text.Contains("matcenstate") &&
            text.Contains("spewstate"));
        object store2 = Call(Core, "Restore", text);
        Check("restore roundtrip goal_failed",
            DictBool(store2, "GoalsFailed",
                "Keep Reactor 5 Alive") &&
            Get(store2, "LevelFailed") is bool &&
            (bool)Get(store2, "LevelFailed"));

        Console.WriteLine("HARNESS FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
