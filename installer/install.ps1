# KH Elec. installer - for the current Windows user only, no administrator rights.
#   1. Copies the Revit add-in for every Revit version found and registers it.
#   2. Installs the MCP server in its own Python environment.
#   3. Connects it to Claude Desktop (and Claude Code if present) automatically.
# Run with install.cmd, or:  powershell -ExecutionPolicy Bypass -File install.ps1
param(
    [string]$AddinBuild = (Join-Path $PSScriptRoot '..\revit-addin\KH.Revit\bin'),
    [string]$McpSource  = (Join-Path $PSScriptRoot '..\mcp-server'),
    [string]$ClashBuild = (Join-Path $PSScriptRoot '..\clash-connector\KH.ClashManager.AiConnector\bin')
)
$ErrorActionPreference = 'Stop'
$Utf8 = New-Object System.Text.UTF8Encoding $false
$AppDir = Join-Path $env:LOCALAPPDATA 'KH-Elec\app'
New-Item -ItemType Directory -Force -Path $AppDir | Out-Null
function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }

# ---------------------------------------------------------------- Revit add-in
Step 'Revit add-in'
$installedAny = $false
foreach ($pair in @(@('2024','R24'), @('2025','R25'), @('2026','R26'), @('2027','R27'))) {
    $year = $pair[0]; $cfg = $pair[1]
    $revitFound = (Test-Path "C:\Program Files\Autodesk\Revit $year\Revit.exe") -or
                  (Test-Path (Join-Path $env:ProgramData "Autodesk\Revit\Addins\$year"))
    if (-not $revitFound) { continue }
    $built = Join-Path $AddinBuild "Release $cfg"
    if (-not (Test-Path (Join-Path $built 'KH.Revit.dll'))) {
        Write-Warning "Revit $year found, but no build in '$built'. Run build.ps1 first."
        continue
    }
    $target = Join-Path $AppDir "Revit$year"
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    Copy-Item $built $target -Recurse
    Get-ChildItem $target -Recurse | Unblock-File

    $addinDir = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year"
    New-Item -ItemType Directory -Force -Path $addinDir | Out-Null
    $manifest = Get-Content (Join-Path $PSScriptRoot '..\revit-addin\KH.Revit\KH.Revit.addin') -Raw
    $manifest = $manifest.Replace('__ASSEMBLY_PATH__', (Join-Path $target 'KH.Revit.dll'))
    [IO.File]::WriteAllText((Join-Path $addinDir 'KH.Revit.addin'), $manifest, $Utf8)
    Write-Host "  Revit $year  ->  $target"
    $installedAny = $true

    # KH Clash Manager AI connector: only when KH Clash Manager is installed for this Revit.
    # It lives in our own folder; KH Clash Manager's files are never touched.
    $connManifest = Join-Path $addinDir 'KH.ClashManager.AiConnector.addin'
    $clashInstalled = Test-Path (Join-Path $addinDir 'KH.ClashManager\KH.ClashManager.Core.dll')
    $connBuilt = Join-Path $ClashBuild "Release $cfg"
    if ($clashInstalled -and (Test-Path (Join-Path $connBuilt 'KH.ClashManager.AiConnector.dll'))) {
        $connTarget = Join-Path $target 'clash'
        New-Item -ItemType Directory -Force -Path $connTarget | Out-Null
        Get-ChildItem $connBuilt -File | Where-Object { $_.Name -like 'KH.ClashManager.AiConnector.*' } |
            Copy-Item -Destination $connTarget -Force
        Get-ChildItem $connTarget | Unblock-File
        $m = Get-Content (Join-Path $PSScriptRoot '..\clash-connector\KH.ClashManager.AiConnector\KH.ClashManager.AiConnector.addin') -Raw
        $m = $m.Replace('__ASSEMBLY_PATH__', (Join-Path $connTarget 'KH.ClashManager.AiConnector.dll'))
        [IO.File]::WriteAllText($connManifest, $m, $Utf8)
        Write-Host "  Revit $year  ->  KH Clash Manager connected to the AI"
    } else {
        Remove-Item $connManifest -ErrorAction SilentlyContinue
        if ($clashInstalled) { Write-Warning "KH Clash Manager found for Revit $year, but the connector is not built. Run build.ps1 on this PC." }
    }
}
if (-not $installedAny) { Write-Warning 'No Revit add-in was installed (no Revit 2024-2027 found, or no build).' }

