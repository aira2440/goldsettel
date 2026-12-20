using System.Globalization;
using System.Text;

sealed class ReceiptRaster(int width, int height, byte[] rgb)
{
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal ReceiptBox Bounds => new(0, 0, Width, Height);

    internal static ReceiptRaster Parse(byte[] ppm)
    {
        var offset = 0;
        var magic = Token();
        if (magic != "P6" || !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var w) ||
            !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var h) ||
            w is < 1 or > 2400 || h is < 1 or > 2400 || Token() != "255" ||
            offset >= ppm.Length || !char.IsWhiteSpace((char)ppm[offset++]) || ppm.Length - offset != w * h * 3)
            throw new InvalidDataException("Invalid receipt raster.");
        return new(w, h, ppm[offset..]);

        string Token()
        {
            while (offset < ppm.Length && char.IsWhiteSpace((char)ppm[offset])) offset++;
            while (offset < ppm.Length && ppm[offset] == '#')
            {
                while (offset < ppm.Length && ppm[offset] != '\n') offset++;
                while (offset < ppm.Length && char.IsWhiteSpace((char)ppm[offset])) offset++;
            }
            var start = offset;
            while (offset < ppm.Length && !char.IsWhiteSpace((char)ppm[offset]) && offset - start < 20) offset++;
            return Encoding.ASCII.GetString(ppm, start, offset - start);
        }
    }

    internal byte[] Encode(string variant = "original")
    {
        var header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"P6\n{Width} {Height}\n255\n"));
        var result = new byte[header.Length + rgb.Length];
        header.CopyTo(result, 0);
        if (variant == "original") rgb.CopyTo(result, header.Length);
        else
        {
            for (var i = 0; i < rgb.Length; i += 3)
            {
                var shade = variant == "colored-ink" ? (Colored(i) ? 0 : 255) :
                    Math.Clamp((Luma(i) - 65) * 255 / 160, 0, 255);
                result.AsSpan(header.Length + i, 3).Fill((byte)shade);
            }
        }
        return result;
    }

    internal string RegionDigest() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encode()));

    internal ulong?[] Similarity()
    {
        // Compare both the whole slip and overlapping windows. A cropped re-upload can
        // resemble a window even when its whole-image shape is different.
        ReceiptBox[] windows = [Bounds,
            new(0, 0, Width * 3 / 4, Height * 3 / 4),
            new(Width / 4, 0, Width - Width / 4, Height * 3 / 4),
            new(0, Height / 4, Width * 3 / 4, Height - Height / 4),
            new(Width / 4, Height / 4, Width - Width / 4, Height - Height / 4)];
        return windows.Select(Fingerprint).ToArray();
    }

    private ulong? Fingerprint(ReceiptBox area)
    {
        if (area.Width < 18 || area.Height < 16) return null;
        var hash = 0UL;
        var strong = 0;
        for (var y = 0; y < 8; y++)
        {
            var previous = Average(0, y);
            for (var x = 1; x < 9; x++)
            {
                var current = Average(x, y);
                if (Math.Abs(previous - current) >= 8) strong++;
                hash = (hash << 1) | (previous > current ? 1UL : 0UL);
                previous = current;
            }
        }
        var bits = System.Numerics.BitOperations.PopCount(hash);
        return strong >= 8 && bits is >= 8 and <= 56 ? hash : null;

        int Average(int x, int y)
        {
            var beginX = area.X + x * area.Width / 9;
            var endX = area.X + (x + 1) * area.Width / 9;
            var beginY = area.Y + y * area.Height / 8;
            var endY = area.Y + (y + 1) * area.Height / 8;
            var sum = 0;
            for (var row = beginY; row < endY; row++)
                for (var col = beginX; col < endX; col++)
                    sum += Luma((row * Width + col) * 3);
            return sum / ((endY - beginY) * (endX - beginX));
        }
    }

    internal byte[] Bitmap()
    {
        const int offset = 54;
        var stride = (Width * 3 + 3) & ~3;
        var bytes = new byte[offset + stride * Height];
        using var writer = new BinaryWriter(new MemoryStream(bytes));
        writer.Write((ushort)0x4d42);
        writer.Write(bytes.Length);
        writer.Write(0);
        writer.Write(offset);
        writer.Write(40);
        writer.Write(Width);
        writer.Write(-Height);
        writer.Write((ushort)1);
        writer.Write((ushort)24);
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var source = (y * Width + x) * 3;
                var target = offset + y * stride + x * 3;
                bytes[target] = rgb[source + 2];
                bytes[target + 1] = rgb[source + 1];
                bytes[target + 2] = rgb[source];
            }
        return bytes;
    }

    internal bool HasColoredInk(ReceiptBox box)
    {
        var pixels = 0;
        for (var y = Math.Max(0, box.Y); y < Math.Min(Height, box.Bottom); y++)
            for (var x = Math.Max(0, box.X); x < Math.Min(Width, box.Right); x++)
                if (Colored((y * Width + x) * 3)) pixels++;
        return pixels >= (box == Bounds ? 6 : Math.Max(6, box.Width * box.Height / 300));
    }

    private int Luma(int i) => (rgb[i] * 30 + rgb[i + 1] * 59 + rgb[i + 2] * 11) / 100;
    private bool Colored(int i) => Math.Max(rgb[i], Math.Max(rgb[i + 1], rgb[i + 2])) -
        Math.Min(rgb[i], Math.Min(rgb[i + 1], rgb[i + 2])) >= 45;
    private bool Paper(int x, int y) => Luma((y * Width + x) * 3) >= 170;

    internal ReceiptBox[] FindRegions()
    {
        var boxes = new List<ReceiptBox>();
        Split(Bounds, 0);
        return (boxes.Count == 0 ? [Bounds] : boxes).OrderBy(x => x.Y).ThenBy(x => x.X).ToArray();

        void Split(ReceiptBox area, int depth)
        {
            var rows = new int[area.Height];
            var columns = new int[area.Width];
            for (var y = 0; y < area.Height; y++)
                for (var x = 0; x < area.Width; x++)
                    if (Paper(area.X + x, area.Y + y)) { rows[y]++; columns[x]++; }
            var rowRuns = Runs(rows, Math.Max(4, area.Width / 7));
            var columnRuns = Runs(columns, Math.Max(4, area.Height / 7));
            if (depth < 3 && rowRuns.Length > 1)
            {
                foreach (var (begin, end) in rowRuns) Split(new(area.X, area.Y + begin, area.Width, end - begin), depth + 1);
            }
            else if (depth < 3 && columnRuns.Length > 1)
            {
                foreach (var (begin, end) in columnRuns) Split(new(area.X + begin, area.Y, end - begin, area.Height), depth + 1);
            }
            else if (rowRuns.Length == 1 && columnRuns.Length == 1)
            {
                var (top, bottom) = rowRuns[0];
                var (left, right) = columnRuns[0];
                // Keep all edge pixels of a skewed paper sheet.
                for (var y = top; y < bottom; y++)
                    for (var x = 0; x < area.Width; x++)
                        if (Paper(area.X + x, area.Y + y)) { left = Math.Min(left, x); right = Math.Max(right, x + 1); }
                boxes.Add(new(area.X + left, area.Y + top, right - left, bottom - top));
            }
            else boxes.Add(area);
        }
    }

    private static (int Begin, int End)[] Runs(int[] counts, int threshold)
    {
        var runs = new List<(int, int)>();
        var first = -1;
        var last = -1;
        var gap = Math.Max(8, counts.Length / 45);
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] < threshold) continue;
            if (first < 0 || i - last > gap)
            {
                if (first >= 0 && last - first >= 24) runs.Add((first, last + 1));
                first = i;
            }
            last = i;
        }
        if (first >= 0 && last - first >= 24) runs.Add((first, last + 1));
        return runs.ToArray();
    }

    internal (ReceiptRaster Raster, ReceiptPoint[] Corners) Rectify(ReceiptBox box)
    {
        var tl = new ReceiptPoint(box.X, box.Y);
        var tr = new ReceiptPoint(box.Right - 1, box.Y);
        var br = new ReceiptPoint(box.Right - 1, box.Bottom - 1);
        var bl = new ReceiptPoint(box.X, box.Bottom - 1);
        var corners = new ReceiptPoint[] { tl, tr, br, bl };
        var best = new[] { int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue };
        var measured = corners.ToArray();
        for (var y = box.Y; y < box.Bottom; y++)
            for (var x = box.X; x < box.Right; x++)
            {
                if (!Paper(x, y)) continue;
                Select(0, x + y, x, y);
                Select(1, y - x, x, y);
                Select(2, -x - y, x, y);
                Select(3, x - y, x, y);
            }
        var a = measured[0];
        var b = measured[1];
        var c = measured[2];
        var d = measured[3];
        var first = b.X - c.X;
        var second = d.X - c.X;
        var third = b.Y - c.Y;
        var fourth = d.Y - c.Y;
        var determinant = first * fourth - second * third;
        var originalArea = box.Width * box.Height;
        var doubleArea = Cross(a, b) + Cross(b, c) + Cross(c, d) + Cross(d, a);
        var g = 0d;
        var h = 0d;
        if (determinant != 0 && doubleArea >= originalArea)
        {
            var dx = a.X - b.X + c.X - d.X;
            var dy = a.Y - b.Y + c.Y - d.Y;
            g = (dx * fourth - second * dy) / (double)determinant;
            h = (first * dy - dx * third) / (double)determinant;
            if (Math.Abs(g) + Math.Abs(h) <= 0.8) corners = measured;
            else g = h = 0;
        }

        // Rectified pixel coordinates map back through these four original page corners.
        (a, b, _, d) = (corners[0], corners[1], corners[2], corners[3]);
        var pixels = new byte[box.Width * box.Height * 3];
        for (var y = 0; y < box.Height; y++)
            for (var x = 0; x < box.Width; x++)
            {
                var u = x / (double)Math.Max(1, box.Width - 1);
                var v = y / (double)Math.Max(1, box.Height - 1);
                var divisor = 1 + g * u + h * v;
                var sourceX = (a.X + ((1 + g) * b.X - a.X) * u + ((1 + h) * d.X - a.X) * v) / divisor;
                var sourceY = (a.Y + ((1 + g) * b.Y - a.Y) * u + ((1 + h) * d.Y - a.Y) * v) / divisor;
                Copy((int)Math.Round(sourceX), (int)Math.Round(sourceY), pixels, (y * box.Width + x) * 3);
            }
        return (new(box.Width, box.Height, pixels), corners);

        void Select(int corner, int value, int x, int y)
        {
            if (value >= best[corner]) return;
            best[corner] = value;
            measured[corner] = new(x, y);
        }

        static int Cross(ReceiptPoint first, ReceiptPoint second) => first.X * second.Y - first.Y * second.X;
    }

    internal ReceiptRaster Rotate(int turns)
    {
        var w = turns == 2 ? Width : Height;
        var h = turns == 2 ? Height : Width;
        var rotated = new byte[rgb.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (sourceX, sourceY) = turns switch
                {
                    1 => (y, Height - 1 - x), 2 => (Width - 1 - x, Height - 1 - y), _ => (Width - 1 - y, x)
                };
                Copy(sourceX, sourceY, rotated, (y * w + x) * 3);
            }
        return new(w, h, rotated);
    }

    private void Copy(int x, int y, byte[] output, int offset)
    {
        var index = (Math.Clamp(y, 0, Height - 1) * Width + Math.Clamp(x, 0, Width - 1)) * 3;
        rgb.AsSpan(index, 3).CopyTo(output.AsSpan(offset, 3));
    }
}
