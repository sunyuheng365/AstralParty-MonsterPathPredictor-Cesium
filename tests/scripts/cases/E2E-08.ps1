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
    #           ProductVersion, strict 3-part X.Y.Z, sdkVersion=3.8.3, and 0 builder path leaks).
    $verifyScript = Join-Path $Ctx.RepoRoot 'scripts\verify-release-zip.ps1'
    Assert-True (Test-Path -LiteralPath $verifyScript -PathType Leaf) "Missing scripts/verify-release-zip.ps1"
    $gateOk = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $distZip,
        '-ExpectedVersion', $Ctx.ExpectedVersion,
        '-RefsDir', $Ctx.ProtocolDir,
        '-ExpectedModId', $Ctx.ModId,
        '-ExpectedSdkVersion', '3.8.3',
        '-CsprojPath', (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj'),
        '-SourceManifestPath', (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.json')
    )
    Assert-Equal 0 $gateOk.ExitCode "verify-release-zip.ps1 must pass on packaged ZIP. Output:`n$($gateOk.Combined)"
    Assert-Contains $gateOk.StdOut "controllerVersion=$($Ctx.ExpectedVersion)" "Release gate verified live in-game MonsterPathController.Version"
    Assert-Contains $gateOk.StdOut "modManifest=$($Ctx.ExpectedVersion)" "Release gate verified SDK-serialized ModManifest version"
    Assert-Contains $gateOk.StdOut 'sdkVersion=3.8.3' "Release gate verified SDK compatibility version 3.8.3"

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
    Assert-True ($gateBadJsonA.ExitCode -ne 0) "8B-1a gate MUST reject tampered 1.1.6 JSON vs compiled 1.4.0 DLL when ExpectedVersion=1.1.6"
    $gateBadJsonB = Invoke-PsScriptFile -ScriptPath $verifyScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @(
        '-ZipPath', $tamperedZip, '-ExpectedVersion', $Ctx.ExpectedVersion, '-RefsDir', $Ctx.ProtocolDir
    )
    Assert-True ($gateBadJsonB.ExitCode -ne 0) "8B-1b gate MUST reject tampered 1.1.6 JSON vs compiled 1.4.0 DLL when ExpectedVersion=$($Ctx.ExpectedVersion)"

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
    Assert-True ($rPkgMismatch.ExitCode -ne 0) "8B-3 normal package.ps1 MUST reject DLL (1.4.0) vs JSON/csproj (1.1.6) mismatch. Output:`n$($rPkgMismatch.Combined)"
    Assert-Contains $rPkgMismatch.Combined 'RELEASE GATE FAILED' "8B-3 package.ps1 must fail via actual-ZIP release gate"
    Assert-Equal $sbSentinelHash (Get-FileSha256 $sbSentinelZip) "8B-3 existing sentinel ZIP must stay byte-identical when release gate rejects"
    Assert-NoMatchingFiles -Directory (Join-Path $sbRoot 'dist') -Patterns @('stage-*', '*.tmp', '*.bak') -Message "8B-3 clean sandbox dist after gate rejection"

    return "ZIP verified (v$($Ctx.ExpectedVersion)): 3 forward-slash entries, exact Assembly/File/Product/ModManifest/Controller.Version/PackageJson/Csproj (sdk 3.8.3), MZ DLL (0 path leaks), + 3 mismatch gates intercepted"
} finally {
    Remove-E2ETempDir -Path $tmp
}
