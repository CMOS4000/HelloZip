using System.Text;

namespace HelloZip.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        // A redirected stdin (pipes, files, PowerShell pipelines) carries UTF-8 bytes for
        // --password-stdin; without this the console input code page would corrupt non-ASCII
        // passwords. Interactive console input keeps the system code page.
        if (Console.IsInputRedirected)
            Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        return CliApplication.Run(args);
    }
}
