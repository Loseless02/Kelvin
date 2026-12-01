# Builds Kelvin, runs the self-test and copies the exe to .\dist
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

dotnet build src/Kelvin -c Release -nologo
if ($LASTEXITCODE) { exit $LASTEXITCODE }

$report = Join-Path $env:TEMP 'kelvin-selftest.txt'
$p = Start-Process src/Kelvin/bin/Release/Kelvin.exe -ArgumentList '--selftest', "`"$report`"" -PassThru -Wait
Get-Content $report
# On machines without the ASUS driver or an NVIDIA card some checks fail by design; CI only needs the build.
if ($p.ExitCode -ne 0 -and -not $env:CI) { Write-Warning "Self-test reported $($p.ExitCode) failure(s)" }

New-Item -ItemType Directory -Force dist | Out-Null
Copy-Item src/Kelvin/bin/Release/Kelvin.exe dist/Kelvin.exe -Force
$hash = (Get-FileHash dist/Kelvin.exe -Algorithm SHA256).Hash
Write-Host "`ndist\Kelvin.exe  $((Get-Item dist/Kelvin.exe).Length) bytes  SHA256 $hash"
