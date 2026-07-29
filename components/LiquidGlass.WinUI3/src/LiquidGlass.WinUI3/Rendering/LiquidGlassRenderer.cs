// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - D3D11 实时折射渲染器
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Rendering/LiquidGlassRenderer.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：单后台线程独占 D3D11 即时上下文、桌面复制帧与 SwapChain GPU 资源。

using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using SharpGen.Runtime;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WinUI;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace LiquidGlass.WinUI3.Rendering;

/// <summary>
/// Owns the zero-copy D3D11 path. All rendering and desktop duplication calls
/// happen on one background thread after initialization.
/// </summary>
internal sealed class LiquidGlassRenderer : IAsyncDisposable
{
    private static readonly FeatureLevel[] FeatureLevels =
    [
        FeatureLevel.Level_11_1,
        FeatureLevel.Level_11_0,
        FeatureLevel.Level_10_1,
        FeatureLevel.Level_10_0
    ];

    private readonly nint _window;
    private readonly object _stateGate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private LiquidGlassOptions _options;
    private LiquidGlassSurfaceSnapshot[] _surfaces = [];
    private Vector2 _pointer;
    private uint _pendingWidth;
    private uint _pendingHeight;
    private bool _resizePending;
    private bool _contentDirty = true;
    private bool _paused;
    private Task? _renderTask;

    private IDXGIFactory2? _factory;
    private IDXGIAdapter1? _adapter;
    private IDXGIOutput? _output;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGISwapChain1? _swapChain;
    private ID3D11Texture2D? _backBuffer;
    private ID3D11RenderTargetView? _renderTarget;
    private ID3D11Texture2D? _desktopTexture;
    private ID3D11ShaderResourceView? _desktopView;
    private ID3D11VertexShader? _vertexShader;
    private ID3D11PixelShader? _backdropShader;
    private ID3D11PixelShader? _horizontalBlurShader;
    private ID3D11PixelShader? _verticalBlurShader;
    private ID3D11PixelShader? _glassShader;
    private ID3D11Buffer? _frameBuffer;
    private ID3D11Buffer? _surfaceBuffer;
    private ID3D11Buffer? _blurBuffer;
    private ID3D11SamplerState? _sampler;
    private ID3D11RasterizerState? _rasterizer;
    private ID3D11BlendState? _glassBlend;
    private Vortice.WinUI.ISwapChainPanelNative? _panelNative;
    private NativeMethods.NativeRect _outputRect;
    private string _adapterName = string.Empty;
    private string _displayName = string.Empty;
    private string _outputColorSpaceName = "Unknown";
    private bool _isHdr;
    private volatile bool _hasDesktopFrame;
    private uint _lastCapturedWidth;
    private uint _lastCapturedHeight;
    private Format _lastCapturedFormat;
    private readonly Dictionary<float, BlurTarget> _blurTargets = [];
    private readonly HashSet<float> _requiredBlurSigmas = [];
    private readonly List<float> _staleBlurSigmas = [];

    public LiquidGlassRenderer(nint window, LiquidGlassOptions options)
    {
        _window = window;
        _options = options.Normalize();
    }

    public event EventHandler<LiquidGlassCaptureStatus>? StatusChanged;

    public LiquidGlassCaptureStatus Status { get; private set; } =
        LiquidGlassCaptureStatus.Detached;

