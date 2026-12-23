using System;
using System.IO;
using System.Reflection;

// Dec 23 2026 invisible-shooters harness. Drives the
// shipped ScriptStateCore ghost decisions and checks
// the shipped DLL actually carries the inert gates
// (Harmony patch classes on the stock funnels), so a
// pure-core-only change cannot pass. Bad control =
// live DLL 0da585a5 (ghost = renderers/colliders only;
// mercenaries awoke, drove and fired invisibly).
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }
    static Type Find(Assembly a, string suffix)
    {
        Type t = a.GetType("GameMod." + suffix);
        if (t != null) return t;
        try
        {
            foreach (Type x in a.GetTypes())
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
    static bool HasPatch(Assembly a, string cls,
        string targetType, string method)
    {
        Type t = Find(a, cls);
        if (t == null) return false;
        foreach (object at in t.GetCustomAttributes(false))
        {
            Type atT = at.GetType();
            if (atT.Name != "HarmonyPatch") continue;
            FieldInfo f = atT.GetField("info");
            object info = f != null ? f.GetValue(at) : null;
            if (info == null) continue;
            Type it = info.GetType();
            object dt = it.GetField("declaringType") != null
                ? it.GetField("declaringType").GetValue(info)
                : null;
            object mn = it.GetField("methodName") != null
                ? it.GetField("methodName").GetValue(info)
                : null;
            if (dt != null && mn != null &&
                ((Type)dt).Name == targetType &&
                (string)mn == method) return true;
        }
        return false;
    }
    static int Main(string[] args)
    {
        // 0Harmony beside GameMod for type load.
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
        Assembly a = Assembly.LoadFrom(
            Path.GetFullPath(args[0]));
        Type core = Find(a, "ScriptStateCore");
        Check("ScriptStateCore present", core != null);
        MethodInfo blocks = core == null ? null
            : core.GetMethod("GhostBlocksCombat",
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Static);
        Check("GhostBlocksCombat present", blocks != null);
        if (blocks != null)
        {
            Check("ghosted blocks combat",
                (bool)blocks.Invoke(null,
                    new object[] { true, false }));
            Check("cloaked alone does not block",
                !(bool)blocks.Invoke(null,
                    new object[] { false, true }));
            Check("visible does not block",
                !(bool)blocks.Invoke(null,
                    new object[] { false, false }));
            Check("ghosted+cloaked blocks",
                (bool)blocks.Invoke(null,
                    new object[] { true, true }));
        }
        MethodInfo tag = core == null ? null
            : core.GetMethod("VisibilityTagState",
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Static);
        Check("VisibilityTagState present", tag != null);
        if (tag != null)
        {
            object[] o = { "ghost", 1f, false, false };
            tag.Invoke(null, o);
            Check("ghost1 -> ghosted not cloaked",
                (bool)o[2] && !(bool)o[3]);
            o = new object[] { "ghost", 0f, true, true };
            tag.Invoke(null, o);
            Check("ghost0 -> neither",
                !(bool)o[2] && !(bool)o[3]);
            o = new object[] { "cloak", 10f, false, false };
            tag.Invoke(null, o);
            Check("cloak -> cloaked not ghosted",
                !(bool)o[2] && (bool)o[3]);
            o = new object[] { "uncloak", 0f, true, true };
            tag.Invoke(null, o);
            Check("uncloak -> neither",
                !(bool)o[2] && !(bool)o[3]);
            o = new object[] { "hide", 1f, false, false };
            tag.Invoke(null, o);
            Check("hide -> ghosted",
                (bool)o[2] && !(bool)o[3]);
        }
        Type ss = Find(a, "ScriptState");
        Check("IsGhostedRobot present", ss != null &&
            ss.GetMethod("IsGhostedRobot",
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Static) != null);
        Check("gate patch set_AI_mode",
            HasPatch(a, "Robot_set_AI_mode_GhostGate",
                "Robot", "set_AI_mode"));
        Check("gate patch UpdateTargetInfo",
            HasPatch(a,
                "Robot_UpdateTargetInfo_GhostGate",
                "Robot", "UpdateTargetInfo"));
        // Entry reproduction: ghost-before-tag /
        // awakened-ghost-on-load. Recorded Dallas
        // object state must read ghosted even when
        // the tag was created after the ghost op
        // (Ghosted=false) -- deployed 68e11e89 has
        // no such read and fails here.
        MethodInfo osg = core == null ? null
            : core.GetMethod("ObjectStateGhosted",
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Static);
        Check("ObjectStateGhosted present", osg != null);
        if (osg != null)
        {
            Check("ghost:1 state ghosted",
                (bool)osg.Invoke(null,
                    new object[] { "ghost:1" }));
            Check("hide state ghosted",
                (bool)osg.Invoke(null,
                    new object[] { "hide" }));
            Check("cloak state not ghosted",
                !(bool)osg.Invoke(null,
                    new object[] { "cloak" }));
            Check("ghost:0 state not ghosted",
                !(bool)osg.Invoke(null,
                    new object[] { "ghost:0" }));
            Check("null state not ghosted",
                !(bool)osg.Invoke(null,
                    new object[] { null }));
        }
        Check("HealGhostedRobots present", ss != null &&
            ss.GetMethod("HealGhostedRobots",
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Static) != null);
        Check("HealGhostedRobot present", ss != null &&
            ss.GetMethod("HealGhostedRobot",
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Static) != null);
        Console.WriteLine("fixed=" + (fails == 0));
        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
