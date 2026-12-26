using System.Globalization;
using System.Text.Json;
using Microsoft.Win32;

namespace HelloZip.Core.Storage;

/// <summary>Outcome of a registry/profile backend operation.</summary>
public enum RegistryOperationStatus
{
    Success = 0,
    NotFound,
    PermissionDenied,
    ReadOnly,
    IoFailure,
    InvalidData,
    Unknown,
}

/// <summary>Structured result of a backend write (success, permission denied, read-only/corrupt profile, I/O failure).</summary>
public readonly record struct RegistryWriteResult(RegistryOperationStatus Status, string? ErrorMessage = null)
{
    public bool Succeeded => Status == RegistryOperationStatus.Success;

    public static RegistryWriteResult Ok { get; } = new(RegistryOperationStatus.Success);

    public static RegistryWriteResult Fail(RegistryOperationStatus status, string? error = null)
        => new(status, error);

    public static implicit operator bool(RegistryWriteResult result) => result.Succeeded;

    public static RegistryWriteResult FromException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            UnauthorizedAccessException => Fail(RegistryOperationStatus.PermissionDenied, exception.Message),
            System.Security.SecurityException => Fail(RegistryOperationStatus.PermissionDenied, exception.Message),
            IOException => Fail(RegistryOperationStatus.IoFailure, exception.Message),
            _ => Fail(RegistryOperationStatus.Unknown, exception.Message),
        };
    }
}

/// <summary>Structured result of a string read; a missing value is distinct from an unreadable backend.</summary>
public readonly record struct RegistryStringResult(string? Value, RegistryOperationStatus Status, string? ErrorMessage = null)
{
    public bool Succeeded => Status == RegistryOperationStatus.Success;
    public bool Found => Succeeded && Value is not null;
}

/// <summary>Structured result of a DWORD read; a missing value is distinct from an unreadable backend.</summary>
public readonly record struct RegistryDWordResult(uint? Value, RegistryOperationStatus Status, string? ErrorMessage = null)
{
    public bool Succeeded => Status == RegistryOperationStatus.Success;
    public bool Found => Succeeded && Value is not null;
}

/// <summary>Minimal string/DWORD registry facade so settings can be tested without touching the real registry.</summary>
public interface IRegistryBackend
{
    string? GetString(string subKey, string valueName);
    uint? GetDWord(string subKey, string valueName);
    RegistryWriteResult SetString(string subKey, string valueName, string value);
    RegistryWriteResult SetDWord(string subKey, string valueName, uint value);

    RegistryStringResult ReadString(string subKey, string valueName)
        => GetString(subKey, valueName) is { } value
            ? new(value, RegistryOperationStatus.Success)
            : new(null, RegistryOperationStatus.NotFound);

    RegistryDWordResult ReadDWord(string subKey, string valueName)
        => GetDWord(subKey, valueName) is { } value
            ? new(value, RegistryOperationStatus.Success)
            : new(null, RegistryOperationStatus.NotFound);
}

public sealed class InMemoryRegistryBackend : IRegistryBackend
{
    private readonly object _sync = new();
    private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

    public string? GetString(string subKey, string valueName)
    {
        lock (_sync)
            return _values.TryGetValue(Key(subKey, valueName), out var value) && value is string text ? text : null;
    }

    public uint? GetDWord(string subKey, string valueName)
    {
        lock (_sync)
            return _values.TryGetValue(Key(subKey, valueName), out var value) && value is uint number ? number : null;
    }

    public RegistryStringResult ReadString(string subKey, string valueName)
        => GetString(subKey, valueName) is { } value
            ? new(value, RegistryOperationStatus.Success)
            : new(null, RegistryOperationStatus.NotFound);

    public RegistryDWordResult ReadDWord(string subKey, string valueName)
        => GetDWord(subKey, valueName) is { } value
            ? new(value, RegistryOperationStatus.Success)
            : new(null, RegistryOperationStatus.NotFound);

    public RegistryWriteResult SetString(string subKey, string valueName, string value)
    {
        lock (_sync)
            _values[Key(subKey, valueName)] = value;
        return RegistryWriteResult.Ok;
    }

    public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
    {
        lock (_sync)
            _values[Key(subKey, valueName)] = value;
        return RegistryWriteResult.Ok;
    }

    private static string Key(string subKey, string valueName) => subKey + "\\" + valueName;
}

/// <summary>JSON-backed registry-shaped profile. Used by --data-dir, self-tests and portable profiles.</summary>
public sealed class FileRegistryBackend : IRegistryBackend
{
    private readonly object _sync = new();
    private readonly string _filePath;
    private Dictionary<string, StoredValue> _values = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, JsonElement> _rawEntries = new(StringComparer.OrdinalIgnoreCase);
    private bool _loadFailed;
    private string? _loadFailureReason;

    public FileRegistryBackend(string filePath)
    {
        _filePath = Path.GetFullPath(filePath);
        Load();
    }

    public string FilePath => _filePath;

