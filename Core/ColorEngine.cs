using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Newtonsoft.Json;
using SharpHook.Native;
using SkiaSharp;

namespace AizoAutoDraw.Core;

public enum AutoColorMode
{
    PaletteSwatches = 0,
    QuantizeHex = 1
}

public enum BwProcessMode
{
    AdaptiveSketch = 0,
    StandardThreshold = 1,
    PhotoToLineart = 2
}

public enum MacroActionType
{
    LeftClick,
    RightClick,
    MoveTo,
    WriteText,
    KeyDown,
    KeyUp
}

public class MacroAction
{
    public MacroActionType Type { get; set; }
    public Vector2? Position { get; set; }
    public string? Text { get; set; }
    public int DelayMs { get; set; } = 50;

    public string DisplayText => Type switch
    {
        MacroActionType.LeftClick => $"Left Click @ ({(int)(Position?.X ?? 0)}, {(int)(Position?.Y ?? 0)}) · {DelayMs}ms",
        MacroActionType.RightClick => $"Right Click @ ({(int)(Position?.X ?? 0)}, {(int)(Position?.Y ?? 0)}) · {DelayMs}ms",
        MacroActionType.MoveTo => $"Move To @ ({(int)(Position?.X ?? 0)}, {(int)(Position?.Y ?? 0)}) · {DelayMs}ms",
        MacroActionType.WriteText => $"Type \"{Text}\" · {DelayMs}ms",
        MacroActionType.KeyDown => $"Key Down {Text} · {DelayMs}ms",
        MacroActionType.KeyUp => $"Key Up {Text} · {DelayMs}ms",
        _ => Type.ToString()
    };

    public MacroAction CloneWithColor(SKColor color)
    {
        return new MacroAction
        {
            Type = Type,
            Position = Position,
            Text = Type == MacroActionType.WriteText && !string.IsNullOrEmpty(Text)
                ? ColorEngine.FormatColorTokens(Text, color)
                : Text,
            DelayMs = DelayMs
        };
    }

    public async Task ExecuteAsync(bool humanize = false, double humanizeStrength = 0.5, Random? rng = null)
    {
        switch (Type)
        {
            case MacroActionType.LeftClick when Position.HasValue:
                await NativeInput.ReliableClickAt(
                    (int)Position.Value.X,
                    (int)Position.Value.Y,
                    right: false,
                    holdMs: 45,
                    humanize: humanize,
                    humanizeStrength: humanizeStrength,
                    rng: rng);
                break;
            case MacroActionType.RightClick when Position.HasValue:
                await NativeInput.ReliableClickAt(
                    (int)Position.Value.X,
                    (int)Position.Value.Y,
                    right: true,
                    holdMs: 45,
                    humanize: humanize,
                    humanizeStrength: humanizeStrength,
                    rng: rng);
                break;
            case MacroActionType.MoveTo when Position.HasValue:
                if (humanize)
                {
                    await NativeInput.MoveHumanizedToAsync(
                        (int)Position.Value.X,
                        (int)Position.Value.Y,
                        humanizeStrength,
                        rng);
                    await NativeInput.WaitMs(14.0 + (rng ?? Random.Shared).NextDouble() * 14.0);
                }
                else
                {
                    NativeInput.MoveTo((int)Position.Value.X, (int)Position.Value.Y);
                    await NativeInput.WaitMs(20);
                }
                break;
            case MacroActionType.WriteText:
                NativeInput.TypeTextHardware(Text, humanize, humanizeStrength, rng);
                break;
            case MacroActionType.KeyDown when !string.IsNullOrEmpty(Text) && Enum.TryParse(Text, true, out KeyCode downKey):
                NativeInput.SendKeyDown(downKey);
                break;
            case MacroActionType.KeyUp when !string.IsNullOrEmpty(Text) && Enum.TryParse(Text, true, out KeyCode upKey):
                NativeInput.SendKeyUp(upKey);
                break;
        }
    }
}

public class PaletteSwatch
{
    public byte R { get; set; }
    public byte G { get; set; }
    public byte B { get; set; }
    public int X { get; set; }
    public int Y { get; set; }

    [JsonIgnore]
    public string Hex => $"{R:X2}{G:X2}{B:X2}";

    [JsonIgnore]
    public string DisplayHex => $"#{Hex}";

    [JsonIgnore]
    public string CoordsText => $"({X}, {Y})";

    [JsonIgnore]
    public IBrush SwatchBrush => new SolidColorBrush(Color.FromRgb(R, G, B));
}

public class ColorLayer : INotifyPropertyChanged, IDisposable
{
    private bool _isEnabled = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public SKColor Color { get; set; }
    public SKBitmap MaskBitmap { get; set; } = null!;
    public int PixelCount { get; set; }
    public int StrokeCount { get; set; }
    public TimeSpan EstimatedDuration { get; set; }
    public Vector2? SwatchPosition { get; set; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            }
        }
    }

    public string Hex => $"{Color.Red:X2}{Color.Green:X2}{Color.Blue:X2}";
    public string DisplayHex => $"#{Hex}";
    public string DisplayText
    {
        get
        {
            if (StrokeCount > 0 && EstimatedDuration > TimeSpan.Zero)
                return $"#{Hex} ({PixelCount:N0} px · {StrokeCount} st · ~{StrokeEngine.FormatDuration(EstimatedDuration)})";
            if (StrokeCount > 0)
                return $"#{Hex} ({PixelCount:N0} px · {StrokeCount} strokes)";
            return $"#{Hex} ({PixelCount:N0} px)";
        }
    }
    public IBrush SwatchBrush => new SolidColorBrush(Avalonia.Media.Color.FromRgb(Color.Red, Color.Green, Color.Blue));

    public void Dispose() => MaskBitmap?.Dispose();
}

public class AutoColorOptions
{
    public AutoColorMode Mode { get; set; } = AutoColorMode.PaletteSwatches;
    public int QuantizationColors { get; set; } = 16;
    public byte AlphaThreshold { get; set; } = 128;
    public bool SkipNearWhite { get; set; } = true;
    public byte WhiteThreshold { get; set; } = 240;
    public bool AutoSkipBackground { get; set; } = true;
    public int BackgroundTolerance { get; set; } = 22;
    public bool SmoothColors { get; set; } = false;
    public bool MergeSimilarColors { get; set; } = false;
    public int MergeColorThreshold { get; set; } = 28;
    public int MinChunkPixels { get; set; } = 1;
    public int ScanlineStep { get; set; } = 2;
    public bool EnableDithering { get; set; } = false;
    public bool DrawDarkestLast { get; set; } = true;
    public bool UsePerceptualLab { get; set; } = true;
    public int ColorSwitchDelayMs { get; set; } = 250;
    public bool PauseBetweenLayers { get; set; } = false;
    public List<PaletteSwatch> Swatches { get; set; } = new();
}

public class AutoColorResult : IDisposable
{
    public SKBitmap QuantizedPreview { get; set; } = null!;
    public List<ColorLayer> Layers { get; set; } = new();
    public string? DetectedBackgroundHex { get; set; }
    public int AutoSkippedBackgroundPixels { get; set; }

    public void Dispose()
    {
        QuantizedPreview?.Dispose();
        foreach (var layer in Layers)
            layer.Dispose();
        Layers.Clear();
    }
}

