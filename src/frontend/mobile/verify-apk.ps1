# Verify a signed Android artifact without installing it or accessing signing keys.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Apk,
    [Parameter(Mandatory)][string]$PreviousApk,
    [ValidateSet('preview','release')][string]$Variant = 'preview',
    [string]$BuildTools = "$env:ANDROID_HOME/build-tools/37.0.0"
)
$ErrorActionPreference = 'Stop'
function Get-VerifiedPackage([string]$Path) {
    $resolved = (Resolve-Path -LiteralPath $Path).Path
    $signature = & "$BuildTools/apksigner.bat" verify --print-certs $resolved
    if ($LASTEXITCODE) { throw 'APK signature verification failed.' }
    $digests = @($signature | Select-String '^(?:Signer #\d+|V\d+(?:\.\d+)? Signer:) certificate SHA-256 digest: ([0-9a-f]{64})$')
    if ($digests.Count -ne 1) { throw 'Expected one signing identity.' }
    $manifest = & "$BuildTools/aapt.exe" dump badging $resolved
    if ($LASTEXITCODE -or $manifest[0] -notmatch "^package: name='dev\.devkrity\.kautuka' versionCode='(\d+)' versionName='([^']+)'") {
        throw 'Unexpected application ID or version metadata.'
    }
    return [PSCustomObject]@{ Version = $Matches[2]; Code = [long]$Matches[1]; Digest = $digests[0].Matches[0].Groups[1].Value }
}
$candidate = Get-VerifiedPackage $Apk
$previous = Get-VerifiedPackage $PreviousApk
if ($candidate.Digest -ne $previous.Digest -or $candidate.Code -le $previous.Code) {
    throw 'This package cannot upgrade the previous build with the same signing certificate.'
}
$version = (Get-Content -Raw -LiteralPath "$PSScriptRoot/package.json" | ConvertFrom-Json).version
if ($Variant -eq 'preview') { $version += '-preview' }
if ($candidate.Version -ne $version) { throw 'Unexpected Android version.' }
$xml = & "$BuildTools/aapt.exe" dump xmltree $Apk AndroidManifest.xml
if ($LASTEXITCODE -or ($xml -match 'android:(debuggable|testOnly)\(') -or
    !($xml -match 'android:allowBackup\(.*\)0x0$') -or !($xml -match 'android:usesCleartextTraffic\(.*\)0x0$')) {
    throw 'Unexpected manifest security flags.'
}
$files = & "$BuildTools/aapt.exe" list $Apk
if ($LASTEXITCODE) { throw 'Cannot inspect package contents.' }
foreach ($file in 'assets/index.android.bundle','lib/arm64-v8a/libgojni.so','lib/x86_64/libgojni.so') {
    if ($file -notin $files) { throw "Missing $file" }
}
& "$BuildTools/zipalign.exe" -c -P 16 4 $Apk
if ($LASTEXITCODE) { throw 'APK alignment check failed.' }
$candidate
Get-FileHash -LiteralPath $Apk -Algorithm SHA256
