using System.Text;

namespace HelloZip.Core.Utilities;

/// <summary>Quotes arguments per Windows CommandLineToArgvW rules (handles trailing backslashes and embedded quotes).</summary>
public static class CommandLineHelper
{
    public static string QuoteArgument(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        var backslashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                backslashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(ch);
            }
        }
        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    public static string JoinArguments(params string[] arguments)
        => string.Join(" ", arguments.Select(QuoteArgument));
}
