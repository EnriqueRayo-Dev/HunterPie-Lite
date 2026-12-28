using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Native;
using SharpGen.Runtime;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;
using DXGIAlphaMode = Vortice.DXGI.AlphaMode;
using D3DFeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace HunterPie.Lite.Overlay;

/// <summary>
/// Hardware-accelerated single-surface DirectComposition + DXGI FlipDiscard + Direct2D1 + DirectWrite host.
/// Targets the exact DXGI adapter owning the game's monitor (avoiding cross-adapter copies on iGPU+dGPU PCs),
/// sets MaximumFrameLatency = 1, uses 2 FlipDiscard buffers, and reports MPO hardware plane availability.
/// </summary>
public sealed class DirectCompositionSurface : IDisposable
{
    private const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    private const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    private const uint SwapChainBufferCount = 2;

    private readonly ILogger _logger = LoggerFactory.Create();
    private readonly nint _hwnd;
    private ID3D11Device? _d3dDevice;
    private IDXGIDevice? _dxgiDevice;
    private IDXGIFactory2? _dxgiFactory;
    private IDXGISwapChain1? _swapChain;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;
    private ID2D1Factory1? _d2dFactory;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _d2dContext;
    private ID2D1Bitmap1? _targetBitmap;
    private IDWriteFactory? _dwriteFactory;
    private RenderResources? _resources;

    private int _pixelWidth;
    private int _pixelHeight;
    private float _dpi = 96f;
    private bool _disposed;
    private bool _loggedDisplayDiagnostics;

    public int PixelWidth => _pixelWidth;
    public int PixelHeight => _pixelHeight;
    public float Dpi => _dpi;
    public float DipWidth => _pixelWidth * 96f / _dpi;
    public float DipHeight => _pixelHeight * 96f / _dpi;
    public bool IsInitialized => _d2dContext is not null && _targetBitmap is not null;
    public string AdapterName { get; private set; } = string.Empty;
    public bool? SupportsHardwareMpo { get; private set; }

    public DirectCompositionSurface(nint hwnd, int pixelWidth, int pixelHeight, float dpi)
    {
        _hwnd = hwnd;
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        _dpi = dpi > 0 ? dpi : 96f;

        CreateDeviceResources();
    }

    public void Resize(int pixelWidth, int pixelHeight, float dpi)
    {
        int w = Math.Max(1, pixelWidth);
        int h = Math.Max(1, pixelHeight);
        float newDpi = dpi > 0 ? dpi : 96f;

        bool sizeChanged = w != _pixelWidth || h != _pixelHeight;
        bool dpiChanged = Math.Abs(newDpi - _dpi) > 0.1f;

        if (!sizeChanged && !dpiChanged)
            return;

        _pixelWidth = w;
        _pixelHeight = h;
        _dpi = newDpi;

        if (_swapChain is null || _d2dContext is null)
        {
            RecreateDeviceResources();
            return;
        }

        if (sizeChanged)
        {
            _d2dContext.Target = null;
            _targetBitmap?.Dispose();
            _targetBitmap = null;

            Result resizeResult = _swapChain.ResizeBuffers(
                bufferCount: SwapChainBufferCount,
                width: (uint)_pixelWidth,
                height: (uint)_pixelHeight,
                newFormat: Format.B8G8R8A8_UNorm,
                swapChainFlags: SwapChainFlags.None
            );

            if (resizeResult.Failure)
            {
                RecreateDeviceResources();
                return;
            }

            BindBackBufferTarget();
        }
        else if (dpiChanged)
        {
            _d2dContext.SetDpi(_dpi, _dpi);
        }
    }

