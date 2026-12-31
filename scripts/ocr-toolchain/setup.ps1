<#
.SYNOPSIS
  GoldSettle OCR-03 reproducible local OCR toolchain setup (Windows x64, per-user, isolated).

.DESCRIPTION
  Installs the pinned, SHA-256-verified OCR toolchain components declared in manifest.json into a
  per-user directory OUTSIDE the repository (default: %LOCALAPPDATA%\GoldSettle\ocr-toolchain):
    - Tesseract traineddata fas + eng (tesseract-ocr/tessdata_best, pinned commit) into <tools>\tessdata
    - configs/ + tessconfigs/ copied from the installed Tesseract (needed for the `tsv` config)
    - ImageMagick portable Q16 x64 (magick.exe)
    - Poppler (pdfinfo.exe, pdftoppm.exe)
    - ZBar CLI (zbarimg.exe + DLLs)
  The system Tesseract binary is only verified (version + SHA-256 recorded), never modified.
  No administrator rights, no system-wide PATH/registry changes, no MSI installers.

  Idempotent: re-running verifies existing files/hashes and skips valid downloads/extractions.
  Fails closed on any size/SHA-256 mismatch (nothing is extracted from an unverified archive).

  Local prep tooling only (card OCR-03); never touches product code, the tracker, the application
  database or private data, and never transmits receipts anywhere.
#>
[CmdletBinding()]
param(
    [string]$ToolsDir,
    [string]$ManifestPath,
    [string]$TesseractPath
)

$ErrorActionPreference = 'Stop'
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
} catch { }

$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
. (Join-Path $scriptDir 'common.ps1')

$paths = Resolve-OcrToolchainPaths -ToolsDir $ToolsDir -ScriptDir $scriptDir
if (-not $ManifestPath) { $ManifestPath = $paths.Manifest }
$manifest = Read-JsonFile -Path $ManifestPath
$toolsDirFull = $paths.ToolsDir
Assert-OutsideRepository -TargetDir $toolsDirFull -ScriptDir $scriptDir

function Write-Step([string]$Message) { Write-Host ("[ocr-toolchain] " + $Message) }

if (-not (Test-Path -LiteralPath $toolsDirFull)) { New-Item -ItemType Directory -Force -Path $toolsDirFull | Out-Null }
foreach ($d in @($paths.Downloads, $paths.Tessdata)) {
    if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
}

# ---------- 1. verify the system Tesseract binary (not modified) ----------
$tessExe = if ($TesseractPath) { $TesseractPath } else { $manifest.tesseract.binary }
if (-not (Test-Path -LiteralPath $tessExe -PathType Leaf)) {
    throw "Tesseract binary not found at $tessExe. Install Tesseract 5.x or pass -TesseractPath."
}
$tessVersion = Invoke-CapturedProcess -FilePath $tessExe -Arguments @('--version') -WorkingDirectory $toolsDirFull
$tessVersionText = Get-CombinedText $tessVersion
if ($tessVersion.ExitCode -ne 0 -or $tessVersionText -notmatch [regex]::Escape($manifest.tesseract.expectedVersion)) {
    throw "Tesseract version mismatch at $tessExe (expected $($manifest.tesseract.expectedVersion)): $tessVersionText"
}
$tessVersionLine = ($tessVersionText -split "`r?`n" | Select-Object -First 1).Trim()
$tessExeSha = Get-FileSha256Lower -Path $tessExe
Write-Step ("tesseract verified: {0} ({1})" -f $tessVersionLine, $tessExe)

# ---------- 2. copy Tesseract config dirs needed for `tsv` output into the isolated tessdata ----------
foreach ($configDir in @($manifest.tesseract.copyDirs)) {
    $src = Join-Path $manifest.tesseract.systemTessdata $configDir
    if (-not (Test-Path -LiteralPath $src -PathType Container)) {
        throw "System Tesseract config directory missing: $src"
    }
    $configTarget = Join-Path $paths.Tessdata $configDir
    if (Test-Path -LiteralPath $configTarget) { Remove-Item -Recurse -Force -LiteralPath $configTarget }
    Copy-Item -LiteralPath $src -Destination $paths.Tessdata -Recurse -Force
}
if (-not (Test-Path -LiteralPath (Join-Path $paths.Tessdata 'configs\tsv') -PathType Leaf)) {
    throw "Isolated tessdata is missing configs\tsv (required for `tesseract ... tsv`)."
}

