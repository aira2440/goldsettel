using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace GoldSettle.Ocr.Jobs;

/// <summary>State of the staged input bytes for a durable OCR job.</summary>
public enum JobInputState
{
    Missing,
    Valid,
    Corrupt,
}

/// <summary>Result codes for staging an uploaded input stream (mapped to Host HTTP statuses).</summary>
public enum JobInputWriteStatus
{
    Stored,
    AlreadyStored,
    Conflict,
    TooLarge,
    InvalidSize,
    InvalidDigest,
    InvalidMime,
    InvalidBody,
    StorageError,
}

/// <summary>Outcome of attempting to stage one job input. Never carries raw bytes, digests or values.</summary>
public sealed record JobInputWriteResult(JobInputWriteStatus Status);

/// <summary>Counts produced by a startup orphan sweep (metadata only; no paths or values).</summary>
public sealed record JobInputSweepResult(int RemovedTemporaryFiles, int RemovedOrphanInputs, int KeptInputs);

/// <summary>Staging directory configuration is structurally invalid or unsafe (message is structural only).</summary>
public sealed class JobInputStagingConfigurationException : Exception
{
    public JobInputStagingConfigurationException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// OCR-18 protected temporary service-only job input staging. Bytes live only in an explicit validated
/// directory outside any repository, database data directory, backup directory and 30-day OCR artifact
/// location; files are written to a same-directory temporary file, verified (exact byte length, SHA-256
/// against the durable job's <c>originalDigest</c>, sniffed MIME against the registered MIME) and atomically
/// renamed to a read-only/0400 file. Refusals and interrupted uploads delete the temporary file with no
/// partial final state. The directory is restricted to the current service account (Windows ACL protected
/// to the current SID; Unix 0700). Input bytes are never logged, copied to another location, written to the
/// OCR database or exposed to external egress; the GoldSettle sealed original remains the sole authority.
/// Missing or corrupt input is detected fail-closed for the worker claim gate and decoded never.
/// </summary>
public sealed class JobInputStaging
{
    private const int HashBufferSize = 81920;
    private const int SniffPrefixLength = 16;

    private static readonly Regex FinalFileName = new(@"^[0-9a-f]{10,}\.input$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TemporaryFileName = new(@"^\.[0-9a-f]{10,}\.[0-9a-f]{32}\.tmp$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex JobIdPattern = new(@"^job:[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ForbiddenPathSegments = BuildForbiddenPathSegments();

    public string RootDirectory { get; }

    /// <summary>
    /// Creates and secures the staging directory. Throws <see cref="JobInputStagingConfigurationException"/>
    /// for an unsafe/forbidden path or a directory that already contains non-staging entries.
    /// </summary>
    public JobInputStaging(string rootDirectory)
    {
        if (!TryValidateRootDirectory(rootDirectory, out var error))
        {
            throw new JobInputStagingConfigurationException(error ?? "inputStagingDir: invalid staging directory");
        }

        RootDirectory = Path.GetFullPath(rootDirectory.Trim());
        try
        {
            Directory.CreateDirectory(RootDirectory);
            if ((File.GetAttributes(RootDirectory) & FileAttributes.ReparsePoint) != 0)
            {
                throw new JobInputStagingConfigurationException("inputStagingDir: staging directory must not be a reparse point");
            }

            SecureDirectory(RootDirectory);
        }
        catch (JobInputStagingConfigurationException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new JobInputStagingConfigurationException("inputStagingDir: staging directory cannot be created or protected");
        }
    }

    /// <summary>
    /// Structurally validates a candidate staging directory without creating it. Rejects relative/root paths,
    /// paths inside any repository (any ancestor containing <c>.git</c>), PostgreSQL/DB data and backup/artifact
    /// segments, reparse points, non-staging content in an existing directory, and non-file entries. Errors are
    /// static structural messages and never echo configured paths.
    /// </summary>
    public static bool TryValidateRootDirectory(string? path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0)
        {
            error = "inputStagingDir: must be a non-whitespace absolute path";
            return false;
        }

        var trimmed = path.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            error = "inputStagingDir: must be an absolute path";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(trimmed);
        }
        catch (Exception)
        {
            error = "inputStagingDir: invalid path";
            return false;
        }

        var pathRoot = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(pathRoot)
            || string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                pathRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            error = "inputStagingDir: must not be a filesystem root";
            return false;
        }

        if (HasRepositoryAncestor(full))
        {
            error = "inputStagingDir: must be outside any repository";
            return false;
        }

        if (HasForbiddenSegment(full))
        {
            error = "inputStagingDir: must be outside database data, backup and OCR artifact directories";
            return false;
        }

        if (HasPostgresDataAncestor(full))
        {
            error = "inputStagingDir: must be outside the database data directory";
            return false;
        }

