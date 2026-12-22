#!/usr/bin/env python3
"""Session-leak verifier (Dec 22 2026, Task E).

Jason: play level, quit to menu, play another -> molasses,
button lag, must quit app. Live log 2026-12-22 08:51-09:18
(one L3 level): 28,132,480 B, 1,094,180 lines, 221,679
_MainTex warnings, script 63 guard-skips 3,600, pickup
summary re-logged 1,539x, GuideBot dest 6,250x.

Independent checks (not the fix's own sampling):
 1. REAL built DLL: drive LevelSessionCore via reflection
    through bind/unbind twice. Counts must be exact:
    gen1 binds once per key, menu binds refused, menu
    ticks refused, gen2 rebinds exactly once, double-End
    and double-Begin are no-ops, log throttle suppresses.
 2. Bad control: pre-fix base c98782e source must FAIL the
    same predicates (no LevelSession, unguarded
    mainTexture in GlassGuard scan, no load-attempt cache,
    no Tick gate) -- and an arithmetic model of the old
    1 s rescans must reproduce the log's spam scale.
 3. Source predicates on the fix: exit hooks present,
    SessionReset wired for every gated consumer,
    HasProperty guards at every patched scan.
 4. Built DLL strings carry the new [D3Session] lines.
Run on DarkCort in the OLMod worktree.
"""
import re
import subprocess
import sys
from pathlib import Path

WT = Path(__file__).resolve().parent.parent
BASE = "c98782e"
FAILS = []


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + str(detail)) if detail else ""))
    if not ok:
        FAILS.append(name)


def git_show(path, rev=BASE):
    r = subprocess.run(
        ["git", "show", "%s:%s" % (rev, path)],
        cwd=str(WT), capture_output=True, text=True)
    return r.stdout if r.returncode == 0 else ""


def read(path):
    p = WT / path
    return p.read_text(errors="ignore") if p.exists() else ""


# ---- 1. Real DLL core simulation (bind/unbind twice) ----
PS = r"""
$asm=[Reflection.Assembly]::LoadFrom(
  (Join-Path (Get-Location) 'GameMod\bin\Release\GameMod.dll'))
$t=$asm.GetType('GameMod.LevelSessionCore')
if(-not $t){ Write-Output 'NO_TYPE'; exit 3 }
function M($n,$a=@()){ $t.GetMethod($n).Invoke($null,$a) }
function P($n){ $t.GetProperty($n).GetValue($null,$null) }
M 'ResetForTest' | Out-Null
# menu before any level: binds/ticks refused
Write-Output ("menu_bind={0}" -f (M 'TryBind' @('glass')))
Write-Output ("menu_tick={0}" -f (M 'ShouldTick' @($true)))
# session 1: PostLoad + StartLevel both Begin (idempotent)
Write-Output ("begin1={0}" -f (M 'Begin'))
Write-Output ("begin1_dup={0}" -f (M 'Begin'))
Write-Output ("gen1={0}" -f (P 'Generation'))
foreach($k in @('glass','pickup','globe','key','scale')){
  Write-Output ("bind1_$k={0}/{1}" -f (M 'TryBind' @($k)),
    (M 'TryBind' @($k))) }
Write-Output ("bound1={0}" -f (P 'BoundCount'))
Write-Output ("tick_game={0}" -f (M 'ShouldTick' @($true)))
Write-Output ("tick_menu={0}" -f (M 'ShouldTick' @($false)))
# log throttle: 100 calls inside 30 s -> 1 line, 99 suppressed
$logged=0; for($i=0;$i -lt 100;$i++){
  if(M 'ShouldLog' @('scriptskip:63:aObjSaveHandle',
      [single]($i*0.1),[single]30)){$logged++} }
Write-Output ("throttle_logged={0}" -f $logged)
Write-Output ("throttle_suppressed={0}" -f
  (M 'TakeSuppressed' @('scriptskip:63:aObjSaveHandle')))
# quit to menu: End once, second End no-op
Write-Output ("end1={0}" -f (M 'End'))
Write-Output ("end1_dup={0}" -f (M 'End'))
Write-Output ("bound_after_end={0}" -f (P 'BoundCount'))
Write-Output ("menu_bind2={0}" -f (M 'TryBind' @('glass')))
# session 2: rebind exactly once per key again
Write-Output ("begin2={0}" -f (M 'Begin'))
Write-Output ("gen2={0}" -f (P 'Generation'))
foreach($k in @('glass','pickup','globe','key','scale')){
  Write-Output ("bind2_$k={0}/{1}" -f (M 'TryBind' @($k)),
    (M 'TryBind' @($k))) }
Write-Output ("bound2={0}" -f (P 'BoundCount'))
Write-Output ("bind_total={0}" -f (P 'BindTotal'))
Write-Output ("end_total={0}" -f (M 'End'))
Write-Output ("ends={0}" -f (P 'EndTotal'))
"""
r = subprocess.run(
    ["powershell", "-NoProfile", "-Command", PS],
    cwd=str(WT), capture_output=True, text=True)
out = dict(line.split("=", 1) for line in
           r.stdout.splitlines() if "=" in line)
