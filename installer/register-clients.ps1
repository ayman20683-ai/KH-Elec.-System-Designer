# Connects (or with -Remove disconnects) the KH Elec. MCP server to the AI apps on this PC, for the current user.
# Used by install.ps1, uninstall.ps1 and the Setup.exe.  Only apps that are installed are touched;
# each config file is backed up to <file>.bak before it is changed.
#   powershell -ExecutionPolicy Bypass -File register-clients.ps1 -Server "C:\...\kh-elec-mcp.exe"
#   powershell -ExecutionPolicy Bypass -File register-clients.ps1 -Remove
param(
    [string]$Server,
    [switch]$Remove,
    [string]$Name = 'kh-elec'
)
$ErrorActionPreference = 'Continue'
$Utf8 = New-Object System.Text.UTF8Encoding $false
if (-not $Remove -and -not $Server) { throw 'Pass -Server <path to kh-elec-mcp.exe> or -Remove.' }

# One JSON config: $root is the object that holds the servers ('mcpServers', or 'servers' for VS Code).
function Update-JsonConfig([string]$label, [string]$path, [string]$root, $entry, [bool]$createIfMissing) {
    if (-not (Test-Path $path)) {
        if ($Remove -or -not $createIfMissing) { return }
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    }
    try {
        $config = [pscustomobject]@{}
        if (Test-Path $path) {
            $raw = Get-Content $path -Raw -Encoding UTF8
            if ($raw -and $raw.Trim()) { $config = $raw | ConvertFrom-Json }
        }
        $has = $config.PSObject.Properties.Name -contains $root
        if ($Remove) {
            if (-not $has -or -not ($config.$root.PSObject.Properties.Name -contains $Name)) { return }
            Copy-Item $path "$path.bak" -Force
            $config.$root.PSObject.Properties.Remove($Name)
        } else {
            if (Test-Path $path) { Copy-Item $path "$path.bak" -Force }
            if (-not $has) { $config | Add-Member -NotePropertyName $root -NotePropertyValue ([pscustomobject]@{}) }
            if ($config.$root.PSObject.Properties.Name -contains $Name) { $config.$root.$Name = $entry }
            else { $config.$root | Add-Member -NotePropertyName $Name -NotePropertyValue $entry }
        }
        [IO.File]::WriteAllText($path, ($config | ConvertTo-Json -Depth 30), $Utf8)
        Write-Host ("  {0}: {1}  ({2})" -f $label, $(if ($Remove) { 'removed' } else { 'connected' }), $path)
    } catch {
        # e.g. a config with comments (JSONC) that PowerShell cannot read: leave it alone.
        Write-Warning "${label}: not changed ($($_.Exception.Message)). Add it by hand: command = $Server"
    }
}

$std  = [pscustomobject]@{ command = $Server; args = @() }                    # Claude Desktop, Cursor, Windsurf, Gemini CLI, LM Studio
$vsc  = [pscustomobject]@{ type = 'stdio'; command = $Server; args = @() }    # VS Code (GitHub Copilot agent mode)
# Local models (LM Studio) work better with fewer tools: the "light" profile (about 20 everyday tools).
$light = [pscustomobject]@{ command = $Server; args = @('--tools', 'light') }

# Claude Desktop (normal installer, and the Microsoft Store build which keeps its config in the package folder).
# Created even if Claude Desktop was never started, so it works on first launch.
Update-JsonConfig 'Claude Desktop' (Join-Path $env:APPDATA 'Claude\claude_desktop_config.json') 'mcpServers' $std $true
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages') -Directory -Filter 'Claude_*' -ErrorAction SilentlyContinue | ForEach-Object {
    $p = Join-Path $_.FullName 'LocalCache\Roaming\Claude\claude_desktop_config.json'
    Update-JsonConfig 'Claude Desktop (Store)' $p 'mcpServers' $std (Test-Path (Split-Path $p))
}

# Other apps: only when the app's settings folder exists (the app is installed).
$home_ = $env:USERPROFILE
$others = @(
    @('Cursor',     (Join-Path $home_ '.cursor'),                  'mcp.json',        'mcpServers', $std),
    @('Windsurf',   (Join-Path $home_ '.codeium\windsurf'),        'mcp_config.json', 'mcpServers', $std),
    @('Gemini CLI', (Join-Path $home_ '.gemini'),                  'settings.json',   'mcpServers', $std),
    @('LM Studio',  (Join-Path $home_ '.lmstudio'),                'mcp.json',        'mcpServers', $light),
    @('VS Code',    (Join-Path $env:APPDATA 'Code\User'),          'mcp.json',        'servers',    $vsc)
)
foreach ($o in $others) {
    Update-JsonConfig $o[0] (Join-Path $o[1] $o[2]) $o[3] $o[4] (Test-Path $o[1])
}

# Claude Code (CLI). Windows PowerShell turns a native tool's stderr into an error record: keep it quiet.
if (Get-Command claude -ErrorAction SilentlyContinue) {
    try {
        & claude mcp remove --scope user $Name *> $null
        if ($Remove) { Write-Host '  Claude Code: removed' }
        else {
            & claude mcp add --scope user $Name -- "$Server" *> $null
            if ($LASTEXITCODE -eq 0) { Write-Host '  Claude Code: connected (user scope)' }
            else { Write-Warning "Claude Code: not connected. Run: claude mcp add --scope user $Name -- `"$Server`"" }
        }
    } catch { Write-Warning "Claude Code: $($_.Exception.Message)" }
}
exit 0
