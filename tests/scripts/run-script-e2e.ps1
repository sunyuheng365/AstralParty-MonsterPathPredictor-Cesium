[CmdletBinding()]
param(
    [string[]]$Rounds = @('All'),
    [switch]$FullGrayCorpus,
    [string]$CacheSourceDir = $env:MPP_CACHE_DIR,
    [string]$MapsSourceDir = $env:MPP_MAPS_DIR,
    [string]$GrayCorpusFile = $env:MPP_GRAY_CORPUS_FILE,
    [string]$ExpectedVersion = '1.3.4'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$ScriptDir = $PSScriptRoot
$RepoRoot = Split-Path -Parent (Split-Path -Parent $ScriptDir)
. (Join-Path $ScriptDir 'E2EHarness.ps1')

Assert-True (-not [string]::IsNullOrWhiteSpace($CacheSourceDir)) "Specify -CacheSourceDir (or set MPP_CACHE_DIR) pointing to an offline replay cache directory"
Assert-True (-not [string]::IsNullOrWhiteSpace($MapsSourceDir)) "Specify -MapsSourceDir (or set MPP_MAPS_DIR) pointing to the map JSON directory"
if (-not [string]::IsNullOrWhiteSpace($GrayCorpusFile)) {
    Assert-True (Test-Path -LiteralPath $GrayCorpusFile -PathType Leaf) "Explicit -GrayCorpusFile not found: $GrayCorpusFile"
}

$casesDir = Join-Path $ScriptDir 'cases'
$allCaseFiles = @(Get-ChildItem -LiteralPath $casesDir -Filter 'E2E-*.ps1' -File | Sort-Object Name)
$caseById = @{}
foreach ($f in $allCaseFiles) {
    $caseById[[System.IO.Path]::GetFileNameWithoutExtension($f.Name).ToUpperInvariant()] = $f
}
$selectedFiles = @()
if ($Rounds.Count -eq 1 -and $Rounds[0] -eq 'All') {
    $selectedFiles = $allCaseFiles
} else {
    $wanted = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $unknown = New-Object System.Collections.Generic.List[string]
    foreach ($r in $Rounds) {
        foreach ($tok in ($r -split ',')) {
            $t = $tok.Trim().ToUpperInvariant()
            if (-not $t) { continue }
            if (-not $caseById.ContainsKey($t)) {
                [void]$unknown.Add($t)
            } elseif ($wanted.Add($t)) {
                $selectedFiles += $caseById[$t]
            }
        }
    }
    Assert-True ($unknown.Count -eq 0) "Unknown E2E round(s) requested: $($unknown -join ', ') (available: $(($caseById.Keys | Sort-Object) -join ', '))"
}

Assert-True ($selectedFiles.Count -gt 0) "No E2E round scripts matched: $($Rounds -join ', ')"

# Build ReplayCertifier ONCE from current source so every E2E round (including 10A self-test & 10B gray corpus)
# runs against the exact up-to-date binary without repeated per-case MSBuild overhead.
$certProj = Join-Path $RepoRoot 'tools\ReplayCertifier\ReplayCertifier.csproj'
Write-Host "=== Building ReplayCertifier once for E2E run ===" -ForegroundColor Cyan
$buildRes = Invoke-ExternalProcess -FileName 'dotnet' -Arguments @('build', $certProj, '-c', 'Release', '--nologo', '-v', 'minimal') -WorkingDirectory $RepoRoot
Assert-Equal 0 $buildRes.ExitCode "ReplayCertifier build failed. Output:`n$($buildRes.Combined)"
$certExe = Join-Path $RepoRoot 'tools\ReplayCertifier\bin\Release\net8.0\ReplayCertifier.exe'
Assert-True (Test-Path -LiteralPath $certExe -PathType Leaf) "Built ReplayCertifier.exe missing at $certExe"

$manifest = Get-Content -LiteralPath (Join-Path $RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Assert-True (-not [string]::IsNullOrWhiteSpace($ExpectedVersion)) "ExpectedVersion must be non-empty"
Assert-Equal $ExpectedVersion ([string]$manifest.version) "Candidate manifest version must equal independent ExpectedVersion ($ExpectedVersion)"
$Context = [pscustomobject]@{
    RepoRoot        = $RepoRoot
    ModId           = [string]$manifest.id
    ModVersion      = $ExpectedVersion
    ExpectedVersion = $ExpectedVersion
    DistZipName     = "$($manifest.id)-$ExpectedVersion.zip"
    CertifyScript  = Join-Path $RepoRoot 'scripts\certify-replays.ps1'
    PackageScript  = Join-Path $RepoRoot 'scripts\package.ps1'
    CertifierExe   = $certExe
    ProtocolDir    = Join-Path $RepoRoot 'refs'
    MapMain        = Join-Path $MapsSourceDir 'maps-3301.json'
    Map82016       = Join-Path $MapsSourceDir 'map_82016.json'
    CacheSourceDir = $CacheSourceDir
    MapsSourceDir  = $MapsSourceDir
    GrayCorpusFile = $GrayCorpusFile
    FullGrayCorpus = [bool]$FullGrayCorpus
}

Assert-True (Test-Path -LiteralPath $Context.CertifyScript -PathType Leaf) "Missing certify-replays.ps1"
Assert-True (Test-Path -LiteralPath $Context.PackageScript -PathType Leaf) "Missing package.ps1"
Assert-True (Test-Path -LiteralPath $Context.ProtocolDir -PathType Container) "Missing refs protocol dir"
Assert-True (Test-Path -LiteralPath $Context.MapMain -PathType Leaf) "Missing maps-3301.json"
Assert-True (Test-Path -LiteralPath $Context.Map82016 -PathType Leaf) "Missing map_82016.json"
Assert-True (Test-Path -LiteralPath $Context.CacheSourceDir -PathType Container) "Missing offline replay cache dir"

$passed = 0
$failed = 0
$failures = New-Object System.Collections.Generic.List[string]

foreach ($caseFile in $selectedFiles) {
    $roundId = [System.IO.Path]::GetFileNameWithoutExtension($caseFile.Name)
    Write-Host "=== [$roundId] Running ===" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $details = & $caseFile.FullName -Ctx $Context
        $sw.Stop()
        $passed++
        Write-Host ("PASS [{0}] ({1:F1}s) {2}" -f $roundId, $sw.Elapsed.TotalSeconds, $details) -ForegroundColor Green
    } catch {
        $sw.Stop()
        $failed++
        $msg = $_.Exception.Message
        [void]$failures.Add("${roundId}: $msg")
        Write-Host ("FAIL [{0}] ({1:F1}s): {2}" -f $roundId, $sw.Elapsed.TotalSeconds, $msg) -ForegroundColor Red
    }
}

Write-Host ""
Write-Host ("=== E2E Summary: {0} passed, {1} failed ===" -f $passed, $failed) -ForegroundColor ($(if ($failed -eq 0) { 'Green' } else { 'Red' }))
if ($failed -gt 0) {
    foreach ($f in $failures) { Write-Host "  - $f" -ForegroundColor Red }
    exit 1
}
exit 0
