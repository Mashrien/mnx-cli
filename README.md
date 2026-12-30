# mnx-cli

**Terminal tools for large network archives and NAS backups.**

## RPF provider commands

The RPF provider registers `--rpf`; its syntax and all format-specific work live
in the provider. Use `mnx --rpf ...` from a terminal, or `rpf ...` inside `mnxi`.
Provider commands take an explicit archive path and leave the interactive
session's open archive and current directory unchanged.

```sh
mnx --rpf game.rpf --list
mnx --rpf game.rpf --list /folder/ -r
mnx --rpf game.rpf --erange 10:12
mnx --rpf game.rpf --drange 0x1000:64k > raw-span.bin
mnx --rpf game.rpf --getdspan index:10
mnx --rpf game.rpf --getename loc:0x1000
mnx --rpf game.rpf --geteindex "name:path/entry name.bin"
mnx --rpf game.rpf/node/internal_archive.rpf --erange 0:5
mnx --rpf --help
```

Entry indexes are zero-based; `--erange` includes both endpoints. `--drange`
returns **raw bytes from the selected archive's start**, not decoded member bytes.
Unadorned quantities are bytes; `k` means KiB. Hexadecimal offsets are accepted.
The output is binary stdout, with errors on stderr. `--getdspan` prints decimal
`firstByte:storedLength`, including any stored prefix and padding. `--getename`
returns a full archive-relative path. A `loc:` selector matches the entry's stored
span, excluding its end byte; headers/gaps do not match. Names absent from the
native archive remain the provider's generated slot/hash names.

Nested paths have the same operations. Offsets then refer to that inner archive's
raw representation after the parent member has been decoded. They cannot always
be translated to an outer physical offset when that member is compressed.
Nested readers use seekable streams without extracting archives to temporary
files. The provider limits nesting to 32 levels.

`--erange` and `--drange` are not ordinary `--list`/`--extract` options. The original
`mnx --range ARCHIVE PATH OFFSET LENGTH DEST` command remains available for decoded
member ranges through streaming providers.

The CLI checks `~/.config/mnxarchiver/plugins/cli/` before the shared plugin
folder. A file there overrides the same filename for the CLI only, allowing a
new provider to coexist with an older GUI installation. Both `mnx` and `mnxi`
use these same directories, signature checks and version negotiation.

### Interactive plugin archives

`mnxi` can open any archive recognized by an installed format plugin. Use `plugins`
to see loaded modules and rejection reasons; `help` includes provider commands.

```text
open example.rpa
list
cd folder
list -r
search hello
extract hello.txt restored.txt
range hello.txt 0 64 header.bin
cd ..
info
close
rpf --help
```

Folder navigation and Tab completion work for plugin entries. `extract` accepts
`--overwrite`, wildcards and `--extlist` just as it does in `mnx`. `range` requires
the provider's streaming capability. Create, add, delete, verify and compact
remain MNX-only commands in both CLIs; the GUI exposes the editing operations
advertised by each provider. Image and video providers are GUI-only.

### Adding provider commands

