using System.IO;
using HelloZip.Core;
using HelloZip.Core.Utilities;

namespace HelloZip.Services;

internal enum ArchiveViewMode
{
    FileSystem,
    Archive,
}

/// <summary>One top-level item projected from the open archive entries for the current prefix.</summary>
internal sealed record ArchiveViewEntry(
    string Name,
    string RelativePath,
    bool IsDirectory,
    bool IsArchive,
    uint? ArchiveIndex,
    ulong? Size,
    long ModifiedFileTime,
    ulong PackedSize = 0,
    uint Crc32 = 0,
    bool CrcDefined = false,
    bool IsEncrypted = false,
    uint Attributes = 0);

internal sealed record ArchiveOpenResult(bool Success, bool RestoreAddress);

/// <summary>
/// Immutable per-prefix projection of an archive entry list. Built once per opened archive so
/// switching directories only reads the bucket for the requested prefix instead of rescanning
/// every entry (previously O(N) per navigation). Bucket contents and ordering are identical to
/// the original full-scan projection, including virtual directories and duplicate handling.
/// </summary>
internal sealed class ArchiveEntryIndex
{
    private readonly Dictionary<string, List<ArchiveViewEntry>> _buckets;

    public ArchiveEntryIndex(IReadOnlyList<EntryInfo> entries)
    {
        Source = entries;
        // BMP-only Unicode case folding matches NTFS and native FoldUnicodeCase (keeps Deseret
        // astral surrogate pairs such as U+10400/U+10428 distinct).
        _buckets = new Dictionary<string, List<ArchiveViewEntry>>(BmpCaseFoldComparer.Instance);
        var seenDirectories = new Dictionary<string, Dictionary<string, int>>(BmpCaseFoldComparer.Instance);
        var seenFiles = new Dictionary<string, HashSet<string>>(BmpCaseFoldComparer.Instance);
        foreach (var entry in entries)
        {
            var raw = StripLeadingDotSegments(entry.RelativePath);
            if (raw.Length == 0)
                continue;
            var segments = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                continue;
            var prefix = string.Empty;
            for (var index = 0; index < segments.Length; index++)
            {
                var name = segments[index];
                var direct = index == segments.Length - 1;
                var bucket = GetBucket(prefix);
                if (direct && !entry.IsDirectory)
                {
                    if (GetSeenSet(seenFiles, prefix).Add(name))
                    {
                        bucket.Add(new ArchiveViewEntry(
                            name,
                            entry.RelativePath,
                            IsDirectory: false,
                            IsArchive: ArchiveTypes.IsArchiveFileName(name),
                            entry.Index,
                            entry.Size,
                            entry.MTimeUtcFileTime,
                            entry.PackedSize,
                            entry.Crc32,
                            entry.CrcDefined,
                            entry.IsEncrypted,
                            entry.Attributes));
                    }
                }
                else
                {
                    var dirMap = GetSeenDirMap(seenDirectories, prefix);
                    if (!dirMap.TryGetValue(name, out var existingIndex))
                    {
                        dirMap[name] = bucket.Count;
                        // Only explicit directory entries supply directory mtime/attributes;
                        // implicit placeholder dirs never inherit a child file's metadata.
                        bucket.Add(new ArchiveViewEntry(
                            name,
                            prefix + name,
                            IsDirectory: true,
                            IsArchive: false,
                            ArchiveIndex: null,
                            Size: null,
                            ModifiedFileTime: direct && entry.IsDirectory ? entry.MTimeUtcFileTime : 0,
                            Attributes: direct && entry.IsDirectory ? entry.Attributes : (uint)FileAttributes.Directory));
                    }
                    else if (direct && entry.IsDirectory)
                    {
                        // Explicit directory entry arriving after a child upgrades the placeholder metadata.
                        bucket[existingIndex] = bucket[existingIndex] with
                        {
                            ModifiedFileTime = entry.MTimeUtcFileTime,
                            Attributes = entry.Attributes,
                        };
                    }
                }
                prefix += name + "/";
            }
        }
    }

