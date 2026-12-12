using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using Newtonsoft.Json;
using SharpHook;
using SkiaSharp;

namespace AizoAutoDraw.UI;

public partial class MainWindow : Window
{
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AizoAutoDraw");

    private static string LastPalettePath => Path.Combine(AppDataDir, "last_palette.json");
    private static string LastActionsPath => Path.Combine(AppDataDir, "last_actions.json");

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
    private AutoColorResult? _autoColorResult;
    private Bitmap? _displayedBitmap;

    private bool _updatingDimensions;
    private bool _isPickingSwatches;
    private bool _isPickingHexBox;
    private bool _isDraggingWindow;
    private PixelPoint _dragStartWindowPos;
    private (int X, int Y) _dragStartCursor;
    private static readonly string DefaultHoverHelpText =
        "Hover any button, slider, or setting to see what it does. Hotkeys: Left Shift = Start | \\ = Pause | Left Alt = Stop";

    private readonly HashSet<Control> _hoverHelpWired = new();
    private readonly List<Control> _hoveredTooltipControls = new();
    private string? _statusOverrideText;
    private bool _statusOverrideIsWarning;

    private DrawMode _drawMode = DrawMode.Bot;
    private int _humanizeStrengthPct = 50;
    private bool _syncingDrawModeControls;

