using System.IO;
using System.IO.Compression;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;

namespace HunterPie.Lite.Overlay;

/// <summary>
/// Pre-allocated, cached Direct2D brushes and DirectWrite text formats so rendering a frame allocates zero COM objects.
/// </summary>
public sealed class RenderResources : IDisposable
{
    public ID2D1SolidColorBrush PanelBg { get; }
    public ID2D1SolidColorBrush PanelBorder { get; }
    public ID2D1SolidColorBrush SubBlockBg { get; }
    public ID2D1SolidColorBrush SubBlockBorder { get; }
    public ID2D1SolidColorBrush HeaderBg { get; }
    public ID2D1SolidColorBrush TrackBg { get; }
    public ID2D1SolidColorBrush TextPrimary { get; }
    public ID2D1SolidColorBrush TextSecondary { get; }
    public ID2D1SolidColorBrush TextMuted { get; }

    public ID2D1SolidColorBrush HealthGreen { get; }
    public ID2D1SolidColorBrush HealthYellow { get; }
    public ID2D1SolidColorBrush HealthRed { get; }
    public ID2D1SolidColorBrush CaptureMarker { get; }
    public ID2D1SolidColorBrush EnrageAccent { get; }
    public ID2D1SolidColorBrush PartBreakable { get; }
    public ID2D1SolidColorBrush PartSeverable { get; }
    public ID2D1SolidColorBrush PartFlinch { get; }
    public ID2D1SolidColorBrush AilmentBuildup { get; }
    public ID2D1SolidColorBrush AilmentActive { get; }
    public ID2D1SolidColorBrush AlmostReadyFill { get; }
    public ID2D1SolidColorBrush AlmostReadyBorder { get; }
    public ID2D1SolidColorBrush CrownGold { get; }
    public ID2D1SolidColorBrush CrownSilver { get; }
    public ID2D1SolidColorBrush CrownMini { get; }

    public ID2D1SolidColorBrush DesignBorder { get; }
    public ID2D1SolidColorBrush DesignBannerBg { get; }
    public ID2D1SolidColorBrush DesignHeaderBg { get; }
    public ID2D1SolidColorBrush DesignBackdropBg { get; }
    public ID2D1SolidColorBrush TooltipBg { get; }
    public ID2D1SolidColorBrush TooltipShadow { get; }
    public ID2D1SolidColorBrush MonitorGuideBorder { get; }
    public ID2D1SolidColorBrush ArkveldObsidian { get; }
    public ID2D1SolidColorBrush ArkveldSilver { get; }
    public ID2D1SolidColorBrush ArkveldCrimson { get; }
    public ID2D1SolidColorBrush ArkveldViolet { get; }
    public ID2D1SolidColorBrush ArkveldGold { get; }
    public ID2D1SolidColorBrush LocalPlayerHighlight { get; }
    public ID2D1SolidColorBrush PlatformSteam { get; }
    public ID2D1SolidColorBrush PlatformPlayStation { get; }
    public ID2D1SolidColorBrush PlatformXbox { get; }
    public ID2D1SolidColorBrush[] PlayerSlotBrushes { get; }

    public ID2D1Factory1 D2DFactory { get; }
    public IDWriteFactory DWriteFactory { get; }
    public IDWriteTextFormat TitleFont { get; }
    public IDWriteTextFormat SubtitleFont { get; }
    public IDWriteTextFormat BodyFont { get; }
    public IDWriteTextFormat BodyRightFont { get; }
    public IDWriteTextFormat SmallFont { get; }
    public IDWriteTextFormat SmallRightFont { get; }
    public IDWriteTextFormat BadgeFont { get; }
    public IDWriteTextFormat BannerFont { get; }
    public IDWriteTextFormat TooltipTitleFont { get; }
    public IDWriteTextFormat TooltipBodyFont { get; }

    public VectorIconAtlas Icons { get; }

    private ID2D1Bitmap[]? _pigeonFrames;
    private bool _pigeonFramesLoaded;
    private Dictionary<int, ID2D1Bitmap>? _monsterIcons;
    private bool _monsterIconsLoaded;

