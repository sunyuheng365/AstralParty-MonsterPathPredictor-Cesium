param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e04'
$distZip = Join-Path $Ctx.RepoRoot 'dist\MonsterPathPredictor-1.0.0.zip'
$zipBackup = Join-Path $tmp 'backup-dist.zip'
$hadDistZip = Test-Path -LiteralPath $distZip -PathType Leaf
if ($hadDistZip) { Copy-Item -LiteralPath $distZip -Destination $zipBackup -Force }

try {
    $otherCwd = Join-Path $tmp 'external-cwd'
    $relMapsDir = Join-Path $otherCwd 'maps'
    $relCache = Join-Path $otherCwd 'cache'
    $relCorpus = Join-Path $otherCwd 'corpus.txt'
    [System.IO.Directory]::CreateDirectory($relMapsDir) | Out-Null
    Copy-Item -LiteralPath $Ctx.MapMain -Destination (Join-Path $relMapsDir 'maps-3301.json') -Force
    Copy-Item -LiteralPath $Ctx.Map82016 -Destination (Join-Path $relMapsDir 'map,82016.json') -Force
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $relCache -CorpusOutPath $relCorpus -Count 3 -SourceCorpusFile $Ctx.GrayCorpusFile)

    # 4A: certify-replays.ps1 run from external CWD with caller-relative inputs & outputs (including comma filename!)
    $cmd4a = "& '$($Ctx.CertifyScript)' -ProtocolDir '$($Ctx.ProtocolDir)' -Maps @('maps\maps-3301.json', 'maps\map,82016.json') -CorpusFile 'corpus.txt' -CacheDir 'cache' -JsonOut 'rel-out\cert.json' -MdOut 'rel-out\cert.md' -Concurrency 4; exit `$LASTEXITCODE"
    $r4a = Invoke-PsScriptCommand -Command $cmd4a -WorkingDirectory $otherCwd
    Assert-Equal 2 $r4a.ExitCode "4A certify-replays from external CWD with relative paths failed (expected exit 2). Output:`n$($r4a.Combined)"
    Assert-Contains $r4a.StdOut 'streamed=0' "4A must stay offline"
    $expectedJson4a = Join-Path $otherCwd 'rel-out\cert.json'
    $expectedMd4a = Join-Path $otherCwd 'rel-out\cert.md'
    Assert-True (Test-Path -LiteralPath $expectedJson4a -PathType Leaf) "4A relative JSON output must resolve against caller CWD"
    Assert-True (Test-Path -LiteralPath $expectedMd4a -PathType Leaf) "4A relative MD output must resolve against caller CWD"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $Ctx.RepoRoot 'rel-out'))) "4A must not write caller-relative output into RepoRoot"

    # 4B: certify-replays.ps1 run from external CWD with default -JsonOut/-MdOut omitted
    $defaultCwd = Join-Path $tmp 'default-out-cwd'
    [System.IO.Directory]::CreateDirectory($defaultCwd) | Out-Null
    $r4b = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $defaultCwd -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir,
        '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
        '-CorpusFile', $relCorpus,
        '-CacheDir', $relCache,
        '-Limit', '1'
    )
    Assert-Equal 2 $r4b.ExitCode "4B default outputs from external CWD failed (expected exit 2). Output:`n$($r4b.Combined)"
    $cwdDefJson = Join-Path $defaultCwd 'dist\replay-certification.json'
    $cwdDefMd = Join-Path $defaultCwd 'dist\replay-certification.md'
    Assert-True (Test-Path -LiteralPath $cwdDefJson -PathType Leaf) "4B default JsonOut should land in caller CWD dist/ without mutating repo dist/"
    Assert-True (Test-Path -LiteralPath $cwdDefMd -PathType Leaf) "4B default MdOut should land in caller CWD dist/ without mutating repo dist/"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $Ctx.RepoRoot 'dist\replay-certification.json'))) "4B must not pollute RepoRoot dist/"

    # 4C: package.ps1 invoked from a clean external CWD outside repo
    $pkgCwd = Join-Path $tmp 'pkg-external-cwd'
    [System.IO.Directory]::CreateDirectory($pkgCwd) | Out-Null
    $r4c = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $pkgCwd -ScriptArgs @('-Configuration', 'Release')
    Assert-Equal 0 $r4c.ExitCode "4C package.ps1 from external CWD should exit 0. Output:`n$($r4c.Combined)"
    Assert-Contains $r4c.StdOut '=== Package created ===' "4C package.ps1 stdout banner"
    Assert-True (Test-Path -LiteralPath $distZip -PathType Leaf) "4C package.ps1 must produce repo dist ZIP"
    $strayInPkgCwd = @(Get-ChildItem -LiteralPath $pkgCwd -Force)
    Assert-Equal 0 $strayInPkgCwd.Count "4C package.ps1 must not create any files in external CWD"
    Assert-NoMatchingFiles -Directory (Join-Path $Ctx.RepoRoot 'dist') -Patterns @('stage-*', '*.tmp', '*.bak') -Message "4C repo dist must have no temp leftovers"

    return "certify-replays (relative + comma-file + default dist/) and package.ps1 verified from external CWD with zero misplaced files"
} finally {
    if ($hadDistZip -and (Test-Path -LiteralPath $zipBackup -PathType Leaf)) {
        Copy-Item -LiteralPath $zipBackup -Destination $distZip -Force
    } elseif (-not $hadDistZip -and (Test-Path -LiteralPath $distZip)) {
        Remove-Item -LiteralPath $distZip -Force -ErrorAction SilentlyContinue
    }
    Remove-E2ETempDir -Path $tmp
}
