// BY @YUZUCREATION
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Box = Vortice.Mathematics.Box;

namespace Otobiyori;

internal sealed class PubgFrameCapture : IDisposable
{
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _staging;
    private OutputDescription _output;
    internal Size ClientSize { get; private set; }

    internal const double ResultsHeight = 0.23;
    internal const double CabinHeight = 0.26;

    internal static Rectangle Region(int width, int height, bool inMatch) => inMatch
        ? new Rectangle(0, 0, width, (int)Math.Round(height * ResultsHeight))
        : Rectangle.FromLTRB(0, height - (int)Math.Round(height * CabinHeight), Math.Min(width, height * 46 / 100), height);

    internal Bitmap? Capture(IntPtr window, bool inMatch)
    {
        if (!TryGetClient(window, out var client)) return null;
        var monitor = MonitorFromWindow(window, 0);
        if (monitor == IntPtr.Zero) return null;
        try
        {
            if (_output.Monitor != monitor) OpenOutput(monitor);
            if (_duplication is null) return null;

            var desktop = _output.DesktopCoordinates;
            var bounds = Rectangle.FromLTRB(desktop.Left, desktop.Top, desktop.Right, desktop.Bottom);
            if (!bounds.Contains(client))
            {
                // Exclusive fullscreen can resize an output without changing its monitor handle.
                Dispose();
                return null;
            }

            var result = _duplication.AcquireNextFrame(24, out var frame, out var resource);
            if (result == Vortice.DXGI.ResultCode.WaitTimeout) return null;
            result.CheckError();
            try
            {
                using (resource)
                {
                    if (frame.LastPresentTime == 0 || frame.ProtectedContentMaskedOut ||
                        !TryGetClient(window, out var current) || current != client) return null;
                    using var texture = resource.QueryInterface<ID3D11Texture2D>();
                    var region = Region(client.Width, client.Height, inMatch);
                    region.Offset(client.Left - bounds.Left, client.Top - bounds.Top);
                    var pixels = ReadRegion(texture, region, bounds.Size);
                    if (pixels is null) return null;
                    if (GetForegroundWindow() == window)
                    {
                        ClientSize = client.Size;
                        return pixels;
                    }
                    pixels.Dispose();
                    return null;
                }
            }
            finally { _duplication.ReleaseFrame(); }
        }
        catch (Exception error) when (error is SharpGenException or ExternalException or ArgumentException)
        {
            // Display mode switches and a locked desktop invalidate duplication.
            Dispose();
            return null;
        }
    }

    private void OpenOutput(IntPtr monitor)
    {
        Dispose();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
        {
            using (adapter)
            {
                for (uint j = 0; adapter.EnumOutputs(j, out var output).Success; j++)
                {
                    using (output)
                    {
                        var description = output.Description;
                        if (description.Monitor != monitor) continue;
                        using var output1 = output.QueryInterface<IDXGIOutput1>();
                        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                            [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                            out _device, out _context).CheckError();
                        _duplication = output1.DuplicateOutput(_device);
                        _output = description;
                        return;
                    }
                }
            }
        }
    }

    private Bitmap? ReadRegion(ID3D11Texture2D texture, Rectangle client, Size desktop)
    {
        // DXGI always supplies the unrotated surface, even on a portrait display.
        var (region, rotate) = _output.Rotation switch
        {
            ModeRotation.Rotate90 => (new Rectangle(client.Top, desktop.Width - client.Right, client.Height, client.Width),
                RotateFlipType.Rotate90FlipNone),
            ModeRotation.Rotate180 => (new Rectangle(desktop.Width - client.Right, desktop.Height - client.Bottom, client.Width, client.Height),
                RotateFlipType.Rotate180FlipNone),
            ModeRotation.Rotate270 => (new Rectangle(desktop.Height - client.Bottom, client.Left, client.Height, client.Width),
                RotateFlipType.Rotate270FlipNone),
            _ => (client, RotateFlipType.RotateNoneFlipNone),
        };
        var source = texture.Description;
        if (source.Format != Format.B8G8R8A8_UNorm || region.Right > source.Width || region.Bottom > source.Height) return null;
        if (_staging is null || _staging.Description.Width != region.Width || _staging.Description.Height != region.Height)
        {
            _staging?.Dispose();
            _staging = _device!.CreateTexture2D(new Texture2DDescription(source.Format, (uint)region.Width, (uint)region.Height,
                mipLevels: 1, bindFlags: BindFlags.None, usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read));
        }

        var box = new Box(region.Left, region.Top, 0, region.Right, region.Bottom, 1);
        _context!.CopySubresourceRegion(_staging, 0, 0, 0, 0, texture, 0, box);
        _context.Flush();
        var deadline = Environment.TickCount64 + 20;
        MappedSubresource mapped;
        while (true)
        {
            var result = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out mapped);
            if (result.Success) break;
            if (result != Vortice.DXGI.ResultCode.WasStillDrawing) result.CheckError();
            if (Environment.TickCount64 >= deadline) return null;
            Thread.Sleep(1);
        }

        try { return CopyPixels(mapped, region.Size, rotate); }
        finally { _context.Unmap(_staging, 0); }
    }

    private static Bitmap CopyPixels(MappedSubresource mapped, Size size, RotateFlipType rotate)
    {
        // Bitmap.Clone can retain a pointer into the staging texture after Unmap.
        const PixelFormat format = PixelFormat.Format32bppRgb;
        var copy = new Bitmap(size.Width, size.Height, format);
        try
        {
            var data = copy.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, format);
            try
            {
                for (var y = 0; y < size.Height; y++)
                    CopyMemory(data.Scan0 + y * data.Stride, mapped.DataPointer + y * (int)mapped.RowPitch, (nuint)size.Width * 4);
            }
            finally { copy.UnlockBits(data); }
            if (rotate != RotateFlipType.RotateNoneFlipNone) copy.RotateFlip(rotate);
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    private static bool TryGetClient(IntPtr window, out Rectangle client)
    {
        client = default;
        var location = Point.Empty;
        if (window == IntPtr.Zero || GetForegroundWindow() != window || IsIconic(window) ||
            !GetClientRect(window, out var rect) || !ClientToScreen(window, ref location)) return false;
        client = new Rectangle(location.X, location.Y, rect.Right, rect.Bottom);
        return client.Width >= 320 && client.Height >= 240;
    }

    public void Dispose()
    {
        _staging?.Dispose();
        _duplication?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
        _staging = null;
        _duplication = null;
        _context = null;
        _device = null;
        _output = default;
    }

    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
    private static extern void CopyMemory(IntPtr destination, IntPtr source, nuint length);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Vortice.RawRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
}
