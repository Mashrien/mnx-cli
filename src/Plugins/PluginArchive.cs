using System.Globalization;
using System.IO.Enumeration;
using Mash.UI.MNXFile.Tools;

namespace Mash.UI.MNXFile.CLI.Plugins;

/// <summary>An archive opened through an MNXArchiver archive module. The module performs all archive I/O.</summary>
internal sealed partial class PluginArchive {
    private sealed record Node(string Path, bool IsDirectory, long Size,
        int? EntryIndex = null, long? Offset = null, long? StoredSize = null);
    private readonly NativeArchiveModule _module;
    private readonly PluginFormatVersion _version;
    private readonly PluginActions _actions;
    private readonly string _path;
    // Slash-separated archive paths without a leading slash; the root is "".
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _folderRecords = new(StringComparer.Ordinal);

    private PluginArchive(NativeArchiveModule module, PluginFormatVersion version, string path, PluginResponse result) {
        _module = module;
        _version = result.ArchiveVersion is null ? version : module.Format.Versions.Single(entry => entry.Version == result.ArchiveVersion);
        _actions = _version.Actions & (result.AvailableActions ?? _version.Actions);
        _path = path;
        PluginEntry[] entries = result.Entries ?? throw new InvalidDataException("The module did not return an archive listing.");
        if (entries.Length > PluginProtocol.MaxEntries) {
            throw new InvalidDataException("The archive listing has too many entries.");
            }
        HashSet<int> entryNumbers = new HashSet<int>();
        long archiveLength = new FileInfo(path).Length;
        foreach (PluginEntry entry in entries) {
            if (entry is null || entry.Size < 0) {
                throw new InvalidDataException("The module returned an invalid entry.");
                }
            ValidateEntryPath(entry.Path);
            if (entry.EntryIndex < 0 || entry.Offset < 0 || entry.StoredSize < 0) {
                throw new InvalidDataException("The module returned negative entry metadata.");
                }
            if (entry.EntryIndex.HasValue && !entryNumbers.Add(entry.EntryIndex.Value)) {
                throw new InvalidDataException("The module returned duplicate entry numbers.");
                }
            if (entry.Offset.HasValue && entry.StoredSize.HasValue
                && entry.Offset.Value > archiveLength - entry.StoredSize.Value) {
                throw new InvalidDataException("The module returned an entry outside the archive.");
                }
            if (entry.IsDirectory) {
                if (entry.Size != 0 || !_folderRecords.Add(entry.Path)) {
                    throw new InvalidDataException("Invalid directory record: " + entry.Path);
                    }
                AddFolders(entry.Path);
                continue;
                }
            if (!_nodes.TryAdd(entry.Path, new Node(entry.Path, false, entry.Size,
                entry.EntryIndex, entry.Offset, entry.StoredSize))) {
                throw new InvalidDataException("Duplicate file or folder in archive: " + entry.Path);
                }
            AddFolders(Parent(entry.Path));
            }
        }

    /// <summary>Opens the file through a plugin when one claims it. Returns null for MNX archives,
    /// missing files and files no module recognizes, which the built-in engine then handles.</summary>
    internal static PluginArchive? TryOpen(string archivePath, CancellationToken cancellation = default) {
        string path = Path.GetFullPath(archivePath);
        if (!File.Exists(path) || IsMnx(path)) {
            return null;
            }
        if (PluginCatalog.Installed.Match(path) is not { } match) {
            return null;
            }
        PluginResponse result = match.Module.Invoke(new PluginRequest { Operation = "open", ArchivePath = path }, cancellation);
        return new PluginArchive(match.Module, match.Version, path, result);
        }

    private static bool IsMnx(string path) {
        Span<byte> magic = stackalloc byte[3];
        using FileStream input = File.OpenRead(path);
        return input.ReadAtLeast(magic, 3, throwOnEndOfStream: false) == 3 && magic.SequenceEqual("MNX"u8);
        }

    private void AddFolders(string path) {
        while (path.Length > 0) {
            if (_nodes.TryGetValue(path, out Node? existing)) {
                if (!existing.IsDirectory) {
                    throw new InvalidDataException("An archive file also appears as a folder: " + path);
                    }
                return;
                }
            _nodes.Add(path, new Node(path, true, 0));
            path = Parent(path);
            }
        }

    private static string Parent(string path) {
        int separator = path.LastIndexOf('/');
        return separator < 0 ? "" : path[..separator];
        }

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static void ValidateEntryPath(string path) {
        if (string.IsNullOrEmpty(path) || path.Length > PluginProtocol.MaxPathCharacters
            || path.Any(character => char.IsControl(character) || character is '\\' or ':')) {
            throw new InvalidDataException("The archive entry path is empty, too long or has an invalid character.");
            }
        string[] components = path.Split('/');
        if (components.Length > PluginProtocol.MaxPathDepth
            || components.Any(component => component.Length == 0 || component.Length > PluginProtocol.MaxPathComponent || component is "." or "..")) {
            throw new InvalidDataException("The archive entry path has an unsafe component: " + path);
            }
        }

