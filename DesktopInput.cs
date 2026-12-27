// BY @YUZUCREATION
using System.Runtime.InteropServices;

namespace Otobiyori;

internal static class DesktopInput
{
    internal static bool MakePassiveOverlay(IntPtr handle)
    {
        const int extendedStyle = -20;
        const int passive = 0x00000020 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
        var current = GetWindowLong(handle, extendedStyle);
        SetWindowLong(handle, extendedStyle, current | passive);
        return (GetWindowLong(handle, extendedStyle) & passive) == passive;
    }

    internal static (IntPtr Foreground, uint LastInput) Snapshot()
    {
        var input = new LastInputInfo { Size = 8 };
        GetLastInputInfo(ref input);
        return (GetForegroundWindow(), input.Time);
    }

    internal static void ReleaseCaptureOwnedBy(IntPtr window)
    {
        var captured = GetCapture();
        if (OwnsCapture(window, captured)) ReleaseCapture();
    }

    internal static IntPtr IdleCaptureOwnedBy(IntPtr window)
    {
        var captured = GetCapture();
        if (!OwnsCapture(window, captured)) return IntPtr.Zero;
        // Physical mouse buttons and Space (WPF buttons may capture during keyboard activation).
        return IsDown(0x01) || IsDown(0x02) || IsDown(0x04) || IsDown(0x05) || IsDown(0x06) || IsDown(0x20)
            ? IntPtr.Zero : captured;
    }

    private static bool OwnsCapture(IntPtr window, IntPtr captured) =>
        window != IntPtr.Zero && captured != IntPtr.Zero && (captured == window || IsChild(window, captured));

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { internal uint Size, Time; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", ExactSpelling = true)]
    private static extern int SetWindowLong(IntPtr handle, int index, int value);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo input);

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();
}
