# Builds the Revit add-in for every supported Revit version.
# Needs the .NET SDK 10 (it also builds .NET Framework 4.8 and .NET 8 targets).
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
# -ClashManagerRoot: folder holding <year>\KH.ClashManager\*.dll (default: the installed KH Clash Manager).
param([string]$ClashManagerRoot = (Join-Path $env:APPDATA 'Autodesk\Revit\Addins'))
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
    $cmDir = Join-Path $ClashManagerRoot "$year\KH.ClashManager\"
    if (-not (Test-Path (Join-Path $cmDir 'KH.ClashManager.Core.dll'))) { Write-Host "-- KH Clash Manager not installed for Revit ${year}: connector skipped" -ForegroundColor DarkGray; continue }
    Write-Host "== Building KH Clash Manager AI connector for Revit $year ==" -ForegroundColor Cyan
    $out = Join-Path (Split-Path $conn) "bin\Release $v"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    # Passed as an environment variable (MSBuild reads it as a property): a "-p:" argument
    # ending in a backslash breaks Windows command-line quoting when the path has spaces.
    $env:ClashManagerDir = $cmDir
    dotnet build $conn -c "Release $v" --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Connector build failed for $v" }
}
Remove-Item Env:\ClashManagerDir -ErrorAction SilentlyContinue
Write-Host "Done. Run installer\install.cmd to install." -ForegroundColor Green
