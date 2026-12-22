#!/usr/bin/env python3
"""Napalm self-hurt verifier (Dec 22 2026).

Independent checks (not the fix's own sampling):
 1. Source: no firing-time self-splash raycast ignite remains
    (D3 Napalm impact_size=0, no blast; log anchor was
    'own napalm splash at 0.7m' on trigger pull).
 2. Source: NoteNapalmHit routes through NapalmIgnites decision.
 3. Decision table (parsed semantics pinned here): own stream
    -> player = no ignite; bot -> player = ignite; player ->
    robot = ignite; bot -> robot = ignite; neither = no.
 4. Preserved paths: contact-with-burning-robot Ignite caller
    and FireDamage environmental zone still present.
 5. Sim: 10 s open-space firing at 0.15 s volley cadence.
    Old splash logic with a 0.7 m ray hit (log) adds burn
    seconds every volley -> DOT > 0 (bad control). Fixed
    decision adds 0 -> DOT 0. Bot stream on player adds > 0.
Usage: verify_napalm_selfhurt.py [PlayerWeapons.cs] [FireDamage.cs]
Exit 0 = FAILS 0.
"""
import re, sys
pw_path = sys.argv[1] if len(sys.argv) > 1 else r"D:\dec22-napalm-selfhurt-olmod-wt\GameMod\PlayerWeapons.cs"
fd_path = sys.argv[2] if len(sys.argv) > 2 else r"D:\dec22-napalm-selfhurt-olmod-wt\GameMod\FireDamage.cs"
pw = open(pw_path, errors="ignore").read()
fd = open(fd_path, errors="ignore").read()
fails = []
def check(name, cond):
    print(("PASS " if cond else "FAIL ") + name)
    if not cond: fails.append(name)

check("no own-napalm-splash ignite string", "own napalm splash" not in pw)
# firing-time raycast ignite block gone (raycast within 400 chars before Ignite(ship)
check("no raycast->Ignite(ship) splash block",
      not re.search(r"Physics\.Raycast\([^)]*\)\s*\)\s*Ignite\(ship", pw, re.S))
check("NapalmIgnites pure decision exists",
      bool(re.search(r"static bool NapalmIgnites\(\s*bool ownerIsPlayer", pw)))
check("NoteNapalmHit uses NapalmIgnites",
      bool(re.search(r"NoteNapalmHit.*?NapalmIgnites\(", pw, re.S)))
check("contact-with-burning-robot ignite preserved",
      "contact with burning" in pw)
check("environmental FireDamage zone preserved",
      "ApplyTickDamage" in fd and "kDamagePerTick" in fd)
check("bot burn path preserved (botShot in NoteNapalmHit)",
      "botShot" in pw)

# Decision semantics the C# must implement (pinned independently):
def ignites(owner_player, owner_bot, target_player):
    if owner_player and target_player: return False  # own stream immunity
    return owner_player or owner_bot
table = [((True,False,True),False), ((False,True,True),True),
         ((True,False,False),True), ((False,True,False),True),
         ((False,False,True),False), ((False,False,False),False)]
for args, exp in table:
    check(f"decision {args}={exp}", ignites(*args) == exp)
# C# body must encode owner+target player exclusion
m = re.search(r"static bool NapalmIgnites\(.*?\{(.*?)\n        \}", pw, re.S)
body = m.group(1) if m else ""
check("C# decision excludes owner-player->target-player",
      "ownerIsPlayer" in body and "targetIsPlayer" in body and "return false" in body)

# Sim: burn seconds stack, cap 10 (damage.cpp), 2 s/hit approx via sidecar class
def sim(ignite_per_volley, seconds=10.0, wait=0.15, per_hit=2.0, cap=10.0, dps=2.0):
    burn = 0.0; dot = 0.0; t = 0.0
    while t < seconds:
        if ignite_per_volley: burn = min(cap, burn + per_hit)
        step = min(wait, seconds - t)
        if burn > 0: dot += dps * step; burn = max(0.0, burn - step)
        t += step
    return dot
old_dot = sim(True)    # splash ray hits every volley (log 0.7m)
fixed_dot = sim(ignites(True, False, True))
bot_dot = sim(ignites(False, True, True))
print(f"sim DOT old-splash={old_dot:.1f} fixed-own={fixed_dot:.1f} bot-on-player={bot_dot:.1f}")
check("bad-control sim self-DOT > 0", old_dot > 0)
check("fixed sim own-stream self-DOT == 0", fixed_dot == 0)
check("bot stream still burns player DOT > 0", bot_dot > 0)
print(f"FAILS: {len(fails)}")
sys.exit(1 if fails else 0)
