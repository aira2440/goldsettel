# Shared helpers for the GoldSettle OCR toolchain scripts (OCR-03, prep card).
# Local tooling only: no network, no database, no product code, no secrets.
# Windows PowerShell 5.1 compatible (no ternary, no ArgumentList, no null-coalescing).

function ConvertTo-ArgLine {
    param([string[]]$Arguments = @())
    $parts = @()
    foreach ($a in $Arguments) {
        if ($null -eq $a) { continue }
        if ($a -eq '') { $parts += '""'; continue }
        if ($a -notmatch '[\s"]') { $parts += $a; continue }
        $s = [regex]::Replace($a, '(\\*)"', '$1$1\"')
        $s = [regex]::Replace($s, '(\\+)$', '$1$1')
        $parts += '"' + $s + '"'
    }
    return ($parts -join ' ')
}

function Invoke-CapturedProcess {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory = (Get-Location).Path
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = (ConvertTo-ArgLine -Arguments $Arguments)
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.WorkingDirectory = $WorkingDirectory
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    [void]$p.Start()
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()
    $p.WaitForExit()
    return [pscustomobject]@{
        ExitCode = $p.ExitCode
        StdOut   = $outTask.Result
        StdErr   = $errTask.Result
    }
}

function Get-FileSha256Lower {
    param([Parameter(Mandatory = $true)][string]$Path)
    # .NET crypto directly: the workstation PSModulePath is shared with other tools and the
    # Get-FileHash cmdlet is not always autoloaded; SHA-256 must not depend on that.
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = $null
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        $hashBytes = $sha.ComputeHash($stream)
    } finally {
        if ($stream) { $stream.Dispose() }
        $sha.Dispose()
    }
    return ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToLowerInvariant()
}

function Get-CombinedText {
    param([object]$ProcessResult)
    return (($ProcessResult.StdOut + "`n" + $ProcessResult.StdErr).Trim())
}

function Resolve-OcrToolchainPaths {
    param(
        [string]$ToolsDir,
        [Parameter(Mandatory = $true)][string]$ScriptDir
    )
    if (-not $ToolsDir) {
        if ($env:GOLDSETTLE_OCR_TOOLS_DIR) { $ToolsDir = $env:GOLDSETTLE_OCR_TOOLS_DIR }
        else { $ToolsDir = Join-Path $env:LOCALAPPDATA 'GoldSettle\ocr-toolchain' }
    }
    $full = [System.IO.Path]::GetFullPath($ToolsDir)
    return [pscustomobject]@{
        ToolsDir    = $full
        Manifest    = (Join-Path $ScriptDir 'manifest.json')
        Lock        = (Join-Path $full 'toolchain.lock.json')
        Downloads   = (Join-Path $full 'downloads')
        Tessdata    = (Join-Path $full 'tessdata')
    }
}

function Read-JsonFile {
    param([Parameter(Mandatory = $true)][string]$Path)
    return (Get-Content -Raw -Encoding UTF8 -LiteralPath $Path | ConvertFrom-Json)
}

function Assert-OutsideRepository {
    param(
        [Parameter(Mandatory = $true)][string]$TargetDir,
        [Parameter(Mandatory = $true)][string]$ScriptDir
    )
    # Tool binaries and traineddata must never be installed inside the git worktree.
    $git = Get-Command git -ErrorAction SilentlyContinue
    if (-not $git) { return }
    $repoRoot = (& git -C $ScriptDir rev-parse --show-toplevel 2>$null | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0 -or -not $repoRoot) { return }
    $repoFull = [System.IO.Path]::GetFullPath($repoRoot.Trim()).TrimEnd('\')
    $targetFull = [System.IO.Path]::GetFullPath($TargetDir).TrimEnd('\')
    if ($targetFull.Equals($repoFull, [StringComparison]::OrdinalIgnoreCase) -or
        $targetFull.StartsWith($repoFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing OCR toolchain directory inside the repository: $targetFull. Use a per-user path outside the worktree (default: %LOCALAPPDATA%\GoldSettle\ocr-toolchain) or pass -ToolsDir."
    }
}