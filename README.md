# mnx-cli

**Terminal tools for large network archives and NAS backups.**

## RPF entry offsets and ranges

The Scarlett provider adds native entry numbers, hexadecimal archive offsets,
and stored byte counts to RPF listings. Entry numbers are zero-based RPF table
slots and remain the same when the displayed paths are sorted. Physical offsets
point at stored payloads (including resource prefixes and any padding); they are
not offsets into decoded file data.

```sh
mnx --list game.rpf -r
mnx --list game.rpf --erange 10:12
mnx --extract game.rpf ./selected --erange 10:12
mnx --extract game.rpf path/resource.bin ./part.bin --drange 0x1000:64KiB
mnx --drange game.rpf path/resource.bin 0x1000 64KiB ./part.bin
```

`--erange FIRST:LAST` selects both endpoints and preserves paths when extracting.
`--drange OFFSET:LENGTH` extracts exactly that many **decoded** bytes from one
file; offsets and lengths accept decimal bytes, size suffixes, or `0x` hex.
The existing `--range ARCHIVE PATH OFFSET LENGTH DEST` command remains an alias.
Ranges outside the file fail before creating output. A zero-length range is
allowed, including at EOF. Existing output requires `--overwrite`.

Data ranges use the provider's existing streaming ABI and a bounded 128 KiB
transfer buffer. The provider handles seeking/decompression. Entry ranges need
a provider that supplies native entry numbers. These options are mutually
exclusive with each other and with `--extlist` on an extraction command.

The CLI checks `~/.config/mnxarchiver/plugins/cli/` before the shared plugin
directory. A file there overrides the same plugin filename for the CLI only,
allowing a new CLI provider to coexist with an older GUI installation.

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

Latest source changes: [MNXArchiver archive plugins](docs/releases/1.3.0-alpha.9.md).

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