    public IReadOnlyList<EntryInfo> Source { get; }

    public IReadOnlyList<ArchiveViewEntry> GetVisibleEntries(string? prefix)
    {
        var key = NormalizePrefix(prefix);
        return _buckets.TryGetValue(key, out var bucket) ? bucket : [];
    }

    private List<ArchiveViewEntry> GetBucket(string prefix)
    {
        if (!_buckets.TryGetValue(prefix, out var bucket))
        {
            bucket = [];
            _buckets[prefix] = bucket;
        }
        return bucket;
    }

    internal static string StripLeadingDotSegments(string? raw)
    {
        var text = (raw ?? string.Empty).Replace('\\', '/');
        while (text.StartsWith("./", StringComparison.Ordinal))
            text = text[2..];
        text = text.Trim('/');
        if (text == ".")
            return string.Empty;
        return text;
    }

    private sealed class BmpCaseFoldComparer : IEqualityComparer<string>
    {
        public static readonly BmpCaseFoldComparer Instance = new();

        public bool Equals(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
                return true;
            if (x is null || y is null || x.Length != y.Length)
                return false;
            for (var i = 0; i < x.Length; i++)
            {
                if (FoldBmpChar(x, i) != FoldBmpChar(y, i))
                    return false;
            }
            return true;
        }

        public int GetHashCode(string obj)
        {
            var hash = new HashCode();
            for (var i = 0; i < obj.Length; i++)
                hash.Add(FoldBmpChar(obj, i));
            return hash.ToHashCode();
        }

        private static char FoldBmpChar(string s, int index)
        {
            var c = s[index];
            if (char.IsSurrogate(c))
                return c;
            return char.ToUpperInvariant(c);
        }
    }

    private static Dictionary<string, int> GetSeenDirMap(Dictionary<string, Dictionary<string, int>> map, string prefix)
    {
        if (!map.TryGetValue(prefix, out var set))
        {
            set = new Dictionary<string, int>(BmpCaseFoldComparer.Instance);
            map[prefix] = set;
        }
        return set;
    }

    private static HashSet<string> GetSeenSet(Dictionary<string, HashSet<string>> map, string prefix)
    {
        if (!map.TryGetValue(prefix, out var set))
        {
            set = new HashSet<string>(BmpCaseFoldComparer.Instance);
            map[prefix] = set;
        }
        return set;
    }

    internal static string NormalizePrefix(string? prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return string.Empty;
        var normalized = StripLeadingDotSegments(prefix);
        return normalized.Length == 0 ? string.Empty : normalized + "/";
    }
}

internal sealed class ArchiveOpenCallbacks
{
    public required Action<string, string> ShowError { get; init; }
    public required Func<string, string, string?> PromptPassword { get; init; }
    public required Action<string> RecordNavigationTarget { get; init; }
}

/// <summary>
/// Owns the open archive session, its path/password/prefix/entry cache and the mode switch
/// between file-system browsing and archive browsing. Open failures never replace an already
/// open archive; reset/reopen/fallback transitions live here so they can be tested without WPF.
/// </summary>
internal sealed class ArchiveSessionController
{
    public ArchiveViewMode Mode { get; private set; } = ArchiveViewMode.FileSystem;
    private readonly object _indexLock = new();
    private ArchiveEntryIndex? _entryIndex;

    public IArchiveSession? Archive { get; private set; }
    public string ArchivePath { get; private set; } = string.Empty;
    public string ArchivePassword { get; set; } = string.Empty;
    /// <summary>User-selected ZIP file name code page of the committed session (0 = automatic).</summary>
    public uint ArchiveCodePage { get; private set; }
    public string ArchivePrefix { get; set; } = string.Empty;
    public IReadOnlyList<EntryInfo> ArchiveEntries { get; private set; } = [];

    /// <summary>Number of times the per-prefix entry index was built (lazily, at most once per opened entry list).</summary>
    internal int EntryIndexBuildCount { get; private set; }

