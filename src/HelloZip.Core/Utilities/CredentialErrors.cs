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
    /// for password failures that were reported as E_ACCESSDENIED. Quoted paths are stripped so
    /// file names such as "wrong password" never masquerade as authentication failures.
    /// </summary>
    public static bool IsPasswordPhrase(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return false;
        var sanitized = System.Text.RegularExpressions.Regex.Replace(message, @"'[^']*'", "''");
        if (sanitized.Contains("Could not safely create destination directory", StringComparison.OrdinalIgnoreCase) ||
            sanitized.Contains("Could not safely access parent directory", StringComparison.OrdinalIgnoreCase) ||
            sanitized.Contains("Could not replace destination file", StringComparison.OrdinalIgnoreCase))
            return false;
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
}
