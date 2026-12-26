[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputDir,
    [string]$ExpectedVersion,
    [string]$ExpectedCommitSha
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$modProj = Join-Path $root "src\MonsterPathPredictor\MonsterPathPredictor.csproj"
$testProj = Join-Path $root "tests\MonsterPathPredictor.Tests\MonsterPathPredictor.Tests.csproj"
$manifestPath = Join-Path $root "src\MonsterPathPredictor\MonsterPathPredictor.json"
$verifyScript = Join-Path $PSScriptRoot "verify-release-zip.ps1"

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$modId = [string]$manifest.id
$sourceManifestVersion = [string]$manifest.version
$csprojVersion = ""
if (Test-Path -LiteralPath $modProj -PathType Leaf) {
    [xml]$csprojXml = Get-Content -LiteralPath $modProj -Raw -Encoding UTF8
    foreach ($pg in @($csprojXml.Project.PropertyGroup)) {
        if ($null -ne $pg -and $pg.PSObject.Properties["Version"] -and -not [string]::IsNullOrWhiteSpace([string]$pg.Version)) {
            $csprojVersion = ([string]$pg.Version).Trim()
        }
    }
}
$version = if (-not [string]::IsNullOrWhiteSpace($csprojVersion)) { $csprojVersion } else { $sourceManifestVersion }
if (-not [string]::IsNullOrWhiteSpace($ExpectedVersion)) {
    if ($ExpectedVersion -cnotmatch '\A\d+\.\d+\.\d+\z') {
        throw "ExpectedVersion must be a strict 3-part X.Y.Z version (got '$ExpectedVersion')."
    }
    if (-not [string]::Equals($version, $ExpectedVersion, [System.StringComparison]::Ordinal)) {
        throw "Version mismatch: project release version '$version' does not match ExpectedVersion '$ExpectedVersion'."
    }
    if (-not [string]::Equals($sourceManifestVersion, $ExpectedVersion, [System.StringComparison]::Ordinal)) {
        throw "Version mismatch: MonsterPathPredictor.json version '$sourceManifestVersion' does not match ExpectedVersion '$ExpectedVersion'."
    }
}
if ($version -cnotmatch '\A\d+\.\d+\.\d+\z') {
    throw "Release version must be a strict 3-part X.Y.Z version (got '$version')."
}
if (-not [string]::IsNullOrWhiteSpace($csprojVersion) -and -not [string]::Equals($sourceManifestVersion, $csprojVersion, [System.StringComparison]::Ordinal)) {
    throw "Version mismatch: MonsterPathPredictor.csproj <Version> ('$csprojVersion') != MonsterPathPredictor.json version ('$sourceManifestVersion')."
}
$hasExpectedCommitSha = $PSBoundParameters.ContainsKey('ExpectedCommitSha')
$expectedCommitShaNormalized = ""
if ($hasExpectedCommitSha) {
    if ($null -eq $ExpectedCommitSha -or $ExpectedCommitSha -cnotmatch '\A[0-9a-fA-F]{40}\z') {
        throw "ExpectedCommitSha must be a strict 40-character hexadecimal git commit SHA with no whitespace or trailing newline (got '$ExpectedCommitSha')."
    }
    $expectedCommitShaNormalized = $ExpectedCommitSha.ToLowerInvariant()
}

Write-Host "=== Running unit tests ==="
dotnet test $testProj -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }

Write-Host "=== Building $modId v$version ($Configuration) ==="
dotnet build $modProj -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Mod build failed." }

$binDir = Join-Path $root "src\MonsterPathPredictor\bin\$Configuration\netstandard2.0"
$distDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Join-Path $root "dist"
} else {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
}
[System.IO.Directory]::CreateDirectory($distDir) | Out-Null