    public void Render(Action<ID2D1DeviceContext, RenderResources, float, float> drawCallback)
    {
        if (_disposed)
            return;

        if (!IsInitialized)
            RecreateDeviceResources();

        if (_d2dContext is null || _swapChain is null || _resources is null)
            return;

        try
        {
            _d2dContext.BeginDraw();
            _d2dContext.Clear(new Color4(0f, 0f, 0f, 0f));

            drawCallback(_d2dContext, _resources, DipWidth, DipHeight);

            Result endResult = _d2dContext.EndDraw();
            if (endResult.Failure)
            {
                if (IsDeviceLost(endResult.Code))
                    RecreateDeviceResources();
                return;
            }

            // syncInterval = 0: never stall our message thread on VSync, let DirectComposition compose smoothly
            Result presentResult = _swapChain.Present(0, PresentFlags.None);
            if (presentResult.Failure && IsDeviceLost(presentResult.Code))
            {
                RecreateDeviceResources();
                return;
            }

            _dcompDevice?.Commit();
        }
        catch (SharpGenException ex) when (IsDeviceLost(ex.ResultCode.Code))
        {
            RecreateDeviceResources();
        }
    }

    private void CreateDeviceResources()
    {
        D3DFeatureLevel[] featureLevels =
        [
            D3DFeatureLevel.Level_11_1,
            D3DFeatureLevel.Level_11_0,
            D3DFeatureLevel.Level_10_1,
            D3DFeatureLevel.Level_10_0
        ];

        _dxgiFactory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);
        IDXGIAdapter1? matchedAdapter = TrySelectMonitorAdapter(_dxgiFactory, out string adapterName, out bool? supportsMpo);
        AdapterName = adapterName;
        SupportsHardwareMpo = supportsMpo;

        try
        {
            if (matchedAdapter is not null)
            {
                D3D11.D3D11CreateDevice(
                    matchedAdapter,
                    DriverType.Unknown,
                    DeviceCreationFlags.BgraSupport,
                    featureLevels,
                    out _d3dDevice
                ).CheckError();
            }
            else
            {
                _d3dDevice = D3D11.D3D11CreateDevice(
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    featureLevels
                );
            }
        }
        catch
        {
            _d3dDevice?.Dispose();
            _d3dDevice = null;
            try
            {
                _d3dDevice = D3D11.D3D11CreateDevice(
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    featureLevels
                );
            }
            catch
            {
                // Fallback to WARP software adapter on headless/virtual machines without DX11 hardware
                _d3dDevice = D3D11.D3D11CreateDevice(
                    DriverType.Warp,
                    DeviceCreationFlags.BgraSupport,
                    featureLevels
                );
                AdapterName = "WARP Software";
            }
        }
        finally
        {
            matchedAdapter?.Dispose();
        }

        _dxgiDevice = _d3dDevice!.QueryInterface<IDXGIDevice>();
        try
        {
            using IDXGIDevice1 dxgiDevice1 = _d3dDevice.QueryInterface<IDXGIDevice1>();
            dxgiDevice1.MaximumFrameLatency = 1;
        }
        catch
        {
            // Non-critical if adapter does not expose IDXGIDevice1
        }

        var swapChainDesc = new SwapChainDescription1
        {
            Width = (uint)_pixelWidth,
            Height = (uint)_pixelHeight,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = SwapChainBufferCount,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = DXGIAlphaMode.Premultiplied,
            Flags = SwapChainFlags.None
        };

        _swapChain = _dxgiFactory.CreateSwapChainForComposition(_dxgiDevice, swapChainDesc);

        if (!_loggedDisplayDiagnostics)
        {
            _loggedDisplayDiagnostics = true;
            string gpuText = string.IsNullOrWhiteSpace(AdapterName) ? "Default Hardware" : AdapterName;
            string mpoText = SupportsHardwareMpo switch
            {
                true => "Supported (MPO active)",
                false => "Not Supported (single plane — if using DisplayPort + DSC + Frame Generation, disabling DSC or using HDMI 2.1 restores MPO for minimal input lag)",
                null => "Unknown"
            };
            _logger.Info($"Overlay GPU: {gpuText} | SwapChain: FlipDiscard x{SwapChainBufferCount} (MaxLatency=1) | Hardware MPO: {mpoText}");
        }

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        _d2dDevice = _d2dFactory.CreateDevice(_dxgiDevice);
        _d2dContext = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _d2dContext.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;

