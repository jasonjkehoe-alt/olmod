using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

// Dec 23 2026 campaign double-advance harness. Entry =
// Jason's L4 finish: both merc destroy roots (38/39)
// schedule the inlined end-level subroutine (script 37,
// at_s=3, guard conditions empty so both copies pass);
// first copy ends the level, AdvanceLevel points at the
// next level, briefing/deferral, then the second copy
// applied against the pending level and re-entered the
// stock exit, skipping it. Drives shipped
// ScriptStateCore on records exported from the deployed
// sidecars plus the shipped transition latches
// (LevelSessionCore.TryBeginExit/TryAdvance), the
// briefing tick gate (ShouldTick) and the sidecar
// watcher lifecycle (D3Rebind.Decide/TickAction).
// Bad control = deployed DLL dbd7796d: no latches, no
// TickAction -- two end-level copies, nothing stops the
// second exit/advance, watcher fail-closes in briefing.
class Harness
{
    static int fails;
    static Assembly A;
    static Type Core, Rec, Cond, StoreT, Session, Rebind;
    static Dictionary<string, List<object>> ByLevel =
        new Dictionary<string, List<object>>();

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
    static MethodInfo M(Type t, string name)
    {
        if (t == null) return null;
        foreach (MethodInfo mi in t.GetMethods(
                     BindingFlags.Public |
                     BindingFlags.NonPublic |
                     BindingFlags.Static))
            if (mi.Name == name) return mi;
        return null;
    }
    static object Call(Type t, string name,
        params object[] args)
    {
        MethodInfo m = M(t, name);
        return m == null ? null : m.Invoke(null, args);
    }
    static bool CallBool(Type t, string name,
        params object[] args)
    {
        object r = Call(t, name, args);
        return r is bool && (bool)r;
    }
    static void Set(object o, string field, object v)
    {
        FieldInfo f = o.GetType().GetField(field);
        if (f != null) f.SetValue(o, v);
    }
    static object Get(object o, string field)
    {
        FieldInfo f = o.GetType().GetField(field);
        return f == null ? null : f.GetValue(o);
    }
    static float F(string s)
    {
        float v;
        return float.TryParse(s, NumberStyles.Float,
            CultureInfo.InvariantCulture, out v) ? v : 0f;
    }
    static object Vec(string s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        string[] p = s.Split(',');
        Type vt = null;
        foreach (Assembly asm in
                 AppDomain.CurrentDomain.GetAssemblies())
        {
            vt = asm.GetType("UnityEngine.Vector3");
            if (vt != null) break;
        }
        return Activator.CreateInstance(vt,
            F(p[0]), F(p[1]), F(p[2]));
    }
    static IList ListOf(List<object> items, Type elem)
    {
        Type lt = typeof(List<>).MakeGenericType(elem);
        IList l = (IList)Activator.CreateInstance(lt);
        foreach (object i in items) l.Add(i);
        return l;
    }
    static List<string> ApplyDue(object store, float now)
    {
        var effects = new List<string>();
        IList due = (IList)Call(Core, "Tick", store, now);
        foreach (object pending in due)
        {
            string eff = (string)Call(Core, "Apply",
                store, pending, now);
            if (eff != null) effects.Add(eff);
        }
        return effects;
    }
    static List<string> Fire(object store,
        List<object> actions, int root, float now)
    {
        MethodInfo sched = null;
        foreach (MethodInfo mi in Core.GetMethods(
                     BindingFlags.Public |
                     BindingFlags.NonPublic |
                     BindingFlags.Static))
            if (mi.Name == "ScheduleRoot" &&
                mi.GetParameters().Length == 6)
                sched = mi;
        sched.Invoke(null, new object[] { store,
            ListOf(actions, Rec), root, now, false, false });
        return ApplyDue(store, now);
    }
    static int CountEnd(List<string> effects)
    {
        int n = 0;
        foreach (string e in effects)
            if (e.StartsWith("end_level")) n++;
        return n;
    }
    static bool AnyContains(List<string> effects, string s)
    {
        foreach (string e in effects)
            if (e.Contains(s)) return true;
        return false;
    }

    static int Main(string[] args)
    {
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(args[0]));
        AppDomain.CurrentDomain.AssemblyResolve +=
            delegate(object s, ResolveEventArgs e)
            {
                string n = new AssemblyName(e.Name).Name;
                string p = Path.Combine(dir, n + ".dll");
                if (File.Exists(p))
                    return Assembly.LoadFrom(p);
                string q = Path.Combine(
                    @"C:\Program Files (x86)\Steam" +
                    @"\steamapps\common\Overload" +
                    @"\Overload_Data\Managed",
                    n + ".dll");
                return File.Exists(q)
                    ? Assembly.LoadFrom(q) : null;
            };
        A = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        Core = Find("ScriptStateCore");
        Rec = Find("ScriptStateActionRecord");
        Cond = Find("GuardConditionRecord");
        Session = Find("LevelSessionCore");
        Rebind = Find("D3Rebind");
        StoreT = Core == null ? null :
            Core.GetNestedType("Store",
                BindingFlags.Public | BindingFlags.NonPublic);
        Check("core+records+session present",
            Core != null && Rec != null && StoreT != null &&
            Session != null);
        if (Core == null || Rec == null) return 1;

