$Cx = 0, 1, -1, 0, 0, 0, 0, 1, -1, 1, -1, 1, -1, 1, -1, 0, 0, 0, 0
$Cy = 0, 0, 0, 1, -1, 0, 0, 1, -1, -1, 1, 0, 0, 0, 0, 1, -1, 1, -1
$Cz = 0, 0, 0, 0, 0, 1, -1, 0, 0, 0, 0, 1, -1, -1, 1, 1, -1, -1, 1
function Find($x, $y, $z) { for ($p = 0; $p -lt 19; $p++) { if ($Cx[$p] -eq $x -and $Cy[$p] -eq $y -and $Cz[$p] -eq $z) { return $p } } throw "no" }
$opp = @(); $mirY = @(); $mirZ = @(); $w = @()
for ($q = 0; $q -lt 19; $q++) {
  $opp += Find (-$Cx[$q]) (-$Cy[$q]) (-$Cz[$q])
  $mirY += Find $Cx[$q] (-$Cy[$q]) $Cz[$q]
  $mirZ += Find $Cx[$q] $Cy[$q] (-$Cz[$q])
  $s = [Math]::Abs($Cx[$q]) + [Math]::Abs($Cy[$q]) + [Math]::Abs($Cz[$q])
  $w += $(if ($s -eq 0) { '0.33333334f' } elseif ($s -eq 1) { '0.055555556f' } else { '0.027777778f' })
}
$I = '        '
function Sum($coef) {
  $parts = @()
  for ($q = 0; $q -lt 19; $q++) { $c = & $coef $q; if ($c -eq 1) { $parts += "f$q" } elseif ($c -eq -1) { $parts += "-f$q" } }
  ($parts -join ' + ') -replace '\+ -', '- '
}
function NeqSum($coef) {
  $parts = @()
  for ($q = 0; $q -lt 19; $q++) { $c = & $coef $q; if ($c -eq 1) { $parts += "n$q" } elseif ($c -eq -1) { $parts += "-n$q" } }
  ($parts -join ' + ') -replace '\+ -', '- '
}
$out = @{}
$out.Inlet = (0..18 | ForEach-Object { "$I    G($_, id, Eq($($w[$_]), $($Cx[$_]), $($Cy[$_]), $($Cz[$_]), 1.0f, u, 0.0f, 0.0f));" }) -join "`n"
$out.Init = (0..18 | ForEach-Object { "$I    G($_, id, Eq($($w[$_]), $($Cx[$_]), $($Cy[$_]), $($Cz[$_]), 1.0f, u, 0.0f, uz));" }) -join "`n"
$out.Pull = (0..18 | ForEach-Object { "${I}float f$_ = Pull($_, $($Cx[$_]), $($Cy[$_]), $($Cz[$_]), $($opp[$_]), $($mirY[$_]), $($mirZ[$_]), $($w[$_]), i, j, k, id);" }) -join "`n"
$out.Rho = "${I}float rho = " + ((0..18 | ForEach-Object { "f$_" }) -join ' + ') + ";"
$out.Mx = "${I}float mx = " + (Sum { param($q) $Cx[$q] }) + ";"
$out.My = "${I}float my = " + (Sum { param($q) $Cy[$q] }) + ";"
$out.Mz = "${I}float mz = " + (Sum { param($q) $Cz[$q] }) + ";"
$out.Outlet = (0..18 | ForEach-Object { "$I    G($_, id, Eq($($w[$_]), $($Cx[$_]), $($Cy[$_]), $($Cz[$_]), 1.0f, ux, uy, uz));" }) -join "`n"
$out.Neq = (0..18 | ForEach-Object { "${I}float n$_ = f$_ - Eq($($w[$_]), $($Cx[$_]), $($Cy[$_]), $($Cz[$_]), rho, ux, uy, uz);" }) -join "`n"
$out.Pxx = "${I}float pxx = " + (NeqSum { param($q) [Math]::Abs($Cx[$q]) }) + ";"
$out.Pyy = "${I}float pyy = " + (NeqSum { param($q) [Math]::Abs($Cy[$q]) }) + ";"
$out.Pzz = "${I}float pzz = " + (NeqSum { param($q) [Math]::Abs($Cz[$q]) }) + ";"
$out.Pxy = "${I}float pxy = " + (NeqSum { param($q) $Cx[$q] * $Cy[$q] }) + ";"
$out.Pxz = "${I}float pxz = " + (NeqSum { param($q) $Cx[$q] * $Cz[$q] }) + ";"
$out.Pyz = "${I}float pyz = " + (NeqSum { param($q) $Cy[$q] * $Cz[$q] }) + ";"
$out.Write = (0..18 | ForEach-Object { "$I    G($_, id, f$_ - omega * n$_);" }) -join "`n"
# c·(a, b, c) для напрямку q як текст без нульових доданків
function Dot($q, $a, $b, $c) {
  $parts = @()
  foreach ($pair in @(@($Cx[$q], $a), @($Cy[$q], $b), @($Cz[$q], $c))) {
    if ($pair[0] -eq 1) { $parts += "+ $($pair[1])" } elseif ($pair[0] -eq -1) { $parts += "- $($pair[1])" }
  }
  if ($parts.Count -eq 0) { return '0.0f' }
  $s = ($parts -join ' ')
  if ($s.StartsWith('+ ')) { $s = $s.Substring(2) } else { $s = '-' + $s.Substring(2) }
  "($s)"
}
# джерело Гуо: (1 − ω/2)·w·[3(c·F − u·F) + 9(c·u)(c·F)]
# (маркер не починається з «Write», бо заміна йде простим пошуком підрядка)
$out.ForcedWrite = (0..18 | ForEach-Object {
  $cf = Dot $_ 'bfx' 'bfy' 'bfz'; $cu = Dot $_ 'ux' 'uy' 'uz'
  "$I    G($_, id, f$_ - omega * n$_ + sf * $($w[$_]) * (3.0f * ($cf - uf) + 9.0f * $cu * $cf));"
}) -join "`n"
$out.ReadAll = (0..18 | ForEach-Object { "${I}float f$_ = F($_, id);" }) -join "`n"
$force = @()
for ($q = 1; $q -lt 19; $q++) {
  $o = $opp[$q]
  $force += "${I}if (SolidAt(i - ($($Cx[$q])), j - ($($Cy[$q])), k - ($($Cz[$q])))) { float v = 2.0f * F($o, id); fx += v * ($($Cx[$o])); fy += v * ($($Cy[$o])); fz += v * ($($Cz[$o])); }"
}
$out.Force = $force -join "`n"
$tpl = Get-Content (Join-Path $PSScriptRoot 'shaders_template.cs.txt') -Raw -Encoding utf8
foreach ($k in $out.Keys) { $tpl = $tpl.Replace("//@$k", $out[$k]) }
$tpl | Set-Content $args[0] -Encoding utf8
"opp=$($opp -join ',')"; "mirY=$($mirY -join ',')"; "mirZ=$($mirZ -join ',')"

