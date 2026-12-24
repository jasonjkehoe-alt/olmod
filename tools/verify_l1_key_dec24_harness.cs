using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

// Dec 24 2026 L1 key harness. Entry = Jason's Dec 23
// night L1 flight on deployed 1daf8c99: Dallas script 3
// (EVT_COLLIDE on the passkey item) fired by 3.5 m
// proximity before stock touch (~1 m pickup radius),
// goal completed + "key SRADDoorKey given", but no
// KeyAcquired, key item triggers=0/1 renderers=0/1,
// HUD key not-yet, LEVEL1 door refused. Morning control
// same level: stock touch first (KeyAcquired, item
// triggers=1/1), Dallas grant after, HUD held.
// Drives shipped ScriptStateCore on records exported
// from the deployed sidecars (L1/L2/L3/L6/L12/L15) plus
// the shipped key-grant decision
// (KeyGrantUnlockLevel/KeyGrantRemovesItem). Bad
// control = deployed 1daf8c99: no key-grant decision,
// grant physical step is hide-only, exact symptom.
class Harness
{
    static int fails;
    static Assembly A;
    static Type Core, Rec, Cond, StoreT;
    static Dictionary<string, List<object>> ByLevel =
        new Dictionary<string, List<object>>();
    static bool HasFix;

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
    static object FindAction(string level, int script,
        string op)
    {
        foreach (object a in ByLevel[level])
            if ((int)Get(a, "Script") == script &&
                (string)Get(a, "Op") == op)
                return a;
        return null;
    }
    // One grant applied to a present security-key item.
    // Fixed DLL: shipped decision. Bad control: the old
    // hide-only physical step (unlock unchanged, item
    // present but ghost-hidden, trigger/renderers off).
    static void Grant(string op, float keyNum,
        bool alreadyGranted, ref int unlock,
        ref bool itemPresent, ref bool itemGhosted)
    {
        if (!HasFix)
        {
            itemGhosted = true;
            return;
        }
        object r = Call(Core, "KeyGrantUnlockLevel",
            op, keyNum, unlock, alreadyGranted);
        unlock = (int)r;
        object rm = Call(Core, "KeyGrantRemovesItem",
            op, true);
        if (rm is bool && (bool)rm)
        {
            itemPresent = false;
            itemGhosted = false;
        }
        else
            itemGhosted = true;
    }
    static float KeyNumOf(object a)
    {
        object v = Get(a, "KeyNum");
        return v is float ? (float)v : 0f;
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
        StoreT = Core == null ? null :
            Core.GetNestedType("Store",
                BindingFlags.Public | BindingFlags.NonPublic);
        HasFix = M(Core, "KeyGrantUnlockLevel") != null &&
            M(Core, "KeyGrantRemovesItem") != null &&
            Rec != null && Rec.GetField("KeyNum") != null;
        Console.WriteLine("fixed=" + HasFix);
        Check("core+records present",
            Core != null && Rec != null && StoreT != null);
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
            Set(r, "GoalName",
                p[9].Length > 0 ? p[9] : null);
            if (p[10].Length > 0)
            {
                Set(r, "Value", F(p[10]));
                Set(r, "HasValue", true);
            }
            Set(r, "GuardGroup",
                p[11].Length > 0 ? p[11] : null);
            Set(r, "AtS", F(p[12]));
            Set(r, "ConsumerActive", p[13] == "1");
            Set(r, "PhysicalActive", p[14] == "1");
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
            Set(r, "KeyNum", F(p[17]));
            Set(r, "TargetGname",
                p[18].Length > 0 ? p[18] : null);
            Set(r, "TargetType",
                p[19].Length > 0 ? p[19] : null);
            Set(r, "GuardText",
                p[20].Length > 0 ? p[20] : null);
            var conds = new List<object>();
            if (p[21].Length > 0)
                foreach (string cs in p[21].Split(';'))
                {
                    string[] c = cs.Split(',');
                    object cond =
                        Activator.CreateInstance(Cond);
                    Set(cond, "Kind", c[0]);
                    Set(cond, "Index", int.Parse(c[1]));
                    Set(cond, "Op", c[2]);
                    Set(cond, "Value", F(c[3]));
                    if (c.Length > 4 && c[4].Length > 0)
                        Set(cond, "Name", c[4]);
                    conds.Add(cond);
                }
            Set(r, "GuardConditions", ListOf(conds, Cond));
            Set(r, "TimerId", int.Parse(p[22]));
            Set(r, "DelayS", F(p[23]));
            Set(r, "GuardSupported",
                p.Length > 24 && p[24] == "1");
            if (!ByLevel.ContainsKey(p[0]))
                ByLevel[p[0]] = new List<object>();
            ByLevel[p[0]].Add(r);
        }

