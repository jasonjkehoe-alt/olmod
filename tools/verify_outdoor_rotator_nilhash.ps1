$ErrorActionPreference = 'Stop'
$dll = $args[0]
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed'
Get-ChildItem $managed -Filter *.dll | ForEach-Object {
  try { [void][System.Reflection.Assembly]::LoadFrom($_.FullName) } catch {}
}
[void][System.Reflection.Assembly]::LoadFrom($dll)
$asm = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -eq $dll }
$mod = $asm.GetModules()[0]

# Opcode tables from .NET's own OpCodes (authoritative).
$Op1Name = @{}; $Op1Size = @{}; $Op1Kind = @{}
$Op2Name = @{}; $Op2Size = @{}; $Op2Kind = @{}
foreach ($f in [System.Reflection.Emit.OpCodes].GetFields('Public,Static')) {
  $oc = $f.GetValue($null)
  # OpCode.Value is Int16: two-byte opcodes (0xFE..) come out negative; reinterpret unsigned.
  $v = [int]$oc.Value
  if ($v -lt 0) { $v += 65536 }
  $name = $oc.Name
  $ot = $oc.OperandType.ToString()
  $size = 0; $kind = 'none'
  switch ($ot) {
    'ShortInlineI' { $size = 1; $kind = 'i1' }
    'InlineI' { $size = 4; $kind = 'i4' }
    'InlineI8' { $size = 8; $kind = 'i8' }
    'ShortInlineR' { $size = 4; $kind = 'r4' }
    'InlineR' { $size = 8; $kind = 'r8' }
    'ShortInlineBrTarget' { $size = 1; $kind = 'brs' }
    'InlineBrTarget' { $size = 4; $kind = 'br' }
    'InlineSwitch' { $size = 4; $kind = 'switch' }
    'InlineString' { $size = 4; $kind = 'tok' }
    'InlineMethod' { $size = 4; $kind = 'tok' }
    'InlineField' { $size = 4; $kind = 'tok' }
    'InlineType' { $size = 4; $kind = 'tok' }
    'InlineTok' { $size = 4; $kind = 'tok' }
    'InlineSig' { $size = 4; $kind = 'tok' }
    'ShortInlineVar' { $size = 1; $kind = 'u1' }
    'InlineVar' { $size = 2; $kind = 'u2' }
    default { $size = 0; $kind = 'none' }
  }
  if ($v -ge 0xFE00) {
    $b = $v - 0xFE00
    $Op2Name[[int]$b] = $name; $Op2Size[[int]$b] = $size; $Op2Kind[[int]$b] = $kind
  } elseif ($v -lt 0x100) {
    $Op1Name[[int]$v] = $name; $Op1Size[[int]$v] = $size; $Op1Kind[[int]$v] = $kind
  }
}

function Resolve-Token($tok, $mi) {
  try {
    $m = $mod.ResolveMember($tok, $mi.DeclaringType.GetGenericArguments(), $mi.GetGenericArguments())
    if ($m -ne $null) { return $m.ToString() }
  } catch {}
  try {
    $m = $mod.ResolveMember($tok)
    if ($m -ne $null) { return $m.ToString() }
  } catch {}
  try {
    $s = $mod.ResolveString($tok)
    return "STR[$s]"
  } catch {}
  try {
    $t = $mod.ResolveType($tok)
    if ($t -ne $null) { return $t.ToString() }
  } catch {}
  return "TOK[0x$($tok.ToString('X8'))]"
}

