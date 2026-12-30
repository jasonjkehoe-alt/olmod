// Dec 30 weapon-queue harness: reflection only, pure
// decisions. Bad control live 788E0C5F/9CA1324F must FAIL.
using System;
using System.Reflection;
internal static class Program
{
    private static int s_fails;
    private static Assembly s_asm;
    private static void Eq(string name, object got, object want)
    {
        bool ok = (got == null && want == null) ||
            (got != null && got.Equals(want));
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name +
            " got=" + (got ?? "null") + " want=" + (want ?? "null"));
        if (!ok) s_fails++;
    }
    private static void Near(string name, object got, double want)
    {
        double g = got == null ? double.NaN : Convert.ToDouble(got);
        bool ok = Math.Abs(g - want) < 0.01;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name +
            " got=" + g + " want~" + want);
        if (!ok) s_fails++;
    }
    private static Type T(string n)
    {
        Type t = s_asm.GetType(n);
        if (t == null) { Console.WriteLine("FAIL type " + n); s_fails++; }
        return t;
    }
    private static object Call(Type t, string m, params object[] a)
    {
        if (t == null) return null;
        foreach (MethodInfo c in t.GetMethods(BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic))
            if (c.Name == m && c.GetParameters().Length == a.Length)
                return c.Invoke(null, a);
        Console.WriteLine("FAIL method " + t.Name + "." + m);
        s_fails++; return null;
    }
    private static int Main(string[] args)
    {
        s_asm = Assembly.LoadFrom(args[0]);
        Type sec = T("GameMod.PlayerSecondaries");
        Eq("dup hunter pair second", Call(sec, "IsDuplicateShot", true, true, true), true);
        Eq("dup first shot", Call(sec, "IsDuplicateShot", true, false, true), false);
        Eq("dup outside window", Call(sec, "IsDuplicateShot", false, true, true), false);
        Eq("dup enemy team", Call(sec, "IsDuplicateShot", true, true, false), false);
        Near("gravity centre", Call(sec, "GravityPullAccel", 0f, 20f), 42.0);
        Near("gravity rim", Call(sec, "GravityPullAccel", 20f, 20f), 0.0);
        Near("gravity mid", Call(sec, "GravityPullAccel", 10f, 20f), 26.25);
        Near("gravity dps 80/3", Call(sec, "GravityDps", 80f, 3f), 26.67);
        Near("swarm scale", Call(sec, "SwarmBodyScale", 1.0f, 2.3598f), 0.424);
        Type guided = T("GameMod.D3GuidedPilotCore");
        Near("mouse yaw", Call(guided, "MouseYawDeg", 10f), 1.5);
        Near("mouse pitch up", Call(guided, "MousePitchDeg", 10f), -1.5);
        Near("mouse clamp", Call(guided, "MouseSteerDeg", 10000f), 12.0);
        Type pw = T("GameMod.PlayerWeapons");
        Near("fusion frac half", Call(pw, "FusionChargeFrac", 0.5f, 1f), 0.5);
        Near("fusion pitch full", Call(pw, "FusionChargePitch", 1f), 1.0);
        Near("fusion pitch start", Call(pw, "FusionChargePitch", 0f), 0.65);
        Eq("vauss trail kill", Call(pw, "KillCarrierTrail", 1), true);
        Eq("massdriver trail kill", Call(pw, "KillCarrierTrail", 6), true);
        Eq("plasma trail keep", Call(pw, "KillCarrierTrail", 3), false);
        Type cm = T("GameMod.D3Countermeasures");
        Near("seeker hp", Call(cm, "DeployedHp", 3), 10.0);
        Near("betty hp", Call(cm, "DeployedHp", 4), 15.0);
        Eq("prox shootable", Call(cm, "ShootableType", 2), true);
        Eq("gunboy not mine", Call(cm, "ShootableType", 0), false);
        // wheel: mouse down+right -> sector 2 (prox)
        Eq("wheel mouse down-right", Call(cm, "WheelSector", 0f, 0f, 0.7f, -0.7f), 2);
        Eq("wheel stick top", Call(cm, "WheelSector", 0f, 1f, 0.7f, -0.7f), 0);
        Eq("wheel centre", Call(cm, "WheelSector", 0f, 0f, 0f, 0f), -1);
        Console.WriteLine("FAILS " + s_fails);
        return s_fails == 0 ? 0 : 1;
    }
}
