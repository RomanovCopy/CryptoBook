using System.IO;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace CryptoBook.Services;

/// <summary>Plaintext may exist here only for the duration of an explicit archive operation.</summary>
internal sealed class ArchiveWorkspace(string? root = null)
{
    internal string Root { get; } = root ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptoBook", "ArchiveWork");

    internal string CreateTransient(string purpose)
    {
        ArchivePathPolicy.EnsureNoLinks(Root);
        Directory.CreateDirectory(Root);
        foreach(string directory in Directory.EnumerateDirectories(Root, ".cryptobook-archive-*"))
        {
            var match = Regex.Match(Path.GetFileName(directory), @"^\.cryptobook-archive-[a-z-]+-(\d+)-[a-f0-9]{32}$");
            if(!match.Success || !int.TryParse(match.Groups[1].Value, out int processId)) continue;
            try { using var process = Process.GetProcessById(processId); if(!process.HasExited) continue; }
            catch(ArgumentException) { }
            ArchivePathPolicy.EnsureNoLinks(directory);
            try { Directory.Delete(directory, true); }
            catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
            { throw new IOException(Infrastructure.LocalizationManager.Format("Archive.CleanupFailed", directory), exception); }
        }
        return Create(Root, purpose);
    }

    internal static string Create(string parent, string purpose)
    {
        ArchivePathPolicy.EnsureNoLinks(parent);
        string path = Path.Combine(parent, $".cryptobook-{purpose}-{Environment.ProcessId}-{Guid.NewGuid():N}");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        SecurityIdentifier user = WindowsIdentity.GetCurrent().User!;
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(security);
        return path;
    }
}
