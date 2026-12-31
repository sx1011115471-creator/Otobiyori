// @daoko
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Otobiyori;

internal enum PubgSignal
{
    Unavailable, Waiting, Countdown, FinalSecond, BoardingTransition, Aircraft, TeamWarmup, TeamPlaying,
    BattleResults, SquadReport, DeathmatchResults, Lobby
}

internal static class PubgHud
{
    internal static PubgSignal Read(Bitmap region, bool inMatch, PubgSessionLog log)
    {
        var data = region.LockBits(new Rectangle(Point.Empty, region.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            if (!HasPicture(data)) return PubgSignal.Unavailable;
            if (inMatch) return ReadEndScreen(data);

            var scale = data.Height / (1080 * PubgFrameCapture.StartHeight);
            if (!log.IsDeathmatch && HasAircraftSeats(data, scale)) return PubgSignal.Aircraft;
            if (ReadCountdown(data, scale) is { } countdown) return countdown;
            if (!log.IsBattleRoyale && ReadTeamScore(data, scale) is { } score) return score;
            if (!log.IsDeathmatch && HasAircraftBadge(data, scale)) return PubgSignal.Aircraft;
            return PubgSignal.Waiting;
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

    // White text is sampled relative to the center of each packed HUD strip.
    private static bool IsWhite(BitmapData data, int x, int y)
    {
        var rgb = Marshal.ReadInt32(data.Scan0 + y * data.Stride, x * 4);
        var r = (rgb >> 16) & 255;
        var g = (rgb >> 8) & 255;
        var b = rgb & 255;
        var minimum = Math.Min(r, Math.Min(g, b));
        return minimum > 170 && Math.Max(r, Math.Max(g, b)) - minimum < 65;
    }

    private static PubgSignal? ReadCountdown(BitmapData data, double scale)
    {
        var center = data.Width / 2;
        var strip = (int)Math.Round(1080 * scale * PubgFrameCapture.ScoreHeight);
        int X(int offset) => center + (int)Math.Round(offset * scale);
        int Y(int position) => strip + (int)Math.Round((position - 540) * scale);

        // The centered separator and digits are identical across lobby languages.
        PubgSignal? CountdownAt(int line)
        {
            var half = X(80) - center;
            var offset = Math.Max(2, (int)Math.Round(4 * scale));
            var contrast = 0;
            for (var y = Y(line - 3); y <= Y(line + 3); y++)
            {
                var bright = 0;
                for (var x = center - half; x < center + half; x++)
                {
                    var p = data.Scan0 + y * data.Stride + x * 4 + 1;
                    var value = Marshal.ReadByte(p);
                    if (value > 125 && value - Math.Min(Marshal.ReadByte(p - offset * data.Stride),
                            Marshal.ReadByte(p + offset * data.Stride)) > 35) bright++;
                }
                contrast = Math.Max(contrast, bright);
            }
            if (contrast < half) return null;

            var rows = 0;
            var narrowRows = 0;
            var top = Y(line + 16);
            var bottom = Y(line + 66);
            var left = X(-33);
            var right = X(33);
            var thin = X(6) - center;
            for (var row = top; row < bottom; row++)
            {
                var ink = 0;
                var middle = 0;
                for (var x = left; x < right; x++)
                {
                    if (!IsWhite(data, x, row)) continue;
                    ink++;
                    if (Math.Abs(x - center) <= thin) middle++;
                }
                if (ink >= 3 * scale && ink <= 56 * scale) rows++;
                if (middle >= 4 * scale && ink - middle <= 2 * scale) narrowRows++;
            }
            if (rows <= (bottom - top) * 0.74) return null;
            return narrowRows > (bottom - top) * 0.77 ? PubgSignal.FinalSecond : PubgSignal.Countdown;
        }

        return CountdownAt(603) ?? CountdownAt(655);
    }

    private static PubgSignal? ReadTeamScore(BitmapData data, double scale)
    {
        var center = data.Width / 2;
        int X(int offset) => center + (int)Math.Round(offset * scale);
        int Y(int offset) => (int)Math.Round(offset * scale);
        double Ink(int left, int top, int right, int bottom)
        {
            var hits = 0;
            var total = 0;
            for (var y = Y(top); y < Y(bottom); y++)
            for (var x = X(left); x < X(right); x++)
            {
                if (IsWhite(data, x, y)) hits++;
                total++;
            }
            return total == 0 ? 0 : (double)hits / total;
        }

        // Goal score between the two team scores, followed by the round clock below it.
        if (Ink(-10, 25, 10, 45) is < 0.24 or > 0.78 ||
            Ink(-81, 25, -50, 45) is < 0.045 or > 0.55 || Ink(50, 25, 81, 45) is < 0.045 or > 0.55 ||
            Ink(-24, 57, -2, 78) is < 0.19 or > 0.76 || Ink(2, 57, 24, 78) is < 0.19 or > 0.76)
            return null;

        // The clock reads 00:00 throughout pre-round preparation. Its four zeros have hollow centers.
        foreach (var x in new[] { -19, -8, 7, 18 })
            if (Ink(x - 1, 62, x + 2, 72) > 0.24) return PubgSignal.TeamPlaying;

        // Both teams can already have points during a late join.
        var filled = 0;
        for (var offset = 80; offset < 118; offset++)
        {
            var row = data.Scan0 + Y(32) * data.Stride;
            var blue = Marshal.ReadInt32(row, X(-offset) * 4);
            var red = Marshal.ReadInt32(row, X(offset) * 4);
            if ((blue & 255) - ((blue >> 16) & 255) > 50 && ((red >> 16) & 255) - (red & 255) > 60) filled++;
        }
        return filled >= 5 ? PubgSignal.TeamPlaying : PubgSignal.TeamWarmup;
    }

    private static bool HasAircraftBadge(BitmapData data, double scale)
    {
        // The plane beside a squad member remains visible on flights with very few occupied seats.
        int X(int offset) => (int)Math.Round(offset * scale);
        bool Mark(int x, int y) => IsWhite(data, X(x), y);
        for (var player = 0; player < 4; player++)
        {
            var wing = data.Height - X(44 + player * 38);
            for (var y = wing - X(3); y <= wing + X(3); y++)
            {
                if (!Mark(18, y) || !Mark(8, y) || !Mark(28, y)) continue;
                if (!Mark(18, y - X(7)) || !Mark(18, y + X(6))) continue;
                if (Mark(10, y + X(5)) || Mark(26, y + X(5)) ||
                    Mark(10, y - X(6)) || Mark(26, y - X(6))) continue;
                if (Mark(15, y + X(10)) && Mark(21, y + X(10))) return true;
            }
        }
        return false;
    }

    private static bool HasAircraftSeats(BitmapData data, double scale)
    {
        // The cabin moves horizontally between solo and squad. Its dimensions follow the viewport height.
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

    private static PubgSignal ReadEndScreen(BitmapData data)
    {
        var height = (int)Math.Round(data.Height / PubgFrameCapture.ResultsHeight);
        var width = data.Width;
        var sampleStep = Math.Max(1, height / 720);
        static bool Gold(int r, int g, int b) => r > 180 && g > 135 && r - g < 92 && r >= g && b < 110 && g - b > 75;
        static bool White(int r, int g, int b) => r >= 155 && g >= 155 && b >= 155;
        static bool Dark(int r, int g, int b) => r < 85 && g < 85 && b < 85;
        static bool ButtonFill(int r, int g, int b) => r > 72 && g > 60 && r - b > 20 && g - b > 11 && r >= g && r < g * 1.52;

        if (width >= height / 2 && ReadTeamScore(data, height / 1080.0) is not null) return PubgSignal.Waiting;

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

        // A gold HUD or a sunset can imitate a result title. Also require the bottom-left
        // action button, its light label and the contrasting margins around the button.
        bool HasExitButton(int left, int bottom)
        {
            var unit = height / 1080.0;
            int Px(int value) => (int)Math.Round(value * unit);
            var x = Px(left);
            var y = data.Height - Px(bottom);
            if (x + Px(220) > data.Width || y < Px(10)) return false;
            return Fraction(x + Px(8), y + Px(9), Px(174), Px(31), ButtonFill) > 0.54 &&
                   Fraction(x + Px(47), y + Px(8), Px(101), Px(32), White) is > 0.025 and < 0.58 &&
                   Fraction(x + Px(8), y - Px(9), Px(174), Px(6), ButtonFill) < 0.22 &&
                   Fraction(x + Px(8), y + Px(55), Px(174), Px(6), ButtonFill) < 0.22 &&
                   Fraction(x - Px(15), y + Px(9), Px(11), Px(31), ButtonFill) < 0.22 &&
                   Fraction(x + Px(207), y + Px(9), Px(12), Px(31), ButtonFill) < 0.22;
        }

        int X(int percent) => width * percent / 100;
        int Y(int percent) => height * percent / 100;
        if (HasExitButton(60, 90))
        {
            // The first results page and the squad report put the rank on opposite sides.
            if (Fraction(X(78), Y(2), X(20), Y(11), Gold) is > 0.018 and < 0.18 &&
                Fraction(X(2), Y(12), X(45), Y(9), Gold) is > 0.042 and < 0.45)
                return PubgSignal.BattleResults;

            if (Fraction(X(2), Y(5), X(14), Y(12), Gold) is > 0.018 and < 0.14 &&
                Fraction(X(69), Y(5), X(29), Y(12), White) is > 0.036 and < 0.42 &&
                Fraction(X(25), Y(3), X(43), Y(13), Dark) > 0.86)
                return PubgSignal.SquadReport;
        }

        // The final TDM report has two team headings below a centered victory/defeat title.
        // The equipment picker and the live scoreboard place their team headings much higher.
        var center = width / 2;
        if (center > Y(38) && HasExitButton(90, 110) &&
            Fraction(center - Y(36), Y(30), Y(23), Y(3), (r, g, b) => b - r > 46 && b - g > 18) > 0.45 &&
            Fraction(center + Y(13), Y(30), Y(23), Y(3), (r, g, b) => r - b > 55 && r - g > 40) > 0.36 &&
            Fraction(center - Y(10), Y(21), Y(20), Y(6), White) is > 0.045 and < 0.65)
            return PubgSignal.DeathmatchResults;

        // The lobby uses a centered 16:9 menu even on a 16:10 display.
        var scale = Math.Min(width / 640.0, height / 360.0);
        var left = (width - 640 * scale) / 2;
        var top = (height - 360 * scale) / 2;
        if (top + 24 * scale > data.Height) return PubgSignal.Waiting;
        double Logo(int x, int y, int w, int h) => Fraction((int)Math.Round(left + x * scale),
            (int)Math.Round(top + y * scale), (int)Math.Round(w * scale), (int)Math.Round(h * scale), White);
        var lobby = Logo(34, 5, 12, 6) is > 0.12 and < 0.85 &&
               Logo(20, 5, 13, 6) < 0.05 && Logo(47, 5, 13, 6) < 0.05 &&
               Logo(20, 12, 13, 7) is > 0.23 and < 0.78 && Logo(33, 12, 14, 7) is > 0.23 and < 0.78 &&
               Logo(47, 12, 13, 7) is > 0.23 and < 0.78 && Logo(20, 20, 40, 3) < 0.05 &&
               Logo(175, 9, 80, 9) > 0.012 &&
               Fraction((int)(left + 165 * scale), (int)(top + 2 * scale), (int)(280 * scale),
                   (int)(20 * scale), (r, g, b) => r < 110 && g < 110 && b < 110) > 0.78;
        return lobby ? PubgSignal.Lobby : PubgSignal.Waiting;
    }
}