    /// <summary>True when the currently open archive contains encrypted data or headers.</summary>
    public bool NeedsPassword => ArchiveEntries.Any(entry => entry.IsEncrypted) || (Archive?.HeadersEncrypted == true);

    public bool CanMutateOpenArchive
    {
        get
        {
            if (Mode != ArchiveViewMode.Archive || Archive is null)
                return false;
            // SFX containers (.exe / .sfx wrapping an embedded 7z) are reported as format "7z" by
            // the engine, but the engine's append/delete/rename rewrite would emit a plain 7z and
            // strip the SFX stub. Treat them as read-only so drag-append, delete and rename all
            // refuse through this single guard. Trim trailing dots/spaces so Win32-normalized SFX
            // names (for example "setup.exe.") are recognised as well.
            var extension = Path.GetExtension(ArchivePath.TrimEnd('.', ' '));
            if (string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".sfx", StringComparison.OrdinalIgnoreCase))
                return false;
            var fmt = Archive.FormatName;
            return string.Equals(fmt, "7z", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fmt, "zip", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Releases the live archive and clears every field that describes it, returning to a
    /// consistent file-system state. Used before navigation and before reopening after a
    /// destructive archive edit so a failed reopen can never leave Archive mode without an archive.
    /// </summary>
    public void Reset()
    {
        Archive?.Dispose();
        Archive = null;
        ArchivePath = string.Empty;
        ArchivePassword = string.Empty;
        ArchiveCodePage = 0;
        ArchivePrefix = string.Empty;
        ArchiveEntries = [];
        lock (_indexLock) _entryIndex = null;
        Mode = ArchiveViewMode.FileSystem;
    }

    /// <summary>
    /// Releases the browsing handle for a rewrite while keeping the archive mode, path and
    /// cached entries so the caller can reopen or fall back afterwards.
    /// </summary>
    public void ReleaseLiveArchiveForRewrite()
    {
        Archive?.Dispose();
        Archive = null;
    }

    public string GetParentPrefix()
    {
        if (ArchivePrefix.Length == 0)
            return string.Empty;
        var trimmed = ArchivePrefix.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash < 0 ? string.Empty : trimmed[..(slash + 1)];
    }

    public string EnterDirectoryPrefix(string directoryName)
        => ArchivePrefix + directoryName + "/";

    /// <summary>Builds a folder prefix from a clicked row's own archive-relative path.</summary>
    public static string DirectoryPrefixForRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return string.Empty;
        var normalized = relativePath.Replace('\\', '/').Trim('/');
        return normalized.Length == 0 ? string.Empty : normalized + "/";
    }

    /// <summary>
    /// Keeps the previous subdirectory prefix across an F5 reopen when the same archive still
    /// contains that directory; otherwise falls back to the archive root.
    /// </summary>
    public static string NormalizePreservedPrefix(IReadOnlyList<EntryInfo> entries, string previousPrefix)
    {
        var trimmedPrefix = previousPrefix.Replace('\\', '/').Trim('/');
        if (trimmedPrefix.Length == 0)
            return string.Empty;
        // ArchivePrefix is stored with a trailing '/'; entry paths are normalized without one.
        // Compare on the trimmed form and rebuild the single-slash prefix, otherwise the old
        // "prefix + /" check produced "sub//" and never matched.
        var prefixSlash = trimmedPrefix + "/";
        var stillExists = entries.Any(entry =>
        {
            var norm = entry.RelativePath.Replace('\\', '/').Trim('/');
            return string.Equals(norm, trimmedPrefix, StringComparison.OrdinalIgnoreCase) ||
                   norm.StartsWith(prefixSlash, StringComparison.OrdinalIgnoreCase);
        });
        return stillExists ? prefixSlash : string.Empty;
    }

    /// <summary>
    /// True when <paramref name="prefix"/> names a folder that actually exists in the archive:
    /// either an explicit directory entry or a parent segment of at least one child entry. The
    /// archive root (empty prefix) always exists. Used by address-bar navigation so a missing
    /// sub-path is reported as an error instead of showing a convincing but fake empty folder.
    /// </summary>
    public static bool ArchivePrefixExists(IReadOnlyList<EntryInfo> entries, string prefix)
    {
        var normalized = ArchiveEntryIndex.NormalizePrefix(prefix);
        if (normalized.Length == 0)
            return true;
        var withoutSlash = normalized.TrimEnd('/');
        return entries.Any(entry =>
        {
            var norm = entry.RelativePath.Replace('\\', '/').Trim('/');
            // An explicit entry with exactly this path only makes a folder when the entry itself
            // is a directory. A file such as "dir/file.txt" must not make the address
            // "dir/file.txt/" look like an existing folder (only real child paths do that).
            if (string.Equals(norm, withoutSlash, StringComparison.OrdinalIgnoreCase))
                return entry.IsDirectory;
            return norm.StartsWith(normalized, StringComparison.OrdinalIgnoreCase);
        });
    }

    public ArchiveOpenResult OpenArchive(
        IArchiveEngine? engine,
        string? path,
        string? initialPassword,
        bool promptOnFailure,
        bool preservePrefix,
        ArchiveOpenCallbacks callbacks,
        uint codePage = 0,
        string? formatName = null)
    {
        if (engine is null)
        {
            callbacks.ShowError(
                LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"),
                LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            return new ArchiveOpenResult(false, false);
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            callbacks.ShowError(
                LocalizationService.T("Msg.ArchivePathEmpty", "压缩包路径为空。"),
                LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            return new ArchiveOpenResult(false, true);
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception)
        {
            callbacks.ShowError(
                LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message),
                LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            return new ArchiveOpenResult(false, true);
        }
        var password = initialPassword;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            // The opened session is disposed in finally unless ownership is transferred to Archive;
            // otherwise a failing GetEntries() on a damaged archive would leak worker handles (HZ-26).
            IArchiveSession? opened = null;
            try
            {
                opened = engine.OpenArchive(
                    fullPath, string.IsNullOrEmpty(password) ? null : () => password, codePage, formatName);
                var entries = opened.GetEntries();
                var sameArchive = !string.IsNullOrEmpty(ArchivePath) && PathSafety.IsSamePath(ArchivePath, fullPath);
                var nextPrefix = (preservePrefix && sameArchive)
                    ? NormalizePreservedPrefix(entries, ArchivePrefix)
                    : string.Empty;
                callbacks.RecordNavigationTarget(
                    nextPrefix.Length > 0
                        ? NavigationService.ArchiveAddressForPrefix(fullPath, nextPrefix)
                        : fullPath + " :: /");
                var old = Archive;
                Archive = opened;
                opened = null;
                ArchiveEntries = entries;
                ArchivePath = fullPath;
                ArchivePassword = password ?? string.Empty;
                ArchiveCodePage = codePage;
                ArchivePrefix = nextPrefix;
                Mode = ArchiveViewMode.Archive;
                old?.Dispose();
                return new ArchiveOpenResult(true, false);
            }
            catch (HelloZipException exception)
            {
                // Only a genuine credential failure re-prompts for a password; any other error
                // (corrupt data, denied access, disk problem) is shown once and stops the retry.
                var passwordMentioned = CredentialErrors.IsPasswordFailure(exception);
                if (!promptOnFailure || attempt >= 2 || !passwordMentioned)
                {
                    callbacks.ShowError(exception.Message, LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
                    break;
                }
                var entered = callbacks.PromptPassword(
                    passwordMentioned
                        ? LocalizationService.T("Common.EnterPasswordTitle", "输入密码")
                        : LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                    passwordMentioned
                        ? LocalizationService.F("Msg.ArchiveNeedsPassword", "压缩包“{0}”需要密码：", Path.GetFileName(fullPath))
                        : LocalizationService.F("Msg.ArchiveRetryPassword", "无法打开“{0}”。请重试密码：", Path.GetFileName(fullPath)));
                if (entered is null)
                    break;
                password = entered;
            }
            catch (Exception exception)
            {
                callbacks.ShowError(
                    LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message),
                    LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
                break;
            }
            finally
            {
                opened?.Dispose();
            }
        }
        return new ArchiveOpenResult(false, true);
    }

    /// <summary>
    /// Chooses the password passed to the reopen after a delete/rename/append mutation. A newly
    /// prompted password is only carried over when the mutation succeeded (the engine then
    /// verified it, and the successful reopen caches it). After a failure the untrusted input is
    /// never written back: the reopen uses null to clear the cache, unless a password that was
    /// already cached before the mutation is known and the failure was not a credential failure.
    /// Passing null makes a data-only encrypted archive reopen without a password (so the next
    /// mutation prompts again) and makes a header-encrypted archive report that it needs a
    /// password instead of silently caching a wrong value.
    /// </summary>
    public static string? SelectPasswordForReopenAfterMutation(
        bool succeeded,
        string? attemptedPassword,
        string? previouslyCachedPassword,
        bool credentialFailure)
    {
        if (succeeded)
            return attemptedPassword;
        if (credentialFailure)
            return null;
        return string.IsNullOrEmpty(previouslyCachedPassword) ? null : previouslyCachedPassword;
    }

    /// <summary>
    /// Chooses the file name code page passed to the reopen after a create that may have
    /// rewritten the currently open archive. A successful non-append overwrite produced a new
    /// archive that uses automatic encoding, so the old custom-encoding lock must be cleared.
    /// Failed, cancelled or append operations restore the original archive and keep its code page.
    /// </summary>
    public static uint SelectCodePageForReopenAfterRewrite(
        bool rewriteSucceeded,
        bool appendExisting,
        uint previousCodePage)
        => rewriteSucceeded && !appendExisting ? 0u : previousCodePage;

    /// <summary>
    /// Opens an archive and reads its entry list on a background thread. Password retries and
    /// error callbacks run on the caller's synchronization context (the UI thread in the app);
    /// cancellation (including a stale request whose <paramref name="canCommit"/> returns false)
    /// discards the opened session without touching the current archive state.
    /// </summary>
    public async Task<ArchiveOpenResult> OpenArchiveAsync(
        IArchiveEngine? engine,
        string? path,
        string? initialPassword,
        bool promptOnFailure,
        bool preservePrefix,
        ArchiveOpenCallbacks callbacks,
        CancellationToken cancellationToken = default,
        Func<bool>? canCommit = null,
        uint codePage = 0,
        string? formatName = null)
    {
        if (engine is null)
        {
            callbacks.ShowError(
                LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"),
                LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            return new ArchiveOpenResult(false, false);
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            callbacks.ShowError(
                LocalizationService.T("Msg.ArchivePathEmpty", "压缩包路径为空。"),
                LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            return new ArchiveOpenResult(false, true);
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception)
        {
            callbacks.ShowError(
                LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message),
                LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            return new ArchiveOpenResult(false, true);
        }
        var password = initialPassword;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IArchiveSession? opened = null;
            try
            {
                var attemptPassword = password;
                var openedResult = await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var session = engine.OpenArchive(
                        fullPath, string.IsNullOrEmpty(attemptPassword) ? null : () => attemptPassword,
                        codePage, formatName);
                    try
                    {
                        var list = session.GetEntries();
                        cancellationToken.ThrowIfCancellationRequested();
                        return (session, entries: list);
                    }
                    catch
                    {
                        session.Dispose();
                        throw;
                    }
                }, cancellationToken).ConfigureAwait(true);
                opened = openedResult.session;
                var entries = openedResult.entries;
                cancellationToken.ThrowIfCancellationRequested();
                if (canCommit is not null && !canCommit())
                    throw new OperationCanceledException(cancellationToken);
                var sameArchive = !string.IsNullOrEmpty(ArchivePath) && PathSafety.IsSamePath(ArchivePath, fullPath);
                var nextPrefix = (preservePrefix && sameArchive)
                    ? NormalizePreservedPrefix(entries, ArchivePrefix)
                    : string.Empty;
                callbacks.RecordNavigationTarget(
                    nextPrefix.Length > 0
                        ? NavigationService.ArchiveAddressForPrefix(fullPath, nextPrefix)
                        : fullPath + " :: /");
                var old = Archive;
                Archive = opened;
                opened = null;
                ArchiveEntries = entries;
                ArchivePath = fullPath;
                ArchivePassword = password ?? string.Empty;
                ArchiveCodePage = codePage;
                ArchivePrefix = nextPrefix;
                Mode = ArchiveViewMode.Archive;
                old?.Dispose();
                return new ArchiveOpenResult(true, false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (HelloZipException exception)
            {
                // Only a genuine credential failure re-prompts for a password; any other error
                // (corrupt data, denied access, disk problem) is shown once and stops the retry.
                var passwordMentioned = CredentialErrors.IsPasswordFailure(exception);
                if (!promptOnFailure || attempt >= 2 || !passwordMentioned)
                {
                    callbacks.ShowError(exception.Message, LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
                    break;
                }
                var entered = callbacks.PromptPassword(
                    passwordMentioned
                        ? LocalizationService.T("Common.EnterPasswordTitle", "输入密码")
                        : LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                    passwordMentioned
                        ? LocalizationService.F("Msg.ArchiveNeedsPassword", "压缩包“{0}”需要密码：", Path.GetFileName(fullPath))
                        : LocalizationService.F("Msg.ArchiveRetryPassword", "无法打开“{0}”。请重试密码：", Path.GetFileName(fullPath)));
                if (entered is null)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                password = entered;
            }
            catch (Exception exception)
            {
                callbacks.ShowError(
                    LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message),
                    LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
                break;
            }
            finally
            {
                opened?.Dispose();
            }
        }
        return new ArchiveOpenResult(false, true);
    }

    /// <summary>
    /// Projects the cached archive entries into the top-level items of the current prefix.
    /// Uses a lazily built per-prefix index so directory navigation is O(directory entries)
    /// instead of rescanning the whole archive on every step.
    /// </summary>
    public IReadOnlyList<ArchiveViewEntry> GetVisibleEntries()
        => GetVisibleEntries(ArchiveEntries, ArchivePrefix);

    /// <summary>
    /// Projects one captured entry list snapshot for a prefix, reusing the cached index when the
    /// snapshot is the current ArchiveEntries instance (used by the background view refresh).
    /// </summary>
    internal IReadOnlyList<ArchiveViewEntry> GetVisibleEntries(IReadOnlyList<EntryInfo> entries, string? prefix)
        => GetOrBuildEntryIndex(entries).GetVisibleEntries(prefix);

    internal ArchiveEntryIndex GetOrBuildEntryIndex(IReadOnlyList<EntryInfo> entries)
    {
        lock (_indexLock)
        {
            if (_entryIndex is not null && ReferenceEquals(_entryIndex.Source, entries))
                return _entryIndex;
            var built = new ArchiveEntryIndex(entries);
            _entryIndex = built;
            EntryIndexBuildCount++;
            return built;
        }
    }

    /// <summary>
    /// Returns the normalized prefix (e.g. <c>"pkg/"</c>) when the archive root contains exactly
    /// one directory entry and no files; otherwise returns <see cref="string.Empty"/>.
    /// </summary>
    internal static string DetectSingleRootFolderPrefix(IReadOnlyList<EntryInfo> entries)
    {
        var rootItems = ProjectVisibleEntries(entries, string.Empty);
        return rootItems.Count == 1 && rootItems[0].IsDirectory
            ? rootItems[0].Name + "/"
            : string.Empty;
    }

    public static IReadOnlyList<ArchiveViewEntry> ProjectVisibleEntries(
        IReadOnlyList<EntryInfo> entries,
        string prefix)
        => new ArchiveEntryIndex(entries).GetVisibleEntries(prefix);
}
