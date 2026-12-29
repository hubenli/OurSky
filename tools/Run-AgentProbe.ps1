# OurSky AgentProbe runner. Works with any OpenAI-compatible endpoint via env vars or a local JSON config.
# Config path: -BridgeConfig, else OURSky_AGENT_BRIDGE_CONFIG, else default location. Key is injected into the child process only.
param(
    [Parameter(Position = 0)]
    [string]$Instruction = '',
    [string]$BridgeConfig = '',
    [string]$ExePath = '',
    [int]$MaxTokens = 2048,
    [switch]$Rebuild
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($BridgeConfig)) { $BridgeConfig = $env:OURSKY_AGENT_BRIDGE_CONFIG }
if ([string]::IsNullOrWhiteSpace($BridgeConfig)) {
    $BridgeConfig = Join-Path $env:USERPROFILE '.oursky\agent-bridge.json'
}
if (-not (Test-Path -LiteralPath $BridgeConfig)) { throw "Bridge config not found: $BridgeConfig (use -BridgeConfig or OURSKY_AGENT_BRIDGE_CONFIG)" }
$cfg = Get-Content -LiteralPath $BridgeConfig -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace([string]$cfg.key)) { throw 'Bridge config has no key.' }
$port = if ($cfg.port) { [int]$cfg.port } else { 8765 }
$baseUrl = if (-not [string]::IsNullOrWhiteSpace([string]$cfg.baseUrl)) { ([string]$cfg.baseUrl).TrimEnd('/') } else { "http://127.0.0.1:$port/v1" }
. (Join-Path $PSScriptRoot 'ProbeTools.ps1')
$project = Join-Path $repo 'tools\OurSky.AgentProbe\OurSky.AgentProbe.csproj'
$exe = if (-not [string]::IsNullOrWhiteSpace($ExePath) -and (Test-Path -LiteralPath $ExePath)) { $ExePath } else { Find-OurSkyToolExe -Repo $repo -Name 'OurSky.AgentProbe' }
if ($Rebuild -or -not $exe -or -not (Test-Path -LiteralPath $exe)) {
    dotnet build $project -c Debug --nologo --verbosity minimal | Out-Host
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $exe = if (-not [string]::IsNullOrWhiteSpace($ExePath) -and (Test-Path -LiteralPath $ExePath)) { $ExePath } else { Find-OurSkyToolExe -Repo $repo -Name 'OurSky.AgentProbe' }
}
if (-not $exe -or -not (Test-Path -LiteralPath $exe)) { throw 'OurSky.AgentProbe.exe not found after build.' }
# OURSky_AGENT_* (case-insensitive env) set process-local; restore after.
$names = 'OURSKY_AGENT_BASE_URL','OURSKY_AGENT_API_KEY','OURSKY_AGENT_MODEL'
$saved = @{}
foreach ($n in $names) { $saved[$n] = [Environment]::GetEnvironmentVariable($n, 'Process') }
try {
    $env:OURSKY_AGENT_BASE_URL = $baseUrl
    $env:OURSKY_AGENT_API_KEY = [string]$cfg.key
    $env:OURSKY_AGENT_MODEL = if ($cfg.model) { [string]$cfg.model } else { 'deepseek-flash' }
    Write-Host "[AgentProbe] endpoint=$baseUrl model=$($env:OURSKY_AGENT_MODEL)"
    if (-not [string]::IsNullOrWhiteSpace($Instruction)) { & $exe $Instruction } else { & $exe }
    exit $LASTEXITCODE
}
finally {
    foreach ($n in $names) {
        if ($null -eq $saved[$n]) { Remove-Item "Env:\$n" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($n, $saved[$n], 'Process') }
    }
}
