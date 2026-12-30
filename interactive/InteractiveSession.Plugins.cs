using Mash.UI.MNXFile.CLI.Plugins;

namespace Mash.UI.MNXFile.CLI;

internal sealed partial class InteractiveSession {
    private PluginArchive? _pluginArchive;
    private string _pluginDirectory = "";

    private string RequireOpenPath() {
        if (_pluginArchive is not null) {
            return _pluginArchive.ArchivePath;
            }
        return RequireArchive().ArchivePath!;
        }

    private bool OpenPlugin(string path, CommandApplication.Arguments arguments) {
        PluginArchive? opened = PluginArchive.TryOpen(path, _operation?.Token ?? CancellationToken.None);
        if (opened is null) {
            return false;
            }
        if (arguments.Get("password-env") is not null) {
            throw new NotSupportedException("--password-env applies to MNX archives. This plugin has its own input requirements.");
            }

        // Preserve the old session if recognizing or opening the new archive failed.
        // PluginArchive keeps validated metadata; each provider request owns its streams.
        Close();
        _pluginArchive = opened;
        Console.WriteLine("Opened " + opened.ArchivePath);
        return true;
        }

    private static bool RunProviderCommand(string name, string[] command) {
        if (!PluginCommandRouter.CommandNames().Contains(name, StringComparer.Ordinal)) {
            return false;
            }
        string[] arguments = (string[])command.Clone();
        arguments[0] = "--" + name;
        new CommandApplication().Run(arguments);
        return true;
        }

    private static IEnumerable<string> CompletionCommands() {
        return CommandNames.Concat(PluginCommandRouter.CommandNames()).Distinct(StringComparer.Ordinal);
        }

    private void CompletePluginPath(string commandName, string fragment, List<string> candidates) {
        string resolved = ResolvePath(fragment);
        foreach ((string path, bool isDirectory) in _pluginArchive!.NavigationEntries) {
            if (commandName == "cd" && !isDirectory) {
                continue;
                }
            string fullPath = "/" + path;
            if (fullPath.StartsWith(resolved, StringComparison.OrdinalIgnoreCase)) {
                candidates.Add(fullPath + (isDirectory ? "/" : ""));
                }
            }
        }
    }
