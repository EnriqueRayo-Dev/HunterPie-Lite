using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Native;
using Microsoft.Win32;
using SharpGen.Runtime;
using System.Numerics;
using Vortice;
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

internal readonly record struct MpoDiagnosticsSnapshot(
    bool? SupportsMpo,
    OverlaySupportFlags Bgra8Flags,
    OverlaySupportFlags Fp16Flags,
    OverlaySupportFlags R10Flags,
    HardwareCompositionSupportFlags HwCompFlags,
    ColorSpaceType OutputColorSpace,
    bool? LegacySupportsOverlays);

/// <summary>
/// Hardware-accelerated single-surface DirectComposition + DXGI FlipDiscard + Direct2D1 + DirectWrite host.
/// Targets the exact DXGI adapter owning the game's monitor (avoiding cross-adapter copies on iGPU+dGPU PCs),
/// sets MaximumFrameLatency = 1, uses 2 FlipDiscard buffers, and reports MPO hardware plane availability
/// via IDXGIOutput3::CheckOverlaySupport and IDXGIOutput6::CheckHardwareCompositionSupport.
/// </summary>
public sealed class DirectCompositionSurface : IDisposable
{
    private const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    private const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    private const uint SwapChainBufferCount = 2;

    private readonly ILogger _logger = LoggerFactory.Create();
    private readonly nint _hwnd;
    private readonly OverlayMpoExperimentMode _experimentMode;
    private ID3D11Device? _d3dDevice;
    private IDXGIDevice? _dxgiDevice;
    private IDXGIFactory2? _dxgiFactory;
    private IDXGISwapChain1? _swapChain;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;
    private IDCompositionVirtualSurface? _virtualSurface;
    private ID2D1Factory1? _d2dFactory;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _d2dContext;
    private ID2D1Bitmap1? _targetBitmap;
    private ID3D11RenderTargetView? _d3dRtv;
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
    public bool IsInitialized => _experimentMode.UseHdr10Pq()
        ? _d3dDevice is not null && _swapChain is not null && _d3dRtv is not null
        : _d2dContext is not null && (_experimentMode.UseVirtualSurface() ? _virtualSurface is not null : _targetBitmap is not null);
    public string AdapterName { get; private set; } = string.Empty;
    public bool? SupportsHardwareMpo { get; private set; }
    internal MpoDiagnosticsSnapshot? MpoDiagnostics { get; private set; }

    private Format SurfaceFormat => _experimentMode.UseHdr10Pq()
        ? Format.R10G10B10A2_UNorm
        : (_experimentMode.UseHdrFloat16() ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm);

    public DirectCompositionSurface(
        nint hwnd,
        int pixelWidth,
        int pixelHeight,
        float dpi,
        OverlayMpoExperimentMode experimentMode = OverlayMpoExperimentMode.Default)
    {
        _hwnd = hwnd;
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        _dpi = dpi > 0 ? dpi : 96f;
        _experimentMode = experimentMode;

        CreateDeviceResources();
    }

    internal static bool? EvaluateMpoSupport(
        OverlaySupportFlags bgra8,
        OverlaySupportFlags fp16,
        OverlaySupportFlags r10g10b10a2,
        bool? legacySupportsOverlays)
    {
        if (bgra8 != OverlaySupportFlags.None
            || fp16 != OverlaySupportFlags.None
            || r10g10b10a2 != OverlaySupportFlags.None
            || legacySupportsOverlays == true)
        {
            return true;
        }

        return false;
    }

    internal static int? DecodeRegistryLittleEndianInt(object? rawValue)
    {
        if (rawValue is int i)
            return i;
        if (rawValue is uint u)
            return (int)u;
        if (rawValue is byte[] bytes && bytes.Length > 0)
        {
            int count = Math.Min(bytes.Length, 4);
            uint val = 0;
            for (int idx = 0; idx < count; idx++)
                val |= (uint)bytes[idx] << (8 * idx);
            return (int)val;
        }
        return null;
    }

    internal static bool ShouldWarnShadowPlayDesktopCapture(int? isShadowPlayEnabled, int? dwmEnabled) =>
        dwmEnabled.GetValueOrDefault() != 0 && isShadowPlayEnabled.GetValueOrDefault(1) != 0;

