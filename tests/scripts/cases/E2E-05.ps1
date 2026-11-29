param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e05'
$distZip = Join-Path $Ctx.RepoRoot 'dist\MonsterPathPredictor-1.0.0.zip'
$zipBackup = Join-Path $tmp 'backup-dist.zip'
$hadDistZip = Test-Path -LiteralPath $distZip -PathType Leaf
if ($hadDistZip) { Copy-Item -LiteralPath $distZip -Destination $zipBackup -Force }

try {
    $protoDir = Join-Path $tmp 'Protocol Dir (v1) [test]'
    $mapsDir = Join-Path $tmp 'Map Files (space test)'
    $cacheDir = Join-Path $tmp 'Replay Cache (offline) [1]'
    $corpusDir = Join-Path $tmp 'Corpus Dir (v1)'
    $outDir = Join-Path $tmp 'Output Reports (run 1)'

    [System.IO.Directory]::CreateDirectory($protoDir) | Out-Null
    [System.IO.Directory]::CreateDirectory($mapsDir) | Out-Null
    [System.IO.Directory]::CreateDirectory($corpusDir) | Out-Null

    foreach ($dll in (Get-ChildItem -LiteralPath $Ctx.ProtocolDir -Filter '*.dll' -File)) {
        Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $protoDir $dll.Name) -Force
    }
    $map1 = Join-Path $mapsDir 'maps 3301 [all].json'
    $map2 = Join-Path $mapsDir 'map 82016 (extra).json'
    Copy-Item -LiteralPath $Ctx.MapMain -Destination $map1 -Force
    Copy-Item -LiteralPath $Ctx.Map82016 -Destination $map2 -Force

    $corpusFile = Join-Path $corpusDir 'replay ids list.txt'
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cacheDir -CorpusOutPath $corpusFile -Count 3 -SourceCorpusFile $Ctx.GrayCorpusFile)

    # 5A: Spaces + parentheses + brackets across ALL certify-replays.ps1 path arguments (including comma-joined -Maps)
    $j5a = Join-Path $outDir 'cert report (5a).json'
    $m5a = Join-Path $outDir 'cert report [5a].md'
    $r5a = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $protoDir,
        '-Maps', "$map1,$map2",
        '-CorpusFile', $corpusFile,
        '-CacheDir', $cacheDir,
        '-JsonOut', $j5a,
        '-MdOut', $m5a,
        '-Concurrency', '4'
    )
    Assert-Equal 2 $r5a.ExitCode "5A spaces/brackets in all paths should evaluate cleanly (exit 2). Output:`n$($r5a.Combined)"
    Assert-Contains $r5a.StdOut 'streamed=0' "5A must stay offline"
    Assert-True (Test-Path -LiteralPath $j5a -PathType Leaf) "5A JSON output with spaces missing"
    Assert-True (Test-Path -LiteralPath $m5a -PathType Leaf) "5A MD output with spaces missing"
    $o5a = Get-Content -LiteralPath $j5a -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal 3 $o5a.replays.replaysVerified "5A verified count"

    # 5B: Trailing backslash on space-containing -ProtocolDir and -CacheDir (classic PS5.1 native-exe quoting bug!)
    $j5b = Join-Path $outDir 'cert report (5b).json'
    $m5b = Join-Path $outDir 'cert report [5b].md'
    $r5b = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', ($protoDir + '\'),
        '-Maps', "$map1,$map2",
        '-CorpusFile', $corpusFile,
        '-CacheDir', ($cacheDir + '\'),
        '-JsonOut', $j5b,
        '-MdOut', $m5b,
        '-Limit', '2'
    )
    Assert-Equal 2 $r5b.ExitCode "5B trailing backslash on space-containing dirs should evaluate cleanly (exit 2). Output:`n$($r5b.Combined)"
    Assert-Contains $r5b.StdOut 'streamed=0' "5B must stay offline"
    Assert-True (Test-Path -LiteralPath $j5b -PathType Leaf) "5B JSON output missing"
    Assert-True (Test-Path -LiteralPath $m5b -PathType Leaf) "5B MD output missing"
    $o5b = Get-Content -LiteralPath $j5b -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Equal 2 $o5b.replays.replaysVerified "5B verified count with -Limit 2"

    # 5C: package.ps1 invoked from a working directory containing spaces and brackets
    $pkgSpaceCwd = Join-Path $tmp 'Pkg Work Dir (space) [1]'
    [System.IO.Directory]::CreateDirectory($pkgSpaceCwd) | Out-Null
    $r5c = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $pkgSpaceCwd -ScriptArgs @('-Configuration', 'Release')
    Assert-Equal 0 $r5c.ExitCode "5C package.ps1 from space/bracket CWD should exit 0. Output:`n$($r5c.Combined)"
    Assert-True (Test-Path -LiteralPath $distZip -PathType Leaf) "5C repo dist ZIP must exist"
    Assert-Equal 0 @(Get-ChildItem -LiteralPath $pkgSpaceCwd -Force).Count "5C space CWD must stay clean"

    return "spaces/brackets/parentheses across all paths + trailing-backslash space dirs + package.ps1 space CWD verified"
} finally {
    if ($hadDistZip -and (Test-Path -LiteralPath $zipBackup -PathType Leaf)) {
        Copy-Item -LiteralPath $zipBackup -Destination $distZip -Force
    } elseif (-not $hadDistZip -and (Test-Path -LiteralPath $distZip)) {
        Remove-Item -LiteralPath $distZip -Force -ErrorAction SilentlyContinue
    }
    Remove-E2ETempDir -Path $tmp
}