    public RenderResources(ID2D1Factory1 d2dFactory, ID2D1DeviceContext ctx, IDWriteFactory dwrite)
    {
        // HunterPie-inspired dark obsidian slate palette
        PanelBg = ctx.CreateSolidColorBrush(Rgba(0x12, 0x15, 0x1C, 0.86f));
        PanelBorder = ctx.CreateSolidColorBrush(Rgba(0x36, 0x3F, 0x52, 0.80f));
        SubBlockBg = ctx.CreateSolidColorBrush(Rgba(0x0C, 0x0F, 0x15, 0.72f));
        SubBlockBorder = ctx.CreateSolidColorBrush(Rgba(0x2B, 0x34, 0x46, 0.78f));
        HeaderBg = ctx.CreateSolidColorBrush(Rgba(0x1B, 0x20, 0x2C, 0.92f));
        TrackBg = ctx.CreateSolidColorBrush(Rgba(0x0B, 0x0D, 0x12, 0.88f));

        TextPrimary = ctx.CreateSolidColorBrush(Rgba(0xF3, 0xF6, 0xFA, 1.0f));
        TextSecondary = ctx.CreateSolidColorBrush(Rgba(0xB8, 0xC2, 0xD4, 1.0f));
        TextMuted = ctx.CreateSolidColorBrush(Rgba(0x80, 0x8C, 0xA3, 1.0f));

        HealthGreen = ctx.CreateSolidColorBrush(Rgba(0x34, 0xC7, 0x7B, 0.95f));
        HealthYellow = ctx.CreateSolidColorBrush(Rgba(0xEC, 0xB8, 0x3C, 0.95f));
        HealthRed = ctx.CreateSolidColorBrush(Rgba(0xE8, 0x4C, 0x5B, 0.95f));
        CaptureMarker = ctx.CreateSolidColorBrush(Rgba(0x3B, 0xD4, 0xFF, 0.95f));
        EnrageAccent = ctx.CreateSolidColorBrush(Rgba(0xFF, 0x5A, 0x36, 0.95f));

        PartBreakable = ctx.CreateSolidColorBrush(Rgba(0xF5, 0x9E, 0x0B, 0.92f));
        PartSeverable = ctx.CreateSolidColorBrush(Rgba(0xEC, 0x48, 0x99, 0.92f));
        PartFlinch = ctx.CreateSolidColorBrush(Rgba(0x60, 0xA5, 0xFA, 0.88f));

        AilmentBuildup = ctx.CreateSolidColorBrush(Rgba(0xA8, 0x55, 0xF7, 0.90f));
        AilmentActive = ctx.CreateSolidColorBrush(Rgba(0x22, 0xD3, 0xEE, 0.95f));
        AlmostReadyFill = ctx.CreateSolidColorBrush(Rgba(0xFA, 0xCC, 0x15, 1.0f));
        AlmostReadyBorder = ctx.CreateSolidColorBrush(Rgba(0xFD, 0xE0, 0x47, 1.0f));

        CrownGold = ctx.CreateSolidColorBrush(Rgba(0xFB, 0xBF, 0x24, 1.0f));
        CrownSilver = ctx.CreateSolidColorBrush(Rgba(0xCB, 0xD5, 0xE1, 1.0f));
        CrownMini = ctx.CreateSolidColorBrush(Rgba(0x93, 0xC5, 0xFD, 1.0f));

        DesignBorder = ctx.CreateSolidColorBrush(Rgba(0x38, 0xBD, 0xF8, 0.95f));
        DesignBannerBg = ctx.CreateSolidColorBrush(Rgba(0x0E, 0x17, 0x26, 0.94f));
        DesignHeaderBg = ctx.CreateSolidColorBrush(Rgba(0x1E, 0x3A, 0x5F, 0.92f));
        DesignBackdropBg = ctx.CreateSolidColorBrush(Rgba(0x06, 0x0A, 0x12, 0.34f));
        TooltipBg = ctx.CreateSolidColorBrush(Rgba(0x0B, 0x11, 0x1D, 0.97f));
        TooltipShadow = ctx.CreateSolidColorBrush(Rgba(0x00, 0x00, 0x00, 0.48f));
        MonitorGuideBorder = ctx.CreateSolidColorBrush(Rgba(0x38, 0xBD, 0xF8, 0.42f));
        ArkveldObsidian = ctx.CreateSolidColorBrush(Rgba(0x16, 0x13, 0x24, 0.96f));
        ArkveldSilver = ctx.CreateSolidColorBrush(Rgba(0xE8, 0xEE, 0xFA, 0.96f));
        ArkveldCrimson = ctx.CreateSolidColorBrush(Rgba(0xF4, 0x3F, 0x5E, 0.96f));
        ArkveldViolet = ctx.CreateSolidColorBrush(Rgba(0xA8, 0x55, 0xF7, 0.95f));
        ArkveldGold = ctx.CreateSolidColorBrush(Rgba(0xFB, 0xBF, 0x24, 0.98f));
        LocalPlayerHighlight = ctx.CreateSolidColorBrush(Rgba(0x38, 0xBD, 0xF8, 0.16f));
        PlatformSteam = ctx.CreateSolidColorBrush(Rgba(0x66, 0xC0, 0xF4, 0.95f));
        PlatformPlayStation = ctx.CreateSolidColorBrush(Rgba(0x3B, 0x9E, 0xFF, 0.95f));
        PlatformXbox = ctx.CreateSolidColorBrush(Rgba(0x4A, 0xDE, 0x80, 0.95f));

        PlayerSlotBrushes =
        [
            ctx.CreateSolidColorBrush(Rgba(0x38, 0xBD, 0xF8, 0.92f)), // P1 Cyan
            ctx.CreateSolidColorBrush(Rgba(0xF9, 0x73, 0x16, 0.92f)), // P2 Orange
            ctx.CreateSolidColorBrush(Rgba(0x4A, 0xDE, 0x80, 0.92f)), // P3 Green
            ctx.CreateSolidColorBrush(Rgba(0xC0, 0x84, 0xFC, 0.92f)), // P4 Violet
            ctx.CreateSolidColorBrush(Rgba(0x94, 0xA3, 0xB8, 0.85f))  // NPC Slate
        ];

        D2DFactory = d2dFactory;
        DWriteFactory = dwrite;
        const string fontFamily = "Segoe UI";
        TitleFont = CreateFormat(dwrite, fontFamily, FontWeight.SemiBold, 14f, TextAlignment.Leading);
        SubtitleFont = CreateFormat(dwrite, fontFamily, FontWeight.SemiBold, 12f, TextAlignment.Leading);
        BodyFont = CreateFormat(dwrite, fontFamily, FontWeight.Normal, 11.5f, TextAlignment.Leading);
        BodyRightFont = CreateFormat(dwrite, fontFamily, FontWeight.SemiBold, 11.5f, TextAlignment.Trailing);
        SmallFont = CreateFormat(dwrite, fontFamily, FontWeight.Normal, 10.5f, TextAlignment.Leading);
        SmallRightFont = CreateFormat(dwrite, fontFamily, FontWeight.SemiBold, 10.5f, TextAlignment.Trailing);
        BadgeFont = CreateFormat(dwrite, fontFamily, FontWeight.Bold, 9.5f, TextAlignment.Center);
        BannerFont = CreateFormat(dwrite, fontFamily, FontWeight.SemiBold, 12.5f, TextAlignment.Center);
        TooltipTitleFont = CreateWrappedFormat(dwrite, fontFamily, FontWeight.SemiBold, 11f);
        TooltipBodyFont = CreateWrappedFormat(dwrite, fontFamily, FontWeight.Normal, 10.2f);

        Icons = new VectorIconAtlas(d2dFactory, ctx);
    }

