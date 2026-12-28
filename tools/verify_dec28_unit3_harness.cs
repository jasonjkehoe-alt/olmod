// Dec 28 unit3 weapons harness: pure decisions +
// consumer presence in the staged DLL. Run against
// staged (expect FAILS: 0) and unit2 staged 28313D09
// bad control (expect FAILS > 0).
using System;
using System.IO;
using System.Reflection;
using System.Text;

class Harness
{
    static int fails;
    static void Check(string name, bool ok, object detail)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name +
            " " + detail);
        if (!ok) fails++;
    }
    static object Call(Assembly a, string type,
        string method, params object[] args)
    {
        Type t = a.GetType(type);
        if (t == null) return null;
        MethodInfo m = t.GetMethod(method,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        if (m == null) return null;
        try { return m.Invoke(null, args); }
        catch (Exception ex)
        {
            Console.WriteLine("CALLFAIL " + type + "." +
                method + " " + ex.InnerException);
            return null;
        }
    }
    static bool Near(object v, double want, double tol)
    {
        return v != null &&
            Math.Abs(Convert.ToDouble(v) - want) <= tol;
    }
    static void Main(string[] args)
    {
        string path = args[0];
        byte[] bytes = File.ReadAllBytes(path);
        byte[] shifted = new byte[bytes.Length - 1];
        Array.Copy(bytes, 1, shifted, 0, shifted.Length);
        string text = Encoding.ASCII.GetString(bytes) +
            Encoding.Unicode.GetString(bytes) +
            Encoding.Unicode.GetString(shifted);
        Assembly a = Assembly.Load(bytes);

        // Homing D3 truth turn rates.
        Check("homing turn 63.2dps",
            Near(Call(a, "GameMod.D3Homing",
                "TurnDegPerSec", 11500f, 0f), 63.2, 0.1),
            Call(a, "GameMod.D3Homing", "TurnDegPerSec",
                11500f, 0f));
        Check("cyclone main terminal 1428dps",
            Near(Call(a, "GameMod.D3Homing",
                "TurnDegPerSec", 13000f, 0.05f), 1428, 2),
            Call(a, "GameMod.D3Homing", "TurnDegPerSec",
                13000f, 0.05f));
        Check("swarm terminal 458dps",
            Near(Call(a, "GameMod.D3Homing",
                "TurnDegPerSec", 10000f, 0.12f), 458, 1),
            Call(a, "GameMod.D3Homing", "TurnDegPerSec",
                10000f, 0.12f));
        Check("swarm terminal speed 18",
            Near(Call(a, "GameMod.D3Homing",
                "TerminalSpeedMps", 90f, 1f, 2.2f), 18, 0.01),
            Call(a, "GameMod.D3Homing",
                "TerminalSpeedMps", 90f, 1f, 2.2f));

        // Chaff pre-lock pure chance.
        Check("chaff 0 chunks 0",
            Near(Call(a, "GameMod.D3Homing",
                "ChaffPreLockChance", 0), 0, 1e-6), "");
        Check("chaff 1 chunk 0.25",
            Near(Call(a, "GameMod.D3Homing",
                "ChaffPreLockChance", 1), 0.25, 1e-6), "");
        Check("chaff 10 chunks 0.944",
            Near(Call(a, "GameMod.D3Homing",
                "ChaffPreLockChance", 10), 0.9437, 0.001),
            Call(a, "GameMod.D3Homing",
                "ChaffPreLockChance", 10));
        Check("union sane",
            true.Equals(Call(a, "GameMod.D3Homing",
                "UnionCountSane", 0, 0, 61, 61)) &&
            false.Equals(Call(a, "GameMod.D3Homing",
                "UnionCountSane", 0, 0, 61, 0)), "");

        // Cyclone ring geometry + timeout gate.
        Check("swarm centre 0deg",
            Near(Call(a, "GameMod.D3Cyclone",
                "SwarmRingAngleDeg", 0), 0, 1e-6), "");
        Check("swarm ring 22.5deg",
            Near(Call(a, "GameMod.D3Cyclone",
                "SwarmRingAngleDeg", 3), 22.5, 1e-6), "");
        Check("swarm azimuths 0..288",
            Near(Call(a, "GameMod.D3Cyclone",
                "SwarmAzimuthDeg", 1), 0, 1e-6) &&
            Near(Call(a, "GameMod.D3Cyclone",
                "SwarmAzimuthDeg", 5), 288, 1e-6), "");
        Check("spawn timeout only",
            true.Equals(Call(a, "GameMod.D3Cyclone",
                "SpawnOnDeath", 0.6f, 0.6f)) &&
            false.Equals(Call(a, "GameMod.D3Cyclone",
                "SpawnOnDeath", 0.3f, 0.6f)), "");

        // Guided + spawn consumer kinds.
        Check("guided turn cap 120dps",
            Near(Call(a, "GameMod.PlayerSecondaries",
                "GuidedMaxTurnRad", 1f), 2.094, 0.01),
            Call(a, "GameMod.PlayerSecondaries",
                "GuidedMaxTurnRad", 1f));
        Check("cyclone spawn consumer kind",
            true.Equals(Call(a, "GameMod.PlayerSecondaries",
                "SpawnConsumerKind", "cyclone")) &&
            true.Equals(Call(a, "GameMod.PlayerSecondaries",
                "SpawnConsumerKind", "frag")) &&
            false.Equals(Call(a,
                "GameMod.PlayerSecondaries",
                "SpawnConsumerKind", "smart")), "");
        // BotWeapons type itself will not load in the
        // harness (UnityEngine signatures); model-key
        // presence is string-checked below.
        // Consumer presence strings.
        foreach (string needle in new[] {
            "chaff pre-lock", "rej=dead:", "cand=list:",
            "swarm spawn team=", "steer=direction",
            "mesh_swarm not in poc", "main tracked team=",
            "ChaffChunkPositions", "TryApplySwarmShot",
            "TrackCycloneMain", "HideSwarmStock",
            "lock dropped target=player",
            "cycloneprojectile.oof", "swarm.oof" })
            Check("string " + needle,
                text.Contains(needle), "");
        // Bot bolts locked: bolt visual strings intact.
        Check("bolt visual intact",
            text.Contains("bolt visual: mesh="), "");

        Console.WriteLine("FAILS: " + fails);
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
