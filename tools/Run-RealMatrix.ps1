# OurSky S4-B real-machine matrix entry script (ASCII only for Windows PowerShell 5.1 compatibility).
# Runs: environment probe -> offline bench -> S1Probe (real desktop, scripted model) -> optional AgentProbe (real model).
# Default output: <workspace-root>/tmp/real-matrix/<timestamp>/ (never inside the repo).
param(
    [switch]$SkipDesk,
    [switch]$WithModel,
    [string]$OutputRoot = ''
)
$ErrorActionPreference = 'Continue'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'ProbeTools.ps1')

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $parent = Split-Path -Parent $repo
    if (Test-Path -LiteralPath (Join-Path $parent 'tmp')) { $base = $parent } else { $base = $repo }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $OutputRoot = Join-Path $base "tmp\real-matrix\$stamp"
}
New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null
$report = [ordered]@{
    generated_at = (Get-Date).ToString('o')
    repo = $repo
    output = $OutputRoot
    environment = [ordered]@{}
    steps = @()
}

# ---- Environment ----
try {
    $os = Get-CimInstance Win32_OperatingSystem
    $vc = @(Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution } |
        Select-Object Name, CurrentHorizontalResolution, CurrentVerticalResolution)
    $screens = @()
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $screens = @([System.Windows.Forms.Screen]::AllScreens | ForEach-Object {
            [ordered]@{ device = $_.DeviceName; primary = $_.Primary; width = $_.Bounds.Width; height = $_.Bounds.Height }
        })
    } catch { }
    $ends = @(Get-PnpDevice -Class AudioEndpoint -ErrorAction SilentlyContinue | Where-Object Status -eq 'OK' | Select-Object -ExpandProperty FriendlyName)
    $report.environment = [ordered]@{
        os = "$($os.Caption) build $($os.BuildNumber)"
        video = $vc
        screens = $screens
        screen_count = $screens.Count
        audio_endpoints = $ends
        dpi = (Get-ItemProperty 'HKCU:\Control Panel\Desktop\WindowMetrics' -ErrorAction SilentlyContinue).AppliedDPI
        has_agent_key = [bool]$env:OURSKY_AGENT_API_KEY
        has_vision_key = [bool]$env:OURSKY_VISION_API_KEY
        has_bridge_config = Test-Path -LiteralPath (Join-Path $env:USERPROFILE '.oursky\agent-bridge.json')
    }
} catch {
    $report.environment = [ordered]@{ error = $_.Exception.Message }
}

# ---- Build ----
$sln = Join-Path $repo 'OurSky.sln'
$buildLog = Join-Path $OutputRoot 'build.log'
& dotnet build $sln -c Debug --nologo --verbosity minimal *> $buildLog
$buildExit = $LASTEXITCODE
$report.steps += [ordered]@{ name = 'build'; exit = $buildExit; log = $buildLog }
if ($buildExit -ne 0) {
    # A failed build must abort the matrix: probes could silently run stale executables.
    $report['summary'] = [ordered]@{ ok = $false; unknown = @('build'); build_exit = $buildExit }
    $summaryPath = Join-Path $OutputRoot 'matrix.json'
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
    Write-Warning "build failed (exit $buildExit); aborting real-machine matrix before probes (see $buildLog)."
    Write-Host "matrix=$summaryPath"
    exit $buildExit
}

# ---- Offline bench ----
$benchExe = Find-OurSkyToolExe -Repo $repo -Name 'OurSky.Bench'
$benchJson = Join-Path $OutputRoot 'bench.json'
if ($benchExe -and (Test-Path -LiteralPath $benchExe)) {
    & $benchExe $benchJson --indent *> (Join-Path $OutputRoot 'bench.log')
    $report.steps += [ordered]@{ name = 'bench'; exit = $LASTEXITCODE; json = $benchJson }
    if (Test-Path -LiteralPath $benchJson) { $report.bench = (Get-Content -LiteralPath $benchJson -Raw -Encoding UTF8 | ConvertFrom-Json) }
} else {
    $report.steps += [ordered]@{ name = 'bench'; exit = -1; error = "missing $benchExe" }
}

# ---- S1Probe: real desktop with scripted model ----
if (-not $SkipDesk) {
    $s1Exe = Find-OurSkyToolExe -Repo $repo -Name 'OurSky.S1Probe'
    if ($s1Exe -and (Test-Path -LiteralPath $s1Exe)) {
        $env:OURSKY_S1_PROBE_OUT = Join-Path $OutputRoot 's1-probe'
        $p = Start-Process -FilePath $s1Exe -PassThru -WindowStyle Hidden
        if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { } ; $exit = 124 } else { $exit = $p.ExitCode }
        Remove-Item Env:\OURSKY_S1_PROBE_OUT -ErrorAction SilentlyContinue
        $s1Json = Join-Path $OutputRoot 's1-probe\s1-probe.json'
        $report.steps += [ordered]@{ name = 's1probe'; exit = $exit; json = $s1Json }
        if (Test-Path -LiteralPath $s1Json) { $report.s1_probe = (Get-Content -LiteralPath $s1Json -Raw -Encoding UTF8 | ConvertFrom-Json) }
    } else {
        $report.steps += [ordered]@{ name = 's1probe'; exit = -1; error = "missing $s1Exe" }
    }
}

