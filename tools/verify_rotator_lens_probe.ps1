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
function Get-Method($t, $n) {
  if ($t -eq $null) { return $null }
  return $t.GetMethod($n, [System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance')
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
function HasMethod($t, $n) {
  if ($t -eq $null) { return 'False' }
  return "$((Get-Method $t $n) -ne $null)"
}
function HasField($t, $n) {
  if ($t -eq $null) { return 'False' }
  return "$((Get-Field $t $n) -ne $null)"
}

# --- alarm side: untouched (same tunables as the merged build) ---
$st = Get-Type 'GameMod.LoginAlarmState'
Write-Output "HasLoginAlarmState=$($st -ne $null)"
Write-Output "HasPulseTriangle=$(HasMethod $st 'PulseTriangle')"
Write-Output "HasSetAlarm=$(HasMethod $st 'SetAlarm')"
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
$trig = Get-Type 'GameMod.TriggerBase_OnTrigger_LoginAlarm'
Write-Output "HasTriggerPrefix=$($trig -ne $null)"
$sl = Get-Type 'GameMod.GameplayManager_StartLevel_LoginAlarm'
Write-Output "HasStartLevelLoginAlarm=$($sl -ne $null)"

# --- rotator: lens members + unchanged tunables ---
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
Write-Output "kLensRed=$(ColorVal $rl 'kLensRed')"
Write-Output "HasIsOutdoorAt=$(HasMethod $rl 'IsOutdoorAt')"
Write-Output "HasIsActiveNow=$(HasMethod $rl 'IsActiveNow')"
Write-Output "HasLensShouldBeRed=$(HasMethod $rl 'LensShouldBeRed')"
Write-Output "HasWantLensRed=$(HasMethod $rl 'WantLensRed')"
Write-Output "HasFindLensMaterial=$(HasMethod $rl 'FindLensMaterial')"
Write-Output "HasSetLens=$(HasMethod $rl 'SetLens')"
Write-Output "HasFieldLensMaterial=$(HasField $rl 'm_lensMaterial')"
Write-Output "HasFieldLensOriginalEmission=$(HasField $rl 'm_lensOriginalEmission')"
Write-Output "HasFieldLensRed=$(HasField $rl 'm_lensRed')"
Write-Output "HasFieldLensFound=$(HasField $rl 'm_lensFound')"
$att = Get-Type 'GameMod.GameplayManager_StartLevel_RotatingLights'
Write-Output "HasRotatingLightsAttach=$($att -ne $null)"

# --- execute the pure lens decision in the staged DLL (no Unity run
# needed: LensShouldBeRed touches only bools). Key: O=outdoor,
# L=loginLevel, A=alarmOn; value is the lens-red decision. ---
$lr = Get-Method $rl 'LensShouldBeRed'
function LensRed($o, $l, $a) {
  if ($lr -eq $null) { return 'MISSING' }
  try { return "$($lr.Invoke($null, [object[]]@($o, $l, $a)))" } catch { return 'ERR:' + $_.Exception.Message }
}
Write-Output "LensRed_FFF=$(LensRed $false $false $false)"
Write-Output "LensRed_FFT=$(LensRed $false $false $true)"
Write-Output "LensRed_FTF=$(LensRed $false $true $false)"
Write-Output "LensRed_FTT=$(LensRed $false $true $true)"
Write-Output "LensRed_TFF=$(LensRed $true $false $false)"
Write-Output "LensRed_TFT=$(LensRed $true $false $true)"
Write-Output "LensRed_TTF=$(LensRed $true $true $false)"
Write-Output "LensRed_TTT=$(LensRed $true $true $true)"
