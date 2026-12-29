# OurSky release script (ASCII only).
# Builds Release, runs tests (unless -SkipTests), publishes, writes a build-info file and zips.
# Usage: powershell -File tools/Publish-Release.ps1 [-Runtime win-x64] [-SelfContained] [-SkipTests] [-OutputRoot path]
param(
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained,
    [switch]$SkipTests,
    [string]$OutputRoot = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    # Artifacts always go to <workspace-root>/tmp (the repo may live at <workspace>/<repo>/).
    $parent = Split-Path -Parent $repo
    if (Test-Path -LiteralPath (Join-Path $parent 'tmp')) { $OutputRoot = Join-Path $parent 'tmp\publish' }
    else { $OutputRoot = Join-Path $repo 'tmp\publish' }
}
$sln = Join-Path $repo 'OurSky.sln'
$proj = Join-Path $repo 'src\OurSky.App.csproj'
$props = Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw
$version = ([regex]::Match($props, '<VersionPrefix>([^<]+)</VersionPrefix>')).Groups[1].Value
if ([string]::IsNullOrWhiteSpace($version)) { $version = '0.0.0' }
$mode = if ($SelfContained) { 'self-contained' } else { 'framework-dependent' }
$out = Join-Path $OutputRoot "oursky-$version-$Runtime-$mode"

Write-Host "Build Release: $sln"
& dotnet build $sln -c Release --nologo --verbosity minimal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipTests) {
    Write-Host 'Run tests'
    & dotnet test $sln -c Release --no-build --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Write-Host "Publish ($mode) to: $out"
if ($SelfContained) {
    & dotnet publish $proj -c Release -r $Runtime --self-contained true -o $out --nologo --verbosity minimal
} else {
    & dotnet publish $proj -c Release -r $Runtime --self-contained false -o $out --nologo --verbosity minimal
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Build info: clearly mark signing status (unsigned by default: no certificate is configured).
$exe = Join-Path $out 'OurSky.exe'
$signed = $false
$signer = 'none'
if (Test-Path -LiteralPath $exe) {
    $sig = Get-AuthenticodeSignature -LiteralPath $exe -ErrorAction SilentlyContinue
    if ($sig -and $sig.Status -eq 'Valid' -and $sig.SignerCertificate) {
        $signed = $true
        $signer = $sig.SignerCertificate.Subject
    }
}
$info = [ordered]@{
    product = 'OurSky'
    version = $version
    runtime = $Runtime
    publish_mode = $mode
    signed = $signed
    signer = $signer
    note = if ($signed) { 'signed' } else { 'UNSIGNED build (no code-signing certificate configured)' }
    built_at = (Get-Date).ToString('o')
    dotnet = (& dotnet --version)
}
$info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $out 'BUILD-INFO.json') -Encoding UTF8

$zip = Join-Path $OutputRoot "oursky-$version-$Runtime-$mode.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -Force
Write-Host "Done: $zip (signed=$signed mode=$mode)"
