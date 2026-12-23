using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

// Harness: Dec 23 2026 cartridge place-guard soft-lock.
// Drives the shipped ScriptStateCore (ScheduleRoot /
// Apply / guard pre-checks) through acquire -> holder
// -> switch with the Dallas L3 script 48/60 shapes
// (python verifier independently asserts those shapes
// against the deployed L3 sidecar):
//   script 48 EVT_USE: guarded place branch
//     (event_distance < 6 m to holder: goal_complete
//     Place, flag_set 9, clipboard_store, ghost
//     Final) + unconditional else (ghost Original,
//     inv_add Original = keep item).
//   script 60 switch: guard ctr<1 + player weapon +
//     flag 9; goal_complete Upload, timer 10.
// Bad control = live pre-fix DLL: no guarded-branch
// pre-check, so the harness falls back to the shipped
// any-action RootGuardPasses -- which passes far from
// the holder on the else branch, consumes the root,
// flag 9 never sets, switch guard holds (Jason's
// flight). Fixed DLL must hold far, place at holder,
// switch fires, heal decision correct.
class Harness
{
    static Assembly asm;
    static Type core, storeT, actionT, condT;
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
        o.GetType().GetField(field,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance).SetValue(o, v);
    }
    static object Get(object o, string field)
    {
        return o.GetType().GetField(field,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance).GetValue(o);
    }
    static object Call(string name, params object[] args)
    {
        MethodInfo m = null;
        foreach (MethodInfo cand in core.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static))
            if (cand.Name == name &&
                cand.GetParameters().Length == args.Length)
                m = cand;
        if (m == null) return null;
        return m.Invoke(null, args);
    }
    static bool Has(string name)
    {
        return core.GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static) != null;
    }

    static object Cond(string kind, int index, string op,
        float value, float[] pos)
    {
        object c = New(condT);
        Set(c, "Kind", kind); Set(c, "Index", index);
        Set(c, "Op", op); Set(c, "Value", value);
        if (pos != null)
        {
            Type v3 = Get(c, "Pos").GetType();
            object v = Activator.CreateInstance(v3,
                pos[0], pos[1], pos[2]);
            Set(c, "Pos", v); Set(c, "HasPos", true);
        }
        return c;
    }
    static object Action(int script, string ev, string name,
        string op, string group, object[] conds,
        int index, float value, string goal,
        string target)
    {
        object a = New(actionT);
        Set(a, "Script", script);
        Set(a, "RootScript", script);
        Set(a, "RootEvent", ev);
        Set(a, "RootName", name);
        Set(a, "Route", "object_activation");
        Set(a, "Op", op);
        Set(a, "Fn", op);
        Set(a, "GuardGroup", group);
        Set(a, "GuardSupported", true);
        Set(a, "ConsumerActive", true);
        Set(a, "Index", index);
        Set(a, "Value", value);
        Set(a, "HasValue", true);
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
    static object Store(float x, float y, float z,
        bool withCartridge)
    {
        object s = New(storeT);
        Set(s, "PlayerPos", new float[] { x, y, z });
        Set(s, "HasPlayerPos", true);
        if (withCartridge)
            ((IList)Get(s, "Inventory"))
                .Add("Original Cartridge");
        return s;
    }
    static bool ContainsStr(IEnumerable c, string v)
    {
        foreach (object o in c)
            if (v.Equals(o)) return true;
        return false;
    }
    static bool Flag(object store, int idx)
    {
        var d = (IDictionary)Get(store, "Flags");
        return d.Contains(idx) && (bool)d[idx];
    }
    // Schedule + apply every due pending; returns count
    // of actions whose guard passed.
    static int Fire(object store, IList actions, int root)
    {
        int n = (int)Call("ScheduleRoot", store, actions,
            root, 100f, false);
        var due = (IList)Call("Tick", store, 100f);
        int applied = 0;
        foreach (object p in due)
            if (Call("Apply", store, p, 100f) != null)
                applied++;
        Console.WriteLine("  root " + root +
            " scheduled=" + n + " applied=" + applied);
        return applied;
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
        Check("core present", core != null);
        bool fixedDll = Has("RootGuardPassesUse") &&
            Has("UseRootHealNeeded");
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

        float[] holder = { 519.4f, -16.5f, 740.7f };
        object[] dist = { Cond("event_distance", 0, "<",
            6f, holder) };
        IList acts = Actions(
            Action(48, "EVT_USE", "Original Cartridge",
                "goal_complete", "48:0", dist, -1, 1f,
                "Place the Cartridge between Upload Nodes",
                null),
            Action(48, "EVT_USE", "Original Cartridge",
                "flag_set", "48:0", dist, 9, 1f, null,
                null),
            Action(48, "EVT_USE", "Original Cartridge",
                "clipboard_store", "48:0", dist, -1, 0f,
                null, "Final Cartridge"),
            Action(48, "EVT_USE", "Original Cartridge",
                "ghost", "48:0", dist, -1, 0f, null,
                "Final Cartridge"),
            Action(48, "EVT_USE", "Original Cartridge",
                "ghost", "48:1", null, -1, 0f, null,
                "Original Cartridge"),
            Action(48, "EVT_USE", "Original Cartridge",
                "inv_add", "48:1", null, -1, 0f, null,
                "Original Cartridge"),
            Action(60, "EVT_COLLIDE", "DataTransferSwitch",
                "goal_complete", "60:0",
                new object[] {
                    Cond("script_counter", 60, "<", 1f,
                        null),
                    Cond("event_is_player", 0, "==", 1f,
                        null),
                    Cond("flag", 9, "==", 1f, null) },
                -1, 1f, "Activate Data Upload", null),
            Action(60, "EVT_COLLIDE", "DataTransferSwitch",
                "level_timer", "60:0",
                new object[] {
                    Cond("script_counter", 60, "<", 1f,
                        null),
                    Cond("flag", 9, "==", 1f, null) },
                -1, 0f, null, null));
        // Timer id for the upload timer action.
        Set(((IList)acts)[7], "TimerId", 10);
        Set(((IList)acts)[7], "DelayS", 3f);

        // --- Chain: acquire (far) -> holder -> switch.
        // Player at cartridge spawn, ~150 m from holder.
        object store = Store(370.4f, -14.6f, 770.3f, true);
        var fired = new HashSet<int>();
        bool preFar = fixedDll
            ? (bool)Call("RootGuardPassesUse", store,
                  acts, 48)
            : (bool)Call("RootGuardPasses", store, acts,
                  48);
        Console.WriteLine("CASE precheck_far passes=" +
            preFar);
        if (preFar)
        {
            Fire(store, acts, 48);
            fired.Add(48);
        }
        Check("far from holder: place root held",
            !preFar);
        Check("far: flag9 still false", !Flag(store, 9));

        // Player flies into holder centre.
        Set(store, "PlayerPos", holder);
        bool preHolder = !fired.Contains(48) &&
            (fixedDll
                ? (bool)Call("RootGuardPassesUse", store,
                      acts, 48)
                : (bool)Call("RootGuardPasses", store,
                      acts, 48));
        Console.WriteLine("CASE precheck_holder passes=" +
            preHolder);
        if (preHolder)
        {
            Fire(store, acts, 48);
            fired.Add(48);
        }
        Check("at holder: place root fires", preHolder);
        Check("at holder: flag9 set", Flag(store, 9));
        var goals = (IEnumerable)Get(store,
            "GoalsCompleted");
        Check("place goal recorded by script",
            ContainsStr(goals,
                "Place the Cartridge between Upload Nodes"));

        // Shoot the transfer switch (weapon event).
        bool switchOk = (bool)Call("RootGuardPasses",
            store, acts, 60);
        Console.WriteLine("CASE switch_guard passes=" +
            switchOk);
        int switchApplied = 0;
        if (switchOk) switchApplied = Fire(store, acts, 60);
        Check("switch root fires after place", switchOk &&
            switchApplied > 0);
        Check("upload goal recorded",
            ContainsStr(goals, "Activate Data Upload"));
        var timers = (IDictionary)Get(store,
            "ArmedTimers");
        Check("super-thief timer armed", timers.Contains(10));

        // --- Heal decisions.
        if (fixedDll)
        {
            // Jason's saved soft-lock: root consumed,
            // cartridge in inventory, flag9 missing,
            // place goal proximity-completed (not in
            // store record).
            object soft = Store(429.4f, -15.9f, 763.5f,
                true);
            Check("heal soft-locked save",
                (bool)Call("UseRootHealNeeded", soft,
                    acts, 48));
            // After heal un-fire, holder place works.
            Set(soft, "PlayerPos", holder);
            Check("healed: holder precheck passes",
                (bool)Call("RootGuardPassesUse", soft,
                    acts, 48));
            Fire(soft, acts, 48);
            Check("healed: flag9 set at holder",
                Flag(soft, 9));
            Check("healed: switch guard passes",
                (bool)Call("RootGuardPasses", soft, acts,
                    60));
            // Legit placed: markers set -> no heal.
            Check("no heal after legit place",
                !(bool)Call("UseRootHealNeeded", soft,
                    acts, 48));
            // No cartridge -> no heal.
            object empty = Store(519.4f, -16.5f, 740.7f,
                false);
            Check("no heal without cartridge",
                !(bool)Call("UseRootHealNeeded", empty,
                    acts, 48));
            // All-unconditional use root still fires.
            IList keep = Actions(Action(62, "EVT_USE",
                "Final Cartridge", "inv_add", "62:0",
                null, -1, 0f, null, "Final Cartridge"));
            Check("unconditional use root passes",
                (bool)Call("RootGuardPassesUse", empty,
                    keep, 62));
            // Control: non-use mixed root unchanged --
            // any-action RootGuardPasses still passes
            // on unconditional var_inc (L2 turret count).
            IList turret = Actions(
                Action(1, "EVT_DESTROY", "Turret",
                    "goal_complete", "1:0",
                    new object[] { Cond("var", 0, ">",
                        4f, null) },
                    -1, 1f, "Perimeter", null),
                Action(1, "EVT_DESTROY", "Turret",
                    "var_inc", "1:1", null, 0, 0f, null,
                    null));
            Check("control destroy root any-action passes",
                (bool)Call("RootGuardPasses", empty,
                    turret, 1));
        }
        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