        // Jason entry: L1 script 3 proximity grant.
        object store = Activator.CreateInstance(StoreT);
        List<string> eff = Fire(store, ByLevel["L1"], 3, 100f);
        foreach (string e in eff)
            Console.WriteLine("  L1 root3 effect: " + e);
        Check("L1 root3 goal completes (proximity)",
            eff.Exists(e => e.Contains("goal") &&
                e.Contains("completed=1")));
        Check("L1 root3 key given recorded",
            eff.Exists(e => e.Contains("key") &&
                e.Contains("given")));
        object l1 = FindAction("L1", 3, "give_key");
        Check("L1 give_key record key_num parsed =1",
            l1 != null && KeyNumOf(l1) == 1f);
        int unlock = 0;
        bool present = true, ghosted = false;
        Grant("give_key", KeyNumOf(l1), false,
            ref unlock, ref present, ref ghosted);
        Check("L1 key grant unlocks LEVEL1 door",
            unlock >= 1);
        Check("L1 HUD key held after grant (item absent)",
            !present);
        Check("L1 key item removed not ghost-hidden",
            !present && !ghosted);

        // Morning control order: stock touch first, then
        // Dallas grant with item already gone: idempotent.
        int u2 = 1; bool p2 = false, g2 = false;
        if (HasFix)
        {
            object r = Call(Core, "KeyGrantUnlockLevel",
                "give_key", 1f, u2, false);
            u2 = (int)r;
        }
        Check("stock-first order no double grant",
            u2 == 1 && !p2 && !g2);

        // Second case: L3 MainKey give_key.
        object l3 = FindAction("L3", 16, "give_key");
        int u3 = 0; bool p3 = true, g3 = false;
        Grant("give_key", KeyNumOf(l3), false,
            ref u3, ref p3, ref g3);
        Check("L3 MainKey grant unlocks + removes",
            u3 >= 1 && !p3 && !g3);

        // L12 key_num 4: stock AddKey caps at LEVEL3.
        object l12 = FindAction("L12", 58, "give_key");
        Check("L12 give_key record key_num parsed =4",
            l12 != null && KeyNumOf(l12) == 4f);
        int u12 = 3; bool p12 = true, g12 = false;
        Grant("give_key", KeyNumOf(l12), false,
            ref u12, ref p12, ref g12);
        Check("L12 Level4Key grant reaches LEVEL4 door",
            u12 >= 4 && !p12);

        // L2 pass inv_add: stock-equivalent increment,
        // restore heal does not double-count.
        object l2 = FindAction("L2", 11, "inv_add");
        int uL2 = 0; bool pL2 = true, gL2 = false;
        Grant("inv_add", KeyNumOf(l2), false,
            ref uL2, ref pL2, ref gL2);
        Check("L2 pass inv_add increments + removes",
            uL2 == 1 && !pL2 && !gL2);
        int uHeal = 1; bool pHeal = true, gHeal = false;
        Grant("inv_add", 0f, true,
            ref uHeal, ref pHeal, ref gHeal);
        Check("restore heal pass no double increment",
            uHeal == 1 && !pHeal);
        int uOld = 0; bool pOld = true, gOld = false;
        Grant("give_key", 1f, true,
            ref uOld, ref pOld, ref gOld);
        Check("restore heal pre-fix save grants key",
            uOld == 1 && !pOld);

        // Non-key grants keep old behaviour decisions.
        if (HasFix)
        {
            object rm = Call(Core, "KeyGrantRemovesItem",
                "inv_add", false);
            Check("non-key inv_add not key-removed",
                rm is bool && !(bool)rm);
            object ru = Call(Core, "KeyGrantUnlockLevel",
                "inv_remove", 0f, 2, false);
            Check("inv_remove never grants unlock",
                (int)ru == 2);
            object rg = Call(Core, "KeyGrantUnlockLevel",
                "give_invisible_key", 0f, 0, false);
            Check("give_invisible_key no stock unlock",
                (int)rg == 0);
        }
        else
        {
            Check("non-key inv_add not key-removed", false);
            Check("inv_remove never grants unlock", false);
            Check("give_invisible_key no stock unlock",
                false);
        }

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
