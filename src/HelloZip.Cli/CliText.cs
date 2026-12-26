namespace HelloZip.Cli;

/// <summary>
/// CLI output language (U4). Chinese stays the default for backwards compatibility;
/// <c>--lang en</c> selects English for the CLI's own messages and help text.
/// </summary>
internal static class CliText
{
    public static bool IsEnglish { get; set; }

    public static string L(string zh, string en) => IsEnglish ? en : zh;
}
