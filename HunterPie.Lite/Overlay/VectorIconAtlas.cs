using HunterPie.Core.Game.Enums;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Xml;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace HunterPie.Lite.Overlay;

/// <summary>
/// Pure Direct2D GPU-cached vector icon atlas loaded once from Assets\LiteIcons.xml.
/// Renders all 14 official MH weapon icons, 5 elemental weakness icons, and status/mechanic icons
/// at infinite vector sharpness with zero WPF dependency and zero per-frame allocations.
/// </summary>
public sealed class VectorIconAtlas : IDisposable
{
    private sealed class IconLayer(ID2D1Geometry geometry, ID2D1SolidColorBrush brush)
    {
        public ID2D1Geometry Geometry { get; } = geometry;
        public ID2D1SolidColorBrush Brush { get; } = brush;
    }

    private sealed class CachedIcon(float width, float height, IconLayer[] layers)
    {
        public float Width { get; } = width;
        public float Height { get; } = height;
        public IconLayer[] Layers { get; } = layers;
    }

    private readonly Dictionary<string, CachedIcon> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, ID2D1SolidColorBrush> _brushCache = new();
    private bool _disposed;

    public int LoadedCount => _icons.Count;

    public VectorIconAtlas(ID2D1Factory1 factory, ID2D1DeviceContext ctx, string? xmlPath = null)
    {
        string resolvedPath = xmlPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "LiteIcons.xml");
        if (!File.Exists(resolvedPath))
            return;

