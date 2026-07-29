// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - DWM 宿主背景合成渲染器
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Rendering/CompositionBackdropRenderer.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT 10.0.29634.0 x64；.NET SDK 10.0.202；MSBuild 18.3.3.18118；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：使用 Windows Composition 正式背景画笔，在 DWM 合成阶段直接采样窗口后方，并为每个注册表面绘制可截图的局部模糊玻璃。

using System.Numerics;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace LiquidGlass.WinUI3.Rendering;

/// <summary>
/// Renders the default Windows Composition backend. Each
/// surface owns one direct backdrop sample and never reads a backdrop visual
/// back through a visual surface.
/// </summary>
internal sealed class CompositionBackdropRenderer : IAsyncDisposable
{
    private const string BackdropSourceName = "Backdrop";

    private readonly List<SurfaceVisual> _surfaceVisuals = [];
    private LiquidGlassOptions _options;
    private FrameworkElement? _layer;
    private Compositor? _compositor;
    private ContainerVisual? _root;
    private CompositionEffectFactory? _blurFactory;
    private Vector2 _rootSize;
    private Vector2 _latestPointer;
    private int _activeSurfaceCount;
    private bool _hasPointer;
    private bool _surfaceUpdateFaulted;
    private bool _disposed;

    public CompositionBackdropRenderer(LiquidGlassOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Normalize();
    }

    public event EventHandler<LiquidGlassCaptureStatus>? StatusChanged;

    public LiquidGlassCaptureStatus Status { get; private set; } =
        LiquidGlassCaptureStatus.Detached;

    public void Initialize(
        FrameworkElement layer,
        float width,
        float height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);
        LiquidGlassDiagnostics.Write(
            "Composition.Initialize",
            $"开始创建直接 DWM Backdrop 表面；逻辑尺寸={width:0.#}×{height:0.#}。");

        _layer = layer;
        _compositor = ElementCompositionPreview
            .GetElementVisual(layer)
            .Compositor;
        _root = _compositor.CreateContainerVisual();
        _rootSize = new Vector2(
            Math.Max(1f, width),
            Math.Max(1f, height));
        _root.Size = _rootSize;
        _blurFactory = _compositor.CreateEffectFactory(
            CreateBackdropBlurGraph(
                new CompositionEffectSourceParameter(
                    BackdropSourceName)),
            ["GlassBlur.BlurAmount"]);

