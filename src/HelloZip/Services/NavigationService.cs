namespace HelloZip.Services;

internal enum NavigationAddressKind
{
    Empty,
    Archive,
    Path,
}

internal readonly record struct ParsedNavigationAddress(
    NavigationAddressKind Kind,
    string Text,
    string ArchivePath,
    string Prefix,
    bool ArchivePathMissing)
{
    public static ParsedNavigationAddress Empty() => new(NavigationAddressKind.Empty, string.Empty, string.Empty, string.Empty, false);
    public static ParsedNavigationAddress ForPath(string text) => new(NavigationAddressKind.Path, text, string.Empty, string.Empty, false);
    public static ParsedNavigationAddress ForArchive(string text, string archivePath, string prefix, bool archivePathMissing)
        => new(NavigationAddressKind.Archive, text, archivePath, prefix, archivePathMissing);
}

/// <summary>
/// Navigation history and address parsing for the main window. The back/forward stacks are
/// capped at 64 entries; the recent-address menu keeps at most 24 entries.
/// </summary>
internal sealed class NavigationService
{
    private const int MaxBackForward = 64;
    private const int MaxRecentHistory = 24;

    private readonly List<string> _backStack = [];
    private readonly List<string> _forwardStack = [];
    private readonly List<string> _history = [];
    private bool _suppressPush;

    public IReadOnlyList<string> History => _history;
    public int BackCount => _backStack.Count;
    public int ForwardCount => _forwardStack.Count;

    /// <summary>
    /// Records the target the user is navigating away from. Ignored while a back/forward
    /// navigation is in progress or when the target is empty or unchanged.
    /// </summary>
    public void RecordTarget(string current, string newTarget)
    {
        if (_suppressPush || string.IsNullOrEmpty(newTarget))
            return;
        if (!string.IsNullOrEmpty(current) && !string.Equals(current, newTarget, StringComparison.OrdinalIgnoreCase))
        {
            _backStack.Add(current);
            if (_backStack.Count > MaxBackForward)
                _backStack.RemoveRange(0, _backStack.Count - MaxBackForward);
            _forwardStack.Clear();
        }
    }

    public bool NavigateBack(string current, Action<string> navigate)
    {
        if (_backStack.Count == 0)
            return false;
        var target = Pop(_backStack);
        if (!string.IsNullOrEmpty(current))
            _forwardStack.Add(current);
        _suppressPush = true;
        try
        {
            navigate(target);
        }
        finally
        {
            _suppressPush = false;
        }
        return true;
    }

    public bool NavigateForward(string current, Action<string> navigate)
    {
        if (_forwardStack.Count == 0)
            return false;
        var target = Pop(_forwardStack);
        if (!string.IsNullOrEmpty(current))
            _backStack.Add(current);
        _suppressPush = true;
        try
        {
            navigate(target);
        }
        finally
        {
            _suppressPush = false;
        }
        return true;
    }

    public void ClearBackForward()
    {
        _backStack.Clear();
        _forwardStack.Clear();
    }

    public void PushHistory(string displayPath)
    {
        var targetKey = CanonicalHistoryKey(displayPath);
        _history.RemoveAll(item => string.Equals(CanonicalHistoryKey(item), targetKey, StringComparison.OrdinalIgnoreCase));
        _history.Insert(0, displayPath);
        if (_history.Count > MaxRecentHistory)
            _history.RemoveRange(MaxRecentHistory, _history.Count - MaxRecentHistory);
    }

    /// <summary>
    /// Normalizes archive addresses (e.g. "a.zip", "a.zip :: /", "a.zip :: /pkg") to the
    /// underlying archive path so duplicate entries never accumulate in history dropdowns.
    /// </summary>
    internal static string CanonicalHistoryKey(string? address)
    {
        var parsed = ParseAddress(address);
        if (parsed.Kind == NavigationAddressKind.Archive && !parsed.ArchivePathMissing)
            return parsed.ArchivePath;
        return (address ?? string.Empty).Trim().Trim('"');
    }

    public void ClearHistory() => _history.Clear();

    public void SeedHistory(IEnumerable<string> items)
    {
        foreach (var item in items.Reverse())
        {
            if (!string.IsNullOrWhiteSpace(item))
                PushHistory(item);
        }
    }

    public static string ArchiveAddressForPrefix(string archivePath, string prefix)
        => archivePath + (prefix.Length > 0 ? " :: /" + prefix.TrimEnd('/') : " :: /");

    public static ParsedNavigationAddress ParseAddress(string? raw)
    {
        var text = (raw ?? string.Empty).Trim().Trim('"');
        if (text.Length == 0)
            return ParsedNavigationAddress.Empty();
        var separator = text.LastIndexOf(" :: ", StringComparison.Ordinal);
        if (separator < 0 && text.StartsWith("::", StringComparison.Ordinal) &&
            (text.Length == 2 || char.IsWhiteSpace(text[2]) || text[2] == '/' || text[2] == '\\'))
        {
            // Tolerate a trimmed " :: /" address whose archive path is empty; it must be
            // reported as an error instead of reaching Path.GetFullPath("").
            separator = 0;
        }
        if (separator >= 0)
        {
            var archivePath = separator == 0 ? string.Empty : text[..separator].Trim();
            var remainder = separator == 0 ? text[2..] : text[(separator + 4)..];
            if (archivePath.Length == 0)
                return ParsedNavigationAddress.ForArchive(text, string.Empty, string.Empty, archivePathMissing: true);
            var prefix = remainder.Trim().TrimStart('/', '\\').Replace('\\', '/');
            if (prefix.Length > 0 && !prefix.EndsWith('/'))
                prefix += "/";
            return ParsedNavigationAddress.ForArchive(text, archivePath, prefix, archivePathMissing: false);
        }
        return ParsedNavigationAddress.ForPath(text);
    }

    private static string Pop(List<string> stack)
    {
        var index = stack.Count - 1;
        var value = stack[index];
        stack.RemoveAt(index);
        return value;
    }
}
