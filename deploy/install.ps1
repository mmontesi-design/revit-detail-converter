# Installs Detail Converter for the current Windows user.
# Usage (from the unzipped package folder):  right-click install.ps1 > "Run with PowerShell"
# or:  powershell -ExecutionPolicy Bypass -File install.ps1
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$installed = @()
foreach ($version in @("2026", "2027")) {
    $source = Join-Path $here $version
    if (-not (Test-Path $source)) { continue }
    $addins = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$version"
    New-Item -ItemType Directory -Force -Path $addins | Out-Null
    $target = Join-Path $addins "DetailConverter"
    if (Test-Path $target) { Remove-Item -Recurse -Force $target }
    Copy-Item -Recurse -Force (Join-Path $source "DetailConverter") $target
    Copy-Item -Force (Join-Path $source "DetailConverter.addin") $addins
    # Files downloaded from the internet are blocked by Windows; unblock them so Revit can load them.
    Get-ChildItem -Recurse $target | Unblock-File
    Unblock-File (Join-Path $addins "DetailConverter.addin")
    $installed += $version
}
if ($installed.Count -eq 0) { Write-Host "Nothing to install: no 2026 or 2027 folder next to this script." }
else { Write-Host "Detail Converter installed for Revit $($installed -join ', '). Restart Revit." }
Read-Host "Press Enter to close"
