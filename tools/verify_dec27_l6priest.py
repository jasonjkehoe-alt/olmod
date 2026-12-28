"""Dec27 L6 Priest verifier. Usage:
  verify_dec27_l6priest.py --sidecar NEW --dll NEW --root OLW
  bad control: --sidecar OLD --dll LIVE (expect FAILS>0)
Independent: python re-implementation of grid transition
semantics driven by sidecar data + census + source checks.
"""
import argparse, json, os, sys
ap = argparse.ArgumentParser()
ap.add_argument("--sidecar", required=True)
ap.add_argument("--dll", required=True)
ap.add_argument("--root", required=True)
ap.add_argument("--conv-root", default="")
a = ap.parse_args()
fails = []
def chk(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + (" " + str(detail) if detail else ""))
    if not cond: fails.append(name)
d = json.load(open(a.sidecar))
cp = d.get("custom_puzzles") or []
chk("custom_puzzles present", len(cp) == 1, len(cp))
rec = cp[0] if cp else {}
chk("consumer_active", rec.get("consumer_active") is True)
grid = rec.get("grid") or []
cells = [c for row in grid for c in row]
chk("grid 5x5=25 cells", len(cells) == 25, len(cells))
chk("cells carry x/y+bounds", all("x" in c and "y" in c and c.get("bounds") for c in cells))
path = [tuple(p) for p in rec.get("correct_path") or []]
chk("correct_path 17 cells", len(path) == 17, len(path))
chk("path cells in grid", all(any(c["x"] == x and c["y"] == y for c in cells) for x, y in path))
chk("path steps orthogonal", all(abs(path[i+1][0]-path[i][0]) + abs(path[i+1][1]-path[i][1]) == 1 for i in range(len(path)-1)))
safe = rec.get("safe_room") or {}
chk("safe_room bounds", bool(safe.get("bounds")), safe.get("name"))
vi = rec.get("var_index") or {}
chk("var_index 6 keys incl current_node", set(vi) == {"in_puzzle","current_room","current_node","sound_node","completed","goofed"}, sorted(vi))
# forcefields match deployed forcefield records/aliases
ffs = rec.get("forcefields") or []
chk("custom forcefields 10 entries (5 physical x2 aliases)", len(ffs) == 10, len(ffs))
aliases = set()
for f in d.get("forcefields") or []:
    aliases.add((f.get("room"), f.get("portal")))
    for al in f.get("aliases") or []:
        aliases.add((al.get("room"), al.get("portal")))
chk("forcefield room/face in aliases", all((f["room_name"], f["face"]) in aliases for f in ffs),
    [(f["room_name"], f["face"]) for f in ffs])
chk("sidecar forcefields 23 script21", len(d.get("forcefields") or []) == 23 and
    sum(1 for f in d["forcefields"] if f.get("kind") == "script") == 21)
# priest ops consumer_active
ops = [x for x in d["script_state"]["actions"] if x.get("op", "").startswith("priest_")]
chk("priest ops x4", sorted(x["op"] for x in ops) ==
    ["priest_enter", "priest_exit", "priest_init", "priest_room_change"], [x["op"] for x in ops])
chk("priest ops active", all(x.get("consumer_active") or x.get("physical_active") for x in ops),
    [(x["op"], x.get("consumer_active"), x.get("physical_active")) for x in ops])