    public void Initialize(SwapChainPanel panel, uint width, uint height)
    {
        if (_renderTask is not null)
        {
            throw new InvalidOperationException("The renderer is already initialized.");
        }

        width = Math.Max(width, 1u);
        height = Math.Max(height, 1u);
        LiquidGlassDiagnostics.Write(
            "Renderer.Initialize",
            $"开始初始化；目标像素尺寸={width}×{height}。");
        UpdateStatus(LiquidGlassCaptureState.Starting, "正在初始化实时桌面捕获…");

        try
        {
            CreateDeviceAndCapture();
            CreatePipeline();
            CreateSwapChain(panel, width, height);
            LiquidGlassDiagnostics.Write(
                "Renderer.Initialize",
                "D3D11、Desktop Duplication、Shader 与 SwapChain 均已初始化。");
            UpdateStatus(LiquidGlassCaptureState.Active, null);
            _renderTask = Task.Factory.StartNew(
                RenderLoop,
                _shutdown.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
        catch (Exception exception)
        {
            LiquidGlassDiagnostics.Write(
                "Renderer.Initialize",
                "初始化失败。",
                exception);
            DisposeDeviceResources();
            throw;
        }
    }

    public void UpdateOptions(LiquidGlassOptions options)
    {
        lock (_stateGate)
        {
            _options = options.Normalize();
            _contentDirty = true;
        }

        _wake.Set();
    }

    public void UpdateSize(uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return;
        }

        lock (_stateGate)
        {
            _pendingWidth = width;
            _pendingHeight = height;
            _resizePending = true;
            _contentDirty = true;
        }

        _wake.Set();
    }

    public void UpdateSurfaces(LiquidGlassSurfaceSnapshot[] surfaces)
    {
        lock (_stateGate)
        {
            _surfaces = surfaces;
            _contentDirty = true;
        }

        _wake.Set();
    }

    public void UpdatePointer(Vector2 pointer)
    {
        lock (_stateGate)
        {
            _pointer = pointer;
            _contentDirty = true;
        }

        _wake.Set();
    }

    public void SetPaused(bool paused)
    {
        lock (_stateGate)
        {
            _paused = paused;
        }

        _wake.Set();
    }

    public async ValueTask DisposeAsync()
    {
        if (_shutdown.IsCancellationRequested)
        {
            return;
        }

        _panelNative?.SetSwapChain(null);
        _shutdown.Cancel();
        _wake.Set();

        if (_renderTask is not null)
        {
            try
            {
                await _renderTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        DisposeDeviceResources();
        UpdateStatus(LiquidGlassCaptureState.Detached, null);
        _wake.Dispose();
        _shutdown.Dispose();
    }

    private void CreateDeviceAndCapture()
    {
        LiquidGlassDiagnostics.Write("Renderer.DXGI", "创建 DXGI Factory。");
        _factory = CreateDXGIFactory1<IDXGIFactory2>();
        SelectOutput(_factory, out _adapter, out _output, out _outputRect);
        LiquidGlassDiagnostics.Write(
            "Renderer.Output",
            $"已选择显示输出；桌面区域={_outputRect.Width}×{_outputRect.Height}。");

        DeviceCreationFlags flags = DeviceCreationFlags.BgraSupport;
        Result result = D3D11CreateDevice(
            _adapter,
            DriverType.Unknown,
            flags,
            FeatureLevels,
            out ID3D11Device device,
            out _,
            out ID3D11DeviceContext context);
        result.CheckError();
        _device = device;
        _context = context;

        _adapterName = _adapter.Description1.Description.TrimEnd('\0');
        OutputDescription outputDescription = _output.Description;
        _displayName = outputDescription.DeviceName.TrimEnd('\0');
        LiquidGlassDiagnostics.Write(
            "Renderer.Device",
            $"D3D11 设备创建成功；Adapter={_adapterName}，Display={_displayName}。");

        using (IDXGIOutput6? output6 = _output.QueryInterfaceOrNull<IDXGIOutput6>())
        {
            if (output6 is not null)
            {
                OutputDescription1 description = output6.Description1;
                _outputColorSpaceName = description.ColorSpace.ToString();
                _isHdr = description.ColorSpace is
                    ColorSpaceType.RgbFullG2084NoneP2020 or
                    ColorSpaceType.RgbStudioG2084NoneP2020;
                LiquidGlassDiagnostics.Write(
                    "Renderer.Color",
                    $"显示输出颜色空间={_outputColorSpaceName}，HDR={_isHdr}。");
            }
        }

        CreateDuplication();
    }

    private void SelectOutput(
        IDXGIFactory2 factory,
        out IDXGIAdapter1 selectedAdapter,
        out IDXGIOutput selectedOutput,
        out NativeMethods.NativeRect selectedRect)
    {
        NativeMethods.TryGetClientScreenRect(_window, out NativeMethods.NativeRect clientRect);
        long bestArea = -1;
        IDXGIAdapter1? bestAdapter = null;
        IDXGIOutput? bestOutput = null;
        NativeMethods.NativeRect bestRect = default;

        for (uint adapterIndex = 0;
             factory.EnumAdapters1(adapterIndex, out IDXGIAdapter1? adapter).Success;
             adapterIndex++)
        {
            if (adapter is null)
            {
                continue;
            }

            bool retainedAdapter = false;
            for (uint outputIndex = 0;
                 adapter.EnumOutputs(outputIndex, out IDXGIOutput? output).Success;
                 outputIndex++)
            {
                if (output is null)
                {
                    continue;
                }

                OutputDescription description = output.Description;
                if (!description.AttachedToDesktop)
                {
                    output.Dispose();
                    continue;
                }

                RawRect coordinates = description.DesktopCoordinates;
                NativeMethods.NativeRect candidate = new(
                    coordinates.Left,
                    coordinates.Top,
                    coordinates.Right,
                    coordinates.Bottom);
                int overlapWidth = Math.Max(
                    0,
                    Math.Min(clientRect.Right, candidate.Right) -
                    Math.Max(clientRect.Left, candidate.Left));
                int overlapHeight = Math.Max(
                    0,
                    Math.Min(clientRect.Bottom, candidate.Bottom) -
                    Math.Max(clientRect.Top, candidate.Top));
                long overlapArea = (long)overlapWidth * overlapHeight;

                if (bestOutput is null || overlapArea > bestArea)
                {
                    bestOutput?.Dispose();
                    if (bestAdapter is not null && !ReferenceEquals(bestAdapter, adapter))
                    {
                        bestAdapter.Dispose();
                    }

                    bestOutput = output;
                    bestAdapter = adapter;
                    bestRect = candidate;
                    bestArea = overlapArea;
                    retainedAdapter = true;
                }
                else
                {
                    output.Dispose();
                }
            }

            if (!retainedAdapter && !ReferenceEquals(adapter, bestAdapter))
            {
                adapter.Dispose();
            }
        }

        selectedAdapter = bestAdapter ??
            throw new InvalidOperationException("找不到可用于桌面捕获的显示适配器。");
        selectedOutput = bestOutput ??
            throw new InvalidOperationException("找不到连接到桌面的显示器。");
        selectedRect = bestRect;
    }

    private void CreateDuplication()
    {
        LiquidGlassDiagnostics.Write(
            "Renderer.Duplication",
            "创建 DuplicateOutput1 会话。");
        _duplication?.Dispose();
        _duplication = null;
        using IDXGIOutput5 output5 = _output!.QueryInterface<IDXGIOutput5>();
        _duplication = output5.DuplicateOutput1(
            _device!,
            [
                Format.B8G8R8A8_UNorm,
                Format.R8G8B8A8_UNorm,
                Format.R16G16B16A16_Float
            ]);
        LiquidGlassDiagnostics.Write(
            "Renderer.Duplication",
            "DuplicateOutput1 会话创建成功。");
    }

    private void CreatePipeline()
    {
        LiquidGlassDiagnostics.Write(
            "Renderer.Shader",
            "读取并编译 VSMain、PSBackdrop、PSBlurHorizontal、PSBlurVertical、PSLiquidGlass。");
        string shaderSource = ReadShaderSource();
        ShaderFlags shaderFlags =
            ShaderFlags.OptimizationLevel3 |
            ShaderFlags.WarningsAreErrors;
        ReadOnlyMemory<byte> vertexBytecode = Compiler.Compile(
            shaderSource,
            "VSMain",
            "LiquidGlass.hlsl",
            "vs_5_0",
            shaderFlags);
        ReadOnlyMemory<byte> backdropBytecode = Compiler.Compile(
            shaderSource,
            "PSBackdrop",
            "LiquidGlass.hlsl",
            "ps_5_0",
            shaderFlags);
        ReadOnlyMemory<byte> horizontalBlurBytecode = Compiler.Compile(
            shaderSource,
            "PSBlurHorizontal",
            "LiquidGlass.hlsl",
            "ps_5_0",
            shaderFlags);
        ReadOnlyMemory<byte> verticalBlurBytecode = Compiler.Compile(
            shaderSource,
            "PSBlurVertical",
            "LiquidGlass.hlsl",
            "ps_5_0",
            shaderFlags);
        ReadOnlyMemory<byte> glassBytecode = Compiler.Compile(
            shaderSource,
            "PSLiquidGlass",
            "LiquidGlass.hlsl",
            "ps_5_0",
            shaderFlags);

        _vertexShader = _device!.CreateVertexShader(vertexBytecode.Span);
        _backdropShader = _device.CreatePixelShader(backdropBytecode.Span);
        _horizontalBlurShader =
            _device.CreatePixelShader(horizontalBlurBytecode.Span);
        _verticalBlurShader =
            _device.CreatePixelShader(verticalBlurBytecode.Span);
        _glassShader = _device.CreatePixelShader(glassBytecode.Span);
        _frameBuffer = _device.CreateConstantBuffer<FrameConstants>();
        _surfaceBuffer = _device.CreateConstantBuffer<SurfaceConstants>();
        _blurBuffer = _device.CreateConstantBuffer<BlurConstants>();
        _sampler = _device.CreateSamplerState(SamplerDescription.LinearClamp);

        RasterizerDescription rasterizerDescription = RasterizerDescription.CullNone;
        rasterizerDescription.ScissorEnable = true;
        _rasterizer = _device.CreateRasterizerState(rasterizerDescription);
        _glassBlend = _device.CreateBlendState(BlendDescription.NonPremultiplied);
        LiquidGlassDiagnostics.Write(
            "Renderer.Shader",
            "Shader 与固定管线资源创建成功。");
    }

    private void CreateSwapChain(SwapChainPanel panel, uint width, uint height)
    {
        LiquidGlassDiagnostics.Write(
            "Renderer.SwapChain",
            $"创建 Composition SwapChain；尺寸={width}×{height}。");
        SwapChainDescription1 description = new()
        {
            Width = width,
            Height = height,
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = SampleDescription.Default,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied
        };

        _swapChain = _factory!.CreateSwapChainForComposition(_device!, description, null);
        using (IDXGISwapChain3 swapChain3 = _swapChain.QueryInterface<IDXGISwapChain3>())
        {
            swapChain3.SetColorSpace1(ColorSpaceType.RgbFullG22NoneP709);
        }

        LiquidGlassDiagnostics.Write(
            "Renderer.Color",
            "交换链格式=B8G8R8A8_UNorm，输出颜色空间=RgbFullG22NoneP709（SDR sRGB/Rec.709）。");
        _panelNative = new Vortice.WinUI.ISwapChainPanelNative(panel);
        _panelNative.SetSwapChain(_swapChain).CheckError();
        CreateBackBuffer();
        LiquidGlassDiagnostics.Write(
            "Renderer.SwapChain",
            "SwapChain 已绑定至 SwapChainPanel。");
    }

    private void CreateBackBuffer()
    {
        _renderTarget?.Dispose();
        _backBuffer?.Dispose();
        _backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
        _renderTarget = _device!.CreateRenderTargetView(_backBuffer);
    }

    private void RenderLoop()
    {
        LiquidGlassDiagnostics.Write(
            "Renderer.Loop",
            "后台渲染循环已启动。");
        Stopwatch fpsClock = Stopwatch.StartNew();
        int frames = 0;
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                LiquidGlassOptions options;
                bool paused;
                lock (_stateGate)
                {
                    options = _options;
                    paused = _paused;
                }

                if (paused)
                {
                    _wake.Wait(250, _shutdown.Token);
                    _wake.Reset();
                    continue;
                }

                ApplyPendingResize();

                bool captured = TryAcquireDesktopFrame();

                bool shouldDraw;
                lock (_stateGate)
                {
                    shouldDraw = captured || _contentDirty;
                    _contentDirty = false;
                }

                if (shouldDraw && _hasDesktopFrame)
                {
                    Render();
                    frames++;
                }

                if (fpsClock.ElapsedMilliseconds >= 1000)
                {
                    double fps = frames * 1000d / fpsClock.Elapsed.TotalMilliseconds;
                    frames = 0;
                    fpsClock.Restart();
                    UpdateStatus(
                        LiquidGlassCaptureState.Active,
                        null,
                        fps);
                }

                int frameDelay = Math.Max(1, 1000 / options.MaximumFrameRate);
                if (!captured)
                {
                    _wake.Wait(frameDelay, _shutdown.Token);
                    _wake.Reset();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            LiquidGlassDiagnostics.Write(
                "Renderer.Loop",
                "渲染循环异常停止。",
                exception);
            UpdateStatus(
                LiquidGlassCaptureState.Faulted,
                $"实时捕获已停止：{exception.Message}");
        }
        finally
        {
            LiquidGlassDiagnostics.Write(
                "Renderer.Loop",
                "后台渲染循环已退出。");
            _context?.ClearState();
            _context?.Flush();
        }
    }

    private bool TryAcquireDesktopFrame()
    {
        if (_duplication is null)
        {
            return false;
        }

        IDXGIResource? desktopResource = null;
        bool acquired = false;
        try
        {
            Result result = _duplication.AcquireNextFrame(
                8,
                out _,
                out desktopResource);
            if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
            {
                return false;
            }

            if (result.Code == Vortice.DXGI.ResultCode.AccessLost.Code)
            {
                CreateDuplication();
                return false;
            }

            result.CheckError();
            acquired = true;
            using ID3D11Texture2D capturedTexture =
                desktopResource.QueryInterface<ID3D11Texture2D>();
            EnsureDesktopTexture(capturedTexture.Description);

            UnbindPixelShaderInputs();
            _context!.CopyResource(_desktopTexture!, capturedTexture);
            if (!_hasDesktopFrame)
            {
                bool isLinearScRgb =
                    capturedTexture.Description.Format == Format.R16G16B16A16_Float;
                LiquidGlassDiagnostics.Write(
                    "Renderer.Frame",
                    $"取得首个桌面帧；尺寸={capturedTexture.Description.Width}×{capturedTexture.Description.Height}，" +
                    $"格式={capturedTexture.Description.Format}，" +
                    $"输入解释={(isLinearScRgb ? "linear scRGB" : "SDR sRGB")}，" +
                    $"通道语义=typed SRV logical RGBA（不手工交换 B/R），" +
                    $"显示颜色空间={_outputColorSpaceName}，HDR={_isHdr}。");
            }
            _hasDesktopFrame = true;
            return true;
        }
        finally
        {
            desktopResource?.Dispose();
            if (acquired)
            {
                _duplication.ReleaseFrame();
            }
        }
    }

    private void EnsureDesktopTexture(Texture2DDescription capturedDescription)
    {
        if (_desktopTexture is not null &&
            _lastCapturedWidth == capturedDescription.Width &&
            _lastCapturedHeight == capturedDescription.Height &&
            _lastCapturedFormat == capturedDescription.Format)
        {
            return;
        }

        _desktopView?.Dispose();
        _desktopTexture?.Dispose();

        Texture2DDescription description = capturedDescription;
        description.Usage = ResourceUsage.Default;
        description.BindFlags = BindFlags.ShaderResource;
        description.CPUAccessFlags = CpuAccessFlags.None;
        description.MiscFlags = ResourceOptionFlags.None;
        description.MipLevels = 1;
        description.ArraySize = 1;
        description.SampleDescription = SampleDescription.Default;
        _desktopTexture = _device!.CreateTexture2D(description);
        _desktopView = _device.CreateShaderResourceView(_desktopTexture);
        _lastCapturedWidth = capturedDescription.Width;
        _lastCapturedHeight = capturedDescription.Height;
        _lastCapturedFormat = capturedDescription.Format;
    }

    private void ApplyPendingResize()
    {
        uint width;
        uint height;
        lock (_stateGate)
        {
            if (!_resizePending)
            {
                return;
            }

            width = _pendingWidth;
            height = _pendingHeight;
            _resizePending = false;
        }

        if (width == 0 || height == 0)
        {
            return;
        }

        UnbindPixelShaderInputs();
        _context!.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
        DisposeBlurTargets();
        _renderTarget?.Dispose();
        _renderTarget = null;
        _backBuffer?.Dispose();
        _backBuffer = null;
        _swapChain!.ResizeBuffers(2, width, height, Format.B8G8R8A8_UNorm).CheckError();
        CreateBackBuffer();
    }

    private void Render()
    {
        LiquidGlassSurfaceSnapshot[] surfaces;
        LiquidGlassOptions options;
        Vector2 pointer;
        lock (_stateGate)
        {
            surfaces = _surfaces;
            options = _options;
            pointer = _pointer;
        }

        Texture2DDescription backBufferDescription = _backBuffer!.Description;
        int width = checked((int)backBufferDescription.Width);
        int height = checked((int)backBufferDescription.Height);
        if (!NativeMethods.TryGetClientScreenRect(_window, out NativeMethods.NativeRect windowRect))
        {
            return;
        }

        float rasterizationScale = surfaces.Length > 0
            ? MathF.Max(surfaces[0].RasterizationScale, 0.01f)
            : 1f;
        FrameConstants frameConstants = new(
            new Vector4(windowRect.Left, windowRect.Top, windowRect.Width, windowRect.Height),
            new Vector4(_outputRect.Left, _outputRect.Top, _outputRect.Width, _outputRect.Height),
            new Vector4(width, height, rasterizationScale, 0f),
            new Vector4(pointer, (float)_clock.Elapsed.TotalSeconds, 1f),
            new Vector4(
                options.BackdropTintColor.R / 255f,
                options.BackdropTintColor.G / 255f,
                options.BackdropTintColor.B / 255f,
                (float)options.BackdropTintOpacity),
            new Vector4(
                _lastCapturedFormat == Format.R16G16B16A16_Float ? 1f : 0f,
                _isHdr ? 1f : 0f,
                0f,
                0f));

        _context!.UpdateSubresource(in frameConstants, _frameBuffer!);
        ConfigureFullScreenPipeline(width, height);
        PrepareBlurTargets(surfaces, (uint)width, (uint)height);
        RenderBlurTargets(width, height);

        UnbindPixelShaderInputs();
        _context.OMSetRenderTargets(_renderTarget!, null);
        _context.RSSetViewport(new Viewport(width, height));
        _context.PSSetShaderResource(0, _desktopView!);
        _context.PSSetShaderResource(1, null!);

        _context.RSSetScissorRect(0, 0, width, height);
        _context.OMSetBlendState(null);
        _context.PSSetShader(_backdropShader);
        _context.Draw(3, 0);

        _context.OMSetBlendState(_glassBlend);
        _context.PSSetShader(_glassShader);
        foreach (LiquidGlassSurfaceSnapshot surface in surfaces)
        {
            if (surface.Bounds.Z < 2f || surface.Bounds.W < 2f)
            {
                continue;
            }

            LiquidGlassMaterial material = surface.Material.Normalize();
            float scale = MathF.Max(
                surface.RasterizationScale,
                0.01f);
            float refractionHeight =
                (float)material.RefractionHeight * scale;
            float refractionAmount =
                (float)material.RefractionAmount * scale;
            float blurSigma = GetBlurSigma(surface, material);
            BlurTarget? blurTarget = null;
            bool useFilteredSource =
                blurSigma > 0f &&
                _blurTargets.TryGetValue(
                    blurSigma,
                    out blurTarget);
            int shadowMargin = (int)Math.Ceiling(
                28f * scale +
                refractionAmount);
            int left = Math.Clamp((int)Math.Floor(surface.Bounds.X) - shadowMargin, 0, width);
            int top = Math.Clamp((int)Math.Floor(surface.Bounds.Y) - shadowMargin, 0, height);
            int right = Math.Clamp(
                (int)Math.Ceiling(surface.Bounds.X + surface.Bounds.Z) + shadowMargin,
                left,
                width);
            int bottom = Math.Clamp(
                (int)Math.Ceiling(surface.Bounds.Y + surface.Bounds.W) + shadowMargin,
                top,
                height);
            if (right <= left || bottom <= top)
            {
                continue;
            }

            SurfaceConstants surfaceConstants = new(
                surface.Bounds,
                new Vector4(
                    surface.CornerRadius,
                    refractionHeight,
                    refractionAmount,
                    (float)material.ChromaticAberration),
                new Vector4(
                    blurSigma,
                    (float)material.TintOpacity,
                    (float)material.HighlightOpacity,
                    (float)material.ShadowOpacity),
                new Vector4(
                    surface.Interaction,
                    1f,
                    material.DepthEffect ? 1f : 0f,
                    useFilteredSource ? 1f : 0f),
                surface.CornerRadii);
            _context.UpdateSubresource(in surfaceConstants, _surfaceBuffer!);
            _context.PSSetShaderResource(
                1,
                useFilteredSource
                    ? blurTarget!.VerticalView
                    : null!);
            _context.RSSetScissorRect(left, top, right - left, bottom - top);
            _context.Draw(3, 0);
        }

        UnbindPixelShaderInputs();
        Result result = _swapChain!.Present(1, PresentFlags.None);
        result.CheckError();
    }

    private void ConfigureFullScreenPipeline(
        int width,
        int height)
    {
        _context!.RSSetViewport(new Viewport(width, height));
        _context.RSSetState(_rasterizer);
        _context.IASetInputLayout(null);
        _context.IASetPrimitiveTopology(
            PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vertexShader);
        _context.PSSetConstantBuffer(0, _frameBuffer);
        _context.PSSetConstantBuffer(1, _surfaceBuffer);
        _context.PSSetConstantBuffer(2, _blurBuffer);
        _context.PSSetSampler(0, _sampler);
        _context.RSSetScissorRect(0, 0, width, height);
    }

    private void PrepareBlurTargets(
        ReadOnlySpan<LiquidGlassSurfaceSnapshot> surfaces,
        uint width,
        uint height)
    {
        _requiredBlurSigmas.Clear();
        foreach (LiquidGlassSurfaceSnapshot surface in surfaces)
        {
            if (surface.Bounds.Z < 2f ||
                surface.Bounds.W < 2f)
            {
                continue;
            }

            LiquidGlassMaterial material =
                surface.Material.Normalize();
            float sigma = GetBlurSigma(surface, material);
            if (sigma > 0f)
            {
                _requiredBlurSigmas.Add(sigma);
            }
        }

        _staleBlurSigmas.Clear();
        foreach ((float sigma, BlurTarget target) in
                 _blurTargets)
        {
            if (!_requiredBlurSigmas.Contains(sigma) ||
                !target.Matches(
                    width,
                    height,
                    _lastCapturedFormat))
            {
                _staleBlurSigmas.Add(sigma);
            }
        }

        foreach (float sigma in _staleBlurSigmas)
        {
            _blurTargets[sigma].Dispose();
            _blurTargets.Remove(sigma);
        }

        foreach (float sigma in _requiredBlurSigmas)
        {
            if (!_blurTargets.ContainsKey(sigma))
            {
                _blurTargets.Add(
                    sigma,
                    BlurTarget.Create(
                        _device!,
                        width,
                        height,
                        _lastCapturedFormat));
            }
        }
    }

    private void RenderBlurTargets(
        int width,
        int height)
    {
        _context!.OMSetBlendState(null);
        _context.RSSetScissorRect(0, 0, width, height);
        foreach (float sigma in _requiredBlurSigmas)
        {
            BlurTarget target = _blurTargets[sigma];
            float cutoffRadius =
                MathF.Min(32f, MathF.Ceiling(sigma * 3f));
            BlurConstants blurConstants = new(
                new Vector4(
                    sigma,
                    cutoffRadius,
                    0f,
                    0f));
            _context.UpdateSubresource(
                in blurConstants,
                _blurBuffer!);

            UnbindPixelShaderInputs();
            _context.OMSetRenderTargets(
                target.HorizontalTarget,
                null);
            _context.PSSetShaderResource(
                0,
                _desktopView!);
            _context.PSSetShader(
                _horizontalBlurShader);
            _context.Draw(3, 0);

            UnbindPixelShaderInputs();
            _context.OMSetRenderTargets(
                target.VerticalTarget,
                null);
            _context.PSSetShaderResource(
                1,
                target.HorizontalView);
            _context.PSSetShader(
                _verticalBlurShader);
            _context.Draw(3, 0);

            UnbindPixelShaderInputs();
            _context.OMSetRenderTargets(
                (ID3D11RenderTargetView)null!,
                null);
        }
    }

    private static float GetBlurSigma(
        LiquidGlassSurfaceSnapshot surface,
        LiquidGlassMaterial material)
    {
        float sigma =
            (float)material.BlurRadius *
            MathF.Max(surface.RasterizationScale, 0.01f);
        if (sigma <= 0.01f)
        {
            return 0f;
        }

        return MathF.Round(sigma * 16f) / 16f;
    }

    private void UnbindPixelShaderInputs()
    {
        _context!.PSSetShaderResource(0, null!);
        _context.PSSetShaderResource(1, null!);
    }

    private void DisposeBlurTargets()
    {
        foreach (BlurTarget target in
                 _blurTargets.Values)
        {
            target.Dispose();
        }

        _blurTargets.Clear();
        _requiredBlurSigmas.Clear();
        _staleBlurSigmas.Clear();
    }

    private void UpdateStatus(
        LiquidGlassCaptureState state,
        string? message,
        double? framesPerSecond = null)
    {
        LiquidGlassCaptureStatus next = new(
            state,
            _adapterName,
            _displayName,
            framesPerSecond ?? Status.FramesPerSecond,
            _isHdr,
            message);
        Status = next;
        StatusChanged?.Invoke(this, next);
    }

    private void DisposeDeviceResources()
    {
        _context?.ClearState();
        DisposeBlurTargets();
        _duplication?.Dispose();
        _desktopView?.Dispose();
        _desktopTexture?.Dispose();
        _glassBlend?.Dispose();
        _rasterizer?.Dispose();
        _sampler?.Dispose();
        _surfaceBuffer?.Dispose();
        _blurBuffer?.Dispose();
        _frameBuffer?.Dispose();
        _glassShader?.Dispose();
        _verticalBlurShader?.Dispose();
        _horizontalBlurShader?.Dispose();
        _backdropShader?.Dispose();
        _vertexShader?.Dispose();
        _renderTarget?.Dispose();
        _backBuffer?.Dispose();
        _swapChain?.Dispose();
        _panelNative?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
        _output?.Dispose();
        _adapter?.Dispose();
        _factory?.Dispose();

        _duplication = null;
        _desktopView = null;
        _desktopTexture = null;
        _glassBlend = null;
        _rasterizer = null;
        _sampler = null;
        _surfaceBuffer = null;
        _blurBuffer = null;
        _frameBuffer = null;
        _glassShader = null;
        _verticalBlurShader = null;
        _horizontalBlurShader = null;
        _backdropShader = null;
        _vertexShader = null;
        _renderTarget = null;
        _backBuffer = null;
        _swapChain = null;
        _panelNative = null;
        _context = null;
        _device = null;
        _output = null;
        _adapter = null;
        _factory = null;
    }

    private static string ReadShaderSource()
    {
        Assembly assembly = typeof(LiquidGlassRenderer).Assembly;
        const string resourceName = "LiquidGlass.WinUI3.Shaders.LiquidGlass.hlsl";
        using Stream stream = assembly.GetManifestResourceStream(resourceName) ??
            throw new InvalidOperationException($"Embedded shader '{resourceName}' was not found.");
        using StreamReader reader = new(stream);
        char[] source = reader.ReadToEnd().ToCharArray();

        // The Vortice string convenience overload ultimately forwards a byte
        // count to D3DCompile. Keeping the runtime source ASCII-only prevents
        // multibyte documentation comments from shortening the submitted
        // buffer while retaining original line numbers for diagnostics.
        for (int index = 0; index < source.Length; index++)
        {
            if (source[index] > 0x7f)
            {
                source[index] = ' ';
            }
        }

        return new string(source);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FrameConstants(
        Vector4 WindowRect,
        Vector4 OutputRect,
        Vector4 RenderInfo,
        Vector4 PointerInfo,
        Vector4 BackdropTint,
        Vector4 SourceColorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SurfaceConstants(
        Vector4 Bounds,
        Vector4 Optics,
        Vector4 Appearance,
        Vector4 Interaction,
        Vector4 CornerRadii);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct BlurConstants(
        Vector4 Parameters);

    private sealed class BlurTarget : IDisposable
    {
        private BlurTarget(
            uint width,
            uint height,
            Format format,
            ID3D11Texture2D horizontalTexture,
            ID3D11RenderTargetView horizontalTarget,
            ID3D11ShaderResourceView horizontalView,
            ID3D11Texture2D verticalTexture,
            ID3D11RenderTargetView verticalTarget,
            ID3D11ShaderResourceView verticalView)
        {
            Width = width;
            Height = height;
            Format = format;
            HorizontalTexture = horizontalTexture;
            HorizontalTarget = horizontalTarget;
            HorizontalView = horizontalView;
            VerticalTexture = verticalTexture;
            VerticalTarget = verticalTarget;
            VerticalView = verticalView;
        }

        public uint Width { get; }

        public uint Height { get; }

        public Format Format { get; }

        public ID3D11Texture2D HorizontalTexture { get; }

        public ID3D11RenderTargetView HorizontalTarget { get; }

        public ID3D11ShaderResourceView HorizontalView { get; }

        public ID3D11Texture2D VerticalTexture { get; }

        public ID3D11RenderTargetView VerticalTarget { get; }

        public ID3D11ShaderResourceView VerticalView { get; }

        public static BlurTarget Create(
            ID3D11Device device,
            uint width,
            uint height,
            Format format)
        {
            Texture2DDescription description = new()
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = format,
                SampleDescription = SampleDescription.Default,
                Usage = ResourceUsage.Default,
                BindFlags =
                    BindFlags.RenderTarget |
                    BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.None
            };

            ID3D11Texture2D? horizontalTexture = null;
            ID3D11RenderTargetView? horizontalTarget = null;
            ID3D11ShaderResourceView? horizontalView = null;
            ID3D11Texture2D? verticalTexture = null;
            ID3D11RenderTargetView? verticalTarget = null;
            ID3D11ShaderResourceView? verticalView = null;
            try
            {
                horizontalTexture =
                    device.CreateTexture2D(description);
                horizontalTarget =
                    device.CreateRenderTargetView(
                        horizontalTexture);
                horizontalView =
                    device.CreateShaderResourceView(
                        horizontalTexture);
                verticalTexture =
                    device.CreateTexture2D(description);
                verticalTarget =
                    device.CreateRenderTargetView(
                        verticalTexture);
                verticalView =
                    device.CreateShaderResourceView(
                        verticalTexture);

                return new BlurTarget(
                    width,
                    height,
                    format,
                    horizontalTexture,
                    horizontalTarget,
                    horizontalView,
                    verticalTexture,
                    verticalTarget,
                    verticalView);
            }
            catch
            {
                verticalView?.Dispose();
                verticalTarget?.Dispose();
                verticalTexture?.Dispose();
                horizontalView?.Dispose();
                horizontalTarget?.Dispose();
                horizontalTexture?.Dispose();
                throw;
            }
        }

        public bool Matches(
            uint width,
            uint height,
            Format format) =>
            Width == width &&
            Height == height &&
            Format == format;

        public void Dispose()
        {
            VerticalView.Dispose();
            VerticalTarget.Dispose();
            VerticalTexture.Dispose();
            HorizontalView.Dispose();
            HorizontalTarget.Dispose();
            HorizontalTexture.Dispose();
        }
    }

}
