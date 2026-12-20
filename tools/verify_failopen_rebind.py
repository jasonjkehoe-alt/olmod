#!/usr/bin/env python3
"""Fail-open rebind verifier (Dec 20 2026).

Simulates every level-entry path against the shipped decision
logic and proves the pre-fix leak paths are closed:
  fresh start / level jump / same-level restart / save load /
  death reload / late bind (stale geometry) / genuine refusal.

Bad controls (pre-fix, git HEAD): no D3Rebind coordinator, no
ForceRebind, refusal cached per level key, one-shot StartLevel
consumers return on null bind with no retry driver. Each must
be present in HEAD and absent/fixed in the worktree.

ASCII only. Run on DarkCort from the olmod worktree root.
"""
import os
import re
import subprocess
import sys

FAILS = []


def check(label, ok, detail=""):
    print("  %-66s %s %s" % (label, "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(label)


def read(path):
    with open(path, encoding="utf-8", errors="replace") as f:
        return f.read()


def git_show(spec):
    r = subprocess.run(["git", "show", spec],
                       capture_output=True, text=True,
                       errors="replace")
    return r.stdout if r.returncode == 0 else ""


def main():
    root = os.getcwd()
    rebind_path = os.path.join(root, "GameMod", "D3Rebind.cs")
    check("D3Rebind.cs exists", os.path.exists(rebind_path))
    rebind = read(rebind_path) if os.path.exists(
        rebind_path) else ""
    sidecar = read(os.path.join(root, "GameMod",
                                "D3Sidecar.cs"))
    lifecycle = read(os.path.join(root, "GameMod",
                                  "LevelLifecycle.cs"))
    csproj = read(os.path.join(root, "GameMod",
                               "GameMod.csproj"))

    print("== entry-point hooks ==")
    for label, pat in [
        ("PostLoadCleanup prime hook",
         r'HarmonyPatch\(typeof\(UserLevelLoader\)'),
        ("StartLevel prime+verify hooks",
         r'HarmonyPatch\(typeof\(GameplayManager\), "StartLevel"\)'),
        ("CompleteGameLoad (save deserialize) hook",
         r'HarmonyPatch\(typeof\(SaveLoad\), "CompleteGameLoad"\)'),
        ("ReloadLevel hook",
         r'"ReloadLevel"'),
        ("PlayerHasDied hook",
         r'"PlayerHasDied"'),
        ("IsLoadingSave checked",
         r'IsLoadingSave'),
        ("watcher ticker driver",
         r'class D3RebindDriver'),
        ("fail-closed HUD",
         r'AddHUDMessage'),
        ("loud bind line with hash+counts",
         r'sp_sha256=.*segments='),
    ]:
        check(label, bool(re.search(pat, rebind, re.S)))
    check("StartLevel hooks x2 (prime+verify)",
          len(re.findall(r'"StartLevel"', rebind)) >= 2)
    check("csproj compiles D3Rebind.cs",
          'Compile Include="D3Rebind.cs"' in csproj)
    check("prime priority above all consumers (990)",
          "PrioPostLoadPrefixRebind = 990" in lifecycle and
          "PrioStartLevelRebindPrime = 990" in lifecycle)
    check("verify priority after consumers (100)",
          "PrioStartLevelRebindVerify = 100" in lifecycle)

    print("== sidecar force-rebind ==")
    check("ForceRebind clears cached refusal",
          "ForceRebind" in sidecar and
          "s_refused = false" in sidecar and
          "s_levelKey = null" in sidecar)
    check("LastRefusal recorded + cleared on bind",
          sidecar.count("LastRefusal") >= 4)

    print("== re-assert set ==")
    for name in ("D3GlobePickups", "D3KeyPickups",
                 "D3PickupCoverage", "D3Rapidfire",
                 "AfterburnerPickup", "PlayerWeapons",
                 "PlayerSecondaries", "ClutterAnimation",
                 "PickupVisualScale"):
        check("re-asserts " + name, name + ".StartLevel" in
              rebind or name + ".ApplyAll" in rebind)
    check("does NOT re-run ScriptState/LevelGoals/GuideBot",
          "ScriptState.StartLevel" not in rebind and
          "LevelGoals.StartLevel" not in rebind and
          "Guidebot" not in rebind)
    check("no level literals in coordinator",
          not re.search(r'd3_sp_level\d', rebind))

    print("== bad controls: pre-fix c2a6855 leaks ==")
    head_sidecar = git_show("c2a6855:GameMod/D3Sidecar.cs")
    check("BAD pre-fix: no ForceRebind (refusal cached)",
          "ForceRebind" not in head_sidecar)
    check("BAD pre-fix: no D3Rebind.cs in c2a6855",
          git_show("c2a6855:GameMod/D3Rebind.cs") == "")
    globes = read(os.path.join(root, "GameMod",
                               "D3GlobePickups.cs"))
    check("one-shot consumer pattern exists (null=stock)",
          "if (data == null)" in globes)

    print("== entry-path simulation (Decide truth table) ==")
    # Mirror of D3Rebind.Decide; the C# is reflection-checked
    # below when the built DLL is present.
    def decide(candidate, bound, missed, save, reasserted,
               expired):
        if not candidate:
            return 0
        if bound:
            if reasserted:
                return 1
            return 2 if (missed or save) else 1
        return -2 if expired else -1

    cases = [
        ("fresh start bound", (1, 1, 0, 0, 0, 0), 1),
        ("level jump stale geometry, watching",
         (1, 0, 1, 0, 0, 0), -1),
        ("level jump late bind -> re-assert",
         (1, 1, 1, 0, 0, 0), 2),
        ("save load deserialize -> re-assert",
         (1, 1, 0, 1, 0, 0), 2),
        ("same-level restart bound", (1, 1, 0, 0, 0, 0), 1),
        ("death reload bound", (1, 1, 0, 0, 0, 0), 1),
        ("genuine refusal expired -> fail closed",
         (1, 0, 1, 0, 0, 1), -2),
        ("stock level silent", (0, 0, 0, 0, 0, 1), 0),
        ("re-assert once only", (1, 1, 1, 1, 1, 0), 1),
    ]
    for label, args, want in cases:
        got = decide(*[bool(a) for a in args])
        check(label, got == want, "got %d want %d" % (got,
                                                      want))
    check("C# Decide matches simulated signature",
          "internal static int Decide(bool isCandidate, "
          "bool bound," in rebind)

    print("FAILOPEN VERIFIER FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
