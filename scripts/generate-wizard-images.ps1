<#
.SYNOPSIS
    Generates branded 24-bit BMP wizard graphics (164x314 sidebar banner and 55x58 header icon)
    for all 4 Inno Setup 6 installers from the existing component .ico assets.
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

function Load-IconBitmap {
    param(
        [string]$IconPath,
        [int]$DesiredSize
    )
    $icon = New-Object System.Drawing.Icon($IconPath, $DesiredSize, $DesiredSize)
    try {
        return $icon.ToBitmap()
    }
    finally {
        $icon.Dispose()
    }
}

function New-WizardBannerBmp {
    param(
        [string]$IconPath,
        [string]$OutPath,
        [string]$Title,
        [string]$Subtitle,
        [string]$BgTopHex,
        [string]$BgBottomHex,
        [string]$AccentHex
    )

    $width = 164
    $height = 314
    $bmp = New-Object System.Drawing.Bitmap($width, $height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit

            $rect = New-Object System.Drawing.Rectangle(0, 0, $width, $height)
            $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
                $rect,
                (New-ColorFromHex $BgTopHex),
                (New-ColorFromHex $BgBottomHex),
                90.0
            )
            try {
                $g.FillRectangle($brush, $rect)
            }
            finally {
                $brush.Dispose()
            }

            # Top accent bar
            $accentBrush = New-Object System.Drawing.SolidBrush((New-ColorFromHex $AccentHex))
            try {
                $g.FillRectangle($accentBrush, 0, 0, $width, 5)
                $g.FillRectangle($accentBrush, 24, 152, $width - 48, 2)
            }
            finally {
                $accentBrush.Dispose()
            }

            # Centered icon
            $iconBmp = Load-IconBitmap -IconPath $IconPath -DesiredSize 96
            try {
                $iconSize = 84
                $iconX = [int](($width - $iconSize) / 2)
                $iconY = 44
                $g.DrawImage($iconBmp, $iconX, $iconY, $iconSize, $iconSize)
            }
            finally {
                $iconBmp.Dispose()
            }

            # Title & subtitle
            $titleFont = New-Object System.Drawing.Font('Segoe UI', 12, [System.Drawing.FontStyle]::Bold)
            $subFont = New-Object System.Drawing.Font('Segoe UI', 8.5, [System.Drawing.FontStyle]::Regular)
            $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 247, 250))
            $mutedBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(182, 194, 214))
            $sf = New-Object System.Drawing.StringFormat
            $sf.Alignment = [System.Drawing.StringAlignment]::Center
            try {
                $titleRect = New-Object System.Drawing.RectangleF(10, 166, ($width - 20), 44)
                $g.DrawString($Title, $titleFont, $whiteBrush, $titleRect, $sf)

                $subRect = New-Object System.Drawing.RectangleF(10, 214, ($width - 20), 60)
                $g.DrawString($Subtitle, $subFont, $mutedBrush, $subRect, $sf)
            }
            finally {
                $titleFont.Dispose()
                $subFont.Dispose()
                $whiteBrush.Dispose()
                $mutedBrush.Dispose()
                $sf.Dispose()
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

function New-WizardSmallBmp {
    param(
        [string]$IconPath,
        [string]$OutPath
    )

    $width = 55
    $height = 58
    $bmp = New-Object System.Drawing.Bitmap($width, $height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.Clear([System.Drawing.Color]::White)

            $iconBmp = Load-IconBitmap -IconPath $IconPath -DesiredSize 48
            try {
                $iconSize = 44
                $iconX = [int](($width - $iconSize) / 2)
                $iconY = [int](($height - $iconSize) / 2)
                $g.DrawImage($iconBmp, $iconX, $iconY, $iconSize, $iconSize)
            }
            finally {
                $iconBmp.Dispose()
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
        Name        = 'complete'
        Icon        = Join-Path $repoRoot 'icons\meloberry-complete.ico'
        BannerOut   = Join-Path $repoRoot 'icons\wizard-banner-complete.bmp'
        SmallOut    = Join-Path $repoRoot 'icons\wizard-small-complete.bmp'
        Title       = "Meloberry`nComplete"
        Subtitle    = "GUI Studio, CLI`n& MELOMG"
        BgTop       = '#1B1633'
        BgBottom    = '#101424'
        Accent      = '#9B6BFF'
    },
    @{
        Name        = 'gui'
        Icon        = Join-Path $repoRoot 'icons\meloberry-gui.ico'
        BannerOut   = Join-Path $repoRoot 'icons\wizard-banner-gui.bmp'
        SmallOut    = Join-Path $repoRoot 'icons\wizard-small-gui.bmp'
        Title       = "Meloberry`nGUI Studio"
        Subtitle    = "Desktop Workspace`n& Study Renderer"
        BgTop       = '#1B1836'
        BgBottom    = '#101628'
        Accent      = '#7B8BFF'
    },
    @{
        Name        = 'cli'
        Icon        = Join-Path $repoRoot 'icons\meloberry-cli.ico'
        BannerOut   = Join-Path $repoRoot 'icons\wizard-banner-cli.bmp'
        SmallOut    = Join-Path $repoRoot 'icons\wizard-small-cli.bmp'
        Title       = "Meloberry`nCLI (mby)"
        Subtitle    = "Portable .NET 10`nStudy Pipeline"
        BgTop       = '#14232E'
        BgBottom    = '#0D1720'
        Accent      = '#3EC9A7'
    },
    @{
        Name        = 'melomg'
        Icon        = Join-Path $repoRoot 'modules\melomg\scripts\icons\melomg.ico'
        BannerOut   = Join-Path $repoRoot 'modules\melomg\scripts\icons\wizard-banner-melomg.bmp'
        SmallOut    = Join-Path $repoRoot 'modules\melomg\scripts\icons\wizard-small-melomg.bmp'
        Title       = "Meloberry`nMELOMG"
        Subtitle    = "PDF Figure & Text`nExtraction Engine"
        BgTop       = '#24172D'
        BgBottom    = '#14111F'
        Accent      = '#E06C9F'
    }
)

foreach ($s in $specs) {
    if (-not (Test-Path $s.Icon)) {
        throw "Source icon not found: $($s.Icon)"
    }
    New-WizardBannerBmp -IconPath $s.Icon -OutPath $s.BannerOut -Title $s.Title -Subtitle $s.Subtitle -BgTopHex $s.BgTop -BgBottomHex $s.BgBottom -AccentHex $s.Accent
    New-WizardSmallBmp -IconPath $s.Icon -OutPath $s.SmallOut
    Write-Host "[ok] Generated wizard BMPs for $($s.Name)" -ForegroundColor Green
}
