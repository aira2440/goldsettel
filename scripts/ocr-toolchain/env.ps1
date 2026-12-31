# Dot-source to activate the isolated GoldSettle OCR toolchain for the current PowerShell session:
#   . scripts/ocr-toolchain/env.ps1 [-ToolsDir <dir>] [-ReceiptTools]
# Sets TESSDATA_PREFIX to the isolated tessdata dir and prepends the portable tool dirs to PATH.
# Does not change any system/user-wide environment variable or registry setting;
# pass -ReceiptTools to also set GOLDSETTLE_TEST_RECEIPT_TOOLS=1 for S09 real-tool tests.
[CmdletBinding()]
param(
    [string]$ToolsDir,
    [switch]$ReceiptTools
)

$ErrorActionPreference = 'Stop'
$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
. (Join-Path $scriptDir 'common.ps1')

$paths = Resolve-OcrToolchainPaths -ToolsDir $ToolsDir -ScriptDir $scriptDir
$toolsDirFull = $paths.ToolsDir
Assert-OutsideRepository -TargetDir $toolsDirFull -ScriptDir $scriptDir

$manifest = Read-JsonFile -Path $paths.Manifest
foreach ($required in @((Join-Path $paths.Tessdata 'fas.traineddata'), (Join-Path $paths.Tessdata 'eng.traineddata'), $paths.Lock)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "OCR toolchain is not installed in $toolsDirFull (missing $required). Run scripts/ocr-toolchain/setup.ps1 first."
    }
}

$pathDirs = @()
foreach ($item in $manifest.downloads) {
    if ($item.PSObject.Properties.Name -contains 'pathDir' -and $item.pathDir) {
        $dir = Join-Path $toolsDirFull ($item.pathDir -replace '/', '\')
        if (-not (Test-Path -LiteralPath $dir -PathType Container)) {
            throw "OCR toolchain component directory missing: $dir. Run scripts/ocr-toolchain/setup.ps1 first."
        }
        $pathDirs += $dir
    }
}

# Prepend tool dirs to PATH in manifest order (magick, poppler, zbar), removing duplicates.
$currentEntries = @($env:PATH -split ';' | Where-Object { $_ -ne '' })
$filtered = @($currentEntries | Where-Object { $entry = $_; -not ($pathDirs | Where-Object { $_.Equals($entry.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase) }) })
$env:PATH = (($pathDirs + $filtered) -join ';')
$env:TESSDATA_PREFIX = $paths.Tessdata
$env:GOLDSETTLE_OCR_TOOLS_DIR = $toolsDirFull
if ($ReceiptTools) { $env:GOLDSETTLE_TEST_RECEIPT_TOOLS = '1' }

Write-Host ("[ocr-toolchain] TESSDATA_PREFIX={0}" -f $env:TESSDATA_PREFIX)
Write-Host ("[ocr-toolchain] PATH prepended: {0}" -f ($pathDirs -join ';'))