// Offline harness for verify_dec26_enginefix_slice6.py.
// Loads a GameMod.dll by reflection and drives the pure
// slice 6 decisions (D3BotSpeed truth, D3BotRadius
// sizing/classification) plus GuideBot/turret controls.
// Bad controls (slice5/live DLL) must FAIL: the types do
// not exist there. No Unity scene is created; only
// static pure methods are invoked.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

internal static class Harness
{
    static int s_pass, s_fail;
    static void Check(string name, bool ok, string detail)
    {
        if (ok) { s_pass++; Console.WriteLine("PASS " + name); }
        else { s_fail++; Console.WriteLine("FAIL " + name + " " + detail); }
    }
    static bool Near(float a, float b, float eps)
    {
        return Math.Abs(a - b) <= eps;
    }
    static object Call(Type t, string m, params object[] args)
    {
        MethodInfo mi = t.GetMethod(m,
            BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public);
        if (mi == null) throw new MissingMethodException(t.Name + "." + m);
        return mi.Invoke(null, args);
    }
    static float? CallF(Type t, string m, params object[] args)
    {
        object r = Call(t, m, args);
        return r == null ? (float?)null : (float)r;
    }

    // Synthetic sidecar record as the converter emits it:
    // derived capped/clamped, raw exact, sight rescue.
    static object Rec(Type recT, float maxVel, float atk,
        float flee, float dodgeVel, float dodgePct,
        float circle, float delta, float life)
    {
        object r = Activator.CreateInstance(recT, true);
        Action<string, float?> set = (n, v) =>
            recT.GetField(n).SetValue(r, v);
        const float S = 0.20f;
        set("MaxVelRaw", maxVel);
        set("AttackVelPercent", atk);
        set("FleeVelPercent", flee);
        set("DodgeVelPercent", dodgeVel);
        set("DodgePercent", dodgePct);
        set("CircleDistanceRaw", circle);
        set("MaxDeltaVel", delta);
        set("LifePreservation", life);
        set("SightM", 500f * S);
        set("TrackM", 800f * S);
        set("CombatSpeed", Math.Min(maxVel * S * atk, 12f));
        set("ApproachSpeed", Math.Min(maxVel * S, 12f));
        set("PathSpeed", Math.Min(maxVel * S, 12f));
        set("DodgeSpeed", Math.Min(maxVel * S * dodgeVel, 8f));
        set("BackoffSpeed", life > 0f && flee > 0f
            ? (float?)Math.Max(-maxVel * S * flee, -12f) : null);
        set("BackoffDist", circle > 0f
            ? (float?)Math.Min(Math.Max(circle * S, 2f), 20f)
            : null);
        return r;
    }

    static int Main(string[] args)
    {
        string dll = args[0];
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            string[] dirs = {
                dir,
                @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
                @"D:\dec26-enginefix6-olmod-wt\GameMod" };
            foreach (string d in dirs)
            {
                string p = Path.Combine(d, name + ".dll");
                if (File.Exists(p)) return Assembly.LoadFrom(p);
            }
            return null;
        };
        Assembly asm = Assembly.LoadFrom(Path.GetFullPath(dll));
        Type speed = asm.GetType("GameMod.D3BotSpeed");
        Type radius = asm.GetType("GameMod.D3BotRadius");
        Type data = asm.GetType("GameMod.D3BotRadiusData");
        Type sidecar = asm.GetType("GameMod.D3Sidecar");
        Type evader = asm.GetType("GameMod.EvaderDriver");
        Check("types-exist", speed != null && radius != null &&
              data != null, "D3BotSpeed/D3BotRadius missing");
        if (speed == null || radius == null || data == null)
        {
            Console.WriteLine("HARNESS pass=" + s_pass +
                              " fail=" + s_fail);
            return 1;
        }
        Type recT = sidecar.GetNestedType("RobotAiRecord",
            BindingFlags.NonPublic | BindingFlags.Public);