        if (File.Exists(full))
        {
            error = "inputStagingDir: path is an existing file";
            return false;
        }

        if (Directory.Exists(full))
        {
            try
            {
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                {
                    error = "inputStagingDir: staging directory must not be a reparse point";
                    return false;
                }

                foreach (var entry in Directory.EnumerateFileSystemEntries(full))
                {
                    if (Directory.Exists(entry))
                    {
                        error = "inputStagingDir: directory must contain only staging files";
                        return false;
                    }

                    var name = Path.GetFileName(entry);
                    if (!IsStagingFileName(name))
                    {
                        error = "inputStagingDir: directory must contain only staging files";
                        return false;
                    }
                }
            }
            catch (Exception)
            {
                error = "inputStagingDir: directory cannot be inspected";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Deterministic opaque path for a job's staged input (lowercase hex of the UTF-8 job id; reversible for
    /// the startup orphan sweep and never derived from or exposing input content bytes/digests).
    /// </summary>
    public string GetInputPath(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !JobIdPattern.IsMatch(jobId))
        {
            throw new ArgumentException("jobId: invalid", nameof(jobId));
        }

        var name = Convert.ToHexStringLower(Encoding.UTF8.GetBytes(jobId)) + ".input";
        return Path.Combine(RootDirectory, name);
    }

    /// <summary>
    /// Verifies the staged bytes for <paramref name="job"/>: regular non-reparse file, exact byte length,
    /// SHA-256 equal to <c>originalDigest</c>, and sniffed MIME equal to the registered MIME. Any missing or
    /// unreadable/mismatched input fails closed as Missing/Corrupt and never returns bytes.
    /// </summary>
    public async Task<JobInputState> ValidateAsync(OcrJob job, CancellationToken cancellationToken = default)
    {
        if (job is null)
        {
            throw new ArgumentNullException(nameof(job));
        }

        var path = GetInputPath(job.JobId);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return JobInputState.Missing;
            }

            if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                return JobInputState.Corrupt;
            }

            if (info.Length != job.ByteLength || info.Length < 1)
            {
                return JobInputState.Corrupt;
            }

            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                HashBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[HashBufferSize];
            var head = new byte[SniffPrefixLength];
            var headLength = 0;
            long total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                total += read;
                if (total > job.ByteLength)
                {
                    return JobInputState.Corrupt;
                }

                if (headLength < SniffPrefixLength)
                {
                    var take = Math.Min(SniffPrefixLength - headLength, read);
                    Buffer.BlockCopy(buffer, 0, head, headLength, take);
                    headLength += take;
                }

                hash.AppendData(buffer, 0, read);
            }

            if (total != job.ByteLength)
            {
                return JobInputState.Corrupt;
            }

