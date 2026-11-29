param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-ZipContentFingerprint {
    param([string]$ZipPath)
    $zip = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $map = @{}
            foreach ($e in ($zip.Entries | Sort-Object FullName)) {
                $s = $e.Open()
                try {
                    $hash = [BitConverter]::ToString($sha.ComputeHash($s)).Replace('-', '')
                    $map[$e.FullName] = "$($e.Length):$hash"
                } finally { $s.Dispose() }
            }
            return $map
        } finally { $sha.Dispose() }
    } finally { $zip.Dispose() }
}

$tmp = New-E2ETempDir -Prefix 'e2e07'
$distDir = Join-Path $Ctx.RepoRoot 'dist'
$distZip = Join-Path $distDir 'MonsterPathPredictor-1.0.0.zip'
$zipBackup = Join-Path $tmp 'backup-dist.zip'
$hadDistZip = Test-Path -LiteralPath $distZip -PathType Leaf
if ($hadDistZip) { Copy-Item -LiteralPath $distZip -Destination $zipBackup -Force }

try {
    # 7A: Repeated certify-replays.ps1 runs targeting identical output paths
    $cache = Join-Path $tmp 'cache'
    $corpus = Join-Path $tmp 'corpus.txt'
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cache -CorpusOutPath $corpus -Count 25 -SourceCorpusFile $Ctx.GrayCorpusFile)

    $outDir = Join-Path $tmp 'reports'
    $jOut = Join-Path $outDir 'repeat.json'
    $mOut = Join-Path $outDir 'repeat.md'
    $args7 = @(
        '-ProtocolDir', $Ctx.ProtocolDir,
        '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CorpusFile', $corpus,
        '-CacheDir', $cache,
        '-JsonOut', $jOut,
        '-MdOut', $mOut,
        '-Concurrency', '8'
    )

    $r1 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs $args7
    Assert-Equal 0 $r1.ExitCode "7A run 1 should exit 0 (25 replays pass all 4 gates). Output:`n$($r1.Combined)"
    $j1 = Get-Content -LiteralPath $jOut -Raw -Encoding UTF8 | ConvertFrom-Json
    $md1 = (Get-Content -LiteralPath $mOut -Encoding UTF8) | Where-Object { $_ -notmatch 'Verified PVE Replays' }

    Start-Sleep -Milliseconds 150
    $r2 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs $args7
    Assert-Equal 0 $r2.ExitCode "7A run 2 should exit 0. Output:`n$($r2.Combined)"
    $j2 = Get-Content -LiteralPath $jOut -Raw -Encoding UTF8 | ConvertFrom-Json
    $md2 = (Get-Content -LiteralPath $mOut -Encoding UTF8) | Where-Object { $_ -notmatch 'Verified PVE Replays' }

    Assert-True ([DateTimeOffset]::Parse($j2.generatedAtUtc) -ge [DateTimeOffset]::Parse($j1.generatedAtUtc)) "7A run 2 timestamp must advance"
    Assert-Equal ($j1.replays | ConvertTo-Json -Compress -Depth 6) ($j2.replays | ConvertTo-Json -Compress -Depth 6) "7A replays metrics deterministic across repeats"
    Assert-Equal ($j1.buckets | ConvertTo-Json -Compress -Depth 6) ($j2.buckets | ConvertTo-Json -Compress -Depth 6) "7A buckets deterministic across repeats"
    Assert-Equal ($j1.byMap | ConvertTo-Json -Compress -Depth 6) ($j2.byMap | ConvertTo-Json -Compress -Depth 6) "7A byMap deterministic across repeats"
    Assert-Equal ($j1.frontAudit | ConvertTo-Json -Compress -Depth 6) ($j2.frontAudit | ConvertTo-Json -Compress -Depth 6) "7A frontAudit deterministic across repeats"
    Assert-Equal ($md1 -join "`n") ($md2 -join "`n") "7A Markdown tables deterministic across repeats"
    Assert-NoMatchingFiles -Directory $outDir -Patterns @('*.tmp.*') -Message "7A no leftover .tmp files in report dir"

    # 7B: Repeated package.ps1 runs targeting dist ZIP
    $p1 = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'Release')
    Assert-Equal 0 $p1.ExitCode "7B package run 1 should exit 0. Output:`n$($p1.Combined)"
    $fp1 = Get-ZipContentFingerprint -ZipPath $distZip
    Assert-NoMatchingFiles -Directory $distDir -Patterns @('stage-*', '*.tmp', '*.bak') -Message "7B run 1 dist cleanup"

    $p2 = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'Release')
    Assert-Equal 0 $p2.ExitCode "7B package run 2 should exit 0. Output:`n$($p2.Combined)"
    $fp2 = Get-ZipContentFingerprint -ZipPath $distZip
    Assert-NoMatchingFiles -Directory $distDir -Patterns @('stage-*', '*.tmp', '*.bak') -Message "7B run 2 dist cleanup"

    Assert-Equal $fp1.Count $fp2.Count "7B ZIP entry count identical across repeat runs"
    foreach ($k in $fp1.Keys) {
        Assert-True ($fp2.ContainsKey($k)) "7B run 2 missing ZIP entry: $k"
        Assert-Equal $fp1[$k] $fp2[$k] "7B entry content/hash identical for $k"
    }

    return "certify-replays (2x same output path) + package.ps1 (2x overwrite) deterministic with zero leftover temp files"
} finally {
    if ($hadDistZip -and (Test-Path -LiteralPath $zipBackup -PathType Leaf)) {
        Copy-Item -LiteralPath $zipBackup -Destination $distZip -Force
    } elseif (-not $hadDistZip -and (Test-Path -LiteralPath $distZip)) {
        Remove-Item -LiteralPath $distZip -Force -ErrorAction SilentlyContinue
    }
    Remove-E2ETempDir -Path $tmp
}
