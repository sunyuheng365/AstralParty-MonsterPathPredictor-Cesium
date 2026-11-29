Set-StrictMode -Version Latest

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
}

function Assert-Equal {
    param($Expected, $Actual, [string]$Message)
    if ($Expected -ne $Actual) {
        throw "ASSERTION FAILED: $Message (Expected: '$Expected', Actual: '$Actual')"
    }
}

function Assert-Contains {
    param([string]$Text, [string]$Substring, [string]$Message)
    if ([string]::IsNullOrEmpty($Text) -or $Text.IndexOf($Substring, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw "ASSERTION FAILED: $Message (Missing substring: '$Substring')"
    }
}

function Assert-NoMatchingFiles {
    param([string]$Directory, [string[]]$Patterns, [string]$Message)
    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) { return }
    $found = @()
    foreach ($pat in $Patterns) {
        $items = @(Get-ChildItem -LiteralPath $Directory -Filter $pat -Force -ErrorAction SilentlyContinue)
        foreach ($it in $items) { $found += $it.Name }
    }
    if ($found.Count -gt 0) {
        throw "ASSERTION FAILED: $Message (Unexpected files: $($found -join ', '))"
    }
}

function Get-FileSha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function New-E2ETempDir {
    param([string]$Prefix)
    $path = Join-Path ([System.IO.Path]::GetTempPath()) ("mpp-e2e-$Prefix-" + [Guid]::NewGuid().ToString("N").Substring(0, 10))
    [System.IO.Directory]::CreateDirectory($path) | Out-Null
    return $path
}

function Remove-E2ETempDir {
    param([string]$Path)
    if ($Path -and (Test-Path -LiteralPath $Path)) {
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Format-Win32Arg {
    param([string]$Arg)
    if ($null -eq $Arg -or $Arg.Length -eq 0) { return '""' }
    if ($Arg -notmatch '[\s"]') { return $Arg }
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('"')
    $bs = 0
    for ($i = 0; $i -lt $Arg.Length; $i++) {
        $ch = $Arg[$i]
        if ($ch -eq '\') { $bs++ }
        elseif ($ch -eq '"') {
            [void]$sb.Append('\', $bs * 2 + 1)
            [void]$sb.Append('"')
            $bs = 0
        } else {
            if ($bs -gt 0) { [void]$sb.Append('\', $bs); $bs = 0 }
            [void]$sb.Append($ch)
        }
    }
    if ($bs -gt 0) { [void]$sb.Append('\', $bs * 2) }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function Invoke-ExternalProcess {
    param(
        [string]$FileName,
        [string[]]$Arguments,
        [string]$WorkingDirectory
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FileName
    $psi.Arguments = (($Arguments | ForEach-Object { Format-Win32Arg $_ }) -join ' ')
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    [void]$proc.Start()
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $proc.WaitForExit()
    return [pscustomobject]@{
        ExitCode = $proc.ExitCode
        StdOut   = $outTask.Result
        StdErr   = $errTask.Result
        Combined = ($outTask.Result + "`n" + $errTask.Result)
    }
}

function Invoke-PsScriptFile {
    param(
        [string]$ScriptPath,
        [string[]]$ScriptArgs = @(),
        [string]$WorkingDirectory
    )
    $allArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ScriptPath) + $ScriptArgs
    return Invoke-ExternalProcess -FileName 'powershell.exe' -Arguments $allArgs -WorkingDirectory $WorkingDirectory
}

function Invoke-PsScriptCommand {
    param(
        [string]$Command,
        [string]$WorkingDirectory
    )
    $encoded = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($Command))
    $allArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $encoded)
    return Invoke-ExternalProcess -FileName 'powershell.exe' -Arguments $allArgs -WorkingDirectory $WorkingDirectory
}

function Copy-OfflineReplaySubset {
    param(
        [string]$SourceCacheDir,
        [string]$TargetCacheDir,
        [string]$CorpusOutPath,
        [int]$Count,
        [int]$Skip = 0,
        [string]$SourceCorpusFile = $null
    )
    [System.IO.Directory]::CreateDirectory($TargetCacheDir) | Out-Null
    $ids = New-Object System.Collections.Generic.List[string]
    if ($SourceCorpusFile -and (Test-Path -LiteralPath $SourceCorpusFile -PathType Leaf)) {
        foreach ($line in Get-Content -LiteralPath $SourceCorpusFile -Encoding UTF8) {
            $t = $line.Trim()
            if ($t -and -not $t.StartsWith('#') -and (Test-Path -LiteralPath (Join-Path $SourceCacheDir $t) -PathType Leaf)) {
                [void]$ids.Add($t)
            }
        }
    } else {
        foreach ($f in (Get-ChildItem -LiteralPath $SourceCacheDir -File | Sort-Object Name)) {
            [void]$ids.Add($f.Name)
        }
    }
    $selected = @($ids | Select-Object -Skip $Skip -First $Count)
    Assert-Equal $Count $selected.Count "Offline cache must provide $Count replay files"
    foreach ($id in $selected) {
        Copy-Item -LiteralPath (Join-Path $SourceCacheDir $id) -Destination (Join-Path $TargetCacheDir $id) -Force
    }
    if ($CorpusOutPath) {
        $parent = Split-Path -Parent $CorpusOutPath
        if ($parent) { [System.IO.Directory]::CreateDirectory($parent) | Out-Null }
        [System.IO.File]::WriteAllLines($CorpusOutPath, $selected, [System.Text.UTF8Encoding]::new($false))
    }
    return $selected
}