        foreach (string line in File.ReadAllLines(args[1]))
        {
            if (line.Length == 0) continue;
            string[] p = line.Split('|');
            object r = Activator.CreateInstance(Rec);
            Set(r, "RootScript", int.Parse(p[1]));
            Set(r, "Script", int.Parse(p[2]));
            Set(r, "Op", p[3]);
            Set(r, "Route", p[4]);
            Set(r, "RootEvent", p[5]);
            Set(r, "RootName", p[6].Length > 0 ? p[6] : null);
            Set(r, "TargetName",
                p[7].Length > 0 ? p[7] : null);
            Set(r, "TargetKind", p[8]);
            Set(r, "GoalName", p[9].Length > 0 ? p[9] : null);
            Set(r, "Value", F(p[10]));
            Set(r, "HasValue", p[10].Length > 0);
            Set(r, "GuardGroup", p[11]);
            Set(r, "AtS", F(p[12]));
            Set(r, "ConsumerActive", p[13] == "1");
            Set(r, "PhysicalActive", p[14] == "1");
            Set(r, "GuardSupported", true);
            Set(r, "GuardText", p[25]);
            object rp = Vec(p[15]);
            if (rp != null)
            {
                Set(r, "RootPos", rp);
                Set(r, "HasRootPos", true);
            }
            object tp = Vec(p[16]);
            if (tp != null)
            {
                Set(r, "TargetPos", tp);
                Set(r, "HasTargetPos", true);
            }
            var conds = new List<object>();
            if (p.Length > 26 && p[26].Length > 0)
                foreach (string cs in p[26].Split(';'))
                {
                    string[] c = cs.Split(',');
                    object cond =
                        Activator.CreateInstance(Cond);
                    Set(cond, "Kind", c[0]);
                    Set(cond, "Index", int.Parse(c[1]));
                    Set(cond, "Op", c[2]);
                    Set(cond, "Value", F(c[3]));
                    Set(cond, "Name",
                        c[4].Length > 0 ? c[4] : null);
                    if (c.Length > 7 && c[5].Length > 0)
                    {
                        Set(cond, "Pos", Vec(c[5] + "," +
                            c[6] + "," + c[7]));
                        Set(cond, "HasPos", true);
                    }
                    conds.Add(cond);
                }
            Set(r, "GuardConditions", ListOf(conds, Cond));
            if (p.Length > 28)
            {
                Set(r, "TimerId", int.Parse(p[27]));
                Set(r, "DelayS", F(p[28]));
            }
            if (!ByLevel.ContainsKey(p[0]))
                ByLevel[p[0]] = new List<object>();
            ByLevel[p[0]].Add(r);
        }
        List<object> l4 = ByLevel["L4"];

        // ---- Entry conditions: L4 exit sequence ----
        Call(Session, "ResetForTest");
        Check("session Begin (level instance)",
            CallBool(Session, "Begin"));
        object store = Activator.CreateInstance(StoreT);
        IDictionary shields =
            (IDictionary)Get(store, "Shields");

        // First merc death: root 38. Its goal/hud/timer
        // guard (other merc dead) fails; the inlined
        // end-level subroutine copy is scheduled at +3s.
        List<string> e38 = Fire(store, l4, 38, 100f);
        Check("root38 timer guard-skipped (log match)",
            !AnyContains(e38, "timer 5 armed"));
        // Second merc death: root 39, timer armed.
        shields["BPMain"] = 0f;
        shields["BPSideKick"] = 0f;
        List<string> e39 = Fire(store, l4, 39, 101f);
        Check("root39 goal+hud+timer armed (log match)",
            AnyContains(e39, "timer 5 armed"));

        // +3s from first death: first subroutine copy
        // applies, end_level fires, stock exit starts,
        // campaign advances once to the pending level.
        List<string> copy1 = ApplyDue(store, 103f);
        Check("first end_level copy applies",
            CountEnd(copy1) == 1 &&
            !AnyContains(copy1, "already fired"));
        bool exit1 = CallBool(Session, "TryBeginExit");
        Check("first exit sequence allowed", exit1);
        bool adv1 = CallBool(Session, "TryAdvance");
        Check("first AdvanceLevel allowed", adv1);

