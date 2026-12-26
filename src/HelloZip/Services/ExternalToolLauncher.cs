using System.Diagnostics;
using System.IO;

namespace HelloZip.Services;

/// <summary>Starts a configured external viewer/editor/diff tool with already-quoted arguments.</summary>
internal static class ExternalToolLauncher
{
    public static void Start(string toolPath, string argumentText)
    {
        if (IsBatchScript(toolPath))
        {
            // CreateProcess cannot execute .bat/.cmd directly; run them through cmd.exe.
            // /d disables AutoRun and /s applies the classic outer-quote stripping rule, so the
            // command line ""script" "arg1" "arg2"" passes the quoted script path plus arguments.
            var arguments = $"/d /s /c \"\"{toolPath}\"{(string.IsNullOrEmpty(argumentText) ? string.Empty : " " + argumentText)}\"";
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return;
        }
        Process.Start(new ProcessStartInfo(toolPath)
        {
            Arguments = argumentText,
            UseShellExecute = false,
        });
    }

    private static bool IsBatchScript(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase);
    }
}
