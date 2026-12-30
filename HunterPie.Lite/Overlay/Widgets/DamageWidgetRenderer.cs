using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Sync;
using System.Drawing;
using System.Globalization;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace HunterPie.Lite.Overlay.Widgets;

/// <summary>
/// Renders HunterPie-style party Damage / DPS meter with a clean 2-line per-player layout
/// and invariant thousands comma (,) + decimal point (.) formatting so numbers are always crystal clear.
/// </summary>
public static class DamageWidgetRenderer
{
    private const float Padding = 10f;
    private const float HeaderHeight = 30f;
    private const float RowHeight = 46f;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static float ResolvePanelWidth(WidgetPlacement? placement)
    {
        if (placement is null || placement.Width <= 1f)
            return WidgetPlacement.DefaultDamageWidth;

        return Math.Clamp(MathF.Round(placement.Width), WidgetPlacement.MinDamageWidth, WidgetPlacement.MaxDamageWidth);
    }

    public static (float width, float height) Measure(
        DamageSnapshot damage,
        DamageWidgetOptions options,
        WidgetPlacement? placement,
        bool designMode)
    {
        float panelWidth = ResolvePanelWidth(placement);

        if (damage.Members.Count == 0 || (options.ShowOnlyDuringCombat && damage.TotalDamage <= 0))
        {
            if (!designMode)
                return (0f, 0f);

            // Body size only (Design header floats outside so toggling Design Mode NEVER shifts position!)
            return (panelWidth, HeaderHeight + 8f + (RowHeight * 2f) + Padding);
        }

        int rows = Math.Min(damage.Members.Count, 8);
        float contentH = HeaderHeight + 8f + (rows * RowHeight) + Padding;
        return (panelWidth, contentH);
    }

    public static void Draw(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        DamageSnapshot damage,
        DamageWidgetOptions options,
        WidgetPlacement placement,
        bool designMode,
        bool isHovered,
        WidgetDragMode activeResizeEdge = WidgetDragMode.None,
        bool designHeaderAbove = true,
        bool showDecimals = true,
        SyncStatusSnapshot? syncStatus = null)
    {
        (float width, float height) = Measure(damage, options, placement, designMode);
        if (width <= 0f || height <= 0f)
            return;

        var panelRect = new RoundedRectangle(new RectangleF(0f, 0f, width, height), 7f, 7f);
        ctx.FillRoundedRectangle(panelRect, res.PanelBg);
        ctx.DrawRoundedRectangle(panelRect, res.PanelBorder, 1f);

        // When in Design Mode without live combat data, render a realistic up-to-date preview header + rows
        DamageSnapshot displayDamage = (designMode && damage.Members.Count == 0)
            ? CreatePreviewDamage(loc)
            : damage;

        // --- Header bar: Total damage + fight timer (+ quest deaths if in quest) ---
        var hdrRect = new RoundedRectangle(new RectangleF(1f, 1f, width - 2f, HeaderHeight - 1f), 6f, 6f);
        ctx.FillRoundedRectangle(hdrRect, res.HeaderBg);

        TimeSpan elapsed = TimeSpan.FromSeconds(Math.Max(0f, displayDamage.ElapsedSeconds));
        string timerStr = elapsed.TotalHours >= 1.0
            ? $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";

        bool isLastLife = displayDamage.QuestMaxDeaths > 0 && (displayDamage.QuestMaxDeaths - displayDamage.QuestDeaths) <= 1;
        string rightHeader = displayDamage.QuestMaxDeaths > 0
            ? $"{timerStr}  •  ☠ {displayDamage.QuestDeaths}/{displayDamage.QuestMaxDeaths}"
            : timerStr;

        float rightHeaderW = 126f;
        float syncBadgeUsed = 0f;
        if (syncStatus is { State: SyncConnectionState.Hosting or SyncConnectionState.ConnectedAsClient or SyncConnectionState.FallbackLocal or SyncConnectionState.Reconnecting } st)
        {
            (string stText, ID2D1SolidColorBrush stBg) = st.State switch
            {
                SyncConnectionState.Hosting => ("HOST", res.HealthGreen),
                SyncConnectionState.ConnectedAsClient => ("SYNC", res.CaptureMarker),
                _ => ("LOCAL", res.HealthYellow)
            };
            float bw = 38f;
            float bx = width - rightHeaderW - Padding - bw - 4f;
            var stRect = new RoundedRectangle(new RectangleF(bx, 7f, bw, 16f), 4f, 4f);
            ctx.FillRoundedRectangle(stRect, stBg);
            ctx.DrawText(stText, res.BadgeFont, new Rect(bx, 7f, bw, 16f), res.TrackBg, DrawTextOptions.Clip);
            syncBadgeUsed = bw + 6f;
        }

        ctx.DrawText(
            $"{loc.UiText("TOTAL_DAMAGE")}: {displayDamage.TotalDamage.ToString("#,##0", Inv)}",
            res.SubtitleFont,
            new Rect(Padding, 0f, Math.Max(60f, width - rightHeaderW - Padding - 6f - syncBadgeUsed), HeaderHeight),
            res.TextPrimary,
            DrawTextOptions.Clip
        );
        ctx.DrawText(
            rightHeader,
            res.BodyRightFont,
            new Rect(width - rightHeaderW - Padding, 0f, rightHeaderW, HeaderHeight),
            isLastLife ? res.HealthRed : res.TextSecondary,
            DrawTextOptions.Clip
        );

        float cursorY = HeaderHeight + 6f;

        int maxDamage = 1;
        for (int i = 0; i < displayDamage.Members.Count; i++)
        {
            if (displayDamage.Members[i].Damage > maxDamage)
                maxDamage = displayDamage.Members[i].Damage;
        }

        int rows = Math.Min(displayDamage.Members.Count, 8);
        for (int i = 0; i < rows; i++)
        {
            PartyMemberSnapshot member = displayDamage.Members[i];
            DrawMemberRow(ctx, res, loc, member, options, maxDamage, cursorY + (i * RowHeight), width, showDecimals);
        }

        if (designMode)
        {
            MonsterWidgetRenderer.DrawDesignFrame(ctx, res, loc, width, height, placement, isHovered, "WIDGET_DAMAGE", activeResizeEdge, designHeaderAbove);
        }
    }

