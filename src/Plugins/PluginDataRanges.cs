using System.Buffers;

namespace Mash.UI.MNXFile.CLI.Plugins;

internal sealed partial class PluginArchive {
    /// <summary>Offsets address decoded member bytes. Providers own codec and archive seeking.</summary>
    internal int CopyDataRange(string entry, long offset, long length, string destination, bool overwrite) {
        if ((_actions & PluginActions.StreamEntry) == 0) {
            throw new NotSupportedException("This provider does not support entry streaming for --drange.");
            }
        Node node = Resolve(entry);
        if (node.IsDirectory) {
            throw new ArgumentException("Data ranges require one file entry.");
            }
        if (offset < 0 || length < 0 || offset > node.Size || length > node.Size - offset) {
            throw new ArgumentOutOfRangeException(nameof(length), $"The data range exceeds the entry's {node.Size} decoded bytes.");
            }
        string target = Path.GetFullPath(destination);
        PrepareOutputs(new List<PluginOutput> { new PluginOutput(node.Path, target) }, overwrite);
        CheckRangeDirectory(Path.GetDirectoryName(target)!);

        using CancellationTokenSource cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, args) => {
            args.Cancel = true;
            cancellation.Cancel();
            };
        Console.CancelKeyPress += cancel;
        try {
            PluginRequest request = new PluginRequest {
                Operation = "openEntryStream",
                ArchivePath = _path,
                EntryPath = node.Path,
                EntrySize = node.Size,
                };
            // Open the provider before creating output, so unsupported streams leave no file.
            using PluginEntryReader reader = new PluginEntryReader(_module, request, cancellation.Token);
            WriteDataRange(reader, offset, length, target, overwrite, cancellation.Token);
            }
        finally {
            Console.CancelKeyPress -= cancel;
            }
        Console.WriteLine($"Copied {length:N0} bytes from decoded offset {offset:N0} to {target}.");
        return 0;
        }

    private static void CheckRangeDirectory(string directory) {
        DirectoryInfo? current = new DirectoryInfo(directory);
        while (current is not null) {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) {
                throw new IOException("The extraction directory contains a link: " + current.FullName);
                }
            current = current.Parent;
            }
        }

    private static void WriteDataRange(PluginEntryReader reader, long offset, long length,
        string target, bool overwrite, CancellationToken cancellation) {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        bool outputOpened = false;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using FileStream output = new FileStream(target,
                overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None
                );
            outputOpened = true;
            long copied = 0;
            while (copied < length) {
                cancellation.ThrowIfCancellationRequested();
                int requested = (int)Math.Min(buffer.Length, length - copied);
                int read = reader.ReadAt(offset + copied, buffer.AsSpan(0, requested));
                if (read == 0) {
                    throw new EndOfStreamException("The provider ended before the requested range was complete.");
                    }
                output.Write(buffer, 0, read);
                copied += read;
                }
            cancellation.ThrowIfCancellationRequested();
            }
        catch {
            if (outputOpened) {
                File.Delete(target);
                }
            throw;
            }
        finally {
            ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }
