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

/// <summary>
/// Managed callbacks used during open/extract/create. Exception behavior is per callback:
/// exceptions from <see cref="Progress"/> are ignored (progress is best-effort and never cancels
/// the operation); exceptions from <see cref="PasswordProvider"/> or <see cref="Overwrite"/> are
/// treated as cancellation (password attempt returns null / overwrite decision becomes Cancel).
/// </summary>
public sealed class ArchiveCallbacks
{
    /// <summary>Returns the password for the current attempt, or null to cancel. Throwing also cancels the attempt.</summary>
    public Func<string?>? PasswordProvider { get; init; }

    /// <summary>Best-effort progress notification. Exceptions are swallowed by the host and do not cancel or fail the operation.</summary>
    public Action<ArchiveProgress>? Progress { get; init; }

    /// <summary>Overwrite decision callback. Throwing is treated as <see cref="OverwriteAction.Cancel"/>.</summary>
    public Func<OverwriteContext, OverwriteDecision>? Overwrite { get; init; }

    /// <summary>
    /// Invoked after each regular file has been committed to its final path during extraction
    /// (not during test-only runs). The path is the final absolute destination path; callers can
    /// use it to propagate Zone.Identifier only to files produced by this extraction, even when a
    /// later item fails or the operation is canceled.
    /// This callback runs synchronously while the engine still holds protected handles for the
    /// committed file's parent directories: propagate Zone.Identifier here (with a
    /// <c>ZoneIdPropagator</c>), never in a deferred path-based pass after extraction returns.
    /// Exceptions thrown by this callback are swallowed by the native bridge and do not fail extraction.
    /// </summary>
    public Action<string>? FileCommitted { get; init; }
}

public sealed class ExtractOptions
{
    /// <summary>Null means all archive items.</summary>
    public IReadOnlyList<uint>? Indices { get; init; }
    public bool TestOnly { get; init; }
    public bool StripSingleTopFolder { get; init; }
    /// <summary>
    /// Opt out of the default A3 extraction policy limits (single file, total output,
    /// compression ratio, zero-byte entry count). Disk budget, actual-write hard cap,
    /// item limits and Worker memory limits still apply.
    /// </summary>
    public bool AllowLarge { get; init; }
    public ArchiveControl? Control { get; init; }
    public ArchiveCallbacks? Callbacks { get; init; }

    /// <summary>
    /// True (default) keeps <see cref="ArchiveCallbacks.FileCommitted"/> synchronous: the engine
    /// invokes it while the file's parent directories are still pinned, which is required for
    /// Zone.Identifier writes. Callers that only collect paths/counts (and whose zone propagator
    /// is a no-op) can set this to false; the worker then delivers batched notifications before
    /// the extract response and avoids one host round trip per extracted file.
    /// </summary>
    public bool FileCommittedSynchronous { get; init; } = true;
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
