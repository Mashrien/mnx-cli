using System.Reflection;
using MNX;

namespace Mash.UI.MNXFile.CLI;

internal static class VersionDisplay {
    public static bool IsCommand(string argument) {
        return argument == "-V" || argument.Equals("--version", StringComparison.OrdinalIgnoreCase);
        }

    public static int Run(string[] arguments, string programName) {
        if (arguments.Length != 1) {
            Console.Error.WriteLine("error: Usage: " + programName + " --version");
            return 1;
            }
        return Print(programName);
        }

    public static int Print(string programName) {
        Assembly assembly = typeof(VersionDisplay).Assembly;
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";
        Console.WriteLine(programName + " " + version);
        try {
            Console.WriteLine("MNXFile " + LibraryInfo.Version);
            }
        catch (Exception error) {
            Console.WriteLine("MNXFile unavailable");
            Console.Error.WriteLine("error: Cannot read the installed MNXFile library version: " + error.Message);
            return 1;
            }
        return 0;
        }
    }
