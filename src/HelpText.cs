namespace Mash.UI.MNXFile.CLI;

internal static class HelpText {
    private const int SyntaxWidth = 43;

    internal static void Row(string shorthand, string syntax, string description) {
        string shortcut = shorthand.Length == 0 ? "    " : shorthand + ", ";
        Console.WriteLine("  " + shortcut + syntax.PadRight(SyntaxWidth) + description);
        }

    internal static void ArchiveOptions(bool interactive) {
        Console.WriteLine();
        Console.WriteLine("Options");
        Row("-r", "--recursive", "List descendants and show each entry's path.");
        Row("-L", "--extlist=\"PATHS\"", "Extract comma-separated files or folders.");
        if (!interactive) {
            Row("", "--erange FIRST:LAST", "List/extract inclusive native entry numbers (zero-based).");
            Row("", "--drange OFFSET:LENGTH", "Extract decoded bytes from one file; accepts 0x hex.");
            }
        Row("", "--ids", "Include entry IDs in list and search results.");
        Row("", "--overwrite", "Replace existing extraction output files.");
        Row("", "--password-env VARIABLE", "Read the archive password from VARIABLE.");
        Row("", "--compression TYPE", "Create with none, brotli, snappy or lz4.");
        Row("", "--level N", "Brotli 1..9; Snappy and LZ4 use 0.");
        Row("", "--layout MODE", "continuous (default) or chunked; LZ4 needs continuous.");
        Row("", "--chunk-size BYTES", "32768 (default) or 4096.");
        if (interactive) {
            Row("", "--encrypt", "Prompt for a password when creating an archive.");
            }
        Row("", "--", "End options; following arguments are literal paths.");
        Console.WriteLine("Options apply to the commands that use them.");
        Console.WriteLine("Quote wildcard arguments: '*' selects this folder; 'path/*' selects that folder.");
        Console.WriteLine("Selected folders include their descendants. Escape literal commas as \\, in --extlist.");
        Console.WriteLine("Double-quote the whole list: --extlist=\"file.txt,O'Brien.txt,folder/*\".");
        Console.WriteLine("List values are trimmed at the edges; whitespace inside names is preserved.");
        }
    }