    /// <summary>
    /// True when the profile file exists but could not be read or is not a usable JSON object.
    /// Reads then show an empty profile (so startup never crashes) but every write is refused
    /// so the damaged file is never replaced by an empty snapshot.
    /// </summary>
    public bool LoadFailed => _loadFailed;

    public string? LoadFailureReason => _loadFailureReason;

    public string? GetString(string subKey, string valueName)
    {
        lock (_sync)
        {
            return _values.TryGetValue(Key(subKey, valueName), out var entry) &&
                   entry is not null &&
                   string.Equals(entry.Kind, "String", StringComparison.OrdinalIgnoreCase) &&
                   entry.Value is not null
                ? entry.Value
                : null;
        }
    }

    public uint? GetDWord(string subKey, string valueName)
    {
        lock (_sync)
        {
            if (!_values.TryGetValue(Key(subKey, valueName), out var entry) ||
                entry is null ||
                !string.Equals(entry.Kind, "DWord", StringComparison.OrdinalIgnoreCase))
                return null;
            return uint.TryParse(entry.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
        }
    }

    public RegistryStringResult ReadString(string subKey, string valueName)
    {
        lock (_sync)
        {
            if (_loadFailed)
                return new(null, RegistryOperationStatus.ReadOnly, _loadFailureReason);
            return GetString(subKey, valueName) is { } value
                ? new(value, RegistryOperationStatus.Success)
                : new(null, RegistryOperationStatus.NotFound);
        }
    }

    public RegistryDWordResult ReadDWord(string subKey, string valueName)
    {
        lock (_sync)
        {
            if (_loadFailed)
                return new(null, RegistryOperationStatus.ReadOnly, _loadFailureReason);
            return GetDWord(subKey, valueName) is { } value
                ? new(value, RegistryOperationStatus.Success)
                : new(null, RegistryOperationStatus.NotFound);
        }
    }

    public RegistryWriteResult SetString(string subKey, string valueName, string value)
    {
        lock (_sync)
        {
            if (_loadFailed)
                return RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, _loadFailureReason ?? "配置文件损坏或只读");
            var next = new Dictionary<string, StoredValue>(_values, StringComparer.OrdinalIgnoreCase)
            {
                [Key(subKey, valueName)] = new StoredValue { Kind = "String", Value = value },
            };
            var rawNext = new Dictionary<string, JsonElement>(_rawEntries, StringComparer.OrdinalIgnoreCase);
            rawNext.Remove(Key(subKey, valueName));
            var persist = Persist(next, rawNext);
            if (!persist.Succeeded)
                return persist;
            _values = next;
            _rawEntries = rawNext;
            return RegistryWriteResult.Ok;
        }
    }

