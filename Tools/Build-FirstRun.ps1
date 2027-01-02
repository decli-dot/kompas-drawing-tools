# Builds the optional ZIP launcher only. It never packages or publishes the main EXE.
[CmdletBinding()]
param(
    [string]$WindowsKit,
    [string]$KitLibraries
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$inputDir = Join-Path $PSScriptRoot 'FirstRun'
$objects = Join-Path $root 'Source\obj\FirstRun'
$output = Join-Path $root 'Source\bin\Release\first-run'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Install the MSVC x86/x64 build tools.' }
$vcVersion = (Get-Content -LiteralPath "$vs\VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt" -Raw).Trim()
$vc = "$vs\VC\Tools\MSVC\$vcVersion"
if (-not $WindowsKit) {
    $WindowsKit = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10'
}
$kit = Get-ChildItem -LiteralPath "$WindowsKit\Include" -Directory |
    Where-Object { (Test-Path -LiteralPath "$($_.FullName)\um\windows.h") -and
        (Test-Path -LiteralPath "$WindowsKit\bin\$($_.Name)\x64\rc.exe") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $kit) { throw 'Install Windows SDK with the C++ headers and x86 libraries.' }
if (-not $KitLibraries) { $KitLibraries = "$WindowsKit\Lib\$($kit.Name)" }
$includes = $kit.FullName
$bin = "$WindowsKit\bin\$($kit.Name)\x64"
$compiler = "$vc\bin\Hostx64\x86\cl.exe"
$exe = Join-Path $output 'Первый запуск.exe'
[void][IO.Directory]::CreateDirectory($objects)
[void][IO.Directory]::CreateDirectory($output)
$priorPath = $env:PATH
try {
    $env:PATH = "$bin;$vc\bin\Hostx64\x86;$priorPath"
    & "$bin\rc.exe" /nologo /i "$inputDir" /i "$root\Source" /i "$includes\um" /i "$includes\shared" /fo "$objects\FirstRun.res" "$inputDir\FirstRun.rc"
    if ($LASTEXITCODE) { throw 'Failed to embed application icon.' }
    $flags = @('/nologo', '/std:c++17', '/utf-8', '/EHsc', '/O1', '/MT', '/W4', '/WX', '/guard:cf',
        "/I$vc\include", "/I$includes\ucrt", "/I$includes\shared", "/I$includes\um",
        "/Fo$objects\FirstRun.obj", "/Fe$exe", "$inputDir\FirstRun.cpp", "$objects\FirstRun.res",
        '/link', '/SUBSYSTEM:WINDOWS', '/MANIFEST:EMBED', '/DYNAMICBASE', '/NXCOMPAT', '/GUARD:CF',
        "/LIBPATH:$vc\lib\x86", "/LIBPATH:$KitLibraries\ucrt\x86", "/LIBPATH:$KitLibraries\um\x86",
        'gdi32.lib', 'dwmapi.lib', 'user32.lib', 'advapi32.lib', 'shell32.lib')
    & $compiler @flags
    if ($LASTEXITCODE) { throw 'Failed to build first-run launcher.' }
    Get-Item -LiteralPath $exe
}
finally { $env:PATH = $priorPath }