# ---------------------------------------------------------------- MCP server
Step 'MCP server (Python)'
$python = $null
foreach ($cand in @('py -3', 'python')) {
    try {
        $v = & ([scriptblock]::Create("$cand -c `"import sys;print(sys.version_info>=(3,10))`"")) 2>$null
        if ($v -eq 'True') { $python = $cand; break }
    } catch { }
}
if (-not $python) { throw 'Python 3.10 or newer is required: https://www.python.org/downloads/ (tick "Add to PATH").' }

$venv = Join-Path $AppDir 'mcp\.venv'
if (-not (Test-Path (Join-Path $venv 'Scripts\python.exe'))) {
    & ([scriptblock]::Create("$python -m venv `"$venv`""))
}
$vpy = Join-Path $venv 'Scripts\python.exe'
# Claude Desktop / Claude Code keep the server running, and Windows cannot replace a running .exe:
# stop only OUR server's processes (from this venv); Claude starts it again after it is restarted.
$running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -like "$venv\*" })
if ($running.Count -gt 0) {
    Write-Host "  Stopping the running KH Elec. MCP server ($($running.Count) process(es)) so it can be updated..."
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}
& $vpy -m pip install --quiet --upgrade pip
& $vpy -m pip install --quiet --upgrade "$McpSource"
if ($LASTEXITCODE -ne 0) { throw 'pip install failed. If a file is "used by another process", quit Claude Desktop and Claude Code, then run install.cmd again.' }
$server = Join-Path $venv 'Scripts\kh-elec-mcp.exe'
Write-Host "  $server"

# ---------------------------------------------------------------- AI clients
Step 'Connecting AI assistants'
function Register-Claude-Desktop($configPath) {
    $dir = Split-Path $configPath
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $config = [pscustomobject]@{}
    if (Test-Path $configPath) {
        Copy-Item $configPath "$configPath.bak" -Force
        $raw = Get-Content $configPath -Raw
        if ($raw.Trim()) { $config = $raw | ConvertFrom-Json }
    }
    if (-not ($config.PSObject.Properties.Name -contains 'mcpServers')) {
        $config | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{})
    }
    $entry = [pscustomobject]@{ command = $server; args = @() }
    if ($config.mcpServers.PSObject.Properties.Name -contains 'kh-elec') {
        $config.mcpServers.'kh-elec' = $entry
    } else {
        $config.mcpServers | Add-Member -NotePropertyName 'kh-elec' -NotePropertyValue $entry
    }
    [IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json -Depth 20), $Utf8)
    Write-Host "  Claude Desktop: $configPath"
}

$desktopConfigs = @(Join-Path $env:APPDATA 'Claude\claude_desktop_config.json')
# Microsoft Store build of Claude keeps its config inside the package folder.
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages') -Directory -Filter 'Claude_*' -ErrorAction SilentlyContinue |
    ForEach-Object { $desktopConfigs += Join-Path $_.FullName 'LocalCache\Roaming\Claude\claude_desktop_config.json' }
foreach ($c in $desktopConfigs) {
    if ((Test-Path (Split-Path $c)) -or $c -eq $desktopConfigs[0]) { Register-Claude-Desktop $c }
}

if (Get-Command claude -ErrorAction SilentlyContinue) {
    # Windows PowerShell turns a native tool's stderr into an error, which 'Stop' would make fatal
    # ("No MCP server named kh-elec" on a first install is expected): relax it for these two calls.
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & claude mcp remove --scope user kh-elec *> $null
        & claude mcp add --scope user kh-elec -- "$server" *> $null
        if ($LASTEXITCODE -eq 0) { Write-Host '  Claude Code: registered (user scope)' }
        else { Write-Warning "Claude Code: not registered. Run: claude mcp add --scope user kh-elec -- `"$server`"" }
    } catch {
        Write-Warning "Claude Code: not registered ($($_.Exception.Message))"
    } finally {
        $ErrorActionPreference = $prev
    }
}

Step 'Done'
Write-Host 'Open Revit: the KH Elec. panels are on the "KH Elec." tab (or on "KH BIM Tools" if that add-in is installed).'
Write-Host 'Quit and reopen Claude Desktop (and Claude Code) so they start the updated KH Elec. server.'
Write-Host "Other AI apps (Cursor, VS Code, Gemini CLI, ChatGPT): see mcp-server\README.md, command = $server"
