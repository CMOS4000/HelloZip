using HelloZip.Worker;

// Q4 (CA5392): P/Invokes in the worker target kernel32 only; restrict default search to System32.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace HelloZip.Worker;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            string? pipeName = null;
            for (var i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "--pipe") pipeName = args[i + 1];
            }
            var token = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TOKEN") ?? string.Empty;
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_TOKEN", null);
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_PARENT_PID", null);
            HelloZip.Core.CoreText.IsEnglish = string.Equals(
                Environment.GetEnvironmentVariable("HELLOZIP_LANG"), "en", StringComparison.OrdinalIgnoreCase);
            Environment.SetEnvironmentVariable("HELLOZIP_LANG", null);
            if (string.IsNullOrWhiteSpace(pipeName) || token.Length != 64)
            {
                Console.Error.WriteLine("HelloZip.Worker requires a private pipe name and handshake token from the host.");
                return 2;
            }
            ProcessMitigations.TryEnable();
            using var server = new WorkerServer(pipeName, token);
            return await server.RunAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("HelloZip.Worker fatal error: " + exception.Message);
            return 1;
        }
    }
}
