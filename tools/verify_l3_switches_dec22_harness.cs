using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

// Harness: Dec 22 2026 L3 switches stock+dead (Jason flight).
// Drives the exact built GameMod.dll:
//  - SwitchGraft exact D3 model table (lukelever/handle/
//    forcefield parts+tris+textures; cooling absent)
//  - bump-vs-shoot guard truth (qObjIsPlayerWeapon held on
//    bump, qObjIsPlayerOrPlayerWeapon passes)
//  - RadioDoorLock two-switch chain with event_is_player
//    conds: bump does not consume, shoot1 guard-held door,
//    shoot2 unlocks; RadioToggle repeatable var toggle.
// Bad control = staged base DLL 44ca62c (helpers absent).
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }
    static object New(Type t) { return Activator.CreateInstance(t); }
    static void Set(object o, string f, object v)
    { o.GetType().GetField(f).SetValue(o, v); }
    static object Get(object o, string f)
    { return o.GetType().GetField(f).GetValue(o); }

    static Type core, storeT, actT, condT, vecT;
    static object store;
    static IList actions;
    static MethodInfo schedule, tick, apply, rootGuard;

    static object Vec(float x, float y, float z)
    {
        return Activator.CreateInstance(vecT,
            new object[] { x, y, z });
    }
    static object Cond(string kind, int index, string op,
        float value)
    {
        object c = New(condT);
        Set(c, "Kind", kind); Set(c, "Index", index);
        Set(c, "Op", op); Set(c, "Value", value);
        return c;
    }
    static object Act(int root, string op, string rootName,
        object rootPos, string guardText,
        params object[] conds)
    {
        object a = New(actT);
        Set(a, "Op", op);
        Set(a, "Route", "object_activation");
        Set(a, "RootEvent", "EVT_COLLIDE");
        Set(a, "RootType", "SWITCH");
        Set(a, "RootScript", root); Set(a, "Script", root);
        Set(a, "RootName", rootName);
        Set(a, "RootPos", rootPos); Set(a, "HasRootPos", true);
        Set(a, "ConsumerActive", true);
        Set(a, "GuardSupported", true);
        Set(a, "GuardText", guardText);
        Set(a, "TargetKind", "object");
        Set(a, "TargetName", "RadioDoor");
        Set(a, "TargetSlot", -1);
        Set(a, "Index", -1); Set(a, "TimerId", -1);
        Set(a, "GuardGroup", root + ":" + op);
        IList gc = (IList)Get(a, "GuardConditions");
        foreach (object c in conds) gc.Add(c);
        actions.Add(a);
        return a;
    }
    static bool GuardOk(int root)
    {
        return (bool)rootGuard.Invoke(null,
            new object[] { store, actions, root });
    }
    static List<string> Fire(int root, float now)
    {
        schedule.Invoke(null, new object[] {
            store, actions, root, now, false });
        var effects = new List<string>();
        IList due = (IList)tick.Invoke(null,
            new object[] { store, now });
        foreach (object p in due)
        {
            string fx = (string)apply.Invoke(null,
                new object[] { store, p, now });
            effects.Add(fx ?? "(guard)");
        }
        return effects;
    }
    static void SetEvent(bool weapon, bool bump)
    {
        Set(store, "EventIsWeapon", weapon);
        Set(store, "EventIsBump", bump);
    }

    static int Main(string[] args)
    {
        string dll = args[0];
        string dir = Path.GetDirectoryName(dll);
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            string[] roots = {
                dir,
                @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14",
                @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
            };
            foreach (string r in roots)
            {
                string p = Path.Combine(r, name);
                if (File.Exists(p)) return Assembly.LoadFrom(p);
            }
            return null;
        };
        Assembly asm = Assembly.LoadFrom(dll);
        core = asm.GetType("GameMod.ScriptStateCore");
        Type graftT = asm.GetType("GameMod.SwitchGraft");
        Check("core+graft types present",
            core != null && graftT != null);
        if (core == null || graftT == null)
        {
            Console.WriteLine("FAILS: " + fails);
            return 1;
        }
        MethodInfo modelFor = graftT.GetMethod("ModelFor",
            BindingFlags.NonPublic | BindingFlags.Static);
        MethodInfo allowsBump = core.GetMethod(
            "GuardAllowsBump",
            BindingFlags.Public | BindingFlags.Static);
        MethodInfo eventPasses = core.GetMethod(
            "EventPlayerPasses",
            BindingFlags.Public | BindingFlags.Static);
        Check("graft/bump helpers present",
            modelFor != null && allowsBump != null &&
            eventPasses != null);
        if (modelFor == null || allowsBump == null ||
            eventPasses == null)
        {
            Console.WriteLine("FAILS: " + fails);
            return 1;
        }
        // Exact D3 model table.
        object luke = modelFor.Invoke(null,
            new object[] { "lukeleverswitch.OOF" });
        Check("lukeleverswitch model present", luke != null);
        if (luke != null)
        {
            Array parts = (Array)Get(luke, "Parts");
            Array tex = (Array)Get(luke, "Textures");
            int tris = 0;
            foreach (object part in parts)
                tris += ((Array)Get(part, "Tris")).Length / 3;
            Check("lukelever 2 parts 68 tris", parts.Length == 2
                && tris == 68);
            Check("lukelever textures warning1/greycap/antlite",
                tex.Length == 3 &&
                (string)tex.GetValue(0) == "warning1");
        }
        Check("handleswitch model present",
            modelFor.Invoke(null,
                new object[] { "handleswitch.OOF" }) != null);
        Check("forcefieldswitch model present",
            modelFor.Invoke(null,
                new object[] { "forcefieldswitch.OOF" }) != null);
        Check("cooling (no model) absent, stock stands",
            modelFor.Invoke(null,
                new object[] { (string)null }) == null);
        // Bump truth.
        string weaponGuard =
            "(qObjIsPlayerWeapon(event_data->it_handle)==true)";
        string bumpGuard =
            "(qObjIsPlayerOrPlayerWeapon(event_data->it_handle)==1)";
        Check("weapon guard does not allow bump",
            !(bool)allowsBump.Invoke(null,
                new object[] { weaponGuard }));
        Check("player-or-weapon guard allows bump",
            (bool)allowsBump.Invoke(null,
                new object[] { bumpGuard }));
        Check("bump held on weapon-only",
            !(bool)eventPasses.Invoke(null,
                new object[] { false, true, weaponGuard }));
        Check("bump passes player-or-weapon (Goodie)",
            (bool)eventPasses.Invoke(null,
                new object[] { false, true, bumpGuard }));
        Check("shoot passes both",
            (bool)eventPasses.Invoke(null,
                new object[] { true, false, weaponGuard }) &&
            (bool)eventPasses.Invoke(null,
                new object[] { true, false, bumpGuard }));

        storeT = core.GetNestedType("Store");
        actT = asm.GetType(
            "GameMod.D3Sidecar+ScriptStateActionRecord");
        condT = asm.GetType(
            "GameMod.D3Sidecar+GuardConditionRecord");
        vecT = actT.GetField("RootPos").FieldType;
        schedule = core.GetMethod("ScheduleRoot",
            new Type[] { storeT,
                typeof(List<>).MakeGenericType(actT),
                typeof(int), typeof(float), typeof(bool) });
        tick = core.GetMethod("Tick");
        apply = core.GetMethod("Apply");
        rootGuard = core.GetMethod("RootGuardPasses");
        store = New(storeT);
        actions = (IList)Activator.CreateInstance(
            typeof(List<>).MakeGenericType(actT));

        object p1 = Vec(67.3f, 20.0f, 190.0f);
        object p2 = Vec(39.6f, 19.8f, 262.2f);
        Act(17, "play_anim", "RadioDoorSwitch1", p1,
            weaponGuard,
            Cond("script_counter", 17, "<", 1f),
            Cond("event_is_player", 0, "==", 1f));
        Act(17, "door_lock", "RadioDoorSwitch1", p1,
            weaponGuard,
            Cond("script_counter", 17, "<", 1f),
            Cond("event_is_player", 0, "==", 1f),
            Cond("script_counter", 9, ">", 0f));
        Act(9, "play_anim", "RadioDoorSwitch2", p2,
            weaponGuard,
            Cond("script_counter", 9, "<", 1f),
            Cond("event_is_player", 0, "==", 1f));
        Act(9, "door_lock", "RadioDoorSwitch2", p2,
            weaponGuard,
            Cond("script_counter", 9, "<", 1f),
            Cond("event_is_player", 0, "==", 1f),
            Cond("script_counter", 17, ">", 0f));
        object p3 = Vec(113.3f, 26.1f, 264.0f);
        Act(18, "var_set", "RadioToggle1", p3, weaponGuard,
            Cond("event_is_player", 0, "==", 1f),
            Cond("var", 0, "==", 0f));
        // var_set value 1 via Value field
        Set(actions[actions.Count - 1], "Value", 1f);
        Set(actions[actions.Count - 1], "Index", 0);

        // Bump switch1: guard held, not consumed.
        SetEvent(false, true);
        Check("bump RadioDoorSwitch1 guard held",
            !GuardOk(17));
        Check("bump RadioToggle guard held", !GuardOk(18));
        // Shoot switch1: anim passes, door held.
        SetEvent(true, false);
        Check("shoot switch1 guard passes", GuardOk(17));
        List<string> fx1 = Fire(17, 1f);
        Check("shoot1: no door unlock yet",
            !fx1.Exists(e => e.Contains("locked=False")));
        Check("shoot1: anim frame applied",
            fx1.Exists(e => e.Contains("anim frame")));
        // Shoot switch2: unlock.
        Check("shoot switch2 guard passes", GuardOk(9));
        List<string> fx2 = Fire(9, 2f);
        Check("shoot2: door unlock applied",
            fx2.Exists(e => e.Contains("locked=False")));
        // Toggle: shoot fires var, repeat guard now held
        // (var==1), bump still held.
        Check("toggle shoot guard passes", GuardOk(18));
        Fire(18, 3f);
        IDictionary vars = (IDictionary)Get(store, "Vars");
        Check("toggle var set", vars.Contains(0) &&
            (float)vars[0] == 1f);
        SetEvent(false, true);
        Check("toggle bump held after", !GuardOk(18));

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
