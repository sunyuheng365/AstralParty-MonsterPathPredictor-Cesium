param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e01'
try {
    # Case 1A: Small offline subset (5 replays) -> clean gate exit code 2 (InsufficientSample), zero CDN calls
    $cacheSmall = Join-Path $tmp 'cache-small'
    $corpusSmall = Join-Path $tmp 'corpus-small.txt'
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cacheSmall -CorpusOutPath $corpusSmall -Count 5 -SourceCorpusFile $Ctx.GrayCorpusFile)
    $jsonSmall = Join-Path $tmp 'out-small\cert.json'
    $mdSmall = Join-Path $tmp 'out-small\cert.md'

    $rSmall = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir,
        '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CorpusFile', $corpusSmall,
        '-CacheDir', $cacheSmall,
        '-JsonOut', $jsonSmall,
        '-MdOut', $mdSmall,
        '-Concurrency', '4',
        '-Offline'
    )
    Assert-Equal 2 $rSmall.ExitCode "Small 5-replay subset should exit 2 (InsufficientSample). Output:`n$($rSmall.Combined)"
    Assert-Contains $rSmall.StdOut 'streamed=0' "Small subset must run 100% offline (streamed=0)"
    Assert-Contains $rSmall.StdOut 'networkAttempts=0' "Small subset with -Offline must make zero network attempts"
    Assert-True (Test-Path -LiteralPath $jsonSmall -PathType Leaf) "Small subset JSON report missing"
    Assert-True (Test-Path -LiteralPath $mdSmall -PathType Leaf) "Small subset Markdown report missing"

    $jSmall = Get-Content -LiteralPath $jsonSmall -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal $false $jSmall.passed "Small subset passed flag must be false"
    Assert-Equal 5 $jSmall.replays.replaysAttempted "Small subset ReplaysAttempted"
    Assert-Equal 5 $jSmall.replays.replaysVerified "Small subset ReplaysVerified"
    Assert-Equal 0 $jSmall.replays.downloadFailed "Small subset DownloadFailed"
    Assert-Equal 0 $jSmall.replays.truncatedOrCorrupt "Small subset TruncatedOrCorrupt"
    Assert-Equal 'PASS' $jSmall.gates.coverageGate "Small subset CoverageGate must PASS"

    # Case 1B: Passing-threshold offline subset (120 real cached replays) -> exit code 0, all 4 gates PASS
    $cachePass = Join-Path $tmp 'cache-pass'
    $corpusPass = Join-Path $tmp 'corpus-pass.txt'
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cachePass -CorpusOutPath $corpusPass -Count 120 -SourceCorpusFile $Ctx.GrayCorpusFile)
    $jsonPass = Join-Path $tmp 'out-pass\cert.json'
    $mdPass = Join-Path $tmp 'out-pass\cert.md'

    $rPass = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir,
        '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CorpusFile', $corpusPass,
        '-CacheDir', $cachePass,
        '-JsonOut', $jsonPass,
        '-MdOut', $mdPass,
        '-Concurrency', '8',
        '-Offline',
        '-CertifierExe', $Ctx.CertifierExe
    )
    Assert-Equal 0 $rPass.ExitCode "120-replay offline subset should pass all 4 gates (exit 0). Output:`n$($rPass.Combined)"
    Assert-Contains $rPass.StdOut 'REPLAY CERTIFICATION PASSED' "Passing subset stdout must report PASSED"
    Assert-Contains $rPass.StdOut 'streamed=0' "Passing subset must run 100% offline (streamed=0)"
    Assert-True (Test-Path -LiteralPath $jsonPass -PathType Leaf) "Passing subset JSON report missing"
    Assert-True (Test-Path -LiteralPath $mdPass -PathType Leaf) "Passing subset Markdown report missing"

    $jPass = Get-Content -LiteralPath $jsonPass -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal $true $jPass.passed "Passing subset passed flag must be true"
    Assert-Equal 120 $jPass.replays.replaysAttempted "Passing subset ReplaysAttempted"
    Assert-Equal 120 $jPass.replays.replaysVerified "Passing subset ReplaysVerified"
    Assert-Equal 'PASS' $jPass.gates.coverageGate "Passing subset CoverageGate"
    Assert-Equal 'PASS' $jPass.gates.aggroGate "Passing subset AggroGate"
    Assert-Equal 'PASS' $jPass.gates.thiefGate "Passing subset ThiefGate"
    Assert-Equal 'PASS' $jPass.gates.calibGate "Passing subset CalibGate"

    return "5-replay exit=2 (coverage=PASS, streamed=0) + 120-replay exit=0 (4/4 gates PASS, aggro=$($jPass.aggressiveDeterministic.hits)/$($jPass.aggressiveDeterministic.total), thief=$($jPass.thiefDeterministic.hits)/$($jPass.thiefDeterministic.total))"
} finally {
    Remove-E2ETempDir -Path $tmp
}