        // Radius table: 69 rows, spot exact vs census.
        var table = (IDictionary<string, float>)data
            .GetField("SizeD3ByGname",
                BindingFlags.Static | BindingFlags.NonPublic |
                BindingFlags.Public).GetValue(null);
        Check("radius-rows-69", table.Count == 69,
              "count=" + table.Count);
        Check("radius-squid-ced",
              Near(table["squid(CED)"], 10.812f, 0.01f),
              table["squid(CED)"].ToString());
        Check("radius-jugg",
              Near(table["Jugg"], 112.1755f, 0.05f),
              table["Jugg"].ToString());
        Check("radius-stinger",
              Near(table["Stinger"], 12.4955f, 0.01f),
              table["Stinger"].ToString());
        float? unknown = CallF(radius, "SizeD3For",
                               "no-such-bot-xyz");
        Check("radius-unknown-null", !unknown.HasValue, "");
        float? latched = CallF(radius, "SizeD3For", "latched");
        Check("radius-latched-null", !latched.HasValue, "");

        // Target/local radius arithmetic.
        float target = (float)Call(radius, "TargetRadiusM",
                                   10.812f, 0.20f);
        Check("target-squid-m", Near(target, 2.1624f, 0.001f),
              target.ToString());
        float local = (float)Call(radius, "LocalRadius",
                                  2.1624f, 1.08f);
        Check("local-lossy", Near(local * 1.08f, 2.1624f, 0.001f),
              local.ToString());

        // Collider classification.
        Check("class-hitbox", (bool)Call(radius,
            "IsHitboxCollider", 11, false, "body"), "");
        Check("class-hitbox-trigger-no", !(bool)Call(radius,
            "IsHitboxCollider", 11, true, "body"), "");
        Check("class-level-not-hitbox", !(bool)Call(radius,
            "IsHitboxCollider", 15, false, "_level_collider"), "");
        Check("class-level", (bool)Call(radius,
            "IsLevelCollider", 15, false, "_level_collider"), "");
        Check("class-level-wrong-layer", !(bool)Call(radius,
            "IsLevelCollider", 11, false, "_level_collider"), "");

        // Level safe rule: exact <=3m, true-size carrier
        // stands, huge default carrier stands (earmark).
        Check("level-exact-small", Near((float)Call(radius,
            "LevelTargetM", 2.4991f, 0.77f), 2.4991f, 0.001f), "");
        Check("level-exact-3m", Near((float)Call(radius,
            "LevelTargetM", 3.0f, 0.77f), 3.0f, 0.001f), "");
        Check("level-true-carrier-stands", Near((float)Call(
            radius, "LevelTargetM", 7.5887f, 7.59f),
            7.59f, 0.001f), "");
        Check("level-jugg-earmark", Near((float)Call(radius,
            "LevelTargetM", 22.4351f, 0.77f), 0.77f, 0.001f), "");
        Check("level-dragontorso-earmark", Near((float)Call(
            radius, "LevelTargetM", 9.1127f, 0.77f),
            0.77f, 0.001f), "");
        float ratio = (float)Call(radius, "DeliveredRatio",
                                  0.77f, 9.1127f);
        Check("ratio-dragontorso-before",
              Near(ratio, 0.0845f, 0.001f), ratio.ToString());

        // Speed truth: L11 Stinger Boss class record.
        // max_vel 150, atk 1.5 -> combat 45.0 truth.
        object boss = Rec(recT, 150f, 1.5f, 1.0f, 1.0f,
                          0.5f, 110f, 100f, 0.5f);
        Check("boss-combat-45", Near(
            CallF(speed, "CombatMps", boss).Value, 45f, 0.01f),
            CallF(speed, "CombatMps", boss).ToString());
        Check("boss-approach-30", Near(
            CallF(speed, "ApproachMps", boss).Value, 30f, 0.01f), "");
        Check("boss-backoff--30", Near(
            CallF(speed, "BackoffMps", boss).Value, -30f, 0.01f), "");
        Check("boss-dodge-30", Near(
            CallF(speed, "DodgeMps", boss).Value, 30f, 0.01f), "");
        Check("boss-circle-22", Near(
            CallF(speed, "CircleM", boss).Value, 22f, 0.01f), "");
        Check("boss-scale", Near(
            CallF(speed, "RecordScale", boss).Value, 0.20f, 0.0001f),
            CallF(speed, "RecordScale", boss).ToString());

