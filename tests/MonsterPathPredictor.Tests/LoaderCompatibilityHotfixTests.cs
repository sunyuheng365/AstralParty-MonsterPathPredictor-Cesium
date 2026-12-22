using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.Emit;
using System.Reflection.PortableExecutable;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// v1.4.2 loader-compatibility hotfix regressions:
    /// verifies compiled PE TypeReferences exclude the two game-runtime-missing BCL sorted containers
    /// (<c>SortedDictionary`2</c> and <c>SortedSet`1</c>, including nested types) and that explicit key-sorting
    /// replacements preserve exact traversal order, truncation cutoffs, and probability semantics.
    /// </summary>
    [Collection("PlatformProfileState")]
    public sealed class LoaderCompatibilityHotfixTests
    {
        private static bool IsMissingGameRuntimeSortedTypeChain(
            string rootScopeKind,
            IReadOnlyList<(string Namespace, string Name)> declaringChainTopDown)
        {
            if (!string.Equals(rootScopeKind, nameof(HandleKind.AssemblyReference), StringComparison.Ordinal) ||
                declaringChainTopDown == null ||
                declaringChainTopDown.Count == 0)
            {
                return false;
            }

            var topLevel = declaringChainTopDown[0];
            return string.Equals(topLevel.Namespace, "System.Collections.Generic", StringComparison.Ordinal) &&
                   (string.Equals(topLevel.Name, "SortedDictionary`2", StringComparison.Ordinal) ||
                    string.Equals(topLevel.Name, "SortedSet`1", StringComparison.Ordinal));
        }

        private static List<(string RootScopeKind, string RootScopeName, List<(string Namespace, string Name)> ChainTopDown)> ReadPeTypeReferenceChains(string assemblyPath)
        {
            Assert.False(string.IsNullOrWhiteSpace(assemblyPath));
            Assert.True(File.Exists(assemblyPath), $"Compiled assembly not found: {assemblyPath}");

            using var fs = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();

            var result = new List<(string, string, List<(string, string)>)>();
            foreach (var handle in md.TypeReferences)
            {
                var chainBottomUp = new List<(string Namespace, string Name)>();
                EntityHandle cur = handle;
                while (cur.Kind == HandleKind.TypeReference)
                {
                    var tr = md.GetTypeReference((TypeReferenceHandle)cur);
                    chainBottomUp.Add((md.GetString(tr.Namespace), md.GetString(tr.Name)));
                    cur = tr.ResolutionScope;
                }
                chainBottomUp.Reverse();

                string rootKind = cur.Kind.ToString();
                string rootName = cur.Kind == HandleKind.AssemblyReference
                    ? md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)cur).Name)
                    : rootKind;
                result.Add((rootKind, rootName, chainBottomUp));
            }

            return result;
        }

        private static string FormatTypeRefChain(string rootScopeName, IReadOnlyList<(string Namespace, string Name)> chainTopDown)
        {
            if (chainTopDown == null || chainTopDown.Count == 0)
                return $"[{rootScopeName}]";
            var top = chainTopDown[0];
            string full = string.IsNullOrEmpty(top.Namespace) ? top.Name : $"{top.Namespace}.{top.Name}";
            for (int i = 1; i < chainTopDown.Count; i++)
                full += "+" + chainTopDown[i].Name;
            return $"[{rootScopeName}] {full}";
        }

        private static List<(string ParentFullName, string MemberName)> ReadPeMemberReferences(string assemblyPath)
        {
            Assert.False(string.IsNullOrWhiteSpace(assemblyPath));
            Assert.True(File.Exists(assemblyPath), $"Compiled assembly not found: {assemblyPath}");

            using var fs = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();

            var result = new List<(string, string)>();
            foreach (var handle in md.MemberReferences)
            {
                var mr = md.GetMemberReference(handle);
                string memberName = md.GetString(mr.Name);
                string parentName = string.Empty;
                if (mr.Parent.Kind == HandleKind.TypeReference)
                {
                    var tr = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
                    string ns = md.GetString(tr.Namespace);
                    string tn = md.GetString(tr.Name);
                    parentName = string.IsNullOrEmpty(ns) ? tn : ns + "." + tn;
                }
                result.Add((parentName, memberName));
            }
            return result;
        }

        [Fact]
        public void CompiledAssembly_HasNoMissingGameRuntimeSortedTypeRefs()
        {
            // Verify exact ancestor-chain predicate matches direct & nested missing runtime types
            // while permitting SortedList`2 and unrelated namespaces ending in System.Collections.Generic.
            Assert.True(IsMissingGameRuntimeSortedTypeChain(
                nameof(HandleKind.AssemblyReference),
                new[] { ("System.Collections.Generic", "SortedDictionary`2") }));
            Assert.True(IsMissingGameRuntimeSortedTypeChain(
                nameof(HandleKind.AssemblyReference),
                new[] { ("System.Collections.Generic", "SortedDictionary`2"), ("", "Enumerator") }));
            Assert.True(IsMissingGameRuntimeSortedTypeChain(
                nameof(HandleKind.AssemblyReference),
                new[] { ("System.Collections.Generic", "SortedSet`1") }));
            Assert.True(IsMissingGameRuntimeSortedTypeChain(
                nameof(HandleKind.AssemblyReference),
                new[] { ("System.Collections.Generic", "SortedSet`1"), ("", "Enumerator") }));
            Assert.False(IsMissingGameRuntimeSortedTypeChain(
                nameof(HandleKind.AssemblyReference),
                new[] { ("System.Collections.Generic", "SortedList`2") }));
            Assert.False(IsMissingGameRuntimeSortedTypeChain(
                nameof(HandleKind.AssemblyReference),
                new[] { ("Vendor.System.Collections.Generic", "SortedSet`1"), ("", "Cursor") }));
            Assert.False(IsMissingGameRuntimeSortedTypeChain(
                nameof(HandleKind.AssemblyReference),
                new[] { ("Other.Namespace", "Outer"), ("", "SortedDictionary`2") }));

            var targetAsm = typeof(MonsterPathEngine).Assembly;
#if HAS_GAME_REFS
            Assert.Equal("MonsterPathPredictor", targetAsm.GetName().Name);
#endif
            var typeRefChains = ReadPeTypeReferenceChains(targetAsm.Location);

            var hits = new List<string>();
            foreach (var entry in typeRefChains)
            {
                if (IsMissingGameRuntimeSortedTypeChain(entry.RootScopeKind, entry.ChainTopDown))
                    hits.Add(FormatTypeRefChain(entry.RootScopeName, entry.ChainTopDown));
            }

            Assert.True(hits.Count == 0,
                "Game-runtime-missing BCL sorted container TypeRef(s) found in compiled assembly: " + string.Join("; ", hits));
        }

        [Fact]
        public void CompiledAssembly_HasNoMobileDisallowedBclRefs()
        {
#if HAS_GAME_REFS
            var targetAsm = typeof(MonsterPathEngine).Assembly;
            Assert.Equal("MonsterPathPredictor", targetAsm.GetName().Name);

            var typeRefChains = ReadPeTypeReferenceChains(targetAsm.Location);
            var bannedTypes = new HashSet<(string Namespace, string Name)>
            {
                ("System.Runtime.CompilerServices", "ConditionalWeakTable`2"),
                ("System.Diagnostics", "Stopwatch"),
                ("System.IO", "FileStream"), ("System.IO", "StreamReader"), ("System.IO", "StreamWriter"),
                ("System.IO", "FileInfo"), ("System.IO", "DirectoryInfo"), ("System.Threading", "Mutex"),
                ("System.Runtime.InteropServices", "DllImportAttribute"),
                ("System", "Action`5"),
                ("System.Collections.Concurrent", "ConcurrentQueue`1"),
                ("System.Collections.Concurrent", "ConcurrentDictionary`2")
            };

            var typeHits = new List<string>();
            foreach (var entry in typeRefChains)
            {
                if (string.Equals(entry.RootScopeKind, nameof(HandleKind.AssemblyReference), StringComparison.Ordinal) &&
                    entry.ChainTopDown.Count > 0 &&
                    bannedTypes.Contains(entry.ChainTopDown[0]))
                {
                    typeHits.Add(FormatTypeRefChain(entry.RootScopeName, entry.ChainTopDown));
                }
            }
            Assert.True(typeHits.Count == 0,
                "Mobile/AOT-disallowed BCL TypeRef(s) found in compiled assembly: " + string.Join("; ", typeHits));

            var memberRefs = ReadPeMemberReferences(targetAsm.Location);
            var memberHits = new List<string>();
            foreach (var m in memberRefs)
            {
                if (string.Equals(m.ParentFullName, "System.Reflection.Assembly", StringComparison.Ordinal) &&
                    string.Equals(m.MemberName, "GetType", StringComparison.Ordinal))
                {
                    memberHits.Add(m.ParentFullName + "::" + m.MemberName);
                }
            }
            Assert.True(memberHits.Count == 0,
                "HybridCLR-stripped MemberRef(s) found in compiled assembly: " + string.Join("; ", memberHits));
#endif
        }

