#!/usr/bin/env python3
"""Generate D3BotDeathData.cs from table.gam (extra.hog) generic
death_types + impact + explode sound for every robot gname in
live sidecars L1-L15 (69 types). Run on DarkCort.

D3 truth: KillObject (damage.cpp) rolls death_types by
probability; remainder = GenerateDefaultDeath. DestroyObject
(fireball.cpp) shockwave iff DF_FIREBALL/DF_BREAKS_APART,
impact_size/time/damage from the generic page. Explode sound
slot obj_sound_name[1] (GSI_EXPLODE), empty = default pair.
The sidecar robots[] records carry sounds but no death_types,
so the table rides embedded like D3BotRadiusData until the
converter emits death rows on every robots[] record (named
earmark). Verifier re-extracts table.gam independently and
compares every row (emitted = accepted = applied)."""
import json, os, sys
import argparse
ap = argparse.ArgumentParser()
ap.add_argument("--converter", default=r"D:\dec26-fixall-conv-wt")
ap.add_argument("--out", default=r"D:\dec27-hybrid-olmod-wt\GameMod\D3BotDeathData.cs")
args = ap.parse_args()
sys.path.insert(0, args.converter)
from converters.d3_bot_weapons import load_table_gam_weapons
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
gnames = set()
for lvl in range(1, 16):
    with open(os.path.join(DLC, "d3_sp_level%02d-sidecar.json" % lvl)) as f:
        d = json.load(f)
    for rec in d.get("robots") or []:
        gnames.add(rec["gname"])
table = load_table_gam_weapons()
gens = table["generics"]
missing = [g for g in sorted(gnames) if g not in gens]
assert not missing, missing
def esc(s):
    return (s or "").replace("\\", "\\\\").replace('"', '\\"')
lines = []
lines.append("using System.Collections.Generic;")
lines.append("")
lines.append("namespace GameMod")
lines.append("{")
lines.append("    // GENERATED Dec 27 2026 hybrid-explosion trial by")
lines.append("    // tools/gen_d3_bot_death.py from table.gam")
lines.append("    // (extra.hog) generic pages: death_types")
lines.append("    // (probability/flags/delay), impact size/time/")
lines.append("    // damage, size, explode sound slot, per robot")
lines.append("    // gname in live sidecars L1-L15 (%d types)." % len(gnames))
lines.append("    // Sidecar robots[] carries sounds, no death")
lines.append("    // rows, so the table rides embedded like")
lines.append("    // D3BotRadiusData until the converter emits")
lines.append("    // death rows per record (named earmark).")
lines.append("    // Verifier re-extracts table.gam independently")
lines.append("    // and compares every row.")
lines.append("    internal static class D3BotDeathData")
lines.append("    {")
lines.append("        internal class Outcome")
lines.append("        {")
lines.append("            public int Probability;")
lines.append("            public int Flags;")
lines.append("            public float DelayMinS, DelayMaxS;")
lines.append("        }")
lines.append("        internal class Row")
lines.append("        {")
lines.append("            public string Gname;")
lines.append("            public float SizeD3;")
lines.append("            public float ImpactSizeD3, ImpactTimeS,")
lines.append("                ImpactDamage;")
lines.append("            public string ExplodeSound; // \"\" = default pair")
lines.append("            public Outcome[] Outcomes; // prob>0 rows only")
lines.append("        }")
lines.append("        internal static readonly Dictionary<string, Row>")
lines.append("            ByGname = new Dictionary<string, Row>")
lines.append("        {")
for g in sorted(gnames):
    gen = gens[g]
    outs = []
    for dt in gen.get("death_types") or []:
        p = int(dt.get("probability") or 0)
        if p <= 0:
            continue
        outs.append(
            "new Outcome { Probability = %d, Flags = 0x%X, "
            "DelayMinS = %.4ff, DelayMaxS = %.4ff }"
            % (p, int(dt.get("flags") or 0),
               float(dt.get("delay_min") or 0.0),
               float(dt.get("delay_max") or 0.0)))
    snd = ""
    names = gen.get("obj_sound_name") or []
    if len(names) > 1:
        snd = names[1] or ""
    lines.append(
        '            { "%s", new Row { Gname = "%s", '
        "SizeD3 = %.6ff, ImpactSizeD3 = %.4ff, "
        "ImpactTimeS = %.4ff, ImpactDamage = %.4ff, "
        'ExplodeSound = "%s", Outcomes = new Outcome[] { %s } } },'
        % (esc(g), esc(g), float(gen.get("size") or 0.0),
           float(gen.get("impact_size") or 0.0),
           float(gen.get("impact_time") or 0.0),
           float(gen.get("impact_damage") or 0.0),
           esc(snd), ", ".join(outs)))
lines.append("        };")
lines.append("    }")
lines.append("}")
with open(args.out, "w", newline="\n") as f:
    f.write("\n".join(lines) + "\n")
print("wrote", args.out, len(gnames), "types")