A module can append `commands: [{name, description, apiVersion: 1}]` to its format
descriptor and export `mnx_plugin_command`. The host registers each unique name,
rejects collisions with built-in commands, and forwards the remaining argument
array unchanged. The normal JSON response reports errors; an output callback
streams text or binary bytes to stdout in blocks of at most 128 KiB. See
[the provider's ABI declaration](https://github.com/Mashrien/ext.format.xbox-scarlett/blob/main/include/mnx_plugin.h).

MNX was created for archives/backups that can reach hundreds of gigabytes or
terabytes on network storage. Its front index lets these tools browse/search without
scanning payloads; bounded-memory streaming and chunk extents keep large transfers
practical without loading an archive into RAM.

| Program | Use |
| --- | --- |
| `mnx` | Individual commands for a terminal, scripts and file-manager actions |
| `mnxi` | Interactive archive session with prompts, history and completion |

Both call the separately installed **[MNXFile](https://github.com/Mashrien/MNXFile)**
native engine. Archive code and codecs belong to that project. For the desktop GUI,
see **[MNXArchiver](https://github.com/Mashrien/MNXArchiver)**.

`mnx` requires a double-hyphen prefix for full command and option names.
Inside `mnxi`, commands are bare (`list`, `open`, `version`), and full option
names use `--`. Both programs support `-h` / `--help`, `-V` / `--version` and
`-r` / `--recursive`. `mnx -i` / `mnx --interactive` starts `mnxi`.
Single-hyphen full names such as `-recursive` are rejected. Use a standalone
`--` to pass subsequent paths literally, including names beginning with a hyphen.

## Downloads and installation

Latest source changes: [interactive archive plugins](docs/releases/1.5.0.15.md).

[Releases](https://github.com/Mashrien/mnx-cli/releases) contain **mnx-cli** RPM/DEB,
a portable Linux tar and a Windows x64 ZIP. Every package contains both `mnx` and
`mnxi`. Install the [MNXFile engine](https://github.com/Mashrien/MNXFile/releases)
first; applications do not bundle it. Linux requires glibc2.39+ and OpenSSL3.
Windows10 x64 and later use the engine ZIP's per-user installer. No installed .NET
runtime is needed. [Packaging instructions](packaging/README.md) cover release builds.

## Quick use

```sh
mnx --create backup.mnx --compression snappy
mnx --add backup.mnx ./Documents ./Pictures
mnx --list backup.mnx
mnx --list backup.mnx /Documents -r
mnx --search backup.mnx report
mnx --verify backup.mnx
mnx --extract backup.mnx /Documents ./restored
mnx --compact backup.mnx
```

`list` shows root entries by default; an archive folder path selects another folder,
and `-r` includes descendants. Search is a case-insensitive substring match on file
and folder **names**. `mnx --help` lists options and commands, including range reads,
delete, metadata and queue resume.

For encryption, create with `--password-env VARIABLE` and supply the same option
when reopening the archive. Avoid literal passwords in command-line arguments.
Compression choices are `none`, `brotli`, `lz4` and `snappy`; Brotli uses `--level 1..9`.
Compression/encryption/chunk-layout choices are fixed at creation.

### Other archive formats (MNXArchiver plugins)

`mnx` loads the same archive plugins as MNXArchiver from
`${XDG_CONFIG_HOME:-~/.config}/mnxarchiver/plugins/` (then `/usr/lib/mnxarchiver/plugins/`
on Linux). A file that is not an MNX archive opens through the plugin whose signature
matches it, for `--list`, `--search`, `--info` and `--extract` (including wildcards,
`--extlist` and `--overwrite`). Other commands are refused for plugin formats.
`mnx --plugins` shows which modules loaded and why any were rejected.

```sh
mnx --plugins
mnx --list game.rpf -r
MNX_RPF9_EXECUTABLE=/path/to/game.exe mnx --extract game.rpf 'data/*' ./out
```

Plugin settings such as `MNX_RPF9_EXECUTABLE` or `SCARLETT_XVD_CIK` are read by the
plugin from the environment, exactly as when MNXArchiver runs it. Image and video
preview plugins are GUI-only and skipped. `mnx` implements the MNXArchiver 3.1 plugin
host contract (ABI 1, module releases 1.0.0–2.1.999.65535). Plugin descriptors can
identify a bounded header range or a footer range measured back from EOF.

```sh
mnxi
mnxi backup.mnx
mnx --interactive backup.mnx
```

Use `-i` or `--interactive` to start the interactive program.
Keep `mnx` and `mnxi` together so forwarding can locate the interactive executable.
Type `help` inside a session. Terminal progress updates overwrite a line; redirected
output uses readable log lines. Ctrl+C during supported work requests cancellation.
Saved queues resume with `mnx --resume backup.mnq [ARCHIVE]` using the archive's existing
compression/encryption. See [MNXFile's queue format](https://github.com/Mashrien/MNXFile/blob/master/MNQ_FORMAT.md).

Extract multiple entries with `-L` or `--extlist`. The destination is a directory,
and entries retain their full archive paths. Wildcards match the last path
component. `*` selects the current archive folder's children, and selected folders
include their descendants. Overlapping selections are processed once.

```sh
mnx --extract backup.mnx ./restored --extlist="Documents/report.txt,Pictures/*"
mnx --extract backup.mnx ./restored -L "Documents/*.txt,Pictures"
```

Inside `mnxi`, use `extract ./restored -L "report.txt,photos/*"`. Selectors are
relative to the current archive folder, and `/` starts at the archive root.
Escape literal commas in names, for example `--extlist="notes\, old.txt,photos/*"`.
Double-quote the whole list to group spaces and preserve apostrophes.
Leading and trailing whitespace is trimmed from each selector; whitespace inside
file and folder names is preserved.
The complete selection is checked before extraction starts. A missing entry or
an unmatched wildcard returns an error. Existing files require `--overwrite`.

## Build from source

Install the **.NET 10 SDK**; native builds also need the platform's Native AOT tools
(`clang` and development headers on Linux; Visual Studio C++ tools/Windows SDK on
Windows). No installed .NET runtime is required to run the published executables.

The projects pin **`Mash.MNXFile.Client` version `1.3.0-alpha.7`**. It is not yet on
NuGet.org. Build that package from MNXFile first, then build this repository:

```sh
git clone https://github.com/Mashrien/MNXFile.git
git clone https://github.com/Mashrien/mnx-cli.git
(cd MNXFile && MNXBuildNumber=7 ./build.sh --test)
cd mnx-cli
export MNXFILE_NATIVE_LIBRARY="$(realpath ../MNX_Builds/mnxfile/linux-x64/libmnxfile.so.1)"
./build.sh --test
```

Use `MNXPackageFeed=/absolute/path/to/feed ./build.sh --test` for another package
feed. The default is `../MNX_Builds/mnxfile/packages`. No engine source checkout is
needed after obtaining the client package. For IDE-only builds, add that feed as a
NuGet source. Open `MNX-CLI.slnx`.

On Windows, build the engine/client dependency first, then run:

```powershell
$env:MNXFILE_NATIVE_LIBRARY = (Resolve-Path "..\MNX_Builds\mnxfile\win-x64\MNXFile.Native.dll").Path
.\build.cmd -Clean -Test -Runtime win-x64
```

`MNXPackageFeed` selects the dependency feed in PowerShell too. Each build reserves
its own counter; current CLI version is `1.4.0-alpha.N`. An explicit `MNXBuildNumber`
reuses that number without advancing the counter.

## Runtime and output

Install the matching MNXFile native runtime once: `libmnxfile.so.1` on Linux or
`MNXFile.Native.dll` on Windows. A development override is
`MNXFILE_NATIVE_LIBRARY=/absolute/path/to/library`. `--help` works without the engine.
`mnx --version` / `mnx -V` and `mnxi --version` / `mnxi -V` display both
the program version and the version reported by the loaded MNXFile engine. Inside
`mnxi`, `version`, `--version` and `-V` also work before opening an archive. The version
query requires MNXFile `1.3.0-alpha.7` or newer. If the library cannot be loaded or
queried, the program still prints its own version, reports `MNXFile unavailable`,
and returns exit code 1. Archive operations require a compatible ABI1/protocol1 engine.
Neither executable embeds a private copy of the archive engine or its codecs.

Releases go to `../MNX_Builds/mnx-cli/linux-x64/` or `win-x64/` and also stage Linux
executables in `../MNX_Builds/binaries-final/`. Intermediates stay under
`../mnx_clutter/build/mnx-cli/`. `MNXBuildRoot`, `MNXReleaseRoot` and `MNXFinalRoot`
override those paths. Building does not install anything. [Packaging scripts](packaging/README.md) create
`mnx-cli` RPM/DEB and portable archives, containing both executables.

## Source map and checks

- `src/`: argument-based tool, formatting and progress.
- `interactive/`: interactive shell and line editor.
- `tests/`: archive workflows, listing/search, forwarding/version, terminal behavior
  and cancellation/resume.
- `build.sh`, `build.ps1`, `build.cmd`: independent native build entry points.
- [packaging/OWNERSHIP.md](packaging/OWNERSHIP.md): package/runtime boundaries.

Linux x64 is the primary test target; Windows x64 builds are supported and have been
tested. Native AOT is built on the target OS; Linux cannot cross-build Windows AOT.

## License

Copyright Mashrien. This project's original code is licensed under
[GNU GPL version 3](LICENSE) (`GPL-3.0-only`). Bundled and downloaded dependencies
retain their own copyright and license notices.
