using System;
using System.Globalization;

namespace BetterJoy.Platform;

/// <summary>
/// Pure-C# anti-aliased RGBA pixel-buffer renderer for Nintendo Switch 1 &amp; Switch 2
/// controller icons tinted with real SPI hardware body, button, and accent colors.
/// Zero external imaging dependencies so GTK4, Avalonia, and WPF-UI all share the exact
/// same crisp hardware artwork.
/// </summary>
public static class ControllerIconRenderer
{
    public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
    {
        public static Rgba FromHex(string? hex, Rgba fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            var s = hex.Trim().TrimStart('#');
            if (s.Length != 6) return fallback;

            if (byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
                byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
                byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                return new Rgba(r, g, b, 255);
            }

            return fallback;
        }

        public static Rgba Blend(Rgba a, Rgba b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return new Rgba(
                (byte)Math.Clamp(MathF.Round(a.R + (b.R - a.R) * t), 0, 255),
                (byte)Math.Clamp(MathF.Round(a.G + (b.G - a.G) * t), 0, 255),
                (byte)Math.Clamp(MathF.Round(a.B + (b.B - a.B) * t), 0, 255),
                (byte)Math.Clamp(MathF.Round(a.A + (b.A - a.A) * t), 0, 255));
        }

        public float Luminance => (0.2126f * R + 0.7152f * G + 0.0722f * B) / 255f;
    }

    public static byte[] RenderSingleRgba(
        string controllerType,
        string bodyHex,
        string buttonHex,
        string accentHex,
        bool charging,
        int width = 48,
        int height = 48)
    {
        var buf = new byte[width * height * 4];
        var body = Rgba.FromHex(bodyHex, new Rgba(0x2D, 0x31, 0x38));
        var button = Rgba.FromHex(buttonHex, new Rgba(0xE0, 0xE4, 0xEC));
        var accent = Rgba.FromHex(accentHex, body);
        var outline = body.Luminance > 0.55f ? new Rgba(0x20, 0x24, 0x2B, 210) : new Rgba(0xFF, 0xFF, 0xFF, 58);

        var t = controllerType ?? string.Empty;
        if (t.Contains("Joycon", StringComparison.OrdinalIgnoreCase))
        {
            var isLeft = t.Contains("Left", StringComparison.OrdinalIgnoreCase);
            var isSwitch2 = t.Contains('2');
            DrawJoycon(buf, width, height, width * 0.5f, height * 0.5f, width * 0.34f, height * 0.80f, isLeft, isSwitch2, body, button, accent, outline);
        }
        else if (t.Contains("SNES", StringComparison.OrdinalIgnoreCase) || t.Contains("NES", StringComparison.OrdinalIgnoreCase) || t.Contains("Famicom", StringComparison.OrdinalIgnoreCase))
        {
            DrawRetroPad(buf, width, height, body, button, accent, outline);
        }
        else
        {
            DrawProGamepad(buf, width, height, body, button, accent, outline);
        }

        if (charging)
        {
            DrawChargingBadge(buf, width, height);
        }

        return buf;
    }

