$ErrorActionPreference = 'Stop'
$dll = $args[0]
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed'
Get-ChildItem $managed -Filter *.dll | ForEach-Object {
  try { [void][System.Reflection.Assembly]::LoadFrom($_.FullName) } catch {}
}
[void][System.Reflection.Assembly]::LoadFrom($dll)
$asm = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -eq $dll }

# --- Rank 3: matcen light disable (new in this build) ---
$ms = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.MatcenSkinFix' })[0]
Write-Output "HasMatcenSkinFix=$($ms -ne $null)"
if ($ms -ne $null) {
  $m = $ms.GetMethod('DisableMatcenLights', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "HasDisableMatcenLights=$($m -ne $null)"
  if ($m -ne $null) { Write-Output "DisableMatcenLightsSig=$($m.ToString())" }
  $h = $ms.GetMethod('ShouldDisableMatcenLight', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "HasShouldDisableMatcenLight=$($h -ne $null)"
  if ($h -ne $null) { Write-Output "ShouldDisableMatcenLightSig=$($h.ToString())" }
}

# --- Preservation tunables ---
# Swatter HP: scan all types for the kSwatterHp const (type name is an
# implementation detail; the value is the contract: 500).
$hp = $null
foreach ($t in $asm.GetTypes()) {
  $f = $t.GetField('kSwatterHp', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  if ($f -ne $null) { $hp = $f.GetRawConstantValue(); break }
}
Write-Output "kSwatterHp=$hp"
# FireDamage tunables (D3 numbers).
$fd = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.FireDamagePatch' })[0]
Write-Output "HasFireDamagePatch=$($fd -ne $null)"
if ($fd -ne $null) {
  foreach ($n in @('kFlamePropIndex','kDamageRadius','kDamageHeight','kDamagePerTick','kTickInterval')) {
    $f = $fd.GetField($n)
    if ($f -eq $null) { Write-Output "$n=MISSING" } else { Write-Output "$n=$($f.GetRawConstantValue())" }
  }
}

# --- DoorSkinFix exemption UNCHANGED (Rank 1A blocked; this file must be identical) ---
$ds = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.DoorSkinFix' })[0]
Write-Output "HasDoorSkinFix=$($ds -ne $null)"
if ($ds -ne $null) {
  $g = $ds.GetField('kGlowMaterialName', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "GlowMaterialName=$(if ($g -ne $null) { $g.GetRawConstantValue() } else { 'MISSING' })"
  Write-Output "HasDecideRenderer=$($ds.GetMethod('DecideRenderer', [System.Reflection.BindingFlags]'Public,NonPublic,Static') -ne $null)"
  Write-Output "HasShouldSkinGlowRenderer=$($ds.GetMethod('ShouldSkinGlowRenderer', [System.Reflection.BindingFlags]'Public,NonPublic,Static') -ne $null)"
  # TrySkinGlowRenderer lives on the nested ApplyDoorSkinsPatch type, not
  # on DoorSkinFix itself (verifier-fix note: first run looked on the
  # wrong type; the method was always present -- V3 IL diff proves
  # DoorSkinFix is byte-identical).
  $asp = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.DoorSkinFix+ApplyDoorSkinsPatch' })[0]
  Write-Output "HasTrySkinGlowRenderer=$($asp -ne $null -and $asp.GetMethod('TrySkinGlowRenderer', [System.Reflection.BindingFlags]'Public,NonPublic,Static') -ne $null)"
}

# --- Other feature types still present ---
foreach ($tn in @('GameMod.DoorPropMirror','GameMod.BlackSteamDoubleRescanBehaviour','GameMod.BlackSteamDoubleManager','GameMod.RobotManager_ReadPresetData_SwatterHp')) {
  $t = ($asm.GetTypes() | Where-Object { $_.FullName -eq $tn })[0]
  Write-Output "HasType[$tn]=$($t -ne $null)"
}
