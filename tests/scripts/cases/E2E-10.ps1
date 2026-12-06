param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e10'
try {
    # 10A: Verify ReplayCertifier built-in self-tests pass via freshly source-built Release binary
    $certExe = $Ctx.CertifierExe
    Assert-True (Test-Path -LiteralPath $certExe -PathType Leaf) "10A freshly built ReplayCertifier.exe missing"
    $st = Invoke-ExternalProcess -FileName $certExe -Arguments @('--self-test') -WorkingDirectory $Ctx.RepoRoot
    Assert-Equal 0 $st.ExitCode "10A ReplayCertifier --self-test failed. Output:`n$($st.Combined)"
    Assert-Contains $st.StdOut 'ReplayCertifier self-tests PASSED' "10A self-test banner"

    # 10B: Full offline local gray-test replay certification via scripts/certify-replays.ps1 (100% cached, --offline, 0 network attempts)
    $certArgs = @(
        '-ProtocolDir', $Ctx.ProtocolDir,
        '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CacheDir', $Ctx.CacheSourceDir,
        '-Concurrency', '24',
        '-Offline',
        '-CertifierExe', $certExe
    )

    $expectedCount = 0
    $corpusIdsDigest = ''
    if (-not [string]::IsNullOrWhiteSpace($Ctx.GrayCorpusFile)) {
        Assert-True (Test-Path -LiteralPath $Ctx.GrayCorpusFile -PathType Leaf) "10B explicit GrayCorpusFile missing: $($Ctx.GrayCorpusFile)"
        $validLocalIds = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        foreach ($line in Get-Content -LiteralPath $Ctx.GrayCorpusFile -Encoding UTF8) {
            $id = $line.Trim()
            if ($id -and -not $id.StartsWith('#')) {
                Assert-True (Test-ValidReplayId $id) "10B invalid replay ID in corpus file: $id"
                $resolvedPath = Resolve-OfflineCachedReplayPath -CacheDir $Ctx.CacheSourceDir -Id $id
                Assert-True ($null -ne $resolvedPath) "10B offline safety guard: corpus ID $id missing from local cache $($Ctx.CacheSourceDir)"
                [void]$validLocalIds.Add($id)
            }
        }
        $expectedCount = $validLocalIds.Count
        $sortedIds = @($validLocalIds | Sort-Object)
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $corpusIdsDigest = [BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes(($sortedIds -join "`n")))).Replace('-', '').ToLowerInvariant()
        } finally { $sha.Dispose() }
        $certArgs += @('-CorpusFile', $Ctx.GrayCorpusFile)
    } else {
        $allIds = @(Get-OfflineCachedReplayIds -CacheDir $Ctx.CacheSourceDir | Sort-Object -Unique)
        $expectedCount = $allIds.Count
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $corpusIdsDigest = [BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes(($allIds -join "`n")))).Replace('-', '').ToLowerInvariant()
        } finally { $sha.Dispose() }
    }
    $minRequired = if ($Ctx.FullGrayCorpus) { 1000 } else { 100 }
    Assert-True ($expectedCount -ge $minRequired) "10B local offline cache must have >= $minRequired replays (got $expectedCount, FullGrayCorpus=$($Ctx.FullGrayCorpus))"

    $jOut = Join-Path $tmp 'gray-full.json'
    $mOut = Join-Path $tmp 'gray-full.md'
    $certArgs += @('-JsonOut', $jOut, '-MdOut', $mOut)

    $r = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs $certArgs
    Assert-Equal 0 $r.ExitCode "10B full offline gray certification must exit 0. Output:`n$($r.Combined)"
    Assert-Contains $r.StdOut 'REPLAY CERTIFICATION PASSED' "10B stdout PASSED banner"
    $progressLines = @($r.StdOut -split "`r?`n" | Where-Object { $_ -match 'progress:' })
    Assert-True ($progressLines.Count -gt 0) "10B expected at least one progress summary line"
    $lastProgress = $progressLines[$progressLines.Count - 1]
    Assert-Contains $lastProgress 'streamed=0' "10B final progress must report streamed=0 (got: $lastProgress)"
    Assert-Contains $lastProgress 'networkAttempts=0' "10B final progress must report networkAttempts=0 (got: $lastProgress)"
    Assert-True (Test-Path -LiteralPath $jOut -PathType Leaf) "10B isolated JSON report missing"
    Assert-True (Test-Path -LiteralPath $mOut -PathType Leaf) "10B isolated Markdown report missing"
    Assert-NoMatchingFiles -Directory $tmp -Patterns @('*.tmp.*', '*.bak.*') -Message "10B no leftover temp/bak files"

    $doc = Get-Content -LiteralPath $jOut -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal $true $doc.passed "10B JSON passed flag"
    Assert-Equal $expectedCount $doc.replays.replaysAttempted "10B ReplaysAttempted"
    Assert-Equal $expectedCount $doc.replays.replaysVerified "10B ReplaysVerified"
    Assert-Equal 0 $doc.replays.downloadFailed "10B DownloadFailed == 0"
    Assert-Equal 0 $doc.replays.truncatedOrCorrupt "10B TruncatedOrCorrupt == 0"
    Assert-Equal 0 $doc.replays.parseErrors "10B ParseErrors == 0"
    Assert-Equal 0 $doc.replays.missingPredictions "10B MissingPredictions == 0"
    Assert-Equal 0 $doc.replays.outOfSupportPredictions "10B OutOfSupportPredictions == 0"
    Assert-Equal 0 $doc.replays.illegalMoveEdges "10B IllegalMoveEdges == 0"
    Assert-Equal 0 $doc.replays.unresolvedActorForks "10B UnresolvedActorForks == 0"
    Assert-Equal 0 $doc.replays.cacheWriteFailedReplays "10B CacheWriteFailedReplays == 0"
    Assert-Equal 'PASS' $doc.gates.coverageGate "10B CoverageGate PASS"
    Assert-Equal 'PASS' $doc.gates.aggroGate "10B AggroGate PASS"
    Assert-Equal 'PASS' $doc.gates.thiefGate "10B ThiefGate PASS"
    Assert-Equal 'PASS' $doc.gates.calibGate "10B CalibGate PASS"
    Assert-True ($doc.byMap.Count -ge 9) "10B expected 9 official PVE maps (got $($doc.byMap.Count))"
    Assert-True ($null -ne $doc.mechanicAudit) "10B mechanicAudit section missing from JSON report"
    Assert-Equal 0 ([long]$doc.mechanicAudit.totalMismatches) "10B mechanicAudit must have 0 mismatches in every mode"
    Assert-True ($doc.gates.mechanicGate -ne 'FAIL') "10B MechanicGate must not FAIL"

    # Stratified all-map x all-difficulty & non-vacuous mechanic audit gates (v1.2.0)
    $officialMaps = @(82007, 82008, 82010, 82012, 82013, 82014, 82015, 82016, 82017)
    $expectedVariantTriples = @(
        '82007:82007:0', '82007:82007:1', '82007:82007:2', '82007:82007:3',
        '82008:82008:0', '82008:82008:1', '82008:82008:2', '82008:82008:3',
        '82010:82010:0', '82010:82010:1', '82010:82010:2', '82010:82010:3',
        '82012:8201201:0', '82012:8201201:1', '82012:8201201:2', '82012:8201201:3',
        '82012:8201202:0', '82012:8201202:1', '82012:8201202:2', '82012:8201202:3',
        '82013:82013:0', '82013:82013:1', '82013:82013:2', '82013:82013:3',
        '82014:82014:0', '82014:82014:1', '82014:82014:2', '82014:82014:3',
        '82015:82015:0', '82015:82015:1', '82015:82015:2', '82015:82015:3',
        '82016:82016:0', '82016:82016:1', '82016:82016:2', '82016:82016:3',
        '82017:82017:0', '82017:82017:1', '82017:82017:2', '82017:82017:3'
    )
    $requiredMechanicKeys = @('swallow1043', 'crane1045', 'lonely1048', 'phoenix1053', 'nonAttackingMonsters', 'specialStopsHero')
    if ($Ctx.FullGrayCorpus) {
        Assert-Equal 'PASS' $doc.gates.mechanicGate "10B FullGrayCorpus MechanicGate must PASS"
        $mapDiffLookup = @{}
        foreach ($row in $doc.byMapDifficulty) { $mapDiffLookup[$row.cell] = [int]$row.Replays }
        $missingCells = New-Object 'System.Collections.Generic.List[string]'
        foreach ($m in $officialMaps) {
            foreach ($d in @(0, 1, 2, 3)) {
                $key = "$m`:$d"
                $cnt = if ($mapDiffLookup.ContainsKey($key)) { $mapDiffLookup[$key] } else { 0 }
                if ($cnt -lt 20) { $missingCells.Add("$key=$cnt") }
            }
        }
        Assert-Equal 0 $missingCells.Count ("10B stratified coverage gate: all 36 (MapId, Difficulty) cells must have >= 20 verified replays; short: " + ($missingCells -join ', '))

        if ($expectedCount -ge 1600) {
            $varLookup = @{}
            foreach ($row in $doc.byMapVariantDifficulty) { $varLookup[$row.cell] = [int]$row.Replays }
            $missingTriples = New-Object 'System.Collections.Generic.List[string]'
            $shortTriples = New-Object 'System.Collections.Generic.List[string]'
            # R2-L1: Identify the canonical balanced 1,600-replay fixture by its sorted-ID SHA-256 digest (not count alone!)
            $balanced1600FixtureDigest = 'c61a5bd7cf592e0e2d28f297fd00a005efd70ddd227e6cb886b9dbc38f4ea649'
            $isBalanced1600Fixture = ($corpusIdsDigest -eq $balanced1600FixtureDigest)
            foreach ($tk in $expectedVariantTriples) {
                if (-not $varLookup.ContainsKey($tk)) {
                    $missingTriples.Add($tk)
                } else {
                    $vc = $varLookup[$tk]
                    if ($isBalanced1600Fixture -and $vc -ne 40) { $shortTriples.Add("$tk=$vc") }
                    elseif (-not $isBalanced1600Fixture -and $vc -lt 20) { $shortTriples.Add("$tk=$vc") }
                }
            }
            Assert-Equal 0 $missingTriples.Count ("10B missing required (MapId, MapDifficultyId, Difficulty) triples: " + ($missingTriples -join ', '))
            Assert-Equal 0 $shortTriples.Count ("10B triple count mismatch: " + ($shortTriples -join ', '))
            if ($isBalanced1600Fixture) {
                Assert-Equal 40 $varLookup.Count "10B balanced 1600 fixture must have exactly 40 triples (got $($varLookup.Count))"
            }
            $mdText = Get-Content -LiteralPath $mOut -Raw -Encoding UTF8
            Assert-Contains $mdText '| Map:Variant:Difficulty |' "10B Markdown report must include variant strata table"
            Assert-Contains $mdText '| Effect Breakdown |' "10B Markdown report must include mechanic effect breakdown column"
            Assert-Contains $mdText '| 82012:8201201:3 |' "10B Markdown variant table must include 8201201"
            Assert-Contains $mdText '| 82012:8201202:3 |' "10B Markdown variant table must include 8201202"
        }

        $mechLookup = @{}
        foreach ($mech in $doc.mechanicAudit.mechanics) { $mechLookup[$mech.key] = $mech }
        foreach ($rk in $requiredMechanicKeys) {
            Assert-True ($mechLookup.ContainsKey($rk)) "10B mechanicAudit missing required mechanic key: $rk"
            $mech = $mechLookup[$rk]
            Assert-True ([long]$mech.opportunities -gt 0) "10B mechanicAudit.$rk must be non-vacuous (opportunities > 0)"
            Assert-True ([long]$mech.observations -gt 0) "10B mechanicAudit.$rk must have observations > 0"
            Assert-Equal 0 ([long]$mech.mismatches) "10B mechanicAudit.$rk mismatches == 0"
        }
        # R2-M15 / R2-L1: Assert positive effect-level submatches across ALL six required mechanics!
        $requiredSubChecks = @{
            'swallow1043'          = @('hasteReceipt')
            'crane1045'            = @('tpAndDamage')
            'lonely1048'           = @('grant', 'expiry')
            'phoenix1053'          = @('halfHpCrossing')
            'nonAttackingMonsters' = @('playerTileEncounter')
            'specialStopsHero'     = @('roadblockForcedStop', 'fillingStationStop', 'ownBornStop')
        }
        foreach ($mk in $requiredSubChecks.Keys) {
            $subObj = $mechLookup[$mk].subMatches
            Assert-True ($null -ne $subObj) "10B $mk must report subMatches breakdown"
            foreach ($sk in $requiredSubChecks[$mk]) {
                $sv = if ($null -ne $subObj.PSObject.Properties[$sk]) { [long]$subObj.$sk } else { 0 }
                Assert-True ($sv -gt 0) "10B $mk effect sub-category '$sk' must be non-vacuous (> 0, got $sv)"
            }
        }
    }

    # R15-M3: Require explicit non-failing Gate 5 directDamageGate and exact integer 0 directDamageAudit.totalMismatches.
    $ddGateProp = $doc.gates.PSObject.Properties['directDamageGate']
    Assert-True ($null -ne $ddGateProp -and ($ddGateProp.Value -is [string]) -and -not [string]::IsNullOrWhiteSpace($ddGateProp.Value)) "10B report missing gates.directDamageGate"
    $ddGate = [string]$ddGateProp.Value
    Assert-True ($ddGate -ceq 'PASS' -or $ddGate -ceq 'INSUFFICIENT_SAMPLE') "10B Gate 5 directDamageGate must be PASS or INSUFFICIENT_SAMPLE (got '$ddGate')"
    $ddAuditProp = $doc.PSObject.Properties['directDamageAudit']
    Assert-True ($null -ne $ddAuditProp -and $null -ne $ddAuditProp.Value) "10B report missing directDamageAudit evidence"
    $ddMismatchProp = $ddAuditProp.Value.PSObject.Properties['totalMismatches']
    $ddRaw = if ($null -ne $ddMismatchProp) { $ddMismatchProp.Value } else { $null }
    $ddIsExactInt = ($null -ne $ddRaw) -and (
        ($ddRaw -is [int]) -or ($ddRaw -is [long]) -or ($ddRaw -is [int16]) -or ($ddRaw -is [sbyte]) -or
        ($ddRaw -is [byte]) -or ($ddRaw -is [uint16]) -or ($ddRaw -is [uint32]) -or ($ddRaw -is [uint64]) -or
        (($ddRaw -is [decimal]) -and ($ddRaw -eq [decimal]::Truncate($ddRaw)) -and ($ddRaw -ge [long]::MinValue) -and ($ddRaw -le [long]::MaxValue)) -or
        ((($ddRaw -is [double]) -or ($ddRaw -is [float])) -and
         -not [double]::IsNaN([double]$ddRaw) -and -not [double]::IsInfinity([double]$ddRaw) -and
         ([double]$ddRaw -eq [math]::Truncate([double]$ddRaw)) -and
         ([double]$ddRaw -ge -9223372036854775808.0) -and ([double]$ddRaw -lt 9223372036854775808.0))
    )
    Assert-True $ddIsExactInt "10B report directDamageAudit.totalMismatches must be an exact integer (got '$ddRaw')"
    Assert-True ($ddRaw -eq 0) "10B Gate 5 directDamageAudit mismatches == 0 (got '$ddRaw')"
    $ddMismatches = [long]$ddRaw
    Assert-Equal 0 $ddMismatches "10B Gate 5 directDamageAudit mismatches == 0"
    $gateVerdicts = "coverage=$($doc.gates.coverageGate), aggro=$($doc.gates.aggroGate), thief=$($doc.gates.thiefGate), calib=$($doc.gates.calibGate), mechanic=$($doc.gates.mechanicGate), directDamage=$ddGate"
    return "SelfTests PASS + full offline stratified certification $expectedCount/$expectedCount replays across $($doc.byMap.Count) maps / $($doc.byMapDifficulty.Count) map-diff cells / $($doc.byMapVariantDifficulty.Count) variant triples (gates=[$gateVerdicts], mechanicMismatches=$($doc.mechanicAudit.totalMismatches), ddMismatches=$ddMismatches, aggro=$($doc.aggressiveDeterministic.hits)/$($doc.aggressiveDeterministic.total), thief=$($doc.thiefDeterministic.hits)/$($doc.thiefDeterministic.total), |z|<=$($doc.gates.worstAbsZ), networkAttempts=0)"
} finally {
    Remove-E2ETempDir -Path $tmp
}