    public MainWindow()
    {
        DataContext = this;
        InitializeComponent();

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
        MenuClearImage.Click += (_, _) => ClearImage();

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

        // Drawing Mode (Bot / Humanize) controls — synchronized across AutoColor & General tabs
        AutoColorBotModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Bot, announce: true);
        AutoColorHumanizeModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Humanize, announce: true);
        GeneralBotModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Bot, announce: true);
        GeneralHumanizeModeBtn.Click += (_, _) => ApplyDrawMode(DrawMode.Humanize, announce: true);

        AutoColorHumanizeSlider.ValueChanged += (_, _) =>
            ApplyHumanizeStrength((int)Math.Round(AutoColorHumanizeSlider.Value));
        GeneralHumanizeSlider.ValueChanged += (_, _) =>
            ApplyHumanizeStrength((int)Math.Round(GeneralHumanizeSlider.Value));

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
        };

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

        // Layers & Actions
        SelectAllLayersBtn.Click += (_, _) => SetAllLayersEnabled(true);
        DeselectAllLayersBtn.Click += (_, _) => SetAllLayersEnabled(false);
        FullPreviewBtn.Click += (_, _) => ShowFullPreview();
        ClearActionsBtn.Click += (_, _) =>
        {
            MacroActions.Clear();
            SaveLastActions();
            SetStatus("Cleared all color-switch actions.");
        };

        ApplyHumanizeStrength(50);
        ApplyDrawMode(DrawMode.Bot, announce: false);
        UpdateSmartStitchState();
        UpdateAutoSkipBgState();
        UpdateIntervalMsHint();
        UpdatePresetSelection();
        UpdateModeVisibility();

        // Live Instruction Bar: wire hover tips across static, tabbed, and dynamic controls
        Opened += (_, _) => RegisterHoverHelpTree(this);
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
        StopScreenPickers();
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

        HoverHelpText.Text = DefaultHoverHelpText;
        HoverHelpCard.Classes.Set("HoverActive", false);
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

        SetStatus($"Loaded {label} ({_rawBitmap.Width}×{_rawBitmap.Height}). Click Process Image when ready.");
    }

    private void ClearImage()
    {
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

    private async Task SaveProcessedImageAsync()
    {
        SKBitmap? toSave = AutoColorEnableCheck.IsChecked == true
            ? _autoColorResult?.QuantizedPreview
            : _monoProcessedBitmap;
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
        ColorLayers.Clear();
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
        _resizedBitmap = _rawBitmap.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High);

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

        return new DrawSettings
        {
            Algorithm = (DrawAlgorithm)Math.Clamp(AlgorithmCombo.SelectedIndex, 0, 2),
            Mode = _drawMode,
            HumanizeStrength = Math.Clamp(_humanizeStrengthPct / 100.0, 0.1, 1.0),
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
            int totalStrokes = 0;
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
                    drawSettings.MaxStitchGapPx);
                if (drawSettings.FreeDrawBypass)
                    layerStrokes = StrokeEngine.EnforceFreeDrawMaxStrokeLength(layerStrokes);

                layer.StrokeCount = layerStrokes.Count;
                totalStrokes += layerStrokes.Count;
                foreach (var st in layerStrokes)
                    allStrokePointCounts.Add(st.Count);
                ColorLayers.Add(layer);
            }

            UpdateDisplayedBitmap(_autoColorResult.QuantizedPreview);
            int totalPx = _autoColorResult.Layers.Sum(l => l.PixelCount);
            if (ColorLayers.Count == 0)
            {
                if (showErrors)
                {
                    MainTabControl.SelectedIndex = 0;
                    SetStatus("No drawable pixels found. Lower White Skip Threshold or uncheck Skip white.", isWarning: true);
                }
                return false;
            }
            string etaText = StrokeEngine.FormatDuration(
                StrokeEngine.EstimateDrawDuration(allStrokePointCounts, drawSettings, ColorLayers.Count));
            string bgNote = _autoColorResult.AutoSkippedBackgroundPixels > 0 && !string.IsNullOrEmpty(_autoColorResult.DetectedBackgroundHex)
                ? $" · skipped {_autoColorResult.DetectedBackgroundHex} bg"
                : "";
            SetStatus($"Ready [{FormatDrawModeLabel(drawSettings)}]: {ColorLayers.Count} layers · {totalStrokes:N0} strokes (~{etaText} est., {totalPx:N0} px{bgNote}).");
            return true;
        }
        else
        {
            byte thresh = (byte)Math.Clamp((int)Math.Round(BwThresholdSlider.Value), 1, 254);
            _monoProcessedBitmap = ColorEngine.ProcessMonochrome(
                _resizedBitmap,
                maxThreshold: thresh,
                alphaThreshold: 128,
                invert: BwInvertCheck.IsChecked == true,
                outlineOnly: BwOutlineCheck.IsChecked == true);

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
                drawSettings.MaxStitchGapPx);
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
        if (_autoColorResult?.QuantizedPreview is not null)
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

    private void BeginDrawing()
    {
        try
        {
            if (StrokeEngine.IsRunning)
            {
                SetStatus("Drawing is already running. Press Left Alt to stop.", isWarning: true);
                return;
            }
            StopScreenPickers();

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

                var overlay = new OverlayPreviewWindow();
                overlay.ShowForAlignment(
                    previewBmp,
                    onStart: origin => StartColorDrawTask(activeLayers, mode, actionsSnapshot, origin, drawSettings, previewBmp.Width, previewBmp.Height),
                    onCancel: RestoreMainWindow);
                WindowState = WindowState.Minimized;
            }
            else
            {
                var monoBmp = _monoProcessedBitmap!;

                var overlay = new OverlayPreviewWindow();
                overlay.ShowForAlignment(
                    monoBmp,
                    onStart: origin => StartMonoDrawTask(monoBmp, origin, drawSettings),
                    onCancel: RestoreMainWindow);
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
        int height)
    {
        string modeLabel = FormatDrawModeLabel(settings);
        SetStatus($"Drawing [{modeLabel}] — {activeLayers.Count} color layer(s)...");

        var hud = new StatusHudWindow();
        hud.Position = new PixelPoint((int)origin.X + width + 12, (int)origin.Y);
        hud.Show();
        hud.UpdateText($"Mode: {modeLabel}\nStarting...");

        Action<string> onHudStatus = msg =>
        {
            string formatted = msg.Contains("Mode:", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("[Bot]", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("[Humanize", StringComparison.OrdinalIgnoreCase)
                ? msg
                : $"Mode: {modeLabel}\n{msg}";
            hud.UpdateText(formatted);
        };

        _ = Task.Run(async () =>
        {
            try
            {
                var (completed, drawn) = await StrokeEngine.DrawColorLayersAsync(
                    activeLayers, mode, actions, origin, settings, onHudStatus);

                Dispatcher.UIThread.Post(() =>
                {
                    hud.Close();
                    RestoreMainWindow();
                    SetStatus(completed
                        ? $"Finished drawing {drawn} color layer(s) [{modeLabel}]!"
                        : $"Stopped after {drawn}/{activeLayers.Count} layer(s) [{modeLabel}].");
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
        });
    }

    private void StartMonoDrawTask(SKBitmap monoBmp, Vector2 origin, DrawSettings settings)
    {
        string modeLabel = FormatDrawModeLabel(settings);
        SetStatus($"Drawing [{modeLabel} · B&W]...");

        var hud = new StatusHudWindow();
        hud.Position = new PixelPoint((int)origin.X + monoBmp.Width + 12, (int)origin.Y);
        hud.Show();
        hud.UpdateText($"Mode: {modeLabel}\nStarting...");

        Action<string> onHudStatus = msg =>
        {
            string formatted = msg.Contains("Mode:", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("[Bot]", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("[Humanize", StringComparison.OrdinalIgnoreCase)
                ? msg
                : $"Mode: {modeLabel}\n{msg}";
            hud.UpdateText(formatted);
        };

        _ = Task.Run(async () =>
        {
            try
            {
                bool completed = await StrokeEngine.DrawSingleAsync(
                    monoBmp, isColorMask: false, origin, settings, "B&W Draw", onHudStatus);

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
        });
    }

    private void RestoreMainWindow()
    {
        WindowState = WindowState.Normal;
        Activate();
    }
}
