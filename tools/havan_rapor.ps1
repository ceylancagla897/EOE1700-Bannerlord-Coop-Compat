# Havan atis ozeti. PowerShell 5.1.
# Ornek: powershell -File .\tools\havan_rapor.ps1 -Log "$env:USERPROFILE\Downloads\rgl_log_1234.txt"
param(
    [string]$Log
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($Log)) {
    $dir = "C:\ProgramData\Mount and Blade II Bannerlord\logs"
    $newest = Get-ChildItem -LiteralPath $dir -Filter "rgl_log_[0-9]*.txt" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if ($null -eq $newest) { throw "Log bulunamadi: $dir\rgl_log_[0-9]*.txt" }
    $Log = $newest.FullName
}

if (-not (Test-Path -LiteralPath $Log)) { throw "Log yok: $Log" }

Write-Host "Log: $Log"
$lines = @(Get-Content -LiteralPath $Log)

$loaded = @($lines | Where-Object { $_ -match "loaded \(v" })
if ($loaded.Count -gt 0) { Write-Host "loaded: $($loaded[0].Trim())" } else { Write-Host "loaded: (yok)" }

$fc = @($lines | Where-Object { $_ -match "havan fire control:" })
if ($fc.Count -gt 0) {
    foreach ($x in $fc) { Write-Host "havan fire control: $($x.Trim())" }
} else {
    Write-Host "havan fire control: (yok)"
}

$needles = @(
    "havan target:",
    "havan fire:",
    "havan land:",
    "havan no target:",
    "havan state:",
    "HIT SOMETHING EN ROUTE",
    "havan fire control error",
    "havan tracking error"
)
Write-Host ""
Write-Host "Sayim:"
foreach ($n in $needles) {
    $c = @($lines | Where-Object { $_.Contains($n) }).Count
    Write-Host ("  {0} = {1}" -f $n, $c)
}

$downs = New-Object System.Collections.Generic.List[double]
$lngs = New-Object System.Collections.Generic.List[double]
$sides = New-Object System.Collections.Generic.List[double]

Write-Host ""
Write-Host "havan land:"
foreach ($line in $lines) {
    if (-not $line.Contains("havan land:")) { continue }
    $missile = "?"
    $target = "?"
    $down = $null
    $lng = $null
    $side = $null
    $fromT = $null
    if ($line -match "missile=(\d+)") { $missile = $Matches[1] }
    if ($line -match "target=(.+?) pos=\(") { $target = $Matches[1] }
    if ($line -match "down=(-?\d+)") { $down = [double]$Matches[1]; $downs.Add($down) }
    if ($line -match "long/short\s+([+-]?[0-9]+(?:[.,][0-9]+)?)") {
        $lng = [double]($Matches[1] -replace ",", ".")
        $lngs.Add([Math]::Abs($lng))
    }
    if ($line -match "sideways\s+([+-]?[0-9]+(?:[.,][0-9]+)?)") {
        $side = [double]($Matches[1] -replace ",", ".")
        $sides.Add([Math]::Abs($side))
    }
    if ($line -match "([+-]?[0-9]+(?:[.,][0-9]+)?)\s+m from target") {
        $fromT = ($Matches[1] -replace ",", ".")
    }
    $downTxt = if ($null -eq $down) { "?" } else { $down }
    $lngTxt = if ($null -eq $lng) { "?" } else { $lng }
    $sideTxt = if ($null -eq $side) { "?" } else { $side }
    $fromTxt = if ($null -eq $fromT) { "?" } else { $fromT }
    Write-Host ("  missile={0} target={1} down={2} long/short={3} sideways={4} fromTarget={5} m" -f $missile, $target, $downTxt, $lngTxt, $sideTxt, $fromTxt)
}

function Avg([System.Collections.Generic.List[double]]$xs) {
    if ($xs.Count -eq 0) { return $null }
    $s = 0.0
    foreach ($v in $xs) { $s += $v }
    return $s / $xs.Count
}

$sumDown = 0.0
foreach ($v in $downs) { $sumDown += $v }
$avgLng = Avg $lngs
$avgSide = Avg $sides
$avgLngTxt = if ($null -eq $avgLng) { "(yok)" } else { "{0:F1}" -f $avgLng }
$avgSideTxt = if ($null -eq $avgSide) { "(yok)" } else { "{0:F1}" -f $avgSide }

Write-Host ""
Write-Host ("Toplam down= {0}" -f $sumDown)
Write-Host ("Ortalama |long/short| = {0}" -f $avgLngTxt)
Write-Host ("Ortalama |sideways| = {0}" -f $avgSideTxt)

Write-Host ""
Write-Host "havan fire:"
foreach ($line in $lines) {
    if (-not $line.Contains("havan fire:")) { continue }
    $missile = "?"
    $intended = "?"
    $actual = "?"
    $yaw = "?"
    if ($line -match "missile=(\d+)") { $missile = $Matches[1] }
    if ($line -match "intended elev\s+([+-]?[0-9]+(?:[.,][0-9]+)?)") { $intended = $Matches[1] }
    if ($line -match "ACTUAL elev\s+([+-]?[0-9]+(?:[.,][0-9]+)?)") { $actual = $Matches[1] }
    if ($line -match "yawErr\s+([+-]?[0-9]+(?:[.,][0-9]+)?)") { $yaw = $Matches[1] }
    Write-Host ("  missile={0} intended elev={1} ACTUAL elev={2} yawErr={3}" -f $missile, $intended, $actual, $yaw)
}
