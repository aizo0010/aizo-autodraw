using System;
using System.Collections.Generic;
using System.IO;
using AizoAutoDraw.Core.Humanize;
using Avalonia.Input;
using Newtonsoft.Json;
using SharpHook.Native;

namespace AizoAutoDraw.Core;

public class HotkeyConfig
{
    public KeyCode StartKey { get; set; } = KeyCode.VcLeftShift;
    public KeyCode PauseKey { get; set; } = KeyCode.VcBackslash;
    public KeyCode StopKey { get; set; } = KeyCode.VcLeftAlt;
    public KeyCode SkipLayerKey { get; set; } = KeyCode.VcCloseBracket;

    public HotkeyConfig Clone() => new()
    {
        StartKey = StartKey,
        PauseKey = PauseKey,
        StopKey = StopKey,
        SkipLayerKey = SkipLayerKey
    };

    public static string FormatKeyName(KeyCode key) => key switch
    {
        KeyCode.VcLeftShift => "Left Shift",
        KeyCode.VcRightShift => "Right Shift",
        KeyCode.VcLeftAlt => "Left Alt",
        KeyCode.VcRightAlt => "Right Alt",
        KeyCode.VcLeftControl => "Left Ctrl",
        KeyCode.VcRightControl => "Right Ctrl",
        KeyCode.VcBackslash => "\\ (Backslash)",
        KeyCode.VcCloseBracket => "] (Right Bracket)",
        KeyCode.VcOpenBracket => "[ (Left Bracket)",
        KeyCode.VcSpace => "Space",
        KeyCode.VcEscape => "Escape",
        KeyCode.VcTab => "Tab",
        KeyCode.VcEnter => "Enter",
        KeyCode.VcBackspace => "Backspace",
        KeyCode.VcInsert => "Insert",
        KeyCode.VcDelete => "Delete",
        KeyCode.VcHome => "Home",
        KeyCode.VcEnd => "End",
        KeyCode.VcPageUp => "Page Up",
        KeyCode.VcPageDown => "Page Down",
        KeyCode.VcPause => "Pause",
        KeyCode.VcBackQuote => "` (Backtick)",
        KeyCode.VcMinus => "-",
        KeyCode.VcEquals => "=",
        KeyCode.VcSemicolon => ";",
        KeyCode.VcQuote => "'",
        KeyCode.VcComma => ",",
        KeyCode.VcPeriod => ".",
        KeyCode.VcSlash => "/",
        _ => FormatGenericKeyName(key)
    };

    private static string FormatGenericKeyName(KeyCode key)
    {
        string raw = key.ToString();
        if (raw.StartsWith("Vc", StringComparison.Ordinal))
            raw = raw[2..];
        if (raw.Length == 1)
            return raw.ToUpperInvariant();
        return raw;
    }

    public static string FormatShortKeyName(KeyCode key) => key switch
    {
        KeyCode.VcLeftShift => "LShift",
        KeyCode.VcRightShift => "RShift",
        KeyCode.VcLeftAlt => "LAlt",
        KeyCode.VcRightAlt => "RAlt",
        KeyCode.VcLeftControl => "LCtrl",
        KeyCode.VcRightControl => "RCtrl",
        KeyCode.VcBackslash => "\\",
        KeyCode.VcCloseBracket => "]",
        KeyCode.VcOpenBracket => "[",
        KeyCode.VcEscape => "Esc",
        KeyCode.VcSpace => "Space",
        _ => FormatGenericKeyName(key)
    };