unk = d["script_state"]["census"].get("unknown_dallas_fns") or {}
chk("aPriest unknown gone", not any("Priest" in k for k in unk), unk)
# --- independent transition simulation ---
def transition(path, node, goofed, completed, at_safe, x, y, was_safe, cur):
    if completed: return "noop-completed", node, goofed, completed
    if not at_safe and (x, y) == cur: return "noop-same", node, goofed, completed
    if at_safe and was_safe and node == -1: return "noop-safe", node, goofed, completed
    if not at_safe and was_safe and (x, y) == path[0]:
        return "enter-first", 0, goofed, completed
    if node == -1:
        if at_safe: return "reset", -1, 0, completed
        return "noop-goofed", node, goofed, completed
    if node >= len(path) - 1: return "noop-done", node, goofed, completed
    if not at_safe and (x, y) == path[node+1]:
        node += 1
        if node >= len(path) - 1: return "solve", node, goofed, 1
        return "good", node, goofed, completed
    if not at_safe and abs(x-path[node][0]) + abs(y-path[node][1]) == 1:
        return "bad", -1, 1, completed
    return "noop-buffer", node, goofed, completed
if path:
    node, goofed, completed, was_safe, cur = -1, 0, 0, True, (-9, -9)
    actions = []
    for (x, y) in path:
        act, node, goofed, completed = transition(path, node, goofed, completed, False, x, y, was_safe, cur)
        actions.append(act); was_safe = False; cur = (x, y)
    chk("walk path solves", actions[0] == "enter-first" and actions[-1] == "solve" and completed == 1, actions)
    chk("walk actions good x15", actions.count("good") == 15, actions.count("good"))
    # wrong cell then safe reset
    node, goofed, completed = 0, 0, 0
    # find adjacent cell to path[0] that is not path[1] and in grid
    wrong = None
    for dx, dy in [(1,0),(-1,0),(0,1),(0,-1)]:
        c = (path[0][0]+dx, path[0][1]+dy)
        if c != path[1] and any(cc["x"] == c[0] and cc["y"] == c[1] for cc in cells):
            wrong = c; break
    chk("wrong cell exists", wrong is not None, wrong)
    if wrong:
        act, node, goofed, completed = transition(path, node, goofed, completed, False, wrong[0], wrong[1], False, path[0])
        chk("wrong cell bad/goofed", act == "bad" and node == -1 and goofed == 1, (act, node, goofed))
        act, node, goofed, completed = transition(path, node, goofed, completed, True, -9, -9, False, wrong)
        chk("safe resets goofed", act == "reset" and goofed == 0, (act, goofed))
    # direction sequence vs task brief (heading-relative)
    dirs = []
    # initial heading: from safe into path[0] unknown; use step diffs only
    for i in range(1, len(path)):
        dirs.append((path[i][0]-path[i-1][0], path[i][1]-path[i-1][1]))
    print("path diffs", dirs)
# --- DLL source + binary checks ---
src = open(os.path.join(a.root, "GameMod", "D3Reactors.cs"), errors="ignore").read()
chk("src heal present", "heal: player" in src and "in_puzzle persisted" in src)
chk("src current_node key", '"current_node"' in src and '"node"' not in src)
chk("src cache keyed by level", "s_loadedFor" in src and "data.LevelTag" in src)
chk("src cell transition log", '" cell "' in src and "heartbeat cell" in src)
chk("src x/y fallback", "cell[\"x\"] != null" in src)
dll = open(a.dll, "rb").read()
for s in ["heal: player", "current_node", "custom_puzzles", "forcefields"]:
    chk("dll string " + s, s.encode("utf-16le") in dll)
if a.conv_root:
    cs = open(os.path.join(a.conv_root, "converters", "d3_custom_puzzle.py"), errors="ignore").read()
    chk("conv grid x/y emission", '"x": x, "y": y' in cs)
    ss = open(os.path.join(a.conv_root, "converters", "d3_script_state.py"), errors="ignore").read()
    chk("conv priest families", all(k in ss for k in ["aPriestKeyInit","aPriestKeyEnter","aPriestKeyExit","aPriestKeyRoomChange"]))
    sc = open(os.path.join(a.conv_root, "converters", "d3_sidecar.py"), errors="ignore").read()
    chk("conv sidecar emission", 'sections["custom_puzzles"]' in sc)
print("FAILS:", len(fails), fails)
sys.exit(1 if fails else 0)
