using HunterPie.Lite.Localization;
using HunterPie.Lite.Native;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace HunterPie.Lite.Overlay.Widgets;

/// <summary>
/// Retro 16-bit Pixel-Art "Deal With It" Pigeon ($20 bill + sunglasses) Easter Egg for Enriqu32001:
/// - Plays a crisp 6-frame Nearest-Neighbor pixel-art animation (4-frame flying wing-flap cycle + 2-frame triumphant cooing hover).
/// - Synchronizes real synthesized urban pigeon wing-flutter &amp; "prrr-COOOO-cu-cuuu!" audio via WinMM PlaySoundW.
/// - Drops floating pixel dollar bills &amp; sparkles and displays the creator crest ("Creado por Enriqu32001 • Paloma Hipercurtida").
/// - Uses 0% GPU/CPU and 0 VRAM until triggered.
/// </summary>
public sealed class ArkveldEasterEgg
{
    public const string CreatorName = "Enriqu32001";
    public const double DurationSeconds = 7.2;

    private static readonly double InvFreq = 1.0 / Stopwatch.Frequency;
    private static readonly string CooAudioPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "pigeon_coo.wav");

    private bool _active;
    private bool _soundPlayed;
    private long _startTimestamp;

    public bool IsActive
    {
        get
        {
            if (!_active)
                return false;

            if (ElapsedSeconds >= DurationSeconds)
            {
                _active = false;
                return false;
            }
            return true;
        }
    }

    public double ElapsedSeconds => _active
        ? Math.Max(0.0, (Stopwatch.GetTimestamp() - _startTimestamp) * InvFreq)
        : 0.0;

    public bool Trigger()
    {
        if (IsActive)
            return false;

        _startTimestamp = Stopwatch.GetTimestamp();
        _soundPlayed = false;
        _active = true;
        return true;
    }

    public void Dismiss()
    {
        if (_active && _soundPlayed)
            Win32.StopWavPlayback();
        _active = false;
        _soundPlayed = false;
    }

    public void Draw(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        float viewportW,
        float viewportH,
        RectangleF anchorRect)
    {
        if (!IsActive)
            return;

        float t = (float)ElapsedSeconds;
        float areaX = anchorRect.Width > 0f ? anchorRect.X : 0f;
        float areaY = anchorRect.Height > 0f ? anchorRect.Y : 0f;
        float areaW = anchorRect.Width > 0f ? anchorRect.Width : viewportW;
        float areaH = anchorRect.Height > 0f ? anchorRect.Height : viewportH;

        float centerX = areaX + (areaW * 0.5f);
        float hoverY = areaY + Math.Clamp(areaH * 0.34f, 150f, 360f);

        // Trigger pigeon wing-flutter + "prrr-COOOO-cu-cuuu" right as it swoops into center hover!
        // (Audio has 0.34s wing flutter before Phrase 1 coo, so starting at t=1.42s lands Phrase 1 coo right at t=1.76s!)
        if (!_soundPlayed && t >= 1.42f)
        {
            _soundPlayed = true;
            Win32.PlayWavAsync(CooAudioPath);
        }

        // Choreography (6 crisp pixel-art frames):
        // Frames 0,1,2,3: Smooth 4-frame flying wing-flap loop (wings high -> mid-down -> low -> mid-up)
        // Frames 4,5    : Triumphant front-3/4 hover with sunglasses star-glint & puffed-chest pigeon coo!
        float posX;
        float posY;
        float tiltAngle;
        int frameIndex;
        float cooPulse = 0f;
        float alpha = 1f;

        if (t < 1.72f)
        {
            float p = SmoothStep(0f, 1.72f, t);
            // Smooth 10 FPS 4-frame wingbeat loop
            frameIndex = (int)(t * 10.5f) % 4;
            float wingBob = frameIndex switch { 0 => 4f, 1 => -2f, 2 => -6f, _ => 1f };

            posX = Lerp(areaX - 140f, centerX, p);
            posY = Lerp(areaY + 95f, hoverY, p) + (MathF.Sin(t * 7.5f) * 14f * (1f - (p * 0.55f))) + wingBob;
            tiltAngle = Lerp(0.10f, 0f, p);
            alpha = Math.Clamp(t / 0.25f, 0f, 1f);
        }
        else if (t < 4.75f)
        {
            float hoverT = t - 1.72f;
            // Synced with the two "PRRR-COOOO-cu-cuuu" phrases in pigeon_coo.wav (t=1.76..2.92s & t=3.06..4.20s)
            bool phrase1 = t >= 1.76f && t <= 2.92f;
            bool phrase2 = t >= 3.06f && t <= 4.22f;
            bool cooingNow = phrase1 || phrase2;

            // Alternate between sunglasses glint pose (Frame 4) and head-bob cooing pose (Frame 5)
            if (cooingNow)
            {
                float phraseT = phrase1 ? (t - 1.76f) : (t - 3.06f);
                // Rapid playful coo head-bob alternation (Frame 5 during peak coo, Frame 4 glint between beats)
                frameIndex = ((int)(phraseT * 5.2f) % 2 == 0) ? 5 : 4;
                cooPulse = MathF.Sin(Math.Clamp(phraseT / 1.16f, 0f, 1f) * MathF.PI);
            }
            else
            {
                frameIndex = 4; // Proud Deal-With-It sunglasses star glint!
            }

            posX = centerX + (cooPulse * MathF.Sin(t * 34f) * 2.0f);
            posY = hoverY + (MathF.Sin(hoverT * 4.6f) * 6f) - (cooPulse * 6f);
            tiltAngle = MathF.Sin(hoverT * 5.0f) * 0.03f;
        }
        else
        {
            float p = SmoothStep(4.75f, 7.20f, t);
            // Energetic 12 FPS 4-frame flap exit!
            frameIndex = (int)(t * 12.0f) % 4;
            float wingBob = frameIndex switch { 0 => 4f, 1 => -2f, 2 => -6f, _ => 1f };

            posX = Lerp(centerX, areaX + areaW + 150f, p * p);
            posY = Lerp(hoverY, areaY + 55f, p) + (MathF.Sin(t * 9f) * 12f) + wingBob;
            tiltAngle = Lerp(0f, -0.14f, p);
            alpha = 1f - SmoothStep(6.35f, 7.20f, t);
        }

        float baseScale = Math.Clamp(Math.Min(areaW, areaH) / 960f, 0.85f, 1.35f);
        float drawW = 224f * baseScale;
        float drawH = 179.2f * baseScale; // exact 160x128 aspect ratio (1.25)

        // --- 1. Iridescent Pigeon Aura + Floating Pixel Dollar Sparkles ---
        float auraPulse = 0.5f + (0.5f * MathF.Sin(t * 8f));
        res.ArkveldViolet.Opacity = (0.14f + (cooPulse * 0.18f) + (auraPulse * 0.04f)) * alpha;
        ctx.FillEllipse(new Ellipse(new Vector2(posX, posY), (94f + (cooPulse * 18f)) * baseScale, (72f + (cooPulse * 14f)) * baseScale), res.ArkveldViolet);

        res.HealthGreen.Opacity = (0.10f + (cooPulse * 0.16f)) * alpha;
        ctx.FillEllipse(new Ellipse(new Vector2(posX, posY + (4f * baseScale)), (68f + (cooPulse * 14f)) * baseScale, (50f + (cooPulse * 10f)) * baseScale), res.HealthGreen);

        // Expanding musical sound-wave rings when cooing
        if (cooPulse > 0.05f)
        {
            DrawCooWaves(ctx, res, new Vector2(posX + (24f * baseScale), posY - (22f * baseScale)), t, cooPulse, baseScale);
        }

        // Trailing / fluttering mini pixel dollar bills ($) & gold sparkles
        DrawPixelDollarTrail(ctx, res, new Vector2(posX, posY), t, cooPulse, alpha, baseScale);

        // --- 2. Draw Crisp Nearest-Neighbor Pixel-Art Pigeon Frame ---
        ID2D1Bitmap[]? frames = res.GetPigeonFrames(ctx);

        Matrix3x2 prev = ctx.Transform;
        float cooScale = 1f + (cooPulse * 0.07f);
        ctx.Transform = Matrix3x2.CreateScale(cooScale)
            * Matrix3x2.CreateRotation(tiltAngle)
            * Matrix3x2.CreateTranslation(posX, posY);

        if (frames is not null && frames.Length > 0)
        {
            ID2D1Bitmap bmp = frames[Math.Clamp(frameIndex, 0, frames.Length - 1)];
            var dest = new Vortice.RawRectF(-drawW * 0.5f, -drawH * 0.5f, drawW * 0.5f, drawH * 0.5f);
            // NearestNeighbor preserves crisp chunky 16-bit pixel art edges!
            ctx.DrawBitmap(bmp, dest, alpha, InterpolationMode.NearestNeighbor, null, null);
        }

        ctx.Transform = prev;

        res.ArkveldViolet.Opacity = 0.95f;
        res.HealthGreen.Opacity = 0.95f;

        // --- 3. Retro Pixel Coo Speech Badge ("♪ PRRR-CUUU! ♪") ---
        if (cooPulse > 0.12f)
        {
            string cooText = loc.IsSpanish ? "♪ ¡PRRR-CUUU! 💵 ♪" : "♪ PRRR-COOO! 💵 ♪";
            float jitterY = MathF.Sin(t * 28f) * 2.0f;
            float badgeW = 176f * baseScale;
            float badgeH = 24f * baseScale;
            float bx = posX - (badgeW * 0.5f);
            float by = posY - (108f * baseScale) + jitterY;

            res.HealthGreen.Opacity = 0.92f * cooPulse;
            res.ArkveldGold.Opacity = cooPulse;
            ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(bx, by, badgeW, badgeH), 4f, 4f), res.TooltipBg);
            ctx.DrawRoundedRectangle(new RoundedRectangle(new RectangleF(bx, by, badgeW, badgeH), 4f, 4f), res.HealthGreen, 1.6f);
            ctx.DrawText(cooText, res.SubtitleFont, new Rect(bx, by, badgeW, badgeH), res.ArkveldGold, DrawTextOptions.Clip);
            res.HealthGreen.Opacity = 0.95f;
            res.ArkveldGold.Opacity = 0.98f;
        }

        // --- 4. Retro Creator Crest ("★ Creado por Enriqu32001 ★ • Paloma Hipercurtida") ---
        float crestIn = SmoothStep(1.50f, 2.10f, t);
        float crestOut = 1f - SmoothStep(5.60f, 6.60f, t);
        float crestAlpha = Math.Clamp(crestIn * crestOut, 0f, 1f);
        if (crestAlpha > 0.01f)
        {
            DrawCreatorCrest(ctx, res, loc, centerX, hoverY + (104f * baseScale), baseScale, crestAlpha, cooPulse, t);
        }
    }

    private static void DrawCooWaves(
        ID2D1DeviceContext ctx,
        RenderResources res,
        Vector2 origin,
        float t,
        float cooPulse,
        float scale)
    {
        for (int i = 0; i < 3; i++)
        {
            float cycle = ((t * 2.1f) + (i / 3f)) % 1f;
            float radius = (18f + (cycle * 115f)) * scale;
            float fade = (1f - cycle) * cooPulse;
            if (fade <= 0.02f)
                continue;

            ID2D1SolidColorBrush brush = (i % 2 == 0) ? res.HealthGreen : res.ArkveldGold;
            brush.Opacity = fade * 0.72f;
            ctx.DrawEllipse(new Ellipse(origin, radius, radius * 0.78f), brush, (2.6f - (cycle * 1.4f)) * scale);
        }

        res.HealthGreen.Opacity = 0.95f;
        res.ArkveldGold.Opacity = 0.98f;
    }

    private static void DrawPixelDollarTrail(
        ID2D1DeviceContext ctx,
        RenderResources res,
        Vector2 pigeonPos,
        float t,
        float cooPulse,
        float alpha,
        float scale)
    {
        // 8 crisp little pixel-art green bills & gold sparkle pixels fluttering around/behind the pigeon
        const int count = 8;
        for (int i = 0; i < count; i++)
        {
            float cycle = ((t * 0.85f) + (i / (float)count)) % 1f;
            float spread = (i % 2 == 0 ? 1f : -1f) * (24f + ((i * 19f) % 58f));
            float px = pigeonPos.X + (cooPulse > 0.05f ? spread * cycle * 1.8f * scale : (-32f - (cycle * 125f)) * scale);
            float py = pigeonPos.Y + (((i % 3) - 1) * 18f * scale) + (MathF.Sin((t * 6f) + i) * 14f * scale) + (cycle * 28f * scale);
            float fade = MathF.Sin(cycle * MathF.PI) * alpha;
            if (fade <= 0.04f)
                continue;

            if (i % 2 == 0)
            {
                // Mini pixel-art $20 bill (chunky green rectangle + bright cream pixel center)
                float bw = 14f * scale;
                float bh = 8f * scale;
                res.HealthGreen.Opacity = 0.90f * fade;
                res.ArkveldSilver.Opacity = 0.85f * fade;
                ctx.FillRectangle(new Vortice.RawRectF(px, py, px + bw, py + bh), res.HealthGreen);
                ctx.FillRectangle(new Vortice.RawRectF(px + (4f * scale), py + (2f * scale), px + bw - (4f * scale), py + bh - (2f * scale)), res.ArkveldSilver);
            }
            else
            {
                // Crisp 4-point pixel gold sparkle
                float sz = 4.5f * scale;
                res.ArkveldGold.Opacity = 0.92f * fade;
                ctx.FillRectangle(new Vortice.RawRectF(px - sz, py - (1.2f * scale), px + sz, py + (1.2f * scale)), res.ArkveldGold);
                ctx.FillRectangle(new Vortice.RawRectF(px - (1.2f * scale), py - sz, px + (1.2f * scale), py + sz), res.ArkveldGold);
            }
        }

        res.HealthGreen.Opacity = 0.95f;
        res.ArkveldSilver.Opacity = 0.96f;
        res.ArkveldGold.Opacity = 0.98f;
    }

    private static void DrawCreatorCrest(
        ID2D1DeviceContext ctx,
        RenderResources res,
        LiteLocalizationRepository loc,
        float centerX,
        float topY,
        float scale,
        float alpha,
        float cooPulse,
        float t)
    {
        float crestScale = scale * 1.22f;
        float localW = 360f;
        float localH = 66f;
        float w = localW * crestScale;
        float x = centerX - (w * 0.5f);
        float y = topY + (MathF.Sin(t * 4.5f) * 2.5f);

        Matrix3x2 prev = ctx.Transform;
        ctx.Transform = Matrix3x2.CreateScale(crestScale) * Matrix3x2.CreateTranslation(x, y);

        var shadowRect = new RoundedRectangle(new RectangleF(3f, 4f, localW, localH), 6f, 6f);
        var cardRect = new RoundedRectangle(new RectangleF(0f, 0f, localW, localH), 6f, 6f);

        res.TooltipShadow.Opacity = 0.52f * alpha;
        res.TooltipBg.Opacity = 0.95f * alpha;
        res.HealthGreen.Opacity = (0.82f + (cooPulse * 0.18f)) * alpha;
        res.ArkveldGold.Opacity = alpha;
        res.ArkveldSilver.Opacity = 0.94f * alpha;
        res.ArkveldViolet.Opacity = 0.92f * alpha;

        ctx.FillRoundedRectangle(shadowRect, res.TooltipShadow);
        ctx.FillRoundedRectangle(cardRect, res.TooltipBg);
        ctx.DrawRoundedRectangle(cardRect, res.HealthGreen, 1.8f + (cooPulse * 0.5f));

        // Retro iridescent purple-green accent side strips
        ctx.FillRectangle(new Vortice.RawRectF(6f, 10f, 10f, localH - 10f), res.ArkveldViolet);
        ctx.FillRectangle(new Vortice.RawRectF(localW - 10f, 10f, localW - 6f, localH - 10f), res.ArkveldViolet);

        string title = loc.IsSpanish
            ? $"★  Creado por {CreatorName}  ★"
            : $"★  Created by {CreatorName}  ★";
        string subtitle = loc.IsSpanish
            ? $"HunterPie.Lite v{Program.AppVersion}  •  Paloma Hipercurtida 🕶️"
            : $"HunterPie.Lite v{Program.AppVersion}  •  Arch-Tempered Pigeon 🕶️";

        ctx.DrawText(title, res.BannerFont, new Rect(14f, 8f, localW - 28f, 26f), res.ArkveldGold, DrawTextOptions.Clip);
        ctx.DrawText(subtitle, res.BadgeFont, new Rect(14f, 36f, localW - 28f, 20f), res.ArkveldSilver, DrawTextOptions.Clip);

        ctx.Transform = prev;

        res.TooltipShadow.Opacity = 0.48f;
        res.TooltipBg.Opacity = 0.97f;
        res.HealthGreen.Opacity = 0.95f;
        res.ArkveldGold.Opacity = 0.98f;
        res.ArkveldSilver.Opacity = 0.96f;
        res.ArkveldViolet.Opacity = 0.95f;
    }

    private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }
}
