param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e06'
try {
    $cache = Join-Path $tmp 'cache'
    $corpus = Join-Path $tmp 'corpus.txt'
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cache -CorpusOutPath $corpus -Count 120 -SourceCorpusFile $Ctx.GrayCorpusFile)

    $jOut = Join-Path $tmp 'report.json'
    $mOut = Join-Path $tmp 'report.md'

    $r = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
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
    Assert-Equal 0 $r.ExitCode "E2E-06 certification should exit 0. Output:`n$($r.Combined)"
    Assert-Contains $r.StdOut 'streamed=0' "E2E-06 must stay offline"
    Assert-Contains $r.StdOut 'networkAttempts=0' "E2E-06 must make zero network attempts"

    $rawJson = [System.IO.File]::ReadAllText($jOut, [System.Text.Encoding]::UTF8)
    $rawMd = [System.IO.File]::ReadAllText($mOut, [System.Text.Encoding]::UTF8)
    Assert-True ($rawJson -notmatch '(?m):\s*(NaN|Infinity|-Infinity)\b') "JSON must never contain non-standard NaN/Infinity tokens"

    $doc = $rawJson | ConvertFrom-Json
    $parsedUtc = [DateTimeOffset]::MinValue
    Assert-True ([DateTimeOffset]::TryParse($doc.generatedAtUtc, [ref]$parsedUtc)) "generatedAtUtc must be valid ISO-8601"
    Assert-Equal $true $doc.passed "JSON passed must be true"
    Assert-True ($doc.elapsedSeconds -ge 0) "elapsedSeconds must be non-negative"

    # Replays section
    Assert-Equal 120 $doc.replays.replaysAttempted "replaysAttempted"
    Assert-Equal 120 $doc.replays.uniqueAttempted "uniqueAttempted"
    Assert-Equal 0 $doc.replays.duplicateReplays "duplicateReplays"
    Assert-Equal 120 $doc.replays.replaysVerified "replaysVerified"
    Assert-Equal 0 $doc.replays.downloadFailed "downloadFailed"
    Assert-Equal 0 $doc.replays.truncatedOrCorrupt "truncatedOrCorrupt"
    Assert-Equal 0 $doc.replays.parseErrors "parseErrors"
    Assert-Equal 0 $doc.replays.missingPredictions "missingPredictions"
    Assert-Equal 0 $doc.replays.outOfSupportPredictions "outOfSupportPredictions"
    Assert-Equal 0 $doc.replays.illegalMoveEdges "illegalMoveEdges"

    # Gates & accuracy invariants
    Assert-Equal 'PASS' $doc.gates.coverageGate "coverageGate"
    Assert-Equal 'PASS' $doc.gates.aggroGate "aggroGate"
    Assert-Equal 'PASS' $doc.gates.thiefGate "thiefGate"
    Assert-Equal 'PASS' $doc.gates.calibGate "calibGate"
    Assert-Equal 'finite' $doc.gates.worstAbsZStatus "worstAbsZStatus"
    Assert-True ($doc.gates.worstAbsZ -le $doc.gates.maxAbsZ) "worstAbsZ <= maxAbsZ"
    Assert-True ($doc.gates.evaluatedBins -ge 1) "evaluatedBins >= 1"

    $agg = $doc.aggressiveDeterministic
    Assert-True ($agg.total -ge 100 -and $agg.hits -le $agg.total) "aggro totals sane"
    $expectedAggAcc = [double]$agg.hits / [double]$agg.total
    Assert-True ([Math]::Abs([double]$agg.accuracy - $expectedAggAcc) -lt 1e-9) "aggro accuracy matches hits/total"
    Assert-True ($agg.wilson95Low -le $agg.accuracy -and $agg.accuracy -le $agg.wilson95High -and $agg.wilson95High -le 1.000001) "Wilson CI bounds accuracy"

    $thf = $doc.thiefDeterministic
    Assert-True ($thf.total -ge 10 -and $thf.hits -le $thf.total) "thief totals sane"
    Assert-True ([Math]::Abs([double]$thf.accuracy - ([double]$thf.hits / [double]$thf.total)) -lt 1e-9) "thief accuracy matches hits/total"

    # Buckets consistency
    $expectedBucketKeys = @('SpawnFork', 'ForkStart', 'PostCombatFork', 'MidWalkFork', 'PostNormalCombatMidFork', 'ThiefFork')
    $actualKeys = @($doc.buckets | ForEach-Object { $_.key })
    Assert-Equal $expectedBucketKeys.Count $actualKeys.Count "Expected 6 buckets"
    foreach ($ek in $expectedBucketKeys) {
        Assert-True ($actualKeys -contains $ek) "Missing bucket key: $ek"
    }
    $sumAggHits = 0L; $sumAggTotal = 0L
    foreach ($b in $doc.buckets) {
        Assert-Equal ($b.detTotal + $b.probTotal) $b.total "Bucket $($b.key) total == detTotal + probTotal"
        Assert-Equal ($b.detTotal - $b.detHits) $b.detMismatchCount "Bucket $($b.key) detMismatchCount"
        Assert-Equal ($b.detMismatchCount + $b.outOfSupportCount) $b.mismatchCount "Bucket $($b.key) mismatchCount"
        if ($b.key -ne 'ThiefFork') { $sumAggHits += [long]$b.detHits; $sumAggTotal += [long]$b.detTotal }
    }
    Assert-Equal $agg.hits $sumAggHits "Aggro hits equals sum of 5 aggro buckets"
    Assert-Equal $agg.total $sumAggTotal "Aggro total equals sum of 5 aggro buckets"

    # Per-map sorting and sum
    Assert-True ($doc.byMap.Count -ge 1) "byMap non-empty"
    $prevMapId = -1; $sumMapReplays = 0
    foreach ($m in $doc.byMap) {
        Assert-True ($m.mapId -gt $prevMapId) "byMap must be sorted ascending by mapId"
        Assert-True (-not [string]::IsNullOrWhiteSpace($m.mapName)) "mapName non-empty"
        $prevMapId = $m.mapId
        $sumMapReplays += [int]$m.replays
    }
    Assert-Equal $doc.replays.replaysVerified $sumMapReplays "Sum of byMap replays equals ReplaysVerified"

    # Calibration rows & FrontAudit
    Assert-True ($doc.calibration.Count -ge 1) "calibration rows non-empty"
    foreach ($c in $doc.calibration) {
        Assert-True ($c.n -ge 20) "calibration row n >= 20"
        Assert-True ([Math]::Abs(([double]$c.observed - [double]$c.predicted) - [double]$c.diff) -lt 1e-9) "calibration diff == observed - predicted"
    }
    Assert-True ($null -ne $doc.frontAudit) "frontAudit present"

    # Markdown report content parity with JSON
    Assert-Contains $rawMd '# Replay Certification Report (PASSED)' "Markdown PASSED title"
    Assert-Contains $rawMd "Verified PVE Replays**: 120 ($($doc.byMap.Count) maps," "Markdown verified count & map count"
    Assert-Contains $rawMd '| Bucket | Total | Det Hits / Total | Accuracy | Multi-Branch |' "Markdown bucket table header"
    Assert-Contains $rawMd '| Map ID | Map Name | Replays | Det Hits / Total | Accuracy | Multi-Branch |' "Markdown map table header"
    foreach ($b in $doc.buckets) { Assert-Contains $rawMd "| $($b.name) |" "Markdown contains bucket $($b.name)" }
    foreach ($m in $doc.byMap) { Assert-Contains $rawMd "| $($m.mapId) | $($m.mapName) |" "Markdown contains map $($m.mapId)" }

    return "JSON schema + 6 buckets + $($doc.byMap.Count) sorted maps + $($doc.calibration.Count) calib rows + Markdown table parity verified"
} finally {
    Remove-E2ETempDir -Path $tmp
}
