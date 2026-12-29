using System.Security.Cryptography;
using System.Text;
using Hz = HelloZip.Core;

namespace HelloZip.Engine.Tests;

internal sealed class TestContext : IDisposable
{
    private static readonly object Sync = new();
    private static readonly HashSet<string> OwnedRoots = new(StringComparer.OrdinalIgnoreCase);
    private static bool _parentExisted;
    private static bool _cleanupFailed;
    private bool _retainForFailure;

    public static string TempParent => Path.Combine(Path.GetTempPath(), "HelloZip.Engine.Tests");

    public static bool CleanupFailed => _cleanupFailed;

    public static void BeginRun()
    {
        lock (Sync)
        {
            _parentExisted = Directory.Exists(TempParent);
            _cleanupFailed = false;
            OwnedRoots.Clear();
        }
    }

    public TestContext(Hz.IArchiveEngine engine)
    {
        Engine = engine;
        Root = Path.Combine(TempParent, Guid.NewGuid().ToString("N"));
        EnsureDirectory(Root);
        lock (Sync)
        {
            OwnedRoots.Add(Root);
        }
    }

    public Hz.IArchiveEngine Engine { get; }
    public string Root { get; }

    public void RetainForFailure()
    {
        _retainForFailure = true;
    }

    public static bool CompleteRun(int failed)
    {
        if (Environment.GetEnvironmentVariable("HZ_KEEP_TEST_OUTPUT") == "1")
            return !_cleanupFailed;
        if (failed == 0)
        {
            string[] pending;
            lock (Sync)
            {
                pending = OwnedRoots.ToArray();
            }
            foreach (var root in pending)
            {
                if (TryDeleteTree(root))
                {
                    lock (Sync)
                    {
                        OwnedRoots.Remove(root);
                    }
                }
                else
                {
                    RecordCleanupFailure(root);
                }
            }
            if (!_parentExisted && Directory.Exists(TempParent))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(TempParent).Any())
                        Directory.Delete(TempParent);
                }
                catch
                {
                    RecordCleanupFailure(TempParent);
                }
            }
        }
        return !_cleanupFailed;
    }

    private static void RecordCleanupFailure(string path)
    {
        lock (Sync)
        {
            _cleanupFailed = true;
        }
        Console.WriteLine($"TEMP_CLEANUP_FAILED {path}");
    }

    public static bool TryDeleteTree(string path)
    {
        try
        {
            var extended = Extended(path);
            if (!Directory.Exists(extended))
                return true;
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(extended, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                    }
                    foreach (var dir in Directory.EnumerateDirectories(extended, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(dir, FileAttributes.Normal); } catch { }
                    }
                    Directory.Delete(extended, recursive: true);
                    return true;
                }
                catch (Exception) when (attempt < 9)
                {
                    Thread.Sleep(100);
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public string PathOf(params string[] parts)
    {
        var all = new string[parts.Length + 1];
        all[0] = Root;
        Array.Copy(parts, 0, all, 1, parts.Length);
        return Path.Combine(all);
    }

    public static string Extended(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
            return full;
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + full[2..];
        return @"\\?\" + full;
    }

    public static void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(Extended(path));
    }

    public static void WriteFile(string path, byte[] content)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            EnsureDirectory(parent);
        File.WriteAllBytes(Extended(path), content);
    }

    public static void WriteText(string path, string content)
        => WriteFile(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));

    public static byte[] ReadFile(string path) => File.ReadAllBytes(Extended(path));

    public static string ReadText(string path)
        => Encoding.UTF8.GetString(ReadFile(path));

    public static bool FileExists(string path) => File.Exists(Extended(path));

    public static bool DirectoryExists(string path) => Directory.Exists(Extended(path));

    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(Extended(path));
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static TException Throws<TException>(Action action, string description)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException exception)
        {
            return exception;
        }
        catch (Exception exception)
        {
            throw new Exception(
                $"Assertion failed ({description}): expected {typeof(TException).Name}, got {exception.GetType().Name}: {exception.Message}",
                exception);
        }
        throw new Exception($"Assertion failed ({description}): expected {typeof(TException).Name}, but no exception was thrown.");
    }

    public static void True(bool condition, string description)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + description);
    }

    public static void Equal<T>(T expected, T actual, string description)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Assertion failed ({description}): expected '{expected}', got '{actual}'.");
    }

    public static void SequenceEqual(byte[] expected, byte[] actual, string description)
    {
        if (!expected.AsSpan().SequenceEqual(actual))
            throw new Exception($"Assertion failed ({description}): byte sequences differ.");
    }

    public void Dispose()
    {
        if (Environment.GetEnvironmentVariable("HZ_KEEP_TEST_OUTPUT") == "1")
        {
            Console.WriteLine($"      kept test output: {Root}");
            return;
        }
        if (_retainForFailure)
        {
            Console.WriteLine($"EVIDENCE_DIR={Root}");
            return;
        }
        if (TryDeleteTree(Root))
        {
            lock (Sync)
            {
                OwnedRoots.Remove(Root);
            }
            return;
        }
        RecordCleanupFailure(Root);
    }
}

internal sealed class Payload
{
    public required string Name { get; init; }
    public required string Directory { get; init; }
    public required Dictionary<string, byte[]> Files { get; init; }
    public required string EmptyDirectoryName { get; init; }
}

internal static class Assert
{
    public static void True(bool condition, string description) => TestContext.True(condition, description);
    public static void Equal<T>(T expected, T actual, string description) => TestContext.Equal(expected, actual, description);
    public static TException Throws<TException>(Action action, string description)
        where TException : Exception => TestContext.Throws<TException>(action, description);
}