        ElementCompositionPreview.SetElementChildVisual(
            layer,
            _root);
        SetStatus(new LiquidGlassCaptureStatus(
            LiquidGlassCaptureState.Active,
            "Windows Composition",
            "DWM Host Backdrop",
            0d,
            false,
            null));
        LiquidGlassDiagnostics.Write(
            "Composition.Initialize",
            "每个注册表面直接使用 CompositionBackdropBrush 与局部 Gaussian Blur；未回读 HostBackdrop 视觉，也未创建 RGB 通道替换子树。");
    }

    public void UpdateOptions(LiquidGlassOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        LiquidGlassOptions normalizedOptions =
            options.Normalize();
        if (normalizedOptions == _options)
        {
            return;
        }

        _options = normalizedOptions;
        for (int index = 0;
             index < _activeSurfaceCount;
             index++)
        {
            _surfaceVisuals[index].UpdateOptions(
                normalizedOptions);
        }
    }

    public void UpdateSize(float width, float height)
    {
        Vector2 size = new(
            Math.Max(1f, width),
            Math.Max(1f, height));
        if (_root is not null && size != _rootSize)
        {
            _rootSize = size;
            _root.Size = size;
        }
    }

    public void UpdateSurfaces(
        ReadOnlySpan<LiquidGlassSurfaceSnapshot> snapshots)
    {
        if (_compositor is null ||
            _root is null ||
            _blurFactory is null)
        {
            return;
        }

        try
        {
            while (_surfaceVisuals.Count < snapshots.Length)
            {
                SurfaceVisual surface = new(
                    _compositor,
                    _root,
                    _blurFactory,
                    _options);
                _surfaceVisuals.Add(surface);
            }

            for (int index = 0;
                 index < snapshots.Length;
                 index++)
            {
                bool pointerMappingChanged =
                    _surfaceVisuals[index].Update(
                        snapshots[index],
                        _options);
                if (_hasPointer && pointerMappingChanged)
                {
                    _surfaceVisuals[index].UpdatePointer(
                        _latestPointer);
                }
            }

            for (int index = snapshots.Length;
                 index < _activeSurfaceCount;
                 index++)
            {
                _surfaceVisuals[index].IsVisible = false;
            }

            _activeSurfaceCount = snapshots.Length;
            if (_surfaceUpdateFaulted)
            {
                _surfaceUpdateFaulted = false;
                LiquidGlassDiagnostics.Write(
                    "Composition.Surfaces",
                    "玻璃表面更新已恢复。");
                SetStatus(new LiquidGlassCaptureStatus(
                    LiquidGlassCaptureState.Active,
                    "Windows Composition",
                    "DWM Host Backdrop",
                    0d,
                    false,
                    null));
            }
        }
        catch (Exception exception)
        {
            if (!_surfaceUpdateFaulted)
            {
                _surfaceUpdateFaulted = true;
                LiquidGlassDiagnostics.Write(
                    "Composition.Surfaces",
                    $"玻璃表面更新失败；Count={snapshots.Length}；后续相同失败将节流，成功恢复后重新报告。",
                    exception);
                SetStatus(new LiquidGlassCaptureStatus(
                    LiquidGlassCaptureState.Faulted,
                    "Windows Composition",
                    "DWM Host Backdrop",
                    0d,
                    false,
                    $"Composition 表面创建失败：{exception.Message}"));
            }
        }
    }

    public void UpdatePointer(Vector2 pointer)
    {
        _latestPointer = pointer;
        _hasPointer = true;
        for (int index = 0;
             index < _activeSurfaceCount;
             index++)
        {
            _surfaceVisuals[index].UpdatePointer(pointer);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        List<Exception> cleanupFailures = [];
        if (_layer is not null)
        {
            CaptureCleanupFailure(
                cleanupFailures,
                () => ElementCompositionPreview
                    .SetElementChildVisual(
                        _layer,
                        null));
        }

        foreach (SurfaceVisual surface in _surfaceVisuals)
        {
            CaptureCleanupFailure(
                cleanupFailures,
                surface.Dispose);
        }

        _surfaceVisuals.Clear();
        _activeSurfaceCount = 0;
        CaptureCleanupFailure(
            cleanupFailures,
            () => _blurFactory?.Dispose());
        CaptureCleanupFailure(
            cleanupFailures,
            () => _root?.Dispose());
        _blurFactory = null;
        _root = null;
        _compositor = null;
        _layer = null;
        CaptureCleanupFailure(
            cleanupFailures,
            () => SetStatus(
                new LiquidGlassCaptureStatus(
                    LiquidGlassCaptureState.Detached,
                    Status.AdapterName,
                    Status.DisplayName,
                    0d,
                    false,
                    null)));
        return cleanupFailures.Count == 0
            ? ValueTask.CompletedTask
            : new ValueTask(
                Task.FromException(
                    new AggregateException(
                        "The Composition renderer released all reachable resources, but one or more cleanup operations failed.",
                        cleanupFailures)));
    }

    private static GaussianBlurEffect CreateBackdropBlurGraph(
        Windows.Graphics.Effects.IGraphicsEffectSource source) =>
        new()
        {
            Name = "GlassBlur",
            BlurAmount = 4f,
            BorderMode = EffectBorderMode.Hard,
            Source = source
        };

    private void SetStatus(LiquidGlassCaptureStatus status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }

    private static void CaptureCleanupFailure(
        List<Exception> failures,
        Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
            LiquidGlassDiagnostics.Write(
                "Composition.Dispose",
                "释放 Composition 资源时发生错误；继续清理剩余对象。",
                exception);
        }
    }

    private sealed class SurfaceVisual : IDisposable
    {
        private readonly ContainerVisual _host;
        private readonly ContainerVisual _visual;
        private readonly InsetClip _ancestorClip;
        private readonly SpriteVisual _backdropVisual;
        private readonly SpriteVisual _tintVisual;
        private readonly ShapeVisual _highlightVisual;
        private readonly ShapeVisual _innerShadowVisual;
        private readonly CompositionRoundedRectangleGeometry
            _backdropGeometry;
        private readonly CompositionRoundedRectangleGeometry
            _tintGeometry;
        private readonly CompositionRoundedRectangleGeometry
            _highlightGeometry;
        private readonly CompositionRoundedRectangleGeometry
            _innerShadowGeometry;
        private readonly CompositionGeometricClip _backdropClip;
        private readonly CompositionGeometricClip _tintClip;
        private readonly CompositionSpriteShape _highlightShape;
        private readonly CompositionSpriteShape _innerShadowShape;
        private readonly CompositionBackdropBrush _backdropSourceBrush;
        private readonly CompositionEffectBrush _blurBrush;
        private readonly CompositionColorBrush _tintBrush;
        private readonly CompositionRadialGradientBrush _highlightBrush;
        private readonly CompositionColorGradientStop _highlightStart;
        private readonly CompositionColorGradientStop
            _highlightShoulder;
        private readonly CompositionColorGradientStop _highlightTail;
        private readonly CompositionColorGradientStop _highlightEnd;
        private readonly CompositionRadialGradientBrush
            _innerShadowBrush;
        private readonly CompositionColorGradientStop
            _innerShadowStart;
        private readonly CompositionColorGradientStop
            _innerShadowShoulder;
        private readonly CompositionColorGradientStop _innerShadowEnd;
        private readonly DropShadow _shadow;
        private LiquidGlassOptions _options;
        private LiquidGlassSurfaceSnapshot _snapshot;
        private Vector2 _highlightCenter =
            new(0.2f, 0.12f);
        private bool _hasSnapshot;
        private bool _isVisible = true;
        private bool _shadowEnabled = true;

        public SurfaceVisual(
            Compositor compositor,
            ContainerVisual host,
            CompositionEffectFactory blurFactory,
            LiquidGlassOptions options)
        {
            _host = host;
            _options = options;
            _visual = compositor.CreateContainerVisual();
            _ancestorClip = compositor.CreateInsetClip();
            _visual.Clip = _ancestorClip;

            _backdropVisual = compositor.CreateSpriteVisual();
            _tintVisual = compositor.CreateSpriteVisual();
            _highlightVisual = compositor.CreateShapeVisual();
            _innerShadowVisual =
                compositor.CreateShapeVisual();
            _backdropVisual.RelativeSizeAdjustment =
                Vector2.One;
            _tintVisual.RelativeSizeAdjustment =
                Vector2.One;
            _highlightVisual.RelativeSizeAdjustment =
                Vector2.One;
            _innerShadowVisual.RelativeSizeAdjustment =
                Vector2.One;

            _backdropGeometry =
                compositor.CreateRoundedRectangleGeometry();
            _tintGeometry =
                compositor.CreateRoundedRectangleGeometry();
            _highlightGeometry =
                compositor.CreateRoundedRectangleGeometry();
            _innerShadowGeometry =
                compositor.CreateRoundedRectangleGeometry();
            _backdropClip =
                compositor.CreateGeometricClip(
                    _backdropGeometry);
            _tintClip =
                compositor.CreateGeometricClip(
                    _tintGeometry);
            _backdropVisual.Clip = _backdropClip;
            _tintVisual.Clip = _tintClip;

            _backdropSourceBrush =
                compositor.CreateBackdropBrush();
            _blurBrush = blurFactory.CreateBrush();
            _blurBrush.SetSourceParameter(
                BackdropSourceName,
                _backdropSourceBrush);
            _backdropVisual.Brush = _blurBrush;

            _tintBrush = compositor.CreateColorBrush();
            _tintVisual.Brush = _tintBrush;

            _highlightBrush =
                compositor.CreateRadialGradientBrush();
            _highlightBrush.MappingMode =
                CompositionMappingMode.Relative;
            _highlightBrush.EllipseCenter =
                _highlightCenter;
            _highlightBrush.EllipseRadius =
                new Vector2(0.82f, 0.88f);
            _highlightStart =
                compositor.CreateColorGradientStop(
                    0f,
                    Color.FromArgb(255, 255, 255, 255));
            _highlightShoulder =
                compositor.CreateColorGradientStop(
                    0.42f,
                    Color.FromArgb(52, 255, 255, 255));
            _highlightTail =
                compositor.CreateColorGradientStop(
                    0.76f,
                    Color.FromArgb(34, 255, 255, 255));
            _highlightEnd =
                compositor.CreateColorGradientStop(
                    1f,
                    Color.FromArgb(255, 255, 255, 255));
            _highlightBrush.ColorStops.Add(
                _highlightStart);
            _highlightBrush.ColorStops.Add(
                _highlightShoulder);
            _highlightBrush.ColorStops.Add(
                _highlightTail);
            _highlightBrush.ColorStops.Add(
                _highlightEnd);
            _highlightShape =
                compositor.CreateSpriteShape(
                    _highlightGeometry);
            _highlightShape.StrokeBrush =
                _highlightBrush;
            _highlightShape.FillBrush = null;
            _highlightVisual.Shapes.Add(
                _highlightShape);

            _innerShadowBrush =
                compositor.CreateRadialGradientBrush();
            _innerShadowBrush.MappingMode =
                CompositionMappingMode.Relative;
            _innerShadowBrush.EllipseCenter =
                _highlightCenter;
            _innerShadowBrush.EllipseRadius =
                new Vector2(0.9f, 0.92f);
            _innerShadowStart =
                compositor.CreateColorGradientStop(
                    0f,
                    Color.FromArgb(0, 0, 0, 0));
            _innerShadowShoulder =
                compositor.CreateColorGradientStop(
                    0.68f,
                    Color.FromArgb(0, 0, 0, 0));
            _innerShadowEnd =
                compositor.CreateColorGradientStop(
                    1f,
                    Color.FromArgb(30, 1, 8, 18));
            _innerShadowBrush.ColorStops.Add(
                _innerShadowStart);
            _innerShadowBrush.ColorStops.Add(
                _innerShadowShoulder);
            _innerShadowBrush.ColorStops.Add(
                _innerShadowEnd);
            _innerShadowShape =
                compositor.CreateSpriteShape(
                    _innerShadowGeometry);
            _innerShadowShape.StrokeBrush =
                _innerShadowBrush;
            _innerShadowShape.FillBrush = null;
            _innerShadowVisual.Shapes.Add(
                _innerShadowShape);

            _shadow = compositor.CreateDropShadow();
            _shadow.Color =
                Color.FromArgb(255, 2, 12, 24);
            _shadow.BlurRadius = 24f;
            _shadow.Offset = new Vector3(
                0f,
                8f,
                0f);
            _backdropVisual.Shadow = _shadow;

            _visual.Children.InsertAtTop(
                _backdropVisual);
            _visual.Children.InsertAtTop(
                _tintVisual);
            _visual.Children.InsertAtTop(
                _innerShadowVisual);
            _visual.Children.InsertAtTop(
                _highlightVisual);
            _host.Children.InsertAtTop(_visual);
        }

        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value)
                {
                    return;
                }

                _isVisible = value;
                _visual.IsVisible = value;
            }
        }

        public bool Update(
            LiquidGlassSurfaceSnapshot snapshot,
            LiquidGlassOptions options)
        {
            LiquidGlassMaterial material =
                snapshot.Material.Normalize();
            snapshot = snapshot with
            {
                Material = material
            };
            LiquidGlassMaterial? previousMaterial =
                _hasSnapshot
                    ? _snapshot.Material
                    : null;
            bool positionChanged =
                !_hasSnapshot ||
                snapshot.Bounds.X != _snapshot.Bounds.X ||
                snapshot.Bounds.Y != _snapshot.Bounds.Y;
            bool sizeChanged =
                !_hasSnapshot ||
                snapshot.Bounds.Z != _snapshot.Bounds.Z ||
                snapshot.Bounds.W != _snapshot.Bounds.W;
            bool cornerRadiusChanged =
                !_hasSnapshot ||
                snapshot.CornerRadius !=
                    _snapshot.CornerRadius;
            bool clipChanged =
                !_hasSnapshot ||
                snapshot.ClipBounds !=
                    _snapshot.ClipBounds;
            bool materialChanged =
                previousMaterial is null ||
                material != previousMaterial;
            bool blurChanged =
                previousMaterial is null ||
                material.BlurRadius !=
                    previousMaterial.BlurRadius;
            bool tintChanged =
                previousMaterial is null ||
                material.TintOpacity !=
                    previousMaterial.TintOpacity ||
                options.BackdropTintOpacity !=
                    _options.BackdropTintOpacity ||
                !options.BackdropTintColor.Equals(
                    _options.BackdropTintColor);
            bool interactionChanged =
                !_hasSnapshot ||
                snapshot.Interaction !=
                    _snapshot.Interaction;
            bool pointerMappingChanged =
                positionChanged ||
                sizeChanged ||
                !_isVisible;

            _snapshot = snapshot;
            _options = options;
            _hasSnapshot = true;
            IsVisible = true;
            if (positionChanged)
            {
                UpdatePosition();
            }

            if (sizeChanged)
            {
                UpdateSize();
            }

            if (positionChanged ||
                sizeChanged ||
                clipChanged)
            {
                UpdateClip();
            }

            if (sizeChanged ||
                cornerRadiusChanged ||
                materialChanged)
            {
                UpdateGeometry(material);
            }

            if (blurChanged)
            {
                UpdateBlur(material);
            }

            if (tintChanged)
            {
                UpdateTint(material);
            }

            if (materialChanged)
            {
                UpdateHighlight(material);
                UpdateShadow(material);
                UpdateInnerShadow(material);
            }

            if (sizeChanged ||
                interactionChanged)
            {
                UpdateInteraction();
            }

            return pointerMappingChanged;
        }

        public void UpdateOptions(
            LiquidGlassOptions options)
        {
            bool tintChanged =
                options.BackdropTintOpacity !=
                    _options.BackdropTintOpacity ||
                !options.BackdropTintColor.Equals(
                    _options.BackdropTintColor);
            _options = options;
            if (!_hasSnapshot ||
                !_isVisible)
            {
                return;
            }

            if (tintChanged)
            {
                UpdateTint(_snapshot.Material);
            }
        }

        public void UpdatePointer(Vector2 pointer)
        {
            if (!_hasSnapshot ||
                !_isVisible)
            {
                return;
            }

            Vector2 local = pointer - new Vector2(
                _snapshot.Bounds.X,
                _snapshot.Bounds.Y);
            float normalizedX = Math.Clamp(
                local.X /
                    Math.Max(
                        1f,
                        _snapshot.Bounds.Z),
                0f,
                1f);
            float normalizedY = Math.Clamp(
                local.Y /
                    Math.Max(
                        1f,
                        _snapshot.Bounds.W),
                0f,
                1f);
            Vector2 highlightCenter = new(
                normalizedX,
                normalizedY);
            if (highlightCenter == _highlightCenter)
            {
                return;
            }

            _highlightCenter = highlightCenter;
            _highlightBrush.EllipseCenter =
                highlightCenter;
            _innerShadowBrush.EllipseCenter =
                highlightCenter;
        }

        public void Dispose()
        {
            List<Exception> cleanupFailures = [];
            CaptureCleanupFailure(
                cleanupFailures,
                () => _host.Children.Remove(_visual));
            CaptureCleanupFailure(
                cleanupFailures,
                _blurBrush.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _backdropSourceBrush.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _tintBrush.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightBrush.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightStart.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightShoulder.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightTail.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightEnd.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _innerShadowBrush.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _innerShadowStart.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _innerShadowShoulder.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _innerShadowEnd.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _shadow.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightShape.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _innerShadowShape.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _backdropClip.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _tintClip.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _backdropGeometry.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _tintGeometry.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightGeometry.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _innerShadowGeometry.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _backdropVisual.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _tintVisual.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _highlightVisual.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _innerShadowVisual.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _ancestorClip.Dispose);
            CaptureCleanupFailure(
                cleanupFailures,
                _visual.Dispose);
            if (cleanupFailures.Count > 0)
            {
                throw new AggregateException(
                    "A liquid-glass surface released all reachable resources, but one or more cleanup operations failed.",
                    cleanupFailures);
            }
        }

        private void UpdatePosition()
        {
            _visual.Offset = new Vector3(
                _snapshot.Bounds.X,
                _snapshot.Bounds.Y,
                0f);
        }

        private void UpdateSize()
        {
            Vector2 size = GetSurfaceSize();
            _visual.Size = size;
            _visual.CenterPoint = new Vector3(
                size.X * 0.5f,
                size.Y * 0.5f,
                0f);
        }

        private void UpdateClip()
        {
            Vector4 insets = CalculateClipInsets(
                _snapshot.Bounds,
                _snapshot.ClipBounds);
            _ancestorClip.LeftInset = insets.X;
            _ancestorClip.TopInset = insets.Y;
            _ancestorClip.RightInset = insets.Z;
            _ancestorClip.BottomInset = insets.W;
        }

        private static Vector4 CalculateClipInsets(
            Vector4 bounds,
            Vector4 clipBounds) =>
            new(
                clipBounds.X - bounds.X,
                clipBounds.Y - bounds.Y,
                bounds.X + bounds.Z -
                    (clipBounds.X + clipBounds.Z),
                bounds.Y + bounds.W -
                    (clipBounds.Y + clipBounds.W));

        private void UpdateGeometry(
            LiquidGlassMaterial material)
        {
            Vector2 size = GetSurfaceSize();
            float radius = Math.Max(
                0f,
                _snapshot.CornerRadius);
            SetRoundedGeometry(
                _backdropGeometry,
                size,
                radius,
                0f);
            SetRoundedGeometry(
                _tintGeometry,
                size,
                radius,
                0f);
            SetRoundedGeometry(
                _highlightGeometry,
                size,
                radius,
                1.2f);
            float innerShadowInset = Math.Clamp(
                1.4f +
                    (float)material.RefractionHeight *
                    0.025f,
                1.4f,
                2.6f);
            SetRoundedGeometry(
                _innerShadowGeometry,
                size,
                radius,
                innerShadowInset);
        }

        private static void SetRoundedGeometry(
            CompositionRoundedRectangleGeometry geometry,
            Vector2 size,
            float radius,
            float inset)
        {
            geometry.Offset = new Vector2(inset);
            geometry.Size = new Vector2(
                Math.Max(
                    1f,
                    size.X - inset * 2f),
                Math.Max(
                    1f,
                    size.Y - inset * 2f));
            geometry.CornerRadius = new Vector2(
                Math.Max(
                    0f,
                    radius - inset));
        }

        private void UpdateBlur(
            LiquidGlassMaterial material)
        {
            float blurAmount =
                NormalizeCompositionBlurAmount(
                    material.BlurRadius);
            _blurBrush.Properties.InsertScalar(
                "GlassBlur.BlurAmount",
                blurAmount);
            CompositionGetValueStatus status =
                _blurBrush.Properties.TryGetScalar(
                    "GlassBlur.BlurAmount",
                    out float appliedBlur);
            if (status !=
                    CompositionGetValueStatus.Succeeded ||
                Math.Abs(appliedBlur - blurAmount) >
                    0.01f)
            {
                throw new InvalidOperationException(
                    "The compositor did not accept the requested local Gaussian blur amount.");
            }
        }

        private void UpdateTint(
            LiquidGlassMaterial material)
        {
            Color source = _options.BackdropTintColor;
            double combinedTint = Math.Clamp(
                _options.BackdropTintOpacity +
                    material.TintOpacity,
                0d,
                0.65d);
            _tintBrush.Color = Color.FromArgb(
                (byte)Math.Round(
                    combinedTint *
                    byte.MaxValue),
                source.R,
                source.G,
                source.B);
            _tintVisual.IsVisible =
                combinedTint > 0d;
        }

        private void UpdateHighlight(
            LiquidGlassMaterial material)
        {
            _highlightStart.Color = Color.FromArgb(
                (byte)Math.Round(
                    218d *
                    material.HighlightOpacity),
                255,
                255,
                255);
            _highlightShoulder.Color = Color.FromArgb(
                (byte)Math.Round(
                    86d *
                    material.HighlightOpacity),
                255,
                255,
                255);
            _highlightTail.Color = Color.FromArgb(
                (byte)Math.Round(
                    52d *
                    material.HighlightOpacity),
                255,
                255,
                255);
            _highlightEnd.Color = Color.FromArgb(
                (byte)Math.Round(
                    160d *
                    material.HighlightOpacity),
                255,
                255,
                255);
            _highlightShape.StrokeThickness =
                0.9f +
                Math.Clamp(
                    (float)material.RefractionHeight /
                        48f,
                    0f,
                    0.55f);
            _highlightVisual.IsVisible =
                material.HighlightOpacity > 0d;
        }

        private void UpdateShadow(
            LiquidGlassMaterial material)
        {
            bool enabled =
                material.ShadowOpacity > 0d;
            if (enabled != _shadowEnabled)
            {
                _shadowEnabled = enabled;
                _backdropVisual.Shadow =
                    enabled
                        ? _shadow
                        : null;
            }

            if (!enabled)
            {
                return;
            }

            _shadow.Opacity =
                (float)Math.Clamp(
                    material.ShadowOpacity,
                    0d,
                    1d);
            _shadow.BlurRadius =
                18f +
                (float)(
                    material.RefractionHeight *
                    0.65d);
            _shadow.Offset = new Vector3(
                0f,
                4f +
                    (float)(
                        material.RefractionHeight *
                        0.3d),
                0f);
        }

        private void UpdateInnerShadow(
            LiquidGlassMaterial material)
        {
            double opacity = material.DepthEffect
                ? Math.Clamp(
                    material.ShadowOpacity,
                    0d,
                    1d)
                : 0d;
            _innerShadowEnd.Color = Color.FromArgb(
                (byte)Math.Round(
                    128d * opacity),
                1,
                8,
                18);
            _innerShadowShape.StrokeThickness =
                1.4f +
                Math.Clamp(
                    (float)material.RefractionHeight /
                        12f,
                    0f,
                    2.8f);
            _innerShadowVisual.IsVisible =
                opacity > 0d;
        }

        private void UpdateInteraction()
        {
            float scale = CalculateInteractionScale(
                _snapshot.Interaction);
            _visual.Scale = new Vector3(
                scale,
                scale,
                1f);
        }

        private Vector2 GetSurfaceSize() =>
            new(
                Math.Max(
                    1f,
                    _snapshot.Bounds.Z),
                Math.Max(
                    1f,
                    _snapshot.Bounds.W));

        private static float CalculateInteractionScale(
            float interaction) =>
            1f -
            Math.Clamp(
                interaction,
                0f,
                1f) *
            0.012f;

        private static float
            NormalizeCompositionBlurAmount(
                double blurRadius) =>
            Math.Clamp(
                (float)blurRadius,
                0f,
                32f);
    }
}
