using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpHook;
using SharpHook.Native;

namespace AizoAutoDraw.Core;

public static class NativeInput
{
    private static readonly TaskPoolGlobalHook Hook = new();
    private static bool _started;

    public static Vector2 MousePos { get; private set; }

    public static event EventHandler<MouseHookEventArgs>? MouseClicked;
    public static event EventHandler<KeyboardHookEventArgs>? KeyReleased;

    public static void Start()
    {
        if (_started || Hook.IsRunning || Hook.IsDisposed) return;
        _started = true;

        Hook.MouseMoved += (_, e) => MousePos = new Vector2(e.Data.X, e.Data.Y);
        Hook.MouseClicked += (s, e) => MouseClicked?.Invoke(s, e);
        Hook.KeyReleased += (s, e) => KeyReleased?.Invoke(s, e);

        Hook.RunAsync();
    }

    public static void Stop()
    {
        if (!_started || Hook.IsDisposed) return;
        _started = false;
        Hook.Dispose();
    }

    public static async Task WaitTicks(long durationTicks)
    {
        if (durationTicks <= 0) return;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedTicks < durationTicks)
        {
            if (durationTicks - sw.ElapsedTicks > 150_000)
                await Task.Delay(1);
        }
    }

    public static Task WaitMs(double ms) =>
        WaitTicks((long)Math.Round(ms * TimeSpan.TicksPerMillisecond));

    public static void MoveTo(int x, int y)
    {
        MousePos = new Vector2(x, y);
        if (!OperatingSystem.IsWindows()) return;

        var (nx, ny) = NormalizeVirtualDesktop(x, y);
        SendMouseInput(nx, ny, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
    }

    public static void MouseDown(bool right = false)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (nx, ny) = NormalizeVirtualDesktop((int)MousePos.X, (int)MousePos.Y);
        uint flag = right ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN;
        SendMouseInput(nx, ny, flag | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
    }

    public static void MouseUp(bool right = false)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (nx, ny) = NormalizeVirtualDesktop((int)MousePos.X, (int)MousePos.Y);
        uint flag = right ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP;
        SendMouseInput(nx, ny, flag | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
    }

    public static async Task MoveHumanizedToAsync(
        int targetX,
        int targetY,
        double humanizeStrength = 0.5,
        Random? rng = null,
        bool allowOvershoot = true)
    {
        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(humanizeStrength, 0.1, 1.0);
        Vector2 start = MousePos;
        if (start == Vector2.Zero && OperatingSystem.IsWindows())
        {
            var (cx, cy) = GetCursorScreenPos();
            start = new Vector2(cx, cy);
        }

        var arc = StrokeEngine.BuildHumanizedArc(start, new Vector2(targetX, targetY), s, rand, allowOvershoot);
        for (int i = 1; i < arc.Count; i++)
        {
            MoveTo((int)MathF.Round(arc[i].X), (int)MathF.Round(arc[i].Y));
            double u = arc.Count > 2 ? (i - 1) / (double)(arc.Count - 2) : 0.5;
            double homingSlow = u > 0.65 ? (u - 0.65) * 2.6 : (u < 0.25 ? (0.25 - u) * 1.4 : 0.0);
            long ticks = (long)Math.Round((8_800.0 + 5_500.0 * homingSlow) * (0.88 + rand.NextDouble() * 0.24));
            await WaitTicks(ticks);
        }
    }

    public static async Task ReliableClickAt(
        int x,
        int y,
        bool right = false,
        int holdMs = 45,
        bool humanize = false,
        double humanizeStrength = 0.5,
        Random? rng = null)
    {
        if (!humanize)
        {
            MoveTo(Math.Max(0, x - 2), y);
            await WaitMs(20);
            MoveTo(x, y);
            await WaitMs(35);
            MouseDown(right);
            await WaitMs(holdMs);
            MouseUp(right);
            await WaitMs(35);
            return;
        }

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(humanizeStrength, 0.1, 1.0);
        int maxOffset = s >= 0.4 ? 2 : 1;
        int jx = x + rand.Next(-maxOffset, maxOffset + 1);
        int jy = y + rand.Next(-maxOffset, maxOffset + 1);

        await MoveHumanizedToAsync(jx, jy, s, rand);
        await WaitMs(20.0 + rand.NextDouble() * 20.0);

        double actualHoldMs = holdMs <= 60
            ? (35.0 + rand.NextDouble() * 25.0)
            : (holdMs - 10.0 + rand.NextDouble() * 25.0);

        MouseDown(right);
        await WaitMs(actualHoldMs);
        MouseUp(right);
        await WaitMs(22.0 + rand.NextDouble() * 22.0);
    }

    public static void FocusWindowAt(int x, int y)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            IntPtr hwnd = WindowFromPoint(new POINT { X = x, Y = y });
            if (hwnd == IntPtr.Zero) return;
            IntPtr root = GetAncestor(hwnd, GA_ROOT);
            if (root != IntPtr.Zero)
                SetForegroundWindow(root);
        }
        catch
        {
            // Ignore Windows foreground lock restrictions
        }
    }

    public static (int X, int Y) GetCursorScreenPos()
    {
        if (!OperatingSystem.IsWindows())
            return ((int)MousePos.X, (int)MousePos.Y);
        return GetCursorPos(out POINT pt) ? (pt.X, pt.Y) : ((int)MousePos.X, (int)MousePos.Y);
    }

    public static void StartNativeWindowDrag(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessageW(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    public static (byte R, byte G, byte B) GetScreenPixelColor(int x, int y)
    {
        if (!OperatingSystem.IsWindows()) return (0, 0, 0);
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return (0, 0, 0);

        try
        {
            uint colorRef = GetPixel(hdc, x, y);
            if (colorRef == 0xFFFFFFFF) return (0, 0, 0);
            return (
                (byte)(colorRef & 0xFF),
                (byte)((colorRef >> 8) & 0xFF),
                (byte)((colorRef >> 16) & 0xFF)
            );
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    public static bool TryMapKeyCodeToVk(KeyCode keyCode, out ushort vk, out bool isExtended)
    {
        isExtended = false;
        switch (keyCode)
        {
            case KeyCode.VcLeftControl: vk = 0xA2; return true;
            case KeyCode.VcRightControl: vk = 0xA3; isExtended = true; return true;
            case KeyCode.VcLeftShift: vk = 0xA0; return true;
            case KeyCode.VcRightShift: vk = 0xA1; return true;
            case KeyCode.VcLeftAlt: vk = 0xA4; return true;
            case KeyCode.VcRightAlt: vk = 0xA5; isExtended = true; return true;
            case KeyCode.VcEnter: vk = 0x0D; return true;
            case KeyCode.VcBackspace: vk = 0x08; return true;
            case KeyCode.VcDelete: vk = 0x2E; isExtended = true; return true;
            case KeyCode.VcTab: vk = 0x09; return true;
            case KeyCode.VcEscape: vk = 0x1B; return true;
            case KeyCode.VcSpace: vk = 0x20; return true;
            case KeyCode.Vc0: vk = 0x30; return true;
            case KeyCode.Vc1: vk = 0x31; return true;
            case KeyCode.Vc2: vk = 0x32; return true;
            case KeyCode.Vc3: vk = 0x33; return true;
            case KeyCode.Vc4: vk = 0x34; return true;
            case KeyCode.Vc5: vk = 0x35; return true;
            case KeyCode.Vc6: vk = 0x36; return true;
            case KeyCode.Vc7: vk = 0x37; return true;
            case KeyCode.Vc8: vk = 0x38; return true;
            case KeyCode.Vc9: vk = 0x39; return true;
            case KeyCode.VcA: vk = 0x41; return true;
            case KeyCode.VcB: vk = 0x42; return true;
            case KeyCode.VcC: vk = 0x43; return true;
            case KeyCode.VcD: vk = 0x44; return true;
            case KeyCode.VcE: vk = 0x45; return true;
            case KeyCode.VcF: vk = 0x46; return true;
            case KeyCode.VcG: vk = 0x47; return true;
            case KeyCode.VcH: vk = 0x48; return true;
            case KeyCode.VcI: vk = 0x49; return true;
            case KeyCode.VcJ: vk = 0x4A; return true;
            case KeyCode.VcK: vk = 0x4B; return true;
            case KeyCode.VcL: vk = 0x4C; return true;
            case KeyCode.VcM: vk = 0x4D; return true;
            case KeyCode.VcN: vk = 0x4E; return true;
            case KeyCode.VcO: vk = 0x4F; return true;
            case KeyCode.VcP: vk = 0x50; return true;
            case KeyCode.VcQ: vk = 0x51; return true;
            case KeyCode.VcR: vk = 0x52; return true;
            case KeyCode.VcS: vk = 0x53; return true;
            case KeyCode.VcT: vk = 0x54; return true;
            case KeyCode.VcU: vk = 0x55; return true;
            case KeyCode.VcV: vk = 0x56; return true;
            case KeyCode.VcW: vk = 0x57; return true;
            case KeyCode.VcX: vk = 0x58; return true;
            case KeyCode.VcY: vk = 0x59; return true;
            case KeyCode.VcZ: vk = 0x5A; return true;
            default:
                vk = 0;
                return false;
        }
    }

    public static ushort GetScanCode(ushort vk) =>
        OperatingSystem.IsWindows() ? (ushort)MapVirtualKeyW(vk, MAPVK_VK_TO_VSC) : (ushort)0;

    public static int GetNativeInputStructSize() => Marshal.SizeOf<INPUT>();

    public static void SendHardwareKey(ushort vk, bool keyUp, bool isExtended = false)
    {
        if (!OperatingSystem.IsWindows()) return;
        ushort scan = GetScanCode(vk);
        uint flags = 0;
        if (scan != 0) flags |= KEYEVENTF_SCANCODE;
        if (isExtended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        var inputs = new[]
        {
            new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = scan,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            }
        };

        SendInput(1, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void SendKeyDown(KeyCode keyCode)
    {
        if (TryMapKeyCodeToVk(keyCode, out ushort vk, out bool ext))
            SendHardwareKey(vk, keyUp: false, isExtended: ext);
    }

    public static void SendKeyUp(KeyCode keyCode)
    {
        if (TryMapKeyCodeToVk(keyCode, out ushort vk, out bool ext))
            SendHardwareKey(vk, keyUp: true, isExtended: ext);
    }

    public static async Task SendCtrlZAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows() || ct.IsCancellationRequested) return;

        SendKeyDown(KeyCode.VcLeftControl);
        try
        {
            await WaitMs(30);
            if (ct.IsCancellationRequested) return;

            SendKeyDown(KeyCode.VcZ);
            try
            {
                await WaitMs(35);
            }
            finally
            {
                SendKeyUp(KeyCode.VcZ);
            }

            if (ct.IsCancellationRequested) return;
            await WaitMs(25);
        }
        finally
        {
            SendKeyUp(KeyCode.VcLeftControl);
        }

        if (!ct.IsCancellationRequested)
            await WaitMs(35);
    }

    public static void TypeTextHardware(
        string? text,
        bool humanize = false,
        double humanizeStrength = 0.5,
        Random? rng = null)
    {
        if (string.IsNullOrEmpty(text) || !OperatingSystem.IsWindows()) return;

        var rand = humanize ? (rng ?? Random.Shared) : null;
        double s = humanize ? Math.Clamp(humanizeStrength, 0.1, 1.0) : 0.0;

        foreach (char ch in text)
        {
            short vkScan = VkKeyScanW(ch);
            if (vkScan == -1) continue;

            ushort vk = (ushort)(vkScan & 0xFF);
            bool needShift = (vkScan & 0x100) != 0;

            if (!humanize)
            {
                if (needShift)
                {
                    SendHardwareKey(VK_LSHIFT, keyUp: false);
                    Thread.Sleep(15);
                }

                SendHardwareKey(vk, keyUp: false);
                Thread.Sleep(25);
                SendHardwareKey(vk, keyUp: true);
                Thread.Sleep(15);

                if (needShift)
                {
                    SendHardwareKey(VK_LSHIFT, keyUp: true);
                    Thread.Sleep(15);
                }

                Thread.Sleep(10);
                continue;
            }

            if (needShift)
            {
                SendHardwareKey(VK_LSHIFT, keyUp: false);
                Thread.Sleep(12 + rand!.Next(0, 12));
            }

            SendHardwareKey(vk, keyUp: false);
            Thread.Sleep(18 + rand!.Next(0, (int)Math.Round(12.0 + 12.0 * s)));
            SendHardwareKey(vk, keyUp: true);
            Thread.Sleep(12 + rand.Next(0, 21));

            if (needShift)
            {
                SendHardwareKey(VK_LSHIFT, keyUp: true);
                Thread.Sleep(12 + rand.Next(0, 11));
            }

            Thread.Sleep(12 + rand.Next(0, 21));
            if (rand.NextDouble() < 0.15 * s)
                Thread.Sleep(10 + rand.Next(0, 18));
        }
    }

    private static (int nx, int ny) NormalizeVirtualDesktop(int x, int y)
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

        int nx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        int ny = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        return (Math.Clamp(nx, 0, 65535), Math.Clamp(ny, 0, 65535));
    }

    private static void SendMouseInput(int dx, int dy, uint flags)
    {
        var inputs = new[]
        {
            new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = dx,
                        dy = dy,
                        mouseData = 0,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            }
        };

        SendInput(1, inputs, Marshal.SizeOf<INPUT>());
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;
    private const uint MAPVK_VK_TO_VSC = 0;
    private const uint GA_ROOT = 2;
    private const ushort VK_LSHIFT = 0xA0;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short VkKeyScanW(char ch);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
