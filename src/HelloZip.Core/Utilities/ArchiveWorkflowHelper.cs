namespace HelloZip.Core.Utilities;

/// <summary>Shared archive creation/extraction workflow helpers used by both WPF GUI and CLI.</summary>
public static class ArchiveWorkflowHelper
{
    // Output-extension -> canonical format name. ArchiveOptionBuilder.WritableFormats is the
    // primary table (every writable extension, short display alias and canonical format name);
    // only read-only and alternate extensions that are not writable creation targets are listed
    // explicitly. Compound TAR suffixes come from ArchivePathSplitter.CompoundFormatEntries.
    private static readonly Dictionary<string, string> OutputExtensionFormats = BuildOutputExtensionFormats();

    private static Dictionary<string, string> BuildOutputExtensionFormats()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var format in ArchiveOptionBuilder.WritableFormats)
        {
            map[format.Extension.TrimStart('.')] = format.Name;
            map[format.DisplayName] = format.Name;
            map[format.Name] = format.Name;
        }
        map["zipx"] = "zip";
        map["lz"] = "lzip";
        map["lzma"] = "lzma";
        map["z"] = "compress";
        return map;
    }

    /// <summary>
    /// Returns the archive format an output name's extension promises, or null for names that
    /// carry no recognised archive extension. Shared by format inference and by the CLI's
    /// explicit-format validation so the two rules can never disagree.
    /// </summary>
    public static string? TryGetFormatFromOutputExtension(string? outputPath)
    {
        // Windows stores "out.7z." and "out.7z " as "out.7z" (GetFullPathNameW strips trailing
        // dots/spaces), so the promise of the name is read from that same effective leaf.
        var rawName = Path.GetFileName(outputPath ?? string.Empty);
        var name = rawName.TrimEnd('.', ' ').ToLowerInvariant();
        if (ArchivePathSplitter.TryGetCompoundFormat(name) is { } compoundFormat)
            return compoundFormat;
        return OutputExtensionFormats.TryGetValue(Path.GetExtension(name).TrimStart('.'), out var format)
            ? format
            : null;
    }

    /// <summary>Infers the target compression format from an output path, defaulting to 7z.</summary>
    public static string InferFormat(string outputPath)
        => TryGetFormatFromOutputExtension(outputPath) ?? "7z";

    /// <summary>
    /// Generates a collision-free sibling path using "stem (n).ext".
    /// When <paramref name="fallbackToGuid"/> is false, returns null after exhausting numbered slots.
    /// </summary>
    public static string? GetUniquePath(
        string destinationPath,
        int maxAttempts = 9999,
        bool fallbackToGuid = true,
        ISet<string>? reserved = null)
    {
        var directory = Path.GetDirectoryName(destinationPath) ?? string.Empty;
        var name = Path.GetFileName(destinationPath);
        if (string.IsNullOrEmpty(name))
            return fallbackToGuid ? destinationPath + "." + Guid.NewGuid().ToString("N")[..8] : null;
        var stem = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrEmpty(stem))
            stem = "file";
        var extension = Path.GetExtension(name);
        for (var i = 1; i <= maxAttempts; i++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (File.Exists(candidate) || Directory.Exists(candidate))
                continue;
            if (reserved is not null && reserved.Contains(candidate))
                continue;
            return candidate;
        }
        return fallbackToGuid ? destinationPath + "." + Guid.NewGuid().ToString("N")[..8] : null;
    }

    /// <summary>
    /// True when <paramref name="outputArchivePath"/> lies inside any directory input tree
    /// (including same-path or descendant). Shared by CLI and GUI to prevent self-embedding
    /// archives when TAR-wrapping or overwriting an existing output.
    /// </summary>
    public static bool IsOutputInsideInputTree(string outputArchivePath, IReadOnlyList<string> inputs)
        => IsInsideAnyInputTree(outputArchivePath, inputs);

    /// <summary>
    /// Optionally wraps inputs into a temporary .tar archive inside a private directory before running
    /// <paramref name="createFinal"/> for single-stream formats, ensuring best-effort cleanup afterwards.
    /// </summary>
    public static void RunWithOptionalTarWrap(
        IArchiveEngine engine,
        IReadOnlyList<string> inputs,
        string outputArchivePath,
        bool wrapWithTar,
        string tempParentDirectory,
        Action<IReadOnlyList<string>> createFinal,
        CreateArchiveOptions? tarOptions = null)
    {
        if (!wrapWithTar)
        {
            createFinal(inputs);
            return;
        }
        // Refuse overwriting an existing TAR-wrapped output inside one of its own directory
        // input trees: the TAR scan would capture the old archive inside the new one and cause
        // unbounded nested bloat. (A brand-new output does not exist during the scan, and the
        // private .hz-tar-* temp dir is placed outside the input tree by ResolveSafeTarTempParent.)
        if ((File.Exists(outputArchivePath) || Directory.Exists(outputArchivePath)) &&
            IsInsideAnyInputTree(outputArchivePath, inputs))
        {
            throw new InvalidOperationException(CoreText.L(
                "输出归档路径 \"" + outputArchivePath + "\" 已存在且位于待压缩的输入目录内，TAR 打包会将旧输出包含进新归档。" +
                "请将输出路径移到输入目录之外，或先移除旧文件。",
                "The output archive \"" + outputArchivePath + "\" already exists inside an input directory; TAR wrapping would embed the old output into the new archive. " +
                "Move the output outside the input tree or remove the old file first."));
        }
        // R2-09: the temporary directory must never be created inside an input tree, otherwise
        // the engine's input scan picks the empty .hz-tar-* directory up as an archive member.
        // Keep the familiar "<stem>.tar" name when it fits the 255-char component limit; very
        // long output names fall back to a short leaf instead of failing.
        var stem = ArchivePathSplitter.StripKnownArchiveSuffix(Path.GetFileName(outputArchivePath));
        if (string.IsNullOrWhiteSpace(stem))
            stem = "archive";
        var tempTarLeaf = stem.Length + 4 <= 255 ? stem + ".tar" : "payload.tar";
        var safeTempParent = ResolveSafeTarTempParent(tempParentDirectory, inputs);
        var tempTarDirectory = Path.Combine(
            safeTempParent,
            $".hz-tar-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(tempTarDirectory);
        try
        {
            var tempTarPath = Path.Combine(tempTarDirectory, tempTarLeaf);
            engine.CreateArchive(inputs, tempTarPath, "tar", tarOptions);
            createFinal([tempTarPath]);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempTarDirectory))
                    Directory.Delete(tempTarDirectory, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of our private temp tar directory.
            }
        }
    }

    /// <summary>
    /// Chooses the parent directory for the private tar-wrap temp directory. The requested parent
    /// is used only when it lies outside every directory input tree. File inputs do not make
    /// their parent folder part of the archive scan, so a temp directory beside a single file
    /// cannot become a member. Otherwise the shared system temp root is used; if that
    /// root is itself inside an input tree, packaging cannot be done without polluting the
    /// archive, so a clear <see cref="InvalidOperationException"/> is thrown instead.
    /// </summary>
    private static string ResolveSafeTarTempParent(string? requestedParent, IReadOnlyList<string> inputs)
    {
        if (!string.IsNullOrWhiteSpace(requestedParent) && !IsInsideAnyInputTree(requestedParent, inputs))
            return requestedParent;
        var safeRoot = Path.Combine(Path.GetTempPath(), "HelloZip", "Tar");
        if (!IsInsideAnyInputTree(safeRoot, inputs))
            return safeRoot;
        throw new InvalidOperationException(CoreText.L(
            "无法安全创建 tar 包装临时目录：临时目录 \"" + safeRoot + "\" 位于待压缩输入树内，继续操作会把临时目录写进归档。" +
            "请更改输出位置，或不要将包含系统临时目录的路径整体作为输入。",
            "Could not create a safe temporary directory for TAR wrapping: \"" + safeRoot + "\" lies inside the input tree, and continuing would include the temporary directory in the archive. " +
            "Change the output location or avoid using a path that contains the system temporary directory as the entire input."));
    }

    private static bool IsInsideAnyInputTree(string? directory, IReadOnlyList<string> inputs)
    {
        var candidate = PathSafety.Normalize(directory);
        if (candidate is null)
            return true; // unusable path: never choose it as a temp parent
        // An existing output can be a hard-link alias whose *path* is outside every input
        // tree while its file identity is one of the files the directory scan will read.
        // Overwriting that alias would still feed the old archive back into the new one.
        // Directory enumeration is only done for an existing file output; hard links always
        // share the exact length, so the identity check is limited to same-sized entries.
        PathSafety.FileIdentity candidateIdentity = default;
        var candidateIdentityKnown = false;
        long candidateLength = -1;
        if (File.Exists(candidate))
        {
            try
            {
                candidateLength = new FileInfo(candidate).Length;
                candidateIdentityKnown = PathSafety.TryGetFileIdentity(candidate, out candidateIdentity);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true; // cannot inspect the existing output: fail closed
            }
        }
        foreach (var input in inputs)
        {
            if (string.IsNullOrWhiteSpace(input))
                continue;
            string full;
            try
            {
                full = Path.GetFullPath(input);
            }
            catch
            {
                continue;
            }
            // Only a directory input is scanned recursively. A regular-file input archives just
            // that file, so placing the private tar directory beside it cannot pollute the
            // archive; treating its parent as an input tree would unnecessarily reject files
            // under %TEMP% (or a drive root) whose fallback temp root is also below that parent.
            if (!Directory.Exists(full))
                continue;
            var treeRoot = Path.TrimEndingDirectorySeparator(full);
            if (PathSafety.IsSameOrDescendant(candidate, treeRoot))
                return true;
            if (!candidateIdentityKnown)
                continue;
            try
            {
                foreach (var entry in Directory.EnumerateFiles(treeRoot, "*", SearchOption.AllDirectories))
                {
                    var info = new FileInfo(entry);
                    if (info.Length != candidateLength)
                        continue;
                    if (PathSafety.TryGetFileIdentity(entry, out var entryIdentity) &&
                        entryIdentity == candidateIdentity)
                        return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An input tree that cannot be fully inspected cannot be proven alias-free.
                return true;
            }
        }
        return false;
    }
}