    public static bool MatchesAvaloniaKey(KeyCode hookKey, Key avaloniaKey)
    {
        return hookKey switch
        {
            KeyCode.VcLeftShift => avaloniaKey == Key.LeftShift,
            KeyCode.VcRightShift => avaloniaKey == Key.RightShift,
            KeyCode.VcLeftAlt => avaloniaKey == Key.LeftAlt,
            KeyCode.VcRightAlt => avaloniaKey == Key.RightAlt,
            KeyCode.VcLeftControl => avaloniaKey == Key.LeftCtrl,
            KeyCode.VcRightControl => avaloniaKey == Key.RightCtrl,
            KeyCode.VcBackslash => avaloniaKey == Key.OemBackslash || avaloniaKey == Key.OemPipe,
            KeyCode.VcCloseBracket => avaloniaKey == Key.OemCloseBrackets,
            KeyCode.VcOpenBracket => avaloniaKey == Key.OemOpenBrackets,
            KeyCode.VcSpace => avaloniaKey == Key.Space,
            KeyCode.VcEscape => avaloniaKey == Key.Escape,
            KeyCode.VcTab => avaloniaKey == Key.Tab,
            KeyCode.VcEnter => avaloniaKey == Key.Enter || avaloniaKey == Key.Return,
            KeyCode.VcBackspace => avaloniaKey == Key.Back,
            KeyCode.VcInsert => avaloniaKey == Key.Insert,
            KeyCode.VcDelete => avaloniaKey == Key.Delete,
            KeyCode.VcHome => avaloniaKey == Key.Home,
            KeyCode.VcEnd => avaloniaKey == Key.End,
            KeyCode.VcPageUp => avaloniaKey == Key.PageUp,
            KeyCode.VcPageDown => avaloniaKey == Key.PageDown,
            KeyCode.VcF1 => avaloniaKey == Key.F1,
            KeyCode.VcF2 => avaloniaKey == Key.F2,
            KeyCode.VcF3 => avaloniaKey == Key.F3,
            KeyCode.VcF4 => avaloniaKey == Key.F4,
            KeyCode.VcF5 => avaloniaKey == Key.F5,
            KeyCode.VcF6 => avaloniaKey == Key.F6,
            KeyCode.VcF7 => avaloniaKey == Key.F7,
            KeyCode.VcF8 => avaloniaKey == Key.F8,
            KeyCode.VcF9 => avaloniaKey == Key.F9,
            KeyCode.VcF10 => avaloniaKey == Key.F10,
            KeyCode.VcF11 => avaloniaKey == Key.F11,
            KeyCode.VcF12 => avaloniaKey == Key.F12,
            _ => MatchAlphaNum(hookKey, avaloniaKey)
        };
    }

    private static bool MatchAlphaNum(KeyCode hookKey, Key avaloniaKey)
    {
        string raw = hookKey.ToString();
        if (!raw.StartsWith("Vc", StringComparison.Ordinal)) return false;
        string suffix = raw[2..];
        if (suffix.Length == 1 && char.IsLetter(suffix[0]))
            return string.Equals(avaloniaKey.ToString(), suffix, StringComparison.OrdinalIgnoreCase);
        if (suffix.Length == 1 && char.IsDigit(suffix[0]))
            return string.Equals(avaloniaKey.ToString(), "D" + suffix, StringComparison.OrdinalIgnoreCase)
                || string.Equals(avaloniaKey.ToString(), "NumPad" + suffix, StringComparison.OrdinalIgnoreCase);
        return false;
    }
}

public class AppSettings
{
    public static readonly string[] BuiltInProfileNames =
    {
        "Free Draw Full Color",
        "Free Draw Sketch",
        "MS Paint Turbo"
    };

    public DrawMode Mode { get; set; } = DrawMode.Bot;
    public int HumanizeStrengthPct { get; set; } = 50;
    public bool HumanizeContourFirst { get; set; } = true;
    public int HumanizeMinContourLength { get; set; } = 4;
    public bool HumanizeCannySketch { get; set; } = false;
    public bool HumanizeOvershoot { get; set; } = true;
    public double HumanizeJitterScale { get; set; } = 1.0;
    public double HumanizeDelayScale { get; set; } = 1.0;
    public HumanizeStyle HumanizeStyle { get; set; } = HumanizeStyle.SpeedpaintColor;
    public HumanizeLineExtractor HumanizeLineExtractor { get; set; } = HumanizeLineExtractor.CenterlineSkeleton;
    public HumanizeCanvasType HumanizeCanvasType { get; set; } = HumanizeCanvasType.SingleLayer;
    public bool HumanizeMarkerFill { get; set; } = true;
    public int HumanizeHatchDensity { get; set; } = 3;
    public int HumanizeUndoRealismPct { get; set; } = 0;
    public bool HumanizeGesturePass { get; set; } = false;

