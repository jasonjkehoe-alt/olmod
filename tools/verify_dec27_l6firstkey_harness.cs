using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
// Dec 27 2026 L6 first key harness: drives the shipped
// ScriptStateCore.Apply through the Builders forcefield
// sequence start (script 29): var15 = 60 - difficulty*10,
// level timer 3 = var15, HUD "%.0f seconds on the clock!".
// Bad control (Priest DLL 26173EC2): no ValueExpr field, the
// var_set applies value 0 and the timer arms +0 -- Jason's
// instant "Time's up!".
class Harness
{
    static int fails;
    static Assembly A;
    static void Check(string name, bool cond, object detail)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name +
            " " + detail);
        if (!cond) fails++;
    }
    static Type Find(string suffix)
    {
        try {
            foreach (Type x in A.GetTypes())
                if (x.FullName != null &&
                    x.FullName.EndsWith(suffix)) return x;
        } catch (ReflectionTypeLoadException ex) {
            foreach (Type x in ex.Types)
                if (x != null && x.FullName != null &&
                    x.FullName.EndsWith(suffix)) return x;
        }
        return null;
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
    static object Expr(string kind, float val, int idx,
        object a, object b)
    {
        Type t = Find("DelayExprRecord");
        object e = Activator.CreateInstance(t);
        Set(e, "Kind", kind); Set(e, "Value", val);
        Set(e, "Index", idx); Set(e, "A", a); Set(e, "B", b);
        return e;
    }
    static object Action(string op, int index, int timerId)
    {
        Type t = Find("ScriptStateActionRecord");
        object r = Activator.CreateInstance(t);
        Set(r, "Op", op); Set(r, "Index", index);
        Set(r, "TimerId", timerId);
        Set(r, "TargetKind", "none");
        Set(r, "GuardSupported", true);
        Set(r, "ConsumerActive", true);
        Set(r, "Script", 29); Set(r, "RootScript", 29);
        Set(r, "Route", "trigger");
        return r;
    }
    static string Apply(Type core, object store, object action,
        float now)
    {
        Type pt = Find("ScriptStateCore+Pending");
        if (pt == null) pt = Find("+Pending");
        object p = Activator.CreateInstance(pt);
        Set(p, "Action", action);
        MethodInfo m = core.GetMethod("Apply",
            BindingFlags.Public | BindingFlags.Static);
        object r = m.Invoke(null, new object[] { store, p, now });
        return r == null ? null : r.ToString();
    }
    static int Main(string[] args)
    {
        A = Assembly.LoadFrom(args[0]);
        Type core = Find("ScriptStateCore");
        Type storeT = Find("ScriptStateCore+Store");
        if (storeT == null) storeT = Find("+Store");
        object store = Activator.CreateInstance(storeT);
        Set(store, "Difficulty", 0); // Trainee, Jason's flight
        // var15 = 60 - difficulty*10
        object varSet = Action("var_set", 15, -1);
        Set(varSet, "Value", 0f); // old sidecar literal: null->0
        object tree = Expr("sub", 0, -1,
            Expr("const", 60f, -1, null, null),
            Expr("mul", 0, -1,
                Expr("difficulty", 0, -1, null, null),
                Expr("const", 10f, -1, null, null)));
        bool hasValueExpr =
            varSet.GetType().GetField("ValueExpr") != null;
        Check("ValueExpr field present", hasValueExpr, "");
        Set(varSet, "ValueExpr", tree);
        string log1 = Apply(core, store, varSet, 100f);
        IDictionary vars = (IDictionary)Get(store, "Vars");
        float v15 = vars.Contains(15) ? (float)vars[15] : -1f;
        Check("var15=60 at Trainee", v15 == 60f,
            "var15=" + v15 + " log=" + log1);
        // level timer 3 = var15
        object timer = Action("level_timer", -1, 3);
        Set(timer, "DelayExpr",
            Expr("var", 0, 15, null, null));
        string log2 = Apply(core, store, timer, 100f);
        IDictionary armed =
            (IDictionary)Get(store, "ArmedTimers");
        float due = armed.Contains(3) ? (float)armed[3] : -1f;
        Check("timer3 armed +60", due == 160f,
            "due=" + due + " log=" + log2);
        // HUD format
        object hud = Action("hud_message_obj_f", -1, -1);
        Set(hud, "MessageText", "%.0f seconds on the clock!");
        Set(hud, "FormatArgKind", "var");
        Set(hud, "FormatArgIndex", 15);
        Set(hud, "FormatArgValueExpr",
            Expr("var", 0, 15, null, null));
        MethodInfo fh = core.GetMethod("FormatHudMessage",
            BindingFlags.Public | BindingFlags.Static);
        string text = fh == null ? null :
            (string)fh.Invoke(null, new object[] { store, hud });
        Check("hud 60 seconds", text == "60 seconds on the clock!",
            text);
        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
