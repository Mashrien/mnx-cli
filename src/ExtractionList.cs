using System.Text;

namespace Mash.UI.MNXFile.CLI;

/// <summary>Parses comma-separated archive paths; a backslash escapes literal commas and backslashes.</summary>
internal static class ExtractionList {
    internal static List<string> Parse(string text) {
        string list = text;
        List<string> entries = new List<string>();
        StringBuilder name = new StringBuilder();
        int end = list.Length;
        for (int index = 0; index < end; index++) {
            char character = list[index];
            bool escaped = false;
            if (character == '\\' && index + 1 < end) {
                char next = list[index + 1];
                if (next is ',' or '\\') {
                    character = next;
                    escaped = true;
                    index++;
                    }
                }
            if (character == ',' && !escaped) {
                AddEntry(entries, name);
                name.Clear();
                }
            else {
                name.Append(character);
                }
            }
        AddEntry(entries, name);
        return entries;
        }

    private static void AddEntry(List<string> entries, StringBuilder name) {
        string entry = name.ToString().Trim();
        if (entry.Length == 0) {
            throw new ArgumentException("--extlist requires nonempty archive paths separated by commas.");
            }
        entries.Add(entry);
        }

    internal static string Format(IEnumerable<string> entries) {
        List<string> escapedEntries = new List<string>();
        foreach (string entry in entries) {
            StringBuilder name = new StringBuilder();
            foreach (char character in entry) {
                if (character is ',' or '\\') {
                    name.Append('\\');
                    }
                name.Append(character);
                }
            escapedEntries.Add(name.ToString());
            }
        return string.Join(',', escapedEntries);
        }
    }
