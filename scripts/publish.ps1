# Релизная сборка (ARCHITECTURE §13): один self-contained exe, win-x64, без ReadyToRun и trimming.
# Результат: src/OverlayForTS6.App/bin/Release/net10.0-windows/win-x64/publish/OverlayForTS6.exe
# Запуск: pwsh scripts/publish.ps1            (тесты + publish)
#         pwsh scripts/publish.ps1 -NoTest    (только publish)
param(
    [switch]$NoTest
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = 'src/OverlayForTS6.App/OverlayForTS6.App.csproj'
$outDir = Join-Path $root 'src/OverlayForTS6.App/bin/Release/net10.0-windows/win-x64/publish'

# Не даём публиковать поверх работающего приложения: файл exe будет занят.
$running = Get-Process -Name 'OverlayForTS6' -ErrorAction SilentlyContinue
if ($running) {
    throw "OverlayForTS6 запущен (pid $($running.Id -join ', ')). Закройте окно/трей и повторите."
}

Push-Location $root
try {
    if (-not $NoTest) {
        # Без --nologo: в MTP-режиме аргумент уходит в тестовое приложение (ARCHITECTURE §12)
        dotnet test | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "tests failed (exit $LASTEXITCODE)" }
    }

    dotnet publish $project -c Release -p:PublishProfile=win-x64 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "publish failed (exit $LASTEXITCODE)" }

    $exe = Join-Path $outDir 'OverlayForTS6.exe'
    if (-not (Test-Path $exe)) { throw "publish finished but $exe not found" }

    $unexpected = Get-ChildItem $outDir -File | Where-Object { $_.Name -notin 'OverlayForTS6.exe', 'overlay.json', 'overlay.log' }
    if ($unexpected) {
        throw "в publish рядом с exe лишние файлы: $($unexpected.Name -join ', ')"
    }

    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
    Write-Host ''
    Write-Host "[release] $exe"
    Write-Host "[release] version $($info.ProductVersion), $sizeMb MB"
    Write-Host "[release] тег: v$($info.ProductVersion)"
}
finally {
    Pop-Location
}
