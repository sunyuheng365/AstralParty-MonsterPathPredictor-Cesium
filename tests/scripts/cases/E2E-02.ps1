param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e02'
try {
    $cache = Join-Path $tmp 'cache'
    $corpus = Join-Path $tmp 'corpus.txt'
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cache -CorpusOutPath $corpus -Count 2 -SourceCorpusFile $Ctx.GrayCorpusFile)

    $outDir = Join-Path $tmp 'out'
    $jOut = Join-Path $outDir 'r.json'
    $mOut = Join-Path $outDir 'r.md'
    $fastFlags = @('-Offline', '-CertifierExe', $Ctx.CertifierExe)

    # 2A: Missing -ProtocolDir -> clean exit code 1 (not unhandled CLR crash) with ERROR message
    $missingProto = Join-Path $tmp 'does-not-exist-proto'
    $r2a = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $missingProto, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2a.ExitCode "Missing -ProtocolDir should exit cleanly with code 1. Output:`n$($r2a.Combined)"
    Assert-Contains $r2a.Combined 'ERROR:' "Missing -ProtocolDir should print clear ERROR message. Output:`n$($r2a.Combined)"
    Assert-True ($r2a.Combined -notmatch 'Unhandled exception') "Missing -ProtocolDir must not crash with unhandled exception"
    Assert-True (-not (Test-Path -LiteralPath $jOut)) "No JSON output should be created on failure"

    # 2B: Non-existent -Maps file -> exit code 1
    $missingMap = Join-Path $tmp 'no-such-map.json'
    $r2b = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $missingMap,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2b.ExitCode "Missing -Maps should exit 1"
    Assert-Contains $r2b.Combined 'not found' "Missing -Maps error text"

    # 2C: Malformed JSON map file + empty valid JSON map file -> exit code 1
    $badJson = Join-Path $tmp 'bad-map.json'
    [System.IO.File]::WriteAllText($badJson, '{ "broken": [ ', [System.Text.UTF8Encoding]::new($false))
    $r2c1 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $badJson,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2c1.ExitCode "Malformed map JSON should exit 1"
    Assert-Contains $r2c1.Combined 'Failed to load --maps' "Malformed map JSON error text"

    $emptyMap = Join-Path $tmp 'empty-map.json'
    [System.IO.File]::WriteAllText($emptyMap, '{}', [System.Text.UTF8Encoding]::new($false))
    $r2c2 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $emptyMap,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2c2.ExitCode "Empty map JSON should exit 1"
    Assert-Contains $r2c2.Combined 'no valid map definitions' "Empty map JSON error text"

    # 2D: Invalid replay ID in -CorpusFile -> fails before any cache/network access
    $badCorpus = Join-Path $tmp 'bad-corpus.txt'
    [System.IO.File]::WriteAllText($badCorpus, "not-a-valid-id`n", [System.Text.UTF8Encoding]::new($false))
    $r2d = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $badCorpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2d.ExitCode "Invalid replay ID in corpus should exit 1"
    Assert-Contains $r2d.Combined 'Invalid replay ID' "Invalid corpus ID error text"

    # 2E: -SaveCache without -CacheDir -> rejected before execution
    $r2e = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-SaveCache', '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2e.ExitCode "-SaveCache without -CacheDir should exit 1"
    Assert-Contains $r2e.Combined '--save-cache requires --cache-dir' "-SaveCache error text"

    # 2F: Whitespace/comma-only -Maps & out-of-range -Concurrency/-Limit
    $r2f1 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', ' , ',
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-True ($r2f1.ExitCode -ne 0) "Whitespace-only -Maps must fail"

    $r2f2 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-Concurrency', '0', '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-True ($r2f2.ExitCode -ne 0) "-Concurrency 0 must fail"

    $r2f3 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-Limit', '-1', '-JsonOut', $jOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-True ($r2f3.ExitCode -ne 0) "-Limit -1 must fail"

    # 2G: Conflicting output paths (-JsonOut == -MdOut, -JsonOut == -CorpusFile, -MdOut inside -CacheDir, -JsonOut is existing dir)
    $r2g1 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', $jOut
    ) + $fastFlags)
    Assert-Equal 1 $r2g1.ExitCode "Same -JsonOut and -MdOut should exit 1"

    $r2g2 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $corpus, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2g2.ExitCode "-JsonOut overwriting -CorpusFile should exit 1"

    $r2g3 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $jOut, '-MdOut', (Join-Path $cache 'report.md')
    ) + $fastFlags)
    Assert-Equal 1 $r2g3.ExitCode "-MdOut inside -CacheDir should exit 1"

    $existingDirOut = Join-Path $tmp 'dir-as-json-out'
    [System.IO.Directory]::CreateDirectory($existingDirOut) | Out-Null
    $r2g4 = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs (@(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $existingDirOut, '-MdOut', $mOut
    ) + $fastFlags)
    Assert-Equal 1 $r2g4.ExitCode "Existing directory as -JsonOut should exit cleanly with code 1. Output:`n$($r2g4.Combined)"
    Assert-Contains $r2g4.Combined 'ERROR:' "Existing directory as -JsonOut should print clear ERROR. Output:`n$($r2g4.Combined)"
    Assert-True ($r2g4.Combined -notmatch 'Unhandled exception') "Existing directory as -JsonOut must not crash with unhandled exception"
    Assert-True (-not (Test-Path -LiteralPath $mOut)) "No partial MD output should be created when -JsonOut is a directory"

    return "12 negative/validation failure cases verified cleanly (exit=1, no unhandled crashes, no stray outputs)"
} finally {
    Remove-E2ETempDir -Path $tmp
}
