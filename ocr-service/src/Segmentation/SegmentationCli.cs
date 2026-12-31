using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GoldSettle.Ocr.Segmentation;

internal static class SegmentationCli
{
    private const int MaxRequestBytes = 256 * 1024 * 1024;

    private static readonly JsonSerializerOptions RequestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 16,
    };

    private static readonly JsonSerializerOptions OutputJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static int Run(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] is "--help" or "-h")
            {
                WriteText(0, "Usage: GoldSettle.Ocr.Segmentation --request <path|->\n");
                return 0;
            }

            if (args.Length != 2 || args[0] != "--request" || string.IsNullOrWhiteSpace(args[1]))
            {
                throw new SegmentationValidationException("Expected --request <path|->.");
            }

            var bytes = ReadRequest(args[1]);
            var document = JsonSerializer.Deserialize<SegmentationRequestDocument>(bytes, RequestJsonOptions)
                           ?? throw new SegmentationValidationException("Request body must be a JSON object.");
            var result = BuildResult(document);
            var json = JsonSerializer.SerializeToUtf8Bytes(result, OutputJsonOptions);
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(json);
            stdout.Write(Encoding.UTF8.GetBytes("\n"));
            return 0;
        }
        catch (SegmentationValidationException exception)
        {
            WriteError("validation-failed", exception.Message);
            return 2;
        }
        catch (JsonException)
        {
            WriteError("validation-failed", "Request body is not valid JSON.");
            return 2;
        }
        catch (InvalidDataException)
        {
            WriteError("validation-failed", "A page image is not a valid bounded PPM raster.");
            return 2;
        }
        catch (ArgumentException)
        {
            WriteError("validation-failed", "Request contains an invalid argument.");
            return 2;
        }
        catch (Exception)
        {
            WriteError("internal", "Segmentation failed.");
            return 1;
        }
    }

    private static SegmentationResult BuildResult(SegmentationRequestDocument document)
    {
        if (document.AttachmentId is not int attachmentId || attachmentId < 1)
        {
            throw new SegmentationValidationException("attachmentId must be a positive integer.");
        }

        var parentImageId = document.ParentImageId ?? attachmentId;
        if (parentImageId < 1)
        {
            throw new SegmentationValidationException("parentImageId must be a positive integer.");
        }

        if (document.Pages is null || document.Pages.Count is < 1 or > SegmentationEngine.MaxPages)
        {
            throw new SegmentationValidationException("pages must contain between 1 and 8 page objects.");
        }

        var seenNumbers = new HashSet<int>();
        var pages = new List<(int Number, RasterImage Image)>();
        foreach (var page in document.Pages)
        {
            if (page is null)
            {
                throw new SegmentationValidationException("Each page entry must be a JSON object.");
            }

            if (page.Number is not int number || number < 1)
            {
                throw new SegmentationValidationException("Each page number must be a positive integer.");
            }

            if (!seenNumbers.Add(number))
            {
                throw new SegmentationValidationException("Page numbers must be unique.");
            }

            if (!string.Equals(page.Format, "ppm", StringComparison.Ordinal))
            {
                throw new SegmentationValidationException("Each page format must be 'ppm'.");
            }

            if (string.IsNullOrWhiteSpace(page.DataBase64))
            {
                throw new SegmentationValidationException("Each page dataBase64 must be a non-empty string.");
            }

            byte[] ppm;
            try
            {
                ppm = Convert.FromBase64String(page.DataBase64);
            }
            catch (FormatException)
            {
                throw new SegmentationValidationException("Each page dataBase64 must be valid base64.");
            }

            RasterImage image;
            try
            {
                image = RasterImage.ParsePpm(ppm);
            }
            catch (InvalidDataException)
            {
                throw new SegmentationValidationException("Each page must be a valid bounded P6 PPM raster.");
            }

            pages.Add((number, image));
        }

        return SegmentationEngine.Segment(
            attachmentId,
            parentImageId,
            pages.OrderBy(page => page.Number).ToList());
    }

    private static byte[] ReadRequest(string path)
    {
        if (path == "-")
        {
            using var stdin = Console.OpenStandardInput();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stdin.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > MaxRequestBytes)
                {
                    throw new SegmentationValidationException("Request exceeds the configured size limit.");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new SegmentationValidationException("Request file does not exist.");
            }

            if (info.Length > MaxRequestBytes)
            {
                throw new SegmentationValidationException("Request exceeds the configured size limit.");
            }

            return File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            throw new SegmentationValidationException("Request file could not be read.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new SegmentationValidationException("Request file could not be read.");
        }
    }

    private static void WriteError(string code, string detail)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { error = code, detail });
        using var stderr = Console.OpenStandardError();
        stderr.Write(bytes);
        stderr.Write(Encoding.UTF8.GetBytes("\n"));
    }

    private static void WriteText(int fd, string text)
    {
        var stream = fd == 0 ? Console.OpenStandardOutput() : Console.OpenStandardError();
        using (stream)
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
    }
}
