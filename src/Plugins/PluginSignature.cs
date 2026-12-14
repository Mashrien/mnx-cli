namespace Mash.UI.MNXFile.CLI.Plugins;

/// <summary>Compares bounded header or footer ranges without loading the archive.</summary>
internal static class PluginSignature {
    internal static bool Matches(PluginFormatVersion version, ReadOnlySpan<byte> magic,
        ReadOnlySpan<byte> header, Stream? source) {
        if (!version.MagicFlags.HasFlag(MagicFlags.FromEnd)) {
            if (version.MagicOffset > header.Length) {
                return false;
                }
            return header.Slice(version.MagicOffset).StartsWith(magic);
            }

        // NRG and fixed VHD identify themselves in a footer. Offset is a
        // positive distance back from EOF; never reinterpret it as an RVA.
        if (source is null || !source.CanSeek || version.MagicOffset > source.Length) {
            return false;
            }
        long previousPosition = source.Position;
        try {
            source.Position = source.Length - version.MagicOffset;
            Span<byte> signature = stackalloc byte[64];
            Span<byte> requested = signature.Slice(0, magic.Length);
            int read = source.ReadAtLeast(requested, requested.Length, throwOnEndOfStream: false);
            return read == magic.Length && requested.SequenceEqual(magic);
            }
        finally {
            source.Position = previousPosition;
            }
        }
    }
