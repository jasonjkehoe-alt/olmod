#!/usr/bin/env python3
# Verifier: ungrabbable/unhittable Dec 17 2026 evening.
# Usage: verify_ungrabbable_probe_nanguard.py <GameMod dir>
# Bad control: live pre-fix GameMod must FAIL.
import os, sys
root = sys.argv[1] if len(sys.argv) > 1 else r"D:\ungrabbable-olmod-wt\GameMod"
probe = open(os.path.join(root, "D3BotProbe.cs"), errors="ignore").read()
nan = open(os.path.join(root, "ItemNanGuard.cs"), errors="ignore").read()
ff = open(os.path.join(root, "ForcefieldGates.cs"), errors="ignore").read()
fails = []
def check(name, ok):
    print(("PASS " if ok else "FAIL ") + name)
    if not ok: fails.append(name)
check("probe enumerates FindObjectsOfType<Robot>",
      "FindObjectsOfType<Robot>()" in probe)
check("probe does not iterate master list as census",
      "List<Robot> robots" not in probe)
check("probe logs masterList count", "masterList=" in probe)
check("item probe present", "[D3ItemProbe]" in probe)
check("ungrabbable flag", "UNGRABBABLE-VISIBLE" in probe)
check("item probe trigger census", "triggers=" in probe)
check("nanguard tracked disable", "DisableCollidersTracked" in nan)
check("nanguard restore on robot recovery",
      "RestoreColliders(id," in nan and "robot type=" in nan)
check("nanguard restore on moving_sm recovery",
      "RestoreColliders(id, t.name)" in nan)
check("nanguard only records enabled colliders",
      "if (c == null || !c.enabled)" in nan)
check("nanguard clears disabled map at StartLevel",
      "s_disabled.Clear()" in nan)
check("item neutralize path unchanged (untracked)",
      "DisableColliders(go);" in nan)
check("pass item removal postfix", "recorded pass " in ff and "RemoveItemFromList(__instance)" in ff)
check("pass note returns name", "internal static string NotePassPickup" in ff)
print("VERIFY FAILS:", len(fails))
sys.exit(1 if fails else 0)