    public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
    {
        lock (_sync)
        {
            if (_loadFailed)
                return RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, _loadFailureReason ?? "配置文件损坏或只读");
            var next = new Dictionary<string, StoredValue>(_values, StringComparer.OrdinalIgnoreCase)
            {
                [Key(subKey, valueName)] = new StoredValue
                {
                    Kind = "DWord",
                    Value = value.ToString(CultureInfo.InvariantCulture),
                },
            };
            var rawNext = new Dictionary<string, JsonElement>(_rawEntries, StringComparer.OrdinalIgnoreCase);
            rawNext.Remove(Key(subKey, valueName));
            var persist = Persist(next, rawNext);
            if (!persist.Succeeded)
                return persist;
            _values = next;
            _rawEntries = rawNext;
            return RegistryWriteResult.Ok;
        }
    }

    private void Load()
    {
        _values = new Dictionary<string, StoredValue>(StringComparer.OrdinalIgnoreCase);
        _rawEntries = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_filePath))
            return;
        string text;
        try
        {
            text = File.ReadAllText(_filePath);
        }
        catch (Exception ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
        {
            FailLoad("无法读取配置文件：" + ex.Message);
            return;
        }
        catch
        {
            // The file disappeared between the existence check and opening it: treat as absent.
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                FailLoad("配置文件根节点不是 JSON 对象，无法安全读取。");
                return;
            }
            foreach (var property in document.RootElement.EnumerateObject())
            {
                // JSON null entries / wrong kinds are ignored as a broken profile rather
                // than later causing a NullReferenceException during SettingsStore.Load().
                // They are still retained raw below so a later valid write does not silently
                // discard data from individually damaged entries.
                if (string.IsNullOrEmpty(property.Name) || property.Value.ValueKind != JsonValueKind.Object)
                {
                    _rawEntries[property.Name] = property.Value.Clone();
                    continue;
                }
                StoredValue? entry;
                try
                {
                    entry = property.Value.Deserialize<StoredValue>();
                }
                catch (JsonException)
                {
                    // One structurally invalid value must not discard every other valid setting.
                    _rawEntries[property.Name] = property.Value.Clone();
                    continue;
                }
                if (entry is null || entry.Value is null)
                {
                    _rawEntries[property.Name] = property.Value.Clone();
                    continue;
                }
                if (!string.Equals(entry.Kind, "String", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(entry.Kind, "DWord", StringComparison.OrdinalIgnoreCase))
                {
                    _rawEntries[property.Name] = property.Value.Clone();
                    continue;
                }
                _values[property.Name] = entry;
                _rawEntries.Remove(property.Name);
            }
            // A valid occurrence wins if a duplicate JSON property name appeared later as a bad one.
            foreach (var name in _values.Keys)
                _rawEntries.Remove(name);
        }
        catch (JsonException ex)
        {
            // The whole document is malformed. Keep an empty view for display and mark the
            // backend read-only/fail-closed so the next write cannot wipe the original bytes.
            _values = new Dictionary<string, StoredValue>(StringComparer.OrdinalIgnoreCase);
            _rawEntries = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            FailLoad("配置文件 JSON 损坏：" + ex.Message);
        }
        catch (Exception ex)
        {
            _values = new Dictionary<string, StoredValue>(StringComparer.OrdinalIgnoreCase);
            _rawEntries = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            FailLoad("读取配置文件失败：" + ex.Message);
        }
    }

    private void FailLoad(string reason)
    {
        _loadFailed = true;
        _loadFailureReason = reason;
    }

    private RegistryWriteResult Persist(Dictionary<string, StoredValue> snapshot, Dictionary<string, JsonElement> rawSnapshot)
    {
        if (_loadFailed)
            return RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, _loadFailureReason ?? "配置文件损坏或只读");
        string? temp = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            // 写入唯一临时文件并原子替换；失败时不污染内存中的旧配置。
            temp = _filePath + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    foreach (var (name, rawValue) in rawSnapshot)
                    {
                        writer.WritePropertyName(name);
                        rawValue.WriteTo(writer);
                    }
                    foreach (var (name, entry) in snapshot)
                    {
                        writer.WritePropertyName(name);
                        writer.WriteStartObject();
                        writer.WriteString("Kind", entry.Kind);
                        writer.WriteString("Value", entry.Value);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndObject();
                    writer.Flush();
                }
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _filePath, overwrite: true);
            temp = null;
            return RegistryWriteResult.Ok;
        }
        catch (Exception exception)
        {
            try
            {
                if (temp is not null && File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
                // best-effort temp cleanup
            }
            return RegistryWriteResult.FromException(exception);
        }
    }

    private static string Key(string subKey, string valueName) => subKey + "\\" + valueName;

    private sealed class StoredValue
    {
        public string? Kind { get; set; } = "String";
        public string? Value { get; set; } = string.Empty;
    }
}

/// <summary>Production per-user settings backend. Many UI actions (column widths, password book) persist immediately.</summary>
public sealed class WindowsRegistryBackend : IRegistryBackend
{
    public string? GetString(string subKey, string valueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            return key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch
        {
            return null;
        }
    }

    public uint? GetDWord(string subKey, string valueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            var value = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value switch
            {
                int signed => unchecked((uint)signed),
                uint unsigned => unsigned,
                long signedLong when signedLong >= 0 && signedLong <= uint.MaxValue => (uint)signedLong,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    public RegistryStringResult ReadString(string subKey, string valueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key is null)
                return new(null, RegistryOperationStatus.NotFound);
            var value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            return value is not null
                ? new(value, RegistryOperationStatus.Success)
                : new(null, RegistryOperationStatus.NotFound);
        }
        catch (Exception exception)
        {
            var failure = RegistryWriteResult.FromException(exception);
            return new(null, failure.Status, failure.ErrorMessage);
        }
    }

    public RegistryDWordResult ReadDWord(string subKey, string valueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key is null)
                return new(null, RegistryOperationStatus.NotFound);
            var value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var converted = value switch
            {
                int signed => unchecked((uint)signed),
                uint unsigned => unsigned,
                long signedLong when signedLong >= 0 && signedLong <= uint.MaxValue => (uint)signedLong,
                _ => (uint?)null,
            };
            return converted is { } dword
                ? new(dword, RegistryOperationStatus.Success)
                : new(null, RegistryOperationStatus.NotFound);
        }
        catch (Exception exception)
        {
            var failure = RegistryWriteResult.FromException(exception);
            return new(null, failure.Status, failure.ErrorMessage);
        }
    }

    public RegistryWriteResult SetString(string subKey, string valueName, string value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            if (key is null)
                return RegistryWriteResult.Fail(RegistryOperationStatus.Unknown, "无法创建注册表项：" + subKey);
            key.SetValue(valueName, value, RegistryValueKind.String);
            return RegistryWriteResult.Ok;
        }
        catch (Exception exception)
        {
            return RegistryWriteResult.FromException(exception);
        }
    }

    public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            if (key is null)
                return RegistryWriteResult.Fail(RegistryOperationStatus.Unknown, "无法创建注册表项：" + subKey);
            key.SetValue(valueName, unchecked((int)value), RegistryValueKind.DWord);
            return RegistryWriteResult.Ok;
        }
        catch (Exception exception)
        {
            return RegistryWriteResult.FromException(exception);
        }
    }
}