# ---- Real microphone (WASAPI) short capture ----
$micExe = Find-OurSkyToolExe -Repo $repo -Name 'OurSky.MicProbe'
if ($micExe -and (Test-Path -LiteralPath $micExe)) {
    $micOut = Join-Path $OutputRoot 'mic-probe'
    $p = Start-Process -FilePath $micExe -ArgumentList '--seconds','3','--out',$micOut -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(60000)) { try { $p.Kill() } catch { } ; $micExit = 124 } else { $micExit = $p.ExitCode }
    $micJson = Join-Path $micOut 'mic-probe.json'
    $report.steps += [ordered]@{ name = 'mic-probe'; exit = $micExit; json = $micJson }
    if (Test-Path -LiteralPath $micJson) { $report.mic_probe = (Get-Content -LiteralPath $micJson -Raw -Encoding UTF8 | ConvertFrom-Json) }
} else {
    $report.steps += [ordered]@{ name = 'mic-probe'; exit = -1; error = "missing $micExe" }
}

# ---- S3-B privacy mask probe (real WGC + real notepad window) ----
$privExe = Find-OurSkyToolExe -Repo $repo -Name 'OurSky.PrivacyProbe'
if ($privExe -and (Test-Path -LiteralPath $privExe)) {
    $privOut = Join-Path $OutputRoot 'privacy-probe'
    $env:OURSKY_PRIVACY_PROBE_OUT = $privOut
    $p = Start-Process -FilePath $privExe -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { } ; $privExit = 124 } else { $privExit = $p.ExitCode }
    Remove-Item Env:\OURSKY_PRIVACY_PROBE_OUT -ErrorAction SilentlyContinue
    $privJson = Join-Path $privOut 'privacy-probe.json'
    $report.steps += [ordered]@{ name = 'privacy-probe'; exit = $privExit; json = $privJson }
    if (Test-Path -LiteralPath $privJson) { $report.privacy_probe = (Get-Content -LiteralPath $privJson -Raw -Encoding UTF8 | ConvertFrom-Json) }
} else {
    $report.steps += [ordered]@{ name = 'privacy-probe'; exit = -1; error = "missing $privExe" }
}

# ---- P2-B6 real drawing (Paint + real mouse_strokes) ----
$drawExe = Find-OurSkyToolExe -Repo $repo -Name 'OurSky.DrawProbe'
if ($drawExe -and (Test-Path -LiteralPath $drawExe)) {
    $drawOut = Join-Path $OutputRoot 'draw-probe'
    $env:OURSKY_DRAW_PROBE_OUT = $drawOut
    $p = Start-Process -FilePath $drawExe -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(180000)) { try { $p.Kill() } catch { } ; $drawExit = 124 } else { $drawExit = $p.ExitCode }
    Remove-Item Env:\OURSKY_DRAW_PROBE_OUT -ErrorAction SilentlyContinue
    $drawJson = Join-Path $drawOut 'draw-probe.json'
    $report.steps += [ordered]@{ name = 'draw-probe'; exit = $drawExit; json = $drawJson }
    if (Test-Path -LiteralPath $drawJson) {
        $report.draw_probe = (Get-Content -LiteralPath $drawJson -Raw -Encoding UTF8 | ConvertFrom-Json)
        # execute.data is a JSON string; parse it once so downstream reads changed/drags as fields (never silently blank).
        $drawProbe = $report.draw_probe
        if ($drawProbe.execute -and ($drawProbe.execute.data -is [string]) -and -not [string]::IsNullOrWhiteSpace($drawProbe.execute.data)) {
            try { $drawProbe.execute.data = ($drawProbe.execute.data | ConvertFrom-Json) }
            catch { Write-Warning ("draw_probe.execute.data is not valid JSON: " + $_.Exception.Message) }
        }
    }
} else {
    $report.steps += [ordered]@{ name = 'draw-probe'; exit = -1; error = "missing $drawExe" }
}

    # ---- Optional: real-model AgentProbe ----
    if ($WithModel) {
        # Fill unset model env vars from ~/.oursky/agent-bridge.json for this process only (never print key).
        $bridgeJson = Join-Path $env:USERPROFILE '.oursky\agent-bridge.json'
        if (-not $env:OURSKY_AGENT_API_KEY -and (Test-Path -LiteralPath $bridgeJson)) {
            try {
                $bcfg = Get-Content -LiteralPath $bridgeJson -Raw | ConvertFrom-Json
                if ($bcfg.key) { $env:OURSKY_AGENT_API_KEY = [string]$bcfg.key }
                if (-not $env:OURSKY_AGENT_BASE_URL -and $bcfg.baseUrl) { $env:OURSKY_AGENT_BASE_URL = ([string]$bcfg.baseUrl).TrimEnd('/') }
                elseif (-not $env:OURSKY_AGENT_BASE_URL -and $bcfg.port) { $env:OURSKY_AGENT_BASE_URL = "http://127.0.0.1:$([int]$bcfg.port)/v1" }
                if (-not $env:OURSKY_AGENT_MODEL -and $bcfg.model) { $env:OURSKY_AGENT_MODEL = [string]$bcfg.model }
            } catch { Write-Warning ("agent-bridge.json read failed: " + $_.Exception.Message) }
        }
        $agentExe = Find-OurSkyToolExe -Repo $repo -Name 'OurSky.AgentProbe'
    if ($agentExe -and (Test-Path -LiteralPath $agentExe) -and $env:OURSKY_AGENT_API_KEY -and $env:OURSKY_AGENT_BASE_URL -and $env:OURSKY_AGENT_MODEL) {
        $goal = 'Use run_python to compute 17*23 in the sandbox, then report the real result. Do not access the network.'
        $modelLog = Join-Path $OutputRoot 'agent-probe.log'
        & $agentExe $goal *> $modelLog
        $report.steps += [ordered]@{ name = 'agent-probe'; exit = $LASTEXITCODE; log = $modelLog }
    } else {
        $report.steps += [ordered]@{ name = 'agent-probe'; exit = -1; error = 'needs OURSKY_AGENT_BASE_URL / OURSKY_AGENT_API_KEY / OURSKY_AGENT_MODEL and built AgentProbe' }
    }
}

