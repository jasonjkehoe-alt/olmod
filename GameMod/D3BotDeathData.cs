using System.Collections.Generic;

namespace GameMod
{
    // GENERATED Dec 27 2026 hybrid-explosion trial by
    // tools/gen_d3_bot_death.py from table.gam
    // (extra.hog) generic pages: death_types
    // (probability/flags/delay), impact size/time/
    // damage, size, explode sound slot, per robot
    // gname in live sidecars L1-L15 (69 types).
    // Sidecar robots[] carries sounds, no death
    // rows, so the table rides embedded like
    // D3BotRadiusData until the converter emits
    // death rows per record (named earmark).
    // Verifier re-extracts table.gam independently
    // and compares every row.
    internal static class D3BotDeathData
    {
        internal class Outcome
        {
            public int Probability;
            public int Flags;
            public float DelayMinS, DelayMaxS;
        }
        internal class Row
        {
            public string Gname;
            public float SizeD3;
            public float ImpactSizeD3, ImpactTimeS,
                ImpactDamage;
            public string ExplodeSound; // "" = default pair
            public Outcome[] Outcomes; // prob>0 rows only
        }
        internal static readonly Dictionary<string, Row>
            ByGname = new Dictionary<string, Row>
        {
            { "Barnswallow", new Row { Gname = "Barnswallow", SizeD3 = 7.579692f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "BlackPyroVauss", new Row { Gname = "BlackPyroVauss", SizeD3 = 6.676084f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x2376FD, DelayMinS = 3.0000f, DelayMaxS = 5.0000f } } } },
            { "BlackPyroWeaker", new Row { Gname = "BlackPyroWeaker", SizeD3 = 6.676084f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x2376FD, DelayMinS = 3.0000f, DelayMaxS = 5.0000f } } } },
            { "Blackpyro", new Row { Gname = "Blackpyro", SizeD3 = 6.676084f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x2376FD, DelayMinS = 3.0000f, DelayMaxS = 5.0000f } } } },
            { "D3bot20", new Row { Gname = "D3bot20", SizeD3 = 3.011925f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x10060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Dragontorso", new Row { Gname = "Dragontorso", SizeD3 = 45.563625f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Flak", new Row { Gname = "Flak", SizeD3 = 11.781778f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "FlameRAS", new Row { Gname = "FlameRAS", SizeD3 = 4.590028f, ImpactSizeD3 = 25.0000f, ImpactTimeS = 0.5000f, ImpactDamage = 20.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 75, Flags = 0x2130E9, DelayMinS = 0.5000f, DelayMaxS = 2.0000f }, new Outcome { Probability = 25, Flags = 0x700E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Hangturret", new Row { Gname = "Hangturret", SizeD3 = 5.402855f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x100E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Hood", new Row { Gname = "Hood", SizeD3 = 10.485904f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "HumonSeeker", new Row { Gname = "HumonSeeker", SizeD3 = 0.950662f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Inspectorgadget", new Row { Gname = "Inspectorgadget", SizeD3 = 8.971231f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Joshbot", new Row { Gname = "Joshbot", SizeD3 = 5.448555f, ImpactSizeD3 = 35.0000f, ImpactTimeS = 1.0000f, ImpactDamage = 25.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x906E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Jugg", new Row { Gname = "Jugg", SizeD3 = 112.175713f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "L10 Swatter", new Row { Gname = "L10 Swatter", SizeD3 = 14.138689f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x100E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "L10 guard", new Row { Gname = "L10 guard", SizeD3 = 9.189706f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 85, Flags = 0x17079, DelayMinS = 1.0000f, DelayMaxS = 3.0000f }, new Outcome { Probability = 15, Flags = 0x702E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "L11 Sixgun Boss", new Row { Gname = "L11 Sixgun Boss", SizeD3 = 11.768364f, ImpactSizeD3 = 90.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 20.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "L11 Stinger Boss", new Row { Gname = "L11 Stinger Boss", SizeD3 = 12.495481f, ImpactSizeD3 = 60.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 30.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x2334F5, DelayMinS = 1.0000f, DelayMaxS = 3.0000f } } } },
            { "L11 Tailbot Boss", new Row { Gname = "L11 Tailbot Boss", SizeD3 = 10.473739f, ImpactSizeD3 = 120.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 30.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "L11 Thresher Boss", new Row { Gname = "L11 Thresher Boss", SizeD3 = 14.184156f, ImpactSizeD3 = 100.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 30.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "L15 Stinger", new Row { Gname = "L15 Stinger", SizeD3 = 12.495481f, ImpactSizeD3 = 20.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 10.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x2334F5, DelayMinS = 1.0000f, DelayMaxS = 3.0000f } } } },
            { "L15 Tailbot", new Row { Gname = "L15 Tailbot", SizeD3 = 10.473739f, ImpactSizeD3 = 30.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 10.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "L15 Thresher", new Row { Gname = "L15 Thresher", SizeD3 = 14.184156f, ImpactSizeD3 = 30.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 10.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Lance", new Row { Gname = "Lance", SizeD3 = 4.981938f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x10060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Lev0specialRAS", new Row { Gname = "Lev0specialRAS", SizeD3 = 4.480012f, ImpactSizeD3 = 10.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 10.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x227829, DelayMinS = 6.0000f, DelayMaxS = 10.0000f } } } },
            { "Level0orbot", new Row { Gname = "Level0orbot", SizeD3 = 2.966971f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x203421, DelayMinS = 1.0000f, DelayMaxS = 3.0000f } } } },
            { "Manta Ray", new Row { Gname = "Manta Ray", SizeD3 = 7.437969f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Moverbot", new Row { Gname = "Moverbot", SizeD3 = 2.553807f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Nomadskiffgreen", new Row { Gname = "Nomadskiffgreen", SizeD3 = 8.665218f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x203069, DelayMinS = 2.0000f, DelayMaxS = 4.0000f } } } },
            { "Orange sickle", new Row { Gname = "Orange sickle", SizeD3 = 6.858676f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Pest", new Row { Gname = "Pest", SizeD3 = 9.593242f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "RAS1 Light Security Flyer", new Row { Gname = "RAS1 Light Security Flyer", SizeD3 = 4.576442f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x10060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Repeater", new Row { Gname = "Repeater", SizeD3 = 37.943520f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Scrubber", new Row { Gname = "Scrubber", SizeD3 = 5.269767f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Seeker", new Row { Gname = "Seeker", SizeD3 = 0.950662f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "SewerSickle", new Row { Gname = "SewerSickle", SizeD3 = 6.470299f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "SewerSquid", new Row { Gname = "SewerSquid", SizeD3 = 9.597505f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x10060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "SewerStinger", new Row { Gname = "SewerStinger", SizeD3 = 12.495481f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 70, Flags = 0x4E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f }, new Outcome { Probability = 30, Flags = 0x207478, DelayMinS = 2.0000f, DelayMaxS = 3.0000f } } } },
            { "Shark", new Row { Gname = "Shark", SizeD3 = 6.719522f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Sickle", new Row { Gname = "Sickle", SizeD3 = 6.470299f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Sixgun", new Row { Gname = "Sixgun", SizeD3 = 11.107802f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Sparky", new Row { Gname = "Sparky", SizeD3 = 10.431958f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Spyhunter", new Row { Gname = "Spyhunter", SizeD3 = 7.243600f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Squidnew", new Row { Gname = "Squidnew", SizeD3 = 9.597505f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x10060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Stinger", new Row { Gname = "Stinger", SizeD3 = 12.495481f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Stormtrooper", new Row { Gname = "Stormtrooper", SizeD3 = 9.280005f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Stormtroopergreen", new Row { Gname = "Stormtroopergreen", SizeD3 = 9.189706f, ImpactSizeD3 = 25.0000f, ImpactTimeS = 0.5000f, ImpactDamage = 50.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 85, Flags = 0x370FD, DelayMinS = 0.8000f, DelayMaxS = 2.0000f }, new Outcome { Probability = 15, Flags = 0x700E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Stormtrooperred", new Row { Gname = "Stormtrooperred", SizeD3 = 9.189706f, ImpactSizeD3 = 25.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 5.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 85, Flags = 0x223061, DelayMinS = 1.0000f, DelayMaxS = 3.0000f }, new Outcome { Probability = 15, Flags = 0x700E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Stormtrooperwhite", new Row { Gname = "Stormtrooperwhite", SizeD3 = 9.189706f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 85, Flags = 0x17079, DelayMinS = 1.0000f, DelayMaxS = 3.0000f }, new Outcome { Probability = 15, Flags = 0x302E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Swatter", new Row { Gname = "Swatter", SizeD3 = 15.093770f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x10060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Tailbot", new Row { Gname = "Tailbot", SizeD3 = 10.473739f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x10060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Tank1", new Row { Gname = "Tank1", SizeD3 = 28.379999f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Thiefbot", new Row { Gname = "Thiefbot", SizeD3 = 7.160702f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Tracker", new Row { Gname = "Tracker", SizeD3 = 27.676426f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "Tubbs", new Row { Gname = "Tubbs", SizeD3 = 6.863843f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 40, Flags = 0x10460, DelayMinS = 0.0000f, DelayMaxS = 0.0000f }, new Outcome { Probability = 40, Flags = 0x2104E1, DelayMinS = 2.0000f, DelayMaxS = 2.0000f }, new Outcome { Probability = 20, Flags = 0x10466, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "Turret2", new Row { Gname = "Turret2", SizeD3 = 11.198753f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "cons monitr droid", new Row { Gname = "cons monitr droid", SizeD3 = 7.959718f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "finaltank", new Row { Gname = "finaltank", SizeD3 = 6.830099f, ImpactSizeD3 = 25.0000f, ImpactTimeS = 1.0000f, ImpactDamage = 25.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x3370F1, DelayMinS = 0.8000f, DelayMaxS = 1.2000f } } } },
            { "nomad fast", new Row { Gname = "nomad fast", SizeD3 = 4.027020f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "RbtNomadDeath", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x1408000, DelayMinS = 1.0000f, DelayMaxS = 1.0000f } } } },
            { "nomad ufo", new Row { Gname = "nomad ufo", SizeD3 = 8.822395f, ImpactSizeD3 = 10.0000f, ImpactTimeS = 0.8000f, ImpactDamage = 10.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x223669, DelayMinS = 3.0000f, DelayMaxS = 7.0000f } } } },
            { "old scratch", new Row { Gname = "old scratch", SizeD3 = 10.137654f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x30060, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "red supertrooper", new Row { Gname = "red supertrooper", SizeD3 = 9.532491f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "rg unit", new Row { Gname = "rg unit", SizeD3 = 3.694650f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "small repeater", new Row { Gname = "small repeater", SizeD3 = 5.756544f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "squid(CED)", new Row { Gname = "squid(CED)", SizeD3 = 10.812178f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x2020EA, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
            { "stinger(CED)", new Row { Gname = "stinger(CED)", SizeD3 = 12.495481f, ImpactSizeD3 = 20.0000f, ImpactTimeS = 0.1000f, ImpactDamage = 5.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x2100E9, DelayMinS = 2.0000f, DelayMaxS = 4.0000f } } } },
            { "superthief", new Row { Gname = "superthief", SizeD3 = 10.736051f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "supertrooper", new Row { Gname = "supertrooper", SizeD3 = 9.532491f, ImpactSizeD3 = 0.0000f, ImpactTimeS = 0.0000f, ImpactDamage = 0.0000f, ExplodeSound = "", Outcomes = new Outcome[] {  } } },
            { "thresher", new Row { Gname = "thresher", SizeD3 = 14.184156f, ImpactSizeD3 = 30.0000f, ImpactTimeS = 0.5000f, ImpactDamage = 15.0000f, ExplodeSound = "", Outcomes = new Outcome[] { new Outcome { Probability = 100, Flags = 0x300E0, DelayMinS = 0.0000f, DelayMaxS = 0.0000f } } } },
        };
    }
}
