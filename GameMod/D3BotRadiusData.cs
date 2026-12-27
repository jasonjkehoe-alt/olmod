using System.Collections.Generic;

namespace GameMod
{
    // GENERATED Dec 26 2026 engine-fix slice 6 by
    // tools/gen_d3_bot_radius.py from table.gam
    // (extra.hog) generic pages: D3 collision size
    // (radius, D3 units) per robot gname present in
    // live sidecars L1-L15 (69 types). The sidecar
    // carries size_m only on melee-driven records
    // (13/69), so the table rides embedded like
    // RobotGraftData until the converter emits size
    // on every robots[] record (named earmark).
    // Verifier re-extracts table.gam independently
    // and compares every row.
    internal static class D3BotRadiusData
    {
        internal static readonly Dictionary<string, float>
            SizeD3ByGname =
            new Dictionary<string, float>
        {
            { "Barnswallow", 7.579692f },
            { "BlackPyroVauss", 6.676084f },
            { "BlackPyroWeaker", 6.676084f },
            { "Blackpyro", 6.676084f },
            { "D3bot20", 3.011925f },
            { "Dragontorso", 45.563625f },
            { "Flak", 11.781778f },
            { "FlameRAS", 4.590028f },
            { "Hangturret", 5.402855f },
            { "Hood", 10.485904f },
            { "HumonSeeker", 0.950662f },
            { "Inspectorgadget", 8.971231f },
            { "Joshbot", 5.448555f },
            { "Jugg", 112.175713f },
            { "L10 Swatter", 14.138689f },
            { "L10 guard", 9.189706f },
            { "L11 Sixgun Boss", 11.768364f },
            { "L11 Stinger Boss", 12.495481f },
            { "L11 Tailbot Boss", 10.473739f },
            { "L11 Thresher Boss", 14.184156f },
            { "L15 Stinger", 12.495481f },
            { "L15 Tailbot", 10.473739f },
            { "L15 Thresher", 14.184156f },
            { "Lance", 4.981938f },
            { "Lev0specialRAS", 4.480012f },
            { "Level0orbot", 2.966971f },
            { "Manta Ray", 7.437969f },
            { "Moverbot", 2.553807f },
            { "Nomadskiffgreen", 8.665218f },
            { "Orange sickle", 6.858676f },
            { "Pest", 9.593242f },
            { "RAS1 Light Security Flyer", 4.576442f },
            { "Repeater", 37.943520f },
            { "Scrubber", 5.269767f },
            { "Seeker", 0.950662f },
            { "SewerSickle", 6.470299f },
            { "SewerSquid", 9.597505f },
            { "SewerStinger", 12.495481f },
            { "Shark", 6.719522f },
            { "Sickle", 6.470299f },
            { "Sixgun", 11.107802f },
            { "Sparky", 10.431958f },
            { "Spyhunter", 7.243600f },
            { "Squidnew", 9.597505f },
            { "Stinger", 12.495481f },
            { "Stormtrooper", 9.280005f },
            { "Stormtroopergreen", 9.189706f },
            { "Stormtrooperred", 9.189706f },
            { "Stormtrooperwhite", 9.189706f },
            { "Swatter", 15.093770f },
            { "Tailbot", 10.473739f },
            { "Tank1", 28.379999f },
            { "Thiefbot", 7.160702f },
            { "Tracker", 27.676426f },
            { "Tubbs", 6.863843f },
            { "Turret2", 11.198753f },
            { "cons monitr droid", 7.959718f },
            { "finaltank", 6.830099f },
            { "nomad fast", 4.027020f },
            { "nomad ufo", 8.822395f },
            { "old scratch", 10.137654f },
            { "red supertrooper", 9.532491f },
            { "rg unit", 3.694650f },
            { "small repeater", 5.756544f },
            { "squid(CED)", 10.812178f },
            { "stinger(CED)", 12.495481f },
            { "superthief", 10.736051f },
            { "supertrooper", 9.532491f },
            { "thresher", 14.184156f },
        };
    }
}
