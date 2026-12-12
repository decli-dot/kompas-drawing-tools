[CmdletBinding()]
param(
    [string]$ExePath = (Join-Path $PSScriptRoot '..\Source\bin\Release\distribution\KompasDrawingTools.exe')
)

$ErrorActionPreference = 'Stop'
$exe = Get-Item -LiteralPath $ExePath
$assembly = [Reflection.AssemblyName]::GetAssemblyName($exe.FullName)
if ($assembly.Name -ne 'KompasDrawingTools' -or $exe.Length -gt 16MB) {
    throw 'Expected the KompasDrawingTools executable, up to 16 MiB.'
}
$version = $assembly.Version.ToString(3)
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe.FullName).Hash.ToLowerInvariant()
$channel = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\Source\UpdateChannel.txt')).Trim()
if ($channel -cnotmatch '^[a-f0-9]{32}$') { throw 'Invalid update channel.' }

$utf8 = New-Object System.Text.UTF8Encoding($false)
$tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd('\', '/')
$tempName = 'kompas-publish-' + [Guid]::NewGuid().ToString('N')
$work = Join-Path $tempRoot $tempName
try {
    & git clone --quiet --depth=1 "https://gist.github.com/$channel.git" $work
    if ($LASTEXITCODE -ne 0) { throw 'Cannot clone the update channel.' }
    $manifest = Join-Path $work 'release.json'
    $current = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    $asset = "$hash.b64"
    $assetPath = Join-Path $work $asset
    if (-not $current.draft) {
        $last = [version]($current.tag_name -replace '^v', '')
        if ($last -gt [version]$version) { throw 'The channel already has a newer version.' }
        if ($last -eq [version]$version -and $current.sha256 -ne $hash) {
            throw 'This version already identifies another executable. Use a new version number.'
        }
    }
    $bytes = [IO.File]::ReadAllBytes($exe.FullName)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $readHash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
    if ($readHash -ne $hash) { throw 'The executable changed while being read.' }
    [IO.File]::WriteAllText($assetPath, [Convert]::ToBase64String($bytes), $utf8)
    $meta = [ordered]@{tag_name="v$version"; sha256=$hash; size=$bytes.Length}
    [IO.File]::WriteAllText($manifest, ($meta | ConvertTo-Json -Compress), $utf8)
    & git -C $work add -- $asset release.json
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stage the release.' }
    & git -C $work diff --cached --quiet
    if ($LASTEXITCODE -eq 0) { Write-Output "v$version already published."; return }
    if ($LASTEXITCODE -ne 1) { throw 'Cannot inspect the staged release.' }
    & git -C $work -c 'user.name=KompasDrawingTools releases' -c 'user.email=release@users.noreply.github.com' commit --quiet -m "Publish v$version"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot commit the release.' }
    & git -C $work push --quiet origin HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed. Check access or a concurrent update, then retry.' }
    Write-Output "Published v$version, $($bytes.Length) bytes, SHA-256 $hash."
}
finally {
    if (Test-Path -LiteralPath $work) {
        $item = Get-Item -LiteralPath $work -Force
        if ($item.Parent.FullName.TrimEnd('\', '/') -eq $tempRoot -and $item.Name -eq $tempName -and
            -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -Recurse -Force -LiteralPath $item.FullName
        }
    }
}
