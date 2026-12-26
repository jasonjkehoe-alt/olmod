using System;
using System.Globalization;
using System.Reflection;

// Dec 26 2026 bot-AI movement harness: pure predicates
// from the DLL under test. Missing method (live bad
// control) prints MISSING so the python verifier counts
// it as a named failure, never a crash-skip. ASCII only.
class Harness
{
    static Assembly A;
    static Type T(string n) { return A.GetType("GameMod." + n); }
    static object Call(Type t, string name, object[] args)
    {
        if (t == null) return null;
        foreach (MethodInfo m in t.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static))
            if (m.Name == name &&
                m.GetParameters().Length == args.Length)
                return m.Invoke(null, args);
        return null;
    }
    static void Out(string key, object v)
    {
        Console.WriteLine(key + "=" + (v == null ? "MISSING"
            : Convert.ToString(v, CultureInfo.InvariantCulture)));
    }
    static object Rec(int aiType, int move, float circleRaw,
                      float? weaponRange, float? backoffDist)
    {
        Type rt = T("D3Sidecar").GetNestedType("RobotAiRecord",
            BindingFlags.Public | BindingFlags.NonPublic);
        object r = Activator.CreateInstance(rt);
        rt.GetField("AiType").SetValue(r, (int?)aiType);
        rt.GetField("MovementType").SetValue(r, (int?)move);
        rt.GetField("CircleDistanceRaw").SetValue(r,
            (float?)circleRaw);
        rt.GetField("WeaponRangeM").SetValue(r, weaponRange);
        rt.GetField("BackoffDist").SetValue(r, backoffDist);
        return r;
    }
    static int Main(string[] args)
    {
        A = Assembly.LoadFrom(args[0]);
        Type ev = T("EvaderDriver");
        Type ra = T("RobotAi");
        Type ss = T("ScriptState");
        // name, aiType, move, circleRaw, weaponRange, backoff
        object[][] cases = new object[][] {
            new object[]{"stingerCED",5,1,110f,650f,20f},
            new object[]{"SewerStinger",5,1,110f,465f,20f},
            new object[]{"Sixgun",5,1,25f,170f,5f},
            new object[]{"Spyhunter",5,1,200f,100f,20f},
            new object[]{"MantaRay",5,1,60f,102f,12f},
            new object[]{"Hood",5,1,30f,170f,6f},
            new object[]{"Sickle",5,1,16f,null,3.2f},
            new object[]{"Barnswallow",5,1,10f,null,2f},
            new object[]{"Nomadskiffgreen",5,1,5f,525f,2f},
            new object[]{"Seeker",5,1,0f,null,null},
            new object[]{"superthief",5,1,30f,650f,6f},
            new object[]{"Thiefbot",5,1,30f,null,6f},
            new object[]{"Flak",5,3,20f,450f,4f},
            new object[]{"squidCED",2,1,60f,170f,12f},
            new object[]{"Pest",2,3,0f,null,null},
            new object[]{"oldscratch",6,1,8f,null,2f},
            new object[]{"Lance",4,0,0f,450f,null},
            new object[]{"consmonitr",4,0,10f,null,2f},
        };
        foreach (object[] c in cases)
        {
            string gname = (string)c[0] == "stingerCED"
                ? "stinger(CED)"
                : (string)c[0] == "squidCED" ? "squid(CED)"
                : (string)c[0] == "oldscratch" ? "old scratch"
                : (string)c[0] == "consmonitr"
                    ? "cons monitr droid" : (string)c[0];
            object rec = Rec((int)c[1], (int)c[2], (float)c[3],
                c[4] == null ? (float?)null : (float)c[4],
                c[5] == null ? (float?)null : (float)c[5]);
            Out("AIS_" + c[0], Call(ev, "IsAisGenericGoal",
                new object[]{rec, gname}));
            Out("GOAL_" + c[0], Call(ev, "IsGoalDriven",
                new object[]{rec, gname}));
            Out("EVADER_" + c[0], Call(ev, "IsEvaderGoal",
                new object[]{rec}));
            Out("TURRET_" + c[0], Call(ra, "IsTurretClass",
                new object[]{(int?)c[1], (int?)c[2]}));
            Out("CIRCLE_" + c[0], Call(ev, "CircleDistM",
                new object[]{rec}));
        }
        // Wake gate, 11-arg (noMove) form. Base = Dec 26
        // L5 stinger at 3.8 m, COWARD, LOS, sitting.
        Out("WAKE_stinger38", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,true,true,false,false,false,
                3.8f,60f,true,0f,false}));
        Out("WAKE_inactive", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,false,true,false,false,false,
                3.8f,60f,true,0f,false}));
        Out("WAKE_turret_nomove", Call(ss,
            "PlacedWakeShouldHeal",
            new object[]{true,true,true,false,false,false,
                3.8f,60f,true,0f,true}));
        Out("WAKE_ghosted", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,true,true,true,false,false,
                3.8f,60f,true,0f,false}));
        Out("WAKE_objective", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,true,true,false,true,false,
                3.8f,60f,true,0f,false}));
        Out("WAKE_moving", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,true,true,false,false,false,
                3.8f,60f,true,3f,false}));
        Out("WAKE_nolos", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,true,true,false,false,false,
                3.8f,60f,false,0f,false}));
        Out("WAKE_outside", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,true,true,false,false,false,
                61f,60f,true,0f,false}));
        Out("WAKE_poweredoff", Call(ss, "PlacedWakeShouldHeal",
            new object[]{true,true,true,false,false,false,
                3.8f,0f,true,0f,false}));
        // Circle hysteresis + strafe blocks (controls).
        Out("INCIRCLE_enter", Call(ev, "NextInCircle",
            new object[]{false, 20f, 20f}));
        Out("INCIRCLE_hold", Call(ev, "NextInCircle",
            new object[]{true, 29f, 20f}));
        Out("INCIRCLE_exit", Call(ev, "NextInCircle",
            new object[]{true, 31f, 20f}));
        Out("STRAFE_0", Call(ev, "StrafeAxis",
            new object[]{0f, 0}));
        Out("STRAFE_2", Call(ev, "StrafeAxis",
            new object[]{2f, 0}));
        return 0;
    }
}