# ---- Validated summary: a field that should have a value must never stay silently blank ----
$unknown = New-Object System.Collections.ArrayList
function Get-RequiredValue([string]$name, $value) {
    if ($null -eq $value -or ($value -is [string] -and [string]::IsNullOrWhiteSpace($value))) {
        [void]$unknown.Add($name)
        return 'UNKNOWN'
    }
    return $value
}

$benchSection = $report['bench']
$privSection = $report['privacy_probe']
$s1Section = $report['s1_probe']
$drawSection = $report['draw_probe']
$drawData = if ($drawSection -and $drawSection.execute -and ($drawSection.execute.data -isnot [string])) { $drawSection.execute.data } else { $null }

$summary = [ordered]@{
    bench_pass   = Get-RequiredValue 'bench.pass_rate' $(if ($benchSection) { $benchSection.pass_rate } else { $null })
    privacy_mask = Get-RequiredValue 'privacy_probe.verdict.mask_effective' $(if ($privSection) { $privSection.verdict.mask_effective } else { $null })
    draw_changed = Get-RequiredValue 'draw.changed' $(if ($drawData) { $drawData.changed } else { $null })
    draw_drags   = Get-RequiredValue 'draw.drags' $(if ($drawData) { $drawData.drags } else { $null })
    # -SkipDesk skips s1probe on purpose: its fields are SKIPPED (not UNKNOWN, not a failure).
    u1_children  = if ($SkipDesk) { 'SKIPPED' } else { Get-RequiredValue 's1_probe.u1_annotation.children' $(if ($s1Section) { $s1Section.u1_annotation.children } else { $null }) }
    s1e_physical = if ($SkipDesk) { 'SKIPPED' } else { Get-RequiredValue 's1_probe.s1e_pointer.physicalMatches' $(if ($s1Section) { $s1Section.s1e_pointer.physicalMatches } else { $null }) }
    s1e_frame    = if ($SkipDesk) { 'SKIPPED' } else { Get-RequiredValue 's1_probe.s1e_pointer.matchesFrameTransform' $(if ($s1Section) { $s1Section.s1e_pointer.matchesFrameTransform } else { $null }) }
    skipped      = @(if ($SkipDesk) { 's1_probe' })
    unknown      = @($unknown)
}
$failedSteps = @($report.steps | Where-Object { $null -ne $_ -and $null -ne $_['exit'] -and [int]$_['exit'] -ne 0 } | ForEach-Object { $_.name + ':' + $_['exit'] })
$summary['failed_steps'] = @($failedSteps)
$summary['ok'] = ($unknown.Count -eq 0 -and $failedSteps.Count -eq 0)
$report['summary'] = $summary

$summaryPath = Join-Path $OutputRoot 'matrix.json'
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
Write-Host ("summary: bench_pass=" + $summary.bench_pass + " privacy_mask=" + $summary.privacy_mask + " draw_changed=" + $summary.draw_changed + " draw_drags=" + $summary.draw_drags + " u1_children=" + $summary.u1_children + " s1e_physical=" + $summary.s1e_physical + " s1e_frame=" + $summary.s1e_frame + " ok=" + $summary.ok)
if ($unknown.Count -gt 0) { Write-Warning ("summary UNKNOWN fields: " + ($unknown -join ', ')) }
if ($failedSteps.Count -gt 0) { Write-Warning ("steps failed: " + ($failedSteps -join ', ')) }
Write-Host "matrix=$summaryPath"
