# Verify a signed Android artifact without installing it or accessing signing keys.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Apk,
    [string]$PreviousApk,
    [ValidateSet('preview','release')][string]$Variant = 'preview',
    [string]$BuildTools = "$env:ANDROID_HOME/build-tools/37.0.0"
)
$ErrorActionPreference = 'Stop'
$apksigner = Join-Path $BuildTools $(if ($env:OS -eq 'Windows_NT') { 'apksigner.bat' } else { 'apksigner' })
$aapt = Join-Path $BuildTools 'aapt'
$zipalign = Join-Path $BuildTools 'zipalign'
function Get-VerifiedPackage([string]$Path) {
    $resolved = (Resolve-Path -LiteralPath $Path).Path
    $signature = & $apksigner verify --print-certs $resolved
    if ($LASTEXITCODE) { throw 'APK signature verification failed.' }
    $digests = @($signature | Select-String '^(?:Signer #\d+|V\d+(?:\.\d+)? Signer:) certificate SHA-256 digest: ([0-9a-f]{64})$')
    if ($digests.Count -ne 1) { throw 'Expected one signing identity.' }
    $manifest = & $aapt dump badging $resolved
    if ($LASTEXITCODE -or $manifest[0] -notmatch "^package: name='dev\.devkrity\.kautuka' versionCode='(\d+)' versionName='([^']+)'") {
        throw 'Unexpected application ID or version metadata.'
    }
    return [PSCustomObject]@{ Version = $Matches[2]; Code = [long]$Matches[1]; Digest = $digests[0].Matches[0].Groups[1].Value }
}
$candidate = Get-VerifiedPackage $Apk
# Public certificate fingerprint and version of the last privately distributed preview.
$previous = [PSCustomObject]@{ Code = 32; Digest = '0c0ad57bf62a0e95bb53dd025d2d1111b3856652343da347f66de0f813e3371a' }
if ($Variant -eq 'release' -and !$PreviousApk) { throw 'A trusted production baseline is required.' }
if ($PreviousApk) {
    $prior = Get-VerifiedPackage $PreviousApk
    if ($Variant -eq 'preview' -and ($prior.Digest -ne $previous.Digest -or $prior.Code -lt $previous.Code)) {
        throw 'Unexpected preview baseline.'
    }
    $previous = $prior
}
if ($candidate.Digest -ne $previous.Digest -or $candidate.Code -le $previous.Code) {
    throw 'This package cannot upgrade the previous build with the same signing certificate.'
}
$version = (Get-Content -Raw -LiteralPath "$PSScriptRoot/package.json" | ConvertFrom-Json).version
if ($Variant -eq 'preview') { $version += '-preview' }
$gradle = Get-Content -Raw -LiteralPath "$PSScriptRoot/android/app/build.gradle"
if ($gradle -notmatch '(?m)^\s*versionCode\s+(\d+)\s*$' -or $candidate.Code -ne [long]$Matches[1] -or $candidate.Version -ne $version) {
    throw 'Unexpected Android version.'
}
$xml = & $aapt dump xmltree $Apk AndroidManifest.xml
if ($LASTEXITCODE -or ($xml -match 'android:(debuggable|testOnly)\(') -or
    !($xml -match 'android:allowBackup\(.*\)0x0$') -or !($xml -match 'android:usesCleartextTraffic\(.*\)0x0$')) {
    throw 'Unexpected manifest security flags.'
}
$files = & $aapt list $Apk
if ($LASTEXITCODE) { throw 'Cannot inspect package contents.' }
foreach ($file in 'assets/index.android.bundle','lib/arm64-v8a/libgojni.so','lib/x86_64/libgojni.so') {
    if ($file -notin $files) { throw "Missing $file" }
}
& $zipalign -c -P 16 4 $Apk
if ($LASTEXITCODE) { throw 'APK alignment check failed.' }
$candidate
Get-FileHash -LiteralPath $Apk -Algorithm SHA256
