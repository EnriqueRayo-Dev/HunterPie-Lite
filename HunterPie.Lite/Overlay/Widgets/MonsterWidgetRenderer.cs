using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Sync;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace HunterPie.Lite.Overlay.Widgets;

/// <summary>
/// Renders HunterPie-style monster cards:
/// - Header (name, crown, enrage countdown, capturable badge)
/// - Health bar with thousands comma + decimal point formatting and capture threshold marker
/// - Fixed status ailments strip directly below HP bar rendered as percentage pills + proc counters (x1, x2, ...)
/// - Severable parts (e.g. Tail) rendered with HP progress bar until severed
/// - Breakable parts (<= 1/3 HP left) rendered as fixed percentage chips until broken
/// </summary>
public static class MonsterWidgetRenderer
{
    public const float DesignHeaderHeight = 22f;
    private const float CardGap = 10f;
    private const float Padding = 10f;
    private const float PillRowHeight = 23f;
    private const float BlockPadX = 6f;
    private const float BlockPadTop = 6f;
    private const float BlockHeaderHeight = 15f;
    private const float BlockGap = 6f;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static float ResolveCardWidth(WidgetPlacement? placement)
    {
        if (placement is null || placement.Width <= 1f)
            return WidgetPlacement.DefaultMonsterWidth;

        return Math.Clamp(MathF.Round(placement.Width), WidgetPlacement.MinMonsterWidth, WidgetPlacement.MaxMonsterWidth);
    }

    public static (float width, float height) Measure(
        IReadOnlyList<MonsterSnapshot> monsters,
        MonsterWidgetOptions options,
        WidgetPlacement? placement,
        bool designMode)
    {
        float cardWidth = ResolveCardWidth(placement);
        int pillCols = Math.Clamp(options.PillColumns, 2, 4);

        if (monsters.Count == 0)
        {
            if (!designMode)
                return (0f, 0f);

            // Measure live preview body size (Design header floats outside body so toggling Design Mode NEVER shifts Y!)
            MonsterSnapshot preview = CreatePreviewMonster(null, options);
            return (cardWidth, MeasureCardHeight(preview, options, pillCols));
        }

        int visibleCards = Math.Min(monsters.Count, 3);
        float maxCardHeight = 0f;

        for (int i = 0; i < visibleCards; i++)
        {
            float cardH = MeasureCardHeight(monsters[i], options, pillCols);
            if (cardH > maxCardHeight)
                maxCardHeight = cardH;
        }

        float totalWidth = (visibleCards * cardWidth) + ((visibleCards - 1) * CardGap);
        return (totalWidth, maxCardHeight);
    }

    public static void Draw(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        IReadOnlyList<MonsterSnapshot> monsters,
        MonsterWidgetOptions options,
        WidgetPlacement placement,
        bool designMode,
        bool isHovered,
        WidgetDragMode activeResizeEdge = WidgetDragMode.None,
        bool designHeaderAbove = true,
        bool showDecimals = true,
        SyncStatusSnapshot? syncStatus = null)
    {
        (float width, float height) = Measure(monsters, options, placement, designMode);
        if (width <= 0f || height <= 0f)
            return;

        float cardWidth = ResolveCardWidth(placement);
        int pillCols = Math.Clamp(options.PillColumns, 2, 4);

        if (monsters.Count == 0)
        {
            MonsterSnapshot preview = CreatePreviewMonster(loc, options);
            DrawMonsterCard(ctx, res, loc, preview, options, cardWidth, pillCols, 0f, 0f, showDecimals, syncStatus);
        }
        else
        {
            int visibleCards = Math.Min(monsters.Count, 3);
            for (int i = 0; i < visibleCards; i++)
            {
                float cardX = i * (cardWidth + CardGap);
                DrawMonsterCard(ctx, res, loc, monsters[i], options, cardWidth, pillCols, cardX, 0f, showDecimals, i == 0 ? syncStatus : null);
            }
        }

        if (designMode)
        {
            DrawDesignFrame(ctx, res, loc, width, height, placement, isHovered, "WIDGET_MONSTERS", activeResizeEdge, designHeaderAbove);
        }
    }