    // v2.4.0 Auto Brush Thickness (Size) & Auto Transparency (Opacity)
    public bool AutoBrushSizeEnabled { get; set; } = false;
    public bool AutoTransparencyEnabled { get; set; } = false;
    public int? SizeBoxX { get; set; }
    public int? SizeBoxY { get; set; }
    public int? TransparencyBoxX { get; set; }
    public int? TransparencyBoxY { get; set; }
    public int BrushSwitchDelayMs { get; set; } = 180;
    public BrushAppPreset BrushPreset { get; set; } = BrushAppPreset.FreeDrawDecimal;
    public double BrushSizeMin { get; set; } = 0.05;
    public double BrushSizeMax { get; set; } = 2.00;
    public int BrushSizeDecimals { get; set; } = 2;
    public OpacityMode OpacityInputMode { get; set; } = OpacityMode.Transparency0To95;
    public int MaxTransparencyPct { get; set; } = 95;
    public bool AppendPercentToTransparency { get; set; } = false;
    public double MarkerFillPixelsPerUnit { get; set; } = 28.0;
    public double TierSizeGesture { get; set; } = 0.15;
    public int TierTranspGesture { get; set; } = 75;
    public double TierSizeMacro { get; set; } = 0.25;
    public int TierTranspMacro { get; set; } = 0;
    public double TierSizeSecondary { get; set; } = 0.20;
    public int TierTranspSecondary { get; set; } = 0;
    public double TierSizeMicro { get; set; } = 0.10;
    public int TierTranspMicro { get; set; } = 0;
    public double TierSizeMarkerFill { get; set; } = 0.50;
    public int TierTranspMarkerFill { get; set; } = 0;
    public double TierSizeCrossHatch { get; set; } = 0.12;
    public int TierTranspCrossHatch { get; set; } = 55;
    public DrawAlgorithm Algorithm { get; set; } = DrawAlgorithm.DfsConnected;
    public bool SmartStitchStrokes { get; set; } = true;
    public int MaxStitchGapPx { get; set; } = 2;
    public long IntervalTicks { get; set; } = 10000;
    public int ClickDelayMs { get; set; } = 600;
    public bool FreeDrawBypass { get; set; } = true;

    public bool AutoColorEnabled { get; set; } = true;
    public AutoColorMode ColorMode { get; set; } = AutoColorMode.QuantizeHex;
    public int QuantizationColors { get; set; } = 12;
    public bool IncludeHashInHex { get; set; } = false;
    public bool PauseBetweenLayers { get; set; } = false;

    public bool AutoSkipBackground { get; set; } = true;
    public int BackgroundTolerance { get; set; } = 22;
    public bool SkipNearWhite { get; set; } = true;
    public int WhiteThreshold { get; set; } = 240;
    public bool SmoothColors { get; set; } = false;
    public bool MergeSimilarColors { get; set; } = false;
    public int MergeColorThreshold { get; set; } = 28;
    public bool EnableDithering { get; set; } = false;
    public bool DrawDarkestLast { get; set; } = true;
    public int MinSpecklePixels { get; set; } = 1;
    public int ScanlineStep { get; set; } = 2;
    public int ColorSwitchDelayMs { get; set; } = 250;

    public int BwThreshold { get; set; } = 127;
    public bool BwInvert { get; set; } = false;
    public bool BwOutline { get; set; } = false;
    public BwProcessMode BwProcessMode { get; set; } = BwProcessMode.AdaptiveSketch;
    public bool BwDenoiseSpeckles { get; set; } = true;
    public bool BwTwoTonePencil { get; set; } = false;
    public bool PreviewPaperMode { get; set; } = true;
    public bool PreviewOriginalGhost { get; set; } = false;

