using System.Globalization;

namespace HelloZip.Core;

/// <summary>
/// Lightweight two-language selector for user-visible Core/Worker messages. The GUI and CLI
/// set <see cref="IsEnglish"/> from their active UI language; the Worker process receives the
/// current language in the hello handshake and through <c>setLanguage</c> requests.
/// </summary>
public static class CoreText
{
    private static volatile bool s_isEnglish;

    public static bool IsEnglish
    {
        get => s_isEnglish;
        set => s_isEnglish = value;
    }

    public static string L(string zh, string en) => s_isEnglish ? en : zh;

    public static string F(string zhFormat, string enFormat, params object?[] args)
        => string.Format(CultureInfo.InvariantCulture, s_isEnglish ? enFormat : zhFormat, args);
}
