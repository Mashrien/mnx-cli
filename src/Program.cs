using static MNX.Tools.FileSystem;
using static MNX.Archive;
using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using MNX;
using Mash.UI.MNXFile.CLI.Plugins;
using Mash.UI.MNXFile.Tools;
using DiskFile = System.IO.File;

namespace Mash.UI.MNXFile.CLI;

internal sealed class CommandApplication {
    private const long MiB = 1024L * 1024;
    private readonly Archive? _activeArchive;
    private readonly Guid _parentDirectory;
    public CommandApplication(Archive? activeArchive = null, Guid parentDirectory = default) {
        _activeArchive = activeArchive;
        _parentDirectory = parentDirectory;
        }

    public int Run(string[] args) {
        if (args.Length == 0 || args[0] is "--help" or "-h") {
            Usage();
            return args.Length == 1 ? 0 : 1;
            }

        try {
            string command = args[0];
            if (!command.StartsWith("--", StringComparison.Ordinal)) {
                throw new ArgumentException("Commands require the -- prefix. Run 'mnx --help' for usage.");
                }
            return command.Substring(2).ToLowerInvariant() switch {
                "create" => Create(Parse(args, "compression", "level", "layout", "chunk-size", "password-env")),
                "add" => Add(Parse(args, "password-env")),
                "resume" => Resume(Parse(args, "password-env")),
                "compare" => Compare(Parse(args, "password-env")),
                "list" => List(Parse(args, "password-env", "ids", "recursive", "erange")),
                "search" => Search(Parse(args, "password-env", "ids")),
                "info" => Info(Parse(args, "password-env")),
                "verify" => Verify(Parse(args, "password-env")),
                "extract" => Extract(Parse(args, "password-env", "overwrite", "extlist", "erange", "drange")),
                "range" or "drange" => Range(Parse(args, "password-env", "overwrite")),
                "delete" => Delete(Parse(args, "password-env")),
                "compact" => Compact(Parse(args, "password-env")),
                "plugins" => ListPlugins(Parse(args)),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'. Run 'mnx --help' for usage.")};
            }
        catch (Exception error) {
            Console.Error.WriteLine($"error: {error.Message}");
            if (Environment.GetEnvironmentVariable("MNX_CLI_TRACE") == "1") {
                Console.Error.WriteLine(error);
                }

            return 1;
            }
        }

    private static int Create(Arguments args) {
        using Archive archive = CreateArchive(args);
        Console.WriteLine($"Created {archive.ArchivePath} ({archive.Compression}, level {archive.CompressionLevel}, " + $"layout {archive.CompressionLayout}, chunk {archive.ChunkSize:N0}, " + $"encrypted: {archive.IsEncrypted}).");
        return 0;
        }

    internal static Archive CreateArchive(Arguments args, string? password = null) {
        args.Require(1, 1);
        string path = Path.GetFullPath(args.Positionals[0]);
        ArchiveCompression codec = ParseCompression(args.Get("compression") ?? "none");
        Archive archive = new Archive();
        try {
            archive.Options.ChunkSize = args.Get("chunk-size") is { } chunkSize ? int.Parse(chunkSize, CultureInfo.InvariantCulture) : 32768;
            archive.Options.Compression = codec;
            archive.Options.CompressionLayout = (args.Get("layout") ?? "continuous").ToLowerInvariant() switch {
                "continuous" => ArchiveCompressionLayout.Continuous,
                "chunked" => ArchiveCompressionLayout.IndependentChunks,
                _ => throw new ArgumentException("Compression layout must be continuous or chunked.")};
            archive.Options.CompressionLevel = args.Get("level") is { } level ? int.Parse(level, CultureInfo.InvariantCulture) : codec is ArchiveCompression.Snappy or ArchiveCompression.LZ4 ? 0 : 4;
            archive.Create(new FileInfo(path), password ?? Password(args));
            return archive;
            }
        catch {
            archive.Dispose();
            throw;
            }
        }

    private int Add(Arguments args) {
        args.Require(2, int.MaxValue);
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        string[] inputs = args.Positionals.Skip(1).Select(Path.GetFullPath).Where(path => !IsLink(new FileInfo(path))).ToArray();
        CheckInputs(archive, inputs, _parentDirectory);
        archive.Options.OverrideByDefault = false;
        archive.Options.ProgressReportFrequency = 1000;
        using ProgressDisplay progress = new ProgressDisplay("add");
        foreach (string path in inputs) {
            ReturnCode queued = DiskFile.Exists(path) ? archive.Queue_AddFile(new FileInfo(path), _parentDirectory) : archive.Queue_AddDirectory(new DirectoryInfo(path), _parentDirectory);
            RequireSuccess(queued, "queue");
            }

        FileQueueItem[] items = archive.FileQueue.ToArray();
        int totalFiles = items.Count(item => !item.IsDirectory);
        long totalBytes = 0;
        foreach (FileQueueItem item in items) {
            if (!item.IsDirectory) {
                totalBytes = checked(totalBytes + (long)item.Length);
                }
            }

        progress.Configure(totalBytes, totalFiles);
        int itemIndex = 0;
        lease.OnProgress((_, report) => {
            if (itemIndex < items.Length && !items[itemIndex].IsDirectory) {
                progress.AdvanceFile(report.BytesComplete);
                }
            });
        Stopwatch? timer = Stopwatch.StartNew();
        RequireSuccess(archive.ProcessAddQueue((_, _, phase, _) => {
            FileQueueItem item = items[itemIndex];
            if (phase == 0 && !item.IsDirectory) {
                progress.StartFile(item.SourcePath, (long)item.Length);
                }

            if (phase == 1) {
                if (!item.IsDirectory) {
                    progress.CompleteFile();
                    }

                itemIndex++;
                }

            return false;
            }), "add");
        progress.Finish();
        Console.WriteLine($"Added {args.Positionals.Count - 1} input(s) in {timer.Elapsed}; " + $"archive size {Size(new FileInfo(archive.ArchivePath!).Length)}.");
        return 0;
        }

    private static int Resume(Arguments args) {
        args.Require(1, 2);
        FileInfo queueFile = new FileInfo(args.Positionals[0]);
        QueuePayload? saved = RemainingQueue.Read(queueFile);
        string archivePath = args.Positionals.Count == 2 ? Path.GetFullPath(args.Positionals[1]) : RemainingQueue.LocateArchive(queueFile, saved);
        string? password = Password(args) ?? ResumePassword.Read(queueFile, archivePath);
        using Archive archive = new Archive().Open(archivePath, password);
        archive.Options.OverrideByDefault = false;
        archive.Options.ProgressReportFrequency = 1000;
        archive.LoadRemainingQueue(queueFile);
        archive.ConsumeResumeKey(queueFile);
        FileQueueItem[]? items = archive.FileQueue.ToArray();
        using ProgressDisplay progress = new ProgressDisplay("resume");
        progress.Configure(
            items.Where(item => !item.IsDirectory).Sum(item => checked((long)item.Length)),
            items.Count(item => !item.IsDirectory)
            );
        int index = 0;
        int stop = 0;
        ConsoleCancelEventHandler onCancel = (_, args) => {
            args.Cancel = true;
            Interlocked.Exchange(ref stop, 1);
            };
        Console.CancelKeyPress += onCancel;
        archive.ProgressReport += (_, report) => {
            if (index < items.Length && !items[index].IsDirectory) {
                progress.AdvanceFile(report.BytesComplete);
                }
            };
        try {
            ReturnCode result = archive.ProcessAddQueue((_, _, phase, _) => {
                if (phase == 0) {
                    if (Volatile.Read(ref stop) != 0) {
                        return true;
                        }

                    if (!items[index].IsDirectory) {
                        progress.StartFile(items[index].SourcePath, checked((long)items[index].Length));
                        }
                    }
                else {
                    if (!items[index].IsDirectory) {
                        progress.CompleteFile();
                        }

                    index++;
                    }

                return Volatile.Read(ref stop) != 0;
                });
            if (Volatile.Read(ref stop) != 0) {
                string remaining = RemainingQueue.Save(archivePath, archive.FileQueue);
                Console.WriteLine("Stopped after the current file. Remaining queue: " + remaining);
                return 130;
                }

            RequireSuccess(result, "resume");
            progress.Finish();
            RemainingQueue.MarkCompleted(queueFile);
            Console.WriteLine("Resume complete: " + archivePath);
            return 0;
            }
        finally {
            Console.CancelKeyPress -= onCancel;
            }
        }

    private int Compare(Arguments args) {
        args.Require(2, int.MaxValue);
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        Dictionary<Guid, string>? paths = Paths(archive);
        Dictionary<string, VFile>? byPath = archive.Files.ToDictionary(file => paths[file.FileID], file => file, StringComparer.Ordinal);
        string[] inputs = args.Positionals.Skip(1).Select(Path.GetFullPath).Where(path => !IsLink(new FileInfo(path))).ToArray();
        string[] roots = inputs.Select(path => Path.GetFileName(Path.TrimEndingDirectorySeparator(path))).Distinct(StringComparer.Ordinal).ToArray();
        VFile[] selected = byPath.Where(pair => roots.Any(root => pair.Key == root || pair.Key.StartsWith(root + "/", StringComparison.Ordinal))).Select(pair => pair.Value).Where(file => !file.IsDirectory).ToArray();
        long totalBytes = 0;
        foreach (VFile file in selected) {
            totalBytes = checked(totalBytes + (long)file.SizeOriginal);
            }

        using ProgressDisplay progress = new ProgressDisplay("compare", totalBytes, selected.Length);
        HashSet<string> expected = new HashSet<string>(StringComparer.Ordinal);
        long comparedBytes = 0;
        int comparedFiles = 0;
        Stopwatch? timer = Stopwatch.StartNew();
        foreach (string input in inputs) {
            string source = Path.GetFullPath(input);
            string rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
            if (DiskFile.Exists(source)) {
                CompareFile(archive, byPath, expected, source, rootName, progress);
                comparedBytes += new FileInfo(source).Length;
                comparedFiles++;
                }
            else if (Directory.Exists(source)) {
                CompareDirectory(archive, byPath, expected, source, rootName, ref comparedFiles, ref comparedBytes, progress);
                }
            else {
                throw new FileNotFoundException($"Input does not exist: {source}");
                }
            }

        foreach (string root in roots) {
            foreach (string stored in byPath.Keys.Where(path => path == root || path.StartsWith(root + "/", StringComparison.Ordinal))) {
                if (!expected.Contains(stored)) {
                    throw new InvalidDataException($"Archive contains an extra entry: {stored}");
                    }
                }
            }

        progress.Finish();
        Console.WriteLine($"PASS: {comparedFiles:N0} real file(s), {Size(comparedBytes)} " + $"compared byte for byte in {timer.Elapsed}.");
        return 0;
        }

    private static void CheckInputs(Archive archive, string[] inputs, Guid parentDirectory = default) {
        HashSet<string> rootNames = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? storedNames = archive.Files.Where(file => file.OwnerID == (parentDirectory == Guid.Empty ? archive.RootDirectoryId : parentDirectory)).Select(file => file.Name).ToHashSet(StringComparer.Ordinal);
        foreach (string path in inputs) {
            if (!DiskFile.Exists(path) && !Directory.Exists(path)) {
                throw new FileNotFoundException($"Input does not exist: {path}");
                }

            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (string.IsNullOrEmpty(name) || name is "." or ".." || System.Text.Encoding.UTF8.GetByteCount(name) > ushort.MaxValue) {
                throw new ArgumentException($"Invalid root name for archive entry: {name}");
                }

            if (!rootNames.Add(name)) {
                throw new IOException($"Two inputs have the same root name: {name}");
                }

            if (storedNames.Contains(name)) {
                throw new IOException($"Archive already contains {name}; add will not replace existing entries.");
                }

            if (Directory.Exists(path) && IsInside(path, archive.ArchivePath!)) {
                throw new IOException("The archive is inside an input directory; move it outside before adding.");
                }
            }

        for (int i = 0; i < inputs.Length; i++) {
            for (int j = i + 1; j < inputs.Length; j++) {
                if ((Directory.Exists(inputs[i]) && IsInside(inputs[i], inputs[j])) || (Directory.Exists(inputs[j]) && IsInside(inputs[j], inputs[i]))) {
                    throw new IOException("Input paths overlap; choose each source file or directory only once.");
                    }
                }
            }
        }

    private static bool IsInside(string parent, string candidate) {
        string relative = Path.GetRelativePath(parent, candidate);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        }

    private static void CompareDirectory(
        Archive archive,
        Dictionary<string, VFile> byPath,
        HashSet<string> expected,
        string source,
        string rootName,
        ref int comparedFiles,
        ref long comparedBytes,
        ProgressDisplay progress
        ) {
        Stack<string> pending = new Stack<string>();
        pending.Push(source);
        while (pending.Count > 0) {
            string directory = pending.Pop();
            if (IsLink(new DirectoryInfo(directory))) {
                continue;
                }

            string relative = ArchivePath(Path.GetRelativePath(source, directory));
            string stored = relative == "." ? rootName : rootName + "/" + relative;
            ExpectEntry(byPath, expected, stored, true);
            foreach (string child in Directory.EnumerateDirectories(directory)) {
                pending.Push(child);
                }

            foreach (string file in Directory.EnumerateFiles(directory)) {
                if (IsLink(new FileInfo(file))) {
                    continue;
                    }

                string fileRelative = ArchivePath(Path.GetRelativePath(source, file));
                CompareFile(archive, byPath, expected, file, rootName + "/" + fileRelative, progress);
                comparedBytes += new FileInfo(file).Length;
                comparedFiles++;
                }
            }
        }

    private static void CompareFile(
        Archive archive,
        Dictionary<string, VFile> byPath,
        HashSet<string> expected,
        string sourcePath,
        string storedPath,
        ProgressDisplay progress
        ) {
        VFile entry = ExpectEntry(byPath, expected, storedPath, false);
        using FileStream source = DiskFile.OpenRead(sourcePath);
        using Stream stored = archive.OpenRead(entry.FileID);
        if ((ulong)source.Length != entry.SizeOriginal || stored.Length != source.Length) {
            throw new InvalidDataException($"Size differs: {storedPath} " + $"(source {source.Length:N0}, archive {entry.SizeOriginal:N0}).");
            }

        progress.StartFile(storedPath, source.Length);
        byte[] left = new byte[MiB];
        byte[] right = new byte[MiB];
        long offset = 0;
        while (offset < source.Length) {
            int count = (int)Math.Min(left.Length, source.Length - offset);
            source.ReadExactly(left.AsSpan(0, count));
            stored.ReadExactly(right.AsSpan(0, count));
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) {
                int first = 0;
                while (left[first] == right[first]) {
                    first++;
                    }

                throw new InvalidDataException($"Content differs in {storedPath} at byte {offset + first:N0}.");
                }

            offset += count;
            progress.AdvanceFile(offset);
            }

        if (source.Length != offset || stored.ReadByte() != -1) {
            throw new InvalidDataException($"Length changed during comparison: {storedPath}");
            }

        progress.CompleteFile();
        }