    private static bool IsShadowPlayDesktopCaptureEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\NVIDIA Corporation\Global\ShadowPlay\NVSPCAPS",
                writable: false);
            if (key is null)
                return false;

            int? isSpEnabled = DecodeRegistryLittleEndianInt(key.GetValue("IsShadowPlayEnabled"));
            int? dwmEnabled = DecodeRegistryLittleEndianInt(key.GetValue("DwmEnabled"));
            return ShouldWarnShadowPlayDesktopCapture(isSpEnabled, dwmEnabled);
        }
        catch
        {
            return false;
        }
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

        if (_experimentMode.UseVirtualSurface())
        {
            if (_virtualSurface is null || _d2dContext is null)
            {
                RecreateDeviceResources();
                return;
            }

            if (sizeChanged)
            {
                try
                {
                    Result resizeResult = _virtualSurface.Resize((uint)_pixelWidth, (uint)_pixelHeight);
                    if (resizeResult.Failure)
                    {
                        RecreateDeviceResources();
                        return;
                    }
                }
                catch
                {
                    RecreateDeviceResources();
                    return;
                }
            }
            else if (dpiChanged)
            {
                _d2dContext.SetDpi(_dpi, _dpi);
            }
            return;
        }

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
            _d3dRtv?.Dispose();
            _d3dRtv = null;

            Result resizeResult = _swapChain.ResizeBuffers(
                bufferCount: SwapChainBufferCount,
                width: (uint)_pixelWidth,
                height: (uint)_pixelHeight,
                newFormat: SurfaceFormat,
                swapChainFlags: SwapChainFlags.None
            );

            if (resizeResult.Failure)
            {
                RecreateDeviceResources();
                return;
            }

            ApplyHdrColorSpaceIfNeeded();
            BindBackBufferTarget();
        }
        else if (dpiChanged)
        {
            _d2dContext.SetDpi(_dpi, _dpi);
        }
    }

    public void Render(Action<ID2D1DeviceContext, RenderResources, float, float> drawCallback) =>
        Render(drawCallback, dirtyPixelRect: null);

    public void Render(Action<ID2D1DeviceContext, RenderResources, float, float> drawCallback, RawRect? dirtyPixelRect)
    {
        if (_disposed)
            return;

        if (!IsInitialized)
            RecreateDeviceResources();

        if (_experimentMode.UseHdr10Pq())
        {
            if (_d3dDevice is null || _d3dRtv is null || _swapChain is null)
                return;

            try
            {
                _d3dDevice.ImmediateContext.ClearRenderTargetView(_d3dRtv, new Color4(0.18f, 0.22f, 0.28f, 1f));
                Result presentResult = _swapChain.Present(0, PresentFlags.None);
                if (presentResult.Failure && IsDeviceLost(presentResult.Code))
                    RecreateDeviceResources();
            }
            catch (SharpGenException ex) when (IsDeviceLost(ex.ResultCode.Code))
            {
                RecreateDeviceResources();
            }
            return;
        }

        if (_d2dContext is null || _resources is null)
            return;

        if (_experimentMode.UseVirtualSurface())
        {
            RenderVirtualSurface(drawCallback, dirtyPixelRect);
            return;
        }

        if (_swapChain is null)
            return;

        try
        {
            _d2dContext.BeginDraw();
            Color4 clearColor = _experimentMode.UseHwndSwapChain()
                ? new Color4(0.06f, 0.08f, 0.11f, 1f)
                : new Color4(0f, 0f, 0f, 0f);
            _d2dContext.Clear(clearColor);

            drawCallback(_d2dContext, _resources, DipWidth, DipHeight);

            Result endResult = _d2dContext.EndDraw();
            if (endResult.Failure)
            {
                if (IsDeviceLost(endResult.Code))
                    RecreateDeviceResources();
                return;
            }

            // syncInterval = 0: never stall our message thread on VSync, let DirectComposition/DXGI compose smoothly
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

    private void RenderVirtualSurface(Action<ID2D1DeviceContext, RenderResources, float, float> drawCallback, RawRect? dirtyPixelRect)
    {
        if (_virtualSurface is null || _d2dContext is null || _resources is null || _dcompDevice is null)
            return;

        RawRect rawRect = dirtyPixelRect ?? new RawRect(
            Math.Max(0, (_pixelWidth - Math.Min(800, _pixelWidth)) / 2),
            0,
            Math.Min(_pixelWidth, Math.Max(0, (_pixelWidth - Math.Min(800, _pixelWidth)) / 2) + Math.Min(800, _pixelWidth)),
            Math.Min(360, _pixelHeight));

        int left = Math.Clamp(rawRect.Left, 0, Math.Max(0, _pixelWidth - 1));
        int top = Math.Clamp(rawRect.Top, 0, Math.Max(0, _pixelHeight - 1));
        int right = Math.Clamp(rawRect.Right, left + 1, _pixelWidth);
        int bottom = Math.Clamp(rawRect.Bottom, top + 1, _pixelHeight);
        var updateRect = new RawRect(left, top, right, bottom);

        try
        {
            try
            {
                _virtualSurface.Trim([updateRect], 1);
            }
            catch
            {
                // Trim is an optimization hint; non-fatal if skipped
            }

            _virtualSurface.BeginDraw(updateRect, out IDXGISurface? dxgiSurface, out Int2 offset).CheckError();
            if (dxgiSurface is null)
            {
                _virtualSurface.EndDraw();
                return;
            }
            bool beganD2d = false;
            bool needsRecreate = false;
            try
            {
                using (dxgiSurface)
                {
                    var bitmapProps = new BitmapProperties1(
                        new PixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
                        _dpi,
                        _dpi,
                        BitmapOptions.Target | BitmapOptions.CannotDraw
                    );

                    using ID2D1Bitmap1 tileBitmap = _d2dContext.CreateBitmapFromDxgiSurface(dxgiSurface, bitmapProps);
                    _d2dContext.Target = tileBitmap;
                    _d2dContext.SetDpi(_dpi, _dpi);

                    _d2dContext.BeginDraw();
                    beganD2d = true;
                    float invScale = 96f / _dpi;
                    _d2dContext.Transform = Matrix3x2.CreateTranslation((offset.X - updateRect.Left) * invScale, (offset.Y - updateRect.Top) * invScale);
                    _d2dContext.Clear(new Color4(0f, 0f, 0f, 0f));

                    drawCallback(_d2dContext, _resources, DipWidth, DipHeight);

                    _d2dContext.Transform = Matrix3x2.Identity;
                    Result endResult = _d2dContext.EndDraw();
                    beganD2d = false;
                    _d2dContext.Target = null;
                    if (endResult.Failure && IsDeviceLost(endResult.Code))
                        needsRecreate = true;
                }
            }
            finally
            {
                if (beganD2d)
                {
                    try { _d2dContext.Transform = Matrix3x2.Identity; _d2dContext.EndDraw(); } catch { }
                }
                _d2dContext.Target = null;
                Result vsEnd = _virtualSurface.EndDraw();
                if (!needsRecreate)
                    vsEnd.CheckError();
            }

            if (needsRecreate)
            {
                RecreateDeviceResources();
                return;
            }

            _dcompDevice.Commit();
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
        IDXGIAdapter1? matchedAdapter = TrySelectMonitorAdapter(_dxgiFactory, out string adapterName);
        AdapterName = adapterName;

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

        MpoDiagnosticsSnapshot diag = QueryMpoDiagnostics(_dxgiDevice, _d3dDevice);
        MpoDiagnostics = diag;
        SupportsHardwareMpo = diag.SupportsMpo;

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        _d2dDevice = _d2dFactory.CreateDevice(_dxgiDevice);
        _d2dContext = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _d2dContext.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;

        _dwriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);

        string surfaceSummary;
        if (_experimentMode.UseHwndSwapChain())
        {
            var swapChainDesc = new SwapChainDescription1
            {
                Width = (uint)_pixelWidth,
                Height = (uint)_pixelHeight,
                Format = SurfaceFormat,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = SwapChainBufferCount,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipDiscard,
                AlphaMode = DXGIAlphaMode.Unspecified,
                Flags = SwapChainFlags.None
            };

            _swapChain = _dxgiFactory.CreateSwapChainForHwnd(_d3dDevice, _hwnd, swapChainDesc, null, null);
            ApplyHdrColorSpaceIfNeeded();
            BindBackBufferTarget();
            surfaceSummary = $"CreateSwapChainForHwnd FlipDiscard x{SwapChainBufferCount} {SurfaceFormat} Unspecified";
        }
        else if (_experimentMode.UseVirtualSurface())
        {
            _dcompDevice = DComp.DCompositionCreateDevice<IDCompositionDevice>(_dxgiDevice);
            _dcompDevice.CreateTargetForHwnd(_hwnd, true, out _dcompTarget).CheckError();
            _dcompDevice.CreateVisual(out _dcompVisual).CheckError();
            _dcompDevice.CreateVirtualSurface(
                (uint)_pixelWidth,
                (uint)_pixelHeight,
                Format.B8G8R8A8_UNorm,
                DXGIAlphaMode.Premultiplied,
                out _virtualSurface
            ).CheckError();
            _dcompVisual.SetContent(_virtualSurface).CheckError();
            _dcompTarget.SetRoot(_dcompVisual).CheckError();
            _dcompDevice.Commit().CheckError();
            surfaceSummary = $"IDCompositionVirtualSurface {Format.B8G8R8A8_UNorm} Premultiplied";
        }
        else
        {
            var swapChainDesc = new SwapChainDescription1
            {
                Width = (uint)_pixelWidth,
                Height = (uint)_pixelHeight,
                Format = SurfaceFormat,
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
            ApplyHdrColorSpaceIfNeeded();
            BindBackBufferTarget();

            _dcompDevice = DComp.DCompositionCreateDevice<IDCompositionDevice>(_dxgiDevice);
            _dcompDevice.CreateTargetForHwnd(_hwnd, true, out _dcompTarget).CheckError();
            _dcompDevice.CreateVisual(out _dcompVisual).CheckError();
            _dcompVisual.SetContent(_swapChain).CheckError();
            _dcompTarget.SetRoot(_dcompVisual).CheckError();
            _dcompDevice.Commit().CheckError();
            surfaceSummary = $"CreateSwapChainForComposition FlipDiscard x{SwapChainBufferCount} {SurfaceFormat} Premultiplied (MaxLatency=1)";
        }

        if (!_loggedDisplayDiagnostics)
        {
            _loggedDisplayDiagnostics = true;
            string gpuText = string.IsNullOrWhiteSpace(AdapterName) ? "Default Hardware" : AdapterName;
            string detailText = $"BGRA8={diag.Bgra8Flags}, FP16={diag.Fp16Flags}, R10={diag.R10Flags}, HWComp={diag.HwCompFlags}, Legacy={diag.LegacySupportsOverlays}";
            string mpoText = diag.SupportsMpo switch
            {
                true => $"Supported ({detailText})",
                false => $"Not Supported ({detailText})",
                null => $"Unknown ({detailText})"
            };
            _logger.Info($"Overlay GPU: {gpuText} | Mode: {_experimentMode.ToCliName()} | Surface: {surfaceSummary} | Output: {diag.OutputColorSpace} | Hardware MPO: {mpoText}");
            if (IsShadowPlayDesktopCaptureEnabled())
            {
                _logger.Warning("NVIDIA ShadowPlay Desktop Capture (DwmEnabled=1) is enabled. Combining Desktop Capture with an external overlay forces DX12 games into DWM Composed: Flip, disabling G-SYNC/VRR and DLSS Frame Generation Hardware Flip Metering. Disable NVIDIA Overlay -> Settings -> Privacy Control -> Desktop Capture (game-only clips remain available) to keep Hardware: Independent Flip.");
            }
        }

        _resources = new RenderResources(_d2dFactory, _d2dContext, _dwriteFactory);
    }

    private void ApplyHdrColorSpaceIfNeeded()
    {
        if (_swapChain is null)
            return;

        if (_experimentMode.UseHdr10Pq())
        {
            try
            {
                using IDXGISwapChain3 sc3 = _swapChain.QueryInterface<IDXGISwapChain3>();
                sc3.SetColorSpace1(ColorSpaceType.RgbFullG2084NoneP2020);
            }
            catch (Exception ex)
            {
                _logger.Warning($"Failed to set HDR10 PQ color space on swapchain: {ex.Message}");
            }
            return;
        }

        if (!_experimentMode.UseHdrFloat16())
            return;

        try
        {
            using IDXGISwapChain3 sc3 = _swapChain.QueryInterface<IDXGISwapChain3>();
            sc3.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709);
        }
        catch (Exception ex)
        {
            _logger.Warning($"Failed to set HDR scRGB color space on swapchain: {ex.Message}");
        }
    }

    private IDXGIAdapter1? TrySelectMonitorAdapter(IDXGIFactory2 factory, out string adapterName)
    {
        adapterName = string.Empty;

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

    private MpoDiagnosticsSnapshot QueryMpoDiagnostics(IDXGIDevice dxgiDevice, ID3D11Device d3dDevice)
    {
        OverlaySupportFlags bgra8 = OverlaySupportFlags.None;
        OverlaySupportFlags fp16 = OverlaySupportFlags.None;
        OverlaySupportFlags r10 = OverlaySupportFlags.None;
        HardwareCompositionSupportFlags hwComp = HardwareCompositionSupportFlags.None;
        ColorSpaceType outputColorSpace = ColorSpaceType.RgbFullG22NoneP709;
        bool? legacySupportsOverlays = null;
        bool queriedAny = false;

        try
        {
            dxgiDevice.GetAdapter(out IDXGIAdapter? activeAdapter).CheckError();
            using (activeAdapter)
            {
                nint targetMonitor = Win32.MonitorFromWindow(_hwnd, Win32.MONITOR_DEFAULTTONEAREST);
                IDXGIOutput? matchedOutput = null;
                IDXGIOutput? firstOutput = null;

                for (uint o = 0; activeAdapter.EnumOutputs(o, out IDXGIOutput? output).Success && output is not null; o++)
                {
                    firstOutput ??= output;
                    if (targetMonitor == IntPtr.Zero || output.Description.Monitor == targetMonitor)
                    {
                        matchedOutput = output;
                        break;
                    }
                    if (!ReferenceEquals(output, firstOutput))
                        output.Dispose();
                }

                IDXGIOutput? chosenOutput = matchedOutput ?? firstOutput;
                if (firstOutput is not null && !ReferenceEquals(firstOutput, chosenOutput))
                    firstOutput.Dispose();

                if (chosenOutput is null)
                    return new MpoDiagnosticsSnapshot(null, bgra8, fp16, r10, hwComp, outputColorSpace, legacySupportsOverlays);

                using (chosenOutput)
                {
                    try
                    {
                        using IDXGIOutput2 output2 = chosenOutput.QueryInterface<IDXGIOutput2>();
                        legacySupportsOverlays = output2.SupportsOverlays();
                        queriedAny = true;
                    }
                    catch
                    {
                        legacySupportsOverlays = null;
                    }

                    try
                    {
                        using IDXGIOutput3 output3 = chosenOutput.QueryInterface<IDXGIOutput3>();
                        bgra8 = output3.CheckOverlaySupport(Format.B8G8R8A8_UNorm, d3dDevice);
                        fp16 = output3.CheckOverlaySupport(Format.R16G16B16A16_Float, d3dDevice);
                        r10 = output3.CheckOverlaySupport(Format.R10G10B10A2_UNorm, d3dDevice);
                        queriedAny = true;
                    }
                    catch
                    {
                        // Non-fatal if IDXGIOutput3 is unavailable
                    }

                    try
                    {
                        using IDXGIOutput6 output6 = chosenOutput.QueryInterface<IDXGIOutput6>();
                        hwComp = output6.CheckHardwareCompositionSupport();
                        outputColorSpace = output6.Description1.ColorSpace;
                    }
                    catch
                    {
                        // Non-fatal if IDXGIOutput6 is unavailable
                    }
                }
            }
        }
        catch
        {
            return new MpoDiagnosticsSnapshot(null, bgra8, fp16, r10, hwComp, outputColorSpace, legacySupportsOverlays);
        }

        bool? supportsMpo = queriedAny
            ? EvaluateMpoSupport(bgra8, fp16, r10, legacySupportsOverlays)
            : null;
        return new MpoDiagnosticsSnapshot(supportsMpo, bgra8, fp16, r10, hwComp, outputColorSpace, legacySupportsOverlays);
    }

    private void BindBackBufferTarget()
    {
        if (_experimentMode.UseHdr10Pq())
        {
            if (_swapChain is null || _d3dDevice is null)
                return;

            using ID3D11Texture2D backBufferTex = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            _d3dRtv = _d3dDevice.CreateRenderTargetView(backBufferTex);
            return;
        }

        if (_swapChain is null || _d2dContext is null)
            return;

        using IDXGISurface backBuffer = _swapChain.GetBuffer<IDXGISurface>(0);
        D2DAlphaMode alphaMode = _experimentMode.UseHwndSwapChain()
            ? D2DAlphaMode.Ignore
            : D2DAlphaMode.Premultiplied;
        var bitmapProps = new BitmapProperties1(
            new PixelFormat(SurfaceFormat, alphaMode),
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

        _d3dRtv?.Dispose();
        _d3dRtv = null;

        _dwriteFactory?.Dispose();
        _dwriteFactory = null;

        _d2dContext?.Dispose();
        _d2dContext = null;

        _d2dDevice?.Dispose();
        _d2dDevice = null;

        _d2dFactory?.Dispose();
        _d2dFactory = null;

        _virtualSurface?.Dispose();
        _virtualSurface = null;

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
