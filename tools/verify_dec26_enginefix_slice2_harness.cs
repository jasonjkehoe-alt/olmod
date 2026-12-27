// Dec 26 2026 engine-fix slice2 harness: drives pure
// goal-kind / band decisions in a GameMod.dll by
// reflection. Bad controls (slice1 06FCA561, live
// 2E7239C8) lack GoalKindFor/DecideAction and print
// MISSING lines the verifier counts as failures.
// ASCII only.
using System;
using System.IO;
using System.Reflection;

internal static class Slice2Harness
{
    private static Assembly s_asm;
    private static Type s_evader;
    private static Type s_record;

    private static object Call(string name,
        params object[] args)
    {
        MethodInfo m = s_evader.GetMethod(name,
            BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public);
        if (m == null)
            return null;
        return m.Invoke(null, args);
    }

    private static object Rec(int aiType, int move,
        int flags, float circle, float weaponRange,
        float approach, float combat, float backoffDist,
        float maxVel, float atk, float maxDeltaVel)
    {
        object r = Activator.CreateInstance(s_record, true);
        Set(r, "AiType", aiType);
        Set(r, "MovementType", move);
        Set(r, "AiFlags", flags);
        Set(r, "CircleDistanceRaw", circle);
        if (weaponRange > 0f)
            Set(r, "WeaponRangeM", weaponRange);
        Set(r, "ApproachSpeed", approach);
        Set(r, "CombatSpeed", combat);
        if (backoffDist > 0f)
            Set(r, "BackoffDist", backoffDist);
        Set(r, "MaxVelRaw", maxVel);
        Set(r, "AttackVelPercent", atk);
        Set(r, "MaxDeltaVel", maxDeltaVel);
        return r;
    }

    private static void Set(object r, string field,
        object value)
    {
        FieldInfo f = s_record.GetField(field);
        if (f != null)
            f.SetValue(r, value);
    }

    private static string F(object v)
    {
        if (v == null) return "null";
        if (v is float)
            return ((float)v).ToString("F4",
                System.Globalization.CultureInfo
                    .InvariantCulture);
        return v.ToString();
    }

    // 1-D delivered-motion sim over DecideAction:
    // bot at x, home 0, player at px (fixed per phase),
    // velocity accel-capped toward action velocity.
    // Actions: 1 approach player, 2 retreat, 3 return
    // home, 4 hold, 5 wander (+x path), 6 strafe
    // (no radial), 7 flee (+away).
    private static void Sim(string name, int kind,
        bool melee, float x0, float px, float circle,
        float contact, float standoff, float getAround,
        float hold, float speed, float accel,
        float seconds, float age)
    {
        float x = x0, v = 0f, path = 0f, dt = 0.02f;
        int steps = (int)(seconds / dt);
        int lastAct = 0;
        for (int i = 0; i < steps; i++)
        {
            float dist = Math.Abs(px - x);
            object a = Call("DecideAction", kind, melee,
                dist, circle, Math.Abs(x), age, contact,
                standoff, getAround, hold);
            int act = a == null ? 0 : (int)a;
            lastAct = act;
            float want = 0f;
            float stop = (kind == 7 || kind == 8)
                ? standoff : contact;
            object bs;
            if (act == 1)
            {
                bs = Call("BrakingSpeed", speed, accel,
                    dist - stop);
                want = Math.Sign(px - x) *
                    (bs == null ? speed : (float)bs);
            }
            else if (act == 2 || act == 7)
            {
                bs = Call("BrakingSpeed", speed, accel,
                    getAround - dist);
                want = -Math.Sign(px - x) *
                    (bs == null ? speed : (float)bs);
            }
            else if (act == 3)
            {
                bs = Call("BrakingSpeed", speed, accel,
                    Math.Abs(x) - hold);
                want = Math.Sign(0f - x) *
                    (bs == null ? speed : (float)bs);
            }
            else if (act == 5)
                want = speed;
            float dv = want - v;
            float cap = accel * dt;
            if (dv > cap) dv = cap;
            if (dv < -cap) dv = -cap;
            v += dv;
            x += v * dt;
            // Engine collision clamp for contact kinds:
            // the rigidbody cannot pass through the
            // player ship at contact distance.
            if ((kind == 3 || kind == 6 || kind == 9) &&
                px > x0 && x > px - contact)
            {
                x = px - contact;
                if (v > 0f) v = 0f;
            }
            path += Math.Abs(v * dt);
        }
        Console.WriteLine("SIM name=" + name +
            " kind=" + kind + " x=" + F(x) +
            " dist=" + F(Math.Abs(px - x)) +
            " path=" + F(path) + " act=" + lastAct);
    }

