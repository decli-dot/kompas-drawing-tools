# Use a running v23 instance, or pass -PrivateCad to start a dedicated one.
[CmdletBinding()]
param([switch]$PrivateCad)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    function Invoke-CheckedCommand {
        param([string]$File, [string[]]$Arguments)
        & $File @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE" }
    }
    $checks = '.\Tests\bin\Release\net48\KompasDrawingTools.Checks.exe'
    $built = '.\Source\bin\Release\net48\KompasDrawingTools.exe'
    $tested = '.\Tests\bin\Release\net48\KompasDrawingTools.exe'
    $project = [xml](Get-Content -LiteralPath '.\Source\KompasDrawingTools.csproj' -Raw)
    $version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    $out = ".\Source\bin\Release\v$version"
    $screens = ".\Tests\bin\Release\ui-$version"
    Invoke-CheckedCommand 'dotnet' @('build', '.\Source\KompasDrawingTools.csproj', '-c', 'Release')
    Invoke-CheckedCommand 'dotnet' @('build', '.\Tests\KompasDrawingTools.Checks.csproj', '-c', 'Release')
    if (-not $PrivateCad) {
        $processes = Get-Process -Name KOMPAS -ErrorAction Stop
        $versions = @($processes | ForEach-Object { $_.MainModule.FileVersionInfo.FileVersion })
        if ($versions.Count -ne 1 -or $versions[0] -notmatch '^23\.') { throw 'Run one instance of KOMPAS-3D v23.' }
        Write-Output "KOMPAS $versions"
    }
    $hash = (Get-FileHash -LiteralPath $tested -Algorithm SHA256).Hash
    Invoke-CheckedCommand $checks @('--builder-ui', $screens)
    if ($PrivateCad) { Invoke-CheckedCommand $checks @('--release-cad-private') }
    else { Invoke-CheckedCommand $checks @('--release-cad') }
    foreach ($file in $tested, $built) {
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) {
            throw 'The EXE changed during the test run.'
        }
    }
    [void][IO.Directory]::CreateDirectory((Join-Path (Get-Location) $out))
    Copy-Item -LiteralPath $tested -Destination $out
    if ((Get-FileHash -LiteralPath "$out\KompasDrawingTools.exe").Hash -ne $hash) { throw 'Copy failed.' }
    Write-Output "PASS: v$version Windows x64 release. SHA-256 $hash"
}
finally { Pop-Location }
