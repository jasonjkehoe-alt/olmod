$ErrorActionPreference = 'Stop'
$dll = $args[0]
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed'
Get-ChildItem $managed -Filter *.dll | ForEach-Object {
  try { [void][System.Reflection.Assembly]::LoadFrom($_.FullName) } catch {}
}
[void][System.Reflection.Assembly]::LoadFrom($dll)
$asm = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -eq $dll }

# --- MatcenD3BotFix (new in this build) ---
$mb = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.MatcenD3BotFix' })[0]
Write-Output "HasMatcenD3BotFix=$($mb -ne $null)"
if ($mb -ne $null) {
  foreach ($n in @('PrefabNameFor','IsFxName','ShouldHideBody','ShouldHideFx','MaterialsMatchMesh','HideStockVisuals','GraftSquidBody')) {
    $m = $mb.GetMethod($n, [System.Reflection.BindingFlags]'Public,NonPublic,Static')
    Write-Output "Has$n=$($m -ne $null)"
    if ($m -ne $null) { Write-Output "${n}Sig=$($m.ToString())" }
  }
}
foreach ($tn in @('GameMod.MatcenD3BotFix+SnapshotPrefabsPatch','GameMod.MatcenD3BotFix+LoadSidecarPatch2','GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch')) {
  $t = ($asm.GetTypes() | Where-Object { $_.FullName -eq $tn })[0]
  Write-Output "HasType[$tn]=$($t -ne $null)"
}
# HarmonyAfter on the new SpawnRobotFromMatcenPatch: must order AFTER the
# v1 skin postfix (GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch).
$sp = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch' })[0]
Write-Output "HasSpawnPatch=$($sp -ne $null)"
if ($sp -ne $null) {
  $attrs = $sp.GetCustomAttributes($false) | Where-Object { $_.GetType().Name -eq 'HarmonyAfter' -or $_.GetType().Name -eq 'HarmonyAfterAttribute' }
  Write-Output "HarmonyAfterCount=$($attrs.Count)"
  foreach ($a in $attrs) {
    foreach ($f in $a.GetType().GetFields('Public,NonPublic,Instance')) {
      $v = $f.GetValue($a)
      if ($v -is [System.Array]) { Write-Output "HarmonyAfter.$($f.Name)=$($v -join ',')" }
      else { Write-Output "HarmonyAfter.$($f.Name)=$v" }
    }
    # The ordering strings live inside the HarmonyMethod held in the
    # attribute's `info` field (after=System.String[] there); drill in
    # so the verifier can read the actual value, not the type name.
    try {
      $info = $a.GetType().GetField('info', 'Public,NonPublic,Instance').GetValue($a)
      if ($info -ne $null) {
        $aft = $info.GetType().GetField('after', 'Public,NonPublic,Instance').GetValue($info)
        if ($aft -is [System.Array]) { Write-Output "HarmonyAfter.after=$($aft -join ',')" }
        elseif ($aft -ne $null) { Write-Output "HarmonyAfter.after=$aft" }
      }
    } catch { Write-Output "HarmonyAfter.after=ERR" }
    foreach ($p in $a.GetType().GetProperties('Public,NonPublic,Instance')) {
      try { Write-Output "HarmonyAfter.$($p.Name)=$($p.GetValue($a))" } catch {}
    }
  }
  $m = $sp.GetMethod('Postfix', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "HasSpawnPostfix=$($m -ne $null)"
  if ($m -ne $null) { Write-Output "SpawnPostfixSig=$($m.ToString())" }
}
$sn = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.MatcenD3BotFix+SnapshotPrefabsPatch' })[0]
if ($sn -ne $null) {
  $m = $sn.GetMethod('Prefix', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "HasSnapshotPrefix=$($m -ne $null)"
  if ($m -ne $null) { Write-Output "SnapshotPrefixSig=$($m.ToString())" }
}
$ls = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.MatcenD3BotFix+LoadSidecarPatch2' })[0]
if ($ls -ne $null) {
  $m = $ls.GetMethod('Postfix', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "HasLoadSidecarPostfix=$($m -ne $null)"
  if ($m -ne $null) { Write-Output "LoadSidecarPostfixSig=$($m.ToString())" }
}

# --- V1 preservation: MatcenSkinFix + matcen lights (Rank 3) ---
$ms = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.MatcenSkinFix' })[0]
Write-Output "HasMatcenSkinFix=$($ms -ne $null)"
if ($ms -ne $null) {
  $m = $ms.GetMethod('DisableMatcenLights', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "HasDisableMatcenLights=$($m -ne $null)"
  $h = $ms.GetMethod('ShouldDisableMatcenLight', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "HasShouldDisableMatcenLight=$($h -ne $null)"
}
foreach ($tn in @('GameMod.MatcenSkinFix+SnapshotClonesPatch','GameMod.MatcenSkinFix+LoadSidecarPatch','GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch')) {
  $t = ($asm.GetTypes() | Where-Object { $_.FullName -eq $tn })[0]
  Write-Output "HasType[$tn]=$($t -ne $null)"
}

# --- Preservation tunables ---
$hp = $null
foreach ($t in $asm.GetTypes()) {
  $f = $t.GetField('kSwatterHp', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  if ($f -ne $null) { $hp = $f.GetRawConstantValue(); break }
}
Write-Output "kSwatterHp=$hp"
$fd = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.FireDamagePatch' })[0]
Write-Output "HasFireDamagePatch=$($fd -ne $null)"
if ($fd -ne $null) {
  foreach ($n in @('kFlamePropIndex','kDamageRadius','kDamageHeight','kDamagePerTick','kTickInterval')) {
    $f = $fd.GetField($n)
    if ($f -eq $null) { Write-Output "$n=MISSING" } else { Write-Output "$n=$($f.GetRawConstantValue())" }
  }
}

# --- DoorSkinFix exemption UNCHANGED (Rank 1A blocked; must be identical) ---
$ds = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.DoorSkinFix' })[0]
Write-Output "HasDoorSkinFix=$($ds -ne $null)"
if ($ds -ne $null) {
  $g = $ds.GetField('kGlowMaterialName', [System.Reflection.BindingFlags]'Public,NonPublic,Static')
  Write-Output "GlowMaterialName=$(if ($g -ne $null) { $g.GetRawConstantValue() } else { 'MISSING' })"
  Write-Output "HasDecideRenderer=$($ds.GetMethod('DecideRenderer', [System.Reflection.BindingFlags]'Public,NonPublic,Static') -ne $null)"
  Write-Output "HasShouldSkinGlowRenderer=$($ds.GetMethod('ShouldSkinGlowRenderer', [System.Reflection.BindingFlags]'Public,NonPublic,Static') -ne $null)"
  $asp = ($asm.GetTypes() | Where-Object { $_.FullName -eq 'GameMod.DoorSkinFix+ApplyDoorSkinsPatch' })[0]
  Write-Output "HasTrySkinGlowRenderer=$($asp -ne $null -and $asp.GetMethod('TrySkinGlowRenderer', [System.Reflection.BindingFlags]'Public,NonPublic,Static') -ne $null)"
}

# --- Other feature types still present ---
foreach ($tn in @('GameMod.DoorPropMirror','GameMod.BlackSteamDoubleRescanBehaviour','GameMod.BlackSteamDoubleManager','GameMod.RobotManager_ReadPresetData_SwatterHp')) {
  $t = ($asm.GetTypes() | Where-Object { $_.FullName -eq $tn })[0]
  Write-Output "HasType[$tn]=$($t -ne $null)"
}