    private static (int severableCount, int breakableCount) CountPartsByType(IReadOnlyList<PartSnapshot> parts, MonsterWidgetOptions options)
    {
        int sev = 0;
        int brk = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].IsFullyBroken && options.HideBrokenParts)
                continue;
            if (parts[i].Type == PartType.Severable && options.ShowSeverableParts) sev++;
            else if (parts[i].Type == PartType.Breakable && options.ShowBreakableParts) brk++;
        }
        return (sev, brk);
    }

    private static float MeasureAilmentsBlockHeight(int ailmentCount, int pillCols)
    {
        if (ailmentCount <= 0)
            return 0f;

        int ailmentRows = (ailmentCount + pillCols - 1) / pillCols;
        return BlockPadTop + BlockHeaderHeight + (ailmentRows * PillRowHeight) + 3f;
    }

    private static float MeasurePartsBlockHeight(int severableCount, int breakableCount, int pillCols, MonsterWidgetOptions options)
    {
        if (severableCount <= 0 && breakableCount <= 0)
            return 0f;

        float inner = 0f;
        if (severableCount > 0)
        {
            if (options.SeverableStyle == SeverableDisplayStyle.PillPercentage)
            {
                int sevRows = (severableCount + pillCols - 1) / pillCols;
                inner += BlockHeaderHeight + (sevRows * PillRowHeight);
            }
            else
            {
                inner += BlockHeaderHeight + (severableCount * 27f);
            }

            if (breakableCount > 0)
                inner += 4f;
        }

        if (breakableCount > 0)
        {
            if (options.BreakableStyle == BreakableDisplayStyle.FullBar)
            {
                inner += BlockHeaderHeight + (breakableCount * 27f);
            }
            else
            {
                int brkRows = (breakableCount + pillCols - 1) / pillCols;
                inner += BlockHeaderHeight + (brkRows * PillRowHeight);
            }
        }

        bool endsWithPills = (breakableCount > 0 && options.BreakableStyle != BreakableDisplayStyle.FullBar)
            || (breakableCount == 0 && severableCount > 0 && options.SeverableStyle == SeverableDisplayStyle.PillPercentage);
        return BlockPadTop + inner + (endsWithPills ? 3f : 5f);
    }

    private static float MeasureCardHeight(MonsterSnapshot monster, MonsterWidgetOptions options, int pillCols)
    {
        // Header (22) + HP text row above bar (18) + clean HP bar (10) + top/bottom margins (22)
        float h = 72f;
        bool hasAnyBlock = false;

        if (options.ShowAilments && monster.Ailments.Count > 0)
        {
            h += MeasureAilmentsBlockHeight(monster.Ailments.Count, pillCols);
            hasAnyBlock = true;
        }

        if (options.ShowParts && monster.Parts.Count > 0)
        {
            (int severableCount, int breakableCount) = CountPartsByType(monster.Parts, options);
            float partsH = MeasurePartsBlockHeight(severableCount, breakableCount, pillCols, options);
            if (partsH > 0f)
            {
                if (hasAnyBlock)
                    h += BlockGap;
                h += partsH;
                hasAnyBlock = true;
            }
        }

        if (hasAnyBlock)
            h += 6f;

        return h;
    }

    private static void DrawMonsterCard(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        MonsterSnapshot m,
        MonsterWidgetOptions options,
        float cardWidth,
        int pillCols,
        float x,
        float y,
        bool showDecimals,
        SyncStatusSnapshot? syncStatus = null)
    {
        float cardH = MeasureCardHeight(m, options, pillCols);
        var panelRect = new RoundedRectangle(new RectangleF(x, y, cardWidth, cardH), 7f, 7f);

        ctx.FillRoundedRectangle(panelRect, res.PanelBg);
        ctx.DrawRoundedRectangle(panelRect, m.IsEnraged ? res.EnrageAccent : res.PanelBorder, m.IsEnraged ? 1.5f : 1f);

        float cursorY = y + Padding;
        float innerW = cardWidth - (Padding * 2f);

        // --- Official MH Wilds Monster Icon on top-left spanning Rows 1-2 ---
        float headerOffsetX = 0f;
        ID2D1Bitmap? monsterIcon = options.ShowMonsterIcon ? res.GetMonsterIcon(ctx, m.Id) : null;
        if (monsterIcon is not null)
        {
            float boxSize = 36f;
            float iconPad = 2f;
            var iconBox = new RoundedRectangle(new RectangleF(x + Padding, cursorY, boxSize, boxSize), 5.5f, 5.5f);
            ctx.FillRoundedRectangle(iconBox, res.TrackBg);
            ctx.DrawRoundedRectangle(iconBox, m.IsEnraged ? res.EnrageAccent : res.SubBlockBorder, 1f);

            var iconDest = new Vortice.RawRectF(
                x + Padding + iconPad,
                cursorY + iconPad,
                x + Padding + boxSize - iconPad,
                cursorY + boxSize - iconPad);
            ctx.DrawBitmap(monsterIcon, iconDest, 1f, InterpolationMode.HighQualityCubic, null, null);
            headerOffsetX = boxSize + 7f;
        }

        float headerX = x + Padding + headerOffsetX;
        float headerW = innerW - headerOffsetX;

        // --- Row 1: Monster Name + Crown + Badges ---
        string title = m.Name;
        if (options.ShowCrown && m.Crown != Crown.None)
        {
            string crownMark = m.Crown switch
            {
                Crown.Gold => "★ ",
                Crown.Silver => "☆ ",
                Crown.Mini => "▾ ",
                _ => string.Empty
            };
            title = crownMark + title;
        }

        float badgeWidthUsed = 0f;
        if (syncStatus is { State: SyncConnectionState.Hosting or SyncConnectionState.ConnectedAsClient or SyncConnectionState.FallbackLocal or SyncConnectionState.Reconnecting } st)
        {
            (string stText, ID2D1SolidColorBrush stBg, ID2D1SolidColorBrush stFg) = st.State switch
            {
                SyncConnectionState.Hosting => ("HOST", res.HealthGreen, res.TrackBg),
                SyncConnectionState.ConnectedAsClient => ("SYNC", res.CaptureMarker, res.TrackBg),
                _ => ("LOCAL", res.HealthYellow, res.TrackBg)
            };
            float bw = 38f;
            float bx = x + cardWidth - Padding - bw;
            var stRect = new RoundedRectangle(new RectangleF(bx, cursorY + 1f, bw, 16f), 4f, 4f);
            ctx.FillRoundedRectangle(stRect, stBg);
            ctx.DrawText(stText, res.BadgeFont, new Rect(bx, cursorY + 1f, bw, 16f), stFg, DrawTextOptions.Clip);
            badgeWidthUsed += bw + 5f;
        }

        if (options.ShowEnrage && m.IsEnraged)
        {
            string enrageText = m.EnrageTimer > 0.5f
                ? $"{loc.UiText("ENRAGED")} {m.EnrageTimer.ToString("0", Inv)}s"
                : loc.UiText("ENRAGED");
            float bw = 74f;
            float bx = x + cardWidth - Padding - badgeWidthUsed - bw;
            var badgeRect = new RoundedRectangle(new RectangleF(bx, cursorY, bw, 18f), 4f, 4f);
            ctx.FillRoundedRectangle(badgeRect, res.EnrageAccent);
            ctx.DrawText(enrageText, res.BadgeFont, new Rect(bx, cursorY, bw, 18f), res.TextPrimary, DrawTextOptions.Clip);
            badgeWidthUsed += bw + 6f;
        }

        if (options.ShowCaptureBadge && m.IsCapturable)
        {
            float bw = 78f;
            float bx = x + cardWidth - Padding - badgeWidthUsed - bw;
            var capRect = new RoundedRectangle(new RectangleF(bx, cursorY, bw, 18f), 4f, 4f);
            ctx.FillRoundedRectangle(capRect, res.CaptureMarker);
            ctx.DrawText(loc.UiText("CAPTURABLE"), res.BadgeFont, new Rect(bx, cursorY, bw, 18f), res.TrackBg, DrawTextOptions.Clip);
            badgeWidthUsed += bw + 6f;
        }

        ID2D1SolidColorBrush titleBrush = m.Crown switch
        {
            Crown.Gold when options.ShowCrown => res.CrownGold,
            Crown.Silver when options.ShowCrown => res.CrownSilver,
            Crown.Mini when options.ShowCrown => res.CrownMini,
            _ => res.TextPrimary
        };

        ctx.DrawText(
            title,
            res.TitleFont,
            new Rect(headerX, cursorY - 1f, Math.Max(70f, headerW - badgeWidthUsed), 20f),
            titleBrush,
            DrawTextOptions.Clip
        );

        cursorY += 22f;

        // --- Row 2: HP Numbers ABOVE the Health Bar + Elemental Weakness Icons + % ---
        float ratio = m.HealthRatio;
        string numFmt = showDecimals ? "#,##0.0" : "#,##0";
        string pctFmt = showDecimals ? "0.0" : "0";
        string hpText = $"{m.Health.ToString(numFmt, Inv)} / {m.MaxHealth.ToString(numFmt, Inv)}";
        string pctText = $"{(ratio * 100f).ToString(pctFmt, Inv)}%";

        float pctW = showDecimals ? 44f : 34f;
        float weakIconsW = 0f;
        if (options.ShowWeaknesses && m.Weaknesses is { Count: > 0 })
        {
            int count = Math.Min(m.Weaknesses.Count, 4);
            float iconSize = 14f;
            float iconGap = 2f;
            weakIconsW = (count * iconSize) + ((count - 1) * iconGap) + 6f;
            float startX = x + Padding + innerW - pctW - weakIconsW;

            for (int wIdx = 0; wIdx < count; wIdx++)
            {
                res.Icons.DrawElement(ctx, m.Weaknesses[wIdx], startX + (wIdx * (iconSize + iconGap)), cursorY + 0.5f, iconSize);
            }
        }

        ctx.DrawText(hpText, res.SmallFont, new Rect(headerX, cursorY, Math.Max(90f, headerW - pctW - weakIconsW - 4f), 15f), res.TextPrimary, DrawTextOptions.Clip);
        ctx.DrawText(pctText, res.SmallRightFont, new Rect(x + Padding + innerW - pctW, cursorY, pctW, 15f), res.TextSecondary, DrawTextOptions.Clip);

        cursorY += 20f;

        // --- Row 3: Clean Health Bar (no overlaid text, only fill + capture threshold line) ---
        float barH = 10f;
        var trackRect = new RoundedRectangle(new RectangleF(x + Padding, cursorY, innerW, barH), 3.5f, 3.5f);
        ctx.FillRoundedRectangle(trackRect, res.TrackBg);

        if (ratio > 0.001f)
        {
            float fillW = Math.Max(4f, innerW * ratio);
            ID2D1SolidColorBrush hpBrush = ratio <= 0.25f
                ? res.HealthRed
                : ratio <= 0.55f
                    ? res.HealthYellow
                    : res.HealthGreen;

            ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(x + Padding, cursorY, fillW, barH), 3.5f, 3.5f), hpBrush);
        }

        if (options.ShowCaptureThreshold && m.CaptureThreshold > 0.01f && m.CaptureThreshold < 0.99f)
        {
            float markerX = x + Padding + (innerW * m.CaptureThreshold);
            ctx.DrawLine(
                new Vector2(markerX, cursorY - 1.5f),
                new Vector2(markerX, cursorY + barH + 1.5f),
                res.CaptureMarker,
                2f
            );
        }

        cursorY += barH + 8f;

        // Smooth breathing pulse phase [0..1] shared across any "almost ready" pills in this frame (zero allocations)
        float pulse = 0.5f + (0.5f * MathF.Sin((float)((Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency) * 6.5)));
        bool drewAilmentsBlock = false;

        // --- Block 1: Status Ailments & Accumulated Mechanics (sticky positions + pulsing glow when almost ready) ---
        if (options.ShowAilments && m.Ailments.Count > 0)
        {
            float blockH = MeasureAilmentsBlockHeight(m.Ailments.Count, pillCols);
            float blockX = x + Padding;
            var blockRect = new RoundedRectangle(new RectangleF(blockX, cursorY, innerW, blockH), 5f, 5f);
            ctx.FillRoundedRectangle(blockRect, res.SubBlockBg);
            ctx.DrawRoundedRectangle(blockRect, res.SubBlockBorder, 0.9f);

            float innerBlockX = blockX + BlockPadX;
            float innerBlockW = innerW - (BlockPadX * 2f);
            float innerY = cursorY + BlockPadTop;

            ctx.DrawText(
                loc.UiText("AILMENTS_HEADER").ToUpperInvariant(),
                res.SmallFont,
                new Rect(innerBlockX, innerY - 1f, innerBlockW, 14f),
                res.TextMuted,
                DrawTextOptions.Clip
            );
            innerY += BlockHeaderHeight;

            float pillGap = 5f;
            float pillW = (innerBlockW - (pillGap * (pillCols - 1))) / pillCols;
            float pillH = 19f;

            for (int i = 0; i < m.Ailments.Count; i++)
            {
                AilmentSnapshot ail = m.Ailments[i];
                int col = i % pillCols;
                int row = i / pillCols;
                float px = innerBlockX + (col * (pillW + pillGap));
                float py = innerY + (row * PillRowHeight);

                var pillRect = new RoundedRectangle(new RectangleF(px, py, pillW, pillH), 4f, 4f);
                ctx.FillRoundedRectangle(pillRect, ail.IsActive ? res.DesignHeaderBg : res.TrackBg);

                bool hasBuildup = ail.MaxBuildUp > 0.1f && ail.BuildUp > 0.1f;
                bool isAlmostReady = options.EnableAlmostReadyPulse && ail.IsAlmostReady;
                bool isDurationWarn = ail.IsDurationDepleted;
                bool isVeryShortDuration = isDurationWarn && ail.LastActiveDuration <= 2.8f;
                bool isRealCap = !ail.IsDurationDecayControl && ail.IsAtResistanceCap;

                // Optional mini progress fill inside pill when AilmentStyle == BarAndText
                if (options.AilmentStyle == AilmentDisplayStyle.BarAndText && !isAlmostReady && (ail.IsActive || hasBuildup))
                {
                    float barFillW = Math.Max(4f, (pillW - 2f) * Math.Clamp(ail.Ratio, 0f, 1f));
                    ID2D1SolidColorBrush fillBrush = ail.IsActive ? res.AilmentActive : res.AilmentBuildup;
                    float prevOp = fillBrush.Opacity;
                    fillBrush.Opacity = 0.22f;
                    ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(px + 1f, py + 1f, barFillW, pillH - 2f), 3.5f, 3.5f), fillBrush);
                    fillBrush.Opacity = prevOp;
                }

                if (isAlmostReady)
                {
                    // Visual pulsing glow fill + bottom progress accent bar alerting "about to trigger!"
                    res.AlmostReadyFill.Opacity = 0.12f + (pulse * 0.24f);
                    ctx.FillRoundedRectangle(pillRect, res.AlmostReadyFill);

                    float progW = Math.Max(6f, (pillW - 4f) * Math.Clamp(ail.Ratio, 0.2f, 1f));
                    res.AlmostReadyBorder.Opacity = 0.70f + (pulse * 0.30f);
                    ctx.FillRoundedRectangle(
                        new RoundedRectangle(new RectangleF(px + 2f, py + pillH - 2.6f, progW, 2.2f), 1.1f, 1.1f),
                        res.AlmostReadyBorder
                    );

                    res.AlmostReadyBorder.Opacity = 0.55f + (pulse * 0.45f);
                    ctx.DrawRoundedRectangle(pillRect, res.AlmostReadyBorder, 1.2f + (pulse * 0.85f));
                    res.AlmostReadyBorder.Opacity = 1.0f;
                }
                else
                {
                    ID2D1SolidColorBrush borderBrush = ail.IsActive
                        ? res.AilmentActive
                        : isVeryShortDuration
                            ? res.EnrageAccent
                            : (isDurationWarn || isRealCap)
                                ? res.HealthYellow
                                : (hasBuildup || ail.Counter > 0)
                                    ? res.AilmentBuildup
                                    : res.PanelBorder;
                    ctx.DrawRoundedRectangle(pillRect, borderBrush, (ail.IsActive || isDurationWarn || isRealCap) ? 1.25f : 0.9f);
                }

                string countSuffix = ail.Counter > 0 ? $" (x{ail.Counter})" : string.Empty;
                string countOnly = $"x{ail.Counter}";
                string rightVal = FormatAilmentValue(ail, options.AilmentStyle, loc, hasBuildup, isDurationWarn, isRealCap, countSuffix, countOnly);

                ID2D1SolidColorBrush labelBrush = ail.IsActive
                    ? res.AilmentActive
                    : isAlmostReady
                        ? res.TextPrimary
                        : ((hasBuildup || ail.Counter > 0) ? res.TextPrimary : res.TextMuted);

                ID2D1SolidColorBrush valueBrush = ail.IsActive
                    ? res.AilmentActive
                    : isAlmostReady
                        ? res.AlmostReadyBorder
                        : isVeryShortDuration
                            ? res.EnrageAccent
                            : (isDurationWarn || isRealCap)
                                ? res.HealthYellow
                                : ((hasBuildup || ail.Counter > 0) ? res.TextPrimary : res.TextSecondary);

                float iconOffset = 0f;
                if (options.ShowAilmentIcons && res.Icons.DrawAilment(ctx, ail.Id, px + 3.5f, py + 3f, 13f))
                    iconOffset = 15f;

                float availTextW = Math.Max(34f, pillW - 8f - iconOffset);
                float valW = Math.Clamp((rightVal.Length * 5.9f) + 6f, 26f, availTextW * 0.58f);
                ctx.DrawText(
                    ail.DisplayName,
                    res.SmallFont,
                    new Rect(px + 4.5f + iconOffset, py, Math.Max(22f, availTextW - valW - 2f), pillH),
                    labelBrush,
                    DrawTextOptions.Clip
                );
                ctx.DrawText(
                    rightVal,
                    res.SmallRightFont,
                    new Rect(px + pillW - valW - 4f, py, valW, pillH),
                    valueBrush,
                    DrawTextOptions.Clip
                );
            }

            cursorY += blockH;
            drewAilmentsBlock = true;
        }

        // --- Block 2: Dedicated Parts Block directly BELOW Status Ailments & Buildups ---
        if (options.ShowParts && m.Parts.Count > 0)
        {
            (int severableCount, int breakableCount) = CountPartsByType(m.Parts, options);
            float partsBlockH = MeasurePartsBlockHeight(severableCount, breakableCount, pillCols, options);

            if (partsBlockH > 0f)
            {
                if (drewAilmentsBlock)
                    cursorY += BlockGap;

                float blockX = x + Padding;
                var blockRect = new RoundedRectangle(new RectangleF(blockX, cursorY, innerW, partsBlockH), 5f, 5f);
                ctx.FillRoundedRectangle(blockRect, res.SubBlockBg);
                ctx.DrawRoundedRectangle(blockRect, res.SubBlockBorder, 0.9f);

                float innerBlockX = blockX + BlockPadX;
                float innerBlockW = innerW - (BlockPadX * 2f);
                float innerY = cursorY + BlockPadTop;

                // 1. Severable parts (Bar+HP, Bar+%, or compact Pill %)
                if (severableCount > 0)
                {
                    ctx.DrawText(loc.UiText("SEVERABLE_HEADER").ToUpperInvariant(), res.SmallFont, new Rect(innerBlockX, innerY - 1f, innerBlockW, 14f), res.TextMuted, DrawTextOptions.Clip);
                    innerY += BlockHeaderHeight;

                    if (options.SeverableStyle == SeverableDisplayStyle.PillPercentage)
                    {
                        float pillGap = 5f;
                        float pillW = (innerBlockW - (pillGap * (pillCols - 1))) / pillCols;
                        float pillH = 19f;

                        int sevIdx = 0;
                        for (int i = 0; i < m.Parts.Count; i++)
                        {
                            PartSnapshot part = m.Parts[i];
                            if (part.Type != PartType.Severable || (part.IsFullyBroken && options.HideBrokenParts))
                                continue;

                            int col = sevIdx % pillCols;
                            int row = sevIdx / pillCols;
                            float px = innerBlockX + (col * (pillW + pillGap));
                            float py = innerY + (row * PillRowHeight);
                            string valText = part.IsFullyBroken ? loc.UiText("PART_SEVERED_SHORT") : $"{(part.Ratio * 100f).ToString("0", Inv)}%";
                            DrawPartPill(ctx, res, px, py, pillW, pillH, part.DisplayName, valText, part.Ratio, part.IsFullyBroken, res.PartSeverable, withBar: false);
                            sevIdx++;
                        }

                        int sevRows = (severableCount + pillCols - 1) / pillCols;
                        innerY += sevRows * PillRowHeight;
                    }
                    else
                    {
                        for (int i = 0; i < m.Parts.Count; i++)
                        {
                            PartSnapshot part = m.Parts[i];
                            if (part.Type != PartType.Severable || (part.IsFullyBroken && options.HideBrokenParts))
                                continue;

                            string rightText = part.IsFullyBroken
                                ? loc.UiText("PART_SEVERED_BADGE")
                                : options.SeverableStyle == SeverableDisplayStyle.BarPercentage
                                    ? $"{(part.Ratio * 100f).ToString(pctFmt, Inv)}%"
                                    : $"{part.Current.ToString(numFmt, Inv)} / {part.Max.ToString(numFmt, Inv)} ({(part.Ratio * 100f).ToString(pctFmt, Inv)}%)";
                            DrawPartProgressBar(ctx, res, innerBlockX, innerY, innerBlockW, part.DisplayName, rightText, part.IsFullyBroken ? 0f : part.Ratio, part.IsFullyBroken ? res.TextMuted : res.PartSeverable, part.IsFullyBroken);
                            innerY += 27f;
                        }
                    }

                    if (breakableCount > 0)
                        innerY += 4f;
                }

                // 2. Breakable parts (Pill %, Pill Bar+%, Pill Values, or Full Bar)
                if (breakableCount > 0)
                {
                    string brkHeaderKey = options.BreakableVisibility switch
                    {
                        BreakableVisibilityMode.BelowHalf => "BREAKABLE_HEADER_HALF",
                        BreakableVisibilityMode.OnFirstDamage => "BREAKABLE_HEADER_DAMAGED",
                        BreakableVisibilityMode.AlwaysShow => "BREAKABLE_HEADER_ALL",
                        _ => "BREAKABLE_HEADER"
                    };
                    ctx.DrawText(loc.UiText(brkHeaderKey).ToUpperInvariant(), res.SmallFont, new Rect(innerBlockX, innerY - 1f, innerBlockW, 14f), res.TextMuted, DrawTextOptions.Clip);
                    innerY += BlockHeaderHeight;

                    if (options.BreakableStyle == BreakableDisplayStyle.FullBar)
                    {
                        for (int i = 0; i < m.Parts.Count; i++)
                        {
                            PartSnapshot part = m.Parts[i];
                            if (part.Type != PartType.Breakable || (part.IsFullyBroken && options.HideBrokenParts))
                                continue;

                            string rightText = part.IsFullyBroken
                                ? loc.UiText("PART_BROKEN_BADGE")
                                : $"{part.Current.ToString(numFmt, Inv)} / {part.Max.ToString(numFmt, Inv)} ({(part.Ratio * 100f).ToString(pctFmt, Inv)}%)";
                            DrawPartProgressBar(ctx, res, innerBlockX, innerY, innerBlockW, part.DisplayName, rightText, part.IsFullyBroken ? 0f : part.Ratio, part.IsFullyBroken ? res.TextMuted : res.PartBreakable, part.IsFullyBroken);
                            innerY += 27f;
                        }
                    }
                    else
                    {
                        float pillGap = 5f;
                        float pillW = (innerBlockW - (pillGap * (pillCols - 1))) / pillCols;
                        float pillH = 19f;
                        bool withBar = options.BreakableStyle == BreakableDisplayStyle.PillBarAndPct;

                        int brkIdx = 0;
                        for (int i = 0; i < m.Parts.Count; i++)
                        {
                            PartSnapshot part = m.Parts[i];
                            if (part.Type != PartType.Breakable || (part.IsFullyBroken && options.HideBrokenParts))
                                continue;

                            int col = brkIdx % pillCols;
                            int row = brkIdx / pillCols;
                            float px = innerBlockX + (col * (pillW + pillGap));
                            float py = innerY + (row * PillRowHeight);

                            string valText = part.IsFullyBroken
                                ? loc.UiText("PART_BROKEN_SHORT")
                                : options.BreakableStyle == BreakableDisplayStyle.PillValues
                                    ? $"{part.Current.ToString("#,##0", Inv)}/{part.Max.ToString("#,##0", Inv)}"
                                    : $"{(part.Ratio * 100f).ToString("0", Inv)}%";

                            DrawPartPill(ctx, res, px, py, pillW, pillH, part.DisplayName, valText, part.Ratio, part.IsFullyBroken, res.PartBreakable, withBar);
                            brkIdx++;
                        }
                    }
                }
            }
        }
    }

    private static void DrawPartPill(
        ID2D1DeviceContext ctx,
        RenderResources res,
        float px,
        float py,
        float pillW,
        float pillH,
        string label,
        string valText,
        float ratio,
        bool isBroken,
        ID2D1SolidColorBrush accentBrush,
        bool withBar)
    {
        var pillRect = new RoundedRectangle(new RectangleF(px, py, pillW, pillH), 4f, 4f);
        ctx.FillRoundedRectangle(pillRect, res.TrackBg);

        if (withBar && !isBroken && ratio > 0.005f)
        {
            float fillW = Math.Max(4f, (pillW - 2f) * Math.Clamp(ratio, 0f, 1f));
            float prevOp = accentBrush.Opacity;
            accentBrush.Opacity = 0.24f;
            ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(px + 1f, py + 1f, fillW, pillH - 2f), 3.5f, 3.5f), accentBrush);
            accentBrush.Opacity = prevOp;
        }

        ctx.DrawRoundedRectangle(pillRect, isBroken ? res.PanelBorder : accentBrush, isBroken ? 0.85f : 1.1f);

        float valW = Math.Clamp((valText.Length * 5.9f) + 6f, 26f, pillW * 0.56f);
        ctx.DrawText(label, res.SmallFont, new Rect(px + 5f, py, Math.Max(20f, pillW - valW - 9f), pillH), isBroken ? res.TextMuted : res.TextPrimary, DrawTextOptions.Clip);
        ctx.DrawText(valText, res.SmallRightFont, new Rect(px + pillW - valW - 4f, py, valW, pillH), isBroken ? res.TextMuted : accentBrush, DrawTextOptions.Clip);
    }

    private static void DrawPartProgressBar(
        ID2D1DeviceContext ctx,
        RenderResources res,
        float x,
        float y,
        float width,
        string label,
        string rightText,
        float ratio,
        ID2D1SolidColorBrush fillBrush,
        bool isBroken)
    {
        ctx.DrawText(label, res.SmallFont, new Rect(x, y, width * 0.48f, 14f), isBroken ? res.TextMuted : res.TextPrimary, DrawTextOptions.Clip);
        ctx.DrawText(rightText, res.SmallRightFont, new Rect(x + (width * 0.48f), y, width * 0.52f, 14f), isBroken ? res.TextMuted : res.TextSecondary, DrawTextOptions.Clip);

        float barY = y + 16f;
        float barH = 7f;
        ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(x, barY, width, barH), 3.5f, 3.5f), res.TrackBg);

        if (!isBroken && ratio > 0.005f)
        {
            float fillW = Math.Max(4f, width * Math.Clamp(ratio, 0f, 1f));
            ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(x, barY, fillW, barH), 3.5f, 3.5f), fillBrush);
        }
    }

    private static string FormatAilmentValue(
        AilmentSnapshot ail,
        AilmentDisplayStyle style,
        LiteLocalizationRepository loc,
        bool hasBuildup,
        bool isDurationWarn,
        bool isRealCap,
        string countSuffix,
        string countOnly)
    {
        if (ail.IsActive)
        {
            return ail.Timer > 0.5f
                ? $"{ail.Timer.ToString("0", Inv)}s{countSuffix}"
                : (ail.Counter > 0 ? countOnly : "100%");
        }

        if (ail.IsDurationDecayControl && !hasBuildup && ail.Counter > 0)
        {
            string bang = isDurationWarn ? "!" : string.Empty;
            return ail.LastActiveDuration > 0.5f
                ? $"x{ail.Counter}{bang} ({ail.LastActiveDuration.ToString("0", Inv)}s)"
                : $"x{ail.Counter}{bang}";
        }

        if (style == AilmentDisplayStyle.NumericValues)
        {
            if (ail.MaxBuildUp > 0.5f)
                return $"{ail.BuildUp.ToString("#,##0", Inv)}/{ail.MaxBuildUp.ToString("#,##0", Inv)}{countSuffix}";
            return ail.Counter > 0 ? countOnly : "0";
        }

        bool useHitCount = (style is AilmentDisplayStyle.Smart or AilmentDisplayStyle.BarAndText) && ail.IsHitCountMechanic;
        if (useHitCount)
        {
            int hitsLeft = ail.EstimatedHitsRemaining;
            if (hitsLeft > 0)
            {
                string prefix = (ail.IsEstimatedHitCount || ail.Id == "AILMENT_POWERCLASH") ? "~" : string.Empty;
                string hitText = hitsLeft == 1
                    ? $"{prefix}{loc.UiText("HIT_LEFT_ONE")}"
                    : $"{prefix}{string.Format(Inv, loc.UiText("HITS_LEFT_FMT"), hitsLeft)}";
                return $"{hitText}{countSuffix}";
            }
        }

        float pct = ail.MaxBuildUp > 0.5f ? Math.Clamp((ail.BuildUp / ail.MaxBuildUp) * 100f, 0f, 100f) : 0f;
        string capSuffix = isRealCap && ail.Counter > 0 ? $" (x{ail.Counter}·MAX)" : countSuffix;
        if (hasBuildup)
            return $"{pct.ToString("0", Inv)}%{capSuffix}";
        if (ail.Counter > 0)
            return isRealCap ? $"x{ail.Counter} (MAX)" : countOnly;
        return "0%";
    }

    /// <summary>
    /// Builds a live-accurate preview monster rendered through the exact same DrawMonsterCard pipeline
    /// so Design Mode without the game open always matches the latest UI and reflects enabled ailments live!
    /// </summary>
    internal static MonsterSnapshot CreatePreviewMonster(LiteLocalizationRepository? loc, MonsterWidgetOptions? options = null)
    {
        bool es = loc?.IsSpanish ?? true;
        string LocalizePart(string id, string esFallback, string enFallback) =>
            loc is not null ? loc.LocalizePart(id) : (es ? esFallback : enFallback);
        string LocalizeAilment(string id, string esFallback, string enFallback) =>
            loc is not null ? loc.LocalizeAilment(id) : (es ? esFallback : enFallback);

        PartSnapshot[] allSampleParts =
        [
            new("PART_TAIL", LocalizePart("PART_TAIL", "Cola", "Tail"), 820f, 1800f, 0, 1, false, PartType.Severable, 0),
            new("PART_L_FORELEG", LocalizePart("PART_L_FORELEG", "Pata del. Izq.", "L. Foreleg"), 288f, 1200f, 0, 1, false, PartType.Breakable, 0),
            new("PART_R_FORELEG", LocalizePart("PART_R_FORELEG", "Pata del. Der.", "R. Foreleg"), 142f, 950f, 0, 1, false, PartType.Breakable, 0),
            new("PART_HEAD", LocalizePart("PART_HEAD", "Cabeza", "Head"), 260f, 1400f, 0, 1, false, PartType.Breakable, 0),
            new("PART_L_WING", LocalizePart("PART_L_WING", "Ala Izq.", "L. Wing"), 740f, 1200f, 0, 1, false, PartType.Breakable, 0),
            new("PART_BACK", LocalizePart("PART_BACK", "Espalda", "Back"), 1100f, 1100f, 0, 1, false, PartType.Breakable, 0),
            new("PART_HORN", LocalizePart("PART_HORN", "Cuernos", "Horns"), 0f, 900f, 1, 1, true, PartType.Breakable, 0)
        ];

        var parts = new List<PartSnapshot>(allSampleParts.Length);
        foreach (PartSnapshot sp in allSampleParts)
        {
            if (options is not null)
            {
                if (sp.IsFullyBroken && options.HideBrokenParts)
                    continue;

                if (sp.Type == PartType.Severable)
                {
                    if (!options.ShowSeverableParts) continue;
                    bool vis = sp.IsFullyBroken || options.SeverableVisibility switch
                    {
                        SeverableVisibilityMode.OnFirstDamage => sp.Ratio < 0.999f,
                        SeverableVisibilityMode.BelowHalf => sp.Ratio <= 0.502f,
                        SeverableVisibilityMode.BelowOneThird => sp.Ratio <= (1f / 3f) + 0.002f,
                        _ => true
                    };
                    if (!vis) continue;
                }
                else
                {
                    if (!options.ShowBreakableParts) continue;
                    bool vis = sp.IsFullyBroken || options.BreakableVisibility switch
                    {
                        BreakableVisibilityMode.BelowHalf => sp.Ratio <= 0.502f,
                        BreakableVisibilityMode.OnFirstDamage => sp.Ratio < 0.999f,
                        BreakableVisibilityMode.AlwaysShow => true,
                        _ => sp.Ratio <= (1f / 3f) + 0.002f
                    };
                    if (!vis) continue;
                }
            }
            else if (sp.IsFullyBroken || (sp.Type == PartType.Breakable && sp.Ratio > 0.34f))
            {
                continue;
            }

            parts.Add(sp);
        }

        AilmentSnapshot[] allSampleAilments =
        [
            new("AILMENT_OFFSET", LocalizeAilment("AILMENT_OFFSET", "Parry", "Parry (Offset)"),
                200f, 301f, 0f, 0f, 2, false, 0, LastHitDelta: 100f),
            new("AILMENT_POWERCLASH", LocalizeAilment("AILMENT_POWERCLASH", "Choque", "Power Clash"),
                550f, 600f, 0f, 0f, 1, false, 0, LastHitDelta: 50f),
            new("AILMENT_FLASH", LocalizeAilment("AILMENT_FLASH", "Flash", "Flash"),
                0f, 200f, 0f, 8f, 2, false, 0, LastActiveDuration: 6f, InitialActiveDuration: 12f),
            new("AILMENT_PARALYSIS", LocalizeAilment("AILMENT_PARALYSIS", "Parálisis", "Paralysis"),
                0f, 400f, 9f, 14f, 1, true, 0),
            new("AILMENT_MOUNT", LocalizeAilment("AILMENT_MOUNT", "Montar", "Mount"),
                210f, 420f, 0f, 15f, 0, false, 0, LastHitDelta: 105f),
            new("AILMENT_STUN", LocalizeAilment("AILMENT_STUN", "Aturdir", "Stun"),
                190f, 320f, 0f, 10f, 1, false, 0),
            new("AILMENT_POISON", LocalizeAilment("AILMENT_POISON", "Veneno", "Poison"),
                0f, 300f, 0f, 20f, 0, false, 0),
            new("AILMENT_SLEEP", LocalizeAilment("AILMENT_SLEEP", "Sueño", "Sleep"),
                0f, 320f, 0f, 25f, 0, false, 0)
        ];

        var ailments = new List<AilmentSnapshot>(8);
        AilmentVisibilityMode visMode = options?.AilmentVisibility ?? AilmentVisibilityMode.StickyOnceTriggered;
        foreach (AilmentSnapshot sample in allSampleAilments)
        {
            if (options is not null && !options.IsAilmentEnabled(sample.Id))
                continue;

            bool keep = visMode switch
            {
                AilmentVisibilityMode.AlwaysShow => true,
                AilmentVisibilityMode.OnlyWhileActiveOrBuilding => sample.IsActive || sample.BuildUp > 0.1f,
                AilmentVisibilityMode.OnlyWhenActive => sample.IsActive,
                _ => sample.IsActive || sample.BuildUp > 0.1f || sample.Counter > 0
            };
            if (!keep)
                continue;
            ailments.Add(sample);
        }

        return new MonsterSnapshot(
            Id: 27, // Arkveld (shows official Arkveld icon in Design Mode preview!)
            Name: es ? "Arkveld Curtido (Vista previa)" : "Tempered Arkveld (Preview)",
            Health: 18525f,
            MaxHealth: 28500f,
            CaptureThreshold: 0.20f,
            IsEnraged: true,
            EnrageTimer: 14f,
            EnrageMaxTimer: 60f,
            Crown: Crown.Gold,
            IsTargeted: true,
            IsQuestTarget: true,
            Parts: parts,
            Ailments: ailments,
            Weaknesses: [Element.Dragon, Element.Thunder]
        );
    }

    internal static void DrawDesignFrame(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        float width,
        float height,
        WidgetPlacement placement,
        bool isHovered,
        string titleKey = "WIDGET_MONSTERS",
        WidgetDragMode activeResizeEdge = WidgetDragMode.None,
        bool headerAbove = true)
    {
        // Float the Design Mode drag handle OUTSIDE the widget body (above by default, or below if flush at screen top)
        // so entering/exiting Design Mode moves the actual widget by exactly 0.0 pixels!
        float headerY = headerAbove ? -DesignHeaderHeight : height;
        var headerRect = new RoundedRectangle(new RectangleF(0f, headerY, width, DesignHeaderHeight), 5f, 5f);
        ctx.FillRoundedRectangle(headerRect, res.DesignHeaderBg);
        ctx.DrawRoundedRectangle(headerRect, res.DesignBorder, 1.1f);

        float displayW = placement.Width > 1f ? MathF.Round(placement.Width) : MathF.Round(width);
        string headerText = $"{loc.UiText(titleKey)}  •  {displayW:0}px  •  {(placement.Scale * 100f).ToString("0", Inv)}%  •  α {(placement.Opacity * 100f).ToString("0", Inv)}%";
        ctx.DrawText(headerText, res.SmallFont, new Rect(8f, headerY, width - 16f, DesignHeaderHeight), res.TextPrimary, DrawTextOptions.Clip);

        var outline = new RoundedRectangle(new RectangleF(0f, 0f, width, height), 7f, 7f);
        ctx.DrawRoundedRectangle(outline, res.DesignBorder, isHovered ? 2.2f : 1.4f);

        // Left & Right horizontal stretch grip handles vertically centered on the widget body
        float gripH = Math.Clamp(height * 0.26f, 18f, 34f);
        float gripY = (height - gripH) * 0.5f;
        float gripW = 4f;

        bool leftActive = activeResizeEdge == WidgetDragMode.ResizeLeft;
        bool rightActive = activeResizeEdge == WidgetDragMode.ResizeRight;

        ctx.FillRoundedRectangle(
            new RoundedRectangle(new RectangleF(-1.5f, gripY, gripW, gripH), 2f, 2f),
            leftActive ? res.AlmostReadyBorder : res.DesignBorder);

        ctx.FillRoundedRectangle(
            new RoundedRectangle(new RectangleF(width - gripW + 1.5f, gripY, gripW, gripH), 2f, 2f),
            rightActive ? res.AlmostReadyBorder : res.DesignBorder);
    }
}
