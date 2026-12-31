<#
.SYNOPSIS
  GoldSettle OCR-03 toolchain preflight: verifies the pinned, installed local OCR toolchain and
  runs the synthetic real-tool smoke.

.DESCRIPTION
  Read-only verification of the isolated toolchain installed by setup.ps1 (no downloads, no
  installs, no product code, no database, no network):
    - manifest/lock consistency and SHA-256/size of installed traineddata + cached archives
    - required binaries exist; recorded executable SHA-256 matches the lock
    - versions: tesseract (5.4.0 + fas/eng in the isolated TESSDATA_PREFIX), ImageMagick, Poppler
      (pdfinfo/pdftoppm), zbar (zbarimg)
    - PATH activation via env.ps1 resolves magick, pdfinfo, pdftoppm, zbarimg to the isolated dirs
    - synthetic smoke (smoke.py): generated receipt PNG + PDF through the exact LocalReceiptTools
      argument lists (magick -> PPM -> tesseract -l fas+eng tsv; pdfinfo/pdftoppm -> tesseract;
      zbarimg execution)

  Writes a JSON report when -JsonOut is given. Exit 0 = PASS (all checks pass), 2 = FAIL.
#>
[CmdletBinding()]
param(
    [string]$ToolsDir,
    [string]$JsonOut,
    [switch]$KeepSmoke
)

$ErrorActionPreference = 'Stop'
$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
. (Join-Path $scriptDir 'common.ps1')

$paths = Resolve-OcrToolchainPaths -ToolsDir $ToolsDir -ScriptDir $scriptDir
Assert-OutsideRepository -TargetDir $paths.ToolsDir -ScriptDir $scriptDir
$manifest = Read-JsonFile -Path $paths.Manifest

if (-not (Test-Path -LiteralPath $paths.Lock -PathType Leaf)) {
    throw "OCR toolchain is not installed (missing $($paths.Lock)). Run scripts/ocr-toolchain/setup.ps1 first."
}
$lock = Read-JsonFile -Path $paths.Lock

# Activate the isolated toolchain for this process (validates installed files, PATH, TESSDATA_PREFIX).
. (Join-Path $scriptDir 'env.ps1') -ToolsDir $ToolsDir

$checks = New-Object System.Collections.ArrayList
function Add-Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $null = $checks.Add([pscustomobject]@{ name = $Name; ok = $Ok; detail = $Detail })
    if ($Ok) { Write-Host ("PASS {0}: {1}" -f $Name, $Detail) }
    else { Write-Host ("FAIL {0}: {1}" -f $Name, $Detail) }
}

$byId = @{}
foreach ($item in $manifest.downloads) { $byId[$item.id] = $item }

Add-Check 'lock.schema' ($lock.schema -eq 'goldsettle-ocr-toolchain-lock-v1') ("schema=" + $lock.schema)
$lockToolsFull = [System.IO.Path]::GetFullPath([string]$lock.toolsDir)
Add-Check 'lock.toolsDir' ($lockToolsFull.Equals($paths.ToolsDir, [StringComparison]::OrdinalIgnoreCase)) ("lock=" + $lockToolsFull)

# ---------- Tesseract binary (system, verified only) ----------
$tessExe = [string]$lock.components.tesseract.path
$tessVersionLine = ''
$tessSha = ''
if (Test-Path -LiteralPath $tessExe -PathType Leaf) {
    $ver = Invoke-CapturedProcess -FilePath $tessExe -Arguments @('--version')
    $verText = Get-CombinedText $ver
    $tessVersionLine = ($verText -split "`r?`n" | Select-Object -First 1).Trim()
    $tessSha = Get-FileSha256Lower -Path $tessExe
    Add-Check 'tesseract.version' ($ver.ExitCode -eq 0 -and $verText -match [regex]::Escape($manifest.tesseract.expectedVersion)) ("{0} ({1})" -f $tessVersionLine, $tessExe)
    Add-Check 'tesseract.sha256_matches_lock' ($tessSha -eq ([string]$lock.components.tesseract.sha256).ToLowerInvariant()) ("sha256=" + $tessSha)
} else {
    Add-Check 'tesseract.version' $false ("missing binary: " + $tessExe)
}