function Normalized-Text($mi) {
  $body = $null
  try { $body = $mi.GetMethodBody() } catch { return '' }
  if ($body -eq $null) { return '' }
  $il = $body.GetILAsByteArray()
  if ($il -eq $null) { return '' }
  $sb = New-Object System.Text.StringBuilder
  $i = 0
  while ($i -lt $il.Length) {
    $op = [int]$il[$i]; $i++
    $name = ''; $size = 0; $kind = 'none'
    if ($op -eq 0xFE) {
      if ($i -ge $il.Length) { [void]$sb.Append('TRUNC-FE;'); break }
      $op2 = [int]$il[$i]; $i++
      $name = 'FE.' + $Op2Name[$op2]
      $size = $Op2Size[$op2]; $kind = $Op2Kind[$op2]
      if ($null -eq $name -or $name -eq 'FE.') { $name = "FE.?$($op2.ToString('X2'))" }
      if ($null -eq $size) { $size = 0; $kind = 'none' }
    } else {
      $name = $Op1Name[$op]
      $size = $Op1Size[$op]; $kind = $Op1Kind[$op]
      if ($null -eq $name) { $name = "?$($op.ToString('X2'))" }
      if ($null -eq $size) { $size = 0; $kind = 'none' }
    }
    $operand = ''
    if ($size -gt 0) {
      if ($i + $size -gt $il.Length) { [void]$sb.Append($name).Append(':TRUNC;'); break }
      $raw = $il[$i..($i+$size-1)]
      if ($kind -eq 'tok') {
        $tok = [System.BitConverter]::ToInt32($raw, 0)
        $operand = Resolve-Token $tok $mi
      } elseif ($kind -eq 'r4') { $operand = [System.BitConverter]::ToSingle($raw, 0).ToString('R') }
      elseif ($kind -eq 'i8') { $operand = [System.BitConverter]::ToInt64($raw, 0).ToString() }
      elseif ($kind -eq 'r8') { $operand = [System.BitConverter]::ToDouble($raw, 0).ToString('R') }
      elseif ($kind -eq 'i4') { $operand = [System.BitConverter]::ToInt32($raw, 0).ToString() }
      elseif ($kind -eq 'i1') { $v = [int]$raw[0]; if ($v -gt 127) { $v -= 256 }; $operand = $v.ToString() }
      elseif ($kind -eq 'u1') { $operand = $raw[0].ToString() }
      elseif ($kind -eq 'u2') { $operand = [System.BitConverter]::ToUInt16($raw, 0).ToString() }
      elseif ($kind -eq 'br') { $operand = [System.BitConverter]::ToInt32($raw, 0).ToString() }
      elseif ($kind -eq 'brs') { $v = [int]$raw[0]; if ($v -gt 127) { $v -= 256 }; $operand = $v.ToString() }
      elseif ($kind -eq 'switch') {
        $n = [System.BitConverter]::ToInt32($raw, 0)
        if ($n -lt 0 -or $n -gt 10000 -or ($i + 4 + 4*$n) -gt $il.Length) {
          $operand = "BAD-SWITCH n=$n"; $size = 4
        } else {
          $targets = @()
          for ($k = 0; $k -lt $n; $k++) { $targets += [System.BitConverter]::ToInt32($il, $i+4+$k*4).ToString() }
          $operand = "n=$n[" + ($targets -join ',') + "]"
          $size = 4 + 4*$n
        }
      }
      $i += $size
    }
    [void]$sb.Append($name).Append(':').Append($operand).Append(';')
  }
  return $sb.ToString()
}

function Normalized-Hash($mi) {
  $text = Normalized-Text $mi
  if ($text -eq '') { return '' }
  $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
  $sha = [System.Security.Cryptography.SHA256]::Create()
  return [System.BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')
}

try { $types = $asm.GetTypes() } catch [System.Reflection.ReflectionTypeLoadException] { $types = $_.Exception.Types | Where-Object { $_ -ne $null } }
$dumpFilter = $null
if ($args.Count -ge 2) { $dumpFilter = $args[1] }
foreach ($t in $types | Sort-Object FullName) {
  foreach ($m in $t.GetMethods([System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance,DeclaredOnly') | Sort-Object Name) {
    $sig = ''
    try { $sig = $m.ToString() } catch {}
    if ($dumpFilter -ne $null) {
      $key = "$($t.FullName)::$($m.Name)"
      if ($key -like "*$dumpFilter*") {
        Write-Output "== $key [$sig]"
        Write-Output (Normalized-Text $m)
      }
      continue
    }
    $h = Normalized-Hash $m
    Write-Output "$($t.FullName)::$($m.Name) [$sig] nil=$h"
  }
  foreach ($c in $t.GetConstructors([System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance,DeclaredOnly') | Sort-Object Name) {
    $sig = ''
    try { $sig = $c.ToString() } catch {}
    if ($dumpFilter -ne $null) {
      $key = "$($t.FullName)::$($c.Name)"
      if ($key -like "*$dumpFilter*") {
        Write-Output "== $key [$sig]"
        Write-Output (Normalized-Text $c)
      }
      continue
    }
    $h = Normalized-Hash $c
    Write-Output "$($t.FullName)::$($c.Name) [$sig] nil=$h"
  }
}
