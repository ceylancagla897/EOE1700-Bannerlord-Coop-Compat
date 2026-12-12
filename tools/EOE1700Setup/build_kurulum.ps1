# Rebuilds EOE1700_Coop_Kurulum.exe and copies it to the Desktop.
# Usage (from the workspace root, in PowerShell):  .\tools\EOE1700Setup\build_kurulum.ps1
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $here "EOE1700Setup.csproj"
$out  = Join-Path $here "publish"

# 1) The embedded client zip named in the csproj must exist
[xml]$x = Get-Content $proj
$zips = $x.Project.ItemGroup.EmbeddedResource | ForEach-Object { $_.Include } | Where-Object { $_ }
foreach ($z in $zips) {
    $p = Join-Path $here $z
    if (-not (Test-Path $p)) { throw "Missing embedded package: $p" }
    Write-Host "OK package: $z"
}

# 2) Publish
dotnet publish $proj -c Release -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# 3) Copy to the Desktop (keep the previous exe as a backup)
$exe = Join-Path $out "EOE1700_Coop_Kurulum.exe"
$desk = [Environment]::GetFolderPath("Desktop")
$dst = Join-Path $desk "EOE1700_Coop_Kurulum.exe"
if (Test-Path $dst) { Copy-Item $dst ($dst + ".onceki_yedek") -Force }
Copy-Item $exe $dst -Force
$ver = (Get-Item $dst).VersionInfo.ProductVersion
$hash = (Get-FileHash $dst -Algorithm SHA256).Hash
Write-Host "Kurulum.exe -> $dst"
Write-Host "Version: $ver"
Write-Host "SHA256:  $hash"
