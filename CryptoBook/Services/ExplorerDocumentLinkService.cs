using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

namespace CryptoBook.Services;

/// <summary>Updates independent document references after the underlying change has committed.</summary>
public sealed class ExplorerDocumentLinkService(
    IDocumentSession session,
    IPinnedDocumentService pinned,
    IRecentDocumentService recent,
    IStorageFacade storage,
    IExplorerOperationHost explorer,
    IMessageService messages)
{
    internal Task RenamedAsync(StorageLocation source, StorageLocation target)
    {
        string from = storage.Format(source);
        string to = storage.Format(target);
        // The quick-access stores accept native local paths only. A case-only rename
        // needs their batch API, since UpdatePathAsync treats equivalent paths as unchanged.
        if(source.IsLocal && storage.AreEquivalent(source, target))
            return UpdatePathsAsync(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [from] = to });

        return UpdateAsync(
            () => storage.PathsEqual(session.FilePath, from) ? to : null,
            () => source.IsLocal ? pinned.UpdatePathAsync(from, to) : Task.CompletedTask,
            () => source.IsLocal ? recent.UpdatePathAsync(from, to) : Task.CompletedTask);
    }

    internal Task UpdatePathsAsync(IReadOnlyDictionary<string, string> paths) =>
        paths.Count == 0 ? Task.CompletedTask : UpdateAsync(
            () => session.FilePath is { } current && paths.TryGetValue(current, out var target) ? target : null,
            () => pinned.UpdatePathsAsync(paths),
            () => recent.UpdatePathsAsync(paths));

    private async Task UpdateAsync(Func<string?> sessionTarget, Func<Task> updatePinned, Func<Task> updateRecent)
    {
        bool failed = false;
        try
        {
            if(sessionTarget() is { } target)
                session.Rename(target);
        }
        catch(Exception) { failed = true; }
        try { await updatePinned(); }
        catch(Exception) { failed = true; }
        try { await updateRecent(); }
        catch(Exception) { failed = true; }

        if(failed && !explorer.IsClosed)
            await messages.ShowMessage(LocalizationManager.GetString("Explorer.RenameError"),
                LocalizationManager.GetString("DocumentLinks.RenameSyncFailed"));
    }
}
