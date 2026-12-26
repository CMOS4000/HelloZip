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
    long ModifiedFileTime);

internal sealed record ArchiveOpenResult(bool Success, bool RestoreAddress);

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
    public IArchiveSession? Archive { get; private set; }
    public string ArchivePath { get; private set; } = string.Empty;
    public string ArchivePassword { get; set; } = string.Empty;
    public string ArchivePrefix { get; set; } = string.Empty;
    public IReadOnlyList<EntryInfo> ArchiveEntries { get; private set; } = [];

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
        ArchivePrefix = string.Empty;
        ArchiveEntries = [];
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

    public ArchiveOpenResult OpenArchive(
        IArchiveEngine? engine,
        string? path,
        string? initialPassword,
        bool promptOnFailure,
        bool preservePrefix,
        ArchiveOpenCallbacks callbacks)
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
                opened = engine.OpenArchive(fullPath, string.IsNullOrEmpty(password) ? null : () => password);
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
        Func<bool>? canCommit = null)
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
                    var session = engine.OpenArchive(fullPath, string.IsNullOrEmpty(attemptPassword) ? null : () => attemptPassword);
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
    /// Projects the cached archive entries into the top-level items of the current prefix,
    /// deduplicating repeated virtual directories and direct files exactly like the list view.
    /// </summary>
    public IReadOnlyList<ArchiveViewEntry> GetVisibleEntries()
        => ProjectVisibleEntries(ArchiveEntries, ArchivePrefix);

    public static IReadOnlyList<ArchiveViewEntry> ProjectVisibleEntries(
        IReadOnlyList<EntryInfo> entries,
        string prefix)
    {
        var items = new List<ArchiveViewEntry>();
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var raw = entry.RelativePath.Replace('\\', '/').TrimStart('/');
            if (raw.Length == 0)
                continue;
            if (prefix.Length > 0)
            {
                if (!raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                raw = raw[prefix.Length..];
            }
            raw = raw.Trim('/');
            if (raw.Length == 0)
                continue;
            var slash = raw.IndexOf('/');
            var first = slash < 0 ? raw : raw[..slash];
            if (first.Length == 0)
                continue;
            var direct = slash < 0;
            if (direct && !entry.IsDirectory)
            {
                if (!seenFiles.Add(first))
                    continue;
                items.Add(new ArchiveViewEntry(
                    first,
                    entry.RelativePath,
                    IsDirectory: false,
                    IsArchive: ArchiveTypes.IsArchiveFileName(first),
                    entry.Index,
                    entry.Size,
                    entry.MTimeUtcFileTime));
            }
            else if (seenDirectories.Add(first))
            {
                items.Add(new ArchiveViewEntry(
                    first,
                    prefix + first,
                    IsDirectory: true,
                    IsArchive: false,
                    ArchiveIndex: null,
                    Size: null,
                    entry.MTimeUtcFileTime));
            }
        }
        return items;
    }
}
