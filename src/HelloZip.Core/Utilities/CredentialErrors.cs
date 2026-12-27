namespace HelloZip.Core.Utilities;

/// <summary>
/// Single classification of engine failures that mean "the supplied password was missing or
/// wrong". Shared by the CLI exit-code mapping and the GUI password retry prompts so a
/// non-credential failure (disk full, access denied destination, corrupt data, ...) on an
/// encrypted archive is never misreported as a wrong password.
/// </summary>
public static class CredentialErrors
{
    public static bool IsPasswordFailure(HelloZipException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.Category is HelloZipErrorCategory.Credential or HelloZipErrorCategory.Cancelled)
            return true;
        return IsPasswordFailure(exception.HResultCode, exception.Message);
    }

    /// <summary>
    /// True for a wrong/missing password, additionally treating the generic 7-Zip data error
    /// (0x80070570) as a credential failure when the archive actually contains encrypted data.
    /// </summary>
    public static bool IsCredentialFailure(HelloZipException exception, bool archiveHasEncryptedItems)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.Category is HelloZipErrorCategory.Credential or HelloZipErrorCategory.Cancelled)
            return true;
        return IsCredentialFailure(exception.HResultCode, exception.Message, archiveHasEncryptedItems);
    }

    public static bool IsPasswordFailure(int hresult, string? message)
    {
        if (hresult == ErrorSemantics.HResultCredentialFailure)
            return true;
        // E_ABORT is used when a required password callback is missing or cancelled; the CLI has
        // no interactive cancel path, so a bare abort is treated as a credential failure.
        if (hresult == ErrorSemantics.HResultCancelled)
            return true;
        if (hresult != ErrorSemantics.HResultAccessDenied)
            return false;
        // Older native builds reported password failures as E_ACCESSDENIED; keep the English
        // phrase fallback for compatibility. Ordinary ACL failures stay operation failures.
        return IsPasswordPhrase(message);
    }

    public static bool IsCredentialFailure(int hresult, string? message, bool archiveHasEncryptedItems)
    {
        if (IsPasswordFailure(hresult, message))
            return true;
        // 7-Zip reports a wrong password on data-only encrypted 7z archives as a generic
        // data error (0x80070570) instead of HZ_E_CREDENTIAL_FAILURE. Only apply this
        // interpretation when the opened archive actually has encrypted items or headers.
        return archiveHasEncryptedItems && hresult == ErrorSemantics.HResultFileCorrupt;
    }

    /// <summary>
    /// Compatibility fallback: recognizes the English phrases emitted by older native builds
    /// for password failures that were reported as E_ACCESSDENIED. Non-credential open/path/IO
    /// templates are rejected first, then quoted spans (including paths whose user name contains
    /// an apostrophe, such as C:\Users\O'Brien\wrong password.7z) are stripped so file names
    /// never masquerade as authentication failures. Typed HRESULTs are classified by the
    /// callers before this compatibility fallback is consulted.
    /// </summary>
    public static bool IsPasswordPhrase(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return false;
        // Quoted user paths in these templates may contain any phrase (including "wrong
        // password"); none of them means the supplied password was rejected.
        foreach (var template in NonCredentialTemplates)
        {
            if (message.Contains(template, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        var sanitized = StripQuotedSpans(message);
        foreach (var phrase in new[]
                 {
                     "wrong password",
                     "needs a password",
                     "password was rejected",
                     "has encrypted items",
                     "a password is required",
                     "supplied password",
                     "verifying the archive password",
                 })
        {
            if (sanitized.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly string[] NonCredentialTemplates =
    [
        "Could not safely create destination directory",
        "Could not safely access parent directory",
        "Could not replace destination file",
        "Could not open archive file",
        "Could not resolve archive path",
        "Archive file was not found",
        "Could not open file for hashing",
        "Could not safely access source directory",
        "Could not safely access the",
        "Could not read attributes of the",
        "Could not create destination",
        "Could not open source file",
        "Could not open the destination",
    ];

    /// <summary>
    /// Replaces quoted spans with "''" for the legacy phrase search. A quote closes a span only
    /// when it is followed by the end of the message or by whitespace / common punctuation; an
    /// apostrophe inside a name (O'Brien) is followed by ordinary name characters and stays part
    /// of the span.
    /// </summary>
    private static string StripQuotedSpans(string message)
    {
        if (message.IndexOf('\'') < 0)
            return message;
        var builder = new System.Text.StringBuilder(message.Length);
        var i = 0;
        while (i < message.Length)
        {
            var c = message[i];
            if (c != '\'')
            {
                builder.Append(c);
                i++;
                continue;
            }
            var previous = i == 0 ? '\0' : message[i - 1];
            var startsQuote = i == 0 || char.IsWhiteSpace(previous) ||
                previous is '(' or '[' or '{' or '=' or ':' or ',';
            if (!startsQuote)
            {
                builder.Append(c);
                i++;
                continue;
            }
            var close = -1;
            for (var j = i + 1; j < message.Length; j++)
            {
                if (message[j] != '\'')
                    continue;
                var hasNext = j + 1 < message.Length;
                var next = hasNext ? message[j + 1] : '\0';
                if (!hasNext || char.IsWhiteSpace(next) ||
                    next is ':' or '.' or ',' or ';' or ')' or ']' or '}' or '(' or '[')
                {
                    close = j;
                    break;
                }
            }
            if (close < 0)
            {
                builder.Append(c);
                i++;
                continue;
            }
            builder.Append("''");
            i = close + 1;
        }
        return builder.ToString();
    }
}
