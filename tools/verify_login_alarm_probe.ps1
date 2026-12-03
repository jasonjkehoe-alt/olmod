$ErrorActionPreference = 'Stop'
$dll = $args[0]
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed'
Get-ChildItem $managed -Filter *.dll | ForEach-Object {
  try { [void][System.Reflection.Assembly]::LoadFrom($_.FullName) } catch {}
}
[void][System.Reflection.Assembly]::LoadFrom($dll)
$asm = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -eq $dll }
function Get-Type($name) { return ($asm.GetTypes() | Where-Object { $_.FullName -eq $name })[0] }
function Get-Field($t, $n) {
  if ($t -eq $null) { return $null }
  return $t.GetField($n, [System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance')
}
function ConstVal($t, $n) {
  if ($t -eq $null) { return 'MISSING-TYPE' }
  $f = Get-Field $t $n
  if ($f -eq $null) { return 'MISSING' }
  if ($f.IsLiteral) { return "$($f.GetRawConstantValue())" }
  try { $v = $f.GetValue($null); return "$v" } catch { return 'ERR' }
}
function ColorVal($t, $n) {
  if ($t -eq $null) { return 'MISSING-TYPE' }
  $f = Get-Field $t $n
  if ($f -eq $null) { return 'MISSING' }
  try { $v = $f.GetValue($null); return "$($v.r),$($v.g),$($v.b)" } catch { return 'ERR' }
}
function VecVal($t, $n) {
  if ($t -eq $null) { return 'MISSING-TYPE' }
  $f = Get-Field $t $n
  if ($f -eq $null) { return 'MISSING' }
  try { $v = $f.GetValue($null); return "$($v.x),$($v.y),$($v.z)" } catch { return 'ERR' }
}
function HasMethod($t, $n) {
  if ($t -eq $null) { return 'False' }
  return "$($t.GetMethod($n, [System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance') -ne $null)"
}

$st = Get-Type 'GameMod.LoginAlarmState'
Write-Output "HasLoginAlarmState=$($st -ne $null)"
Write-Output "kPrimaryConsolePos=$(VecVal $st 'kPrimaryConsolePos')"
Write-Output "kPrimaryGateRadius=$(ConstVal $st 'kPrimaryGateRadius')"
Write-Output "kSearchRadius=$(ConstVal $st 'kSearchRadius')"
Write-Output "HasPulseTriangle=$(HasMethod $st 'PulseTriangle')"
Write-Output "HasSetAlarm=$(HasMethod $st 'SetAlarm')"
Write-Output "HasIsLoginLevel=$(HasMethod $st 'IsLoginLevel')"
Write-Output "HasRestore=$(HasMethod $st 'RestoreIfAlreadyTriggered')"

$au = Get-Type 'GameMod.LoginAlarmAudio'
Write-Output "HasLoginAlarmAudio=$($au -ne $null)"
Write-Output "kSirenFile=$(ConstVal $au 'kSirenFile')"
Write-Output "kVoiceFile=$(ConstVal $au 'kVoiceFile')"
Write-Output "kSirenVolume=$(ConstVal $au 'kSirenVolume')"
Write-Output "kVoiceVolume=$(ConstVal $au 'kVoiceVolume')"
Write-Output "kSirenMaxDistance=$(ConstVal $au 'kSirenMaxDistance')"
Write-Output "HasStartSirenOn=$(HasMethod $au 'StartSirenOn')"
Write-Output "HasPlayVoiceover=$(HasMethod $au 'PlayVoiceover')"
Write-Output "HasLoadClips=$(HasMethod $au 'LoadClips')"

$trig = Get-Type 'GameMod.TriggerBase_OnTrigger_LoginAlarm'
Write-Output "HasTriggerPrefix=$($trig -ne $null)"
if ($trig -ne $null) {
  $attrs = $trig.GetCustomAttributesData() | Where-Object { $_.AttributeType.Name -eq 'HarmonyPatch' }
  Write-Output "TriggerHarmonyPatchAttrs=$($attrs.Count)"
  foreach ($a in $attrs) {
    $ctorArgs = ($a.ConstructorArguments | ForEach-Object { $_.Value }) -join '|'
    Write-Output "  HarmonyPatch($ctorArgs)"
  }
}

$sl = Get-Type 'GameMod.GameplayManager_StartLevel_LoginAlarm'
Write-Output "HasStartLevelLoginAlarm=$($sl -ne $null)"
if ($sl -ne $null) {
  $attrs = $sl.GetCustomAttributesData() | Where-Object { $_.AttributeType.Name -eq 'HarmonyPatch' }
  Write-Output "StartLevelHarmonyPatchAttrs=$($attrs.Count)"
}

$rl = Get-Type 'GameMod.RotatingLight'
Write-Output "HasRotatingLight=$($rl -ne $null)"
if ($rl -ne $null) { Write-Output "RotatingLightBase=$($rl.BaseType.FullName)" }
Write-Output "kLightRange=$(ConstVal $rl 'kLightRange')"
Write-Output "kLightSpotAngle=$(ConstVal $rl 'kLightSpotAngle')"
Write-Output "kLightIntensity=$(ConstVal $rl 'kLightIntensity')"
Write-Output "kDegreesPerSecond=$(ConstVal $rl 'kDegreesPerSecond')"
Write-Output "kOutdoorMaxX=$(ConstVal $rl 'kOutdoorMaxX')"
Write-Output "kLightColor=$(ColorVal $rl 'kLightColor')"
Write-Output "kOutdoorColor=$(ColorVal $rl 'kOutdoorColor')"
Write-Output "HasIsOutdoorAt=$(HasMethod $rl 'IsOutdoorAt')"
Write-Output "HasIsActiveNow=$(HasMethod $rl 'IsActiveNow')"

$att = Get-Type 'GameMod.GameplayManager_StartLevel_RotatingLights'
Write-Output "HasRotatingLightsAttach=$($att -ne $null)"
