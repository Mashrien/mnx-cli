using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Mash.UI.MNXFile.CLI.Plugins;

/// <summary>Discovers MNXArchiver archive modules from the same directories as mnx-gui.</summary>
internal sealed class PluginCatalog {
    private static readonly Lazy<PluginCatalog> _installed = new(DiscoverInstalled);
    internal static PluginCatalog Installed => _installed.Value;
    internal IReadOnlyList<NativeArchiveModule> Modules { get; }
    internal IReadOnlyList<string> Providers { get; }
    internal IReadOnlyList<string> Issues { get; }
    internal IReadOnlyList<string> Directories { get; }
    private readonly int _headerLength;

    private PluginCatalog(List<string> directories, List<NativeArchiveModule> modules, List<string> providers, List<string> issues) {
        Directories = directories;
        Modules = modules;
        Providers = providers;
        Issues = issues;
        _headerLength = Math.Max(4, modules.Select(module => module.SignatureLength).DefaultIfEmpty().Max());
        }

    internal static string? UserDirectory() {
        string? root = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
            : Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        // Never discover executable modules relative to the working directory.
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root)) {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.IsPathFullyQualified(profile)) {
                return null;
                }
            root = Path.Combine(profile, ".config");
            }
        return Path.Combine(root, "mnxarchiver", "plugins");
        }

    private static PluginCatalog DiscoverInstalled() {
        List<string> directories = new List<string>();
        if (UserDirectory() is { } user) {
            // A CLI override can be updated without changing a GUI's older provider.
            directories.Add(Path.Combine(user, "cli"));
            directories.Add(user);
            }
        if (OperatingSystem.IsLinux()) {
            directories.Add("/usr/lib/mnxarchiver/plugins");
            }
        return Discover(directories);
        }

    internal static PluginCatalog Discover(List<string> directories) {
        List<NativeArchiveModule> modules = new List<NativeArchiveModule>();
        List<string> providers = new List<string>();
        List<string> issues = new List<string>();
        // A user's copy takes precedence over a packaged module of the same file name.
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in directories) {
            try {
                if (!Directory.Exists(directory)) {
                    continue;
                    }
                foreach (string path in ExtensionFiles(directory)) {
                    if (!names.Add(Path.GetFileName(path))) {
                        continue;
                        }
                    try {
                        Load(path, modules, providers);
                        }
                    catch (Exception error) {
                        issues.Add(Path.GetFileName(path) + ": " + error.Message);
                        }
                    }
                }
            catch (Exception error) {
                issues.Add(directory + ": " + error.Message);
                }
            }
        return new PluginCatalog(directories, modules, providers, issues);
        }

    private static IEnumerable<string> ExtensionFiles(string directory) {
        string nativeSuffix = OperatingSystem.IsWindows() ? ".dll" : ".so";
        return Directory.EnumerateFiles(directory)
            .Where(path => IsMnxPlugin(path) || Path.GetExtension(path).Equals(nativeSuffix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(IsMnxPlugin)
            .ThenBy(path => path, StringComparer.Ordinal);
        }

    private static bool IsMnxPlugin(string path) {
        return Path.GetExtension(path).Equals(".mnxp", StringComparison.OrdinalIgnoreCase);
        }

    private static void Load(string path, List<NativeArchiveModule> modules, List<string> providers) {
        RequireNativeLibrary(path);
        nint library = NativeLibrary.Load(path, typeof(PluginCatalog).Assembly,
            DllImportSearchPath.SafeDirectories | DllImportSearchPath.UseDllDirectoryForDependencies);
        // Image and video preview providers are GUI-only; mnx has no use for them.
        if (NativeLibrary.TryGetExport(library, "mnx_image_provider_abi_version", out _)
            || NativeLibrary.TryGetExport(library, "mnx_video_provider_abi_version", out _)) {
            providers.Add(Path.GetFileName(path));
            return;
            }
        NativeArchiveModule module = new NativeArchiveModule(path, library);
        if (modules.Any(existing => existing.Format.Id == module.Format.Id)) {
            throw new InvalidDataException("A module with the same ID is already installed.");
            }
        modules.Add(module);
        }

    private static void RequireNativeLibrary(string path) {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) {
            throw new InvalidDataException("Plugin libraries must be regular files.");
            }
        if (new FileInfo(path).Length < 20) {
            throw new InvalidDataException("Plugin library header is too short.");
            }

        using FileStream stream = File.OpenRead(path);
        Architecture architecture = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows()) {
            using PEReader reader = new(stream);
            Machine machine = architecture switch {
                Architecture.X64 => Machine.Amd64,
                Architecture.Arm64 => Machine.Arm64,
                Architecture.X86 => Machine.I386,
                _ => Machine.Unknown,
                };
            if (reader.PEHeaders.PEHeader is null || reader.HasMetadata
                || machine == Machine.Unknown || reader.PEHeaders.CoffHeader.Machine != machine) {
                throw new InvalidDataException("Expected a native plugin for this process architecture.");
                }
            if ((reader.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) == 0) {
                throw new NotSupportedException("Executable-image plugins load only in mnx-gui; mnx needs a DLL build.");
                }
            return;
            }

        Span<byte> header = stackalloc byte[20];
        stream.ReadExactly(header);
        ushort elfMachine = architecture switch {
            Architecture.X64 => 62,
            Architecture.Arm64 => 183,
            Architecture.X86 => 3,
            Architecture.Arm => 40,
            _ => 0,
            };
        if (!header.StartsWith(new byte[] { 0x7f, 0x45, 0x4c, 0x46 }) || header[4] != (IntPtr.Size == 8 ? 2 : 1)
            || header[5] != 1 || header[6] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) != 3
            || elfMachine == 0 || BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) != elfMachine) {
            throw new InvalidDataException("Expected a native ELF shared library for this process architecture.");
            }
        }

    /// <summary>The module whose signature best matches the file, or null. Throws on a tie,
    /// or when a module claims the extension but no installed module recognizes the header.</summary>
    internal (NativeArchiveModule Module, PluginFormatVersion Version)? Match(string path) {
        byte[] headerBuffer = new byte[_headerLength];
        Span<byte> header = headerBuffer;
        using FileStream input = File.OpenRead(path);
        int length = input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

        (NativeArchiveModule, PluginFormatVersion)? best = null;
        string extension = Path.GetExtension(path);
        bool bestClaimsExtension = false;
        int bestLength = 0;
        bool ambiguous = false;
        foreach (NativeArchiveModule module in Modules) {
            if (module.Match(header[..length], input) is not { } match) {
                continue;
                }
            bool claimsExtension = module.Format.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
            if (match.Length > bestLength || match.Length == bestLength && claimsExtension && !bestClaimsExtension) {
                best = (module, match.Version);
                bestLength = match.Length;
                bestClaimsExtension = claimsExtension;
                ambiguous = false;
                }
            else if (match.Length == bestLength && claimsExtension == bestClaimsExtension) {
                ambiguous = true;
                }
            }
        if (ambiguous) {
            throw new InvalidDataException("More than one installed plugin claims this archive signature.");
            }
        if (best is null && Modules.Any(module => module.Format.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))) {
            string details = Issues.Count == 0 ? "" : " Rejected modules: " + string.Join("; ", Issues.Take(5));
            throw new NotSupportedException("No compatible plugin recognizes this archive's header/version." + details);
            }
        return best;
        }
    }
