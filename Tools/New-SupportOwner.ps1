# Provision a new recipient once, on the owner's Windows account. Only the public blob belongs in Git.
$ErrorActionPreference = "Stop"
$public = Join-Path $PSScriptRoot "..\Source\SupportOwner.public"
$directory = Join-Path $env:LOCALAPPDATA "KompasDrawingTools"
$file = Join-Path $directory "SupportOwner.v1.dpapi"
if ((Test-Path -LiteralPath $public) -or (Test-Path -LiteralPath $file)) {
    throw "A recipient already exists. Never regenerate a key during a build."
}
Add-Type -AssemblyName System.Security
[void][IO.Directory]::CreateDirectory($directory)
$rsa = [System.Security.Cryptography.RSACng]::new(3072)
try {
    $blob = $rsa.Key.Export([Security.Cryptography.CngKeyBlobFormat]::GenericPrivateBlob)
    $protected = [Security.Cryptography.ProtectedData]::Protect($blob, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    $outFile = [IO.File]::Open($file, [IO.FileMode]::CreateNew)
    try { $outFile.Write($protected, 0, $protected.Length) } finally { $outFile.Dispose() }
    $pub = $rsa.Key.Export([Security.Cryptography.CngKeyBlobFormat]::GenericPublicBlob)
    $outFile = [IO.File]::Open($public, [IO.FileMode]::CreateNew)
    try { $outFile.Write($pub, 0, $pub.Length) } finally { $outFile.Dispose() }
    Write-Output "Public recipient created. Export a password-protected backup using --restore-names."
} finally {
    if ($blob) { [Array]::Clear($blob, 0, $blob.Length) }
    $rsa.Dispose()
}
