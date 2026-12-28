using HunterPie.Lite.Config;
using System.Drawing;

namespace HunterPie.Lite.Overlay;

public enum WidgetKind
{
    None,
    Monsters,
    Damage
}

public enum WidgetDragMode
{
    None,
    Move,
    ResizeLeft,
    ResizeRight
}

public readonly record struct WidgetBounds(
    WidgetKind Kind,
    float X,
    float Y,
    float Width,
    float Height,
    int CardCount = 1,
    float ExtraTop = 0f,
    float ExtraBottom = 0f)
{
    public bool Contains(float px, float py) =>
        px >= X && px <= X + Width && py >= Y - ExtraTop && py <= Y + Height + ExtraBottom;
}

/// <summary>
/// Manages virtual widget coordinates, hit-testing, clamping across any monitor resolution/DPI,
/// drag movement, horizontal edge stretching, wheel scaling, and Ctrl+wheel opacity inside 1 single HWND.
/// </summary>
public sealed class WidgetLayoutManager
{
    private const float EdgeHandleHitRadius = 10f;

    private readonly LiteConfig _config;
    private readonly Dictionary<WidgetKind, WidgetBounds> _lastBounds = new();

    private WidgetKind _draggingKind = WidgetKind.None;
    private WidgetDragMode _dragMode = WidgetDragMode.None;
    private float _dragOffsetX;
    private float _dragOffsetY;
    private float _resizeStartDipX;
    private float _resizeStartWidth;
    private float _resizeStartOriginX;
    private int _resizeCardCount = 1;

    public WidgetKind DraggingKind => _draggingKind;
    public WidgetDragMode DragMode => _dragMode;
    public WidgetKind HoveredKind { get; private set; } = WidgetKind.None;
    public WidgetDragMode HoveredMode { get; private set; } = WidgetDragMode.None;
    public WidgetKind SelectedKind { get; private set; } = WidgetKind.Monsters;

    public WidgetLayoutManager(LiteConfig config)
    {
        _config = config;
    }

