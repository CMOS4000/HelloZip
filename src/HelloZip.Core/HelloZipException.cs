using HelloZip.Core.Utilities;

namespace HelloZip.Core;

/// <summary>An engine operation failed. <see cref="HResultCode"/> is the native HRESULT-style status.</summary>
public sealed class HelloZipException : Exception
{
    public HelloZipException(
        string message, int hresultCode, string? nativeDetail = null,
        HelloZipErrorCategory? category = null)
        : base(Compose(message, hresultCode, nativeDetail))
    {
        HResultCode = hresultCode;
        HResult = hresultCode;
        NativeDetail = nativeDetail;
        var classifyText = string.IsNullOrWhiteSpace(nativeDetail) ? message : message + " " + nativeDetail;
        Category = category ?? ErrorSemantics.Classify(hresultCode, classifyText);
    }

    private HelloZipException(
        string composedMessage, int hresultCode, string? nativeDetail, HelloZipErrorCategory category, bool _)
        : base(composedMessage)
    {
        HResultCode = hresultCode;
        HResult = hresultCode;
        NativeDetail = nativeDetail;
        Category = category;
    }

    /// <summary>
    /// Rehydrates an error reported by the worker process whose message is already composed
    /// (it carries its own "(0x...)" code and optional detail). Avoids wrapping the message a
    /// second time on the host side while preserving the original detail and category.
    /// </summary>
    internal static HelloZipException FromComposed(string composedMessage, int hresultCode, string? nativeDetail)
    {
        var classifyText = string.IsNullOrWhiteSpace(nativeDetail)
            ? composedMessage
            : composedMessage + " " + nativeDetail;
        return new HelloZipException(
            composedMessage, hresultCode, nativeDetail,
            ErrorSemantics.Classify(hresultCode, classifyText), true);
    }

    public int HResultCode { get; }
    public string? NativeDetail { get; }
    public HelloZipErrorCategory Category { get; }

    private static string Compose(string message, int hresultCode, string? detail)
    {
        var code = $"0x{unchecked((uint)hresultCode):X8}";
        return string.IsNullOrWhiteSpace(detail)
            ? $"{message} ({code})"
            : $"{message} ({code}): {detail}";
    }
}