    private static DamageSnapshot CreatePreviewDamage(LiteLocalizationRepository loc)
    {
        var sample1 = new PartyMemberSnapshot(
            loc.IsSpanish ? "Cazador 1" : "Hunter 1",
            Core.Game.Enums.Weapon.Longsword,
            loc.LocalizeWeapon(Core.Game.Enums.Weapon.Longsword),
            42650, 131.6f, 0.58f, 0, true, false, HunterRank: 142, Affinity: 65,
            Platform: Core.Game.Enums.PlayerPlatform.Steam);
        var sample2 = new PartyMemberSnapshot(
            loc.IsSpanish ? "Cazador 2" : "Hunter 2",
            Core.Game.Enums.Weapon.Bow,
            loc.LocalizeWeapon(Core.Game.Enums.Weapon.Bow),
            30890, 95.3f, 0.42f, 1, false, false, HunterRank: 87, Affinity: 35,
            Platform: Core.Game.Enums.PlayerPlatform.PlayStation);
        return new DamageSnapshot(73540, 324f, 0, 3, [sample1, sample2]);
    }

    internal static string GetPlatformLabel(Core.Game.Enums.PlayerPlatform platform) => platform switch
    {
        Core.Game.Enums.PlayerPlatform.Steam => "PC",
        Core.Game.Enums.PlayerPlatform.PlayStation => "PS5",
        Core.Game.Enums.PlayerPlatform.Xbox => "XBOX",
        _ => string.Empty
    };

    private static ID2D1SolidColorBrush GetPlatformBrush(RenderResources res, Core.Game.Enums.PlayerPlatform platform) => platform switch
    {
        Core.Game.Enums.PlayerPlatform.Steam => res.PlatformSteam,
        Core.Game.Enums.PlayerPlatform.PlayStation => res.PlatformPlayStation,
        Core.Game.Enums.PlayerPlatform.Xbox => res.PlatformXbox,
        _ => res.TextSecondary
    };

