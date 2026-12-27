// BY @YUZUCREATION
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Otobiyori;

internal static class FixedWindowSize
{
    private const int StyleIndex = -16;
    private const int SizingFrame = 0x00040000;
    private const int StyleChanging = 0x007C;
    private const int SystemCommand = 0x0112;
    private const int SizeCommand = 0xF000;

    internal static void UsePhysicalScale(Window dialog, FrameworkElement surface, Window owner)
    {
        var width = dialog.Width;
        void Apply(DpiScale dpi)
        {
            dialog.Width = width / dpi.DpiScaleX;
            surface.LayoutTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
        }
        Apply(VisualTreeHelper.GetDpi(owner));
        dialog.DpiChanged += (_, e) => Apply(e.NewDpi);
    }

    internal static void Install(HwndSource source)
    {
        source.AddHook(WindowMessage);
        var handle = source.Handle;
        var style = GetWindowLong(handle, StyleIndex);
        if ((style & SizingFrame) != 0)
        {
            SetWindowLong(handle, StyleIndex, style & ~SizingFrame);
            const uint updateFrameOnly = 0x0037; // Keep size, position, z order and activation.
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, updateFrameOnly);
        }

        const uint grayed = 0x0001;
        var systemMenu = GetSystemMenu(handle, false);
        if (systemMenu != IntPtr.Zero)
        {
            EnableMenuItem(systemMenu, SizeCommand, grayed);
        }
    }

    private static IntPtr WindowMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == StyleChanging && unchecked((int)wParam.ToInt64()) == StyleIndex && lParam != IntPtr.Zero)
        {
            // WindowChrome can reapply the native styles when the window state changes.
            const int newStyleOffset = sizeof(int);
            var newStyle = Marshal.ReadInt32(lParam, newStyleOffset);
            Marshal.WriteInt32(lParam, newStyleOffset, newStyle & ~SizingFrame);
        }
        else if (message == SystemCommand && (wParam.ToInt64() & 0xFFF0) == SizeCommand)
        {
            handled = true;
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr window, bool reset);

    [DllImport("user32.dll")]
    private static extern uint EnableMenuItem(IntPtr menu, uint item, uint flags);
}