    private static VFile ExpectEntry(Dictionary<string, VFile> byPath, HashSet<string> expected, string path, bool directory) {
        if (!expected.Add(path)) {
            throw new IOException($"Duplicate source path: {path}");
            }

        if (!byPath.TryGetValue(path, out VFile? file)) {
            throw new FileNotFoundException($"Archive is missing {path}");
            }

        if (file.IsDirectory != directory) {
            throw new InvalidDataException($"File/directory type differs: {path}");
            }

        return file;
        }

    private int List(Arguments args) {
        args.Require(1, 2);
        if (OpenPlugin(args) is { } plugin) {
            EntryRange? range = args.Get("erange") is string text ? EntryRange.Parse(text) : null;
            return plugin.List(args.Positionals.Count == 2 ? args.Positionals[1] : null, args.Has("recursive"), range);
            }
        if (args.Get("erange") is not null) {
            throw new NotSupportedException("--erange requires a provider that supplies native entry numbers.");
            }
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        Dictionary<Guid, string>? paths = Paths(archive);
        Guid parentId = archive.RootDirectoryId;
        string selectedPath = "";
        if (args.Positionals.Count == 2) {
            string requested = ArchivePath(args.Positionals[1]).Trim('/');
            if (requested is not ("" or ".") && requested != parentId.ToString()) {
                VFile folder = Resolve(archive, requested);
                if (!folder.IsDirectory) {
                    throw new ArgumentException($"'{requested}' is not an archive directory.");
                    }

                parentId = folder.FileID;
                selectedPath = paths[folder.FileID];
                }
            }

        bool recursive = args.Has("recursive");
        IEnumerable<VFile>? selected = archive.Files.Where(file => recursive ? selectedPath.Length == 0 || paths[file.FileID].StartsWith(selectedPath + "/", StringComparison.Ordinal) : file.OwnerID == parentId);
        return PrintEntries(
            archive,
            paths,
            selected,
            recursive,
            args.Has("ids"),
            args.Positionals.Count == 2 ? "/" + selectedPath : null
            );
        }

