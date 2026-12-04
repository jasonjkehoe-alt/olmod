$ErrorActionPreference = 'Stop'
# verify_fire_room_probe.ps1 -- reflection probe for the fire-room job DLL.
# Reads FireDamagePatch consts + methods off the BUILT GameMod.dll and scans
# ApplyTickDamage IL for the activeSelf fire-out gate (Dec 3 fix, zone-level Dec 4).
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File verify_fire_room_probe.ps1 <GameMod.dll>
$dll = $args[0]
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed'
Get-ChildItem $managed -Filter *.dll | ForEach-Object {
  try { [void][System.Reflection.Assembly]::LoadFrom($_.FullName) } catch {}
}
[void][System.Reflection.Assembly]::LoadFrom($dll)
$asm = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -eq $dll }
$fd = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.FireDamagePatch' })[0]
if ($fd -eq $null) { Write-Output "HasFireDamagePatch=False"; exit 0 }
Write-Output "HasFireDamagePatch=True"
foreach ($n in @('kFlamePropIndex','kDamageHeight','kDamagePerTick','kTickInterval','kZoneMargin')) {
  $f = $fd.GetField($n)
  if ($f -eq $null) { Write-Output "$n=MISSING" } else { Write-Output "$n=$($f.GetRawConstantValue())" }
}
# kDamageRadius (old per-jet column radius) must be GONE -- the zone supersedes it.
$f = $fd.GetField('kDamageRadius')
Write-Output "kDamageRadiusPresent=$($f -ne $null)"
$patch = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.FireDamagePatch+StartLevelPatch' })[0]
Write-Output "HasStartLevelPatch=$($patch -ne $null)"
if ($patch -ne $null) {
  $attrs = $patch.GetCustomAttributesData() | Where-Object { $_.AttributeType.Name -eq 'HarmonyPatch' }
  Write-Output "HarmonyPatchAttrs=$($attrs.Count)"
  foreach ($a in $attrs) {
    $ctorArgs = ($a.ConstructorArguments | ForEach-Object { $_.Value }) -join '|'
    Write-Output "  HarmonyPatch($ctorArgs)"
  }
}
$ticker = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.FireDamageTicker' })[0]
Write-Output "HasTicker=$($ticker -ne $null)"
if ($ticker -ne $null) { Write-Output "TickerBase=$($ticker.BaseType.FullName)" }
$m = $fd.GetMethod('IsInColumn')
Write-Output "HasIsInColumn=$($m -ne $null)"
$m2 = $fd.GetMethod('IsInZone')
Write-Output "HasIsInZone=$($m2 -ne $null)"
$m3 = $fd.GetMethod('ComputeZone')
Write-Output "HasComputeZone=$($m3 -ne $null)"
$tick = $fd.GetMethod('ApplyTickDamage', [System.Reflection.BindingFlags]'NonPublic,Static')
Write-Output "HasApplyTickDamage=$($tick -ne $null)"
# Fire-out gate: ApplyTickDamage must check GameObject.activeSelf every tick
# (jets-off => no damage). Scan the method IL for a get_activeSelf member
# reference (same token-scan technique used to prove ScriptDeactivateObject
# -> SetActive in the game DLL).
$gate = $false
if ($tick -ne $null) {
  try {
    $il = $tick.GetMethodBody().GetILAsByteArray()
    $mod = $tick.Module
    for ($i = 0; $i -le ($il.Length - 4); $i++) {
      $tok = [BitConverter]::ToInt32($il, $i)
      $hi = $tok -band 0xFF000000
      # get_activeSelf lives in UnityEngine => MemberRef (0x0A), not MethodDef (0x06).
      if ($hi -eq 0x06000000 -or $hi -eq 0x0A000000 -or $hi -eq 0x1B000000) {
        try {
          $mem = $mod.ResolveMember($tok)
          if ($null -ne $mem -and $mem.ToString() -match 'get_activeSelf') { $gate = $true; break }
        } catch {}
      }
    }
  } catch {}
}
Write-Output "HasActiveSelfGate=$gate"
