using HelloZip.Core.Settings;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace HelloZip.Core.Storage;

public sealed record PasswordEntry(string Name, string Password)
{
    public override string ToString() => Name;
}

/// <summary>
/// Stores password entries under HKCU\Software\HelloZip\PasswordBook. New saves are encrypted with
/// Windows DPAPI (CurrentUser) in "EntriesProtected"; a legacy plaintext "Entries" value is read
/// for migration and cleared after the first successful protected save.
/// </summary>
public sealed class PasswordBookStore
{
    private const int CryptProtectUiForbidden = 0x1;
    private const int MaxProtectedChars = 8 * 1024 * 1024;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HelloZip.PasswordBook.v1");

    private readonly IRegistryBackend _backend;
    private readonly string _keyPath;

    public PasswordBookStore(
        IRegistryBackend backend,
        string root = HelloZipDefaults.RegistryRoot,
        string valueName = "Entries")
    {
        _backend = backend;
        _keyPath = root.TrimEnd('\\') + "\\PasswordBook";
        ValueName = valueName;
    }

    public string ValueName { get; }
    public string ProtectedValueName => ValueName + "Protected";

    /// <summary>
    /// True when a stored protected value exists but cannot be decrypted (for example after
    /// copying the profile to another user or machine, or after corruption). In that state
    /// Load() falls back to the legacy plaintext value when present, and Save() refuses to
    /// overwrite the unreadable ciphertext so the original data is never destroyed.
    /// </summary>
    public bool ProtectedLoadFailed { get; private set; }

    /// <summary>
    /// True when <see cref="ProtectedLoadFailed"/> was caused by a backend read failure rather
    /// than an undecryptable protected value. In that state Load() returns an empty list and
    /// callers must describe it as a read failure, not as legacy plaintext fallback.
    /// </summary>
    public bool ProtectedReadFailed { get; private set; }

    /// <summary>Human-readable reason for <see cref="ProtectedLoadFailed"/>, or null.</summary>
    public string? ProtectedLoadError { get; private set; }

    /// <summary>Structured outcome of the most recent save/migration write (permission denied, read-only, I/O failure, ...).</summary>
    public RegistryWriteResult LastWriteResult { get; private set; } = RegistryWriteResult.Ok;

    public IReadOnlyList<PasswordEntry> Load()
    {
        var protectedResult = _backend.ReadString(_keyPath, ProtectedValueName);
        if (IsReadFailure(protectedResult))
        {
            ProtectedLoadFailed = true;
            ProtectedReadFailed = true;
            ProtectedLoadError = DescribeReadFailure(protectedResult);
            return [];
        }
        var protectedValue = protectedResult.Status == RegistryOperationStatus.Success
            ? protectedResult.Value
            : null;
        if (!string.IsNullOrEmpty(protectedValue))
        {
            if (TryUnprotect(protectedValue, out var serialized))
            {
                ProtectedLoadFailed = false;
                ProtectedReadFailed = false;
                ProtectedLoadError = null;
                return Deserialize(serialized);
            }
            ProtectedLoadFailed = true;
            ProtectedReadFailed = false;
            ProtectedLoadError = CoreText.L(
                "已保存的受保护密码本无法解密（可能来自其他用户/计算机，或数据已损坏）。",
                "The saved protected password book could not be decrypted (it may come from another user/machine, or the data is damaged).");
        }
        else
        {
            ProtectedLoadFailed = false;
            ProtectedReadFailed = false;
            ProtectedLoadError = null;
        }
        // Legacy HelloZip profiles stored readable escaped text in "Entries". Keep reading them
        // until the next successful Save migrates the book to DPAPI protection.
        var legacyResult = _backend.ReadString(_keyPath, ValueName);
        if (IsReadFailure(legacyResult))
        {
            ProtectedLoadFailed = true;
            ProtectedReadFailed = true;
            ProtectedLoadError ??= DescribeReadFailure(legacyResult);
            return [];
        }
        var legacy = legacyResult.Status == RegistryOperationStatus.Success
            ? legacyResult.Value ?? string.Empty
            : string.Empty;
        return Deserialize(legacy);
    }

