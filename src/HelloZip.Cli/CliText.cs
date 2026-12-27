using HelloZip.Core;

namespace HelloZip.Cli;

/// <summary>
/// CLI language flag. Shares its state with <see cref="HelloZip.Core.CoreText"/> so messages
/// produced by Core and the isolated Worker follow the same --lang choice.
/// </summary>
internal static class CliText
{
    public static bool IsEnglish
    {
        get => CoreText.IsEnglish;
        set => CoreText.IsEnglish = value;
    }

    public static string L(string zh, string en) => CoreText.L(zh, en);
}