    public static byte[] RenderJoinedPairRgba(
        string leftType,
        string leftBodyHex,
        string leftButtonHex,
        string leftAccentHex,
        bool leftCharging,
        string rightType,
        string rightBodyHex,
        string rightButtonHex,
        string rightAccentHex,
        bool rightCharging,
        int width = 56,
        int height = 48)
    {
        var buf = new byte[width * height * 4];
        var lBody = Rgba.FromHex(leftBodyHex, new Rgba(0x2B, 0x2E, 0x33));
        var lBtn = Rgba.FromHex(leftButtonHex, new Rgba(0x1B, 0x1D, 0x21));
        var lAcc = Rgba.FromHex(leftAccentHex, new Rgba(0x3F, 0xA9, 0xF5));

        var rBody = Rgba.FromHex(rightBodyHex, new Rgba(0x2B, 0x2E, 0x33));
        var rBtn = Rgba.FromHex(rightButtonHex, new Rgba(0x1B, 0x1D, 0x21));
        var rAcc = Rgba.FromHex(rightAccentHex, new Rgba(0xFF, 0x5E, 0x5B));

        // Center Joy-Con grip bridge connecting the pair
        var bridgeColor = new Rgba(0x18, 0x1B, 0x20, 235);
        FillRoundedRect(buf, width, height, width * 0.5f, height * 0.5f, width * 0.34f, height * 0.62f, 4f, bridgeColor);

        var isSwitch2 = (leftType?.Contains('2') ?? false) || (rightType?.Contains('2') ?? false);
        var lOutline = lBody.Luminance > 0.55f ? new Rgba(0x20, 0x24, 0x2B, 210) : new Rgba(0xFF, 0xFF, 0xFF, 58);
        var rOutline = rBody.Luminance > 0.55f ? new Rgba(0x20, 0x24, 0x2B, 210) : new Rgba(0xFF, 0xFF, 0xFF, 58);

        DrawJoycon(buf, width, height, width * 0.25f, height * 0.5f, width * 0.26f, height * 0.80f, true, isSwitch2, lBody, lBtn, lAcc, lOutline);
        DrawJoycon(buf, width, height, width * 0.75f, height * 0.5f, width * 0.26f, height * 0.80f, false, isSwitch2, rBody, rBtn, rAcc, rOutline);

        if (leftCharging || rightCharging)
        {
            DrawChargingBadge(buf, width, height);
        }

        return buf;
    }