    public HotkeyConfig Hotkeys { get; set; } = new();
    public Dictionary<string, AppSettings> CustomProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public AppSettings CloneSnapshot() => new()
    {
        Mode = Mode,
        HumanizeStrengthPct = HumanizeStrengthPct,
        HumanizeContourFirst = HumanizeContourFirst,
        HumanizeMinContourLength = HumanizeMinContourLength,
        HumanizeCannySketch = HumanizeCannySketch,
        HumanizeOvershoot = HumanizeOvershoot,
        HumanizeJitterScale = HumanizeJitterScale,
        HumanizeDelayScale = HumanizeDelayScale,
        HumanizeStyle = HumanizeStyle,
        HumanizeLineExtractor = HumanizeLineExtractor,
        HumanizeCanvasType = HumanizeCanvasType,
        HumanizeMarkerFill = HumanizeMarkerFill,
        HumanizeHatchDensity = HumanizeHatchDensity,
        HumanizeUndoRealismPct = HumanizeUndoRealismPct,
        HumanizeGesturePass = HumanizeGesturePass,
        AutoBrushSizeEnabled = AutoBrushSizeEnabled,
        AutoTransparencyEnabled = AutoTransparencyEnabled,
        SizeBoxX = SizeBoxX,
        SizeBoxY = SizeBoxY,
        TransparencyBoxX = TransparencyBoxX,
        TransparencyBoxY = TransparencyBoxY,
        BrushSwitchDelayMs = BrushSwitchDelayMs,
        BrushPreset = BrushPreset,
        BrushSizeMin = BrushSizeMin,
        BrushSizeMax = BrushSizeMax,
        BrushSizeDecimals = BrushSizeDecimals,
        OpacityInputMode = OpacityInputMode,
        MaxTransparencyPct = MaxTransparencyPct,
        AppendPercentToTransparency = AppendPercentToTransparency,
        MarkerFillPixelsPerUnit = MarkerFillPixelsPerUnit,
        TierSizeGesture = TierSizeGesture,
        TierTranspGesture = TierTranspGesture,
        TierSizeMacro = TierSizeMacro,
        TierTranspMacro = TierTranspMacro,
        TierSizeSecondary = TierSizeSecondary,
        TierTranspSecondary = TierTranspSecondary,
        TierSizeMicro = TierSizeMicro,
        TierTranspMicro = TierTranspMicro,
        TierSizeMarkerFill = TierSizeMarkerFill,
        TierTranspMarkerFill = TierTranspMarkerFill,
        TierSizeCrossHatch = TierSizeCrossHatch,
        TierTranspCrossHatch = TierTranspCrossHatch,
        Algorithm = Algorithm,
        SmartStitchStrokes = SmartStitchStrokes,
        MaxStitchGapPx = MaxStitchGapPx,
        IntervalTicks = IntervalTicks,
        ClickDelayMs = ClickDelayMs,
        FreeDrawBypass = FreeDrawBypass,
        AutoColorEnabled = AutoColorEnabled,
        ColorMode = ColorMode,
        QuantizationColors = QuantizationColors,
        IncludeHashInHex = IncludeHashInHex,
        PauseBetweenLayers = PauseBetweenLayers,
        AutoSkipBackground = AutoSkipBackground,
        BackgroundTolerance = BackgroundTolerance,
        SkipNearWhite = SkipNearWhite,
        WhiteThreshold = WhiteThreshold,
        SmoothColors = SmoothColors,
        MergeSimilarColors = MergeSimilarColors,
        MergeColorThreshold = MergeColorThreshold,
        EnableDithering = EnableDithering,
        DrawDarkestLast = DrawDarkestLast,
        MinSpecklePixels = MinSpecklePixels,
        ScanlineStep = ScanlineStep,
        ColorSwitchDelayMs = ColorSwitchDelayMs,
        BwThreshold = BwThreshold,
        BwInvert = BwInvert,
        BwOutline = BwOutline,
        BwProcessMode = BwProcessMode,
        BwDenoiseSpeckles = BwDenoiseSpeckles,
        BwTwoTonePencil = BwTwoTonePencil,
        PreviewPaperMode = PreviewPaperMode,
        PreviewOriginalGhost = PreviewOriginalGhost,
        Hotkeys = (Hotkeys ?? new HotkeyConfig()).Clone(),
        CustomProfiles = new Dictionary<string, AppSettings>(StringComparer.OrdinalIgnoreCase)
    };