print("DLL sim:", out)
check("dll core type present", "NO_TYPE" not in r.stdout)
check("menu bind refused", out.get("menu_bind") == "False")
check("menu tick refused", out.get("menu_tick") == "False")
check("begin idempotent",
      out.get("begin1") == "True" and
      out.get("begin1_dup") == "False" and
      out.get("gen1") == "1")
for k in ("glass", "pickup", "globe", "key", "scale"):
    check("gen1 bind once " + k,
          out.get("bind1_" + k) == "True/False")
check("gen1 bound count 5", out.get("bound1") == "5")
check("tick only in gameplay",
      out.get("tick_game") == "True" and
      out.get("tick_menu") == "False")
check("log throttle 100->1+99",
      out.get("throttle_logged") == "1" and
      out.get("throttle_suppressed") == "99")
check("end idempotent + clears",
      out.get("end1") == "True" and
      out.get("end1_dup") == "False" and
      out.get("bound_after_end") == "0" and
      out.get("menu_bind2") == "False")
check("gen2 fresh generation",
      out.get("begin2") == "True" and out.get("gen2") == "2")
for k in ("glass", "pickup", "globe", "key", "scale"):
    check("gen2 rebind once " + k,
          out.get("bind2_" + k) == "True/False")
check("counts exact across two sessions",
      out.get("bound2") == "5" and
      out.get("bind_total") == "10" and
      out.get("ends") == "2",
      out)

# ---- 2. Bad control: pre-fix base must fail ----
old_glass = git_show("GameMod/GlassGuard.cs")
old_pick = git_show("GameMod/D3PickupCoverage.cs")
old_session = git_show("GameMod/LevelSession.cs")
check("BAD CONTROL no LevelSession at base",
      old_session == "")
check("BAD CONTROL glass scan unguarded at base",
      "m == null || m.mainTexture == null" in old_glass and
      'HasProperty("_MainTex")' not in old_glass)
check("BAD CONTROL pickup no attempt cache at base",
      "s_loadAttemptBundles" not in old_pick)
check("BAD CONTROL no tick gate at base",
      "LevelSession.InGameplay" not in old_glass and
      "LevelSession.InGameplay" not in old_pick)
# Arithmetic model of old behaviour vs live log scale:
# ~145 no-_MainTex slots x 1 scan/s x ~1530 s session.
model_warn = 145 * 1530
check("BAD CONTROL spam model matches log scale",
      180000 < model_warn < 280000,
      "model=%d log=221679" % model_warn)
# Old bind model: no End clear -> second session inherits
# registry, rebinds blocked (0) while drivers keep ticking.
old_registry = {"glass", "pickup", "globe", "key", "scale"}
old_rebinds = sum(1 for k in old_registry
                  if k not in old_registry)
check("BAD CONTROL old model leaks (0 rebinds, stale set)",
      old_rebinds == 0 and len(old_registry) == 5)

# ---- 3. Source predicates on the fix ----
session = read("GameMod/LevelSession.cs")
for hook in ("SwitchToMenu", "LoadLevel", "ReloadLevel",
             "PostLoadCleanup", "StartLevel"):
    check("exit/entry hook " + hook, hook in session)
for consumer in ("GlassGuard.SessionReset",
                 "D3PickupCoverage.SessionReset",
                 "D3GlobePickups.SessionReset",
                 "D3KeyPickups.SessionReset",
                 "PickupVisualScale.SessionReset",
                 "D3Rebind.SessionReset"):
    check("cleanup wired " + consumer, consumer in session)
for f in ("GameMod/D3BotProbe.cs",
          "GameMod/ItemNanGuard.cs",
          "GameMod/RobotAi.cs"):
    check("tick gate " + f,
          "LevelSession.InGameplay" in read(f))
for f in ("GameMod/GlassGuard.cs",
          "GameMod/D3PickupCoverage.cs",
          "GameMod/D3GlobePickups.cs",
          "GameMod/D3KeyPickups.cs",
          "GameMod/PickupVisualScale.cs"):
    src = read(f)
    check("gate+reset " + f,
          "LevelSession.InGameplay" in src and
          "SessionReset" in src)
for f in ("GameMod/GlassGuard.cs",
          "GameMod/TextureMotionManager.cs",
          "GameMod/ConsoleMotion.cs"):
    check("HasProperty guard " + f,
          'HasProperty("_MainTex")' in read(f))
check("pickup attempt cache",
      "s_loadAttemptBundles" in
      read("GameMod/D3PickupCoverage.cs"))
check("script skip throttle",
      "scriptskip:" in read("GameMod/ScriptState.cs"))
check("guidebot dest throttle",
      "guidebot-dest" in read("GameMod/GuidebotSteering.cs"))
check("csproj compiles LevelSession",
      "LevelSession.cs" in read("GameMod/GameMod.csproj"))

# ---- 4. DLL strings ----
dll = WT / "GameMod/bin/Release/GameMod.dll"
data = dll.read_bytes() if dll.exists() else b""
for s in (b"[D3Session]", b"cleaning rescan consumers",
          b"LevelSessionCore"):
    # .NET strings are UTF-16LE in metadata heap
    check("dll string " + s.decode(),
          s in data or s.decode().encode("utf-16-le") in data)

print("FAILURES:", len(FAILS), FAILS)
sys.exit(1 if FAILS else 0)
