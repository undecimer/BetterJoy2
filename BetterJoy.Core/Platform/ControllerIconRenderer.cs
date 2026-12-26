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
            var isPro2 = t.Contains("Pro2", StringComparison.OrdinalIgnoreCase);
            var isGameCube = t.Contains("GameCube", StringComparison.OrdinalIgnoreCase);
            DrawProGamepad(buf, width, height, body, button, accent, outline, isPro2, isGameCube);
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

    private static void DrawProGamepad(byte[] buf, int w, int h, Rgba body, Rgba button, Rgba accent, Rgba outline, bool isPro2, bool isGameCube)
    {
        var s = MathF.Min(w, h);
        var cx = w * 0.5f;
        var cy = h * 0.50f;
        var isLightShell = body.Luminance > 0.55f;

        // Integrated shoulder bumper caps tucked smoothly behind the upper shell
        var shoulderBase = isPro2
            ? Rgba.Blend(accent, new Rgba(0xEC, 0xEF, 0xF4), 0.25f)
            : Rgba.Blend(body, new Rgba(0xFF, 0xFF, 0xFF), isLightShell ? -0.08f : 0.14f);
        if (isPro2)
        {
            // Keep shoulder caps subtly darker than the pearl-silver crown deck
            shoulderBase = Rgba.Blend(shoulderBase, new Rgba(0x9A, 0xA0, 0xAA), 0.30f);
        }
        else if (isLightShell)
        {
            shoulderBase = Rgba.Blend(body, new Rgba(0x18, 0x1A, 0x1E), 0.18f);
        }

        FillRoundedRect(buf, w, h, cx - 0.200f * s, cy - 0.252f * s, 0.142f * s, 0.056f * s, 0.026f * s, shoulderBase);
        FillRoundedRect(buf, w, h, cx + 0.200f * s, cy - 0.252f * s, 0.142f * s, 0.056f * s, 0.026f * s, shoulderBase);

        // Precompute shell palette colors
        var topHighlight = Rgba.Blend(body, new Rgba(0xFF, 0xFF, 0xFF), isLightShell ? 0.10f : 0.13f);
        var lowerShade = Rgba.Blend(body, new Rgba(0x0B, 0x0D, 0x10), isLightShell ? 0.18f : 0.30f);
        var gripSleeve = isPro2
            ? Rgba.Blend(body, new Rgba(0x0A, 0x0C, 0x10), 0.20f)
            : Rgba.Blend(body, new Rgba(0x14, 0x16, 0x1A), isLightShell ? 0.16f : 0.45f);
        var pro2Deck = Rgba.Blend(accent, new Rgba(0xEC, 0xEF, 0xF4), 0.25f);
        var pro2DeckShade = Rgba.Blend(pro2Deck, new Rgba(0xB8, 0xBE, 0xC8), 0.35f);
        var aaWidth = 1.0f / s;
        var rimThickness = 1.05f / s;
        var rimColor = isLightShell ? new Rgba(0x20, 0x24, 0x2B, 175) : new Rgba(0xFF, 0xFF, 0xFF, 52);

        // 2x2 sub-pixel supersampled smooth-SDF sculpted Pro Controller shell
        float[] subOff = [0.25f, 0.75f];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                float accR = 0f, accG = 0f, accB = 0f, accA = 0f;
                for (var sy = 0; sy < 2; sy++)
                {
                    var py = y + subOff[sy];
                    var ny = (py - cy) / s;
                    for (var sx = 0; sx < 2; sx++)
                    {
                        var px = x + subOff[sx];
                        var nx = (px - cx) / s;
                        var ax = MathF.Abs(nx);

                        var d = EvalProShellSdf(ax, ny);
                        if (d >= aaWidth * 0.65f)
                        {
                            continue;
                        }

                        var cov = Math.Clamp(0.5f - d / aaWidth, 0f, 1f);
                        if (cov <= 0.001f)
                        {
                            continue;
                        }

                        // Soft vertical matte 3D lighting across the unified shell
                        var vT = Math.Clamp((ny + 0.26f) / 0.56f, 0f, 1f);
                        var shellCol = Rgba.Blend(topHighlight, lowerShade, vT * 0.85f);

                        // Subtle rounded specular sheen near upper center
                        var domeGlow = Math.Clamp(1.0f - MathF.Sqrt(ax * ax * 3.8f + (ny + 0.16f) * (ny + 0.16f) * 9.0f), 0f, 1f);
                        shellCol = Rgba.Blend(shellCol, new Rgba(0xFF, 0xFF, 0xFF), domeGlow * (isLightShell ? 0.06f : 0.055f));

                        // Grip contour shading / Switch 1 Pro two-tone grip sleeves (sits cleanly outside controls)
                        var seam = ax - 0.228f - (ny + 0.02f) * 0.24f;
                        if (seam > -0.028f && !isGameCube)
                        {
                            var gripBlend = Math.Clamp((seam + 0.028f) / 0.036f, 0f, 1f);
                            var targetGrip = Rgba.Blend(gripSleeve, new Rgba(0x00, 0x00, 0x00), vT * 0.22f);
                            shellCol = Rgba.Blend(shellCol, targetGrip, isPro2 ? gripBlend * 0.48f : gripBlend * 0.86f);
                        }

                        // Pro Controller 2 signature pearl-silver upper bumper deck masked cleanly inside shell
                        if (isPro2)
                        {
                            var deckBottom = -0.194f + 0.22f * ax * ax;
                            if (ny < deckBottom + 0.018f && ax < 0.305f)
                            {
                                var deckYMask = Math.Clamp((deckBottom + 0.010f - ny) / 0.018f, 0f, 1f);
                                var deckXMask = Math.Clamp((0.302f - ax) / 0.038f, 0f, 1f);
                                var deckMask = deckYMask * deckXMask;
                                var deckT = Math.Clamp((ny + 0.265f) / 0.095f, 0f, 1f);
                                var deckCol = Rgba.Blend(pro2Deck, pro2DeckShade, deckT);
                                shellCol = Rgba.Blend(shellCol, deckCol, deckMask * 0.96f);
                            }
                        }

                        // Crisp outer rim highlight only (zero internal seams crossing grips)
                        float pr = shellCol.R, pg = shellCol.G, pb = shellCol.B;
                        if (d > -rimThickness * 1.4f && d < rimThickness * 0.5f)
                        {
                            var rimT = Math.Clamp(1.0f - MathF.Abs(d + rimThickness * 0.45f) / (rimThickness * 0.95f), 0f, 1f);
                            var ra = (rimColor.A / 255f) * rimT;
                            pr = pr * (1f - ra) + rimColor.R * ra;
                            pg = pg * (1f - ra) + rimColor.G * ra;
                            pb = pb * (1f - ra) + rimColor.B * ra;
                        }

                        accR += pr * cov;
                        accG += pg * cov;
                        accB += pb * cov;
                        accA += cov;
                    }
                }

                if (accA > 0.001f)
                {
                    var avgA = accA * 0.25f;
                    var finalCol = new Rgba(
                        (byte)Math.Clamp(MathF.Round(accR / accA), 0, 255),
                        (byte)Math.Clamp(MathF.Round(accG / accA), 0, 255),
                        (byte)Math.Clamp(MathF.Round(accB / accA), 0, 255),
                        (byte)Math.Clamp(MathF.Round(avgA * 255f), 0, 255));
                    BlendPixel(buf, w, h, x, y, finalCol);
                }
            }
        }

        // Left & Right concave analog sticks with recessed wells and metallic rim rings
        DrawProAnalogStick(buf, w, h, cx - 0.172f * s, cy - 0.082f * s, s, isPro2, isGameCube);
        DrawProAnalogStick(buf, w, h, cx + 0.095f * s, cy + 0.042f * s, s, isPro2, isGameCube);

        // Crisp beveled cross D-pad
        var dpadX = cx - 0.098f * s;
        var dpadY = cy + 0.042f * s;
        var dpadSpan = 0.112f * s;
        var dpadArm = 0.038f * s;
        var dpadWell = new Rgba(0x14, 0x16, 0x1B, 220);
        var dpadCol = button.Luminance > 0.45f
            ? Rgba.Blend(button, new Rgba(0x4A, 0x50, 0x5C), 0.45f)
            : new Rgba(0x6E, 0x75, 0x82);
        var dpadHighlight = Rgba.Blend(dpadCol, new Rgba(0xFF, 0xFF, 0xFF), 0.20f);
        FillRoundedRect(buf, w, h, dpadX, dpadY + 0.6f, dpadSpan + 1.0f, dpadArm + 1.0f, 1.0f, dpadWell);
        FillRoundedRect(buf, w, h, dpadX, dpadY + 0.6f, dpadArm + 1.0f, dpadSpan + 1.0f, 1.0f, dpadWell);
        FillRoundedRect(buf, w, h, dpadX, dpadY, dpadSpan, dpadArm, 0.8f, dpadCol);
        FillRoundedRect(buf, w, h, dpadX, dpadY, dpadArm, dpadSpan, 0.8f, dpadCol);
        FillCircle(buf, w, h, dpadX, dpadY, dpadArm * 0.28f, dpadHighlight);

        // Clean ABXY diamond cluster
        var abxyX = cx + 0.176f * s;
        var abxyY = cy - 0.082f * s;
        var btnOff = 0.052f * s;
        var btnR = 0.024f * s;
        var faceBase = button.Luminance < 0.55f ? Rgba.Blend(button, new Rgba(0xE8, 0xEC, 0xF2), 0.55f) : button;
        var btnWell = new Rgba(0x12, 0x14, 0x18, 225);
        var colX = faceBase;
        var colY = faceBase;
        var colA = isGameCube ? new Rgba(0x2C, 0xC8, 0x66) : faceBase;
        var colB = isGameCube ? new Rgba(0xEF, 0x44, 0x44) : faceBase;

        DrawProFaceButton(buf, w, h, abxyX, abxyY - btnOff, btnR, colX, btnWell); // X (top)
        DrawProFaceButton(buf, w, h, abxyX - btnOff, abxyY, btnR, colY, btnWell); // Y (left)
        DrawProFaceButton(buf, w, h, abxyX + btnOff, abxyY, btnR, colA, btnWell); // A (right)
        DrawProFaceButton(buf, w, h, abxyX, abxyY + btnOff, btnR, colB, btnWell); // B (bottom)

        // Subtle center micro-buttons: -, +, Capture, Home, and Pro 2 C button
        var microCol = isLightShell ? new Rgba(0x2E, 0x33, 0x3C, 220) : new Rgba(0x88, 0x90, 0x9D, 215);
        var homeCol = isLightShell ? new Rgba(0x3A, 0x40, 0x4A, 235) : new Rgba(0x6E, 0x76, 0x84, 235);
        var mpY = cy - 0.132f * s;
        FillRoundedRect(buf, w, h, cx - 0.062f * s, mpY, 0.032f * s, MathF.Max(1.1f, 0.014f * s), 0.6f, microCol);
        FillRoundedRect(buf, w, h, cx + 0.062f * s, mpY, 0.032f * s, MathF.Max(1.1f, 0.014f * s), 0.6f, microCol);
        FillRoundedRect(buf, w, h, cx + 0.062f * s, mpY, MathF.Max(1.1f, 0.014f * s), 0.032f * s, 0.6f, microCol);

        var chY = cy - 0.082f * s;
        FillRoundedRect(buf, w, h, cx - 0.036f * s, chY, 0.026f * s, 0.026f * s, 0.8f, microCol);
        FillCircle(buf, w, h, cx + 0.036f * s, chY, 0.016f * s, homeCol);
        FillCircle(buf, w, h, cx + 0.036f * s, chY, 0.009f * s, Rgba.Blend(homeCol, new Rgba(0x10, 0x12, 0x16), 0.45f));

        if (isPro2)
        {
            FillRoundedRect(buf, w, h, cx, cy - 0.040f * s, 0.028f * s, 0.028f * s, 0.008f * s, Rgba.Blend(microCol, new Rgba(0xC8, 0xCE, 0xD8), 0.35f));
        }
    }

    private static void DrawProAnalogStick(byte[] buf, int w, int h, float sx, float sy, float s, bool isPro2, bool isGameCube)
    {
        var wellR = 0.072f * s;
        var rimR = 0.058f * s;
        var capR = 0.045f * s;
        FillCircle(buf, w, h, sx, sy, wellR, new Rgba(0x14, 0x16, 0x1B, 255));
        var rimCol = isGameCube
            ? new Rgba(0x4E, 0x54, 0x62, 255)
            : isPro2 ? new Rgba(0x3C, 0x42, 0x4D, 255) : new Rgba(0x38, 0x3E, 0x48, 255);
        FillCircle(buf, w, h, sx, sy, rimR, rimCol);
        FillCircle(buf, w, h, sx, sy, capR, new Rgba(0x20, 0x24, 0x2C, 255));
        // Subtle concave top edge highlight
        FillCircle(buf, w, h, sx, sy - 0.005f * s, capR * 0.62f, new Rgba(0x2A, 0x2F, 0x39, 175));
    }

    private static void DrawProFaceButton(byte[] buf, int w, int h, float bx, float by, float r, Rgba face, Rgba well)
    {
        FillCircle(buf, w, h, bx, by + 0.45f, r * 1.18f, well);
        FillCircle(buf, w, h, bx, by, r, face);
        FillCircle(buf, w, h, bx, by - r * 0.24f, r * 0.55f, Rgba.Blend(face, new Rgba(0xFF, 0xFF, 0xFF), 0.22f) with { A = 120 });
    }

    private static float EvalProShellSdf(float ax, float ny)
    {
        var dBody = SdRoundedBox(ax, ny + 0.068f, 0.280f, 0.195f, 0.130f);
        var dGrip = SdTaperedCapsule(ax, ny, 0.242f, -0.088f, 0.124f, 0.328f, 0.232f, 0.084f);
        var d = SmoothMin(dBody, dGrip, 0.062f);
        var dArch = -(MathF.Sqrt(ax * ax + (ny - 0.300f) * (ny - 0.300f)) - 0.172f);
        return SmoothMax(d, dArch, 0.042f);
    }

    private static float SdTaperedCapsule(float px, float py, float ax, float ay, float ra, float bx, float by, float rb)
    {
        var bax = bx - ax;
        var bay = by - ay;
        var denom = MathF.Max(bax * bax + bay * bay, 0.0001f);
        var t = Math.Clamp(((px - ax) * bax + (py - ay) * bay) / denom, 0f, 1f);
        var dx = px - (ax + bax * t);
        var dy = py - (ay + bay * t);
        var r = ra + (rb - ra) * t;
        return MathF.Sqrt(dx * dx + dy * dy) - r;
    }

    private static float SmoothMin(float a, float b, float k)
    {
        var h = Math.Clamp(0.5f + 0.5f * (b - a) / k, 0f, 1f);
        return b + (a - b) * h - k * h * (1f - h);
    }

    private static float SmoothMax(float a, float b, float k) => -SmoothMin(-a, -b, k);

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
