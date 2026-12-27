using System;
using System.Collections;
using System.Reflection;

// Dec 27 2026 hybrid explosion harness: pure decisions +
// death table in a GameMod.dll (staged or bad-control live).
class Harness
{
    static object Call(Type t, string name, params object[] args)
    {
        foreach (MethodInfo m in t.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static))
            if (m.Name == name
                && m.GetParameters().Length == args.Length)
                return m.Invoke(null, args);
        return null;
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
                    foreach (bool boss in new[] { false, true })
                        Console.WriteLine("CONVERT d3=" + d3
                            + " gb=" + gb + " boss=" + boss
                            + " convert=" + Call(bot,
                                "ShouldConvert", d3, gb, boss));
            float[] dias = { 0.5f, 1.0f, 2.16f, 2.3f, 3.0f,
                4.5f, 9.0f, 18.0f };
            foreach (float d in dias)
                Console.WriteLine("SPARKS diameter=" + d
                    + " count=" + Call(bot, "SparkCount", d)
                    + " main=" + Call(bot, "SparkMainCount",
                        Call(bot, "SparkCount", d))
                    + " debris=" + Call(bot, "DebrisCount", d));
            // sizeD3, flags: squid small, tubbs medium,
            // boss medium, large synthetic, unknown fallback
            object[][] fb = {
                new object[] { 10.812178f, 0x2020EA, 0f, 1.15f },
                new object[] { 6.863843f, 0x10460, 0f, 1.05f },
                new object[] { 12.495481f, 0x2334F5, 0f, 1.2f },
                new object[] { 10f, 0x860, 0f, 1f },
                new object[] { 0f, 0x60, 3.2f, 1.15f },
                new object[] { 112.175713f, 0x10060, 0f, 1.5f },
            };
            foreach (object[] r in fb)
                Console.WriteLine("FIREBALL size=" + r[0]
                    + " flags=" + r[1] + " diameter="
                    + Call(bot, "FireballDiameterM",
                        r[0], r[1], r[2], r[3])
                    + " ring=" + Call(bot, "RingRadiusM",
                        r[0], 2.0f));
            foreach (float[] a in new[] {
                new float[] { 0f, 0.8f },
                new float[] { 0.4f, 0.8f },
                new float[] { 0.8f, 0.8f },
                new float[] { 2f, 2.8f },
                new float[] { 2.4f, 2.8f },
                new float[] { 2.8f, 2.8f } })
                Console.WriteLine("DEBRISALPHA elapsed=" + a[0]
                    + " life=" + a[1] + " alpha="
                    + Call(bot, "DebrisAlpha", a[0], a[1]));
            Console.WriteLine("SHOCK fireball-impact="
                + Call(bot, "ShockwaveApplies", 0x60, 25f, 20f)
                + " noimpact=" + Call(bot, "ShockwaveApplies",
                    0x60, 0f, 0f)
                + " noflags=" + Call(bot, "ShockwaveApplies",
                    0x1408000, 25f, 20f));
            foreach (string f in new[] { "kSparkIdMain",
                "kSparkIdTrail", "kQueueTransparent",
                "kSortSmoke", "kSortDebris", "kSortFireball",
                "kSortRing", "kDefaultFlags" })
            {
                FieldInfo fi = bot.GetField(f,
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Static);
                Console.WriteLine("CONST " + f + "="
                    + (fi == null ? "null"
                        : fi.GetValue(null).ToString()));
            }
        }
        Type spew = asm.GetType("GameMod.SpewerState");
        Console.WriteLine("spewer=" + (spew != null));
        if (spew != null)
        {
            FieldInfo gf = spew.GetField("kFireGravity",
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Static);
            Console.WriteLine("SPEW kFireGravity="
                + (gf == null ? "absent"
                    : gf.GetValue(null).ToString()));
            foreach (float sz in new[] { 0.8f, 1.0f, 1.6f,
                    2.0f, 3.0f, 4.0f })
                Console.WriteLine("SPEW sizeM=" + sz
                    + " baseRate=" + Call(spew,
                        "FireBaseRate", sz)
                    + " sizeScale=" + Call(spew,
                        "FireBaseSizeScale", sz)
                    + " heroQuad=" + Call(spew,
                        "HeroQuadM", sz));
            foreach (float n in new[] { 0f, 0.25f, 0.5f,
                    0.75f, 1.0f })
                Console.WriteLine("SPEW heroAlpha norm=" + n
                    + " alpha=" + Call(spew, "HeroAlpha", n));
            foreach (int e in new[] { 0, 1, 2, 3, 4, 6 })
                Console.WriteLine("SPEW effect=" + e
                    + " set=" + Call(spew,
                        "HeroSetForEffect", e));
            Console.WriteLine("SPEW gravity none="
                + Call(spew, "FireGravityFor", 65536)
                + " pf=" + Call(spew, "FireGravityFor", 0x80));
            Console.WriteLine("SPEW heroDriver="
                + (asm.GetType(
                    "GameMod.SpewerHeroDriver") != null));
        }
        Type data = asm.GetType("GameMod.D3BotDeathData");
        Console.WriteLine("deathtable=" + (data != null));
        if (data != null)
        {
            FieldInfo fi = data.GetField("ByGname",
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Static);
            IDictionary dict = (IDictionary)fi.GetValue(null);
            Console.WriteLine("ROWS " + dict.Count);
            foreach (DictionaryEntry e in dict)
            {
                object row = e.Value;
                Type rt = row.GetType();
                Array outs = (Array)rt.GetField("Outcomes")
                    .GetValue(row);
                string os = "";
                foreach (object oc in outs)
                {
                    Type ot = oc.GetType();
                    os += ot.GetField("Probability")
                            .GetValue(oc) + ":"
                        + ot.GetField("Flags").GetValue(oc)
                        + ":" + ot.GetField("DelayMinS")
                            .GetValue(oc) + "-"
                        + ot.GetField("DelayMaxS")
                            .GetValue(oc) + ";";
                }
                Console.WriteLine("ROW " + e.Key
                    + "|" + rt.GetField("SizeD3").GetValue(row)
                    + "|" + rt.GetField("ImpactSizeD3")
                        .GetValue(row)
                    + "|" + rt.GetField("ImpactTimeS")
                        .GetValue(row)
                    + "|" + rt.GetField("ImpactDamage")
                        .GetValue(row)
                    + "|" + rt.GetField("ExplodeSound")
                        .GetValue(row)
                    + "|" + os);
            }
            // RollOutcome through reflection with out params
            if (bot != null)
            {
                MethodInfo roll = null;
                foreach (MethodInfo m in bot.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Static))
                    if (m.Name == "RollOutcome") roll = m;
                foreach (string g in new[] { "squid(CED)",
                    "stinger(CED)", "Stinger", "Tubbs",
                    "nomad fast", "L11 Stinger Boss" })
                {
                    object row = dict[g];
                    Array outs = (Array)row.GetType()
                        .GetField("Outcomes").GetValue(row);
                    foreach (int r in new[] { 1, 40, 41, 85,
                        86, 100 })
                    {
                        object[] a = { outs, r, 0.5f,
                            0, 0f, false };
                        roll.Invoke(null, a);
                        Console.WriteLine("ROLL " + g
                            + " roll=" + r + " flags=" + a[3]
                            + " delay=" + a[4]
                            + " default=" + a[5]);
                    }
                }
            }
        }
        foreach (string p in new[] {
            "GameMod.D3BotDeathTicker",
            "GameMod.D3DeathDebrisDriver",
            "GameMod.D3BlastRingDriver" })
            Console.WriteLine("PATCH " + p + "="
                + (asm.GetType(p) != null));
    }
}
