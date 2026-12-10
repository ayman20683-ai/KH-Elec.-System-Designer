# CI only: builds KH Clash Manager from its source archive to get the DLLs the AI connector is COMPILED against.
# Nothing from here is shipped: at run time the connector uses the KH Clash Manager installed on the user's PC.
# Output: <OutDir>\<year>\KH.ClashManager\*.dll   (pass <OutDir> to build.ps1 -ClashManagerRoot)
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\KH.ClashManager_source_0b66f34.zip'),
    [string]$OutDir = (Join-Path $PSScriptRoot '..\ci\clash-refs'),
    [string]$Work   = (Join-Path $PSScriptRoot '..\ci\clash-src')
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Source)) { Write-Warning "No KH Clash Manager source at ${Source}: connector skipped."; exit 0 }

# Revit API reference packages (reference assemblies only). 2025/2026 versions are the ones its Directory.Build.props expects.
$api = [ordered]@{ '2024' = '2024.3.60'; '2025' = '2025.4.60'; '2026' = '2026.0.4'; '2027' = '2027.4.0' }

if (Test-Path $Work) { Remove-Item $Work -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Work | Out-Null
Expand-Archive -Path $Source -DestinationPath $Work -Force
# Archives made on Windows can store "src\x\y" as flat names on some extractors: find the real root.
$props = Get-ChildItem $Work -Recurse -Filter 'Directory.Build.props' | Select-Object -First 1
if (-not $props) { throw 'Directory.Build.props not found in the KH Clash Manager source.' }
$root = $props.DirectoryName

# Download the packages into the normal NuGet cache with a throw-away project.
$dl = Join-Path $Work '_download'
New-Item -ItemType Directory -Force -Path $dl | Out-Null
# One item per package, all versions in it ("[a];[b]"): repeating the item keeps only the first version.
$versions = ($api.Values | ForEach-Object { "[$_]" }) -join ';'
$items = "<PackageDownload Include=`"Nice3point.Revit.Api.RevitAPI`" Version=`"$versions`" />`n" +
         "<PackageDownload Include=`"Nice3point.Revit.Api.RevitAPIUI`" Version=`"$versions`" />"
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
  <ItemGroup>
$items
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $dl 'download.csproj') -Encoding UTF8
dotnet restore (Join-Path $dl 'download.csproj') --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Could not download the Revit API reference packages.' }
$cache = (dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
$cache = $cache.Trim()

$launcher = Join-Path $root 'src\KH.ClashManager.Revit2022.Launcher\KH.ClashManager.Revit2022.Launcher.csproj'
$names = 'KH.ClashManager.Core', 'KH.ClashManager.Import', 'KH.ClashManager.UI', 'KH.ClashManager.Revit2022', 'KH.ClashManager.Revit2022.UI'
foreach ($year in $api.Keys) {
    $v = $api[$year]
    $apiDll = Get-ChildItem (Join-Path $cache "nice3point.revit.api.revitapi\$v\ref") -Recurse -Filter 'RevitAPI.dll' | Select-Object -First 1
    $uiDll  = Get-ChildItem (Join-Path $cache "nice3point.revit.api.revitapiui\$v\ref") -Recurse -Filter 'RevitAPIUI.dll' | Select-Object -First 1
    Write-Host "== KH Clash Manager (reference build) for Revit $year" -ForegroundColor Cyan
    # Environment variables, not -p: (a -p value ending in "\" breaks command-line quoting).
    $env:RevitApiDir = $apiDll.DirectoryName + '\'
    $env:RevitApiUiDir = $uiDll.DirectoryName + '\'
    dotnet build $launcher -c Release -p:RevitVersion=$year --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "KH Clash Manager reference build failed for Revit $year" }
    $bin = if ($year -eq '2022') { Join-Path $root 'out\bin' } else { Join-Path $root "out\r$year\bin" }
    $dest = Join-Path $OutDir "$year\KH.ClashManager"
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    foreach ($n in $names) {
        $f = Get-ChildItem (Join-Path $bin $n) -Recurse -Filter "$n.dll" | Select-Object -First 1
        if (-not $f) { throw "$n.dll not built for Revit $year" }
        Copy-Item $f.FullName $dest -Force
    }
}
Remove-Item Env:\RevitApiDir, Env:\RevitApiUiDir -ErrorAction SilentlyContinue
Write-Host "Reference DLLs: $OutDir" -ForegroundColor Green
