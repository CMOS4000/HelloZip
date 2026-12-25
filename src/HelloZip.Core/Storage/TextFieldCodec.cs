using System.Text;

namespace HelloZip.Core.Storage;

/// <summary>Backslash escape rules for PasswordBook and CompressPresets registry values.</summary>
public static class TextFieldCodec
{
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': builder.Append("\\\\"); break;
                case '\t': builder.Append("\\t"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                default: builder.Append(ch); break;
            }
        }
        return builder.ToString();
    }

    public static string Unescape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                var next = value[++i];
                builder.Append(next switch
                {
                    '\\' => '\\',
                    't' => '\t',
                    'n' => '\n',
                    'r' => '\r',
                    _ => next,
                });
            }
            else
            {
                builder.Append(value[i]);
            }
        }
        return builder.ToString();
    }
}