    private static string Normalize(string requested) {
        string path = (OperatingSystem.IsWindows() ? requested.Replace('\\', '/') : requested).Trim('/');
        return path == "." ? "" : path;
        }

    private Node Resolve(string requested) {
        string path = Normalize(requested);
        if (path.Length == 0) {
            return new Node("", true, 0);
            }
        return _nodes.TryGetValue(path, out Node? node) ? node : throw new FileNotFoundException($"No archive entry named '{requested}'.");
        }

    private IEnumerable<Node> Descendants(string folder) {
        string prefix = folder.Length == 0 ? "" : folder + "/";
        return _nodes.Values.Where(node => node.Path.StartsWith(prefix, StringComparison.Ordinal));
        }

    internal int List(string? folder, bool recursive, EntryRange? range = null) {
        string selected = "";
        if (folder is not null) {
            Node node = Resolve(folder);
            if (!node.IsDirectory) {
                throw new ArgumentException($"'{folder}' is not an archive directory.");
                }
            selected = node.Path;
            }
        IEnumerable<Node> entries = recursive ? Descendants(selected) : _nodes.Values.Where(node => Parent(node.Path) == selected);
        if (range.HasValue) {
            ValidateRange(range.Value);
            // Native slots address files across the catalogue, including nested paths.
            entries = Descendants(selected).Where(node => range.Value.Contains(node.EntryIndex));
            recursive = true;
            }
        return Print(entries, recursive, folder is null ? null : "/" + selected, "entries");
        }

    private void ValidateRange(EntryRange range) {
        int highest = _nodes.Values.Select(node => node.EntryIndex ?? -1).DefaultIfEmpty(-1).Max();
        if (highest < 0) {
            throw new NotSupportedException("This provider does not supply native entry numbers for --erange.");
            }
        if (range.Last > highest) {
            throw new ArgumentOutOfRangeException(nameof(range), $"The last native entry number is {highest}.");
            }
        }

    internal int Search(string text) {
        return Print(_nodes.Values.Where(node => Name(node.Path).Contains(text, StringComparison.OrdinalIgnoreCase)), true, null, "matches");
        }

    private static int Print(IEnumerable<Node> selected, bool recursive, string? heading, string countNoun) {
        Node[] entries = selected.OrderBy(node => node.Path, StringComparer.Ordinal).ToArray();
        int nameWidth = Math.Max(20, entries.Select(node => ListDisplay.DisplayPath(Name(node.Path)).Length).DefaultIfEmpty(0).Max());
        int byteWidth = Math.Max(14, entries.Select(node => node.Size.ToString(CultureInfo.InvariantCulture).Length).DefaultIfEmpty(0).Max());
        Console.WriteLine();
        if (heading is not null) {
            Console.WriteLine(ListDisplay.DisplayPath(heading));
            }
        bool showOffsets = entries.Any(node => node.Offset.HasValue || node.EntryIndex.HasValue);
        if (showOffsets) {
            Console.WriteLine("     Entry      Archive offset    Stored bytes  Entry details");
            }
        foreach (Node node in entries) {
            if (showOffsets) {
                string number = node.EntryIndex?.ToString(CultureInfo.InvariantCulture) ?? "-";
                string offset = node.Offset.HasValue ? "0x" + node.Offset.Value.ToString("X16", CultureInfo.InvariantCulture) : "-";
                string stored = node.StoredSize?.ToString(CultureInfo.InvariantCulture) ?? "-";
                Console.Write($"{number.PadLeft(10)}  {offset.PadLeft(18)}  {stored.PadLeft(14)}  ");
                }
            Console.WriteLine(ListDisplay.Row(node.IsDirectory, ListDisplay.DisplayPath(Name(node.Path)), (ulong)node.Size, null,
                nameWidth, byteWidth, recursivePath: recursive ? PathCompression.CompressPath(node.Path) : null));
            }
        Console.WriteLine($"{entries.Length} {countNoun}.");
        return 0;
        }

    internal int Info() {
        PluginFormat format = _module.Format;
        int files = _nodes.Values.Count(node => !node.IsDirectory);
        long bytes = _nodes.Values.Where(node => !node.IsDirectory).Sum(node => node.Size);
        Console.WriteLine($"Archive:       {_path}");
        Console.WriteLine($"Format:        {format.Name} {_version.Version} (plugin {format.Id} {format.Version})");
        Console.WriteLine($"Module:        {_module.LibraryPath}");
        Console.WriteLine($"Files/dirs:    {files}/{_nodes.Count - files}");
        Console.WriteLine($"Content:       {bytes:N0} bytes");
        Console.WriteLine($"On disk:       {new FileInfo(_path).Length:N0} bytes");
        Console.WriteLine($"Operations:    {_actions}");
        return 0;
        }

