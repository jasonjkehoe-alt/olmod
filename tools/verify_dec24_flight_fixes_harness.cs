using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

// Dec 24 flight-fixes harness: drives shipped pure cores.
// Bad control fae6e72d lacks these decisions; missing
// method = FAIL with exact symptom label.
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
    static object New(string suffix)
    {
        Type t = Find(suffix);
        return t == null ? null : Activator.CreateInstance(t);
    }
    static object Vec(float x, float y, float z)
    {
        Type vt = null;
        foreach (Assembly asm in
                 AppDomain.CurrentDomain.GetAssemblies())
        {
            vt = asm.GetType("UnityEngine.Vector3");
            if (vt != null) break;
        }
        return Activator.CreateInstance(vt, x, y, z);
    }
    static float VX(object v, string f)
    {
        return (float)v.GetType().GetField(f).GetValue(v);
    }
    static int Main(string[] args)
    {
        A = Assembly.LoadFrom(args[0]);
        // 1 FIRE
        Type spewer = Find(".SpewerState");
        Type srecT = Find("+SpewerRecord");
        bool fireOk = spewer != null &&
            M(spewer, "FireAxisFor") != null;
        Check("fire FireAxisFor exists (bad: identity +Z sideways)",
            fireOk);
        if (fireOk)
        {
            float[][] cases = new float[][] {
                new float[]{0,1,0}, new float[]{0,-1,0},
                new float[]{1,0,0}, new float[]{0,0,-1} };
            string[] names = { "up L1/L4", "down L7",
                "sideways L8", "back L12" };
            for (int i = 0; i < cases.Length; i++)
            {
                object rec = Activator.CreateInstance(srecT);
                Set(rec, "Fvec", Vec(cases[i][0],
                    cases[i][1], cases[i][2]));
                Set(rec, "HasFvec", true);
                object axis = CallS(spewer, "FireAxisFor", rec);
                float dot = VX(axis,"x")*cases[i][0] +
                    VX(axis,"y")*cases[i][1] +
                    VX(axis,"z")*cases[i][2];
                Check("fire axis " + names[i] + " dot>0.999",
                    dot > 0.999f);
            }
            object rec2 = Activator.CreateInstance(srecT);
            Set(rec2, "HasFvec", false);
            object ax2 = CallS(spewer, "FireAxisFor", rec2);
            Check("fire no-fvec fallback up",
                VX(ax2,"y") > 0.999f);
            FieldInfo cone = spewer.GetField("kFireConeAngle",
                BindingFlags.NonPublic |
                BindingFlags.Public | BindingFlags.Static);
            Check("fire cone 8 (bad 18)",
                cone != null && (float)cone.GetValue(null) == 8f);
            object mat = CallS(spewer,
                "FireMaterialPreference");
            Check("fire mat_poc_particle first (bad redfire_0)",
                (string)mat == "mat_poc_particle");
        }
        // 3 TRAINS headway
        Type veh = Find(".D3Vehicles");
        bool hwOk = veh != null && M(veh, "HeadwayS") != null;
        Check("trains HeadwayS exists (bad flat 1s)", hwOk);
        if (hwOk)
        {
            // prod,pre,post,delay -> max(post+prod+pre, delay+pre)
            // D3 train: pre1.5 post2 prod0? delay table check
            float h1 = (float)CallS(veh, "HeadwayS",
                0f, 1.5f, 2f, 0f);
            float h2 = (float)CallS(veh, "HeadwayS",
                0f, 1.5f, 2f, 6f);
            Check("trains headway min 3.5", h1 == 3.5f);
            Check("trains headway delay+1.5=7.5", h2 == 7.5f);
        }
        // 4 L5 matcen retry + goal gate + fail-only current
        Type matcen = Find(".MatcenD3Consumer");
        bool retryOk = matcen != null &&
            M(matcen, "ShouldRetryUnbound") != null;
        Check("l5 ShouldRetryUnbound exists (bad recorded-only)",
            retryOk);
        if (retryOk)
        {
            Check("l5 emitted unbound retries",
                (bool)CallS(matcen, "ShouldRetryUnbound",
                    "Matcen12", true, false));
            Check("l5 vehicle no wedge",
                !(bool)CallS(matcen, "ShouldRetryUnbound",
                    "TrainCen1", true, true));
            Check("l5 unknown no wedge",
                !(bool)CallS(matcen, "ShouldRetryUnbound",
                    "Nope", false, false));
        }
        Type goals = Find(".LevelGoals");
        Type evT = Find("+GoalEventRecord");
        bool gateOk = goals != null &&
            M(goals, "LevelStartCompletes") != null;
        Check("l5 LevelStartCompletes exists (bad goal6 instant)",
            gateOk);
        if (gateOk)
        {
            object ev = Activator.CreateInstance(evT);
            IList routes = (IList)Get(ev, "Routes");
            routes.Add("level_start");
            Set(ev, "AtS", 720f);
            Set(ev, "GuardText",
                "(event_data->id==2) && (qUserVarValueInt(1)<3)");
            Check("l5 goal6 at720 gated",
                !(bool)CallS(goals, "LevelStartCompletes", ev));
            object ev2 = Activator.CreateInstance(evT);
            ((IList)Get(ev2, "Routes")).Add("level_start");
            Set(ev2, "AtS", 0f);
            Set(ev2, "GuardText", null);
            Check("l5 true level_start completes",
                (bool)CallS(goals, "LevelStartCompletes", ev2));
            object ev3 = Activator.CreateInstance(evT);
            ((IList)Get(ev3, "Routes")).Add("level_start");
            Set(ev3, "AtS", 0f);
            Set(ev3, "GuardText",
                "(qObjIsPlayer(event_data->it_handle)==1)");
            Check("l5 event_data guard gated",
                !(bool)CallS(goals, "LevelStartCompletes", ev3));
        }
        Type trackerT = Find("+Tracker");
        if (trackerT != null)
        {
            object tracker = Activator.CreateInstance(trackerT);
            Type gsT = Find("+GoalState");
            IList list = (IList)Get(tracker, "Goals");
            object g0 = Activator.CreateInstance(gsT);
            Set(g0, "Index", 0); Set(g0, "Priority", 1);
            Set(g0, "Enabled", true);
            Set(g0, "FailOnly", true);
            Set(g0, "Title", "Keep Reactor 1 Alive");
            object g6 = Activator.CreateInstance(gsT);
            Set(g6, "Index", 6); Set(g6, "Priority", 2);
            Set(g6, "Enabled", true);
            Set(g6, "FailOnly", false);
            Set(g6, "Title", "Keep 3 of the 5 reactors alive");
            list.Add(g0); list.Add(g6);
            object cur = M(trackerT, "Current")
                .Invoke(tracker, null);
            Check("l5 current not census reactor (bad pinned R1)",
                cur != null && (int)Get(cur, "Index") == 6);
        }
        else Check("l5 GoalTracker exists", false);
        // 5 GUIDE BOT predicate + resolve + eaten ops
        Type router = Find(".GuidebotGoalRouter");
        Type goalT = Find("+GoalRecord");
        Type itemT = Find("+GoalItemRecord");
        bool predOk = router != null &&
            M(router, "IsDestroyEventMultiItemGoal") != null;
        Check("guide predicate exists (bad corpse route)",
            predOk);
        if (predOk)
        {
            object goal = Activator.CreateInstance(goalT);
            Set(goal, "Index", 0); Set(goal, "Priority", 1);
            Set(goal, "Title", "Destroy perimeter turrets");
            IList items = (IList)Get(goal, "Items");
            IList evs = (IList)Get(goal, "CompletionEvents");
            for (int i = 0; i < 5; i++)
            {
                object it = Activator.CreateInstance(itemT);
                Set(it, "Name", "PerimeterTurret" + i);
                Set(it, "Pos", Vec(500f + i * 10, 40f, 750f));
                Set(it, "HasPos", true);
                items.Add(it);
                object ev = Activator.CreateInstance(evT);
                Set(ev, "Name", "PerimeterTurret" + i);
                ((IList)Get(ev, "Routes"))
                    .Add("object_damage");
                Set(ev, "Pos", Vec(500f + i * 10, 40f, 750f));
                Set(ev, "HasPos", true);
                evs.Add(ev);
            }
            Check("guide turrets predicate true",
                (bool)CallS(router,
                    "IsDestroyEventMultiItemGoal", goal));
            object cart = Activator.CreateInstance(goalT);
            IList citems = (IList)Get(cart, "Items");
            for (int i = 0; i < 2; i++)
            {
                object it = Activator.CreateInstance(itemT);
                Set(it, "Name", i == 0 ? "Thief" : "Cartridge");
                Set(it, "HasPos", true);
                citems.Add(it);
            }
            Check("guide L3 cartridge predicate false",
                !(bool)CallS(router,
                    "IsDestroyEventMultiItemGoal", cart));
            // Resolve all dead -> NoNav, never corpse
            Type listGoal = typeof(List<>).MakeGenericType(goalT);
            IList active = (IList)Activator
                .CreateInstance(listGoal);
            active.Add(goal);
            Func<Vector3, bool> dead = v => true;
            object res = CallS(router,
                "ResolveGoalTargetCore", active, null,
                Vec(0f, 0f, 0f), dead);
            object status = Get(res, "Status");
            Check("guide all-dead NoNav not corpse (bad Arrived corpse)",
                status.ToString() == "NoNavData");
        }
        Type core = Find(".ScriptStateCore");
        bool eatenOk = core != null &&
            M(core, "EatenGoalOps") != null;
        Check("guide EatenGoalOps exists (bad var5 skipped)",
            eatenOk);
        if (eatenOk)
        {
            Type recT = Find("+ScriptStateActionRecord");
            Type condT = Find("+GuardConditionRecord");
            Type storeT = Find("+Store");
            object store = Activator.CreateInstance(storeT);
            IDictionary vars = (IDictionary)Get(store, "Vars");
            vars[0] = 5f;
            Type listRec = typeof(List<>).MakeGenericType(recT);
            IList actions = (IList)Activator
                .CreateInstance(listRec);
            object inc = Activator.CreateInstance(recT);
            Set(inc, "Op", "var_inc"); Set(inc, "Index", 0);
            Set(inc, "RootScript", 6);
            Set(inc, "GuardSupported", true);
            actions.Add(inc);
            string[] ops = { "goal_enable", "goal_complete" };
            string[] names = { "Gain entry", "Perimeter" };
            for (int i = 0; i < 2; i++)
            {
                object a = Activator.CreateInstance(recT);
                Set(a, "Op", ops[i]);
                Set(a, "GoalName", names[i]);
                Set(a, "Value", 1f);
                Set(a, "RootScript", 6);
                Set(a, "GuardSupported", true);
                IList conds = (IList)Get(a, "GuardConditions");
                object c = Activator.CreateInstance(condT);
                Set(c, "Kind", "var"); Set(c, "Index", 0);
                Set(c, "Op", ">"); Set(c, "Value", 4f);
                conds.Add(c);
                actions.Add(a);
            }
            var fired = new HashSet<int> { 6 };
            IList eaten = (IList)CallS(core, "EatenGoalOps",
                store, actions, fired);
            Check("guide heal finds 2 eaten ops var5",
                eaten != null && eaten.Count == 2);
            // idempotent: record them, second pass 0
            HashSet<string> gc = (HashSet<string>)
                Get(store, "GoalsCompleted");
            HashSet<string> ge = (HashSet<string>)
                Get(store, "GoalsEnabled");
            gc.Add("Perimeter"); ge.Add("Gain entry");
            IList eaten2 = (IList)CallS(core, "EatenGoalOps",
                store, actions, fired);
            Check("guide heal idempotent second pass 0",
                eaten2 != null && eaten2.Count == 0);
            // Deferred groups: perimeter shape deferred,
            // guarded mutator not
            Type pendT = Find("+Pending");
            Type listPend = typeof(List<>)
                .MakeGenericType(pendT);
            IList pendings = (IList)Activator
                .CreateInstance(listPend);
            int seq = 0;
            foreach (object a in actions)
            {
                object p = Activator.CreateInstance(pendT);
                Set(p, "Action", a);
                Set(p, "Seq", seq++);
                Set(p, "Batch", 1);
                pendings.Add(p);
            }
            // guard group fields on goal ops
            foreach (object a in actions)
                Set(a, "GuardGroup", "g7");
            HashSet<string> deferred = (HashSet<string>)
                CallS(core, "DeferredGuardGroups", pendings);
            Check("guide guard group deferred after var_inc",
                deferred != null && deferred.Count > 0);
        }
        Console.WriteLine("HARNESS FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
    static object NullState(int i) { return null; }
    static bool AlwaysDead(Vector3 v) { return true; }
}
