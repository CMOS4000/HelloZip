namespace HelloZip.Core;

public sealed record FormatInfo(
    uint Index,
    string Name,
    string Extension,
    bool CanUpdate,
    uint Flags);

public sealed record MethodInfo(
    uint Index,
    string Name,
    bool HasEncoder);

public sealed record EntryInfo(
    uint Index,
    string RelativePath,
    bool IsDirectory,
    bool IsEncrypted,
    uint Attributes,
    uint Crc32,
    bool CrcDefined,
    ulong Size,
    ulong PackedSize,
    long MTimeUtcFileTime);

public sealed record ArchiveProgress(
    ulong Completed,
    ulong Total,
    string? CurrentPath,
    ulong PackedBytes);

public sealed record OverwriteContext(
    string DestinationPath,
    ulong ExistingSize,
    long ExistingTimeUtc,
    ulong NewSize,
    long NewTimeUtc);

public enum OverwriteAction
{
    Cancel = 0,
    Overwrite = 1,
    Skip = 2,
    Rename = 3,
    OverwriteAll = 4,
    SkipAll = 5,
}

public readonly record struct OverwriteDecision(OverwriteAction Action, string? RenamePath = null);

/// <summary>Managed callbacks used during open/extract/create. Exceptions are converted to cancellation.</summary>
public sealed class ArchiveCallbacks
{
    /// <summary>Returns the password for the current attempt, or null to cancel.</summary>
    public Func<string?>? PasswordProvider { get; init; }

    public Action<ArchiveProgress>? Progress { get; init; }

    public Func<OverwriteContext, OverwriteDecision>? Overwrite { get; init; }

    /// <summary>
    /// Invoked after each regular file has been committed to its final path during extraction
    /// (not during test-only runs). The path is the final absolute destination path; callers can
    /// use it to propagate Zone.Identifier only to files produced by this extraction, even when a
    /// later item fails or the operation is canceled.
    /// </summary>
    public Action<string>? FileCommitted { get; init; }
}

public sealed class ExtractOptions
{
    /// <summary>Null means all archive items.</summary>
    public IReadOnlyList<uint>? Indices { get; init; }
    public bool TestOnly { get; init; }
    public bool StripSingleTopFolder { get; init; }
    public ArchiveControl? Control { get; init; }
    public ArchiveCallbacks? Callbacks { get; init; }
}

public sealed class CreateArchiveOptions
{
    /// <summary>Native key=value options, e.g. "method=ZSTD;level=3" or "overwrite=1" / "append=1".</summary>
    public string? Options { get; init; }
    public string? Password { get; init; }
    public bool EncryptHeaders { get; init; }
    public ArchiveControl? Control { get; init; }
    public Action<ArchiveProgress>? Progress { get; init; }
}