# ---------- 3. download, verify and install each pinned artifact ----------
$installed = @{}
foreach ($item in $manifest.downloads) {
    $fileName = [System.IO.Path]::GetFileName(([Uri]$item.url).AbsolutePath)
    $cache = Join-Path $paths.Downloads $fileName
    $expectedBytes = [int64]$item.bytes
    $expectedSha = ([string]$item.sha256).ToLowerInvariant()

    if (Test-Path -LiteralPath $cache) {
        $cacheOk = ((Get-Item -LiteralPath $cache).Length -eq $expectedBytes) -and ((Get-FileSha256Lower -Path $cache) -eq $expectedSha)
        if (-not $cacheOk) {
            Write-Step ("cached {0} failed verification; re-downloading" -f $fileName)
            Remove-Item -LiteralPath $cache -Force
        }
    }
    if (-not (Test-Path -LiteralPath $cache)) {
        Write-Step ("downloading {0} -> {1}" -f $item.title, $cache)
        $part = $cache + '.part'
        if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force }
        Invoke-WebRequest -UseBasicParsing -Uri $item.url -OutFile $part
        $gotBytes = (Get-Item -LiteralPath $part).Length
        $gotSha = Get-FileSha256Lower -Path $part
        if ($gotBytes -ne $expectedBytes -or $gotSha -ne $expectedSha) {
            Remove-Item -LiteralPath $part -Force
            throw ("Checksum/size mismatch for {0}: expected {1} bytes / {2}, got {3} bytes / {4}" -f $item.id, $expectedBytes, $expectedSha, $gotBytes, $gotSha)
        }
        Move-Item -LiteralPath $part -Destination $cache -Force
    }
    Write-Step ("{0}: sha256 ok ({1})" -f $item.id, $expectedSha)

    if ($item.PSObject.Properties.Name -contains 'file') {
        # Plain file target (traineddata).
        $target = Join-Path $toolsDirFull ($item.file -replace '/', '\')
        $targetParent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $targetParent)) { New-Item -ItemType Directory -Force -Path $targetParent | Out-Null }
        $needsCopy = $true
        if (Test-Path -LiteralPath $target) {
            $needsCopy = ((Get-FileSha256Lower -Path $target) -ne $expectedSha)
        }
        if ($needsCopy) {
            Copy-Item -LiteralPath $cache -Destination $target -Force
            Write-Step ("installed {0} -> {1}" -f $item.title, $target)
        }
        if ((Get-FileSha256Lower -Path $target) -ne $expectedSha) {
            throw "Installed file hash mismatch after copy: $target"
        }
        $installed[$item.id] = $target
        continue
    }

    # Archive target: extract into a staging dir, verify required paths, then replace the target dir.
    $extractDir = Join-Path $toolsDirFull $item.extractDir
    $complete = $false
    if (Test-Path -LiteralPath $extractDir -PathType Container) {
        $complete = $true
        foreach ($rel in @($item.requiredPaths)) {
            if (-not (Test-Path -LiteralPath (Join-Path $extractDir ($rel -replace '/', '\')) -PathType Leaf)) { $complete = $false }
        }
    }
    if (-not $complete) {
        Write-Step ("extracting {0}" -f $item.title)
        $staging = Join-Path $toolsDirFull (".staging-" + $item.id + "-" + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force -Path $staging | Out-Null
        $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
        if (-not (Test-Path -LiteralPath $tar -PathType Leaf)) {
            Remove-Item -Recurse -Force -LiteralPath $staging
            throw "Windows bsdtar not found at $tar (required to extract zip/7z archives)."
        }
        $extract = Invoke-CapturedProcess -FilePath $tar -Arguments @('-xf', $cache, '-C', $staging) -WorkingDirectory $toolsDirFull
        if ($extract.ExitCode -ne 0) {
            Remove-Item -Recurse -Force -LiteralPath $staging
            throw ("Archive extraction failed for {0}: {1}" -f $item.id, (Get-CombinedText $extract))
        }
        foreach ($rel in @($item.requiredPaths)) {
            if (-not (Test-Path -LiteralPath (Join-Path $staging ($rel -replace '/', '\')) -PathType Leaf)) {
                Remove-Item -Recurse -Force -LiteralPath $staging
                throw ("Archive {0} did not contain required path {1}" -f $item.id, $rel)
            }
        }
        if (Test-Path -LiteralPath $extractDir) { Remove-Item -Recurse -Force -LiteralPath $extractDir }
        Move-Item -LiteralPath $staging -Destination $extractDir
        Write-Step ("installed {0} -> {1}" -f $item.title, $extractDir)
    } else {
        Write-Step ("already installed: {0} -> {1}" -f $item.title, $extractDir)
    }
    $installed[$item.id] = $extractDir
}

# ---------- 4. verify extracted versions and record the lock ----------
function Resolve-ToolPath([string]$componentId, [string]$relative) {
    return (Join-Path $installed[$componentId] ($relative -replace '/', '\'))
}

function Get-VersionCheck([string]$componentId, [object]$check) {
    $exe = Resolve-ToolPath $componentId $check.exe
    $result = Invoke-CapturedProcess -FilePath $exe -Arguments @($check.args) -WorkingDirectory $toolsDirFull
    $text = Get-CombinedText $result
    if ($result.ExitCode -ne 0 -or $text -notmatch [regex]::Escape([string]$check.contains)) {
        throw ("Version check failed for {0}: expected '{1}', got exit {2}: {3}" -f $exe, $check.contains, $result.ExitCode, $text)
    }
    $line = ($text -split "`r?`n" | Where-Object { $_ -match [regex]::Escape([string]$check.contains) } | Select-Object -First 1).Trim()
    return [pscustomobject]@{ Path = $exe; Line = $line; Sha256 = (Get-FileSha256Lower -Path $exe) }
}

$magickCheck = Get-VersionCheck 'imagemagick' $manifest.downloads[1].versionChecks[0]
$pdfinfoCheck = Get-VersionCheck 'poppler' $manifest.downloads[0].versionChecks[0]
$pdftoppmCheck = Get-VersionCheck 'poppler' $manifest.downloads[0].versionChecks[1]
$zbarCheck = Get-VersionCheck 'zbar' $manifest.downloads[2].versionChecks[0]

$tessdataFiles = @()
$tessdataHashes = @{}
foreach ($item in $manifest.downloads) {
    if (-not ($item.PSObject.Properties.Name -contains 'file')) { continue }
    $installedPath = $installed[$item.id]
    $tessdataFiles += [ordered]@{
        file    = [System.IO.Path]::GetFileName($item.file)
        bytes   = (Get-Item -LiteralPath $installedPath).Length
        sha256  = (Get-FileSha256Lower -Path $installedPath)
        source  = $item.version
    }
    $tessdataHashes[[System.IO.Path]::GetFileName($item.file)] = (Get-FileSha256Lower -Path $installedPath)
}

$popplerArchive = $manifest.downloads[0]
$magickArchive = $manifest.downloads[1]
$zbarArchive = $manifest.downloads[2]

$lock = [ordered]@{
    schema         = 'goldsettle-ocr-toolchain-lock-v1'
    card           = 'OCR-03'
    platform       = $manifest.platform
    installedAt    = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
    toolsDir       = $toolsDirFull
    manifestSchema = $manifest.schema
    components     = [ordered]@{
        tesseract   = [ordered]@{
            path        = $tessExe
            version     = $manifest.tesseract.expectedVersion
            versionLine = $tessVersionLine
            sha256      = $tessExeSha
        }
        tessdata    = [ordered]@{
            dir     = $paths.Tessdata
            source  = $manifest.tessdata.repository + '@' + $manifest.tessdata.commit
            files   = $tessdataFiles
            configs = @($manifest.tesseract.copyDirs)
        }
        imagemagick = [ordered]@{
            dir           = $installed['imagemagick']
            exe           = $magickCheck.Path
            versionLine   = $magickCheck.Line
            exeSha256     = $magickCheck.Sha256
            archiveSha256 = ([string]$magickArchive.sha256).ToLowerInvariant()
        }
        poppler     = [ordered]@{
            dir                 = $installed['poppler']
            pathDir             = (Join-Path $installed['poppler'] 'poppler-26.09.0\Library\bin')
            pdfinfoLine         = $pdfinfoCheck.Line
            pdfinfoSha256       = $pdfinfoCheck.Sha256
            pdftoppmLine        = $pdftoppmCheck.Line
            pdftoppmSha256      = $pdftoppmCheck.Sha256
            archiveSha256       = ([string]$popplerArchive.sha256).ToLowerInvariant()
        }
        zbar        = [ordered]@{
            dir           = $installed['zbar']
            exe           = $zbarCheck.Path
            versionLine   = $zbarCheck.Line
            exeSha256     = $zbarCheck.Sha256
            archiveSha256 = ([string]$zbarArchive.sha256).ToLowerInvariant()
        }
    }
}
$lockText = ($lock | ConvertTo-Json -Depth 8) + "`n"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($paths.Lock, $lockText, $utf8NoBom)

Write-Step ("tesseract: {0}" -f $tessVersionLine)
Write-Step ("tessdata: {0} (fas sha256 {1}, eng sha256 {2})" -f $paths.Tessdata, $tessdataHashes['fas.traineddata'], $tessdataHashes['eng.traineddata'])
Write-Step ("imagemagick: {0}" -f $magickCheck.Line)
Write-Step ("poppler: {0}; {1}" -f $pdfinfoCheck.Line, $pdftoppmCheck.Line)
Write-Step ("zbar: {0} ({1})" -f $zbarCheck.Line, $zbarCheck.Path)
Write-Step ("lock written: {0}" -f $paths.Lock)
Write-Host 'OCR toolchain setup complete.'
exit 0