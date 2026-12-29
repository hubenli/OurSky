# OurSky ComputerProbe runner using an OpenAI-compatible bridge endpoint.
# The bridge key is read from local config into process environment only; it is never printed or stored in this repo.
param(
    [Parameter(Position = 0)]
    [string]$Instruction = '',
    [string]$BridgeConfig = '',
    [string]$ExePath = '',
    [switch]$ExecuteDesktop,
    [switch]$ShowTrace,
    [int]$MaxTokens = 2048,
    [switch]$Rebuild
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($BridgeConfig)) {
    $BridgeConfig = Join-Path $env:USERPROFILE '.oursky\agent-bridge.json'
}
if (-not (Test-Path -LiteralPath $BridgeConfig)) {
    throw "Bridge config not found: $BridgeConfig (use -BridgeConfig or OURSKY_AGENT_BRIDGE_CONFIG)"
}
$cfg = Get-Content -LiteralPath $BridgeConfig -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace([string]$cfg.key)) { throw 'Bridge config has no key.' }
$port = if ($cfg.port) { [int]$cfg.port } else { 8765 }
$baseUrl = if (-not [string]::IsNullOrWhiteSpace([string]$cfg.baseUrl)) { ([string]$cfg.baseUrl).TrimEnd('/') } else { "http://127.0.0.1:$port/v1" }

. (Join-Path $PSScriptRoot 'ProbeTools.ps1')
$probeProject = Join-Path $repo 'tools\OurSky.ComputerProbe\OurSky.ComputerProbe.csproj'
$probe = if (-not [string]::IsNullOrWhiteSpace($ExePath) -and (Test-Path -LiteralPath $ExePath)) { $ExePath } else { Find-OurSkyToolExe -Repo $repo -Name 'OurSky.ComputerProbe' }
if ($Rebuild -or -not $probe -or -not (Test-Path -LiteralPath $probe)) {
    dotnet build $probeProject -c Debug --nologo --verbosity minimal | Out-Host
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $probe = if (-not [string]::IsNullOrWhiteSpace($ExePath) -and (Test-Path -LiteralPath $ExePath)) { $ExePath } else { Find-OurSkyToolExe -Repo $repo -Name 'OurSky.ComputerProbe' }
}
if (-not $probe -or -not (Test-Path -LiteralPath $probe)) { throw 'OurSky.ComputerProbe.exe not found after build.' }

# Save previous environment to restore in finally.
$names = 'OURSKY_VISION_API_KEY','OURSKY_VISION_BASE_URL','OURSKY_VISION_MODEL','OURSKY_VISION_MAX_TOKENS','OURSKY_VISION_PROXY','OURSKY_PROBE_EXECUTE','OURSKY_PROBE_DEBUG'
$saved = @{}
foreach ($n in $names) { $saved[$n] = [Environment]::GetEnvironmentVariable($n, 'Process') }
try {
    $env:OURSKY_VISION_API_KEY = [string]$cfg.key
    $env:OURSKY_VISION_BASE_URL = $baseUrl
    $env:OURSKY_VISION_MODEL = if ($cfg.model) { [string]$cfg.model } else { 'deepseek-flash' }
    $env:OURSKY_VISION_MAX_TOKENS = [string]$MaxTokens
    Remove-Item Env:\OURSKY_VISION_PROXY -ErrorAction SilentlyContinue
    if ($ExecuteDesktop) { $env:OURSKY_PROBE_EXECUTE = '1' }
    if ($ShowTrace) { $env:OURSKY_PROBE_DEBUG = '1' }

    Write-Host "[ComputerProbe] endpoint=$baseUrl model=$($env:OURSKY_VISION_MODEL)"
    if (-not [string]::IsNullOrWhiteSpace($Instruction)) {
        & $probe $Instruction
    } else {
        & $probe
    }
    exit $LASTEXITCODE
}
finally {
    foreach ($n in $names) {
        if ($null -eq $saved[$n]) { Remove-Item "Env:\$n" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($n, $saved[$n], 'Process') }
    }
}