    /// <summary>Extracts one entry to DEST (a file, or a folder's contents), or a selection list under DEST keeping archive paths.</summary>
    internal int Extract(string? selection, string entry, string destination, bool overwrite, EntryRange? range = null) {
        if ((_actions & PluginActions.Extract) == 0) {
            throw new NotSupportedException($"The {_module.Format.Name} module cannot extract format version {_version.Version}.");
            }
        string target = Path.GetFullPath(destination);
        List<PluginOutput> outputs = new List<PluginOutput>();
        if (range.HasValue) {
            ValidateRange(range.Value);
            foreach (Node node in _nodes.Values.Where(node => range.Value.Contains(node.EntryIndex))) {
                string output = Path.Combine(target, node.Path.Replace('/', Path.DirectorySeparatorChar));
                outputs.Add(new PluginOutput(node.Path, output));
                }
            }
        else if (selection is null) {
            Node node = Resolve(entry);
            if (node.IsDirectory) {
                AddTree(node, target, outputs, includeSelf: false);
                }
            else {
                outputs.Add(new PluginOutput(node.Path, target));
                }
            }
        else {
            foreach (Node node in Select(selection)) {
                AddTree(node, Path.Combine(target, node.Path.Replace('/', Path.DirectorySeparatorChar)), outputs, includeSelf: true);
                }
            }
        PrepareOutputs(outputs, overwrite);

        using CancellationTokenSource cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, args) => {
            args.Cancel = true;
            cancel.Cancel();
            };
        Console.CancelKeyPress += onCancel;
        try {
            if (outputs.Count > 0) {
                _module.Invoke(new PluginRequest {
                    Operation = "extract", ArchivePath = _path, Outputs = outputs.ToArray(), Overwrite = overwrite,
                    }, cancel.Token);
                }
            }
        finally {
            Console.CancelKeyPress -= onCancel;
            }
        Console.WriteLine($"Extracted {outputs.Count(output => !output.IsDirectory)} file(s) to {target}.");
        return 0;
        }

    private List<Node> Select(string selection) {
        List<Node> selected = new List<Node>();
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in ExtractionList.Parse(selection)) {
            string path = Normalize(name);
            if (!path.Contains('*')) {
                Node node = Resolve(name);
                if (seen.Add(node.Path)) {
                    selected.Add(node);
                    }
                continue;
                }
            string folder = Parent(path);
            string pattern = Name(path);
            if (folder.Contains('*')) {
                throw new ArgumentException("Use * in the final path component, such as folder/* or folder/*.png.");
                }
            Node[] matches = _nodes.Values.Where(node => Parent(node.Path) == folder
                && FileSystemName.MatchesSimpleExpression(pattern, Name(node.Path), ignoreCase: false)).ToArray();
            if (matches.Length == 0) {
                throw new FileNotFoundException("No archive entries match '" + name + "'.");
                }
            selected.AddRange(matches.Where(node => seen.Add(node.Path)));
            }
        // A selected folder already includes its descendants.
        return selected.Where(node => !selected.Any(other => other.IsDirectory && !ReferenceEquals(other, node)
            && (other.Path.Length == 0 || node.Path.StartsWith(other.Path + "/", StringComparison.Ordinal)))).ToList();
        }

    private void AddTree(Node root, string output, List<PluginOutput> outputs, bool includeSelf) {
        if (!root.IsDirectory) {
            outputs.Add(new PluginOutput(root.Path, output));
            return;
            }
        if ((includeSelf && root.Path.Length > 0) || _folderRecords.Contains(root.Path)) {
            outputs.Add(new PluginOutput(root.Path, output, true));
            }
        int skip = root.Path.Length == 0 ? 0 : root.Path.Length + 1;
        foreach (Node node in Descendants(root.Path)) {
            string relative = node.Path[skip..].Replace('/', Path.DirectorySeparatorChar);
            if (!node.IsDirectory) {
                outputs.Add(new PluginOutput(node.Path, Path.Combine(output, relative)));
                }
            else if (_folderRecords.Contains(node.Path)) {
                outputs.Add(new PluginOutput(node.Path, Path.Combine(output, relative), true));
                }
            }
        }

    private void PrepareOutputs(List<PluginOutput> outputs, bool overwrite) {
        StringComparer comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<string> seen = new HashSet<string>(comparison);
        foreach (PluginOutput output in outputs) {
            if (!seen.Add(output.Destination)) {
                throw new IOException("Selected entries share an extraction destination: " + output.Destination);
                }
            if (comparison.Equals(output.Destination, _path)) {
                throw new IOException("Extraction cannot overwrite the archive itself.");
                }
            FileAttributes attributes;
            try {
                attributes = File.GetAttributes(output.Destination);
                }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) {
                continue;
                }
            bool directory = (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
            if (output.IsDirectory && directory) {
                continue;
                }
            if (output.IsDirectory || (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) {
                throw new IOException("A folder or link conflicts with this extraction destination: " + output.Destination);
                }
            if (!overwrite) {
                throw new IOException("Output exists; use --overwrite to replace it: " + output.Destination);
                }
            }
        }

    /// <summary>The module format claiming a non-MNX file, without asking the module to open it.</summary>
    internal static PluginFormat? FormatOf(string archivePath) {
        string path = Path.GetFullPath(archivePath);
        return File.Exists(path) && !IsMnx(path) ? PluginCatalog.Installed.Match(path)?.Module.Format : null;
        }
    }
