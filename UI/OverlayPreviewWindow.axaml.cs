using System;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AizoAutoDraw.Core;
using SharpHook;
using SharpHook.Native;
using SkiaSharp;

namespace AizoAutoDraw.UI;

public partial class OverlayPreviewWindow : Window
{
    public static PixelPoint LastPosition = new(300, 160);

    public KeyCode StartHotkey { get; set; } = KeyCode.VcLeftShift;
    public KeyCode CancelHotkey { get; set; } = KeyCode.VcLeftAlt;

    private Bitmap? _bitmap;
    private Action<Vector2>? _onStart;
    private Action? _onCancel;
    private bool _hooked;
    private bool _resolved;
    private bool _isDragging;
    private PixelPoint _dragStartPos;
    private (int X, int Y) _dragStartCursor;

    public OverlayPreviewWindow()
    {
        InitializeComponent();
        DragSurface.PointerPressed += OnSurfacePointerPressed;
        DragSurface.PointerMoved += OnSurfacePointerMoved;
        DragSurface.PointerReleased += OnSurfacePointerReleased;
        DragSurface.PointerCaptureLost += (_, _) => _isDragging = false;
        PositionChanged += OnWindowPositionChanged;
        KeyUp += OnWindowKeyUp;
        Closing += OnWindowClosing;
    }

    public void ShowForAlignment(SKBitmap previewBitmap, Action<Vector2> onStart, Action onCancel)
    {
        _resolved = false;
        _onStart = onStart;
        _onCancel = onCancel;

        _bitmap?.Dispose();
        _bitmap = previewBitmap.ToAvaloniaBitmap();
        PreviewImg.Source = _bitmap;

        var screen = Screens.ScreenFromPoint(LastPosition) ?? Screens.Primary;
        double scale = screen?.Scaling ?? 1.0;

        Width = Math.Max(40, previewBitmap.Width / scale);
        Height = Math.Max(40, previewBitmap.Height / scale);

        int pxWidth = (int)Math.Ceiling(Width * scale);
        int pxHeight = (int)Math.Ceiling(Height * scale);
        PixelPoint clampedPos = LastPosition;
        if (screen is not null)
        {
            var area = screen.WorkingArea;
            int maxX = Math.Max(area.X, area.Right - Math.Min(pxWidth, Math.Max(80, area.Width)));
            int maxY = Math.Max(area.Y, area.Bottom - Math.Min(pxHeight, Math.Max(80, area.Height)));
            clampedPos = new PixelPoint(
                Math.Clamp(LastPosition.X, area.X, maxX),
                Math.Clamp(LastPosition.Y, area.Y, maxY));
        }

        Position = clampedPos;
        UpdateHint();
        Show();
        Topmost = true;
        Activate();

        if (!_hooked)
        {
            _hooked = true;
            NativeInput.KeyReleased += OnGlobalKeyReleased;
        }
    }

    private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            _dragStartPos = Position;
            _dragStartCursor = NativeInput.GetCursorScreenPos();
            e.Pointer.Capture(DragSurface);
            e.Handled = true;
        }
    }

    private void OnSurfacePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
            return;
        }
        var cur = NativeInput.GetCursorScreenPos();
        Position = new PixelPoint(
            _dragStartPos.X + (cur.X - _dragStartCursor.X),
            _dragStartPos.Y + (cur.Y - _dragStartCursor.Y));
    }

    private void OnSurfacePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        e.Pointer.Capture(null);
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        LastPosition = Position;
        UpdateHint();
    }

    private void UpdateHint()
    {
        string startName = HotkeyConfig.FormatKeyName(StartHotkey);
        string cancelName = HotkeyConfig.FormatKeyName(CancelHotkey);
        HintLabel.Text = $"({Position.X}, {Position.Y}) · {startName} = Start · {cancelName} = Cancel";
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (HotkeyConfig.MatchesAvaloniaKey(StartHotkey, e.Key))
        {
            e.Handled = true;
            TriggerStart();
        }
        else if (HotkeyConfig.MatchesAvaloniaKey(CancelHotkey, e.Key) || e.Key == Key.Escape)
        {
            e.Handled = true;
            TriggerCancel();
        }
    }

    private void OnGlobalKeyReleased(object? sender, KeyboardHookEventArgs e)
    {
        if (e.Data.KeyCode == StartHotkey)
        {
            TriggerStart();
        }
        else if (e.Data.KeyCode == CancelHotkey)
        {
            TriggerCancel();
        }
    }

    private void TriggerStart()
    {
        if (_resolved) return;
        _resolved = true;
        DetachHook();
        Dispatcher.UIThread.Post(() =>
        {
            var origin = new Vector2(Position.X, Position.Y);
            LastPosition = Position;
            Close();
            _onStart?.Invoke(origin);
        });
    }

    private void TriggerCancel()
    {
        if (_resolved) return;
        _resolved = true;
        DetachHook();
        Dispatcher.UIThread.Post(() =>
        {
            Close();
            _onCancel?.Invoke();
        });
    }

    private void DetachHook()
    {
        if (!_hooked) return;
        _hooked = false;
        NativeInput.KeyReleased -= OnGlobalKeyReleased;
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        DetachHook();
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
