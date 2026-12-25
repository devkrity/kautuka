# Run from a trusted checkout of main on the original preview signing machine.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][long]$RunId,
    [Parameter(Mandatory)][string]$PreviousApk,
    [string]$Keystore = "$HOME/.android/debug.keystore",
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = 'devkrity/kautuka'
$sha = git -C $PSScriptRoot rev-parse HEAD
$version = (Get-Content "$PSScriptRoot/package.json" -Raw | ConvertFrom-Json).version
$tag = "mobile-v$version-preview.1"
$run = gh api "repos/$repo/actions/runs/$RunId" | ConvertFrom-Json
if ($run.conclusion -ne 'success' -or $run.head_sha -ne $sha -or $run.head_branch -ne 'main' -or
    $run.event -notin 'push','workflow_dispatch' -or $run.path -ne '.github/workflows/mobile-build.yml' -or
    $run.head_repository.full_name -ne $repo -or (gh api "repos/$repo/commits/main" --jq .sha) -ne $sha) {
    throw 'Expected a successful Android build of the current main commit.'
}
$dir = Join-Path ([IO.Path]::GetTempPath()) ("kautuka-preview-" + [guid]::NewGuid())
New-Item -ItemType Directory $dir | Out-Null
gh run download $RunId -R $repo -n unsigned-preview -D $dir
$unsigned = "$dir/app-preview-unsigned.apk"
$apk = "$dir/Kautuka-$version-preview.apk"
# The Android debug store uses the SDK default password. Its private key stays local.
& "$env:ANDROID_HOME/build-tools/37.0.0/apksigner.bat" sign --ks $Keystore --ks-key-alias androiddebugkey --ks-pass pass:android --v1-signing-enabled false --v4-signing-enabled false --out $apk $unsigned
& "$PSScriptRoot/verify-apk.ps1" -Apk $apk -PreviousApk $PreviousApk
Write-Host "Verified APK saved to $apk"
if ($Publish) {
    $notes = "[Latest stable](https://github.com/$repo/releases/latest) · [Stable history](https://github.com/$repo/releases?q=prerelease%3Afalse+draft%3Afalse) · [Platform previews](https://github.com/$repo/releases?q=tag%3Av0+prerelease%3Atrue) · [Android app](https://github.com/$repo/releases?q=tag%3Amobile-v0)`n`nAndroid preview $version. Install over your existing Kautuka preview to keep your pairing. If Android rejects the update, keep the installed app and check the signing identity. This preview uses the original development signing key. Requires a compatible Kautuka Gateway."
    gh release create $tag $apk -R $repo --draft --prerelease --latest=false --target $sha --title "Kautuka Android Preview · $version" --notes $notes
    gh workflow run mobile-release.yml -R $repo --ref main -f "build_run=$RunId"
}
