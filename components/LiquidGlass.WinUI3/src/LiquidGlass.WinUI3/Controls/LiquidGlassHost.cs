// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 窗口级实时玻璃宿主
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Controls/LiquidGlassHost.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT 10.0.29634.0 x64；.NET SDK 10.0.202；MSBuild 18.3.3.18118；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：拥有宿主窗口的透明 DWM 背板、Composition 生命周期和 XAML 表面快照。

using System.Numerics;
using System.Runtime.InteropServices;
using LiquidGlass.WinUI3.Rendering;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace LiquidGlass.WinUI3;

/// <summary>
/// Hosts a live desktop-backed renderer below normal XAML content and manages
/// all <see cref="LiquidGlassSurface"/> and attached liquid-glass elements.
/// </summary>
public sealed class LiquidGlassHost : ContentControl, IAsyncDisposable
{
    /// <summary>
    /// Identifies the <see cref="Options"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty OptionsProperty =
        DependencyProperty.Register(
            nameof(Options),
            typeof(LiquidGlassOptions),
            typeof(LiquidGlassHost),
            new PropertyMetadata(new LiquidGlassOptions(), OnOptionsChanged));

    private readonly List<FrameworkElement> _elements = [];
    private readonly Dictionary<
        FrameworkElement,
        List<ScrollViewer>> _elementScrollViewers = [];
    private readonly Dictionary<
        ScrollViewer,
        int> _scrollViewerReferenceCounts = [];
    private readonly List<LiquidGlassSurfaceSnapshot> _surfaceSnapshots = [];
    private FrameworkElement? _compositionLayer;
    private XamlRoot? _subscribedXamlRoot;
    private Window? _window;
    private TransparentWindowBackdrop? _transparentBackdrop;
    private CompositionBackdropRenderer? _compositionRenderer;
    private DispatcherQueueTimer? _visualUpdateTimer;
    private Task? _disposeTask;
    private Vector2 _pendingPointer;
    private bool _surfacesDirty;
    private bool _pointerDirty;
    private bool _attached;
    private bool _disposed;

    /// <summary>Initializes a new liquid-glass window host.</summary>
    public LiquidGlassHost()
    {
        DefaultStyleKey = typeof(LiquidGlassHost);
        SizeChanged += OnSizeChanged;
        LayoutUpdated += OnLayoutUpdated;
        PointerMoved += OnPointerMoved;
        Loaded += OnHostLoaded;
        Unloaded += OnHostUnloaded;
    }

    /// <summary>Raised whenever renderer, capture, HDR, or FPS status changes.</summary>
    public event EventHandler<LiquidGlassCaptureStatus>? CaptureStatusChanged;

    /// <summary>Gets or sets the renderer-wide quality and backdrop options.</summary>
    public LiquidGlassOptions Options
    {
        get => (LiquidGlassOptions)GetValue(OptionsProperty);
        set => SetValue(OptionsProperty, value);
    }

    /// <summary>Gets the latest renderer and capture diagnostics.</summary>
    public LiquidGlassCaptureStatus CaptureStatus { get; private set; } =
        LiquidGlassCaptureStatus.Detached;

    /// <summary>
    /// Attaches the host to a top-level WinUI window and begins live capture.
    /// Calling this method more than once for the same host is harmless.
    /// </summary>
    public async Task AttachAsync(Window window)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            throw new InvalidOperationException(
                "LiquidGlassHost must be attached on its owning UI thread.");
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(window);
        LiquidGlassDiagnostics.Write(
            "Host.Attach",
            $"开始附加；Loaded={IsLoaded}，ActualSize={ActualWidth:0.#}×{ActualHeight:0.#}。");
        if (_attached)
        {
            if (!ReferenceEquals(_window, window))
            {
                throw new InvalidOperationException(
                    "A LiquidGlassHost can only be attached to one Window.");
            }

            return;
        }

        if (!IsLoaded)
        {
            await WaitForLoadedAsync(window);
        }

        SubscribeToCurrentXamlRoot();
        ApplyTemplate();
        _compositionLayer =
            GetTemplateChild("PART_CompositionLayer") as FrameworkElement ??
            throw new InvalidOperationException(
                "The LiquidGlassHost template must contain PART_CompositionLayer.");
        LiquidGlassDiagnostics.Write(
            "Host.Template",
            "已找到 Composition 图层，准备建立实时渲染器。");
        _window = window;
        _attached = true;
        window.Closed += OnWindowClosed;

