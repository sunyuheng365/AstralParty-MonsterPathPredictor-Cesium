param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$tmp = New-E2ETempDir -Prefix 'e2e08'
$distDir = Join-Path $tmp 'dist-8'
$distZip = Join-Path $distDir $Ctx.DistZipName

try {
    $res = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'Release', '-OutputDir', $distDir)
    Assert-Equal 0 $res.ExitCode "E2E-08 package.ps1 should exit 0. Output:`n$($res.Combined)"
    Assert-Contains $res.StdOut '=== Running unit tests ===' "E2E-08 package.ps1 ran unit tests"
    Assert-Contains $res.StdOut "=== Building $($Ctx.ModId) v$($Ctx.ModVersion) (Release) ===" "E2E-08 package.ps1 built Release mod"
    Assert-Contains $res.StdOut '=== Package created ===' "E2E-08 package.ps1 banner"
    Assert-True (Test-Path -LiteralPath $distZip -PathType Leaf) "E2E-08 isolated dist ZIP missing"
    Assert-NoMatchingFiles -Directory $distDir -Patterns @('stage-*', '*.tmp', '*.bak') -Message "E2E-08 no staging/temp leftovers in dist"

    $expectedEntries = @(
        'MonsterPathPredictor/MonsterPathPredictor.dll',
        'MonsterPathPredictor/MonsterPathPredictor.json',
        'MonsterPathPredictor/config.json'
    )
    $extractDir = Join-Path $tmp 'extracted'
    [System.IO.Directory]::CreateDirectory($extractDir) | Out-Null

    $zip = [System.IO.Compression.ZipFile]::OpenRead($distZip)
    try {
        $actualEntries = @($zip.Entries | ForEach-Object { $_.FullName } | Sort-Object)
        Assert-Equal $expectedEntries.Count $actualEntries.Count "ZIP must contain exactly 3 entries (got: $($actualEntries -join ', '))"
        foreach ($en in $actualEntries) {
            Assert-True (-not $en.Contains('\')) "ZIP entry must use forward slashes only: $en"
        }
        foreach ($exp in $expectedEntries) {
            Assert-True ($actualEntries -contains $exp) "Missing expected ZIP entry: $exp"
            $entry = $zip.GetEntry($exp)
            Assert-True ($entry.Length -gt 0) "ZIP entry must be non-empty: $exp"
            $outPath = Join-Path $extractDir ($exp -replace '/', '\')
            [System.IO.Directory]::CreateDirectory((Split-Path -Parent $outPath)) | Out-Null
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $outPath, $true)
        }
    } finally {
        $zip.Dispose()
    }

    $binDir = Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\bin\Release\netstandard2.0'
    $extDll = Join-Path $extractDir 'MonsterPathPredictor\MonsterPathPredictor.dll'
    $extManifest = Join-Path $extractDir 'MonsterPathPredictor\MonsterPathPredictor.json'
    $extConfig = Join-Path $extractDir 'MonsterPathPredictor\config.json'

    $dllBytes = [System.IO.File]::ReadAllBytes($extDll)
    Assert-True ($dllBytes.Length -gt 1024 -and $dllBytes[0] -eq 0x4D -and $dllBytes[1] -eq 0x5A) "Packaged DLL must have valid PE (MZ) header"
    # R7-L4: Packaged Release DLL must not leak absolute builder checkout path in its CodeView PDB record!
    $dllAscii = [System.Text.Encoding]::ASCII.GetString($dllBytes)
    Assert-True ($dllAscii.IndexOf($Ctx.RepoRoot, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) "Packaged DLL must not contain builder RepoRoot checkout path"
    Assert-True ($dllAscii.IndexOf('astral-party-plugin-dev', [System.StringComparison]::OrdinalIgnoreCase) -lt 0) "Packaged DLL must not contain local dev directory name"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'MonsterPathPredictor.dll')) (Get-FileSha256 $extDll) "Packaged DLL SHA-256 matches Release build output"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'MonsterPathPredictor.json')) (Get-FileSha256 $extManifest) "Packaged manifest SHA-256 matches build output"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'config.json')) (Get-FileSha256 $extConfig) "Packaged config.json SHA-256 matches build output"

    $manifestObj = [System.IO.File]::ReadAllText($extManifest, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-Equal $Ctx.ModId $manifestObj.id "Manifest id"
    Assert-Equal $Ctx.ExpectedVersion ([string]$manifestObj.version) "Manifest version must equal ExpectedVersion"
    [xml]$csprojXml = Get-Content -LiteralPath (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj') -Raw -Encoding UTF8
    $csprojVersion = ([string]$csprojXml.Project.PropertyGroup.Version).Trim()
    Assert-Equal $Ctx.ExpectedVersion $csprojVersion "Csproj <Version> must equal ExpectedVersion"
    # R2-L2: Compare parsed AssemblyName.Version and exact ProductVersion (minus +gitsha metadata) against independent ExpectedVersion!
    $asmVersion = [System.Reflection.AssemblyName]::GetAssemblyName($extDll).Version
    $expectedAsmVersion = [version]"$($Ctx.ExpectedVersion).0"
    Assert-Equal $expectedAsmVersion $asmVersion "Packaged DLL AssemblyVersion ($asmVersion) must equal $expectedAsmVersion"
    $dllFileVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($extDll)
    $productBase = ([string]$dllFileVer.ProductVersion -split '\+', 2)[0]
    Assert-Equal $Ctx.ExpectedVersion $productBase "Packaged DLL ProductVersion base ($productBase from '$($dllFileVer.ProductVersion)') must exactly equal $($Ctx.ExpectedVersion)"
    Assert-Equal $expectedAsmVersion ([version]"$($dllFileVer.FileMajorPart).$($dllFileVer.FileMinorPart).$($dllFileVer.FileBuildPart).$($dllFileVer.FilePrivatePart)") "Packaged DLL FileVersion must equal $expectedAsmVersion"
    # R3-M8: Verify the DLL's [ModManifest] attribute serialized via CesiumLoader.SDK.Manifests.SdkManifest matches the sidecar JSON and ExpectedVersion!
    $sdkDllPath = Join-Path $Ctx.RepoRoot 'refs\CesiumLoader.SDK.dll'
    Assert-True (Test-Path -LiteralPath $sdkDllPath -PathType Leaf) "CesiumLoader.SDK.dll missing for SDK manifest verification"
    $sdkAsm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($sdkDllPath))
    $extModAsm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($extDll))
    $modManifestAttrType = $sdkAsm.GetType('CesiumLoader.SDK.Manifests.ModManifestAttribute')
    $sdkManifestType = $sdkAsm.GetType('CesiumLoader.SDK.Manifests.SdkManifest')
    $modAttrs = $extModAsm.GetCustomAttributes($modManifestAttrType, $false)
    Assert-True ($null -ne $modAttrs -and $modAttrs.Length -eq 1) "Packaged DLL must carry exactly one [ModManifest] attribute"
    $sdkSerializedJson = [string]$sdkManifestType.GetMethod('Serialize').Invoke($null, [object[]]@($modAttrs[0], $Ctx.ModId))
    $sdkManifestObj = $sdkSerializedJson | ConvertFrom-Json
    Assert-Equal $Ctx.ExpectedVersion ([string]$sdkManifestObj.version) "SDK-serialized ModManifest version must equal ExpectedVersion"
    Assert-Equal ([string]$manifestObj.id) ([string]$sdkManifestObj.id) "SDK-serialized ModManifest id must match sidecar JSON"
    Assert-Equal ([string]$manifestObj.name) ([string]$sdkManifestObj.name) "SDK-serialized ModManifest name must match sidecar JSON"
    Assert-Equal ([string]$manifestObj.author) ([string]$sdkManifestObj.author) "SDK-serialized ModManifest author must match sidecar JSON"
    Assert-Equal ([string]$manifestObj.sdkVersion) ([string]$sdkManifestObj.sdkVersion) "SDK-serialized ModManifest sdkVersion must match sidecar JSON"
    Assert-Equal ([int]$manifestObj.permissions) ([int]$sdkManifestObj.permissions) "SDK-serialized ModManifest permissions must match sidecar JSON"
    $configObj = [System.IO.File]::ReadAllText($extConfig, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-True ($null -ne $configObj) "config.json parses as valid JSON"

    # 8A-extra: Run actual-ZIP release gate script (checks packaged JSON, SDK [ModManifest], in-game MonsterPathController.Version,
    #           ProductVersion, strict 3-part X.Y.Z, sdkVersion=4.1.14, and 0 builder path leaks).
    $verifyScript = Join-Path $Ctx.RepoRoot 'scripts\verify-release-zip.ps1'
    Assert-True (Test-Path -LiteralPath $verifyScript -PathType Leaf) "Missing scripts/verify-release-zip.ps1"
    $gateOk = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $distZip,
        '-ExpectedVersion', $Ctx.ExpectedVersion,
        '-RefsDir', $Ctx.ProtocolDir,
        '-ExpectedModId', $Ctx.ModId,
        '-ExpectedSdkVersion', '4.1.14',
        '-CsprojPath', (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj'),
        '-SourceManifestPath', (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json')
    )
    Assert-Equal 0 $gateOk.ExitCode "verify-release-zip.ps1 must pass on packaged ZIP. Output:`n$($gateOk.Combined)"
    Assert-Contains $gateOk.StdOut "controllerVersion=$($Ctx.ExpectedVersion)" "Release gate verified live in-game MonsterPathController.Version"
    Assert-Contains $gateOk.StdOut "modManifest=$($Ctx.ExpectedVersion)" "Release gate verified SDK-serialized ModManifest version"
    Assert-Contains $gateOk.StdOut 'sdkVersion=4.1.14' "Release gate verified SDK compatibility version 4.1.14"

    # 8B-1: Deliberate mismatch interception #1 — replay historical 1.1.6 JSON vs compiled DLL mismatch in a temp ZIP copy!
    $tamperedZip = Join-Path $tmp 'MonsterPathPredictor-1.1.6-tampered.zip'
    Copy-Item -LiteralPath $distZip -Destination $tamperedZip -Force
    $tArchive = [System.IO.Compression.ZipFile]::Open($tamperedZip, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $jEntry = $tArchive.GetEntry('MonsterPathPredictor/MonsterPathPredictor.json')
        Assert-True ($null -ne $jEntry) "Tamper test: missing manifest entry"
        $sr = New-Object System.IO.StreamReader($jEntry.Open(), [System.Text.Encoding]::UTF8)
        try { $jText = $sr.ReadToEnd() } finally { $sr.Dispose() }
        $jEntry.Delete()
        $jBadText = [System.Text.RegularExpressions.Regex]::Replace($jText, '"version"\s*:\s*"[^"]*"', '"version": "1.1.6"')
        $newEntry = $tArchive.CreateEntry('MonsterPathPredictor/MonsterPathPredictor.json', [System.IO.Compression.CompressionLevel]::Optimal)
        $sw = New-Object System.IO.StreamWriter($newEntry.Open(), [System.Text.UTF8Encoding]::new($false))
        try { $sw.Write($jBadText) } finally { $sw.Dispose() }
    } finally {
        $tArchive.Dispose()
    }
    $gateBadJsonA = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $tamperedZip, '-ExpectedVersion', '1.1.6', '-RefsDir', $Ctx.ProtocolDir
    )
    Assert-True ($gateBadJsonA.ExitCode -ne 0) "8B-1a gate MUST reject tampered 1.1.6 JSON vs compiled $($Ctx.ExpectedVersion) DLL when ExpectedVersion=1.1.6"
    $gateBadJsonB = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $tamperedZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir
    )
    Assert-True ($gateBadJsonB.ExitCode -ne 0) "8B-1b gate MUST reject tampered 1.1.6 JSON vs compiled $($Ctx.ExpectedVersion) DLL when ExpectedVersion=$($Ctx.ExpectedVersion)"

    # 8B-2: Deliberate mismatch interception #2 — tag/ExpectedVersion mismatch & non-3-part formats rejected!
    foreach ($badExpected in @('9.9.9', "$($Ctx.ExpectedVersion).0", '1.4')) {
        $gateBadExp = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
            '-ZipPath', $distZip, '-ExpectedVersion', $badExpected, '-RefsDir', $Ctx.ProtocolDir
        )
        Assert-True ($gateBadExp.ExitCode -ne 0) "8B-2 gate MUST reject ExpectedVersion='$badExpected'"
    }

    # 8B-3: Deliberate mismatch interception #3 — normal package.ps1 entry point rejects stale DLL vs JSON mismatch
    #       even when ALL source text files (csproj + source JSON + bin JSON) agree on 1.1.6!
    $sbRoot = Join-Path $tmp 'pkg-version-mismatch-sb'
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'scripts')) | Out-Null
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'refs')) | Out-Null
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'src\MonsterPathPredictor')) | Out-Null
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'tests\MonsterPathPredictor.Tests')) | Out-Null
    [System.IO.Directory]::CreateDirectory((Join-Path $sbRoot 'dist')) | Out-Null
    Copy-Item -LiteralPath $Ctx.PackageScript -Destination (Join-Path $sbRoot 'scripts\package.ps1') -Force
    Copy-Item -LiteralPath $verifyScript -Destination (Join-Path $sbRoot 'scripts\verify-release-zip.ps1') -Force
    Get-ChildItem -LiteralPath $Ctx.ProtocolDir -Filter '*.dll' -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path (Join-Path $sbRoot 'refs') $_.Name) -Force
    }
    $srcJson116 = [System.Text.RegularExpressions.Regex]::Replace(
        [System.IO.File]::ReadAllText((Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json'), [System.Text.Encoding]::UTF8),
        '"version"\s*:\s*"[^"]*"', '"version": "1.1.6"')
    [System.IO.File]::WriteAllText((Join-Path $sbRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json'), $srcJson116, [System.Text.UTF8Encoding]::new($false))
    Copy-Item -LiteralPath (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\config.json') -Destination (Join-Path $sbRoot 'src\MonsterPathPredictor\config.json') -Force
    Copy-Item -LiteralPath $extDll -Destination (Join-Path $sbRoot 'src\MonsterPathPredictor\stale-built.dll') -Force
    [System.IO.File]::WriteAllText((Join-Path $sbRoot 'tests\MonsterPathPredictor.Tests\MonsterPathPredictor.Tests.csproj'), '<Project><Target Name="VSTest" /></Project>', [System.Text.UTF8Encoding]::new($false))
    $sbMismatchCsproj = @'
<Project>
  <PropertyGroup>
    <Version>1.1.6</Version>
  </PropertyGroup>
  <Target Name="Build">
    <MakeDir Directories="$(MSBuildProjectDirectory)\bin\$(Configuration)\netstandard2.0" />
    <Copy SourceFiles="$(MSBuildProjectDirectory)\stale-built.dll" DestinationFiles="$(MSBuildProjectDirectory)\bin\$(Configuration)\netstandard2.0\MonsterPathPredictor.dll" />
    <Copy SourceFiles="$(MSBuildProjectDirectory)\MonsterPathPredictor.json" DestinationFolder="$(MSBuildProjectDirectory)\bin\$(Configuration)\netstandard2.0" />
    <Copy SourceFiles="$(MSBuildProjectDirectory)\config.json" DestinationFolder="$(MSBuildProjectDirectory)\bin\$(Configuration)\netstandard2.0" />
  </Target>
</Project>
'@
    [System.IO.File]::WriteAllText((Join-Path $sbRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj'), $sbMismatchCsproj, [System.Text.UTF8Encoding]::new($false))
    $sbSentinelZip = Join-Path $sbRoot 'dist\MonsterPathPredictor-1.1.6.zip'
    [System.IO.File]::WriteAllText($sbSentinelZip, 'SENTINEL-DO-NOT-PUBLISH-MISMATCHED-ZIP', [System.Text.UTF8Encoding]::new($false))
    $sbSentinelHash = Get-FileSha256 $sbSentinelZip
    $rPkgMismatch = Invoke-PsScriptFile -ScriptPath (Join-Path $sbRoot 'scripts\package.ps1') -WorkingDirectory $sbRoot -ScriptArgs @('-Configuration', 'Release')
    Assert-True ($rPkgMismatch.ExitCode -ne 0) "8B-3 normal package.ps1 MUST reject DLL ($($Ctx.ExpectedVersion)) vs JSON/csproj (1.1.6) mismatch. Output:`n$($rPkgMismatch.Combined)"
    Assert-Contains $rPkgMismatch.Combined 'RELEASE GATE FAILED' "8B-3 package.ps1 must fail via actual-ZIP release gate"
    Assert-Equal $sbSentinelHash (Get-FileSha256 $sbSentinelZip) "8B-3 existing sentinel ZIP must stay byte-identical when release gate rejects"
    Assert-NoMatchingFiles -Directory (Join-Path $sbRoot 'dist') -Patterns @('stage-*', '*.tmp', '*.bak') -Message "8B-3 clean sandbox dist after gate rejection"

    # 8C (v1.4.1 K1): Optional -ExpectedCommitSha exact ProductVersion suffix pinning on BOTH verify-release-zip.ps1 and package.ps1,
    # preserving positional compatibility, rejecting explicit empty/whitespace pins, and exercising plain vs SHA-bearing metadata separately!
    $csprojFullPath = Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj'
    $srcManifestFullPath = Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json'

    # 8C-0: Positional compatibility — 6th positional argument MUST still bind to -CsprojPath (NOT -ExpectedCommitSha)!
    $gatePosOk = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        $distZip, $Ctx.ExpectedVersion, $Ctx.ProtocolDir, $Ctx.ModId, '4.1.14', $csprojFullPath, $srcManifestFullPath
    )
    Assert-Equal 0 $gatePosOk.ExitCode "8C-0 positional invocation (6th arg = CsprojPath) must remain backward compatible. Output:`n$($gatePosOk.Combined)"

    # Helper to build an isolated Release ZIP (plain or explicit SHA) without touching repo bin/obj
    function Build-IsolatedMetadataZip {
        param([string]$Tag, [string[]]$ExtraMsbuildProps)
        $isoObj = Join-Path $tmp ("obj-" + $Tag + "\")
        $isoBin = Join-Path $tmp ("bin-" + $Tag + "\")
        $isoZip = Join-Path $tmp ("MonsterPathPredictor-" + $Tag + ".zip")
        $bArgs = @('build', $csprojFullPath, '-c', 'Release', '--no-restore', '--nologo', '-v', 'quiet',
            "-p:IntermediateOutputPath=$isoObj", "-p:OutputPath=$isoBin") + $ExtraMsbuildProps
        $bRes = Invoke-ExternalProcess -FileName 'dotnet' -Arguments $bArgs -WorkingDirectory $Ctx.RepoRoot
        Assert-Equal 0 $bRes.ExitCode "8C isolated build ($Tag) failed. Output:`n$($bRes.Combined)"
        $z = [System.IO.Compression.ZipFile]::Open($isoZip, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($f in @('MonsterPathPredictor.dll', 'MonsterPathPredictor.json', 'config.json')) {
                $p = Join-Path $isoBin $f
                Assert-True (Test-Path -LiteralPath $p -PathType Leaf) "8C isolated build ($Tag) missing $f"
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $p, "MonsterPathPredictor/$f", [System.IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $z.Dispose() }
        return [pscustomobject]@{ ZipPath = $isoZip; DllPath = (Join-Path $isoBin 'MonsterPathPredictor.dll') }
    }

    $productVerFull = [string]$dllFileVer.ProductVersion
    $pvSplit = $productVerFull -split '\+', 2
    if ($pvSplit.Count -eq 2 -and $pvSplit[1] -cmatch '\A[0-9a-fA-F]{40}\z') {
        $shaZip = $distZip
        $shaDllPath = $extDll
        $actualSha = $pvSplit[1].ToLowerInvariant()
        $plainBuild = Build-IsolatedMetadataZip -Tag 'plain' -ExtraMsbuildProps @('-p:IncludeSourceRevisionInInformationalVersion=false')
        $plainZip = $plainBuild.ZipPath
    } else {
        # Valid plain local build (no +sha): test omitted pin against $distZip and build an isolated SHA-bearing ZIP separately!
        Assert-Equal $Ctx.ExpectedVersion $productVerFull "8C plain local build ProductVersion must equal ExpectedVersion"
        $plainZip = $distZip
        $actualSha = '0123456789abcdef0123456789abcdef01234567'
        $shaBuild = Build-IsolatedMetadataZip -Tag 'sha' -ExtraMsbuildProps @("-p:SourceRevisionId=$actualSha")
        $shaZip = $shaBuild.ZipPath
        $shaDllPath = $shaBuild.DllPath
    }
    $wrongSha = if ($actualSha -ne ('f' * 40)) { 'f' * 40 } else { 'e' * 40 }

    # 8C-1: SHA-bearing ZIP — matching lowercase & uppercase pins pass; wrong, short, empty, and whitespace pins fail!
    $gateShaOk = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $shaZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir, '-ExpectedCommitSha', $actualSha
    )
    Assert-Equal 0 $gateShaOk.ExitCode "8C-1a verify-release-zip.ps1 must accept matching lowercase -ExpectedCommitSha. Output:`n$($gateShaOk.Combined)"

    $gateShaUpperOk = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $shaZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir, '-ExpectedCommitSha', $actualSha.ToUpperInvariant()
    )
    Assert-Equal 0 $gateShaUpperOk.ExitCode "8C-1b verify-release-zip.ps1 must accept matching uppercase -ExpectedCommitSha. Output:`n$($gateShaUpperOk.Combined)"

    $gateShaWrong = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $shaZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir, '-ExpectedCommitSha', $wrongSha
    )
    Assert-True ($gateShaWrong.ExitCode -ne 0) "8C-2a verify-release-zip.ps1 MUST reject wrong -ExpectedCommitSha at same version ($($Ctx.ExpectedVersion))"
    Assert-Contains $gateShaWrong.Combined 'RELEASE GATE FAILED' "8C-2a wrong SHA rejection must report RELEASE GATE FAILED"

    foreach ($badSha in @('deadbeef', '', '   ', " $actualSha ")) {
        $gateBadSha = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
            '-ZipPath', $shaZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir, '-ExpectedCommitSha', $badSha
        )
        Assert-True ($gateBadSha.ExitCode -ne 0) "8C-2b verify-release-zip.ps1 MUST reject invalid/empty/padded -ExpectedCommitSha='$badSha'"
    }
    # 8C-2c: Exact 41-char trailing-LF pin (and trailing-LF version + trailing-LF ProductVersion suffix) MUST be rejected by \A...\z!
    $lfVerifyCmd = @"
`$pin = '$actualSha' + [char]10
& '$($verifyScript.Replace("'", "''"))' -ZipPath '$($shaZip.Replace("'", "''"))' -ExpectedVersion '$($Ctx.ExpectedVersion)' -RefsDir '$($Ctx.ProtocolDir.Replace("'", "''"))' -ExpectedCommitSha `$pin
"@
    $gateLfPin = Invoke-PsScriptCommand -Command $lfVerifyCmd -WorkingDirectory $Ctx.RepoRoot
    Assert-True ($gateLfPin.ExitCode -ne 0) "8C-2c verify-release-zip.ps1 MUST reject 41-char trailing-LF -ExpectedCommitSha"
    Assert-Contains $gateLfPin.Combined 'trailing newline' "8C-2c verify-release-zip.ps1 trailing-LF rejection must hit strict SHA gate"

    $lfVerCmd = @"
`$v = '$($Ctx.ExpectedVersion)' + [char]10
& '$($verifyScript.Replace("'", "''"))' -ZipPath '$($shaZip.Replace("'", "''"))' -ExpectedVersion `$v -RefsDir '$($Ctx.ProtocolDir.Replace("'", "''"))'
"@
    $gateLfVer = Invoke-PsScriptCommand -Command $lfVerCmd -WorkingDirectory $Ctx.RepoRoot
    Assert-True ($gateLfVer.ExitCode -ne 0) "8C-2d verify-release-zip.ps1 MUST reject trailing-LF -ExpectedVersion"
    Assert-Contains $gateLfVer.Combined 'RELEASE GATE FAILED' "8C-2d verify-release-zip.ps1 trailing-LF version rejection must hit version gate"

    $lfSuffixBuild = Build-IsolatedMetadataZip -Tag 'lfsha' -ExtraMsbuildProps @("-p:IncludeSourceRevisionInInformationalVersion=false", "-p:InformationalVersion=$($Ctx.ExpectedVersion)+$actualSha%0A")
    $gateLfSuffix = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $lfSuffixBuild.ZipPath, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir, '-ExpectedCommitSha', $actualSha
    )
    Assert-True ($gateLfSuffix.ExitCode -ne 0) "8C-2e verify-release-zip.ps1 MUST reject DLL ProductVersion carrying trailing-LF +sha suffix"
    Assert-Contains $gateLfSuffix.Combined 'RELEASE GATE FAILED' "8C-2e DLL trailing-LF ProductVersion suffix rejection must hit RELEASE GATE FAILED"

    # 8C-3: Plain local build ZIP (ProductVersion = "1.4.1", no +sha) — omitted pin PASSES, supplied valid pin FAILS!
    $gatePlainOmit = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $plainZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir
    )
    Assert-Equal 0 $gatePlainOmit.ExitCode "8C-3a plain local build ZIP must pass when -ExpectedCommitSha is omitted. Output:`n$($gatePlainOmit.Combined)"

    $gatePlainPinned = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $plainZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir, '-ExpectedCommitSha', $actualSha
    )
    Assert-True ($gatePlainPinned.ExitCode -ne 0) "8C-3b plain local build ZIP without +sha MUST fail when -ExpectedCommitSha is supplied"
    Assert-Contains $gatePlainPinned.Combined 'RELEASE GATE FAILED' "8C-3b plain build pin failure must report RELEASE GATE FAILED"

    # 8C-4: Normal package.ps1 path with same-version sandbox — wrong/empty SHA preserves sentinel ZIP; matching SHA and omitted SHA both succeed!
    Copy-Item -LiteralPath $shaDllPath -Destination (Join-Path $sbRoot 'src\MonsterPathPredictor\stale-built.dll') -Force
    $sbShaJson = [System.IO.File]::ReadAllText($srcManifestFullPath, [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText((Join-Path $sbRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json'), $sbShaJson, [System.Text.UTF8Encoding]::new($false))
    $sbShaCsproj = @"
<Project>
  <PropertyGroup>
    <Version>$($Ctx.ExpectedVersion)</Version>
  </PropertyGroup>
  <Target Name="Build">
    <MakeDir Directories="`$(MSBuildProjectDirectory)\bin\`$(Configuration)\netstandard2.0" />
    <Copy SourceFiles="`$(MSBuildProjectDirectory)\stale-built.dll" DestinationFiles="`$(MSBuildProjectDirectory)\bin\`$(Configuration)\netstandard2.0\MonsterPathPredictor.dll" />
    <Copy SourceFiles="`$(MSBuildProjectDirectory)\MonsterPathPredictor.json" DestinationFolder="`$(MSBuildProjectDirectory)\bin\`$(Configuration)\netstandard2.0" />
    <Copy SourceFiles="`$(MSBuildProjectDirectory)\config.json" DestinationFolder="`$(MSBuildProjectDirectory)\bin\`$(Configuration)\netstandard2.0" />
  </Target>
</Project>
"@
    [System.IO.File]::WriteAllText((Join-Path $sbRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj'), $sbShaCsproj, [System.Text.UTF8Encoding]::new($false))
    $sbShaSentinelZip = Join-Path $sbRoot "dist\$($Ctx.DistZipName)"
    [System.IO.File]::WriteAllText($sbShaSentinelZip, 'SENTINEL-DO-NOT-PUBLISH-WRONG-SHA-ZIP', [System.Text.UTF8Encoding]::new($false))
    $sbShaSentinelHash = Get-FileSha256 $sbShaSentinelZip

    $rPkgWrongSha = Invoke-PsScriptFile -ScriptPath (Join-Path $sbRoot 'scripts\package.ps1') -WorkingDirectory $sbRoot -ScriptArgs @(
        '-Configuration', 'Release', '-ExpectedVersion', $Ctx.ExpectedVersion, '-ExpectedCommitSha', $wrongSha
    )
    Assert-True ($rPkgWrongSha.ExitCode -ne 0) "8C-4a package.ps1 MUST reject wrong -ExpectedCommitSha at same version ($($Ctx.ExpectedVersion))"
    Assert-Contains $rPkgWrongSha.Combined 'RELEASE GATE FAILED' "8C-4a package.ps1 wrong SHA must fail via actual-ZIP release gate"
    Assert-Equal $sbShaSentinelHash (Get-FileSha256 $sbShaSentinelZip) "8C-4a sentinel ZIP must stay byte-identical when -ExpectedCommitSha mismatches"
    Assert-NoMatchingFiles -Directory (Join-Path $sbRoot 'dist') -Patterns @('stage-*', '*.tmp', '*.bak') -Message "8C-4a clean sandbox dist after wrong-SHA rejection"

    foreach ($badPkgSha in @('', '   ')) {
        $rPkgBadSha = Invoke-PsScriptFile -ScriptPath (Join-Path $sbRoot 'scripts\package.ps1') -WorkingDirectory $sbRoot -ScriptArgs @(
            '-Configuration', 'Release', '-ExpectedVersion', $Ctx.ExpectedVersion, '-ExpectedCommitSha', $badPkgSha
        )
        Assert-True ($rPkgBadSha.ExitCode -ne 0) "8C-4b package.ps1 MUST reject explicitly supplied empty/whitespace -ExpectedCommitSha"
        Assert-Equal $sbShaSentinelHash (Get-FileSha256 $sbShaSentinelZip) "8C-4b sentinel ZIP must stay byte-identical when invalid -ExpectedCommitSha is supplied"
    }
    $lfPkgCmd = @"
`$pin = '$actualSha' + [char]10
& '$((Join-Path $sbRoot 'scripts\package.ps1').Replace("'", "''"))' -Configuration Release -ExpectedVersion '$($Ctx.ExpectedVersion)' -ExpectedCommitSha `$pin
"@
    $rPkgLfSha = Invoke-PsScriptCommand -Command $lfPkgCmd -WorkingDirectory $sbRoot
    Assert-True ($rPkgLfSha.ExitCode -ne 0) "8C-4b-lf package.ps1 MUST reject 41-char trailing-LF -ExpectedCommitSha"
    Assert-Contains $rPkgLfSha.Combined 'trailing newline' "8C-4b-lf package.ps1 trailing-LF rejection must hit strict SHA gate"
    Assert-Equal $sbShaSentinelHash (Get-FileSha256 $sbShaSentinelZip) "8C-4b-lf sentinel ZIP must stay byte-identical when trailing-LF -ExpectedCommitSha is supplied"

    $rPkgMatchSha = Invoke-PsScriptFile -ScriptPath (Join-Path $sbRoot 'scripts\package.ps1') -WorkingDirectory $sbRoot -ScriptArgs @(
        '-Configuration', 'Release', '-ExpectedVersion', $Ctx.ExpectedVersion, '-ExpectedCommitSha', $actualSha
    )
    Assert-Equal 0 $rPkgMatchSha.ExitCode "8C-4c package.ps1 must pass when -ExpectedCommitSha matches. Output:`n$($rPkgMatchSha.Combined)"
    Assert-True ((Get-FileSha256 $sbShaSentinelZip) -ne $sbShaSentinelHash) "8C-4c package.ps1 with matching SHA must publish updated ZIP"

    $rPkgOmitSha = Invoke-PsScriptFile -ScriptPath (Join-Path $sbRoot 'scripts\package.ps1') -WorkingDirectory $sbRoot -ScriptArgs @(
        '-Configuration', 'Release', '-ExpectedVersion', $Ctx.ExpectedVersion
    )
    Assert-Equal 0 $rPkgOmitSha.ExitCode "8C-4d package.ps1 must pass when -ExpectedCommitSha is omitted. Output:`n$($rPkgOmitSha.Combined)"

    return "ZIP verified (v$($Ctx.ExpectedVersion)): 3 forward-slash entries, exact Assembly/File/Product+SHA/ModManifest/Controller.Version/PackageJson/Csproj (sdk 4.1.14), MZ DLL (0 path leaks), + 3 version gates & K1 plain/SHA/positional gates verified"
} finally {
    Remove-E2ETempDir -Path $tmp
}
