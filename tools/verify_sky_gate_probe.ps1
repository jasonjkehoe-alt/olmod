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

# --- types present ---
$sg = Get-Type 'GameMod.SkyLightGate'
Write-Output "HasSkyLightGate=$($sg -ne $null)"
$patch = Get-Type 'GameMod.GameplayManager_StartLevel_SkyLightGate'
Write-Output "HasStartLevelPatch=$($patch -ne $null)"
$tick = Get-Type 'GameMod.SkyGateTicker'
Write-Output "HasSkyGateTicker=$($tick -ne $null)"
if ($tick -ne $null) { Write-Output "SkyGateTickerBase=$($tick.BaseType.FullName)" }
Write-Output "HasOnLevelLoaded=$(HasMethod $sg 'OnLevelLoaded')"
Write-Output "HasTick=$(HasMethod $sg 'Tick')"
Write-Output "HasIsSkyRigLight=$(HasMethod $sg 'IsSkyRigLight')"
Write-Output "HasIsTerrainCubeSize=$(HasMethod $sg 'IsTerrainCubeSize')"
Write-Output "HasIsOutdoorSegment=$(HasMethod $sg 'IsOutdoorSegment')"
Write-Output "HasShouldEnableSkyLights=$(HasMethod $sg 'ShouldEnableSkyLights')"
Write-Output "HasTickerUpdate=$(HasMethod $tick 'Update')"

# --- tunables ---
Write-Output "kSkyRigLightName=$(ConstVal $sg 'kSkyRigLightName')"
Write-Output "kSkyRigRange=$(ConstVal $sg 'kSkyRigRange')"
Write-Output "kSkyRigColor=$(ColorVal $sg 'kSkyRigColor')"
Write-Output "kFireRoomLightName=$(ConstVal $sg 'kFireRoomLightName')"
Write-Output "kTickInterval=$(ConstVal $sg 'kTickInterval')"

# --- execute the pure matcher in the staged DLL (no Unity run needed).
# Live .sp 1c47b247 records: 7 sky-rig lights (6 grid int 1.2 + 1 bounce
# int 0.5), 2 fire-room lights, Decal samples, and near-misses. ---
$match = Get-Method $sg 'IsSkyRigLight'
function MkColor($r, $g, $b) {
  return (New-Object UnityEngine.Color -ArgumentList @([float]$r, [float]$g, [float]$b, [float]1.0))
}
function IsMatch($name, $range, $inten, $shadows, $color) {
  if ($match -eq $null) { return 'MISSING' }
  try { return "$($match.Invoke($null, [object[]]@($name, [float]$range, [float]$inten, $shadows, $color)))" } catch { return 'ERR:' + $_.Exception.Message }
}
$none = [UnityEngine.LightShadows]::None
$hard = [UnityEngine.LightShadows]::Hard
$skyColor = MkColor 1.0 0.96 0.9
# The 7 live sky-rig lights (positions in the report; matcher inputs only).
Write-Output "Match_Sky1=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $none $skyColor)"
Write-Output "Match_Sky2=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $none $skyColor)"
Write-Output "Match_Sky3=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $none $skyColor)"
Write-Output "Match_Sky4=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $none $skyColor)"
Write-Output "Match_Sky5=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $none $skyColor)"
Write-Output "Match_Sky6=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $none $skyColor)"
Write-Output "Match_SkyBounce=$(IsMatch 'entity_light_no_shadow' 150.0 0.5 $none $skyColor)"
# The 2 fire-room lights (room 45): must NOT match (untouched by design).
Write-Output "Match_FireOrange=$(IsMatch 'entity_light_point' 15.0 2.0 $none (MkColor 1.0 0.48 0.0))"
Write-Output "Match_FireRed=$(IsMatch 'entity_light_point' 25.0 3.5 $none (MkColor 1.0 0.0 0.0))"
# Decal samples from live .sp (must NOT match).
Write-Output "Match_DecalPoint=$(IsMatch 'DecalPoint_No_ShadowLight000' 18.0 0.8016 $none (MkColor 0.7686 0.8392 1.0))"
Write-Output "Match_DecalSpot=$(IsMatch 'DecalSpotLight111' 18.0 0.9 $hard (MkColor 1.0 1.0 1.0))"
# Near-misses: each breaks exactly one matcher factor (must NOT match).
Write-Output "Match_NearWrongName=$(IsMatch 'entity_light_no_shadow2' 150.0 1.2 $none $skyColor)"
Write-Output "Match_NearRange18=$(IsMatch 'entity_light_no_shadow' 18.0 1.2 $none $skyColor)"
Write-Output "Match_NearHardShadow=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $hard $skyColor)"
Write-Output "Match_NearWhiteColor=$(IsMatch 'entity_light_no_shadow' 150.0 1.2 $none (MkColor 1.0 1.0 1.0))"
Write-Output "Match_NearIntenOnly=$(IsMatch 'DecalPoint_No_ShadowLight001' 10.0 1.2 $none $skyColor)"
# Intensity is NOT matched: same sky record at a wrong intensity still
# matches (documents that 1.2-vs-0.5 never discriminates; name+range+
# shadows+color already uniquely identify the 7 in the live .sp).
Write-Output "Match_IntenNotMatched=$(IsMatch 'entity_light_no_shadow' 150.0 9.9 $none $skyColor)"

# --- execute the pure terrain-cube test ---
$cube = Get-Method $sg 'IsTerrainCubeSize'
function MkVec($x, $y, $z) {
  return (New-Object UnityEngine.Vector3 -ArgumentList @([float]$x, [float]$y, [float]$z))
}
function IsCube($x, $y, $z) {
  if ($cube -eq $null) { return 'MISSING' }
  try { return "$($cube.Invoke($null, [object[]]@( (MkVec $x $y $z) )))" } catch { return 'ERR:' + $_.Exception.Message }
}
Write-Output "Cube_16_8_16=$(IsCube 16 8 16)"
Write-Output "Cube_15_7_15=$(IsCube 15 7 15)"
Write-Output "Cube_17_9_17=$(IsCube 17 9 17)"
Write-Output "Cube_14_8_16=$(IsCube 14.9 8 16)"
Write-Output "Cube_16_10_16=$(IsCube 16 10 16)"
Write-Output "Cube_20_10_20=$(IsCube 20 10 20)"
Write-Output "Cube_0_0_0=$(IsCube 0 0 0)"

# --- execute the pure gate decision: (seg, isOutdoor) -> lights on? ---
$gate = Get-Method $sg 'ShouldEnableSkyLights'
function Gate($seg, $outdoor) {
  if ($gate -eq $null) { return 'MISSING' }
  try { return "$($gate.Invoke($null, [object[]]@([int]$seg, [bool]$outdoor)))" } catch { return 'ERR:' + $_.Exception.Message }
}
Write-Output "Gate_SegNeg1_OutdoorFalse=$(Gate -1 $false)"
Write-Output "Gate_SegNeg1_OutdoorTrue=$(Gate -1 $true)"
Write-Output "Gate_Seg5_OutdoorTrue=$(Gate 5 $true)"
Write-Output "Gate_Seg5_OutdoorFalse=$(Gate 5 $false)"
Write-Output "Gate_Seg0_OutdoorFalse=$(Gate 0 $false)"
