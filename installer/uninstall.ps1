# Removes KH Elec. for the current user. Your My Tools buttons and exports are kept.
$ErrorActionPreference = 'Continue'
$Utf8 = New-Object System.Text.UTF8Encoding $false
foreach ($year in 2024..2027) {
    Remove-Item (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year\KH.Revit.addin") -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year\KH.ClashManager.AiConnector.addin") -ErrorAction SilentlyContinue
}
Remove-Item (Join-Path $env:LOCALAPPDATA 'KH-Elec\app') -Recurse -Force -ErrorAction SilentlyContinue

$configs = @(Join-Path $env:APPDATA 'Claude\claude_desktop_config.json')
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages') -Directory -Filter 'Claude_*' -ErrorAction SilentlyContinue |
    ForEach-Object { $configs += Join-Path $_.FullName 'LocalCache\Roaming\Claude\claude_desktop_config.json' }
foreach ($c in $configs) {
    if (-not (Test-Path $c)) { continue }
    $config = Get-Content $c -Raw | ConvertFrom-Json
    if ($config.mcpServers -and ($config.mcpServers.PSObject.Properties.Name -contains 'kh-elec')) {
        $config.mcpServers.PSObject.Properties.Remove('kh-elec')
        [IO.File]::WriteAllText($c, ($config | ConvertTo-Json -Depth 20), $Utf8)
    }
}
if (Get-Command claude -ErrorAction SilentlyContinue) { claude mcp remove --scope user kh-elec 2>$null | Out-Null }
Write-Host 'KH Elec. removed (KH Clash Manager itself was not touched). (My Tools and exports were kept in %LOCALAPPDATA%\KH-Elec and Documents\KH-Elec.)'
