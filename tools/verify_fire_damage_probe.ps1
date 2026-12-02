$ErrorActionPreference = 'Stop'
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
foreach ($n in @('kFlamePropIndex','kDamageRadius','kDamageHeight','kDamagePerTick','kTickInterval')) {
  $f = $fd.GetField($n)
  if ($f -eq $null) { Write-Output "$n=MISSING" } else { Write-Output "$n=$($f.GetRawConstantValue())" }
}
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
$tick = $fd.GetMethod('ApplyTickDamage', [System.Reflection.BindingFlags]'NonPublic,Static')
Write-Output "HasApplyTickDamage=$($tick -ne $null)"
