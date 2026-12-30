using System.IO;
using System.Security.Cryptography;
using System.Text;
using HelloZip.Core.Storage;

namespace HelloZip.Services;

internal enum PortableStorageMode
{
    Portable,
    TempFallback,
    ReadOnlyMemory,
}

internal sealed record PortableStorageResolution(
    IRegistryBackend Backend,
    PortableStorageMode Mode,
    string? FallbackProfilePath,
    string? FallbackDirectory,
    string? Reason);

/// <summary>
/// Resolves storage for a portable package (portable.mode present). A writable program folder
/// keeps the normal portable profile; otherwise the app degrades to a stable temporary profile
/// under %TEMP%, or to an in-memory read-only backend when no writable temporary directory exists.
/// </summary>
internal static class PortableStorageResolver
{
    public const string PortableDataFolderName = "data";
    public const string TempFallbackRootName = "HelloZip";
    public const string TempFallbackFolderName = "PortableFallback";

    public static PortableStorageResolution Resolve(string appBaseDirectory)
        => Resolve(appBaseDirectory, Path.GetTempPath(), ProbeWritableDirectory);

    internal static PortableStorageResolution Resolve(
        string appBaseDirectory,
        string tempRoot,
        Func<string, RegistryWriteResult> probeDirectoryWritable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appBaseDirectory);
        ArgumentNullException.ThrowIfNull(probeDirectoryWritable);

        var baseDir = Path.GetFullPath(appBaseDirectory);
        var portableDataDir = Path.Combine(baseDir, PortableDataFolderName);
        var portableProbe = probeDirectoryWritable(portableDataDir);
        if (portableProbe.Succeeded)
        {
            return new PortableStorageResolution(
                new FileRegistryBackend(Path.Combine(portableDataDir, "profile.json")),
                PortableStorageMode.Portable,
                null,
                null,
                null);
        }

        var reason = portableProbe.ErrorMessage ?? portableProbe.Status.ToString();
        string? fallbackDirectory = null;
        try
        {
            var tempBase = Path.GetFullPath(string.IsNullOrWhiteSpace(tempRoot) ? Path.GetTempPath() : tempRoot);
            fallbackDirectory = Path.Combine(
                tempBase, TempFallbackRootName, TempFallbackFolderName, FallbackFolderName(baseDir));
            var tempProbe = probeDirectoryWritable(fallbackDirectory);
            if (tempProbe.Succeeded)
            {
                var profile = Path.Combine(fallbackDirectory, "profile.json");
                // Seed a brand-new fallback profile from an existing readable portable profile so
                // users keep their preferences without ever writing to the read-only program folder.
                var portableProfile = Path.Combine(portableDataDir, "profile.json");
                if (!File.Exists(profile) && File.Exists(portableProfile))
                {
                    try
                    {
                        Directory.CreateDirectory(fallbackDirectory);
                        File.Copy(portableProfile, profile, overwrite: false);
                        var attrs = File.GetAttributes(profile);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(profile, attrs & ~FileAttributes.ReadOnly);
                    }
                    catch { /* Best effort; fall back to clean defaults if unreadable. */ }
                }
                return new PortableStorageResolution(
                    new FileRegistryBackend(profile),
                    PortableStorageMode.TempFallback,
                    profile,
                    fallbackDirectory,
                    reason);
            }
            reason = $"{reason}; temp: {tempProbe.ErrorMessage ?? tempProbe.Status.ToString()}";
        }
        catch (Exception exception)
        {
            reason = $"{reason}; temp: {exception.Message}";
        }

        // Last-resort read-only view: keep readable existing portable settings in memory when
        // possible, but refuse every write so the original folder is never touched.
        IRegistryBackend source;
        try
        {
            var portableProfile = Path.Combine(portableDataDir, "profile.json");
            source = File.Exists(portableProfile)
                ? new FileRegistryBackend(portableProfile)
                : new InMemoryRegistryBackend();
        }
        catch
        {
            source = new InMemoryRegistryBackend();
        }
        return new PortableStorageResolution(
            new ReadOnlyRegistryBackend(source),
            PortableStorageMode.ReadOnlyMemory,
            null,
            fallbackDirectory,
            reason);
    }

    internal static RegistryWriteResult ProbeWritableDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return RegistryWriteResult.Fail(RegistryOperationStatus.InvalidData, "Directory path is empty.");
        var existed = Directory.Exists(directory);
        var succeeded = false;
        string? probe = null;
        try
        {
            Directory.CreateDirectory(directory);
            probe = Path.Combine(directory, ".hz-write-probe-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }
            succeeded = true;
            return RegistryWriteResult.Ok;
        }
        catch (Exception exception)
        {
            return RegistryWriteResult.FromException(exception);
        }
        finally
        {
            try
            {
                if (probe is not null && File.Exists(probe))
                    File.Delete(probe);
                if (!succeeded && !existed && Directory.Exists(directory))
                    Directory.Delete(directory, recursive: false);
            }
            catch
            {
                // best-effort probe cleanup
            }
        }
    }

    private static string FallbackFolderName(string baseDirectory)
    {
        var normalized = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }
}

internal sealed class ReadOnlyRegistryBackend : IRegistryBackend
{
    private const string ReadOnlyMessage = "Portable directory is read-only; settings are not saved.";

    public ReadOnlyRegistryBackend(IRegistryBackend source) => Source = source;

    internal IRegistryBackend Source { get; }

    public string? GetString(string subKey, string valueName) => Source.GetString(subKey, valueName);

    public uint? GetDWord(string subKey, string valueName) => Source.GetDWord(subKey, valueName);

    public RegistryStringResult ReadString(string subKey, string valueName) => Source.ReadString(subKey, valueName);

    public RegistryDWordResult ReadDWord(string subKey, string valueName) => Source.ReadDWord(subKey, valueName);

    public RegistryWriteResult SetString(string subKey, string valueName, string value)
        => RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, ReadOnlyMessage);

    public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
        => RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, ReadOnlyMessage);
}
