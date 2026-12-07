# Builds the Revit add-in for every supported Revit version.
# Needs the .NET SDK 10 (it also builds .NET Framework 4.8 and .NET 8 targets).
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot '..\revit-addin\KH.Revit\KH.Revit.csproj'
foreach ($v in 'R24', 'R25', 'R26', 'R27') {
    Write-Host "== Building for Revit 20$($v.Substring(1)) ==" -ForegroundColor Cyan
    dotnet build $proj -c "Release $v" --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $v" }
}
Write-Host "Done. Run installer\install.cmd to install." -ForegroundColor Green