    public static AppSettings CreateBuiltInProfile(string name)
    {
        if (string.Equals(name, "Free Draw Sketch", StringComparison.OrdinalIgnoreCase))
        {
            return new AppSettings
            {
                Algorithm = DrawAlgorithm.DfsConnected,
                SmartStitchStrokes = true,
                MaxStitchGapPx = 3,
                IntervalTicks = 7500,
                ClickDelayMs = 600,
                FreeDrawBypass = true,
                AutoColorEnabled = true,
                ColorMode = AutoColorMode.QuantizeHex,
                QuantizationColors = 6,
                AutoSkipBackground = true,
                BackgroundTolerance = 24,
                SkipNearWhite = true,
                WhiteThreshold = 230,
                SmoothColors = true,
                MergeSimilarColors = true,
                MergeColorThreshold = 28,
                MinSpecklePixels = 6,
                ScanlineStep = 2,
                ColorSwitchDelayMs = 250
            };
        }

        if (string.Equals(name, "MS Paint Turbo", StringComparison.OrdinalIgnoreCase))
        {
            return new AppSettings
            {
                Algorithm = DrawAlgorithm.FastFillZigZag,
                SmartStitchStrokes = true,
                MaxStitchGapPx = 2,
                IntervalTicks = 2500,
                ClickDelayMs = 50,
                FreeDrawBypass = false,
                AutoColorEnabled = true,
                ColorMode = AutoColorMode.QuantizeHex,
                QuantizationColors = 16,
                AutoSkipBackground = true,
                BackgroundTolerance = 22,
                SkipNearWhite = true,
                WhiteThreshold = 240,
                SmoothColors = false,
                MergeSimilarColors = false,
                MergeColorThreshold = 28,
                MinSpecklePixels = 2,
                ScanlineStep = 2,
                ColorSwitchDelayMs = 150
            };
        }

        // Default: "Free Draw Full Color"
        return new AppSettings
        {
            Algorithm = DrawAlgorithm.DfsConnected,
            SmartStitchStrokes = true,
            MaxStitchGapPx = 2,
            IntervalTicks = 10000,
            ClickDelayMs = 600,
            FreeDrawBypass = true,
            AutoColorEnabled = true,
            ColorMode = AutoColorMode.QuantizeHex,
            QuantizationColors = 12,
            AutoSkipBackground = true,
            BackgroundTolerance = 22,
            SkipNearWhite = true,
            WhiteThreshold = 240,
            SmoothColors = false,
            MergeSimilarColors = false,
            MergeColorThreshold = 28,
            MinSpecklePixels = 1,
            ScanlineStep = 2,
            ColorSwitchDelayMs = 250
        };
    }

    public static void Save(string path, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(path) || settings is null) return;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Flatten any nested CustomProfiles dictionaries inside snapshots
        var clean = settings.CloneSnapshot();
        if (settings.CustomProfiles is not null)
        {
            foreach (var kv in settings.CustomProfiles)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                    clean.CustomProfiles[kv.Key.Trim()] = kv.Value.CloneSnapshot();
            }
        }

        string json = JsonConvert.SerializeObject(clean, Formatting.Indented);
        File.WriteAllText(path, json);
    }

    public static AppSettings Load(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return new AppSettings();
            string json = File.ReadAllText(path);
            var loaded = JsonConvert.DeserializeObject<AppSettings>(json);
            if (loaded is null)
                return new AppSettings();
            loaded.Hotkeys ??= new HotkeyConfig();
            loaded.CustomProfiles ??= new Dictionary<string, AppSettings>(StringComparer.OrdinalIgnoreCase);
            return loaded;
        }
        catch
        {
            return new AppSettings();
        }
    }
}
