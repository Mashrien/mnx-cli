namespace Mash.UI.MNXFile.CLI.Plugins;

/// <summary>The same descriptor checks MNXArchiver 3.0 applies before trusting a module.</summary>
internal static class PluginDescriptorValidation {
    internal static void Validate(PluginFormat format) {
        ValidateReleaseRanges(format.Version, format.MinHostVersion, format.MaxHostVersion);
        ValidateIdentity(format.Id, format.Name);
        ValidateExtensions(format.Extensions);
        ValidateSignatures(format.Versions, format.CurrentVersion);
        }

    private static void ValidateReleaseRanges(string release, string minimumHost, string maximumHost) {
        if (!PluginProtocol.Supports(release, PluginProtocol.MinPluginVersion, PluginProtocol.MaxPluginVersion)) {
            throw new NotSupportedException($"Module release {release} is outside {PluginProtocol.MinPluginVersion}–{PluginProtocol.MaxPluginVersion}.");
            }
        if (!PluginProtocol.Supports(PluginProtocol.HostVersion, minimumHost, maximumHost)
            && !PluginProtocol.Supports("3.0.0", minimumHost, maximumHost)) {
            throw new NotSupportedException($"Module requires MNXArchiver {minimumHost}–{maximumHost}; mnx implements host {PluginProtocol.HostVersion}.");
            }
        }

    private static void ValidateIdentity(string id, string name) {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80) {
            throw new InvalidDataException("The module ID is missing or too long.");
            }
        foreach (char character in id) {
            if (!char.IsAsciiLetterOrDigit(character) && character != '.' && character != '-') {
                throw new InvalidDataException("The module ID may contain letters, digits, periods and hyphens.");
                }
            }
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Any(character => char.IsControl(character) || character == '|')) {
            throw new InvalidDataException("The module name is missing, too long or contains an invalid character.");
            }
        }

    private static void ValidateExtensions(string[] extensions) {
        if (extensions is null || extensions.Length is < 1 or > 16) {
            throw new InvalidDataException("The archive module must declare between 1 and 16 extensions.");
            }
        foreach (string extension in extensions) {
            if (extension is null || extension.Length is < 2 or > 16 || extension[0] != '.' || !extension.Skip(1).All(char.IsAsciiLetterOrDigit)) {
                throw new InvalidDataException("A module extension must start with a period followed by letters or digits.");
                }
            if (extension.Equals(".mnx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".mnq", StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidDataException("The .mnx and .mnq extensions are reserved.");
                }
            }
        }

    private static void ValidateSignatures(PluginFormatVersion[] entries, string currentVersion) {
        if (entries is null || entries.Length is < 1 or > 32) {
            throw new InvalidDataException("The archive module must declare between 1 and 32 archive versions.");
            }
        HashSet<string> versions = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> signatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PluginFormatVersion entry in entries) {
            if (entry is null || !Version.TryParse(entry.Version, out _)) {
                throw new InvalidDataException("The module declared an invalid archive version.");
                }
            if (!versions.Add(entry.Version)) {
                throw new InvalidDataException("The module declared a duplicate archive version.");
                }
            ValidateSignature(entry.MagicHex);
            ValidateSignatureRange(entry);
            if (!signatures.Add($"{entry.MagicFlags}/{entry.MagicOffset}/{entry.MagicHex}")) {
                throw new InvalidDataException("The module declared a duplicate archive signature.");
                }
            }
        if (!versions.Contains(currentVersion)) {
            throw new InvalidDataException("The module's current archive version is not declared.");
            }
        }

    private static void ValidateSignatureRange(PluginFormatVersion signature) {
        if (signature.MagicFlags == MagicFlags.None) {
            if (signature.MagicOffset != 0 || signature.MagicSize != 0) {
                throw new InvalidDataException("Set the explicit-range flag to specify a signature offset or size.");
                }
            return;
            }
        if (signature.MagicFlags != MagicFlags.ExplicitRange
            && signature.MagicFlags != (MagicFlags.ExplicitRange | MagicFlags.FromEnd)) {
            throw new InvalidDataException("The module uses unknown signature flags.");
            }
        if (signature.MagicOffset is < 0 or > 1048576 || signature.MagicSize != signature.MagicHex.Length / 2) {
            throw new InvalidDataException("The signature offset must be 0–1048576 and its size must match the supplied bytes.");
            }
        if (signature.MagicFlags.HasFlag(MagicFlags.FromEnd) && signature.MagicOffset < signature.MagicSize) {
            throw new InvalidDataException("A footer signature must fit before the end of the file.");
            }
        }

    private static void ValidateSignature(string hex) {
        if (hex is null || hex.Length is < 2 or > 128 || hex.Length % 2 != 0 || !hex.All(Uri.IsHexDigit)) {
            throw new InvalidDataException("An archive signature must be 1–64 bytes of paired hexadecimal digits.");
            }
        ReadOnlySpan<byte> signature = Convert.FromHexString(hex);
        if (signature.StartsWith("MNX"u8) || "MNX"u8.StartsWith(signature)) {
            throw new InvalidDataException("MNX archive signatures are reserved for the built-in engine.");
            }
        }
    }