    public WidgetPlacement GetPlacement(WidgetKind kind) => kind switch
    {
        WidgetKind.Monsters => _config.MonsterWidget,
        WidgetKind.Damage => _config.DamageWidget,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static (float minW, float maxW, float defaultW) GetWidthLimits(WidgetKind kind) => kind switch
    {
        WidgetKind.Monsters => (WidgetPlacement.MinMonsterWidth, WidgetPlacement.MaxMonsterWidth, WidgetPlacement.DefaultMonsterWidth),
        WidgetKind.Damage => (WidgetPlacement.MinDamageWidth, WidgetPlacement.MaxDamageWidth, WidgetPlacement.DefaultDamageWidth),
        _ => (260f, 840f, 336f)
    };

    public (float x, float y) ComputeClampedOrigin(
        WidgetKind kind,
        float unscaledWidth,
        float unscaledHeight,
        float viewportWidth,
        float viewportHeight,
        int cardCount = 1,
        float extraTopUnscaled = 0f,
        float extraBottomUnscaled = 0f)
    {
        WidgetPlacement p = GetPlacement(kind);
        float scaledW = Math.Max(40f, unscaledWidth * p.Scale);
        float scaledH = Math.Max(30f, unscaledHeight * p.Scale);

        float maxX = Math.Max(0f, viewportWidth - scaledW);
        float maxY = Math.Max(0f, viewportHeight - scaledH);

        float clampedX = Math.Clamp(p.X, 0f, maxX);
        float clampedY = Math.Clamp(p.Y, 0f, maxY);

        _lastBounds[kind] = new WidgetBounds(
            kind,
            clampedX,
            clampedY,
            scaledW,
            scaledH,
            Math.Max(1, cardCount),
            extraTopUnscaled * p.Scale,
            extraBottomUnscaled * p.Scale
        );
        return (clampedX, clampedY);
    }

    public void ClearBounds(WidgetKind kind) => _lastBounds.Remove(kind);

    public (WidgetKind kind, WidgetDragMode mode) HitTestWithMode(float dipX, float dipY)
    {
        // Reverse order: Damage on top of Monsters if overlapping
        if (_lastBounds.TryGetValue(WidgetKind.Damage, out WidgetBounds dmg))
        {
            WidgetDragMode mode = ClassifyHit(dmg, dipX, dipY);
            if (mode != WidgetDragMode.None)
                return (WidgetKind.Damage, mode);
        }

        if (_lastBounds.TryGetValue(WidgetKind.Monsters, out WidgetBounds mon))
        {
            WidgetDragMode mode = ClassifyHit(mon, dipX, dipY);
            if (mode != WidgetDragMode.None)
                return (WidgetKind.Monsters, mode);
        }

        return (WidgetKind.None, WidgetDragMode.None);
    }

    public WidgetKind HitTest(float dipX, float dipY) => HitTestWithMode(dipX, dipY).kind;

    private static WidgetDragMode ClassifyHit(WidgetBounds b, float px, float py)
    {
        // Resize handles on left/right edges of the widget body
        if (py >= b.Y && py <= b.Y + b.Height)
        {
            if (Math.Abs(px - (b.X + b.Width)) <= EdgeHandleHitRadius)
                return WidgetDragMode.ResizeRight;

            if (Math.Abs(px - b.X) <= EdgeHandleHitRadius)
                return WidgetDragMode.ResizeLeft;
        }

        // Body OR floating Design Mode drag handle strip moves the widget cleanly
        if (b.Contains(px, py))
            return WidgetDragMode.Move;

        return WidgetDragMode.None;
    }

    public WidgetDragMode GetActiveOrHoveredResizeEdge(WidgetKind kind)
    {
        if (_draggingKind == kind && _dragMode is WidgetDragMode.ResizeLeft or WidgetDragMode.ResizeRight)
            return _dragMode;

        if (_draggingKind == WidgetKind.None && HoveredKind == kind && HoveredMode is WidgetDragMode.ResizeLeft or WidgetDragMode.ResizeRight)
            return HoveredMode;

        return WidgetDragMode.None;
    }

    public bool OnPointerDown(float dipX, float dipY)
    {
        (WidgetKind hit, WidgetDragMode mode) = HitTestWithMode(dipX, dipY);
        if (hit == WidgetKind.None || mode == WidgetDragMode.None)
            return false;

        _draggingKind = hit;
        _dragMode = mode;
        SelectedKind = hit;
        HoveredKind = hit;
        HoveredMode = mode;

        WidgetBounds bounds = _lastBounds[hit];
        WidgetPlacement placement = GetPlacement(hit);

        if (mode == WidgetDragMode.Move)
        {
            _dragOffsetX = dipX - bounds.X;
            _dragOffsetY = dipY - bounds.Y;
        }
        else
        {
            (float minW, float maxW, float defW) = GetWidthLimits(hit);
            _resizeStartDipX = dipX;
            _resizeStartWidth = placement.Width <= 1f ? defW : Math.Clamp(placement.Width, minW, maxW);
            _resizeStartOriginX = bounds.X;
            _resizeCardCount = Math.Max(1, bounds.CardCount);
        }

        return true;
    }

    public bool OnPointerMove(float dipX, float dipY, float viewportWidth, float viewportHeight)
    {
        if (_draggingKind == WidgetKind.None)
        {
            (WidgetKind hovered, WidgetDragMode mode) = HitTestWithMode(dipX, dipY);
            if (hovered != HoveredKind || mode != HoveredMode)
            {
                HoveredKind = hovered;
                HoveredMode = mode;
                return true;
            }
            return false;
        }

        WidgetPlacement placement = GetPlacement(_draggingKind);

        if (_dragMode == WidgetDragMode.Move)
        {
            WidgetBounds bounds = _lastBounds.TryGetValue(_draggingKind, out WidgetBounds b)
                ? b
                : new WidgetBounds(_draggingKind, placement.X, placement.Y, 260f, 120f);

            float maxX = Math.Max(0f, viewportWidth - bounds.Width);
            float maxY = Math.Max(0f, viewportHeight - bounds.Height);

            placement.X = Math.Clamp(dipX - _dragOffsetX, 0f, maxX);
            placement.Y = Math.Clamp(dipY - _dragOffsetY, 0f, maxY);
            return true;
        }

        (float minW, float maxW, _) = GetWidthLimits(_draggingKind);
        float scaleFactor = Math.Max(0.25f, placement.Scale) * _resizeCardCount;
        float deltaDip = dipX - _resizeStartDipX;

        if (_dragMode == WidgetDragMode.ResizeRight)
        {
            float gapDip = _draggingKind == WidgetKind.Monsters && _resizeCardCount > 1
                ? ((_resizeCardCount - 1) * 10f * placement.Scale)
                : 0f;
            float maxFitPerCard = Math.Max(minW, (viewportWidth - _resizeStartOriginX - gapDip) / scaleFactor);
            float effectiveMaxW = Math.Min(maxW, maxFitPerCard);
            float targetW = MathF.Round(_resizeStartWidth + (deltaDip / scaleFactor));
            placement.Width = Math.Clamp(targetW, minW, Math.Max(minW, effectiveMaxW));
            return true;
        }

        if (_dragMode == WidgetDragMode.ResizeLeft)
        {
            float maxExpandLeftPerCard = _resizeStartWidth + (_resizeStartOriginX / scaleFactor);
            float effectiveMaxW = Math.Min(maxW, maxExpandLeftPerCard);
            float targetW = MathF.Round(_resizeStartWidth - (deltaDip / scaleFactor));
            float clampedW = Math.Clamp(targetW, minW, Math.Max(minW, effectiveMaxW));
            float actualDeltaW = clampedW - _resizeStartWidth;
            placement.Width = clampedW;
            placement.X = Math.Max(0f, _resizeStartOriginX - (actualDeltaW * scaleFactor));
            return true;
        }

        return false;
    }

    public bool OnPointerUp()
    {
        if (_draggingKind == WidgetKind.None)
            return false;

        _draggingKind = WidgetKind.None;
        _dragMode = WidgetDragMode.None;
        return true;
    }

    public bool OnMouseWheel(float dipX, float dipY, int wheelDelta, bool isCtrlPressed)
    {
        WidgetKind hit = _draggingKind != WidgetKind.None ? _draggingKind : HitTest(dipX, dipY);
        if (hit == WidgetKind.None)
            return false;

        SelectedKind = hit;
        float step = wheelDelta > 0 ? 0.05f : -0.05f;

        if (isCtrlPressed)
            AdjustOpacity(hit, step);
        else
            AdjustScale(hit, step);

        return true;
    }

    public void AdjustScale(WidgetKind kind, float delta)
    {
        if (kind == WidgetKind.None)
            return;

        WidgetPlacement placement = GetPlacement(kind);
        placement.Scale = Math.Clamp(MathF.Round(placement.Scale + delta, 2), 0.50f, 2.50f);
    }

    public void AdjustOpacity(WidgetKind kind, float delta)
    {
        if (kind == WidgetKind.None)
            return;

        WidgetPlacement placement = GetPlacement(kind);
        placement.Opacity = Math.Clamp(MathF.Round(placement.Opacity + delta, 2), 0.20f, 1.0f);
    }

    public void AdjustWidth(WidgetKind kind, float delta)
    {
        if (kind == WidgetKind.None)
            return;

        WidgetPlacement placement = GetPlacement(kind);
        (float minW, float maxW, float defW) = GetWidthLimits(kind);
        float current = placement.Width <= 1f ? defW : placement.Width;
        placement.Width = Math.Clamp(MathF.Round(current + delta), minW, maxW);
    }

    public bool Nudge(WidgetKind kind, float dx, float dy, float viewportWidth, float viewportHeight)
    {
        if (kind == WidgetKind.None)
            return false;

        WidgetPlacement placement = GetPlacement(kind);
        WidgetBounds bounds = _lastBounds.TryGetValue(kind, out WidgetBounds b)
            ? b
            : new WidgetBounds(kind, placement.X, placement.Y, 340f, 140f);

        float maxX = Math.Max(0f, viewportWidth - bounds.Width);
        float maxY = Math.Max(0f, viewportHeight - bounds.Height);
        placement.X = Math.Clamp(placement.X + dx, 0f, maxX);
        placement.Y = Math.Clamp(placement.Y + dy, 0f, maxY);
        return true;
    }

    public void ResetDefaults(float viewportWidth, float viewportHeight, RectangleF? anchorRect = null)
    {
        float originX = anchorRect?.X ?? 0f;
        float originY = anchorRect?.Y ?? 0f;
        float areaW = anchorRect?.Width ?? viewportWidth;
        float areaH = anchorRect?.Height ?? viewportHeight;

        _config.MonsterWidget.Width = WidgetPlacement.DefaultMonsterWidth;
        _config.MonsterWidget.X = originX + Math.Max(20f, (areaW - WidgetPlacement.DefaultMonsterWidth) * 0.5f);
        _config.MonsterWidget.Y = originY + 24f;
        _config.MonsterWidget.Scale = 1.0f;
        _config.MonsterWidget.Opacity = 0.92f;

        _config.DamageWidget.Width = WidgetPlacement.DefaultDamageWidth;
        _config.DamageWidget.X = originX + 24f;
        _config.DamageWidget.Y = originY + Math.Max(80f, areaH * 0.32f);
        _config.DamageWidget.Scale = 1.0f;
        _config.DamageWidget.Opacity = 0.92f;
    }
}
