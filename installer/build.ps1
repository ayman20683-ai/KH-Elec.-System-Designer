# Builds the Revit add-in for every supported Revit version.
# Needs the .NET SDK 10 (it also builds .NET Framework 4.8 and .NET 8 targets).
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot '..\revit-addin\KH.Revit\KH.Revit.csproj'
foreach ($v in 'R24', 'R25', 'R26', 'R27') {
    Write-Host "== Building for Revit 20$($v.Substring(1)) ==" -ForegroundColor Cyan
    # Start clean so libraries we no longer use are not copied by the installer.
    $out = Join-Path (Split-Path $proj) "bin\Release $v"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet build $proj -c "Release $v" --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $v" }
}
# KH Clash Manager AI connector: built only for Revit versions where KH Clash Manager is installed
# on this PC (its DLLs are referenced from %APPDATA%\Autodesk\Revit\Addins\<year>\KH.ClashManager).
$conn = Join-Path $PSScriptRoot '..\clash-connector\KH.ClashManager.AiConnector\KH.ClashManager.AiConnector.csproj'
foreach ($v in 'R24', 'R25', 'R26', 'R27') {
    $year = "20$($v.Substring(1))"
    $cm = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year\KH.ClashManager\KH.ClashManager.Core.dll"
    if (-not (Test-Path $cm)) { Write-Host "-- KH Clash Manager not installed for Revit ${year}: connector skipped" -ForegroundColor DarkGray; continue }
    Write-Host "== Building KH Clash Manager AI connector for Revit $year ==" -ForegroundColor Cyan
    dotnet build $conn -c "Release $v" --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Connector build failed for $v" }
}
Write-Host "Done. Run installer\install.cmd to install." -ForegroundColor Green
