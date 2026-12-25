namespace HelloZip.Core;

/// <summary>An engine operation failed. <see cref="HResultCode"/> is the native HRESULT-style status.</summary>
public sealed class HelloZipException : Exception
{
    public HelloZipException(string message, int hresultCode, string? nativeDetail = null)
        : base(Compose(message, hresultCode, nativeDetail))
    {
        HResultCode = hresultCode;
        HResult = hresultCode;
        NativeDetail = nativeDetail;
    }

    public int HResultCode { get; }
    public string? NativeDetail { get; }

    private static string Compose(string message, int hresultCode, string? detail)
    {
        var code = $"0x{unchecked((uint)hresultCode):X8}";
        return string.IsNullOrWhiteSpace(detail)
            ? $"{message} ({code})"
            : $"{message} ({code}): {detail}";
    }
}
