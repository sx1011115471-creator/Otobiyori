// BY @YUZUCREATION
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Otobiyori;

internal enum TrayCommand : uint { None, Open, Previous, Toggle, Next, Exit }

internal sealed class NativeTrayMenu : IDisposable
{
    private readonly Dictionary<string, IntPtr> _bitmaps = new(StringComparer.Ordinal);
    private HwndSource? _owner;
    private bool _tracking;
    private bool _disposed;

    internal TrayCommand Show(bool previous, bool toggle, bool next, bool playing) =>
        GetCursorPos(out var point) ? ShowAt(point.X, point.Y, previous, toggle, next, playing) : TrayCommand.None;

    internal TrayCommand ShowAt(int x, int y, bool previous, bool toggle, bool next, bool playing)
    {
        if (_tracking || _disposed) return TrayCommand.None;
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return TrayCommand.None;
        var owner = IntPtr.Zero;
        try
        {
            owner = (_owner ??= new HwndSource(new HwndSourceParameters("Otobiyori.TrayMenu")
            {
                WindowStyle = unchecked((int)0x80000000), // Hidden top-level owner for the native menu.
                ExtendedWindowStyle = 0x80,
                Width = 0,
                Height = 0,
            })).Handle;
            Add(menu, TrayCommand.Open, "打开音日和", "tray-open");
            AppendMenu(menu, 0x0800, UIntPtr.Zero, null);
            Add(menu, TrayCommand.Previous, "上一首", "tray-previous", previous);
            Add(menu, TrayCommand.Toggle, playing ? "暂停播放" : "继续播放", playing ? "tray-pause" : "tray-play", toggle);
            Add(menu, TrayCommand.Next, "下一首", "tray-next", next);
            AppendMenu(menu, 0x0800, UIntPtr.Zero, null);
            Add(menu, TrayCommand.Exit, "退出音日和", "window-close");

            _tracking = true;
            SetForegroundWindow(owner);
            ComponentDispatcher.PushModal();
            try
            {
                const uint returnCommandNoNotify = 0x0100 | 0x0080 | 0x0002;
                return (TrayCommand)TrackPopupMenuEx(menu, returnCommandNoNotify, x, y, owner, IntPtr.Zero);
            }
            finally { ComponentDispatcher.PopModal(); }
        }
        finally
        {
            _tracking = false;
            DestroyMenu(menu);
            if (owner != IntPtr.Zero)
            {
                DesktopInput.ReleaseCaptureOwnedBy(owner);
                PostMessage(owner, 0, IntPtr.Zero, IntPtr.Zero); // Required after a notification-area menu.
            }
            if (_disposed) ReleaseResources();
        }
    }

    private void Add(IntPtr menu, TrayCommand command, string label, string icon, bool enabled = true)
    {
        var id = (uint)command;
        if (!AppendMenu(menu, enabled ? 0u : 3u, (UIntPtr)id, label)) return;
        var bitmap = BitmapFor(icon);
        if (bitmap == IntPtr.Zero) return;
        var item = new MenuItemInfo { Size = (uint)Marshal.SizeOf<MenuItemInfo>(), Mask = 0x80, Bitmap = bitmap };
        SetMenuItemInfo(menu, id, false, ref item);
    }

    private IntPtr BitmapFor(string icon)
    {
        if (_bitmaps.TryGetValue(icon, out var bitmap)) return bitmap;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var pen = new Pen(SystemColors.MenuTextBrush, 1.9)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
            };
            context.DrawGeometry(null, pen, NavigationIconExtension.Load(icon));
        }
        var size = System.Windows.Forms.SystemInformation.SmallIconSize.Width;
        var raster = new RenderTargetBitmap(size, size, size * 4, size * 4, PixelFormats.Pbgra32);
        raster.Render(visual);
        var header = new BitmapHeader { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
        bitmap = CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero) return bitmap;
        try
        {
            var bytes = new byte[size * size * 4];
            raster.CopyPixels(bytes, size * 4, 0);
            Marshal.Copy(bytes, 0, bits, bytes.Length);
            _bitmaps.Add(icon, bitmap);
            return bitmap;
        }
        catch
        {
            DeleteObject(bitmap);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_tracking) EndMenu();
        else ReleaseResources();
    }

    private void ReleaseResources()
    {
        _owner?.Dispose();
        _owner = null;
        foreach (var bitmap in _bitmaps.Values) DeleteObject(bitmap);
        _bitmaps.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItemInfo
    {
        internal uint Size, Mask, Type, State, Id;
        internal IntPtr SubMenu, Checked, Unchecked;
        internal UIntPtr Data;
        internal IntPtr Text;
        internal uint TextLength;
        internal IntPtr Bitmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, ImageSize;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ImportantColors;
    }

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? label);
    [DllImport("user32.dll", EntryPoint = "SetMenuItemInfoW")]
    private static extern bool SetMenuItemInfo(IntPtr menu, uint item, bool byPosition, ref MenuItemInfo info);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);
    [DllImport("user32.dll")] private static extern bool EndMenu();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr device, ref BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
}
