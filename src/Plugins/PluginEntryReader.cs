using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Mash.UI.MNXFile.CLI.Plugins;

/// <summary>Owns one provider stream, including its cancellation callback lifetime.</summary>
internal sealed unsafe class PluginEntryReader : IDisposable {
    private readonly delegate* unmanaged[Cdecl]<nint, long, byte*, int, nint, nint, int*, int> _read;
    private readonly delegate* unmanaged[Cdecl]<nint, void> _close;
    private readonly CancellationToken _cancellation;
    private GCHandle _state;
    private nint _stream;
    private nint _callback;

    internal PluginEntryReader(NativeArchiveModule module, PluginRequest request, CancellationToken cancellation) {
        _cancellation = cancellation;
        _read = (delegate* unmanaged[Cdecl]<nint, long, byte*, int, nint, nint, int*, int>)module.GetExport("mnx_plugin_read_entry_at");
        _close = (delegate* unmanaged[Cdecl]<nint, void>)module.GetExport("mnx_plugin_close_entry_stream");
        delegate* unmanaged[Cdecl]<byte*, int, nint, nint, nint*, byte**, int*, int> open =
            (delegate* unmanaged[Cdecl]<byte*, int, nint, nint, nint*, byte**, int*, int>)module.GetExport("mnx_plugin_open_entry_stream");
        byte[] message = module.RequestBytes(request);
        byte* response = null;
        int responseLength = 0;
        nint opened = 0;
        try {
            cancellation.ThrowIfCancellationRequested();
            if (cancellation.CanBeCanceled) {
                _state = GCHandle.Alloc(cancellation);
                _callback = (nint)(delegate* unmanaged[Cdecl]<nint, int>)&NativeArchiveModule.IsCancelled;
                }
            int status;
            fixed (byte* bytes = message) {
                status = open(bytes, message.Length, _callback, State, &opened, &response, &responseLength);
                }
            _stream = opened;
            module.ReadResponse(status, response, responseLength, cancellation);
            if (_stream == 0) {
                throw new IOException("The module returned no entry stream.");
                }
            }
        catch {
            Dispose();
            throw;
            }
        finally {
            module.ReleaseResponse(response);
            }
        }

    private nint State => _state.IsAllocated ? GCHandle.ToIntPtr(_state) : 0;

    internal int ReadAt(long offset, Span<byte> destination) {
        ObjectDisposedException.ThrowIf(_stream == 0, this);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        _cancellation.ThrowIfCancellationRequested();
        int read = 0;
        int status;
        fixed (byte* bytes = destination) {
            status = _read(_stream, offset, bytes, destination.Length, _callback, State, &read);
            }
        if (status == 2) {
            throw new OperationCanceledException(_cancellation);
            }
        if (status != 0 || read < 0 || read > destination.Length) {
            throw new IOException($"The module could not read entry bytes at offset {offset} (status {status}).");
            }
        return read;
        }

    public void Dispose() {
        try {
            if (_stream != 0) {
                _close(_stream);
                _stream = 0;
                }
            }
        finally {
            if (_state.IsAllocated) {
                _state.Free();
                }
            }
        }
    }
