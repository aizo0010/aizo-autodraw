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

    private Bitmap? _bitmap;
    private Action<Vector2>? _onStart;
    private Action? _onCancel;
    private bool _hooked;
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
        Closing += OnWindowClosing;
    }

    public void ShowForAlignment(SKBitmap previewBitmap, Action<Vector2> onStart, Action onCancel)
    {
        _onStart = onStart;
        _onCancel = onCancel;

        _bitmap?.Dispose();
        _bitmap = previewBitmap.ToAvaloniaBitmap();
        PreviewImg.Source = _bitmap;

        Position = LastPosition;
        var screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        double scale = screen?.Scaling ?? 1.0;

        if (screen is not null)
        {
            int maxX = Math.Max(0, screen.Bounds.Right - 80);
            int maxY = Math.Max(0, screen.Bounds.Bottom - 80);
            Position = new PixelPoint(
                Math.Clamp(Position.X, screen.Bounds.X, maxX),
                Math.Clamp(Position.Y, screen.Bounds.Y, maxY));
        }

        Width = Math.Max(40, previewBitmap.Width / scale);
        Height = Math.Max(40, previewBitmap.Height / scale);

        UpdateHint();
        Show();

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
        HintLabel.Text = $"({Position.X}, {Position.Y}) · Left Shift = Start · Left Alt = Cancel";
    }

    private void OnGlobalKeyReleased(object? sender, KeyboardHookEventArgs e)
    {
        if (e.Data.KeyCode == KeyCode.VcLeftShift)
        {
            DetachHook();
            Dispatcher.UIThread.Post(() =>
            {
                var origin = new Vector2(Position.X, Position.Y);
                LastPosition = Position;
                Close();
                _onStart?.Invoke(origin);
            });
        }
        else if (e.Data.KeyCode == KeyCode.VcLeftAlt)
        {
            DetachHook();
            Dispatcher.UIThread.Post(() =>
            {
                Close();
                _onCancel?.Invoke();
            });
        }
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