    private static int Main(string[] args)
    {
        string dll = args[0];
        s_asm = Assembly.LoadFrom(Path.GetFullPath(dll));
        s_evader = s_asm.GetType("GameMod.EvaderDriver");
        Type sidecar = s_asm.GetType("GameMod.D3Sidecar");
        s_record = sidecar == null ? null
            : sidecar.GetNestedType("RobotAiRecord",
                BindingFlags.NonPublic |
                BindingFlags.Public);
        Console.WriteLine("TYPE evader=" +
            (s_evader != null) + " record=" +
            (s_record != null));
        if (s_evader == null || s_record == null)
            return 2;
        MethodInfo kindM = s_evader.GetMethod(
            "GoalKindFor", BindingFlags.Static |
            BindingFlags.NonPublic | BindingFlags.Public);
        Console.WriteLine("METHOD GoalKindFor=" +
            (kindM != null));
        if (kindM == null)
        {
            Console.WriteLine("MISSING GoalKindFor");
            Console.WriteLine("MISSING DecideAction");
            return 0;
        }

        // Kind truth table: name, record, gname.
        // flags: melee=0xc, fire=0x100, dodge=0x80.
        object[][] cases = new object[][]
        {
            new object[]{"evader1",
                Rec(2,1,0x100,60,100,8,8,12,40,1,40),
                "Squidnew"},
            new object[]{"ais-circle",
                Rec(5,1,0x10c,110,650,12,12,20,60,1.5f,46),
                "Stinger"},
            new object[]{"melee1",
                Rec(6,1,0x10c,8,0,8,12,2,40,3,22.222f),
                "old scratch"},
            new object[]{"guard",
                Rec(3,1,0x180,30,1225,3,3,6,15,1,30),
                "thresher"},
            new object[]{"stalker",
                Rec(1,1,0x100,30,0,8,8,6,40,1,40),
                "Inspectorgadget"},
            new object[]{"ais-melee-home",
                Rec(5,1,0x4c,16,0,7,7,3.2f,35,1,43.75f),
                "Sickle"},
            new object[]{"ais-nest",
                Rec(5,1,0x80,10,0,9,9,2,45,1,90),
                "Barnswallow"},
            new object[]{"ais-skiff",
                Rec(5,1,0x180,5,525,12,7,2,70,0.5f,70),
                "Nomadskiffgreen"},
            new object[]{"ais-getto",
                Rec(5,1,0x1,0,0,4,4,0,20,1,10),
                "Seeker"},
            new object[]{"turret-none",
                Rec(4,0,0,0,0,0,0,0,0,0,0), "Lance"},
            new object[]{"walker-none",
                Rec(5,3,0x100,20,450,1.6f,1.6f,4,8,1,2.7f),
                "Flak"},
            new object[]{"thief-none",
                Rec(5,1,0x104,30,0,12,12,6,66,1.8f,471),
                "Thiefbot"},
            new object[]{"superthief-none",
                Rec(5,1,0x10c,30,650,10.6f,12,6,53,1.5f,106),
                "superthief"},
            new object[]{"evader-walker-none",
                Rec(2,3,0x100,0,0,6.6f,6.6f,0,33,1,20),
                "Pest"},
        };
        foreach (object[] c in cases)
        {
            object kind = Call("GoalKindFor", c[1], c[2]);
            object driven = Call("IsGoalDriven", c[1], c[2]);
            Console.WriteLine("KIND name=" + c[0] +
                " kind=" + F(kind) +
                " driven=" + F(driven));
        }

        // Compensation: scale / circle / accel.
        object[][] comp = new object[][]
        {
            new object[]{"old-scratch",
                Rec(6,1,0x10c,8,0,8,12,2,40,3,22.222f)},
            new object[]{"nomad",
                Rec(5,1,0x180,5,525,12,7,2,70,0.5f,70)},
            new object[]{"shark",
                Rec(6,1,0x10c,70,0,12,12,14,70,1,87.5f)},
            new object[]{"spyhunter",
                Rec(5,1,0x180,200,100,6,6,20,30,1,60)},
            new object[]{"stinger",
                Rec(5,1,0x10c,110,650,12,12,20,60,1.5f,46)},
            new object[]{"seeker",
                Rec(5,1,0x1,0,0,4,4,0,20,1,10)},
            new object[]{"squid",
                Rec(2,1,0x100,60,100,8,8,12,40,1,40)},
        };
        foreach (object[] c in comp)
        {
            Console.WriteLine("COMP name=" + c[0] +
                " scale=" + F(Call("RecordScale", c[1])) +
                " circle=" + F(Call("CircleDistM", c[1])) +
                " accel=" + F(Call("AccelMps2", c[1])));
        }
        Console.WriteLine("PURE contact=" +
            F(Call("ContactDistM", 1.37f)) +
            " guardGetAround=" +
            F(Call("GetAroundRadiusForKind", 4, 6f, 0.2f)) +
            " evaderGetAround=" +
            F(Call("GetAroundRadiusForKind", 1, 6f, 0.2f)) +
            " nestStandoff=" +
            F(Call("StandoffM", 7, 2f, 0.2f)) +
            " skiffStandoff=" +
            F(Call("StandoffM", 8, 1f, 0.2f)) +
            " skiffGetAround=" +
            F(Call("GetAroundRadiusForKind", 8, 1f, 0.2f)) +
            " stalkerWander=" +
            F(Call("WanderRadiusM", 5, 6f, 0.2f)) +
            " nestWander=" +
            F(Call("WanderRadiusM", 7, 2f, 0.2f)));

        // Delivered-motion sims (kind, melee, x0, px,
        // circle, contact, standoff, getAround, hold,
        // speed, accel, seconds, age).
        Sim("melee-charge", 3, true, 0, 30, 1.6f, 2.7f,
            1.6f, 0.88f, 1.6f, 12, 4.44f, 8, 0);
        Sim("guard-retreat", 4, false, 0, 3, 6, 2.7f,
            6, 6, 1, 3, 6, 5, 0);
        Sim("guard-return", 4, false, -8, 30, 6, 2.7f,
            6, 6, 1, 3, 6, 6, 30);
        Sim("guard-hold", 4, false, 0, 30, 6, 2.7f,
            6, 6, 1, 3, 6, 3, 0);
        Sim("stalker-wander", 5, false, 0, 30, 6, 2.7f,
            6, 3.3f, 1, 8, 8, 4, 0);
        Sim("sickle-charge", 6, true, 0, 25, 3.2f, 2.7f,
            3.2f, 1.76f, 1.6f, 7, 8.75f, 6, 0);
        Sim("sickle-home", 6, true, 20, 25, 3.2f, 2.7f,
            3.2f, 1.76f, 1.6f, 7, 8.75f, 6, 10);
        Sim("nest-approach", 7, false, 0, 20, 2, 2.7f,
            8, 8, 1, 9, 18, 4, 0);
        Sim("nest-retreat", 7, false, 16, 20, 2, 2.7f,
            8, 8, 1, 9, 18, 4, 0);
        Sim("nest-wander", 7, false, 0, 20, 2, 2.7f,
            8, 8, 1, 9, 18, 3, 10);
        Sim("skiff-approach", 8, false, 0, 30, 1, 2.7f,
            12, 2, 1, 12, 14, 5, 0);
        Sim("skiff-retreat", 8, false, 29, 30, 1, 2.7f,
            12, 2, 1, 19.2f, 14, 3, 0);
        Sim("skiff-wander", 8, false, 0, 30, 1, 2.7f,
            12, 2, 1, 12, 14, 3, 10);
        Sim("seeker-getto", 9, false, 0, 20, 0, 2.7f,
            0, 0, 1, 4, 2, 10, 0);
        Sim("evader-approach", 1, false, 0, 30, 6, 2.7f,
            6, 3.3f, 1, 8, 8, 3, 0);
        Sim("evader-flee", 1, false, 27, 30, 6, 2.7f,
            6, 3.3f, 1, 8, 8, 3, 0);
        Sim("stationary-control", 0, false, 0, 30, 6,
            2.7f, 6, 3.3f, 1, 8, 8, 5, 0);
        return 0;
    }
}
