param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e10'
try {
    # 10A: Verify ReplayCertifier built-in self-tests pass via actual Release binary
    $certExe = Join-Path $Ctx.RepoRoot 'tools\ReplayCertifier\bin\Release\net8.0\ReplayCertifier.exe'
    if (-not (Test-Path -LiteralPath $certExe -PathType Leaf)) {
        $b = Invoke-ExternalProcess -FileName 'dotnet' -Arguments @('build', (Join-Path $Ctx.RepoRoot 'tools\ReplayCertifier\ReplayCertifier.csproj'), '-c', 'Release', '--nologo', '-v', 'minimal') -WorkingDirectory $Ctx.RepoRoot
        Assert-Equal 0 $b.ExitCode "10A ReplayCertifier build failed. Output:`n$($b.Combined)"
    }
    $st = Invoke-ExternalProcess -FileName $certExe -Arguments @('--self-test') -WorkingDirectory $Ctx.RepoRoot
    Assert-Equal 0 $st.ExitCode "10A ReplayCertifier --self-test failed. Output:`n$($st.Combined)"
    Assert-Contains $st.StdOut 'ReplayCertifier self-tests PASSED' "10A self-test banner"

    # 10B: Full offline local gray-test replay certification via scripts/certify-replays.ps1 (100% cached, 0 CDN calls)
    $certArgs = @(
        '-ProtocolDir', $Ctx.ProtocolDir,
        '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CacheDir', $Ctx.CacheSourceDir,
        '-Concurrency', '24'
    )

    $expectedCount = 0
    if ($Ctx.GrayCorpusFile -and (Test-Path -LiteralPath $Ctx.GrayCorpusFile -PathType Leaf)) {
        $validLocalIds = New-Object System.Collections.Generic.List[string]
        foreach ($line in Get-Content -LiteralPath $Ctx.GrayCorpusFile -Encoding UTF8) {
            $id = $line.Trim()
            if ($id -and -not $id.StartsWith('#')) {
                Assert-True (Test-Path -LiteralPath (Join-Path $Ctx.CacheSourceDir $id) -PathType Leaf) "10B offline safety guard: corpus ID $id missing from local cache $($Ctx.CacheSourceDir)"
                [void]$validLocalIds.Add($id)
            }
        }
        $expectedCount = $validLocalIds.Count
        $certArgs += @('-CorpusFile', $Ctx.GrayCorpusFile)
    } else {
        $expectedCount = @(Get-ChildItem -LiteralPath $Ctx.CacheSourceDir -File).Count
    }
    Assert-True ($expectedCount -ge 100) "10B local offline cache must have >= 100 replays (got $expectedCount)"

    $jOut = Join-Path $tmp 'gray-full.json'
    $mOut = Join-Path $tmp 'gray-full.md'
    $certArgs += @('-JsonOut', $jOut, '-MdOut', $mOut)

    $r = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs $certArgs
    Assert-Equal 0 $r.ExitCode "10B full offline gray certification must exit 0. Output:`n$($r.Combined)"
    Assert-Contains $r.StdOut 'REPLAY CERTIFICATION PASSED' "10B stdout PASSED banner"
    Assert-Contains $r.StdOut 'streamed=0' "10B must stay 100% offline (streamed=0)"
    Assert-True (Test-Path -LiteralPath $jOut -PathType Leaf) "10B isolated JSON report missing"
    Assert-True (Test-Path -LiteralPath $mOut -PathType Leaf) "10B isolated Markdown report missing"
    Assert-NoMatchingFiles -Directory $tmp -Patterns @('*.tmp.*') -Message "10B no leftover .tmp files"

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
    Assert-Equal 'PASS' $doc.gates.coverageGate "10B CoverageGate PASS"
    Assert-Equal 'PASS' $doc.gates.aggroGate "10B AggroGate PASS"
    Assert-Equal 'PASS' $doc.gates.thiefGate "10B ThiefGate PASS"
    Assert-Equal 'PASS' $doc.gates.calibGate "10B CalibGate PASS"
    Assert-True ($doc.byMap.Count -ge 9) "10B expected 9 official PVE maps (got $($doc.byMap.Count))"

    return "SelfTests PASS + full offline gray certification $expectedCount/$expectedCount replays across $($doc.byMap.Count) maps (4/4 Gates PASS, aggro=$($doc.aggressiveDeterministic.hits)/$($doc.aggressiveDeterministic.total), thief=$($doc.thiefDeterministic.hits)/$($doc.thiefDeterministic.total), |z|<=$($doc.gates.worstAbsZ), streamed=0)"
} finally {
    Remove-E2ETempDir -Path $tmp
}
