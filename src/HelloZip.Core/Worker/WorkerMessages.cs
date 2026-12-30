using HelloZip.Core.Utilities;
using System.Text.Json.Serialization;

namespace HelloZip.Core.Worker;

/// <summary>Wire objects for the worker protocol (property names are camel-cased by the serializer).</summary>
public sealed class WorkerOpenResult
{
    public int ArchiveId { get; set; }
    public string Format { get; set; } = string.Empty;
    public string Backend { get; set; } = string.Empty;
    public int Count { get; set; }
    public bool HeadersEncrypted { get; set; }
}

public sealed class WorkerEntryBatch
{
    public List<EntryInfo> Entries { get; set; } = [];
    public int Total { get; set; }
}

public sealed class WorkerCapabilities
{
    public List<FormatInfo> Formats { get; set; } = [];
    public List<MethodInfo> Methods { get; set; } = [];
}

public sealed class WorkerHashResult
{
    public string Hash { get; set; } = string.Empty;
}

public sealed class WorkerProgressParams
{
    public ulong Completed { get; set; }
    public ulong Total { get; set; }
    public string? CurrentPath { get; set; }
    public ulong PackedBytes { get; set; }

    /// <summary>
    /// True for the worker's background keep-alive frame (independent timer for heartbeat
    /// requests). Such a frame only refreshes the host's liveness state and is never forwarded
    /// to a user Progress handler. Omitted from the wire when false, so ordinary native progress
    /// frames stay byte-identical.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Heartbeat { get; set; }
}

public sealed class WorkerOverwriteParams
{
    public string DestinationPath { get; set; } = string.Empty;
    public ulong ExistingSize { get; set; }
    public long ExistingTimeUtc { get; set; }
    public ulong NewSize { get; set; }
    public long NewTimeUtc { get; set; }
}

public sealed class WorkerOverwriteResult
{
    public int Action { get; set; }
    public string? RenamePath { get; set; }
}

public sealed class WorkerPasswordResult
{
    public string? Password { get; set; }
}

public sealed class WorkerError
{
    public int Hresult { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? NativeDetail { get; set; }
}

public sealed class WorkerControlParams
{
    public int ControlId { get; set; }
}

public sealed class WorkerShutdownResult
{
    public bool Acknowledged { get; set; } = true;
}

public sealed class WorkerCreateParams
{
    public string[] Inputs { get; set; } = [];
    public string Output { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string? Options { get; set; }
    public string? Password { get; set; }
    public bool EncryptHeaders { get; set; }
    public int? ControlId { get; set; }
    public bool Paused { get; set; }
    public bool Canceled { get; set; }
    public bool ReportProgress { get; set; }
    /// <summary>Host opts in to the worker's internal progress notifications as a liveness heartbeat.</summary>
    public bool Heartbeat { get; set; }
}

public sealed class WorkerExtractParams
{
    public int ArchiveId { get; set; }
    public string? Destination { get; set; }
    public uint[]? Indices { get; set; }
    public bool TestOnly { get; set; }
    public bool Strip { get; set; }
    /// <summary>Explicit A3 policy opt-in; omitted when false so existing frames stay compatible.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowLarge { get; set; }
    public int? ControlId { get; set; }
    public bool Paused { get; set; }
    public bool Canceled { get; set; }
    public bool AskPassword { get; set; }
    public bool AskOverwrite { get; set; }
    public bool ReportProgress { get; set; }
    public bool ReportFileCommitted { get; set; }
    public bool BatchFileCommitted { get; set; }
    /// <summary>Host opts in to the worker's internal progress notifications as a liveness heartbeat.</summary>
    public bool Heartbeat { get; set; }
}

public sealed class WorkerDeleteParams
{
    public string Path { get; set; } = string.Empty;
    public uint[]? Indices { get; set; }
    public string? Password { get; set; }
    public int EncryptHeaders { get; set; } = -1;
    public int? ControlId { get; set; }
    public bool Paused { get; set; }
    public bool Canceled { get; set; }
    public bool ReportProgress { get; set; }
    /// <summary>Host opts in to the worker's internal progress notifications as a liveness heartbeat.</summary>
    public bool Heartbeat { get; set; }
}

public sealed class WorkerRenameParams
{
    public string Path { get; set; } = string.Empty;
    public uint Index { get; set; }
    public string NewRelativePath { get; set; } = string.Empty;
    public string? Password { get; set; }
    public int EncryptHeaders { get; set; } = -1;
    public int? ControlId { get; set; }
    public bool Paused { get; set; }
    public bool Canceled { get; set; }
    public bool ReportProgress { get; set; }
    /// <summary>Host opts in to the worker's internal progress notifications as a liveness heartbeat.</summary>
    public bool Heartbeat { get; set; }
}

public sealed class WorkerOpenParams
{
    public string Path { get; set; } = string.Empty;
    public bool AskPassword { get; set; }
    public int ArchiveId { get; set; }

    /// <summary>0 = automatic/default. Omitted from the wire when 0 so existing frames stay byte-identical.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint CodePage { get; set; }

    /// <summary>Explicit opt-in handler name (for example "PE" or "Chm"); null keeps auto-probing.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Format { get; set; }
}

public sealed class WorkerEntriesParams
{
    public int ArchiveId { get; set; }
    public int Start { get; set; }
    public int Count { get; set; }
}

public sealed class WorkerArchiveIdParams
{
    public int ArchiveId { get; set; }
}

public sealed class WorkerHashParams
{
    public string Path { get; set; } = string.Empty;
    public int Algorithm { get; set; }
}
