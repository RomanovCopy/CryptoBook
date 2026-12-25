using CryptoBook.DTO;
using CryptoBook.Services;

namespace CryptoBook.Models;

public partial class FileExplorerModel
{
    public Task<bool> OpenArchiveAsync(string path, CancellationToken cancellationToken = default) =>
        NavigateCoreAsync(path, FileExplorerNavigationMode.Standard, openArchive: true, cancellationToken);

    private async Task<StorageLocation?> OpenArchiveRootAsync(string path, CancellationToken token)
    {
        StorageLocation? pending = null;
        try
        {
            var root = await _archives.OpenAsync(WindowId, path, token);
            if(root is null || _archives.HasRoot(root.Value)) return root;

            pending = root;
            var metadata = await _storage.GetMetadataAsync(root.Value, token) ?? throw new InvalidOperationException();
            var parentLocation = _storage.GetParent(root.Value) ?? throw new InvalidOperationException();
            var parent = await ResolveDirectoryContainerAsync(_storage.Format(parentLocation), token);
            token.ThrowIfCancellationRequested();
            var directory = _systemItemCreateService.CreateDirectory(metadata with { Kind = StorageItemKind.Container }, parent);
            parent.IsExpanded = true;
            _archives.RegisterRoot(directory);
            pending = null;
            OnPropertyChanged(nameof(ArchiveDirectories));
            return root;
        }
        catch(OperationCanceledException) { return null; }
        catch(Exception exception)
        {
            if(!_closed) await _messageService.ShowMessage(ArchivePathPolicy.Text("Open"), exception.Message);
            return null;
        }
        finally
        {
            if(pending is { } root) _archives.ReleaseUnregisteredRoot(root);
        }
    }

    private async Task OnArchiveSessionsClosedAsync(ClosedArchiveSessions sessions)
    {
        if(_closed) return;
        try
        {
            OnPropertyChanged(nameof(ArchiveDirectories));
            if(!sessions.Contains(CurrentPath)) return;
            bool navigated = sessions.FallbackDirectory is { } parent &&
                await NavigateAsync(parent, FileExplorerNavigationMode.Standard);
            if(!navigated && !_closed)
                SetNavigationFailure(FileExplorerNavigationErrorKind.DirectoryNotFound, true);
        }
        finally
        {
            // A successful fallback also pushes the former location into history.
            _navigationHistory.RemoveWhere(sessions.Contains, CurrentPath);
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
}
