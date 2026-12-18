# Test-only one-off module copy. Production AARs never accept a control server override.
$ErrorActionPreference = 'Stop'
$android = (Resolve-Path "$PSScriptRoot/../frontend/mobile/android").Path
$fixture = Join-Path $android 'build/emulator-transport'
New-Item -ItemType Directory -Force $fixture, "$android/app/libs" | Out-Null
Copy-Item "$PSScriptRoot/go.mod","$PSScriptRoot/go.sum","$PSScriptRoot/interfaces_android.go" $fixture
$source = Get-Content "$PSScriptRoot/transport.go" -Raw
if (-not $source.Contains('node := &tsnet.Server{Dir: directory,')) { throw 'Unexpected node setup' }
$source.Replace('node := &tsnet.Server{Dir: directory,','node := &tsnet.Server{ControlURL: "http://127.0.0.1:24561", Dir: directory,') |
    Set-Content "$fixture/transport.go" -Encoding utf8NoBOM
$oldPath = $env:PATH
Push-Location $fixture
try {
    $env:PATH = "$android/build/gotools" + [IO.Path]::PathSeparator + $oldPath
    $tags = (Get-Content "$PSScriptRoot/build-tags.txt" -Raw).Trim()
    gomobile bind -target=android/amd64 -androidapi 24 -tags $tags -o "$android/app/libs/emulator.aar" .
    if ($LASTEXITCODE) { throw 'Fixture transport build failed.' }
} finally {
    $env:PATH = $oldPath
    Pop-Location
}