    private static void DrawMemberRow(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        PartyMemberSnapshot member,
        DamageWidgetOptions options,
        int maxDamage,
        float y,
        float panelWidth,
        bool showDecimals)
    {
        float innerW = panelWidth - (Padding * 2f);

        if (member.IsMyself)
        {
            ctx.FillRoundedRectangle(
                new RoundedRectangle(new RectangleF(Padding - 4f, y, innerW + 8f, RowHeight - 4f), 4f, 4f),
                res.LocalPlayerHighlight
            );
        }

        int brushIdx = member.IsNpc
            ? res.PlayerSlotBrushes.Length - 1
            : Math.Clamp(member.Slot, 0, res.PlayerSlotBrushes.Length - 2);
        ID2D1SolidColorBrush slotBrush = res.PlayerSlotBrushes[brushIdx];

        // --- Official HunterPie Weapon Vector Icon on the left of Lines 1-2 ---
        float iconColW = 0f;
        if (options.ShowWeaponIcon && res.Icons.DrawWeapon(ctx, member.Weapon, Padding, y + 4f, 24f))
            iconColW = 28f;

        float textX = Padding + iconColW;
        float textW = innerW - iconColW;

        // --- Line 1: [Platform] Player Name [+ Weapon] (left) | [RC/HR Pill] | Contribution % (right, fixed non-overlapping columns) ---
        float pctColW = options.ShowPercentage ? 58f : 0f;
        bool showHr = options.ShowHunterRank && !member.IsNpc && member.HunterRank > 0;
        float hrColW = showHr ? 48f : 0f;
        float reservedRight = pctColW + (pctColW > 0f && hrColW > 0f ? 4f : 0f) + hrColW;

        bool showPlatform = options.PlatformDisplay != PlatformDisplayMode.Hidden
            && !member.IsNpc
            && member.Platform != Core.Game.Enums.PlayerPlatform.Unknown;
        float platformColW = 0f;
        if (showPlatform)
        {
            ID2D1SolidColorBrush platBrush = GetPlatformBrush(res, member.Platform);
            string platLabel = GetPlatformLabel(member.Platform);
            switch (options.PlatformDisplay)
            {
                case PlatformDisplayMode.Icon:
                    if (res.Icons.DrawPlatform(ctx, member.Platform, textX, y + 2.2f, 13.5f))
                        platformColW = 18f;
                    break;

                case PlatformDisplayMode.Label:
                    var lblRect = new RoundedRectangle(new RectangleF(textX, y + 1.5f, 34f, 15f), 3.5f, 3.5f);
                    ctx.FillRoundedRectangle(lblRect, res.TrackBg);
                    ctx.DrawRoundedRectangle(lblRect, platBrush, 0.8f);
                    ctx.DrawText(
                        platLabel,
                        res.BadgeFont,
                        new Rect(textX, y + 1.5f, 34f, 15f),
                        platBrush,
                        DrawTextOptions.Clip
                    );
                    platformColW = 39f;
                    break;

                case PlatformDisplayMode.IconAndLabel:
                    var bothRect = new RoundedRectangle(new RectangleF(textX, y + 1.5f, 48f, 15f), 3.5f, 3.5f);
                    ctx.FillRoundedRectangle(bothRect, res.TrackBg);
                    ctx.DrawRoundedRectangle(bothRect, platBrush, 0.8f);
                    res.Icons.DrawPlatform(ctx, member.Platform, textX + 3f, y + 3.5f, 11f);
                    ctx.DrawText(
                        platLabel,
                        res.BadgeFont,
                        new Rect(textX + 14.5f, y + 1.5f, 32f, 15f),
                        platBrush,
                        DrawTextOptions.Clip
                    );
                    platformColW = 53f;
                    break;
            }
        }

        float nameX = textX + platformColW;
        float nameColW = Math.Max(36f, textW - platformColW - reservedRight - (reservedRight > 0f ? 6f : 0f));

        string nameLabel = options.ShowWeapon
            ? $"{member.Name}  [{member.WeaponName}]"
            : member.Name;

        ctx.DrawText(
            nameLabel,
            member.IsMyself ? res.SubtitleFont : res.BodyFont,
            new Rect(nameX, y + 1f, nameColW, 16f),
            res.TextPrimary,
            DrawTextOptions.Clip
        );

        if (showHr)
        {
            float hrX = textX + textW - pctColW - (pctColW > 0f ? 4f : 0f) - hrColW;
            var hrRect = new RoundedRectangle(new RectangleF(hrX, y + 1.5f, hrColW, 15f), 3.5f, 3.5f);
            ctx.FillRoundedRectangle(hrRect, res.TrackBg);
            ctx.DrawRoundedRectangle(hrRect, member.IsMyself ? res.DesignBorder : res.SubBlockBorder, 0.8f);
            ctx.DrawText(
                $"{loc.UiText("RANK_SHORT")} {member.HunterRank}",
                res.BadgeFont,
                new Rect(hrX, y + 1.5f, hrColW, 15f),
                member.IsMyself ? res.TextPrimary : res.TextSecondary,
                DrawTextOptions.Clip
            );
        }

        if (options.ShowPercentage)
        {
            string pctFmt = showDecimals ? "0.0" : "0";
            ctx.DrawText(
                $"{(member.Percentage * 100f).ToString(pctFmt, Inv)}%",
                res.BodyRightFont,
                new Rect(textX + textW - pctColW, y + 1f, pctColW, 16f),
                slotBrush,
                DrawTextOptions.Clip
            );
        }

        // --- Line 2: Total Damage (left) | [AF/AFF % pill] | Real DPS/s (right) ---
        bool showAff = options.ShowAffinity && !member.IsNpc && member.Affinity.HasValue;
        string dmgText = $"DMG  {member.Damage.ToString("#,##0", Inv)}";
        if (showAff)
        {
            const float affW = 56f;
            const float affH = 14f;
            float affY = y + 17f;

            if (options.ShowDps)
            {
                float sideW = Math.Max(40f, (textW - affW - 8f) * 0.5f);
                ctx.DrawText(
                    dmgText,
                    res.SmallFont,
                    new Rect(textX, affY, sideW, affH),
                    res.TextSecondary,
                    DrawTextOptions.Clip
                );

                float affX = textX + ((textW - affW) * 0.5f);
                DrawAffinityPill(ctx, res, loc, member.Affinity!.Value, affX, affY, affW, affH);

                string dpsFmt = showDecimals ? "#,##0.0" : "#,##0";
                string dpsText = $"DPS  {member.Dps.ToString(dpsFmt, Inv)}/s";
                ctx.DrawText(
                    dpsText,
                    res.SmallRightFont,
                    new Rect(textX + textW - sideW, affY, sideW, affH),
                    res.TextPrimary,
                    DrawTextOptions.Clip
                );
            }
            else
            {
                ctx.DrawText(
                    dmgText,
                    res.SmallFont,
                    new Rect(textX, affY, Math.Max(40f, textW - affW - 6f), affH),
                    res.TextSecondary,
                    DrawTextOptions.Clip
                );

                float affX = textX + textW - affW;
                DrawAffinityPill(ctx, res, loc, member.Affinity!.Value, affX, affY, affW, affH);
            }
        }
        else
        {
            float halfW = (textW - 8f) * 0.5f;
            ctx.DrawText(
                dmgText,
                res.SmallFont,
                new Rect(textX, y + 17f, halfW, 14f),
                res.TextSecondary,
                DrawTextOptions.Clip
            );

            if (options.ShowDps)
            {
                string dpsFmt = showDecimals ? "#,##0.0" : "#,##0";
                string dpsText = $"DPS  {member.Dps.ToString(dpsFmt, Inv)}/s";
                ctx.DrawText(
                    dpsText,
                    res.SmallRightFont,
                    new Rect(textX + halfW + 8f, y + 17f, halfW, 14f),
                    res.TextPrimary,
                    DrawTextOptions.Clip
                );
            }
        }

        // --- Progress Bar ---
        float barY = y + 33f;
        float barH = 6f;
        ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(Padding, barY, innerW, barH), 3f, 3f), res.TrackBg);

        float barRatio = maxDamage > 0 ? Math.Clamp((float)member.Damage / maxDamage, 0f, 1f) : 0f;
        if (barRatio > 0.005f)
        {
            float fillW = Math.Max(4f, innerW * barRatio);
            ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(Padding, barY, fillW, barH), 3f, 3f), slotBrush);
        }
    }

    private static void DrawAffinityPill(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        int affinity,
        float x,
        float y,
        float w,
        float h)
    {
        (ID2D1SolidColorBrush borderBrush, ID2D1SolidColorBrush textBrush) = affinity switch
        {
            < 0 => (res.HealthRed, res.HealthRed),
            >= 100 => (res.CrownGold, res.CrownGold),
            > 0 => (res.ArkveldViolet, res.ArkveldViolet),
            _ => (res.SubBlockBorder, res.TextSecondary)
        };

        var affRect = new RoundedRectangle(new RectangleF(x, y, w, h), 3.5f, 3.5f);
        ctx.FillRoundedRectangle(affRect, res.TrackBg);
        ctx.DrawRoundedRectangle(affRect, borderBrush, 0.8f);
        ctx.DrawText(
            $"{loc.UiText("AFFINITY_SHORT")} {affinity}%",
            res.BadgeFont,
            new Rect(x, y, w, h),
            textBrush,
            DrawTextOptions.Clip
        );
    }
}