        _dwriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);

        BindBackBufferTarget();

        _dcompDevice = DComp.DCompositionCreateDevice<IDCompositionDevice>(_dxgiDevice);
        _dcompDevice.CreateTargetForHwnd(_hwnd, true, out _dcompTarget).CheckError();
        _dcompDevice.CreateVisual(out _dcompVisual).CheckError();
        _dcompVisual.SetContent(_swapChain).CheckError();
        _dcompTarget.SetRoot(_dcompVisual).CheckError();
        _dcompDevice.Commit().CheckError();

        _resources = new RenderResources(_d2dFactory, _d2dContext, _dwriteFactory);
    }

    private IDXGIAdapter1? TrySelectMonitorAdapter(IDXGIFactory2 factory, out string adapterName, out bool? supportsMpo)
    {
        adapterName = string.Empty;
        supportsMpo = null;

        try
        {
            nint targetMonitor = Win32.MonitorFromWindow(_hwnd, Win32.MONITOR_DEFAULTTONEAREST);
            for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success && adapter is not null; a++)
            {
                bool matched = false;
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success && output is not null; o++)
                {
                    using (output)
                    {
                        OutputDescription desc = output.Description;
                        if (targetMonitor == IntPtr.Zero || desc.Monitor == targetMonitor)
                        {
                            matched = true;
                            try
                            {
                                using IDXGIOutput2 output2 = output.QueryInterface<IDXGIOutput2>();
                                supportsMpo = output2.SupportsOverlays();
                            }
                            catch
                            {
                                supportsMpo = null;
                            }
                            break;
                        }
                    }
                }

                if (matched)
                {
                    adapterName = adapter.Description1.Description?.TrimEnd('\0') ?? string.Empty;
                    return adapter;
                }

                adapter.Dispose();
            }
        }
        catch
        {
            // Fall back cleanly to default hardware adapter selection
        }

        return null;
    }

    private void BindBackBufferTarget()
    {
        if (_swapChain is null || _d2dContext is null)
            return;

        using IDXGISurface backBuffer = _swapChain.GetBuffer<IDXGISurface>(0);
        var bitmapProps = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
            _dpi,
            _dpi,
            BitmapOptions.Target | BitmapOptions.CannotDraw
        );

        _targetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(backBuffer, bitmapProps);
        _d2dContext.Target = _targetBitmap;
        _d2dContext.SetDpi(_dpi, _dpi);
    }

    private void RecreateDeviceResources()
    {
        ReleaseDeviceResources();
        if (!_disposed)
            CreateDeviceResources();
    }

    private void ReleaseDeviceResources()
    {
        _resources?.Dispose();
        _resources = null;

        if (_d2dContext is not null)
            _d2dContext.Target = null;

        _targetBitmap?.Dispose();
        _targetBitmap = null;

        _dwriteFactory?.Dispose();
        _dwriteFactory = null;

        _d2dContext?.Dispose();
        _d2dContext = null;

        _d2dDevice?.Dispose();
        _d2dDevice = null;

        _d2dFactory?.Dispose();
        _d2dFactory = null;

        _dcompVisual?.Dispose();
        _dcompVisual = null;

        _dcompTarget?.Dispose();
        _dcompTarget = null;

        _dcompDevice?.Dispose();
        _dcompDevice = null;

        _swapChain?.Dispose();
        _swapChain = null;

        _dxgiFactory?.Dispose();
        _dxgiFactory = null;

        _dxgiDevice?.Dispose();
        _dxgiDevice = null;

        _d3dDevice?.Dispose();
        _d3dDevice = null;
    }

    private static bool IsDeviceLost(int hr) =>
        hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ReleaseDeviceResources();
    }
}