        bool highContrast = new AccessibilitySettings().HighContrast;
        LiquidGlassDiagnostics.Write(
            "Host.Environment",
            $"HighContrast={highContrast}，RemoteSession={NativeMethods.IsRemoteSession}。");
        if (highContrast || NativeMethods.IsRemoteSession)
        {
            string reason = highContrast
                ? "高对比度模式已启用；为保持系统配色，实时透明玻璃未启动。"
                : "远程桌面会话不提供可靠的窗口后方采样；实时透明玻璃未启动。";
            ReportUnavailable(reason);
            return;
        }

        await Task.Yield();
        try
        {
            _compositionLayer.Visibility =
                Visibility.Visible;
            _transparentBackdrop =
                await TransparentWindowBackdrop.CreateAsync(
                    window,
                    Options);

            LiquidGlassDiagnostics.Write(
                "Host.Composition",
                $"使用 DWM HostBackdrop 与直接 CompositionBackdropBrush 绘制局部 Gaussian Blur、透明染色和边缘高光；逻辑尺寸={ActualWidth:0.#}×{ActualHeight:0.#}。");
            CompositionBackdropRenderer renderer = new(Options);
            _compositionRenderer = renderer;
            renderer.StatusChanged += OnRendererStatusChanged;
            renderer.Initialize(
                _compositionLayer,
                (float)Math.Max(1d, ActualWidth),
                (float)Math.Max(1d, ActualHeight));
            SetCaptureStatus(renderer.Status);
            InvalidateSurfaces();
            LiquidGlassDiagnostics.Write(
                "Host.Attach",
                "DWM Composition 实时渲染器附加成功。");
        }
        catch (Exception exception)
        {
            List<Exception> cleanupFailures = [];
            CompositionBackdropRenderer? failedRenderer =
                _compositionRenderer;
            _compositionRenderer = null;
            if (failedRenderer is not null)
            {
                failedRenderer.StatusChanged -= OnRendererStatusChanged;
                try
                {
                    await failedRenderer.DisposeAsync();
                }
                catch (Exception cleanupException)
                {
                    cleanupFailures.Add(cleanupException);
                    LiquidGlassDiagnostics.Write(
                        "Host.Attach",
                        "附加失败后释放 Composition 渲染器时发生错误；继续清理窗口背板。",
                        cleanupException);
                }
            }

            TransparentWindowBackdrop? failedBackdrop =
                _transparentBackdrop;
            _transparentBackdrop = null;
            if (failedBackdrop is not null)
            {
                try
                {
                    await failedBackdrop.DisposeAsync();
                }
                catch (Exception cleanupException)
                {
                    cleanupFailures.Add(cleanupException);
                    LiquidGlassDiagnostics.Write(
                        "Host.Attach",
                        "附加失败后释放透明窗口背板时发生错误。",
                        cleanupException);
                }
            }

            LiquidGlassDiagnostics.Write(
                "Host.Attach",
                "DWM Composition 实时渲染器附加失败；不会静默切换后端。",
                exception);
            string cleanupMessage =
                cleanupFailures.Count == 0
                    ? string.Empty
                    : $"；另有 {cleanupFailures.Count} 个清理错误，详见诊断日志";
            SetCaptureStatus(new LiquidGlassCaptureStatus(
                LiquidGlassCaptureState.Faulted,
                "Windows Composition",
                "DWM Host Backdrop",
                0d,
                false,
                $"DWM 实时背景不可用：{exception.Message}{cleanupMessage}"));
        }
    }

    /// <summary>
    /// Stops rendering and releases Composition, backdrop, and native
    /// resources owned by the host.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            return new ValueTask(
                GetOrStartDisposeOnUiThread());
        }

        return new ValueTask(
            DisposeThroughDispatcherQueueAsync());
    }

    private Task GetOrStartDisposeOnUiThread()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            throw new InvalidOperationException(
                "LiquidGlassHost cleanup must run on its owning UI thread.");
        }

        return _disposeTask ??=
            DisposeOnUiThreadAsync();
    }

    private async Task DisposeThroughDispatcherQueueAsync()
    {
        TaskCompletionSource completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(
                () => CompleteDisposalOnUiThreadAsync(
                    completion)))
        {
            throw new InvalidOperationException(
                "The LiquidGlassHost UI DispatcherQueue is no longer available.");
        }

        await completion.Task.ConfigureAwait(false);
    }

    private async void CompleteDisposalOnUiThreadAsync(
        TaskCompletionSource completion)
    {
        try
        {
            await GetOrStartDisposeOnUiThread();
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    private async Task DisposeOnUiThreadAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SizeChanged -= OnSizeChanged;
        LayoutUpdated -= OnLayoutUpdated;
        PointerMoved -= OnPointerMoved;
        Loaded -= OnHostLoaded;
        Unloaded -= OnHostUnloaded;
        UnsubscribeFromXamlRoot();
        if (_visualUpdateTimer is not null)
        {
            _visualUpdateTimer.Stop();
            _visualUpdateTimer.Tick -= OnVisualUpdateTick;
            _visualUpdateTimer = null;
        }

        if (_window is not null)
        {
            _window.Closed -= OnWindowClosed;
        }

        List<Exception> cleanupFailures = [];
        CompositionBackdropRenderer? renderer =
            _compositionRenderer;
        _compositionRenderer = null;
        if (renderer is not null)
        {
            renderer.StatusChanged -=
                OnRendererStatusChanged;
            try
            {
                await renderer.DisposeAsync();
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
                LiquidGlassDiagnostics.Write(
                    "Host.Dispose",
                    "释放 Composition 渲染器时发生错误；继续释放其余窗口资源。",
                    exception);
            }
        }

        TransparentWindowBackdrop? backdrop =
            _transparentBackdrop;
        _transparentBackdrop = null;
        if (backdrop is not null)
        {
            try
            {
                await backdrop.DisposeAsync();
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
                LiquidGlassDiagnostics.Write(
                    "Host.Dispose",
                    "释放透明窗口背板时发生错误；其余托管状态仍会清理。",
                    exception);
            }
        }

        _compositionLayer = null;
        _window = null;
        UntrackAllScrollViewers();
        _elements.Clear();
        _surfaceSnapshots.Clear();
        try
        {
            SetCaptureStatus(new LiquidGlassCaptureStatus(
                LiquidGlassCaptureState.Disposed,
                CaptureStatus.AdapterName,
                CaptureStatus.DisplayName,
                0d,
                CaptureStatus.IsHdr,
                null));
        }
        catch (Exception exception)
        {
            cleanupFailures.Add(exception);
            LiquidGlassDiagnostics.Write(
                "Host.Dispose",
                "状态订阅者在关闭通知期间抛出错误。",
                exception);
        }

        if (cleanupFailures.Count > 0)
        {
            throw new AggregateException(
                "LiquidGlassHost released all reachable resources, but one or more cleanup operations failed.",
                cleanupFailures);
        }
    }

    internal void RegisterSurface(LiquidGlassSurface surface) => RegisterElement(surface);

    internal void UnregisterSurface(LiquidGlassSurface surface) => UnregisterElement(surface);

    internal void RegisterElement(FrameworkElement element)
    {
        if (!_elements.Contains(element))
        {
            _elements.Add(element);
            TrackScrollViewerAncestors(element);
            InvalidateSurfaces();
        }
    }

    internal void UnregisterElement(FrameworkElement element)
    {
        if (_elements.Remove(element))
        {
            UntrackScrollViewerAncestors(element);
            InvalidateSurfaces();
        }
    }

    private void TrackScrollViewerAncestors(
        FrameworkElement element)
    {
        if (_elementScrollViewers.ContainsKey(element))
        {
            return;
        }

        List<ScrollViewer> scrollViewers = [];
        DependencyObject? ancestor =
            VisualTreeHelper.GetParent(element);
        while (ancestor is not null &&
               !ReferenceEquals(ancestor, this))
        {
            if (ancestor is ScrollViewer scrollViewer)
            {
                scrollViewers.Add(scrollViewer);
                if (_scrollViewerReferenceCounts.TryGetValue(
                        scrollViewer,
                        out int referenceCount))
                {
                    _scrollViewerReferenceCounts[scrollViewer] =
                        checked(referenceCount + 1);
                }
                else
                {
                    _scrollViewerReferenceCounts.Add(
                        scrollViewer,
                        1);
                    scrollViewer.ViewChanged +=
                        OnAncestorScrollViewerViewChanged;
                }
            }

            ancestor =
                VisualTreeHelper.GetParent(ancestor);
        }

        _elementScrollViewers.Add(
            element,
            scrollViewers);
    }

    private void UntrackScrollViewerAncestors(
        FrameworkElement element)
    {
        if (!_elementScrollViewers.Remove(
                element,
                out List<ScrollViewer>? scrollViewers))
        {
            return;
        }

        foreach (ScrollViewer scrollViewer in scrollViewers)
        {
            int referenceCount =
                _scrollViewerReferenceCounts[scrollViewer] -
                1;
            if (referenceCount == 0)
            {
                _scrollViewerReferenceCounts.Remove(
                    scrollViewer);
                scrollViewer.ViewChanged -=
                    OnAncestorScrollViewerViewChanged;
            }
            else
            {
                _scrollViewerReferenceCounts[scrollViewer] =
                    referenceCount;
            }
        }
    }

    private void UntrackAllScrollViewers()
    {
        foreach (ScrollViewer scrollViewer
                 in _scrollViewerReferenceCounts.Keys)
        {
            scrollViewer.ViewChanged -=
                OnAncestorScrollViewerViewChanged;
        }

        _scrollViewerReferenceCounts.Clear();
        _elementScrollViewers.Clear();
    }

    private void OnAncestorScrollViewerViewChanged(
        object? sender,
        ScrollViewerViewChangedEventArgs args) =>
        InvalidateSurfaces();

    internal void InvalidateSurfaces()
    {
        if (_compositionRenderer is null ||
            _disposed)
        {
            return;
        }

        _surfacesDirty = true;
        EnsureVisualUpdateTimer();
    }

    private static void OnOptionsChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is LiquidGlassHost host)
        {
            host._transparentBackdrop?.UpdateOptions(host.Options);
            host._compositionRenderer?.UpdateOptions(host.Options);
            host.UpdateVisualTimerInterval();
            host.InvalidateSurfaces();
        }
    }

    private void PushSurfaceSnapshots()
    {
        if (_compositionRenderer is null ||
            XamlRoot is null)
        {
            return;
        }

        float rasterizationScale =
            (float)Math.Max(
                0.01d,
                XamlRoot.RasterizationScale);
        _surfaceSnapshots.Clear();
        _surfaceSnapshots.EnsureCapacity(_elements.Count);
        foreach (FrameworkElement element in _elements)
        {
            if (!element.IsLoaded ||
                element.Visibility != Visibility.Visible ||
                element.ActualWidth <= 0d ||
                element.ActualHeight <= 0d)
            {
                continue;
            }

            try
            {
                GeneralTransform transform = element.TransformToVisual(this);
                Point origin = transform.TransformPoint(new Point(0d, 0d));
                Rect surfaceBounds = new(
                    origin.X,
                    origin.Y,
                    element.ActualWidth,
                    element.ActualHeight);
                Rect clipBounds =
                    GetAncestorClipBounds(element);
                Rect visibleBounds =
                    Intersect(
                        surfaceBounds,
                        clipBounds);
                if (visibleBounds.Width <= 0d ||
                    visibleBounds.Height <= 0d)
                {
                    continue;
                }

                LiquidGlassMaterial material;
                CornerRadius cornerRadius;
                float interaction;
                if (element is LiquidGlassSurface surface)
                {
                    material = surface.ResolvedMaterial;
                    cornerRadius = surface.CornerRadius;
                    interaction = surface.Interaction;
                }
                else
                {
                    material = LiquidGlass.ResolveMaterial(element);
                    cornerRadius = LiquidGlass.GetCornerRadius(element);
                    interaction = LiquidGlass.GetInteraction(element);
                }

                Vector4 cornerRadii = new(
                    (float)cornerRadius.TopLeft,
                    (float)cornerRadius.TopRight,
                    (float)cornerRadius.BottomRight,
                    (float)cornerRadius.BottomLeft);
                _surfaceSnapshots.Add(
                    new LiquidGlassSurfaceSnapshot(
                    new Vector4(
                        (float)surfaceBounds.X,
                        (float)surfaceBounds.Y,
                        (float)surfaceBounds.Width,
                        (float)surfaceBounds.Height),
                    new Vector4(
                        (float)clipBounds.X,
                        (float)clipBounds.Y,
                        (float)clipBounds.Width,
                        (float)clipBounds.Height),
                    cornerRadii,
                    material,
                    interaction,
                    rasterizationScale));
            }
            catch (InvalidOperationException)
            {
                // The element may be between visual trees during navigation.
            }
        }

        _compositionRenderer.UpdateSurfaces(
            CollectionsMarshal.AsSpan(_surfaceSnapshots));
    }

    private Rect GetAncestorClipBounds(
        FrameworkElement element)
    {
        Rect clipBounds = new(
            0d,
            0d,
            Math.Max(0d, ActualWidth),
            Math.Max(0d, ActualHeight));
        DependencyObject? ancestor =
            VisualTreeHelper.GetParent(element);
        while (ancestor is not null &&
               !ReferenceEquals(ancestor, this))
        {
            if (ancestor is ScrollViewer scrollViewer &&
                scrollViewer.ActualWidth > 0d &&
                scrollViewer.ActualHeight > 0d)
            {
                GeneralTransform transform =
                    scrollViewer.TransformToVisual(this);
                Rect viewportBounds =
                    transform.TransformBounds(
                        new Rect(
                            0d,
                            0d,
                            scrollViewer.ActualWidth,
                            scrollViewer.ActualHeight));
                clipBounds = Intersect(
                    clipBounds,
                    viewportBounds);
                if (clipBounds.Width <= 0d ||
                    clipBounds.Height <= 0d)
                {
                    break;
                }
            }

            ancestor =
                VisualTreeHelper.GetParent(ancestor);
        }

        return clipBounds;
    }

    private static Rect Intersect(
        Rect first,
        Rect second)
    {
        double left = Math.Max(
            first.Left,
            second.Left);
        double top = Math.Max(
            first.Top,
            second.Top);
        double right = Math.Min(
            first.Right,
            second.Right);
        double bottom = Math.Min(
            first.Bottom,
            second.Bottom);
        return right <= left || bottom <= top
            ? new Rect(left, top, 0d, 0d)
            : new Rect(
                left,
                top,
                right - left,
                bottom - top);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_compositionRenderer is null)
        {
            return;
        }

        _compositionRenderer?.UpdateSize(
            (float)Math.Max(1d, args.NewSize.Width),
            (float)Math.Max(1d, args.NewSize.Height));

        InvalidateSurfaces();
    }

    private void OnLayoutUpdated(object? sender, object args) =>
        InvalidateSurfaces();

    private void OnHostLoaded(
        object sender,
        RoutedEventArgs args)
    {
        SubscribeToCurrentXamlRoot();
        UpdateRendererViewport();
        InvalidateSurfaces();
    }

    private void OnHostUnloaded(
        object sender,
        RoutedEventArgs args)
    {
        UnsubscribeFromXamlRoot();
        _visualUpdateTimer?.Stop();
    }

    private void SubscribeToCurrentXamlRoot()
    {
        XamlRoot? current = XamlRoot;
        if (ReferenceEquals(
                current,
                _subscribedXamlRoot))
        {
            return;
        }

        UnsubscribeFromXamlRoot();
        _subscribedXamlRoot = current;
        if (_subscribedXamlRoot is not null)
        {
            _subscribedXamlRoot.Changed +=
                OnXamlRootChanged;
        }
    }

    private void UnsubscribeFromXamlRoot()
    {
        if (_subscribedXamlRoot is null)
        {
            return;
        }

        _subscribedXamlRoot.Changed -=
            OnXamlRootChanged;
        _subscribedXamlRoot = null;
    }

    private void OnXamlRootChanged(
        XamlRoot sender,
        XamlRootChangedEventArgs args)
    {
        if (!ReferenceEquals(
                sender,
                _subscribedXamlRoot))
        {
            return;
        }

        UpdateRendererViewport();
        InvalidateSurfaces();
    }

    private void UpdateRendererViewport()
    {
        _compositionRenderer?.UpdateSize(
            (float)Math.Max(1d, ActualWidth),
            (float)Math.Max(1d, ActualHeight));
    }

    private void OnPointerMoved(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        if (_compositionRenderer is null)
        {
            return;
        }

        Point position = args.GetCurrentPoint(this).Position;
        _pendingPointer = new Vector2(
            (float)position.X,
            (float)position.Y);
        _pointerDirty = true;
        EnsureVisualUpdateTimer();
    }

    private void EnsureVisualUpdateTimer()
    {
        if (_visualUpdateTimer is null)
        {
            _visualUpdateTimer = DispatcherQueue.CreateTimer();
            _visualUpdateTimer.IsRepeating = true;
            _visualUpdateTimer.Tick += OnVisualUpdateTick;
            UpdateVisualTimerInterval();
        }

        if (!_visualUpdateTimer.IsRunning)
        {
            _visualUpdateTimer.Start();
        }
    }

    private void UpdateVisualTimerInterval()
    {
        if (_visualUpdateTimer is null)
        {
            return;
        }

        int frameRate = Math.Clamp(
            Options.MaximumFrameRate,
            15,
            120);
        if (Options.Quality == LiquidGlassQuality.EnergySaver)
        {
            frameRate = Math.Min(frameRate, 30);
        }

        _visualUpdateTimer.Interval =
            TimeSpan.FromSeconds(1d / frameRate);
    }

    private void OnVisualUpdateTick(
        DispatcherQueueTimer sender,
        object args)
    {
        bool updateSurfaces = _surfacesDirty;
        bool updatePointer = _pointerDirty;
        _surfacesDirty = false;
        _pointerDirty = false;

        if (updateSurfaces)
        {
            PushSurfaceSnapshots();
        }

        if (updatePointer)
        {
            _compositionRenderer?.UpdatePointer(
                _pendingPointer);
        }

        if (!_surfacesDirty && !_pointerDirty)
        {
            sender.Stop();
        }
    }

    private void OnRendererStatusChanged(
        object? sender,
        LiquidGlassCaptureStatus status)
    {
        void ApplyStatus()
        {
            if (!ReferenceEquals(sender, _compositionRenderer))
            {
                return;
            }

            SetCaptureStatus(status);
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyStatus();
        }
        else
        {
            DispatcherQueue.TryEnqueue(ApplyStatus);
        }
    }

    private void ReportUnavailable(string reason)
    {
        LiquidGlassDiagnostics.Write("Host.SystemPolicy", reason);
        SetCaptureStatus(new LiquidGlassCaptureStatus(
            LiquidGlassCaptureState.Unavailable,
            CaptureStatus.AdapterName,
            CaptureStatus.DisplayName,
            0d,
            CaptureStatus.IsHdr,
            reason));
    }

    private void SetCaptureStatus(LiquidGlassCaptureStatus status)
    {
        LiquidGlassCaptureStatus previous = CaptureStatus;
        CaptureStatus = status;
        if (previous.State != status.State ||
            !string.Equals(previous.AdapterName, status.AdapterName, StringComparison.Ordinal) ||
            !string.Equals(previous.DisplayName, status.DisplayName, StringComparison.Ordinal) ||
            previous.IsHdr != status.IsHdr ||
            !string.Equals(previous.Message, status.Message, StringComparison.Ordinal))
        {
            LiquidGlassDiagnostics.Write(
                "Host.Status",
                $"State={status.State}，Adapter={status.AdapterName}，Display={status.DisplayName}，HDR={status.IsHdr}，Message={status.Message ?? "<无>"}。");
        }

        CaptureStatusChanged?.Invoke(this, status);
    }

    private Task WaitForLoadedAsync(Window window)
    {
        if (IsLoaded)
        {
            return Task.CompletedTask;
        }

        TaskCompletionSource completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        void RemoveTemporaryHandlers()
        {
            Loaded -= OnLoadedWhileAttaching;
            window.Closed -= OnWindowClosedWhileAttaching;
        }

        void OnLoadedWhileAttaching(
            object sender,
            RoutedEventArgs args)
        {
            RemoveTemporaryHandlers();
            completion.TrySetResult();
        }

        void OnWindowClosedWhileAttaching(
            object sender,
            WindowEventArgs args)
        {
            RemoveTemporaryHandlers();
            completion.TrySetException(
                new InvalidOperationException(
                    "The target Window closed before LiquidGlassHost was loaded."));
        }

        Loaded += OnLoadedWhileAttaching;
        window.Closed += OnWindowClosedWhileAttaching;
        return completion.Task;
    }

    private async void OnWindowClosed(
        object sender,
        WindowEventArgs args)
    {
        try
        {
            await DisposeAsync();
        }
        catch (Exception exception)
        {
            LiquidGlassDiagnostics.Write(
                "Host.Dispose",
                "窗口关闭期间释放液体玻璃资源失败。",
                exception);
        }
    }

}