        try
        {
            LoadXml(factory, ctx, resolvedPath);
        }
        catch
        {
            // Never crash overlay rendering if an icon asset fails to parse
        }
    }

    public bool HasIcon(string iconId) => _icons.ContainsKey(iconId);

    public bool DrawIcon(ID2D1DeviceContext ctx, string iconId, float x, float y, float size, ID2D1SolidColorBrush? overrideBrush = null)
    {
        if (_disposed || size <= 0.5f || !_icons.TryGetValue(iconId, out CachedIcon? icon) || icon.Layers.Length == 0)
            return false;

        float scale = Math.Min(size / icon.Width, size / icon.Height);
        float drawW = icon.Width * scale;
        float drawH = icon.Height * scale;
        float offsetX = x + ((size - drawW) * 0.5f);
        float offsetY = y + ((size - drawH) * 0.5f);

        Matrix3x2 prev = ctx.Transform;
        ctx.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(offsetX, offsetY) * prev;

        for (int i = 0; i < icon.Layers.Length; i++)
        {
            IconLayer layer = icon.Layers[i];
            ctx.FillGeometry(layer.Geometry, overrideBrush ?? layer.Brush);
        }

        ctx.Transform = prev;
        return true;
    }

    public bool DrawWeapon(ID2D1DeviceContext ctx, Weapon weapon, float x, float y, float size)
    {
        string? key = GetWeaponIconId(weapon);
        return key is not null && DrawIcon(ctx, key, x, y, size);
    }

    public bool DrawElement(ID2D1DeviceContext ctx, Element element, float x, float y, float size)
    {
        string? key = GetElementIconId(element);
        return key is not null && DrawIcon(ctx, key, x, y, size);
    }

    public bool DrawAilment(ID2D1DeviceContext ctx, string ailmentId, float x, float y, float size)
    {
        string? key = GetAilmentIconId(ailmentId);
        return key is not null && DrawIcon(ctx, key, x, y, size);
    }

    public bool DrawPlatform(ID2D1DeviceContext ctx, PlayerPlatform platform, float x, float y, float size)
    {
        string? key = GetPlatformIconId(platform);
        return key is not null && DrawIcon(ctx, key, x, y, size);
    }

    public static string? GetPlatformIconId(PlayerPlatform platform) => platform switch
    {
        PlayerPlatform.Steam => "ICON_PLATFORM_STEAM",
        PlayerPlatform.PlayStation => "ICON_PLATFORM_PLAYSTATION",
        PlayerPlatform.Xbox => "ICON_PLATFORM_XBOX",
        _ => null
    };

    public static string? GetWeaponIconId(Weapon weapon) => weapon switch
    {
        Weapon.Greatsword => "ICON_GREATSWORD",
        Weapon.SwordAndShield => "ICON_SWORDANDSHIELD",
        Weapon.DualBlades => "ICON_DUALBLADES",
        Weapon.Longsword => "ICON_LONGSWORD",
        Weapon.Hammer => "ICON_HAMMER",
        Weapon.HuntingHorn => "ICON_HUNTINGHORN",
        Weapon.Lance => "ICON_LANCE",
        Weapon.GunLance => "ICON_GUNLANCE",
        Weapon.SwitchAxe => "ICON_SWITCHAXE",
        Weapon.ChargeBlade => "ICON_CHARGEBLADE",
        Weapon.InsectGlaive => "ICON_INSECTGLAIVE",
        Weapon.Bow => "ICON_BOW",
        Weapon.HeavyBowgun => "ICON_HEAVYBOWGUN",
        Weapon.LightBowgun => "ICON_LIGHTBOWGUN",
        _ => null
    };

    public static string? GetElementIconId(Element element) => element switch
    {
        Element.Fire => "ELEMENT_FIRE",
        Element.Water => "ELEMENT_WATER",
        Element.Ice => "ELEMENT_ICE",
        Element.Thunder => "ELEMENT_THUNDER",
        Element.Dragon => "ELEMENT_DRAGON",
        _ => null
    };

    public static string? GetAilmentIconId(string ailmentId) => ailmentId switch
    {
        "AILMENT_OFFSET" => "ICON_OFFSET",
        "AILMENT_POWERCLASH" => "ICON_POWERCLASH",
        "AILMENT_MOUNT" or "AILMENT_RIDE" => "ICON_MOUNT",
        "AILMENT_FLASH" => "ICON_FLASH",
        "AILMENT_PARALYSIS" => "ICON_PARALYSIS",
        "AILMENT_SLEEP" => "ICON_SLEEP",
        "AILMENT_STUN" => "ICON_STUN",
        "AILMENT_POISON" => "ICON_POISON",
        "AILMENT_BLAST" => "ICON_BLAST",
        "AILMENT_EXHAUST" => "ICON_EXHAUST",
        "AILMENT_TRANQUILIZE" => "ICON_TRANQUILIZE",
        "AILMENT_SHOCKTRAP" or "AILMENT_PITFALLTRAP" or "AILMENT_VINETRAP" or "AILMENT_FELYNETRAP" => "ICON_TRAP",
        "AILMENT_CONVERT_ELEMENT" => "ICON_CONVERT_ELEMENT",
        "AILMENT_FLAYER_PL1" or "AILMENT_FLAYER_PL2" or "AILMENT_FLAYER_PL3" or "AILMENT_FLAYER_PL4" => "ICON_FLAYER",
        _ => null
    };

    private void LoadXml(ID2D1Factory1 factory, ID2D1DeviceContext ctx, string xmlPath)
    {
        var doc = new XmlDocument();
        doc.Load(xmlPath);

        XmlNodeList? iconNodes = doc.SelectNodes("/LiteIcons/Icon");
        if (iconNodes is null)
            return;

        foreach (XmlNode iconNode in iconNodes)
        {
            string? id = iconNode.Attributes?["Id"]?.Value;
            if (string.IsNullOrWhiteSpace(id))
                continue;

            float width = ParseFloat(iconNode.Attributes?["Width"]?.Value, 64f);
            float height = ParseFloat(iconNode.Attributes?["Height"]?.Value, 64f);
            var layers = new List<IconLayer>(8);

            foreach (XmlNode child in iconNode.ChildNodes)
            {
                if (!string.Equals(child.Name, "Path", StringComparison.Ordinal))
                    continue;

                string? data = child.Attributes?["Data"]?.Value;
                if (string.IsNullOrWhiteSpace(data))
                    continue;

                ID2D1PathGeometry? rawGeom = BuildPathGeometry(factory, data);
                if (rawGeom is null)
                    continue;

                ID2D1Geometry finalGeom = rawGeom;
                string? matStr = child.Attributes?["Matrix"]?.Value;
                if (!string.IsNullOrWhiteSpace(matStr) && TryParseMatrix(matStr, out Matrix3x2 mat))
                {
                    ID2D1TransformedGeometry transformed = factory.CreateTransformedGeometry(rawGeom, mat);
                    rawGeom.Dispose();
                    finalGeom = transformed;
                }

                uint argb = ParseArgb(child.Attributes?["Color"]?.Value ?? "#FFFFFFFF");
                ID2D1SolidColorBrush brush = GetOrCreateBrush(ctx, argb);
                layers.Add(new IconLayer(finalGeom, brush));
            }

            if (layers.Count > 0)
                _icons[id] = new CachedIcon(Math.Max(1f, width), Math.Max(1f, height), layers.ToArray());
        }
    }

    private ID2D1SolidColorBrush GetOrCreateBrush(ID2D1DeviceContext ctx, uint argb)
    {
        if (_brushCache.TryGetValue(argb, out ID2D1SolidColorBrush? existing))
            return existing;

        float a = ((argb >> 24) & 0xFF) / 255f;
        float r = ((argb >> 16) & 0xFF) / 255f;
        float g = ((argb >> 8) & 0xFF) / 255f;
        float b = (argb & 0xFF) / 255f;

        ID2D1SolidColorBrush brush = ctx.CreateSolidColorBrush(new Color4(r, g, b, a));
        _brushCache[argb] = brush;
        return brush;
    }

    /// <summary>
    /// Parses WPF / SVG path mini-language (F0/F1, M/m, L/l, H/h, V/v, C/c, Q/q, A/a, Z/z)
    /// into a hardware Direct2D ID2D1PathGeometry.
    /// </summary>
    internal static ID2D1PathGeometry? BuildPathGeometry(ID2D1Factory1 factory, string data)
    {
        ID2D1PathGeometry geom = factory.CreatePathGeometry();
        try
        {
            using ID2D1GeometrySink sink = geom.Open();
            var parser = new PathCursor(data);
            bool figureOpen = false;
            Vector2 current = Vector2.Zero;
            Vector2 figureStart = Vector2.Zero;
            char activeCmd = '\0';

            while (parser.SkipSeparators())
            {
                char ch = parser.Peek();
                if (IsCommandLetter(ch))
                {
                    parser.Advance();
                    activeCmd = ch;
                }
                else if (activeCmd == '\0')
                {
                    break;
                }

                switch (activeCmd)
                {
                    case 'F':
                    case 'f':
                        if (parser.TryReadInt(out int fillRule))
                            sink.SetFillMode(fillRule == 1 ? FillMode.Winding : FillMode.Alternate);
                        activeCmd = '\0';
                        break;

                    case 'M':
                    case 'm':
                        if (!parser.TryReadPair(out float mx, out float my))
                            break;
                        if (figureOpen)
                        {
                            sink.EndFigure(FigureEnd.Open);
                            figureOpen = false;
                        }
                        current = activeCmd == 'm'
                            ? new Vector2(current.X + mx, current.Y + my)
                            : new Vector2(mx, my);
                        figureStart = current;
                        sink.BeginFigure(current, FigureBegin.Filled);
                        figureOpen = true;
                        // Subsequent implicit pairs after M/m are treated as L/l
                        activeCmd = activeCmd == 'm' ? 'l' : 'L';
                        break;

                    case 'L':
                    case 'l':
                        if (!parser.TryReadPair(out float lx, out float ly))
                            break;
                        current = activeCmd == 'l'
                            ? new Vector2(current.X + lx, current.Y + ly)
                            : new Vector2(lx, ly);
                        if (!figureOpen)
                        {
                            sink.BeginFigure(current, FigureBegin.Filled);
                            figureStart = current;
                            figureOpen = true;
                        }
                        else
                        {
                            sink.AddLine(current);
                        }
                        break;

                    case 'H':
                    case 'h':
                        if (!parser.TryReadFloat(out float hx))
                            break;
                        current = new Vector2(activeCmd == 'h' ? current.X + hx : hx, current.Y);
                        if (figureOpen)
                            sink.AddLine(current);
                        break;

                    case 'V':
                    case 'v':
                        if (!parser.TryReadFloat(out float vy))
                            break;
                        current = new Vector2(current.X, activeCmd == 'v' ? current.Y + vy : vy);
                        if (figureOpen)
                            sink.AddLine(current);
                        break;

                    case 'C':
                    case 'c':
                        if (!parser.TryReadPair(out float c1x, out float c1y)
                            || !parser.TryReadPair(out float c2x, out float c2y)
                            || !parser.TryReadPair(out float c3x, out float c3y))
                            break;
                        bool relC = activeCmd == 'c';
                        Vector2 p1 = relC ? new Vector2(current.X + c1x, current.Y + c1y) : new Vector2(c1x, c1y);
                        Vector2 p2 = relC ? new Vector2(current.X + c2x, current.Y + c2y) : new Vector2(c2x, c2y);
                        Vector2 p3 = relC ? new Vector2(current.X + c3x, current.Y + c3y) : new Vector2(c3x, c3y);
                        if (figureOpen)
                            sink.AddBezier(new BezierSegment(p1, p2, p3));
                        current = p3;
                        break;

                    case 'Q':
                    case 'q':
                        if (!parser.TryReadPair(out float q1x, out float q1y)
                            || !parser.TryReadPair(out float q2x, out float q2y))
                            break;
                        bool relQ = activeCmd == 'q';
                        Vector2 qp1 = relQ ? new Vector2(current.X + q1x, current.Y + q1y) : new Vector2(q1x, q1y);
                        Vector2 qp2 = relQ ? new Vector2(current.X + q2x, current.Y + q2y) : new Vector2(q2x, q2y);
                        if (figureOpen)
                            sink.AddQuadraticBezier(new QuadraticBezierSegment { Point1 = qp1, Point2 = qp2 });
                        current = qp2;
                        break;

                    case 'A':
                    case 'a':
                        if (!parser.TryReadPair(out float rx, out float ry)
                            || !parser.TryReadFloat(out float angle)
                            || !parser.TryReadFlag(out int largeArc)
                            || !parser.TryReadFlag(out int sweep)
                            || !parser.TryReadPair(out float ax, out float ay))
                            break;
                        Vector2 endPt = activeCmd == 'a'
                            ? new Vector2(current.X + ax, current.Y + ay)
                            : new Vector2(ax, ay);
                        if (figureOpen)
                        {
                            sink.AddArc(new ArcSegment(
                                point: endPt,
                                size: new Size(Math.Abs(rx), Math.Abs(ry)),
                                rotationAngle: angle,
                                sweepDirection: sweep != 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise,
                                arcSize: largeArc != 0 ? ArcSize.Large : ArcSize.Small
                            ));
                        }
                        current = endPt;
                        break;

                    case 'Z':
                    case 'z':
                        if (figureOpen)
                        {
                            sink.EndFigure(FigureEnd.Closed);
                            figureOpen = false;
                        }
                        current = figureStart;
                        activeCmd = '\0';
                        break;

                    default:
                        activeCmd = '\0';
                        break;
                }
            }

            if (figureOpen)
                sink.EndFigure(FigureEnd.Open);

            sink.Close();
            return geom;
        }
        catch
        {
            geom.Dispose();
            return null;
        }
    }

    private static bool IsCommandLetter(char c) =>
        c is 'F' or 'f' or 'M' or 'm' or 'L' or 'l' or 'H' or 'h' or 'V' or 'v'
            or 'C' or 'c' or 'Q' or 'q' or 'A' or 'a' or 'Z' or 'z';

    private static float ParseFloat(string? text, float fallback) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) ? val : fallback;

    private static bool TryParseMatrix(string text, out Matrix3x2 mat)
    {
        string[] parts = text.Split(',');
        if (parts.Length == 6
            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float m11)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float m12)
            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float m21)
            && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float m22)
            && float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float m31)
            && float.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float m32))
        {
            mat = new Matrix3x2(m11, m12, m21, m22, m31, m32);
            return true;
        }

        mat = Matrix3x2.Identity;
        return false;
    }

    private static uint ParseArgb(string hex)
    {
        ReadOnlySpan<char> span = hex.AsSpan().TrimStart('#');
        if (span.Length == 8 && uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
            return argb;
        if (span.Length == 6 && uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            return 0xFF000000u | rgb;
        return 0xFFFFFFFFu;
    }

    private ref struct PathCursor(string src)
    {
        private readonly ReadOnlySpan<char> _src = src.AsSpan();
        private int _pos = 0;

        public char Peek() => _pos < _src.Length ? _src[_pos] : '\0';
        public void Advance() => _pos++;

        public bool SkipSeparators()
        {
            while (_pos < _src.Length && (char.IsWhiteSpace(_src[_pos]) || _src[_pos] == ','))
                _pos++;
            return _pos < _src.Length;
        }

        public bool TryReadInt(out int value)
        {
            value = 0;
            if (!SkipSeparators())
                return false;
            int start = _pos;
            while (_pos < _src.Length && char.IsDigit(_src[_pos]))
                _pos++;
            return _pos > start && int.TryParse(_src[start.._pos], NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        public bool TryReadFlag(out int flag)
        {
            flag = 0;
            if (!SkipSeparators())
                return false;
            char c = _src[_pos];
            if (c == '0' || c == '1')
            {
                flag = c - '0';
                _pos++;
                return true;
            }
            return false;
        }

        public bool TryReadPair(out float x, out float y)
        {
            x = 0f;
            y = 0f;
            return TryReadFloat(out x) && TryReadFloat(out y);
        }

        public bool TryReadFloat(out float value)
        {
            value = 0f;
            if (!SkipSeparators())
                return false;

            int start = _pos;
            if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-'))
                _pos++;

            bool hasDot = false;
            bool hasDigits = false;
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if (char.IsDigit(c))
                {
                    hasDigits = true;
                    _pos++;
                }
                else if (c == '.' && !hasDot)
                {
                    hasDot = true;
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            if (hasDigits && _pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
            {
                _pos++;
                if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-'))
                    _pos++;
                while (_pos < _src.Length && char.IsDigit(_src[_pos]))
                    _pos++;
            }

            return hasDigits && float.TryParse(_src[start.._pos], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (CachedIcon icon in _icons.Values)
        {
            for (int i = 0; i < icon.Layers.Length; i++)
                icon.Layers[i].Geometry.Dispose();
        }
        _icons.Clear();

        foreach (ID2D1SolidColorBrush brush in _brushCache.Values)
            brush.Dispose();
        _brushCache.Clear();
    }
}
