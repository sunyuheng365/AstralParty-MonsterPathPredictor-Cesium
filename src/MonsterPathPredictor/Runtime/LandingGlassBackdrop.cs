using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using FairyGUI;
using MonsterPathPredictor.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Cached HiDPI procedural 9-slice glass textures plus optional low-resolution shared live board
    /// backdrop blur for experimental <see cref="LandingCardVisualStyle.FrostedGlass"/> and
    /// <see cref="LandingCardVisualStyle.LiquidGlass"/> landing cards.
    /// Automatically falls back to pure procedural glass if live capture, URP composition, or RT creation
    /// fails on any device, and releases all GPU resources immediately when disabled, hidden, or disposed.
    /// </summary>
    internal sealed class LandingGlassBackdrop : IDisposable
    {
        internal sealed class CachedGlassTexture
        {
            public Texture2D Texture;
            public NTexture NTex;
            public Rect Scale9Grid;
            public Vector2 TextureScale;
            public int OutsetPx;
            public float CornerRadiusPx;
        }

        private readonly Dictionary<int, CachedGlassTexture> _proceduralCache = new Dictionary<int, CachedGlassTexture>(24);
        private readonly Dictionary<int, float> _nineSliceUploadCooldownUntil = new Dictionary<int, float>(16);
        private GameObject _captureCamGo;
        private Camera _captureCam;
        private RenderTexture _captureRt;
        private RenderTexture _pyr1Rt;
        private RenderTexture _pyr2Rt;
        private RenderTexture _finalRt;
        private RenderTextureFormat _captureRtReqFormat = (RenderTextureFormat)(-1);
        private RenderTextureFormat _pyr1RtReqFormat = (RenderTextureFormat)(-1);
        private RenderTextureFormat _pyr2RtReqFormat = (RenderTextureFormat)(-1);
        private RenderTextureFormat _finalRtReqFormat = (RenderTextureFormat)(-1);
        private int _captureRtW;
        private int _captureRtH;
        private int _pyr1RtW;
        private int _pyr1RtH;
        private int _pyr2RtW;
        private int _pyr2RtH;
        private int _finalRtW;
        private int _finalRtH;
        private NTexture _backdropNTex;

        private LandingCardVisualStyle _lastBlurStyle = LandingCardVisualStyle.Default;
        private int _lastStageW;
        private int _lastStageH;
        private Rect _lastCamRect;
        private Rect _lastCapturePhysRect;
        private Vector3 _lastCamPos;
        private Quaternion _lastCamRot;
        private float _lastCamFov;
        private float _lastCamOrthoSize;
        private float _lastCamAspect;
        private bool _lastCamOrtho;
        private float _lastCaptureTime = -999f;
        private float _disabledUntilTime = -999f;
        private Camera _cachedUrpCheckCam;
        private int _cachedUrpCheckUiLayer = int.MinValue;
        private float _cachedUrpCheckTime = -999f;
        private bool _cachedUrpSupported = true;
        private bool _bindingFailedPermanently;
        private bool _hasValidBackdrop;
        private bool _finalRtGuaranteedOpaque;
        private int _supportsOpaqueFloatRtState; // 0 = unchecked, 1 = supported, -1 = permanently unsupported/substituted
        private float _opaqueFloatRetryAfterTime = -999f;
        private int _lastOpaqueFloatFailW;
        private int _lastOpaqueFloatFailH;
        private int _lastOpaqueFloatFailStageW;
        private int _lastOpaqueFloatFailStageH;
        private float _lastOpaqueFloatFailVpX = float.NaN;
        private float _lastOpaqueFloatFailVpY = float.NaN;
        private float _lastOpaqueFloatFailVpW = float.NaN;
        private float _lastOpaqueFloatFailVpH = float.NaN;
        private Rect _lastOpaqueFloatFailPhysRect = new Rect(float.NaN, float.NaN, float.NaN, float.NaN);
        private int _liveBackdropVersion;

        private const float NineSliceUploadCooldownSeconds = 1.0f;
        private const float OpaqueFloatRetryCooldownSeconds = 5.0f;

        public float BackdropViewportX { get; private set; }
        public float BackdropViewportY { get; private set; }
        public float BackdropViewportW { get; private set; }
        public float BackdropViewportH { get; private set; }

        public bool HasProceduralTextures => _proceduralCache.Count > 0;
        public bool HasGuaranteedOpaqueBackdrop => HasLiveBackdrop && _finalRtGuaranteedOpaque;

        internal static bool IsCachedNineSliceValid(CachedGlassTexture entry)
        {
            return entry != null &&
                   IsAliveUnityObject(entry.Texture) &&
                   entry.NTex != null &&
                   !entry.NTex.disposed;
        }

        private static void DisposeCachedNineSlice(CachedGlassTexture entry)
        {
            if (entry == null) return;
            try { entry.NTex?.Dispose(); } catch { }
            if (!ReferenceEquals(entry.Texture, null))
            {
                try { DestroyUnityObjectCore(entry.Texture); } catch { }
            }
            entry.NTex = null;
            entry.Texture = null;
        }

        public bool HasCachedNineSlice(
            LandingCardVisualStyle style,
            LandingCardGlassTone tone,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact = false,
            int pixelScale = 1)
        {
            var norm = PredictorSettings.NormalizeLandingCardStyle(style);
            if (norm == LandingCardVisualStyle.Default) return false;
            var normTone = PredictorSettings.NormalizeLandingCardGlassTone(tone);
            int key = MakeKey(norm, normTone, severity, isQuiet, hasLiveBackdrop, isCompact, pixelScale >= 2 ? 2 : 1);
            return _proceduralCache.TryGetValue(key, out var existing) && IsCachedNineSliceValid(existing);
        }
        public bool HasAnyResources =>
            _hasValidBackdrop ||
            _proceduralCache.Count > 0 ||
            _backdropNTex != null ||
            !ReferenceEquals(_captureRt, null) ||
            !ReferenceEquals(_pyr1Rt, null) ||
            !ReferenceEquals(_pyr2Rt, null) ||
            !ReferenceEquals(_finalRt, null) ||
            !ReferenceEquals(_captureCamGo, null);

        public bool HasLiveBackdrop
        {
            get
            {
                if (!_hasValidBackdrop || _backdropNTex == null || _backdropNTex.disposed || ReferenceEquals(_finalRt, null))
                    return false;
                try
                {
                    return IsRenderTextureCreatedCore(_finalRt);
                }
                catch
                {
                    return false;
                }
            }
        }

        public NTexture LiveBackdropTexture => HasLiveBackdrop ? _backdropNTex : null;
        public int LiveBackdropVersion => _liveBackdropVersion;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsRenderTextureCreatedCore(RenderTexture rt)
        {
            return rt != null && rt.IsCreated();
        }

        private static bool IsAliveUnityObject(UnityEngine.Object obj)
        {
            if (ReferenceEquals(obj, null)) return false;
            try { return IsAliveUnityObjectCore(obj); } catch { return false; }
        }

        internal static bool IsCameraActiveAndEnabled(Camera cam)
        {
            if (ReferenceEquals(cam, null)) return false;
            try { return IsCameraActiveAndEnabledCore(cam); } catch { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsCameraActiveAndEnabledCore(Camera cam)
        {
            if (cam == null || !cam.enabled) return false;
            var go = cam.gameObject;
            return go != null && go.activeInHierarchy;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsAliveUnityObjectCore(UnityEngine.Object obj) => obj != null;

        private static int MakeKey(
            LandingCardVisualStyle style,
            LandingCardGlassTone tone,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact,
            int pixelScale)
        {
            int scaleBit = pixelScale >= 2 ? 1 : 0;
            int toneBit = tone == LandingCardGlassTone.Gray ? 1 : 0;
            return ((int)style << 12) | (toneBit << 10) | ((int)severity << 5) | (isQuiet ? 8 : 0) | (hasLiveBackdrop ? 4 : 0) | (isCompact ? 2 : 0) | scaleBit;
        }

        public CachedGlassTexture GetOrCreateNineSlice(
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact = false,
            int pixelScale = 1)
        {
            return GetOrCreateNineSlice(
                style, LandingCardGlassTone.White, severity, isQuiet, hasLiveBackdrop, isCompact, pixelScale);
        }

        public CachedGlassTexture GetOrCreateNineSlice(
            LandingCardVisualStyle style,
            LandingCardGlassTone tone,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact = false,
            int pixelScale = 1)
        {
            return GetOrCreateNineSlice(
                style, tone, severity, isQuiet, hasLiveBackdrop, isCompact, pixelScale, float.NaN);
        }

        public CachedGlassTexture GetOrCreateNineSlice(
            LandingCardVisualStyle style,
            LandingCardGlassTone tone,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact,
            int pixelScale,
            float currentTime)
        {
            var norm = PredictorSettings.NormalizeLandingCardStyle(style);
            if (norm == LandingCardVisualStyle.Default) return null;
            var normTone = PredictorSettings.NormalizeLandingCardGlassTone(tone);

            int scale = pixelScale >= 2 ? 2 : 1;
            int key = MakeKey(norm, normTone, severity, isQuiet, hasLiveBackdrop, isCompact, scale);
            if (_proceduralCache.TryGetValue(key, out var cached))
            {
                if (IsCachedNineSliceValid(cached))
                    return cached;
                // Dispose stale wrapper and owned Texture2D immediately before replacement or cooldown return (Astra R13 M4).
                _proceduralCache.Remove(key);
                DisposeCachedNineSlice(cached);
            }

            float now = float.IsNaN(currentTime) ? (float)PlatformProfile.MonotonicSeconds() : currentTime;
            if (_nineSliceUploadCooldownUntil.TryGetValue(key, out float retryAfter) && now < retryAfter)
            {
                return null;
            }

            try
            {
                var bmp = LandingGlassSurface.GenerateNineSlice(norm, severity, isQuiet, hasLiveBackdrop, normTone, isCompact, scale);
                if (bmp == null || bmp.Rgba == null)
                {
                    _nineSliceUploadCooldownUntil[key] = now + NineSliceUploadCooldownSeconds;
                    return null;
                }
                var entry = UploadNineSliceTextureCore(bmp);
                if (entry != null)
                {
                    _proceduralCache[key] = entry;
                    _nineSliceUploadCooldownUntil.Remove(key);
                }
                else
                {
                    _nineSliceUploadCooldownUntil[key] = now + NineSliceUploadCooldownSeconds;
                }
                return entry;
            }
            catch
            {
                _nineSliceUploadCooldownUntil[key] = now + NineSliceUploadCooldownSeconds;
                return null;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static CachedGlassTexture UploadNineSliceTextureCore(GlassSurfaceBitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            Texture2D tex = null;
            NTexture ntex = null;
            bool transferred = false;
            try
            {
                // Flip top-down Core RGBA buffer to Unity's bottom-up SetPixels32 convention
                // so the bright iOS top specular rim sits at the TOP of the card and shadow at the BOTTOM.
                var pixels = new Color32[w * h];
                byte[] src = bmp.Rgba;
                for (int topY = 0; topY < h; topY++)
                {
                    int unityY = h - 1 - topY;
                    int srcRow = topY * w * 4;
                    int dstRow = unityY * w;
                    for (int x = 0; x < w; x++)
                    {
                        int si = srcRow + x * 4;
                        pixels[dstRow + x] = new Color32(src[si], src[si + 1], src[si + 2], src[si + 3]);
                    }
                }
                UploadTexture(ref tex, w, h, pixels);

                ntex = new NTexture(tex);
                ntex.destroyMethod = DestroyMethod.None;
                var entry = new CachedGlassTexture
                {
                    Texture = tex,
                    NTex = ntex,
                    Scale9Grid = new Rect(bmp.Scale9X, bmp.Scale9Y, bmp.Scale9W, bmp.Scale9H),
                    TextureScale = new Vector2(bmp.PixelScale, bmp.PixelScale),
                    OutsetPx = bmp.OutsetPx,
                    CornerRadiusPx = bmp.CornerRadiusPx
                };
                transferred = true;
                return entry;
            }
            finally
            {
                if (!transferred)
                {
                    if (ntex != null)
                    {
                        try { ntex.Dispose(); } catch { }
                    }
                    if (!ReferenceEquals(tex, null))
                    {
                        try { DestroyUnityObjectCore(tex); } catch { }
                    }
                }
            }
        }

        private static bool IsPermanentBindingException(Exception ex)
        {
            for (var cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is System.Security.SecurityException ||
                    cur is MissingMethodException ||
                    cur is TypeLoadException ||
                    cur is EntryPointNotFoundException ||
                    cur is MethodAccessException ||
                    cur is FieldAccessException ||
                    cur is TypeInitializationException)
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool TryComputeCaptureDimensions(float vpW, float vpH, out int capW, out int capH)
        {
            return LandingGlassSurface.TryComputeCaptureDimensions(vpW, vpH, LandingCardVisualStyle.FrostedGlass, out capW, out capH);
        }

        internal static bool TryComputeCaptureDimensions(float vpW, float vpH, LandingCardVisualStyle style, out int capW, out int capH)
        {
            return LandingGlassSurface.TryComputeCaptureDimensions(vpW, vpH, style, out capW, out capH);
        }

        public void SuspendLiveBackdrop(float cooldownSeconds)
        {
            ReleaseLiveBackdrop();
            float now = (float)PlatformProfile.MonotonicSeconds();
            float until = now + Math.Max(1f, cooldownSeconds);
            if (until > _disabledUntilTime) _disabledUntilTime = until;
        }

        public bool TryUpdateLiveBackdrop(Camera mainCamera, LandingCardVisualStyle style, float stageW, float stageH)
        {
            var norm = PredictorSettings.NormalizeLandingCardStyle(style);
            if (_bindingFailedPermanently || norm == LandingCardVisualStyle.Default || !IsCameraActiveAndEnabled(mainCamera) || stageW < 64f || stageH < 64f)
            {
                if (_hasValidBackdrop || !ReferenceEquals(_captureRt, null) || !ReferenceEquals(_finalRt, null))
                    ReleaseLiveBackdrop();
                return false;
            }

            try
            {
                return TryUpdateLiveBackdropCore(mainCamera, norm, stageW, stageH);
            }
            catch (Exception ex)
            {
                ReleaseLiveBackdrop();
                // Binding / ECall / missing-method exceptions won't recover on retries; disable live capture cleanly.
                if (IsPermanentBindingException(ex))
                {
                    _bindingFailedPermanently = true;
                }
                else
                {
                    _disabledUntilTime = (float)PlatformProfile.MonotonicSeconds() + 10f;
                }
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void UploadTexture(ref Texture2D tex, int w, int h, Color32[] pixels)
        {
            tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadUrpComposition(Camera mainCamera, int uiLayer)
        {
            var urpData = mainCamera.GetComponent("UniversalAdditionalCameraData");
            if (ReferenceEquals(urpData, null) || urpData == null) return true;

            var t = urpData.GetType();
            // Overlay cameras (renderType != 0) cannot be independently replicated via Base Camera.CopyFrom.
            var rtProp = t.GetProperty("renderType", BindingFlags.Public | BindingFlags.Instance);
            if (rtProp != null)
            {
                object rtVal = rtProp.GetValue(urpData, null);
                if (rtVal != null && Convert.ToInt32(rtVal) != 0) return false;
            }

            // Explicit URP renderer index (>= 0) only matches a fresh helper camera if it equals the URP asset's
            // configured default renderer index (m_DefaultRendererIndex); -1 always uses the asset default.
            var idxField = t.GetField("m_RendererIndex", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (idxField != null)
            {
                object idxVal = idxField.GetValue(urpData);
                if (idxVal != null)
                {
                    int camRendererIdx = Convert.ToInt32(idxVal);
                    if (camRendererIdx >= 0)
                    {
                        var pipeline = GraphicsSettings.currentRenderPipeline;
                        if (ReferenceEquals(pipeline, null) || pipeline == null) return false;
                        var defField = pipeline.GetType().GetField("m_DefaultRendererIndex", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                        if (defField == null) return false;
                        object defVal = defField.GetValue(pipeline);
                        if (defVal == null || Convert.ToInt32(defVal) != camRendererIdx) return false;
                    }
                }
            }

            // If the base camera stacks non-UI overlay cameras, a single CopyFrom capture would miss their board output.
            var stackProp = t.GetProperty("cameraStack", BindingFlags.Public | BindingFlags.Instance);
            if (stackProp != null && stackProp.GetValue(urpData, null) is IEnumerable stack)
            {
                int uiMask = uiLayer >= 0 ? (1 << uiLayer) : 0;
                foreach (object item in stack)
                {
                    if (HasNonUiOverlay(item as Camera, uiMask)) return false;
                }
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool HasNonUiOverlay(Camera overlay, int uiMask) =>
            overlay != null && overlay.enabled && (overlay.cullingMask & ~uiMask) != 0;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ReadUiLayer() => LayerMask.NameToLayer(StageCamera.LayerName);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadCameraPose(Camera camera, out Vector3 position, out Quaternion rotation,
            out float fov, out bool ortho, out float size, out float aspect)
        {
            var transform = camera.transform;
            position = transform.position;
            rotation = transform.rotation;
            fov = camera.fieldOfView;
            ortho = camera.orthographic;
            size = camera.orthographicSize;
            aspect = camera.aspect;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void CreateCaptureCamera(ref GameObject go)
        {
            go = new GameObject("MonsterPathPredictor.GlassBackdropCam");
            go.hideFlags = HideFlags.HideAndDontSave;
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            _captureCamGo = go;
            _captureCam = cam;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ConfigureCaptureCamera(Camera mainCamera, float camAspect, int uiLayer)
        {
            _captureCam.CopyFrom(mainCamera);
            _captureCam.enabled = false;
            _captureCam.allowMSAA = false;
            _captureCam.allowHDR = false;
            _captureCam.rect = new Rect(0f, 0f, 1f, 1f);
            // Preserve the source camera's actual projection aspect (including fixed-aspect cameras) (Astra R13 M3).
            _captureCam.aspect = camAspect;
            if (uiLayer >= 0) _captureCam.cullingMask &= ~(1 << uiLayer);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RenderCapture()
        {
            _captureCam.targetTexture = _captureRt;
            _captureCam.Render();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static RenderTexture ActiveTarget() => RenderTexture.active;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetActiveTarget(RenderTexture rt) => RenderTexture.active = rt;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void BlitCapture(bool isCrispPrism, bool isStrongBlur)
        {
            // Pure hardware bilinear blur pyramid: works identically on DX11/DX12/GLES3/Vulkan with
            // zero custom shader uniform dependencies or shader-stripping risk.
            if (isCrispPrism)
            {
                // Liquid Glass Enhanced: crisp unblurred board copy for clear lens refraction + dispersion.
                Graphics.Blit(_captureRt, _finalRt);
            }
            else if (isStrongBlur)
            {
                // Frosted Glass & Gaussian Blur: strong smooth multi-pass blur pyramid.
                Graphics.Blit(_captureRt, _pyr1Rt);
                Graphics.Blit(_pyr1Rt, _pyr2Rt);
                Graphics.Blit(_pyr2Rt, _finalRt);
            }
            else
            {
                // Liquid Glass: lighter optical softening (HTML `soft`) before edge refraction.
                Graphics.Blit(_captureRt, _pyr1Rt);
                Graphics.Blit(_pyr1Rt, _finalRt);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool AllocateTarget(ref RenderTexture created, int width, int height, int depthBits,
            RenderTextureFormat requestedFormat, bool requireExactFormat, out bool formatSubstituted)
        {
            formatSubstituted = false;
            created = new RenderTexture(width, height, depthBits, requestedFormat);
            created.hideFlags = HideFlags.HideAndDontSave;
            created.wrapMode = TextureWrapMode.Clamp;
            created.filterMode = FilterMode.Bilinear;
            if (!created.Create() || !created.IsCreated())
            {
                return false;
            }
            // Verify concrete GPU format AFTER Create() when an exact alpha-free format is required,
            // because Unity's constructor can silently substitute an alpha-bearing compatible format (e.g. ARGB32)!
            if (requireExactFormat && created.format != requestedFormat)
            {
                formatSubstituted = true;
                return false;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseTarget(RenderTexture rt)
        {
            if (rt != null && rt.IsCreated()) rt.Release();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsUrpCompositionSupported(Camera mainCamera, int uiLayer)
        {
            try
            {
                return ReadUrpComposition(mainCamera, uiLayer);
            }
            catch (Exception ex)
            {
                if (IsPermanentBindingException(ex))
                {
                    throw;
                }
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Rect ReadCameraPixelRectCore(Camera cam) => cam.pixelRect;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryReadScreenDimensionsCore(out int w, out int h)
        {
            w = Screen.width;
            h = Screen.height;
            return w > 0 && h > 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float ReadContentScaleFactorCore() => GRoot.contentScaleFactor;

        private static Rect ReadPhysicalViewportRect(Camera mainCamera, Rect camRect, float stageW, float stageH)
        {
            try
            {
                Rect pr = ReadCameraPixelRectCore(mainCamera);
                if (pr.width > 0.5f && pr.height > 0.5f &&
                    !float.IsNaN(pr.x) && !float.IsNaN(pr.y) && !float.IsNaN(pr.width) && !float.IsNaN(pr.height))
                {
                    return pr;
                }
            }
            catch { }

            float physW = stageW;
            float physH = stageH;
            bool gotScreen = false;
            try
            {
                if (TryReadScreenDimensionsCore(out int screenW, out int screenH))
                {
                    physW = screenW;
                    physH = screenH;
                    gotScreen = true;
                }
            }
            catch { }
            if (!gotScreen)
            {
                try
                {
                    float sf = ReadContentScaleFactorCore();
                    if (sf > 0.5f && !float.IsNaN(sf) && !float.IsInfinity(sf))
                    {
                        physW = stageW * sf;
                        physH = stageH * sf;
                    }
                }
                catch { }
            }
            return new Rect(camRect.x * physW, camRect.y * physH, camRect.width * physW, camRect.height * physH);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryUpdateLiveBackdropCore(Camera mainCamera, LandingCardVisualStyle norm, float stageW, float stageH)
        {
            float now = (float)PlatformProfile.MonotonicSeconds();
            if (now < _disabledUntilTime)
            {
                return false;
            }

            // Refuse cameras rendering offscreen or with clipped/degenerate viewports outside [0, 1].
            if (!ReferenceEquals(mainCamera.targetTexture, null) && mainCamera.targetTexture != null)
            {
                ReleaseLiveBackdrop();
                return false;
            }
            Rect camRect = mainCamera.rect;
            if (camRect.width <= 0.01f || camRect.height <= 0.01f ||
                camRect.x < -0.001f || camRect.y < -0.001f ||
                camRect.xMax > 1.001f || camRect.yMax > 1.001f)
            {
                ReleaseLiveBackdrop();
                return false;
            }

            int sw = Math.Max(64, (int)Math.Round(stageW));
            int sh = Math.Max(64, (int)Math.Round(stageH));
            float vpX = camRect.x * stageW;
            float vpY = (1f - (camRect.y + camRect.height)) * stageH;
            float vpW = camRect.width * stageW;
            float vpH = camRect.height * stageH;
            if (vpW < 64f || vpH < 64f)
            {
                ReleaseLiveBackdrop();
                return false;
            }

            try
            {
                ReadCameraPose(mainCamera, out var camPos, out var camRot, out float camFov,
                    out bool camOrtho, out float camOrthoSize, out float rawCamAspect);
                float camAspect = (!float.IsNaN(rawCamAspect) && !float.IsInfinity(rawCamAspect) && rawCamAspect > 0.01f)
                    ? rawCamAspect
                    : (vpW / Math.Max(1f, vpH));

                // Per-material HTML capture & blur resolution (pure integer math, zero allocs):
                // compute BEFORE the idle throttle so rounded target-size transitions (e.g. 479 -> 480)
                // share the EXACT SAME resourceTransition condition across both throttle and float retry!
                if (!TryComputeCaptureDimensions(vpW, vpH, norm, out int capW, out int capH))
                {
                    ReleaseLiveBackdrop();
                    return false;
                }
                bool isCrispPrism = norm == LandingCardVisualStyle.LiquidGlassEnhanced;
                bool isStrongBlur = norm == LandingCardVisualStyle.FrostedGlass || norm == LandingCardVisualStyle.GaussianBlur;
                int pyr1W = Math.Max(16, capW / 2);
                int pyr1H = Math.Max(16, capH / 2);
                int pyr2W = Math.Max(8, pyr1W / 2);
                int pyr2H = Math.Max(8, pyr1H / 2);
                int finalW = isStrongBlur ? pyr1W : capW;
                int finalH = isStrongBlur ? pyr1H : capH;

                Rect physRect = ReadPhysicalViewportRect(mainCamera, camRect, stageW, stageH);
                bool physRectChanged =
                    Math.Abs(physRect.x - _lastCapturePhysRect.x) >= 0.5f ||
                    Math.Abs(physRect.y - _lastCapturePhysRect.y) >= 0.5f ||
                    Math.Abs(physRect.width - _lastCapturePhysRect.width) >= 0.5f ||
                    Math.Abs(physRect.height - _lastCapturePhysRect.height) >= 0.5f;
                bool rectChanged =
                    Math.Abs(camRect.x - _lastCamRect.x) > 0.0005f ||
                    Math.Abs(camRect.y - _lastCamRect.y) > 0.0005f ||
                    Math.Abs(camRect.width - _lastCamRect.width) > 0.0005f ||
                    Math.Abs(camRect.height - _lastCamRect.height) > 0.0005f ||
                    Math.Abs(vpX - BackdropViewportX) >= 0.5f ||
                    Math.Abs(vpY - BackdropViewportY) >= 0.5f ||
                    Math.Abs(vpW - BackdropViewportW) >= 0.5f ||
                    Math.Abs(vpH - BackdropViewportH) >= 0.5f ||
                    physRectChanged;
                bool targetSizeChanged = capW != _captureRtW || capH != _captureRtH || finalW != _finalRtW || finalH != _finalRtH;
                bool camRefChanged = !ReferenceEquals(mainCamera, _cachedUrpCheckCam);
                bool sizeOrStyleChanged = sw != _lastStageW || sh != _lastStageH || rectChanged || targetSizeChanged || norm != _lastBlurStyle || camRefChanged || !HasLiveBackdrop;
                bool vpChangedSinceFail =
                    float.IsNaN(_lastOpaqueFloatFailVpW) ||
                    Math.Abs(vpX - _lastOpaqueFloatFailVpX) >= 0.5f ||
                    Math.Abs(vpY - _lastOpaqueFloatFailVpY) >= 0.5f ||
                    Math.Abs(vpW - _lastOpaqueFloatFailVpW) >= 0.5f ||
                    Math.Abs(vpH - _lastOpaqueFloatFailVpH) >= 0.5f ||
                    float.IsNaN(_lastOpaqueFloatFailPhysRect.width) ||
                    Math.Abs(physRect.x - _lastOpaqueFloatFailPhysRect.x) >= 0.5f ||
                    Math.Abs(physRect.y - _lastOpaqueFloatFailPhysRect.y) >= 0.5f ||
                    Math.Abs(physRect.width - _lastOpaqueFloatFailPhysRect.width) >= 0.5f ||
                    Math.Abs(physRect.height - _lastOpaqueFloatFailPhysRect.height) >= 0.5f;
                bool resourceTransition =
                    finalW != _lastOpaqueFloatFailW ||
                    finalH != _lastOpaqueFloatFailH ||
                    sw != _lastOpaqueFloatFailStageW ||
                    sh != _lastOpaqueFloatFailStageH ||
                    vpChangedSinceFail ||
                    _lastBlurStyle != norm;
                bool hasPendingOpaqueFloatFailure =
                    isCrispPrism &&
                    _supportsOpaqueFloatRtState >= 0 &&
                    !_finalRtGuaranteedOpaque &&
                    !float.IsNaN(_lastOpaqueFloatFailVpW);
                bool opaqueFloatRetryDue = hasPendingOpaqueFloatFailure &&
                    (now >= _opaqueFloatRetryAfterTime || resourceTransition);
                bool camMoved = (camPos - _lastCamPos).sqrMagnitude > 0.0002f ||
                                Quaternion.Angle(camRot, _lastCamRot) > 0.03f ||
                                camOrtho != _lastCamOrtho ||
                                Math.Abs(camFov - _lastCamFov) > 0.01f ||
                                Math.Abs(camOrthoSize - _lastCamOrthoSize) > 0.005f ||
                                Math.Abs(camAspect - _lastCamAspect) > 0.0005f;

                // Track active camera zoom/pan smoothly (~60 Hz during motion), while keeping an economical
                // 100ms idle recapture cadence when the camera is stationary — check BEFORE URP reflection so
                // skipped frames perform zero reflection and zero boxing!
                // Evaluate failed-attempt opaque-float retry delta (including rounded target size) BEFORE
                // idle throttle so any qualifying retry runs immediately without waiting for the 100ms timer!
                float elapsed = now - _lastCaptureTime;
                if (!sizeOrStyleChanged && !opaqueFloatRetryDue && (elapsed < 0.016f || (!camMoved && elapsed < 0.10f)))
                {
                    return HasLiveBackdrop;
                }

                int uiLayer = ReadUiLayer();
                bool needUrpRevalidate = camRefChanged || uiLayer != _cachedUrpCheckUiLayer || (now - _cachedUrpCheckTime) >= 1.0f;
                if (needUrpRevalidate)
                {
                    _cachedUrpSupported = IsUrpCompositionSupported(mainCamera, uiLayer);
                    _cachedUrpCheckCam = mainCamera;
                    _cachedUrpCheckUiLayer = uiLayer;
                    _cachedUrpCheckTime = now;
                }
                if (!_cachedUrpSupported)
                {
                    ReleaseLiveBackdrop();
                    _disabledUntilTime = now + 10f;
                    return false;
                }

                // Query float support ONCE BEFORE Phase 1 final-target reclamation so an unsupported format or
                // transient capability-query exception NEVER discards a compatible live Default target & NTexture!
                bool allowOpaqueFloatAttempt =
                    isCrispPrism && (now >= _opaqueFloatRetryAfterTime || resourceTransition);
                bool willAttemptOpaqueFloat = false;
                bool transientFloatQueryFailure = false;
                if (allowOpaqueFloatAttempt)
                {
                    willAttemptOpaqueFloat = SupportsOpaqueFloatRenderTarget(out transientFloatQueryFailure);
                }

                // Phase 1: Reclaim ALL obsolete/size-mismatched/unused render targets FIRST (using managed size
                // tracking with zero native getter calls) before allocating any replacement or blur pyramid so
                // required style/size transitions (e.g. 960x540 Enhanced <-> 1920x1080 Frosted, or Liquid -> Enhanced
                // when float is actually supported) never spike peak VRAM!
                if (!ReferenceEquals(_captureRt, null) && (_captureRtW != capW || _captureRtH != capH))
                {
                    DestroyRenderTexture(ref _captureRt);
                    _captureRtW = 0;
                    _captureRtH = 0;
                    _captureRtReqFormat = (RenderTextureFormat)(-1);
                }
                if (!ReferenceEquals(_pyr1Rt, null) && (isCrispPrism || _pyr1RtW != pyr1W || _pyr1RtH != pyr1H))
                {
                    DestroyRenderTexture(ref _pyr1Rt);
                    _pyr1RtW = 0;
                    _pyr1RtH = 0;
                    _pyr1RtReqFormat = (RenderTextureFormat)(-1);
                }
                if (!ReferenceEquals(_pyr2Rt, null) && (isCrispPrism || !isStrongBlur || _pyr2RtW != pyr2W || _pyr2RtH != pyr2H))
                {
                    DestroyRenderTexture(ref _pyr2Rt);
                    _pyr2RtW = 0;
                    _pyr2RtH = 0;
                    _pyr2RtReqFormat = (RenderTextureFormat)(-1);
                }
                if (!ReferenceEquals(_finalRt, null) &&
                    ShouldReclaimFinalBeforeAlloc(isCrispPrism, willAttemptOpaqueFloat, _lastBlurStyle, _finalRtW, _finalRtH, _finalRtReqFormat, finalW, finalH))
                {
                    if (_backdropNTex != null)
                    {
                        try { _backdropNTex.Dispose(); } catch { }
                        _backdropNTex = null;
                    }
                    DestroyRenderTexture(ref _finalRt);
                    _finalRtW = 0;
                    _finalRtH = 0;
                    _finalRtReqFormat = (RenderTextureFormat)(-1);
                    _finalRtGuaranteedOpaque = false;
                }

                bool okCap = EnsureRenderTarget(ref _captureRt, ref _captureRtReqFormat, ref _captureRtW, ref _captureRtH, capW, capH, depthBits: 16, RenderTextureFormat.Default, requireExactFormat: false, preserveExistingOnFailure: false, out _, out _);
                bool okP1 = true;
                bool okP2 = true;
                if (!isCrispPrism)
                {
                    okP1 = okCap && EnsureRenderTarget(ref _pyr1Rt, ref _pyr1RtReqFormat, ref _pyr1RtW, ref _pyr1RtH, pyr1W, pyr1H, depthBits: 0, RenderTextureFormat.Default, requireExactFormat: false, preserveExistingOnFailure: false, out _, out _);
                    if (isStrongBlur)
                    {
                        okP2 = okP1 && EnsureRenderTarget(ref _pyr2Rt, ref _pyr2RtReqFormat, ref _pyr2RtW, ref _pyr2RtH, pyr2W, pyr2H, depthBits: 0, RenderTextureFormat.Default, requireExactFormat: false, preserveExistingOnFailure: false, out _, out _);
                    }
                }
                bool finalRecreated = false;
                bool okFinal = false;
                bool finalGuaranteedOpaque = false;
                if (okCap && okP1 && okP2)
                {
                    // For LiquidGlassEnhanced 3-pass RGB dispersion (Normal + Add + Add), require an alpha-free
                    // RGB111110Float target verified AFTER Create() so GPU samplers guarantee aR == aG == aB == 1.0!
                    if (willAttemptOpaqueFloat)
                    {
                        try
                        {
                            // Preserve a working same-size Enhanced Default fallback during opportunistic retries
                            // (zero native dimension getter calls!). On fresh entry into Enhanced when float is
                            // supported, Phase 1 already reclaimed Liquid's Default final so steady budgets fit.
                            bool preserveExistingFinal =
                                !ReferenceEquals(_finalRt, null) &&
                                _finalRtW == finalW && _finalRtH == finalH;
                            okFinal = EnsureRenderTarget(
                                ref _finalRt, ref _finalRtReqFormat, ref _finalRtW, ref _finalRtH, finalW, finalH, depthBits: 0,
                                RenderTextureFormat.RGB111110Float, requireExactFormat: true,
                                preserveExistingOnFailure: preserveExistingFinal,
                                out finalRecreated, out bool formatSubstituted);
                            if (okFinal)
                            {
                                finalGuaranteedOpaque = true;
                                ClearOpaqueFloatTransientFailure();
                            }
                            else if (formatSubstituted)
                            {
                                // Driver/Unity created an alpha-bearing substitute (e.g. ARGB32): permanent incapability.
                                _supportsOpaqueFloatRtState = -1;
                            }
                            else
                            {
                                // Transient Create() failure (e.g. temporary OOM / device reset): retry on transition or cooldown.
                                RecordOpaqueFloatTransientFailure(now, finalW, finalH, sw, sh, vpX, vpY, vpW, vpH, physRect);
                            }
                        }
                        catch (Exception floatEx)
                        {
                            if (IsPermanentBindingException(floatEx)) throw;
                            RecordOpaqueFloatTransientFailure(now, finalW, finalH, sw, sh, vpX, vpY, vpW, vpH, physRect);
                            okFinal = false;
                            finalGuaranteedOpaque = false;
                        }
                    }
                    else if (transientFloatQueryFailure)
                    {
                        RecordOpaqueFloatTransientFailure(now, finalW, finalH, sw, sh, vpX, vpY, vpW, vpH, physRect);
                    }
                    if (!okFinal)
                    {
                        okFinal = EnsureRenderTarget(ref _finalRt, ref _finalRtReqFormat, ref _finalRtW, ref _finalRtH, finalW, finalH, depthBits: 0, RenderTextureFormat.Default, requireExactFormat: false, preserveExistingOnFailure: false, out finalRecreated, out _);
                        finalGuaranteedOpaque = false;
                    }
                }
                if (!okCap || !okP1 || !okP2 || !okFinal)
                {
                    ReleaseLiveBackdrop();
                    _disabledUntilTime = now + 10f;
                    return false;
                }
                _finalRtGuaranteedOpaque = finalGuaranteedOpaque;

                if (ReferenceEquals(_captureCamGo, null) || _captureCamGo == null || ReferenceEquals(_captureCam, null) || _captureCam == null)
                {
                    GameObject go = null;
                    bool attached = false;
                    try
                    {
                        CreateCaptureCamera(ref go);
                        attached = true;
                    }
                    finally
                    {
                        if (!attached && !ReferenceEquals(go, null))
                        {
                            try { DestroyUnityObjectCore(go); } catch { }
                        }
                    }
                }

                ConfigureCaptureCamera(mainCamera, camAspect, uiLayer);

                // Save/restore RenderTexture.active across BOTH Camera.Render() and Graphics.Blit().
                var prevActiveRt = ActiveTarget();
                try
                {
                    try { RenderCapture(); }
                    finally { ClearCameraTargetCore(_captureCam); }
                    BlitCapture(isCrispPrism, isStrongBlur);
                }
                finally
                {
                    SetActiveTarget(prevActiveRt);
                }

                // Publish NTexture wrapper ONLY after render & blur passes succeeded cleanly.
                if (finalRecreated || _backdropNTex == null || _backdropNTex.disposed)
                {
                    if (_backdropNTex != null)
                    {
                        try { _backdropNTex.Dispose(); } catch { }
                        _backdropNTex = null;
                    }
                    var wrapped = new NTexture(_finalRt);
                    wrapped.destroyMethod = DestroyMethod.None;
                    _backdropNTex = wrapped;
                    _liveBackdropVersion++;
                }

                BackdropViewportX = vpX;
                BackdropViewportY = vpY;
                BackdropViewportW = vpW;
                BackdropViewportH = vpH;
                _lastStageW = sw;
                _lastStageH = sh;
                _lastCamRect = camRect;
                _lastCapturePhysRect = physRect;
                _lastBlurStyle = norm;
                _lastCamPos = camPos;
                _lastCamRot = camRot;
                _lastCamFov = camFov;
                _lastCamOrtho = camOrtho;
                _lastCamOrthoSize = camOrthoSize;
                _lastCamAspect = camAspect;
                _lastCaptureTime = now;
                _hasValidBackdrop = true;
                return true;
            }
            catch (Exception ex)
            {
                if (IsPermanentBindingException(ex))
                {
                    throw;
                }
                ReleaseLiveBackdrop();
                _disabledUntilTime = now + 10f;
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool QueryOpaqueFloatSupportCore()
        {
            return SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool SupportsOpaqueFloatRenderTarget(out bool transientQueryFailure)
        {
            transientQueryFailure = false;
            if (_supportsOpaqueFloatRtState != 0)
                return _supportsOpaqueFloatRtState > 0;
            try
            {
                bool ok = QueryOpaqueFloatSupportCore();
                _supportsOpaqueFloatRtState = ok ? 1 : -1;
                return ok;
            }
            catch (Exception ex)
            {
                if (IsPermanentBindingException(ex))
                {
                    _supportsOpaqueFloatRtState = -1;
                    return false;
                }
                // Transient query failure leaves capability unchecked (0) so cooldown/transition can retry cleanly.
                transientQueryFailure = true;
                return false;
            }
        }

        internal static bool ShouldReclaimFinalBeforeAlloc(
            bool isCrispPrism,
            bool willAttemptOpaqueFloat,
            LandingCardVisualStyle lastBlurStyle,
            int curFinalW,
            int curFinalH,
            RenderTextureFormat curFinalReqFormat,
            int targetFinalW,
            int targetFinalH)
        {
            if (curFinalW != targetFinalW || curFinalH != targetFinalH)
                return true;
            if (!isCrispPrism && curFinalReqFormat == RenderTextureFormat.RGB111110Float)
                return true;
            // Reclaim a same-size prior style's Default final on entry INTO Enhanced ONLY when
            // float support was verified and a float allocation will actually run; otherwise preserve
            // the working Default target & NTexture wrapper for Enhanced's fallback!
            return willAttemptOpaqueFloat &&
                   lastBlurStyle != LandingCardVisualStyle.LiquidGlassEnhanced &&
                   curFinalReqFormat != RenderTextureFormat.RGB111110Float;
        }

        private void RecordOpaqueFloatTransientFailure(
            float now, int finalW, int finalH, int stageW, int stageH, float vpX, float vpY, float vpW, float vpH, Rect physRect)
        {
            _opaqueFloatRetryAfterTime = now + OpaqueFloatRetryCooldownSeconds;
            _lastOpaqueFloatFailW = finalW;
            _lastOpaqueFloatFailH = finalH;
            _lastOpaqueFloatFailStageW = stageW;
            _lastOpaqueFloatFailStageH = stageH;
            _lastOpaqueFloatFailVpX = vpX;
            _lastOpaqueFloatFailVpY = vpY;
            _lastOpaqueFloatFailVpW = vpW;
            _lastOpaqueFloatFailVpH = vpH;
            _lastOpaqueFloatFailPhysRect = physRect;
        }

        private void ClearOpaqueFloatTransientFailure()
        {
            _opaqueFloatRetryAfterTime = -999f;
            _lastOpaqueFloatFailW = 0;
            _lastOpaqueFloatFailH = 0;
            _lastOpaqueFloatFailStageW = 0;
            _lastOpaqueFloatFailStageH = 0;
            _lastOpaqueFloatFailVpX = float.NaN;
            _lastOpaqueFloatFailVpY = float.NaN;
            _lastOpaqueFloatFailVpW = float.NaN;
            _lastOpaqueFloatFailVpH = float.NaN;
            _lastOpaqueFloatFailPhysRect = new Rect(float.NaN, float.NaN, float.NaN, float.NaN);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool EnsureRenderTarget(
            ref RenderTexture rt,
            ref RenderTextureFormat storedReqFormat,
            ref int storedWidth,
            ref int storedHeight,
            int width,
            int height,
            int depthBits,
            RenderTextureFormat requestedFormat,
            bool requireExactFormat,
            bool preserveExistingOnFailure,
            out bool recreated,
            out bool formatSubstituted)
        {
            recreated = false;
            formatSubstituted = false;
            // Reuse checks managed dimensions (storedWidth/storedHeight) rather than native Texture.width/height
            // so a transient native dimension-getter exception never invalidates a working live target!
            if (!ReferenceEquals(rt, null) &&
                storedWidth == width && storedHeight == height &&
                storedReqFormat == requestedFormat &&
                rt != null &&
                (!requireExactFormat || rt.format == requestedFormat) &&
                rt.IsCreated())
            {
                return true;
            }

            if (!preserveExistingOnFailure)
            {
                // Required size/format allocation: reclaim the incompatible old RT BEFORE allocating the
                // replacement so downsizing under tight VRAM budgets never spikes peak memory!
                DestroyRenderTexture(ref rt);
                storedReqFormat = (RenderTextureFormat)(-1);
                storedWidth = 0;
                storedHeight = 0;
            }

            // For opportunistic same-size upgrades (preserveExistingOnFailure == true), allocate and validate
            // the replacement BEFORE releasing the existing working target so a failed retry keeps capture live!
            RenderTexture created = null;
            bool published = false;
            try
            {
                if (!AllocateTarget(ref created, width, height, depthBits, requestedFormat,
                    requireExactFormat, out formatSubstituted)) return false;
                var previous = rt;
                rt = created;
                storedReqFormat = requestedFormat;
                storedWidth = width;
                storedHeight = height;
                recreated = true;
                published = true;
                if (!ReferenceEquals(previous, null) && !ReferenceEquals(previous, created))
                {
                    DestroyRenderTexture(ref previous);
                }
                return true;
            }
            finally
            {
                if (!published && !ReferenceEquals(created, null))
                {
                    try { DestroyRenderTextureCore(created); } catch { }
                }
            }
        }

        public void ReleaseLiveBackdrop()
        {
            bool hadBackdrop = _hasValidBackdrop || _backdropNTex != null ||
                !ReferenceEquals(_captureRt, null) || !ReferenceEquals(_pyr1Rt, null) ||
                !ReferenceEquals(_pyr2Rt, null) || !ReferenceEquals(_finalRt, null);
            _hasValidBackdrop = false;
            _finalRtGuaranteedOpaque = false;
            if (_backdropNTex != null)
            {
                try { _backdropNTex.Dispose(); } catch { }
                _backdropNTex = null;
            }
            if (hadBackdrop)
            {
                _liveBackdropVersion++;
            }
            DestroyRenderTexture(ref _captureRt);
            DestroyRenderTexture(ref _pyr1Rt);
            DestroyRenderTexture(ref _pyr2Rt);
            DestroyRenderTexture(ref _finalRt);
            _captureRtReqFormat = (RenderTextureFormat)(-1);
            _pyr1RtReqFormat = (RenderTextureFormat)(-1);
            _pyr2RtReqFormat = (RenderTextureFormat)(-1);
            _finalRtReqFormat = (RenderTextureFormat)(-1);
            _captureRtW = 0;
            _captureRtH = 0;
            _pyr1RtW = 0;
            _pyr1RtH = 0;
            _pyr2RtW = 0;
            _pyr2RtH = 0;
            _finalRtW = 0;
            _finalRtH = 0;
            if (!ReferenceEquals(_captureCam, null))
            {
                try { ClearCameraTargetCore(_captureCam); } catch { }
                _captureCam = null;
            }
            if (!ReferenceEquals(_captureCamGo, null))
            {
                try { DestroyUnityObjectCore(_captureCamGo); } catch { }
                _captureCamGo = null;
            }
            BackdropViewportX = 0f;
            BackdropViewportY = 0f;
            BackdropViewportW = 0f;
            BackdropViewportH = 0f;
            _cachedUrpCheckCam = null;
            _cachedUrpCheckUiLayer = int.MinValue;
            _cachedUrpCheckTime = -999f;
            _lastStageW = 0;
            _lastStageH = 0;
            _lastCamRect = default;
            _lastCapturePhysRect = default;
            _lastCamAspect = 0f;
            _lastBlurStyle = LandingCardVisualStyle.Default;
            ClearOpaqueFloatTransientFailure();
        }

        public void ReleaseAll()
        {
            ReleaseLiveBackdrop();

            foreach (var kv in _proceduralCache)
            {
                DisposeCachedNineSlice(kv.Value);
            }
            _proceduralCache.Clear();
            _nineSliceUploadCooldownUntil.Clear();
        }

        public void Dispose()
        {
            ReleaseAll();
        }

        private static void DestroyRenderTexture(ref RenderTexture rt)
        {
            if (ReferenceEquals(rt, null)) return;
            try { DestroyRenderTextureCore(rt); } catch { }
            rt = null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ClearCameraTargetCore(Camera cam)
        {
            if (cam != null) cam.targetTexture = null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DestroyUnityObjectCore(UnityEngine.Object obj)
        {
            if (obj != null) UnityEngine.Object.Destroy(obj);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DestroyRenderTextureCore(RenderTexture rt)
        {
            try
            {
                if (ActiveTarget() == rt) SetActiveTarget(null);
            }
            catch { }
            try { ReleaseTarget(rt); } catch { }
            try { DestroyUnityObjectCore(rt); } catch { }
        }
    }

    /// <summary>
    /// Zero-shader FairyGUI <see cref="IMeshFactory"/> adapter that builds per-vertex SDF edge refraction
    /// and RGB chromatic dispersion meshes for <see cref="LandingCardVisualStyle.LiquidGlass"/> and
    /// <see cref="LandingCardVisualStyle.LiquidGlassEnhanced"/> using <see cref="LandingGlassLensMesh"/>.
    /// </summary>
    internal sealed class GlassLensMeshFactory : IMeshFactory
    {
        private readonly List<GlassLensVertex> _vertBuf = new List<GlassLensVertex>(220);
        private readonly List<int> _triBuf = new List<int>(900);

        public float CardLeft;
        public float CardTop;
        public float CardW;
        public float CardH;
        public float CornerRadius;
        public LandingCardVisualStyle Style = LandingCardVisualStyle.Default;
        public GlassLensChannelPass ChannelPass = GlassLensChannelPass.Base;
        public float ViewportX;
        public float ViewportY;
        public float ViewportW;
        public float ViewportH;

        public bool Configure(
            float cardLeft,
            float cardTop,
            float cardW,
            float cardH,
            float cornerRadius,
            LandingCardVisualStyle style,
            GlassLensChannelPass pass,
            float vpX,
            float vpY,
            float vpW,
            float vpH)
        {
            bool changed =
                Math.Abs(CardLeft - cardLeft) >= 0.5f ||
                Math.Abs(CardTop - cardTop) >= 0.5f ||
                Math.Abs(CardW - cardW) >= 0.5f ||
                Math.Abs(CardH - cardH) >= 0.5f ||
                Math.Abs(CornerRadius - cornerRadius) >= 0.25f ||
                Style != style ||
                ChannelPass != pass ||
                Math.Abs(ViewportX - vpX) >= 0.5f ||
                Math.Abs(ViewportY - vpY) >= 0.5f ||
                Math.Abs(ViewportW - vpW) >= 0.5f ||
                Math.Abs(ViewportH - vpH) >= 0.5f;
            if (!changed) return false;

            CardLeft = cardLeft;
            CardTop = cardTop;
            CardW = cardW;
            CardH = cardH;
            CornerRadius = cornerRadius;
            Style = style;
            ChannelPass = pass;
            ViewportX = vpX;
            ViewportY = vpY;
            ViewportW = vpW;
            ViewportH = vpH;
            return true;
        }

        public void OnPopulateMesh(VertexBuffer vb)
        {
            if (vb == null || CardW < 2f || CardH < 2f || ViewportW < 2f || ViewportH < 2f) return;

            LandingGlassLensMesh.BuildLensMesh(
                CardLeft, CardTop, CardW, CardH, CornerRadius, Style, ChannelPass,
                ViewportX, ViewportY, ViewportW, ViewportH,
                _vertBuf, _triBuf);

            int vCount = _vertBuf.Count;
            if (vCount == 0 || _triBuf.Count < 3) return;

            // Unclamped affine UV mapping matching FairyGUI VertexBuffer.GetUVAtPosition(..., true) Y-flip
            // without Mathf.Lerp clamping so triangles straddling a camera viewport edge never shear the interior!
            Rect uvRect = vb.uvRect;
            float uvMinX = uvRect.xMin;
            float uvSpanX = uvRect.xMax - uvMinX;
            float uvMaxY = uvRect.yMax;
            float uvSpanY = uvRect.yMin - uvMaxY;

            for (int i = 0; i < vCount; i++)
            {
                var v = _vertBuf[i];
                var uv = new Vector2(uvMinX + uvSpanX * v.SampleX, uvMaxY + uvSpanY * v.SampleY);
                vb.AddVert(new Vector3(v.X, v.Y, 0f), new Color32(v.R, v.G, v.B, v.A), uv);
            }
            int tCount = _triBuf.Count;
            for (int i = 0; i + 2 < tCount; i += 3)
            {
                vb.AddTriangle(_triBuf[i], _triBuf[i + 1], _triBuf[i + 2]);
            }
        }
    }
}