        // Briefing / stale-geometry deferral window: the
        // script driver must not tick outside gameplay,
        // so the second copy cannot apply here at all.
        Check("briefing tick gate closed (no script tick)",
            !CallBool(Session, "ShouldTick", false) &&
            CallBool(Session, "ShouldTick", true));

        // Belt: even if the second copy applies (gate
        // bypassed / due in gameplay), it must not
        // re-enter the exit or advance again.
        List<string> copy2 = ApplyDue(store, 104f);
        Check("second end_level copy applies (entry cond)",
            CountEnd(copy2) == 1 &&
            AnyContains(copy2, "already fired"));
        bool exit2 = CallBool(Session, "TryBeginExit");
        Check("single exit sequence (double-advance)",
            exit1 && !exit2);
        bool adv2 = CallBool(Session, "TryAdvance");
        Check("single AdvanceLevel (level not skipped)",
            adv1 && !adv2);
        PropertyInfo refusedProp = Session.GetProperty(
            "LastAdvanceRefused");
        Check("refused flag set for carry snapshot guard",
            refusedProp != null &&
            (bool)refusedProp.GetValue(null, null));

        // ---- Next level starts: latches reset ----
        // LoadLevel End + PostLoadCleanup Begin +
        // StartLevel resets, as shipped hooks do.
        Call(Session, "End");
        Check("next level Begin fresh generation",
            CallBool(Session, "Begin"));
        Call(Session, "ResetExit");
        Call(Session, "ResetAdvance");
        bool exitNext = CallBool(Session, "TryBeginExit");
        bool advNext = CallBool(Session, "TryAdvance");
        Check("next transition exit+advance allowed",
            exitNext && advNext);
        Check("next transition repeat still refused",
            !CallBool(Session, "TryBeginExit") &&
            !CallBool(Session, "TryAdvance"));

        // Menu-abandoned briefing: SwitchToMenu reset
        // lets a later continue advance legitimately.
        Call(Session, "ResetAdvance");
        Check("menu reset re-allows AdvanceLevel",
            CallBool(Session, "TryAdvance") &&
            refusedProp != null &&
            !(bool)refusedProp.GetValue(null, null));

        // ---- Second case: duplicated subroutine in
        // another level's records (same class) ----
        Call(Session, "ResetForTest");
        Call(Session, "Begin");
        object store14 = Activator.CreateInstance(StoreT);
        List<object> l14 = ByLevel["L14"];
        int endRoots = 0;
        foreach (object r in l14)
            if ((string)Get(r, "Op") == "end_level")
                endRoots++;
        Check("second-case duplicated end_level records",
            endRoots == 2);
        List<string> a14 = Fire(store14, l14, 35, 0f);
        a14.AddRange(ApplyDue(store14, 70f));
        bool x1 = CallBool(Session, "TryBeginExit");
        List<string> b14 = Fire(store14, l14, 45, 80f);
        b14.AddRange(ApplyDue(store14, 110f));
        bool x2 = CallBool(Session, "TryBeginExit");
        Check("second-case first exit copy applies",
            CountEnd(a14) >= 1 && x1);
        Check("second-case single exit sequence",
            CountEnd(b14) >= 1 && !x2);

        // ---- Sidecar watcher lifecycle ----
        Check("watcher Decide/TickAction present",
            M(Rebind, "Decide") != null &&
            M(Rebind, "TickAction") != null);
        object dRefused = Call(Rebind, "Decide",
            true, false, false, false, false, true);
        Check("refused+expired decides fail-closed",
            dRefused is int && (int)dRefused == -2);
        object aFail = Call(Rebind, "TickAction",
            -2, true, false, 20f);
        Check("fail-closed disarms (shown once, no flood)",
            aFail is int && (int)aFail == 1);
        object aDefer = Call(Rebind, "TickAction",
            -1, true, true, 10f);
        Check("briefing deferral extends, never fail-close",
            aDefer is int && (int)aDefer == 2);
        object aDeferOld = Call(Rebind, "TickAction",
            -1, true, true, 121f);
        Check("deferred past cap fail-closes once",
            aDeferOld is int && (int)aDeferOld == 3);
        object aBound = Call(Rebind, "TickAction",
            1, false, false, 1f);
        object aReassert = Call(Rebind, "TickAction",
            2, false, false, 1f);
        object aKeep = Call(Rebind, "TickAction",
            -1, false, false, 1f);
        Check("bound/reassert disarm, unbound keeps watch",
            aBound is int && (int)aBound == 1 &&
            aReassert is int && (int)aReassert == 1 &&
            aKeep is int && (int)aKeep == 0);

        bool fixedOk = fails == 0;
        Console.WriteLine("fixed=" + fixedOk);
        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
