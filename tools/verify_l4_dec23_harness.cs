using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

// Harness: Dec 23 2026 L4 readiness. Drives shipped
// ScriptStateCore + GuidebotBnodeNavCore through the L4
// completion chain shapes (python verifier independently
// asserts these shapes against the staged L4 sidecar):
//   script 31 EVT_USE place: guarded branch
//     event_distance<7m to UploadMiddle (cinematic 10s,
//     clipboard, ghost, goal_complete Upload, door_lock
//     PlazaEntrance) + negated else (inv_add + HUD error
//     at distance>=7).
//   script 32 EVT_AIN_MOVIE_END on UploadMiddle: HUD
//     "Upload successful..." -- schedules only when the
//     script 31 cinematic ends (target-name linkage).
//   script 35 merc intro trigger: guard ctr_032>0,
//     goal_enable Defeat, ghost BPMain/BPSideKick off.
//   scripts 38/39 merc died: other-merc exists guard,
//     goal_complete Defeat + level_timer 5; timer
//     handler script 37: goal_complete Return + end_level.
// Bad control = live DLL 1f87fde1: no ScheduleMovieEnds /
// FormatHudMessage / Components, RootGuardPassesUse has
// no unsupported-guard defense, heal skips inactive
// markers -- chain must FAIL there.
class Harness
{
    static Assembly asm;
    static Type core, storeT, actionT, condT, navCore;
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }
    static object New(Type t)
    {
        return Activator.CreateInstance(t,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance, null, null, null);
    }
    static void Set(object o, string field, object v)
    {
        FieldInfo f = o.GetType().GetField(field,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance);
        if (f != null) f.SetValue(o, v);
    }
    static object Get(object o, string field)
    {
        FieldInfo f = o.GetType().GetField(field,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance);
        return f != null ? f.GetValue(o) : null;
    }
    static object CallOn(Type t, string name,
        params object[] args)
    {
        MethodInfo m = null;
        foreach (MethodInfo cand in t.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static))
            if (cand.Name == name &&
                cand.GetParameters().Length == args.Length)
                m = cand;
        if (m == null) return null;
        return m.Invoke(null, args);
    }
    static object Call(string name, params object[] args)
    {
        return CallOn(core, name, args);
    }
    static bool Has(Type t, string name)
    {
        return t != null && t.GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static) != null;
    }
    static object Cond(string kind, int index, string op,
        float value, float[] pos, string name)
    {
        object c = New(condT);
        Set(c, "Kind", kind); Set(c, "Index", index);
        Set(c, "Op", op); Set(c, "Value", value);
        Set(c, "Name", name);
        if (pos != null)
        {
            Type v3 = Get(c, "Pos").GetType();
            Set(c, "Pos", Activator.CreateInstance(v3,
                pos[0], pos[1], pos[2]));
            Set(c, "HasPos", true);
        }
        return c;
    }
    static object Act(int script, int root, string ev,
        string rootName, string route, string op,
        string group, object[] conds, int index,
        float value, string goal, string target,
        string guardText, bool active)
    {
        object a = New(actionT);
        Set(a, "Script", script);
        Set(a, "RootScript", root);
        Set(a, "RootEvent", ev);
        Set(a, "RootName", rootName);
        Set(a, "Route", route);
        Set(a, "Op", op);
        Set(a, "Fn", op);
        Set(a, "GuardGroup", group);
        Set(a, "GuardSupported", conds != null);
        Set(a, "GuardText", guardText);
        Set(a, "ConsumerActive", active);
        Set(a, "PhysicalActive", active);
        Set(a, "Index", index);
        Set(a, "Value", value);
        Set(a, "HasValue", true);
        Set(a, "AtS", 0f);
        Set(a, "GoalName", goal);
        Set(a, "TargetName", target);
        Set(a, "TargetKind",
            target != null ? "object" : "none");
        var list = (IList)Get(a, "GuardConditions");
        if (conds != null)
            foreach (object c in conds) list.Add(c);
        return a;
    }
    static IList Actions(params object[] acts)
    {
        Type lt = typeof(List<>).MakeGenericType(actionT);
        var list = (IList)Activator.CreateInstance(lt);
        foreach (object a in acts) list.Add(a);
        return list;
    }
    static object Store(float x, float y, float z)
    {
        object s = New(storeT);
        Set(s, "PlayerPos", new float[] { x, y, z });
        Set(s, "HasPlayerPos", true);
        ((IList)Get(s, "Inventory")).Add("DataCartridge");
        return s;
    }
    static bool ContainsStr(IEnumerable c, string v)
    {
        if (c == null) return false;
        foreach (object o in c)
            if (v.Equals(o)) return true;
        return false;
    }
    static int ApplyDue(object store, float now,
        IList actions)
    {
        var due = (IList)Call("Tick", store, now);
        int applied = 0;
        foreach (object p in due)
        {
            object a = Get(p, "Action");
            object eff = Call("Apply", store, p, now);
            if (eff == null) continue;
            applied++;
            Console.WriteLine("  applied script " +
                Get(a, "Script") + " " + eff);
            if ("cinematic".Equals(Get(a, "Op")) &&
                Has(core, "ScheduleMovieEnds"))
            {
                var roots = (IList)Call("ScheduleMovieEnds",
                    store, actions, Get(a, "TargetName"),
                    now, Get(a, "Value"));
                Console.WriteLine("  movie_end roots: " +
                    (roots != null ? roots.Count : -1));
            }
            if ("level_timer".Equals(Get(a, "Op")))
                Call("ScheduleTimerHandlers", store, actions,
                    a, p, now);
        }
        return applied;
    }
    static int Fire(object store, IList actions, int root,
        float now)
    {
        int n = (int)Call("ScheduleRoot", store, actions,
            root, now, false);
        Console.WriteLine("  root " + root +
            " scheduled=" + n);
        return ApplyDue(store, now, actions);
    }

    static int Main(string[] args)
    {
        string dll = args[0];
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve +=
            (s, e) =>
            {
                string p = Path.Combine(dir,
                    new AssemblyName(e.Name).Name + ".dll");
                string managed = @"C:\Program Files (x86)" +
                    @"\Steam\steamapps\common\Overload" +
                    @"\Overload_Data\Managed";
                string q = Path.Combine(managed,
                    new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(p))
                    return Assembly.LoadFrom(p);
                return File.Exists(q)
                    ? Assembly.LoadFrom(q) : null;
            };
        asm = Assembly.LoadFrom(dll);
        core = asm.GetType("GameMod.ScriptStateCore");
        navCore = asm.GetType(
            "GameMod.GuidebotBnodeNavCore");
        Check("core present", core != null);
        bool fixedDll = Has(core, "ScheduleMovieEnds") &&
            Has(core, "FormatHudMessage") &&
            Has(navCore, "Components");
        Console.WriteLine("METHODS fixed=" + fixedDll);
        storeT = core.GetNestedType("Store",
            BindingFlags.Public | BindingFlags.NonPublic);
        Type sidecar = asm.GetType("GameMod.D3Sidecar");
        actionT = sidecar.GetNestedType(
            "ScriptStateActionRecord",
            BindingFlags.Public | BindingFlags.NonPublic);
        condT = sidecar.GetNestedType(
            "GuardConditionRecord",
            BindingFlags.Public | BindingFlags.NonPublic);

        float[] holder = { 250.6753f, 118.8268f, 403.1894f };
        object[] near = { Cond("event_distance", 0, "<",
            7f, holder, null) };
        object[] far = { Cond("event_distance", 0, ">=",
            7f, holder, null) };
        string placeGuard =
            "(1) && (qObjGetDistance(Object_handles[15]," +
            "event_data->it_handle)<35.000000f)";
        object hud32 = Act(32, 32, "EVT_AIN_MOVIE_END",
            "UploadMiddle", "movie_end", "hud_message",
            "32:0", new object[0], -1, 0f, null, null,
            "1", true);
        Set(hud32, "MessageName", "GetOut");
        Set(hud32, "MessageText",
            "Upload successful!  Suzuki should now have " +
            "the data!");
        object hudElse = Act(31, 31, "EVT_USE",
            "DataCartridge", "object_activation",
            "hud_message_obj", "31:1", far, -1, 0f, null,
            null, "1", true);
        Set(hudElse, "MessageText",
            "You can't drop the Data Cartridge here!");
        object[] ctr32 = { Cond("script_counter", 32, ">",
            0f, null, null) };
        object[] merc1Alive = { Cond("object_exists", 0,
            "==", 0f, null, "BPSideKick") };
        object[] merc2Alive = { Cond("object_exists", 0,
            "==", 0f, null, "BPMain") };
        object timer37 = Act(37, 38, "EVT_TIMER", null,
            "timer", "end_level", "37:0", new object[0],
            -1, 10f, null, null, "1", true);
        Set(timer37, "HandlerKind", "level");
        Set(timer37, "HandlerTimerId", 5);
        Set(timer37, "AtS", -1f);
        object goal37 = Act(37, 38, "EVT_TIMER", null,
            "timer", "goal_complete", "37:0",
            new object[0], -1, 1f,
            "Give the Data to Suzuki and Return Safely",
            null, "1", true);
        Set(goal37, "HandlerKind", "level");
        Set(goal37, "HandlerTimerId", 5);
        Set(goal37, "AtS", -1f);

        IList acts = Actions(
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "cinematic", "31:0",
                near, -1, 10f, null, "UploadMiddle",
                placeGuard, true),
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "clipboard_store",
                "31:0", near, -1, 0f, null, "DataHolder",
                placeGuard, true),
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "ghost", "31:0",
                near, -1, 0f, null, "DataCartridge",
                placeGuard, true),
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "goal_complete",
                "31:0", near, -1, 1f,
                "Upload the data to Suzuki", null,
                placeGuard, true),
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "door_lock", "31:0",
                near, -1, 1f, null, "PlazaEntrance",
                placeGuard, true),
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "inv_add", "31:1",
                far, -1, 0f, null, "DataCartridge",
                "1", true),
            hudElse,
            hud32,
            Act(35, 35, "EVT_COLLIDE", "ExitUpload",
                "trigger", "goal_enable", "35:0", ctr32,
                -1, 1f, "Defeat the PTMC Mercenaries",
                null, "(ScriptActionCtr_032 > 0)", true),
            Act(35, 35, "EVT_COLLIDE", "ExitUpload",
                "trigger", "ghost", "35:0", ctr32, -1, 0f,
                null, "BPMain", "(ScriptActionCtr_032 > 0)",
                true),
            Act(35, 35, "EVT_COLLIDE", "ExitUpload",
                "trigger", "ghost", "35:0", ctr32, -1, 0f,
                null, "BPSideKick",
                "(ScriptActionCtr_032 > 0)", true),
            Act(38, 38, "EVT_DESTROY", "BPMain",
                "object_damage", "goal_complete", "38:0",
                merc1Alive, -1, 1f,
                "Defeat the PTMC Mercenaries", null,
                "qObjExists(BPSideKick)==false", true),
            Act(38, 38, "EVT_DESTROY", "BPMain",
                "object_damage", "level_timer", "38:0",
                merc1Alive, -1, 0f, null, null,
                "qObjExists(BPSideKick)==false", true),
            Act(39, 39, "EVT_DESTROY", "BPSideKick",
                "object_damage", "goal_complete", "39:0",
                merc2Alive, -1, 1f,
                "Defeat the PTMC Mercenaries", null,
                "qObjExists(BPMain)==false", true),
            Act(39, 39, "EVT_DESTROY", "BPSideKick",
                "object_damage", "level_timer", "39:0",
                merc2Alive, -1, 0f, null, null,
                "qObjExists(BPMain)==false", true),
            goal37, timer37);
        Set(((IList)acts)[12], "TimerId", 5);
        Set(((IList)acts)[12], "DelayS", 3f);
        Set(((IList)acts)[14], "TimerId", 5);
        Set(((IList)acts)[14], "DelayS", 3f);

        // Far from holder: place root held, else not fired.
        object store = Store(505f, 143f, 69f);
        bool preFar = (bool)Call("RootGuardPassesUse",
            store, acts, 31);
        Console.WriteLine("CASE precheck_far passes=" +
            preFar);
        Check("far: upload root held", !preFar);
        Check("far: upload goal not recorded",
            !ContainsStr((IEnumerable)Get(store,
                "GoalsCompleted"),
                "Upload the data to Suzuki"));

        // Merc intro before upload: ctr32 guard holds.
        bool mercEarly = (bool)Call("RootGuardPasses",
            store, acts, 35);
        Console.WriteLine("CASE merc_early passes=" +
            mercEarly);
        Check("merc intro held before movie end",
            !mercEarly);

        // At holder: place fires, cinematic schedules
        // movie_end +10 s, else branch guard-skipped.
        Set(store, "PlayerPos", holder);
        bool preHolder = (bool)Call("RootGuardPassesUse",
            store, acts, 31);
        Console.WriteLine("CASE precheck_holder passes=" +
            preHolder);
        int applied = preHolder
            ? Fire(store, acts, 31, 100f) : 0;
        Check("at holder: place fires", preHolder &&
            applied >= 5);
        Check("upload goal recorded by script",
            ContainsStr((IEnumerable)Get(store,
                "GoalsCompleted"),
                "Upload the data to Suzuki"));
        var doorLocked = (IDictionary)Get(store,
            "DoorLocked");
        Check("PlazaEntrance door_lock applied (value 1)",
            doorLocked.Contains("PlazaEntrance") &&
            (bool)doorLocked["PlazaEntrance"]);
        var hudMsgs = Get(store, "HudMessages") as
            IEnumerable;
        Check("else HUD error NOT shown on place",
            !ContainsStr(hudMsgs,
                "You can't drop the Data Cartridge here!"));

        // Before cinematic ends: no script 32 yet.
        ApplyDue(store, 105f, acts);
        Check("movie HUD not shown before duration",
            !ContainsStr(hudMsgs,
                "Upload successful!  Suzuki should now " +
                "have the data!"));
        // After duration: script 32 fires, ctr32 = 1.
        ApplyDue(store, 111f, acts);
        Check("movie HUD shown after cinematic duration",
            ContainsStr(hudMsgs,
                "Upload successful!  Suzuki should now " +
                "have the data!"));
        var fires = (IDictionary)Get(store, "ScriptFires");
        Check("ctr_032 incremented",
            fires.Contains(32) && (int)fires[32] == 1);

        // ExitUpload trigger: merc intro now fires.
        bool mercOk = (bool)Call("RootGuardPasses",
            store, acts, 35);
        Console.WriteLine("CASE merc_after passes=" +
            mercOk);
        int mercApplied = mercOk
            ? Fire(store, acts, 35, 112f) : 0;
        Check("merc intro fires after upload movie",
            mercOk && mercApplied >= 3);

        // Kill BPMain only: defeat goal held (sidekick
        // alive), no end timer.
        var objStates = (IDictionary)Get(store,
            "ObjectStates");
        objStates["BPMain"] = "destroy";
        Fire(store, acts, 38, 120f);
        Check("one merc dead: defeat goal held",
            !ContainsStr((IEnumerable)Get(store,
                "GoalsCompleted"),
                "Defeat the PTMC Mercenaries"));
        // Kill sidekick: defeat + timer 5 -> end level.
        objStates["BPSideKick"] = "destroy";
        Fire(store, acts, 39, 121f);
        Check("both mercs dead: defeat goal recorded",
            ContainsStr((IEnumerable)Get(store,
                "GoalsCompleted"),
                "Defeat the PTMC Mercenaries"));
        ApplyDue(store, 125f, acts);
        Check("return-safely goal recorded by timer",
            ContainsStr((IEnumerable)Get(store,
                "GoalsCompleted"),
                "Give the Data to Suzuki and Return " +
                "Safely"));
        Check("end_level fired",
            Get(store, "EndLevelFired") != null &&
            (bool)Get(store, "EndLevelFired"));

        // Unsupported-guard defense (live sidecar shape):
        // guarded place actions with non-trivial guard
        // text, empty conditions, inactive; else active.
        IList liveShape = Actions(
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "goal_complete",
                "31:0", null, -1, 1f,
                "Upload the data to Suzuki", null,
                placeGuard, false),
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "door_lock", "31:0",
                null, -1, 1f, null, "PlazaEntrance",
                placeGuard, true),
            Act(31, 31, "EVT_USE", "DataCartridge",
                "object_activation", "inv_add", "31:1",
                new object[0], -1, 0f, null,
                "DataCartridge", "1", true));
        object farStore = Store(505f, 143f, 69f);
        bool livePre = (bool)Call("RootGuardPassesUse",
            farStore, liveShape, 31);
        Console.WriteLine("CASE unsupported_guard passes=" +
            livePre);
        Check("unsupported guarded branch never " +
            "auto-fires far", !livePre);
        Check("heal sees inactive goal marker",
            (bool)Call("UseRootHealNeeded", farStore,
                liveShape, 31));

        // HUD format vararg.
        if (fixedDll)
        {
            object fmt = Act(1, 1, "EVT_COLLIDE", null,
                "trigger", "hud_message_f", "1:0",
                new object[0], -1, 0f, null, null, "1",
                true);
            Set(fmt, "MessageText", "Count %d");
            Set(fmt, "FormatArgKind", "var");
            Set(fmt, "FormatArgIndex", 3);
            ((IDictionary)Get(store, "Vars"))[3] = 7f;
            string formatted = (string)Call(
                "FormatHudMessage", store, fmt);
            Check("hud format var fills %d",
                formatted == "Count 7");
            // Serialize/restore movie-end pending.
            string text = (string)Call("Serialize", store);
            object restored = Call("Restore", text);
            Check("movie-end scheduled survives serialize",
                ContainsStr2((IEnumerable)Get(restored,
                    "MovieEndsScheduled"), 32));
        }

        // GuideBot components: basin 3-4 enclosed.
        if (Has(navCore, "Components"))
        {
            int[] comp = (int[])CallOn(navCore,
                "Components", 5,
                new int[] { 0, 1, 3 },
                new int[] { 1, 2, 4 },
                new int[0], new int[0], new bool[0]);
            Check("components: main 0-2 one basin",
                comp[0] == comp[1] && comp[1] == comp[2]);
            Check("components: car-road 3-4 enclosed basin",
                comp[3] == comp[4] && comp[3] != comp[0]);
        }
        else
        {
            Check("components present", false);
        }

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
    static bool ContainsStr2(IEnumerable c, int v)
    {
        if (c == null) return false;
        foreach (object o in c)
            if (o is int && (int)o == v) return true;
        return false;
    }
}
