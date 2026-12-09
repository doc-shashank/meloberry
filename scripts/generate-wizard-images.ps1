<#
.SYNOPSIS
    Generates clean, generic 24-bit BMP gradient wizard graphics (164x314 sidebar banner
    and 55x58 header tile) for all 4 Inno Setup 6 installers.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function New-ColorFromHex {
    param([string]$Hex)
    return [System.Drawing.ColorTranslator]::FromHtml($Hex)
}

function New-GradientBmp {
    param(
        [string]$OutPath,
        [int]$Width,
        [int]$Height,
        [string]$TopHex,
        [string]$MidHex,
        [string]$BottomHex,
        [float]$Angle = 115.0
    )

    $bmp = New-Object System.Drawing.Bitmap($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $rect = New-Object System.Drawing.Rectangle(0, 0, $Width, $Height)
            $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
                $rect,
                (New-ColorFromHex $TopHex),
                (New-ColorFromHex $BottomHex),
                $Angle
            )
            try {
                $blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
                $blend.Colors = @(
                    (New-ColorFromHex $TopHex),
                    (New-ColorFromHex $MidHex),
                    (New-ColorFromHex $BottomHex)
                )
                $blend.Positions = @([float]0.0, [float]0.48, [float]1.0)
                $brush.InterpolationColors = $blend
                $g.FillRectangle($brush, $rect)
            }
            finally {
                $brush.Dispose()
            }
        }
        finally {
            $g.Dispose()
        }

        $outDir = Split-Path -Parent $OutPath
        if (-not (Test-Path $outDir)) {
            New-Item -ItemType Directory -Path $outDir -Force | Out-Null
        }
        $bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
    }
    finally {
        $bmp.Dispose()
    }
}

$specs = @(
    @{
        Name      = 'complete'
        BannerOut = Join-Path $repoRoot 'icons\wizard-banner-complete.bmp'
        SmallOut  = Join-Path $repoRoot 'icons\wizard-small-complete.bmp'
        TopHex    = '#2C1F5E'
        MidHex    = '#1B1A3A'
        BottomHex = '#0E1322'
    },
    @{
        Name      = 'gui'
        BannerOut = Join-Path $repoRoot 'icons\wizard-banner-gui.bmp'
        SmallOut  = Join-Path $repoRoot 'icons\wizard-small-gui.bmp'
        TopHex    = '#24316B'
        MidHex    = '#182147'
        BottomHex = '#0F1526'
    },
    @{
        Name      = 'cli'
        BannerOut = Join-Path $repoRoot 'icons\wizard-banner-cli.bmp'
        SmallOut  = Join-Path $repoRoot 'icons\wizard-small-cli.bmp'
        TopHex    = '#134B4A'
        MidHex    = '#113038'
        BottomHex = '#0C1A22'
    },
    @{
        Name      = 'melomg'
        BannerOut = Join-Path $repoRoot 'modules\melomg\scripts\icons\wizard-banner-melomg.bmp'
        SmallOut  = Join-Path $repoRoot 'modules\melomg\scripts\icons\wizard-small-melomg.bmp'
        TopHex    = '#562148'
        MidHex    = '#301936'
        BottomHex = '#151020'
    }
)

foreach ($s in $specs) {
    New-GradientBmp -OutPath $s.BannerOut -Width 164 -Height 314 -TopHex $s.TopHex -MidHex $s.MidHex -BottomHex $s.BottomHex -Angle 115.0
    New-GradientBmp -OutPath $s.SmallOut  -Width 55  -Height 58  -TopHex $s.TopHex -MidHex $s.MidHex -BottomHex $s.BottomHex -Angle 135.0
    Write-Host "[ok] Generated generic gradient wizard BMPs for $($s.Name)" -ForegroundColor Green
}
