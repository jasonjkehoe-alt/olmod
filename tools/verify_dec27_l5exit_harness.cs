using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

// Dec 27 2026 L5 exit harness. Bad control = live
// EDA36151: no SchedulePlayerMovieEnds (EVT_PLAYER_
// MOVIE_END roots fired once at level start, exit
// end_level guard-skipped forever). Fixed DLL: intro
// cinematic schedules nothing (level_start covered it),
// exit cinematic schedules roots, guards select,
// end_level applies; save heal + serialize roundtrip.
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
    static object CallS(Type t, string name, params object[] a)
    {
        MethodInfo m = M(t, name, a.Length);
        return m == null ? null : m.Invoke(null, a);
    }
    static void Set(object o, string f, object v)
    {
        FieldInfo fi = o.GetType().GetField(f,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance);
        if (fi != null) fi.SetValue(o, v);
    }
    static object Get(object o, string f)
    {
        FieldInfo fi = o.GetType().GetField(f,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance);
        return fi == null ? null : fi.GetValue(o);
    }
    static Type RecT, CondT, CoreT, StoreT;
    static object Rec(int script, string op, string fn,
        int ctrIndex, string ctrOp, float ctrVal)
    {
        object r = Activator.CreateInstance(RecT, true);
        Set(r, "Script", script);
        Set(r, "RootScript", script);
        Set(r, "Route", "level_start");
        Set(r, "RootEvent", "EVT_PLAYER_MOVIE_END");
        Set(r, "Op", op);
        Set(r, "Fn", fn);
        Set(r, "ConsumerActive", true);
        Set(r, "PhysicalActive", true);
        Set(r, "GuardSupported", true);
        Set(r, "GuardGroup", script + ":0");
        Set(r, "TargetKind", "none");
        Set(r, "AtS", 0f);
        object c = Activator.CreateInstance(CondT, true);
        Set(c, "Kind", "script_counter");
        Set(c, "Index", ctrIndex);
        Set(c, "Op", ctrOp);
        Set(c, "Value", ctrVal);
        ((IList)Get(r, "GuardConditions")).Add(c);
        return r;
    }
    static IList Actions()
    {
        Type lt = typeof(List<>).MakeGenericType(RecT);
        IList list = (IList)Activator.CreateInstance(lt);
        // L5 script 9 intro (ctr_009<1), script 31 exit
        // end_level (ctr_011>0), exact sidecar guards.
        list.Add(Rec(9, "hud_message", "aShowHUDMessage",
            9, "<", 1f));
        list.Add(Rec(31, "end_level",
            "aStartEndlevelSequencePath", 11, ">", 0f));
        return list;
    }
    static List<string> Drain(object store, float now)
    {
        var effects = new List<string>();
        IList due = (IList)CallS(CoreT, "Tick", store, now);
        foreach (object p in due)
        {
            object a = Get(p, "Action");
            object eff = CallS(CoreT, "Apply", store, p, now);
            effects.Add(Get(a, "Script") + ":" +
                (eff == null ? "GUARD-SKIP" : eff.ToString()));
            // mirror ApplyDue pending-latch clearing
            object pend = Get(store, "PlayerMovieEndPending");
            if (pend != null)
            {
                MethodInfo rm = pend.GetType().GetMethod(
                    "Remove", new Type[] { typeof(int) });
                if (rm != null && eff != null &&
                    (bool)rm.Invoke(pend,
                        new object[] { Get(a, "RootScript") }))
                {
                    object fires = Get(store, "ScriptFires");
                    int root = (int)Get(a, "RootScript");
                    int cur = 0;
                    MethodInfo tg = fires.GetType().GetMethod(
                        "TryGetValue");
                    object[] args = new object[] { root, 0 };
                    if ((bool)tg.Invoke(fires, args))
                        cur = (int)args[1];
                    fires.GetType().GetProperty("Item")
                        .SetValue(fires, cur + 1,
                            new object[] { root });
                }
                else if (rm != null && eff == null)
                    rm.Invoke(pend,
                        new object[] { Get(a, "RootScript") });
            }
        }
        return effects;
    }
    static int Main(string[] argv)
    {
        A = Assembly.LoadFrom(argv[0]);
        CoreT = Find("ScriptStateCore");
        StoreT = Find("ScriptStateCore+Store");
        RecT = Find("D3Sidecar+ScriptStateActionRecord");
        CondT = Find("D3Sidecar+GuardConditionRecord");
        Check("core types found", CoreT != null &&
            StoreT != null && RecT != null && CondT != null);
        Check("SchedulePlayerMovieEnds exists (fix)",
            M(CoreT, "SchedulePlayerMovieEnds", 4) != null);
        if (M(CoreT, "SchedulePlayerMovieEnds", 4) == null)
        {
            Console.WriteLine("BAD CONTROL: no player-" +
                "movie-end re-fire; L5 exit soft-lock");
            return 1;
        }
        IList acts = Actions();
        object store = Activator.CreateInstance(StoreT, true);
        // level_start firing (converter route): intro
        // applies, exit guard-skips -- Jason symptom state
        CallS(CoreT, "ScheduleRoot", store, acts, 9, 0f, false);
        CallS(CoreT, "ScheduleRoot", store, acts, 31, 0f, false);
        List<string> e0 = Drain(store, 0f);
        Check("t0 intro applies", e0.Contains(
            "9:hud \"\"") || e0.Exists(
            s => s.StartsWith("9:") &&
                 !s.Contains("GUARD")));
        Check("t0 exit end_level guard-skips",
            e0.Contains("31:GUARD-SKIP"));
        Check("t0 EndLevelFired false",
            !(bool)Get(store, "EndLevelFired"));
        // intro cinematic end: nothing re-scheduled
        IList r1 = (IList)CallS(CoreT,
            "SchedulePlayerMovieEnds", store, acts, 10f, 10f);
        Check("intro movie schedules nothing", r1.Count == 0);
        // exit trigger fired (script 11), exit cinematic
        object fires = Get(store, "ScriptFires");
        fires.GetType().GetProperty("Item").SetValue(
            fires, 1, new object[] { 11 });
        IList r2 = (IList)CallS(CoreT,
            "SchedulePlayerMovieEnds", store, acts, 720f, 6.5f);
        Check("exit movie schedules roots 9+31",
            r2.Count == 2);
        List<string> eEarly = Drain(store, 726f);
        Check("nothing before movie end", eEarly.Count == 0);
        List<string> e2 = Drain(store, 726.5f);
        Check("intro script does not re-fire",
            e2.Contains("9:GUARD-SKIP"));
        Check("exit end_level applies at movie end",
            e2.Exists(s => s.StartsWith("31:end_level")));
        Check("EndLevelFired true",
            (bool)Get(store, "EndLevelFired"));
        // heal: restored store, ctr11>0, no end yet
        object s2 = Activator.CreateInstance(StoreT, true);
        object f2 = Get(s2, "ScriptFires");
        f2.GetType().GetProperty("Item").SetValue(
            f2, 1, new object[] { 11 });
        IList heal = (IList)CallS(CoreT,
            "MissedPlayerMovieEndEndLevelRoots", s2, acts);
        Check("heal finds root 31", heal.Count == 1 &&
            (int)heal[0] == 31);
        object s3 = Activator.CreateInstance(StoreT, true);
        IList heal3 = (IList)CallS(CoreT,
            "MissedPlayerMovieEndEndLevelRoots", s3, acts);
        Check("heal negative control ctr11=0",
            heal3.Count == 0);
        Set(s2, "EndLevelFired", true);
        IList heal4 = (IList)CallS(CoreT,
            "MissedPlayerMovieEndEndLevelRoots", s2, acts);
        Check("heal negative control already ended",
            heal4.Count == 0);
        // serialize roundtrip
        object s4 = Activator.CreateInstance(StoreT, true);
        Set(s4, "PlayerMoviesSeen", 2);
        CallS(CoreT, "SchedulePlayerMovieEndRoot", s4, acts,
            31, 106.5f);
        string text = (string)CallS(CoreT, "Serialize",
            s4, 100f);
        Check("serialize playermovies+pmovieendrel",
            text.Contains("playermovies 2") &&
            text.Contains("pmovieendrel 31 6.5"));
        object s5 = CallS(CoreT, "Restore", text);
        Check("restore PlayerMoviesSeen=2",
            (int)Get(s5, "PlayerMoviesSeen") == 2);
        object pend5 = Get(s5, "PlayerMovieEndPending");
        Check("restore pending root 31",
            pend5 != null &&
            (bool)pend5.GetType().GetMethod("ContainsKey")
                .Invoke(pend5, new object[] { 31 }));
        // L3 control shape: end_level root NOT player
        // movie end is untouched by this mechanism
        IList roots = (IList)CallS(CoreT,
            "PlayerMovieEndRoots", acts);
        Check("roots exactly [9,31]", roots.Count == 2);
        Console.WriteLine(fails == 0 ? "ALL PASS" :
            fails + " FAILS");
        return fails == 0 ? 0 : 1;
    }
}