    /// <summary>
    /// Startup migration for legacy plaintext password books. If a protected copy
    /// already decrypts, any stale plaintext copy is cleared. An unreadable protected
    /// copy is never overwritten (the book becomes read-only for this session). Otherwise
    /// a legacy plaintext value is protected and only removed after the protected write
    /// succeeds. Returns false when the backend refused the write; the original
    /// plaintext value is then left intact for the next attempt.
    /// </summary>
    public bool MigrateLegacyPlaintext()
    {
        var protectedResult = _backend.ReadString(_keyPath, ProtectedValueName);
        if (IsReadFailure(protectedResult))
        {
            ProtectedLoadFailed = true;
            ProtectedReadFailed = true;
            ProtectedLoadError = DescribeReadFailure(protectedResult);
            LastWriteResult = RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, ProtectedLoadError);
            return true;
        }
        var protectedValue = protectedResult.Status == RegistryOperationStatus.Success
            ? protectedResult.Value ?? string.Empty
            : string.Empty;
        if (!string.IsNullOrEmpty(protectedValue))
        {
            if (!TryUnprotect(protectedValue, out _))
            {
                ProtectedLoadFailed = true;
                ProtectedReadFailed = false;
                ProtectedLoadError = CoreText.L(
                "已保存的受保护密码本无法解密（可能来自其他用户/计算机，或数据已损坏）。",
                "The saved protected password book could not be decrypted (it may come from another user/machine, or the data is damaged).");
                LastWriteResult = RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, ProtectedLoadError);
                return true;
            }
            ProtectedLoadFailed = false;
            ProtectedReadFailed = false;
            ProtectedLoadError = null;
            var legacyResult = _backend.ReadString(_keyPath, ValueName);
            if (IsReadFailure(legacyResult))
            {
                ProtectedLoadFailed = true;
                ProtectedReadFailed = true;
                ProtectedLoadError = DescribeReadFailure(legacyResult);
                LastWriteResult = RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, ProtectedLoadError);
                return true;
            }
            var legacyValue = legacyResult.Status == RegistryOperationStatus.Success
                ? legacyResult.Value
                : null;
            if (!string.IsNullOrEmpty(legacyValue))
            {
                var clearResult = _backend.SetString(_keyPath, ValueName, string.Empty);
                LastWriteResult = clearResult;
                return clearResult.Succeeded;
            }
            LastWriteResult = RegistryWriteResult.Ok;
            return true;
        }
        ProtectedLoadFailed = false;
        ProtectedReadFailed = false;
        ProtectedLoadError = null;
        var legacyRead = _backend.ReadString(_keyPath, ValueName);
        if (IsReadFailure(legacyRead))
        {
            ProtectedLoadFailed = true;
            ProtectedReadFailed = true;
            ProtectedLoadError = DescribeReadFailure(legacyRead);
            LastWriteResult = RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, ProtectedLoadError);
            return true;
        }
        var legacy = legacyRead.Status == RegistryOperationStatus.Success
            ? legacyRead.Value ?? string.Empty
            : string.Empty;
        if (string.IsNullOrEmpty(legacy))
        {
            LastWriteResult = RegistryWriteResult.Ok;
            return true;
        }
        return Save(Deserialize(legacy));
    }

    public bool Save(IEnumerable<PasswordEntry> entries)
    {
        // Never replace an existing protected value that could not be read/decrypted.
        if (ProtectedLoadFailed)
        {
            LastWriteResult = RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, ProtectedLoadError);
            return false;
        }
        return WriteProtected(entries);
    }

    /// <summary>
    /// Explicit, user-confirmed recovery for an unreadable protected password book: replaces
    /// the old ciphertext with a fresh DPAPI-protected copy of <paramref name="entries"/>
    /// (possibly empty). Callers must obtain explicit confirmation first; the old unreadable
    /// value is only overwritten after the new protected value was written successfully.
    /// </summary>
    public bool Rebuild(IEnumerable<PasswordEntry> entries) => WriteProtected(entries);

    private bool WriteProtected(IEnumerable<PasswordEntry> entries)
    {
        if (!TryProtect(Serialize(entries), out var protectedValue))
        {
            LastWriteResult = RegistryWriteResult.Fail(RegistryOperationStatus.Unknown,
                CoreText.L("密码本加密失败。", "Password book encryption failed."));
            return false;
        }
        var protectedWrite = _backend.SetString(_keyPath, ProtectedValueName, protectedValue);
        if (!protectedWrite.Succeeded)
        {
            LastWriteResult = protectedWrite;
            return false;
        }
        ProtectedLoadFailed = false;
        ProtectedReadFailed = false;
        ProtectedLoadError = null;
        // Remove the readable legacy copy only after the protected value is durable.
        var clearWrite = _backend.SetString(_keyPath, ValueName, string.Empty);
        LastWriteResult = clearWrite;
        return clearWrite.Succeeded;
    }

    private static bool IsReadFailure(RegistryStringResult result) =>
        result.Status != RegistryOperationStatus.Success &&
        result.Status != RegistryOperationStatus.NotFound;

    private static string DescribeReadFailure(RegistryStringResult result)
    {
        var detail = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? result.Status.ToString()
            : result.ErrorMessage!;
        return CoreText.L(
            $"无法读取密码本配置（{detail}）。",
            $"Could not read the password book configuration ({detail}).");
    }

    public static IReadOnlyList<PasswordEntry> Deserialize(string serialized)
    {
        var result = new List<PasswordEntry>();
        foreach (var rawLine in serialized.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var tab = line.IndexOf('\t');
            if (tab < 0)
                continue;
            var name = TextFieldCodec.Unescape(line[..tab]);
            var password = TextFieldCodec.Unescape(line[(tab + 1)..]);
            if (name.Length != 0 && password.Length != 0)
                result.Add(new PasswordEntry(name, password));
        }
        return result;
    }

    public static string Serialize(IEnumerable<PasswordEntry> entries)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry.Name) || string.IsNullOrEmpty(entry.Password))
                continue;
            builder.Append(TextFieldCodec.Escape(entry.Name));
            builder.Append('\t');
            builder.Append(TextFieldCodec.Escape(entry.Password));
            builder.Append('\n');
        }
        return builder.ToString();
    }

    private static bool TryProtect(string plaintext, out string protectedValue)
    {
        protectedValue = string.Empty;
        var inputBytes = Encoding.UTF8.GetBytes(plaintext);
        var input = Marshal.AllocHGlobal(Math.Max(1, inputBytes.Length));
        var entropy = Marshal.AllocHGlobal(Entropy.Length);
        try
        {
            if (inputBytes.Length > 0)
                Marshal.Copy(inputBytes, 0, input, inputBytes.Length);
            Marshal.Copy(Entropy, 0, entropy, Entropy.Length);
            var inBlob = new DataBlob { cbData = inputBytes.Length, pbData = input };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropy };
            if (!CryptProtectData(
                    ref inBlob,
                    "HelloZip password book",
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out var outBlob))
                return false;
            try
            {
                if (outBlob.cbData <= 0 || outBlob.pbData == IntPtr.Zero)
                    return false;
                var cipher = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, cipher, 0, cipher.Length);
                protectedValue = Convert.ToBase64String(cipher);
                return true;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero)
                    LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            if (inputBytes.Length > 0)
            {
                CryptographicOperations.ZeroMemory(inputBytes);
                unsafe { CryptographicOperations.ZeroMemory(new Span<byte>((void*)input, inputBytes.Length)); }
            }
            Marshal.FreeHGlobal(input);
            Marshal.FreeHGlobal(entropy);
        }
    }

    private static bool TryUnprotect(string protectedValue, out string plaintext)
    {
        plaintext = string.Empty;
        if (string.IsNullOrWhiteSpace(protectedValue) || protectedValue.Length > MaxProtectedChars)
            return false;
        byte[] cipher;
        try
        {
            cipher = Convert.FromBase64String(protectedValue);
        }
        catch (FormatException)
        {
            return false;
        }
        if (cipher.Length == 0)
            return false;
        var input = Marshal.AllocHGlobal(cipher.Length);
        var entropy = Marshal.AllocHGlobal(Entropy.Length);
        try
        {
            Marshal.Copy(cipher, 0, input, cipher.Length);
            Marshal.Copy(Entropy, 0, entropy, Entropy.Length);
            var inBlob = new DataBlob { cbData = cipher.Length, pbData = input };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropy };
            if (!CryptUnprotectData(
                    ref inBlob,
                    IntPtr.Zero,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out var outBlob))
                return false;
            try
            {
                if (outBlob.cbData < 0 || outBlob.pbData == IntPtr.Zero)
                    return false;
                var bytes = new byte[outBlob.cbData];
                try
                {
                    if (bytes.Length > 0)
                        Marshal.Copy(outBlob.pbData, bytes, 0, bytes.Length);
                    plaintext = Encoding.UTF8.GetString(bytes);
                    return true;
                }
                finally
                {
                    if (bytes.Length > 0)
                        CryptographicOperations.ZeroMemory(bytes);
                    if (outBlob.cbData > 0)
                        unsafe { CryptographicOperations.ZeroMemory(new Span<byte>((void*)outBlob.pbData, outBlob.cbData)); }
                }
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero)
                    LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            if (cipher.Length > 0)
            {
                unsafe { CryptographicOperations.ZeroMemory(new Span<byte>((void*)input, cipher.Length)); }
            }
            Marshal.FreeHGlobal(input);
            Marshal.FreeHGlobal(entropy);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
