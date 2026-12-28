using HelloZip.Core.Diagnostics;

namespace HelloZip.Cli;

internal sealed class UsageException : Exception
{
    public UsageException(string message) : base(message) { }
}

internal sealed class CliFailureException : Exception
{
    public CliFailureException(string message) : base(message) { }
}

internal sealed class CliCredentialException : Exception
{
    public CliCredentialException(string message) : base(message) { }
}

internal sealed class CliArguments
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public List<string> Positionals { get; } = [];

    public bool Has(string canonicalName) => _values.ContainsKey(canonicalName);

    public string? Value(string canonicalName) =>
        _values.TryGetValue(canonicalName, out var value) ? value : null;

    /// <summary>
    /// Parses options until the first standalone "--"; after that every token is positional.
    /// Option values are consumed literally (so a value beginning with '-' needs no escape).
    /// Every option may be given at most once: aliases share one canonical name (for example
    /// -o and --output, or -p and --password), so repeating any spelling is a usage error
    /// instead of silently overwriting the earlier value. Tokens after "--" are never options.
    /// </summary>
    public static CliArguments Parse(
        IReadOnlyList<string> tokens,
        IReadOnlyDictionary<string, (string Canonical, bool TakesValue)> specs)
    {
        var result = new CliArguments();
        var endOfOptions = false;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                continue;
            }
            if (endOfOptions || token == "-" || token.Length == 0 || token[0] != '-')
            {
                result.Positionals.Add(token);
                continue;
            }
            if (!specs.TryGetValue(token, out var spec))
            {
                var safeToken = DiagnosticsReport.Redact(token);
                throw new UsageException(CliText.L($"未知选项 '{safeToken}'。", $"Unknown option '{safeToken}'."));
            }
            if (!result._seen.Add(spec.Canonical))
                throw new UsageException(CliText.L(
                    $"选项 '{token}' 重复给出；每个选项最多只能指定一次（短/长别名视为同一选项，重复值不会被静默覆盖）。",
                    $"Option '{token}' was specified more than once; each option may be given at most once (short and long aliases are the same option, and a repeated value is never silently overwritten)."));
            if (spec.TakesValue)
            {
                if (i + 1 >= tokens.Count)
                    throw new UsageException(CliText.L($"选项 '{token}' 缺少参数。", $"Option '{token}' is missing its value."));
                result._values[spec.Canonical] = tokens[++i];
            }
            else
            {
                result._values[spec.Canonical] = "1";
            }
        }
        return result;
    }
}
