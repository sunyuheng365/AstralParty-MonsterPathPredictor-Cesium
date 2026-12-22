#if HAS_GAME_REFS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MonsterPathPredictor.Config;
using MonsterPathPredictor.Runtime;
using party.protocol;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    [Collection("PlatformProfileState")]
    public sealed class LoaderReviewTests
    {
        private sealed class FakeHub : IDisposable
        {
            public static readonly Dictionary<Type, Delegate> Active = new Dictionary<Type, Delegate>();
            public static int FailAfter;
            private readonly Type _model;
            private FakeHub(Type model) { _model = model; }

            public static IDisposable Subscribe<TRpc, TModel>(Action<TModel, int, bool> callback, string label = null)
            {
                if (Active.Count == FailAfter || typeof(TRpc).Name != typeof(TModel).Name + "RPC" ||
                    label != "MonsterPathPredictor") throw new InvalidOperationException();
                Active.Add(typeof(TModel), callback);
                return new FakeHub(typeof(TModel));
            }

            public void Dispose() => Active.Remove(_model);
        }

        [Fact]
        public void Hub_BindsAllRoutesOnce_ForwardsSuccessAndRollsBackPartialSubscriptions()
        {
            var bridge = new RpcProtocolHookBridge();
            var binder = RpcProtocolHookBridge.BindHub(typeof(FakeHub));
            Assert.Null(RpcProtocolHookBridge.BindHub(typeof(object)));
            Assert.NotNull(binder);
            FakeHub.FailAfter = 5;
            Assert.False(bridge.TrySubscribeAll(binder));
            Assert.Empty(FakeHub.Active);
            FakeHub.FailAfter = -1;
            try
            {
                Assert.True(bridge.TrySubscribeAll(binder));
                bridge.EnsureHooked(force: true);
                Assert.Equal(17, FakeHub.Active.Count);
                int seen = 0;
                bridge.ActionStarted += _ => seen++;
                var callback = (Action<ActionStartNotifyS2C, int, bool>)FakeHub.Active[typeof(ActionStartNotifyS2C)];
                callback(new ActionStartNotifyS2C(), -1, true);
                callback(null, 0, true);
                callback(new ActionStartNotifyS2C(), 0, false);
                Assert.Equal(1, seen);
            }
            finally { bridge.Unhook(); }
            Assert.Empty(FakeHub.Active);
            bridge.Unhook();
        }

        private sealed class Wrapper
        {
            public Delegate Previous;
            public void Run() => ((Action)Previous)();
        }

        private static Action Capture(Action original) => () => original();

        [Fact]
        public void NestedWrappers_UnwrapActionLogic_DetectManagedHookAndDeactivateOnUnload()
        {
            var logic = (GameLogic.ActionLogic)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.ActionLogic));
            var hub = new Wrapper { Previous = (Func<Type>)logic.GetType };
            Assert.Same(logic, RpcProtocolHookBridge.FindActionLogicTarget(Capture(hub.Run)));
            hub.Previous = (Action)hub.Run;
            Assert.Null(RpcProtocolHookBridge.FindActionLogicTarget(Capture(hub.Run)));

            var type = typeof(RpcProtocolHookBridge).GetNestedType("Slot`1", BindingFlags.NonPublic).MakeGenericType(typeof(Action));
            var slot = Activator.CreateInstance(type);
            int calls = 0, observed = 0;
            var owner = new CallbackOwner { Handler = () => calls++ };
            Func<Action, Func<bool>, Action> wrap = (previous, active) => () =>
            {
                if (active()) observed++;
                previous();
            };
            var args = new object[] { owner, nameof(owner.Handler), (Func<Action>)(() => owner.Handler), wrap };
            type.GetMethod("InstallLegacy").Invoke(slot, args);
            hub.Previous = owner.Handler;
            var outer = owner.Handler = Capture(hub.Run);
            Assert.True((bool)type.GetMethod("IsAlreadyInstalled").Invoke(slot, new object[] { owner, outer }));
            type.GetMethod("InstallLegacy").Invoke(slot, args);
            Assert.Same(outer, owner.Handler);
            owner.Handler();
            type.GetMethod("DetachAllManaged").Invoke(slot, null);
            owner.Handler();
            Assert.Equal(2, calls);
            Assert.Equal(1, observed);
        }

        private sealed class CallbackOwner { public Action Handler; }

        [Fact]
        public void LegacyProbe_WaitsAFullSecondAndHonorsForce()
        {
            var bridge = new RpcProtocolHookBridge();
            Assert.True(bridge.ShouldProbe(0, false));
            Assert.False(bridge.ShouldProbe(0.999, false));
            Assert.True(bridge.ShouldProbe(1, false));
            Assert.True(bridge.ShouldProbe(1.1, true));
            Assert.False(bridge.ShouldProbe(2, false));
            Assert.True(bridge.ShouldProbe(2.1, false));
        }

        [Fact]
        public void Focus_UsesEitherSourceAndToleratesUnavailableHelpers()
        {
            Assert.True(MonsterPicker.TextInputFocused(() => true, () => false));
            Assert.True(MonsterPicker.TextInputFocused(() => false, () => true));
            Assert.True(MonsterPicker.TextInputFocused(null, () => true));
            Assert.True(MonsterPicker.TextInputFocused(() => throw new MissingMethodException(), () => true));
            Assert.False(MonsterPicker.TextInputFocused(null, () => throw new TypeLoadException()));
            Assert.False(MonsterPicker.TextInputFocused(() => false, () => false));
        }

        [Fact]
        public void OverlayRetry_DesktopDoesNotProbeAndroidApi()
        {
            int probes = 0;
            var bridge = new MobileOverlayBridge();
            MobileOverlayBridge.TestApiTypeResolver = () => { probes++; return null; };
            try
            {
                PlatformProfile.TestOverrideIsMobile = false;
                for (int i = 0; i < 3; i++)
                    Assert.False(bridge.TryRegisterWithThrottle(i * 30, null, null, null, null, null, null, null, null));
                Assert.Equal(0, probes);
            }
            finally
            {
                PlatformProfile.TestOverrideIsMobile = null;
                MobileOverlayBridge.TestApiTypeResolver = null;
            }
        }

        [Fact]
        public void Manifest_SidecarControllerAndPermissionsMatch()
        {
            var type = typeof(MonsterPathController);
            var manifest = type.Assembly.GetCustomAttributesData().Single(a => a.AttributeType.Name == "ModManifestAttribute");
            var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src/MonsterPathPredictor/MonsterPathPredictor.json")));
            var json = doc.RootElement;
            Assert.Equal(233, json.GetProperty("permissions").GetInt32());
            Assert.Equal(233, Convert.ToInt32(manifest.NamedArguments.Single(a => a.MemberName == "Permissions").TypedValue.Value));
            var controller = (MonsterPathController)RuntimeHelpers.GetUninitializedObject(type);
            Assert.Equal(controller.Description, json.GetProperty("description").GetString());
            Assert.Equal(controller.Description, manifest.ConstructorArguments[3].Value);
            Assert.Equal("4.1.14", json.GetProperty("sdkVersion").GetString());
        }

        [Fact]
        public void StrictInt_DecimalBoundariesRejectFractionAndOverflow()
        {
            var method = typeof(PredictorConfig).GetMethod("TryConvertStrictInt", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (decimal value in new[] { -2147483649m, -2147483648m, 0.5m, 2147483647m, 2147483648m })
            {
                object[] args = { value, 0 };
                bool ok = (bool)method.Invoke(null, args);
                Assert.Equal(value == int.MinValue || value == int.MaxValue, ok);
                if (ok) Assert.Equal(value, Convert.ToDecimal(args[1]));
            }
        }
    }
}
#endif
