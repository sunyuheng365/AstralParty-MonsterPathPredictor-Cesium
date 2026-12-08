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

    $rawJson = Get-Content -LiteralPath $jOut -Raw -Encoding UTF8
    $doc = $rawJson | ConvertFrom-Json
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

    # R15-M3: Strict raw-JSON + in-memory validation of Gate 5 directDamageGate and directDamageAudit consistency.
    if ((Test-Path -Path 'variable:rawJson') -and $null -ne $rawJson) {
        if (-not ('MppE2E10Gate5JsonScanner' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

public static class MppE2E10Gate5JsonScanner
{
    public static void Validate(string json)
    {
        if (string.IsNullOrEmpty(json)) throw new InvalidOperationException("10B raw JSON report is empty");
        int i = 0;
        if (json[0] == '\uFEFF') i = 1;
        SkipWs(json, ref i);
        ExpectChar(json, ref i, '{');
        var rootKeys = new HashSet<string>(StringComparer.Ordinal);
        bool sawGates = false;
        bool sawDdAudit = false;
        SkipWs(json, ref i);
        if (i < json.Length && json[i] == '}') { i++; }
        else
        {
            while (true)
            {
                SkipWs(json, ref i);
                string key = ReadString(json, ref i);
                if (!rootKeys.Add(key)) throw new InvalidOperationException("10B raw JSON duplicate root key: " + key);
                SkipWs(json, ref i);
                ExpectChar(json, ref i, ':');
                SkipWs(json, ref i);
                if (string.Equals(key, "gates", StringComparison.Ordinal))
                {
                    sawGates = true;
                    ValidateGates(json, ref i);
                }
                else if (string.Equals(key, "directDamageAudit", StringComparison.Ordinal))
                {
                    sawDdAudit = true;
                    ValidateDirectDamageAudit(json, ref i);
                }
                else
                {
                    SkipValue(json, ref i);
                }
                SkipWs(json, ref i);
                if (i < json.Length && json[i] == ',') { i++; continue; }
                ExpectChar(json, ref i, '}');
                break;
            }
        }
        SkipWs(json, ref i);
        if (i != json.Length) throw new InvalidOperationException("10B raw JSON trailing content after root object");
        if (!sawGates) throw new InvalidOperationException("10B raw JSON missing gates");
        if (!sawDdAudit) throw new InvalidOperationException("10B raw JSON missing directDamageAudit");
    }

    private static void ValidateGates(string s, ref int i)
    {
        ExpectChar(s, ref i, '{');
        var keys = new HashSet<string>(StringComparer.Ordinal);
        bool sawDdGate = false;
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == '}') { i++; }
        else
        {
            while (true)
            {
                SkipWs(s, ref i);
                string k = ReadString(s, ref i);
                if (!keys.Add(k)) throw new InvalidOperationException("10B raw JSON duplicate gates key: " + k);
                SkipWs(s, ref i);
                ExpectChar(s, ref i, ':');
                SkipWs(s, ref i);
                if (string.Equals(k, "directDamageGate", StringComparison.Ordinal))
                {
                    sawDdGate = true;
                    string v = ReadString(s, ref i);
                    if (!string.Equals(v, "PASS", StringComparison.Ordinal) &&
                        !string.Equals(v, "INSUFFICIENT_SAMPLE", StringComparison.Ordinal))
                        throw new InvalidOperationException("10B raw JSON invalid gates.directDamageGate (len=" + v.Length + ")");
                }
                else
                {
                    SkipValue(s, ref i);
                }
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                ExpectChar(s, ref i, '}');
                break;
            }
        }
        if (!sawDdGate) throw new InvalidOperationException("10B raw JSON missing gates.directDamageGate");
    }

    private static void ValidateDirectDamageAudit(string s, ref int i)
    {
        ExpectChar(s, ref i, '{');
        var keys = new HashSet<string>(StringComparer.Ordinal);
        bool sawTotal = false;
        bool sawSkills = false;
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == '}') { i++; }
        else
        {
            while (true)
            {
                SkipWs(s, ref i);
                string k = ReadString(s, ref i);
                if (!keys.Add(k)) throw new InvalidOperationException("10B raw JSON duplicate directDamageAudit key: " + k);
                SkipWs(s, ref i);
                ExpectChar(s, ref i, ':');
                SkipWs(s, ref i);
                if (string.Equals(k, "totalMismatches", StringComparison.Ordinal))
                {
                    sawTotal = true;
                    string tok = ReadCanonicalNonNegIntToken(s, ref i, "directDamageAudit.totalMismatches");
                    if (!string.Equals(tok, "0", StringComparison.Ordinal))
                        throw new InvalidOperationException("10B raw JSON directDamageAudit.totalMismatches must be 0 (got '" + tok + "')");
                }
                else if (string.Equals(k, "skills", StringComparison.Ordinal))
                {
                    sawSkills = true;
                    ValidateSkillsArray(s, ref i);
                }
                else
                {
                    SkipValue(s, ref i);
                }
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                ExpectChar(s, ref i, '}');
                break;
            }
        }
        if (!sawTotal) throw new InvalidOperationException("10B raw JSON missing directDamageAudit.totalMismatches");
        if (!sawSkills) throw new InvalidOperationException("10B raw JSON missing directDamageAudit.skills");
    }

    private static void ValidateSkillsArray(string s, ref int i)
    {
        ExpectChar(s, ref i, '[');
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == ']') { i++; return; }
        while (true)
        {
            SkipWs(s, ref i);
            ExpectChar(s, ref i, '{');
            var keys = new HashSet<string>(StringComparer.Ordinal);
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; }
            else
            {
                while (true)
                {
                    SkipWs(s, ref i);
                    string k = ReadString(s, ref i);
                    if (!keys.Add(k)) throw new InvalidOperationException("10B raw JSON duplicate skill key: " + k);
                    SkipWs(s, ref i);
                    ExpectChar(s, ref i, ':');
                    SkipWs(s, ref i);
                    if (string.Equals(k, "mismatches", StringComparison.Ordinal))
                    {
                        string tok = ReadCanonicalNonNegIntToken(s, ref i, "skill.mismatches");
                        if (!string.Equals(tok, "0", StringComparison.Ordinal))
                            throw new InvalidOperationException("10B raw JSON skill.mismatches must be 0 (got '" + tok + "')");
                    }
                    else if (string.Equals(k, "opportunities", StringComparison.Ordinal) ||
                             string.Equals(k, "observations", StringComparison.Ordinal) ||
                             string.Equals(k, "matches", StringComparison.Ordinal) ||
                             string.Equals(k, "unresolved", StringComparison.Ordinal))
                    {
                        ReadCanonicalNonNegIntToken(s, ref i, "skill." + k);
                    }
                    else if (string.Equals(k, "subMatches", StringComparison.Ordinal))
                    {
                        ValidateSubMatches(s, ref i);
                    }
                    else
                    {
                        SkipValue(s, ref i);
                    }
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    ExpectChar(s, ref i, '}');
                    break;
                }
            }
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ',') { i++; continue; }
            ExpectChar(s, ref i, ']');
            break;
        }
    }

    private static void ValidateSubMatches(string s, ref int i)
    {
        ExpectChar(s, ref i, '{');
        var keys = new HashSet<string>(StringComparer.Ordinal);
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == '}') { i++; return; }
        while (true)
        {
            SkipWs(s, ref i);
            string k = ReadString(s, ref i);
            if (!keys.Add(k)) throw new InvalidOperationException("10B raw JSON duplicate subMatches key: " + k);
            SkipWs(s, ref i);
            ExpectChar(s, ref i, ':');
            SkipWs(s, ref i);
            ReadCanonicalNonNegIntToken(s, ref i, "subMatches." + k);
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ',') { i++; continue; }
            ExpectChar(s, ref i, '}');
            break;
        }
    }

    private static string ReadCanonicalNonNegIntToken(string s, ref int i, string label)
    {
        int start = i;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == ',' || c == '}' || c == ']' || c == ' ' || c == '\t' || c == '\r' || c == '\n') break;
            i++;
        }
        string tok = s.Substring(start, i - start);
        if (tok.Length == 0) throw new InvalidOperationException("10B raw JSON missing integer for " + label);
        if (tok.Length > 1 && tok[0] == '0') throw new InvalidOperationException("10B raw JSON non-canonical integer for " + label + ": '" + tok + "'");
        for (int p = 0; p < tok.Length; p++)
            if (tok[p] < '0' || tok[p] > '9')
                throw new InvalidOperationException("10B raw JSON non-integer token for " + label + ": '" + tok + "'");
        long parsed;
        if (!long.TryParse(tok, NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
            throw new InvalidOperationException("10B raw JSON integer overflow for " + label + ": '" + tok + "'");
        return tok;
    }

    private static string ReadString(string s, ref int i)
    {
        ExpectChar(s, ref i, '"');
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '"') return sb.ToString();
            if (c == '\\')
            {
                if (i >= s.Length) throw new InvalidOperationException("10B raw JSON unterminated escape");
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new InvalidOperationException("10B raw JSON short \\u escape");
                        int code = 0;
                        for (int h = 0; h < 4; h++)
                        {
                            char hc = s[i + h];
                            int hv = (hc >= '0' && hc <= '9') ? (hc - '0')
                                : (hc >= 'a' && hc <= 'f') ? (10 + hc - 'a')
                                : (hc >= 'A' && hc <= 'F') ? (10 + hc - 'A')
                                : -1;
                            if (hv < 0) throw new InvalidOperationException("10B raw JSON invalid \\u hex digit");
                            code = (code << 4) | hv;
                        }
                        sb.Append((char)code);
                        i += 4;
                        break;
                    default: throw new InvalidOperationException("10B raw JSON invalid escape: \\" + e);
                }
            }
            else if (c < 0x20)
            {
                throw new InvalidOperationException("10B raw JSON unescaped control char");
            }
            else
            {
                sb.Append(c);
            }
        }
        throw new InvalidOperationException("10B raw JSON unterminated string");
    }

    private static void SkipValue(string s, ref int i)
    {
        SkipWs(s, ref i);
        if (i >= s.Length) throw new InvalidOperationException("10B raw JSON unexpected EOF");
        char c = s[i];
        if (c == '"') { ReadString(s, ref i); return; }
        if (c == '{')
        {
            i++; SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return; }
            while (true)
            {
                SkipWs(s, ref i); ReadString(s, ref i); SkipWs(s, ref i); ExpectChar(s, ref i, ':');
                SkipValue(s, ref i); SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                ExpectChar(s, ref i, '}'); return;
            }
        }
        if (c == '[')
        {
            i++; SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return; }
            while (true)
            {
                SkipValue(s, ref i); SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                ExpectChar(s, ref i, ']'); return;
            }
        }
        while (i < s.Length)
        {
            c = s[i];
            if (c == ',' || c == '}' || c == ']' || c == ' ' || c == '\t' || c == '\r' || c == '\n') break;
            i++;
        }
    }

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
    }

    private static void ExpectChar(string s, ref int i, char expected)
    {
        if (i >= s.Length || s[i] != expected)
            throw new InvalidOperationException("10B raw JSON expected '" + expected + "' at offset " + i);
        i++;
    }
}
'@
        }
        [MppE2E10Gate5JsonScanner]::Validate([string]$rawJson)
    }

    function Get-E2E10ScalarNonNegInt64 {
        param([object]$Owner, [string]$PropName, [string]$Label)
        Assert-True ($null -ne $Owner) "$Label owner object is null"
        $prop = $Owner.PSObject.Properties[$PropName]
        Assert-True ($null -ne $prop) "$Label missing property '$PropName'"
        $v = $prop.Value
        Assert-True ($null -ne $v) "$Label must be a scalar integer (got null)"
        Assert-True (-not ($v -is [System.Array]) -and -not ($v -is [System.Collections.IList])) "$Label must be a scalar integer (got array/list)"
        $isInt = ($v -is [int]) -or ($v -is [long]) -or ($v -is [int16]) -or ($v -is [sbyte]) -or
            ($v -is [byte]) -or ($v -is [uint16]) -or ($v -is [uint32]) -or ($v -is [uint64])
        Assert-True $isInt "$Label must be a strict integer CLR type (got '$v' [$($v.GetType().FullName)])"
        if ($v -is [uint64]) {
            Assert-True ($v -le [uint64][long]::MaxValue) "$Label overflows Int64 (got '$v')"
        }
        $n = [long]$v
        Assert-True ($n -ge 0) "$Label must be >= 0 (got $n)"
        return $n
    }

    Assert-True ($null -ne $doc.PSObject.Properties['gates'] -and $null -ne $doc.gates) "10B report missing gates"
    $ddGateProp = $doc.gates.PSObject.Properties['directDamageGate']
    Assert-True ($null -ne $ddGateProp) "10B report missing gates.directDamageGate"
    $ddGateRaw = $ddGateProp.Value
    Assert-True ($null -ne $ddGateRaw -and ($ddGateRaw -is [string]) -and -not ($ddGateRaw -is [System.Array])) "10B report gates.directDamageGate must be a scalar string"
    $ddGate = [string]$ddGateRaw
    $ddGateIsPass = [string]::Equals($ddGate, 'PASS', [System.StringComparison]::Ordinal)
    $ddGateIsInsuff = [string]::Equals($ddGate, 'INSUFFICIENT_SAMPLE', [System.StringComparison]::Ordinal)
    Assert-True ($ddGateIsPass -or $ddGateIsInsuff) "10B Gate 5 directDamageGate must be ordinal PASS or INSUFFICIENT_SAMPLE (got len=$($ddGate.Length))"

    $ddAuditProp = $doc.PSObject.Properties['directDamageAudit']
    Assert-True ($null -ne $ddAuditProp -and $null -ne $ddAuditProp.Value) "10B report missing directDamageAudit evidence"
    $ddAudit = $ddAuditProp.Value
    $ddMismatches = Get-E2E10ScalarNonNegInt64 -Owner $ddAudit -PropName 'totalMismatches' -Label '10B directDamageAudit.totalMismatches'
    Assert-Equal 0L $ddMismatches "10B Gate 5 directDamageAudit mismatches == 0"

    $ddSkillsProp = $ddAudit.PSObject.Properties['skills']
    Assert-True ($null -ne $ddSkillsProp -and $null -ne $ddSkillsProp.Value) "10B report missing directDamageAudit.skills"
    $ddSkillsRaw = $ddSkillsProp.Value
    Assert-True (($ddSkillsRaw -is [System.Array]) -or ($ddSkillsRaw -is [System.Collections.IList])) "10B directDamageAudit.skills must be an array"
    Assert-True ($ddSkillsRaw.Count -gt 0) "10B directDamageAudit.skills must not be empty"

    $ddSkillLookup = New-Object 'System.Collections.Generic.Dictionary[string,object]' ([System.StringComparer]::Ordinal)
    [long]$sumDdSkillMismatches = 0
    for ($si = 0; $si -lt $ddSkillsRaw.Count; $si++) {
        $skObj = $ddSkillsRaw[$si]
        Assert-True ($null -ne $skObj) "10B directDamageAudit.skills[$si] is null"
        $skKeyProp = $skObj.PSObject.Properties['key']
        Assert-True ($null -ne $skKeyProp -and ($skKeyProp.Value -is [string]) -and $skKeyProp.Value.Length -gt 0) "10B directDamageAudit.skills[$si] missing string key"
        $skKey = [string]$skKeyProp.Value
        Assert-True (-not $ddSkillLookup.ContainsKey($skKey)) "10B duplicate directDamageAudit skill key '$skKey'"
        $ddSkillLookup.Add($skKey, $skObj)
        $skOpp = Get-E2E10ScalarNonNegInt64 -Owner $skObj -PropName 'opportunities' -Label "10B directDamageAudit.$skKey.opportunities"
        $skObs = Get-E2E10ScalarNonNegInt64 -Owner $skObj -PropName 'observations' -Label "10B directDamageAudit.$skKey.observations"
        $skMat = Get-E2E10ScalarNonNegInt64 -Owner $skObj -PropName 'matches' -Label "10B directDamageAudit.$skKey.matches"
        $skMis = Get-E2E10ScalarNonNegInt64 -Owner $skObj -PropName 'mismatches' -Label "10B directDamageAudit.$skKey.mismatches"
        $skUnr = Get-E2E10ScalarNonNegInt64 -Owner $skObj -PropName 'unresolved' -Label "10B directDamageAudit.$skKey.unresolved"
        Assert-Equal 0L $skMis "10B directDamageAudit.$skKey.mismatches == 0"
        Assert-True ($skMat -le $skObs -and (($skObs - $skMat) -eq $skMis)) "10B directDamageAudit.$skKey observations == matches + mismatches"
        Assert-True ($skObs -le $skOpp -and (($skOpp - $skObs) -eq $skUnr)) "10B directDamageAudit.$skKey opportunities == observations + unresolved"
        Assert-True ($skMis -le ([long]::MaxValue - $sumDdSkillMismatches)) "10B directDamageAudit skill mismatches sum overflow"
        $sumDdSkillMismatches = [long]($sumDdSkillMismatches + $skMis)
        $subProp = $skObj.PSObject.Properties['subMatches']
        Assert-True ($null -ne $subProp -and ($subProp.Value -is [System.Management.Automation.PSCustomObject])) "10B directDamageAudit.$skKey missing subMatches object"
        foreach ($smp in $subProp.Value.PSObject.Properties) {
            $smpVal = Get-E2E10ScalarNonNegInt64 -Owner $subProp.Value -PropName $smp.Name -Label "10B directDamageAudit.$skKey.subMatches.$($smp.Name)"
            Assert-True ($smpVal -le $skMat) "10B directDamageAudit.$skKey.subMatches.$($smp.Name) ($smpVal) exceeds matches ($skMat)"
        }
        $sampProp = $skObj.PSObject.Properties['samples']
        if ($null -ne $sampProp) {
            $sampRaw = $sampProp.Value
            Assert-True ($null -ne $sampRaw -and (($sampRaw -is [System.Array]) -or ($sampRaw -is [System.Collections.IList])) -and $sampRaw.Count -eq 0) "10B directDamageAudit.$skKey.samples must be empty when mismatches == 0"
        }
    }
    Assert-True ($ddMismatches -eq $sumDdSkillMismatches) "10B directDamageAudit.totalMismatches must equal sum of skill mismatches"

    # Match ReplayCertifier ReportWriter.HasRequiredDirectDamageCoverage (all 13 skills & 26 conditional branches).
    $requiredDdSubChecks = [ordered]@{
        'pirate1004'      = @('hitMatch', 'negSleepOrCd')
        'halberd1010'     = @('hitMatch')
        'firecracker1016' = @('hitMatch')
        'jelly1022'       = @('hitMatch', 'negInRange5Safe')
        'azusa1026'       = @('hitMatch', 'negHighHandOrDisabled')
        'loudmouth1031'   = @('hitMatch')
        'omen1038'        = @('hitMatch', 'negDiff0NoCast', 'negNoRemoldTarget')
        'chaos1039'       = @('hitMatch', 'negNoRemoldTarget')
        'pinata1040'      = @('hitMatch', 'negStep0Safe')
        'gawu1071'        = @('hitMarked', 'hitUncondLowHp', 'negHighHpUnmarked', 'negUnmarkedOrRange')
        'dino1072'        = @('hitMatch')
        'bear1073'        = @('hitMatch', 'negCd')
        'trendy1076'      = @('hitMatch', 'hitTieMatch', 'negInRange6Safe')
    }
    $hasAllRequiredDdCoverage = $true
    foreach ($reqSkill in $requiredDdSubChecks.Keys) {
        Assert-True ($ddSkillLookup.ContainsKey($reqSkill)) "10B directDamageAudit.skills missing required skill '$reqSkill'"
        $skObj = $ddSkillLookup[$reqSkill]
        $subDict = New-Object 'System.Collections.Generic.Dictionary[string,long]' ([System.StringComparer]::Ordinal)
        foreach ($smp in $skObj.subMatches.PSObject.Properties) {
            Assert-True (-not $subDict.ContainsKey($smp.Name)) "10B duplicate subMatches key '$($smp.Name)' on '$reqSkill'"
            $subDict.Add($smp.Name, [long]$smp.Value)
        }
        foreach ($reqSub in $requiredDdSubChecks[$reqSkill]) {
            if (-not $subDict.ContainsKey($reqSub) -or $subDict[$reqSub] -le 0L) {
                $hasAllRequiredDdCoverage = $false
            }
        }
    }
    $expectedDdGate = if ($hasAllRequiredDdCoverage) { 'PASS' } else { 'INSUFFICIENT_SAMPLE' }
    Assert-True ([string]::Equals($ddGate, $expectedDdGate, [System.StringComparison]::Ordinal)) "10B Gate 5 directDamageGate '$ddGate' contradicts audit coverage (expected '$expectedDdGate')"
    $gateVerdicts = "coverage=$($doc.gates.coverageGate), aggro=$($doc.gates.aggroGate), thief=$($doc.gates.thiefGate), calib=$($doc.gates.calibGate), mechanic=$($doc.gates.mechanicGate), directDamage=$ddGate"
    return "SelfTests PASS + full offline stratified certification $expectedCount/$expectedCount replays across $($doc.byMap.Count) maps / $($doc.byMapDifficulty.Count) map-diff cells / $($doc.byMapVariantDifficulty.Count) variant triples (gates=[$gateVerdicts], mechanicMismatches=$($doc.mechanicAudit.totalMismatches), ddMismatches=$ddMismatches, aggro=$($doc.aggressiveDeterministic.hits)/$($doc.aggressiveDeterministic.total), thief=$($doc.thiefDeterministic.hits)/$($doc.thiefDeterministic.total), |z|<=$($doc.gates.worstAbsZ), networkAttempts=0)"
} finally {
    Remove-E2ETempDir -Path $tmp
}