$stageRoot = Join-Path $distDir ("stage-" + [Guid]::NewGuid().ToString("N").Substring(0, 12))
$stageModDir = Join-Path $stageRoot $modId
$zipPath = Join-Path $distDir "$modId-$version.zip"
$tmpZipPath = Join-Path $distDir ("$modId-$version.zip." + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".tmp")
$bakZipPath = Join-Path $distDir ("$modId-$version.zip." + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".bak")

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$publishSucceeded = $false
try {
    [System.IO.Directory]::CreateDirectory($stageModDir) | Out-Null

    $requiredFiles = @("$modId.dll", "$modId.json", "config.json")
    foreach ($rf in $requiredFiles) {
        # A newer local config in bin can survive an incremental build.
        $src = if ($rf -ceq "config.json") { Join-Path (Split-Path -Parent $manifestPath) $rf } else { Join-Path $binDir $rf }
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "Required package file missing: $src" }
        Copy-Item -LiteralPath $src -Destination (Join-Path $stageModDir $rf) -Force
    }

    # R8-L4: Deterministic ZIP packaging: sort entries ordinally and assign a fixed UTC timestamp
    # so identical payloads produce identical archive SHA-256 digests across checkouts and timestamps.
    $fixedZipTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $archive = [System.IO.Compression.ZipFile]::Open($tmpZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $orderedFiles = [System.IO.FileInfo[]]@(Get-ChildItem -LiteralPath $stageModDir -File)
        [Array]::Sort($orderedFiles, [Comparison[System.IO.FileInfo]]{
            param($a, $b)
            [System.StringComparer]::Ordinal.Compare($a.Name, $b.Name)
        })
        foreach ($file in $orderedFiles) {
            $entryName = "$modId/$($file.Name)"
            $entry = $archive.CreateEntry($entryName, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $fixedZipTime
            $srcStream = [System.IO.File]::OpenRead($file.FullName)
            try {
                $dstStream = $entry.Open()
                try { $srcStream.CopyTo($dstStream) } finally { $dstStream.Dispose() }
            } finally {
                $srcStream.Dispose()
            }
        }
    } finally {
        $archive.Dispose()
    }

    # Verify archive integrity, all 3 required entries, and actual packaged DLL/JSON/in-game Version gate
    # BEFORE replacing the final ZIP (never relies on source text alone!).
    if (-not (Test-Path -LiteralPath $verifyScript -PathType Leaf)) {
        throw "Required release verification gate script missing: $verifyScript"
    }
    $refsDir = Join-Path $root "refs"
    $psExe = (Get-Process -Id $PID).Path
    $gateArgs = @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $verifyScript,
        "-ZipPath", $tmpZipPath,
        "-ExpectedVersion", $version,
        "-RefsDir", $refsDir,
        "-ExpectedModId", $modId,
        "-CsprojPath", $modProj,
        "-SourceManifestPath", $manifestPath
    )
    if ($hasExpectedCommitSha) {
        $gateArgs += @("-ExpectedCommitSha", $expectedCommitShaNormalized)
    }
    Write-Host "=== Verifying packaged ZIP release gate (v$version) ==="
    & $psExe @gateArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Package release gate verification failed for '$tmpZipPath' (ExpectedVersion=$version)."
    }

    # Atomic same-volume publish with documented Windows ReplaceFileW error-1177 recovery:
    # if Replace fails leaving $zipPath missing while $bakZipPath holds the prior release, restore $bakZipPath!
    try {
        if ([System.IO.File]::Exists($zipPath)) {
            [System.IO.File]::Replace($tmpZipPath, $zipPath, $bakZipPath, $true)
        } else {
            try {
                [System.IO.File]::Move($tmpZipPath, $zipPath)
            } catch [System.IO.IOException] {
                if ([System.IO.File]::Exists($zipPath)) {
                    [System.IO.File]::Replace($tmpZipPath, $zipPath, $bakZipPath, $true)
                } else {
                    throw
                }
            }
        }
        $publishSucceeded = $true
    } catch {
        if (-not [System.IO.File]::Exists($zipPath) -and [System.IO.File]::Exists($bakZipPath)) {
            try {
                [System.IO.File]::Move($bakZipPath, $zipPath)
            } catch {
                Write-Warning "Failed to restore backup archive '$bakZipPath' to '$zipPath'; preserving recovery files."
            }
        }
        throw
    }
} finally {
    $destPresent = [System.IO.File]::Exists($zipPath)
    # Never delete surviving backup or staged ZIP when final destination is missing (error-1177 recovery safety).
    if (($publishSucceeded -or $destPresent) -and (Test-Path -LiteralPath $tmpZipPath)) {
        Remove-Item -LiteralPath $tmpZipPath -Force -ErrorAction SilentlyContinue
    }
    if (($publishSucceeded -or $destPresent) -and (Test-Path -LiteralPath $bakZipPath)) {
        Remove-Item -LiteralPath $bakZipPath -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $stageRoot) {
        Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "=== Package created ==="
Write-Host $zipPath
Get-Item -LiteralPath $zipPath | Select-Object Name, Length
