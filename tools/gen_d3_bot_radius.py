#!/usr/bin/env python3
"""Generate D3BotRadiusData.cs from table.gam (extra.hog) generic
size for every gname in live sidecars L1-L15. Run on DarkCort."""
import json, os, sys
import argparse
ap = argparse.ArgumentParser()
ap.add_argument("--converter", default=r"D:\dec26-fixall-conv-wt")
ap.add_argument("--out", default=r"D:\dec26-enginefix6-olmod-wt\GameMod\D3BotRadiusData.cs")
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
missing = [g for g in sorted(gnames) if g not in gens or not gens[g].get("size")]
assert not missing, missing
lines = []
lines.append("using System.Collections.Generic;")
lines.append("")
lines.append("namespace GameMod")
lines.append("{")
lines.append("    // GENERATED Dec 26 2026 engine-fix slice 6 by")
lines.append("    // tools/gen_d3_bot_radius.py from table.gam")
lines.append("    // (extra.hog) generic pages: D3 collision size")
lines.append("    // (radius, D3 units) per robot gname present in")
lines.append("    // live sidecars L1-L15 (%d types). The sidecar" % len(gnames))
lines.append("    // carries size_m only on melee-driven records")
lines.append("    // (13/69), so the table rides embedded like")
lines.append("    // RobotGraftData until the converter emits size")
lines.append("    // on every robots[] record (named earmark).")
lines.append("    // Verifier re-extracts table.gam independently")
lines.append("    // and compares every row.")
lines.append("    internal static class D3BotRadiusData")
lines.append("    {")
lines.append("        internal static readonly Dictionary<string, float>")
lines.append("            SizeD3ByGname =")
lines.append("            new Dictionary<string, float>")
lines.append("        {")
for g in sorted(gnames):
    lines.append('            { "%s", %.6ff },' % (g, gens[g]["size"]))
lines.append("        };")
lines.append("    }")
lines.append("}")
out = args.out
with open(out, "w", newline="\n") as f:
    f.write("\n".join(lines) + "\n")
print("wrote", out, len(gnames), "types")
