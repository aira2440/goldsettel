using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace GoldSettle.Ocr.Segmentation;

/// <summary>Axis-aligned pixel region in a parent raster (x,y top-left; positive w,h). Serializes as {x,y,w,h}.</summary>
public sealed record RegionBox(int X, int Y, int W, int H)
{
    [JsonIgnore]
    public int Right => X + W;

    [JsonIgnore]
    public int Bottom => Y + H;

    [JsonIgnore]
    public int Area => W * H;

    public bool Overlaps(RegionBox other) =>
        X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
}

/// <summary>
/// Bounded RGB raster consumed by the segmentation stage. PPM (P6) is a simple deterministic
/// synthetic/internal exchange format; rasterization of JPEG/PNG/WebP/PDF belongs to other cards.
/// </summary>
public sealed class RasterImage
{
    public const int MaxDimension = 2400;
    public const int PaperLumaThreshold = 170;

    private readonly byte[] _rgb;

    private RasterImage(int width, int height, byte[] rgb)
    {
        Width = width;
        Height = height;
        _rgb = rgb;
    }

    public int Width { get; }
    public int Height { get; }

    public static RasterImage ParsePpm(byte[] ppm)
    {
        ArgumentNullException.ThrowIfNull(ppm);
        var offset = 0;
        var magic = Token();
        if (magic != "P6" ||
            !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var width) ||
            !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var height) ||
            width is < 1 or > MaxDimension || height is < 1 or > MaxDimension ||
            Token() != "255" || offset >= ppm.Length || !char.IsWhiteSpace((char)ppm[offset]))
        {
            throw new InvalidDataException("Invalid PPM raster.");
        }

        offset++;
        var expected = checked(width * height * 3);
        if (ppm.Length - offset != expected)
        {
            throw new InvalidDataException("Invalid PPM raster length.");
        }

        var rgb = new byte[expected];
        Buffer.BlockCopy(ppm, offset, rgb, 0, expected);
        return new RasterImage(width, height, rgb);

        string Token()
        {
            while (offset < ppm.Length && char.IsWhiteSpace((char)ppm[offset]))
            {
                offset++;
            }

            while (offset < ppm.Length && ppm[offset] == '#')
            {
                while (offset < ppm.Length && ppm[offset] != '\n')
                {
                    offset++;
                }

                while (offset < ppm.Length && char.IsWhiteSpace((char)ppm[offset]))
                {
                    offset++;
                }
            }

            var start = offset;
            while (offset < ppm.Length && !char.IsWhiteSpace((char)ppm[offset]) && offset - start < 20)
            {
                offset++;
            }

            return Encoding.ASCII.GetString(ppm, start, offset - start);
        }
    }

    public bool IsPaper(int x, int y)
    {
        var i = (y * Width + x) * 3;
        var luma = (_rgb[i] * 30 + _rgb[i + 1] * 59 + _rgb[i + 2] * 11) / 100;
        return luma >= PaperLumaThreshold;
    }

    public RasterImage Crop(RegionBox box)
    {
        if (box.X < 0 || box.Y < 0 || box.W < 1 || box.H < 1 || box.Right > Width || box.Bottom > Height)
        {
            throw new ArgumentOutOfRangeException(nameof(box));
        }

        var pixels = new byte[checked(box.W * box.H * 3)];
        for (var y = 0; y < box.H; y++)
        {
            var source = ((box.Y + y) * Width + box.X) * 3;
            Buffer.BlockCopy(_rgb, source, pixels, y * box.W * 3, box.W * 3);
        }

        return new RasterImage(box.W, box.H, pixels);
    }

    public byte[] EncodePpm()
    {
        var header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"P6\n{Width} {Height}\n255\n"));
        var output = new byte[header.Length + _rgb.Length];
        Buffer.BlockCopy(header, 0, output, 0, header.Length);
        Buffer.BlockCopy(_rgb, 0, output, header.Length, _rgb.Length);
        return output;
    }
}

public static class RegionDigest
{
    /// <summary>Deterministic content digest of a region crop in the contract shape <c>sha256:&lt;64 lower hex&gt;</c>.</summary>
    public static string Compute(RasterImage crop)
    {
        ArgumentNullException.ThrowIfNull(crop);
        var hash = SHA256.HashData(crop.EncodePpm());
        return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant();
    }
}
