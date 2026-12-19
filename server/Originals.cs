using System.Security.Cryptography;

sealed record SavedOriginal(string Name, string Digest, string StorageDigest, int Bytes);

sealed class Originals(string directory)
{
    internal const int Limit = 8 * 1024 * 1024;
    private const string KeyName = "originals.key";
    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly object keyGate = new();
    private byte[]? key;

    internal static void CopyKey(string from, string to)
    {
        if (File.Exists(Path.Combine(from, KeyName)))
            WritePrivate(Path.Combine(to, KeyName), new Originals(from).Key(false));
    }

    private byte[] Key(bool create)
    {
        lock (keyGate)
        {
            var path = Path.Combine(directory, KeyName);
            if (!File.Exists(path))
            {
                if (!create || key is not null) throw new IOException("Original vault key is missing.");
                WritePrivate(path, RandomNumberGenerator.GetBytes(32));
            }
            var info = new FileInfo(path);
            if (info.LinkTarget is not null || info.Length != 32 ||
                !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & ~PrivateMode) != 0)
                throw new IOException("Invalid original vault key.");
            var persisted = File.ReadAllBytes(path);
            if (key is not null && !CryptographicOperations.FixedTimeEquals(key, persisted))
                throw new IOException("Original vault key changed.");
            return key ??= persisted;
        }
    }

    internal byte[] Seal(byte[] bytes)
    {
        var encrypted = new byte[28 + bytes.Length];
        RandomNumberGenerator.Fill(encrypted.AsSpan(0, 12));
        using var cipher = new AesGcm(Key(true), 16);
        cipher.Encrypt(encrypted.AsSpan(0, 12), bytes, encrypted.AsSpan(28), encrypted.AsSpan(12, 16));
        return encrypted;
    }

    internal byte[] Open(byte[] bytes)
    {
        if (bytes.Length < 28) throw new InvalidDataException("Invalid sealed original.");
        var plain = new byte[bytes.Length - 28];
        using var cipher = new AesGcm(Key(false), 16);
        cipher.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain);
        return plain;
    }

    internal static string Extension(string? mime) => mime switch
    {
        "application/pdf" => ".pdf", "image/jpeg" => ".jpg", "image/png" => ".png",
        "image/webp" => ".webp", "audio/ogg" => ".ogg", _ => ".bin"
    };

    internal SavedOriginal Store(int id, string extension, byte[] bytes)
    {
        if (bytes.Length is 0 or > Limit || extension is not (".jpg" or ".png" or ".pdf" or ".webp" or ".bin" or ".ogg"))
            throw new PilotException("اندازه یا قالب فایل اصلی معتبر نیست.");
        var digest = Digest(bytes);
        var sealedBytes = Seal(bytes);
        var hash = Digest(sealedBytes);
        var name = $"original-{id}-{hash}{extension}.sealed";
        var path = Path.Combine(directory, name);
        WritePrivate(path, sealedBytes);
        return new(name, digest, hash, bytes.Length);
    }

    internal byte[]? Read(Incoming row)
    {
        if (row.File is not string name || Path.GetFileName(name) != name || name.Contains('\\') || name is "." or "..")
            return null;
        var info = new FileInfo(Path.Combine(directory, name));
        if (!info.Exists || info.LinkTarget is not null || info.Length > Limit + 28) return null;
        var bytes = File.ReadAllBytes(info.FullName);
        if (row.StorageDigest is null)
            return Digest(bytes).Equals(row.Digest, StringComparison.OrdinalIgnoreCase) ? bytes : null;
        if (bytes.Length < 28 || !Digest(bytes).Equals(row.StorageDigest, StringComparison.Ordinal)) return null;
        var plain = Open(bytes);
        return Digest(plain).Equals(row.Digest, StringComparison.OrdinalIgnoreCase) ? plain : null;
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static void WritePrivate(string path, byte[] bytes)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateMode;
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staging, options)) { stream.Write(bytes); stream.Flush(true); }
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }
}