#if HAS_GAME_REFS
        [Fact]
        public void CompiledAssembly_CesiumAndIosCompatibility()
        {
            using var file = File.OpenRead(typeof(MonsterPathEngine).Assembly.Location);
            using var pe = new PEReader(file);
            var md = pe.GetMetadataReader();
            var failures = new List<string>();
            var unity = new HashSet<string>
            {
                "UnityEngine.Time", "UnityEngine.Cursor", "UnityEngine.Screen", "UnityEngine.Camera",
                "UnityEngine.Transform", "UnityEngine.GameObject", "UnityEngine.Resources", "UnityEngine.Application",
                "UnityEngine.Debug", "UnityEngine.SceneManagement.SceneManager", "UnityEngine.SceneManagement.Scene"
            };
            var ecalls = new Dictionary<int, string>();
            var rpc = new Dictionary<int, string>();
            foreach (var handle in md.MemberReferences)
            {
                var mr = md.GetMemberReference(handle);
                if (mr.Parent.Kind != HandleKind.TypeReference) continue;
                var tr = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
                string type = md.GetString(tr.Namespace) + "." + md.GetString(tr.Name);
                string name = md.GetString(mr.Name);
                string member = type + "::" + name;
                int count = -1;
                SignatureTypeCode result = default;
                if (mr.GetKind() == MemberReferenceKind.Method)
                {
                    var sig = md.GetBlobReader(mr.Signature);
                    if (sig.ReadSignatureHeader().IsGeneric) sig.ReadCompressedInteger();
                    count = sig.ReadCompressedInteger();
                    result = sig.ReadSignatureTypeCode();
                }
                bool forbidden = type switch
                {
                    "System.Reflection.Assembly" => name is "GetExportedTypes" or "ReflectionOnlyLoad" or "ReflectionOnlyLoadFrom"
                        or "get_ManifestModule" or "get_EscapedCodeBase" or "get_CodeBase" or "get_GlobalAssemblyCache"
                        or "get_DefinedTypes" or "get_Location" || (name == "GetType" && count >= 2),
                    "System.Type" => name == "GetType" && count >= 2,
                    "System.Reflection.ReflectionTypeLoadException" => name == "get_Types",
                    "System.AppDomain" or "System.AppContext" => name == "get_BaseDirectory",
                    "System.DateTimeOffset" => name is "ToUnixTimeSeconds" or "ToUnixTimeMilliseconds",
                    "System.Threading.ManualResetEventSlim" => name == "Wait",
                    "System.Threading.Volatile" => name is "Read" or "Write",
                    "System.Threading.Monitor" => name == "TryEnter",
                    "System.Reflection.EventInfo" => name is "AddEventHandler" or "RemoveEventHandler",
                    "System.Threading.Thread" => name == "Sleep",
                    "System.IO.File" => name is "Replace" or "AppendText" || name.StartsWith("Open", StringComparison.Ordinal)
                        || name.StartsWith("Create", StringComparison.Ordinal) || (name == "ReadAllText" && count != 1)
                        || (name == "WriteAllText" && count != 2),
                    "System.Decimal" => name == "op_Explicit" && count == 1 && result == SignatureTypeCode.Int32,
                    "System.Environment" => name.StartsWith("get_TickCount", StringComparison.Ordinal),
                    "UnityEngine.Time" => name is "get_unscaledTime" or "get_realtimeSinceStartup",
                    _ => false
                };
                if (forbidden) failures.Add(member);
                int token = MetadataTokens.GetToken(handle);
                if (unity.Contains(type) || (type == "UnityEngine.Object" && name is "get_name" or "set_name"
                    or "GetInstanceID" or "Destroy" or "DestroyImmediate" or "DontDestroyOnLoad") ||
                    (type == "UnityEngine.Quaternion" && name is "Euler" or "LookRotation" or "get_eulerAngles" or "set_eulerAngles"))
                    ecalls[token] = member;
                if (type.StartsWith("Core.Net", StringComparison.Ordinal) &&
                    (name.StartsWith("On", StringComparison.Ordinal) || name.StartsWith("set_On", StringComparison.Ordinal)) &&
                    name.EndsWith("ServerCallBackAsync", StringComparison.Ordinal)) rpc[token] = member;
            }

            var codes = new Dictionary<ushort, OpCode>();
            foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public))
                if (field.GetValue(null) is OpCode op) codes[unchecked((ushort)op.Value)] = op;
            foreach (var handle in md.MethodDefinitions)
            {
                var method = md.GetMethodDefinition(handle);
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) failures.Add("P/Invoke " + md.GetString(method.Name));
                if (method.RelativeVirtualAddress == 0) continue;
                var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                var il = body.GetILReader();
                while (il.RemainingBytes > 0)
                {
                    int offset = il.Offset;
                    ushort code = il.ReadByte();
                    if (code == 0xfe) code = (ushort)(0xfe00 | il.ReadByte());
                    var op = codes[code];
                    if (op.OperandType is OperandType.InlineField or OperandType.InlineMethod)
                    {
                        var entity = MetadataTokens.EntityHandle(il.ReadInt32());
                        if (entity.Kind == HandleKind.MethodSpecification)
                            entity = md.GetMethodSpecification((MethodSpecificationHandle)entity).Method;
                        int token = MetadataTokens.GetToken(entity);
                        if ((op == OpCodes.Stfld || op == OpCodes.Stsfld || op == OpCodes.Call || op == OpCodes.Callvirt) &&
                            rpc.TryGetValue(token, out var slot)) failures.Add("RPC write " + slot);
                        if (ecalls.TryGetValue(token, out var call))
                        {
                            foreach (var region in body.ExceptionRegions)
                                if ((offset >= region.TryOffset && offset < region.TryOffset + region.TryLength) ||
                                    (offset >= region.HandlerOffset && offset < region.HandlerOffset + region.HandlerLength) ||
                                    (region.Kind == ExceptionRegionKind.Filter && offset >= region.FilterOffset && offset < region.HandlerOffset))
                                    failures.Add(md.GetString(method.Name) + " calls " + call);
                        }
                        continue;
                    }
                    int size = op.OperandType switch
                    {
                        OperandType.InlineNone => 0,
                        OperandType.ShortInlineI or OperandType.ShortInlineBrTarget or OperandType.ShortInlineVar => 1,
                        OperandType.InlineVar => 2,
                        OperandType.InlineI8 or OperandType.InlineR => 8,
                        OperandType.InlineSwitch => 4 * il.ReadInt32(),
                        _ => 4
                    };
                    il.Offset += size;
                }
            }
            Assert.Empty(failures);
        }

        [Fact]
        public void MobileConfigPersistence_SavesAndDetectsExternalConflictWithoutSidecarFiles()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mpp-mobile-cfg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                MonsterPathPredictor.Runtime.PlatformProfile.TestOverrideIsDesktopWindows = false;
                MonsterPathPredictor.Runtime.PlatformProfile.TestOverrideIsMobile = true;
                MonsterPathPredictor.Runtime.PlatformProfile.TestOverrideIsAndroid = true;

                Assert.False(MonsterPathPredictor.Runtime.PlatformProfile.IsDesktopWindows);
                Assert.True(MonsterPathPredictor.Runtime.PlatformProfile.IsMobile);
                Assert.True(MonsterPathPredictor.Runtime.PlatformProfile.IsAndroid);

                var cfg = CesiumLoader.SDK.Configuration.ModConfig.ForModId("MobileCfgTest_" + Guid.NewGuid().ToString("N"), tempDir);
                string cfgPath = cfg.Path;
                var settings = MonsterPathPredictor.Config.PredictorConfig.Load(cfg, isInitial: true, out bool initialSaveOk);
                Assert.True(initialSaveOk);
                Assert.True(File.Exists(cfgPath));
                Assert.Equal(12, settings.PreviewSteps);

                var patch = new StylePendingPatch();
                var outcome = MonsterPathPredictor.Config.PredictorConfig.ApplyStyleMutationAndPersist(
                    cfg, settings, patch, s => s.PreviewSteps = 18, isFullReset: false);
                Assert.True(outcome.SaveOk);

                // Ensure no desktop lock/journal/backup sidecars were left behind.
                var files = Directory.GetFiles(tempDir);
                Assert.Single(files);
                Assert.Equal("config.json", Path.GetFileName(files[0]));

                // Simulate an external edit on disk and verify mobile save reconciles instead of clobbering.
                string diskJson = File.ReadAllText(cfgPath);
                File.WriteAllText(cfgPath, diskJson.Replace("\"previewSteps\": 18", "\"previewSteps\": 24"));
                var conflictOutcome = MonsterPathPredictor.Config.PredictorConfig.ApplyStyleMutationAndPersist(
                    cfg, outcome.Settings, patch, s => s.LineWidth = 6.5f, isFullReset: false);
                Assert.True(conflictOutcome.SaveOk);
                Assert.Equal(24, conflictOutcome.Settings.PreviewSteps);
                Assert.Equal(6.5f, conflictOutcome.Settings.LineWidth, 3);

                // Verify persisted values round-trip cleanly after reload with zero sidecar clutter.
                files = Directory.GetFiles(tempDir);
                Assert.Single(files);
                Assert.Equal("config.json", Path.GetFileName(files[0]));

                var cfgReload = CesiumLoader.SDK.Configuration.ModConfig.ForModId("MobileCfgReload_" + Guid.NewGuid().ToString("N"), tempDir);
                var reloaded = MonsterPathPredictor.Config.PredictorConfig.Load(cfgReload, isInitial: false, out bool reloadOk);
                Assert.True(reloadOk);
                Assert.Equal(24, reloaded.PreviewSteps);
                Assert.Equal(6.5f, reloaded.LineWidth, 3);
            }
            finally
            {
                MonsterPathPredictor.Runtime.PlatformProfile.ResetTestOverrides();
                CesiumLoader.SDK.Configuration.ModConfig.ClearCache();
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
#endif

        private static TrackedPlayer MakePlayer(
            long id, int slot, int landId,
            int hp = 10, int maxHp = 10, bool hasHp = true,
            bool targetable = true, bool attackable = true, bool skillTargetable = true)
        {
            return new TrackedPlayer
            {
                PlayerId = id,
                Slot = slot,
                Name = "P" + (slot + 1),
                LandId = landId,
                Hp = hp,
                MaxHp = maxHp,
                HasHp = hasHp,
                HasCompleteBuffInventory = true,
                IsAlive = true,
                IsTargetable = targetable,
                CanBeAttacked = attackable,
                IsSkillTargetable = skillTargetable
            };
        }

        private static MonsterState MakeMonster(
            long id, int heroId, int landId, int rank,
            bool aggressive = true, bool combat = true, int liveAttack = 0, bool hasLiveAttack = false)
        {
            return new MonsterState
            {
                MonsterId = id,
                HeroId = heroId,
                Name = "M" + id,
                DisplayName = "M" + id,
                CurrentLandId = landId,
                FromLandId = -1,
                Hp = 20,
                MaxHp = 20,
                HasHp = true,
                HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true,
                ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = aggressive,
                InitiatesMovementCombat = combat,
                DiceMode = MonsterDiceModel.ResolveDiceMode(heroId, default),
                LiveAttack = liveAttack,
                HasLiveAttack = hasLiveAttack,
                ActionOrderRank = rank,
                ActionWeight = Math.Max(1, 100 - rank),
                SpawnSequence = rank
            };
        }

        [Fact]
        public void PortalMultiExitDistanceBreakdowns_PreserveStrictlyAscendingOrderMinDistanceAndExactProbabilities()
        {
            // Directed route: 0 -> 1 -> 2 -> 8 -> 4 -> 5 -> 6 -> 7 -> 3 -> 9 -> 10 -> 11 -> 12
            // Tile IDs 3 and 8 are swapped along the route so even after EvaluateSingleCandidateInternal
            // sorts portal exit IDs ascending [3, 5, 8], distances from Guard@0 arrive in strictly DESCENDING
            // insertion order [8, 5, 3] into CombinePortalExitSummaries's dMap!
            var route = new[] { 0, 1, 2, 8, 4, 5, 6, 7, 3, 9, 10, 11, 12 };
            var nodes = new LandNodeSnapshot[route.Length];
            for (int i = 0; i < route.Length; i++)
            {
                nodes[i] = i + 1 < route.Length
                    ? new LandNodeSnapshot(route[i], new[] { route[i + 1] })
                    : new LandNodeSnapshot(route[i], Array.Empty<int>());
            }
            var board = new BoardGraph(nodes);

            var guard = MakeMonster(101, heroId: 1002, landId: 0, rank: 1);
            var p1 = MakePlayer(1, 0, landId: 11, hp: 20, maxHp: 20);
            var ctx = new LandingEvaluationContext
            {
                Difficulty = 4,
                TileLandTypes = new Dictionary<int, int>
                {
                    [12] = LandingEvaluationContext.LandTypePortal,
                    [3] = LandingEvaluationContext.LandTypePortal, // step distance 8 from Guard@0
                    [5] = LandingEvaluationContext.LandTypePortal, // step distance 5 from Guard@0
                    [8] = LandingEvaluationContext.LandTypePortal  // step distance 3 from Guard@0
                }
            };

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard }, new[] { p1 }, localPlayerId: 1, candidateLandId: 12, context: ctx);

            Assert.Single(res.Entries);
            var entry = res.Entries[0];
            Assert.Equal(3, entry.DistanceBreakdowns.Count);
            Assert.Equal(new[] { 3, 5, 8 }, new[]
            {
                entry.DistanceBreakdowns[0].DistanceSteps,
                entry.DistanceBreakdowns[1].DistanceSteps,
                entry.DistanceBreakdowns[2].DistanceSteps
            });
            Assert.Equal(3, entry.DistanceSteps);
            Assert.Equal(0.8, entry.RollReachProbability, 12);
            Assert.Equal(entry.DistanceBreakdowns[0].RollReachProbability, entry.RollReachProbability, 12);
            Assert.Equal(1.0, entry.PathProbability, 12);
            Assert.Equal((0.8 + 0.6 + 0.3) / 3.0, entry.AttackProbability, 12);
            Assert.Equal((0.8 + 0.6 + 0.3) / 3.0, res.AnyAttackProbability, 12);
            Assert.Equal(1.0 / 3.0, entry.DistanceBreakdowns[0].PathProbability, 12);
            Assert.Equal(0.8 / 3.0, entry.DistanceBreakdowns[0].AttackProbability, 12);
            Assert.Equal(0.6 / 3.0, entry.DistanceBreakdowns[1].AttackProbability, 12);
            Assert.Equal(0.3 / 3.0, entry.DistanceBreakdowns[2].AttackProbability, 12);
        }

        [Fact]
        public void CollectCriticalPlayerHps_BothFastAndGeneralPaths_PreserveStrictlyAscendingOrderAndTruncation()
        {
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, Array.Empty<int>())
            });

            var collectMethod = typeof(LandingThreatPredictor).GetMethod(
                "CollectCriticalPlayerHps",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(collectMethod);

            // 1) Surviving-teammate fast path (eqPts): rivals provided in unsorted HP order [18, 5, 11]
            var pirate = MakeMonster(201, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 0, rank: 1, aggressive: false, combat: false);
            var targetTm = MakePlayer(10, 0, landId: 1, hp: 0, maxHp: 40, hasHp: false);
            var r1 = MakePlayer(11, 1, landId: 2, hp: 18, maxHp: 30, hasHp: true);
            var r2 = MakePlayer(12, 2, landId: 2, hp: 5, maxHp: 30, hasHp: true);
            var r3 = MakePlayer(13, 3, landId: 2, hp: 11, maxHp: 30, hasHp: true);
            var fastPlayers = new[] { targetTm, r1, r2, r3 };
            var fastSession = LandingThreatPredictor.CreateEvalSession(
                board, new[] { pirate }, fastPlayers, localPlayerId: 11, new LandingEvaluationContext { Difficulty = 4 });
            object[] fastArgs =
            {
                fastSession.EligibleMonsters, targetTm, (IReadOnlyList<TrackedPlayer>)fastPlayers,
                0, 64, false, 4, true, 1, false, 0
            };
            var fastPts = Assert.IsType<List<int>>(collectMethod.Invoke(null, fastArgs));
            Assert.False((bool)fastArgs[5]);
            Assert.Equal(new[] { 1, 4, 5, 6, 10, 11, 12, 17, 18, 19, 40 }, fastPts);

            // 2) General path (pts): MaxHp = 400 > maxExactCap = 256, Firecracker(300) + rival(12)
            var fc300 = MakeMonster(202, MonsterDiceModel.HeroIdFirecracker_1016, landId: 0, rank: 1,
                aggressive: false, combat: false, liveAttack: 300, hasLiveAttack: true);
            var highActor = MakePlayer(20, 0, landId: 1, hp: 0, maxHp: 400, hasHp: false);
            var lowRival = MakePlayer(21, 1, landId: 2, hp: 12, maxHp: 20, hasHp: true);
            var genPlayers = new[] { highActor, lowRival };
            var genSession = LandingThreatPredictor.CreateEvalSession(
                board, new[] { fc300 }, genPlayers, localPlayerId: 20, new LandingEvaluationContext { Difficulty = 4 });
            object[] genArgs =
            {
                genSession.EligibleMonsters, highActor, (IReadOnlyList<TrackedPlayer>)genPlayers,
                0, 256, false, 4, false, 0, false, 0
            };
            var genPts = Assert.IsType<List<int>>(collectMethod.Invoke(null, genArgs));
            Assert.False((bool)genArgs[5]);
            Assert.InRange(genPts.Count, 20, 320);
            for (int i = 1; i < genPts.Count; i++)
                Assert.True(genPts[i - 1] < genPts[i], $"Expected strictly ascending HPs at index {i}: {genPts[i - 1]} vs {genPts[i]}");
            Assert.Contains(1, genPts);
            Assert.Contains(12, genPts);
            Assert.Contains(300, genPts);
            Assert.Contains(400, genPts);

            // 3) Exact truncation boundary (MaxCriticalHpSamples = 320):
            //    In this two-Firecracker (100 + 110) setup, rival HP = 105 yields exactly 320 samples (truncated=false),
            //    while rival HP = 106 reaches the 321st sample and MUST truncate (truncated=true, empty list)!
            var fc100 = MakeMonster(203, MonsterDiceModel.HeroIdFirecracker_1016, landId: 0, rank: 1,
                aggressive: false, combat: false, liveAttack: 100, hasLiveAttack: true);
            var fc110 = MakeMonster(204, MonsterDiceModel.HeroIdFirecracker_1016, landId: 0, rank: 2,
                aggressive: false, combat: false, liveAttack: 110, hasLiveAttack: true);
            var bigActor = MakePlayer(30, 0, landId: 1, hp: 0, maxHp: 500, hasHp: false);

            var exactCapRival = MakePlayer(31, 1, landId: 2, hp: 105, maxHp: 200, hasHp: true);
            var exactCapPlayers = new[] { bigActor, exactCapRival };
            var exactCapSession = LandingThreatPredictor.CreateEvalSession(
                board, new[] { fc100, fc110 }, exactCapPlayers, localPlayerId: 30, new LandingEvaluationContext { Difficulty = 4 });
            object[] exactCapArgs =
            {
                exactCapSession.EligibleMonsters, bigActor, (IReadOnlyList<TrackedPlayer>)exactCapPlayers,
                0, 256, false, 4, false, 0, false, 0
            };
            var exactCapPts = Assert.IsType<List<int>>(collectMethod.Invoke(null, exactCapArgs));
            Assert.False((bool)exactCapArgs[5]);
            Assert.Equal(320, exactCapPts.Count);
            for (int i = 1; i < exactCapPts.Count; i++)
                Assert.True(exactCapPts[i - 1] < exactCapPts[i], $"Expected strictly ascending HPs at boundary index {i}");
            Assert.Equal(1, exactCapPts[0]);
            Assert.Equal(500, exactCapPts[exactCapPts.Count - 1]);

            var overCapRival = MakePlayer(32, 1, landId: 2, hp: 106, maxHp: 200, hasHp: true);
            var overCapPlayers = new[] { bigActor, overCapRival };
            var overCapSession = LandingThreatPredictor.CreateEvalSession(
                board, new[] { fc100, fc110 }, overCapPlayers, localPlayerId: 30, new LandingEvaluationContext { Difficulty = 4 });
            object[] overCapArgs =
            {
                overCapSession.EligibleMonsters, bigActor, (IReadOnlyList<TrackedPlayer>)overCapPlayers,
                0, 256, false, 4, false, 0, false, 0
            };
            var overCapPts = Assert.IsType<List<int>>(collectMethod.Invoke(null, overCapArgs));
            Assert.True((bool)overCapArgs[5]);
            Assert.Empty(overCapPts);
        }

        [Fact]
        public void PinataHitCountBucketsFallback_SortsOutOfOrderHitCountsAndPreservesLoAndHiTileSets()
        {
            // Feed candidate tiles so hit counts arrive in non-sorted insertion order [2, 0, 1, 0, 2]:
            //   tile 10 -> 2 hits, tile 30 -> 0 hits, tile 20 -> 1 hit, tile 40 -> 0 hits, tile 11 -> 2 hits
            var stepTileCounts = new Dictionary<int, int>
            {
                [10] = 2,
                [11] = 2,
                [20] = 1
            };
            var candidateTilesOutOfOrder = new[] { 10, 30, 20, 40, 11 };

            var buckets = LandingDirectDamageSimulator.BuildSortedPinataHitCountBuckets(
                stepTileCounts,
                existingFeasible: null,
                isBornUnk: true,
                knownBornTiles: candidateTilesOutOfOrder,
                board: null);

            Assert.Equal(3, buckets.Count);
            Assert.Equal(new[] { 0, 1, 2 }, new[] { buckets[0].Hits, buckets[1].Hits, buckets[2].Hits });

            // loChoice (buckets[0]) must hold the minimum-hit bucket (0 hits: tiles {30, 40});
            // hiChoice (buckets[last]) must hold the maximum-hit bucket (2 hits: tiles {10, 11})!
            var loChoice = buckets[0];
            var midChoice = buckets[1];
            var hiChoice = buckets[buckets.Count - 1];
            Assert.Equal(0, loChoice.Hits);
            Assert.True(loChoice.Tiles.SetEquals(new[] { 30, 40 }),
                "Expected loChoice tile set {30, 40}, got {" + string.Join(", ", loChoice.Tiles) + "}");
            Assert.Equal(1, midChoice.Hits);
            Assert.True(midChoice.Tiles.SetEquals(new[] { 20 }));
            Assert.Equal(2, hiChoice.Hits);
            Assert.True(hiChoice.Tiles.SetEquals(new[] { 10, 11 }),
                "Expected hiChoice tile set {10, 11}, got {" + string.Join(", ", hiChoice.Tiles) + "}");
        }

        [Fact]
        public void PinataMultiPassAndUnknownSkillOnlyTeammate_PreservesHitBoundsAndOrdering()
        {
            // Board: 0 -> 1 -> 2 -> 0 (cycle) with fork 1 -> 3 -> 4 -> 5.
            // Piñata at 0 walks 4 steps with no U-turn:
            //   Route A (prob 0.5): 0 -> 1 -> 2 -> 0 -> 1 (visits tile 1 twice -> 4 dmg)
            //   Route B (prob 0.5): 0 -> 1 -> 3 -> 4 -> 5 (visits tile 1 once -> 2 dmg, tile 5 once -> 2 dmg)
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2, 3 }),
                new LandNodeSnapshot(2, new[] { 0 }),
                new LandNodeSnapshot(3, new[] { 4 }),
                new LandNodeSnapshot(4, new[] { 5 }),
                new LandNodeSnapshot(5, new[] { 0 })
            });

            var pinata = MakeMonster(301, MonsterDiceModel.HeroIdPinata_1040, landId: 0, rank: 1, aggressive: false, combat: false);
            var pirate = MakeMonster(302, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 5, rank: 2, aggressive: false, combat: false);
            var p1 = MakePlayer(1, 0, landId: 1, hp: 8, maxHp: 10, hasHp: true);
            // Unknown-position skill-only teammate (cannot attract/block movement, CAN be hit by Piñata & targeted by PirateBoss)
            var p2 = MakePlayer(2, 1, landId: -1, hp: 5, maxHp: 10, hasHp: true,
                targetable: false, attackable: false, skillTargetable: true);

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { pinata, pirate }, new[] { p1, p2 }, localPlayerId: 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 4 });

            Assert.True(res.HasAnyDirectDamage);
            var pinataEntry = Assert.Single(res.DirectDamageEntries, d => d.HeroId == MonsterDiceModel.HeroIdPinata_1040);
            Assert.Equal(2, pinataEntry.MinDamage);
            Assert.Equal(4, pinataEntry.MaxDamage);
            Assert.Equal(1.0, pinataEntry.HitProbability, 12);

            // After Route B (P1 at 6 HP) vs Route A (P1 at 4 HP), P2 starting at 5 HP may take 0..4 dmg (clamped >= 1),
            // so PirateBoss (4 dmg) can hit P1 (max 4 dmg) or miss P1 when P2 stays at 5 HP on Route A (min 0).
            var pirateEntry = Assert.Single(res.DirectDamageEntries, d => d.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004);
            Assert.Equal(4, pirateEntry.MaxDamage);
            Assert.Equal(1.0, pirateEntry.HitProbabilityMax, 12);
            Assert.True(pirateEntry.HitProbabilityMin >= 0.5 - 1e-12 && pirateEntry.HitProbabilityMin <= 0.5 + 1e-12,
                $"Expected PirateBoss lower hit bound = 0.50 (Route B guaranteed, Route A depends on P2 tile), got {pirateEntry.HitProbabilityMin}");
            // Min total direct damage across routes: Route A = 4 (Piñata 4 + Pirate 0 on P2@5HP), Route B = 6 (Piñata 2 + Pirate 4) -> min = 4!
            Assert.Equal(4, res.TotalDirectDamageMin);
            Assert.Equal(8, res.TotalDirectDamageMax);
        }
    }
}
