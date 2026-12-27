# Regenerate the Windows icon after editing the 96-unit mark in the README cover.
# Uses the Windows desktop libraries. Run with PowerShell in STA mode.
using namespace System.Windows
using namespace System.Windows.Media
using namespace System.Windows.Media.Imaging

param([string]$OutputPath = (Join-Path $PSScriptRoot '..\Source\DrawingTools.ico'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore
[xml]$cover = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\docs\images\overview.svg') -Encoding UTF8 -Raw
$mark = $cover.svg.g | Where-Object { $_.id -eq 'mark' }
if ($mark.path.Count -ne 2 -or -not $mark.stroke) {
    throw 'Expected the open profile and circular bore in #mark.'
}

# The shell may place the same transparent icon on a light or a dark background.
$ink = [BrushConverter]::new().ConvertFromString('#366BF1')
function New-LogoVisual([int]$Size) {
    $visual = [DrawingVisual]::new()
    $draw = $visual.RenderOpen()
    try {
        foreach ($path in $mark.path) {
            $width = [double]$path.'stroke-width'
            # Keep the outline and the smaller bore legible at caption-bar sizes.
            $minPixels = if ($width -ge 5) { 1.65 } else { 1.35 }
            $pen = [Pen]::new($ink, [Math]::Max($width, $minPixels * 96 / $Size))
            $draw.DrawGeometry($null, $pen, [Geometry]::Parse($path.d))
        }
    } finally { $draw.Close() }
    return $visual
}

# PNG frames share the same silhouette from the caption bar to Explorer.
$sizes = 16,20,24,32,40,48,56,64,70,84,96,112,128,256
$bytes = [IO.MemoryStream]::new()
$icon = [IO.BinaryWriter]::new($bytes)
try {
    $icon.Write([uint16]0)
    $icon.Write([uint16]1)
    $icon.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $frame = [RenderTargetBitmap]::new($size,$size,$size,$size,[PixelFormats]::Pbgra32)
        $frame.Render((New-LogoVisual -Size $size))
        $png = [PngBitmapEncoder]::new()
        $png.Frames.Add([BitmapFrame]::Create($frame))
        $index = $bytes.Position
        $bytes.Position = $offset
        $png.Save($bytes)
        $length = $bytes.Position - $offset
        $bytes.Position = $index
        $icon.Write([byte]($size % 256))
        $icon.Write([byte]($size % 256))
        $icon.Write([uint16]0)
        $icon.Write([uint16]1)
        $icon.Write([uint16]32)
        $icon.Write([uint32]$length)
        $icon.Write([uint32]$offset)
        $offset += $length
    }
    [IO.File]::WriteAllBytes($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath), $bytes.ToArray())
} finally { $icon.Dispose() }
