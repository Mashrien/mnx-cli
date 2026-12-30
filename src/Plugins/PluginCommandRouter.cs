namespace Mash.UI.MNXFile.CLI.Plugins;

/// <summary>Routes extension commands without teaching the host their format-specific syntax.</summary>
internal static class PluginCommandRouter {
    private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) {
        "create", "add", "resume", "compare", "list", "search", "info", "verify",
        "extract", "range", "delete", "compact", "plugins", "help", "version", "interactive",
        };

    internal static void Validate(PluginCommand[]? commands) {
        if (commands is null) {
            return;
            }
        if (commands.Length > 32) {
            throw new InvalidDataException("A plugin may register at most 32 commands.");
            }
        HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
        foreach (PluginCommand command in commands) {
            if (command is null || string.IsNullOrEmpty(command.Name) || command.Name.Length > 40
                || command.Name[0] < 'a' || command.Name[0] > 'z') {
                throw new InvalidDataException("Invalid plugin command name.");
                }
            foreach (char character in command.Name) {
                if (!(character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) {
                    throw new InvalidDataException("Plugin command names use lowercase letters, digits and hyphens.");
                    }
                }
            if (Reserved.Contains(command.Name) || !names.Add(command.Name)) {
                throw new InvalidDataException("Reserved or duplicate plugin command: " + command.Name);
                }
            if (command.ApiVersion != 1 || string.IsNullOrWhiteSpace(command.Description)
                || command.Description.Length > 200 || command.Description.Any(char.IsControl)) {
                throw new InvalidDataException("Unsupported plugin command API or invalid description.");
                }
            }
        }

    private static Dictionary<string, NativeArchiveModule> Providers() {
        Dictionary<string, NativeArchiveModule> providers = new Dictionary<string, NativeArchiveModule>(StringComparer.Ordinal);
        foreach (NativeArchiveModule module in PluginCatalog.Installed.Modules) {
            foreach (PluginCommand command in module.Format.Commands ?? Array.Empty<PluginCommand>()) {
                if (!providers.TryAdd(command.Name, module)) {
                    throw new InvalidDataException("Multiple plugins register --" + command.Name + ". Remove the conflicting provider.");
                    }
                }
            }
        return providers;
        }

    internal static int Run(string[] arguments) {
        string command = arguments[0].Substring(2).ToLowerInvariant();
        if (!Providers().TryGetValue(command, out NativeArchiveModule? provider)) {
            throw new ArgumentException("Unknown command '" + arguments[0] + "'. Run 'mnx --help' for available commands.");
            }
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, args) => {
            args.Cancel = true;
            cancellation.Cancel();
            };
        Console.CancelKeyPress += cancel;
        try {
            PluginRequest request = new PluginRequest {
                Operation = "command", Command = command, Arguments = arguments.Skip(1).ToArray(),
                };
            using Stream output = Console.OpenStandardOutput();
            provider.InvokeCommand(request, output, cancellation.Token);
            output.Flush();
            return 0;
            }
        finally {
            Console.CancelKeyPress -= cancel;
            }
        }

    internal static IReadOnlyCollection<string> CommandNames() {
        return Providers().Keys;
        }

    internal static void PrintHelp(bool interactive = false) {
        try {
            Dictionary<string, NativeArchiveModule> providers = Providers();
            if (providers.Count == 0) {
                return;
                }
            Console.WriteLine();
            string prefix = interactive ? "" : "--";
            Console.WriteLine("Plugin commands (use " + prefix + "COMMAND --help for provider options)");
            foreach (KeyValuePair<string, NativeArchiveModule> item in providers.OrderBy(pair => pair.Key, StringComparer.Ordinal)) {
                PluginCommand command = item.Value.Format.Commands!.Single(entry => entry.Name == item.Key);
                HelpText.Row("", prefix + command.Name, command.Description);
                }
            }
        catch (Exception error) {
            Console.Error.WriteLine("Plugin command discovery: " + error.Message);
            }
        }
    }
