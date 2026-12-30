namespace HunterPie.Lite.Overlay;

/// <summary>
/// Opt-in experimental presentation modes selected via <c>--mpo-exp &lt;mode&gt;</c>
/// for A/B PresentMon testing against Monster Hunter Wilds without changing default behavior.
/// </summary>
public enum OverlayMpoExperimentMode
{
    Default,
    NoLayered,
    CompactAlpha,
    CompactHdr,
    CompactOpaque,
    CompactOpaqueHdr,
    CompactHdr10,
    CompactStaticGdi,
    DCompVirtual
}

public static class OverlayMpoExperimentModeExtensions
{
    public static bool TryParse(string? value, out OverlayMpoExperimentMode mode)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            mode = OverlayMpoExperimentMode.Default;
            return true;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "default":
                mode = OverlayMpoExperimentMode.Default;
                return true;
            case "no-layered":
                mode = OverlayMpoExperimentMode.NoLayered;
                return true;
            case "compact-alpha":
                mode = OverlayMpoExperimentMode.CompactAlpha;
                return true;
            case "compact-hdr":
                mode = OverlayMpoExperimentMode.CompactHdr;
                return true;
            case "compact-opaque":
                mode = OverlayMpoExperimentMode.CompactOpaque;
                return true;
            case "compact-opaque-hdr":
                mode = OverlayMpoExperimentMode.CompactOpaqueHdr;
                return true;
            case "compact-hdr10":
                mode = OverlayMpoExperimentMode.CompactHdr10;
                return true;
            case "compact-static-gdi":
                mode = OverlayMpoExperimentMode.CompactStaticGdi;
                return true;
            case "dcomp-virtual":
                mode = OverlayMpoExperimentMode.DCompVirtual;
                return true;
            default:
                mode = OverlayMpoExperimentMode.Default;
                return false;
        }
    }

    public static string ToCliName(this OverlayMpoExperimentMode mode) => mode switch
    {
        OverlayMpoExperimentMode.Default => "default",
        OverlayMpoExperimentMode.NoLayered => "no-layered",
        OverlayMpoExperimentMode.CompactAlpha => "compact-alpha",
        OverlayMpoExperimentMode.CompactHdr => "compact-hdr",
        OverlayMpoExperimentMode.CompactOpaque => "compact-opaque",
        OverlayMpoExperimentMode.CompactOpaqueHdr => "compact-opaque-hdr",
        OverlayMpoExperimentMode.CompactHdr10 => "compact-hdr10",
        OverlayMpoExperimentMode.CompactStaticGdi => "compact-static-gdi",
        OverlayMpoExperimentMode.DCompVirtual => "dcomp-virtual",
        _ => "default"
    };

    public static bool UseLayeredStyle(this OverlayMpoExperimentMode mode) =>
        mode == OverlayMpoExperimentMode.Default;

    public static bool UseNoRedirectionBitmap(this OverlayMpoExperimentMode mode) =>
        mode is not (OverlayMpoExperimentMode.CompactOpaque
            or OverlayMpoExperimentMode.CompactOpaqueHdr
            or OverlayMpoExperimentMode.CompactHdr10
            or OverlayMpoExperimentMode.CompactStaticGdi);

    public static bool IsCompactWindow(this OverlayMpoExperimentMode mode) =>
        mode is OverlayMpoExperimentMode.CompactAlpha
            or OverlayMpoExperimentMode.CompactHdr
            or OverlayMpoExperimentMode.CompactOpaque
            or OverlayMpoExperimentMode.CompactOpaqueHdr
            or OverlayMpoExperimentMode.CompactHdr10
            or OverlayMpoExperimentMode.CompactStaticGdi;

    public static bool UseHwndSwapChain(this OverlayMpoExperimentMode mode) =>
        mode is OverlayMpoExperimentMode.CompactOpaque
            or OverlayMpoExperimentMode.CompactOpaqueHdr
            or OverlayMpoExperimentMode.CompactHdr10;

    public static bool UseHdrFloat16(this OverlayMpoExperimentMode mode) =>
        mode is OverlayMpoExperimentMode.CompactHdr or OverlayMpoExperimentMode.CompactOpaqueHdr;

    public static bool UseHdr10Pq(this OverlayMpoExperimentMode mode) =>
        mode == OverlayMpoExperimentMode.CompactHdr10;

    public static bool UseStaticGdiOnly(this OverlayMpoExperimentMode mode) =>
        mode == OverlayMpoExperimentMode.CompactStaticGdi;

    public static bool UseVirtualSurface(this OverlayMpoExperimentMode mode) =>
        mode == OverlayMpoExperimentMode.DCompVirtual;
}
