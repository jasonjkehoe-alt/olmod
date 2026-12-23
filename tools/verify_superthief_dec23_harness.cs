using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

// Dec 23 2026 SuperThief harness. Drives shipped pure
// cores + ScriptStateCore chain. Bad control = live
// 1f87fde1: no RobotDestroyFires / SuperModeStep /
// SuperDesiredVelocity, so harness falls back to the
// shipped-at-the-time decisions (Bot==null read as
// dead; no chase velocity) and must FAIL the chain:
// premature destroy -> Final in inventory before
// upload (cartridge never stolen), no approach.
// Fixed: unbound never dead, script-91 ghost steals
// cartridge, melee chase closes 20 m to bump range
// with player stationary, kill fires destroy root,
// reacquire only then, laser sight end capped.
class Harness
{
    static Assembly asm;
    static Type core, storeT, actionT, condT, thiefT;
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
    static void Set(object o, string f, object v)
    {
        o.GetType().GetField(f, BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(o, v);
    }
    static object Get(object o, string f)
    {
        return o.GetType().GetField(f, BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.Instance)
            .GetValue(o);
    }
    static object CallOn(Type t, string name,
        params object[] args)
    {
        foreach (MethodInfo cand in t.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static))
            if (cand.Name == name &&
                cand.GetParameters().Length == args.Length)
                return cand.Invoke(null, args);
        return null;
    }
    static bool Has(Type t, string name)
    {
        return t != null && t.GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static) != null;
    }
    static object Cond(string kind, string name, string op,
        float value)
    {
        object c = New(condT);
        Set(c, "Kind", kind); Set(c, "Op", op);
        Set(c, "Value", value);
        try { Set(c, "Name", name); } catch { }
        return c;
    }
    static object Action(int script, string op,
        string group, object[] conds, string goal,
        string target, float value)
    {
        object a = New(actionT);
        Set(a, "Script", script);
        Set(a, "RootScript", script);
        Set(a, "RootEvent", "EVT_COLLIDE");
        Set(a, "Route", "object_activation");
        Set(a, "Op", op); Set(a, "Fn", op);
        Set(a, "GuardGroup", group);
        Set(a, "GuardSupported", true);
        Set(a, "ConsumerActive", true);
        Set(a, "Value", value); Set(a, "HasValue", true);
        Set(a, "GoalName", goal);
        Set(a, "TargetName", target);
        Set(a, "TargetKind", target != null ? "object" : "none");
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
    static int Fire(object store, IList actions, int root)
    {
        int n = (int)CallOn(core, "ScheduleRoot", store,
            actions, root, 100f, false);
        var due = (IList)CallOn(core, "Tick", store, 100f);
        int applied = 0;
        foreach (object p in due)
            if (CallOn(core, "Apply", store, p, 100f) != null)
                applied++;
        Console.WriteLine("  root " + root +
            " scheduled=" + n + " applied=" + applied);
        return applied;
    }
    static bool Inv(object store, string name)
    {
        foreach (object o in (IEnumerable)Get(store, "Inventory"))
            if (name.Equals(o)) return true;
        return false;
    }

    static int Main(string[] args)
    {
        string dll = args[0];
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string p = Path.Combine(dir,
                new AssemblyName(e.Name).Name + ".dll");
            string managed = @"C:\Program Files (x86)" +
                @"\Steam\steamapps\common\Overload" +
                @"\Overload_Data\Managed";
            string q = Path.Combine(managed,
                new AssemblyName(e.Name).Name + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
            return File.Exists(q) ? Assembly.LoadFrom(q) : null;
        };
        asm = Assembly.LoadFrom(dll);
        core = asm.GetType("GameMod.ScriptStateCore");
        thiefT = asm.GetType("GameMod.ThiefSteal");
        bool fixedDll = Has(core, "RobotDestroyFires")
            && Has(thiefT, "SuperModeStep")
            && Has(thiefT, "SuperDesiredVelocity");
        Console.WriteLine("METHODS fixed=" + fixedDll);

        // --- Destroy decision truth table.
        // Old shipped logic: dead = (Bot == null) ||
        // dying || hp<=0. Unbound (NO ROBOT NEAR) fired.
        Func<bool,bool,bool,bool,float,bool> destroy =
            (bound, seen, gone, dying, hp) => fixedDll
                ? (bool)CallOn(core, "RobotDestroyFires",
                      bound, seen, gone, dying, hp)
                : (!bound || gone || dying || hp <= 0f);
        Check("unbound ghosted alive hp326: no destroy",
            !destroy(false, false, true, false, 326f));
        Check("bound alive hp326: no destroy",
            !destroy(true, true, false, false, 326f));
        Check("bound dying: destroy fires",
            destroy(true, true, false, true, 0f));
        Check("bound vanished after seen alive: fires",
            destroy(true, true, true, false, 1f));
        Check("control turret bound hp0: fires",
            destroy(true, true, false, false, 0f));

        // --- Cartridge chain (Dallas L3 shapes, asserted
        // independently in the python verifier):
        // 87 destroy: ghost0 Final (drop at corpse)
        // 91 intro: ghost1 Final (script steals it)
        // 49 collide: guard exists(SuperThief)==0 +
        // flag9 -> goal Reacquire + inv_add Final
        storeT = core.GetNestedType("Store",
            BindingFlags.Public | BindingFlags.NonPublic);
        Type sidecar = asm.GetType("GameMod.D3Sidecar");
        actionT = sidecar.GetNestedType(
            "ScriptStateActionRecord",
            BindingFlags.Public | BindingFlags.NonPublic);
        condT = sidecar.GetNestedType(
            "GuardConditionRecord",
            BindingFlags.Public | BindingFlags.NonPublic);
        object[] guard49 = {
            Cond("object_exists", "SuperThief", "==", 0f),
            Cond("flag", null, "==", 1f) };
        try { Set(guard49[1], "Index", 9); } catch { }
        IList acts = Actions(
            Action(87, "ghost", "87:0", null, null,
                "Final Cartridge", 0f),
            Action(91, "ghost", "91:0", null, null,
                "Final Cartridge", 1f),
            Action(49, "goal_complete", "49:0", guard49,
                "Reacquire the Data Cartridge", null, 1f),
            Action(49, "inv_add", "49:0", guard49, null,
                "Final Cartridge", 0f));
        object store = New(storeT);
        Set(store, "PlayerPos", new float[] { 516f, -17f, 741f });
        Set(store, "HasPlayerPos", true);
        ((IDictionary)Get(store, "Flags"))[9] = true;

        // Load moment: binding unbound, thief alive.
        bool premature = destroy(false, false, true,
            false, 326f);
        Console.WriteLine("CASE premature_destroy=" + premature);
        if (premature)
        {
            // Old chain: 87 fires, store marks SuperThief
            // destroyed, 49 guard passes, Final credited
            // before upload -- cartridge never stolen.
            ((IDictionary)Get(store, "ObjectStates"))
                ["SuperThief"] = "destroy";
            Fire(store, acts, 87);
            Fire(store, acts, 49);
        }
        Check("load: Final NOT in inventory pre-upload",
            !Inv(store, "Final Cartridge"));

        // Upload + intro: script 91 ghosts Final = steal.
        Fire(store, acts, 91);
        var states = (IDictionary)Get(store, "ObjectStates");
        Console.WriteLine("CASE final_state=" +
            (states.Contains("Final Cartridge")
                ? states["Final Cartridge"] : "none"));
        Check("intro: cartridge stolen (ghosted by script), "
            + "not in inventory",
            !Inv(store, "Final Cartridge"));

        // 49 while thief alive must hold.
        bool guardAlive = (bool)CallOn(core,
            "RootGuardPasses", store, acts, 49);
        Console.WriteLine("CASE reacquire_guard_alive=" +
            guardAlive);
        Check("thief alive: reacquire guard held",
            !guardAlive);

        // Kill: bound dying -> 87 drops Final, 49 fires.
        bool killFires = destroy(true, true, false, true, 0f);
        if (killFires)
        {
            states["SuperThief"] = "destroy";
            Fire(store, acts, 87);
            Fire(store, acts, 49);
        }
        Check("kill: Final returned to inventory",
            Inv(store, "Final Cartridge"));

        // --- Chase-and-steal simulation, player fixed.
        // Start 20 m away; D3 mode cycle with forced
        // melee after ranged expiry; shipped desired
        // velocity + accel steer; bump radius 2.2 m.
        Vector3 pos = new Vector3(0f, 0f, 0f);
        Vector3 player = new Vector3(20f, 0f, 0f);
        Vector3 vel = Vector3.zero;
        int mode = 0; float until = 0f; float t = 0f;
        float minDist = 20f; bool bumped = false;
        for (int i = 0; i < 60 * 30 && !bumped; i++)
        {
            t += 1f / 60f;
            if (fixedDll)
            {
                int next = (int)CallOn(thiefT,
                    "SuperModeStep", mode, true,
                    t >= until, 0.9f, 1f);
                if (next != mode)
                {
                    mode = next;
                    until = t + (float)CallOn(thiefT,
                        "SuperModeDuration", mode, 0.5f);
                }
                Vector3 desired = (Vector3)CallOn(thiefT,
                    "SuperDesiredVelocity", mode, pos,
                    player, Vector3.right, Vector3.up,
                    6f, 8f, 8f, t, 0);
                vel = (Vector3)CallOn(thiefT,
                    "SteerVelocity", vel, desired,
                    21.2f, 1f / 60f);
            }
            else
            {
                // Old: no mode consumer, CLAW jitter in
                // place (net ~0 over the encounter).
                vel = new Vector3(
                    (float)Math.Sin(t * 2.0) * 0.5f, 0f,
                    (float)Math.Cos(t * 1.7) * 0.5f);
            }
            pos += vel * (1f / 60f);
            float d = Vector3.Distance(pos, player);
            if (d < minDist) minDist = d;
            if (d <= 2.2f) bumped = true;
        }
        Console.WriteLine("CASE chase minDist=" +
            minDist.ToString("F2") + " bumped=" + bumped +
            " mode=" + mode + " t=" + t.ToString("F1"));
        Check("chase: closes 20m to bump/steal range, "
            + "player stationary", bumped);

        // Mode table spot checks (fixed only; old fails
        // via chase/cartridge checks above).
        if (fixedDll)
        {
            Check("mode wait->ranged on visible",
                (int)CallOn(thiefT, "SuperModeStep",
                    0, true, false, 0.5f, 1f) == 1);
            Check("mode ranged expiry -> melee (rand>20/150)",
                (int)CallOn(thiefT, "SuperModeStep",
                    1, true, true, 0.9f, 1f) == 2);
            Check("mode melee expiry -> ranged",
                (int)CallOn(thiefT, "SuperModeStep",
                    2, true, true, 0.9f, 1f) == 1);
            Check("mode very hurt forces ranged",
                (int)CallOn(thiefT, "SuperModeStep",
                    2, true, false, 0.9f, 0.01f) == 1);
            Check("mode ghosted -> wait",
                (int)CallOn(thiefT, "SuperModeStep",
                    2, false, true, 0.9f, 1f) == 0);
            Vector3 end = (Vector3)CallOn(thiefT,
                "LaserSightEnd", Vector3.zero,
                Vector3.forward, 9999f);
            Check("laser sight end capped 400m",
                Math.Abs(end.magnitude - 400f) < 0.1f);
            Vector3 end2 = (Vector3)CallOn(thiefT,
                "LaserSightEnd", Vector3.zero,
                Vector3.forward, 12f);
            Check("laser sight end at hit 12m",
                Math.Abs(end2.magnitude - 12f) < 0.1f);
        }
        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
