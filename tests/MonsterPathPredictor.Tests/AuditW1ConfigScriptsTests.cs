#if HAS_GAME_REFS
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CesiumLoader.SDK.Configuration;
using MonsterPathPredictor.Config;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    [Collection("PlatformProfileState")]
    public sealed class AuditW1ConfigScriptsTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("mpp-w1-").FullName;
        private string Live => Path.Combine(_dir, "config.json");
        private ModConfig Open() => ModConfig.ForModId("W1_" + Guid.NewGuid().ToString("N"), _dir);
        private static string Hash(string text) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        private static string Config(int depth) => $$"""{"configVersion":3,"previewSteps":{{depth}},"enabled":true}""";

        public AuditW1ConfigScriptsTests() => PredictorConfig.ResetCoordinatorForTests();

        public void Dispose()
        {
            PredictorConfig.ResetCoordinatorForTests();
            Directory.Delete(_dir, true);
        }

        [Theory]
        [InlineData(12, 21)]
        [InlineData(25, 25)]
        public void S12_1_MissingLiveRestoresNewestExternalEdit(int rollbackDepth, int expected)
        {
            File.WriteAllText(Live + ".mpp.mobile.tx", $"abc|{Hash(Config(11))}|{Hash(Config(12))}|{Hash(Config(21))}");
            File.WriteAllText(Live + ".mpp.rec.abc", Config(21));
            File.WriteAllText(Live + ".mpp.rb.abc", Config(rollbackDepth));

            var settings = PredictorConfig.Load(Open(), false, out bool ok);
            Assert.True(ok);
            Assert.Equal(expected, settings.PreviewSteps);
            Assert.Equal(Config(expected), File.ReadAllText(Live));
            Assert.Single(Directory.GetFiles(_dir));
        }

        [Fact]
        public void S12_2_TornLivePreservesDesktopRecovery()
        {
            string journal = $"v2\nabc\ncommit\n{Hash(Config(11))}\n{Hash(Config(12))}\n\n";
            File.WriteAllText(Live + ".mpp.tx", journal);
            File.WriteAllText(Live + ".mpp.abc.bak", Config(11));
            File.WriteAllText(Live, Config(12) + " trailing");
            PredictorConfig.Load(Open(), true, out bool ok);
            Assert.False(ok);
            Assert.Equal(Config(11), File.ReadAllText(Live + ".mpp.abc.bak"));
            Assert.Equal(journal, File.ReadAllText(Live + ".mpp.tx"));
            Assert.Equal(Config(12) + " trailing", File.ReadAllText(Live));
        }

        [Fact]
        public void S12_3_ExhaustedConflictsKeepLatestDepthAndPendingWidth()
        {
            File.WriteAllText(Live, Config(12));
            var cfg = Open();
            var patch = new StylePendingPatch();
            var depths = new[] { 13, 14, 25 };
            int writes = 0;
            PredictorConfig.TestBeforeCommit = path => File.WriteAllText(path, Config(depths[writes++]));
            var result = PredictorConfig.ApplyStyleMutationAndPersist(cfg, PredictorConfig.Load(cfg, false),
                patch, s => s.LineWidth = 6, false);
            Assert.Equal(3, writes);
            Assert.False(result.SaveOk);
            Assert.True(result.ExternalChanged);
            Assert.True(patch.HasPending);
            Assert.Equal(25, result.Settings.PreviewSteps);
            Assert.Equal(6, result.Settings.LineWidth);

            PredictorConfig.TestBeforeCommit = null;
            var next = PredictorConfig.ApplyStyleMutationAndPersist(cfg, result.Settings, patch, s => s.PreviewSteps++, false);
            Assert.True(next.SaveOk);
            Assert.False(patch.HasPending);
            using var saved = JsonDocument.Parse(File.ReadAllText(Live));
            Assert.Equal(26, saved.RootElement.GetProperty("previewSteps").GetInt32());
            Assert.Equal(6, saved.RootElement.GetProperty("lineWidth").GetDouble());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S12_4_PostWriteReloadOnlyAdoptsStrictObjects(bool torn)
        {
            File.WriteAllText(Live, Config(12));
            var cfg = Open();
            var patch = new StylePendingPatch();
            string external = "{\"enabled\":false,\"previewSteps\":24}" + (torn ? " {\"previewSteps\":" : "");
            PredictorConfig.TestBeforePostWriteReload = path => File.WriteAllText(path, external);
            var result = PredictorConfig.ApplyStyleMutationAndPersist(cfg, PredictorConfig.Load(cfg, false),
                patch, s => s.LineWidth = 6, false);
            Assert.Equal(!torn, result.SaveOk);
            Assert.Equal(torn, result.ReloadFailed);
            Assert.Equal(torn, patch.HasPending);
            Assert.Equal(torn, result.Settings.Enabled);
            Assert.Equal(torn ? 12 : 24, result.Settings.PreviewSteps);
            Assert.Equal(external, File.ReadAllText(Live));
            if (torn)
            {
                Assert.Equal(6, result.Settings.LineWidth);
                PredictorConfig.TestBeforePostWriteReload = null;
                File.WriteAllText(Live, Config(21));
                Assert.True(PredictorConfig.SaveStylePatch(cfg, patch, out var merged));
                Assert.Equal(21, merged.PreviewSteps);
                Assert.False(patch.HasPending);
            }
        }

        [Fact]
        public void S12_6_FailedToggleReturnsExternalDepthAndPendingStyle()
        {
            File.WriteAllText(Live, Config(12));
            var cfg = Open();
            var current = PredictorConfig.Load(cfg, false);
            var patch = new StylePendingPatch();
            var styled = current.Clone();
            styled.LineWidth = 6;
            patch.RecordDiff(current, styled);
            File.WriteAllText(Live, Config(21));
            PredictorConfig.TestAfterStageWrite = path => File.WriteAllText(path, "broken");
            Assert.False(PredictorConfig.SetEnabledAndPersist(cfg, false, patch, out var merged));
            Assert.NotNull(merged);
            Assert.Equal(21, merged.PreviewSteps);
            Assert.False(merged.Enabled);
            Assert.Equal(6, merged.LineWidth);
            Assert.True(patch.HasPending);
            Assert.Equal(Config(21), File.ReadAllText(Live));
        }

        [Fact]
        public void S12_7_UnrelatedEditKeepsExactNestedTokens()
        {
            const string obj = """{"id":9007199254740993,"numbers":[1.00000000000000001]}""";
            const string array = """[9007199254740993,{"ratio":1.00000000000000001}]""";
            File.WriteAllText(Live, $$"""{"configVersion":3,"future":{{obj}},"items":{{array}}}""");
            var cfg = Open();
            var result = PredictorConfig.ApplyStyleMutationAndPersist(cfg, PredictorConfig.Load(cfg, false),
                new StylePendingPatch(), s => s.FontSize = 22, false);
            Assert.True(result.SaveOk);
            using var doc = JsonDocument.Parse(File.ReadAllText(Live));
            Assert.Equal(22, doc.RootElement.GetProperty("fontSize").GetInt32());
            Assert.Equal(obj, doc.RootElement.GetProperty("future").GetRawText());
            Assert.Equal(array, doc.RootElement.GetProperty("items").GetRawText());
        }

        private const string Id = "MonsterPathPredictor";
        private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        private static readonly string Source = Path.Combine(Root, "src", Id);
        private static readonly string Dll = typeof(PredictorConfig).Assembly.Location;
        private static readonly string Version = typeof(PredictorConfig).Assembly.GetName().Version.ToString(3);

        // Keep the process directory and PowerShell location distinct in every script test.
        private async Task<string> RunScript(string command)
        {
            var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("MPP_W1_POWERSHELL") ??
                (OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh"))
            {
                WorkingDirectory = Directory.CreateDirectory(Path.Combine(_dir, "process")).FullName,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.Environment["W1_ROOT"] = Root;
            info.Environment["W1_WORK"] = _dir;
            info.Environment["W1_VERSION"] = Version;
            string script = """
                $ErrorActionPreference = 'Stop'
                Set-StrictMode -Version Latest
                Set-Location -LiteralPath $env:W1_WORK
                $root = $env:W1_ROOT
                $verify = Join-Path $root 'scripts/verify-release-zip.ps1'
                $refs = Join-Path $root 'refs'
                """ + "\n" + command;
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                "-Command", script })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string output = await stdout;
            Assert.True(process.ExitCode == 0, output + await stderr);
            return output;
        }

        [Fact]
        public async Task S12_5_8_IncrementalPackageUsesSourceAndCallerLocation()
        {
            string scripts = Directory.CreateDirectory(Path.Combine(_dir, "scripts")).FullName;
            string src = Directory.CreateDirectory(Path.Combine(_dir, "src", Id)).FullName;
            string bin = Directory.CreateDirectory(Path.Combine(src, "bin/Release/netstandard2.0")).FullName;
            File.Copy(Path.Combine(Root, "scripts/package.ps1"), Path.Combine(scripts, "package.ps1"));
            foreach (string name in new[] { Id + ".csproj", Id + ".json", "config.json" })
                File.Copy(Path.Combine(Source, name), Path.Combine(src, name));
            File.Copy(Dll, Path.Combine(bin, Id + ".dll"));
            File.Copy(Path.Combine(src, Id + ".json"), Path.Combine(bin, Id + ".json"));
            string local = Path.Combine(bin, "config.json");
            File.WriteAllText(local, """{"enabled":false}""");
            File.SetLastWriteTimeUtc(local, File.GetLastWriteTimeUtc(Path.Combine(src, "config.json")).AddDays(1));

            // Substitute only the refs location and avoid recursively invoking dotnet test.
            File.WriteAllText(Path.Combine(scripts, "verify-release-zip.ps1"), """
                param($ZipPath, $ExpectedVersion, $RefsDir, $ExpectedModId, $CsprojPath, $SourceManifestPath)
                $PSBoundParameters['RefsDir'] = Join-Path $env:W1_ROOT 'refs'
                & (Join-Path $env:W1_ROOT 'scripts/verify-release-zip.ps1') @PSBoundParameters
                exit $LASTEXITCODE
                """);
            string output = await RunScript("""
                function dotnet { $global:LASTEXITCODE = 0 }
                & ./scripts/package.ps1 -OutputDir 'release [1]'
                """);
            Assert.Contains("VERIFIED_RELEASE_ZIP", output);
            using var zip = ZipFile.OpenRead(Path.Combine(_dir, "release [1]", $"{Id}-{Version}.zip"));
            using var bytes = new MemoryStream();
            using var config = zip.GetEntry(Id + "/config.json").Open();
            config.CopyTo(bytes);
            Assert.Equal(File.ReadAllBytes(Path.Combine(Source, "config.json")), bytes.ToArray());
        }

        [Fact]
        public async Task S12_8_RelativeCertifierAndArgumentsUseCallerLocation()
        {
            File.WriteAllText(Path.Combine(_dir, "cert.ps1"), "Write-Output ($args -join '|'); exit 0");
            string output = await RunScript("""
                & (Join-Path $root 'scripts/certify-replays.ps1') -CertifierExe ./cert.ps1 -ProtocolDir proto -Maps m.json -Offline
                """);
            Assert.Contains("--protocol-dir|" + Path.Combine(_dir, "proto"), output);
            Assert.Contains("--maps|" + Path.Combine(_dir, "m.json"), output);
        }

        private void Archive(string file, string config, string id = Id, bool dependency = false)
        {
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(Source, Id + ".json")));
            manifest["id"] = id;
            if (dependency) manifest["dependencies"].AsArray().Add(new JsonObject { ["id"] = "Extra", ["minVersion"] = "1.0.0" });
            using var zip = ZipFile.Open(Path.Combine(_dir, file), ZipArchiveMode.Create);
            void Add(string name, string text)
            {
                using var entry = zip.CreateEntry(id + "/" + name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
            Add("config.json", config);
            Add(id + ".json", manifest.ToJsonString());
            zip.CreateEntryFromFile(Dll, id + "/" + id + ".dll");
        }

        [Fact]
        public async Task S12_5_8_9_10_11_ReleaseGateChecksActualArchive()
        {
            Archive("valid.zip", Config(21));
            Archive("single.zip", "[" + Config(21) + "]");
            Archive("empty.zip", "[]");
            Archive("torn.zip", "{} {}");
            Archive("renamed.zip", "{}", "Renamed");
            Archive("dependency.zip", "{}", dependency: true);
            string valid = Path.Combine(_dir, "valid.zip");
            byte[] bytes = File.ReadAllBytes(valid);
            // config.json is the first local entry. Change one header field at a time, leaving CRCs intact.
            foreach (var (name, offset) in new[] { ("name", 30 + Id.Length + 1), ("flags", 7), ("method", 8) })
            {
                bytes[offset] ^= 1;
                File.WriteAllBytes(Path.Combine(_dir, name + ".zip"), bytes);
                bytes[offset] ^= 1;
            }
            // Use fresh hosts for checks that load the SDK. Repeated byte-array loads
            // in Windows PowerShell create distinct ModManifestAttribute types.
            const string gate = "$gate = @{ RefsDir = $refs; ExpectedVersion = $env:W1_VERSION }\n";
            const string reject = gate + """
                function Assert-Rejected($file, $reason, $extra = @{}) {
                    try { & $verify @gate -ZipPath $file @extra }
                    catch {
                        if ($_.Exception.Message.Contains($reason)) { return }
                        throw
                    }
                    throw "Unexpected acceptance of $file"
                }
                """ + "\n";
            var results = await Task.WhenAll(
                RunScript(gate + "& $verify @gate -ZipPath valid.zip"),
                RunScript(reject + """
                    Assert-Rejected valid.zip 'differs from source' @{ SourceManifestPath = (Join-Path $root 'src/MonsterPathPredictor/MonsterPathPredictor.json') }
                    """),
                RunScript(reject + "Assert-Rejected dependency.zip 'dependencies count'"),
                RunScript(reject + """
                    Assert-Rejected single.zip 'object root'
                    Assert-Rejected empty.zip 'object root'
                    Assert-Rejected torn.zip 'strict JSON object'
                    Assert-Rejected renamed.zip 'assembly name' @{ ExpectedModId = 'Renamed' }
                    Assert-Rejected name.zip 'name mismatch'
                    Assert-Rejected flags.zip 'flags mismatch'
                    Assert-Rejected method.zip 'compression method mismatch'
                    Write-Output 'All rejected'
                    """));
            Assert.Contains("sha256=" + Convert.ToHexString(SHA256.HashData(bytes)), results[0]);
            Assert.Contains("All rejected", results[3]);
        }
    }
}
#endif
