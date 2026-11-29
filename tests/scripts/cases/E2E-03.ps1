param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e03'
try {
    $cache = Join-Path $tmp 'cache'
    $corpus = Join-Path $tmp 'corpus.txt'
    $ids = Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cache -CorpusOutPath $corpus -Count 4 -SourceCorpusFile $Ctx.GrayCorpusFile

    # 3A: -Maps passed as a PowerShell string[] array
    $j3a = Join-Path $tmp 'out-3a\r.json'
    $m3a = Join-Path $tmp 'out-3a\r.md'
    $qScript = Format-PsSingleQuoted $Ctx.CertifyScript
    $qProto = Format-PsSingleQuoted $Ctx.ProtocolDir
    $qMapMain = Format-PsSingleQuoted $Ctx.MapMain
    $qMap82016 = Format-PsSingleQuoted $Ctx.Map82016
    $qCorpus = Format-PsSingleQuoted $corpus
    $qCache = Format-PsSingleQuoted $cache
    $qExe = Format-PsSingleQuoted $Ctx.CertifierExe
    $cmd3a = "& $qScript -ProtocolDir $qProto -Maps @($qMapMain, $qMap82016) -CorpusFile $qCorpus -CacheDir $qCache -JsonOut $(Format-PsSingleQuoted $j3a) -MdOut $(Format-PsSingleQuoted $m3a) -Concurrency 4 -Offline -CertifierExe $qExe; exit `$LASTEXITCODE"
    $r3a = Invoke-PsScriptCommand -Command $cmd3a -WorkingDirectory $Ctx.RepoRoot
    Assert-Equal 2 $r3a.ExitCode "3A array -Maps should evaluate cleanly (exit 2). Output:`n$($r3a.Combined)"
    Assert-Contains $r3a.StdOut 'networkAttempts=0' "3A must run offline with 0 network attempts"
    $o3a = Get-Content -LiteralPath $j3a -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal 4 $o3a.replays.replaysVerified "3A verified count"

    # 3B: Existing map file whose filename literally contains a comma
    $commaMap = Join-Path $tmp 'map,82016.json'
    Copy-Item -LiteralPath $Ctx.Map82016 -Destination $commaMap -Force
    $j3b = Join-Path $tmp 'out-3b\r.json'
    $m3b = Join-Path $tmp 'out-3b\r.md'
    $cmd3b = "& $qScript -ProtocolDir $qProto -Maps @($qMapMain, $(Format-PsSingleQuoted $commaMap)) -CorpusFile $qCorpus -CacheDir $qCache -JsonOut $(Format-PsSingleQuoted $j3b) -MdOut $(Format-PsSingleQuoted $m3b) -Limit 2 -Offline -CertifierExe $qExe; exit `$LASTEXITCODE"
    $r3b = Invoke-PsScriptCommand -Command $cmd3b -WorkingDirectory $Ctx.RepoRoot
    Assert-Equal 2 $r3b.ExitCode "3B literal comma filename in -Maps should succeed (exit 2). Output:`n$($r3b.Combined)"
    $o3b = Get-Content -LiteralPath $j3b -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal 2 $o3b.replays.replaysAttempted "3B -Limit 2 must cap attempted replays"
    Assert-Equal 2 $o3b.replays.replaysVerified "3B -Limit 2 verified count"

    # 3C: -CorpusFile with comments, blank lines, whitespace, and duplicate IDs
    $messyCorpus = Join-Path $tmp 'messy-corpus.txt'
    $messyLines = @(
        '# offline test corpus comment',
        '',
        "  $($ids[0])  ",
        $ids[1],
        $ids[0],
        '   # indented comment',
        $ids[2]
    )
    [System.IO.File]::WriteAllLines($messyCorpus, $messyLines, [System.Text.UTF8Encoding]::new($false))
    $j3c = Join-Path $tmp 'out-3c\r.json'
    $m3c = Join-Path $tmp 'out-3c\r.md'
    $r3c = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CorpusFile', $messyCorpus, '-CacheDir', $cache, '-JsonOut', $j3c, '-MdOut', $m3c,
        '-Offline', '-CertifierExe', $Ctx.CertifierExe
    )
    Assert-Equal 2 $r3c.ExitCode "3C messy corpus should evaluate cleanly (exit 2). Output:`n$($r3c.Combined)"
    $o3c = Get-Content -LiteralPath $j3c -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal 3 $o3c.replays.replaysAttempted "3C deduplicated corpus should attempt 3 unique IDs"
    Assert-Equal 0 $o3c.replays.duplicateReplays "3C DuplicateReplays must be 0"

    # 3D: -CacheDir discovery without -CorpusFile (mixed flat + nested <id>/<id> layout) + -Limit 0 + -SaveCache
    $mixedCache = Join-Path $tmp 'mixed-cache'
    [System.IO.Directory]::CreateDirectory($mixedCache) | Out-Null
    Copy-Item -LiteralPath (Join-Path $cache $ids[0]) -Destination (Join-Path $mixedCache $ids[0]) -Force
    $nestedDir = Join-Path $mixedCache $ids[1]
    [System.IO.Directory]::CreateDirectory($nestedDir) | Out-Null
    Copy-Item -LiteralPath (Join-Path $cache $ids[1]) -Destination (Join-Path $nestedDir $ids[1]) -Force
    $j3d = Join-Path $tmp 'out-3d\r.json'
    $m3d = Join-Path $tmp 'out-3d\r.md'
    $r3d = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CacheDir', $mixedCache, '-Limit', '0', '-SaveCache', '-JsonOut', $j3d, '-MdOut', $m3d,
        '-Offline', '-CertifierExe', $Ctx.CertifierExe
    )
    Assert-Equal 2 $r3d.ExitCode "3D cache-only discovery + -Limit 0 + -SaveCache should evaluate cleanly. Output:`n$($r3d.Combined)"
    Assert-Contains $r3d.StdOut 'networkAttempts=0' "3D must stay offline"
    $o3d = Get-Content -LiteralPath $j3d -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal 2 $o3d.replays.replaysAttempted "3D should discover both flat and nested cached replays"
    Assert-Equal 2 $o3d.replays.replaysVerified "3D should verify both discovered replays"

    # 3E: Optional output suppression (-MdOut '' disables Markdown; -JsonOut '' disables JSON)
    $j3e = Join-Path $tmp 'out-3e\only.json'
    $qCommaMaps = Format-PsSingleQuoted "$($Ctx.MapMain),$($Ctx.Map82016)"
    $cmd3e = "& $qScript -ProtocolDir $qProto -Maps $qCommaMaps -CorpusFile $qCorpus -CacheDir $qCache -Limit 1 -JsonOut $(Format-PsSingleQuoted $j3e) -MdOut '' -Offline -CertifierExe $qExe; exit `$LASTEXITCODE"
    $r3e = Invoke-PsScriptCommand -Command $cmd3e -WorkingDirectory $Ctx.RepoRoot
    Assert-Equal 2 $r3e.ExitCode "3E empty -MdOut should cleanly omit Markdown report (exit 2). Output:`n$($r3e.Combined)"
    Assert-True (Test-Path -LiteralPath $j3e -PathType Leaf) "3E JSON report should be written"
    Assert-NoMatchingFiles -Directory (Split-Path -Parent $j3e) -Patterns @('*.md') -Message "3E must not write Markdown file when -MdOut is empty"

    $m3f = Join-Path $tmp 'out-3f\only.md'
    $cmd3f = "& $qScript -ProtocolDir $qProto -Maps $qCommaMaps -CorpusFile $qCorpus -CacheDir $qCache -Limit 1 -JsonOut '' -MdOut $(Format-PsSingleQuoted $m3f) -Offline -CertifierExe $qExe; exit `$LASTEXITCODE"
    $r3f = Invoke-PsScriptCommand -Command $cmd3f -WorkingDirectory $Ctx.RepoRoot
    Assert-Equal 2 $r3f.ExitCode "3F empty -JsonOut should cleanly omit JSON report (exit 2). Output:`n$($r3f.Combined)"
    Assert-True (Test-Path -LiteralPath $m3f -PathType Leaf) "3F Markdown report should be written"
    Assert-NoMatchingFiles -Directory (Split-Path -Parent $m3f) -Patterns @('*.json') -Message "3F must not write JSON file when -JsonOut is empty"

    return "array/comma-file -Maps, comment/dup corpus, flat+nested cache discovery, -Limit 0/2, -SaveCache, optional -MdOut/-JsonOut='' verified"
} finally {
    Remove-E2ETempDir -Path $tmp
}
