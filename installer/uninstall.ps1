# Removes KH Elec. for the current user. Your My Tools buttons and exports are kept.
$ErrorActionPreference = 'Continue'
foreach ($year in 2024..2027) {
    Remove-Item (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year\KH.Revit.addin") -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year\KH.ClashManager.AiConnector.addin") -ErrorAction SilentlyContinue
}
Remove-Item (Join-Path $env:LOCALAPPDATA 'KH-Elec\app') -Recurse -Force -ErrorAction SilentlyContinue

& (Join-Path $PSScriptRoot 'register-clients.ps1') -Remove
Write-Host 'KH Elec. removed (KH Clash Manager itself was not touched). (My Tools and exports were kept in %LOCALAPPDATA%\KH-Elec and Documents\KH-Elec.)'
