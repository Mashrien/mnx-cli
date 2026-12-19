using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Mash.UI.MNXFile.CLI.Plugins;

internal sealed unsafe partial class NativeArchiveModule {
    private sealed class CommandOutput {
        internal readonly Stream Stream;
        internal readonly CancellationToken Cancellation;
        internal Exception? Error;

        internal CommandOutput(Stream stream, CancellationToken cancellation) {
            Stream = stream;
            Cancellation = cancellation;
            }
        }

    internal void InvokeCommand(PluginRequest request, Stream output, CancellationToken cancellation) {
        delegate* unmanaged[Cdecl]<byte*, int, nint, nint, nint, nint, byte**, int*, int> command =
            (delegate* unmanaged[Cdecl]<byte*, int, nint, nint, nint, nint, byte**, int*, int>)GetExport("mnx_plugin_command");
        byte[] json = RequestBytes(request);
        CommandOutput destination = new CommandOutput(output, cancellation);
        GCHandle destinationState = GCHandle.Alloc(destination);
        GCHandle cancelState = GCHandle.Alloc(cancellation);
        byte* response = null;
        int responseLength = 0;
        try {
            cancellation.ThrowIfCancellationRequested();
            nint write = (nint)(delegate* unmanaged[Cdecl]<byte*, int, nint, int>)&WriteCommandOutput;
            nint cancel = (nint)(delegate* unmanaged[Cdecl]<nint, int>)&IsCancelled;
            int status;
            fixed (byte* bytes = json) {
                status = command(bytes, json.Length, write, GCHandle.ToIntPtr(destinationState),
                    cancel, GCHandle.ToIntPtr(cancelState), &response, &responseLength
                    );
                }
            if (destination.Error is not null) {
                throw new IOException("Cannot write plugin command output.", destination.Error);
                }
            ReadResponse(status, response, responseLength, cancellation);
            }
        finally {
            ReleaseResponse(response);
            cancelState.Free();
            destinationState.Free();
            }
        }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteCommandOutput(byte* bytes, int length, nint state) {
        CommandOutput? destination = null;
        try {
            destination = GCHandle.FromIntPtr(state).Target as CommandOutput;
            if (destination is null || length < 0 || length > 128 * 1024 || (length > 0 && bytes == null)) {
                return 1;
                }
            destination.Cancellation.ThrowIfCancellationRequested();
            destination.Stream.Write(new ReadOnlySpan<byte>(bytes, length));
            return 0;
            }
        catch (Exception error) {
            if (destination is not null) {
                destination.Error = error;
                }
            return 1;
            }
        }
    }
