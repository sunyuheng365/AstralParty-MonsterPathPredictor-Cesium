using System;
using System.Collections.Generic;
using System.Drawing;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.OverlayPreview
{
    internal sealed class Scenario
    {
        public string Id;
        public string Title;
        public string Note;
        public int ViewW;
        public int ViewH;
        public int TileCount;
        public readonly Dictionary<int, PointF> TileScreen = new Dictionary<int, PointF>();
        public readonly List<LandingTileThreatSummary> Summaries = new List<LandingTileThreatSummary>();
        public readonly List<(int LandId, string Label, Color Color)> Tokens = new List<(int, string, Color)>();
        public IReadOnlyDictionary<int, int> LandTypes;
        public readonly List<LayoutRect> ReservedControls = new List<LayoutRect>();
        public bool IncludeTouchEntryButton;
    }

    /// <summary>Builds the four reference scenes from REAL Core evaluations (no hand-written card strings).</summary>
    internal static class Scenarios
    {
        private static readonly Color MonsterTok = Color.FromArgb(235, 255, 120, 100);
        private static readonly Color PlayerTok = Color.FromArgb(235, 110, 200, 255);

        public static BoardGraph LineBoard(int count)
        {
            var nodes = new LandNodeSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                var nb = new List<int>(2);
                if (i > 0) nb.Add(i - 1);
                if (i + 1 < count) nb.Add(i + 1);
                nodes[i] = new LandNodeSnapshot(i, nb.ToArray());
            }
            return new BoardGraph(nodes);
        }

        public static TrackedPlayer Player(long id, int slot, int landId, int hp = 10, int maxHp = 10)
        {
            return new TrackedPlayer
            {
                PlayerId = id, Slot = slot, Name = "P" + (slot + 1), LandId = landId, BornLandId = 0,
                Hp = hp, MaxHp = maxHp, HasHp = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true,
                CanBeAttacked = true, HasCompleteBuffInventory = true, HasModityNum = true
            };
        }

        public static MonsterState Chaser(long id, string name, int landId, int fromLandId, int weight, int seq)
        {
            return new MonsterState
            {
                MonsterId = id, HeroId = 1002, Name = name, DisplayName = name, CurrentLandId = landId, FromLandId = fromLandId,
                Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10,
                ActionWeight = weight, ActionOrderRank = seq, SpawnSequence = seq
            };
        }

        public static MonsterState Skill(long id, int heroId, string name, int landId, int weight, int cdRem, bool cdKnown, int seq)
        {
            return new MonsterState
            {
                MonsterId = id, HeroId = heroId, Name = name, DisplayName = name, ActionWeight = weight, ActionOrderRank = seq,
                SpawnSequence = seq, CurrentLandId = landId, FromLandId = -1, Hp = 100, MaxHp = 100, HasHp = true,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActiveSkillCooldownRemaining = cdRem, ActiveSkillCooldownKnown = cdKnown, HasCompleteBuffInventory = true
            };
        }

        /// <summary>Serpentine on-screen board: rows of <paramref name="perRow"/> tiles.</summary>
        private static void LayoutSerpentine(Scenario sc, int perRow, float x0, float y0, float dx, float dy)
        {
            for (int i = 0; i < sc.TileCount; i++)
            {
                int row = i / perRow;
                int col = i % perRow;
                if ((row & 1) == 1) col = perRow - 1 - col;
                sc.TileScreen[i] = new PointF(x0 + col * dx + (row & 1) * dx * 0.18f, y0 + row * dy);
            }
        }

        private static LandingTileThreatSummary Eval(
            BoardGraph board, IReadOnlyList<MonsterState> monsters, IReadOnlyList<TrackedPlayer> players, long actorId,
            int land, LandingCandidateKind kind, IReadOnlyDictionary<int, int> landTypes, bool teammate = false, string label = null)
        {
            var ctx = new LandingEvaluationContext
            {
                Difficulty = 4,
                TileLandTypes = landTypes,
                IsTeammateActor = teammate,
                ActorDisplayLabel = label,
                CandidateSpecs = new[] { new LandingCandidateSpec(land, kind) }
            };
            return LandingThreatPredictor.EvaluateCandidate(board, monsters, players, actorId, candidateLandId: land, context: ctx);
        }

        public static List<Scenario> BuildAll()
        {
            return new List<Scenario> { Normal(), Danger(), NarrowDense(), SameTile(), TinyDanger() };
        }

        // S5 极窄降级：480×300，危险落点（传送/多段直伤/传送门/天降横祸）+ 安全落点。
        private static Scenario TinyDanger()
        {
            var sc = new Scenario { Id = "S5-tiny-danger", Title = "极窄降级：480×300，6 个落点含传送/直伤/传送门", ViewW = 480, ViewH = 300, TileCount = 25 };
            sc.Note = "P1 HP 6/10；与 S2 同怪物配置，另加 #7、#22 两个落点";
            LayoutSerpentine(sc, 9, 40f, 60f, 50f, 88f);
            var board = LineBoard(sc.TileCount);
            var landTypes = new Dictionary<int, int>
            {
                [2] = LandingEvaluationContext.LandTypePortal,
                [10] = LandingEvaluationContext.LandTypePortal,
                [18] = LandingEvaluationContext.LandTypePortal,
                [24] = LandingEvaluationContext.LandTypePortal,
                [17] = LandingEvaluationContext.LandTypeBloodLoss
            };
            sc.LandTypes = landTypes;
            var p1 = Player(1, 0, 3, hp: 6, maxHp: 10);
            p1.BornLandId = 1;
            var players = new[] { p1 };
            var monsters = new MonsterState[]
            {
                Skill(103, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, 10, -1, false, 1),
                Skill(104, MonsterDiceModel.HeroIdPirateBoss_1004, "海盗王嘎呜", 20, 20, 0, true, 2),
                Skill(106, MonsterDiceModel.HeroIdCollectorBear_1073, "收集熊", 10, 15, 0, true, 3),
                Chaser(107, "深渊熔岩巨像·守卫长", 9, 8, 30, 4),
                Chaser(108, "幽影双刃刺客", 21, 22, 25, 5)
            };
            foreach (int land in new[] { 5, 13, 2, 17, 7, 22 })
                sc.Summaries.Add(Eval(board, monsters, players, 1, land, LandingCandidateKind.Terminal, landTypes));
            sc.Tokens.Add((3, "P1", PlayerTok));
            return sc;
        }

        // S1 普通：三个落点（安全 / 单怪追击 / 双怪追击 + 保障点）。
        private static Scenario Normal()
        {
            var sc = new Scenario { Id = "S1-normal", Title = "普通：3 个落点 + 1 个保障点", ViewW = 1280, ViewH = 720, TileCount = 25 };
            sc.Note = "P1 掷骰后：#5 单怪追击、#9 双怪追击、#12 保障点、#21 安全";
            LayoutSerpentine(sc, 9, 150f, 150f, 120f, 170f);
            var board = LineBoard(sc.TileCount);
            var p1 = Player(1, 0, 3);
            var p2 = Player(2, 1, 23);
            var players = new[] { p1, p2 };
            var gA = Chaser(101, "守卫A", 1, 0, 10, 1);
            var gB = Chaser(102, "巡逻蝙蝠", 16, 17, 20, 2);
            var monsters = new[] { gA, gB };
            sc.Summaries.Add(Eval(board, monsters, players, 1, 5, LandingCandidateKind.Terminal, null));
            sc.Summaries.Add(Eval(board, monsters, players, 1, 9, LandingCandidateKind.Terminal, null));
            sc.Summaries.Add(Eval(board, monsters, players, 1, 12, LandingCandidateKind.OptionalFillingStation, null));
            sc.Summaries.Add(Eval(board, monsters, players, 1, 21, LandingCandidateKind.Terminal, null));
            sc.Tokens.Add((3, "P1", PlayerTok));
            sc.Tokens.Add((23, "P2", PlayerTok));
            sc.Tokens.Add((1, "守卫A", MonsterTok));
            sc.Tokens.Add((16, "巡逻蝙蝠", MonsterTok));
            return sc;
        }

        // S2 危险：仙鹤传送 + 海盗直伤 + 两只长名追击怪（连续伤害、致死）；传送门落点；天降横祸落点。
        private static Scenario Danger()
        {
            var sc = new Scenario { Id = "S2-danger", Title = "危险：传送 + 多段直伤 + 长名追击 + 传送门 + 天降横祸", ViewW = 1280, ViewH = 720, TileCount = 25 };
            sc.Note = "P1 HP 6/10；#5 仙鹤传送+海盗；#13 两只长名追击+海盗；#2 传送门（四口均分）；#17 天降横祸";
            LayoutSerpentine(sc, 9, 150f, 150f, 120f, 170f);
            var board = LineBoard(sc.TileCount);
            var landTypes = new Dictionary<int, int>
            {
                [2] = LandingEvaluationContext.LandTypePortal,
                [10] = LandingEvaluationContext.LandTypePortal,
                [18] = LandingEvaluationContext.LandTypePortal,
                [24] = LandingEvaluationContext.LandTypePortal,
                [17] = LandingEvaluationContext.LandTypeBloodLoss
            };
            sc.LandTypes = landTypes;
            var p1 = Player(1, 0, 3, hp: 6, maxHp: 10);
            p1.BornLandId = 1;
            var players = new[] { p1 };
            var crane = Skill(103, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, 10, -1, false, 1);
            var pirate = Skill(104, MonsterDiceModel.HeroIdPirateBoss_1004, "海盗王嘎呜", 20, 20, 0, true, 2);
            var bear = Skill(106, MonsterDiceModel.HeroIdCollectorBear_1073, "收集熊", 10, 15, 0, true, 3);
            var lava = Chaser(107, "深渊熔岩巨像·守卫长", 9, 8, 30, 4);
            var blade = Chaser(108, "幽影双刃刺客", 21, 22, 25, 5);
            var monsters = new MonsterState[] { crane, pirate, bear, lava, blade };
            sc.Summaries.Add(Eval(board, monsters, players, 1, 5, LandingCandidateKind.Terminal, landTypes));
            sc.Summaries.Add(Eval(board, monsters, players, 1, 13, LandingCandidateKind.Terminal, landTypes));
            sc.Summaries.Add(Eval(board, monsters, players, 1, 2, LandingCandidateKind.Terminal, landTypes));
            sc.Summaries.Add(Eval(board, monsters, players, 1, 17, LandingCandidateKind.Terminal, landTypes));
            sc.Tokens.Add((3, "P1", PlayerTok));
            sc.Tokens.Add((4, "铜盏仙鹤", MonsterTok));
            sc.Tokens.Add((20, "海盗王嘎呜", MonsterTok));
            sc.Tokens.Add((10, "收集熊", MonsterTok));
            sc.Tokens.Add((9, "熔岩巨像", MonsterTok));
            sc.Tokens.Add((21, "双刃刺客", MonsterTok));
            return sc;
        }

        // S3 窄屏密集：720×405，队友 P2 移动，8 个落点（安全与风险混合）。
        private static Scenario NarrowDense()
        {
            var sc = new Scenario { Id = "S3-narrow-dense", Title = "窄屏密集：720×405，队友 P2 移动 8 个落点", ViewW = 720, ViewH = 405, TileCount = 30 };
            sc.Note = "队友 P2 的 8 个可选落点；#11 保障点";
            LayoutSerpentine(sc, 10, 70f, 70f, 62f, 92f);
            var board = LineBoard(sc.TileCount);
            var p1 = Player(1, 0, 2);
            var p2 = Player(2, 1, 9);
            var players = new[] { p1, p2 };
            var gA = Chaser(101, "守卫A", 1, 0, 10, 1);
            var gB = Chaser(102, "巡逻蝙蝠", 22, 23, 20, 2);
            var bear = Skill(106, MonsterDiceModel.HeroIdCollectorBear_1073, "收集熊", 27, 15, 0, true, 3);
            var monsters = new MonsterState[] { gA, gB, bear };
            int[] lands = { 4, 7, 11, 14, 17, 20, 24, 26 };
            for (int i = 0; i < lands.Length; i++)
            {
                var kind = lands[i] == 11 ? LandingCandidateKind.OptionalFillingStation : LandingCandidateKind.Terminal;
                sc.Summaries.Add(Eval(board, monsters, players, 2, lands[i], kind, null, teammate: true, label: "P2"));
            }
            sc.Tokens.Add((9, "P2", PlayerTok));
            sc.Tokens.Add((2, "P1", PlayerTok));
            sc.Tokens.Add((1, "守卫A", MonsterTok));
            sc.Tokens.Add((22, "蝙蝠", MonsterTok));
            sc.Tokens.Add((27, "收集熊", MonsterTok));
            return sc;
        }

        // S4 两人同格：常驻全员受击率，P1 与 P2 同站 #5，P3 #11，P4 #16。
        private static Scenario SameTile()
        {
            var sc = new Scenario { Id = "S4-same-tile", Title = "两人同格：常驻全员受击率（P1/P2 同站 #5）", ViewW = 1280, ViewH = 720, TileCount = 25 };
            sc.Note = "非移动时显示全员：P1、P2 同格 #5，P3 #11（安全），P4 #16";
            LayoutSerpentine(sc, 9, 150f, 150f, 120f, 170f);
            var board = LineBoard(sc.TileCount);
            var p1 = Player(1, 0, 5);
            var p2 = Player(2, 1, 5);
            var p3 = Player(3, 2, 11);
            var p4 = Player(4, 3, 16);
            var players = new[] { p1, p2, p3, p4 };
            var guard = Chaser(201, "守卫", 1, 0, 10, 1);
            var bat = Chaser(202, "巡逻蝙蝠", 20, 21, 20, 2);
            var monsters = new[] { guard, bat };
            // Mirrors MonsterPathController.BuildIdleAllPlayerThreatSummaries (slot order, Terminal spec, suppressed tile effects).
            foreach (var p in players)
            {
                var ctx = new LandingEvaluationContext
                {
                    Difficulty = 4, IsTeammateActor = true, SuppressLandingTileEffects = true,
                    ActorDisplayLabel = "P" + (p.Slot + 1),
                    CandidateSpecs = new[] { new LandingCandidateSpec(p.LandId, LandingCandidateKind.Terminal) }
                };
                sc.Summaries.Add(LandingThreatPredictor.EvaluateCandidate(board, monsters, players, p.PlayerId, p.LandId,
                    LandingThreatPredictor.DefaultMaxDisplayEntries, threatRosterIncomplete: false, context: ctx));
            }
            sc.Tokens.Add((5, "P1 P2", PlayerTok));
            sc.Tokens.Add((11, "P3", PlayerTok));
            sc.Tokens.Add((16, "P4", PlayerTok));
            sc.Tokens.Add((1, "守卫", MonsterTok));
            sc.Tokens.Add((20, "巡逻蝙蝠", MonsterTok));
            return sc;
        }
    }
}
