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
/// Hardware-accelerated single-surface DirectComposition + DXGI Flip Model + Direct2D1 + DirectWrite host.
/// Avoids WPF AllowsTransparency GDI redirection and minimizes MPO/DWM overhead for G-Sync + Frame Generation.
/// </summary>
public sealed class DirectCompositionSurface : IDisposable
{
    private const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    private const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);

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

    public int PixelWidth => _pixelWidth;
    public int PixelHeight => _pixelHeight;
    public float Dpi => _dpi;
    public float DipWidth => _pixelWidth * 96f / _dpi;
    public float DipHeight => _pixelHeight * 96f / _dpi;
    public bool IsInitialized => _d2dContext is not null && _targetBitmap is not null;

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
                bufferCount: 3,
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
        }

        _dxgiDevice = _d3dDevice!.QueryInterface<IDXGIDevice>();
        _dxgiFactory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);

        var swapChainDesc = new SwapChainDescription1
        {
            Width = (uint)_pixelWidth,
            Height = (uint)_pixelHeight,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 3,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = DXGIAlphaMode.Premultiplied,
            Flags = SwapChainFlags.None
        };

        _swapChain = _dxgiFactory.CreateSwapChainForComposition(_dxgiDevice, swapChainDesc);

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
