// BY @YUZUCREATION
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Otobiyori;

internal static class PubgHud
{
    internal static bool? Matches(Bitmap region, bool inMatch)
    {
        var data = region.LockBits(new Rectangle(Point.Empty, region.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            if (!HasPicture(data)) return null;
            return inMatch ? IsResultOrLobby(data) : HasAircraftSeats(data);
        }
        finally { region.UnlockBits(data); }
    }

    private static bool HasPicture(BitmapData data)
    {
        // Some exclusive display paths report a successful frame filled entirely with black.
        for (var y = 0; y < data.Height; y += Math.Max(1, data.Height / 16))
        {
            var row = data.Scan0 + y * data.Stride;
            for (var x = 0; x < data.Width; x += Math.Max(1, data.Width / 32))
                if (Marshal.ReadByte(row, x * 4 + 1) > 16) return true;
        }
        return false;
    }

    private static bool HasAircraftSeats(BitmapData data)
    {
        // The cabin moves horizontally between solo and squad. Its dimensions follow the viewport height.
        var scale = data.Height / (1080 * PubgFrameCapture.CabinHeight);
        int Pixels(int units) => (int)Math.Round(units * scale);
        var top = data.Height - Pixels(228);
        var bottom = data.Height - Pixels(99);
        var step = Math.Max(1, Pixels(2));
        if (bottom - top < 40 || data.Width < Pixels(58)) return false;

        var columns = new int[data.Width];
        for (var y = top; y < bottom; y++)
        {
            var row = data.Scan0 + y * data.Stride;
            for (var x = 0; x < columns.Length; x++) columns[x] += Marshal.ReadByte(row, x * 4 + 1);
        }
        for (var x = 0; x < columns.Length; x++) columns[x] /= bottom - top;

        var inner = Pixels(4);
        var outer = Pixels(9);
        var margin = Pixels(15);
        var hull = Pixels(22);
        for (var center = hull; center < columns.Length - hull; center++)
        {
            var sides = (columns[center - margin] + columns[center + margin]) / 2;
            var seats = (columns[center - outer] + columns[center - inner] +
                         columns[center + inner] + columns[center + outer]) / 4;
            if (seats < sides + 20 || seats < columns[center] + 14) continue;
            if (columns[center - outer] < sides + 10 || columns[center - inner] < sides + 10 ||
                columns[center + inner] < sides + 10 || columns[center + outer] < sides + 10) continue;

            var leftEdge = 0;
            var rightEdge = 0;
            for (var offset = Pixels(17); offset <= hull; offset++)
            {
                leftEdge = Math.Max(leftEdge, columns[center - offset]);
                rightEdge = Math.Max(rightEdge, columns[center + offset]);
            }
            if (Math.Min(leftEdge, rightEdge) < sides + 23) continue;

            // The four seat columns have narrow, aligned gaps between approximately 25 rows.
            int SeatBrightness(int y)
            {
                var pixel = data.Scan0 + y * data.Stride + center * 4 + 1;
                return (Marshal.ReadByte(pixel - outer * 4) + Marshal.ReadByte(pixel - inner * 4) +
                        Marshal.ReadByte(pixel + inner * 4) + Marshal.ReadByte(pixel + outer * 4)) / 4;
            }

            var gaps = 0;
            var previousGap = false;
            for (var y = top + step; y < bottom - step; y++)
            {
                var gap = Math.Min(SeatBrightness(y - step), SeatBrightness(y + step)) - SeatBrightness(y) > 19;
                if (gap && !previousGap) gaps++;
                previousGap = gap;
            }
            if (gaps is >= 10 and <= 29) return true;
        }
        return false;
    }

    private static bool IsResultOrLobby(BitmapData data)
    {
        var height = (int)Math.Round(data.Height / PubgFrameCapture.ResultsHeight);
        var width = data.Width;
        var sampleStep = Math.Max(1, height / 720);
        static bool Gold(int r, int g, int b) => r > 180 && g > 135 && r - g < 92 && r >= g && b < 110 && g - b > 75;
        static bool White(int r, int g, int b) => r >= 155 && g >= 155 && b >= 155;
        static bool Dark(int r, int g, int b) => r < 85 && g < 85 && b < 85;

        double Fraction(int x, int y, int w, int h, Func<int, int, int, bool> accepts)
        {
            var hits = 0;
            var samples = 0;
            for (var line = y; line < y + h; line += sampleStep)
            {
                var row = data.Scan0 + line * data.Stride;
                for (var pixel = x; pixel < x + w; pixel += sampleStep)
                {
                    var rgb = Marshal.ReadInt32(row, pixel * 4);
                    if (accepts((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255)) hits++;
                    samples++;
                }
            }
            return samples > 0 ? (double)hits / samples : 0;
        }

        // Team result screen: rank in the top right and a wide gold heading on the left.
        int X(int percent) => width * percent / 100;
        int Y(int percent) => height * percent / 100;
        var rank = Fraction(X(78), Y(2), X(20), Y(11), Gold);
        if (rank is > 0.018 and < 0.18 &&
            Fraction(X(2), Y(12), X(45), Y(9), Gold) is > 0.042 and < 0.45) return true;

        // The squad report moves the gold rank to the left and the heading to the right.
        var report = Fraction(X(2), Y(5), X(14), Y(12), Gold);
        if (report is > 0.018 and < 0.14 &&
            Fraction(X(69), Y(5), X(29), Y(12), White) is > 0.036 and < 0.42 &&
            Fraction(X(25), Y(3), X(43), Y(13), Dark) > 0.86) return true;

        // The lobby uses a centered 16:9 menu even on a 16:10 display.
        var scale = Math.Min(width / 640.0, height / 360.0);
        var left = (width - 640 * scale) / 2;
        var top = (height - 360 * scale) / 2;
        if (top + 24 * scale > data.Height) return false;
        double Logo(int x, int y, int w, int h) => Fraction((int)Math.Round(left + x * scale),
            (int)Math.Round(top + y * scale), (int)Math.Round(w * scale), (int)Math.Round(h * scale), White);
        return Logo(34, 5, 12, 6) is > 0.12 and < 0.85 &&
               Logo(20, 5, 13, 6) < 0.05 && Logo(47, 5, 13, 6) < 0.05 &&
               Logo(20, 12, 13, 7) is > 0.23 and < 0.78 && Logo(33, 12, 14, 7) is > 0.23 and < 0.78 &&
               Logo(47, 12, 13, 7) is > 0.23 and < 0.78 && Logo(20, 20, 40, 3) < 0.05;
    }
}
