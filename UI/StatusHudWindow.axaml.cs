using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace AizoAutoDraw.UI;

public partial class StatusHudWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    public StatusHudWindow()
    {
        InitializeComponent();
    }

    public void UpdateText(string text)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
                StatusText.Text = text;
        });
    }

    public void SetHotkeyHint(string hint)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
                HotkeyHintText.Text = hint;
        });
    }

    public void UpdateProgress(double percent, string header, string etaText, string detail, string? hotkeyHint = null)
    {
        double clamped = Math.Clamp(percent, 0.0, 100.0);
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible) return;
            ModeHeaderText.Text = header;
            PercentEtaText.Text = string.IsNullOrWhiteSpace(etaText)
                ? $"{(int)Math.Round(clamped)}%"
                : $"{(int)Math.Round(clamped)}% · ~{etaText} left";
            HudProgressBar.Value = clamped;
            if (!string.IsNullOrEmpty(detail))
                StatusText.Text = detail;
            if (!string.IsNullOrEmpty(hotkeyHint))
                HotkeyHintText.Text = hotkeyHint;
        });
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;
            long exStyle = GetWindowLongAuto(handle, GWL_EXSTYLE).ToInt64();
            exStyle |= WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW;
            SetWindowLongAuto(handle, GWL_EXSTYLE, new IntPtr(exStyle));
        }
        catch
        {
            // Ignore platform style errors
        }
    }

    private static IntPtr GetWindowLongAuto(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtrW(hWnd, nIndex) : new IntPtr(GetWindowLongW(hWnd, nIndex));

    private static IntPtr SetWindowLongAuto(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtrW(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLongW(hWnd, nIndex, dwNewLong.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