public static class ColorEngine
{
    private static readonly double[] SrgbToLinearLut = BuildSrgbToLinearLut();

    private static double[] BuildSrgbToLinearLut()
    {
        var lut = new double[256];
        for (int i = 0; i < 256; i++)
        {
            double v = i / 255.0;
            lut[i] = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return lut;
    }

    private static double SrgbChannelToLinear(double c)
    {
        double v = Math.Clamp(c, 0.0, 255.0) / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static double LabF(double t)
    {
        return t > 0.008856451679035631 ? Math.Cbrt(t) : (7.787037037037037 * t) + (16.0 / 116.0);
    }

    private static (double L, double A, double B) LinearRgbToLab(double rl, double gl, double bl)
    {
        double x = (0.4124564 * rl + 0.3575761 * gl + 0.1804375 * bl) / 0.95047;
        double y = 0.2126729 * rl + 0.7151522 * gl + 0.0721750 * bl;
        double z = (0.0193339 * rl + 0.1191920 * gl + 0.9503041 * bl) / 1.08883;

        double fx = LabF(x);
        double fy = LabF(y);
        double fz = LabF(z);

        return (116.0 * fy - 16.0, 500.0 * (fx - fy), 200.0 * (fy - fz));
    }

    public static (double L, double A, double B) RgbToLab(byte r, byte g, byte b)
    {
        return LinearRgbToLab(SrgbToLinearLut[r], SrgbToLinearLut[g], SrgbToLinearLut[b]);
    }

    private static (double L, double A, double B) RgbToLab(double r, double g, double b)
    {
        return LinearRgbToLab(SrgbChannelToLinear(r), SrgbChannelToLinear(g), SrgbChannelToLinear(b));
    }

    public static double LabDistanceSq((double L, double A, double B) c1, (double L, double A, double B) c2)
    {
        double dL = c1.L - c2.L;
        double dA = c1.A - c2.A;
        double dB = c1.B - c2.B;
        return dL * dL + dA * dA + dB * dB;
    }

    private readonly struct PaletteEntry
    {
        public readonly byte R;
        public readonly byte G;
        public readonly byte B;
        public readonly double L;
        public readonly double A;
        public readonly double LabB;
        public readonly Vector2? SwatchPos;

        public PaletteEntry(byte r, byte g, byte b, Vector2? swatchPos)
        {
            R = r;
            G = g;
            B = b;
            (L, A, LabB) = RgbToLab(r, g, b);
            SwatchPos = swatchPos;
        }
    }

    public static Bitmap ToAvaloniaBitmap(this SKBitmap bitmap)
    {
        using var ms = new MemoryStream();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        data.SaveTo(ms);
        ms.Seek(0, SeekOrigin.Begin);
        return new Bitmap(ms);
    }

    public static SKBitmap EnsureBgra8888(SKBitmap source)
    {
        if (source.ColorType == SKColorType.Bgra8888 && source.AlphaType == SKAlphaType.Premul)
            return source.Copy();

        var converted = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(converted);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(source, 0, 0);
        return converted;
    }

    public static double ColorDistanceSq(double r1, double g1, double b1, double r2, double g2, double b2)
    {
        double rMean = (r1 + r2) * 0.5;
        double dr = r1 - r2;
        double dg = g1 - g2;
        double db = b1 - b2;
        return (2.0 + rMean / 256.0) * dr * dr + 4.0 * dg * dg + (2.0 + (255.0 - rMean) / 256.0) * db * db;
    }

    public static bool AreColorsSimilar(SKColor a, SKColor b, int threshold = 28)
    {
        int clamped = Math.Clamp(threshold, 5, 100);
        double maxDist = clamped * 3.0;
        return ColorDistanceSq(a.Red, a.Green, a.Blue, b.Red, b.Green, b.Blue) <= maxDist * maxDist;
    }

    public static string FormatColorTokens(string template, SKColor color)
    {
        string hex = $"{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
        return template
            .Replace("{#colorHex}", $"#{hex}")
            .Replace("{colorHex}", hex)
            .Replace("{r}", color.Red.ToString())
            .Replace("{g}", color.Green.ToString())
            .Replace("{b}", color.Blue.ToString());
    }

    public static unsafe SKBitmap ResizeWithSketchSharpening(SKBitmap source, int width, int height)
    {
        int targetW = Math.Max(1, width);
        int targetH = Math.Max(1, height);

        using var working = EnsureBgra8888(source);
        var info = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
        var resized = working.Resize(info, SKFilterQuality.High);
        if (resized is null)
        {
            resized = new SKBitmap(info);
            using var canvas = new SKCanvas(resized);
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            canvas.DrawBitmap(working, new SKRect(0, 0, targetW, targetH), paint);
        }

        bool isDownscaling = targetW < source.Width || targetH < source.Height;
        if (!isDownscaling || targetW < 3 || targetH < 3)
            return resized;

        int pixelCount = targetW * targetH;
        byte[] orig = new byte[pixelCount * 4];
        byte* ptr = (byte*)resized.GetPixels().ToPointer();
        System.Runtime.InteropServices.Marshal.Copy((IntPtr)ptr, orig, 0, orig.Length);

        const float amount = 0.65f;
        for (int y = 1; y < targetH - 1; y++)
        {
            int row = y * targetW;
            int rowUp = (y - 1) * targetW;
            int rowDn = (y + 1) * targetW;
            for (int x = 1; x < targetW - 1; x++)
            {
                int cOff = (row + x) * 4;
                if (orig[cOff + 3] == 0) continue;

                int tl = (rowUp + x - 1) * 4;
                int t = (rowUp + x) * 4;
                int tr = (rowUp + x + 1) * 4;
                int l = (row + x - 1) * 4;
                int r = (row + x + 1) * 4;
                int bl = (rowDn + x - 1) * 4;
                int b = (rowDn + x) * 4;
                int br = (rowDn + x + 1) * 4;

                for (int ch = 0; ch < 3; ch++)
                {
                    float center = orig[cOff + ch];
                    float blur = (
                        orig[tl + ch] + 2f * orig[t + ch] + orig[tr + ch] +
                        2f * orig[l + ch] + 4f * center + 2f * orig[r + ch] +
                        orig[bl + ch] + 2f * orig[b + ch] + orig[br + ch]) * (1f / 16f);
                    float sharpened = center + amount * (center - blur);
                    ptr[cOff + ch] = (byte)Math.Clamp((int)Math.Round(sharpened), 0, 255);
                }
            }
        }

        return resized;
    }

    public static unsafe byte ComputeAutoOtsuThreshold(SKBitmap source, byte alphaThreshold = 128)
    {
        if (source is null || source.Width <= 0 || source.Height <= 0)
            return 127;

        using var working = EnsureBgra8888(source);
        int totalPixels = working.Width * working.Height;
        int[] hist = new int[256];
        int validCount = 0;

        byte* srcPtr = (byte*)working.GetPixels().ToPointer();
        for (int i = 0; i < totalPixels; i++)
        {
            int off = i * 4;
            if (srcPtr[off + 3] < alphaThreshold) continue;
            byte b = srcPtr[off];
            byte g = srcPtr[off + 1];
            byte r = srcPtr[off + 2];
            int lum = (int)Math.Clamp(Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);
            hist[lum]++;
            validCount++;
        }

        if (validCount == 0)
            return 127;

        double sumAll = 0.0;
        for (int t = 0; t < 256; t++)
            sumAll += t * (double)hist[t];

        double sumBg = 0.0;
        int weightBg = 0;
        double maxVariance = -1.0;
        int bestThresh = 127;

        for (int t = 0; t < 256; t++)
        {
            weightBg += hist[t];
            if (weightBg == 0) continue;

            int weightFg = validCount - weightBg;
            if (weightFg == 0) break;

            sumBg += t * (double)hist[t];
            double meanBg = sumBg / weightBg;
            double meanFg = (sumAll - sumBg) / weightFg;
            double diff = meanBg - meanFg;
            double variance = (double)weightBg * weightFg * diff * diff;
            if (variance > maxVariance)
            {
                maxVariance = variance;
                bestThresh = t;
            }
        }

        return (byte)Math.Clamp(bestThresh, 24, 240);
    }

    public static unsafe SKBitmap ProcessMonochrome(
        SKBitmap source,
        byte maxThreshold = 127,
        byte alphaThreshold = 128,
        bool invert = false,
        bool outlineOnly = false)
    {
        return ProcessMonochrome(
            source,
            maxThreshold,
            alphaThreshold,
            invert,
            outlineOnly,
            BwProcessMode.StandardThreshold,
            denoiseSpeckles: false);
    }

    public static unsafe SKBitmap ProcessMonochrome(
        SKBitmap source,
        byte maxThreshold,
        byte alphaThreshold,
        bool invert,
        bool outlineOnly,
        BwProcessMode mode,
        bool denoiseSpeckles = true)
    {
        using var working = EnsureBgra8888(source);
        int width = working.Width;
        int height = working.Height;
        int totalPixels = width * height;
        bool[,] binary = new bool[width, height];

        double[] gray = new double[totalPixels];
        bool[] opaque = new bool[totalPixels];

        byte* srcPtr = (byte*)working.GetPixels().ToPointer();
        for (int i = 0; i < totalPixels; i++)
        {
            int off = i * 4;
            byte b = srcPtr[off];
            byte g = srcPtr[off + 1];
            byte r = srcPtr[off + 2];
            byte a = srcPtr[off + 3];
            bool isOpaque = a >= alphaThreshold;
            opaque[i] = isOpaque;
            gray[i] = isOpaque ? (0.299 * r + 0.587 * g + 0.114 * b) : 255.0;
        }

        if (mode == BwProcessMode.StandardThreshold)
        {
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = row + x;
                    bool ink = opaque[idx] && gray[idx] <= maxThreshold;
                    if (invert) ink = !ink;
                    binary[x, y] = ink;
                }
            }
        }
        else if (mode == BwProcessMode.AdaptiveSketch)
        {
            double[] norm = NormalizePaperLuminance(gray, width, height, bgRadius: 18);
            double[] normInteg = BuildIntegralImage(norm, width, height);

            const int localRadius = 7;
            double cSensitivity = Math.Clamp(36.0 - (maxThreshold / 254.0) * 32.0, 4.0, 36.0);
            int darkFloor = Math.Clamp((int)Math.Round(maxThreshold * 0.65), 24, 145);

            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = row + x;
                    double localMean = QueryBoxMean(normInteg, width, height, x, y, localRadius);
                    bool ink = opaque[idx] && ((norm[idx] < localMean - cSensitivity) || (gray[idx] <= darkFloor));
                    if (invert) ink = !ink;
                    binary[x, y] = ink;
                }
            }
        }
        else // BwProcessMode.PhotoToLineart
        {
            double[] norm = NormalizePaperLuminance(gray, width, height, bgRadius: 18);
            double[] unit = new double[totalPixels];
            for (int i = 0; i < totalPixels; i++)
                unit[i] = norm[i] * (1.0 / 255.0);

            const double sigma = 0.85;
            const double kSigma = 1.6;
            const double p = 20.0;
            const double epsilon = 0.03;
            const double phi = 12.0;

            double[] g1 = SeparableGaussianBlur(unit, width, height, sigma);
            double[] g2 = SeparableGaussianBlur(unit, width, height, sigma * kSigma);

            double xdogThresh = Math.Clamp(0.25 + (maxThreshold / 254.0) * 0.55, 0.25, 0.80);
            double darkShadowFloor = Math.Clamp((int)Math.Round(maxThreshold * 0.65), 24, 145) * 0.7;

            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = row + x;
                    double d = (1.0 + p) * g1[idx] - p * g2[idx];
                    double response = d >= epsilon ? 1.0 : 1.0 + Math.Tanh(phi * (d - epsilon));
                    bool ink = opaque[idx] && (response < xdogThresh || gray[idx] <= darkShadowFloor);
                    if (invert) ink = !ink;
                    binary[x, y] = ink;
                }
            }
        }

        if (denoiseSpeckles)
        {
            RemoveIsolatedSpeckles(binary, width, height);
        }

        var output = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        byte* dstPtr = (byte*)output.GetPixels().ToPointer();

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bool ink = binary[x, y];
            if (outlineOnly && ink)
            {
                bool isEdge = x == 0 || y == 0 || x == width - 1 || y == height - 1 ||
                              !binary[x - 1, y] || !binary[x + 1, y] || !binary[x, y - 1] || !binary[x, y + 1];
                ink = isEdge;
            }

            int off = (y * width + x) * 4;
            byte val = ink ? (byte)0 : (byte)255;
            dstPtr[off] = val;
            dstPtr[off + 1] = val;
            dstPtr[off + 2] = val;
            dstPtr[off + 3] = 255;
        }

        return output;
    }

    public static unsafe (byte[,] LightMask, byte[,] BoldMask) ComputeTwoTonePencilMasks(
        SKBitmap source,
        SKBitmap processedMask)
    {
        if (source is null || processedMask is null || processedMask.Width <= 0 || processedMask.Height <= 0)
            return (new byte[0, 0], new byte[0, 0]);

        using var srcWorking = EnsureBgra8888(source);
        using var maskWorking = EnsureBgra8888(processedMask);

        int width = maskWorking.Width;
        int height = maskWorking.Height;
        int srcW = srcWorking.Width;
        int srcH = srcWorking.Height;
        int totalPixels = width * height;

        double[] gray = new double[totalPixels];
        byte* srcPtr = (byte*)srcWorking.GetPixels().ToPointer();
        byte* maskPtr = (byte*)maskWorking.GetPixels().ToPointer();

        for (int y = 0; y < height; y++)
        {
            int sy = srcH == height ? y : Math.Clamp((int)Math.Round(y * (srcH - 1.0) / Math.Max(1, height - 1)), 0, srcH - 1);
            int row = y * width;
            int srcRow = sy * srcW;
            for (int x = 0; x < width; x++)
            {
                int sx = srcW == width ? x : Math.Clamp((int)Math.Round(x * (srcW - 1.0) / Math.Max(1, width - 1)), 0, srcW - 1);
                int sOff = (srcRow + sx) * 4;
                byte a = srcPtr[sOff + 3];
                if (a < 128)
                {
                    gray[row + x] = 255.0;
                }
                else
                {
                    gray[row + x] = 0.299 * srcPtr[sOff + 2] + 0.587 * srcPtr[sOff + 1] + 0.114 * srcPtr[sOff];
                }
            }
        }

        double[] norm = NormalizePaperLuminance(gray, width, height, bgRadius: 18);
        byte[,] lightMask = new byte[width, height];
        byte[,] boldMask = new byte[width, height];

        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int idx = row + x;
                int mOff = idx * 4;
                byte mA = maskPtr[mOff + 3];
                if (mA < 128) continue;

                double mLum = 0.299 * maskPtr[mOff + 2] + 0.587 * maskPtr[mOff + 1] + 0.114 * maskPtr[mOff];
                if (mLum >= 128.0) continue;

                if (norm[idx] >= 150.0)
                    lightMask[x, y] = 1;
                else
                    boldMask[x, y] = 1;
            }
        }

        return (lightMask, boldMask);
    }

    private static double[] BuildIntegralImage(double[] values, int width, int height)
    {
        int stride = width + 1;
        double[] integ = new double[(height + 1) * stride];
        for (int y = 0; y < height; y++)
        {
            double rowSum = 0.0;
            int srcRow = y * width;
            int dstRow = (y + 1) * stride;
            int prevRow = y * stride;
            for (int x = 0; x < width; x++)
            {
                rowSum += values[srcRow + x];
                integ[dstRow + x + 1] = integ[prevRow + x + 1] + rowSum;
            }
        }
        return integ;
    }

    private static double QueryBoxMean(double[] integ, int width, int height, int cx, int cy, int radius)
    {
        int x0 = Math.Max(0, cx - radius);
        int y0 = Math.Max(0, cy - radius);
        int x1 = Math.Min(width - 1, cx + radius);
        int y1 = Math.Min(height - 1, cy + radius);

        int stride = width + 1;
        double sum = integ[(y1 + 1) * stride + (x1 + 1)]
                   - integ[y0 * stride + (x1 + 1)]
                   - integ[(y1 + 1) * stride + x0]
                   + integ[y0 * stride + x0];
        int count = (x1 - x0 + 1) * (y1 - y0 + 1);
        return sum / Math.Max(1, count);
    }

    private static double[] NormalizePaperLuminance(double[] gray, int width, int height, int bgRadius)
    {
        double[] integ = BuildIntegralImage(gray, width, height);
        double[] norm = new double[width * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                double bg = Math.Max(QueryBoxMean(integ, width, height, x, y, bgRadius), 145.0);
                norm[row + x] = Math.Clamp(gray[row + x] / bg * 255.0, 0.0, 255.0);
            }
        }
        return norm;
    }

    private static void RemoveIsolatedSpeckles(bool[,] binary, int width, int height)
    {
        for (int y = 0; y < height; y++)
        {
            int yMin = Math.Max(0, y - 1);
            int yMax = Math.Min(height - 1, y + 1);
            for (int x = 0; x < width; x++)
            {
                if (!binary[x, y]) continue;

                int xMin = Math.Max(0, x - 1);
                int xMax = Math.Min(width - 1, x + 1);
                bool hasNeighbor = false;

                for (int ny = yMin; ny <= yMax && !hasNeighbor; ny++)
                {
                    for (int nx = xMin; nx <= xMax; nx++)
                    {
                        if (nx == x && ny == y) continue;
                        if (binary[nx, ny])
                        {
                            hasNeighbor = true;
                            break;
                        }
                    }
                }

                if (!hasNeighbor)
                    binary[x, y] = false;
            }
        }
    }

    private static double[] SeparableGaussianBlur(double[] input, int width, int height, double sigma)
    {
        int radius = Math.Max(1, (int)Math.Ceiling(sigma * 3.0));
        double[] kernel = new double[radius * 2 + 1];
        double sum = 0.0;
        double invTwoSigmaSq = 1.0 / (2.0 * sigma * sigma);
        for (int i = -radius; i <= radius; i++)
        {
            double w = Math.Exp(-(i * i) * invTwoSigmaSq);
            kernel[i + radius] = w;
            sum += w;
        }
        for (int i = 0; i < kernel.Length; i++)
            kernel[i] /= sum;

        double[] temp = new double[width * height];
        double[] output = new double[width * height];

        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                double acc = 0.0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = Math.Clamp(x + k, 0, width - 1);
                    acc += input[row + sx] * kernel[k + radius];
                }
                temp[row + x] = acc;
            }
        }

        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                double acc = 0.0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = Math.Clamp(y + k, 0, height - 1);
                    acc += temp[sy * width + x] * kernel[k + radius];
                }
                output[row + x] = acc;
            }
        }

        return output;
    }

    public static (bool Detected, SKColor BgColor, int SkippedPixels) ApplyBorderBackgroundSkip(
        byte[] srcR,
        byte[] srcG,
        byte[] srcB,
        bool[] isForeground,
        int width,
        int height,
        int tolerance = 22)
    {
        if (width < 3 || height < 3)
            return (false, SKColors.Empty, 0);

        int tol = Math.Clamp(tolerance, 5, 80);
        var borderIndices = new List<int>(2 * (width + height));
        var opaqueBorder = new List<int>(2 * (width + height));

        for (int x = 0; x < width; x++)
        {
            int top = x;
            borderIndices.Add(top);
            if (isForeground[top]) opaqueBorder.Add(top);

            int bottom = (height - 1) * width + x;
            borderIndices.Add(bottom);
            if (isForeground[bottom]) opaqueBorder.Add(bottom);
        }
        for (int y = 1; y < height - 1; y++)
        {
            int left = y * width;
            borderIndices.Add(left);
            if (isForeground[left]) opaqueBorder.Add(left);

            int right = y * width + (width - 1);
            borderIndices.Add(right);
            if (isForeground[right]) opaqueBorder.Add(right);
        }

        if (opaqueBorder.Count == 0)
            return (false, SKColors.Empty, 0);

        // Cluster opaque border pixels into coarse 16-wide 3D RGB buckets
        var bucketCounts = new Dictionary<int, int>();
        foreach (int idx in opaqueBorder)
        {
            int key = ((srcR[idx] >> 4) << 8) | ((srcG[idx] >> 4) << 4) | (srcB[idx] >> 4);
            bucketCounts[key] = bucketCounts.TryGetValue(key, out int c) ? c + 1 : 1;
        }

        int bestBr = 0, bestBg = 0, bestBb = 0, bestScore = -1;
        foreach (int key in bucketCounts.Keys)
        {
            int br = (key >> 8) & 0xF;
            int bg = (key >> 4) & 0xF;
            int bb = key & 0xF;
            int score = 0;
            for (int dr = -1; dr <= 1; dr++)
            {
                int nr = br + dr;
                if ((uint)nr > 15u) continue;
                for (int dg = -1; dg <= 1; dg++)
                {
                    int ng = bg + dg;
                    if ((uint)ng > 15u) continue;
                    for (int db = -1; db <= 1; db++)
                    {
                        int nb = bb + db;
                        if ((uint)nb > 15u) continue;
                        int nKey = (nr << 8) | (ng << 4) | nb;
                        if (bucketCounts.TryGetValue(nKey, out int cnt))
                            score += cnt;
                    }
                }
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestBr = br;
                bestBg = bg;
                bestBb = bb;
            }
        }

        long sumR = 0, sumG = 0, sumB = 0;
        int clusterCount = 0;
        foreach (int idx in opaqueBorder)
        {
            if (Math.Abs((srcR[idx] >> 4) - bestBr) <= 1 &&
                Math.Abs((srcG[idx] >> 4) - bestBg) <= 1 &&
                Math.Abs((srcB[idx] >> 4) - bestBb) <= 1)
            {
                sumR += srcR[idx];
                sumG += srcG[idx];
                sumB += srcB[idx];
                clusterCount++;
            }
        }

        if (clusterCount == 0)
            return (false, SKColors.Empty, 0);

        byte bgR = (byte)Math.Round(sumR / (double)clusterCount);
        byte bgG = (byte)Math.Round(sumG / (double)clusterCount);
        byte bgB = (byte)Math.Round(sumB / (double)clusterCount);

        bool Matches(int idx) =>
            Math.Abs(srcR[idx] - bgR) <= tol &&
            Math.Abs(srcG[idx] - bgG) <= tol &&
            Math.Abs(srcB[idx] - bgB) <= tol;

        int matchedBorder = 0;
        foreach (int idx in opaqueBorder)
        {
            if (Matches(idx)) matchedBorder++;
        }

        double matchRatio = matchedBorder / (double)opaqueBorder.Count;
        int[] corners =
        {
            0,
            width - 1,
            (height - 1) * width,
            height * width - 1
        };
        int matchingCorners = 0;
        foreach (int cIdx in corners)
        {
            if (!isForeground[cIdx] || Matches(cIdx))
                matchingCorners++;
        }

        if (matchRatio < 0.35 || (matchingCorners < 2 && matchRatio < 0.50))
            return (false, SKColors.Empty, 0);

        // Border-seeded 4-neighbor BFS flood-fill strictly outside artwork contours
        bool[] visited = new bool[width * height];
        var queue = new Queue<int>(borderIndices.Count * 2);
        int skipped = 0;

        foreach (int idx in borderIndices)
        {
            if (visited[idx]) continue;
            if (!isForeground[idx])
            {
                visited[idx] = true;
                queue.Enqueue(idx);
            }
            else if (Matches(idx))
            {
                visited[idx] = true;
                isForeground[idx] = false;
                skipped++;
                queue.Enqueue(idx);
            }
        }

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            int cx = cur % width;
            int cy = cur / width;

            if (cx > 0)
            {
                int n = cur - 1;
                if (!visited[n] && (!isForeground[n] || Matches(n)))
                {
                    visited[n] = true;
                    if (isForeground[n]) { isForeground[n] = false; skipped++; }
                    queue.Enqueue(n);
                }
            }
            if (cx + 1 < width)
            {
                int n = cur + 1;
                if (!visited[n] && (!isForeground[n] || Matches(n)))
                {
                    visited[n] = true;
                    if (isForeground[n]) { isForeground[n] = false; skipped++; }
                    queue.Enqueue(n);
                }
            }
            if (cy > 0)
            {
                int n = cur - width;
                if (!visited[n] && (!isForeground[n] || Matches(n)))
                {
                    visited[n] = true;
                    if (isForeground[n]) { isForeground[n] = false; skipped++; }
                    queue.Enqueue(n);
                }
            }
            if (cy + 1 < height)
            {
                int n = cur + width;
                if (!visited[n] && (!isForeground[n] || Matches(n)))
                {
                    visited[n] = true;
                    if (isForeground[n]) { isForeground[n] = false; skipped++; }
                    queue.Enqueue(n);
                }
            }
        }

        var bgColor = new SKColor(bgR, bgG, bgB, 255);
        return (skipped > 0, bgColor, skipped);
    }

    public static unsafe AutoColorResult GenerateColorLayers(SKBitmap source, AutoColorOptions options)
    {
        if (source is null || source.Width <= 0 || source.Height <= 0)
        {
            return new AutoColorResult
            {
                QuantizedPreview = new SKBitmap(1, 1, SKColorType.Bgra8888, SKAlphaType.Premul),
                Layers = new List<ColorLayer>()
            };
        }

        using var working = EnsureBgra8888(source);
        int width = working.Width;
        int height = working.Height;
        int totalPixels = width * height;

        var preview = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var previewCanvas = new SKCanvas(preview))
        {
            previewCanvas.Clear(SKColors.White);
        }

        bool[] isForeground = new bool[totalPixels];
        byte[] srcR = new byte[totalPixels];
        byte[] srcG = new byte[totalPixels];
        byte[] srcB = new byte[totalPixels];
        int fgCount = 0;

        byte* srcPtr = (byte*)working.GetPixels().ToPointer();
        for (int i = 0; i < totalPixels; i++)
        {
            byte b = srcPtr[i * 4];
            byte g = srcPtr[i * 4 + 1];
            byte r = srcPtr[i * 4 + 2];
            byte a = srcPtr[i * 4 + 3];

            srcR[i] = r;
            srcG[i] = g;
            srcB[i] = b;

            bool fg = a >= options.AlphaThreshold;
            if (fg && options.SkipNearWhite &&
                r >= options.WhiteThreshold &&
                g >= options.WhiteThreshold &&
                b >= options.WhiteThreshold)
            {
                fg = false;
            }

            isForeground[i] = fg;
            if (fg) fgCount++;
        }

        string? detectedBgHex = null;
        int autoSkippedBgPx = 0;
        if (options.AutoSkipBackground && fgCount > 0)
        {
            var (bgDetected, bgColor, bgSkipped) = ApplyBorderBackgroundSkip(
                srcR, srcG, srcB, isForeground, width, height, options.BackgroundTolerance);
            if (bgDetected && bgSkipped > 0)
            {
                fgCount = Math.Max(0, fgCount - bgSkipped);
                autoSkippedBgPx = bgSkipped;
                detectedBgHex = $"#{bgColor.Red:X2}{bgColor.Green:X2}{bgColor.Blue:X2}";
            }
        }

        if (fgCount == 0)
        {
            return new AutoColorResult
            {
                QuantizedPreview = preview,
                Layers = new List<ColorLayer>(),
                DetectedBackgroundHex = detectedBgHex,
                AutoSkippedBackgroundPixels = autoSkippedBgPx
            };
        }

        List<PaletteEntry> palette;
        if (options.Mode == AutoColorMode.PaletteSwatches)
        {
            if (options.Swatches == null || options.Swatches.Count == 0)
                return new AutoColorResult { QuantizedPreview = preview, Layers = new List<ColorLayer>() };

            palette = options.Swatches
                .Select(s => new PaletteEntry(s.R, s.G, s.B, new Vector2(s.X, s.Y)))
                .ToList();
        }
        else
        {
            int k = Math.Clamp(options.QuantizationColors, 2, 64);
            palette = QuantizeKMeans(srcR, srcG, srcB, isForeground, fgCount, k, options.UsePerceptualLab);
        }

        if (palette.Count == 0)
        {
            return new AutoColorResult { QuantizedPreview = preview, Layers = new List<ColorLayer>() };
        }

        int pCount = palette.Count;
        int[] labelMap = new int[totalPixels];
        Array.Fill(labelMap, -1);

        if (options.EnableDithering)
        {
            float[] bufR = new float[totalPixels];
            float[] bufG = new float[totalPixels];
            float[] bufB = new float[totalPixels];
            for (int i = 0; i < totalPixels; i++)
            {
                bufR[i] = srcR[i];
                bufG[i] = srcG[i];
                bufB[i] = srcB[i];
            }

            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int idx = y * width + x;
                if (!isForeground[idx]) continue;

                float oldR = Math.Clamp(bufR[idx], 0f, 255f);
                float oldG = Math.Clamp(bufG[idx], 0f, 255f);
                float oldB = Math.Clamp(bufB[idx], 0f, 255f);

                int bestIdx = FindNearestPaletteIndex(oldR, oldG, oldB, palette, options.UsePerceptualLab);
                var chosen = palette[bestIdx];
                labelMap[idx] = bestIdx;

                float errR = oldR - chosen.R;
                float errG = oldG - chosen.G;
                float errB = oldB - chosen.B;

                DiffuseError(x + 1, y, width, height, 7f / 16f, errR, errG, errB, isForeground, bufR, bufG, bufB);
                DiffuseError(x - 1, y + 1, width, height, 3f / 16f, errR, errG, errB, isForeground, bufR, bufG, bufB);
                DiffuseError(x, y + 1, width, height, 5f / 16f, errR, errG, errB, isForeground, bufR, bufG, bufB);
                DiffuseError(x + 1, y + 1, width, height, 1f / 16f, errR, errG, errB, isForeground, bufR, bufG, bufB);
            }
        }
        else
        {
            for (int i = 0; i < totalPixels; i++)
            {
                if (!isForeground[i]) continue;
                labelMap[i] = FindNearestPaletteIndex(srcR[i], srcG[i], srcB[i], palette, options.UsePerceptualLab);
            }

            if (options.MergeSimilarColors && options.Mode == AutoColorMode.QuantizeHex && pCount > 1)
            {
                MergeSimilarLabelClusters(labelMap, palette, options.MergeColorThreshold, options.UsePerceptualLab);
            }

            if (options.SmoothColors && pCount > 1)
            {
                SmoothLabelMap(labelMap, width, height, pCount, passes: 2);
            }
        }

        if (options.EnableDithering && options.MergeSimilarColors && options.Mode == AutoColorMode.QuantizeHex && pCount > 1)
        {
            MergeSimilarLabelClusters(labelMap, palette, options.MergeColorThreshold, options.UsePerceptualLab);
        }

        var layerBitmaps = new SKBitmap[pCount];
        var layerPtrs = new byte*[pCount];
        var pixelCounts = new int[pCount];

        for (int c = 0; c < pCount; c++)
        {
            var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            bmp.Erase(SKColors.Transparent);
            layerBitmaps[c] = bmp;
            layerPtrs[c] = (byte*)bmp.GetPixels().ToPointer();
        }

        byte* prevPtr = (byte*)preview.GetPixels().ToPointer();
        for (int i = 0; i < totalPixels; i++)
        {
            int bestIdx = labelMap[i];
            if (bestIdx < 0) continue;

            var chosen = palette[bestIdx];
            int byteOffset = i * 4;
            prevPtr[byteOffset] = chosen.B;
            prevPtr[byteOffset + 1] = chosen.G;
            prevPtr[byteOffset + 2] = chosen.R;
            prevPtr[byteOffset + 3] = 255;

            byte* lp = layerPtrs[bestIdx];
            lp[byteOffset] = chosen.B;
            lp[byteOffset + 1] = chosen.G;
            lp[byteOffset + 2] = chosen.R;
            lp[byteOffset + 3] = 255;
            pixelCounts[bestIdx]++;
        }

        int minLayerPx = Math.Max(1, options.MinChunkPixels);
        var layers = new List<ColorLayer>();
        for (int c = 0; c < pCount; c++)
        {
            if (pixelCounts[c] == 0 || (pixelCounts[c] < minLayerPx && fgCount >= minLayerPx * 2))
            {
                layerBitmaps[c].Dispose();
                continue;
            }

            var entry = palette[c];
            layers.Add(new ColorLayer
            {
                Color = new SKColor(entry.R, entry.G, entry.B, 255),
                MaskBitmap = layerBitmaps[c],
                PixelCount = pixelCounts[c],
                SwatchPosition = entry.SwatchPos,
                IsEnabled = true
            });
        }

        if (options.DrawDarkestLast)
        {
            layers.Sort((a, b) =>
            {
                double lumA = 0.299 * a.Color.Red + 0.587 * a.Color.Green + 0.114 * a.Color.Blue;
                double lumB = 0.299 * b.Color.Red + 0.587 * b.Color.Green + 0.114 * b.Color.Blue;
                int cmp = lumB.CompareTo(lumA);
                return cmp != 0 ? cmp : b.PixelCount.CompareTo(a.PixelCount);
            });
        }
        else
        {
            layers.Sort((a, b) => b.PixelCount.CompareTo(a.PixelCount));
        }

        return new AutoColorResult
        {
            QuantizedPreview = preview,
            Layers = layers,
            DetectedBackgroundHex = detectedBgHex,
            AutoSkippedBackgroundPixels = autoSkippedBgPx
        };
    }

    private static void MergeSimilarLabelClusters(int[] labelMap, List<PaletteEntry> palette, int threshold, bool usePerceptualLab = true)
    {
        int pCount = palette.Count;
        if (pCount <= 1) return;

        int[] counts = new int[pCount];
        for (int i = 0; i < labelMap.Length; i++)
        {
            int lbl = labelMap[i];
            if (lbl >= 0 && lbl < pCount)
                counts[lbl]++;
        }

        int[] orderDesc = Enumerable.Range(0, pCount)
            .OrderByDescending(i => counts[i])
            .ToArray();

        int[] remap = new int[pCount];
        for (int i = 0; i < pCount; i++) remap[i] = i;

        int clampedThreshold = Math.Clamp(threshold, 5, 100);
        double maxLabDistSq = (clampedThreshold * 0.45) * (clampedThreshold * 0.45);

        var kept = new List<int>(pCount);
        foreach (int idx in orderDesc)
        {
            if (counts[idx] == 0) continue;
            var pIdx = palette[idx];
            var col = new SKColor(pIdx.R, pIdx.G, pIdx.B, 255);
            var colLab = (pIdx.L, pIdx.A, pIdx.LabB);

            int bestTarget = -1;
            double bestDistSq = double.MaxValue;
            foreach (int k in kept)
            {
                var pK = palette[k];
                if (usePerceptualLab)
                {
                    double dSq = LabDistanceSq(colLab, (pK.L, pK.A, pK.LabB));
                    if (dSq > maxLabDistSq) continue;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestTarget = k;
                    }
                }
                else
                {
                    var targetCol = new SKColor(pK.R, pK.G, pK.B, 255);
                    if (!AreColorsSimilar(col, targetCol, threshold)) continue;
                    double dSq = ColorDistanceSq(col.Red, col.Green, col.Blue, targetCol.Red, targetCol.Green, targetCol.Blue);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestTarget = k;
                    }
                }
            }

            if (bestTarget >= 0)
            {
                remap[idx] = bestTarget;
            }
            else
            {
                kept.Add(idx);
            }
        }

        for (int i = 0; i < labelMap.Length; i++)
        {
            int lbl = labelMap[i];
            if (lbl >= 0 && lbl < pCount)
                labelMap[i] = remap[lbl];
        }
    }

    private static void SmoothLabelMap(int[] labelMap, int width, int height, int paletteCount, int passes)
    {
        int[] next = new int[labelMap.Length];
        int[] counts = new int[paletteCount];
        Span<int> touched = stackalloc int[8];

        for (int pass = 0; pass < passes; pass++)
        {
            Array.Copy(labelMap, next, labelMap.Length);

            for (int y = 0; y < height; y++)
            {
                int rowStart = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = rowStart + x;
                    int cur = labelMap[idx];
                    if (cur < 0) continue;

                    int sameCount = 0;
                    int bestOther = -1;
                    int bestOtherCount = 0;
                    int touchedCount = 0;

                    int yMin = Math.Max(0, y - 1);
                    int yMax = Math.Min(height - 1, y + 1);
                    int xMin = Math.Max(0, x - 1);
                    int xMax = Math.Min(width - 1, x + 1);

                    for (int ny = yMin; ny <= yMax; ny++)
                    {
                        int nRow = ny * width;
                        for (int nx = xMin; nx <= xMax; nx++)
                        {
                            if (nx == x && ny == y) continue;
                            int nLabel = labelMap[nRow + nx];
                            if (nLabel < 0) continue;

                            if (nLabel == cur)
                            {
                                sameCount++;
                            }
                            else
                            {
                                if (counts[nLabel] == 0)
                                    touched[touchedCount++] = nLabel;
                                counts[nLabel]++;
                                if (counts[nLabel] > bestOtherCount)
                                {
                                    bestOtherCount = counts[nLabel];
                                    bestOther = nLabel;
                                }
                            }
                        }
                    }

                    for (int t = 0; t < touchedCount; t++)
                        counts[touched[t]] = 0;

                    if (bestOther >= 0 && ((sameCount <= 1 && bestOtherCount >= 3) || (sameCount <= 2 && bestOtherCount >= 5)))
                        next[idx] = bestOther;
                }
            }

            Array.Copy(next, labelMap, labelMap.Length);
        }
    }

    private static void DiffuseError(
        int x, int y, int width, int height, float weight,
        float errR, float errG, float errB,
        bool[] isForeground, float[] bufR, float[] bufG, float[] bufB)
    {
        if (x < 0 || x >= width || y < 0 || y >= height) return;
        int idx = y * width + x;
        if (!isForeground[idx]) return;
        bufR[idx] += errR * weight;
        bufG[idx] += errG * weight;
        bufB[idx] += errB * weight;
    }

    private static int FindNearestPaletteIndex(byte r, byte g, byte b, List<PaletteEntry> palette, bool usePerceptualLab = true)
    {
        int bestIdx = 0;
        double bestDist = double.MaxValue;
        if (usePerceptualLab)
        {
            var lab = RgbToLab(r, g, b);
            for (int i = 0; i < palette.Count; i++)
            {
                var p = palette[i];
                double dist = LabDistanceSq(lab, (p.L, p.A, p.LabB));
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                    if (dist == 0) break;
                }
            }
            return bestIdx;
        }

        for (int i = 0; i < palette.Count; i++)
        {
            var p = palette[i];
            double dist = ColorDistanceSq(r, g, b, p.R, p.G, p.B);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
                if (dist == 0) break;
            }
        }
        return bestIdx;
    }

    private static int FindNearestPaletteIndex(double r, double g, double b, List<PaletteEntry> palette, bool usePerceptualLab = true)
    {
        int bestIdx = 0;
        double bestDist = double.MaxValue;
        if (usePerceptualLab)
        {
            var lab = RgbToLab(r, g, b);
            for (int i = 0; i < palette.Count; i++)
            {
                var p = palette[i];
                double dist = LabDistanceSq(lab, (p.L, p.A, p.LabB));
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                    if (dist == 0) break;
                }
            }
            return bestIdx;
        }

        for (int i = 0; i < palette.Count; i++)
        {
            var p = palette[i];
            double dist = ColorDistanceSq(r, g, b, p.R, p.G, p.B);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
                if (dist == 0) break;
            }
        }
        return bestIdx;
    }

    private static List<PaletteEntry> QuantizeKMeans(
        byte[] srcR, byte[] srcG, byte[] srcB,
        bool[] isForeground, int fgCount, int targetK, bool usePerceptualLab = true)
    {
        int stride = Math.Max(1, fgCount / 12000);
        var samplesR = new List<byte>(Math.Min(fgCount, 12000));
        var samplesG = new List<byte>(Math.Min(fgCount, 12000));
        var samplesB = new List<byte>(Math.Min(fgCount, 12000));
        var uniqueColors = new HashSet<int>();

        int seen = 0;
        for (int i = 0; i < isForeground.Length; i++)
        {
            if (!isForeground[i]) continue;
            if (seen % stride == 0)
            {
                byte r = srcR[i], g = srcG[i], b = srcB[i];
                samplesR.Add(r);
                samplesG.Add(g);
                samplesB.Add(b);
                uniqueColors.Add((r << 16) | (g << 8) | b);
            }
            seen++;
        }

        int sampleCount = samplesR.Count;
        if (sampleCount == 0) return new List<PaletteEntry>();

        if (uniqueColors.Count <= targetK)
        {
            return uniqueColors
                .OrderBy(c => c)
                .Select(c => new PaletteEntry(
                    (byte)((c >> 16) & 0xFF),
                    (byte)((c >> 8) & 0xFF),
                    (byte)(c & 0xFF),
                    null))
                .ToList();
        }

        int k = Math.Min(targetK, uniqueColors.Count);
        var rng = new Random(42);

        if (usePerceptualLab)
        {
            var samplesLab = new (double L, double A, double B)[sampleCount];
            for (int i = 0; i < sampleCount; i++)
                samplesLab[i] = RgbToLab(samplesR[i], samplesG[i], samplesB[i]);

            var centroids = new (double L, double A, double B)[k];
            int firstLabIdx = rng.Next(sampleCount);
            centroids[0] = samplesLab[firstLabIdx];

            double[] minLabDistSq = new double[sampleCount];
            for (int i = 0; i < sampleCount; i++)
                minLabDistSq[i] = LabDistanceSq(samplesLab[i], centroids[0]);

            for (int c = 1; c < k; c++)
            {
                double totalDist = 0;
                for (int i = 0; i < sampleCount; i++) totalDist += minLabDistSq[i];

                int chosenIdx = rng.Next(sampleCount);
                if (totalDist > 0)
                {
                    double threshold = rng.NextDouble() * totalDist;
                    double cumulative = 0;
                    for (int i = 0; i < sampleCount; i++)
                    {
                        cumulative += minLabDistSq[i];
                        if (cumulative >= threshold)
                        {
                            chosenIdx = i;
                            break;
                        }
                    }
                }

                centroids[c] = samplesLab[chosenIdx];
                for (int i = 0; i < sampleCount; i++)
                {
                    double d = LabDistanceSq(samplesLab[i], centroids[c]);
                    if (d < minLabDistSq[i]) minLabDistSq[i] = d;
                }
            }

            double[] sumL = new double[k];
            double[] sumA = new double[k];
            double[] sumLabB = new double[k];
            double[] labSumR = new double[k];
            double[] labSumG = new double[k];
            double[] labSumB = new double[k];
            int[] labCounts = new int[k];

            for (int iter = 0; iter < 20; iter++)
            {
                Array.Clear(sumL, 0, k);
                Array.Clear(sumA, 0, k);
                Array.Clear(sumLabB, 0, k);
                Array.Clear(labSumR, 0, k);
                Array.Clear(labSumG, 0, k);
                Array.Clear(labSumB, 0, k);
                Array.Clear(labCounts, 0, k);

                for (int i = 0; i < sampleCount; i++)
                {
                    var sample = samplesLab[i];
                    int bestC = 0;
                    double bestD = double.MaxValue;
                    for (int c = 0; c < k; c++)
                    {
                        double d = LabDistanceSq(sample, centroids[c]);
                        if (d < bestD)
                        {
                            bestD = d;
                            bestC = c;
                        }
                    }
                    sumL[bestC] += sample.L;
                    sumA[bestC] += sample.A;
                    sumLabB[bestC] += sample.B;
                    labSumR[bestC] += samplesR[i];
                    labSumG[bestC] += samplesG[i];
                    labSumB[bestC] += samplesB[i];
                    labCounts[bestC]++;
                }

                double maxShiftSq = 0;
                for (int c = 0; c < k; c++)
                {
                    if (labCounts[c] == 0) continue;
                    var next = (sumL[c] / labCounts[c], sumA[c] / labCounts[c], sumLabB[c] / labCounts[c]);
                    double shift = LabDistanceSq(next, centroids[c]);
                    if (shift > maxShiftSq) maxShiftSq = shift;
                    centroids[c] = next;
                }

                if (maxShiftSq < 0.05) break;
            }

            var labResult = new List<PaletteEntry>(k);
            var labSeenHex = new HashSet<int>();
            for (int c = 0; c < k; c++)
            {
                if (labCounts[c] == 0) continue;
                byte r = (byte)Math.Clamp(Math.Round(labSumR[c] / labCounts[c]), 0, 255);
                byte g = (byte)Math.Clamp(Math.Round(labSumG[c] / labCounts[c]), 0, 255);
                byte b = (byte)Math.Clamp(Math.Round(labSumB[c] / labCounts[c]), 0, 255);
                int key = (r << 16) | (g << 8) | b;
                if (labSeenHex.Add(key))
                    labResult.Add(new PaletteEntry(r, g, b, null));
            }

            return labResult;
        }

        double[] centR = new double[k];
        double[] centG = new double[k];
        double[] centB = new double[k];

        int firstIdx = rng.Next(sampleCount);
        centR[0] = samplesR[firstIdx];
        centG[0] = samplesG[firstIdx];
        centB[0] = samplesB[firstIdx];

        double[] minDistSq = new double[sampleCount];
        for (int i = 0; i < sampleCount; i++)
            minDistSq[i] = ColorDistanceSq(samplesR[i], samplesG[i], samplesB[i], centR[0], centG[0], centB[0]);

        for (int c = 1; c < k; c++)
        {
            double totalDist = 0;
            for (int i = 0; i < sampleCount; i++) totalDist += minDistSq[i];

            int chosenIdx = rng.Next(sampleCount);
            if (totalDist > 0)
            {
                double threshold = rng.NextDouble() * totalDist;
                double cumulative = 0;
                for (int i = 0; i < sampleCount; i++)
                {
                    cumulative += minDistSq[i];
                    if (cumulative >= threshold)
                    {
                        chosenIdx = i;
                        break;
                    }
                }
            }

            centR[c] = samplesR[chosenIdx];
            centG[c] = samplesG[chosenIdx];
            centB[c] = samplesB[chosenIdx];

            for (int i = 0; i < sampleCount; i++)
            {
                double d = ColorDistanceSq(samplesR[i], samplesG[i], samplesB[i], centR[c], centG[c], centB[c]);
                if (d < minDistSq[i]) minDistSq[i] = d;
            }
        }

        double[] sumR = new double[k];
        double[] sumG = new double[k];
        double[] sumB = new double[k];
        int[] counts = new int[k];

        for (int iter = 0; iter < 20; iter++)
        {
            Array.Clear(sumR, 0, k);
            Array.Clear(sumG, 0, k);
            Array.Clear(sumB, 0, k);
            Array.Clear(counts, 0, k);

            for (int i = 0; i < sampleCount; i++)
            {
                byte r = samplesR[i], g = samplesG[i], b = samplesB[i];
                int bestC = 0;
                double bestD = double.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    double d = ColorDistanceSq(r, g, b, centR[c], centG[c], centB[c]);
                    if (d < bestD)
                    {
                        bestD = d;
                        bestC = c;
                    }
                }
                sumR[bestC] += r;
                sumG[bestC] += g;
                sumB[bestC] += b;
                counts[bestC]++;
            }

            double maxShiftSq = 0;
            for (int c = 0; c < k; c++)
            {
                if (counts[c] == 0) continue;
                double newR = sumR[c] / counts[c];
                double newG = sumG[c] / counts[c];
                double newB = sumB[c] / counts[c];
                double shift = (newR - centR[c]) * (newR - centR[c]) +
                               (newG - centG[c]) * (newG - centG[c]) +
                               (newB - centB[c]) * (newB - centB[c]);
                if (shift > maxShiftSq) maxShiftSq = shift;
                centR[c] = newR;
                centG[c] = newG;
                centB[c] = newB;
            }

            if (maxShiftSq < 0.25) break;
        }

        var result = new List<PaletteEntry>(k);
        var seenHex = new HashSet<int>();
        for (int c = 0; c < k; c++)
        {
            if (counts[c] == 0) continue;
            byte r = (byte)Math.Clamp(Math.Round(centR[c]), 0, 255);
            byte g = (byte)Math.Clamp(Math.Round(centG[c]), 0, 255);
            byte b = (byte)Math.Clamp(Math.Round(centB[c]), 0, 255);
            int key = (r << 16) | (g << 8) | b;
            if (seenHex.Add(key))
                result.Add(new PaletteEntry(r, g, b, null));
        }

        return result;
    }

    public static void SavePalette(string path, IEnumerable<PaletteSwatch> swatches)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonConvert.SerializeObject(swatches.ToList(), Formatting.Indented));
    }

    public static List<PaletteSwatch> LoadPalette(string path)
    {
        if (!File.Exists(path)) return new List<PaletteSwatch>();
        return JsonConvert.DeserializeObject<List<PaletteSwatch>>(File.ReadAllText(path)) ?? new List<PaletteSwatch>();
    }

    public static List<MacroAction> BuildHexMacro(Vector2 hexBoxPos, bool includeHashPrefix) =>
        new()
        {
            new MacroAction { Type = MacroActionType.LeftClick, Position = hexBoxPos, DelayMs = 120 },
            new MacroAction { Type = MacroActionType.LeftClick, Position = hexBoxPos, DelayMs = 100 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcLeftControl", DelayMs = 35 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcA", DelayMs = 35 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcA", DelayMs = 25 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcLeftControl", DelayMs = 35 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcBackspace", DelayMs = 35 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcBackspace", DelayMs = 60 },
            new MacroAction { Type = MacroActionType.WriteText, Text = includeHashPrefix ? "{#colorHex}" : "{colorHex}", DelayMs = 80 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcEnter", DelayMs = 40 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcEnter", DelayMs = 120 }
        };
}