            var digest = "sha256:" + Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(digest, job.OriginalDigest, StringComparison.Ordinal))
            {
                return JobInputState.Corrupt;
            }

            if (!string.Equals(SniffMime(head.AsSpan(0, headLength)), job.Mime, StringComparison.Ordinal))
            {
                return JobInputState.Corrupt;
            }

            return JobInputState.Valid;
        }
        catch (FileNotFoundException)
        {
            return JobInputState.Missing;
        }
        catch (DirectoryNotFoundException)
        {
            return JobInputState.Missing;
        }
        catch (Exception)
        {
            return JobInputState.Corrupt;
        }
    }

    /// <summary>
    /// Streams the raw request body into a temporary file in the staging directory, then verifies exact byte
    /// length, SHA-256 and sniffed MIME against the durable job. Only verified bytes are made read-only and
    /// atomically renamed to the final path. Refusals and cancellation delete the temporary file; an existing
    /// valid final file is never modified (same-bytes replay returns AlreadyStored); an existing corrupt final
    /// file fails closed as Conflict and is left untouched.
    /// </summary>
    public async Task<JobInputWriteResult> StoreAsync(
        OcrJob job,
        Stream body,
        long declaredContentLength,
        long maxInputBytes,
        CancellationToken cancellationToken = default)
    {
        if (job is null)
        {
            throw new ArgumentNullException(nameof(job));
        }

        if (body is null)
        {
            throw new ArgumentNullException(nameof(body));
        }

        if (maxInputBytes < 1 || job.ByteLength < 1 || job.ByteLength > maxInputBytes || declaredContentLength > maxInputBytes)
        {
            return new JobInputWriteResult(JobInputWriteStatus.TooLarge);
        }

        if (declaredContentLength != job.ByteLength)
        {
            return new JobInputWriteResult(JobInputWriteStatus.InvalidSize);
        }

        var finalPath = GetInputPath(job.JobId);
        var existingState = await ValidateAsync(job, cancellationToken).ConfigureAwait(false);
        if (existingState == JobInputState.Corrupt)
        {
            return new JobInputWriteResult(JobInputWriteStatus.Conflict);
        }

        string? tempPath = null;
        FileStream? tempStream = null;
        try
        {
            (tempPath, tempStream) = CreateTemporaryFile(job.JobId);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[HashBufferSize];
            var head = new byte[SniffPrefixLength];
            var headLength = 0;
            long total = 0;
            var invalidBody = false;
            while (true)
            {
                int read;
                try
                {
                    read = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    invalidBody = true;
                    break;
                }

                if (read <= 0)
                {
                    break;
                }

                if (total + read > maxInputBytes)
                {
                    return new JobInputWriteResult(JobInputWriteStatus.TooLarge);
                }

                if (total + read > job.ByteLength)
                {
                    return new JobInputWriteResult(JobInputWriteStatus.InvalidSize);
                }

                if (headLength < SniffPrefixLength)
                {
                    var take = Math.Min(SniffPrefixLength - headLength, read);
                    Buffer.BlockCopy(buffer, 0, head, headLength, take);
                    headLength += take;
                }

                await tempStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                total += read;
            }

            if (invalidBody)
            {
                return new JobInputWriteResult(JobInputWriteStatus.InvalidBody);
            }

            await tempStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            await tempStream.DisposeAsync().ConfigureAwait(false);
            tempStream = null;

            if (total != job.ByteLength)
            {
                return new JobInputWriteResult(JobInputWriteStatus.InvalidSize);
            }

            var digest = "sha256:" + Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(digest, job.OriginalDigest, StringComparison.Ordinal))
            {
                return new JobInputWriteResult(JobInputWriteStatus.InvalidDigest);
            }

            if (!string.Equals(SniffMime(head.AsSpan(0, headLength)), job.Mime, StringComparison.Ordinal))
            {
                return new JobInputWriteResult(JobInputWriteStatus.InvalidMime);
            }

            if (File.Exists(finalPath))
            {
                var raced = await ValidateAsync(job, cancellationToken).ConfigureAwait(false);
                return new JobInputWriteResult(
                    raced == JobInputState.Valid ? JobInputWriteStatus.AlreadyStored : JobInputWriteStatus.Conflict);
            }

            MakeImmutable(tempPath);
            try
            {
                File.Move(tempPath, finalPath, overwrite: false);
                tempPath = null;
            }
            catch (IOException)
            {
                if (File.Exists(finalPath))
                {
                    var raced = await ValidateAsync(job, cancellationToken).ConfigureAwait(false);
                    return new JobInputWriteResult(
                        raced == JobInputState.Valid ? JobInputWriteStatus.AlreadyStored : JobInputWriteStatus.Conflict);
                }

                return new JobInputWriteResult(JobInputWriteStatus.StorageError);
            }
            catch (UnauthorizedAccessException)
            {
                return new JobInputWriteResult(JobInputWriteStatus.StorageError);
            }

            try
            {
                MakeImmutable(finalPath);
            }
            catch (Exception)
            {
                TryDeletePath(finalPath);
                return new JobInputWriteResult(JobInputWriteStatus.StorageError);
            }

            return new JobInputWriteResult(JobInputWriteStatus.Stored);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new JobInputWriteResult(JobInputWriteStatus.StorageError);
        }
        finally
        {
            if (tempStream is not null)
            {
                try
                {
                    await tempStream.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            if (tempPath is not null && File.Exists(tempPath))
            {
                TryDeletePath(tempPath);
            }
        }
    }

    /// <summary>Best-effort deletion of a held input file (clears read-only/0400 first); returns true if removed.</summary>
    public bool TryDeleteInput(string jobId)
    {
        try
        {
            var path = GetInputPath(jobId);
            if (!File.Exists(path))
            {
                return false;
            }

            TryDeletePath(path);
            return !File.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Startup orphan sweep: removes abandoned temporary upload files and input files whose durable job row is
    /// missing or terminal (succeeded/failed). Files for queued/running jobs are kept. If the store cannot be
    /// queried the exception propagates before further deletion (caller fails closed and leaves files intact).
    /// </summary>
    public async Task<JobInputSweepResult> SweepOrphansAsync(JobStore store, CancellationToken cancellationToken = default)
    {
        if (store is null)
        {
            throw new ArgumentNullException(nameof(store));
        }

        var removedTemp = 0;
        var removedOrphans = 0;
        var kept = 0;
        var paths = Directory.EnumerateFiles(RootDirectory, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (TemporaryFileName.IsMatch(name))
            {
                if (TryDeletePath(path))
                {
                    removedTemp++;
                }

                continue;
            }

            if (!FinalFileName.IsMatch(name) || !TryDecodeJobId(name, out var jobId))
            {
                continue;
            }

            var job = await store.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job is null || job.State is JobState.Succeeded or JobState.Failed)
            {
                if (TryDeletePath(path))
                {
                    removedOrphans++;
                }
            }
            else
            {
                kept++;
            }
        }

        return new JobInputSweepResult(removedTemp, removedOrphans, kept);
    }

    /// <summary>
    /// MIME sniffing for the four frozen contract input types using magic bytes only (never trusts the
    /// declared header). Returns null for unknown bytes.
    /// </summary>
    public static string? SniffMime(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (head.Length >= 8
            && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47
            && head[4] == 0x0D && head[5] == 0x0A && head[6] == 0x1A && head[7] == 0x0A)
        {
            return "image/png";
        }

        if (head.Length >= 12
            && head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'F'
            && head[8] == (byte)'W' && head[9] == (byte)'E' && head[10] == (byte)'B' && head[11] == (byte)'P')
        {
            return "image/webp";
        }

        if (head.Length >= 5
            && head[0] == (byte)'%' && head[1] == (byte)'P' && head[2] == (byte)'D' && head[3] == (byte)'F' && head[4] == (byte)'-')
        {
            return "application/pdf";
        }

        return null;
    }

    private (string Path, FileStream Stream) CreateTemporaryFile(string jobId)
    {
        var hex = Convert.ToHexStringLower(Encoding.UTF8.GetBytes(jobId));
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var random = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var path = Path.Combine(RootDirectory, $".{hex}.{random}.tmp");
            try
            {
                var stream = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    HashBufferSize,
                    FileOptions.Asynchronous | FileOptions.WriteThrough);
                return (path, stream);
            }
            catch (IOException)
            {
                // Name collision: choose another random temporary name, never overwrite an existing file.
            }
        }

        throw new IOException("Unable to allocate a staging temporary file.");
    }

    private static HashSet<string> BuildForbiddenPathSegments() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            "backup",
            "backups",
            "pgbackup",
            "pgdata",
            "postgres-data",
            "pgsql",
            "ocr-artifacts",
            "ocr-retention",
            string.Concat("pilot", "-data"),
            string.Concat("pilot", "-data", "-pg"),
            string.Concat("goldsettle_stage", "_", "local"),
        };

    private static bool IsStagingFileName(string name) => FinalFileName.IsMatch(name) || TemporaryFileName.IsMatch(name);

    private static bool TryDecodeJobId(string fileName, out string jobId)
    {
        jobId = string.Empty;
        if (!fileName.EndsWith(".input", StringComparison.Ordinal))
        {
            return false;
        }

        var hex = fileName[..^".input".Length];
        if (hex.Length < 10 || (hex.Length % 2) != 0)
        {
            return false;
        }

        try
        {
            var bytes = Convert.FromHexString(hex);
            var decoded = new UTF8Encoding(false, true).GetString(bytes);
            if (!JobIdPattern.IsMatch(decoded))
            {
                return false;
            }

            var roundTrip = Convert.ToHexStringLower(Encoding.UTF8.GetBytes(decoded));
            if (!string.Equals(roundTrip, hex, StringComparison.Ordinal))
            {
                return false;
            }

            jobId = decoded;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HasRepositoryAncestor(string fullPath)
    {
        var cursor = fullPath;
        while (!string.IsNullOrEmpty(cursor))
        {
            var marker = Path.Combine(cursor, ".git");
            if (Directory.Exists(marker) || File.Exists(marker))
            {
                return true;
            }

            var parent = Path.GetDirectoryName(cursor);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            cursor = parent;
        }

        return false;
    }

    private static bool HasForbiddenSegment(string fullPath)
    {
        foreach (var segment in fullPath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (ForbiddenPathSegments.Contains(segment))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasPostgresDataAncestor(string fullPath)
    {
        var cursor = fullPath;
        while (!string.IsNullOrEmpty(cursor))
        {
            if (Directory.Exists(cursor))
            {
                if (File.Exists(Path.Combine(cursor, "PG_VERSION")))
                {
                    return true;
                }

                if (Directory.Exists(Path.Combine(cursor, "global")) && Directory.Exists(Path.Combine(cursor, "base")))
                {
                    return true;
                }
            }

            var parent = Path.GetDirectoryName(cursor);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            cursor = parent;
        }

        return false;
    }

    private static void SecureDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new DirectoryInfo(path);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var currentUser = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException("Current Windows identity has no user SID.");
            security.AddAccessRule(new FileSystemAccessRule(
                currentUser,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            info.SetAccessControl(security);
            return;
        }

        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void MakeImmutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.ReadOnly);
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead);
    }

    private static bool TryDeletePath(string path)
    {
        try
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (FileNotFoundException)
            {
                return true;
            }

            if (OperatingSystem.IsWindows())
            {
                if ((attributes & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden)) != 0)
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                }
            }
            else
            {
                try
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (Exception)
                {
                }
            }

            File.Delete(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}