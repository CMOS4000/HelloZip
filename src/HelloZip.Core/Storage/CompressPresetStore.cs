using HelloZip.Core.Settings;

namespace HelloZip.Core.Storage;

public sealed class CompressPreset
{
    public const int ComboCount = 12;

    public string Name { get; set; } = string.Empty;
    public string FormatName { get; set; } = "7z";
    public string Volume { get; set; } = string.Empty;

    /// <summary>
    /// Raw user-supplied 7-Zip parameters, persisted verbatim. Version 1.2.0 sometimes stored a
    /// complete generated options string (level=/method=...) here; Core reads and writes it
    /// unchanged so callers can decide whether to treat it as raw parameters.
    /// </summary>
    public string Parameters { get; set; } = string.Empty;

    public bool SfxMode { get; set; }

    /// <summary>Kept for legacy format compatibility only; no new behavior is attached to it.</summary>
    public bool OpenShareForWrite { get; set; }

    public bool DeleteAfterCompressing { get; set; }
    public bool EncryptHeaders { get; set; }

    /// <summary>
    /// Legacy 11 combo slots are 0..10 (format, update mode, level, path mode, method, dictionary,
    /// order, solid, threads, memory use, encryption method); slot 11 is new and empty for legacy entries.
    /// </summary>
    public string[] Combos { get; set; } = CreateEmptyCombos();

    /// <summary>tri-state: null = not specified (serialized as ""), false = "0", true = "1".</summary>
    public bool? StoreMTime { get; set; }
    public bool? StoreCTime { get; set; }
    public bool? StoreATime { get; set; }
    public string SfxModulePath { get; set; } = string.Empty;

    private static string[] CreateEmptyCombos()
    {
        var combos = new string[ComboCount];
        Array.Fill(combos, string.Empty);
        return combos;
    }

    public string BuildSummary()
    {
        var parts = new List<string>();
        void Append(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add(value);
        }
        Append(FormatName);
        Append(Combos.Length > 2 ? Combos[2] : null);
        Append(Combos.Length > 4 ? Combos[4] : null);
        Append(Combos.Length > 5 ? Combos[5] : null);
        Append(Volume);
        return string.Join(" · ", parts);
    }

    public override string ToString() => Name;
}

/// <summary>
/// Stores presets in CompressPresets\Entries as tab-separated fields with backslash escaping.
/// A new entry has 24 fields: the original 8 header fields, 12 combo fields, three tri-state
/// time fields ("", "0", "1") and SfxModulePath. Readers also accept legacy 19-field entries
/// (8 headers + old 11 combos) and 20-field 1.2.0 entries (8 headers + 12 combos).
/// </summary>
public sealed class CompressPresetStore
{
    public const int LegacyFieldCount = 8 + 11;
    public const int Version120FieldCount = 8 + CompressPreset.ComboCount;
    public const int FieldCount = 8 + CompressPreset.ComboCount + 3 + 1;

    private readonly IRegistryBackend _backend;
    private readonly string _keyPath;

    public CompressPresetStore(
        IRegistryBackend backend,
        string root = HelloZipDefaults.RegistryRoot,
        string valueName = "Entries")
    {
        _backend = backend;
        _keyPath = root.TrimEnd('\\') + "\\CompressPresets";
        ValueName = valueName;
    }

    public string ValueName { get; }

    public IReadOnlyList<CompressPreset> Load()
        => Deserialize(_backend.GetString(_keyPath, ValueName) ?? string.Empty);

    public bool Save(IEnumerable<CompressPreset> presets)
        => _backend.SetString(_keyPath, ValueName, Serialize(presets));

    public static IReadOnlyList<CompressPreset> Deserialize(string serialized)
    {
        var result = new List<CompressPreset>();
        foreach (var rawLine in serialized.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
                continue;
            var fields = line.Split('\t').Select(TextFieldCodec.Unescape).ToArray();
            // 19 = pre-1.2.0 legacy (8 headers + 11 combos); 20 = HelloZip 1.2.0
            // (8 headers + 12 combos); 21..23 are treated as 20-field compatible;
            // 24+ adds the three time tri-states and SfxModulePath.
            if (fields.Length < LegacyFieldCount || fields[0].Length == 0)
                continue;
            var preset = new CompressPreset
            {
                Name = fields[0],
                FormatName = fields[1],
                Volume = fields[2],
                Parameters = fields[3],
                SfxMode = fields[4] == "1",
                OpenShareForWrite = fields[5] == "1",
                DeleteAfterCompressing = fields[6] == "1",
                EncryptHeaders = fields[7] == "1",
            };
            var availableCombos = Math.Min(CompressPreset.ComboCount, fields.Length - 8);
            for (var i = 0; i < availableCombos; i++)
                preset.Combos[i] = fields[8 + i];
            if (fields.Length >= FieldCount)
            {
                preset.StoreMTime = ParseTriState(fields[20]);
                preset.StoreCTime = ParseTriState(fields[21]);
                preset.StoreATime = ParseTriState(fields[22]);
                preset.SfxModulePath = fields[23];
            }
            result.Add(preset);
        }
        return result;
    }

    public static string Serialize(IEnumerable<CompressPreset> presets)
    {
        var lines = new List<string>();
        foreach (var preset in presets)
        {
            if (string.IsNullOrEmpty(preset.Name))
                continue;
            var fields = new List<string>(FieldCount)
            {
                TextFieldCodec.Escape(preset.Name),
                TextFieldCodec.Escape(preset.FormatName),
                TextFieldCodec.Escape(preset.Volume),
                TextFieldCodec.Escape(preset.Parameters),
                preset.SfxMode ? "1" : "0",
                preset.OpenShareForWrite ? "1" : "0",
                preset.DeleteAfterCompressing ? "1" : "0",
                preset.EncryptHeaders ? "1" : "0",
            };
            var combos = preset.Combos;
            for (var i = 0; i < CompressPreset.ComboCount; i++)
                fields.Add(TextFieldCodec.Escape(combos is not null && i < combos.Length ? combos[i] : string.Empty));
            fields.Add(FormatTriState(preset.StoreMTime));
            fields.Add(FormatTriState(preset.StoreCTime));
            fields.Add(FormatTriState(preset.StoreATime));
            fields.Add(TextFieldCodec.Escape(preset.SfxModulePath));
            lines.Add(string.Join("\t", fields));
        }
        return string.Join("\n", lines);
    }

    public static int Upsert(List<CompressPreset> presets, CompressPreset item)
    {
        for (var i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].Name, item.Name, StringComparison.OrdinalIgnoreCase))
            {
                presets[i] = item;
                return i;
            }
        }
        presets.Add(item);
        return presets.Count - 1;
    }

    private static bool? ParseTriState(string field)
        => field.Trim() switch
        {
            "0" => false,
            "1" => true,
            _ => null,
        };

    private static string FormatTriState(bool? value)
        => value is null ? string.Empty : value.Value ? "1" : "0";
}