# ---------- Isolated traineddata, configs ----------
$tessdataInfo = @()
foreach ($item in $manifest.downloads) {
    if (-not ($item.PSObject.Properties.Name -contains 'file')) { continue }
    $target = Join-Path $paths.ToolsDir ($item.file -replace '/', '\')
    if (Test-Path -LiteralPath $target -PathType Leaf) {
        $bytes = (Get-Item -LiteralPath $target).Length
        $sha = Get-FileSha256Lower -Path $target
        $ok = ($bytes -eq [int64]$item.bytes) -and ($sha -eq ([string]$item.sha256).ToLowerInvariant())
        Add-Check ("tessdata." + [System.IO.Path]::GetFileName($item.file)) $ok ("bytes={0} sha256={1}" -f $bytes, $sha)
        $tessdataInfo += [ordered]@{ file = [System.IO.Path]::GetFileName($item.file); bytes = $bytes; sha256 = $sha; source = [string]$item.version }
    } else {
        Add-Check ("tessdata." + [System.IO.Path]::GetFileName($item.file)) $false ("missing: " + $target)
    }
}
Add-Check 'tessdata.configs_tsv' (Test-Path -LiteralPath (Join-Path $paths.Tessdata 'configs\tsv') -PathType Leaf) ("configs dir: " + $paths.Tessdata)

# ---------- Download cache (reproducible re-setup without network) ----------
foreach ($item in $manifest.downloads) {
    $cacheName = [System.IO.Path]::GetFileName(([Uri]$item.url).AbsolutePath)
    $cache = Join-Path $paths.Downloads $cacheName
    if (Test-Path -LiteralPath $cache -PathType Leaf) {
        $bytes = (Get-Item -LiteralPath $cache).Length
        $sha = Get-FileSha256Lower -Path $cache
        $ok = ($bytes -eq [int64]$item.bytes) -and ($sha -eq ([string]$item.sha256).ToLowerInvariant())
        Add-Check ("cache." + $item.id) $ok ("bytes={0} sha256={1}" -f $bytes, $sha)
    } else {
        Add-Check ("cache." + $item.id) $false ("missing cached artifact: " + $cache)
    }
}

# ---------- Extracted archives: required paths, versions, executable hashes ----------
foreach ($item in $manifest.downloads) {
    if ($item.PSObject.Properties.Name -contains 'file') { continue }
    $extractDir = Join-Path $paths.ToolsDir $item.extractDir
    $pathsOk = $true
    $missing = @()
    foreach ($rel in @($item.requiredPaths)) {
        if (-not (Test-Path -LiteralPath (Join-Path $extractDir ($rel -replace '/', '\')) -PathType Leaf)) { $pathsOk = $false; $missing += $rel }
    }
    Add-Check ("extract." + $item.id) $pathsOk ("dir=" + $extractDir + $(if ($missing.Count) { " missing=" + ($missing -join ',') } else { '' }))
}

function Test-VersionCheck {
    param([string]$ComponentId, [object]$Check)
    $extractDir = Join-Path $paths.ToolsDir $byId[$ComponentId].extractDir
    $exe = Join-Path $extractDir ($Check.exe -replace '/', '\')
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        Add-Check ("version." + $ComponentId + "." + [System.IO.Path]::GetFileName($Check.exe)) $false ("missing: " + $exe)
        return ''
    }
    $result = Invoke-CapturedProcess -FilePath $exe -Arguments @($Check.args)
    $text = Get-CombinedText $result
    $ok = ($result.ExitCode -eq 0) -and ($text -match [regex]::Escape([string]$Check.contains)) -and ($text.Contains([string]$Check.contains))
    $line = ($text -split "`r?`n" | Where-Object { $_ -match [regex]::Escape([string]$Check.contains) } | Select-Object -First 1)
    if ($line) { $line = $line.Trim() } else { $line = '' }
    Add-Check ("version." + $ComponentId + "." + [System.IO.Path]::GetFileName($Check.exe)) $ok ("{0} ({1})" -f $line, $exe)
    return $line
}

$magickLine = Test-VersionCheck 'imagemagick' $byId['imagemagick'].versionChecks[0]
$pdfinfoLine = Test-VersionCheck 'poppler' $byId['poppler'].versionChecks[0]
$pdftoppmLine = Test-VersionCheck 'poppler' $byId['poppler'].versionChecks[1]
$zbarLine = Test-VersionCheck 'zbar' $byId['zbar'].versionChecks[0]

$magickExe = Join-Path $paths.ToolsDir 'imagemagick\magick.exe'
$pdfinfoExe = Join-Path $paths.ToolsDir 'poppler\poppler-26.09.0\Library\bin\pdfinfo.exe'
$pdftoppmExe = Join-Path $paths.ToolsDir 'poppler\poppler-26.09.0\Library\bin\pdftoppm.exe'
$zbarExe = Join-Path $paths.ToolsDir 'zbar\bin\zbarimg.exe'
$magickSha = if (Test-Path -LiteralPath $magickExe) { Get-FileSha256Lower -Path $magickExe } else { '' }
$pdfinfoSha = if (Test-Path -LiteralPath $pdfinfoExe) { Get-FileSha256Lower -Path $pdfinfoExe } else { '' }
$pdftoppmSha = if (Test-Path -LiteralPath $pdftoppmExe) { Get-FileSha256Lower -Path $pdftoppmExe } else { '' }
$zbarSha = if (Test-Path -LiteralPath $zbarExe) { Get-FileSha256Lower -Path $zbarExe } else { '' }
Add-Check 'imagemagick.sha256_matches_lock' ($magickSha -and $magickSha -eq ([string]$lock.components.imagemagick.exeSha256).ToLowerInvariant()) ("sha256=" + $magickSha)
Add-Check 'poppler.pdfinfo_sha256_matches_lock' ($pdfinfoSha -and $pdfinfoSha -eq ([string]$lock.components.poppler.pdfinfoSha256).ToLowerInvariant()) ("sha256=" + $pdfinfoSha)
Add-Check 'poppler.pdftoppm_sha256_matches_lock' ($pdftoppmSha -and $pdftoppmSha -eq ([string]$lock.components.poppler.pdftoppmSha256).ToLowerInvariant()) ("sha256=" + $pdftoppmSha)
Add-Check 'zbar.sha256_matches_lock' ($zbarSha -and $zbarSha -eq ([string]$lock.components.zbar.exeSha256).ToLowerInvariant()) ("sha256=" + $zbarSha)

# ---------- Tesseract languages via the isolated TESSDATA_PREFIX ----------
$langsInfo = ''
if (Test-Path -LiteralPath $tessExe -PathType Leaf) {
    $langs = Invoke-CapturedProcess -FilePath $tessExe -Arguments @('--list-langs')
    $langsText = Get-CombinedText $langs
    $langsInfo = ($langsText -replace "`r?`n", ' | ')
    $langLines = @($langsText -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
    $hasFas = $langLines -contains 'fas'
    $hasEng = $langLines -contains 'eng'
    $normTess = ($paths.Tessdata -replace '\\', '/').ToLowerInvariant()
    $usesIsolated = (($langsText -replace '\\', '/').ToLowerInvariant()).Contains($normTess)
    Add-Check 'tesseract.list_langs' ($langs.ExitCode -eq 0 -and $hasFas -and $hasEng -and $usesIsolated) ("fas={0} eng={1} isolated={2}: {3}" -f $hasFas, $hasEng, $usesIsolated, $langsInfo)
} else {
    Add-Check 'tesseract.list_langs' $false 'tesseract binary missing'
}

# ---------- PATH activation (what LocalReceiptTools resolves for bare tool names) ----------
foreach ($pair in @(@('magick', $magickExe), @('pdfinfo', $pdfinfoExe), @('pdftoppm', $pdftoppmExe), @('zbarimg', $zbarExe))) {
    $command = Get-Command $pair[0] -ErrorAction SilentlyContinue
    $resolved = if ($command) { [System.IO.Path]::GetFullPath($command.Source) } else { '' }
    $expected = [System.IO.Path]::GetFullPath($pair[1])
    Add-Check ("path." + $pair[0]) ($resolved -and $resolved.Equals($expected, [StringComparison]::OrdinalIgnoreCase)) ("resolved=" + $resolved)
}

# ---------- Synthetic real-tool smoke ----------
$smokeReport = $null
$smokeJsonPath = Join-Path $env:TEMP ("gs-ocr-preflight-smoke-" + [Guid]::NewGuid().ToString('N') + ".json")
$python = Get-Command python -ErrorAction SilentlyContinue
if (-not $python) {
    Add-Check 'smoke.python' $false 'python not found on PATH'
} else {
    $smokeArgs = @('-I', (Join-Path $scriptDir 'smoke.py'), '--json-out', $smokeJsonPath)
    if ($KeepSmoke) { $smokeArgs += '--keep' }
    $smokeResult = Invoke-CapturedProcess -FilePath $python.Source -Arguments $smokeArgs -WorkingDirectory $paths.ToolsDir
    $smokeText = Get-CombinedText $smokeResult
    if ($smokeText) { Write-Host $smokeText }
    if (Test-Path -LiteralPath $smokeJsonPath -PathType Leaf) {
        try { $smokeReport = Read-JsonFile -Path $smokeJsonPath } catch { $smokeReport = $null }
        Remove-Item -LiteralPath $smokeJsonPath -Force
    }
    $smokeSteps = @()
    if ($smokeReport) { $smokeSteps = @($smokeReport.steps) }
    $smokeOk = ($smokeResult.ExitCode -eq 0) -and ($null -ne $smokeReport) -and ([string]$smokeReport.ok -eq 'True' -or $smokeReport.ok -eq $true)
    Add-Check 'smoke.synthetic_real_tools' $smokeOk ("exit={0}; steps={1}; ok={2}" -f $smokeResult.ExitCode, $smokeSteps.Count, $(if ($smokeReport) { [string]$smokeReport.ok } else { 'missing' }))
    foreach ($step in $smokeSteps) {
        Add-Check ("smoke." + [string]$step.name) ([bool]$step.ok) ([string]$step.detail)
    }
}

$failed = @($checks | Where-Object { -not $_.ok })
$decision = if ($failed.Count -eq 0) { 'PASS' } else { 'FAIL' }

$report = [ordered]@{
    schema    = 'goldsettle-ocr-toolchain-preflight-v1'
    card      = 'OCR-03'
    checkedAt = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
    decision  = $decision
    toolsDir  = $paths.ToolsDir
    tools     = [ordered]@{
        tesseract   = [ordered]@{ path = $tessExe; versionLine = $tessVersionLine; sha256 = $tessSha; langs = $langsInfo }
        tessdata    = [ordered]@{ dir = $paths.Tessdata; files = $tessdataInfo }
        imagemagick = [ordered]@{ exe = $magickExe; versionLine = $magickLine; sha256 = $magickSha }
        poppler     = [ordered]@{ pdfinfoExe = $pdfinfoExe; pdfinfoLine = $pdfinfoLine; pdfinfoSha256 = $pdfinfoSha; pdftoppmExe = $pdftoppmExe; pdftoppmLine = $pdftoppmLine; pdftoppmSha256 = $pdftoppmSha }
        zbar        = [ordered]@{ exe = $zbarExe; versionLine = $zbarLine; sha256 = $zbarSha }
    }
    checks    = @($checks)
    smoke     = $smokeReport
}

if ($JsonOut) {
    $jsonText = ($report | ConvertTo-Json -Depth 12) + "`n"
    $jsonParent = Split-Path -Parent $JsonOut
    if ($jsonParent -and -not (Test-Path -LiteralPath $jsonParent)) { New-Item -ItemType Directory -Force -Path $jsonParent | Out-Null }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($JsonOut), $jsonText, $utf8NoBom)
    Write-Host ("report written: {0}" -f [System.IO.Path]::GetFullPath($JsonOut))
}

$passedCount = (@($checks | Where-Object { $_.ok })).Count
Write-Host ("Preflight: {0} ({1}/{2} checks passed)" -f $decision, $passedCount, $checks.Count)
if ($decision -eq 'PASS') { exit 0 } else { exit 2 }