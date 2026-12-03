using System;
using System.Collections.Generic;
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
        public event Action<BossSleepS2C> BossSleepReceived;
        public event Action<MapEventS2C> MapEventReceived;
        public event Action<LandBuffsS2C> LandBuffsReceived;
        public event Action<LandTypeChangeS2C> LandTypeChangeReceived;
        public event Action<StopOrContinueS2C> StopOrContinueReceived;
        public event Action<party.model.Room> FullRoomSnapshotReceived;
        public event Action<party.model.Room> ReplaySnapshotReceived;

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
            private sealed class Binding
            {
                public object Owner;
                public TDelegate Original;
                public TDelegate Wrapped;
                public TDelegate LastVerifiedCurrent;
                public Func<TDelegate> Getter;
                public Action<TDelegate> Setter;
            }

            private readonly List<Binding> _bindings = new List<Binding>(2);
            private Binding _active;

            public object Owner => _active != null ? _active.Owner : null;
            public TDelegate Original => _active != null ? _active.Original : null;
            public TDelegate Wrapped => _active != null ? _active.Wrapped : null;

            public bool IsAlreadyInstalled(object owner, TDelegate current)
            {
                if (owner == null) return _bindings.Count == 0;
                if (current == null)
                {
                    // If an outgoing managed owner is still hooked while the incoming owner's callback
                    // is null, return false so EnsureManaged runs and detaches the outgoing owner!
                    for (int i = 0; i < _bindings.Count; i++)
                    {
                        var b = _bindings[i];
                        if (!ReferenceEquals(b.Owner, owner) && b.Getter != null && b.Setter != null)
                            return false;
                    }
                    return true;
                }
                var active = _active;
                if (active != null && ReferenceEquals(active.Owner, owner) && active.Wrapped != null)
                {
                    if (ReferenceEquals(current, active.Wrapped) || ReferenceEquals(current, active.LastVerifiedCurrent))
                        return true;
                    if (ContainsDelegate(current, active.Wrapped))
                    {
                        active.LastVerifiedCurrent = current;
                        return true;
                    }
                    return false;
                }
                for (int i = 0; i < _bindings.Count; i++)
                {
                    var b = _bindings[i];
                    if (ReferenceEquals(b.Owner, owner) && b.Wrapped != null)
                    {
                        if (ReferenceEquals(current, b.Wrapped) || ReferenceEquals(current, b.LastVerifiedCurrent) || ContainsDelegate(current, b.Wrapped))
                        {
                            b.LastVerifiedCurrent = current;
                            _active = b;
                            return true;
                        }
                    }
                }
                return false;
            }

            public void Ensure(object owner, TDelegate current, Func<TDelegate, TDelegate> wrap, Action<TDelegate> assign)
            {
                EnsureCore(owner, current, wrap, assign, getter: null);
            }

            public void EnsureManaged(object owner, Func<TDelegate> getter, Action<TDelegate> setter, Func<TDelegate, TDelegate> wrap)
            {
                if (owner == null || getter == null || setter == null)
                {
                    DetachAllManaged();
                    return;
                }
                // Always detach outgoing managed owners on ownership handoff, even when the incoming
                // owner's callback is currently null!
                DetachOutgoingManagedOwners(owner);
                var current = getter();
                if (current == null) return;
                EnsureCore(owner, current, wrap, setter, getter);
            }

            public void DetachAllManaged()
            {
                if (_bindings.Count == 0) return;
                DetachOutgoingManagedOwners(null);
            }

            private void DetachOutgoingManagedOwners(object incomingOwner)
            {
                for (int i = _bindings.Count - 1; i >= 0; i--)
                {
                    var existing = _bindings[i];
                    if (ReferenceEquals(existing.Owner, incomingOwner)) continue;
                    if (existing.Getter != null && existing.Setter != null)
                    {
                        try
                        {
                            RestoreBinding(existing, existing.Getter(), existing.Setter);
                        }
                        catch { }
                        _bindings.RemoveAt(i);
                        if (ReferenceEquals(_active, existing)) _active = _bindings.Count > 0 ? _bindings[_bindings.Count - 1] : null;
                    }
                }
            }

            private void EnsureCore(object owner, TDelegate current, Func<TDelegate, TDelegate> wrap, Action<TDelegate> assign, Func<TDelegate> getter)
            {
                if (IsAlreadyInstalled(owner, current)) return;

                // Restore any outgoing managed owner that can be cleanly unhooked on handoff so dead/old owners
                // never keep calling the bridge when RPC managers rotate.
                for (int i = _bindings.Count - 1; i >= 0; i--)
                {
                    var existing = _bindings[i];
                    if (ReferenceEquals(existing.Owner, owner))
                    {
                        _bindings.RemoveAt(i);
                        if (ReferenceEquals(_active, existing)) _active = null;
                        continue;
                    }
                    if (existing.Getter != null && existing.Setter != null)
                    {
                        RestoreBinding(existing, existing.Getter(), existing.Setter);
                        _bindings.RemoveAt(i);
                        if (ReferenceEquals(_active, existing)) _active = null;
                    }
                }

                var wrapped = wrap(current);
                var binding = new Binding
                {
                    Owner = owner,
                    Original = current,
                    Wrapped = wrapped,
                    LastVerifiedCurrent = wrapped,
                    Getter = getter,
                    Setter = getter != null ? assign : null
                };
                _bindings.Add(binding);
                _active = binding;
                assign(wrapped);
            }

            public void Restore(object owner, TDelegate current, Action<TDelegate> assign)
            {
                if (owner != null)
                {
                    for (int i = _bindings.Count - 1; i >= 0; i--)
                    {
                        var b = _bindings[i];
                        if (!ReferenceEquals(b.Owner, owner)) continue;
                        if (current != null && assign != null)
                        {
                            RestoreBinding(b, current, assign);
                        }
                        _bindings.RemoveAt(i);
                        if (ReferenceEquals(_active, b)) _active = _bindings.Count > 0 ? _bindings[_bindings.Count - 1] : null;
                        return;
                    }
                }
                if (_bindings.Count == 0) _active = null;
            }

            public void RestoreAll()
            {
                for (int i = _bindings.Count - 1; i >= 0; i--)
                {
                    var b = _bindings[i];
                    if (b.Getter != null && b.Setter != null)
                    {
                        try
                        {
                            var cur = b.Getter();
                            if (cur != null) RestoreBinding(b, cur, b.Setter);
                        }
                        catch { }
                    }
                }
                _bindings.Clear();
                _active = null;
            }

            private static void RestoreBinding(Binding b, TDelegate current, Action<TDelegate> assign)
            {
                if (b == null || current == null || assign == null || b.Wrapped == null) return;
                if (ReferenceEquals(current, b.Wrapped))
                {
                    assign(b.Original);
                }
                else if (ContainsDelegate(current, b.Wrapped))
                {
                    assign(ReplaceInMulticast(current, b.Wrapped, b.Original));
                }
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
        private readonly Slot<BossSleepS2CRPC.OnBossSleepS2CServerDelegate> _bossSleep = new Slot<BossSleepS2CRPC.OnBossSleepS2CServerDelegate>();
        private readonly Slot<MapEventS2CRPC.OnMapEventS2CServerDelegate> _mapEvent = new Slot<MapEventS2CRPC.OnMapEventS2CServerDelegate>();
        private readonly Slot<LandBuffsS2CRPC.OnLandBuffsS2CServerDelegate> _landBuffs = new Slot<LandBuffsS2CRPC.OnLandBuffsS2CServerDelegate>();
        private readonly Slot<LandTypeChangeS2CRPC.OnLandTypeChangeS2CServerDelegate> _landTypeChange = new Slot<LandTypeChangeS2CRPC.OnLandTypeChangeS2CServerDelegate>();
        private readonly Slot<StopOrContinueS2CRPC.OnStopOrContinueS2CServerDelegate> _stopOrContinue = new Slot<StopOrContinueS2CRPC.OnStopOrContinueS2CServerDelegate>();
        private readonly Slot<RunningGameS2CRPC.OnRunningGameS2CServerDelegate> _runningGame = new Slot<RunningGameS2CRPC.OnRunningGameS2CServerDelegate>();
        private readonly Slot<SyncRoomS2CRPC.OnSyncRoomS2CServerDelegate> _syncRoom = new Slot<SyncRoomS2CRPC.OnSyncRoomS2CServerDelegate>();
        private readonly Slot<WatchRefreshRoomStateS2CRPC.OnWatchRefreshRoomStateS2CServerDelegate> _watchRefreshRoom = new Slot<WatchRefreshRoomStateS2CRPC.OnWatchRefreshRoomStateS2CServerDelegate>();
        private readonly Slot<ReplaySnapshotS2CRPC.OnReplaySnapshotS2CServerDelegate> _replaySnapshot = new Slot<ReplaySnapshotS2CRPC.OnReplaySnapshotS2CServerDelegate>();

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
            if (rpc == null)
            {
                DetachAllSlots();
                return;
            }

            try
            {
                // Steady-state fast path: zero lambdas/closures in this method so installed slots do only
                // reference comparisons without allocating <>c__DisplayClass or delegates!
                var actionStartOwner = rpc.ActionStartNotifyS2C;
                if (actionStartOwner == null) _actionStart.DetachAllManaged();
                else if (!_actionStart.IsAlreadyInstalled(actionStartOwner, actionStartOwner.OnActionStartNotifyS2CServerCallBackAsync))
                    InstallActionStart(actionStartOwner);

                var roundStartOwner = rpc.RoundStartS2C;
                if (roundStartOwner == null) _roundStart.DetachAllManaged();
                else if (!_roundStart.IsAlreadyInstalled(roundStartOwner, roundStartOwner.OnRoundStartS2CServerCallBackAsync))
                    InstallRoundStart(roundStartOwner);

                var gameRoundOwner = rpc.GameRoundChangeS2C;
                if (gameRoundOwner == null) _gameRoundChange.DetachAllManaged();
                else if (!_gameRoundChange.IsAlreadyInstalled(gameRoundOwner, gameRoundOwner.OnGameRoundChangeS2CServerCallBackAsync))
                    InstallGameRoundChange(gameRoundOwner);

                var throwDiceOwner = rpc.ThrowDiceS2C;
                if (throwDiceOwner == null) _throwDice.DetachAllManaged();
                else if (!_throwDice.IsAlreadyInstalled(throwDiceOwner, throwDiceOwner.OnThrowDiceS2CServerCallBackAsync))
                    InstallThrowDice(throwDiceOwner);

                var pursuitOwner = rpc.MonsterPursuitS2C;
                if (pursuitOwner == null) _monsterPursuit.DetachAllManaged();
                else if (!_monsterPursuit.IsAlreadyInstalled(pursuitOwner, pursuitOwner.OnMonsterPursuitS2CServerCallBackAsync))
                    InstallMonsterPursuit(pursuitOwner);

                var mapIdxOwner = rpc.MapIndexChangeS2C;
                if (mapIdxOwner == null) _mapIndexChange.DetachAllManaged();
                else if (!_mapIndexChange.IsAlreadyInstalled(mapIdxOwner, mapIdxOwner.OnMapIndexChangeS2CServerCallBackAsync))
                    InstallMapIndexChange(mapIdxOwner);

                var refreshOwner = rpc.MonsterRefreshS2C;
                if (refreshOwner == null) _monsterRefresh.DetachAllManaged();
                else if (!_monsterRefresh.IsAlreadyInstalled(refreshOwner, refreshOwner.OnMonsterRefreshS2CServerCallBackAsync))
                    InstallMonsterRefresh(refreshOwner);

                var skillMoveOwner = rpc.HeroSkillMoveEffectS2C;
                if (skillMoveOwner == null) _skillMoveEffect.DetachAllManaged();
                else if (!_skillMoveEffect.IsAlreadyInstalled(skillMoveOwner, skillMoveOwner.OnHeroSkillMoveEffectS2CServerCallBackAsync))
                    InstallSkillMoveEffect(skillMoveOwner);

                var bossSleepOwner = rpc.BossSleepS2C;
                if (bossSleepOwner == null) _bossSleep.DetachAllManaged();
                else if (!_bossSleep.IsAlreadyInstalled(bossSleepOwner, bossSleepOwner.OnBossSleepS2CServerCallBackAsync))
                    InstallBossSleep(bossSleepOwner);

                var mapEventOwner = rpc.MapEventS2C;
                if (mapEventOwner == null) _mapEvent.DetachAllManaged();
                else if (!_mapEvent.IsAlreadyInstalled(mapEventOwner, mapEventOwner.OnMapEventS2CServerCallBackAsync))
                    InstallMapEvent(mapEventOwner);

                var landBuffsOwner = rpc.LandBuffsS2C;
                if (landBuffsOwner == null) _landBuffs.DetachAllManaged();
                else if (!_landBuffs.IsAlreadyInstalled(landBuffsOwner, landBuffsOwner.OnLandBuffsS2CServerCallBackAsync))
                    InstallLandBuffs(landBuffsOwner);

                var landTypeOwner = rpc.LandTypeChangeS2C;
                if (landTypeOwner == null) _landTypeChange.DetachAllManaged();
                else if (!_landTypeChange.IsAlreadyInstalled(landTypeOwner, landTypeOwner.OnLandTypeChangeS2CServerCallBackAsync))
                    InstallLandTypeChange(landTypeOwner);

                var stopOrContinueOwner = rpc.StopOrContinueS2C;
                if (stopOrContinueOwner == null) _stopOrContinue.DetachAllManaged();
                else if (!_stopOrContinue.IsAlreadyInstalled(stopOrContinueOwner, stopOrContinueOwner.OnStopOrContinueS2CServerCallBackAsync))
                    InstallStopOrContinue(stopOrContinueOwner);

                // Hook ONLY roster-bearing full room snapshot callbacks (RunningGameS2C=1003, SyncRoomS2C,
                // WatchRefreshRoomStateS2C, ReplaySnapshotS2C=1113) and require a non-null Room in State.Running
                // (matching shipped RoomLogic.OnRunningGameS2CServerCallBack / OnSyncRoomS2CServerCallBack IL where
                // Ready1/Wait/Finish do NOT start/sync a battle roster!). Never hook RefreshRoomStateS2C (non-roster metadata ack).
                var runningGameOwner = rpc.RunningGameS2C;
                if (runningGameOwner == null) _runningGame.DetachAllManaged();
                else if (!_runningGame.IsAlreadyInstalled(runningGameOwner, runningGameOwner.OnRunningGameS2CServerCallBackAsync))
                    InstallRunningGame(runningGameOwner);

                var syncRoomOwner = rpc.SyncRoomS2C;
                if (syncRoomOwner == null) _syncRoom.DetachAllManaged();
                else if (!_syncRoom.IsAlreadyInstalled(syncRoomOwner, syncRoomOwner.OnSyncRoomS2CServerCallBackAsync))
                    InstallSyncRoom(syncRoomOwner);

                var watchRoomOwner = rpc.WatchRefreshRoomStateS2C;
                if (watchRoomOwner == null) _watchRefreshRoom.DetachAllManaged();
                else if (!_watchRefreshRoom.IsAlreadyInstalled(watchRoomOwner, watchRoomOwner.OnWatchRefreshRoomStateS2CServerCallBackAsync))
                    InstallWatchRefreshRoom(watchRoomOwner);

                var replaySnapOwner = rpc.ReplaySnapshotS2C;
                if (replaySnapOwner == null) _replaySnapshot.DetachAllManaged();
                else if (!_replaySnapshot.IsAlreadyInstalled(replaySnapOwner, replaySnapOwner.OnReplaySnapshotS2CServerCallBackAsync))
                    InstallReplaySnapshot(replaySnapOwner);
            }
            catch { }
        }

        private void DetachAllSlots()
        {
            _actionStart.DetachAllManaged();
            _roundStart.DetachAllManaged();
            _gameRoundChange.DetachAllManaged();
            _throwDice.DetachAllManaged();
            _monsterPursuit.DetachAllManaged();
            _mapIndexChange.DetachAllManaged();
            _monsterRefresh.DetachAllManaged();
            _skillMoveEffect.DetachAllManaged();
            _bossSleep.DetachAllManaged();
            _mapEvent.DetachAllManaged();
            _landBuffs.DetachAllManaged();
            _landTypeChange.DetachAllManaged();
            _stopOrContinue.DetachAllManaged();
            _runningGame.DetachAllManaged();
            _syncRoom.DetachAllManaged();
            _watchRefreshRoom.DetachAllManaged();
            _replaySnapshot.DetachAllManaged();
        }

        private void InstallActionStart(ActionStartNotifyS2CRPC owner) =>
            _actionStart.EnsureManaged(owner, () => owner.OnActionStartNotifyS2CServerCallBackAsync, w => owner.OnActionStartNotifyS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(ActionStarted, m); return orig(m, err, d); });

        private void InstallRoundStart(RoundStartS2CRPC owner) =>
            _roundStart.EnsureManaged(owner, () => owner.OnRoundStartS2CServerCallBackAsync, w => owner.OnRoundStartS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(RoundStarted, m); return orig(m, err, d); });

        private void InstallGameRoundChange(GameRoundChangeS2CRPC owner) =>
            _gameRoundChange.EnsureManaged(owner, () => owner.OnGameRoundChangeS2CServerCallBackAsync, w => owner.OnGameRoundChangeS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(GameRoundChanged, m); return orig(m, err, d); });

        private void InstallThrowDice(ThrowDiceS2CRPC owner) =>
            _throwDice.EnsureManaged(owner, () => owner.OnThrowDiceS2CServerCallBackAsync, w => owner.OnThrowDiceS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(DiceThrown, m); return orig(m, err, d); });

        private void InstallMonsterPursuit(MonsterPursuitS2CRPC owner) =>
            _monsterPursuit.EnsureManaged(owner, () => owner.OnMonsterPursuitS2CServerCallBackAsync, w => owner.OnMonsterPursuitS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(MonsterPursuit, m); return orig(m, err, d); });

        private void InstallMapIndexChange(MapIndexChangeS2CRPC owner) =>
            _mapIndexChange.EnsureManaged(owner, () => owner.OnMapIndexChangeS2CServerCallBackAsync, w => owner.OnMapIndexChangeS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(MapIndexChanged, m); return orig(m, err, d); });

        private void InstallMonsterRefresh(MonsterRefreshS2CRPC owner) =>
            _monsterRefresh.EnsureManaged(owner, () => owner.OnMonsterRefreshS2CServerCallBackAsync, w => owner.OnMonsterRefreshS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(MonsterRefreshed, m); return orig(m, err, d); });

        private void InstallSkillMoveEffect(HeroSkillMoveEffectS2CRPC owner) =>
            _skillMoveEffect.EnsureManaged(owner, () => owner.OnHeroSkillMoveEffectS2CServerCallBackAsync, w => owner.OnHeroSkillMoveEffectS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(SkillMoveEffectsQueued, m); return orig(m, err, d); });

        private void InstallBossSleep(BossSleepS2CRPC owner) =>
            _bossSleep.EnsureManaged(owner, () => owner.OnBossSleepS2CServerCallBackAsync, w => owner.OnBossSleepS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(BossSleepReceived, m); return orig(m, err, d); });

        private void InstallMapEvent(MapEventS2CRPC owner) =>
            _mapEvent.EnsureManaged(owner, () => owner.OnMapEventS2CServerCallBackAsync, w => owner.OnMapEventS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(MapEventReceived, m); return orig(m, err, d); });

        private void InstallLandBuffs(LandBuffsS2CRPC owner) =>
            _landBuffs.EnsureManaged(owner, () => owner.OnLandBuffsS2CServerCallBackAsync, w => owner.OnLandBuffsS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(LandBuffsReceived, m); return orig(m, err, d); });

        private void InstallLandTypeChange(LandTypeChangeS2CRPC owner) =>
            _landTypeChange.EnsureManaged(owner, () => owner.OnLandTypeChangeS2CServerCallBackAsync, w => owner.OnLandTypeChangeS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(LandTypeChangeReceived, m); return orig(m, err, d); });

        private void InstallStopOrContinue(StopOrContinueS2CRPC owner) =>
            _stopOrContinue.EnsureManaged(owner, () => owner.OnStopOrContinueS2CServerCallBackAsync, w => owner.OnStopOrContinueS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (err == 0 && m != null) SafeInvoke(StopOrContinueReceived, m); return orig(m, err, d); });

        private void InstallRunningGame(RunningGameS2CRPC owner) =>
            _runningGame.EnsureManaged(owner, () => owner.OnRunningGameS2CServerCallBackAsync, w => owner.OnRunningGameS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (TryExtractRunningRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room); return orig(m, err, d); });

        private void InstallSyncRoom(SyncRoomS2CRPC owner) =>
            _syncRoom.EnsureManaged(owner, () => owner.OnSyncRoomS2CServerCallBackAsync, w => owner.OnSyncRoomS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (TryExtractSyncRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room); return orig(m, err, d); });

        private void InstallWatchRefreshRoom(WatchRefreshRoomStateS2CRPC owner) =>
            _watchRefreshRoom.EnsureManaged(owner, () => owner.OnWatchRefreshRoomStateS2CServerCallBackAsync, w => owner.OnWatchRefreshRoomStateS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (TryExtractWatchRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room); return orig(m, err, d); });

        private void InstallReplaySnapshot(ReplaySnapshotS2CRPC owner) =>
            _replaySnapshot.EnsureManaged(owner, () => owner.OnReplaySnapshotS2CServerCallBackAsync, w => owner.OnReplaySnapshotS2CServerCallBackAsync = w,
                orig => (m, err, d) => { if (TryExtractReplaySnapshotRoom(m, err, out var room)) SafeInvoke(ReplaySnapshotReceived, room); return orig(m, err, d); });

        public void Unhook()
        {
            try
            {
                // Restore every tracked owner binding directly (even if NetManager.RPC already rotated or nulled out!).
                _actionStart.RestoreAll();
                _roundStart.RestoreAll();
                _gameRoundChange.RestoreAll();
                _throwDice.RestoreAll();
                _monsterPursuit.RestoreAll();
                _mapIndexChange.RestoreAll();
                _monsterRefresh.RestoreAll();
                _skillMoveEffect.RestoreAll();
                _bossSleep.RestoreAll();
                _mapEvent.RestoreAll();
                _landBuffs.RestoreAll();
                _landTypeChange.RestoreAll();
                _stopOrContinue.RestoreAll();
                _runningGame.RestoreAll();
                _syncRoom.RestoreAll();
                _watchRefreshRoom.RestoreAll();
                _replaySnapshot.RestoreAll();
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

        internal static bool TryExtractReplaySnapshotRoom(ReplaySnapshotS2C m, int err, out party.model.Room room)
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
