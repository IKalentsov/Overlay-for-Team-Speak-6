param(
    [string]$Tag = $env:GITHUB_REF_NAME
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content "$root/Directory.Build.props" -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($env:GITHUB_EVENT_NAME -eq 'pull_request' -and !$PSBoundParameters.ContainsKey('Tag')) {
    $Tag = "v$version"
}
if ($Tag -cne "v$version" -or $Tag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-beta\.(0|[1-9]\d*))?$') {
    throw "Expected project release tag v$version, got $Tag"
}

$exe = Get-Item "$root/src/OverlayForTS6.App/bin/Release/net10.0-windows/win-x64/publish/OverlayForTS6.exe"
if ($exe.VersionInfo.ProductVersion -cne $version) { throw 'Unexpected exe version' }
$example = Get-Item "$root/overlay.json.example"
if ((Get-Content $example -Raw | ConvertFrom-Json).teamSpeak.apiKey -cne '') {
    throw 'The example must have an empty apiKey'
}

$assets = Join-Path $root 'bin/release-assets'
New-Item $assets -ItemType Directory -Force | Out-Null
$checksums = foreach ($file in $exe, $example) {
    Copy-Item -LiteralPath $file.FullName -Destination $assets
    $hash = (Get-FileHash -LiteralPath "$assets/$($file.Name)" -Algorithm SHA256).Hash
    "$hash  $($file.Name)"
}
$checksums | Set-Content "$assets/SHA256SUMS.txt" -Encoding ascii