    private static IDWriteTextFormat CreateFormat(
        IDWriteFactory dwrite,
        string family,
        FontWeight weight,
        float size,
        TextAlignment alignment)
    {
        IDWriteTextFormat fmt = dwrite.CreateTextFormat(family, null, weight, FontStyle.Normal, FontStretch.Normal, size, "es-MX");
        fmt.TextAlignment = alignment;
        fmt.ParagraphAlignment = ParagraphAlignment.Center;
        fmt.WordWrapping = WordWrapping.NoWrap;
        using IDWriteInlineObject ellipsis = dwrite.CreateEllipsisTrimmingSign(fmt);
        fmt.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Character }, ellipsis);
        return fmt;
    }

    private static IDWriteTextFormat CreateWrappedFormat(
        IDWriteFactory dwrite,
        string family,
        FontWeight weight,
        float size)
    {
        IDWriteTextFormat fmt = dwrite.CreateTextFormat(family, null, weight, FontStyle.Normal, FontStretch.Normal, size, "es-MX");
        fmt.TextAlignment = TextAlignment.Leading;
        fmt.ParagraphAlignment = ParagraphAlignment.Near;
        fmt.WordWrapping = WordWrapping.Wrap;
        return fmt;
    }

    public static Color4 Rgba(byte r, byte g, byte b, float a) =>
        new(r / 255f, g / 255f, b / 255f, a);

    public ID2D1Bitmap? GetMonsterIcon(ID2D1DeviceContext ctx, int monsterId)
    {
        if (!_monsterIconsLoaded)
        {
            _monsterIconsLoaded = true;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "MonsterIcons.bgra.gz");
            _monsterIcons = LoadMonsterIconsBgraGz(ctx, path);
        }

        return _monsterIcons is not null && _monsterIcons.TryGetValue(monsterId, out ID2D1Bitmap? bmp) ? bmp : null;
    }

    private static unsafe Dictionary<int, ID2D1Bitmap>? LoadMonsterIconsBgraGz(ID2D1DeviceContext ctx, string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            using FileStream fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var br = new BinaryReader(gz);
            int count = br.ReadInt32();
            int width = br.ReadInt32();
            int height = br.ReadInt32();
            if (count <= 0 || count > 256 || width <= 0 || height <= 0 || width > 512 || height > 512)
                return null;

            int byteCount = width * height * 4;
            var props = new BitmapProperties(
                new PixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
                96f,
                96f
            );

            var map = new Dictionary<int, ID2D1Bitmap>(count);
            for (int i = 0; i < count; i++)
            {
                int monsterId = br.ReadInt32();
                byte[] pixels = br.ReadBytes(byteCount);
                if (pixels.Length < byteCount)
                    break;

                fixed (byte* ptr = pixels)
                    map[monsterId] = ctx.CreateBitmap(new SizeI(width, height), (nint)ptr, (uint)(width * 4), props);
            }

            return map;
        }
        catch
        {
            return null;
        }
    }

    public ID2D1Bitmap[]? GetPigeonFrames(ID2D1DeviceContext ctx)
    {
        if (!_pigeonFramesLoaded)
        {
            _pigeonFramesLoaded = true;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "pigeon_frames.bgra.gz");
            _pigeonFrames = LoadPackedFramesBgraGz(ctx, path);
        }

        return _pigeonFrames;
    }

    private static unsafe ID2D1Bitmap[]? LoadPackedFramesBgraGz(ID2D1DeviceContext ctx, string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            using FileStream fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var br = new BinaryReader(gz);
            int frameCount = br.ReadInt32();
            int width = br.ReadInt32();
            int height = br.ReadInt32();
            if (frameCount <= 0 || frameCount > 32 || width <= 0 || height <= 0 || width > 2048 || height > 2048)
                return null;

            int byteCount = width * height * 4;
            var props = new BitmapProperties(
                new PixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
                96f,
                96f
            );

            var result = new ID2D1Bitmap[frameCount];
            for (int i = 0; i < frameCount; i++)
            {
                byte[] pixels = br.ReadBytes(byteCount);
                if (pixels.Length < byteCount)
                {
                    for (int j = 0; j < i; j++)
                        result[j].Dispose();
                    return null;
                }

                fixed (byte* ptr = pixels)
                    result[i] = ctx.CreateBitmap(new SizeI(width, height), (nint)ptr, (uint)(width * 4), props);
            }

            return result;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        PanelBg.Dispose();
        PanelBorder.Dispose();
        SubBlockBg.Dispose();
        SubBlockBorder.Dispose();
        HeaderBg.Dispose();
        TrackBg.Dispose();
        TextPrimary.Dispose();
        TextSecondary.Dispose();
        TextMuted.Dispose();

        HealthGreen.Dispose();
        HealthYellow.Dispose();
        HealthRed.Dispose();
        CaptureMarker.Dispose();
        EnrageAccent.Dispose();
        PartBreakable.Dispose();
        PartSeverable.Dispose();
        PartFlinch.Dispose();
        AilmentBuildup.Dispose();
        AilmentActive.Dispose();
        AlmostReadyFill.Dispose();
        AlmostReadyBorder.Dispose();
        CrownGold.Dispose();
        CrownSilver.Dispose();
        CrownMini.Dispose();

        DesignBorder.Dispose();
        DesignBannerBg.Dispose();
        DesignHeaderBg.Dispose();
        DesignBackdropBg.Dispose();
        TooltipBg.Dispose();
        TooltipShadow.Dispose();
        MonitorGuideBorder.Dispose();
        ArkveldObsidian.Dispose();
        ArkveldSilver.Dispose();
        ArkveldCrimson.Dispose();
        ArkveldViolet.Dispose();
        ArkveldGold.Dispose();
        LocalPlayerHighlight.Dispose();
        PlatformSteam.Dispose();
        PlatformPlayStation.Dispose();
        PlatformXbox.Dispose();

        foreach (ID2D1SolidColorBrush brush in PlayerSlotBrushes)
            brush.Dispose();

        TitleFont.Dispose();
        SubtitleFont.Dispose();
        BodyFont.Dispose();
        BodyRightFont.Dispose();
        SmallFont.Dispose();
        SmallRightFont.Dispose();
        BadgeFont.Dispose();
        BannerFont.Dispose();
        TooltipTitleFont.Dispose();
        TooltipBodyFont.Dispose();
        if (_pigeonFrames is not null)
        {
            foreach (ID2D1Bitmap bmp in _pigeonFrames)
                bmp.Dispose();
        }
        if (_monsterIcons is not null)
        {
            foreach (ID2D1Bitmap bmp in _monsterIcons.Values)
                bmp.Dispose();
        }
        Icons.Dispose();
    }
}
