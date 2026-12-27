using System;
using System.Reflection;

// Dec 26 2026 engine-fix slice1 harness: drives the pure
// decisions in a GameMod.dll (staged or bad-control live)
// by reflection. Doors: CircularDoor collide-open decision.
// Particles: D3BotDeath convert/suppress/diameter.
class Harness
{
    static object Call(Type t, string name, params object[] args)
    {
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static);
        if (m == null) return null;
        return m.Invoke(null, args);
    }

    static void Main(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type bot = asm.GetType("GameMod.D3BotDeath");
        Console.WriteLine("botdeath=" + (bot != null));
        if (bot != null)
        {
            foreach (bool d3 in new[] { false, true })
                foreach (bool gb in new[] { false, true })
                    Console.WriteLine("CONVERT d3=" + d3
                        + " gb=" + gb + " convert="
                        + Call(bot, "ShouldConvert", d3, gb));
            for (int id = 0; id <= 70; id++)
                Console.WriteLine("SUPPRESS id=" + id
                    + " instantEmit="
                    + Call(bot, "SuppressInstantEmitId", id)
                    + " emit="
                    + Call(bot, "SuppressEmitId", id)
                    + " instant="
                    + Call(bot, "SuppressInstantParticleId", id));
            float[][] dia = new float[][]
            {
                new float[] { 3.2f, 1.15f },
                new float[] { 0f, 1.15f },
                new float[] { 0f, 0.85f },
                new float[] { 0.2f, 1f },
                new float[] { 40f, 1.5f },
                new float[] { 0f, 0f },
            };
            foreach (float[] d in dia)
                Console.WriteLine("DIAMETER bounds=" + d[0]
                    + " explosion=" + d[1] + " diameter="
                    + Call(bot, "DiameterM", d[0], d[1]));
        }
        // Patch classes present (Harmony targets checked by
        // the cecil gate; presence here proves the consumer
        // shipped in this DLL, absent in bad control).
        string[] patches = new string[]
        {
            "GameMod.Robot_ExplodeNow_D3BotDeath",
            "GameMod.ParticleSubManager_InstantEmit_D3BotDeath",
            "GameMod.ParticleSubManager_Emit_D3BotDeath",
            "GameMod.ParticleSubManager_Instant_D3BotDeath",
            "GameMod.ExplosionManager_Flash_D3BotDeath",
            "GameMod.ExplosionManager_Core_D3BotDeath",
            "GameMod.ExplosionManager_Exit_D3BotDeath",
            "GameMod.DebrisManager_Execute_D3BotDeath",
            "GameMod.DebrisManager_Shatter_D3BotDeath",
        };
        foreach (string p in patches)
            Console.WriteLine("PATCH " + p + "="
                + (asm.GetType(p) != null));

        Type circ = asm.GetType(
            "GameMod.CircularDoorPatch");
        Type recv = asm.GetType(
            "GameMod.CircularDoorHitReceiver");
        Console.WriteLine("receiver=" + (recv != null));
        MethodInfo dec = circ == null ? null : circ.GetMethod(
            "CollideOpenDecision",
            BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static);
        Console.WriteLine("decision=" + (dec != null));
        if (dec != null)
        {
            int[] layers = new int[]
                { 0, 8, 9, 10, 11, 12, 13, 14, 15, 17, 20, 21 };
            foreach (int layer in layers)
                foreach (bool locked in new[] { false, true })
                    foreach (bool gb in new[] { false, true })
                        Console.WriteLine("DOOR layer=" + layer
                            + " locked=" + locked + " gb=" + gb
                            + " open=" + dec.Invoke(null,
                                new object[] { layer, locked, gb }));
        }
    }
}
