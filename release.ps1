# Signs publish\DeskBridge.exe and, with -Publish, uploads it as a GitHub release.
# The signing key never leaves this Windows account and is not on GitHub.
param([string]$NotesFile, [switch]$Publish, [switch]$ShowPublicKey)
$ErrorActionPreference = 'Stop'
$keyFile = Join-Path $HOME '.desk-bridge\release-key.dat'
$ecdsa = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
if (Test-Path $keyFile) {
    $read = 0
    $ecdsa.ImportPkcs8PrivateKey([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile), $null, 'CurrentUser'), [ref]$read)
} elseif ($ShowPublicKey) {
    New-Item -ItemType Directory -Force (Split-Path $keyFile) | Out-Null
    [IO.File]::WriteAllBytes($keyFile, [Security.Cryptography.ProtectedData]::Protect($ecdsa.ExportPkcs8PrivateKey(), $null, 'CurrentUser'))
} else { throw "No signing key at $keyFile" }
if ($ShowPublicKey) { [Convert]::ToBase64String($ecdsa.ExportSubjectPublicKeyInfo()); return }

$exe = Join-Path $PSScriptRoot 'publish\DeskBridge.exe'
$version = ([version](Get-Item $exe).VersionInfo.FileVersion).ToString(3)
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$payload = "desk-bridge-release-v1|$version|$((Get-Item $exe).Length)|$hash"
$signature = $ecdsa.SignData([Text.Encoding]::UTF8.GetBytes($payload), [Security.Cryptography.HashAlgorithmName]::SHA256)
[IO.File]::WriteAllText("$exe.sig", [Convert]::ToBase64String($signature))
"signed $version $hash"

if ($Publish) {
    if (git -C $PSScriptRoot status --porcelain) { throw 'Commit your changes first' }
    $head = git -C $PSScriptRoot rev-parse HEAD
    if (-not (Get-Item $exe).VersionInfo.ProductVersion.EndsWith($head)) { throw 'The exe was not built from the current commit' }
    gh release create "v$version" $exe "$exe.sig" -R sunsangnim/desk-bridge --target $head --title "Desk Bridge $version" --notes-file $NotesFile
    if ($LASTEXITCODE) { throw 'Upload failed' }
}
