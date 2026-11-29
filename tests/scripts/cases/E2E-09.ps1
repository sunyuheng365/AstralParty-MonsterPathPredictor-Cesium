param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tmp = New-E2ETempDir -Prefix 'e2e09'
$distDir = Join-Path $tmp 'dist-9d'
$distZip = Join-Path $distDir $Ctx.DistZipName

try {
    # --- Part 1: certify-replays.ps1 failure preservation ---
    $cache = Join-Path $tmp 'cache'
    $corpus = Join-Path $tmp 'corpus.txt'
    [void](Copy-OfflineReplaySubset -SourceCacheDir $Ctx.CacheSourceDir -TargetCacheDir $cache -CorpusOutPath $corpus -Count 2 -SourceCorpusFile $Ctx.GrayCorpusFile)

    $outDir = Join-Path $tmp 'existing-reports'
    [System.IO.Directory]::CreateDirectory($outDir) | Out-Null
    $keepJson = Join-Path $outDir 'existing.json'
    $keepMd = Join-Path $outDir 'existing.md'
    [System.IO.File]::WriteAllText($keepJson, '{"sentinel":"preserve-json"}', [System.Text.UTF8Encoding]::new($false))
    [System.IO.File]::WriteAllText($keepMd, "# sentinel preserve-md`n", [System.Text.UTF8Encoding]::new($false))
    $jsonHashBefore = Get-FileSha256 $keepJson
    $mdHashBefore = Get-FileSha256 $keepMd

    # 9A: Missing map file preserves both existing reports
    $r9a = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', (Join-Path $tmp 'missing.json'),
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $keepJson, '-MdOut', $keepMd,
        '-Offline', '-CertifierExe', $Ctx.CertifierExe
    )
    Assert-Equal 1 $r9a.ExitCode "9A missing map must exit 1"
    Assert-Equal $jsonHashBefore (Get-FileSha256 $keepJson) "9A existing JSON must remain byte-identical"
    Assert-Equal $mdHashBefore (Get-FileSha256 $keepMd) "9A existing MD must remain byte-identical"

    # 9B: Unwritable -MdOut (existing dir) preserves existing -JsonOut (and vice versa)
    $dirOut = Join-Path $tmp 'blocked-dir'
    [System.IO.Directory]::CreateDirectory($dirOut) | Out-Null
    $r9b = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $keepJson, '-MdOut', $dirOut,
        '-Offline', '-CertifierExe', $Ctx.CertifierExe
    )
    Assert-Equal 1 $r9b.ExitCode "9B directory as -MdOut must exit 1"
    Assert-Equal $jsonHashBefore (Get-FileSha256 $keepJson) "9B existing JSON must NOT be overwritten when -MdOut fails"

    $r9c = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', $Ctx.Map82016,
        '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $dirOut, '-MdOut', $keepMd,
        '-Offline', '-CertifierExe', $Ctx.CertifierExe
    )
    Assert-Equal 1 $r9c.ExitCode "9C directory as -JsonOut must exit 1"
    Assert-Equal $mdHashBefore (Get-FileSha256 $keepMd) "9C existing MD must NOT be overwritten when -JsonOut fails"
    Assert-NoMatchingFiles -Directory $outDir -Patterns @('*.tmp.*', '*.bak.*') -Message "9A-C no leftover temp/bak files"

    # 9F (R7-M1): Hold existing -MdOut open without delete sharing -> JSON replacement MUST roll back!
    $mdLock = [System.IO.FileStream]::new($keepMd, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
        $r9f = Invoke-PsScriptFile -ScriptPath $Ctx.CertifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
            '-ProtocolDir', $Ctx.ProtocolDir, '-Maps', "$($Ctx.MapMain),$($Ctx.Map82016)",
            '-CorpusFile', $corpus, '-CacheDir', $cache, '-JsonOut', $keepJson, '-MdOut', $keepMd,
            '-Offline', '-CertifierExe', $Ctx.CertifierExe
        )
    } finally {
        $mdLock.Dispose()
    }
    Assert-Equal 1 $r9f.ExitCode "9F locked -MdOut must exit 1"
    Assert-True ($r9f.StdOut.IndexOf('REPLAY CERTIFICATION PASSED', [System.StringComparison]::OrdinalIgnoreCase) -lt 0) "9F must not print PASSED banner when report export fails"
    Assert-Equal $jsonHashBefore (Get-FileSha256 $keepJson) "9F existing JSON must roll back byte-identical when locked -MdOut fails"
    Assert-Equal $mdHashBefore (Get-FileSha256 $keepMd) "9F locked MD must remain byte-identical"
    Assert-NoMatchingFiles -Directory $outDir -Patterns @('*.tmp.*') -Message "9F no leftover .tmp files"

    # --- Part 2: package.ps1 failure preservation (100% isolated -OutputDir, never touching repo dist/) ---
    [System.IO.Directory]::CreateDirectory($distDir) | Out-Null
    [System.IO.File]::WriteAllText($distZip, 'sentinel-zip-bytes', [System.Text.UTF8Encoding]::new($false))
    $distHashBefore = Get-FileSha256 $distZip
    $r9d = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'InvalidConfig', '-OutputDir', $distDir)
    Assert-True ($r9d.ExitCode -ne 0) "9D invalid -Configuration must fail non-zero (got exit $($r9d.ExitCode)). Output:`n$($r9d.Combined)"
    Assert-Equal $distHashBefore (Get-FileSha256 $distZip) "9D invalid -Configuration must leave existing isolated dist ZIP byte-identical"
    Assert-NoMatchingFiles -Directory $distDir -Patterns @('stage-*', '*.tmp', '*.bak') -Message "9D no temp leftovers in isolated dist"

    # 9E: Isolated sandbox copy of exact scripts/package.ps1 testing (1) unit-test failure and (2) missing config.json during staging
    $sbRoot = Join-Path $tmp 'pkg-sandbox'
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'scripts')) | Out-Null
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'src\MonsterPathPredictor')) | Out-Null
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'tests\MonsterPathPredictor.Tests')) | Out-Null
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'dist')) | Out-Null
    Copy-Item -LiteralPath $Ctx.PackageScript -Destination (Join-Path $sbRoot 'scripts\package.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json') -Destination (Join-Path $sbRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json') -Force

    $sbZip = Join-Path $sbRoot (Join-Path 'dist' $Ctx.DistZipName)
    [System.IO.File]::WriteAllText($sbZip, 'SENTINEL-EXISTING-PACKAGE-ARCHIVE-DO-NOT-CLOBBER', [System.Text.UTF8Encoding]::new($false))
    $sbHashBefore = Get-FileSha256 $sbZip

    $sbModProj = Join-Path $sbRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj'
    $sbTestProj = Join-Path $sbRoot 'tests\MonsterPathPredictor.Tests\MonsterPathPredictor.Tests.csproj'
    $sbPkgScript = Join-Path $sbRoot 'scripts\package.ps1'

    # 9E-1: Failing unit tests
    [System.IO.File]::WriteAllText($sbTestProj, '<Project><Target Name="VSTest"><Error Text="Simulated unit test failure" /></Target></Project>', [System.Text.UTF8Encoding]::new($false))
    [System.IO.File]::WriteAllText($sbModProj, '<Project><Target Name="Build" /></Project>', [System.Text.UTF8Encoding]::new($false))
    $r9e1 = Invoke-PsScriptFile -ScriptPath $sbPkgScript -WorkingDirectory $sbRoot -ScriptArgs @('-Configuration', 'Release')
    Assert-True ($r9e1.ExitCode -ne 0) "9E-1 failing unit test must fail package.ps1 non-zero"
    Assert-Equal $sbHashBefore (Get-FileSha256 $sbZip) "9E-1 sentinel ZIP must stay byte-identical after test failure"
    Assert-NoMatchingFiles -Directory (Join-Path $sbRoot 'dist') -Patterns @('stage-*', '*.tmp', '*.bak') -Message "9E-1 clean sandbox dist"

    # 9E-2: Passing tests + build omitting config.json -> fails mid-staging inside try/finally
    [System.IO.File]::WriteAllText($sbTestProj, '<Project><Target Name="VSTest" /></Project>', [System.Text.UTF8Encoding]::new($false))
    $modMissingCfg = @'
<Project>
  <Target Name="Build">
    <MakeDir Directories="$(MSBuildProjectDirectory)\bin\$(Configuration)\netstandard2.0" />
    <WriteLinesToFile File="$(MSBuildProjectDirectory)\bin\$(Configuration)\netstandard2.0\MonsterPathPredictor.dll" Lines="stub-dll" Overwrite="true" />
    <Copy SourceFiles="$(MSBuildProjectDirectory)\MonsterPathPredictor.json" DestinationFolder="$(MSBuildProjectDirectory)\bin\$(Configuration)\netstandard2.0" />
  </Target>
</Project>
'@
    [System.IO.File]::WriteAllText($sbModProj, $modMissingCfg, [System.Text.UTF8Encoding]::new($false))
    $r9e2 = Invoke-PsScriptFile -ScriptPath $sbPkgScript -WorkingDirectory $sbRoot -ScriptArgs @('-Configuration', 'Release')
    Assert-True ($r9e2.ExitCode -ne 0) "9E-2 missing config.json must fail package.ps1 non-zero"
    Assert-Contains $r9e2.Combined 'Required package file missing' "9E-2 missing required file error"
    Assert-Equal $sbHashBefore (Get-FileSha256 $sbZip) "9E-2 sentinel ZIP must stay byte-identical after staging failure"
    Assert-NoMatchingFiles -Directory (Join-Path $sbRoot 'dist') -Patterns @('stage-*', '*.tmp', '*.bak') -Message "9E-2 finally block must clean up stage-* dir"

    return "certify-replays (4 failure modes incl. locked-MD JSON rollback) + package.ps1 (invalid config, test failure, mid-staging failure) preserved existing artifacts byte-for-byte with clean cleanup"
} finally {
    Remove-E2ETempDir -Path $tmp
}
