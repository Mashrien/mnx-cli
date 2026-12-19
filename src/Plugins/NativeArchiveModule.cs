using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Mash.UI.MNXFile.CLI.Plugins;

/// <summary>A loaded archive module and its declared formats. Uses the required ABI 1 exports only.</summary>
internal sealed unsafe partial class NativeArchiveModule {
    private readonly nint _library;
    private string _hostVersion = PluginProtocol.HostVersion;
    private readonly delegate* unmanaged[Cdecl]<byte*, int, nint, nint, byte**, int*, int> _request;
    private readonly delegate* unmanaged[Cdecl]<byte*, void> _release;
    private readonly (PluginFormatVersion Version, byte[] Magic)[] _signatures;
    internal string LibraryPath { get; }
    internal PluginFormat Format { get; }
    /// <summary>Bytes from offset zero needed to test every signature.</summary>
    internal int SignatureLength { get; }

    internal NativeArchiveModule(string path, nint library) {
        _library = library;
        LibraryPath = path;
        delegate* unmanaged[Cdecl]<uint> abi = (delegate* unmanaged[Cdecl]<uint>)Export(library, "mnx_plugin_abi_version");
        uint version = abi();
        if (version != PluginProtocol.AbiVersion) {
            throw new NotSupportedException($"Plugin ABI {version} is unsupported (expected {PluginProtocol.AbiVersion}).");
            }
        _request = (delegate* unmanaged[Cdecl]<byte*, int, nint, nint, byte**, int*, int>)Export(library, "mnx_plugin_request");
        _release = (delegate* unmanaged[Cdecl]<byte*, void>)Export(library, "mnx_plugin_release");

        Format = Invoke(new PluginRequest { Operation = "describe" }).Format
            ?? throw new InvalidDataException("The plugin returned no format descriptor.");
        PluginDescriptorValidation.Validate(Format);
        PluginCommandRouter.Validate(Format.Commands);
        if (Format.Commands is { Length: > 0 }) {
            GetExport("mnx_plugin_command");
            }
        _hostVersion = PluginProtocol.CompatibleHostVersion(Format);
        _signatures = Format.Versions.Select(entry => (entry, Convert.FromHexString(entry.MagicHex))).ToArray();
        SignatureLength = _signatures.Where(entry => !entry.Version.MagicFlags.HasFlag(MagicFlags.FromEnd))
            .Select(entry => entry.Version.MagicOffset + entry.Magic.Length).DefaultIfEmpty(4).Max();
        // The module checks both release ranges itself; a refusal leaves it unavailable.
        Invoke(new PluginRequest { Operation = "negotiate" });
        }

    private static nint Export(nint library, string name) {
        return NativeLibrary.TryGetExport(library, name, out nint address)
            ? address
            : throw new EntryPointNotFoundException("The plugin does not export " + name + ".");
        }

    /// <summary>The longest signature of this module found in the header, as (version, length).</summary>
    internal (PluginFormatVersion Version, int Length)? Match(ReadOnlySpan<byte> header, Stream? source = null) {
        (PluginFormatVersion, int)? result = null;
        foreach ((PluginFormatVersion version, byte[] magic) in _signatures) {
            if (!PluginSignature.Matches(version, magic, header, source)) {
                continue;
                }
            if (result is null || magic.Length > result.Value.Item2) {
                result = (version, magic.Length);
                }
            }
        return result;
        }

    internal PluginResponse Invoke(PluginRequest input, CancellationToken cancellation = default) {
        cancellation.ThrowIfCancellationRequested();
        byte[] json = RequestBytes(input);

        byte* response = null;
        int length = 0;
        GCHandle state = default;
        try {
            nint cancel = 0;
            if (cancellation.CanBeCanceled) {
                state = GCHandle.Alloc(cancellation);
                cancel = (nint)(delegate* unmanaged[Cdecl]<nint, int>)&IsCancelled;
                }
            nint cancelState = state.IsAllocated ? GCHandle.ToIntPtr(state) : 0;
            int status;
            fixed (byte* bytes = json) {
                status = _request(bytes, json.Length, cancel, cancelState, &response, &length);
                }
            return ReadResponse(status, response, length, cancellation);
            }
        finally {
            ReleaseResponse(response);
            if (state.IsAllocated) {
                state.Free();
                }
            }
        }

    internal nint GetExport(string name) {
        return Export(_library, name);
        }

    internal byte[] RequestBytes(PluginRequest input) {
        PluginRequest request = input with {
            HostVersion = _hostVersion,
            MinPluginVersion = PluginProtocol.MinPluginVersion,
            MaxPluginVersion = PluginProtocol.MaxPluginVersion,
            };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(request, PluginJson.Default.PluginRequest);
        if (json.Length > PluginProtocol.MaxMessageBytes) {
            throw new IOException("The archive request is too large.");
            }
        return json;
        }

    internal PluginResponse ReadResponse(int status, byte* response, int length, CancellationToken cancellation) {
        if (status != 0 || response == null) {
            throw new IOException($"The archive module returned transport status {status} with no usable response.");
            }
        if (length <= 0 || length > PluginProtocol.MaxMessageBytes) {
            throw new IOException($"Invalid archive module response length ({length}).");
            }
        PluginResponse result = JsonSerializer.Deserialize(new ReadOnlySpan<byte>(response, length), PluginJson.Default.PluginResponse)
            ?? throw new IOException("The archive plugin returned an empty response.");
        if (result.Cancelled) {
            throw new OperationCanceledException(result.Error ?? "Archive operation cancelled.", cancellation);
            }
        if (result.Error is not null) {
            throw new IOException(result.Error);
            }
        return result;
        }

    internal void ReleaseResponse(byte* response) {
        if (response != null) {
            _release(response);
            }
        }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static int IsCancelled(nint state) {
        try {
            return GCHandle.FromIntPtr(state).Target is CancellationToken token && token.IsCancellationRequested ? 1 : 0;
            }
        catch {
            return 1;
            }
        }
    }
