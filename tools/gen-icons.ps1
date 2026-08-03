#!/usr/bin/env pwsh
# Regenerates every icon asset from the source-of-truth SVG (emuwren.svg).
#
#   src/Emuwren.App/Assets/emuwren.png   256x256 PNG    (general/window icon + in-app logo)
#   src/Emuwren.App/Assets/emuwren.ico   multi-res ICO  (window + .exe ApplicationIcon)
#   landing-icon.png                      512x512 PNG    (README header)
#
# The rasters are produced by tools/IconGen (renders the SVG via System.Drawing, Windows-only).
#
# Run this after editing emuwren.svg, then commit the regenerated assets.

$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot 'IconGen'
dotnet run --project $proj -c Release
