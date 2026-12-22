using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using CesiumLoader.SDK.Runtime;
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

        private static readonly MethodInfo HubSubscribe = ProbeHub();
        private readonly List<IDisposable> _subscriptions = new List<IDisposable>(17);
        private bool _useLegacy;
        private double _nextProbe;
        private Delegate _lastMoveCallback;
        private object _lastActionLogic;
        private double _nextLogicCheck;

        private static MethodInfo ProbeHub()
        {
            try { return BindHub(RuntimeAssemblyService.FindType("CesiumLoader.SDK.Networking.RpcCallbackHub")); }
            catch { return null; }
        }

        internal static MethodInfo BindHub(Type type)
        {
            if (type == null) return null;
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.Name != "Subscribe" || !method.IsGenericMethodDefinition ||
                    method.ReturnType != typeof(IDisposable)) continue;
                var args = method.GetGenericArguments();
                var ps = method.GetParameters();
                if (args.Length != 2 || ps.Length != 2 || ps[1].ParameterType != typeof(string)) continue;
                var observer = ps[0].ParameterType;
                if (!observer.IsGenericType || observer.GetGenericTypeDefinition() != typeof(Action<,,>)) continue;
                var types = observer.GetGenericArguments();
                if (types[0] == args[1] && types[1] == typeof(int) && types[2] == typeof(bool))
                    return method;
            }
            return null;
        }

        private void Subscribe<TRpc, TModel>(MethodInfo method, Action<TModel, int, bool> callback)
        {
            var closed = method.MakeGenericMethod(typeof(TRpc), typeof(TModel));
            var subscription = closed.Invoke(null, new object[] { callback, "MonsterPathPredictor" }) as IDisposable;
            if (subscription == null || subscription.GetType().Name == "NoopDisposable")
                throw new InvalidOperationException("RPC subscription unavailable: " + typeof(TRpc).Name);
            _subscriptions.Add(subscription);
        }

        internal bool TrySubscribeAll(MethodInfo method)
        {
            if (_subscriptions.Count != 0) return true;
            if (method == null) return false;
            try
            {
                Subscribe<ActionStartNotifyS2CRPC, ActionStartNotifyS2C>(method, ObserveActionStart);
                Subscribe<RoundStartS2CRPC, RoundStartS2C>(method, ObserveRoundStart);
                Subscribe<GameRoundChangeS2CRPC, GameRoundChangeS2C>(method, ObserveGameRoundChange);
                Subscribe<ThrowDiceS2CRPC, ThrowDiceS2C>(method, ObserveThrowDice);
                Subscribe<MonsterPursuitS2CRPC, MonsterPursuitS2C>(method, ObserveMonsterPursuit);
                Subscribe<MapIndexChangeS2CRPC, MapIndexChangeS2C>(method, ObserveMapIndexChange);
                Subscribe<MonsterRefreshS2CRPC, MonsterRefreshS2C>(method, ObserveMonsterRefresh);
                Subscribe<HeroSkillMoveEffectS2CRPC, HeroSkillMoveEffectS2C>(method, ObserveSkillMoveEffect);
                Subscribe<BossSleepS2CRPC, BossSleepS2C>(method, ObserveBossSleep);
                Subscribe<MapEventS2CRPC, MapEventS2C>(method, ObserveMapEvent);
                Subscribe<LandBuffsS2CRPC, LandBuffsS2C>(method, ObserveLandBuffs);
                Subscribe<LandTypeChangeS2CRPC, LandTypeChangeS2C>(method, ObserveLandTypeChange);
                Subscribe<StopOrContinueS2CRPC, StopOrContinueS2C>(method, ObserveStopOrContinue);
                Subscribe<RunningGameS2CRPC, RunningGameS2C>(method, ObserveRunningGame);
                Subscribe<SyncRoomS2CRPC, SyncRoomS2C>(method, ObserveSyncRoom);
                Subscribe<WatchRefreshRoomStateS2CRPC, WatchRefreshRoomStateS2C>(method, ObserveWatchRefreshRoom);
                Subscribe<ReplaySnapshotS2CRPC, ReplaySnapshotS2C>(method, ObserveReplaySnapshot);
                return true;
            }
            catch
            {
                DisposeSubscriptions();
                return false;
            }
        }

        private void DisposeSubscriptions()
        {
            foreach (var sub in _subscriptions)
            {
                try { sub.Dispose(); } catch { }
            }
            _subscriptions.Clear();
        }

        public object CurrentActionLogic
        {
            get
            {
                try
                {
                    Delegate callback = TryGetRpc()?.HeroSkillMoveEffectS2C?.OnHeroSkillMoveEffectS2CServerCallBackAsync;
                    if (callback == null) callback = _skillMoveEffect.Original;
                    double now = PlatformProfile.MonotonicSeconds();
                    if (!ReferenceEquals(callback, _lastMoveCallback) || now >= _nextLogicCheck)
                    {
                        _lastActionLogic = FindActionLogicTarget(callback);
                        _lastMoveCallback = callback;
                        _nextLogicCheck = now + 1.0;
                    }
                    return _lastActionLogic;
                }
                catch { return null; }
            }
        }

        internal static object FindActionLogicTarget(Delegate callback) => Search(callback, null);

        // The SDK SlotWrapper holds Delegate Previous. Other mods capture their previous
        // callback in display classes or use a delegate as the target of Invoke.
        private static object Search(Delegate root, Delegate needle)
        {
            if (root == null) return null;
            try { return Visit(root, needle, new HashSet<object>(Identity.Instance), 0); }
            catch { return null; }
        }

        private sealed class Identity : IEqualityComparer<object>
        {
            public static readonly Identity Instance = new Identity();
            bool IEqualityComparer<object>.Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
        }

        private static object Visit(object value, Delegate needle, HashSet<object> visited, int depth)
        {
            if (value == null || depth > 24 || visited.Count >= 128 || !visited.Add(value)) return null;
            if (value is GameLogic.ActionLogic) return needle == null ? value : null;
            if (value is Delegate callback)
            {
                if (needle != null && callback.Equals(needle)) return callback;
                var list = callback.GetInvocationList();
                if (list.Length == 1) return Visit(callback.Target, needle, visited, depth + 1);
                foreach (var item in list)
                {
                    var hit = Visit(item, needle, visited, depth + 1);
                    if (hit != null) return hit;
                }
                return null;
            }

            const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type type = value.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(fields))
                {
                    try
                    {
                        Type ft = field.FieldType;
                        if (ft.IsValueType || ft == typeof(string)) continue;
                        object child = field.GetValue(value);
                        if (!(child is Delegate) && !(child is GameLogic.ActionLogic) &&
                            !ft.Name.Contains("DisplayClass") && !ft.Name.Contains("AnonStorey")) continue;
                        var hit = Visit(child, needle, visited, depth + 1);
                        if (hit != null) return hit;
                    }
                    catch { }
                }
            }
            return null;
        }

        private sealed class Slot<TDelegate> where TDelegate : Delegate
        {
            private sealed class Binding
            {
                public object Owner;
                public TDelegate Original;
                public TDelegate Wrapped;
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
                    if (ReferenceEquals(current, active.Wrapped))
                        return true;
                    if (Search(current, active.Wrapped) != null)
                    {
                        return true;
                    }
                    return false;
                }
                for (int i = 0; i < _bindings.Count; i++)
                {
                    var b = _bindings[i];
                    if (ReferenceEquals(b.Owner, owner) && b.Wrapped != null)
                    {
                        if (ReferenceEquals(current, b.Wrapped) || Search(current, b.Wrapped) != null)
                        {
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

            // SDK 4.1.14 only. Resolve the exact typed field once per installation.
            // A wrapper captured inside another mod cannot safely be removed from its
            // closure. Deactivate it when ownership changes or the bridge is unloaded.
            public void InstallLegacy(object owner, string name, Func<TDelegate> getter,
                Func<TDelegate, Func<bool>, TDelegate> wrap)
            {
                var field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
                if (field == null || field.FieldType != typeof(TDelegate)) return;
                TDelegate installed = null;
                EnsureManaged(owner, getter, next => field.SetValue(owner, next),
                    orig => installed = wrap(orig, () => ReferenceEquals(Wrapped, installed)));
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

        internal bool ShouldProbe(double now, bool force)
        {
            if (!force && now < _nextProbe) return false;
            _nextProbe = now + 1.0;
            return true;
        }

        public void EnsureHooked(bool force = false)
        {
            // The SDK runs its own 1000 ms reapply loop even before NetManager is ready.
            if (_subscriptions.Count != 0) return;
            if (!_useLegacy)
            {
                if (TrySubscribeAll(HubSubscribe)) return;
                _useLegacy = true;
            }
            if (!ShouldProbe(PlatformProfile.MonotonicSeconds(), force)) return;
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

        private void ObserveActionStart(ActionStartNotifyS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(ActionStarted, m);
        }

        private void InstallActionStart(ActionStartNotifyS2CRPC owner) =>
            _actionStart.InstallLegacy(owner, nameof(owner.OnActionStartNotifyS2CServerCallBackAsync), () => owner.OnActionStartNotifyS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveActionStart(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveRoundStart(RoundStartS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(RoundStarted, m);
        }

        private void InstallRoundStart(RoundStartS2CRPC owner) =>
            _roundStart.InstallLegacy(owner, nameof(owner.OnRoundStartS2CServerCallBackAsync), () => owner.OnRoundStartS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveRoundStart(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveGameRoundChange(GameRoundChangeS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(GameRoundChanged, m);
        }

        private void InstallGameRoundChange(GameRoundChangeS2CRPC owner) =>
            _gameRoundChange.InstallLegacy(owner, nameof(owner.OnGameRoundChangeS2CServerCallBackAsync), () => owner.OnGameRoundChangeS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveGameRoundChange(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveThrowDice(ThrowDiceS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(DiceThrown, m);
        }

        private void InstallThrowDice(ThrowDiceS2CRPC owner) =>
            _throwDice.InstallLegacy(owner, nameof(owner.OnThrowDiceS2CServerCallBackAsync), () => owner.OnThrowDiceS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveThrowDice(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveMonsterPursuit(MonsterPursuitS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(MonsterPursuit, m);
        }

        private void InstallMonsterPursuit(MonsterPursuitS2CRPC owner) =>
            _monsterPursuit.InstallLegacy(owner, nameof(owner.OnMonsterPursuitS2CServerCallBackAsync), () => owner.OnMonsterPursuitS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveMonsterPursuit(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveMapIndexChange(MapIndexChangeS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(MapIndexChanged, m);
        }

        private void InstallMapIndexChange(MapIndexChangeS2CRPC owner) =>
            _mapIndexChange.InstallLegacy(owner, nameof(owner.OnMapIndexChangeS2CServerCallBackAsync), () => owner.OnMapIndexChangeS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveMapIndexChange(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveMonsterRefresh(MonsterRefreshS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(MonsterRefreshed, m);
        }

        private void InstallMonsterRefresh(MonsterRefreshS2CRPC owner) =>
            _monsterRefresh.InstallLegacy(owner, nameof(owner.OnMonsterRefreshS2CServerCallBackAsync), () => owner.OnMonsterRefreshS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveMonsterRefresh(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveSkillMoveEffect(HeroSkillMoveEffectS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(SkillMoveEffectsQueued, m);
        }

        private void InstallSkillMoveEffect(HeroSkillMoveEffectS2CRPC owner) =>
            _skillMoveEffect.InstallLegacy(owner, nameof(owner.OnHeroSkillMoveEffectS2CServerCallBackAsync), () => owner.OnHeroSkillMoveEffectS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveSkillMoveEffect(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveBossSleep(BossSleepS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(BossSleepReceived, m);
        }

        private void InstallBossSleep(BossSleepS2CRPC owner) =>
            _bossSleep.InstallLegacy(owner, nameof(owner.OnBossSleepS2CServerCallBackAsync), () => owner.OnBossSleepS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveBossSleep(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveMapEvent(MapEventS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(MapEventReceived, m);
        }

        private void InstallMapEvent(MapEventS2CRPC owner) =>
            _mapEvent.InstallLegacy(owner, nameof(owner.OnMapEventS2CServerCallBackAsync), () => owner.OnMapEventS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveMapEvent(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveLandBuffs(LandBuffsS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(LandBuffsReceived, m);
        }

        private void InstallLandBuffs(LandBuffsS2CRPC owner) =>
            _landBuffs.InstallLegacy(owner, nameof(owner.OnLandBuffsS2CServerCallBackAsync), () => owner.OnLandBuffsS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveLandBuffs(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveLandTypeChange(LandTypeChangeS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(LandTypeChangeReceived, m);
        }

        private void InstallLandTypeChange(LandTypeChangeS2CRPC owner) =>
            _landTypeChange.InstallLegacy(owner, nameof(owner.OnLandTypeChangeS2CServerCallBackAsync), () => owner.OnLandTypeChangeS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveLandTypeChange(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveStopOrContinue(StopOrContinueS2C m, int err, bool dispatch)
        {
            if (err == 0 && m != null) SafeInvoke(StopOrContinueReceived, m);
        }

        private void InstallStopOrContinue(StopOrContinueS2CRPC owner) =>
            _stopOrContinue.InstallLegacy(owner, nameof(owner.OnStopOrContinueS2CServerCallBackAsync), () => owner.OnStopOrContinueS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveStopOrContinue(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveRunningGame(RunningGameS2C m, int err, bool dispatch)
        {
            if (TryExtractRunningRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room);
        }

        private void InstallRunningGame(RunningGameS2CRPC owner) =>
            _runningGame.InstallLegacy(owner, nameof(owner.OnRunningGameS2CServerCallBackAsync), () => owner.OnRunningGameS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveRunningGame(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveSyncRoom(SyncRoomS2C m, int err, bool dispatch)
        {
            if (TryExtractSyncRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room);
        }

        private void InstallSyncRoom(SyncRoomS2CRPC owner) =>
            _syncRoom.InstallLegacy(owner, nameof(owner.OnSyncRoomS2CServerCallBackAsync), () => owner.OnSyncRoomS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveSyncRoom(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveWatchRefreshRoom(WatchRefreshRoomStateS2C m, int err, bool dispatch)
        {
            if (TryExtractWatchRoom(m, err, out var room)) SafeInvoke(FullRoomSnapshotReceived, room);
        }

        private void InstallWatchRefreshRoom(WatchRefreshRoomStateS2CRPC owner) =>
            _watchRefreshRoom.InstallLegacy(owner, nameof(owner.OnWatchRefreshRoomStateS2CServerCallBackAsync), () => owner.OnWatchRefreshRoomStateS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveWatchRefreshRoom(m, err, d);
                    return orig(m, err, d);
                });

        private void ObserveReplaySnapshot(ReplaySnapshotS2C m, int err, bool dispatch)
        {
            if (TryExtractReplaySnapshotRoom(m, err, out var room)) SafeInvoke(ReplaySnapshotReceived, room);
        }

        private void InstallReplaySnapshot(ReplaySnapshotS2CRPC owner) =>
            _replaySnapshot.InstallLegacy(owner, nameof(owner.OnReplaySnapshotS2CServerCallBackAsync), () => owner.OnReplaySnapshotS2CServerCallBackAsync,
                (orig, active) => (m, err, d) =>
                {
                    if (active()) ObserveReplaySnapshot(m, err, d);
                    return orig(m, err, d);
                });

        public void Unhook()
        {
            DisposeSubscriptions();
            _lastActionLogic = null;
            _lastMoveCallback = null;
            _useLegacy = false;
            _nextProbe = 0;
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
