# Requires Go, a JDK, ANDROID_HOME and ANDROID_NDK_HOME.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
$oldBin = $env:GOBIN
$oldPath = $env:PATH
try {
    $env:GOBIN = Join-Path $PSScriptRoot '../frontend/mobile/android/build/gotools'
    $env:PATH = $env:GOBIN + [IO.Path]::PathSeparator + $env:PATH
    $destination = Join-Path $PSScriptRoot '../frontend/mobile/android/app/libs'
    New-Item -ItemType Directory -Force -Path $destination, $env:GOBIN | Out-Null
    go install -mod=readonly golang.org/x/mobile/cmd/gomobile golang.org/x/mobile/cmd/gobind
    if ($LASTEXITCODE) { throw 'Could not build the pinned Android bindings tools.' }
    $tags = (Get-Content build-tags.txt -Raw).Trim()
    go test -mod=readonly -tags $tags ./...
    if ($LASTEXITCODE) { throw 'Transport tests failed.' }
    gomobile bind '-target=android/amd64,android/arm64' -androidapi 24 -tags $tags -o "$destination/transport.aar" .
    if ($LASTEXITCODE) { throw 'Android transport build failed.' }
} finally {
    $env:PATH = $oldPath
    $env:GOBIN = $oldBin
    Pop-Location
}
