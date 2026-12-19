using System.Globalization;

namespace Mash.UI.MNXFile.CLI;

/// <summary>Inclusive, zero-based native entry numbers; independent of display sorting.</summary>
internal readonly record struct EntryRange(int First, int Last) {
    internal static EntryRange Parse(string text) {
        string[] values = text.Split(':');
        if (values.Length != 2
            || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out int first)
            || !int.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out int last)
            || last < first) {
            throw new ArgumentException("Use --erange FIRST:LAST with zero-based entry numbers and LAST >= FIRST.");
            }
        return new EntryRange(first, last);
        }

    internal bool Contains(int? index) {
        return index.HasValue && index.Value >= First && index.Value <= Last;
        }
    }
