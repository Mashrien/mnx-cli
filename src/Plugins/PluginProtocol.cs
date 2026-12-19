using System.Text.Json.Serialization;

namespace Mash.UI.MNXFile.CLI.Plugins;

// Mirrors MNXArchiver 3.0's archive-module protocol (plugins/include/mnx_plugin.h, ABI 1).

[Flags]
internal enum PluginActions : uint {
    None = 0,
    Extract = 1 << 0,
    Add = 1 << 1,
    Replace = 1 << 2,
    Create = 1 << 3,
    Delete = 1 << 4,
    ReadEntry = 1 << 5,
    StreamEntry = 1 << 6,
    }

[Flags]
internal enum MagicFlags : byte {
    None          = 0,
    ExplicitRange = 1 << 0,
    FromEnd       = 1 << 1,
    }

internal sealed record PluginFormatVersion(string Version, string MagicHex, PluginActions Actions,
    MagicFlags MagicFlags = MagicFlags.None, int MagicOffset = 0, int MagicSize = 0);
internal sealed record PluginFormat(string Id, string Name, string Version, string MinHostVersion, string MaxHostVersion,
    string[] Extensions, PluginFormatVersion[] Versions, string CurrentVersion, PluginCommand[]? Commands = null);
internal sealed record PluginCommand(string Name, string Description, int ApiVersion = 1);
internal sealed record PluginEntry(string Path, long Size, bool IsDirectory = false,
    int? EntryIndex = null, long? Offset = null, long? StoredSize = null);
internal sealed record PluginOutput(string EntryPath, string Destination, bool IsDirectory = false);

internal sealed record PluginRequest {
    public string Operation { get; init; } = "";
    public string HostVersion { get; init; } = "";
    public string MinPluginVersion { get; init; } = "";
    public string MaxPluginVersion { get; init; } = "";
    public string? ArchivePath { get; init; }
    public string? Folder { get; init; }
    public string[]? Sources { get; init; }
    public string? EntryPath { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EntrySize { get; init; }
    public string[]? EntryPaths { get; init; }
    public PluginOutput[]? Outputs { get; init; }
    public bool Overwrite { get; init; }
    public string? Command { get; init; }
    public string[]? Arguments { get; init; }
    }

internal sealed record PluginResponse {
    public string? Error { get; init; }
    public bool Cancelled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BytesRead { get; init; }
    public PluginActions? AvailableActions { get; init; }
    public string? ArchiveVersion { get; init; }
    public PluginFormat? Format { get; init; }
    public PluginEntry[]? Entries { get; init; }
    }

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PluginRequest))]
[JsonSerializable(typeof(PluginResponse))]
internal partial class PluginJson : JsonSerializerContext { }

internal static class PluginProtocol {
    internal const uint AbiVersion = 1;
    internal const int MaxMessageBytes = 64 * 1024 * 1024;
    internal const int MaxEntries = 250_000;
    internal const int MaxPathCharacters = 4096;
    internal const int MaxPathDepth = 128;
    internal const int MaxPathComponent = 255;
    // Modules check the host release against their MNXArchiver range. mnx implements
    // the MNXArchiver 3.0 host contract, so it reports that release rather than its own.
    internal const string HostVersion = "3.1.0";
    internal const string MinPluginVersion = "1.0.0";
    internal const string MaxPluginVersion = "2.1.999.65535";

    // The newer host retains the original request and stream ABI for older modules.
    internal static string CompatibleHostVersion(PluginFormat format) {
        foreach (string supported in new[] { HostVersion, "3.0.0" }) {
            if (Supports(supported, format.MinHostVersion, format.MaxHostVersion)) {
                return supported;
                }
            }
        throw new NotSupportedException($"Module requires MNXArchiver {format.MinHostVersion}–{format.MaxHostVersion}.");
        }

    internal static bool Supports(string value, string minimum, string maximum) {
        return Version.TryParse(value, out Version? version)
            && Version.TryParse(minimum, out Version? first)
            && Version.TryParse(maximum, out Version? last)
            && version >= first && version <= last;
        }
    }
