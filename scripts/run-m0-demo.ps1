# Демо без TeamSpeak: фейковый Remote Apps-сервер + приложение.
# M1 проверяет процесс TS до порта, поэтому в демо processName — сам оверлей (он запущен),
# а не TeamSpeak. Скрипт перезаписывает overlay.json в папке сборки приложения.
param(
    [int]$Port = 5900,
    [int]$Clients = 12,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$appDir = Join-Path $root 'src/OverlayForTS6.App/bin/Debug/net10.0-windows'
$appExe = Join-Path $appDir 'OverlayForTS6.exe'
$serverExe = Join-Path $root 'tools/OverlayForTS6.FakeServer/bin/Debug/net10.0/OverlayForTS6.FakeServer.exe'

Push-Location $root
$server = $null
try {
    if (-not $NoBuild) {
        dotnet build | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "build failed" }
    }

    @{
        teamSpeak = @{ processName = 'OverlayForTS6'; host = '127.0.0.1'; port = $Port; apiKey = '' }
        overlay   = @{ x = 40; y = 40; width = 320; maxRows = 12 }
    } | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $appDir 'overlay.json') -Encoding utf8

    $server = Start-Process -FilePath $serverExe -ArgumentList '--port', $Port, '--clients', $Clients -PassThru
    Start-Sleep -Milliseconds 800
    if ($server.HasExited) { throw "fake server exited, port $Port is busy? try -Port 5901" }

    Write-Host "[demo] fake TS6 server on ws://127.0.0.1:$Port ($Clients clients)"
    Write-Host "[demo] app config: $(Join-Path $appDir 'overlay.json')"

    $app = Start-Process -FilePath $appExe -PassThru
    Write-Host "[demo] overlay started (pid $($app.Id)). Выход — «Выход» в меню трея."
    Write-Host "[demo] правьте overlay.json на лету, лог: $(Join-Path $appDir 'overlay.log')"

    Wait-Process -Id $app.Id
}
finally {
    if ($server -and -not $server.HasExited) {
        Stop-Process -Id $server.Id -Force
    }

    Pop-Location
}
