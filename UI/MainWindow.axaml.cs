using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AizoAutoDraw.Core;
using AizoAutoDraw.Core.Humanize;
using Newtonsoft.Json;
using SharpHook;
using SharpHook.Native;
using SkiaSharp;

namespace AizoAutoDraw.UI;

public partial class MainWindow : Window
{
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AizoAutoDraw");

    private static string LastPalettePath => Path.Combine(AppDataDir, "last_palette.json");
    private static string LastActionsPath => Path.Combine(AppDataDir, "last_actions.json");
    private static string SettingsPath => Path.Combine(AppDataDir, "settings.json");

    private static readonly FilePickerFileType PaletteFileFilter = new("Palette JSON")
    {
        Patterns = new[] { "*.json" }
    };

    private static readonly FilePickerFileType PngFileFilter = new("PNG Image")
    {
        Patterns = new[] { "*.png" }
    };

    public ObservableCollection<PaletteSwatch> PaletteSwatches { get; } = new();
    public ObservableCollection<ColorLayer> ColorLayers { get; } = new();
    public ObservableCollection<MacroAction> MacroActions { get; } = new();

    private SKBitmap? _rawBitmap;
    private SKBitmap? _resizedBitmap;
    private SKBitmap? _monoProcessedBitmap;
    private SKBitmap? _humanizePreviewBitmap;
    private AutoColorResult? _autoColorResult;
    private Bitmap? _displayedBitmap;

    private bool _updatingDimensions;
    private bool _isPickingSwatches;
    private bool _isPickingHexBox;
    private bool _isPickingSizeBox;
    private bool _isPickingTranspBox;
    private Vector2? _sizeBoxPos;
    private Vector2? _transpBoxPos;
    private Vector2? _humanizeStartPinNorm;
    private bool _applyingBrushPreset;
    private double _brushSizeMin = 0.05;
    private double _brushSizeMax = 2.00;
    private int _brushSizeDecimals = 2;
    private bool _isDraggingWindow;
    private PixelPoint _dragStartWindowPos;
    private (int X, int Y) _dragStartCursor;
    private string _defaultHoverHelpText =
        "Hover any button, slider, or setting to see what it does. Hotkeys: Left Shift = Start | \\ = Pause | ] = Skip | Left Alt = Stop";

    private readonly HashSet<Control> _hoverHelpWired = new();
    private readonly List<Control> _hoveredTooltipControls = new();
    private string? _statusOverrideText;
    private bool _statusOverrideIsWarning;

    private AppSettings _appSettings = new();
    private HotkeyConfig _hotkeys = new();
    private string? _capturingHotkeySlot;
    private string? _pendingUpdateUrl;
    private readonly HashSet<ColorLayer> _completedLayersLastRun = new();

    private DrawMode _drawMode = DrawMode.Bot;
    private int _humanizeStrengthPct = 50;
    private bool _syncingDrawModeControls;
    private bool _applyingSettings;
    private readonly DispatcherTimer _livePreviewTimer;

