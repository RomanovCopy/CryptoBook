using CryptoBook.Infrastructure;

using Microsoft.Win32.SafeHandles;

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace CryptoBook.Services;

/// <summary>
/// Write-ahead log for local renames. Recovery never overwrites a name and checks
/// volume/file IDs, so a new object at an old path is not mistaken for our file.
/// Each operation owns private folders beside the affected objects (same volume).
/// </summary>
internal sealed class LocalOperationJournal : IDisposable
{
    internal const string Prefix = ".cryptobook-operation-";
    private readonly FileStream lease;
    private readonly string folder;
    private readonly LocalJournalStore store;
    private State state;
    private string Manifest => Path.Combine(folder, "journal.json");
    internal bool IsCommitted => state.Committed;

    private LocalOperationJournal(string folder, FileStream lease, State state, LocalJournalStore store)
    {
        this.folder = folder;
        this.lease = lease;
        this.state = state;
        this.store = store;
    }

    internal static LocalOperationJournal Create(string parent, Func<string, FileStream>? openAppend = null)
    {
        string id = Guid.NewGuid().ToString("N");
        string folder = Path.Combine(parent, Prefix + id);
        Directory.CreateDirectory(folder);
        File.SetAttributes(folder, File.GetAttributes(folder) | FileAttributes.Hidden);
        var lease = new FileStream(Path.Combine(folder, "active.lock"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None);
        try
        {
            return new LocalOperationJournal(folder, lease, new State { Id = id, Folders = [folder] },
                LocalJournalStore.Create(folder, openAppend));
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal string Allocate(string besidePath)
    {
        string parent = Path.GetDirectoryName(besidePath)!;
        string owned = Path.Combine(parent, Prefix + state.Id);
        if(!state.Folders.Contains(owned, StringComparer.OrdinalIgnoreCase))
        {
            if(Path.Exists(owned)) throw new IOException(owned);
            store.AddFolder(owned);
            state.Folders.Add(owned);
            Directory.CreateDirectory(owned);
            File.SetAttributes(owned, File.GetAttributes(owned) | FileAttributes.Hidden);
        }
        return Path.Combine(owned, Guid.NewGuid().ToString("N"));
    }

    internal void Move(string source, string destination, string? expectedIdentity = null)
    {
        if(Path.Exists(destination)) throw new IOException(destination);
        string identity = Identity(source);
        if(expectedIdentity is not null && identity != expectedIdentity) throw new IOException(source);
        var move = new MoveEntry(source, destination, identity);
        store.AddMove(move); // Durable BEFORE the filesystem mutation; recovery handles either outcome.
        state.Moves.Add(move);
        MoveCore(source, destination);
        if(Identity(destination) != identity) throw new IOException(destination);
    }

    internal void Complete(bool retainForRestore = false)
    {
        // The atomic manifest replacement is the commit point, also for recovery.
        State completed = state with { Committed = !retainForRestore, Deleted = retainForRestore };
        store.SaveSnapshot(completed);
        state = completed;
        if(retainForRestore) return;

        try { Cleanup(); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            throw new IOException(LocalizationManager.Format("Explorer.CleanupPending", Path.GetDirectoryName(folder)) +
                Environment.NewLine + e.Message, e);
        }
    }

    internal string? Rollback(Dictionary<string, string>? restoredPaths = null)
    {
        var errors = new List<string>();
        // A failed flush may have left either a partial record or a complete intent.
        // Reopen the log before any further changes so rollback uses its durable indexes.
        if(store.WriteFailed) errors.Add(LocalizationManager.GetString("Explorer.JournalWriteFailed"));
        for(int i = state.Moves.Count - 1; !store.WriteFailed && i >= 0; i--)
        {
            MoveEntry move = state.Moves[i];
            try
            {
                if(Path.Exists(move.From) && Identity(move.From) == move.Identity)
                {
                    // The forward move never ran, or recovery ran before a crash.
                }
                else
                {
                    if(!Path.Exists(move.To) || Identity(move.To) != move.Identity)
                        throw new IOException(move.To);
                    if(Path.Exists(move.From)) throw new IOException(move.From);
                    MoveCore(move.To, move.From);
                }
                if(restoredPaths is not null)
                {
                    foreach(string key in restoredPaths.Where(p => string.Equals(p.Value, move.To,
                        StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToArray())
                        restoredPaths[key] = move.From;
                    restoredPaths[move.To] = move.From;
                }
            }
            catch(Exception e) { errors.Add(e.Message); continue; }

            try { store.Undo(state, i); }
            catch(Exception e)
            {
                // Recovery can replay one unrecorded reversal by checking move.From.
                // A second reversal could move the same file away from that path.
                errors.Add(e.Message);
                break;
            }
        }
        if(errors.Count == 0)
        {
            try { Cleanup(); }
            catch(Exception e) { errors.Add(e.Message); }
        }
        return errors.Count == 0 ? null : LocalizationManager.GetString("Explorer.RecoveryRequired") +
            Environment.NewLine + folder + Environment.NewLine + string.Join(Environment.NewLine, errors);
    }

    internal static IReadOnlyList<string> Recover(string parent, Dictionary<string, string>? restoredPaths = null)
    {
        var errors = new List<string>();
        foreach(string folder in Directory.EnumerateDirectories(parent, Prefix + "*")
            .OrderByDescending(Directory.GetCreationTimeUtc).ToArray())
        {
            if((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
            string manifest = Path.Combine(folder, "journal.json");
            if(!File.Exists(manifest)) continue; // auxiliary folder; its owner holds the log
            FileStream lease;
            try { lease = new FileStream(Path.Combine(folder, "active.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None); }
            catch(IOException e) when((e.HResult & 0xffff) is 32 or 33) { continue; } // Live operation.
            catch(Exception e) { errors.Add(folder + Environment.NewLine + e.Message); continue; }
            using(lease)
            {
                try
                {
                    var store = LocalJournalStore.Open(manifest, out State state);
                    Validate(folder, state);
                    if(!store.IsSnapshot) CheckSavedFiles(folder, state, store);
                    if(store.IncompleteTail) store.DiscardIncompleteTail();
                    using var journal = new LocalOperationJournal(folder, lease, state, store);
                    if(state.Committed) journal.Cleanup();
                    else if(journal.Rollback(restoredPaths) is { } error) errors.Add(error);
                }
                catch(Exception e) { errors.Add(folder + Environment.NewLine + e.Message); }
            }
        }
        return errors;
    }

    internal static bool HasRecovery(string parent)
    {
        try
        {
            foreach(string folder in Directory.EnumerateDirectories(parent, Prefix + "*"))
            {
                if((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                   !File.Exists(Path.Combine(folder, "journal.json"))) continue;
                try
                {
                    using var lease = new FileStream(Path.Combine(folder, "active.lock"), FileMode.OpenOrCreate,
                        FileAccess.ReadWrite, FileShare.None);
                    var store = LocalJournalStore.Open(Path.Combine(folder, "journal.json"), out State state);
                    Validate(folder, state);
                    if(state.Moves.Count > 0 || store.IncompleteTail || store.ReplayedUndos.Count > 0) return true;
                    if(!store.IsSnapshot) CheckSavedFiles(folder, state, store);
                }
                catch(IOException e) when((e.HResult & 0xffff) is 32 or 33) { }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception) { return true; }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static void Validate(string folder, State state)
    {
        if(!Guid.TryParseExact(state.Id, "N", out _) || state.Folders is null || state.Moves is null ||
           (state.Committed && state.Deleted) ||
           !state.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            throw LocalJournalStore.InvalidJournal();
        foreach(string owned in state.Folders)
            if(string.IsNullOrEmpty(owned) || !Path.IsPathFullyQualified(owned) || Path.GetFileName(owned) != Prefix + state.Id ||
               (Directory.Exists(owned) && (File.GetAttributes(owned) & FileAttributes.ReparsePoint) != 0))
                throw LocalJournalStore.InvalidJournal();
        foreach(MoveEntry move in state.Moves)
            if(move is null || string.IsNullOrEmpty(move.Identity) || string.IsNullOrEmpty(move.From) ||
               string.IsNullOrEmpty(move.To) || !(state.Folders.Any(owned => IsOwnedChild(owned, move.From)) &&
                 state.Folders.Any(owned => IsOwnedChild(owned, move.To))) && !state.Folders.Any(owned =>
                (IsOwnedChild(owned, move.From) && IsAdjacent(owned, move.To)) ||
                (IsOwnedChild(owned, move.To) && IsAdjacent(owned, move.From))))
                throw LocalJournalStore.InvalidJournal();
    }

    private static bool IsOwnedChild(string owned, string path) =>
        string.Equals(Path.GetDirectoryName(path), owned, StringComparison.OrdinalIgnoreCase);
    private static bool IsAdjacent(string owned, string path) =>
        IsOwnedChild(owned, path) || string.Equals(Path.GetDirectoryName(path),
            Path.GetDirectoryName(owned), StringComparison.OrdinalIgnoreCase);

    private static void CheckSavedFiles(string folder, State state, LocalJournalStore store)
    {
        // A torn write may even lose a whole final record. Never clean up an
        // unexplained backup. A reversed copy can still be waiting for cleanup.
        ILookup<string, MoveEntry>? byIdentity = null;
        foreach(string owned in state.Folders)
        {
            if(!Directory.Exists(owned)) continue;
            foreach(string child in Directory.EnumerateFileSystemEntries(owned))
            {
                if(string.Equals(owned, folder, StringComparison.OrdinalIgnoreCase) &&
                   Path.GetFileName(child) is "journal.json" or "journal.json.new" or "active.lock") continue;
                byIdentity ??= state.Moves.Concat(store.ReplayedUndos).ToLookup(move => move.Identity);
                string identity = Identity(child);
                if(!byIdentity[identity].Any(m => string.Equals(m.From, child, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.To, child, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException(LocalizationManager.GetString(store.IncompleteTail
                        ? "Explorer.IncompleteJournal" : "Explorer.InvalidJournal"));
            }
        }
    }

    private void Cleanup()
    {
        // Main log is removed last. Failed cleanup remains retryable as a committed log.
        foreach(string owned in state.Folders.Where(p => !string.Equals(p, folder, StringComparison.OrdinalIgnoreCase)))
            if(Directory.Exists(owned)) DeleteOwned(owned);
        foreach(string child in Directory.EnumerateFileSystemEntries(folder))
        {
            if(Path.GetFileName(child) is "journal.json" or "active.lock") continue;
            DeleteOwned(child);
        }
        File.Delete(Manifest);
        lease.Dispose();
        File.Delete(Path.Combine(folder, "active.lock"));
        Directory.Delete(folder);
    }

    private static void MoveCore(string source, string destination)
    {
        if((File.GetAttributes(source) & FileAttributes.Directory) != 0)
            Directory.Move(source, destination);
        else File.Move(source, destination);
    }

    private static void DeleteOwned(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if((attributes & FileAttributes.Directory) != 0 && (attributes & FileAttributes.ReparsePoint) == 0)
            foreach(string child in Directory.EnumerateFileSystemEntries(path)) DeleteOwned(child);
        if((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        if((attributes & FileAttributes.Directory) != 0) Directory.Delete(path);
        else File.Delete(path);
    }

    internal static string Identity(string path)
    {
        using SafeFileHandle handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if(handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return $"{info.VolumeSerialNumber:X8}:{info.FileIndexHigh:X8}{info.FileIndexLow:X8}";
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    public void Dispose() => lease.Dispose();
    public sealed record State
    {
        [JsonRequired] public string Id { get; set; } = string.Empty;
        [JsonRequired] public List<string> Folders { get; set; } = [];
        [JsonRequired] public List<MoveEntry> Moves { get; set; } = [];
        [JsonRequired] public bool Committed { get; set; }
        [JsonRequired] public bool Deleted { get; set; }
    }
    public sealed record MoveEntry(string From, string To, string Identity);
}
