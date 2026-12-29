# OurSky V-1 real-voice retest runner.
# Prompts the 10 phrases from docs/24, records each via OurSky.MicProbe (--save-wav), and writes a markdown table.
# Usage: powershell -NoProfile -File tools\Run-VoiceRealTest.ps1 [-Seconds 5] [-OutputDir <path>] [-DryRun]
param(
    [double]$Seconds = 5,
    [string]$OutputDir = '',
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'ProbeTools.ps1')

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $parent = Split-Path -Parent $repo
    $base = if (Test-Path -LiteralPath (Join-Path $parent 'tmp')) { $parent } else { $repo }
    $OutputDir = Join-Path $base ("tmp\voice-real\" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$micExe = Find-OurSkyToolExe -Repo $repo -Name 'OurSky.MicProbe'
if (-not $micExe) { throw 'OurSky.MicProbe.exe not found. Build first: dotnet build OurSky.sln -c Debug' }

$phrases = @(
    @{ N = 1;  Text = '打开记事本';       Kind = '开应用' },
    @{ N = 2;  Text = '打开微信';         Kind = '开应用' },
    @{ N = 3;  Text = '打开浏览器';       Kind = '开应用' },
    @{ N = 4;  Text = '最大化窗口';       Kind = '窗口' },
    @{ N = 5;  Text = '帮我打开QQ';       Kind = '开应用' },
    @{ N = 6;  Text = '停止';             Kind = '控制口令' },
    @{ N = 7;  Text = '等一下';           Kind = '纯打断' },
    @{ N = 8;  Text = '把字幕调大';       Kind = '陪同指令' },
    @{ N = 9;  Text = '屏幕上有什么';     Kind = '看屏问答' },
    @{ N = 10; Text = '在记事本输入你好'; Kind = '输入' }
)

if ($DryRun) {
    Write-Host ("exe=" + $micExe)
    Write-Host ("out=" + $OutputDir)
    Write-Host ("seconds=" + $Seconds + " phrases=" + $phrases.Count)
    foreach ($p in $phrases) { Write-Host ("  " + $p.N + ": " + $p.Text) }
    exit 0
}

Write-Host '[V-1] 建议使用耳麦/靠近麦克风。录下的 WAV 只留在本机 tmp\voice-real。'
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$rows = @()
foreach ($p in $phrases) {
    Write-Host ''
    Write-Host ("==" + $p.N + "/10 [" + $p.Kind + "] 请朗读: " + $p.Text)
    Read-Host '准备好后按回车，开始录音' | Out-Null
    $dir = Join-Path $OutputDir ('{0:d2}' -f $p.N)
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    & $micExe --seconds $Seconds --out $dir --save-wav $dir *> (Join-Path $dir 'mic-probe.log')
    $exit = $LASTEXITCODE
    $max = $null; $raw = ''; $conf = $null; $below = $null; $final = ''
    $status = 'ok'
    $notes = ''
    $jsonPath = Join-Path $dir 'mic-probe.json'
    if ($exit -ne 0 -or -not (Test-Path -LiteralPath $jsonPath)) {
        $status = 'FAILED'
        $notes = 'mic-probe exit=' + $exit
        if (-not (Test-Path -LiteralPath $jsonPath)) { $notes += '；无 mic-probe.json' }
    }
    if (Test-Path -LiteralPath $jsonPath) {
        try {
            $j = Get-Content -LiteralPath $jsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($j.capture) { $max = $j.capture.max_level_db }
            if ($j.recognition) {
                $details = @($j.recognition.details)
                if ($details.Count -gt 0 -and $details[0]) {
                    $raw = [string]$details[0].raw_text
                    $conf = $details[0].raw_confidence
                    $below = $details[0].below_threshold
                    $final = [string]$details[0].text
                }
            }
        } catch { $status = 'FAILED'; $notes = 'mic-probe.json 解析失败: ' + $_.Exception.Message }
    }
    $rows += [ordered]@{
        n = $p.N; text = $p.Text; kind = $p.Kind; exit = $exit
        max_level_db = $max; raw_text = $raw; raw_confidence = $conf
        below_threshold = $below; final_text = $final; status = $status; notes = $notes
    }
    Write-Host ("  exit=" + $exit + " max_level_db=" + $max + " raw=" + $raw + " conf=" + $conf + " text=" + $final + " status=" + $status)
}

$failedRows = @($rows | Where-Object { $_.status -ne 'ok' })
if ($failedRows.Count -gt 0) { Write-Warning ('V-1 有 ' + $failedRows.Count + ' 句 mic-probe 失败/无输出：' + (($failedRows | ForEach-Object { $_.n }) -join ',')) }

$summaryPath = Join-Path $OutputDir 'real-test-summary.json'
$rows | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $summaryPath -Encoding UTF8

$table = @('| # | 朗读句 | max_level_db | raw_text（原始识别） | raw_confidence | 过阈值 ≥0.16？ | text（最终执行文本） | 是否正确？ | 备注 |', '| --- | --- | --- | --- | --- | --- | --- | --- | --- |')
foreach ($r in $rows) {
    $pass = if ($r.below_threshold -eq $false) { '是' } elseif ($r.below_threshold -eq $true) { '否' } else { '' }
    $table += ('| ' + $r.n + ' | ' + $r.text + ' | ' + $r.max_level_db + ' | ' + $r.raw_text + ' | ' + $r.raw_confidence + ' | ' + $pass + ' | ' + $r.final_text + ' |  | ' + $r.notes + ' |')
}
$tablePath = Join-Path $OutputDir 'real-test-table.md'
$table | Set-Content -LiteralPath $tablePath -Encoding UTF8

Write-Host ''
Write-Host ("summary=" + $summaryPath)
Write-Host ("table=" + $tablePath)
Write-Host '把 real-test-table.md 的表贴回 docs/24，补上「是否正确？」与备注；结论（A 通过 / 失败转 B）写回 docs/00 节 10.1.3。'