    private int Search(Arguments args) {
        args.Require(2, 2);
        string text = args.Positionals[1];
        if (text.Length == 0) {
            throw new ArgumentException("Search text must not be empty.");
            }
        if (OpenPlugin(args) is { } plugin) {
            return plugin.Search(text);
            }

        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        Dictionary<Guid, string>? paths = Paths(archive);
        IEnumerable<VFile>? selected = archive.Files.Where(file => file.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
        return PrintEntries(archive, paths, selected, recursive: true, ids: args.Has("ids"), countNoun: "matches");
        }

    private static int PrintEntries(
        Archive archive,
        Dictionary<Guid, string> paths,
        IEnumerable<VFile> selected,
        bool recursive,
        bool ids,
        string? heading = null,
        string countNoun = "entries"
        ) {
        (VFile File, string Name, string? ParentPath)[]? entries = selected.OrderBy(file => paths[file.FileID], StringComparer.Ordinal).Select(file => (File: file, Name: ListDisplay.DisplayPath(file.Name), ParentPath: recursive ? PathCompression.CompressPath(paths[file.FileID]) : null)).ToArray();
        int nameWidth = Math.Max(20, entries.Select(entry => entry.Name.Length).DefaultIfEmpty(0).Max());
        int byteWidth = Math.Max(
            14,
            entries.Select(entry => entry.File.SizeOriginal.ToString(CultureInfo.InvariantCulture).Length).DefaultIfEmpty(0).Max()
            );
        Console.WriteLine();
        if (heading is not null) {
            Console.WriteLine(ListDisplay.DisplayPath(heading));
            }

        foreach ((VFile? file, string? name, string? parentPath) in entries) {
            string row = ListDisplay.Row(
                file.IsDirectory,
                name,
                file.SizeOriginal,
                file.CreationDateUtc.ToLocalTime(),
                nameWidth,
                byteWidth,
                archive.Compression != ArchiveCompression.None,
                archive.IsEncrypted,
                parentPath
                );
            Console.WriteLine(ids ? $"{row}  {file.FileID}" : row);
            }

        Console.WriteLine($"{entries.Length} {countNoun}.");
        return 0;
        }

    private int Info(Arguments args) {
        args.Require(1, 1);
        if (OpenPlugin(args) is { } plugin) {
            return plugin.Info();
            }
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        ArchiveInfo info = archive.GetArchiveInfo();
        Console.WriteLine($"Archive:       {info.Path}");
        Console.WriteLine($"ID:            {info.ArchiveGuid}");
        Console.WriteLine($"Format:        {archive.FormatVersion}");
        Console.WriteLine($"Chunk size:    {archive.ChunkSize:N0} bytes");
        Console.WriteLine($"Compression:   {archive.Compression} (level {archive.CompressionLevel})");
        Console.WriteLine($"Layout:        {archive.CompressionLayout}");
        Console.WriteLine($"Encrypted:     {archive.IsEncrypted}");
        Console.WriteLine($"Files/dirs:    {info.FileCount}/{info.DirectoryCount}");
        Console.WriteLine($"On disk:       {Size(new FileInfo(info.Path).Length)}");
        Console.WriteLine($"Chunks:        {info.ChunkCount:N0} total, " + $"{info.IndexChunkCount:N0} front index, {info.FreeChunkCount:N0} free " + $"in {info.FreeRangeCount:N0} range(s)");
        return 0;
        }

    private int Verify(Arguments args) {
        args.Require(1, 1);
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        Console.WriteLine($"Verifying {archive.GetArchiveInfo().ChunkCount:N0} chunks...");
        long totalBytes = archive.Files.Sum(file => (long)file.ChunkCount) * archive.ChunkSize;
        if (archive.CompressionLayout == ArchiveCompressionLayout.Continuous) {
            totalBytes = checked(totalBytes + archive.Files.Where(file => !file.IsDirectory).Sum(file => checked((long)file.SizeOriginal)));
            }

        using ProgressDisplay progress = new ProgressDisplay("verify", totalBytes, 0);
        archive.Options.ProgressReportFrequency = 1000;
        lease.OnProgress((_, report) => progress.AdvanceBytes(report.BytesComplete));
        Stopwatch? timer = Stopwatch.StartNew();
        ReturnCode result = archive.VerifyArchive();
        if (result == ReturnCode.Success) {
            progress.Finish();
            }

        Console.WriteLine($"{(result == ReturnCode.Success ? "PASS" : "FAIL")} " + $"({result}) in {timer.Elapsed}.");
        return result == ReturnCode.Success ? 0 : 2;
        }

    private int Extract(Arguments args) {
        string? selection = args.Get("extlist");
        string? entryRange = args.Get("erange");
        string? dataRange = args.Get("drange");
        int selections = (selection is null ? 0 : 1) + (entryRange is null ? 0 : 1) + (dataRange is null ? 0 : 1);
        if (selections > 1) {
            throw new ArgumentException("Use only one of --extlist, --erange or --drange per extraction.");
            }
        if (dataRange is not null) {
            args.Require(3, 3);
            string[] values = dataRange.Split(':');
            if (values.Length != 2) {
                throw new ArgumentException("Use --drange OFFSET:LENGTH, measured in decoded file bytes.");
                }
            List<string> arguments = new List<string> {
                args.Positionals[0], args.Positionals[1], values[0], values[1], args.Positionals[2],
                };
            return Range(new Arguments(arguments, args.Values, args.Switches));
            }
        int argumentCount = selection is null && entryRange is null ? 3 : 2;
        args.Require(argumentCount, argumentCount);
        if (OpenPlugin(args) is { } plugin) {
            bool replace = args.Has("overwrite");
            if (entryRange is not null) {
                return plugin.Extract(null, "", args.Positionals[1], replace, EntryRange.Parse(entryRange));
                }
            if (selection is not null) {
                return plugin.Extract(selection, "", args.Positionals[1], replace);
                }
            return args.Positionals[1].Contains('*')
                ? plugin.Extract(ExtractionList.Format(new[] { args.Positionals[1] }), "", args.Positionals[2], replace)
                : plugin.Extract(null, args.Positionals[1], args.Positionals[2], replace);
            }
        if (entryRange is not null) {
            throw new NotSupportedException("--erange requires a provider that supplies native entry numbers.");
            }
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        if (selection is not null) {
            return ExtractList(archive, selection, args.Positionals[1], args.Has("overwrite"));
            }
        if (args.Positionals[1].Contains('*')) {
            string wildcard = ExtractionList.Format(new[] { args.Positionals[1] });
            return ExtractList(archive, wildcard, args.Positionals[2], args.Has("overwrite"));
            }
        VFile file = Resolve(archive, args.Positionals[1]);
        string destination = Path.GetFullPath(args.Positionals[2]);
        bool overwrite = args.Has("overwrite");
        if (file.IsDirectory) {
            RequireSuccess(archive.ExtractDirectory(file.FileID, new DirectoryInfo(destination), overwrite), "extract");
            }
        else {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            RequireSuccess(archive.ExtractFile(file.FileID, new FileInfo(destination), overwrite), "extract");
            }

        Console.WriteLine($"Extracted {file.Name} to {destination}.");
        return 0;
        }

    private static int ExtractList(Archive archive, string selection, string outputDirectory, bool overwrite) {
        Dictionary<Guid, string> paths = Paths(archive);
        Dictionary<Guid, VFile> files = archive.Files.ToDictionary(file => file.FileID);
        Dictionary<string, VFile> byPath = files.Values.ToDictionary(file => paths[file.FileID], StringComparer.Ordinal);
        HashSet<Guid> selected = new HashSet<Guid>();
        List<VFile> entries = new List<VFile>();
        // Resolve the complete selection before any output is created.
        foreach (string name in ExtractionList.Parse(selection)) {
            string selectedPath = ArchivePath(name).Trim('/');
            if (selectedPath.Contains('*')) {
                int separator = selectedPath.LastIndexOf('/');
                string folder = separator < 0 ? "" : selectedPath.Substring(0, separator);
                string pattern = selectedPath.Substring(separator + 1);
                if (folder.Contains('*')) {
                    throw new ArgumentException("Use * in the final path component, such as folder/* or folder/*.png.");
                    }
                int matches = 0;
                foreach (VFile candidate in files.Values) {
                    string parentPath = paths.GetValueOrDefault(candidate.OwnerID, "");
                    if (parentPath == folder && FileSystemName.MatchesSimpleExpression(pattern, candidate.Name, ignoreCase: false)) {
                        matches++;
                        if (selected.Add(candidate.FileID)) {
                            entries.Add(candidate);
                            }
                        }
                    }
                if (matches == 0) {
                    throw new FileNotFoundException("No archive entries match '" + name + "'.");
                    }
                continue;
                }
            VFile? entry;
            if (Guid.TryParse(name, out Guid id)) {
                files.TryGetValue(id, out entry);
                }
            else {
                byPath.TryGetValue(selectedPath, out entry);
                }
            if (entry is null) {
                throw new FileNotFoundException("No archive entry named '" + name + "'.");
                }
            if (selected.Add(entry.FileID)) {
                entries.Add(entry);
                }
            }
        string destination = Path.GetFullPath(outputDirectory);
        string prefix = Path.TrimEndingDirectorySeparator(destination) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (VFile entry in entries) {
            VFile ancestor = entry;
            bool includedByParent = false;
            while (files.TryGetValue(ancestor.OwnerID, out VFile? parent)) {
                if (selected.Contains(parent.FileID)) {
                    includedByParent = true;
                    break;
                    }
                ancestor = parent;
                }
            if (includedByParent) {
                continue;
                }
            string output = Path.GetFullPath(Path.Combine(destination, paths[entry.FileID].Replace('/', Path.DirectorySeparatorChar)));
            if (!output.StartsWith(prefix, comparison)) {
                throw new InvalidDataException("An extraction path leaves the destination directory.");
                }
            if (entry.IsDirectory) {
                RequireSuccess(archive.ExtractDirectory(entry.FileID, new DirectoryInfo(output), overwrite), "extract");
                }
            else {
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                RequireSuccess(archive.ExtractFile(entry.FileID, new FileInfo(output), overwrite), "extract");
                }
            }
        Console.WriteLine($"Extracted {entries.Count} selected entries to {destination}.");
        return 0;
        }

    private int Range(Arguments args) {
        args.Require(5, 5);
        long offset = ParseSize(args.Positionals[2]);
        long length = ParseSize(args.Positionals[3]);
        if (OpenPlugin(args) is { } plugin) {
            return plugin.CopyDataRange(args.Positionals[1], offset, length, args.Positionals[4], args.Has("overwrite"));
            }
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        VFile file = Resolve(archive, args.Positionals[1]);
        if (file.IsDirectory) {
            throw new ArgumentException("Range reads require a file entry.");
            }

        string destination = Path.GetFullPath(args.Positionals[4]);
        if (destination == archive.ArchivePath) {
            throw new InvalidOperationException("The output cannot be the archive itself.");
            }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using FileStream output = new FileStream(
            destination,
            args.Has("overwrite") ? FileMode.Create : FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None
            );
        long copied = archive.CopyFileRange(file.FileID, output, offset, length);
        Console.WriteLine($"Copied {Size(copied)} from offset {Size(offset)} to {destination}.");
        return 0;
        }

    private int Delete(Arguments args) {
        args.Require(2, 2);
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        VFile file = Resolve(archive, args.Positionals[1]);
        RequireSuccess(archive.DeleteFileFromArchive(file.FileID), "delete");
        Console.WriteLine($"Deleted {file.Name}. Run compact to reclaim trailing space.");
        return 0;
        }

    private int Compact(Arguments args) {
        args.Require(1, 1);
        using ArchiveLease lease = Open(args);
        Archive archive = lease.Archive;
        long before = new FileInfo(archive.ArchivePath!).Length;
        Stopwatch? timer = Stopwatch.StartNew();
        RequireSuccess(archive.CompactArchive(), "compact");
        long after = new FileInfo(archive.ArchivePath!).Length;
        Console.WriteLine($"Compacted in {timer.Elapsed}: {Size(before)} -> {Size(after)} " + $"(reclaimed {Size(before - after)}).");
        return 0;
        }

    private ArchiveLease Open(Arguments args) {
        if (_activeArchive is not null) {
            return new ArchiveLease(_activeArchive, ownsArchive: false);
            }

        if (PluginArchive.FormatOf(args.Positionals[0]) is { } format) {
            throw new NotSupportedException($"{format.Name} archives ({format.Id}) support --list, --search, --info and --extract in mnx.");
            }
        Archive archive = new Archive();
        try {
            archive.Open(Path.GetFullPath(args.Positionals[0]), Password(args));
            return new ArchiveLease(archive, ownsArchive: true);
            }
        catch {
            archive.Dispose();
            throw;
            }
        }

    /// <summary>Opens a non-MNX archive through an installed MNXArchiver module, or returns null.</summary>
    private PluginArchive? OpenPlugin(Arguments args) {
        return _activeArchive is null ? PluginArchive.TryOpen(args.Positionals[0]) : null;
        }

    private static int ListPlugins(Arguments args) {
        args.Require(0, 0);
        PluginCatalog catalog = PluginCatalog.Installed;
        Console.WriteLine($"Archive modules loaded: {catalog.Modules.Count}");
        foreach (NativeArchiveModule module in catalog.Modules) {
            PluginFormat format = module.Format;
            Console.WriteLine($"  {format.Name} {format.Version} ({Path.GetFileName(module.LibraryPath)}): "
                + $"{string.Join(", ", format.Extensions)}, format {string.Join(", ", format.Versions.Select(version => version.Version))}");
            }
        if (catalog.Providers.Count > 0) {
            Console.WriteLine("Preview providers skipped (GUI only): " + string.Join(", ", catalog.Providers));
            }
        if (catalog.Issues.Count > 0) {
            Console.WriteLine("Rejected modules:");
            foreach (string issue in catalog.Issues) {
                Console.WriteLine("  " + issue);
                }
            }
        Console.WriteLine($"Plugin host:   MNXArchiver {PluginProtocol.HostVersion} contract, ABI {PluginProtocol.AbiVersion}");
        Console.WriteLine("Directories:   " + string.Join(", ", catalog.Directories));
        return 0;
        }

    internal static string? Password(Arguments args) {
        string? variable = args.Get("password-env");
        if (variable is null) {
            return null;
            }

        string? password = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(password)) {
            throw new ArgumentException($"Environment variable {variable} is empty or unset.");
            }

        return password;
        }

