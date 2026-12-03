# Resolve the patched target in the GAME assembly (Assembly-CSharp.dll):
# RobotManager.ItemInRelevantSegment must exist as a private static method
# returning Boolean with a single Item parameter, or Harmony PatchAll will
# fail to resolve the patch at load. Run with no arguments.
$ErrorActionPreference = 'Stop'
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed'
Get-ChildItem $managed -Filter *.dll | ForEach-Object {
  try { [void][System.Reflection.Assembly]::LoadFrom($_.FullName) } catch {}
}
$asms = @([System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -like '*Assembly-CSharp.dll' })
$asm = $null
if ($asms.Count -ge 1) { $asm = $asms[0] }
Write-Output "GameAssemblyFound=$($asm -ne $null)"
$rm = $null
if ($asm -ne $null) {
  $rm = $asm.GetType('RobotManager')
  if ($rm -eq $null) { $rm = ($asm.GetTypes() | Where-Object { $_.Name -eq 'RobotManager' })[0] }
}
Write-Output "RobotManagerFound=$($rm -ne $null)"
$m = $null
if ($rm -ne $null) { $m = $rm.GetMethod('ItemInRelevantSegment', [System.Reflection.BindingFlags]'NonPublic,Static') }
Write-Output "TargetFound=$($m -ne $null)"
if ($m -ne $null) {
  Write-Output "TargetSignature=$($m.ToString())"
  Write-Output "TargetReturnType=$($m.ReturnType.FullName)"
  $ps = $m.GetParameters()
  Write-Output "TargetParamCount=$($ps.Count)"
  foreach ($p in $ps) { Write-Output "  Param($($p.ParameterType.FullName) $($p.Name))" }
}
