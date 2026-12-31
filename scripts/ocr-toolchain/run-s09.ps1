<#
.SYNOPSIS
  Runs the existing S09 real-tool test (S09RealPdfAndLocalOcrSmoke) against the isolated OCR
  toolchain activated from scripts/ocr-toolchain/env.ps1.

.DESCRIPTION
  Equivalent to:
    . scripts/ocr-toolchain/env.ps1 -ReceiptTools
    dotnet test tests/GoldSettle.Tests --filter "FullyQualifiedName~S09RealPdfAndLocalOcrSmoke"

  Sets GOLDSETTLE_TEST_RECEIPT_TOOLS=1 (process-local only), TESSDATA_PREFIX=<tools>\tessdata and
  prepends the isolated tool directories to PATH for the test process. The test builds its own
  synthetic PDFs; no private receipts, no database, no network. No full backend suite or L3-real
  round is run by this script.

  Exit code: the dotnet test exit code (0 = pass).
#>
[CmdletBinding()]
param(
    [string]$ToolsDir,
    [string]$LogDir,
    [string]$Filter = 'FullyQualifiedName~S09RealPdfAndLocalOcrSmoke'
)

$ErrorActionPreference = 'Stop'
$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
. (Join-Path $scriptDir 'common.ps1')
. (Join-Path $scriptDir 'env.ps1') -ToolsDir $ToolsDir -ReceiptTools

$repoRoot = Split-Path -Parent (Split-Path -Parent $scriptDir)
$dotnet = Get-Command dotnet -ErrorAction Stop
$lockPath = Join-Path $env:GOLDSETTLE_OCR_TOOLS_DIR 'toolchain.lock.json'
$tessExe = if (Test-Path -LiteralPath $lockPath -PathType Leaf) {
    (Read-JsonFile -Path $lockPath).components.tesseract.path
} else {
    (Read-JsonFile -Path (Join-Path $scriptDir 'manifest.json')).tesseract.binary
}
$langs = Invoke-CapturedProcess -FilePath $tessExe -Arguments @('--list-langs') -WorkingDirectory $repoRoot
$langsText = Get-CombinedText $langs
$langLines = @($langsText -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
if ($langs.ExitCode -ne 0 -or -not ($langLines -contains 'fas') -or -not ($langLines -contains 'eng')) {
    throw ("Tesseract fas+eng not available in isolated TESSDATA_PREFIX={0}: {1}" -f $env:TESSDATA_PREFIX, $langsText)
}
if ($env:GOLDSETTLE_TEST_RECEIPT_TOOLS -ne '1') { throw 'GOLDSETTLE_TEST_RECEIPT_TOOLS was not set to 1' }

$arguments = @('test', 'tests/GoldSettle.Tests', '--filter', $Filter, '--logger', 'console;verbosity=normal')
Write-Host ("[ocr-toolchain] GOLDSETTLE_TEST_RECEIPT_TOOLS={0}" -f $env:GOLDSETTLE_TEST_RECEIPT_TOOLS)
Write-Host ("[ocr-toolchain] TESSDATA_PREFIX={0}" -f $env:TESSDATA_PREFIX)
Write-Host ("[ocr-toolchain] dotnet {0}" -f ($arguments -join ' '))

$result = Invoke-CapturedProcess -FilePath $dotnet.Source -Arguments $arguments -WorkingDirectory $repoRoot
$combined = Get-CombinedText $result
Write-Host $combined
if ($LogDir) {
    if (-not (Test-Path -LiteralPath $LogDir)) { New-Item -ItemType Directory -Force -Path $LogDir | Out-Null }
    $logPath = Join-Path $LogDir 's09-real-tool.log'
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($logPath), $combined + "`n", $utf8NoBom)
    Write-Host ("[ocr-toolchain] log written: {0}" -f [System.IO.Path]::GetFullPath($logPath))
}
exit $result.ExitCode