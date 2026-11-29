using System;
using Core.Net;
using Cysharp.Threading.Tasks;
using party.protocol;
using Tools;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Safely hooks unconflicted <c>NetManager.RPC</c> server-callback delegates (never touching RPCs
    /// already managed by <c>CesiumLoader.SDK.Gameplay.GameEvents.HookSlot</c>) so live protocol packets
    /// (<c>1026</c>, <c>1015</c>, <c>1117</c>, <c>5022</c>, <c>5214</c>, <c>1086</c>, <c>1018</c>,
    /// <c>1096</c>, <c>RunningGameS2C</c>, <c>SyncRoomS2C</c>, <c>WatchRefreshRoomStateS2C</c>) are
    /// observed synchronously on arrival before presentation <c>UniTask</c> awaits.
    /// </summary>
    internal sealed class RpcProtocolHookBridge
    {
        public event Action<ActionStartNotifyS2C> ActionStarted;
        public event Action<RoundStartS2C> RoundStarted;
        public event Action<GameRoundChangeS2C> GameRoundChanged;
        public event Action<ThrowDiceS2C> DiceThrown;
        public event Action<MonsterPursuitS2C> MonsterPursuit;
        public event Action<MapIndexChangeS2C> MapIndexChanged;
        public event Action<MonsterRefreshS2C> MonsterRefreshed;
        public event Action<HeroSkillMoveEffectS2C> SkillMoveEffectsQueued;
        public event Action<party.model.Room> FullRoomSnapshotReceived;

        public object CurrentActionLogic => FindActionLogicTarget(_skillMoveEffect.Original);

        private static object FindActionLogicTarget(Delegate d)
        {
            if (d == null) return null;
            if (d.Target is GameLogic.ActionLogic) return d.Target;
            var list = d.GetInvocationList();
            if (list != null && list.Length > 1)
            {
                for (int i = 0; i < list.Length; i++)
                {
                    if (list[i] != null && list[i].Target is GameLogic.ActionLogic)
                        return list[i].Target;
                }
            }
            return d.Target;
        }

        private sealed class Slot<TDelegate> where TDelegate : Delegate
        {
            public object Owner;
            public TDelegate Original;
            public TDelegate Wrapped;

            public bool IsAlreadyInstalled(object owner, TDelegate current)
            {
                if (owner == null || current == null) return true;
                if (!ReferenceEquals(Owner, owner) || Wrapped == null) return false;
                if (ReferenceEquals(current, Wrapped)) return true;
                return ContainsDelegate(current, Wrapped);
            }

            public void Ensure(object owner, TDelegate current, Func<TDelegate, TDelegate> wrap, Action<TDelegate> assign)
            {
                if (IsAlreadyInstalled(owner, current)) return;
                Owner = owner;
                Original = current;
                Wrapped = wrap(current);
                assign(Wrapped);
            }

            public void Restore(object owner, TDelegate current, Action<TDelegate> assign)
            {
                if (owner != null && current != null && ReferenceEquals(Owner, owner) && Wrapped != null)
                {
                    if (ReferenceEquals(current, Wrapped))
                    {
                        assign(Original);
                    }
                    else if (ContainsDelegate(current, Wrapped))
                    {
                        assign(ReplaceInMulticast(current, Wrapped, Original));
                    }
                }
                Owner = null;
                Original = null;
                Wrapped = null;
            }

            private static bool ContainsDelegate(TDelegate haystack, TDelegate needle)
            {
                if (haystack == null || needle == null) return false;
                if (ReferenceEquals(haystack, needle) || haystack.Equals(needle)) return true;
                var list = haystack.GetInvocationList();
                if (list == null || list.Length <= 1) return false;
                for (int i = 0; i < list.Length; i++)
                {
                    if (ReferenceEquals(list[i], needle) || (list[i] != null && list[i].Equals(needle)))
                        return true;
                }
                return false;
            }

            private static TDelegate ReplaceInMulticast(TDelegate current, TDelegate wrapped, TDelegate original)
            {
                var list = current.GetInvocationList();
                if (list == null || list.Length == 0) return original;
                Delegate combined = null;
                for (int i = 0; i < list.Length; i++)
                {
                    var item = list[i];
                    if (item == null) continue;
                    bool isWrapped = ReferenceEquals(item, wrapped) || item.Equals(wrapped);
                    Delegate toAdd = isWrapped ? (Delegate)original : item;
                    if (toAdd != null) combined = Delegate.Combine(combined, toAdd);
                }
                return (TDelegate)combined;
            }
        }

        private readonly Slot<ActionStartNotifyS2CRPC.OnActionStartNotifyS2CServerDelegate> _actionStart = new Slot<ActionStartNotifyS2CRPC.OnActionStartNotifyS2CServerDelegate>();
        private readonly Slot<RoundStartS2CRPC.OnRoundStartS2CServerDelegate> _roundStart = new Slot<RoundStartS2CRPC.OnRoundStartS2CServerDelegate>();
        private readonly Slot<GameRoundChangeS2CRPC.OnGameRoundChangeS2CServerDelegate> _gameRoundChange = new Slot<GameRoundChangeS2CRPC.OnGameRoundChangeS2CServerDelegate>();
        private readonly Slot<ThrowDiceS2CRPC.OnThrowDiceS2CServerDelegate> _throwDice = new Slot<ThrowDiceS2CRPC.OnThrowDiceS2CServerDelegate>();
        private readonly Slot<MonsterPursuitS2CRPC.OnMonsterPursuitS2CServerDelegate> _monsterPursuit = new Slot<MonsterPursuitS2CRPC.OnMonsterPursuitS2CServerDelegate>();
        private readonly Slot<MapIndexChangeS2CRPC.OnMapIndexChangeS2CServerDelegate> _mapIndexChange = new Slot<MapIndexChangeS2CRPC.OnMapIndexChangeS2CServerDelegate>();
        private readonly Slot<MonsterRefreshS2CRPC.OnMonsterRefreshS2CServerDelegate> _monsterRefresh = new Slot<MonsterRefreshS2CRPC.OnMonsterRefreshS2CServerDelegate>();
        private readonly Slot<HeroSkillMoveEffectS2CRPC.OnHeroSkillMoveEffectS2CServerDelegate> _skillMoveEffect = new Slot<HeroSkillMoveEffectS2CRPC.OnHeroSkillMoveEffectS2CServerDelegate>();
        private readonly Slot<RunningGameS2CRPC.OnRunningGameS2CServerDelegate> _runningGame = new Slot<RunningGameS2CRPC.OnRunningGameS2CServerDelegate>();
        private readonly Slot<SyncRoomS2CRPC.OnSyncRoomS2CServerDelegate> _syncRoom = new Slot<SyncRoomS2CRPC.OnSyncRoomS2CServerDelegate>();
        private readonly Slot<WatchRefreshRoomStateS2CRPC.OnWatchRefreshRoomStateS2CServerDelegate> _watchRefreshRoom = new Slot<WatchRefreshRoomStateS2CRPC.OnWatchRefreshRoomStateS2CServerDelegate>();

        private static RPCMsgManager TryGetRpc()
        {
            try
            {
                if (!MonoSingletonProvider<NetManager>.hasInstance) return null;
                var nm = MonoSingletonProvider<NetManager>.inst;
                return nm != null ? nm.RPC : null;
            }
            catch { return null; }
        }

        public void EnsureHooked()
        {
            var rpc = TryGetRpc();
            if (rpc == null) return;

            try
            {
                var actionStartOwner = rpc.ActionStartNotifyS2C;
                if (actionStartOwner != null && !_actionStart.IsAlreadyInstalled(actionStartOwner, actionStartOwner.OnActionStartNotifyS2CServerCallBackAsync))
                    _actionStart.Ensure(actionStartOwner, actionStartOwner.OnActionStartNotifyS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(ActionStarted, m); return orig(m, err, d); },
                        w => actionStartOwner.OnActionStartNotifyS2CServerCallBackAsync = w);

                var roundStartOwner = rpc.RoundStartS2C;
                if (roundStartOwner != null && !_roundStart.IsAlreadyInstalled(roundStartOwner, roundStartOwner.OnRoundStartS2CServerCallBackAsync))
                    _roundStart.Ensure(roundStartOwner, roundStartOwner.OnRoundStartS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(RoundStarted, m); return orig(m, err, d); },
                        w => roundStartOwner.OnRoundStartS2CServerCallBackAsync = w);

                var gameRoundOwner = rpc.GameRoundChangeS2C;
                if (gameRoundOwner != null && !_gameRoundChange.IsAlreadyInstalled(gameRoundOwner, gameRoundOwner.OnGameRoundChangeS2CServerCallBackAsync))
                    _gameRoundChange.Ensure(gameRoundOwner, gameRoundOwner.OnGameRoundChangeS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(GameRoundChanged, m); return orig(m, err, d); },
                        w => gameRoundOwner.OnGameRoundChangeS2CServerCallBackAsync = w);

                var throwDiceOwner = rpc.ThrowDiceS2C;
                if (throwDiceOwner != null && !_throwDice.IsAlreadyInstalled(throwDiceOwner, throwDiceOwner.OnThrowDiceS2CServerCallBackAsync))
                    _throwDice.Ensure(throwDiceOwner, throwDiceOwner.OnThrowDiceS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(DiceThrown, m); return orig(m, err, d); },
                        w => throwDiceOwner.OnThrowDiceS2CServerCallBackAsync = w);

                var pursuitOwner = rpc.MonsterPursuitS2C;
                if (pursuitOwner != null && !_monsterPursuit.IsAlreadyInstalled(pursuitOwner, pursuitOwner.OnMonsterPursuitS2CServerCallBackAsync))
                    _monsterPursuit.Ensure(pursuitOwner, pursuitOwner.OnMonsterPursuitS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(MonsterPursuit, m); return orig(m, err, d); },
                        w => pursuitOwner.OnMonsterPursuitS2CServerCallBackAsync = w);

                var mapIdxOwner = rpc.MapIndexChangeS2C;
                if (mapIdxOwner != null && !_mapIndexChange.IsAlreadyInstalled(mapIdxOwner, mapIdxOwner.OnMapIndexChangeS2CServerCallBackAsync))
                    _mapIndexChange.Ensure(mapIdxOwner, mapIdxOwner.OnMapIndexChangeS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(MapIndexChanged, m); return orig(m, err, d); },
                        w => mapIdxOwner.OnMapIndexChangeS2CServerCallBackAsync = w);

                var refreshOwner = rpc.MonsterRefreshS2C;
                if (refreshOwner != null && !_monsterRefresh.IsAlreadyInstalled(refreshOwner, refreshOwner.OnMonsterRefreshS2CServerCallBackAsync))
                    _monsterRefresh.Ensure(refreshOwner, refreshOwner.OnMonsterRefreshS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(MonsterRefreshed, m); return orig(m, err, d); },
                        w => refreshOwner.OnMonsterRefreshS2CServerCallBackAsync = w);

                var skillMoveOwner = rpc.HeroSkillMoveEffectS2C;
                if (skillMoveOwner != null && !_skillMoveEffect.IsAlreadyInstalled(skillMoveOwner, skillMoveOwner.OnHeroSkillMoveEffectS2CServerCallBackAsync))
                    _skillMoveEffect.Ensure(skillMoveOwner, skillMoveOwner.OnHeroSkillMoveEffectS2CServerCallBackAsync,
                        orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(SkillMoveEffectsQueued, m); return orig(m, err, d); },
                        w => skillMoveOwner.OnHeroSkillMoveEffectS2CServerCallBackAsync = w);

                // Hook ONLY roster-bearing full room snapshot callbacks (RunningGameS2C=1003, SyncRoomS2C,
                // WatchRefreshRoomStateS2C) and require a non-null Room in State.Running (matching shipped
                // RoomLogic.OnRunningGameS2CServerCallBack / OnSyncRoomS2CServerCallBack IL where Ready1/Wait/Finish
                // do NOT start/sync a battle roster!). Never hook RefreshRoomStateS2C (non-roster metadata ack).
                var runningGameOwner = rpc.RunningGameS2C;
                if (runningGameOwner != null && !_runningGame.IsAlreadyInstalled(runningGameOwner, runningGameOwner.OnRunningGameS2CServerCallBackAsync))
                    _runningGame.Ensure(runningGameOwner, runningGameOwner.OnRunningGameS2CServerCallBackAsync,
                        orig => (m, err, d) =>
                        {
                            if (TryExtractRunningRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room);
                            return orig(m, err, d);
                        },
                        w => runningGameOwner.OnRunningGameS2CServerCallBackAsync = w);

                var syncRoomOwner = rpc.SyncRoomS2C;
                if (syncRoomOwner != null && !_syncRoom.IsAlreadyInstalled(syncRoomOwner, syncRoomOwner.OnSyncRoomS2CServerCallBackAsync))
                    _syncRoom.Ensure(syncRoomOwner, syncRoomOwner.OnSyncRoomS2CServerCallBackAsync,
                        orig => (m, err, d) =>
                        {
                            if (TryExtractSyncRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room);
                            return orig(m, err, d);
                        },
                        w => syncRoomOwner.OnSyncRoomS2CServerCallBackAsync = w);

                var watchRoomOwner = rpc.WatchRefreshRoomStateS2C;
                if (watchRoomOwner != null && !_watchRefreshRoom.IsAlreadyInstalled(watchRoomOwner, watchRoomOwner.OnWatchRefreshRoomStateS2CServerCallBackAsync))
                    _watchRefreshRoom.Ensure(watchRoomOwner, watchRoomOwner.OnWatchRefreshRoomStateS2CServerCallBackAsync,
                        orig => (m, err, d) =>
                        {
                            if (TryExtractWatchRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room);
                            return orig(m, err, d);
                        },
                        w => watchRoomOwner.OnWatchRefreshRoomStateS2CServerCallBackAsync = w);
            }
            catch { }
        }

        public void Unhook()
        {
            var rpc = TryGetRpc();
            try
            {
                if (rpc != null)
                {
                    if (rpc.ActionStartNotifyS2C != null)
                        _actionStart.Restore(rpc.ActionStartNotifyS2C, rpc.ActionStartNotifyS2C.OnActionStartNotifyS2CServerCallBackAsync, w => rpc.ActionStartNotifyS2C.OnActionStartNotifyS2CServerCallBackAsync = w);
                    if (rpc.RoundStartS2C != null)
                        _roundStart.Restore(rpc.RoundStartS2C, rpc.RoundStartS2C.OnRoundStartS2CServerCallBackAsync, w => rpc.RoundStartS2C.OnRoundStartS2CServerCallBackAsync = w);
                    if (rpc.GameRoundChangeS2C != null)
                        _gameRoundChange.Restore(rpc.GameRoundChangeS2C, rpc.GameRoundChangeS2C.OnGameRoundChangeS2CServerCallBackAsync, w => rpc.GameRoundChangeS2C.OnGameRoundChangeS2CServerCallBackAsync = w);
                    if (rpc.ThrowDiceS2C != null)
                        _throwDice.Restore(rpc.ThrowDiceS2C, rpc.ThrowDiceS2C.OnThrowDiceS2CServerCallBackAsync, w => rpc.ThrowDiceS2C.OnThrowDiceS2CServerCallBackAsync = w);
                    if (rpc.MonsterPursuitS2C != null)
                        _monsterPursuit.Restore(rpc.MonsterPursuitS2C, rpc.MonsterPursuitS2C.OnMonsterPursuitS2CServerCallBackAsync, w => rpc.MonsterPursuitS2C.OnMonsterPursuitS2CServerCallBackAsync = w);
                    if (rpc.MapIndexChangeS2C != null)
                        _mapIndexChange.Restore(rpc.MapIndexChangeS2C, rpc.MapIndexChangeS2C.OnMapIndexChangeS2CServerCallBackAsync, w => rpc.MapIndexChangeS2C.OnMapIndexChangeS2CServerCallBackAsync = w);
                    if (rpc.MonsterRefreshS2C != null)
                        _monsterRefresh.Restore(rpc.MonsterRefreshS2C, rpc.MonsterRefreshS2C.OnMonsterRefreshS2CServerCallBackAsync, w => rpc.MonsterRefreshS2C.OnMonsterRefreshS2CServerCallBackAsync = w);
                    if (rpc.HeroSkillMoveEffectS2C != null)
                        _skillMoveEffect.Restore(rpc.HeroSkillMoveEffectS2C, rpc.HeroSkillMoveEffectS2C.OnHeroSkillMoveEffectS2CServerCallBackAsync, w => rpc.HeroSkillMoveEffectS2C.OnHeroSkillMoveEffectS2CServerCallBackAsync = w);
                    if (rpc.RunningGameS2C != null)
                        _runningGame.Restore(rpc.RunningGameS2C, rpc.RunningGameS2C.OnRunningGameS2CServerCallBackAsync, w => rpc.RunningGameS2C.OnRunningGameS2CServerCallBackAsync = w);
                    if (rpc.SyncRoomS2C != null)
                        _syncRoom.Restore(rpc.SyncRoomS2C, rpc.SyncRoomS2C.OnSyncRoomS2CServerCallBackAsync, w => rpc.SyncRoomS2C.OnSyncRoomS2CServerCallBackAsync = w);
                    if (rpc.WatchRefreshRoomStateS2C != null)
                        _watchRefreshRoom.Restore(rpc.WatchRefreshRoomStateS2C, rpc.WatchRefreshRoomStateS2C.OnWatchRefreshRoomStateS2CServerCallBackAsync, w => rpc.WatchRefreshRoomStateS2C.OnWatchRefreshRoomStateS2CServerCallBackAsync = w);
                }
            }
            catch { }
        }

        internal static bool TryExtractRunningRoom(RunningGameS2C m, int err, out party.model.Room room)
        {
            room = (err == 0 && m != null && m.Room != null && m.Room.State == party.model.Room.Types.State.Running)
                ? m.Room
                : null;
            return room != null;
        }

        internal static bool TryExtractSyncRoom(SyncRoomS2C m, int err, out party.model.Room room)
        {
            room = (err == 0 && m != null && m.Room != null && m.Room.State == party.model.Room.Types.State.Running)
                ? m.Room
                : null;
            return room != null;
        }

        internal static bool TryExtractWatchRoom(WatchRefreshRoomStateS2C m, int err, out party.model.Room room)
        {
            room = (err == 0 && m != null && m.Room != null && m.Room.State == party.model.Room.Types.State.Running)
                ? m.Room
                : null;
            return room != null;
        }

        private static void SafeInvoke<T>(Action<T> handler, T arg)
        {
            try { handler?.Invoke(arg); } catch { }
        }
    }
}
