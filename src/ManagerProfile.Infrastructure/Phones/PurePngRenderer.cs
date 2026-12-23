using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Phones;

/// <summary>
/// Dependency-free pure C# PNG encoder and mobile screen frame renderer (8-bit RGBA).
/// Works identically on Linux headless Docker, Windows, and macOS without Skia/X11.
/// </summary>
internal static class PurePngRenderer
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static byte[] RenderDeviceFrame(
        MobileDeviceSpec spec,
        PhoneStatus status,
        PhoneScreenOrientation orientation,
        PhoneTelemetry telemetry,
        IReadOnlyList<InstalledPhoneApp> apps,
        string? lastActionText,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(spec);

        // Choose compact crisp frame resolution preserving device aspect ratio.
        var (baseW, baseH) = ComputeFrameSize(spec.ScreenWidth, spec.ScreenHeight, orientation);
        var canvas = new PixelCanvas(baseW, baseH);
        var isIos = spec.OsType == PhoneOsType.iOS;

        // Background wallpaper gradient
        if (isIos)
        {
            canvas.FillVerticalGradient(
                new Rgba(18, 28, 56),
                new Rgba(58, 72, 138));
            canvas.FillCircle(baseW / 3, baseH / 3, Math.Min(baseW, baseH) / 3, new Rgba(124, 92, 232, 65));
            canvas.FillCircle((baseW * 3) / 4, (baseH * 2) / 3, Math.Min(baseW, baseH) / 3, new Rgba(46, 184, 224, 55));
        }
        else
        {
            canvas.FillVerticalGradient(
                new Rgba(12, 35, 42),
                new Rgba(24, 92, 108));
            canvas.FillCircle((baseW * 2) / 3, baseH / 4, Math.Min(baseW, baseH) / 3, new Rgba(52, 211, 153, 55));
            canvas.FillCircle(baseW / 4, (baseH * 3) / 4, Math.Min(baseW, baseH) / 3, new Rgba(59, 130, 246, 50));
        }

        // Outer subtle bezel border
        canvas.StrokeRect(0, 0, baseW, baseH, 3, new Rgba(15, 23, 42));

        // Status bar
        const int statusBarH = 28;
        canvas.FillRect(3, 3, baseW - 6, statusBarH, new Rgba(0, 0, 0, 95));
        var timeText = nowUtc.ToString("HH:mm");
        canvas.DrawText(timeText, 12, 11, new Rgba(248, 250, 252), scale: 1);

        // Notch / Dynamic Island / Punch-hole
        if (orientation == PhoneScreenOrientation.Portrait)
        {
            if (isIos)
            {
                var islandW = Math.Clamp(baseW / 4, 60, 100);
                canvas.FillRoundedRect((baseW - islandW) / 2, 7, islandW, 18, 9, new Rgba(10, 12, 18));
            }
            else
            {
                canvas.FillCircle(baseW / 2, 15, 5, new Rgba(10, 12, 18));
            }
        }

        // Carrier, signal & battery on right side of status bar
        var rightInfo = $"{telemetry.NetworkType} {telemetry.BatteryPercent}%{(telemetry.IsCharging ? "+" : "")}";
        var rightW = rightInfo.Length * 6;
        canvas.DrawText(rightInfo, Math.Max(60, baseW - rightW - 14), 11, new Rgba(226, 232, 240), scale: 1);

        // Device info card
        var cardX = 14;
        var cardY = statusBarH + 14;
        var cardW = baseW - 28;
        var cardH = orientation == PhoneScreenOrientation.Portrait ? 92 : 66;
        canvas.FillRoundedRect(cardX, cardY, cardW, cardH, 12, new Rgba(15, 23, 42, 175));
        canvas.StrokeRect(cardX, cardY, cardW, cardH, 1, new Rgba(148, 163, 184, 90));

        var statusColor = status switch
        {
            PhoneStatus.Running => new Rgba(52, 211, 153),
            PhoneStatus.Booting or PhoneStatus.Rebooting => new Rgba(251, 191, 36),
            PhoneStatus.Error => new Rgba(248, 113, 113),
            _ => new Rgba(148, 163, 184),
        };
        canvas.FillCircle(cardX + 14, cardY + 16, 4, statusColor);
        canvas.DrawText(Truncate($"{spec.DeviceName}", (cardW - 38) / 6), cardX + 26, cardY + 12, new Rgba(255, 255, 255), 1);

        var osLabel = isIos ? $"iOS {spec.OsVersion} ({spec.ModelIdentifier})" : $"Android {spec.OsVersion} | {spec.Brand}";
        canvas.DrawText(Truncate(osLabel, (cardW - 24) / 6), cardX + 12, cardY + 28, new Rgba(186, 230, 253), 1);

        var hwLine = $"CPU {telemetry.CpuPercent:0}%  RAM {telemetry.RamUsedMb}/{telemetry.RamTotalMb}MB  {status}";
        canvas.DrawText(Truncate(hwLine, (cardW - 24) / 6), cardX + 12, cardY + 44, new Rgba(203, 213, 225), 1);

        if (cardH >= 84)
        {
            var resLine = $"{spec.ScreenWidth}x{spec.ScreenHeight} {orientation} | {spec.CarrierName}";
            canvas.DrawText(Truncate(resLine, (cardW - 24) / 6), cardX + 12, cardY + 62, new Rgba(148, 163, 184), 1);
            var idLine = isIos ? $"UDID: {Truncate(spec.Udid ?? "-", 18)}" : $"IMEI: {spec.Imei ?? "-"}";
            canvas.DrawText(Truncate(idLine, (cardW - 24) / 6), cardX + 12, cardY + 76, new Rgba(148, 163, 184), 1);
        }

        // App icon grid
        var gridTop = cardY + cardH + 20;
        var cols = orientation == PhoneScreenOrientation.Portrait ? 3 : 6;
        var cellW = (baseW - 28) / cols;
        var tileSize = Math.Clamp(Math.Min(cellW - 24, 48), 32, 48);
        var maxApps = Math.Min(apps.Count, cols * (orientation == PhoneScreenOrientation.Portrait ? 3 : 2));

        Rgba[] tilePalette =
        [
            new(59, 130, 246),
            new(16, 185, 129),
            new(245, 158, 11),
            new(139, 92, 246),
            new(236, 72, 153),
            new(20, 184, 166),
        ];

        for (var i = 0; i < maxApps; i++)
        {
            var app = apps[i];
            var col = i % cols;
            var row = i / cols;
            var x = 14 + (col * cellW) + ((cellW - tileSize) / 2);
            var y = gridTop + (row * (tileSize + 24));
            if (y + tileSize + 28 > baseH - 40)
            {
                break;
            }

            var tileColor = tilePalette[i % tilePalette.Length];
            canvas.FillRoundedRect(x, y, tileSize, tileSize, isIos ? 10 : 12, tileColor);
            var initials = app.DisplayName.Length >= 2
                ? app.DisplayName[..2].ToUpperInvariant()
                : app.DisplayName.ToUpperInvariant();
            canvas.DrawText(initials, x + ((tileSize - (initials.Length * 12)) / 2), y + ((tileSize - 14) / 2), new Rgba(255, 255, 255), 2);
            var label = Truncate(app.DisplayName, Math.Max(4, cellW / 6));
            canvas.DrawText(label, 14 + (col * cellW) + Math.Max(0, (cellW - (label.Length * 6)) / 2), y + tileSize + 5, new Rgba(241, 245, 249), 1);
        }

        // Last input action banner
        if (!string.IsNullOrWhiteSpace(lastActionText))
        {
            var bannerY = baseH - 58;
            canvas.FillRoundedRect(14, bannerY, baseW - 28, 22, 6, new Rgba(15, 23, 42, 195));
            canvas.DrawText(Truncate(lastActionText, (baseW - 44) / 6), 22, bannerY + 7, new Rgba(125, 211, 252), 1);
        }

        // Bottom navigation bar
        var navY = baseH - 28;
        canvas.FillRect(3, navY, baseW - 6, 25, new Rgba(0, 0, 0, 120));
        if (isIos)
        {
            var barW = Math.Clamp(baseW / 3, 72, 140);
            canvas.FillRoundedRect((baseW - barW) / 2, baseH - 13, barW, 4, 2, new Rgba(248, 250, 252));
        }
        else
        {
            var cx = baseW / 2;
            canvas.DrawText("<", cx - 56, navY + 9, new Rgba(226, 232, 240), 1);
            canvas.FillCircle(cx, navY + 12, 5, new Rgba(226, 232, 240));
            canvas.StrokeRect(cx + 48, navY + 7, 10, 10, 1, new Rgba(226, 232, 240));
        }

        return EncodePng(canvas.Width, canvas.Height, canvas.Pixels);
    }

    private static (int Width, int Height) ComputeFrameSize(int screenW, int screenH, PhoneScreenOrientation orientation)
    {
        if (screenW <= 0 || screenH <= 0)
        {
            return orientation == PhoneScreenOrientation.Portrait ? (320, 680) : (680, 320);
        }

        var w = Math.Min(screenW, screenH);
        var h = Math.Max(screenW, screenH);
        const int targetShortSide = 320;
        var scale = (double)targetShortSide / w;
        var scaledLong = Math.Clamp((int)Math.Round(h * scale), 420, 760);

        return orientation == PhoneScreenOrientation.Portrait
            ? (targetShortSide, scaledLong)
            : (scaledLong, targetShortSide);
    }

    private static string Truncate(string text, int maxChars)
    {
        if (maxChars <= 0 || string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Length <= maxChars ? text : text[..Math.Max(1, maxChars - 1)] + ".";
    }

    private static byte[] EncodePng(int width, int height, byte[] rgbaPixels)
    {
        var rawStride = 1 + (width * 4);
        var rawData = new byte[rawStride * height];
        for (var y = 0; y < height; y++)
        {
            var dstOffset = y * rawStride;
            rawData[dstOffset] = 0; // Filter type 0 (None)
            Buffer.BlockCopy(rgbaPixels, y * width * 4, rawData, dstOffset + 1, width * 4);
        }

        byte[] compressed;
        using (var compressedStream = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressedStream, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(rawData, 0, rawData.Length);
            }

            compressed = compressedStream.ToArray();
        }

        using var output = new MemoryStream();
        output.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8; // Bit depth
        ihdr[9] = 6; // Color type: RGBA
        ihdr[10] = 0; // Compression
        ihdr[11] = 0; // Filter
        ihdr[12] = 0; // Interlace
        WriteChunk(output, "IHDR", ihdr);
        WriteChunk(output, "IDAT", compressed);
        WriteChunk(output, "IEND", []);

        return output.ToArray();
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> lengthBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthBytes, data.Length);
        output.Write(lengthBytes);

        var typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);

        var crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320U ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFU;
        foreach (var b in type)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (var b in data)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFU;
    }

    private readonly record struct Rgba(byte R, byte G, byte B, byte A = 255);

    private sealed class PixelCanvas(int width, int height)
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public byte[] Pixels { get; } = new byte[width * height * 4];

        public void BlendPixel(int x, int y, Rgba color)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height || color.A == 0)
            {
                return;
            }

            var idx = ((y * Width) + x) * 4;
            if (color.A == 255)
            {
                Pixels[idx] = color.R;
                Pixels[idx + 1] = color.G;
                Pixels[idx + 2] = color.B;
                Pixels[idx + 3] = 255;
                return;
            }

            var alpha = color.A / 255.0;
            var inv = 1.0 - alpha;
            Pixels[idx] = (byte)Math.Clamp((color.R * alpha) + (Pixels[idx] * inv), 0, 255);
            Pixels[idx + 1] = (byte)Math.Clamp((color.G * alpha) + (Pixels[idx + 1] * inv), 0, 255);
            Pixels[idx + 2] = (byte)Math.Clamp((color.B * alpha) + (Pixels[idx + 2] * inv), 0, 255);
            Pixels[idx + 3] = 255;
        }

        public void FillVerticalGradient(Rgba top, Rgba bottom)
        {
            for (var y = 0; y < Height; y++)
            {
                var t = Height <= 1 ? 0.0 : (double)y / (Height - 1);
                var c = new Rgba(
                    (byte)(top.R + ((bottom.R - top.R) * t)),
                    (byte)(top.G + ((bottom.G - top.G) * t)),
                    (byte)(top.B + ((bottom.B - top.B) * t)),
                    255);
                for (var x = 0; x < Width; x++)
                {
                    var idx = ((y * Width) + x) * 4;
                    Pixels[idx] = c.R;
                    Pixels[idx + 1] = c.G;
                    Pixels[idx + 2] = c.B;
                    Pixels[idx + 3] = 255;
                }
            }
        }

        public void FillRect(int x, int y, int w, int h, Rgba color)
        {
            for (var py = y; py < y + h; py++)
            {
                for (var px = x; px < x + w; px++)
                {
                    BlendPixel(px, py, color);
                }
            }
        }

        public void StrokeRect(int x, int y, int w, int h, int thickness, Rgba color)
        {
            FillRect(x, y, w, thickness, color);
            FillRect(x, y + h - thickness, w, thickness, color);
            FillRect(x, y, thickness, h, color);
            FillRect(x + w - thickness, y, thickness, h, color);
        }

        public void FillRoundedRect(int x, int y, int w, int h, int radius, Rgba color)
        {
            var r = Math.Min(radius, Math.Min(w, h) / 2);
            var rSq = r * r;
            for (var py = y; py < y + h; py++)
            {
                for (var px = x; px < x + w; px++)
                {
                    var dx = 0;
                    var dy = 0;
                    if (px < x + r) dx = (x + r) - px;
                    else if (px >= x + w - r) dx = px - (x + w - r - 1);

                    if (py < y + r) dy = (y + r) - py;
                    else if (py >= y + h - r) dy = py - (y + h - r - 1);

                    if ((dx * dx) + (dy * dy) <= rSq)
                    {
                        BlendPixel(px, py, color);
                    }
                }
            }
        }

        public void FillCircle(int cx, int cy, int radius, Rgba color)
        {
            var rSq = radius * radius;
            for (var py = cy - radius; py <= cy + radius; py++)
            {
                for (var px = cx - radius; px <= cx + radius; px++)
                {
                    var dx = px - cx;
                    var dy = py - cy;
                    if ((dx * dx) + (dy * dy) <= rSq)
                    {
                        BlendPixel(px, py, color);
                    }
                }
            }
        }

        public void DrawText(string text, int x, int y, Rgba color, int scale)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            var cursorX = x;
            foreach (var ch in text)
            {
                var glyph = GetGlyph(ch);
                for (var row = 0; row < 7; row++)
                {
                    var bits = glyph[row];
                    for (var col = 0; col < 5; col++)
                    {
                        if ((bits & (1 << (4 - col))) != 0)
                        {
                            FillRect(cursorX + (col * scale), y + (row * scale), scale, scale, color);
                        }
                    }
                }

                cursorX += 6 * scale;
            }
        }
    }

    private static byte[] GetGlyph(char ch)
    {
        var upper = char.ToUpperInvariant(ch);
        return Font5x7.TryGetValue(upper, out var glyph) ? glyph : Font5x7[' '];
    }

    // Compact 5x7 ASCII bitmap font (each byte encodes 5 pixels, MSB left).
    private static readonly Dictionary<char, byte[]> Font5x7 = new()
    {
        [' '] = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
        ['0'] = [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        ['1'] = [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        ['2'] = [0x0E, 0x11, 0x01, 0x06, 0x08, 0x10, 0x1F],
        ['3'] = [0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E],
        ['4'] = [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        ['5'] = [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        ['6'] = [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        ['7'] = [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        ['8'] = [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        ['9'] = [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        ['A'] = [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        ['B'] = [0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E],
        ['C'] = [0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E],
        ['D'] = [0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C],
        ['E'] = [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F],
        ['F'] = [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        ['G'] = [0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F],
        ['H'] = [0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        ['I'] = [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        ['J'] = [0x07, 0x02, 0x02, 0x02, 0x02, 0x12, 0x0C],
        ['K'] = [0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11],
        ['L'] = [0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F],
        ['M'] = [0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11],
        ['N'] = [0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11],
        ['O'] = [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        ['P'] = [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        ['Q'] = [0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D],
        ['R'] = [0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11],
        ['S'] = [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        ['T'] = [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        ['U'] = [0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        ['V'] = [0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04],
        ['W'] = [0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11],
        ['X'] = [0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11],
        ['Y'] = [0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04],
        ['Z'] = [0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F],
        [':'] = [0x00, 0x04, 0x04, 0x00, 0x04, 0x04, 0x00],
        ['.'] = [0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C],
        [','] = [0x00, 0x00, 0x00, 0x00, 0x04, 0x04, 0x08],
        ['-'] = [0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00],
        ['+'] = [0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00],
        ['/'] = [0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10],
        ['|'] = [0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        ['%'] = [0x19, 0x19, 0x02, 0x04, 0x08, 0x13, 0x13],
        ['('] = [0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02],
        [')'] = [0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08],
        ['<'] = [0x02, 0x04, 0x08, 0x10, 0x08, 0x04, 0x02],
        ['>'] = [0x08, 0x04, 0x02, 0x01, 0x02, 0x04, 0x08],
        ['_'] = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F],
    };
}