        // Spyhunter circle ceiling retired: 200 -> 40 m.
        object spy = Rec(recT, 60f, 1f, 1f, 0.5f, 0.5f,
                         200f, 50f, 0.5f);
        Check("spyhunter-circle-40", Near(
            CallF(speed, "CircleM", spy).Value, 40f, 0.01f), "");
        // Nomad floor retired: circle 5 -> 1.0 m.
        object nomad = Rec(recT, 40f, 1f, 1f, 0.5f, 0.5f,
                           5f, 50f, 0.5f);
        Check("nomad-circle-1", Near(
            CallF(speed, "CircleM", nomad).Value, 1.0f, 0.01f), "");
        Check("evader-circle-delegate", Near(
            CallF(evader, "CircleDistM", nomad).Value, 1.0f, 0.01f), "");

        // Joshbot scale rescue: circle 1 -> floored 2 m
        // derived; old scale read 2.0, accel 70 vs 7.
        object josh = Rec(recT, 30f, 1f, 1f, 0.5f, 0.5f,
                          1f, 35f, 0.5f);
        Check("joshbot-scale-0.2", Near(
            CallF(speed, "RecordScale", josh).Value, 0.20f, 0.0001f),
            CallF(speed, "RecordScale", josh).ToString());
        Check("joshbot-accel-7", Near(
            CallF(speed, "AccelMps2", josh).Value, 7f, 0.01f),
            CallF(speed, "AccelMps2", josh).ToString());
        Check("joshbot-circle-0.2", Near(
            CallF(speed, "CircleM", josh).Value, 0.2f, 0.001f), "");

        // Turret control: max_vel 0 -> null speeds.
        object turret = Rec(recT, 0f, 1f, 1f, 0f, 0f,
                            0f, 0f, 0f);
        recT.GetField("CombatSpeed").SetValue(turret, null);
        recT.GetField("ApproachSpeed").SetValue(turret, null);
        recT.GetField("PathSpeed").SetValue(turret, null);
        Check("turret-combat-null",
              !CallF(speed, "CombatMps", turret).HasValue, "");
        Check("turret-circle-null",
              !CallF(speed, "CircleM", turret).HasValue, "");
        Check("turret-dodge-0", Near(
            CallF(speed, "DodgeMps", turret).Value, 0f, 0.001f), "");

        // Never-dodge / never-flee stay exact.
        object nododge = Rec(recT, 50f, 1f, 0f, 1f, 0f,
                             50f, 50f, 0f);
        Check("never-dodge-0", Near(
            CallF(speed, "DodgeMps", nododge).Value, 0f, 0.001f), "");
        Check("never-flee-null",
              !CallF(speed, "BackoffMps", nododge).HasValue, "");

        // Older sidecar fallback: no raw -> capped stands.
        object old = Activator.CreateInstance(recT, true);
        recT.GetField("CombatSpeed").SetValue(old, (float?)12f);
        Check("fallback-capped-stands", Near(
            CallF(speed, "CombatMps", old).Value, 12f, 0.001f), "");

        // Gap distance: centre - bot - player(1.3352).
        float gap = (float)Call(evader, "GapDistM",
                                10f, 2.4991f);
        Check("gap-stinger", Near(gap, 10f - 2.4991f - 1.3352f,
              0.01f), gap.ToString());
        Check("gap-floor-0", Near((float)Call(evader,
            "GapDistM", 2f, 2.4991f), 0f, 0.001f), "");

        // GuideBot control: slice5 cap type still present
        // and radius table has no GuideBot row.
        Type gb = asm.GetType("GameMod.D3GuideBotSpeed");
        Check("guidebot-speed-type", gb != null, "");
        Check("guidebot-no-radius-row",
              !table.ContainsKey("GuideBot") &&
              !table.ContainsKey("guidebot"), "");

        Console.WriteLine("HARNESS pass=" + s_pass +
                          " fail=" + s_fail);
        return s_fail == 0 ? 0 : 1;
    }
}
