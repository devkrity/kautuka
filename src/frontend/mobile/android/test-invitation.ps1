# Run only against a disposable, unpaired emulator fixture. No network claims are made.
param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-[0-9]+$')][string]$Serial,
    [string]$Adb = "$env:LOCALAPPDATA/Android/Sdk/platform-tools/adb.exe"
)
$ErrorActionPreference = 'Stop'
$package = 'dev.devkrity.kautuka.fixture'
$component = "$package/dev.devkrity.kautuka.MainActivity"
function Invoke-FixtureAdb {
    $result = & $Adb -s $Serial @args
    if ($LASTEXITCODE) { throw 'Fixture ADB failed' }
    $result -join "`n"
}
function Open-FixtureLink([string]$Link) {
    $result = Invoke-FixtureAdb shell am start -W -a android.intent.action.VIEW -d $Link -n $component
    if ($result -match 'Error:|Exception') { throw 'Could not launch fixture activity' }
}
function Read-FixtureScreen([string]$Expected) {
    for ($i = 0; $i -lt 4; $i++) {
        $screen = Invoke-FixtureAdb exec-out uiautomator dump /dev/stdout
        if ($screen.Contains($package) -and $screen.Contains($Expected)) { return $screen }
    }
    throw "Expected $Expected on the unpaired fixture screen. Check that the emulator is unlocked."
}
function New-FixtureLink([string]$Json) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($Json)
    'kautuka://pair#' + [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
}

if ((Invoke-FixtureAdb shell getprop ro.kernel.qemu).Trim() -ne '1') { throw 'Emulator required' }
if ((Invoke-FixtureAdb shell pm path $package) -notmatch '^package:') { throw 'Install emulatorTest first' }

# Disposable credentials generated here cannot be used with a Kautuka installation.
$signer = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=kautuka.internal', $signer, [Security.Cryptography.HashAlgorithmName]::SHA256)
    $names = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddDnsName('kautuka.internal')
    $request.CertificateExtensions.Add($names.Build())
    $now = [DateTimeOffset]::UtcNow
    $cert = $request.CreateSelfSigned($now.AddHours(-1), $now.AddHours(1))
    $json = @{
        id = 'a' * 32
        secret = 'b' * 64
        peer = '100.71.42.3'
        enrollment = 'owner-browser'
        certificate = [Convert]::ToBase64String($cert.RawData)
    } | ConvertTo-Json -Compress
} finally {
    if ($cert) { $cert.Dispose() }
    $signer.Dispose()
}
$link = New-FixtureLink $json
$null = Invoke-FixtureAdb shell am force-stop $package
Open-FixtureLink $link
$review = Read-FixtureScreen '100.71.42.3'
if (!$review.Contains('Connect this phone') -or $review.Contains('bbbbbbbb')) { throw 'Unsafe review' }
Open-FixtureLink (New-FixtureLink $json.Replace('100.71.42.3','100.78.42.4'))
$review = Read-FixtureScreen '100.71.42.3'
if ($review.Contains('100.78.42.4')) { throw 'Review replaced by second intent' }

$bounds = [regex]::Match($review, 'content-desc="Dismiss invitation"[^>]*bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"')
if (!$bounds.Success) { throw 'Dismiss button missing. Use a portrait phone emulator.' }
$x = [int](([int]$bounds.Groups[1].Value + [int]$bounds.Groups[3].Value) / 2)
$y = [int](([int]$bounds.Groups[2].Value + [int]$bounds.Groups[4].Value) / 2)
$null = Invoke-FixtureAdb shell input tap $x $y
$null = Read-FixtureScreen 'Scan QR code'
foreach ($bad in @(
    $link.Replace('pair#','pair/path#'),
    $link.Replace('pair#','user@pair#'),
    $link.Replace('pair#','pair:443#'),
    'kautuka://pair#invalid',
    (New-FixtureLink $json.Replace('100.71.42.3','127.0.0.1')),
    (New-FixtureLink $json.Replace('{','{"key":"tskey-auth-fixture",')),
    (New-FixtureLink $json.Replace('{','{"peer":"100.71.42.3",')),
    (New-FixtureLink $json.Replace('owner-browser','unexpected'))
)) {
    Open-FixtureLink $bad
    $null = Read-FixtureScreen 'Scan QR code'
}
Open-FixtureLink (New-FixtureLink $json.Replace('"enrollment":"owner-browser"','"key":"tskey-auth-fixture"'))
$null = Read-FixtureScreen 'private network'
$null = Invoke-FixtureAdb shell am force-stop $package
'Invitation review, dismissal, replacement prevention and malformed links passed.'
