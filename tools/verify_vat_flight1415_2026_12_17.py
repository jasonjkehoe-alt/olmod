#!/usr/bin/env python3
"""Vat flight 14:15 fix verifier (Dec 17 2026).

Bad control: run with --ref HEAD~0 on the pre-fix tree (or
--bad-control) -- every check below must FAIL there, because
Jason's flight proved: poc vat assets NOT in any loaded bundle
(load only at StartLevel, after PostLoadCleanup unloaded the
bundle), stock carriers hidden with no lever, SetPaneAlpha
before GlassGuard bind (zero pane-alpha log lines), overlay
alpha setters on a possibly-custom opaque shader.

Usage: verify_vat_flight1415_2026_12_17.py [repo_root]
Exit 0 = PASS, 1 = FAIL.
"""
import sys
from pathlib import Path

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path.cwd()
fails = []

def check(name, cond):
    print(("PASS " if cond else "FAIL ") + name)
    if not cond:
        fails.append(name)

def read(rel):
    p = root / rel
    return p.read_text(encoding="utf-8", errors="replace") if p.exists() else ""

vat = read("GameMod/VatChain.cs")
glass = read("GameMod/GlassGuard.cs")
face = read("GameMod/ScriptedFaceSwaps.cs")
life = read("GameMod/LevelLifecycle.cs")

check("lifecycle: PostLoadPrefixVatChain const",
      "PrioPostLoadPrefixVatChain" in life)
check("lifecycle: StartLevelVatChain const",
      "PrioStartLevelVatChain" in life)
check("vat: PostLoadCleanup prefix preload hook",
      'HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")' in vat
      and "PreloadPocAssets" in vat)
check("vat: cache cleared per level",
      "s_meshes.Clear()" in vat and "s_mats.Clear()" in vat)
check("vat: per-key union load + per-key log",
      "poc vat asset " in vat and "loaded from bundle" in vat)
check("vat: no stale-cache early return",
      "if (s_meshes.Count > 0)" not in vat)
check("vat: stock carrier NOT hidden without lever mesh",
      "stock carrier left" in vat and 'HasActor("tntswitch")' in vat)
check("vat: invisible actor logs loud",
      "has no poc meshes; INVISIBLE" in vat)
check("glass: pending alpha store + apply at Bind/Tick",
      "s_pendingAlpha" in glass
      and glass.count("ApplyPendingAlpha()") >= 3)
check("glass: pending alpha level-tag scoped",
      "s_pendingAlphaTag" in glass)
check("face: alpha stage forces Standard shader",
      'Shader.Find("Standard")' in face
      and "OriginalShader" in face)
check("face: alpha stage disables emission",
      'DisableKeyword("_EMISSION")' in face)
check("face: apply log carries alpha + shader",
      "alpha=" in face and "shader=" in face)

print("VERIFY FAILS: %d" % len(fails))
sys.exit(1 if fails else 0)