    private static string ArchivePath(string path) {
        return OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;
        }

    internal static VFile Resolve(Archive archive, string nameOrId) {
        if (Guid.TryParse(nameOrId, out Guid id) && archive.GetFile(id) is { } byId) {
            return byId;
            }

        string path = ArchivePath(nameOrId).Trim('/');
        Dictionary<Guid, string>? paths = Paths(archive);
        return archive.Files.FirstOrDefault(file => paths[file.FileID] == path) ?? throw new FileNotFoundException($"No archive entry named '{nameOrId}'. Use --list (list inside mnxi) to see paths; add --ids for IDs.");
        }

    internal static Dictionary<Guid, string> Paths(Archive archive) {
        Dictionary<Guid, VFile>? files = archive.Files.ToDictionary(file => file.FileID);
        Dictionary<Guid, string> paths = new Dictionary<Guid, string>();
        foreach (VFile file in files.Values) {
            if (paths.ContainsKey(file.FileID)) {
                continue;
                }

            Stack<VFile> chain = new Stack<VFile>();
            VFile current = file;
            while (!paths.ContainsKey(current.FileID)) {
                chain.Push(current);
                if (current.OwnerID == archive.RootDirectoryId) {
                    break;
                    }

                current = files[current.OwnerID];
                }

            string parentPath = paths.GetValueOrDefault(current.FileID, "");
            while (chain.Count > 0) {
                VFile part = chain.Pop();
                parentPath = parentPath.Length == 0 ? part.Name : parentPath + "/" + part.Name;
                paths[part.FileID] = parentPath;
                }
            }

        return paths;
        }

