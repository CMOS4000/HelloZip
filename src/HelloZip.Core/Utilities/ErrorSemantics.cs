namespace HelloZip.Core.Utilities;

/// <summary>Coarse error category shared by the engine exception, credential checks and the CLI exit-code mapping.</summary>
public enum HelloZipErrorCategory
{
    Unknown = 0,
    Credential,
    Cancelled,
    AccessDenied,
    NotFound,
    InvalidData,
    IoFailure,
    OutOfMemory,
    Unsupported,
    PolicyLimit,
}

/// <summary>
/// Single table mapping native HRESULT-style codes (see hello_zip_engine.h and the native
/// OperationResultToHResult/OperationResultText table) to categories and short descriptions.
/// English message matching is only a compatibility fallback for E_ACCESSDENIED values that
/// older native builds emitted for password failures.
/// </summary>
public static class ErrorSemantics
{
    public const int HResultCredentialFailure = unchecked((int)0x8007052E); // HZ_E_CREDENTIAL_FAILURE (HRESULT_FROM_WIN32(ERROR_WRONG_PASSWORD))
    public const int HResultCancelled = unchecked((int)0x80004004);         // E_ABORT
    public const int HResultAccessDenied = unchecked((int)0x80070005);      // E_ACCESSDENIED
    public const int HResultOutOfMemory = unchecked((int)0x8007000E);       // E_OUTOFMEMORY
    public const int HResultFileNotFound = unchecked((int)0x80070002);
    public const int HResultPathNotFound = unchecked((int)0x80070003);
    public const int HResultFileCorrupt = unchecked((int)0x80070570);
    public const int HResultBadFormat = unchecked((int)0x8007000B);
    public const int HResultSharingViolation = unchecked((int)0x80070020);
    public const int HResultCantAccessFile = unchecked((int)0x80070780); // HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE)
    public const int HResultExtractPolicyLimit = unchecked((int)0x8004F001); // HZ_E_EXTRACT_POLICY_LIMIT

    public static HelloZipErrorCategory Classify(int hresult, string? message = null)
    {
        switch (hresult)
        {
            case HResultCredentialFailure:
                return HelloZipErrorCategory.Credential;
            case HResultCancelled:
                return HelloZipErrorCategory.Cancelled;
            case HResultAccessDenied:
                return CredentialErrors.IsPasswordPhrase(message)
                    ? HelloZipErrorCategory.Credential
                    : HelloZipErrorCategory.AccessDenied;
            case HResultOutOfMemory:
                return HelloZipErrorCategory.OutOfMemory;
            case HResultFileNotFound:
            case HResultPathNotFound:
                return HelloZipErrorCategory.NotFound;
            case HResultFileCorrupt:
            case HResultBadFormat:
                return HelloZipErrorCategory.InvalidData;
            case HResultSharingViolation:
                return HelloZipErrorCategory.IoFailure;
            case HResultExtractPolicyLimit:
                return HelloZipErrorCategory.PolicyLimit;
            default:
                return HelloZipErrorCategory.Unknown;
        }
    }

    public static string Describe(HelloZipErrorCategory category) => category switch
    {
        HelloZipErrorCategory.Credential => "credential failure (password missing, wrong or cancelled)",
        HelloZipErrorCategory.Cancelled => "cancelled",
        HelloZipErrorCategory.AccessDenied => "access denied",
        HelloZipErrorCategory.NotFound => "not found",
        HelloZipErrorCategory.InvalidData => "invalid or corrupt data",
        HelloZipErrorCategory.IoFailure => "I/O failure",
        HelloZipErrorCategory.OutOfMemory => "out of memory",
        HelloZipErrorCategory.Unsupported => "unsupported",
        HelloZipErrorCategory.PolicyLimit => "extraction safety policy limit",
        _ => "operation failed",
    };
}
