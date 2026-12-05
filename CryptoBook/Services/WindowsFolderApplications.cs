using CryptoBook.Infrastructure;

using Microsoft.Win32;

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CryptoBook.Services;

internal static class WindowsFolderApplications
{
    internal sealed record Entry(string Verb, string Name);

    internal static IReadOnlyList<Entry> GetRegistered()
    {
        var entries = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string className in new[] { "Directory", "Folder" })
        {
            using RegistryKey? shell = Registry.ClassesRoot.OpenSubKey($@"{className}\shell");
            if(shell is null)
                continue;

            foreach(string verb in shell.GetSubKeyNames())
            {
                if(!seen.Add(verb))
                    continue;

                using RegistryKey? registration = shell.OpenSubKey(verb);
                if(registration is null || registration.GetValueNames().Any(IsHiddenOrConditional))
                    continue;

                using RegistryKey? commandKey = registration.OpenSubKey("command");
                string? command = commandKey?.GetValue(null) as string;
                bool isOpen = verb.Equals("open", StringComparison.OrdinalIgnoreCase);
                if(!isOpen && (string.IsNullOrWhiteSpace(command) ||
                    !Regex.IsMatch(command, @"%[1lv](?![\w%])", RegexOptions.IgnoreCase)))
                    continue;
                if(isOpen && string.IsNullOrWhiteSpace(command) &&
                    commandKey?.GetValue("DelegateExecute") is not string)
                    continue;

                string? name = registration.GetValue("MUIVerb") as string ??
                    registration.GetValue(null) as string;
                if(name?.StartsWith('@') == true)
                {
                    var buffer = new StringBuilder(512);
                    name = SHLoadIndirectString(name, buffer, (uint)buffer.Capacity, IntPtr.Zero) == 0
                        ? buffer.ToString()
                        : null;
                }

                if(string.IsNullOrWhiteSpace(name))
                {
                    name = isOpen
                        ? GetDefaultApplicationName(command)
                        : verb;
                }
                entries.Add(new Entry(verb, Regex.Replace(name, "&(&?)", "$1")));
            }
        }

        return entries.OrderBy(entry => !entry.Verb.Equals("open", StringComparison.OrdinalIgnoreCase))
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static bool IsHiddenOrConditional(string valueName) =>
        valueName.ToUpperInvariant() is "LEGACYDISABLE" or "PROGRAMMATICACCESSONLY" or "EXTENDED" or
            "ONLYINBROWSERWINDOW" or "APPLIESTO" or "ATTRIBUTEMASK" or "COMMANDSTATEHANDLER";

    private static string GetDefaultApplicationName(string? command)
    {
        string? executable = command?.Trim().Trim('"');
        if(Path.IsPathFullyQualified(executable ?? string.Empty) && File.Exists(executable))
        {
            string? description = FileVersionInfo.GetVersionInfo(executable).FileDescription;
            if(!string.IsNullOrWhiteSpace(description))
                return description;
        }
        return LocalizationManager.GetString("Common.Open");
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(
        string source, StringBuilder output, uint outputSize, IntPtr reserved);
}