    public static byte[] ConvertRgbaToBgra(ReadOnlySpan<byte> rgba)
    {
        var bgra = new byte[rgba.Length];
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            bgra[i] = rgba[i + 2];     // B
            bgra[i + 1] = rgba[i + 1]; // G
            bgra[i + 2] = rgba[i];     // R
            bgra[i + 3] = rgba[i + 3]; // A
        }
        return bgra;
    }

    private static void DrawJoycon(
        byte[] buf, int w, int h,
        float cx, float cy, float bw, float bh,
        bool isLeft, bool isSwitch2,
        Rgba body, Rgba button, Rgba accent, Rgba outline)
    {
        var halfW = bw * 0.5f;
        var halfH = bh * 0.5f;
        var cornerR = bw * 0.48f;

        // Asymmetric Joy-Con silhouette (inner rail straighter, outer edge rounded)
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var px = x + 0.5f;
                var py = y + 0.5f;
                var dx = px - cx;
                var dy = py - cy;
                var isOuter = isLeft ? dx < 0 : dx > 0;
                var r = isOuter ? cornerR : MathF.Max(2.2f, bw * 0.16f);
                var d = SdRoundedBox(dx, dy, halfW, halfH, r);
                if (d < 0.75f)
                {
                    var alpha = Math.Clamp(0.75f - d, 0f, 1f);
                    var shade = 1.0f - Math.Clamp((dy / halfH) * 0.12f, -0.10f, 0.12f);
                    var col = new Rgba(
                        (byte)Math.Clamp(body.R * shade, 0, 255),
                        (byte)Math.Clamp(body.G * shade, 0, 255),
                        (byte)Math.Clamp(body.B * shade, 0, 255),
                        (byte)(body.A * alpha));
                    BlendPixel(buf, w, h, x, y, col);

                    if (d > -1.3f)
                    {
                        var borderA = Math.Clamp(1.0f - MathF.Abs(d + 0.3f) / 1.0f, 0f, 1f);
                        BlendPixel(buf, w, h, x, y, outline with { A = (byte)(outline.A * borderA) });
                    }
                }
            }
        }

        // Switch 2 unmistakable colored inner magnetic rail stripe
        if (isSwitch2)
        {
            var railW = MathF.Max(2.4f, bw * 0.19f);
            var railCx = isLeft ? cx + halfW - railW * 0.55f : cx - halfW + railW * 0.55f;
            FillRoundedRect(buf, w, h, railCx, cy, railW, bh * 0.78f, railW * 0.45f, accent);
        }

        var ctrlCx = isLeft ? cx - (isSwitch2 ? bw * 0.05f : 0f) : cx + (isSwitch2 ? bw * 0.05f : 0f);
        var stickR = bw * 0.24f;
        var stickY = isLeft ? cy - halfH * 0.40f : cy + halfH * 0.14f;
        var btnY = isLeft ? cy + halfH * 0.22f : cy - halfH * 0.42f;
        var btnR = bw * 0.088f;
        var btnOff = bw * 0.19f;

        var controlColor = Rgba.Blend(button, new Rgba(0x14, 0x16, 0x1A), button.Luminance < 0.2f ? 0.15f : 0f);
        var stickCap = button.Luminance < 0.22f ? Rgba.Blend(body, new Rgba(0xFF, 0xFF, 0xFF), 0.14f) : button;
        if (isSwitch2)
        {
            // Colored under-stick halo ring matching Nintendo Switch 2 Joy-Con 2 accents
            FillCircle(buf, w, h, ctrlCx, stickY, stickR * 1.24f, accent);
            stickCap = new Rgba(0x1A, 0x1D, 0x22);
        }
        FillCircle(buf, w, h, ctrlCx, stickY, stickR, stickCap);
        FillCircle(buf, w, h, ctrlCx, stickY, stickR * 0.72f, Rgba.Blend(stickCap, new Rgba(0, 0, 0), 0.22f));

        // 4 face / d-pad buttons
        var faceColor = button.Luminance < 0.18f ? new Rgba(0x8E, 0x95, 0xA0) : button;
        FillCircle(buf, w, h, ctrlCx, btnY - btnOff, btnR, faceColor);
        FillCircle(buf, w, h, ctrlCx, btnY + btnOff, btnR, faceColor);
        FillCircle(buf, w, h, ctrlCx - btnOff, btnY, btnR, faceColor);
        FillCircle(buf, w, h, ctrlCx + btnOff, btnY, btnR, faceColor);

        // Minus / Plus indicator near top
        var mpY = cy - halfH * 0.78f;
        var mpX = isLeft ? ctrlCx + bw * 0.16f : ctrlCx - bw * 0.16f;
        FillRoundedRect(buf, w, h, mpX, mpY, bw * 0.18f, 1.8f, 0.8f, controlColor);
        if (!isLeft)
        {
            FillRoundedRect(buf, w, h, mpX, mpY, 1.8f, bw * 0.18f, 0.8f, controlColor);
        }

        // Capture / Home button near bottom
        var chY = cy + halfH * 0.65f;
        var chX = isLeft ? ctrlCx + bw * 0.12f : ctrlCx - bw * 0.12f;
        if (isLeft)
        {
            FillRoundedRect(buf, w, h, chX, chY, bw * 0.19f, bw * 0.19f, 1.2f, faceColor);
        }
        else
        {
            FillCircle(buf, w, h, chX, chY, bw * 0.11f, faceColor);
        }
    }

    private static void DrawProGamepad(byte[] buf, int w, int h, Rgba body, Rgba button, Rgba accent, Rgba outline)
    {
        var cx = w * 0.5f;
        var cy = h * 0.44f;

        // Left & right angled grips
        var gripCol = Rgba.Blend(body, accent, 0.35f);
        FillCapsule(buf, w, h, cx - w * 0.24f, cy + h * 0.08f, cx - w * 0.34f, cy + h * 0.34f, w * 0.13f, gripCol);
        FillCapsule(buf, w, h, cx + w * 0.24f, cy + h * 0.08f, cx + w * 0.34f, cy + h * 0.34f, w * 0.13f, gripCol);

        // Main shell
        FillRoundedRect(buf, w, h, cx, cy, w * 0.66f, h * 0.44f, h * 0.17f, body);
        StrokeRoundedRect(buf, w, h, cx, cy, w * 0.66f, h * 0.44f, h * 0.17f, 1.1f, outline);

        // Shoulders
        var shoulder = Rgba.Blend(body, new Rgba(0xFF, 0xFF, 0xFF), 0.14f);
        FillRoundedRect(buf, w, h, cx - w * 0.20f, cy - h * 0.23f, w * 0.19f, h * 0.07f, 2f, shoulder);
        FillRoundedRect(buf, w, h, cx + w * 0.20f, cy - h * 0.23f, w * 0.19f, h * 0.07f, 2f, shoulder);

        // Sticks
        var stickCol = button.Luminance > 0.7f ? new Rgba(0x16, 0x18, 0x1C) : button;
        FillCircle(buf, w, h, cx - w * 0.18f, cy - h * 0.04f, w * 0.095f, stickCol);
        FillCircle(buf, w, h, cx + w * 0.10f, cy + h * 0.09f, w * 0.09f, stickCol);

        // D-pad
        var dCol = Rgba.Blend(button, body, 0.35f);
        FillRoundedRect(buf, w, h, cx - w * 0.10f, cy + h * 0.09f, w * 0.12f, w * 0.04f, 1f, dCol);
        FillRoundedRect(buf, w, h, cx - w * 0.10f, cy + h * 0.09f, w * 0.04f, w * 0.12f, 1f, dCol);

        // ABXY buttons
        var abxyX = cx + w * 0.20f;
        var abxyY = cy - h * 0.04f;
        var r = w * 0.032f;
        var off = w * 0.068f;
        FillCircle(buf, w, h, abxyX, abxyY - off, r, button);
        FillCircle(buf, w, h, abxyX, abxyY + off, r, button);
        FillCircle(buf, w, h, abxyX - off, abxyY, r, button);
        FillCircle(buf, w, h, abxyX + off, abxyY, r, button);
    }

    private static void DrawRetroPad(byte[] buf, int w, int h, Rgba body, Rgba button, Rgba accent, Rgba outline)
    {
        var cx = w * 0.5f;
        var cy = h * 0.5f;
        FillRoundedRect(buf, w, h, cx, cy, w * 0.86f, h * 0.44f, h * 0.20f, body);
        StrokeRoundedRect(buf, w, h, cx, cy, w * 0.86f, h * 0.44f, h * 0.20f, 1.1f, outline);
        FillRoundedRect(buf, w, h, cx - w * 0.25f, cy, w * 0.18f, w * 0.058f, 1.2f, button);
        FillRoundedRect(buf, w, h, cx - w * 0.25f, cy, w * 0.058f, w * 0.18f, 1.2f, button);
        FillCircle(buf, w, h, cx + w * 0.19f, cy + h * 0.04f, w * 0.062f, accent);
        FillCircle(buf, w, h, cx + w * 0.30f, cy - h * 0.04f, w * 0.062f, accent);
    }

    private static void DrawChargingBadge(byte[] buf, int w, int h)
    {
        var cx = w - 8.5f;
        var cy = 8.5f;
        FillCircle(buf, w, h, cx, cy, 6.2f, new Rgba(0x14, 0x16, 0x1A, 235));
        FillCircle(buf, w, h, cx, cy, 5.2f, new Rgba(0x22, 0xC5, 0x5E, 255));
        // Tiny white lightning bolt
        var white = new Rgba(0xFF, 0xFF, 0xFF, 255);
        FillCapsule(buf, w, h, cx + 1.0f, cy - 2.6f, cx - 1.1f, cy + 0.1f, 0.9f, white);
        FillCapsule(buf, w, h, cx - 1.0f, cy + 0.1f, cx + 1.0f, cy + 0.1f, 0.8f, white);
        FillCapsule(buf, w, h, cx + 1.0f, cy + 0.1f, cx - 0.9f, cy + 2.7f, 0.9f, white);
    }

    private static void FillRoundedRect(byte[] buf, int w, int h, float cx, float cy, float rw, float rh, float radius, Rgba col)
    {
        var hw = rw * 0.5f;
        var hh = rh * 0.5f;
        for (var y = Math.Max(0, (int)(cy - hh - 2)); y <= Math.Min(h - 1, (int)(cy + hh + 2)); y++)
        {
            for (var x = Math.Max(0, (int)(cx - hw - 2)); x <= Math.Min(w - 1, (int)(cx + hw + 2)); x++)
            {
                var d = SdRoundedBox(x + 0.5f - cx, y + 0.5f - cy, hw, hh, radius);
                if (d < 0.7f)
                {
                    var a = Math.Clamp(0.7f - d, 0f, 1f);
                    BlendPixel(buf, w, h, x, y, col with { A = (byte)(col.A * a) });
                }
            }
        }
    }

    private static void StrokeRoundedRect(byte[] buf, int w, int h, float cx, float cy, float rw, float rh, float radius, float thickness, Rgba col)
    {
        var hw = rw * 0.5f;
        var hh = rh * 0.5f;
        for (var y = Math.Max(0, (int)(cy - hh - 2)); y <= Math.Min(h - 1, (int)(cy + hh + 2)); y++)
        {
            for (var x = Math.Max(0, (int)(cx - hw - 2)); x <= Math.Min(w - 1, (int)(cx + hw + 2)); x++)
            {
                var d = MathF.Abs(SdRoundedBox(x + 0.5f - cx, y + 0.5f - cy, hw, hh, radius)) - thickness * 0.5f;
                if (d < 0.7f)
                {
                    var a = Math.Clamp(0.7f - d, 0f, 1f);
                    BlendPixel(buf, w, h, x, y, col with { A = (byte)(col.A * a) });
                }
            }
        }
    }

    private static void FillCircle(byte[] buf, int w, int h, float cx, float cy, float radius, Rgba col)
    {
        for (var y = Math.Max(0, (int)(cy - radius - 2)); y <= Math.Min(h - 1, (int)(cy + radius + 2)); y++)
        {
            for (var x = Math.Max(0, (int)(cx - radius - 2)); x <= Math.Min(w - 1, (int)(cx + radius + 2)); x++)
            {
                var dx = x + 0.5f - cx;
                var dy = y + 0.5f - cy;
                var d = MathF.Sqrt(dx * dx + dy * dy) - radius;
                if (d < 0.7f)
                {
                    var a = Math.Clamp(0.7f - d, 0f, 1f);
                    BlendPixel(buf, w, h, x, y, col with { A = (byte)(col.A * a) });
                }
            }
        }
    }

    private static void FillCapsule(byte[] buf, int w, int h, float ax, float ay, float bx, float by, float radius, Rgba col)
    {
        var minX = Math.Max(0, (int)(MathF.Min(ax, bx) - radius - 2));
        var maxX = Math.Min(w - 1, (int)(MathF.Max(ax, bx) + radius + 2));
        var minY = Math.Max(0, (int)(MathF.Min(ay, by) - radius - 2));
        var maxY = Math.Min(h - 1, (int)(MathF.Max(ay, by) + radius + 2));
        var bax = bx - ax;
        var bay = by - ay;
        var denom = MathF.Max(bax * bax + bay * bay, 0.0001f);

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var pax = x + 0.5f - ax;
                var pay = y + 0.5f - ay;
                var t = Math.Clamp((pax * bax + pay * bay) / denom, 0f, 1f);
                var dx = pax - bax * t;
                var dy = pay - bay * t;
                var d = MathF.Sqrt(dx * dx + dy * dy) - radius;
                if (d < 0.7f)
                {
                    var a = Math.Clamp(0.7f - d, 0f, 1f);
                    BlendPixel(buf, w, h, x, y, col with { A = (byte)(col.A * a) });
                }
            }
        }
    }

    private static float SdRoundedBox(float px, float py, float hw, float hh, float r)
    {
        var rr = MathF.Min(r, MathF.Min(hw, hh));
        var qx = MathF.Abs(px) - (hw - rr);
        var qy = MathF.Abs(py) - (hh - rr);
        var mx = MathF.Max(qx, 0f);
        var my = MathF.Max(qy, 0f);
        return MathF.Sqrt(mx * mx + my * my) + MathF.Min(MathF.Max(qx, qy), 0f) - rr;
    }

    private static void BlendPixel(byte[] buf, int w, int h, int x, int y, Rgba src)
    {
        if (x < 0 || x >= w || y < 0 || y >= h || src.A == 0) return;
        var idx = (y * w + x) * 4;
        var sa = src.A / 255f;
        var da = buf[idx + 3] / 255f;
        var outA = sa + da * (1f - sa);
        if (outA <= 0.0001f) return;

        buf[idx] = (byte)Math.Clamp(MathF.Round((src.R * sa + buf[idx] * da * (1f - sa)) / outA), 0, 255);
        buf[idx + 1] = (byte)Math.Clamp(MathF.Round((src.G * sa + buf[idx + 1] * da * (1f - sa)) / outA), 0, 255);
        buf[idx + 2] = (byte)Math.Clamp(MathF.Round((src.B * sa + buf[idx + 2] * da * (1f - sa)) / outA), 0, 255);
        buf[idx + 3] = (byte)Math.Clamp(MathF.Round(outA * 255f), 0, 255);
    }
}