    public MainWindow()
    {
        DataContext = this;
        InitializeComponent();

        _livePreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _livePreviewTimer.Tick += (_, _) =>
        {
            _livePreviewTimer.Stop();
            if (!_applyingSettings && _resizedBitmap is not null && (_monoProcessedBitmap is not null || _autoColorResult is not null))
                ProcessCurrentImage(showErrors: false);
        };

        // Smooth screen-coordinate window dragging (works on any borderless/BorderOnly window!)
        TitleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _isDraggingWindow = true;
                _dragStartWindowPos = Position;
                var pt = NativeInput.GetCursorScreenPos();
                if (pt.X == 0 && pt.Y == 0)
                {
                    var scr = this.PointToScreen(e.GetPosition(this));
                    pt = (scr.X, scr.Y);
                }
                _dragStartCursor = pt;
                e.Pointer.Capture(TitleBar);
                e.Handled = true;
            }
        };
        TitleBar.PointerMoved += (_, e) =>
        {
            if (!_isDraggingWindow) return;
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _isDraggingWindow = false;
                e.Pointer.Capture(null);
                return;
            }
            var cur = NativeInput.GetCursorScreenPos();
            if (cur.X == 0 && cur.Y == 0)
            {
                var scr = this.PointToScreen(e.GetPosition(this));
                cur = (scr.X, scr.Y);
            }
            Position = new PixelPoint(
                _dragStartWindowPos.X + (cur.X - _dragStartCursor.X),
                _dragStartWindowPos.Y + (cur.Y - _dragStartCursor.Y));
        };
        TitleBar.PointerReleased += (_, e) =>
        {
            if (!_isDraggingWindow) return;
            _isDraggingWindow = false;
            e.Pointer.Capture(null);
        };
        TitleBar.PointerCaptureLost += (_, _) => _isDraggingWindow = false;

        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        CloseButton.Click += (_, _) => Close();
        Closing += (_, _) => Cleanup();
        KeyDown += OnMainWindowKeyDown;

        // Image controls
        OpenButton.Click += async (_, _) => await OpenImageDialogAsync();
        MenuOpenImage.Click += async (_, _) => await OpenImageDialogAsync();
        MenuPasteImage.Click += async (_, _) => await PasteFromClipboardAsync();
        MenuSaveImage.Click += async (_, _) => await SaveProcessedImageAsync();
        MenuClearStartPin.Click += (_, _) => ClearStartPin(announce: true);
        MenuClearImage.Click += (_, _) => ClearImage();
        AutoStartPinBtn.Click += (_, _) => ClearStartPin(announce: true);
        PinStartModeCheck.IsCheckedChanged += (_, _) =>
        {
            if (PreviewCanvasPanel is not null)
                PreviewCanvasPanel.Cursor = PinStartModeCheck.IsChecked == true
                    ? new Cursor(StandardCursorType.Cross)
                    : Cursor.Default;
            if (PinStartModeCheck.IsChecked == true)
            {
                SetStatus(!_humanizeStartPinNorm.HasValue
                    ? "Pin Start active — click anywhere on the preview image (e.g., on the face) to place the start pin!"
                    : "Pin Start active — click anywhere on the preview image to move the start pin, or right-click to reset.");
            }
        };
        PreviewCanvasPanel.PointerPressed += OnPreviewCanvasPointerPressed;

        ProcessButton.Click += (_, _) => ProcessCurrentImage(showErrors: true);
        BeginButton.Click += (_, _) => BeginDrawing();

        // Resize controls
        SizeSlider.ValueChanged += OnSizeSliderChanged;
        WidthInput.LostFocus += (_, _) => ApplyWidthInput();
        HeightInput.LostFocus += (_, _) => ApplyHeightInput();
        ScaleInput.LostFocus += (_, _) => ApplyScaleInput();
        WidthInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyWidthInput(); };
        HeightInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyHeightInput(); };
        ScaleInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyScaleInput(); };
        FitFreeDrawBtn.Click += (_, _) => FitForFreeDraw();
        UpdatePillBtn.Click += (_, _) => OpenUpdateUrl();

        // Drawing Mode (Bot / Humanize) controls — synchronized across AutoColor & General tabs
        AutoColorBotModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Bot, announce: true);
        AutoColorHumanizeModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Humanize, announce: true);
        GeneralBotModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Bot, announce: true);
        GeneralHumanizeModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Humanize, announce: true);

        AutoColorHumanizeSlider.ValueChanged += (_, _) =>
            ApplyHumanizeStrength((int)Math.Round(AutoColorHumanizeSlider.Value));
        GeneralHumanizeSlider.ValueChanged += (_, _) =>
            ApplyHumanizeStrength((int)Math.Round(GeneralHumanizeSlider.Value));

        AutoColorHumanizeStyleCombo.SelectionChanged += (_, _) =>
        {
            ApplyHumanizeStyle((HumanizeStyle)Math.Clamp(AutoColorHumanizeStyleCombo.SelectedIndex, 0, 2));
            ScheduleLivePreviewRefresh();
        };
        GeneralHumanizeStyleCombo.SelectionChanged += (_, _) =>
        {
            ApplyHumanizeStyle((HumanizeStyle)Math.Clamp(GeneralHumanizeStyleCombo.SelectedIndex, 0, 2));
            ScheduleLivePreviewRefresh();
        };
        HumanizeLineExtractorCombo.SelectionChanged += (_, _) => ScheduleLivePreviewRefresh();
        AutoColorHumanizeCanvasCombo.SelectionChanged += (_, _) =>
            ApplyHumanizeCanvasType((HumanizeCanvasType)Math.Clamp(AutoColorHumanizeCanvasCombo.SelectedIndex, 0, 1));
        GeneralHumanizeCanvasCombo.SelectionChanged += (_, _) =>
            ApplyHumanizeCanvasType((HumanizeCanvasType)Math.Clamp(GeneralHumanizeCanvasCombo.SelectedIndex, 0, 1));

        // Timing controls (Interval ticks / Click Delay ms) & Speed Presets
        IntervalTicksInput.TextChanged += (_, _) =>
        {
            UpdateIntervalMsHint();
            UpdatePresetSelection();
        };
        ClickDelayInput.TextChanged += (_, _) => UpdatePresetSelection();
        FreeDrawBypassCheck.IsCheckedChanged += (_, _) => UpdatePresetSelection();
        SmartStitchCheck.IsCheckedChanged += (_, _) => UpdateSmartStitchState();

        PresetFreeDrawClassicBtn.Click += (_, _) =>
            ApplySpeedPreset(10000L, 600, freeDrawBypass: true, "Free Draw Classic");
        PresetFreeDraw7500Btn.Click += (_, _) =>
            ApplySpeedPreset(7500L, 600, freeDrawBypass: true, "Free Draw 7500");
        PresetTurboPaintBtn.Click += (_, _) =>
            ApplySpeedPreset(2500L, 50, freeDrawBypass: false, "Turbo / Paint");

        // Auto-Color controls
        AutoColorModeCombo.SelectionChanged += (_, _) => UpdateModeVisibility();
        AutoSkipBgCheck.IsCheckedChanged += (_, _) => UpdateAutoSkipBgState();
        QuantizeSlider.ValueChanged += (_, _) =>
        {
            if (QuantizeCountLabel is not null)
                QuantizeCountLabel.Text = ((int)Math.Round(QuantizeSlider.Value)).ToString();
        };
        WhiteThresholdSlider.ValueChanged += (_, _) =>
        {
            if (WhiteThresholdLabel is not null)
                WhiteThresholdLabel.Text = ((int)Math.Round(WhiteThresholdSlider.Value)).ToString();
        };
        BwThresholdSlider.ValueChanged += (_, _) =>
        {
            if (BwThresholdLabel is not null)
                BwThresholdLabel.Text = ((int)Math.Round(BwThresholdSlider.Value)).ToString();
            ScheduleLivePreviewRefresh();
        };
        BwProcessModeCombo.SelectionChanged += (_, _) => ScheduleLivePreviewRefresh();
        BwDenoiseSpecklesCheck.IsCheckedChanged += (_, _) => ScheduleLivePreviewRefresh();
        BwTwoTonePencilCheck.IsCheckedChanged += (_, _) => ScheduleLivePreviewRefresh();
        BwInvertCheck.IsCheckedChanged += (_, _) => ScheduleLivePreviewRefresh();
        BwOutlineCheck.IsCheckedChanged += (_, _) => ScheduleLivePreviewRefresh();
        PreviewPaperCheck.IsCheckedChanged += (_, _) => ScheduleLivePreviewRefresh();
        PreviewGhostCheck.IsCheckedChanged += (_, _) => ScheduleLivePreviewRefresh();
        BwAutoOtsuBtn.Click += (_, _) => ApplyAutoOtsuThreshold();

        PickSwatchesButton.Click += OnPickSwatchesClick;
        SavePaletteButton.Click += async (_, _) => await SavePaletteAsync();
        LoadPaletteButton.Click += async (_, _) => await LoadPaletteAsync();
        ClearPaletteButton.Click += (_, _) =>
        {
            PaletteSwatches.Clear();
            SaveLastPalette();
            SetStatus("Cleared all palette swatches.");
        };
        PickHexBoxButton.Click += OnPickHexBoxClick;

        // Auto Brush Thickness & Transparency controls (v2.4.0)
        BrushPresetCombo.SelectionChanged += (_, _) =>
        {
            if (_applyingBrushPreset) return;
            var preset = (BrushAppPreset)Math.Clamp(BrushPresetCombo.SelectedIndex, 0, 2);
            ApplyBrushPreset(preset, announce: true);
        };
        PickSizeBoxBtn.Click += OnPickSizeBoxClick;
        ClearSizeBoxBtn.Click += (_, _) =>
        {
            _sizeBoxPos = null;
            AutoBrushSizeCheck.IsChecked = false;
            UpdateBrushBoxLabels();
            SaveCurrentSettings();
            SetStatus("Cleared Brush Size box coordinates.");
        };
        TestSizeBoxBtn.Click += async (_, _) => await TestSizeBoxAsync();

        PickTranspBoxBtn.Click += OnPickTranspBoxClick;
        ClearTranspBoxBtn.Click += (_, _) =>
        {
            _transpBoxPos = null;
            AutoTransparencyCheck.IsChecked = false;
            UpdateBrushBoxLabels();
            SaveCurrentSettings();
            SetStatus("Cleared Transparency box coordinates.");
        };
        TestTranspBoxBtn.Click += async (_, _) => await TestTranspBoxAsync();

        // Layers & Actions
        SelectAllLayersBtn.Click += (_, _) => SetAllLayersEnabled(true);
        DeselectAllLayersBtn.Click += (_, _) => SetAllLayersEnabled(false);
        FullPreviewBtn.Click += (_, _) => ShowFullPreview();
        HideTinyLayersBtn.Click += (_, _) => HideTinyLayers(30);
        ResumeLayersBtn.Click += (_, _) => ResumeRemainingLayers();
        ClearActionsBtn.Click += (_, _) =>
        {
            MacroActions.Clear();
            SaveLastActions();
            SetStatus("Cleared all color-switch actions.");
        };

        // Profiles & Custom Hotkeys
        ApplyProfileBtn.Click += (_, _) => ApplySelectedProfile();
        SaveProfileBtn.Click += (_, _) => SaveCurrentAsProfile();
        DeleteProfileBtn.Click += (_, _) => DeleteSelectedCustomProfile();

        StartHotkeyBtn.Click += (_, _) => BeginHotkeyCapture("start");
        PauseHotkeyBtn.Click += (_, _) => BeginHotkeyCapture("pause");
        StopHotkeyBtn.Click += (_, _) => BeginHotkeyCapture("stop");
        SkipLayerHotkeyBtn.Click += (_, _) => BeginHotkeyCapture("skip");
        ResetHotkeysBtn.Click += (_, _) => ResetHotkeysToDefault();

        _appSettings = AppSettings.Load(SettingsPath);
        ApplyAppSettingsToUi(_appSettings);
        RefreshProfileCombo();

        // Live Instruction Bar: wire hover tips across static, tabbed, and dynamic controls
        Opened += (_, _) =>
        {
            RegisterHoverHelpTree(this);
            _ = CheckForUpdatesQuietlyAsync();
        };
        PointerExited += (_, _) => ClearHoverHelp();
        MainTabControl.SelectionChanged += (_, _) =>
            Dispatcher.UIThread.Post(() => RegisterHoverHelpTree(this), DispatcherPriority.Loaded);
        PaletteSwatchesItemsControl.ContainerPrepared += (_, e) =>
            Dispatcher.UIThread.Post(() => RegisterHoverHelpTree(e.Container), DispatcherPriority.Loaded);
        ColorLayersItemsControl.ContainerPrepared += (_, e) =>
            Dispatcher.UIThread.Post(() => RegisterHoverHelpTree(e.Container), DispatcherPriority.Loaded);
        MacroActionsItemsControl.ContainerPrepared += (_, e) =>
            Dispatcher.UIThread.Post(() => RegisterHoverHelpTree(e.Container), DispatcherPriority.Loaded);
        RegisterHoverHelpTree(this);

        LoadLastPalette();
        LoadLastActions();
        NativeInput.Start();
    }

    private void Cleanup()
    {
        _livePreviewTimer.Stop();
        StopHotkeyCapture();
        StopScreenPickers();
        SaveCurrentSettings();
        StrokeEngine.Halt();
        NativeInput.Stop();
        ClearProcessedData();
        _resizedBitmap?.Dispose();
        _rawBitmap?.Dispose();
        _displayedBitmap?.Dispose();
    }

    private void SetStatus(string text, bool isWarning = false)
    {
        StatusBanner.Text = text;
        _statusOverrideText = text;
        _statusOverrideIsWarning = isWarning;
        UpdateHoverHelpDisplay();
    }

    private void RegisterHoverHelpTree(Control? root)
    {
        if (root is null) return;

        var visited = new HashSet<object>();
        var queue = new Queue<object>();
        queue.Enqueue(root);
        visited.Add(root);

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();

            if (node is Control ctrl)
            {
                WireHoverHelpControl(ctrl);

                if (ctrl.ContextMenu is Control ctxMenu && visited.Add(ctxMenu))
                    queue.Enqueue(ctxMenu);
            }

            if (node is ILogical logical)
            {
                foreach (var child in logical.GetLogicalChildren())
                {
                    if (child is not null && visited.Add(child))
                        queue.Enqueue(child);
                }
            }

            if (node is Visual visual)
            {
                foreach (var child in visual.GetVisualChildren())
                {
                    if (child is not null && visited.Add(child))
                        queue.Enqueue(child);
                }
            }
        }
    }

    private void WireHoverHelpControl(Control ctrl)
    {
        if (!_hoverHelpWired.Add(ctrl)) return;
        if (ToolTip.GetTip(ctrl) is not string tip || string.IsNullOrWhiteSpace(tip)) return;

        ctrl.PointerEntered += OnTooltipControlPointerEntered;
        ctrl.PointerExited += OnTooltipControlPointerExited;
    }

    private void OnTooltipControlPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Control ctrl) return;
        if (ToolTip.GetTip(ctrl) is not string tip || string.IsNullOrWhiteSpace(tip)) return;

        _statusOverrideText = null;
        _statusOverrideIsWarning = false;
        _hoveredTooltipControls.Remove(ctrl);
        _hoveredTooltipControls.Add(ctrl);
        UpdateHoverHelpDisplay();
    }

    private void OnTooltipControlPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is not Control ctrl) return;
        _hoveredTooltipControls.Remove(ctrl);
        UpdateHoverHelpDisplay();
    }

    private void ClearHoverHelp()
    {
        _hoveredTooltipControls.Clear();
        if (!_statusOverrideIsWarning)
            _statusOverrideText = null;
        UpdateHoverHelpDisplay();
    }

    private void UpdateHoverHelpDisplay()
    {
        if (HoverHelpText is null || HoverHelpCard is null) return;

        if (!string.IsNullOrWhiteSpace(_statusOverrideText))
        {
            HoverHelpText.Text = _statusOverrideText;
            HoverHelpCard.Classes.Set("WarningActive", _statusOverrideIsWarning);
            HoverHelpCard.Classes.Set("HoverActive", !_statusOverrideIsWarning);
            if (HoverHelpIcon is not null)
                HoverHelpIcon.Text = _statusOverrideIsWarning ? "!" : "?";
            return;
        }

        HoverHelpCard.Classes.Set("WarningActive", false);
        if (HoverHelpIcon is not null)
            HoverHelpIcon.Text = "?";

        for (int i = _hoveredTooltipControls.Count - 1; i >= 0; i--)
        {
            var ctrl = _hoveredTooltipControls[i];
            if (ctrl.IsVisible && ToolTip.GetTip(ctrl) is string tip && !string.IsNullOrWhiteSpace(tip))
            {
                HoverHelpText.Text = tip;
                HoverHelpCard.Classes.Set("HoverActive", true);
                return;
            }
            _hoveredTooltipControls.RemoveAt(i);
        }

        HoverHelpText.Text = _defaultHoverHelpText;
        HoverHelpCard.Classes.Set("HoverActive", false);
    }

    private void SaveCurrentSettings()
    {
        try
        {
            var snap = CaptureCurrentAppSettings();
            snap.CustomProfiles = _appSettings.CustomProfiles;
            _appSettings = snap;
            AppSettings.Save(SettingsPath, _appSettings);
        }
        catch { /* ignore settings save errors */ }
    }

    private AppSettings CaptureCurrentAppSettings()
    {
        var draw = ReadDrawSettings();
        var auto = ReadAutoColorOptions(draw);
        return new AppSettings
        {
            Mode = draw.Mode,
            HumanizeStrengthPct = _humanizeStrengthPct,
            HumanizeContourFirst = draw.HumanizeContourFirst,
            HumanizeMinContourLength = draw.HumanizeMinContourLength,
            HumanizeCannySketch = draw.HumanizeCannySketch,
            HumanizeJitterScale = draw.HumanizeJitterScale,
            HumanizeDelayScale = draw.HumanizeDelayScale,
            HumanizeOvershoot = draw.HumanizeOvershoot,
            HumanizeStyle = draw.HumanizeStyle,
            HumanizeLineExtractor = draw.HumanizeLineExtractor,
            HumanizeCanvasType = draw.HumanizeCanvasType,
            HumanizeMarkerFill = draw.HumanizeMarkerFill,
            HumanizeHatchDensity = draw.HumanizeHatchDensity,
            HumanizeUndoRealismPct = draw.HumanizeUndoRealismPct,
            HumanizeGesturePass = draw.HumanizeGesturePass,
            AutoBrushSizeEnabled = draw.AutoBrushSizeEnabled,
            AutoTransparencyEnabled = draw.AutoTransparencyEnabled,
            SizeBoxX = draw.SizeBoxPosition.HasValue ? (int)MathF.Round(draw.SizeBoxPosition.Value.X) : null,
            SizeBoxY = draw.SizeBoxPosition.HasValue ? (int)MathF.Round(draw.SizeBoxPosition.Value.Y) : null,
            TransparencyBoxX = draw.TransparencyBoxPosition.HasValue ? (int)MathF.Round(draw.TransparencyBoxPosition.Value.X) : null,
            TransparencyBoxY = draw.TransparencyBoxPosition.HasValue ? (int)MathF.Round(draw.TransparencyBoxPosition.Value.Y) : null,
            BrushSwitchDelayMs = draw.BrushSwitchDelayMs,
            BrushPreset = draw.BrushPreset,
            BrushSizeMin = draw.BrushSizeMin,
            BrushSizeMax = draw.BrushSizeMax,
            BrushSizeDecimals = draw.BrushSizeDecimals,
            OpacityInputMode = draw.OpacityInputMode,
            MaxTransparencyPct = draw.MaxTransparencyPct,
            AppendPercentToTransparency = draw.AppendPercentToTransparency,
            MarkerFillPixelsPerUnit = draw.MarkerFillPixelsPerUnit,
            TierSizeGesture = draw.TierSizeGesture,
            TierTranspGesture = draw.TierTranspGesture,
            TierSizeMacro = draw.TierSizeMacro,
            TierTranspMacro = draw.TierTranspMacro,
            TierSizeSecondary = draw.TierSizeSecondary,
            TierTranspSecondary = draw.TierTranspSecondary,
            TierSizeMicro = draw.TierSizeMicro,
            TierTranspMicro = draw.TierTranspMicro,
            TierSizeMarkerFill = draw.TierSizeMarkerFill,
            TierTranspMarkerFill = draw.TierTranspMarkerFill,
            TierSizeCrossHatch = draw.TierSizeCrossHatch,
            TierTranspCrossHatch = draw.TierTranspCrossHatch,
            Algorithm = draw.Algorithm,
            SmartStitchStrokes = draw.SmartStitchStrokes,
            MaxStitchGapPx = draw.MaxStitchGapPx,
            IntervalTicks = draw.IntervalTicks,
            ClickDelayMs = draw.ClickDelayMs,
            FreeDrawBypass = draw.FreeDrawBypass,
            AutoColorEnabled = AutoColorEnableCheck.IsChecked == true,
            ColorMode = auto.Mode,
            QuantizationColors = auto.QuantizationColors,
            IncludeHashInHex = IncludeHashCheck.IsChecked == true,
            PauseBetweenLayers = auto.PauseBetweenLayers,
            AutoSkipBackground = auto.AutoSkipBackground,
            BackgroundTolerance = auto.BackgroundTolerance,
            SkipNearWhite = auto.SkipNearWhite,
            WhiteThreshold = auto.WhiteThreshold,
            SmoothColors = auto.SmoothColors,
            MergeSimilarColors = auto.MergeSimilarColors,
            MergeColorThreshold = auto.MergeColorThreshold,
            EnableDithering = auto.EnableDithering,
            DrawDarkestLast = auto.DrawDarkestLast,
            MinSpecklePixels = draw.MinChunkPixels,
            ScanlineStep = draw.ScanlineStep,
            ColorSwitchDelayMs = draw.ColorSwitchDelayMs,
            BwThreshold = (int)Math.Round(BwThresholdSlider.Value),
            BwInvert = BwInvertCheck.IsChecked == true,
            BwOutline = BwOutlineCheck.IsChecked == true,
            BwProcessMode = (BwProcessMode)Math.Clamp(BwProcessModeCombo.SelectedIndex, 0, 2),
            BwDenoiseSpeckles = BwDenoiseSpecklesCheck.IsChecked == true,
            BwTwoTonePencil = BwTwoTonePencilCheck.IsChecked == true,
            PreviewPaperMode = PreviewPaperCheck.IsChecked == true,
            PreviewOriginalGhost = PreviewGhostCheck.IsChecked == true,
            Hotkeys = _hotkeys.Clone()
        };
    }

    private void ApplyAppSettingsToUi(AppSettings cfg)
    {
        _applyingSettings = true;
        try
        {
        _hotkeys = (cfg.Hotkeys ?? new HotkeyConfig()).Clone();
        ApplyHotkeysToEngineAndUi();

        ApplyHumanizeStrength(cfg.HumanizeStrengthPct);
        ApplyHumanizeStyle(cfg.HumanizeStyle);
        HumanizeLineExtractorCombo.SelectedIndex = Math.Clamp((int)cfg.HumanizeLineExtractor, 0, 2);
        ApplyHumanizeCanvasType(cfg.HumanizeCanvasType);
        HumanizeMarkerFillCheck.IsChecked = cfg.HumanizeMarkerFill;
        HumanizeHatchDensityInput.Text = Math.Clamp(cfg.HumanizeHatchDensity, 1, 5).ToString(CultureInfo.InvariantCulture);
        HumanizeUndoRealismInput.Text = Math.Clamp(cfg.HumanizeUndoRealismPct, 0, 10).ToString(CultureInfo.InvariantCulture);
        HumanizeGesturePassCheck.IsChecked = cfg.HumanizeGesturePass;

        _applyingBrushPreset = true;
        try
        {
            BrushPresetCombo.SelectedIndex = Math.Clamp((int)cfg.BrushPreset, 0, 2);
            _brushSizeMin = cfg.BrushSizeMin > 0 ? cfg.BrushSizeMin : 0.05;
            _brushSizeMax = cfg.BrushSizeMax > _brushSizeMin ? cfg.BrushSizeMax : 2.00;
            _brushSizeDecimals = Math.Clamp(cfg.BrushSizeDecimals, 0, 2);
            AutoBrushSizeCheck.IsChecked = cfg.AutoBrushSizeEnabled;
            AutoTransparencyCheck.IsChecked = cfg.AutoTransparencyEnabled;
            _sizeBoxPos = cfg.SizeBoxX.HasValue && cfg.SizeBoxY.HasValue ? new Vector2(cfg.SizeBoxX.Value, cfg.SizeBoxY.Value) : null;
            _transpBoxPos = cfg.TransparencyBoxX.HasValue && cfg.TransparencyBoxY.HasValue ? new Vector2(cfg.TransparencyBoxX.Value, cfg.TransparencyBoxY.Value) : null;
            BrushSwitchDelayInput.Text = Math.Clamp(cfg.BrushSwitchDelayMs, 50, 1500).ToString(CultureInfo.InvariantCulture);
            OpacityModeCombo.SelectedIndex = cfg.OpacityInputMode == OpacityMode.Opacity100To5 ? 1 : 0;
            AppendPercentCheck.IsChecked = cfg.AppendPercentToTransparency;
            MarkerFillPxPerUnitInput.Text = Math.Clamp(cfg.MarkerFillPixelsPerUnit, 0.5, 100.0).ToString("0.##", CultureInfo.InvariantCulture);

            string fmt = _brushSizeDecimals == 0 ? "0" : (_brushSizeDecimals == 1 ? "0.0" : "0.00");
            TierSizeFillInput.Text = Math.Clamp(cfg.TierSizeMarkerFill, _brushSizeMin, _brushSizeMax).ToString(fmt, CultureInfo.InvariantCulture);
            TierTranspFillInput.Text = Math.Clamp(cfg.TierTranspMarkerFill, 0, 95).ToString(CultureInfo.InvariantCulture);
            TierSizeMacroInput.Text = Math.Clamp(cfg.TierSizeMacro, _brushSizeMin, _brushSizeMax).ToString(fmt, CultureInfo.InvariantCulture);
            TierTranspMacroInput.Text = Math.Clamp(cfg.TierTranspMacro, 0, 95).ToString(CultureInfo.InvariantCulture);
            TierSizeMidInput.Text = Math.Clamp(cfg.TierSizeSecondary, _brushSizeMin, _brushSizeMax).ToString(fmt, CultureInfo.InvariantCulture);
            TierTranspMidInput.Text = Math.Clamp(cfg.TierTranspSecondary, 0, 95).ToString(CultureInfo.InvariantCulture);
            TierSizeMicroInput.Text = Math.Clamp(cfg.TierSizeMicro, _brushSizeMin, _brushSizeMax).ToString(fmt, CultureInfo.InvariantCulture);
            TierTranspMicroInput.Text = Math.Clamp(cfg.TierTranspMicro, 0, 95).ToString(CultureInfo.InvariantCulture);
            TierSizeHatchInput.Text = Math.Clamp(cfg.TierSizeCrossHatch, _brushSizeMin, _brushSizeMax).ToString(fmt, CultureInfo.InvariantCulture);
            TierTranspHatchInput.Text = Math.Clamp(cfg.TierTranspCrossHatch, 0, 95).ToString(CultureInfo.InvariantCulture);
            TierSizeGestureInput.Text = Math.Clamp(cfg.TierSizeGesture, _brushSizeMin, _brushSizeMax).ToString(fmt, CultureInfo.InvariantCulture);
            TierTranspGestureInput.Text = Math.Clamp(cfg.TierTranspGesture, 0, 95).ToString(CultureInfo.InvariantCulture);
            UpdateBrushBoxLabels();
        }
        finally
        {
            _applyingBrushPreset = false;
        }

        ApplyDrawMode(cfg.Mode, announce: false);

        HumanizeContourFirstCheck.IsChecked = cfg.HumanizeContourFirst;
        HumanizeOvershootCheck.IsChecked = cfg.HumanizeOvershoot;
        HumanizeCannySketchCheck.IsChecked = cfg.HumanizeCannySketch;
        HumanizeMinLenInput.Text = Math.Clamp(cfg.HumanizeMinContourLength, 1, 20).ToString(CultureInfo.InvariantCulture);
        HumanizeJitterInput.Text = Math.Clamp(cfg.HumanizeJitterScale, 0.0, 2.0).ToString("0.0", CultureInfo.InvariantCulture);
        HumanizeDelayInput.Text = Math.Clamp(cfg.HumanizeDelayScale, 0.5, 2.0).ToString("0.0", CultureInfo.InvariantCulture);

        AlgorithmCombo.SelectedIndex = Math.Clamp((int)cfg.Algorithm, 0, 2);
        SmartStitchCheck.IsChecked = cfg.SmartStitchStrokes;
        StitchGapInput.Text = Math.Clamp(cfg.MaxStitchGapPx, 0, 4).ToString(CultureInfo.InvariantCulture);
        IntervalTicksInput.Text = Math.Clamp(cfg.IntervalTicks, 1000L, 500000L).ToString(CultureInfo.InvariantCulture);
        ClickDelayInput.Text = Math.Clamp(cfg.ClickDelayMs, 0, 5000).ToString(CultureInfo.InvariantCulture);
        FreeDrawBypassCheck.IsChecked = cfg.FreeDrawBypass;

        AutoColorEnableCheck.IsChecked = cfg.AutoColorEnabled;
        AutoColorModeCombo.SelectedIndex = cfg.ColorMode == AutoColorMode.PaletteSwatches ? 0 : 1;
        QuantizeSlider.Value = Math.Clamp(cfg.QuantizationColors, 2, 64);
        QuantizeCountLabel.Text = ((int)Math.Round(QuantizeSlider.Value)).ToString(CultureInfo.InvariantCulture);
        IncludeHashCheck.IsChecked = cfg.IncludeHashInHex;
        PauseBetweenLayersCheck.IsChecked = cfg.PauseBetweenLayers;

        AutoSkipBgCheck.IsChecked = cfg.AutoSkipBackground;
        BgToleranceInput.Text = Math.Clamp(cfg.BackgroundTolerance, 5, 60).ToString(CultureInfo.InvariantCulture);
        SkipWhiteCheck.IsChecked = cfg.SkipNearWhite;
        WhiteThresholdSlider.Value = Math.Clamp(cfg.WhiteThreshold, 180, 255);
        WhiteThresholdLabel.Text = ((int)Math.Round(WhiteThresholdSlider.Value)).ToString(CultureInfo.InvariantCulture);
        SmoothColorsCheck.IsChecked = cfg.SmoothColors;
        MergeSimilarCheck.IsChecked = cfg.MergeSimilarColors;
        DitherCheck.IsChecked = cfg.EnableDithering;
        DarkestLastCheck.IsChecked = cfg.DrawDarkestLast;
        MinSpeckleInput.Text = Math.Clamp(cfg.MinSpecklePixels, 1, 5000).ToString(CultureInfo.InvariantCulture);
        ScanlineStepInput.Text = Math.Clamp(cfg.ScanlineStep, 1, 6).ToString(CultureInfo.InvariantCulture);
        SwitchDelayInput.Text = Math.Clamp(cfg.ColorSwitchDelayMs, 50, 5000).ToString(CultureInfo.InvariantCulture);

        BwThresholdSlider.Value = Math.Clamp(cfg.BwThreshold, 1, 254);
        BwThresholdLabel.Text = ((int)Math.Round(BwThresholdSlider.Value)).ToString(CultureInfo.InvariantCulture);
        BwInvertCheck.IsChecked = cfg.BwInvert;
        BwOutlineCheck.IsChecked = cfg.BwOutline;
        BwProcessModeCombo.SelectedIndex = Math.Clamp((int)cfg.BwProcessMode, 0, 2);
        BwDenoiseSpecklesCheck.IsChecked = cfg.BwDenoiseSpeckles;
        BwTwoTonePencilCheck.IsChecked = cfg.BwTwoTonePencil;
        PreviewPaperCheck.IsChecked = cfg.PreviewPaperMode;
        PreviewGhostCheck.IsChecked = cfg.PreviewOriginalGhost;

        UpdateSmartStitchState();
        UpdateAutoSkipBgState();
        UpdateIntervalMsHint();
        UpdatePresetSelection();
        UpdateModeVisibility();
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    private void RefreshProfileCombo(string? selectName = null)
    {
        var items = new List<string>(AppSettings.BuiltInProfileNames);
        if (_appSettings.CustomProfiles is not null)
        {
            foreach (var name in _appSettings.CustomProfiles.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (!items.Contains(name, StringComparer.OrdinalIgnoreCase))
                    items.Add(name);
            }
        }
        ProfileCombo.ItemsSource = items;
        if (!string.IsNullOrEmpty(selectName))
        {
            int idx = items.FindIndex(x => string.Equals(x, selectName, StringComparison.OrdinalIgnoreCase));
            ProfileCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        else if (ProfileCombo.SelectedIndex < 0 && items.Count > 0)
        {
            ProfileCombo.SelectedIndex = 0;
        }
    }

    private void ApplySelectedProfile()
    {
        if (ProfileCombo.SelectedItem is not string name || string.IsNullOrWhiteSpace(name)) return;
        AppSettings chosen;
        if (_appSettings.CustomProfiles is not null && _appSettings.CustomProfiles.TryGetValue(name, out var custom))
        {
            chosen = custom.CloneSnapshot();
        }
        else
        {
            chosen = AppSettings.CreateBuiltInProfile(name);
            chosen.Hotkeys = _hotkeys.Clone();
        }
        ApplyAppSettingsToUi(chosen);
        SaveCurrentSettings();
        SetStatus($"Applied profile \"{name}\".");
    }

    private void SaveCurrentAsProfile()
    {
        string name = (ProfileNameInput.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus("Enter a profile name first before clicking Save.", isWarning: true);
            return;
        }
        if (AppSettings.BuiltInProfileNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            SetStatus("Pick a custom name instead of overwriting a built-in profile.", isWarning: true);
            return;
        }

        _appSettings.CustomProfiles ??= new Dictionary<string, AppSettings>(StringComparer.OrdinalIgnoreCase);
        _appSettings.CustomProfiles[name] = CaptureCurrentAppSettings().CloneSnapshot();
        SaveCurrentSettings();
        RefreshProfileCombo(selectName: name);
        ProfileNameInput.Text = string.Empty;
        SetStatus($"Saved custom profile \"{name}\".");
    }

    private void DeleteSelectedCustomProfile()
    {
        if (ProfileCombo.SelectedItem is not string name || string.IsNullOrWhiteSpace(name)) return;
        if (AppSettings.BuiltInProfileNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            SetStatus("Built-in profiles cannot be deleted.", isWarning: true);
            return;
        }
        if (_appSettings.CustomProfiles?.Remove(name) == true)
        {
            SaveCurrentSettings();
            RefreshProfileCombo();
            SetStatus($"Deleted custom profile \"{name}\".");
        }
    }

    private void ApplyHotkeysToEngineAndUi()
    {
        StrokeEngine.PauseHotkey = _hotkeys.PauseKey;
        StrokeEngine.StopHotkey = _hotkeys.StopKey;
        StrokeEngine.SkipLayerHotkey = _hotkeys.SkipLayerKey;

        StartHotkeyBtn.Content = HotkeyConfig.FormatKeyName(_hotkeys.StartKey);
        PauseHotkeyBtn.Content = HotkeyConfig.FormatKeyName(_hotkeys.PauseKey);
        StopHotkeyBtn.Content = HotkeyConfig.FormatKeyName(_hotkeys.StopKey);
        SkipLayerHotkeyBtn.Content = HotkeyConfig.FormatKeyName(_hotkeys.SkipLayerKey);

        string sStart = HotkeyConfig.FormatShortKeyName(_hotkeys.StartKey);
        string sPause = HotkeyConfig.FormatShortKeyName(_hotkeys.PauseKey);
        string sSkip = HotkeyConfig.FormatShortKeyName(_hotkeys.SkipLayerKey);
        string sStop = HotkeyConfig.FormatShortKeyName(_hotkeys.StopKey);
        _defaultHoverHelpText =
            $"Hover any control for help. Hotkeys: {sStart} = Start | {sPause} = Pause | {sSkip} = Skip Layer | {sStop} = Stop";
        UpdateHoverHelpDisplay();
    }

    private string FormatHudHotkeyHint()
    {
        string sPause = HotkeyConfig.FormatShortKeyName(_hotkeys.PauseKey);
        string sSkip = HotkeyConfig.FormatShortKeyName(_hotkeys.SkipLayerKey);
        string sStop = HotkeyConfig.FormatShortKeyName(_hotkeys.StopKey);
        return $"{sPause} Pause · {sSkip} Skip Layer · {sStop} Stop";
    }

    private void BeginHotkeyCapture(string slot)
    {
        StopScreenPickers();
        StopHotkeyCapture();
        _capturingHotkeySlot = slot;
        Button targetBtn = slot switch
        {
            "start" => StartHotkeyBtn,
            "pause" => PauseHotkeyBtn,
            "stop" => StopHotkeyBtn,
            _ => SkipLayerHotkeyBtn
        };
        targetBtn.Content = "Press any key...";
        SetStatus($"Press any keyboard key to bind '{slot}' hotkey (Esc to cancel).");
        NativeInput.KeyReleased += OnHotkeyCaptureKeyReleased;
    }

    private void StopHotkeyCapture()
    {
        if (_capturingHotkeySlot is null) return;
        _capturingHotkeySlot = null;
        NativeInput.KeyReleased -= OnHotkeyCaptureKeyReleased;
        ApplyHotkeysToEngineAndUi();
    }

    private void OnHotkeyCaptureKeyReleased(object? sender, KeyboardHookEventArgs e)
    {
        var key = e.Data.KeyCode;
        string? slot = _capturingHotkeySlot;
        if (slot is null) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_capturingHotkeySlot is null) return;
            if (key == KeyCode.VcEscape)
            {
                StopHotkeyCapture();
                SetStatus("Cancelled hotkey rebind.");
                return;
            }

            switch (slot)
            {
                case "start": _hotkeys.StartKey = key; break;
                case "pause": _hotkeys.PauseKey = key; break;
                case "stop": _hotkeys.StopKey = key; break;
                case "skip": _hotkeys.SkipLayerKey = key; break;
            }

            StopHotkeyCapture();
            SaveCurrentSettings();
            SetStatus($"Bound '{slot}' hotkey to {HotkeyConfig.FormatKeyName(key)}.");
        });
    }

    private void ResetHotkeysToDefault()
    {
        StopHotkeyCapture();
        _hotkeys = new HotkeyConfig();
        ApplyHotkeysToEngineAndUi();
        SaveCurrentSettings();
        SetStatus("Hotkeys reset to defaults.");
    }

    private async Task CheckForUpdatesQuietlyAsync()
    {
        var info = await UpdateChecker.CheckLatestReleaseAsync();
        if (info is null) return;

        Dispatcher.UIThread.Post(() =>
        {
            _pendingUpdateUrl = info.ReleaseUrl;
            UpdatePillBtn.Content = $"Update {info.TagName} ↗";
            UpdatePillBtn.IsVisible = true;
            RegisterHoverHelpTree(UpdatePillBtn);
        });
    }

    private void OpenUpdateUrl()
    {
        if (string.IsNullOrWhiteSpace(_pendingUpdateUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _pendingUpdateUrl,
                UseShellExecute = true
            });
        }
        catch { /* ignore browser launch errors */ }
    }

    private void FitForFreeDraw()
    {
        if (_rawBitmap is null)
        {
            SetStatus("Please open or paste an image first before resizing.", isWarning: true);
            return;
        }
        int maxSide = Math.Max(_rawBitmap.Width, _rawBitmap.Height);
        if (maxSide <= 300 && _resizedBitmap is not null && Math.Max(_resizedBitmap.Width, _resizedBitmap.Height) <= 300)
        {
            SetStatus($"Image is already Free Draw friendly ({_resizedBitmap.Width}×{_resizedBitmap.Height}).");
            return;
        }

        double ratio = 300.0 / maxSide;
        int newW = Math.Clamp((int)Math.Round(_rawBitmap.Width * ratio), 8, 300);
        int newH = Math.Clamp((int)Math.Round(_rawBitmap.Height * ratio), 8, 300);
        int pct = Math.Clamp((int)Math.Round(ratio * 100.0), 5, 400);
        ResizeTo(newW, newH, pct);
        SetStatus($"Resized to {newW}×{newH} ({pct}%) — ideal for crisp, fast Roblox Free Draw!");
    }

    private static string FormatHumanizeStrength(int pct)
    {
        int clamped = Math.Clamp(pct, 10, 100);
        string tier = clamped <= 35 ? "Subtle" : clamped >= 70 ? "Organic" : "Balanced";
        return $"{clamped}% ({tier})";
    }

    private static string FormatDrawModeLabel(DrawSettings settings) =>
        settings.Mode == DrawMode.Humanize
            ? $"Humanize ({(int)Math.Round(Math.Clamp(settings.HumanizeStrength, 0.1, 1.0) * 100)}%)"
            : "Bot";

    private void ApplyDrawMode(DrawMode mode, bool announce)
    {
        _drawMode = mode;
        bool isHumanize = mode == DrawMode.Humanize;
        string hint = isHumanize
            ? "Natural curved strokes & human pacing (still fast)"
            : "Fast deterministic strokes";

        AutoColorBotModeBtn.Classes.Set("ModeActive", !isHumanize);
        AutoColorHumanizeModeBtn.Classes.Set("ModeActive", isHumanize);
        GeneralBotModeBtn.Classes.Set("ModeActive", !isHumanize);
        GeneralHumanizeModeBtn.Classes.Set("ModeActive", isHumanize);

        AutoColorModeHintText.Text = hint;
        GeneralModeHintText.Text = hint;

        AutoColorHumanizePanel.IsVisible = isHumanize;
        GeneralHumanizePanel.IsVisible = isHumanize;

        if (announce)
        {
            SetStatus(isHumanize
                ? $"Drawing Mode: Humanize · {FormatHumanizeStrength(_humanizeStrengthPct)} — natural curved strokes & human pacing."
                : "Drawing Mode: Bot — fast deterministic strokes.");
        }
    }

    private void ApplyHumanizeStrength(int pct)
    {
        if (_syncingDrawModeControls) return;
        _syncingDrawModeControls = true;
        try
        {
            _humanizeStrengthPct = Math.Clamp(pct, 10, 100);
            string label = FormatHumanizeStrength(_humanizeStrengthPct);

            if (AutoColorHumanizeSlider is not null && (int)Math.Round(AutoColorHumanizeSlider.Value) != _humanizeStrengthPct)
                AutoColorHumanizeSlider.Value = _humanizeStrengthPct;
            if (GeneralHumanizeSlider is not null && (int)Math.Round(GeneralHumanizeSlider.Value) != _humanizeStrengthPct)
                GeneralHumanizeSlider.Value = _humanizeStrengthPct;

            if (AutoColorHumanizeStrengthLabel is not null)
                AutoColorHumanizeStrengthLabel.Text = label;
            if (GeneralHumanizeStrengthLabel is not null)
                GeneralHumanizeStrengthLabel.Text = label;
        }
        finally
        {
            _syncingDrawModeControls = false;
        }
    }

    private static string FormatHumanizeStyleName(HumanizeStyle style) =>
        style switch
        {
            HumanizeStyle.ArtistLineart => "Artist Lineart",
            HumanizeStyle.ShadedSketch => "Shaded Sketch",
            _ => "Exact Speedpaint"
        };

    private void ApplyHumanizeStyle(HumanizeStyle style)
    {
        if (_syncingDrawModeControls) return;
        _syncingDrawModeControls = true;
        try
        {
            int idx = Math.Clamp((int)style, 0, 2);
            if (AutoColorHumanizeStyleCombo is not null && AutoColorHumanizeStyleCombo.SelectedIndex != idx)
                AutoColorHumanizeStyleCombo.SelectedIndex = idx;
            if (GeneralHumanizeStyleCombo is not null && GeneralHumanizeStyleCombo.SelectedIndex != idx)
                GeneralHumanizeStyleCombo.SelectedIndex = idx;
            if (HumanizeHatchDensityPanel is not null)
                HumanizeHatchDensityPanel.IsVisible = style == HumanizeStyle.ShadedSketch;
        }
        finally
        {
            _syncingDrawModeControls = false;
        }
    }

    private void ApplyHumanizeCanvasType(HumanizeCanvasType canvasType)
    {
        if (_syncingDrawModeControls) return;
        _syncingDrawModeControls = true;
        try
        {
            int idx = Math.Clamp((int)canvasType, 0, 1);
            if (AutoColorHumanizeCanvasCombo is not null && AutoColorHumanizeCanvasCombo.SelectedIndex != idx)
                AutoColorHumanizeCanvasCombo.SelectedIndex = idx;
            if (GeneralHumanizeCanvasCombo is not null && GeneralHumanizeCanvasCombo.SelectedIndex != idx)
                GeneralHumanizeCanvasCombo.SelectedIndex = idx;
        }
        finally
        {
            _syncingDrawModeControls = false;
        }
    }

    private void ScheduleLivePreviewRefresh()
    {
        if (_applyingSettings || _resizedBitmap is null) return;
        if (_monoProcessedBitmap is null && _autoColorResult is null) return;
        _livePreviewTimer.Stop();
        _livePreviewTimer.Start();
    }

    private void ApplyAutoOtsuThreshold()
    {
        if (_resizedBitmap is null)
        {
            SetStatus("Please open or paste an image first.", isWarning: true);
            return;
        }
        byte otsu = ColorEngine.ComputeAutoOtsuThreshold(_resizedBitmap);
        int clamped = Math.Clamp((int)otsu, 1, 254);
        BwThresholdSlider.Value = clamped;
        if (BwThresholdLabel is not null)
            BwThresholdLabel.Text = clamped.ToString(CultureInfo.InvariantCulture);
        SetStatus($"Auto-Otsu threshold set to {clamped}.");
        ScheduleLivePreviewRefresh();
    }

    private void UpdateSmartStitchState()
    {
        if (StitchGapInput is null || StitchGapRow is null || SmartStitchCheck is null) return;
        bool enabled = SmartStitchCheck.IsChecked == true;
        StitchGapInput.IsEnabled = enabled;
        StitchGapRow.Opacity = enabled ? 1.0 : 0.45;
    }

    private void UpdateAutoSkipBgState()
    {
        if (BgToleranceInput is null || BgToleranceRow is null || AutoSkipBgCheck is null) return;
        bool enabled = AutoSkipBgCheck.IsChecked == true;
        BgToleranceInput.IsEnabled = enabled;
        BgToleranceRow.Opacity = enabled ? 1.0 : 0.45;
    }

    private void UpdateIntervalMsHint()
    {
        if (IntervalMsHintText is null || IntervalTicksInput is null) return;
        string raw = (IntervalTicksInput.Text ?? string.Empty).Trim();
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks) && ticks > 0)
        {
            long clamped = Math.Clamp(ticks, 1000L, 500000L);
            double ms = clamped / 10000.0;
            IntervalMsHintText.Text = $"{ms.ToString("0.00", CultureInfo.InvariantCulture)} ms/step";
        }
        else
        {
            IntervalMsHintText.Text = "1.00 ms/step (default)";
        }
    }

    private void UpdatePresetSelection()
    {
        if (PresetFreeDrawClassicBtn is null || PresetFreeDraw7500Btn is null || PresetTurboPaintBtn is null)
            return;

        bool hasTicks = long.TryParse(IntervalTicksInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks);
        bool hasDelay = int.TryParse(ClickDelayInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay);
        bool bypass = FreeDrawBypassCheck.IsChecked == true;

        PresetFreeDrawClassicBtn.Classes.Set("PresetActive", hasTicks && hasDelay && ticks == 10000L && delay == 600 && bypass);
        PresetFreeDraw7500Btn.Classes.Set("PresetActive", hasTicks && hasDelay && ticks == 7500L && delay == 600 && bypass);
        PresetTurboPaintBtn.Classes.Set("PresetActive", hasTicks && hasDelay && ticks == 2500L && delay == 50 && !bypass);
    }

    private void ApplySpeedPreset(long intervalTicks, int clickDelayMs, bool freeDrawBypass, string label)
    {
        IntervalTicksInput.Text = intervalTicks.ToString(CultureInfo.InvariantCulture);
        ClickDelayInput.Text = clickDelayMs.ToString(CultureInfo.InvariantCulture);
        FreeDrawBypassCheck.IsChecked = freeDrawBypass;
        UpdateIntervalMsHint();
        UpdatePresetSelection();

        string bypassState = freeDrawBypass ? "ON" : "OFF";
        SetStatus($"Preset: {label} ({intervalTicks} ticks / {clickDelayMs} ms, Free Draw Bypass {bypassState}).");
    }

    private void UpdateModeVisibility()
    {
        if (PaletteModePanel is null || QuantizeModePanel is null) return;
        bool isPalette = AutoColorModeCombo.SelectedIndex == 0;
        PaletteModePanel.IsVisible = isPalette;
        QuantizeModePanel.IsVisible = !isPalette;
        StopScreenPickers();
        Dispatcher.UIThread.Post(() => RegisterHoverHelpTree(isPalette ? PaletteModePanel : QuantizeModePanel), DispatcherPriority.Loaded);
    }

    private async void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control) && FocusManager?.GetFocusedElement() is not TextBox)
        {
            e.Handled = true;
            await PasteFromClipboardAsync();
        }
    }

    private async Task OpenImageDialogAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Image",
            FileTypeFilter = new[] { FilePickerFileTypes.ImageAll },
            AllowMultiple = false
        });

        if (files.Count == 1)
        {
            var path = files[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                LoadImageFromPath(path);
        }
    }

    private async Task PasteFromClipboardAsync()
    {
        if (Clipboard is null) return;
        try
        {
            var filesObj = await Clipboard.GetDataAsync(DataFormats.Files);
            if (filesObj is IEnumerable<IStorageItem> items)
            {
                var firstPath = items.FirstOrDefault()?.TryGetLocalPath();
                if (!string.IsNullOrEmpty(firstPath) && File.Exists(firstPath))
                {
                    LoadImageFromPath(firstPath);
                    return;
                }
            }

            foreach (var fmt in new[] { "PNG", "image/png" })
            {
                var data = await Clipboard.GetDataAsync(fmt);
                if (data is byte[] bytes && bytes.Length > 0)
                {
                    LoadImageFromBytes(bytes);
                    return;
                }
            }

            SetStatus("Clipboard does not contain a supported PNG or image file.");
        }
        catch (Exception ex)
        {
            SetStatus($"Clipboard paste failed: {ex.Message}");
        }
    }

    private void LoadImageFromPath(string path)
    {
        using var decoded = SKBitmap.Decode(path);
        if (decoded is null)
        {
            SetStatus("Could not decode the selected image file.");
            return;
        }
        ApplyLoadedBitmap(decoded, Path.GetFileName(path));
    }

    private void LoadImageFromBytes(byte[] bytes)
    {
        using var decoded = SKBitmap.Decode(bytes);
        if (decoded is null)
        {
            SetStatus("Could not decode clipboard image.");
            return;
        }
        ApplyLoadedBitmap(decoded, "Clipboard Image");
    }

    private void ApplyLoadedBitmap(SKBitmap decoded, string label)
    {
        _humanizeStartPinNorm = null;
        ClearProcessedData();
        _rawBitmap?.Dispose();
        _resizedBitmap?.Dispose();

        _rawBitmap = ColorEngine.EnsureBgra8888(decoded);
        _resizedBitmap = _rawBitmap.Copy();

        UpdateDisplayedBitmap(_resizedBitmap);
        EmptyHintPanel.IsVisible = false;

        _updatingDimensions = true;
        SizeSlider.Value = 100;
        WidthInput.Text = _rawBitmap.Width.ToString();
        HeightInput.Text = _rawBitmap.Height.ToString();
        ScaleInput.Text = "100%";
        _updatingDimensions = false;

        string sizeTip = Math.Max(_rawBitmap.Width, _rawBitmap.Height) > 450
            ? " Tip: Click 'Fit 300px' for much faster Roblox Free Draw!"
            : " Click Process Image when ready.";
        SetStatus($"Loaded {label} ({_rawBitmap.Width}×{_rawBitmap.Height}).{sizeTip}");
    }

    private void ClearImage()
    {
        _humanizeStartPinNorm = null;
        ClearProcessedData();
        _resizedBitmap?.Dispose();
        _resizedBitmap = null;
        _rawBitmap?.Dispose();
        _rawBitmap = null;
        _displayedBitmap?.Dispose();
        _displayedBitmap = null;
        PreviewImageControl.Source = null;
        EmptyHintPanel.IsVisible = true;
        SetStatus("Image cleared.");
    }

    private void ClearStartPin(bool announce)
    {
        bool hadPin = _humanizeStartPinNorm.HasValue;
        _humanizeStartPinNorm = null;
        if (_resizedBitmap is not null && (_monoProcessedBitmap is not null || _autoColorResult is not null))
            ProcessCurrentImage(showErrors: false);
        if (announce)
            SetStatus(hadPin
                ? "Cleared start pin — using automatic Head/Focal mass detection."
                : "Already using automatic Head/Focal mass detection.");
    }

    private void OnPreviewCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_resizedBitmap is null || PreviewImageControl is null) return;
        var props = e.GetCurrentPoint(PreviewImageControl).Properties;
        bool pinMode = PinStartModeCheck.IsChecked == true;
        bool ctrlHeld = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (props.IsRightButtonPressed && pinMode && _humanizeStartPinNorm.HasValue)
        {
            e.Handled = true;
            ClearStartPin(announce: true);
            return;
        }

        if (!props.IsLeftButtonPressed || (!pinMode && !ctrlHeld))
            return;

        // Ignore clicks on the floating overlay buttons/checkboxes in the top-right corner
        if (e.Source is Control srcCtrl && (srcCtrl is CheckBox || srcCtrl is Button || srcCtrl.FindAncestorOfType<CheckBox>() is not null || srcCtrl.FindAncestorOfType<Button>() is not null))
            return;

        double boundsW = PreviewImageControl.Bounds.Width;
        double boundsH = PreviewImageControl.Bounds.Height;
        if (boundsW <= 1.0 || boundsH <= 1.0) return;

        double imgW = _resizedBitmap.Width;
        double imgH = _resizedBitmap.Height;
        double scale = Math.Min(boundsW / imgW, boundsH / imgH);
        double drawW = imgW * scale;
        double drawH = imgH * scale;
        double offsetX = (boundsW - drawW) * 0.5;
        double offsetY = (boundsH - drawH) * 0.5;

        var pos = e.GetPosition(PreviewImageControl);
        if (pos.X < offsetX - 4 || pos.X > offsetX + drawW + 4 || pos.Y < offsetY - 4 || pos.Y > offsetY + drawH + 4)
            return;

        float normX = (float)Math.Clamp((pos.X - offsetX) / Math.Max(1.0, drawW), 0.0, 1.0);
        float normY = (float)Math.Clamp((pos.Y - offsetY) / Math.Max(1.0, drawH), 0.0, 1.0);
        _humanizeStartPinNorm = new Vector2(normX, normY);
        e.Handled = true;

        int pxX = (int)MathF.Round(normX * Math.Max(1, _resizedBitmap.Width - 1));
        int pxY = (int)MathF.Round(normY * Math.Max(1, _resizedBitmap.Height - 1));
        if (_drawMode == DrawMode.Humanize || _monoProcessedBitmap is not null || _autoColorResult is not null)
            ProcessCurrentImage(showErrors: false);
        SetStatus($"Pinned start point @ ({pxX}, {pxY}) — Humanize will start here! Click 'Auto Start' to reset.");
    }

    private async Task SaveProcessedImageAsync()
    {
        SKBitmap? toSave = AutoColorEnableCheck.IsChecked == true
            ? (_humanizePreviewBitmap ?? _autoColorResult?.QuantizedPreview)
            : (_humanizePreviewBitmap ?? _monoProcessedBitmap);
        toSave ??= _resizedBitmap;
        if (toSave is null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Processed Image",
            DefaultExtension = "png",
            FileTypeChoices = new[] { PngFileFilter }
        });

        if (file is not null)
        {
            using var image = SKImage.FromBitmap(toSave);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            await using var stream = await file.OpenWriteAsync();
            encoded.SaveTo(stream);
            SetStatus("Saved processed PNG.");
        }
    }

    private void UpdateDisplayedBitmap(SKBitmap bmp)
    {
        _displayedBitmap?.Dispose();
        _displayedBitmap = bmp.ToAvaloniaBitmap();
        PreviewImageControl.Source = _displayedBitmap;
    }

    private void ClearProcessedData()
    {
        _completedLayersLastRun.Clear();
        if (ResumeLayersBtn is not null)
            ResumeLayersBtn.IsVisible = false;
        ColorLayers.Clear();
        _humanizePreviewBitmap?.Dispose();
        _humanizePreviewBitmap = null;
        _autoColorResult?.Dispose();
        _autoColorResult = null;
        _monoProcessedBitmap?.Dispose();
        _monoProcessedBitmap = null;
    }

    // Resizing
    private void OnSizeSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingDimensions || _rawBitmap is null) return;
        int pct = Math.Clamp((int)Math.Round(SizeSlider.Value), 10, 200);
        int newW = Math.Max(8, (int)Math.Round(_rawBitmap.Width * pct / 100.0));
        int newH = Math.Max(8, (int)Math.Round(_rawBitmap.Height * pct / 100.0));
        ResizeTo(newW, newH, pct);
    }

    private void ApplyWidthInput()
    {
        if (_updatingDimensions || _rawBitmap is null) return;
        if (!int.TryParse(WidthInput.Text, out int newW)) return;
        newW = Math.Clamp(newW, 8, 2048);
        int newH = LockAspectCheck.IsChecked == true
            ? Math.Clamp((int)Math.Round(newW * (_rawBitmap.Height / (double)_rawBitmap.Width)), 8, 2048)
            : (_resizedBitmap?.Height ?? _rawBitmap.Height);
        int pct = Math.Clamp((int)Math.Round(newW * 100.0 / _rawBitmap.Width), 1, 500);
        ResizeTo(newW, newH, pct);
    }

    private void ApplyHeightInput()
    {
        if (_updatingDimensions || _rawBitmap is null) return;
        if (!int.TryParse(HeightInput.Text, out int newH)) return;
        newH = Math.Clamp(newH, 8, 2048);
        int newW = LockAspectCheck.IsChecked == true
            ? Math.Clamp((int)Math.Round(newH * (_rawBitmap.Width / (double)_rawBitmap.Height)), 8, 2048)
            : (_resizedBitmap?.Width ?? _rawBitmap.Width);
        int pct = Math.Clamp((int)Math.Round(newH * 100.0 / _rawBitmap.Height), 1, 500);
        ResizeTo(newW, newH, pct);
    }

    private void ApplyScaleInput()
    {
        if (_updatingDimensions || _rawBitmap is null) return;
        string clean = (ScaleInput.Text ?? "").Replace("%", "").Trim();
        if (!int.TryParse(clean, out int pct)) return;
        pct = Math.Clamp(pct, 5, 400);
        int newW = Math.Clamp((int)Math.Round(_rawBitmap.Width * pct / 100.0), 8, 2048);
        int newH = Math.Clamp((int)Math.Round(_rawBitmap.Height * pct / 100.0), 8, 2048);
        ResizeTo(newW, newH, pct);
    }

    private void ResizeTo(int width, int height, int pct)
    {
        if (_rawBitmap is null) return;

        bool hadProcessed = _autoColorResult is not null || _monoProcessedBitmap is not null;
        _resizedBitmap?.Dispose();
        _resizedBitmap = ColorEngine.ResizeWithSketchSharpening(_rawBitmap, width, height);

        _updatingDimensions = true;
        WidthInput.Text = width.ToString();
        HeightInput.Text = height.ToString();
        ScaleInput.Text = $"{pct}%";
        SizeSlider.Value = Math.Clamp(pct, 10, 200);
        _updatingDimensions = false;

        if (hadProcessed)
        {
            ProcessCurrentImage(showErrors: false);
        }
        else if (_resizedBitmap is not null)
        {
            UpdateDisplayedBitmap(_resizedBitmap);
        }
    }

    // Screen Pickers (Swatches & Hex Box)
    private bool IsPointInsideMainWindow(int screenX, int screenY)
    {
        double scale = RenderScaling;
        int left = Position.X;
        int top = Position.Y;
        int right = left + (int)(Bounds.Width * scale);
        int bottom = top + (int)(Bounds.Height * scale);
        return screenX >= left && screenX <= right && screenY >= top && screenY <= bottom;
    }

    private void StopScreenPickers()
    {
        if (_isPickingSwatches)
        {
            NativeInput.MouseClicked -= OnSwatchMouseClicked;
            _isPickingSwatches = false;
            PickSwatchesButton.Content = "Pick Swatches from Screen";
        }
        if (_isPickingHexBox)
        {
            NativeInput.MouseClicked -= OnHexBoxMouseClicked;
            _isPickingHexBox = false;
            PickHexBoxButton.Content = "Quick Pick Hex Input Box";
        }
        if (_isPickingSizeBox)
        {
            NativeInput.MouseClicked -= OnSizeBoxMouseClicked;
            _isPickingSizeBox = false;
            PickSizeBoxBtn.Content = "Pick Size Box";
        }
        if (_isPickingTranspBox)
        {
            NativeInput.MouseClicked -= OnTranspBoxMouseClicked;
            _isPickingTranspBox = false;
            PickTranspBoxBtn.Content = "Pick Transp Box";
        }
    }

    private void UpdateBrushBoxLabels()
    {
        if (SizeBoxCoordsText is not null)
        {
            SizeBoxCoordsText.Text = _sizeBoxPos.HasValue
                ? $"Size box: ({(int)MathF.Round(_sizeBoxPos.Value.X)}, {(int)MathF.Round(_sizeBoxPos.Value.Y)})"
                : "Size box: not set";
        }
        if (TranspBoxCoordsText is not null)
        {
            TranspBoxCoordsText.Text = _transpBoxPos.HasValue
                ? $"Transparency box: ({(int)MathF.Round(_transpBoxPos.Value.X)}, {(int)MathF.Round(_transpBoxPos.Value.Y)})"
                : "Transparency box: not set";
        }
    }

    private void ApplyBrushPreset(BrushAppPreset preset, bool announce)
    {
        _applyingBrushPreset = true;
        try
        {
            if (preset == BrushAppPreset.FreeDrawDecimal)
            {
                _brushSizeMin = 0.05;
                _brushSizeMax = 2.00;
                _brushSizeDecimals = 2;
                OpacityModeCombo.SelectedIndex = 0;
                AppendPercentCheck.IsChecked = false;
                MarkerFillPxPerUnitInput.Text = "28";
                TierSizeFillInput.Text = "0.50";
                TierTranspFillInput.Text = "0";
                TierSizeMacroInput.Text = "0.25";
                TierTranspMacroInput.Text = "0";
                TierSizeMidInput.Text = "0.20";
                TierTranspMidInput.Text = "0";
                TierSizeMicroInput.Text = "0.10";
                TierTranspMicroInput.Text = "0";
                TierSizeHatchInput.Text = "0.12";
                TierTranspHatchInput.Text = "55";
                TierSizeGestureInput.Text = "0.15";
                TierTranspGestureInput.Text = "75";
                if (announce) SetStatus("Brush Preset: Free Draw! (0.05-2.00 thickness, 0-95% transparency, 28 px/unit).");
            }
            else if (preset == BrushAppPreset.ArtAppPixels)
            {
                _brushSizeMin = 1.0;
                _brushSizeMax = 100.0;
                _brushSizeDecimals = 1;
                OpacityModeCombo.SelectedIndex = 1;
                AppendPercentCheck.IsChecked = false;
                MarkerFillPxPerUnitInput.Text = "1";
                TierSizeFillInput.Text = "14.0";
                TierTranspFillInput.Text = "0";
                TierSizeMacroInput.Text = "4.0";
                TierTranspMacroInput.Text = "0";
                TierSizeMidInput.Text = "3.0";
                TierTranspMidInput.Text = "0";
                TierSizeMicroInput.Text = "1.5";
                TierTranspMicroInput.Text = "0";
                TierSizeHatchInput.Text = "2.0";
                TierTranspHatchInput.Text = "55";
                TierSizeGestureInput.Text = "2.0";
                TierTranspGestureInput.Text = "75";
                if (announce) SetStatus("Brush Preset: Art App (1-100 px, Opacity 100-5, 1 px/unit).");
            }
            else if (announce)
            {
                SetStatus("Brush Preset: Custom — keeping your current brush values.");
            }
        }
        finally
        {
            _applyingBrushPreset = false;
        }
    }

    private void OnPickSizeBoxClick(object? sender, RoutedEventArgs e)
    {
        if (_isPickingSizeBox)
        {
            StopScreenPickers();
            SetStatus("Cancelled Brush Size box pick.");
            return;
        }

        StopScreenPickers();
        _isPickingSizeBox = true;
        PickSizeBoxBtn.Content = "Click Size Box...";
        SetStatus("Left-click your game's Brush Thickness / Size text box (Right-click to cancel).");
        NativeInput.MouseClicked += OnSizeBoxMouseClicked;
    }

    private void OnSizeBoxMouseClicked(object? sender, MouseHookEventArgs e)
    {
        if (e.Data.Button == SharpHook.Native.MouseButton.Button2)
        {
            Dispatcher.UIThread.Post(() =>
            {
                StopScreenPickers();
                SetStatus("Cancelled Brush Size box pick.");
            });
            return;
        }
        if (e.Data.Button != SharpHook.Native.MouseButton.Button1) return;

        int x = e.Data.X;
        int y = e.Data.Y;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isPickingSizeBox || IsPointInsideMainWindow(x, y)) return;
            StopScreenPickers();
            _sizeBoxPos = new Vector2(x, y);
            AutoBrushSizeCheck.IsChecked = true;
            UpdateBrushBoxLabels();
            SaveCurrentSettings();
            SetStatus($"Brush Size box set @ ({x}, {y}) and Auto Size enabled!");
        });
    }

    private void OnPickTranspBoxClick(object? sender, RoutedEventArgs e)
    {
        if (_isPickingTranspBox)
        {
            StopScreenPickers();
            SetStatus("Cancelled Transparency box pick.");
            return;
        }

        StopScreenPickers();
        _isPickingTranspBox = true;
        PickTranspBoxBtn.Content = "Click Transp Box...";
        SetStatus("Left-click your game's Transparency / Opacity text box (Right-click to cancel).");
        NativeInput.MouseClicked += OnTranspBoxMouseClicked;
    }

    private void OnTranspBoxMouseClicked(object? sender, MouseHookEventArgs e)
    {
        if (e.Data.Button == SharpHook.Native.MouseButton.Button2)
        {
            Dispatcher.UIThread.Post(() =>
            {
                StopScreenPickers();
                SetStatus("Cancelled Transparency box pick.");
            });
            return;
        }
        if (e.Data.Button != SharpHook.Native.MouseButton.Button1) return;

        int x = e.Data.X;
        int y = e.Data.Y;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isPickingTranspBox || IsPointInsideMainWindow(x, y)) return;
            StopScreenPickers();
            _transpBoxPos = new Vector2(x, y);
            AutoTransparencyCheck.IsChecked = true;
            UpdateBrushBoxLabels();
            SaveCurrentSettings();
            SetStatus($"Transparency box set @ ({x}, {y}) and Auto Transparency enabled!");
        });
    }

    private async Task TestSizeBoxAsync()
    {
        if (!_sizeBoxPos.HasValue)
        {
            SetStatus("Click 'Pick Size Box' first before testing.", isWarning: true);
            return;
        }
        if (StrokeEngine.IsRunning) return;

        var draw = ReadDrawSettings();
        string formatted = BrushToolHelper.FormatBrushSize(draw.TierSizeSecondary, draw.BrushSizeMin, draw.BrushSizeMax, draw.BrushSizeDecimals);
        SetStatus($"Testing Size box @ ({(int)_sizeBoxPos.Value.X}, {(int)_sizeBoxPos.Value.Y}) -> '{formatted}'...");
        var pos = _sizeBoxPos.Value;
        await Task.Run(async () =>
        {
            NativeInput.FocusWindowAt((int)pos.X, (int)pos.Y);
            await NativeInput.WaitMs(80);
            await BrushToolHelper.ExecuteNumericBoxSwitchAsync(pos, formatted, draw.BrushSwitchDelayMs, isHumanize: false, strength: 0.5, rng: null);
        });
        SetStatus($"Sent test brush size '{formatted}' to ({(int)pos.X}, {(int)pos.Y}).");
    }

    private async Task TestTranspBoxAsync()
    {
        if (!_transpBoxPos.HasValue)
        {
            SetStatus("Click 'Pick Transp Box' first before testing.", isWarning: true);
            return;
        }
        if (StrokeEngine.IsRunning) return;

        var draw = ReadDrawSettings();
        string formatted = BrushToolHelper.FormatTransparency(draw.TierTranspCrossHatch, draw.OpacityInputMode, draw.MaxTransparencyPct, draw.AppendPercentToTransparency);
        SetStatus($"Testing Transp box @ ({(int)_transpBoxPos.Value.X}, {(int)_transpBoxPos.Value.Y}) -> '{formatted}'...");
        var pos = _transpBoxPos.Value;
        await Task.Run(async () =>
        {
            NativeInput.FocusWindowAt((int)pos.X, (int)pos.Y);
            await NativeInput.WaitMs(80);
            await BrushToolHelper.ExecuteNumericBoxSwitchAsync(pos, formatted, draw.BrushSwitchDelayMs, isHumanize: false, strength: 0.5, rng: null);
        });
        SetStatus($"Sent test transparency '{formatted}' to ({(int)pos.X}, {(int)pos.Y}).");
    }

    private void OnPickSwatchesClick(object? sender, RoutedEventArgs e)
    {
        if (_isPickingSwatches)
        {
            StopScreenPickers();
            SetStatus($"Captured {PaletteSwatches.Count} color swatches.");
            return;
        }

        StopScreenPickers();
        _isPickingSwatches = true;
        PickSwatchesButton.Content = "Stop Picking (Right-Click to Finish)";
        SetStatus("Left-click each color swatch in your game. Right-click anywhere to finish.");
        NativeInput.MouseClicked += OnSwatchMouseClicked;
    }

    private void OnSwatchMouseClicked(object? sender, MouseHookEventArgs e)
    {
        if (e.Data.Button == SharpHook.Native.MouseButton.Button2)
        {
            Dispatcher.UIThread.Post(() =>
            {
                StopScreenPickers();
                SetStatus($"Stopped picking. Total swatches: {PaletteSwatches.Count}.");
            });
            return;
        }

        if (e.Data.Button != SharpHook.Native.MouseButton.Button1) return;

        int x = e.Data.X;
        int y = e.Data.Y;
        var (r, g, b) = NativeInput.GetScreenPixelColor(x, y);

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isPickingSwatches || IsPointInsideMainWindow(x, y)) return;
            var swatch = new PaletteSwatch { R = r, G = g, B = b, X = x, Y = y };
            PaletteSwatches.Add(swatch);
            SaveLastPalette();
            SetStatus($"Added {swatch.DisplayHex} @ ({x}, {y}). Total: {PaletteSwatches.Count} (Right-click to stop).");
        });
    }

    private void OnPickHexBoxClick(object? sender, RoutedEventArgs e)
    {
        if (_isPickingHexBox)
        {
            StopScreenPickers();
            SetStatus("Cancelled Hex input box pick.");
            return;
        }

        StopScreenPickers();
        _isPickingHexBox = true;
        PickHexBoxButton.Content = "Click Your Game's Hex Input Box...";
        SetStatus("Left-click your game's Hex text box (Right-click to cancel).");
        NativeInput.MouseClicked += OnHexBoxMouseClicked;
    }

    private void OnHexBoxMouseClicked(object? sender, MouseHookEventArgs e)
    {
        if (e.Data.Button == SharpHook.Native.MouseButton.Button2)
        {
            Dispatcher.UIThread.Post(() =>
            {
                StopScreenPickers();
                SetStatus("Cancelled Hex input box pick.");
            });
            return;
        }

        if (e.Data.Button != SharpHook.Native.MouseButton.Button1) return;

        int x = e.Data.X;
        int y = e.Data.Y;

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isPickingHexBox || IsPointInsideMainWindow(x, y)) return;
            StopScreenPickers();
            bool includeHash = IncludeHashCheck.IsChecked == true;
            MacroActions.Clear();
            foreach (var action in ColorEngine.BuildHexMacro(new Vector2(x, y), includeHash))
                MacroActions.Add(action);
            SaveLastActions();
            SetStatus($"Hex macro set @ ({x}, {y}) ({MacroActions.Count} steps). Ready to Process Image!");
        });
    }

    public void RemoveSwatch(PaletteSwatch swatch)
    {
        PaletteSwatches.Remove(swatch);
        SaveLastPalette();
        SetStatus($"Swatches: {PaletteSwatches.Count}");
    }

    public void RemoveMacroAction(MacroAction action)
    {
        MacroActions.Remove(action);
        SaveLastActions();
    }

    private async Task SavePaletteAsync()
    {
        if (PaletteSwatches.Count == 0)
        {
            SetStatus("Pick at least one color swatch before saving.");
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Palette",
            DefaultExtension = "json",
            FileTypeChoices = new[] { PaletteFileFilter }
        });

        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            ColorEngine.SavePalette(path, PaletteSwatches);
            SetStatus($"Saved {PaletteSwatches.Count} swatches to {Path.GetFileName(path)}.");
        }
    }

    private async Task LoadPaletteAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load Palette",
            FileTypeFilter = new[] { PaletteFileFilter },
            AllowMultiple = false
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            PaletteSwatches.Clear();
            foreach (var s in ColorEngine.LoadPalette(path))
                PaletteSwatches.Add(s);
            SaveLastPalette();
            SetStatus($"Loaded {PaletteSwatches.Count} swatches from {Path.GetFileName(path)}.");
        }
    }

    private void SaveLastPalette()
    {
        try { ColorEngine.SavePalette(LastPalettePath, PaletteSwatches); }
        catch { /* ignore persistence errors */ }
    }

    private void LoadLastPalette()
    {
        try
        {
            foreach (var s in ColorEngine.LoadPalette(LastPalettePath))
                PaletteSwatches.Add(s);
        }
        catch { /* ignore persistence errors */ }
    }

    private void SaveLastActions()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            string json = JsonConvert.SerializeObject(MacroActions.ToList(), Formatting.Indented);
            File.WriteAllText(LastActionsPath, json);
        }
        catch { /* ignore persistence errors */ }
    }

    private void LoadLastActions()
    {
        try
        {
            if (!File.Exists(LastActionsPath)) return;
            string json = File.ReadAllText(LastActionsPath);
            var loaded = JsonConvert.DeserializeObject<List<MacroAction>>(json);
            if (loaded is null) return;
            MacroActions.Clear();
            foreach (var action in loaded)
                MacroActions.Add(action);
        }
        catch { /* ignore persistence errors */ }
    }

    // Processing & Drawing
    private DrawSettings ReadDrawSettings()
    {
        long intervalTicks = long.TryParse(IntervalTicksInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
            ? Math.Clamp(t, 1000L, 500000L) : 10000L;
        int clickDelayMs = int.TryParse(ClickDelayInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d)
            ? Math.Clamp(d, 0, 5000) : 600;
        int minPx = int.TryParse(MinSpeckleInput.Text, out var m) ? Math.Clamp(m, 1, 5000) : 1;
        int scanStep = int.TryParse(ScanlineStepInput.Text, out var sc) ? Math.Clamp(sc, 1, 6) : 2;
        int switchMs = int.TryParse(SwitchDelayInput.Text, out var sw) ? Math.Clamp(sw, 50, 5000) : 250;
        int stitchGapPx = int.TryParse(StitchGapInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sg)
            ? Math.Clamp(sg, 0, 4) : 2;
        int minContourLen = int.TryParse(HumanizeMinLenInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mcl)
            ? Math.Clamp(mcl, 1, 20) : 4;
        double jitterScale = double.TryParse(HumanizeJitterInput.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var js)
            ? Math.Clamp(js, 0.0, 2.0) : 1.0;
        double delayScale = double.TryParse(HumanizeDelayInput.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)
            ? Math.Clamp(ds, 0.5, 2.0) : 1.0;
        int hatchDensity = int.TryParse(HumanizeHatchDensityInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hd)
            ? Math.Clamp(hd, 1, 5) : 3;
        int undoRealismPct = int.TryParse(HumanizeUndoRealismInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ur)
            ? Math.Clamp(ur, 0, 10) : 0;

        int brushSwitchMs = int.TryParse(BrushSwitchDelayInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bsd)
            ? Math.Clamp(bsd, 50, 1500) : 180;
        double pxPerUnit = double.TryParse(MarkerFillPxPerUnitInput.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ppu)
            ? Math.Clamp(ppu, 0.5, 100.0) : 28.0;
        double ParseTierSize(TextBox box, double fallback) =>
            double.TryParse(box.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? Math.Clamp(v, _brushSizeMin, _brushSizeMax) : Math.Clamp(fallback, _brushSizeMin, _brushSizeMax);
        int ParseTierTransp(TextBox box, int fallback) =>
            int.TryParse(box.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
                ? Math.Clamp(v, 0, 95) : Math.Clamp(fallback, 0, 95);

        return new DrawSettings
        {
            Algorithm = (DrawAlgorithm)Math.Clamp(AlgorithmCombo.SelectedIndex, 0, 2),
            Mode = _drawMode,
            HumanizeStrength = Math.Clamp(_humanizeStrengthPct / 100.0, 0.1, 1.0),
            HumanizeStyle = (HumanizeStyle)Math.Clamp(GeneralHumanizeStyleCombo.SelectedIndex, 0, 2),
            HumanizeLineExtractor = (HumanizeLineExtractor)Math.Clamp(HumanizeLineExtractorCombo.SelectedIndex, 0, 2),
            HumanizeCanvasType = (HumanizeCanvasType)Math.Clamp(GeneralHumanizeCanvasCombo.SelectedIndex, 0, 1),
            HumanizeMarkerFill = HumanizeMarkerFillCheck.IsChecked == true,
            HumanizeHatchDensity = hatchDensity,
            HumanizeUndoRealismPct = undoRealismPct,
            HumanizeGesturePass = HumanizeGesturePassCheck.IsChecked == true,
            HumanizeStartAnchorNormalized = _humanizeStartPinNorm,
            BwTwoTonePencil = BwTwoTonePencilCheck.IsChecked == true,
            AutoBrushSizeEnabled = AutoBrushSizeCheck.IsChecked == true,
            AutoTransparencyEnabled = AutoTransparencyCheck.IsChecked == true,
            SizeBoxPosition = _sizeBoxPos,
            TransparencyBoxPosition = _transpBoxPos,
            BrushSwitchDelayMs = brushSwitchMs,
            BrushPreset = (BrushAppPreset)Math.Clamp(BrushPresetCombo.SelectedIndex, 0, 2),
            BrushSizeMin = _brushSizeMin,
            BrushSizeMax = _brushSizeMax,
            BrushSizeDecimals = _brushSizeDecimals,
            OpacityInputMode = OpacityModeCombo.SelectedIndex == 1 ? OpacityMode.Opacity100To5 : OpacityMode.Transparency0To95,
            MaxTransparencyPct = 95,
            AppendPercentToTransparency = AppendPercentCheck.IsChecked == true,
            MarkerFillPixelsPerUnit = pxPerUnit,
            TierSizeMarkerFill = ParseTierSize(TierSizeFillInput, 0.50),
            TierTranspMarkerFill = ParseTierTransp(TierTranspFillInput, 0),
            TierSizeMacro = ParseTierSize(TierSizeMacroInput, 0.25),
            TierTranspMacro = ParseTierTransp(TierTranspMacroInput, 0),
            TierSizeSecondary = ParseTierSize(TierSizeMidInput, 0.20),
            TierTranspSecondary = ParseTierTransp(TierTranspMidInput, 0),
            TierSizeMicro = ParseTierSize(TierSizeMicroInput, 0.10),
            TierTranspMicro = ParseTierTransp(TierTranspMicroInput, 0),
            TierSizeCrossHatch = ParseTierSize(TierSizeHatchInput, 0.12),
            TierTranspCrossHatch = ParseTierTransp(TierTranspHatchInput, 55),
            TierSizeGesture = ParseTierSize(TierSizeGestureInput, 0.15),
            TierTranspGesture = ParseTierTransp(TierTranspGestureInput, 75),
            HumanizeContourFirst = HumanizeContourFirstCheck.IsChecked == true,
            HumanizeOvershoot = HumanizeOvershootCheck.IsChecked == true,
            HumanizeMinContourLength = minContourLen,
            HumanizeCannySketch = HumanizeCannySketchCheck.IsChecked == true,
            HumanizeJitterScale = jitterScale,
            HumanizeDelayScale = delayScale,
            IntervalTicks = intervalTicks,
            ClickDelayMs = clickDelayMs,
            MinChunkPixels = minPx,
            ScanlineStep = scanStep,
            FreeDrawBypass = FreeDrawBypassCheck.IsChecked == true,
            SmartStitchStrokes = SmartStitchCheck.IsChecked == true,
            MaxStitchGapPx = stitchGapPx,
            ColorSwitchDelayMs = switchMs,
            PauseBetweenLayers = PauseBetweenLayersCheck.IsChecked == true
        };
    }

    private AutoColorOptions ReadAutoColorOptions(DrawSettings drawSettings)
    {
        int bgTol = int.TryParse(BgToleranceInput.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bt)
            ? Math.Clamp(bt, 5, 60) : 22;

        return new AutoColorOptions
        {
            Mode = AutoColorModeCombo.SelectedIndex == 0 ? AutoColorMode.PaletteSwatches : AutoColorMode.QuantizeHex,
            QuantizationColors = (int)Math.Round(QuantizeSlider.Value),
            AlphaThreshold = 128,
            SkipNearWhite = SkipWhiteCheck.IsChecked == true,
            WhiteThreshold = (byte)Math.Clamp((int)Math.Round(WhiteThresholdSlider.Value), 180, 255),
            AutoSkipBackground = AutoSkipBgCheck.IsChecked == true,
            BackgroundTolerance = bgTol,
            SmoothColors = SmoothColorsCheck.IsChecked == true,
            MergeSimilarColors = MergeSimilarCheck.IsChecked == true,
            MergeColorThreshold = 28,
            MinChunkPixels = drawSettings.MinChunkPixels,
            ScanlineStep = drawSettings.ScanlineStep,
            EnableDithering = DitherCheck.IsChecked == true,
            DrawDarkestLast = DarkestLastCheck.IsChecked == true,
            ColorSwitchDelayMs = drawSettings.ColorSwitchDelayMs,
            PauseBetweenLayers = drawSettings.PauseBetweenLayers,
            Swatches = PaletteSwatches.ToList()
        };
    }

    private bool ProcessCurrentImage(bool showErrors)
    {
        if (_resizedBitmap is null)
        {
            if (showErrors) SetStatus("Please open or paste an image first.", isWarning: true);
            return false;
        }

        var drawSettings = ReadDrawSettings();
        ClearProcessedData();

        if (AutoColorEnableCheck.IsChecked == true)
        {
            var opts = ReadAutoColorOptions(drawSettings);
            if (opts.Mode == AutoColorMode.PaletteSwatches && opts.Swatches.Count == 0)
            {
                if (showErrors)
                {
                    MainTabControl.SelectedIndex = 0;
                    SetStatus("Pick swatches from screen first, or switch to K-Means Quantize mode.", isWarning: true);
                }
                return false;
            }

            _autoColorResult = ColorEngine.GenerateColorLayers(_resizedBitmap, opts);
            int totalPx = _autoColorResult.Layers.Sum(l => l.PixelCount);
            if (_autoColorResult.Layers.Count == 0)
            {
                if (showErrors)
                {
                    MainTabControl.SelectedIndex = 0;
                    SetStatus("No drawable pixels found. Lower White Skip Threshold or uncheck Skip white.", isWarning: true);
                }
                return false;
            }

            if (drawSettings.Mode == DrawMode.Humanize)
            {
                List<HumanStroke> previewPlan;
                int totalStrokes;

                if (drawSettings.HumanizeStyle == HumanizeStyle.SpeedpaintColor)
                {
                    var (lineart, layerFills) = StrokeEngine.BuildHumanizedColorSpeedpaintPlan(
                        _resizedBitmap, _autoColorResult.Layers, drawSettings, new Random(42));

                    for (int idx = 0; idx < _autoColorResult.Layers.Count; idx++)
                    {
                        var layer = _autoColorResult.Layers[idx];
                        var combinedLayerStrokes = new List<HumanStroke>();
                        if (layerFills.TryGetValue(idx, out var list) && list.Count > 0)
                            combinedLayerStrokes.AddRange(list);
                        for (int li = 0; li < lineart.Count; li++)
                        {
                            if (lineart[li].TargetLayerIndex == idx)
                                combinedLayerStrokes.Add(lineart[li]);
                        }
                        IReadOnlyList<HumanStroke> layerPlan = drawSettings.FreeDrawBypass && combinedLayerStrokes.Count > 0
                            ? StrokeEngine.EnforceFreeDrawMaxHumanStrokeLength(combinedLayerStrokes)
                            : combinedLayerStrokes;
                        layer.StrokeCount = layerPlan.Count;
                        layer.EstimatedDuration = StrokeEngine.EstimateDrawDuration(layerPlan, drawSettings, layerCount: 1);
                        ColorLayers.Add(layer);
                    }

                    previewPlan = StrokeEngine.OrderSpeedpaintPlanStrokes(
                        lineart, layerFills, _autoColorResult.Layers, drawSettings.HumanizeCanvasType);
                    if (drawSettings.FreeDrawBypass)
                        previewPlan = StrokeEngine.EnforceFreeDrawMaxHumanStrokeLength(previewPlan);
                    totalStrokes = previewPlan.Count;
                }
                else
                {
                    previewPlan = new List<HumanStroke>();
                    double strength = Math.Clamp(drawSettings.HumanizeStrength, 0.1, 1.0);
                    double jScale = Math.Clamp(drawSettings.HumanizeJitterScale, 0.0, 2.0);
                    int minLen = Math.Clamp(drawSettings.HumanizeMinContourLength, 1, 50);
                    var planRng = new Random(42);

                    foreach (var layer in _autoColorResult.Layers)
                    {
                        byte[,] layerMask = StrokeEngine.ScanMask(layer.MaskBitmap, isColorMask: true);
                        var rawChains = LineartExtractor.ExtractCenterlineSkeleton(layerMask, minContourLength: minLen);
                        if (rawChains.Count == 0)
                        {
                            rawChains = StrokeEngine.GenerateDfsStrokes(
                                layerMask,
                                minChunkPixels: Math.Max(1, drawSettings.MinChunkPixels),
                                edgeOnly: false,
                                smartStitch: drawSettings.SmartStitchStrokes,
                                maxStitchGapPx: Math.Clamp(drawSettings.MaxStitchGapPx, 0, 4));
                        }
                        var csi = CsiCurveFitter.FitCsiStrokes(rawChains, strength, jScale, maxStrokeLengthPx: 450, rng: planRng);
                        var layerPlan = ArtistChoreographer.ChoreographStrokes(
                            csi, layer.MaskBitmap.Width, layer.MaskBitmap.Height, strength,
                            includeGesturePass: drawSettings.HumanizeGesturePass, rng: planRng,
                            connectedFormOrder: true,
                            manualStartAnchorPx: _humanizeStartPinNorm.HasValue
                                ? new Vector2(_humanizeStartPinNorm.Value.X * Math.Max(1, layer.MaskBitmap.Width - 1),
                                              _humanizeStartPinNorm.Value.Y * Math.Max(1, layer.MaskBitmap.Height - 1))
                                : null);
                        if (drawSettings.FreeDrawBypass)
                            layerPlan = StrokeEngine.EnforceFreeDrawMaxHumanStrokeLength(layerPlan);

                        layer.StrokeCount = layerPlan.Count;
                        layer.EstimatedDuration = StrokeEngine.EstimateDrawDuration(layerPlan, drawSettings, layerCount: 1);
                        previewPlan.AddRange(layerPlan);
                        ColorLayers.Add(layer);
                    }

                    if (drawSettings.HumanizeStyle == HumanizeStyle.ShadedSketch)
                    {
                        var hatches = ArtisticFillEngine.GenerateCrossHatchStrokes(
                            _resizedBitmap,
                            hatchDensity: Math.Clamp(drawSettings.HumanizeHatchDensity, 1, 5),
                            humanizeStrength: strength,
                            minStrokePoints: Math.Max(3, minLen),
                            rng: planRng);
                        if (drawSettings.FreeDrawBypass)
                            hatches = StrokeEngine.EnforceFreeDrawMaxHumanStrokeLength(hatches);
                        previewPlan.AddRange(hatches);
                    }

                    totalStrokes = previewPlan.Count;
                }

                Vector2? colorPinPx = _humanizeStartPinNorm.HasValue
                    ? new Vector2(_humanizeStartPinNorm.Value.X * Math.Max(1, _resizedBitmap.Width - 1),
                                  _humanizeStartPinNorm.Value.Y * Math.Max(1, _resizedBitmap.Height - 1))
                    : null;
                _humanizePreviewBitmap?.Dispose();
                _humanizePreviewBitmap = StrokeEngine.RenderHumanPlanPreview(
                    _resizedBitmap.Width,
                    _resizedBitmap.Height,
                    previewPlan,
                    paperMode: PreviewPaperCheck.IsChecked == true,
                    originalGhost: PreviewGhostCheck.IsChecked == true ? _resizedBitmap : null,
                    startPinPx: colorPinPx);
                UpdateDisplayedBitmap(_humanizePreviewBitmap);

                var totalEta = StrokeEngine.EstimateDrawDuration(previewPlan, drawSettings, ColorLayers.Count);
                string etaText = StrokeEngine.FormatDuration(totalEta);
                string bgNote = _autoColorResult.AutoSkippedBackgroundPixels > 0 && !string.IsNullOrEmpty(_autoColorResult.DetectedBackgroundHex)
                    ? $" · skipped {_autoColorResult.DetectedBackgroundHex} bg"
                    : "";
                string oversizeTip = totalEta.TotalMinutes >= 30.0 && Math.Max(_resizedBitmap.Width, _resizedBitmap.Height) > 360
                    ? " (Tip: click Fit 300px!)"
                    : "";
                string styleTag = FormatHumanizeStyleName(drawSettings.HumanizeStyle);
                SetStatus($"Ready [{FormatDrawModeLabel(drawSettings)} · {styleTag}]: {ColorLayers.Count} layers · {totalStrokes:N0} strokes (~{etaText} est., {totalPx:N0} px{bgNote}).{oversizeTip}");
                return true;
            }

            int botTotalStrokes = 0;
            var allStrokePointCounts = new List<int>();
            foreach (var layer in _autoColorResult.Layers)
            {
                var layerStrokes = StrokeEngine.BuildStrokes(
                    layer.MaskBitmap,
                    isColorMask: true,
                    drawSettings.Algorithm,
                    drawSettings.MinChunkPixels,
                    drawSettings.ScanlineStep,
                    drawSettings.Mode,
                    drawSettings.HumanizeStrength,
                    null,
                    drawSettings.SmartStitchStrokes,
                    drawSettings.MaxStitchGapPx,
                    contourFirst: false,
                    minContourLength: 1);
                if (drawSettings.FreeDrawBypass)
                    layerStrokes = StrokeEngine.EnforceFreeDrawMaxStrokeLength(layerStrokes);

                layer.StrokeCount = layerStrokes.Count;
                layer.EstimatedDuration = StrokeEngine.EstimateDrawDuration(
                    layerStrokes.Select(s => s.Count), drawSettings, layerCount: 1);
                botTotalStrokes += layerStrokes.Count;
                foreach (var st in layerStrokes)
                    allStrokePointCounts.Add(st.Count);
                ColorLayers.Add(layer);
            }

            UpdateDisplayedBitmap(_autoColorResult.QuantizedPreview);
            var botTotalEta = StrokeEngine.EstimateDrawDuration(allStrokePointCounts, drawSettings, ColorLayers.Count);
            string botEtaText = StrokeEngine.FormatDuration(botTotalEta);
            string botBgNote = _autoColorResult.AutoSkippedBackgroundPixels > 0 && !string.IsNullOrEmpty(_autoColorResult.DetectedBackgroundHex)
                ? $" · skipped {_autoColorResult.DetectedBackgroundHex} bg"
                : "";
            string botOversizeTip = botTotalEta.TotalMinutes >= 30.0 && Math.Max(_resizedBitmap.Width, _resizedBitmap.Height) > 360
                ? " (Tip: click Fit 300px!)"
                : "";
            SetStatus($"Ready [{FormatDrawModeLabel(drawSettings)}]: {ColorLayers.Count} layers · {botTotalStrokes:N0} strokes (~{botEtaText} est., {totalPx:N0} px{botBgNote}).{botOversizeTip}");
            return true;
        }
        else
        {
            byte thresh = (byte)Math.Clamp((int)Math.Round(BwThresholdSlider.Value), 1, 254);
            var bwMode = (BwProcessMode)Math.Clamp(BwProcessModeCombo.SelectedIndex, 0, 2);
            bool denoise = BwDenoiseSpecklesCheck.IsChecked == true;
            _monoProcessedBitmap = ColorEngine.ProcessMonochrome(
                _resizedBitmap,
                maxThreshold: thresh,
                alphaThreshold: 128,
                invert: BwInvertCheck.IsChecked == true,
                outlineOnly: BwOutlineCheck.IsChecked == true,
                mode: bwMode,
                denoiseSpeckles: denoise);

            if (drawSettings.Mode == DrawMode.Humanize)
            {
                var monoPlan = StrokeEngine.BuildHumanizedMonoPlan(
                    _monoProcessedBitmap, drawSettings, new Random(42), _resizedBitmap);
                if (drawSettings.FreeDrawBypass)
                    monoPlan = StrokeEngine.EnforceFreeDrawMaxHumanStrokeLength(monoPlan);

                Vector2? monoPinPx = _humanizeStartPinNorm.HasValue
                    ? new Vector2(_humanizeStartPinNorm.Value.X * Math.Max(1, _resizedBitmap.Width - 1),
                                  _humanizeStartPinNorm.Value.Y * Math.Max(1, _resizedBitmap.Height - 1))
                    : null;
                _humanizePreviewBitmap?.Dispose();
                _humanizePreviewBitmap = StrokeEngine.RenderHumanPlanPreview(
                    _resizedBitmap.Width,
                    _resizedBitmap.Height,
                    monoPlan,
                    paperMode: PreviewPaperCheck.IsChecked == true,
                    originalGhost: PreviewGhostCheck.IsChecked == true ? _resizedBitmap : null,
                    startPinPx: monoPinPx);
                UpdateDisplayedBitmap(_humanizePreviewBitmap);

                string humanEta = StrokeEngine.FormatDuration(
                    StrokeEngine.EstimateDrawDuration(monoPlan, drawSettings, 1));
                string styleTag = FormatHumanizeStyleName(drawSettings.HumanizeStyle);
                SetStatus($"Ready [{FormatDrawModeLabel(drawSettings)} · {styleTag}]: {monoPlan.Count:N0} strokes (~{humanEta} est.).");
                return true;
            }

            UpdateDisplayedBitmap(_monoProcessedBitmap);
            var monoStrokes = StrokeEngine.BuildStrokes(
                _monoProcessedBitmap,
                isColorMask: false,
                drawSettings.Algorithm,
                Math.Max(1, drawSettings.MinChunkPixels / 2),
                drawSettings.ScanlineStep,
                drawSettings.Mode,
                drawSettings.HumanizeStrength,
                null,
                drawSettings.SmartStitchStrokes,
                drawSettings.MaxStitchGapPx,
                contourFirst: false,
                minContourLength: 1);
            if (drawSettings.FreeDrawBypass)
                monoStrokes = StrokeEngine.EnforceFreeDrawMaxStrokeLength(monoStrokes);

            string monoEta = StrokeEngine.FormatDuration(
                StrokeEngine.EstimateDrawDuration(monoStrokes.Select(st => st.Count), drawSettings, 1));
            SetStatus($"Ready [{FormatDrawModeLabel(drawSettings)} · B&W]: {monoStrokes.Count:N0} strokes (~{monoEta} est.).");
            return true;
        }
    }

    public void PreviewLayer(ColorLayer layer)
    {
        if (layer?.MaskBitmap is null) return;
        UpdateDisplayedBitmap(layer.MaskBitmap);
        var drawSettings = ReadDrawSettings();
        var layerStrokes = StrokeEngine.BuildStrokes(
            layer.MaskBitmap,
            isColorMask: true,
            drawSettings.Algorithm,
            drawSettings.MinChunkPixels,
            drawSettings.ScanlineStep,
            drawSettings.Mode,
            drawSettings.HumanizeStrength,
            null,
            drawSettings.SmartStitchStrokes,
            drawSettings.MaxStitchGapPx);
        if (drawSettings.FreeDrawBypass)
            layerStrokes = StrokeEngine.EnforceFreeDrawMaxStrokeLength(layerStrokes);
        string etaText = StrokeEngine.FormatDuration(
            StrokeEngine.EstimateDrawDuration(layerStrokes.Select(st => st.Count), drawSettings, 1));
        SetStatus($"Previewing {layer.DisplayText} (~{etaText} est.)");
    }

    private void ShowFullPreview()
    {
        if (_humanizePreviewBitmap is not null && AutoColorEnableCheck.IsChecked == true && _drawMode == DrawMode.Humanize)
        {
            UpdateDisplayedBitmap(_humanizePreviewBitmap);
            SetStatus($"Showing full artist plan preview ({ColorLayers.Count} layers).");
        }
        else if (_autoColorResult?.QuantizedPreview is not null)
        {
            UpdateDisplayedBitmap(_autoColorResult.QuantizedPreview);
            SetStatus($"Showing full preview ({ColorLayers.Count} layers).");
        }
        else if (_monoProcessedBitmap is not null)
        {
            UpdateDisplayedBitmap(_monoProcessedBitmap);
        }
    }

    private void SetAllLayersEnabled(bool enabled)
    {
        foreach (var layer in ColorLayers)
            layer.IsEnabled = enabled;
    }

    private void HideTinyLayers(int minPixels)
    {
        if (ColorLayers.Count == 0)
        {
            SetStatus("Process an image first to inspect and filter color layers.", isWarning: true);
            return;
        }

        int hidden = 0;
        foreach (var layer in ColorLayers)
        {
            if (layer.IsEnabled && layer.PixelCount < minPixels)
            {
                layer.IsEnabled = false;
                hidden++;
            }
        }
        int remaining = ColorLayers.Count(l => l.IsEnabled);
        SetStatus(hidden > 0
            ? $"Unchecked {hidden} tiny noise layer(s) (<{minPixels} px). {remaining} layer(s) active."
            : $"No active layers under {minPixels} px.");
    }

    private void ResumeRemainingLayers()
    {
        if (_completedLayersLastRun.Count == 0 || ColorLayers.Count == 0)
        {
            ResumeLayersBtn.IsVisible = false;
            return;
        }

        foreach (var done in _completedLayersLastRun)
            done.IsEnabled = false;

        int remaining = ColorLayers.Count(l => l.IsEnabled && l.PixelCount > 0);
        if (remaining == 0)
        {
            ResumeLayersBtn.IsVisible = false;
            SetStatus("All layers are already finished!");
            return;
        }

        SetStatus($"Resuming {remaining} remaining layer(s)...");
        BeginDrawing();
    }

    private void BeginDrawing()
    {
        try
        {
            if (StrokeEngine.IsRunning)
            {
                string stopKey = HotkeyConfig.FormatKeyName(_hotkeys.StopKey);
                SetStatus($"Drawing is already running. Press {stopKey} to stop.", isWarning: true);
                return;
            }
            StopHotkeyCapture();
            StopScreenPickers();
            SaveCurrentSettings();

            bool isAutoColor = AutoColorEnableCheck.IsChecked == true;
            if ((isAutoColor && _autoColorResult is null) || (!isAutoColor && _monoProcessedBitmap is null))
            {
                if (!ProcessCurrentImage(showErrors: true))
                    return;
            }

            var drawSettings = ReadDrawSettings();

            if (isAutoColor)
            {
                var activeLayers = ColorLayers.Where(l => l.IsEnabled && l.PixelCount > 0).ToList();
                if (activeLayers.Count == 0)
                {
                    MainTabControl.SelectedIndex = 1;
                    SetStatus("Enable at least one color layer in the Layers tab before drawing.", isWarning: true);
                    return;
                }

                var mode = AutoColorModeCombo.SelectedIndex == 0 ? AutoColorMode.PaletteSwatches : AutoColorMode.QuantizeHex;
                if (mode == AutoColorMode.QuantizeHex && MacroActions.Count == 0 && !drawSettings.PauseBetweenLayers)
                {
                    MainTabControl.SelectedIndex = 0;
                    SetStatus("Click 'Quick Pick Hex Input Box' first, or enable 'Pause between colors (manual)'.", isWarning: true);
                    return;
                }

                var actionsSnapshot = MacroActions.ToList();
                var previewBmp = _autoColorResult!.QuantizedPreview;
                var sourceSnap = _resizedBitmap?.Copy();

                var overlay = new OverlayPreviewWindow
                {
                    StartHotkey = _hotkeys.StartKey,
                    CancelHotkey = _hotkeys.StopKey
                };
                overlay.ShowForAlignment(
                    previewBmp,
                    onStart: origin => StartColorDrawTask(activeLayers, mode, actionsSnapshot, origin, drawSettings, previewBmp.Width, previewBmp.Height, sourceSnap),
                    onCancel: () =>
                    {
                        sourceSnap?.Dispose();
                        RestoreMainWindow();
                    });
                WindowState = WindowState.Minimized;
            }
            else
            {
                var monoMaskBmp = _monoProcessedBitmap!;
                var monoPreviewBmp = drawSettings.Mode == DrawMode.Humanize && _humanizePreviewBitmap is not null
                    ? _humanizePreviewBitmap
                    : monoMaskBmp;
                var lumSnap = drawSettings.Mode == DrawMode.Humanize ? _resizedBitmap?.Copy() : null;

                var overlay = new OverlayPreviewWindow
                {
                    StartHotkey = _hotkeys.StartKey,
                    CancelHotkey = _hotkeys.StopKey
                };
                overlay.ShowForAlignment(
                    monoPreviewBmp,
                    onStart: origin => StartMonoDrawTask(monoMaskBmp, origin, drawSettings, lumSnap),
                    onCancel: () =>
                    {
                        lumSnap?.Dispose();
                        RestoreMainWindow();
                    });
                WindowState = WindowState.Minimized;
            }
        }
        catch (Exception ex)
        {
            RestoreMainWindow();
            SetStatus($"Could not start drawing: {ex.Message}", isWarning: true);
        }
    }

    private void StartColorDrawTask(
        List<ColorLayer> activeLayers,
        AutoColorMode mode,
        List<MacroAction> actions,
        Vector2 origin,
        DrawSettings settings,
        int width,
        int height,
        SKBitmap? sourceSnapshot = null)
    {
        string modeLabel = FormatDrawModeLabel(settings);
        string hudHotkeys = FormatHudHotkeyHint();
        SetStatus($"Drawing [{modeLabel}] — {activeLayers.Count} color layer(s)...");

        var runCompleted = new List<ColorLayer>();

        var hud = new StatusHudWindow();
        hud.Position = new PixelPoint((int)origin.X + width + 12, (int)origin.Y);
        hud.Show();
        hud.UpdateProgress(0, $"{modeLabel} · Starting...", "", $"0/{activeLayers.Count} layers", hudHotkeys);

        Action<string> onHudStatus = msg => hud.UpdateText(msg);
        Action<DrawProgress> onHudProgress = p =>
            hud.UpdateProgress(p.Percent, $"{modeLabel} · {p.Headline}", p.RemainingEta, p.Detail, hudHotkeys);

        _ = Task.Run(async () =>
        {
            try
            {
                var (completed, drawn) = await StrokeEngine.DrawColorLayersAsync(
                    activeLayers,
                    mode,
                    actions,
                    origin,
                    settings,
                    onHudStatus,
                    onHudProgress,
                    onLayerCompleted: doneLayer => runCompleted.Add(doneLayer),
                    sourceBitmap: sourceSnapshot);

                Dispatcher.UIThread.Post(() =>
                {
                    hud.Close();
                    RestoreMainWindow();
                    if (completed)
                    {
                        _completedLayersLastRun.Clear();
                        ResumeLayersBtn.IsVisible = false;
                        SetStatus($"Finished drawing {drawn} color layer(s) [{modeLabel}]!");
                    }
                    else
                    {
                        foreach (var done in runCompleted)
                            _completedLayersLastRun.Add(done);
                        int rem = ColorLayers.Count(l => l.IsEnabled && l.PixelCount > 0 && !_completedLayersLastRun.Contains(l));
                        if (_completedLayersLastRun.Count > 0 && rem > 0)
                        {
                            ResumeLayersBtn.Content = $"Resume ({rem} left)";
                            ResumeLayersBtn.IsVisible = true;
                            MainTabControl.SelectedIndex = 1;
                            SetStatus($"Stopped after {drawn}/{activeLayers.Count} layer(s). Click 'Resume ({rem} left)' in Layers tab to continue!", isWarning: true);
                        }
                        else
                        {
                            SetStatus($"Stopped after {drawn}/{activeLayers.Count} layer(s) [{modeLabel}].");
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    hud.Close();
                    RestoreMainWindow();
                    SetStatus($"Drawing error: {ex.Message}", isWarning: true);
                });
            }
            finally
            {
                sourceSnapshot?.Dispose();
            }
        });
    }

    private void StartMonoDrawTask(SKBitmap monoBmp, Vector2 origin, DrawSettings settings, SKBitmap? luminanceSnapshot = null)
    {
        string modeLabel = FormatDrawModeLabel(settings);
        string hudHotkeys = FormatHudHotkeyHint();
        SetStatus($"Drawing [{modeLabel} · B&W]...");

        var hud = new StatusHudWindow();
        hud.Position = new PixelPoint((int)origin.X + monoBmp.Width + 12, (int)origin.Y);
        hud.Show();
        hud.UpdateProgress(0, $"{modeLabel} · B&W Draw", "", "Planning strokes...", hudHotkeys);

        Action<string> onHudStatus = msg => hud.UpdateText(msg);
        Action<DrawProgress> onHudProgress = p =>
            hud.UpdateProgress(p.Percent, $"{modeLabel} · {p.Headline}", p.RemainingEta, p.Detail, hudHotkeys);

        _ = Task.Run(async () =>
        {
            try
            {
                bool completed = await StrokeEngine.DrawSingleAsync(
                    monoBmp, isColorMask: false, origin, settings, "B&W Draw", onHudStatus, manageHotkeys: true, onProgress: onHudProgress, luminanceSource: luminanceSnapshot);

                Dispatcher.UIThread.Post(() =>
                {
                    hud.Close();
                    RestoreMainWindow();
                    SetStatus(completed
                        ? $"Finished B&W drawing [{modeLabel}]!"
                        : $"Drawing stopped [{modeLabel}].");
                });
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    hud.Close();
                    RestoreMainWindow();
                    SetStatus($"Drawing error: {ex.Message}", isWarning: true);
                });
            }
            finally
            {
                luminanceSnapshot?.Dispose();
            }
        });
    }

    private void RestoreMainWindow()
    {
        WindowState = WindowState.Normal;
        Activate();
    }
}
