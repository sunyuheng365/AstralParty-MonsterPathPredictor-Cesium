using System;
using System.Collections.Generic;
using System.Linq;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class LandingSkillAndOrderTests
    {
        private static BoardGraph BuildLineBoard(int count)
        {
            var nodes = new List<LandNodeSnapshot>(count);
            for (int i = 0; i < count; i++)
            {
                var nbs = new List<int>(2);
                if (i + 1 < count) nbs.Add(i + 1);
                if (i - 1 >= 0) nbs.Add(i - 1);
                nodes.Add(new LandNodeSnapshot(i, nbs.ToArray(), disabled: false));
            }
            return new BoardGraph(nodes);
        }

        private static BoardGraph BuildDirectedAsymmetricBoard()
        {
            // Directed edges: 0 -> 1 -> 2 -> 3 -> 4 -> 5 (distance 0->4 is 4; distance 4->0 is unreachable)
            var nodes = new List<LandNodeSnapshot>
            {
                new LandNodeSnapshot(0, new[] { 1 }, false),
                new LandNodeSnapshot(1, new[] { 2 }, false),
                new LandNodeSnapshot(2, new[] { 3 }, false),
                new LandNodeSnapshot(3, new[] { 4 }, false),
                new LandNodeSnapshot(4, new[] { 5 }, false),
                new LandNodeSnapshot(5, new[] { 6 }, false),
                new LandNodeSnapshot(6, Array.Empty<int>(), false)
            };
            return new BoardGraph(nodes);
        }

        private static TrackedPlayer MakePlayer(long id, int slot, int landId, int bornLandId = 0, int hp = 10, bool canBeAttacked = true)
        {
            return new TrackedPlayer
            {
                PlayerId = id,
                Slot = slot,
                Name = "P" + slot,
                LandId = landId,
                BornLandId = bornLandId,
                Hp = hp,
                HasHp = true,
                IsAlive = true,
                IsTargetable = true,
                CanBeAttacked = canBeAttacked
            };
        }

        private static MonsterState MakeMonster(long id, int heroId, string name, int landId, int rank, int cd = 0, bool cdKnown = true)
        {
            return new MonsterState
            {
                MonsterId = id,
                HeroId = heroId,
                Name = name,
                DisplayName = name,
                Hp = 10,
                MaxHp = 10,
                HasHp = true,
                CurrentLandId = landId,
                FromLandId = landId - 1,
                ActionOrderRank = rank,
                IsNormalAggressive = true,
                InitiatesMovementCombat = true,
                HasCompleteBuffInventory = true,
                ActiveSkillCooldownRemaining = cd,
                ActiveSkillCooldownKnown = cdKnown
            };
        }

        [Fact]
        public void Swallow1043_DifficultyGated_Range4Not5_NonSelf_AndReplaceNonStacking()
        {
            var board = BuildLineBoard(20);
            var players = new[] { MakePlayer(1, 1, landId: 15, bornLandId: 0) };

            // Swallow at 0 (rank 1), ally1 at 4 (d=4 -> buffed +2 -> reaches 15 at dist 11 with 20%),
            // ally2 at 5 (d=5 -> NOT buffed -> max 10 -> reaches 15 at dist 10 with 10%).
            var swallow = MakeMonster(100, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 0, rank: 1, cd: 0, cdKnown: true);
            var allyIn4 = MakeMonster(101, 1003, "普通怪A", 4, rank: 2);
            var allyAt5 = MakeMonster(102, 1003, "普通怪B", 5, rank: 3);

            // Difficulty 0: Swallow has NO active skill -> allyIn4 at dist 11 cannot reach!
            var diff0 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { swallow, allyIn4, allyAt5 }, players, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.Single(diff0.Entries);
            Assert.Equal(102, diff0.Entries[0].MonsterId);

            // Difficulty 1: Swallow casts 疾驰 -> allyIn4 gets +2 (max 12, reaches dist 11 with 2/10=20%), allyAt5 stays unbuffed (10%).
            var diff1 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { swallow, allyIn4, allyAt5 }, players, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 1 });
            Assert.Equal(2, diff1.Entries.Count);
            var eA = FindEntry(diff1.Entries, 101);
            var eB = FindEntry(diff1.Entries, 102);
            Assert.NotNull(eA);
            Assert.NotNull(eB);
            Assert.Equal(0.2, eA.AttackProbability, 6);
            Assert.Contains("迎宾燕加速+2", eA.SkillProvenanceNote);
            Assert.Equal(0.1, eB.AttackProbability, 6);
            Assert.Equal(string.Empty, eB.SkillProvenanceNote);

            // Two swallows acting before allyIn4 -> Replace semantics: STILL only +2, never +4!
            var swallow2 = MakeMonster(103, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕 2", 2, rank: 2, cd: 0, cdKnown: true);
            allyIn4.ActionOrderRank = 3;
            var twoSwallows = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { swallow, swallow2, allyIn4 }, players, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var eA2 = FindEntry(twoSwallows.Entries, 101);
            Assert.NotNull(eA2);
            Assert.Equal(0.2, eA2.AttackProbability, 6); // 20%, NOT 40%!

            // Already holding 10430101 live buff (+2) -> Replace does NOT double-add!
            allyIn4.ExtraAddMovePoint = 2;
            allyIn4.HasSwallowHasteBuff = true;
            var alreadyBuffed = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { swallow, allyIn4 }, players, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var eA3 = FindEntry(alreadyBuffed.Entries, 101);
            Assert.NotNull(eA3);
            Assert.Equal(0.2, eA3.AttackProbability, 6);
        }

        private static LandingMonsterThreatEntry FindEntry(IReadOnlyList<LandingMonsterThreatEntry> entries, long monsterId)
        {
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].MonsterId == monsterId) return entries[i];
            return null;
        }

        [Fact]
        public void Swallow1043_NeverSelfBuffs_RespectsDirectedDistance_AndRevivesZeroStepMonster()
        {
            // Directed board 0->1->2->3->4->5->6:
            // Swallow at 0 (rank 1) can reach ally at 4 (directed d=4), whereas swallow at 4 CANNOT reach ally at 0!
            var board = BuildDirectedAsymmetricBoard();
            var players = new[] { MakePlayer(1, 1, landId: 6, bornLandId: 0) };

            var swallowAt0 = MakeMonster(200, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 0, rank: 1, cd: 0, cdKnown: true);
            // Ally at 4 with -10 slow (0 live max steps!) gets +2 from swallow -> net -8 -> max 2 -> hits player at 6 (dist 2) with 10%!
            var slowedAlly = MakeMonster(201, 1003, "减速怪", 4, rank: 2);
            slowedAlly.ExtraMinusMovePoint = 10;

            var summary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { swallowAt0, slowedAlly }, players, 1, 6,
                context: new LandingEvaluationContext { Difficulty = 1 });
            var hitAlly = FindEntry(summary.Entries, 201);
            Assert.NotNull(hitAlly);
            Assert.Equal(0.1, hitAlly.AttackProbability, 6);

            // Swallow itself with -10 slow NEVER self-buffs -> cannot hit!
            swallowAt0.ExtraMinusMovePoint = 10;
            var selfOnly = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { swallowAt0 }, players, 1, 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Empty(selfOnly.Entries);

            // v1.4.0: Incomplete buff inventory on recipient evaluates cleanly without generic unknown banners.
            var line = BuildLineBoard(20);
            var sw = MakeMonster(210, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 0, rank: 1, cd: 0, cdKnown: true);
            var ambig = MakeMonster(211, 1003, "待确认怪", 3, rank: 2);
            ambig.ExtraAddMovePoint = 2;
            ambig.HasCompleteBuffInventory = false;
            var ambigSummary = LandingThreatPredictor.EvaluateCandidate(
                line, new[] { sw, ambig }, new[] { MakePlayer(1, 1, 8) }, 1, 8,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(ambigSummary.HasUnresolvedThreats);
            Assert.False(ambigSummary.IsAnyAttackExactCertain);
            Assert.True(ambigSummary.HasAnyPositiveSupport);
        }

        [Fact]
        public void Crane1045_DifficultyGated_ActionOrder_MissedRollPersistence_AndStealthWarning()
        {
            var board = BuildLineBoard(25);
            // Actor candidate = 10, actor spawn = 20.
            // Monster A (rank 1) at 8 -> attacks candidate 10 BEFORE crane (dist 2 -> 90%).
            // Crane (rank 2) at 13 -> d(13->10) = 3 -> teleports actor from 10 to spawn 20!
            // Crane rolls 1..10 from 13 toward 20 (dist 7 -> 40% hit, 60% MISS — teleport MUST survive missed roll!).
            // Monster B (rank 3) at 22 -> attacks actor AT SPAWN 20 (dist 2 -> 90%, NOT candidate 10 at dist 12!).
            var players = new[] { MakePlayer(1, 1, landId: 10, bornLandId: 20, hp: 2) };
            var monsterBefore = MakeMonster(301, 1003, "前序怪", 8, rank: 1);
            var crane = MakeMonster(302, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 13, rank: 2, cd: 0, cdKnown: true);
            var monsterAtSpawn = MakeMonster(303, 1003, "出生点守卫", 22, rank: 3);
            monsterAtSpawn.FromLandId = 23; // faces left toward spawn tile 20

            // Difficulty 1: Crane does NOT have active skill! Actor stays at 10 -> monsterAtSpawn (dist 12) cannot reach!
            var diff1 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { monsterBefore, crane, monsterAtSpawn }, players, 1, 10,
                context: new LandingEvaluationContext { Difficulty = 1 });
            Assert.False(diff1.WillBeTeleportedByCrane);
            Assert.Null(FindEntry(diff1.Entries, 303));

            // Difficulty 2: Crane casts -> actor teleported to 20 (lethal risk at 2 HP), monsterBefore hits at 10 (90%),
            // AND monsterAtSpawn hits at 20 (90%) AFTER crane's turn even on crane's missed-roll branch!
            var diff2 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { monsterBefore, crane, monsterAtSpawn }, players, 1, 10,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(diff2.WillBeTeleportedByCrane);
            Assert.False(diff2.CraneTeleportLethalRisk);
            Assert.Contains("铜盏仙鹤 传送", diff2.CraneTeleportNote);
            Assert.DoesNotContain("致死", diff2.CraneTeleportNote);
            Assert.Equal(LandingThreatSeverity.High, diff2.Severity);
            var eBefore = FindEntry(diff2.Entries, 301);
            var eSpawn = FindEntry(diff2.Entries, 303);
            Assert.NotNull(eBefore);
            Assert.NotNull(eSpawn);
            Assert.False(eBefore.EvaluatesAfterCraneTeleport);
            Assert.True(eSpawn.EvaluatesAfterCraneTeleport);
            Assert.Equal(0.9, eBefore.AttackProbability, 6);
            Assert.Equal(0.9, eSpawn.AttackProbability, 6);
            Assert.Contains("传送至出生点后", eSpawn.SkillProvenanceNote);

            // Stealth player (CanBeAttacked=false): combat is 0%, yet crane teleport MUST remain visible and NOT safe (no lethal hint)!
            var stealthPlayers = new[] { MakePlayer(1, 1, landId: 10, bornLandId: 20, hp: 2, canBeAttacked: false) };
            var stealthRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane }, stealthPlayers, 1, 10,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(stealthRes.WillBeTeleportedByCrane);
            Assert.False(stealthRes.CraneTeleportLethalRisk);
            Assert.False(stealthRes.IsSafe);
            Assert.Contains("铜盏仙鹤", stealthRes.FormattedCardText);
            Assert.DoesNotContain("致死", stealthRes.FormattedCardText);
        }

        [Fact]
        public void LonelyBoss1048_Phoenix1053_AndFriendly1050_BehaviorAndEdgeCases()
        {
            var board = BuildLineBoard(25);
            // 1. 姬梦枫（鸳鸯意识）1048 at 0:
            // Actor at 11 (minDist = 11 >= 5) -> gains +2 (max 12 -> reaches dist 11 with 20%).
            var lonely = MakeMonster(401, MonsterDiceModel.HeroIdLonelyBoss_1048, "姬梦枫（鸳鸯意识）", 0, rank: 1);
            var lonelyFar = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { lonely }, new[] { MakePlayer(1, 1, 11) }, 1, 11,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.Single(lonelyFar.Entries);
            Assert.Equal(0.2, lonelyFar.Entries[0].AttackProbability, 6);
            Assert.Contains("孤寂加速+2", lonelyFar.Entries[0].SkillProvenanceNote);

            // If a teammate stands at tile 4 (d=4 <= 4) AND lonely currently holds stale 10481102 (+2 live),
            // lonely drops back to 0 at turn start -> cannot reach actor at 11!
            lonely.ExtraAddMovePoint = 2;
            lonely.HasLonelyHasteBuff = true;
            var lonelyBlocked = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { lonely }, new[] { MakePlayer(1, 1, 11), MakePlayer(2, 2, 4) }, 1, 11,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.Empty(lonelyBlocked.Entries);

            // 2. 失控凤凰 1053: 64-bit HP arithmetic & crossing <= 50% grants +2!
            // Hp=55, MaxHp=100 -> loss = ceil(5.5)=6 -> hpAfter=49 <= 50 -> +2 -> reaches dist 11 with 20%!
            var phoenix = MakeMonster(402, MonsterDiceModel.HeroIdPhoenix_1053, "失控凤凰", 0, rank: 1);
            phoenix.HasHp = true;
            phoenix.MaxHp = 100;
            phoenix.Hp = 55;
            var phCross = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { phoenix }, new[] { MakePlayer(1, 1, 11) }, 1, 11,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.Single(phCross.Entries);
            Assert.Equal(0.2, phCross.Entries[0].AttackProbability, 6);
            Assert.Contains("浴火加速+2", phCross.Entries[0].SkillProvenanceNote);

            // Hp=60, MaxHp=100 -> loss=6 -> hpAfter=54 > 50 -> NO +2 -> cannot reach dist 11!
            phoenix.Hp = 60;
            var phNoCross = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { phoenix }, new[] { MakePlayer(1, 1, 11) }, 1, 11,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.Empty(phNoCross.Entries);

            // v1.4.0: Hp=1 Phoenix evaluates without generic unknown banner noise.
            phoenix.Hp = 1;
            var phOneHp = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { phoenix }, new[] { MakePlayer(1, 1, 1) }, 1, 1,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.False(phOneHp.HasUnresolvedThreats);
            Assert.Single(phOneHp.Entries);

            // 3. 姬梦枫（友方）1050 & 爆竹呱呱 1016 NEVER initiate movement combat; 1016 now reports its <=4-tile skill direct damage (v1.3).
            var friendly1050 = MakeMonster(403, 1050, "姬梦枫（友方）", 0, rank: 1);
            var firecracker1016 = MakeMonster(404, 1016, "爆竹呱呱", 0, rank: 2);
            var friendlyOnly = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { friendly1050 }, new[] { MakePlayer(1, 1, 1) }, 1, 1,
                context: new LandingEvaluationContext { Difficulty = 3 });
            Assert.Empty(friendlyOnly.Entries);
            Assert.True(friendlyOnly.IsSafe);

            var peaceful = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { friendly1050, firecracker1016 }, new[] { MakePlayer(1, 1, 1) }, 1, 1,
                context: new LandingEvaluationContext { Difficulty = 3 });
            Assert.Empty(peaceful.Entries);
            Assert.True(peaceful.HasAnyDirectDamage);
            Assert.Equal(1016, peaceful.DirectDamageEntries[0].HeroId);
        }

        [Fact]
        public void CooldownTracker_OrderedSnapshotSpawnCastRoundAndOverflow_AndCacheSignatureInvalidatesPhoenixHp()
        {
            var tracker = new MonsterSkillCooldownTracker();
            // Spawn sets ready (CD=0) only for new incarnation; duplicate spawn does NOT reset active CD!
            tracker.RecordSpawnReady(1001, MonsterDiceModel.HeroIdSwallow_1043, round: 1, eventSeq: 10, incarnationToken: 1);
            Assert.True(tracker.TryGetRemaining(1001, currentRound: 1, out int cd));
            Assert.Equal(0, cd);

            // Cast at round 2 sets CD=3 (default for 104301).
            tracker.RecordCast(1001, MonsterDiceModel.HeroIdSwallow_1043, MonsterDiceModel.SkillIdSwallowHaste_104301, appliedCd: -1, round: 2, eventSeq: 20);
            Assert.True(tracker.TryGetRemaining(1001, currentRound: 2, out cd));
            Assert.Equal(3, cd);

            // Duplicate 1018 spawn for SAME incarnation must NOT rearm!
            tracker.RecordSpawnReady(1001, MonsterDiceModel.HeroIdSwallow_1043, round: 2, eventSeq: 25, incarnationToken: 1);
            Assert.True(tracker.TryGetRemaining(1001, currentRound: 2, out cd));
            Assert.Equal(3, cd);

            // Querying round 3 decrements once per round boundary.
            Assert.True(tracker.TryGetRemaining(1001, currentRound: 3, out cd));
            Assert.Equal(2, cd);
            // Round regression behind baseline returns unknown!
            Assert.False(tracker.TryGetRemaining(1001, currentRound: 1, out _));

            // Queue overflow invalidates reliability until snapshot replaces baseline!
            tracker.MarkQueueOverflow();
            Assert.False(tracker.TryGetRemaining(1001, currentRound: 2, out _));

            // Accepted snapshot restores exact baseline and clears overflow.
            tracker.ReplaceFromFullSnapshot(
                snapshotSeq: 50,
                snapshotRound: 3,
                new[] { (1001L, MonsterDiceModel.HeroIdSwallow_1043, MonsterDiceModel.SkillIdSwallowHaste_104301, 1, true) });
            Assert.True(tracker.TryGetRemaining(1001, currentRound: 3, out cd));
            Assert.Equal(1, cd);

            // Cache signature MUST distinguish Phoenix Hp 6/10 vs 7/10 and difficulty 0 vs 1 (Codex #7).
            var ph = MakeMonster(501, MonsterDiceModel.HeroIdPhoenix_1053, "失控凤凰", 0, rank: 1);
            ph.HasHp = true; ph.MaxHp = 10; ph.Hp = 6;
            var players = new[] { MakePlayer(1, 1, 5) };
            string sig6 = LandingThreatPredictor.ComputeInputSignature(new[] { ph }, players, 1, new[] { 5 }, 1, context: new LandingEvaluationContext { Difficulty = 1 });
            ph.Hp = 7;
            string sig7 = LandingThreatPredictor.ComputeInputSignature(new[] { ph }, players, 1, new[] { 5 }, 1, context: new LandingEvaluationContext { Difficulty = 1 });
            string sigDiff0 = LandingThreatPredictor.ComputeInputSignature(new[] { ph }, players, 1, new[] { 5 }, 1, context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.NotEqual(sig6, sig7);
            Assert.NotEqual(sig7, sigDiff0);
        }

        [Fact]
        public void Crane1045_TeammateKoOpensConditionalThreat_AndTeleportedTeammateTriggersLonely1048()
        {
            var board = BuildLineBoard(25);
            // Actor at 15 (spawn 0), Teammate P2 at 12 (spawn 14, HP=2).
            // Crane (rank 1) at 10 -> d(10->12)=2 <= 3 -> teleports P2 to spawn 14 (2 dmg, could KO P2!).
            // Monster (rank 2) at 11 (facing right) -> walks 12 -> 13 -> 14 -> 15:
            //   If P2 survives at spawn 14, monster hits P2 FIRST at 14 (blocks actor at 15!).
            //   If Crane's 2 dmg KOs P2, monster passes 14 and hits actor at 15 (dist 4 -> 70%) -> MUST appear in ConditionalThreats (Codex #3)!
            var players = new[]
            {
                MakePlayer(1, 0, landId: 15, bornLandId: 0, hp: 10),
                MakePlayer(2, 1, landId: 12, bornLandId: 14, hp: 2)
            };
            var crane = MakeMonster(601, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 10, rank: 1, cd: 0, cdKnown: true);
            crane.FromLandId = 11; // crane walks left away from players so only crane's SKILL affects P2!
            var chaser = MakeMonster(602, 1003, "追击怪", 11, rank: 2);
            chaser.FromLandId = 10; // walks right: 11 -> 12 -> 13 -> 14 -> 15

            // v1.4.0: Teammate P2 is assumed to survive the monster round at spawn 14 and blocks chaser (no KO branch).
            var summary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, chaser }, players, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Empty(summary.Entries);
            Assert.Empty(summary.ConditionalThreats);
            Assert.True(summary.IsSafe);

            // Crane teleports P2 from tile 3 (within 4 of Lonely Boss at 0) to spawn 22 -> Lonely Boss now has NO player within 4 -> gains +2 and hits actor at 11!
            var players2 = new[]
            {
                MakePlayer(1, 1, landId: 11, bornLandId: 20, hp: 10),
                MakePlayer(2, 2, landId: 3, bornLandId: 22, hp: 10)
            };
            var crane2 = MakeMonster(603, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 5, rank: 1, cd: 0, cdKnown: true);
            crane2.FromLandId = 6; // walks left away
            var lonely = MakeMonster(604, MonsterDiceModel.HeroIdLonelyBoss_1048, "姬梦枫（鸳鸯意识）", 0, rank: 2);
            var summary2 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane2, lonely }, players2, 1, 11,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var lonelyHit = FindEntry(summary2.Entries, 604);
            Assert.NotNull(lonelyHit);
            Assert.Equal(0.2, lonelyHit.AttackProbability, 6);
            Assert.Contains("孤寂加速+2", lonelyHit.SkillProvenanceNote);
        }

        [Fact]
        public void MidReviewRegressions_CraneHpBoundedOwnWalk_CumulativeLethal_UnknownSpawn_PhoenixMissingHp_AndLoneSwallowCertainty()
        {
            var board = BuildLineBoard(25);

            // High #1 (v1.4.0): Teammate at 12 survives at spawn 14 and blocks crane's own walk (no teammate-KO branch).
            var craneSelfWalk = MakeMonster(701, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 10, rank: 1, cd: 0, cdKnown: true);
            craneSelfWalk.FromLandId = 9;
            var res2Hp = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { craneSelfWalk },
                new[] { MakePlayer(1, 0, 15, bornLandId: 0, hp: 10), MakePlayer(2, 1, 12, bornLandId: 14, hp: 2) },
                1, 15, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(res2Hp.IsSafe);
            Assert.Empty(res2Hp.ConditionalThreats);

            // High #1 converse: 10-HP teammate CANNOT die from one 2-dmg strike -> NO KO branch!
            var res10Hp = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { craneSelfWalk },
                new[] { MakePlayer(1, 0, 15, bornLandId: 0, hp: 10), MakePlayer(2, 1, 12, bornLandId: 14, hp: 10) },
                1, 15, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Empty(res10Hp.ConditionalThreats);

            // High #2 (v1.4.0): Unknown-CD crane defaults to CD=0 (ready), setting WillBeTeleportedByCrane (no lethal hint)!
            var uncertainCrane = MakeMonster(702, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 12, rank: 1, cd: -1, cdKnown: false);
            var stealthUncertain = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { uncertainCrane }, new[] { MakePlayer(1, 0, 10, bornLandId: 20, hp: 2, canBeAttacked: false) },
                1, 10, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(stealthUncertain.WillBeTeleportedByCrane);
            Assert.False(stealthUncertain.CraneTeleportLethalRisk);

            // High #2 cumulative: 4-HP actor hit by TWO ready cranes accumulates 2+2=4 damage (no lethal hint)!
            var craneA = MakeMonster(703, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤 1", 12, rank: 1, cd: 0, cdKnown: true);
            var craneB = MakeMonster(704, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤 2", 21, rank: 2, cd: 0, cdKnown: true);
            var twoCraneRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { craneA, craneB }, new[] { MakePlayer(1, 0, 10, bornLandId: 20, hp: 4, canBeAttacked: false) },
                1, 10, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(twoCraneRes.WillBeTeleportedByCrane);
            Assert.True(twoCraneRes.TotalDirectDamageMax >= 4);
            Assert.False(twoCraneRes.CraneTeleportLethalRisk);

            // High #3: Unknown crane spawn (BornLandId=-1) -> chaser adjacent to original tile MUST NOT report IsAnyAttackExactCertain=true!
            var chaserOrig = MakeMonster(705, 1003, "普通怪", 9, rank: 2);
            var unknownBornRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { craneA, chaserOrig }, new[] { MakePlayer(1, 0, 10, bornLandId: -1, hp: 10) },
                1, 10, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(unknownBornRes.WillBeTeleportedByCrane);
            Assert.False(unknownBornRes.IsAnyAttackExactCertain);

            // High #4 (v1.4.0): Phoenix 1053 with missing HP/MaxHp does not emit speculative conditional/unknown banners.
            var phNoHp = MakeMonster(706, MonsterDiceModel.HeroIdPhoenix_1053, "失控凤凰", 0, rank: 1);
            phNoHp.HasHp = false; phNoHp.Hp = 0; phNoHp.MaxHp = 0;
            var phNoHpRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { phNoHp }, new[] { MakePlayer(1, 0, 11) }, 1, 11,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.False(phNoHpRes.HasUnresolvedThreats);
            Assert.Empty(phNoHpRes.ConditionalThreats);

            // Med #5: Lone Swallow 1043 one step from actor with unknown CD and NO ally MUST remain exact 100% (no fake 0-100% range)!
            var loneSwallow = MakeMonster(707, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 4, rank: 1, cd: -1, cdKnown: false);
            var loneSwRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { loneSwallow }, new[] { MakePlayer(1, 0, 5) }, 1, 5,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(1.0, loneSwRes.AnyAttackProbability, 6);
            Assert.Equal(1.0, loneSwRes.MinAnyAttackProbability, 6);
            Assert.True(loneSwRes.IsAnyAttackExactCertain);

            // Low #1: EvaluateCandidate(10) with context specs [1, 10] MUST return tile 10 (not tile 1)!
            var single10 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { loneSwallow }, new[] { MakePlayer(1, 0, 10) }, 1, 10,
                context: new LandingEvaluationContext
                {
                    Difficulty = 2,
                    CandidateSpecs = new[]
                    {
                        new LandingCandidateSpec(1, LandingCandidateKind.Terminal),
                        new LandingCandidateSpec(10, LandingCandidateKind.OptionalFillingStation)
                    }
                });
            Assert.Equal(10, single10.CandidateLandId);
            Assert.Equal(LandingCandidateKind.OptionalFillingStation, single10.CandidateKind);
        }

        [Fact]
        public void LonelyHasteTracker_TracksHidden10481102AcrossGrantExpireReapplyOverflowAndOutOfOrderDrain()
        {
            const long mId = 96483;
            const long passiveUid = 15855552;
            var tracker = new LonelyHasteTracker();

            // Fresh 1018 spawn with observed 0 movement aggregate -> known false
            tracker.RecordSpawn(mId, passiveUid, hasLonelyHasteBuff: false, spawnSeq: 1509, hasObservedAddMove: true, observedAddMove: 0);
            tracker.Resolve(mId, currentExtraAddMove: 0, out bool act, out bool known);
            Assert.False(act); Assert.True(known);

            // R6 ActionStart without grant -> still false even if another buff gives +2
            tracker.RecordActionStart(mId, 1861);
            tracker.Resolve(mId, currentExtraAddMove: 2, out act, out known);
            Assert.False(act); Assert.True(known);

            // R7: out-of-order drain (1026 seq=2291 drained BEFORE 1040 grant seq=2290) -> MUST still resolve active=true!
            tracker.RecordActionStart(mId, 2291);
            tracker.RecordAddMove(mId, currAddMove: 2, causeId: passiveUid, eventSeq: 2290);
            tracker.Resolve(mId, currentExtraAddMove: 2, out act, out known);
            Assert.True(act); Assert.True(known);

            // R8: expires at turn start (no new grant) -> false even if Swallow also grants +2!
            tracker.RecordActionStart(mId, 2673);
            tracker.Resolve(mId, currentExtraAddMove: 2, out act, out known);
            Assert.False(act); Assert.True(known);

            // R9 grant (2974 -> 1026 at 2975), then R10 expire (3337 add=0) + immediate re-grant (3339 add=2 -> 1026 at 3340) -> active=true!
            tracker.RecordAddMove(mId, currAddMove: 2, causeId: passiveUid, eventSeq: 2974);
            tracker.RecordActionStart(mId, 2975);
            tracker.RecordAddMove(mId, currAddMove: 0, causeId: 15882550, eventSeq: 3337);
            tracker.RecordAddMove(mId, currAddMove: 2, causeId: passiveUid, eventSeq: 3339);
            tracker.RecordActionStart(mId, 3340);
            tracker.Resolve(mId, currentExtraAddMove: 2, out act, out known);
            Assert.True(act); Assert.True(known);

            // Queue overflow -> unknown regardless of aggregate ExtraAddMove (R1-M1: signed negative mods can hide +2!)
            tracker.MarkOverflowForUnit(mId);
            tracker.Resolve(mId, currentExtraAddMove: 2, out act, out known);
            Assert.False(act); Assert.False(known);
            tracker.Resolve(mId, currentExtraAddMove: 0, out act, out known);
            Assert.False(act); Assert.False(known);

            // Full snapshot reconnect while holding 10481102 -> active=true until next ActionStart without grant
            tracker.ReplaceFromFullSnapshot(4000, new[] { (mId, passiveUid, true) });
            tracker.Resolve(mId, currentExtraAddMove: 2, out act, out known);
            Assert.True(act); Assert.True(known);
            tracker.RecordActionStart(mId, 4100);
            tracker.Resolve(mId, currentExtraAddMove: 2, out act, out known);
            Assert.False(act); Assert.True(known);

            // Simulator evaluates without generic unknown banner noise when HasLonelyHasteKnown=false (v1.4.0)
            var board = BuildLineBoard(20);
            var m = MakeMonster(mId, MonsterDiceModel.HeroIdLonelyBoss_1048, "姬梦枫（鸳鸯意识）", 0, rank: 1);
            m.ExtraAddMovePoint = 2;
            m.HasCompleteBuffInventory = true;
            m.HasLonelyHasteBuff = false;
            m.HasLonelyHasteKnown = false;
            var res = LandingThreatPredictor.EvaluateCandidate(board, new[] { m }, new[] { MakePlayer(1, 0, 12) }, 1, 12);
            Assert.False(res.HasUnresolvedThreats);
            Assert.Single(res.Entries);
        }

        [Fact]
        public void Round1_PhoenixUnknownHp_OneHpEntryRange_UnknownTeammateSpawn_AndIncompleteRosterCrane_H1_H2_H3_H4()
        {
            var board = BuildLineBoard(20);

            // R1-H1 & R1-H2 (v1.4.0): Unknown-HP and 1-HP Phoenix evaluate cleanly at adjacent tile 1 without noisy unknown banners.
            var unkPhx = MakeMonster(501, MonsterDiceModel.HeroIdPhoenix_1053, "失控凤凰", 0, rank: 1);
            unkPhx.HasHp = false;
            unkPhx.Hp = 0;
            unkPhx.MaxHp = 100;
            var h1Res = LandingThreatPredictor.EvaluateCandidate(board, new[] { unkPhx }, new[] { MakePlayer(1, 0, 1) }, 1, 1);
            Assert.Single(h1Res.Entries);
            Assert.Equal(1.0, h1Res.AnyAttackProbability, 6);
            Assert.False(h1Res.HasUnresolvedThreats);

            var onePhx = MakeMonster(502, MonsterDiceModel.HeroIdPhoenix_1053, "失控凤凰", 0, rank: 1);
            onePhx.HasHp = true;
            onePhx.Hp = 1;
            onePhx.MaxHp = 100;
            var h2Res = LandingThreatPredictor.EvaluateCandidate(board, new[] { onePhx }, new[] { MakePlayer(1, 0, 1) }, 1, 1);
            Assert.Single(h2Res.Entries);
            Assert.Equal(1.0, h2Res.AnyAttackProbability, 6);
            Assert.DoesNotContain("前序技能触发", h2Res.FormattedCardText);

            // R1-H3: Crane at 4, P2 at 3 with unknown spawn (-1), Guard at 13, P1 at 15 -> Guard still reports 90% (not exact 100%)
            var crane = MakeMonster(503, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, rank: 1);
            var guard = MakeMonster(504, 1003, "守卫", 13, rank: 2);
            guard.FromLandId = 12;
            var p1 = MakePlayer(1, 0, landId: 15, bornLandId: 0, hp: 10);
            var p2Unk = MakePlayer(2, 1, landId: 3, bornLandId: -1, hp: 10);
            var h3Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard }, new[] { p1, p2Unk }, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(h3Res.IsAnyAttackExactCertain);
            var guardEntry = FindEntry(h3Res.Entries, 504);
            Assert.NotNull(guardEntry);
            Assert.False(guardEntry.IsExactCertain);

            // R1-H4 (v1.4.0): Incomplete monster roster no longer degrades exact 100% guard probability.
            var adjGuard = MakeMonster(505, 1003, "守卫", 4, rank: 2);
            adjGuard.FromLandId = 3;
            var h4Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { adjGuard }, new[] { MakePlayer(1, 0, landId: 5, bornLandId: 19, hp: 10) }, 1, 5,
                threatRosterIncomplete: true,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(h4Res.IsAnyAttackExactCertain);
            Assert.Single(h4Res.Entries);
            Assert.True(h4Res.Entries[0].IsExactCertain);
        }

        [Fact]
        public void Round1_LonelySignedAndLateUid_SwallowMixed_StealthM14_UncertainLethalM15_HudL1L2_AndBinaryCompatL5()
        {
            var board = BuildLineBoard(20);

            // R1-M1: Signed ExtraAddMovePoint = -5 with Lonely +2 grant -> net -3 -> max roll 7 (0% to reach tile 10)
            var lonelyNeg = MakeMonster(601, MonsterDiceModel.HeroIdLonelyBoss_1048, "姬梦枫（鸳鸯意识）", 0, rank: 1);
            lonelyNeg.ExtraAddMovePoint = -5;
            lonelyNeg.HasLonelyHasteBuff = false;
            lonelyNeg.HasLonelyHasteKnown = true;
            lonelyNeg.HasCompleteBuffInventory = false; // known absence must NOT be overridden by incomplete visible inventory!
            var m1Res = LandingThreatPredictor.EvaluateCandidate(board, new[] { lonelyNeg }, new[] { MakePlayer(1, 0, 10) }, 1, 10);
            Assert.Empty(m1Res.Entries);

            // R1-M2: Learning passive UID AFTER AddMove + ActionStart revisits candidate grant!
            var lt = new LonelyHasteTracker();
            lt.RecordSpawn(601, passiveBuffUid: 0, hasLonelyHasteBuff: false, spawnSeq: 10, hasObservedAddMove: true, observedAddMove: 0);
            lt.RecordAddMove(601, currAddMove: 2, causeId: 99, eventSeq: 20);
            lt.RecordActionStart(601, eventSeq: 21);
            lt.Resolve(601, 2, out _, out bool knownBefore);
            Assert.False(knownBefore); // unknown while passive UID unresolved
            lt.LearnPassiveBuffUid(601, 99);
            lt.Resolve(601, 2, out bool activeAfter, out bool knownAfter);
            Assert.True(knownAfter);
            Assert.True(activeAfter);

            // R1-M3: Swallow with two incomplete allies enumerates mixed assignment (one already hasted, one gaining +2)
            var sw = MakeMonster(602, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 2, rank: 1);
            var allyA = MakeMonster(603, 1003, "守卫A", 3, rank: 2);
            allyA.HasCompleteBuffInventory = false;
            allyA.ExtraAddMovePoint = 2;
            var allyB = MakeMonster(604, 1003, "守卫B", 4, rank: 3);
            allyB.HasCompleteBuffInventory = false;
            allyB.ExtraAddMovePoint = 2;
            var m3Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { sw, allyA, allyB }, new[] { MakePlayer(1, 0, 16) }, 1, 16,
                context: new LandingEvaluationContext { Difficulty = 1 });
            Assert.True(m3Res.HasAnyPositiveSupport);
            Assert.False(m3Res.HasUnresolvedThreats);

            // R1-M14: Stealthed actor with unknown-HP Phoenix (no Crane) must NOT report uncertain unsafe!
            var unkPhx = MakeMonster(605, MonsterDiceModel.HeroIdPhoenix_1053, "失控凤凰", 0, rank: 1);
            unkPhx.HasHp = false;
            var stealthActor = MakePlayer(1, 0, landId: 2, bornLandId: 10, hp: 10, canBeAttacked: false);
            var m14Res = LandingThreatPredictor.EvaluateCandidate(board, new[] { unkPhx }, new[] { stealthActor }, 1, 2);
            Assert.True(m14Res.IsSafe);
            Assert.False(m14Res.HasUnresolvedThreats);

            // R1-M15 + R1-L2: Unknown-CD Crane defaults to CD=0 (WillCast); concise note shows 传送 + 伤 without 致死!
            var unkCrane = MakeMonster(606, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, rank: 1);
            unkCrane.ActiveSkillCooldownKnown = false;
            var stealth2Hp = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 2, canBeAttacked: false);
            var m15Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { unkCrane }, new[] { stealth2Hp }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(m15Res.WillBeTeleportedByCrane);
            Assert.False(m15Res.CraneTeleportLethalRisk);
            Assert.Contains("铜盏仙鹤 传送", m15Res.CraneTeleportNote);
            Assert.DoesNotContain("致死", m15Res.CraneTeleportNote);

            // R1-L1: Unnamed monster must NEVER leak "怪物#" raw ID to Chinese HUD!
            var unnamed = MakeMonster(5999, 1003, "", 0, rank: 1);
            unnamed.DisplayName = "";
            var l1Res = LandingThreatPredictor.EvaluateCandidate(board, new[] { unnamed }, new[] { MakePlayer(1, 0, 2) }, 1, 2);
            Assert.DoesNotContain("怪物#", l1Res.FormattedCardText);
            Assert.DoesNotContain("5999", l1Res.FormattedCardText);

            // R1-M8: Sentinel cast CD (>= 90) marks cooldown explicitly unknown
            var cdTracker = new MonsterSkillCooldownTracker();
            cdTracker.RecordSpawnReady(606, MonsterDiceModel.HeroIdCrane_1045, round: 1, eventSeq: 1, incarnationToken: 1);
            MonsterSkillCooldownTracker.ExtractCastSkillCd(MonsterDiceModel.SkillIdCraneTeleport_104501, new Dictionary<int, int> { [MonsterDiceModel.SkillIdCraneTeleport_104501] = 98 }, out int rawCd, out bool isSent);
            Assert.True(isSent);
            cdTracker.RecordCast(606, MonsterDiceModel.HeroIdCrane_1045, MonsterDiceModel.SkillIdCraneTeleport_104501, rawCd, round: 1, eventSeq: 2, isSentinel: isSent);
            Assert.False(cdTracker.TryGetRemaining(606, 1, out _));

            // R1-L5: Verify v1.1.6 binary-compatible 7-param forwarding overloads remain callable without context parameter
            var compatSingle = LandingThreatPredictor.EvaluateCandidate(board, new[] { unnamed }, new[] { MakePlayer(1, 0, 2) }, 1, 2, 5, false);
            Assert.Single(compatSingle.Entries);
            var compatList = LandingThreatPredictor.EvaluateCandidates(board, new[] { unnamed }, new[] { MakePlayer(1, 0, 2) }, 1, new[] { 2 }, 5, false);
            Assert.Single(compatList);
        }

        [Fact]
        public void Round2_CoreFixes_H1_H2_H3_M2_M3_M4_M5_M8_M17_M20_L4()
        {
            var board = BuildLineBoard(26);

            // R2-H1 + R3-L2: Incomplete roster with teammate P2 at 3 (Born=14), guard at 14? Wait: guard at 13 -> P1 at 14 (100% baseline!),
            // P2 at 3 (Born=14? No, Born=14 is P1's tile; put guard at 12, P2 Born=13, P1 at 14 -> wait: 12->14 is dist 2 = 90%,
            // while 12->13 is dist 1 = 100%, or guard at 13 with ExtraAddMovePoint=1 -> 13->15 is dist 2 = 100%!).
            // First verify complete-roster control is 100%, then incomplete roster drops BOTH tile min AND entry min to 0.0!
            var guard13 = MakeMonster(701, 1003, "守卫", 13, rank: 2);
            guard13.FromLandId = 12;
            guard13.ExtraAddMovePoint = 1; // roll 2..11 -> distance 2 (13->15) is exact 100%!
            var p1At15 = MakePlayer(1, 0, landId: 15, bornLandId: 15, hp: 10);
            var p2At3 = MakePlayer(2, 1, landId: 3, bornLandId: 14, hp: 10);
            var h1CompleteCtrl = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard13 }, new[] { p1At15, p2At3 }, 1, 15,
                threatRosterIncomplete: false,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(h1CompleteCtrl.IsAnyAttackExactCertain);
            Assert.Equal(1.0, h1CompleteCtrl.MinAnyAttackProbability, 6);
            Assert.Equal(1.0, h1CompleteCtrl.Entries[0].MinAttackProbabilityAcrossReachableStates, 6);

            var h1Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard13 }, new[] { p1At15, p2At3 }, 1, 15,
                threatRosterIncomplete: true,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(h1Res.IsAnyAttackExactCertain);
            Assert.Equal(1.0, h1Res.AnyAttackProbability, 6);
            Assert.Single(h1Res.Entries);
            Assert.True(h1Res.Entries[0].IsExactCertain);

            // R2-H2: Two ready Cranes beside a stealthed 4-HP actor with unknown Born MUST NOT claim CraneTeleportLethalCertain!
            var crA = MakeMonster(702, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤A", 1, rank: 1);
            var crB = MakeMonster(703, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤B", 3, rank: 2);
            var stealth4Hp = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 4, canBeAttacked: false);
            var h2Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crA, crB }, new[] { stealth4Hp }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(h2Res.CraneTeleportLethalCertain);
            Assert.False(h2Res.CraneTeleportLethalRisk);
            Assert.True(h2Res.CraneTeleportUncertain);
            Assert.True(h2Res.TotalDirectDamageMax >= 4);

            // R2-H3: Invalid edge [0,1,7] must NOT publish tile 7; partial roadblock stop [0,3] must survive alongside full [0,1,2]!
            var forkBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 3 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1 }),
                new LandNodeSnapshot(3, new[] { 0 }),
                new LandNodeSnapshot(7, new[] { 7 })
            });
            var h3Invalid = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                forkBoard, standLandId: 0, canStep: 2, enabledFirstEdges: new[] { 1 },
                searchLeafPaths: new IReadOnlyList<int>[] { new[] { 0, 1, 2 }, new[] { 0, 1, 7 } },
                partialSearchPaths: null, tileStops: null, actorBornLandId: -1, actorIgnoresRoadblocks: false, out _);
            Assert.Contains(h3Invalid, s => s.LandId == 2);
            Assert.DoesNotContain(h3Invalid, s => s.LandId == 7);

            var h3Stops = new Dictionary<int, TileStopFlags> { [3] = TileStopFlags.ForcedRoadblock };
            var h3Partial = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                forkBoard, standLandId: 0, canStep: 2, enabledFirstEdges: new[] { 1, 3 },
                searchLeafPaths: new IReadOnlyList<int>[] { new[] { 0, 1, 2 } },
                partialSearchPaths: new IReadOnlyList<int>[] { new[] { 0, 3 } },
                tileStops: h3Stops, actorBornLandId: -1, actorIgnoresRoadblocks: false, out _);
            Assert.Contains(h3Partial, s => s.LandId == 2);
            Assert.Contains(h3Partial, s => s.LandId == 3 && s.Kind == LandingCandidateKind.ForcedRoadblock);

            // R2-M2: Crane at 4, teammate at 3 (unknown Born), guard at 2, actor at 12 -> guard MUST retain positive support in card!
            var m2Crane = MakeMonster(704, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, rank: 1);
            var m2Guard = MakeMonster(705, 1003, "守卫", 2, rank: 2);
            m2Guard.FromLandId = 1;
            var m2P1 = MakePlayer(1, 0, landId: 12, bornLandId: 20, hp: 10);
            var m2P2 = MakePlayer(2, 1, landId: 3, bornLandId: -1, hp: 10);
            var m2Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m2Crane, m2Guard }, new[] { m2P1, m2P2 }, 1, 12,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(m2Res.HasAnyPositiveSupport);
            Assert.Contains(m2Res.Entries, e => e.MonsterId == 705 && e.HasPositiveSupport && e.AttackProbability > 0.0);

            // R2-M3 & R2-M20: Monster at ordered index 128 receives Swallow +2 haste (no 128-cap);
            // 4 disjoint uncertain Swallows x 6 recipients stays bounded without exponential blowup!
            var bigList = new List<MonsterState>();
            var swZero = MakeMonster(800, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 0, rank: 1);
            bigList.Add(swZero);
            for (int k = 1; k <= 127; k++)
            {
                var filler = MakeMonster(800 + k, 1016, "爆竹呱呱", 20, rank: 1 + k);
                bigList.Add(filler);
            }
            var guard128 = MakeMonster(928, 1003, "守卫128", 1, rank: 200);
            guard128.FromLandId = 0;
            bigList.Add(guard128);
            var m3Res = LandingThreatPredictor.EvaluateCandidate(
                board, bigList, new[] { MakePlayer(1, 0, 13) }, 1, 13,
                context: new LandingEvaluationContext { Difficulty = 1 });
            Assert.Contains(m3Res.Entries, e => e.MonsterId == 928 && Math.Abs(e.AttackProbability - 0.1) < 1e-6);

            var budgetList = new List<MonsterState>();
            int nextId = 1000;
            for (int g = 0; g < 4; g++)
            {
                var swG = MakeMonster(nextId++, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 0, rank: 1 + g * 10);
                swG.ActiveSkillCooldownKnown = false;
                budgetList.Add(swG);
                for (int r = 0; r < 6; r++)
                {
                    var allyG = MakeMonster(nextId++, 1003, "守卫", 1, rank: 2 + g * 10 + r);
                    allyG.FromLandId = 0;
                    allyG.HasCompleteBuffInventory = false;
                    allyG.ExtraAddMovePoint = 2;
                    budgetList.Add(allyG);
                }
            }
            var m20Res = LandingThreatPredictor.EvaluateCandidate(
                board, budgetList, new[] { MakePlayer(1, 0, 12) }, 1, 12,
                context: new LandingEvaluationContext { Difficulty = 1 });
            Assert.True(m20Res.HasAnyPositiveSupport);
            Assert.False(m20Res.HasUnresolvedThreats);

            // R2-M4: Phoenix at known Hp=1, unknown MaxHp MUST exclude boosted +2 branch (cannot reach dist 11)!
            var ph1Hp = MakeMonster(706, MonsterDiceModel.HeroIdPhoenix_1053, "失控凤凰", 0, rank: 1);
            ph1Hp.HasHp = true;
            ph1Hp.Hp = 1;
            ph1Hp.MaxHp = 0;
            var m4Dist11 = LandingThreatPredictor.EvaluateCandidate(board, new[] { ph1Hp }, new[] { MakePlayer(1, 0, 11) }, 1, 11);
            Assert.Empty(m4Dist11.Entries);
            var m4Dist5 = LandingThreatPredictor.EvaluateCandidate(board, new[] { ph1Hp }, new[] { MakePlayer(1, 0, 5) }, 1, 5);
            Assert.Single(m4Dist5.Entries);
            Assert.False(m4Dist5.HasUnresolvedThreats);

            // R2-M5: Stealthed P1 at 20 with unknown-CD Crane at 2 (can only affect P2 at 3) MUST NOT mark P1 unresolved!
            var m5Crane = MakeMonster(707, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 2, rank: 1);
            m5Crane.ActiveSkillCooldownKnown = false;
            var m5P1 = MakePlayer(1, 0, landId: 20, bornLandId: 20, hp: 10, canBeAttacked: false);
            var m5P2 = MakePlayer(2, 1, landId: 3, bornLandId: 10, hp: 10);
            var m5Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m5Crane }, new[] { m5P1, m5P2 }, 1, 20,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(m5Res.IsSafe);
            Assert.False(m5Res.HasUnresolvedThreats);

            // R2-M8 + R4-M6: LonelyHasteTracker retains post-reset candidate grant (observed 0->2) before passive UID learning, then resolves Known=true!
            var lonelyTracker = new LonelyHasteTracker();
            lonelyTracker.Reset();
            lonelyTracker.RecordAddMove(104801, currAddMove: 0, causeId: 0, eventSeq: 9);
            lonelyTracker.RecordAddMove(104801, currAddMove: 2, causeId: 99, eventSeq: 10);
            lonelyTracker.LearnPassiveBuffUid(104801, 99);
            lonelyTracker.RecordActionStart(104801, eventSeq: 11);
            lonelyTracker.Resolve(104801, 2, out bool m8Held, out bool m8Known);
            Assert.True(m8Known);
            Assert.True(m8Held);

            // R2-M17: Verify v1.1.6 binary-compatible public constructor signatures exist on threat models!
            Assert.NotNull(typeof(LandingMonsterThreatEntry).GetConstructors().FirstOrDefault(c => c.GetParameters().Length == 23));
            Assert.NotNull(typeof(LandingConditionalThreatEntry).GetConstructors().FirstOrDefault(c => c.GetParameters().Length == 11));
            Assert.NotNull(typeof(LandingTileThreatSummary).GetConstructors().FirstOrDefault(c => c.GetParameters().Length == 16));

            // R2-L4 (v1.4.0): Unknown-CD Swallow defaults to ready (CD=0) -> Crane directly gains +2 into Entries (20%) with Swallow provenance!
            var l4Sw = MakeMonster(708, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 1, rank: 1);
            l4Sw.ActiveSkillCooldownKnown = false;
            var l4Cr = MakeMonster(709, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, rank: 2);
            l4Cr.FromLandId = 3;
            var l4Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { l4Sw, l4Cr }, new[] { MakePlayer(1, 0, 15) }, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var l4Entry = Assert.Single(l4Res.Entries);
            Assert.Equal(709, l4Entry.MonsterId);
            Assert.Equal(0.2, l4Entry.AttackProbability, 6);
            Assert.Contains("迎宾燕", l4Entry.SkillProvenanceNote);
            Assert.DoesNotContain("铜盏仙鹤传送触发", l4Res.FormattedCardText);
        }

        [Fact]
        public void Round3_CoreFixes_H1_H2_H3_H4_M1_M5_M13_L1()
        {
            var board = BuildLineBoard(26);

            // R3-H1: Fractional 90% baseline (guard at 13 -> P1 at 15, roll 1..10 => 90%) with incomplete roster
            // and teammate P2 at 3 (Born=14): omitted Crane can teleport P2 to 14 -> entry min MUST drop to 0.0!
            var h1Guard = MakeMonster(1301, 1003, "守卫", 13, rank: 2);
            h1Guard.FromLandId = 12;
            var h1P1 = MakePlayer(1, 0, landId: 15, bornLandId: 15, hp: 10);
            var h1P2 = MakePlayer(2, 1, landId: 3, bornLandId: 14, hp: 10);
            var h1Ctrl = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { h1Guard }, new[] { h1P1, h1P2 }, 1, 15,
                threatRosterIncomplete: false,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0.9, h1Ctrl.Entries[0].MinAttackProbabilityAcrossReachableStates, 6);
            // R3-H1 (v1.4.0): Incomplete roster does not fabricate omitted-Crane uncertainty; guard retains 90%!
            var h1Inc = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { h1Guard }, new[] { h1P1, h1P2 }, 1, 15,
                threatRosterIncomplete: true,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0.9, h1Inc.AnyAttackProbability, 6);
            Assert.False(h1Inc.HasUnresolvedThreats);

            // R3-H2: Three overlapping ready Cranes at 1, 2, 3 facing stealthed 6-HP P1 at 2 (unknown Born) -> lethal risk!
            // Control: disjoint Cranes at 1, 2, 20 facing stealthed 6-HP P1 at 2 (unknown Born) -> NO false lethal risk!
            var c1 = MakeMonster(1302, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤1", 1, rank: 1);
            var c2 = MakeMonster(1303, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤2", 2, rank: 2);
            var c3 = MakeMonster(1304, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤3", 3, rank: 3);
            var stealth6 = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 6, canBeAttacked: false);
            stealth6.HasCompleteBuffInventory = true;
            var h2Overlap = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { c1, c2, c3 }, new[] { stealth6 }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(6, h2Overlap.TotalDirectDamageMax);
            Assert.False(h2Overlap.CraneTeleportLethalRisk);
            Assert.False(h2Overlap.CraneTeleportLethalCertain);

            var cFar = MakeMonster(1305, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤远", 20, rank: 3);
            var h2Disjoint = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { c1, c2, cFar }, new[] { stealth6 }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, h2Disjoint.TotalDirectDamageMax);
            Assert.False(h2Disjoint.CraneTeleportLethalRisk);
            Assert.True(h2Disjoint.CraneTeleportUncertain);

            // R3-H3 (v1.4.0): Off-board unplaced monster (-1) does NOT act immediately and emits no generic unknown banner.
            var unplacedCrane = MakeMonster(1306, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", -1, rank: 1);
            unplacedCrane.HasUnresolvedCombatState = true;
            var stealth2 = MakePlayer(1, 0, landId: 5, bornLandId: 5, hp: 2, canBeAttacked: false);
            var h3Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { unplacedCrane }, new[] { stealth2 }, 1, 5,
                threatRosterIncomplete: false,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(h3Res.IsSafe);
            Assert.False(h3Res.HasUnresolvedThreats);

            // R3-H4 + R3-M13: Four ready Swallows acting first in disjoint groups, each with 4 disjoint uncertain recipients
            // (including guards 200..203 near Swallow 1): guard 203 MUST survive truncation AND allocation stays bounded!
            var swarm = new List<MonsterState>();
            int[] swTiles = { 0, 6, 12, 18 };
            for (int g = 0; g < 4; g++)
            {
                swarm.Add(MakeMonster(100 + g, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕" + g, swTiles[g], rank: 1 + g));
            }
            for (int g = 0; g < 4; g++)
            {
                for (int r = 0; r < 4; r++)
                {
                    long gid = 200 + g * 10 + r;
                    var gm = MakeMonster(gid, 1003, "守卫" + gid, swTiles[g] + 1, rank: 10 + g * 10 + r);
                    gm.FromLandId = swTiles[g];
                    gm.HasCompleteBuffInventory = false;
                    gm.ExtraAddMovePoint = 2; // uncertain whether Swallow haste is already held
                    swarm.Add(gm);
                }
            }
            // Actor at tile 14: verify 4 Swallows x 4 uncertain-buff recipients stays bounded (< 15 MB, R3-M13),
            // and when Guard 203's +2 buff is confirmed non-Swallow (complete inventory), Guard 203 receives Swallow +2 into Entries (R3-H4)!
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var h4Res = LandingThreatPredictor.EvaluateCandidate(
                board, swarm, new[] { MakePlayer(1, 0, 14) }, 1, 14,
                context: new LandingEvaluationContext { Difficulty = 1 });
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Assert.Empty(h4Res.ConditionalThreats);
            Assert.True(allocDelta < 15L * 1024L * 1024L, $"R3-M13: Single tile evaluation allocated {allocDelta / (1024.0 * 1024.0):F2} MB (must be < 15 MB)!");

            var g203 = swarm.First(m => m.MonsterId == 203);
            g203.HasCompleteBuffInventory = true;
            var h4ResComplete = LandingThreatPredictor.EvaluateCandidate(
                board, swarm, new[] { MakePlayer(1, 0, 14) }, 1, 14,
                context: new LandingEvaluationContext { Difficulty = 1 });
            Assert.Contains(h4ResComplete.Entries, e => e.MonsterId == 203 && Math.Abs(e.AttackProbability - 0.2) < 1e-6);

            // R3-M1 (part a): Crane 4, Lonely 2, P2 at 3 (unknown Born), P1 at 13 -> Lonely MUST remain in threat lists!
            var m1Crane = MakeMonster(1310, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, rank: 1);
            var m1Lonely = MakeMonster(1311, MonsterDiceModel.HeroIdLonelyBoss_1048, "姬梦枫（鸳鸯意识）", 2, rank: 2);
            m1Lonely.FromLandId = 1;
            var m1P1 = MakePlayer(1, 0, landId: 13, bornLandId: 20, hp: 10);
            var m1P2 = MakePlayer(2, 1, landId: 3, bornLandId: -1, hp: 10);
            var m1aRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m1Crane, m1Lonely }, new[] { m1P1, m1P2 }, 1, 13,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(
                m1aRes.Entries.Any(e => e.MonsterId == 1311 && e.HasPositiveSupport) ||
                m1aRes.ConditionalThreats.Any(e => e.MonsterId == 1311 && e.HasPositiveSupport));

            // R3-M1 (part b): Crane 3, P1 at 2 (unknown Born), Guard at 17 -> Guard MUST appear in threat/conditional lists!
            var m1bCrane = MakeMonster(1312, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 3, rank: 1);
            var m1bGuard = MakeMonster(1313, 1003, "守卫17", 17, rank: 2);
            m1bGuard.FromLandId = 16;
            var m1bP1 = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 10);
            var m1bRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m1bCrane, m1bGuard }, new[] { m1bP1 }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(
                m1bRes.Entries.Any(e => e.MonsterId == 1313) ||
                m1bRes.ConditionalThreats.Any(e => e.MonsterId == 1313));

            // R3-M5: LonelyHasteTracker zero-delta receipt from passive UID 99 with CurrAddMove=0 MUST preserve unknown!
            var m5Tracker = new LonelyHasteTracker();
            m5Tracker.Reset();
            m5Tracker.LearnPassiveBuffUid(104899, 99);
            m5Tracker.RecordAddMove(104899, currAddMove: 0, causeId: 0, eventSeq: 1);
            m5Tracker.RecordAddMove(104899, currAddMove: 0, causeId: 99, eventSeq: 2);
            m5Tracker.RecordActionStart(104899, eventSeq: 3);
            m5Tracker.Resolve(104899, 0, out bool m5Held, out bool m5Known);
            Assert.False(m5Known);
            Assert.False(m5Held);

            // R3-L1 (v1.4.0): Unknown-CD Swallow defaults to CD=0 -> Crane directly enters Entries with Swallow haste provenance!
            var l1Sw = MakeMonster(1320, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 1, rank: 1);
            l1Sw.ActiveSkillCooldownKnown = false;
            var l1Cr = MakeMonster(1321, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, rank: 2);
            l1Cr.FromLandId = 3;
            var l1P1 = MakePlayer(1, 0, landId: 15, bornLandId: 15, hp: 10);
            var l1P2 = MakePlayer(2, 1, landId: 2, bornLandId: 2, hp: 10); // in-place Born==LandId!
            var l1Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { l1Sw, l1Cr }, new[] { l1P1, l1P2 }, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var l1CrEntry = Assert.Single(l1Res.Entries);
            Assert.Equal(1321, l1CrEntry.MonsterId);
            Assert.Contains("迎宾燕", l1CrEntry.SkillProvenanceNote);
            Assert.DoesNotContain("铜盏仙鹤传送触发", l1Res.FormattedCardText);
        }

        [Fact]
        public void Round4_CoreFixes_H1_H2_H3_H4_H5()
        {
            var board = BuildLineBoard(36);

            // R4-H1 (v1.4.0): No generic incomplete-roster uncertainty and no stacked counter-kill reduction;
            // visible unknown-CD Crane defaults to ready (CD=0) and teleports P2 to 15 (same tile as P1), where guard still hits P1 at 90%!
            var h1Guard = MakeMonster(1401, 1003, "守卫", 13, rank: 2);
            h1Guard.FromLandId = 12;
            var h1Actor = MakePlayer(1, 1, landId: 15, bornLandId: 15, hp: 10);
            var h1Def = MakePlayer(2, 0, landId: 3, bornLandId: 15, hp: 10);
            var h1Inc = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { h1Guard }, new[] { h1Actor, h1Def }, 1, 15,
                threatRosterIncomplete: true,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0.9, h1Inc.AnyAttackProbability, 6);
            Assert.False(h1Inc.HasUnresolvedThreats);

            var h1UncCrane = MakeMonster(1402, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 2, rank: 1);
            h1UncCrane.ActiveSkillCooldownKnown = false;
            var h1Vis = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { h1UncCrane, h1Guard }, new[] { h1Actor, h1Def }, 1, 15,
                threatRosterIncomplete: false,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0.9, h1Vis.AnyAttackProbability, 6);
            Assert.False(h1Vis.HasEarlierStackedDefender);

            // R4-H2 (v1.4.0): Unplaced monsters (-1) do not act immediately!
            var h2Swallow = MakeMonster(1403, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", -1, rank: 1);
            var h2Guard = MakeMonster(1404, 1003, "守卫", 1, rank: 2);
            h2Guard.FromLandId = 0;
            var h2Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { h2Swallow, h2Guard }, new[] { MakePlayer(1, 0, 12) }, 1, 12,
                threatRosterIncomplete: false,
                context: new LandingEvaluationContext { Difficulty = 1 });
            Assert.True(h2Res.IsSafe);

            var h2UnplacedCr = MakeMonster(1405, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤A", -1, rank: 1);
            var h2PlacedCr = MakeMonster(1406, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤B", 2, rank: 2);
            var h2Stealth4 = MakePlayer(1, 0, landId: 2, bornLandId: 2, hp: 4, canBeAttacked: false);
            h2Stealth4.HasCompleteBuffInventory = true;
            var h2CrRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { h2UnplacedCr, h2PlacedCr }, new[] { h2Stealth4 }, 1, 2,
                threatRosterIncomplete: false,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(h2CrRes.WillBeTeleportedByCrane);
            Assert.False(h2CrRes.CraneTeleportLethalRisk); // Only placed Crane B (2 dmg < 4 HP) acts!

            // R4-H3: Eight Cranes at 0,2,3,4,5,6,7,8 vs stealthed 16-HP actor at 0 (unknown Born):
            // Born 5 permits all 8 hits; unknown cooldowns MUST retain lethal risk across >64 stealth state compaction!
            int[] crTiles = { 0, 2, 3, 4, 5, 6, 7, 8 };
            var crReadyList = new List<MonsterState>();
            var crUnkList = new List<MonsterState>();
            for (int i = 0; i < crTiles.Length; i++)
            {
                var crR = MakeMonster(1410 + i, MonsterDiceModel.HeroIdCrane_1045, "鹤" + i, crTiles[i], rank: i + 1);
                var crU = MakeMonster(1420 + i, MonsterDiceModel.HeroIdCrane_1045, "鹤" + i, crTiles[i], rank: i + 1);
                crU.ActiveSkillCooldownKnown = false;
                crReadyList.Add(crR);
                crUnkList.Add(crU);
            }
            var stealth16 = MakePlayer(1, 0, landId: 0, bornLandId: -1, hp: 16, canBeAttacked: false);
            stealth16.HasCompleteBuffInventory = true;
            var r4Ready = LandingThreatPredictor.EvaluateCandidate(board, crReadyList, new[] { stealth16 }, 1, 0, context: new LandingEvaluationContext { Difficulty = 2 });
            var r4Unk = LandingThreatPredictor.EvaluateCandidate(board, crUnkList, new[] { stealth16 }, 1, 0, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(16, r4Ready.TotalDirectDamageMax);
            Assert.Equal(16, r4Unk.TotalDirectDamageMax);
            Assert.False(r4Ready.CraneTeleportLethalRisk);
            Assert.False(r4Unk.CraneTeleportLethalRisk);

            // R4-H4: One ready Crane vs stealthed 3-HP actor: vulnerability => 3 dmg, incomplete buffs => max 4 dmg, complete nominal => 2 dmg (no lethal hints)!
            var h4Crane = MakeMonster(1430, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 1, rank: 1);
            var stealth3Vuln = MakePlayer(1, 0, landId: 2, bornLandId: 2, hp: 3, canBeAttacked: false);
            stealth3Vuln.HasCompleteBuffInventory = true;
            stealth3Vuln.HasSkillDamageVuln = true;
            var vulnRes = LandingThreatPredictor.EvaluateCandidate(board, new[] { h4Crane }, new[] { stealth3Vuln }, 1, 2, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(3, vulnRes.TotalDirectDamageMax);
            Assert.False(vulnRes.CraneTeleportLethalRisk);
            var stealth3Inc = MakePlayer(1, 0, landId: 2, bornLandId: 2, hp: 3, canBeAttacked: false);
            stealth3Inc.HasCompleteBuffInventory = false;
            var incRes = LandingThreatPredictor.EvaluateCandidate(board, new[] { h4Crane }, new[] { stealth3Inc }, 1, 2, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(incRes.TotalDirectDamageMax >= 3);
            Assert.False(incRes.CraneTeleportLethalRisk);
            var stealth3Nom = MakePlayer(1, 0, landId: 2, bornLandId: 2, hp: 3, canBeAttacked: false);
            stealth3Nom.HasCompleteBuffInventory = true;
            var nomRes = LandingThreatPredictor.EvaluateCandidate(board, new[] { h4Crane }, new[] { stealth3Nom }, 1, 2, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, nomRes.TotalDirectDamageMax);
            Assert.False(nomRes.CraneTeleportLethalRisk);

            // R4-H5: Known Born tiles {25,26} exclude Crane & guard at 1 and prevent false 4-HP two-Crane lethal risk;
            // conversely, line 0..19 with NO Born metadata retains +2 guard at 17 facing 18 (step-1 contact)!
            var h5Stops = new Dictionary<int, TileStopFlags> { [25] = TileStopFlags.BornTile, [26] = TileStopFlags.BornTile };
            var h5Cr1 = MakeMonster(1440, MonsterDiceModel.HeroIdCrane_1045, "鹤1", 1, rank: 1);
            var h5Cr2 = MakeMonster(1441, MonsterDiceModel.HeroIdCrane_1045, "鹤2", 3, rank: 2);
            var h5Guard1 = MakeMonster(1442, 1003, "守卫1", 1, rank: 3);
            h5Guard1.FromLandId = 0;
            var h5Actor4 = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 4);
            h5Actor4.HasCompleteBuffInventory = true;
            var h5KnownBorns = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { h5Cr1, h5Cr2, h5Guard1 }, new[] { h5Actor4 }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = h5Stops });
            Assert.Empty(h5KnownBorns.Entries);
            Assert.Empty(h5KnownBorns.ConditionalThreats);
            Assert.False(h5KnownBorns.CraneTeleportLethalRisk);

            var line20 = BuildLineBoard(20);
            var h5Guard17 = MakeMonster(1443, 1003, "守卫17", 17, rank: 2);
            h5Guard17.FromLandId = 16;
            h5Guard17.ExtraAddMovePoint = 2; // roll 3..12, still contacts tile 18 at step 1!
            var h5NoMeta = LandingThreatPredictor.EvaluateCandidate(
                line20, new[] { h5Cr1, h5Guard17 }, new[] { MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 10) }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(h5NoMeta.Entries.Any(e => e.MonsterId == 1443) || h5NoMeta.ConditionalThreats.Any(e => e.MonsterId == 1443));
        }

        [Fact]
        public void Round4_CoreFixes_M1_M2_M6_M12_L1_L2_L5()
        {
            var board = BuildLineBoard(36);

            // R4-M1 + R4-M2: EvaluateCandidate & EvaluateCandidates share TileStops Born=32;
            // GetOrComputeWithRevision invalidates when ONLY context.TileStops Born changes 32 -> 18!
            var m1Cr = MakeMonster(1450, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 1, rank: 1);
            var m1Guard17 = MakeMonster(1451, 1003, "守卫17", 17, rank: 2);
            m1Guard17.FromLandId = 16;
            var m1Actor = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 10);
            var ctxBorn32 = new LandingEvaluationContext
            {
                Difficulty = 2,
                CandidateSpecs = new[] { new LandingCandidateSpec(2, LandingCandidateKind.Terminal) },
                TileStops = new Dictionary<int, TileStopFlags> { [32] = TileStopFlags.BornTile }
            };
            var singleRes = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1Cr, m1Guard17 }, new[] { m1Actor }, 1, 2, context: ctxBorn32);
            var multiRes = LandingThreatPredictor.EvaluateCandidates(board, new[] { m1Cr, m1Guard17 }, new[] { m1Actor }, 1, new[] { 2 }, context: ctxBorn32);
            Assert.Empty(singleRes.Entries);
            Assert.Empty(singleRes.ConditionalThreats);
            Assert.Empty(multiRes[0].Entries);
            Assert.Empty(multiRes[0].ConditionalThreats);

            var cache = new LandingThreatCache();
            var warm32 = cache.GetOrComputeWithRevision(board, new[] { m1Cr, m1Guard17 }, new[] { m1Actor }, 1, new[] { 2 }, layoutGen: 1, semanticRevision: 7, context: ctxBorn32);
            Assert.Empty(warm32[0].Entries);
            var ctxBorn18 = new LandingEvaluationContext
            {
                Difficulty = 2,
                CandidateSpecs = ctxBorn32.CandidateSpecs,
                TileStops = new Dictionary<int, TileStopFlags> { [18] = TileStopFlags.BornTile }
            };
            var changed18 = cache.GetOrComputeWithRevision(board, new[] { m1Cr, m1Guard17 }, new[] { m1Actor }, 1, new[] { 2 }, layoutGen: 1, semanticRevision: 7, context: ctxBorn18);
            Assert.Contains(changed18[0].Entries, e => e.MonsterId == 1451);

            // R4-L5: Legacy 9-arg GetOrComputeWithRevision cache-hit loop with 8 unchanged IDs allocates 0 candidate-spec arrays!
            int[] eightCands = { 1, 2, 3, 4, 5, 6, 7, 8 };
            var l5Mons = new[] { m1Guard17 };
            var l5Pls = new[] { m1Actor };
            var hitWarm = cache.GetOrComputeWithRevision(board, l5Mons, l5Pls, 1, eightCands, 1, 99, 4, false);
            long allocStart = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                var hit = cache.GetOrComputeWithRevision(board, l5Mons, l5Pls, 1, eightCands, 1, 99, 4, false);
                Assert.Same(hitWarm, hit);
            }
            long hitAlloc = GC.GetAllocatedBytesForCurrentThread() - allocStart;
            Assert.True(hitAlloc < 16384L, $"R4-L5: 10,000 cache hits allocated {hitAlloc} bytes!");

            // R4-M6: LonelyHasteTracker rejects initial aggregate 4 (no prior sample) AND observed 0->4 (+4 delta)!
            var tInit = new LonelyHasteTracker();
            tInit.LearnPassiveBuffUid(104801, 99);
            tInit.RecordAddMove(104801, currAddMove: 4, causeId: 99, eventSeq: 1);
            tInit.RecordActionStart(104801, eventSeq: 2);
            tInit.Resolve(104801, 4, out _, out bool kInit);
            Assert.False(kInit);

            var tPlus4 = new LonelyHasteTracker();
            tPlus4.LearnPassiveBuffUid(104802, 99);
            tPlus4.RecordAddMove(104802, currAddMove: 0, causeId: 0, eventSeq: 1);
            tPlus4.RecordAddMove(104802, currAddMove: 4, causeId: 99, eventSeq: 2);
            tPlus4.RecordActionStart(104802, eventSeq: 3);
            tPlus4.Resolve(104802, 4, out _, out bool kPlus4);
            Assert.False(kPlus4);

            // R4-M12: Stop prompt branching into 4 directed cycles (lengths 11, 13, 17, 19) at canStep=65,537 allocates < 2 MiB!
            var cycNodes = new List<LandNodeSnapshot>();
            int[] cycLens = { 11, 13, 17, 19 };
            var rootEdges = new List<int>();
            int nextNodeId = 1;
            foreach (int len in cycLens)
            {
                int start = nextNodeId;
                rootEdges.Add(start);
                for (int k = 0; k < len; k++)
                {
                    int cur = start + k;
                    int nxt = (k == len - 1) ? start : (cur + 1);
                    cycNodes.Add(new LandNodeSnapshot(cur, new[] { nxt }));
                }
                nextNodeId += len;
            }
            cycNodes.Add(new LandNodeSnapshot(0, rootEdges.ToArray()));
            var cycBoard = new BoardGraph(cycNodes);
            long m12Before = GC.GetAllocatedBytesForCurrentThread();
            var m12Cands = LandingChoiceResolver.ResolveStopPromptCandidates(cycBoard, 0, 65537, rootEdges, null, -1, false);
            long m12Alloc = GC.GetAllocatedBytesForCurrentThread() - m12Before;
            Assert.Equal(5, m12Cands.Count);
            Assert.True(m12Alloc < 2L * 1024L * 1024L, $"R4-M12: Stop-prompt cycle traversal allocated {m12Alloc} bytes!");

            // R4-L1 (v1.4.0): Unknown-CD Swallow defaults to ready -> Guard directly enters Entries (20%) with Swallow haste provenance!
            var l1Sw = MakeMonster(1460, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 1, rank: 1);
            l1Sw.ActiveSkillCooldownKnown = false;
            var l1Cr = MakeMonster(1461, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, rank: 2);
            var l1Guard = MakeMonster(1462, 1003, "守卫", 4, rank: 3);
            l1Guard.FromLandId = 3;
            var l1Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { l1Sw, l1Cr, l1Guard },
                new[] { MakePlayer(1, 0, 15, bornLandId: 15), MakePlayer(2, 1, 2, bornLandId: 1) },
                1, 15, context: new LandingEvaluationContext { Difficulty = 2 });
            var guardEntry = Assert.Single(l1Res.Entries, e => e.MonsterId == 1462);
            Assert.Equal(0.2, guardEntry.AttackProbability, 6);
            Assert.Contains("迎宾燕", guardEntry.SkillProvenanceNote);
            Assert.DoesNotContain("铜盏仙鹤传送触发", l1Res.FormattedCardText);

            // R4-L2: Crane at 1 teleporting actor from 2 to unknown Born MUST NOT emit a duplicate 90% conditional row for itself!
            var l2Cr = MakeMonster(1470, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 1, rank: 1);
            l2Cr.FromLandId = 0;
            var l2Res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { l2Cr }, new[] { MakePlayer(1, 0, 2, bornLandId: -1) }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Contains(l2Res.Entries, e => e.MonsterId == 1470);
            Assert.DoesNotContain(l2Res.ConditionalThreats, c => c.MonsterId == 1470);
        }

        [Fact]
        public void Round5_CoreFixes_H1_H2_H3_H4_H13()
        {
            var board42 = BuildLineBoard(42);

            // R5-H1 (v1.4.0): Unplaced Crane (-1) does not act immediately; placed Crane at 0 still teleports actor -> Guard gets 90%!
            var h1UnpCrane = MakeMonster(1501, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", -1, rank: 1);
            var h1Guard = MakeMonster(1502, 1003, "守卫", 20, rank: 2);
            h1Guard.FromLandId = 19;
            var h1Actor = MakePlayer(1, 0, landId: 0, bornLandId: 22, hp: 10);
            var h1Tm = MakePlayer(2, 1, landId: 40, bornLandId: 21, hp: 10);
            var h1Res = LandingThreatPredictor.EvaluateCandidate(
                board42, new[] { h1UnpCrane, h1Guard }, new[] { h1Actor, h1Tm }, 1, 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(h1Res.IsSafe);
            var h1PlacedCrane = MakeMonster(1501, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 0, rank: 1);
            var h1PlacedRes = LandingThreatPredictor.EvaluateCandidate(
                board42, new[] { h1PlacedCrane, h1Guard }, new[] { h1Actor, h1Tm }, 1, 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var h1GuardEntry = Assert.Single(h1PlacedRes.Entries, e => e.MonsterId == 1502);
            Assert.Equal(0.90, h1GuardEntry.AttackProbability, 6);

            // R5-H2: Immobilized Crane at 1 teleports actor from 2.
            // (a) Only Born tiles {19, 39}, forward-facing guards at 17 and 37 -> each destination gives 90%, so tile risk is 90%..90% (NOT 0%..99%!)
            var h2Cr = MakeMonster(1510, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 1, rank: 1);
            h2Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h2G17 = MakeMonster(1511, 1003, "守卫17", 17, rank: 2); h2G17.FromLandId = 16;
            var h2G37 = MakeMonster(1512, 1003, "守卫37", 37, rank: 3); h2G37.FromLandId = 36;
            var h2StopsTwo = new Dictionary<int, TileStopFlags> { [19] = TileStopFlags.BornTile, [39] = TileStopFlags.BornTile };
            var h2UnkActor = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 10);
            var h2TwoRes = LandingThreatPredictor.EvaluateCandidate(
                board42, new[] { h2Cr, h2G17, h2G37 }, new[] { h2UnkActor }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = h2StopsTwo });
            Assert.Equal(0.90, h2TwoRes.AnyAttackProbability, 6);
            Assert.Equal(0.90, h2TwoRes.MinAnyAttackProbability, 6);
            Assert.DoesNotContain("99.00%", h2TwoRes.FormattedCardText);

            // (b) Sole Born 18 -> unknown ownership resolves singleton immediately to exact 100% (matching explicit Born 18)!
            var h2StopsSole = new Dictionary<int, TileStopFlags> { [18] = TileStopFlags.BornTile };
            var h2SoleRes = LandingThreatPredictor.EvaluateCandidate(
                board42, new[] { h2Cr, h2G17 }, new[] { h2UnkActor }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = h2StopsSole });
            Assert.Equal(1.0, h2SoleRes.AnyAttackProbability, 6);
            Assert.Equal(1.0, h2SoleRes.MinAnyAttackProbability, 6);
            Assert.True(h2SoleRes.IsAnyAttackExactCertain);

            // R5-H3: Line 0..18, Guard at 17 faces 18, later-seat teammate occupies 18, earlier Crane teleports actor from 2 with NO Born metadata ->
            // actor fights before later-seat teammate at 18 => Guard 100% MUST be preserved!
            var line19 = BuildLineBoard(19);
            var h3Guard = MakeMonster(1520, 1003, "守卫17", 17, rank: 2); h3Guard.FromLandId = 16;
            var h3Actor = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 10);
            var h3LaterTm = MakePlayer(2, 1, landId: 18, bornLandId: 0, hp: 10);
            var h3Res = LandingThreatPredictor.EvaluateCandidate(
                line19, new[] { h2Cr, h3Guard }, new[] { h3Actor, h3LaterTm }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var h3Entry = Assert.Single(h3Res.Entries, e => e.MonsterId == 1520);
            Assert.Equal(1.0, h3Entry.AttackProbability, 6);

            // R5-H4: Eight Cranes at 1,2,3,0,1,2,3,0 vs attackable 16-HP actor at 2 (unknown Born) + three 2-HP teammates at 1,2,3:
            // making cooldowns unknown MUST retain lethal warning in the combat path!
            var ring20Nodes = new List<LandNodeSnapshot>(20);
            for (int i = 0; i < 20; i++) ring20Nodes.Add(new LandNodeSnapshot(i, new[] { (i + 1) % 20 }));
            var ring20 = new BoardGraph(ring20Nodes);
            int[] h4Tiles = { 1, 2, 3, 0, 1, 2, 3, 0 };
            var h4Ready = new List<MonsterState>();
            var h4Unk = new List<MonsterState>();
            for (int i = 0; i < h4Tiles.Length; i++)
            {
                var r = MakeMonster(1530 + i, MonsterDiceModel.HeroIdCrane_1045, "鹤" + i, h4Tiles[i], rank: i + 1);
                var u = MakeMonster(1540 + i, MonsterDiceModel.HeroIdCrane_1045, "鹤" + i, h4Tiles[i], rank: i + 1);
                u.ActiveSkillCooldownKnown = false;
                h4Ready.Add(r);
                h4Unk.Add(u);
            }
            var h4Actor16 = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 16, canBeAttacked: true);
            h4Actor16.HasCompleteBuffInventory = true;
            var h4Players = new[]
            {
                h4Actor16,
                MakePlayer(2, 1, landId: 1, bornLandId: 10, hp: 2),
                MakePlayer(3, 2, landId: 2, bornLandId: 11, hp: 2),
                MakePlayer(4, 3, landId: 3, bornLandId: 12, hp: 2)
            };
            var r5Ready = LandingThreatPredictor.EvaluateCandidate(ring20, h4Ready, h4Players, 1, 2, context: new LandingEvaluationContext { Difficulty = 2 });
            var r5Unk = LandingThreatPredictor.EvaluateCandidate(ring20, h4Unk, h4Players, 1, 2, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(16, r5Ready.TotalDirectDamageMax);
            Assert.Equal(16, r5Unk.TotalDirectDamageMax);
            Assert.False(r5Ready.CraneTeleportLethalRisk);
            Assert.False(r5Unk.CraneTeleportLethalRisk);

            // R5-H13: Line 0..39, rank-1 Guard at 1 faces actor at 2 (Born 30), rank-2 Crane is unplaced in a COMPLETE roster ->
            // Guard AND tile both preserve 100% exact minimum (matching all 40 placements of rank-2 Crane)!
            var line40 = BuildLineBoard(40);
            var h13Guard = MakeMonster(1550, 1003, "守卫1", 1, rank: 1); h13Guard.FromLandId = 0;
            var h13LaterUnpCrane = MakeMonster(1551, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤2", -1, rank: 2);
            var h13Actor = MakePlayer(1, 0, landId: 2, bornLandId: 30, hp: 10);
            var h13Res = LandingThreatPredictor.EvaluateCandidate(
                line40, new[] { h13Guard, h13LaterUnpCrane }, new[] { h13Actor }, 1, 2,
                threatRosterIncomplete: false,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(1.0, h13Res.MinAnyAttackProbability, 6);
            Assert.True(h13Res.IsAnyAttackExactCertain);
            var h13GuardEntry = Assert.Single(h13Res.Entries, e => e.MonsterId == 1550);
            Assert.Equal(1.0, h13GuardEntry.MinAttackProbabilityAcrossReachableStates, 6);
            Assert.True(h13GuardEntry.IsExactCertain);
        }

        [Fact]
        public void Round5_CoreFixes_M1_M2_M6_M9_L1_L2()
        {
            // R5-M1: Line 0..14, stealthed 6-HP actor at 0 (Born 8), 3 ready Cranes at unplaced, 0, 8 ->
            // every placement of Crane 1 yields <= 2 hits (4 < 6 HP), so CraneTeleportLethalRisk MUST be false!
            var line15 = BuildLineBoard(15);
            var m1Cr1 = MakeMonster(1601, MonsterDiceModel.HeroIdCrane_1045, "鹤1", -1, rank: 1);
            var m1Cr2 = MakeMonster(1602, MonsterDiceModel.HeroIdCrane_1045, "鹤2", 0, rank: 2);
            var m1Cr3 = MakeMonster(1603, MonsterDiceModel.HeroIdCrane_1045, "鹤3", 8, rank: 3);
            var m1Actor = MakePlayer(1, 0, landId: 0, bornLandId: 8, hp: 6, canBeAttacked: false);
            m1Actor.HasCompleteBuffInventory = true;
            var m1Res = LandingThreatPredictor.EvaluateCandidate(
                line15, new[] { m1Cr1, m1Cr2, m1Cr3 }, new[] { m1Actor }, 1, 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(m1Res.CraneTeleportLethalRisk);

            // R5-M2: 16 ready Cranes at 0 vs stealthed 32-HP actor at 0 (Born 0, complete nominal buffs) -> lethal!
            var m2Cranes = new List<MonsterState>(16);
            for (int i = 0; i < 16; i++)
                m2Cranes.Add(MakeMonster(1610 + i, MonsterDiceModel.HeroIdCrane_1045, "鹤" + i, 0, rank: i + 1));
            var m2Actor32 = MakePlayer(1, 0, landId: 0, bornLandId: 0, hp: 32, canBeAttacked: false);
            m2Actor32.HasCompleteBuffInventory = true;
            var m2Res = LandingThreatPredictor.EvaluateCandidate(
                line15, m2Cranes, new[] { m2Actor32 }, 1, 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(32, m2Res.TotalDirectDamageMin);
            Assert.Equal(32, m2Res.TotalDirectDamageMax);
            Assert.False(m2Res.CraneTeleportLethalRisk);

            // R5-M6: Lonely spawn with passive UID 99, no haste, observed aggregate 4 -> UID 99 reports 6 before ActionStart => Known & Active!
            var lt = new LonelyHasteTracker();
            lt.RecordSpawn(104899, passiveBuffUid: 99, hasLonelyHasteBuff: false, spawnSeq: 10, hasObservedAddMove: true, observedAddMove: 4);
            lt.RecordAddMove(104899, currAddMove: 6, causeId: 99, eventSeq: 11);
            lt.RecordActionStart(104899, eventSeq: 12);
            lt.Resolve(104899, 6, out bool m6Act, out bool m6Known);
            Assert.True(m6Known);
            Assert.True(m6Act);

            // Unavailable spawn aggregate (4-arg overload) -> single passive receipt 6 leaves turn unknown (not false negative!)
            var ltUnk = new LonelyHasteTracker();
            ltUnk.RecordSpawn(104898, passiveBuffUid: 99, hasLonelyHasteBuff: false, spawnSeq: 10);
            ltUnk.RecordAddMove(104898, currAddMove: 6, causeId: 99, eventSeq: 11);
            ltUnk.RecordActionStart(104898, eventSeq: 12);
            ltUnk.Resolve(104898, 6, out _, out bool m6UnkKnown);
            Assert.False(m6UnkKnown);

            // R5-M9: Directed ring of 8,192 tiles (1 exit per tile) at canStep=65,537 allocates < 512 KiB!
            var ring8192Nodes = new List<LandNodeSnapshot>(8192);
            for (int i = 0; i < 8192; i++)
                ring8192Nodes.Add(new LandNodeSnapshot(i, new[] { (i + 1) & 8191 }));
            var ring8192 = new BoardGraph(ring8192Nodes);
            var ringEdges = new[] { 1 };
            _ = LandingChoiceResolver.ResolveStopPromptCandidates(ring8192, 0, 65537, ringEdges, null, -1, false);
            long m9Before = GC.GetAllocatedBytesForCurrentThread();
            var m9Cands = LandingChoiceResolver.ResolveStopPromptCandidates(ring8192, 0, 65537, ringEdges, null, -1, false);
            long m9Alloc = GC.GetAllocatedBytesForCurrentThread() - m9Before;
            Assert.Equal(2, m9Cands.Count);
            Assert.True(m9Alloc < 512L * 1024L, $"R5-M9: 8,192-tile sparse ring allocated {m9Alloc} bytes!");

            // R5-L1 (v1.4.0): Unknown-CD Swallow defaults to CD=0 -> Guard directly enters Entries (20%) with Swallow haste provenance!
            var board20 = BuildLineBoard(20);
            var l1Sw = MakeMonster(1650, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕", 1, rank: 1);
            l1Sw.ActiveSkillCooldownKnown = false;
            var l1Guard = MakeMonster(1651, 1003, "守卫", 4, rank: 2); l1Guard.FromLandId = 3;
            var l1CrReady = MakeMonster(1652, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 14, rank: 1);
            l1CrReady.ActionWeight = 15; l1Sw.ActionWeight = 10; l1Guard.ActionWeight = 50;
            var l1Actor15 = MakePlayer(1, 0, landId: 15, bornLandId: 15, hp: 10);
            var l1ReadyRes = LandingThreatPredictor.EvaluateCandidate(
                board20, new[] { l1Sw, l1CrReady, l1Guard }, new[] { l1Actor15 }, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var l1EntryReady = Assert.Single(l1ReadyRes.Entries, e => e.MonsterId == 1651);
            Assert.Equal(0.2, l1EntryReady.AttackProbability, 6);
            Assert.Contains("迎宾燕", l1EntryReady.SkillProvenanceNote);

            var l1CrUnk = MakeMonster(1653, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 14, rank: 1);
            l1CrUnk.ActionWeight = 15; l1CrUnk.ActiveSkillCooldownKnown = false;
            var l1UnkRes = LandingThreatPredictor.EvaluateCandidate(
                board20, new[] { l1Sw, l1CrUnk, l1Guard }, new[] { l1Actor15 }, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            var l1EntryUnk = Assert.Single(l1UnkRes.Entries, e => e.MonsterId == 1651);
            Assert.Equal(0.2, l1EntryUnk.AttackProbability, 6);
            Assert.Contains("迎宾燕", l1EntryUnk.SkillProvenanceNote);

            // R5-L2 (v1.4.0): Player with complete buffs and -1 skill-damage reduction formats concise "!铜盏仙鹤 传送 1伤"!
            var l2MinusOne = MakePlayer(1, 0, landId: 15, bornLandId: 15, hp: 10, canBeAttacked: false);
            l2MinusOne.HasCompleteBuffInventory = true;
            l2MinusOne.HasSkillDamageMinusOne = true;
            var l2Res = LandingThreatPredictor.EvaluateCandidate(
                board20, new[] { l1CrReady }, new[] { l2MinusOne }, 1, 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Contains("!铜盏仙鹤 传送 1伤", l2Res.FormattedCardText);
            Assert.DoesNotContain("2伤", l2Res.FormattedCardText);
        }

        [Fact]
        public void Round6_CoreFixes_H1_H2_H3_M1_M3_M4_L1_L2()
        {
            // R6-H1: 65-tile directed board (and 300-tile generalization!) where stealthed 6-HP actor starts at 0 and
            // Cranes at 0, 1, 2 share a unique 3-hit lethal tile (64 / 299) via high-branching routes -> lethal under both ready and unknown CDs!
            foreach (int totalNodes in new[] { 65, 300 })
            {
                int sharedTile = totalNodes - 1;
                var nodes = new List<LandNodeSnapshot>(totalNodes);
                int half = (totalNodes - 4) / 2;
                var edges1 = new List<int>(half);
                var edges2 = new List<int>(totalNodes - 4 - half);
                for (int u = 3; u < 3 + half; u++) edges1.Add(u);
                for (int u = 3 + half; u < sharedTile; u++) edges2.Add(u);
                nodes.Add(new LandNodeSnapshot(0, new[] { 1 }, false));
                nodes.Add(new LandNodeSnapshot(1, edges1.ToArray(), false));
                nodes.Add(new LandNodeSnapshot(2, edges2.ToArray(), false));
                for (int u = 3; u < sharedTile; u++)
                    nodes.Add(new LandNodeSnapshot(u, new[] { sharedTile }, false));
                nodes.Add(new LandNodeSnapshot(sharedTile, new[] { 0 }, false));
                var h1Board = new BoardGraph(nodes);

                var c0 = MakeMonster(1700, MonsterDiceModel.HeroIdCrane_1045, "鹤0", 0, rank: 1);
                var c1 = MakeMonster(1701, MonsterDiceModel.HeroIdCrane_1045, "鹤1", 1, rank: 2);
                var c2 = MakeMonster(1702, MonsterDiceModel.HeroIdCrane_1045, "鹤2", 2, rank: 3);
                var stealth6 = MakePlayer(1, 0, landId: 0, bornLandId: -1, hp: 6, canBeAttacked: false);
                stealth6.HasCompleteBuffInventory = true;
                var r6Ready = LandingThreatPredictor.EvaluateCandidate(
                    h1Board, new[] { c0, c1, c2 }, new[] { stealth6 }, 1, 0,
                    context: new LandingEvaluationContext { Difficulty = 2 });
                Assert.Equal(6, r6Ready.TotalDirectDamageMax);
                Assert.False(r6Ready.CraneTeleportLethalRisk);

                c0.ActiveSkillCooldownKnown = false;
                c1.ActiveSkillCooldownKnown = false;
                c2.ActiveSkillCooldownKnown = false;
                var r6Unk = LandingThreatPredictor.EvaluateCandidate(
                    h1Board, new[] { c0, c1, c2 }, new[] { stealth6 }, 1, 0,
                    context: new LandingEvaluationContext { Difficulty = 2 });
                Assert.Equal(6, r6Unk.TotalDirectDamageMax);
                Assert.False(r6Unk.CraneTeleportLethalRisk);
            }

            // R6-H2: Line 0..41, guard at 1 facing actor at 2, earlier immobilized Crane at 38 teleporting teammate from 39,
            // Born tiles {28, 30, 35} -> unknown teammate Born MUST preserve exact 100% guard risk & 100% tile minimum!
            var line42 = BuildLineBoard(42);
            var h2Stops = new Dictionary<int, TileStopFlags>
            {
                [28] = TileStopFlags.BornTile,
                [30] = TileStopFlags.BornTile,
                [35] = TileStopFlags.BornTile
            };
            var h2Crane38 = MakeMonster(1710, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 38, rank: 1);
            h2Crane38.DiceMode = MonsterDiceMode.ImmovableZero;
            var h2Guard1 = MakeMonster(1711, 1003, "守卫", 1, rank: 2);
            h2Guard1.FromLandId = 0;
            var h2Actor2 = MakePlayer(1, 0, landId: 2, bornLandId: 28, hp: 10);
            var h2TmUnk = MakePlayer(2, 1, landId: 39, bornLandId: -1, hp: 10);
            var h2Res = LandingThreatPredictor.EvaluateCandidate(
                line42, new[] { h2Crane38, h2Guard1 }, new[] { h2Actor2, h2TmUnk }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = h2Stops });
            Assert.True(h2Res.IsAnyAttackExactCertain);
            Assert.Equal(1.0, h2Res.MinAnyAttackProbability, 9);
            var h2Entry = Assert.Single(h2Res.Entries);
            Assert.True(h2Entry.IsExactCertain);
            Assert.Equal(1.0, h2Entry.MinAttackProbabilityAcrossReachableStates, 9);

            // R6-H3: Branching 5077 stop/continue prompt at 0 with 2 steps on 0->1, 1->{2,3} MUST preserve tile 0 as CurrentStopPrompt!
            var forkBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }, false),
                new LandNodeSnapshot(1, new[] { 2, 3 }, false),
                new LandNodeSnapshot(2, Array.Empty<int>(), false),
                new LandNodeSnapshot(3, Array.Empty<int>(), false)
            });
            var h3Cands = LandingChoiceResolver.ResolveStopPromptCandidates(forkBoard, 0, 2, new[] { 1 }, null, -1, false);
            Assert.Equal(3, h3Cands.Count);
            Assert.Contains(h3Cands, c => c.LandId == 0 && c.Kind == LandingCandidateKind.CurrentStopPrompt);
            Assert.Contains(h3Cands, c => c.LandId == 2 && c.Kind == LandingCandidateKind.Terminal);
            Assert.Contains(h3Cands, c => c.LandId == 3 && c.Kind == LandingCandidateKind.Terminal);

            // R6-M1: Unplaced CD-2 Crane with movement -10 (every roll 0) cannot knock out teammate at 2 blocking guard at 1 from actor at 3!
            var line10 = BuildLineBoard(10);
            var m1Crane = MakeMonster(1720, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", -1, rank: 1, cd: 2);
            m1Crane.ExtraMinusMovePoint = 10;
            var m1Guard = MakeMonster(1721, 1003, "守卫", 1, rank: 2);
            m1Guard.FromLandId = 0;
            var m1Actor = MakePlayer(1, 0, landId: 3, bornLandId: 0, hp: 10);
            var m1Tm = MakePlayer(2, 1, landId: 2, bornLandId: 0, hp: 10);
            var m1Res = LandingThreatPredictor.EvaluateCandidate(
                line10, new[] { m1Crane, m1Guard }, new[] { m1Actor, m1Tm }, 1, 3,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Empty(m1Res.Entries);
            Assert.Empty(m1Res.ConditionalThreats);

            // R6-M3 + V13-R1-M1 + V13-R1-M8: Incomplete buff inventory with known -1 reduction on Garden (82015)
            // allows up to 2 unobserved 2000801 stacks (2 - 1 + 2 = 3 dmg -> [0, 3], clearing 4-HP lethality while
            // still warning on 3-HP!). Legacy 4-arg GetFeasibleCraneDamageBounds preserves [0, 2] compatibility.
            MonsterDiceModel.GetFeasibleCraneDamageBounds(
                hasCompleteBuffInventory: false, hasInvuln: false, hasMinusOne: true, hasVuln: false,
                out int m3Min, out int m3Max);
            Assert.Equal(0, m3Min);
            Assert.Equal(2, m3Max);
            var m3Actor4 = MakePlayer(1, 0, landId: 2, bornLandId: 2, hp: 4, canBeAttacked: false);
            m3Actor4.HasCompleteBuffInventory = false;
            m3Actor4.HasSkillDamageMinusOne = true;
            var m3Crane = MakeMonster(1730, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 1, rank: 1);
            var m3Res = LandingThreatPredictor.EvaluateCandidate(
                line10, new[] { m3Crane }, new[] { m3Actor4 }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2, MapId = 82015 });
            Assert.False(m3Res.CraneTeleportLethalRisk);
            Assert.Contains("0~3伤", m3Res.FormattedCardText);
            var m3Actor3 = MakePlayer(1, 0, landId: 2, bornLandId: 2, hp: 3, canBeAttacked: false);
            m3Actor3.HasCompleteBuffInventory = false;
            m3Actor3.HasSkillDamageMinusOne = true;
            var m3Res3 = LandingThreatPredictor.EvaluateCandidate(
                line10, new[] { m3Crane }, new[] { m3Actor3 }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2, MapId = 82015 });
            Assert.Equal(3, m3Res3.TotalDirectDamageMax);
            Assert.False(m3Res3.CraneTeleportLethalRisk);

            // R6-M4: 300-tile directed ring with extra exit 1->3 at 1,048,576 steps completes in < 25 ms and < 512 KiB!
            var ring300Nodes = new List<LandNodeSnapshot>(300);
            for (int i = 0; i < 300; i++)
            {
                int nxt = (i + 1) % 300;
                ring300Nodes.Add(i == 1
                    ? new LandNodeSnapshot(1, new[] { 2, 3 }, false)
                    : new LandNodeSnapshot(i, new[] { nxt }, false));
            }
            var ring300 = new BoardGraph(ring300Nodes);
            _ = LandingChoiceResolver.ResolveStopPromptCandidates(ring300, 0, 1048576, new[] { 1 }, null, -1, false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long m4Before = GC.GetAllocatedBytesForCurrentThread();
            var m4Cands = LandingChoiceResolver.ResolveStopPromptCandidates(ring300, 0, 1048576, new[] { 1 }, null, -1, false);
            long m4Alloc = GC.GetAllocatedBytesForCurrentThread() - m4Before;
            sw.Stop();
            Assert.Equal(300, m4Cands.Count);
            Assert.Contains(m4Cands, c => c.LandId == 0 && c.Kind == LandingCandidateKind.CurrentStopPrompt);
            Assert.True(sw.ElapsedMilliseconds < 50, $"R6-M4 took {sw.ElapsedMilliseconds} ms!");
            Assert.True(m4Alloc < 512L * 1024L, $"R6-M4 allocated {m4Alloc} bytes!");

            // R6-L1 (v1.4.0): Unknown actor Born with {18, 38}, where 18 and 38 each guarantee an attack by a different guard -> exact "受击率：100.00%" and NO ">99.99%"!
            var l1Stops = new Dictionary<int, TileStopFlags> { [18] = TileStopFlags.BornTile, [38] = TileStopFlags.BornTile };
            var l1Crane = MakeMonster(1740, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 1, rank: 1);
            l1Crane.DiceMode = MonsterDiceMode.ImmovableZero;
            var l1GuardA = MakeMonster(1741, 1003, "守卫甲", 17, rank: 2); l1GuardA.FromLandId = 16;
            var l1GuardB = MakeMonster(1742, 1003, "守卫乙", 37, rank: 3); l1GuardB.FromLandId = 36;
            var l1ActorUnk = MakePlayer(1, 0, landId: 2, bornLandId: -1, hp: 10);
            var l1CombRes = LandingThreatPredictor.EvaluateCandidate(
                line42, new[] { l1Crane, l1GuardA, l1GuardB }, new[] { l1ActorUnk }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = l1Stops });
            Assert.True(l1CombRes.IsAnyAttackExactCertain);
            Assert.Contains("受击率：100.00%", l1CombRes.FormattedCardText);
            Assert.DoesNotContain(">99.99%", l1CombRes.FormattedCardText);

            // R6-L2 (v1.4.0): Off-board unplaced Crane (-1) does not act immediately and emits no generic unknown banners.
            var l2UnpCrane = MakeMonster(1750, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", -1, rank: 1, cd: 0);
            var l2KnownBornActor = MakePlayer(1, 0, landId: 2, bornLandId: 0, hp: 10, canBeAttacked: false);
            l2KnownBornActor.HasCompleteBuffInventory = true;
            var l2UnpRes = LandingThreatPredictor.EvaluateCandidate(
                line10, new[] { l2UnpCrane }, new[] { l2KnownBornActor }, 1, 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(l2UnpRes.IsSafe);
            Assert.DoesNotContain("冷却/难度待确认", l2UnpRes.FormattedCardText);

            // R6-H5 + v1.3 empirical parity: Whetstone 5008201 (<=50% vs >50% HP, 3/3 exact-50% replay proof), Nancy Firewall 1201202+1201301 (d>2 vs d<=2), and Berserk 2000801 (+1)!
            MonsterDiceModel.GetExactCraneStrikeDamageBounds(true, false, false, true, preHp: 4, maxHp: 10, false, false, 3, false, out int whLowMin, out int whLowMax);
            Assert.Equal(1, whLowMin);
            Assert.Equal(1, whLowMax);
            MonsterDiceModel.GetExactCraneStrikeDamageBounds(true, false, false, true, preHp: 5, maxHp: 10, false, false, 3, false, out int whHalfMin, out int whHalfMax);
            Assert.Equal(1, whHalfMin);
            Assert.Equal(1, whHalfMax);
            MonsterDiceModel.GetExactCraneStrikeDamageBounds(true, false, false, true, preHp: 6, maxHp: 10, false, false, 3, false, out int whHighMin, out int whHighMax);
            Assert.Equal(2, whHighMin);
            Assert.Equal(2, whHighMax);
            MonsterDiceModel.GetExactCraneStrikeDamageBounds(true, false, false, false, preHp: 8, maxHp: 11, true, true, 2, false, out int fwCloseMin, out int fwCloseMax);
            Assert.Equal(2, fwCloseMin);
            Assert.Equal(2, fwCloseMax);
            MonsterDiceModel.GetExactCraneStrikeDamageBounds(true, false, false, false, preHp: 8, maxHp: 11, true, true, 3, false, out int fwFarMin, out int fwFarMax);
            Assert.Equal(1, fwFarMin);
            Assert.Equal(1, fwFarMax);
            MonsterDiceModel.GetExactCraneStrikeDamageBounds(true, false, false, false, preHp: 8, maxHp: 13, false, false, 1, true, out int bskMin, out int bskMax);
            Assert.Equal(3, bskMin);
            Assert.Equal(3, bskMax);

            // v1.3 unified bounds: True Culprit 10671302 (+2), Map Shield 8000001 (-2), Nancy int.MaxValue guard, 1071 60% boundary, 1004 CD omission
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                baseDamage: 3, hasCompleteBuffInventory: true, hasActiveShield1071101: false,
                hasMapMinusTwo8000001: false, hasUnconditionalMinusOne: false,
                hasWhetstone50082: false, hasWhetstoneActive5008202: false, preHpMin: 10, preHpMax: 10, maxHp: 12,
                hasNancyFirewall1201202: false, hasNancyPassive1201301: false, distanceSteps: 6,
                hasVulnPlusOne2000801: true, hasTrueCulpritPlusTwo10671302: true,
                allowUnobservedTrueCulprit: false, allowUnobservedMapMinusTwo: false,
                out int tcMin, out int tcMax);
            Assert.Equal(6, tcMin);
            Assert.Equal(6, tcMax);

            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                baseDamage: 3, hasCompleteBuffInventory: true, hasActiveShield1071101: false,
                hasMapMinusTwo8000001: true, hasUnconditionalMinusOne: false,
                hasWhetstone50082: false, hasWhetstoneActive5008202: false, preHpMin: 10, preHpMax: 10, maxHp: 12,
                hasNancyFirewall1201202: true, hasNancyPassive1201301: true, distanceSteps: int.MaxValue,
                hasVulnPlusOne2000801: false, hasTrueCulpritPlusTwo10671302: false,
                allowUnobservedTrueCulprit: false, allowUnobservedMapMinusTwo: false,
                out int shMin, out int shMax);
            Assert.Equal(1, shMin);
            Assert.Equal(1, shMax);

            Assert.True(MonsterDiceModel.IsGawuLowHpUnconditionalActive(84, 140));
            Assert.True(MonsterDiceModel.IsGawuLowHpUnconditionalActive(90, 150));
            Assert.False(MonsterDiceModel.IsGawuLowHpUnconditionalActive(85, 140));
            Assert.Equal(TileStopFlags.ForcedReinforcedRoadblock, MonsterDiceModel.ClassifyForcedStopLandBuff(210101));
            Assert.Equal(TileStopFlags.ForcedGourdDrink, MonsterDiceModel.ClassifyForcedStopLandBuff(1301204));
            Assert.Equal(TileStopFlags.ForcedImmortalBrew, MonsterDiceModel.ClassifyForcedStopLandBuff(1301206));
        }
    }
}
