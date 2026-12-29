# Shared helpers for OurSky probe runner scripts (ASCII only for Windows PowerShell 5.1).
# Tools may be built into bin\x64\Debug or bin\Debug depending on the platform; always take the newest exe.

function Find-OurSkyToolExe {
    param(
        [Parameter(Mandatory = $true)][string]$Repo,
        [Parameter(Mandatory = $true)][string]$Name
    )
    $candidates = @(
        (Join-Path $Repo "tools\$Name\bin\x64\Debug\net10.0-windows10.0.19041.0\$Name.exe"),
        (Join-Path $Repo "tools\$Name\bin\Debug\net10.0-windows10.0.19041.0\$Name.exe"),
        (Join-Path $Repo "tools\$Name\bin\x64\Release\net10.0-windows10.0.19041.0\$Name.exe"),
        (Join-Path $Repo "tools\$Name\bin\Release\net10.0-windows10.0.19041.0\$Name.exe")
    ) | Where-Object { Test-Path -LiteralPath $_ }
    $candidates | Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
}
