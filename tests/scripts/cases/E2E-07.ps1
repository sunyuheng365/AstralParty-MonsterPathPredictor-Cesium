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
$distDir = Join-Path $tmp 'dist-7b'
$distZip = Join-Path $distDir $Ctx.DistZipName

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
        '-Concurrency', '8',
        '-Offline',
        '-CertifierExe', $Ctx.CertifierExe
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

    # R7-L2: Strictly greater timestamp proves run 2 genuinely overwrote the report (not left stale!).
    Assert-True ([DateTimeOffset]::Parse($j2.generatedAtUtc) -gt [DateTimeOffset]::Parse($j1.generatedAtUtc)) "7A run 2 timestamp must strictly advance"
    Assert-Equal ($j1.replays | ConvertTo-Json -Compress -Depth 6) ($j2.replays | ConvertTo-Json -Compress -Depth 6) "7A replays metrics deterministic across repeats"
    Assert-Equal ($j1.buckets | ConvertTo-Json -Compress -Depth 6) ($j2.buckets | ConvertTo-Json -Compress -Depth 6) "7A buckets deterministic across repeats"
    Assert-Equal ($j1.byMap | ConvertTo-Json -Compress -Depth 6) ($j2.byMap | ConvertTo-Json -Compress -Depth 6) "7A byMap deterministic across repeats"
    Assert-Equal ($j1.byMapDifficulty | ConvertTo-Json -Compress -Depth 6) ($j2.byMapDifficulty | ConvertTo-Json -Compress -Depth 6) "7A byMapDifficulty deterministic across repeats"
    Assert-Equal ($j1.byMapVariantDifficulty | ConvertTo-Json -Compress -Depth 6) ($j2.byMapVariantDifficulty | ConvertTo-Json -Compress -Depth 6) "7A byMapVariantDifficulty deterministic across repeats"
    Assert-Equal ($j1.mechanicAudit | ConvertTo-Json -Compress -Depth 6) ($j2.mechanicAudit | ConvertTo-Json -Compress -Depth 6) "7A mechanicAudit deterministic across repeats"
    Assert-True ($j1.byMapDifficulty.Count -gt 0) "7A byMapDifficulty must be non-empty"
    Assert-True ($j1.byMapVariantDifficulty.Count -gt 0) "7A byMapVariantDifficulty must be non-empty"
    $requiredMechKeys7 = @('swallow1043', 'crane1045', 'lonely1048', 'phoenix1053', 'nonAttackingMonsters', 'specialStopsHero')
    $mechByKey7 = @{}
    $totalMechObs7 = [long]0
    foreach ($me in $j1.mechanicAudit.mechanics) {
        $mechByKey7[$me.key] = $me
        $totalMechObs7 += [long]$me.observations
    }
    foreach ($rk in $requiredMechKeys7) {
        Assert-True ($mechByKey7.ContainsKey($rk)) "7A mechanicAudit missing required mechanic key: $rk"
    }
    Assert-True ($totalMechObs7 -gt 0) "7A mechanicAudit must record substantive observations (> 0, got $totalMechObs7)"
    Assert-Equal 0 ([long]$j1.mechanicAudit.totalMismatches) "7A mechanicAudit must have 0 mismatches"
    Assert-True (($md1 -join "`n").Contains('| Map:Variant:Difficulty |')) "7A Markdown must contain variant strata table"
    Assert-True (($md1 -join "`n").Contains('| Effect Breakdown |')) "7A Markdown must contain mechanic effect breakdown column"
    Assert-Equal ($j1.frontAudit | ConvertTo-Json -Compress -Depth 6) ($j2.frontAudit | ConvertTo-Json -Compress -Depth 6) "7A frontAudit deterministic across repeats"
    Assert-Equal ($md1 -join "`n") ($md2 -join "`n") "7A Markdown tables deterministic across repeats"
    Assert-NoMatchingFiles -Directory $outDir -Patterns @('*.tmp.*', '*.bak.*') -Message "7A no leftover temp/bak files in report dir"

    # 7B: Repeated package.ps1 runs targeting isolated dist ZIP (never touching repo dist/)
    # R8-L4: Vary source artifact timestamps between runs and verify identical outer ZIP SHA-256 digest!
    $p1 = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'Release', '-OutputDir', $distDir)
    Assert-Equal 0 $p1.ExitCode "7B package run 1 should exit 0. Output:`n$($p1.Combined)"
    $fp1 = Get-ZipContentFingerprint -ZipPath $distZip
    $zipSha1 = (Get-FileHash -LiteralPath $distZip -Algorithm SHA256).Hash
    Assert-NoMatchingFiles -Directory $distDir -Patterns @('stage-*', '*.tmp', '*.bak') -Message "7B run 1 dist cleanup"

    # Perturb Release bin output timestamps to ensure archive hash does NOT depend on file mtimes
    $relBinDir = Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\bin\Release\netstandard2.0'
    foreach ($rf in @("$($Ctx.ModId).json", 'config.json')) {
        $rfPath = Join-Path $relBinDir $rf
        if (Test-Path -LiteralPath $rfPath -PathType Leaf) {
            [System.IO.File]::SetLastWriteTimeUtc($rfPath, [DateTime]::UtcNow.AddMinutes(-17))
        }
    }

    $p2 = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'Release', '-OutputDir', $distDir)
    Assert-Equal 0 $p2.ExitCode "7B package run 2 should exit 0. Output:`n$($p2.Combined)"
    $fp2 = Get-ZipContentFingerprint -ZipPath $distZip
    $zipSha2 = (Get-FileHash -LiteralPath $distZip -Algorithm SHA256).Hash
    Assert-NoMatchingFiles -Directory $distDir -Patterns @('stage-*', '*.tmp', '*.bak') -Message "7B run 2 dist cleanup"

    Assert-Equal $zipSha1 $zipSha2 "7B outer ZIP archive SHA-256 must be byte-for-byte deterministic across source timestamp changes"
    Assert-Equal $fp1.Count $fp2.Count "7B ZIP entry count identical across repeat runs"
    foreach ($k in $fp1.Keys) {
        Assert-True ($fp2.ContainsKey($k)) "7B run 2 missing ZIP entry: $k"
        Assert-Equal $fp1[$k] $fp2[$k] "7B entry content/hash identical for $k"
    }

    # R8-L3: Verify E2E replay discovery ignores .certifier-publish.lock and unrelated text files
    [System.IO.File]::WriteAllText((Join-Path $cache '.certifier-publish.lock'), '12345678', [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $cache 'README.txt'), 'not a replay', [System.Text.Encoding]::UTF8)
    $discovered = @(Get-OfflineCachedReplayIds -CacheDir $cache)
    Assert-Equal 25 $discovered.Count "7C E2E replay discovery must ignore lock and non-numeric files"

    return "certify-replays (2x same output path) + package.ps1 (2x byte-identical ZIP SHA-256) + lock-file discovery filter verified"
} finally {
    Remove-E2ETempDir -Path $tmp
}