    private static void AttachProgress(Archive archive) {
        archive.Options.ProgressReportFrequency = 1024;
        string? lastName = null;
        long lastBytes = 0;
        archive.ProgressReport += (_, progress) => {
            if (progress.BytesMax <= 0) {
                return;
                }

            if (lastName != progress.FileName) {
                lastName = progress.FileName;
                lastBytes = 0;
                }

            if (progress.BytesComplete - lastBytes < 256 * MiB && progress.BytesComplete < progress.BytesMax) {
                return;
                }

            lastBytes = progress.BytesComplete;
            Console.Error.WriteLine($"  {progress.FileName}: " + $"{Size(progress.BytesComplete)} / {Size(progress.BytesMax)} " + $"({progress.Progress:P1})");
            };
        }

    private static ArchiveCompression ParseCompression(string text) => text.ToLowerInvariant() switch {
        "none" => ArchiveCompression.None,
        "brotli" => ArchiveCompression.Brotli,
        "snappy" => ArchiveCompression.Snappy,
        "lz4" => ArchiveCompression.LZ4,
        _ => throw new ArgumentException("Compression must be none, brotli, snappy, or lz4.")};
    private static long ParseSize(string text) {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
            if (ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hexadecimal)
                && hexadecimal <= long.MaxValue) {
                return (long)hexadecimal;
                }
            throw new ArgumentException("Hexadecimal byte offsets must fit within Int64.");
            }
        Match match = Regex.Match(text, @"^([0-9]+(?:\.[0-9]+)?)([A-Za-z]*)$");
        if (!match.Success) {
            throw new ArgumentException($"Invalid size '{text}'. Try 512MiB or 32GiB.");
            }

        decimal amount = decimal.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        long multiplier = match.Groups[2].Value.ToLowerInvariant() switch {
            "" or "b" => 1,
            "k" or "kib" => 1024L,
            "m" or "mib" => 1024L * 1024,
            "g" or "gib" => 1024L * 1024 * 1024,
            "t" or "tib" => 1024L * 1024 * 1024 * 1024,
            "kb" => 1000L,
            "mb" => 1000L * 1000,
            "gb" => 1000L * 1000 * 1000,
            "tb" => 1000L * 1000 * 1000 * 1000,
            _ => throw new ArgumentException($"Unknown size unit in '{text}'.")};
        decimal bytes = amount * multiplier;
        if (bytes != decimal.Truncate(bytes) || bytes < 0 || bytes > long.MaxValue) {
            throw new ArgumentOutOfRangeException(nameof(text), "Size must be a whole number of bytes within Int64 range.");
            }

        return (long)bytes;
        }

    private static string Size(long bytes) {
        const long KiB = 1024;
        const long GiB = 1024 * MiB;
        if (bytes < KiB) {
            return $"{bytes:N0} bytes";
            }

        string amount = bytes >= GiB ? $"{bytes / (double)GiB:N2} GiB" : bytes >= MiB ? $"{bytes / (double)MiB:N2} MiB" : $"{bytes / (double)KiB:N2} KiB";
        return $"{amount} ({bytes:N0} bytes)";
        }

    private static void RequireSuccess(ReturnCode result, string operation) {
        if (result != ReturnCode.Success) {
            throw new IOException($"{operation} failed: {result}");
            }
        }

    internal static Arguments Parse(string[] args, params string[] allowed) {
        HashSet<string>? permitted = allowed.ToHashSet(StringComparer.Ordinal);
        List<string> positionals = new List<string>();
        Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
        HashSet<string> switches = new HashSet<string>(StringComparer.Ordinal);
        bool afterDoubleDash = false;
        for (int i = 1; i < args.Length; i++) {
            string value = args[i];
            if (!afterDoubleDash && value == "--") {
                afterDoubleDash = true;
                }
            else if (!afterDoubleDash && (value.StartsWith("--", StringComparison.Ordinal) || value == "-r"
                || value == "-L" || value.StartsWith("-L=", StringComparison.Ordinal))) {
                string option;
                if (value == "-r") {
                    option = "recursive";
                    }
                else if (value.StartsWith("-L", StringComparison.Ordinal)) {
                    option = "extlist" + value.Substring(2);
                    }
                else {
                    option = value.Substring(2);
                    }
                int separator = option.IndexOf('=');
                string? inlineValue = null;
                if (separator >= 0) {
                    inlineValue = option.Substring(separator + 1);
                    option = option.Substring(0, separator);
                    }
                if (!permitted.Contains(option)) {
                    throw new ArgumentException($"Unknown option {value}.");
                    }

                if (option is "overwrite" or "ids" or "recursive" or "encrypt") {
                    if (inlineValue is not null) {
                        throw new ArgumentException("Option " + value + " does not take a value.");
                        }
                    if (!switches.Add(option)) {
                        throw new ArgumentException($"Duplicate option {value}.");
                        }
                    }
                else {
                    if (values.ContainsKey(option) || (inlineValue is null && i + 1 == args.Length)) {
                        throw new ArgumentException($"Option {value} needs one value and may appear only once.");
                        }

                    values.Add(option, inlineValue ?? args[++i]);
                    }
                }
            else if (!afterDoubleDash && value.StartsWith("-", StringComparison.Ordinal)) {
                throw new ArgumentException("Unknown option " + value + ". Full-name options require --; use -- before a filename beginning with '-'.");
                }
            else {
                positionals.Add(value);
                }
            }

        return new Arguments(positionals, values, switches);
        }

    private static void Usage() {
        Console.WriteLine("Usage: mnx --COMMAND [ARGUMENTS] [OPTIONS]");
        Console.WriteLine();
        Console.WriteLine("Commands");
        HelpText.Row("", "--create ARCHIVE", "Create an archive with the options below.");
        HelpText.Row("", "--add ARCHIVE PATH [PATH ...]", "Add files or directory trees.");
        HelpText.Row("", "--resume QUEUE [ARCHIVE]", "Resume saved work; Ctrl+C saves remaining work.");
        HelpText.Row("", "--compare ARCHIVE PATH [PATH ...]", "Compare archived bytes with their sources.");
        HelpText.Row("", "--list ARCHIVE [PATH]", "List the root or a folder inside the archive.");
        HelpText.Row("", "--search ARCHIVE TEXT", "Search file and folder names, ignoring case.");
        HelpText.Row("", "--info ARCHIVE", "Show archive format and space usage.");
        HelpText.Row("", "--verify ARCHIVE", "Read and check every occupied chunk.");
        HelpText.Row("", "--extract ARCHIVE PATH DEST", "Extract an entry to a file or directory.");
        HelpText.Row("", "--extract ARCHIVE DEST --extlist=\"PATHS\"", "Extract several entries, keeping their archive paths.");
        HelpText.Row("", "--range ARCHIVE PATH OFFSET LENGTH DEST", "Extract a byte range.");
        HelpText.Row("", "--drange ARCHIVE PATH OFFSET LENGTH DEST", "Extract decoded bytes (alias of --range).");
        HelpText.Row("", "--delete ARCHIVE PATH", "Delete an entry from the archive.");
        HelpText.Row("", "--compact ARCHIVE", "Fill holes and truncate the archive tail.");
        HelpText.Row("", "--plugins", "Show MNXArchiver archive plugins mnx can use.");
        HelpText.Row("-i", "--interactive [ARCHIVE]", "Start mnxi beside this executable.");
        HelpText.Row("-h", "--help", "Display this help.");
        HelpText.Row("-V", "--version", "Display both program and MNXFile library version");
        HelpText.ArchiveOptions(interactive: false);
        Console.WriteLine("PATH inside an archive may also be an entry ID. Quote paths containing spaces.");
        Console.WriteLine("Plugins support --list, --search, --info and --extract; streaming providers also support --drange.");
        Console.WriteLine("OFFSET and LENGTH accept bytes, decimal GB or binary GiB/MiB (500MiB, 4GB).");
        }

    internal sealed record Arguments(List<string> Positionals, Dictionary<string, string> Values, HashSet<string> Switches) {
        public string? Get(string name) => Values.GetValueOrDefault(name);
        public bool Has(string name) => Switches.Contains(name);
        public void Require(int minimum, int maximum) {
            if (Positionals.Count < minimum || Positionals.Count > maximum) {
                throw new ArgumentException("Wrong number of arguments. Run --help for usage, or help inside mnxi.");
                }
            }
        }
    }
