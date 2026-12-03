$ErrorActionPreference = 'Stop'
$dll = $args[0]
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed'
Get-ChildItem $managed -Filter *.dll | ForEach-Object {
  try { [void][System.Reflection.Assembly]::LoadFrom($_.FullName) } catch {}
}
[void][System.Reflection.Assembly]::LoadFrom($dll)
$asm = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -eq $dll }
$pp = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.PickupPopin_RobotManager_ItemInRelevantSegment' })[0]
Write-Output "HasPickupPopinPatch=$($pp -ne $null)"
if ($pp -ne $null) {
  $attrs = $pp.GetCustomAttributesData() | Where-Object { $_.AttributeType.Name -eq 'HarmonyPatch' }
  Write-Output "HarmonyPatchAttrs=$($attrs.Count)"
  foreach ($a in $attrs) {
    $ctorArgs = ($a.ConstructorArguments | ForEach-Object { $_.Value }) -join '|'
    Write-Output "  HarmonyPatch($ctorArgs)"
  }
  $m = $pp.GetMethod('Postfix', [System.Reflection.BindingFlags]'NonPublic,Static')
  Write-Output "HasPostfix=$($m -ne $null)"
  if ($m -ne $null) { Write-Output "PostfixSignature=$($m.ToString())" }
}
