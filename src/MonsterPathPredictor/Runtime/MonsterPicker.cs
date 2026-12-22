using System;
using System.Runtime.CompilerServices;
using CesiumLoader.SDK.Runtime;
using System.Collections.Generic;
using CesiumLoader.SDK.Engine;
using CesiumLoader.SDK.Inputs;
using FairyGUI;
using UnityEngine;
using MonsterPathPredictor.Config;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Handles clicking anywhere on a monster's rendered sprite (with stacked-monster disambiguation)
    /// and toggling the monster picker popup or clearing selection via hotkeys.
    /// </summary>
    internal sealed class MonsterPicker
    {
        private const float DragThresholdPx = 8f;
        private const float TouchDragThresholdPx = 18f;
        private const float BoardTilePickRadiusPx = 44f;
        private const float TouchBoardTilePickRadiusPx = 56f;
        private const float TouchMinMonsterClickRadiusPx = 36f;

        private readonly PointerClickTracker _clickTrackerDesktop = new PointerClickTracker(DragThresholdPx);
        private readonly PointerClickTracker _clickTrackerTouch = new PointerClickTracker(TouchDragThresholdPx);
        private readonly PointerClickTracker _rightClickTracker = new PointerClickTracker(DragThresholdPx);
        private readonly List<ProjectedBoardTile> _tileProjBuf = new List<ProjectedBoardTile>(96);
        private bool _multiTouchSuppressUntilZero;
        private int _lastProcessedFrame = -1;
        private int _downHitSpawnSeq;
        private int _downLayoutGen = -1;
        private long _downVirtualPickPlayerId;
        private long _rightDownPlayerId;
        private int _rightDownLayoutGen;
        private string _cachedPickerHotkeyStr;
        private bool _cachedPickerKeyValid;
        private KeyCode _cachedPickerKey;
        private string _cachedClearHotkeyStr;
        private bool _cachedClearKeyValid;
        private KeyCode _cachedClearKey;

        internal static float ComputeEffectiveDragThresholdPx(bool isTouch)
            => isTouch ? TouchDragThresholdPx : DragThresholdPx;

        internal static float ComputeEffectiveBoardTilePickRadiusPx(bool isTouch)
            => isTouch ? TouchBoardTilePickRadiusPx : BoardTilePickRadiusPx;

        internal static float ComputeEffectiveMonsterClickRadius(float baseRadius, bool isTouch)
            => isTouch ? Math.Max(baseRadius, TouchMinMonsterClickRadiusPx) : baseRadius;

        public void CancelPendingPointer()
        {
            _clickTrackerDesktop.Reset();
            _clickTrackerTouch.Reset();
            _downHitSpawnSeq = 0;
            _downLayoutGen = -1;
            _downVirtualPickPlayerId = 0;
            CancelRightClickOnly();
        }

        public void CancelRightClickOnly()
        {
            _rightClickTracker.Reset();
            _rightDownPlayerId = 0;
            _rightDownLayoutGen = -1;
        }

        public bool ProcessInput(
            GComponent layer,
            Camera camera,
            BoardGraph board,
            MonsterStateTracker tracker,
            IReadOnlyList<LiveMonsterInfo> monsters,
            PredictorSettings settings,
            MonsterPickerPopup popup,
            bool virtualBoardPickArmed,
            long activeVirtualPlayerId,
            int layoutGeneration,
            long currentSelectedMonsterId,
            int currentSelectedSpawnSeq,
            out long candidateMonsterId,
            out int candidateMonsterSpawnSeq,
            out long expectedDeselectMonsterId,
            out int gestureLayoutGeneration,
            out int pickedVirtualLandId,
            out long pickedVirtualPlayerId,
            out bool clearVirtualRequested)
        {
            candidateMonsterId = currentSelectedMonsterId;
            candidateMonsterSpawnSeq = currentSelectedSpawnSeq;
            expectedDeselectMonsterId = 0;
            gestureLayoutGeneration = layoutGeneration;
            pickedVirtualLandId = -1;
            pickedVirtualPlayerId = 0;
            clearVirtualRequested = false;

            int frame = UnityTime.FrameCount;
            if (frame == _lastProcessedFrame) return false;
            _lastProcessedFrame = frame;

            // 1. Toggle monster picker popup hotkey (default F10): cancel any in-flight gestures so
            //    releasing a mouse button after opening/closing the popup never leaks onto the board.
            if (IsCachedHotkeyDown(settings.PickerHotkey, ref _cachedPickerHotkeyStr, ref _cachedPickerKeyValid, ref _cachedPickerKey))
            {
                CancelPendingPointer();
                popup?.Toggle();
                return false;
            }

            // 2. Clear hotkey (default Escape): cancel any in-flight pointer gesture so releasing the mouse
            //    cannot immediately re-select a monster, then close popup first if open, otherwise clear selection,
            //    otherwise clear active virtual overrides.
            if (IsCachedHotkeyDown(settings.ClearHotkey, ref _cachedClearHotkeyStr, ref _cachedClearKeyValid, ref _cachedClearKey))
            {
                CancelPendingPointer();
                if (popup != null && popup.IsEffectivelyVisible)
                {
                    popup.Hide();
                    return false;
                }
                if (currentSelectedMonsterId != 0)
                {
                    candidateMonsterId = 0;
                    candidateMonsterSpawnSeq = 0;
                    return true;
                }
                clearVirtualRequested = true;
                return false;
            }

            // 2b. Multi-touch pinch/zoom guard: cancel any in-flight selection or tile-pick gesture
            //     whenever 2+ fingers touch the screen and keep suppressing until all fingers lift.
            int touchCount = ReadActiveTouchCount();
            if (touchCount >= 2)
            {
                _multiTouchSuppressUntilZero = true;
                CancelPendingPointer();
                return false;
            }
            if (_multiTouchSuppressUntilZero)
            {
                bool anyHeld = InputService.IsMouseButtonHeld(0) || InputService.IsMouseButtonHeld(1);
                if (touchCount == 0 && !anyHeld)
                {
                    _multiTouchSuppressUntilZero = false;
                }
                else
                {
                    CancelPendingPointer();
                    return false;
                }
            }

            bool isTouchMode = PlatformProfile.IsTouchPrimary;
            bool touchVirtualPickActive = isTouchMode && virtualBoardPickArmed && activeVirtualPlayerId != 0 && board != null && camera != null;

            // 3. Optional right-click board tile placement on desktop when virtual-move board picking is armed
            if (!isTouchMode && virtualBoardPickArmed && activeVirtualPlayerId != 0 && board != null && camera != null)
            {
                pickedVirtualLandId = ProcessRightClickTilePick(layer, camera, board, popup, activeVirtualPlayerId, layoutGeneration, out pickedVirtualPlayerId);
            }
            else if (_rightClickTracker.IsTracking || _rightDownPlayerId != 0)
            {
                _rightClickTracker.Reset();
                _rightDownPlayerId = 0;
                _rightDownLayoutGen = -1;
            }

            var clickTracker = isTouchMode ? _clickTrackerTouch : _clickTrackerDesktop;
            bool isDown = InputService.IsMouseButtonPressed(0);
            bool isHeld = InputService.IsMouseButtonHeld(0);
            bool isUp = InputService.IsMouseButtonReleased(0);

            if (!isDown && !isHeld && !isUp && !clickTracker.IsTracking)
                return false;

            // Cancel in-flight left-click / tap if board layout or virtual-pick ownership changed mid-gesture.
            if (clickTracker.IsTracking &&
                ((_downLayoutGen >= 0 && _downLayoutGen != layoutGeneration) ||
                 (_downVirtualPickPlayerId != 0 && (!touchVirtualPickActive || _downVirtualPickPlayerId != activeVirtualPlayerId))))
            {
                CancelPendingPointer();
                if (!isDown) return false;
            }

            bool hasPos = TryGetStageAndLayerMouse(layer, out Vector2 stagePos, out Vector2 localPos);

            bool blockedOnDown = false;
            long downHitId = 0;
            if (isDown && hasPos)
            {
                // Ignore clicks starting inside our own picker popup, floating touch buttons/bars, or blocking game UI
                if ((popup != null && popup.ContainsStagePoint(stagePos)) ||
                    IsPointerOverBlockingUi())
                {
                    blockedOnDown = true;
                    _downHitSpawnSeq = 0;
                    _downLayoutGen = -1;
                    _downVirtualPickPlayerId = 0;
                }
                else if (touchVirtualPickActive)
                {
                    _downHitSpawnSeq = 0;
                    _downLayoutGen = layoutGeneration;
                    _downVirtualPickPlayerId = activeVirtualPlayerId;
                }
                else
                {
                    // Snapshot hit, incarnation SpawnSequence, and layoutGeneration right on MouseDown so clicking
                    // a fast-moving monster resolves accurately on MouseUp without following an ID respawn or board swap!
                    downHitId = HitTestMonsters(layer, camera, tracker, monsters, localPos, settings);
                    _downHitSpawnSeq = FindSpawnSequence(monsters, downHitId);
                    _downLayoutGen = layoutGeneration;
                    _downVirtualPickPlayerId = 0;
                }
            }

            int capturedDownSpawnSeq = _downHitSpawnSeq;
            int capturedDownLayoutGen = _downLayoutGen;
            long capturedVirtualOwner = _downVirtualPickPlayerId;

            // Track pointer displacement in layer-local coordinates so DragThresholdPx matches
            // ClickRadius and sprite hitboxes consistently across all FairyGUI GRoot scale factors.
            var outcome = clickTracker.Update(
                isDownThisFrame: isDown,
                isHeld: isHeld,
                isUpThisFrame: isUp,
                hasPosition: hasPos,
                position: hasPos ? new Point2(localPos.x, localPos.y) : default,
                blockedByUiOnDown: blockedOnDown,
                downHitMonsterId: downHitId);

            if (!clickTracker.IsTracking)
            {
                _downHitSpawnSeq = 0;
                _downLayoutGen = -1;
                _downVirtualPickPlayerId = 0;
            }
            if (!outcome.IsBoardClick) return false;

            // Reject releases that land inside our popup, floating touch controls/banners, or blocking game UI.
            if (hasPos && ((popup != null && popup.ContainsStagePoint(stagePos)) || IsPointerOverBlockingUi()))
            {
                return false;
            }

            // Touch virtual-move mode: single tap on board places the selected virtual player continuously.
            if (capturedVirtualOwner != 0)
            {
                if (!touchVirtualPickActive || capturedVirtualOwner != activeVirtualPlayerId || capturedDownLayoutGen != layoutGeneration)
                    return false;
                int landId = HitTestBoardTile(layer, camera, board, localPos);
                if (landId >= 0)
                {
                    pickedVirtualLandId = landId;
                    pickedVirtualPlayerId = capturedVirtualOwner;
                }
                return false;
            }

            // Revalidate MouseDown hit against the LIVE roster and captured incarnation SpawnSequence.
            // Check live state directly even if the ID transiently left the rendered list (e.g. duplicate conflict),
            // and exclude any dead/replaced captured ID from fallback hit-testing so a same-ID respawn at the same
            // pixel cannot hijack a press that targeted the old incarnation!
            bool startedOnMonster = outcome.DownHitMonsterId != 0;
            long hitMonsterId = 0;
            int hitSpawnSeq = 0;
            bool liveLookupIndeterminate = false;
            long excludedReplacementId = 0;
            if (startedOnMonster)
            {
                var liveCheck = tracker != null
                    ? tracker.CheckMonsterLiveAndEligibleWithIncarnation(outcome.DownHitMonsterId, settings.AllowNonAggressiveMonsters, capturedDownSpawnSeq)
                    : MonsterStateTracker.CheckMonsterLiveAndEligible(outcome.DownHitMonsterId, settings.AllowNonAggressiveMonsters);
                if (liveCheck == LiveMonsterCheckResult.Indeterminate)
                {
                    liveLookupIndeterminate = true;
                }
                else if (liveCheck == LiveMonsterCheckResult.Eligible &&
                         IsMonsterEligible(monsters, outcome.DownHitMonsterId, capturedDownSpawnSeq, settings))
                {
                    hitMonsterId = outcome.DownHitMonsterId;
                    hitSpawnSeq = capturedDownSpawnSeq;
                }
                else
                {
                    // Captured incarnation is gone/ineligible: exclude its ID from fallback so a respawned
                    // replacement with the same ID at the same spot is never selected by this press!
                    excludedReplacementId = outcome.DownHitMonsterId;
                }
            }
            if (hitMonsterId == 0 && !liveLookupIndeterminate)
            {
                // Fallback hit test filters candidates through live eligibility so a dead foreground sprite
                // never hides a living stacked monster underneath it!
                hitMonsterId = HitTestMonsters(layer, camera, tracker, monsters, localPos, settings, requireLiveEligible: true, out liveLookupIndeterminate, excludedMonsterId: excludedReplacementId);
                hitSpawnSeq = FindSpawnSequence(monsters, hitMonsterId);
            }
            if (liveLookupIndeterminate)
            {
                // Indeterminate live roster lookup must NEVER masquerade as an empty-board click!
                return false;
            }

            long nextSelected;
            int nextSpawnSeq;
            if (hitMonsterId != 0)
            {
                bool sameIncarnation = hitMonsterId == currentSelectedMonsterId &&
                                       (currentSelectedSpawnSeq <= 0 || hitSpawnSeq <= 0 || hitSpawnSeq == currentSelectedSpawnSeq);
                if (sameIncarnation)
                {
                    nextSelected = 0;
                    nextSpawnSeq = 0;
                    expectedDeselectMonsterId = hitMonsterId;
                    candidateMonsterSpawnSeq = hitSpawnSeq;
                }
                else
                {
                    nextSelected = hitMonsterId;
                    nextSpawnSeq = hitSpawnSeq;
                }
            }
            else if (startedOnMonster)
            {
                // Press started on a monster whose incarnation became stale/replaced with no eligible stacked
                // fallback underneath -> cancel the gesture rather than treating it as an empty-board click
                // that would clear an unrelated selection!
                return false;
            }
            else
            {
                nextSelected = settings.ClearOnEmptyClick ? 0 : currentSelectedMonsterId;
                nextSpawnSeq = nextSelected != 0 ? currentSelectedSpawnSeq : 0;
            }

            if (nextSelected != currentSelectedMonsterId || nextSpawnSeq != currentSelectedSpawnSeq)
            {
                candidateMonsterId = nextSelected;
                if (expectedDeselectMonsterId == 0) candidateMonsterSpawnSeq = nextSpawnSeq;
                gestureLayoutGeneration = capturedDownLayoutGen >= 0 ? capturedDownLayoutGen : layoutGeneration;
                return true;
            }

            return false;
        }

        private int ProcessRightClickTilePick(
            GComponent layer,
            Camera camera,
            BoardGraph board,
            MonsterPickerPopup popup,
            long activeVirtualPlayerId,
            int layoutGeneration,
            out long targetPlayerId)
        {
            targetPlayerId = 0;
            bool isDown = InputService.IsMouseButtonPressed(1);
            bool isHeld = InputService.IsMouseButtonHeld(1);
            bool isUp = InputService.IsMouseButtonReleased(1);

            if (!isDown && !isHeld && !isUp && !_rightClickTracker.IsTracking)
                return -1;

            // Cancel in-flight right-click if the edited player or board layout changed mid-gesture.
            if (_rightClickTracker.IsTracking &&
                (_rightDownPlayerId != activeVirtualPlayerId || _rightDownLayoutGen != layoutGeneration))
            {
                _rightClickTracker.Reset();
                _rightDownPlayerId = 0;
                _rightDownLayoutGen = -1;
                if (!isDown) return -1;
            }

            bool hasPos = TryGetStageAndLayerMouse(layer, out Vector2 stagePos, out Vector2 localPos);

            bool blockedOnDown = false;
            if (isDown && hasPos)
            {
                if ((popup != null && popup.ContainsStagePoint(stagePos)) ||
                    IsPointerOverBlockingUi())
                {
                    blockedOnDown = true;
                }
                else
                {
                    _rightDownPlayerId = activeVirtualPlayerId;
                    _rightDownLayoutGen = layoutGeneration;
                }
            }

            var outcome = _rightClickTracker.Update(
                isDownThisFrame: isDown,
                isHeld: isHeld,
                isUpThisFrame: isUp,
                hasPosition: hasPos,
                position: hasPos ? new Point2(localPos.x, localPos.y) : default,
                blockedByUiOnDown: blockedOnDown,
                downHitMonsterId: 0);

            if (!outcome.IsBoardClick)
            {
                if (!_rightClickTracker.IsTracking)
                {
                    _rightDownPlayerId = 0;
                    _rightDownLayoutGen = -1;
                }
                return -1;
            }

            long ownerPlayerId = _rightDownPlayerId;
            int ownerLayoutGen = _rightDownLayoutGen;
            _rightDownPlayerId = 0;
            _rightDownLayoutGen = -1;

            if (!hasPos || ownerPlayerId == 0 || ownerPlayerId != activeVirtualPlayerId || ownerLayoutGen != layoutGeneration)
                return -1;

            // Reject releases landing inside our popup, floating touch widgets, or blocking game UI.
            if ((popup != null && popup.ContainsStagePoint(stagePos)) || IsPointerOverBlockingUi())
                return -1;

            int landId = HitTestBoardTile(layer, camera, board, localPos);
            if (landId >= 0) targetPlayerId = ownerPlayerId;
            return landId;
        }

        internal static void ReadCameraDepthRange(Camera camera, out float nearClip, out float farClip)
        {
            nearClip = 0.01f;
            farClip = float.PositiveInfinity;
            try { ReadClipPlanes(camera, ref nearClip, ref farClip); } catch { }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadClipPlanes(Camera camera, ref float nearClip, ref float farClip)
        {
            if (camera == null) return;
            float near = camera.nearClipPlane;
            if (near > 0 && !float.IsInfinity(near)) nearClip = Math.Max(0.01f, near);
            float far = camera.farClipPlane;
            if (far > nearClip && !float.IsInfinity(far)) farClip = far;
        }

        private static int ReadActiveTouchCount()
        {
            try
            {
                return Stage.inst != null ? Stage.inst.touchCount : 0;
            }
            catch
            {
                return 0;
            }
        }

        private int HitTestBoardTile(
            GComponent layer,
            Camera camera,
            BoardGraph board,
            Vector2 clickLocal)
        {
            var camTr = UnityObject.GetTransform(camera);
            var camPos = TransformService.GetPosition(camTr);
            var camForward = TransformService.GetForward(camTr);
            ReadCameraDepthRange(camera, out float nearClip, out float farClip);

            _tileProjBuf.Clear();
            foreach (var node in board.ActiveNodes())
            {
                if (node == null || node.Disabled) continue;
                // Project at physical board tile surface (node.Y) so visual HeightOffset never shifts hit targets.
                var w = new Vector3(node.X, node.Y, node.Z);
                if (!DashGeometry.IsPointInCameraDepthRange(
                        w.x, w.y, w.z,
                        camPos.x, camPos.y, camPos.z,
                        camForward.x, camForward.y, camForward.z,
                        nearClip, farClip,
                        out double depth))
                {
                    continue;
                }

                Vector2 p = layer.WorldToLocal(w, camera);
                if (float.IsNaN(p.x) || float.IsInfinity(p.x) || float.IsNaN(p.y) || float.IsInfinity(p.y))
                    continue;
                if (p.x < -80f || p.x > layer.width + 80f || p.y < -80f || p.y > layer.height + 80f)
                    continue;

                _tileProjBuf.Add(new ProjectedBoardTile(node.Id, new Point2(p.x, p.y), (float)depth));
            }

            float pickRadius = ComputeEffectiveBoardTilePickRadiusPx(PlatformProfile.IsTouchPrimary);
            return BoardTileHitTester.PickTile(new Point2(clickLocal.x, clickLocal.y), _tileProjBuf, pickRadius);
        }

        private static int FindSpawnSequence(IReadOnlyList<LiveMonsterInfo> monsters, long monsterId)
        {
            if (monsterId == 0 || monsters == null) return 0;
            for (int i = 0; i < monsters.Count; i++)
            {
                var m = monsters[i];
                if (m != null && m.State != null && m.State.MonsterId == monsterId)
                    return m.State.SpawnSequence;
            }
            return 0;
        }

        private static bool IsMonsterEligible(IReadOnlyList<LiveMonsterInfo> monsters, long monsterId, int expectedSpawnSeq, PredictorSettings settings)
        {
            if (monsterId == 0 || monsters == null) return false;
            for (int i = 0; i < monsters.Count; i++)
            {
                var m = monsters[i];
                if (m == null || m.State == null || m.State.MonsterId != monsterId) continue;
                if (expectedSpawnSeq > 0 && m.State.SpawnSequence != expectedSpawnSeq) return false;
                return settings == null || settings.AllowNonAggressiveMonsters || m.State.IsNormalAggressive;
            }
            return false;
        }

        private static readonly Func<bool> SdkFocus = ProbeFocus();

        private static Func<bool> ProbeFocus()
        {
            try
            {
                var helper = RuntimeAssemblyService.FindType("CesiumLoader.SDK.UserInterface.FairyGuiHelper");
                var method = helper?.GetMethod("IsAnyTextInputFocused", Type.EmptyTypes);
                return method != null && method.IsStatic && method.ReturnType == typeof(bool)
                    ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), method) : null;
            }
            catch { return null; }
        }

        internal static bool TextInputFocused(Func<bool> sdk, Func<bool> fallback)
        {
            try { if (sdk != null && sdk()) return true; } catch { }
            try { return fallback(); } catch { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadTextFocus()
        {
            if (Stage.inst?.focus is InputTextField) return true;
            var focus = GRoot.inst?.focus;
            return focus is GTextInput || focus?.displayObject is InputTextField;
        }

        private static bool IsCachedHotkeyDown(string keyName, ref string cachedName, ref bool cachedValid, ref KeyCode cachedCode)
        {
            if (!string.Equals(keyName, cachedName, StringComparison.Ordinal))
            {
                cachedName = keyName;
                cachedValid = PredictorConfig.TryParseValidKeyCode(keyName, out cachedCode);
            }
            return cachedValid && InputService.IsKeyDown(cachedCode) && !TextInputFocused(SdkFocus, ReadTextFocus);
        }

        private static bool IsPointerOverBlockingUi()
        {
            try
            {
                var root = GRoot.inst;
                if (root == null) return false;
                var target = root.touchTarget;
                if (target == null || ReferenceEquals(target, root)) return false;

                string name = target.name ?? string.Empty;
                if (name == "GRoot" || name == "Stage") return false;
                return target.touchable;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetStageAndLayerMouse(GComponent layer, out Vector2 stagePos, out Vector2 localPos)
        {
            stagePos = Vector2.zero;
            localPos = Vector2.zero;
            if (layer == null) return false;

            try
            {
                if (Stage.inst != null)
                {
                    Vector2 sp = Stage.inst.touchPosition;
                    if (!float.IsNaN(sp.x) && !float.IsNaN(sp.y))
                    {
                        stagePos = sp;
                        localPos = layer.GlobalToLocal(sp);
                        return !float.IsNaN(localPos.x) && !float.IsNaN(localPos.y);
                    }
                }
            }
            catch { }

            try
            {
                if (InputService.TryGetMousePosition(out Vector2 unityPos))
                {
                    float stageHeight = Stage.inst != null ? Stage.inst.height : layer.height;
                    if (stageHeight > 1f)
                    {
                        stagePos = new Vector2(unityPos.x, stageHeight - unityPos.y);
                        localPos = layer.GlobalToLocal(stagePos);
                        return !float.IsNaN(localPos.x) && !float.IsNaN(localPos.y);
                    }
                }
            }
            catch { }

            return false;
        }

        private static long HitTestMonsters(
            GComponent layer,
            Camera camera,
            MonsterStateTracker tracker,
            IReadOnlyList<LiveMonsterInfo> monsters,
            Vector2 clickLocal,
            PredictorSettings settings)
        {
            return HitTestMonsters(layer, camera, tracker, monsters, clickLocal, settings, requireLiveEligible: false, out _);
        }

        private static long HitTestMonsters(
            GComponent layer,
            Camera camera,
            MonsterStateTracker tracker,
            IReadOnlyList<LiveMonsterInfo> monsters,
            Vector2 clickLocal,
            PredictorSettings settings,
            bool requireLiveEligible,
            out bool liveLookupIndeterminate,
            long excludedMonsterId = 0)
        {
            liveLookupIndeterminate = false;
            if (monsters == null || monsters.Count == 0 || camera == null) return 0;

            var camTr = UnityObject.GetTransform(camera);
            var camPos = TransformService.GetPosition(camTr);
            var camForward = TransformService.GetForward(camTr);

            var boxes = new List<MonsterHitBox>(monsters.Count);
            for (int i = 0; i < monsters.Count; i++)
            {
                var m = monsters[i];
                if (m == null || m.State == null) continue;
                if (excludedMonsterId != 0 && m.State.MonsterId == excludedMonsterId) continue;
                if (!settings.AllowNonAggressiveMonsters && !m.State.IsNormalAggressive) continue;

                // Refresh live visual bounds right on click so moving/stacked sprites are pixel-accurate
                var bounds = m.CharacterRef != null
                    ? SpriteBoundsReader.Capture(m.CharacterRef, m.FeetWorldPos, camera)
                    : m.VisualBounds;

                if (!TryProjectHitBox(layer, camera, camPos, camForward, m.State.MonsterId, bounds, out var hitBox))
                    continue;

                boxes.Add(hitBox);
            }

            float effectiveClickRadius = ComputeEffectiveMonsterClickRadius(settings.ClickRadius, PlatformProfile.IsTouchPrimary);
            if (!requireLiveEligible)
            {
                return MonsterHitTester.PickMonster(new Point2(clickLocal.x, clickLocal.y), boxes, effectiveClickRadius);
            }

            bool allowNonAgg = settings.AllowNonAggressiveMonsters;
            return MonsterHitTester.PickMonsterWithEligibility(
                new Point2(clickLocal.x, clickLocal.y),
                boxes,
                effectiveClickRadius,
                monsterId =>
                {
                    int expectedSeq = FindSpawnSequence(monsters, monsterId);
                    var chk = tracker != null
                        ? tracker.CheckMonsterLiveAndEligibleWithIncarnation(monsterId, allowNonAgg, expectedSeq)
                        : MonsterStateTracker.CheckMonsterLiveAndEligible(monsterId, allowNonAgg);
                    if (chk == LiveMonsterCheckResult.Eligible) return 1;
                    if (chk == LiveMonsterCheckResult.Indeterminate) return -1;
                    return 0;
                },
                out liveLookupIndeterminate);
        }

        private static void ClipPolygonAgainstPlane(
            List<Vector3> input,
            List<Vector3> output,
            Vector3 camPos,
            Vector3 planeNormal,
            float planeDist)
        {
            output.Clear();
            int n = input.Count;
            if (n < 2) return;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = input[i];
                Vector3 b = input[(i + 1) % n];
                if (!DashGeometry.TryClipSegmentToNearPlane(
                        a.x, a.y, a.z, b.x, b.y, b.z,
                        camPos.x, camPos.y, camPos.z,
                        planeNormal.x, planeNormal.y, planeNormal.z,
                        planeDist,
                        out float ax, out float ay, out float az,
                        out float bx, out float by, out float bz,
                        out _, out _))
                {
                    continue;
                }
                var ca = new Vector3(ax, ay, az);
                var cb = new Vector3(bx, by, bz);
                if (output.Count == 0 || (output[output.Count - 1] - ca).sqrMagnitude > 1e-8f)
                    output.Add(ca);
                if ((output[output.Count - 1] - cb).sqrMagnitude > 1e-8f &&
                    (output[0] - cb).sqrMagnitude > 1e-8f)
                {
                    output.Add(cb);
                }
            }
        }

        private static bool TryProjectHitBox(
            GComponent layer,
            Camera camera,
            Vector3 camPos,
            Vector3 camForward,
            long monsterId,
            MonsterVisualBounds bounds,
            out MonsterHitBox hitBox)
        {
            hitBox = null;
            if (!bounds.HasCorners) return false;

            // Clip the ordered 4-corner sprite quad against BOTH nearClipPlane and farClipPlane
            // so sprites behind near or beyond far are unpickable and rotated sprites retain their
            // exact projected 2D polygon for containment & boundary-distance testing.
            ReadCameraDepthRange(camera, out float nearClip, out float farClip);

            var polyA = new List<Vector3>(8) { bounds.BL, bounds.BR, bounds.TR, bounds.TL };
            var polyB = new List<Vector3>(8);
            ClipPolygonAgainstPlane(polyA, polyB, camPos, camForward, nearClip);
            if (polyB.Count < 2) return false;

            List<Vector3> clipped3D = polyB;
            if (!float.IsInfinity(farClip) && farClip > nearClip)
            {
                ClipPolygonAgainstPlane(polyB, polyA, camPos, -camForward, -farClip);
                if (polyA.Count < 2) return false;
                clipped3D = polyA;
            }

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            double depthSum = 0.0;
            var poly2D = new List<Point2>(clipped3D.Count);

            for (int i = 0; i < clipped3D.Count; i++)
            {
                Vector3 w = clipped3D[i];
                double d = DashGeometry.ComputeCameraDepth(w.x, w.y, w.z, camPos.x, camPos.y, camPos.z, camForward.x, camForward.y, camForward.z);
                Vector2 p = layer.WorldToLocal(w, camera);
                if (float.IsNaN(p.x) || float.IsInfinity(p.x) || float.IsNaN(p.y) || float.IsInfinity(p.y))
                    continue;
                if (p.x < minX) minX = p.x;
                if (p.y < minY) minY = p.y;
                if (p.x > maxX) maxX = p.x;
                if (p.y > maxY) maxY = p.y;
                depthSum += Math.Max(nearClip, d);
                var pt = new Point2(p.x, p.y);
                if (poly2D.Count == 0 || poly2D[poly2D.Count - 1].DistanceTo(pt) > 1e-3f)
                    poly2D.Add(pt);
            }

            if (poly2D.Count < 2) return false;

            double centerDepth = DashGeometry.ComputeCameraDepth(
                bounds.CenterWorld.x, bounds.CenterWorld.y, bounds.CenterWorld.z,
                camPos.x, camPos.y, camPos.z,
                camForward.x, camForward.y, camForward.z);
            bool centerInRange = centerDepth >= nearClip && (float.IsInfinity(farClip) || centerDepth <= farClip);
            float effectiveDepth = (float)(centerInRange ? centerDepth : (depthSum / poly2D.Count));

            // Keep the raw projected sprite bounds and exact clipped polygon uninflated so MonsterHitTester
            // directHits matches only clicks truly inside the sprite polygon.
            hitBox = new MonsterHitBox
            {
                MonsterId = monsterId,
                Rect = new HitRect2D(minX, minY, maxX, maxY),
                Polygon = poly2D.ToArray(),
                CameraDepth = effectiveDepth
            };
            return true;
        }
    }
}
