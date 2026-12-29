using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

namespace CryptoBook.Services;

/// <summary>Routes explorer items to navigation, the workspace or a Windows shell action.</summary>
public sealed class ExplorerItemOpenService(
    ExplorerNavigationService navigation,
    ExplorerArchiveService archives,
    IWorkspaceFileOpenService workspace,
    IFileLauncherService launcher,
    IMessageService messages,
    MarkdownImportService? imports = null)
{
    /// <returns>True only when the caller can close the explorer after opening a file.</returns>
    internal async Task<bool> OpenAsync(ISystemItem item, IEnumerable<IFileItem>? flatFiles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(item is IContainerSystemItem folder)
        {
            await navigation.NavigateAsync(folder.FullPath, FileExplorerNavigationMode.Standard, token);
            return false;
        }
        if(item is not IFileItem file) return false;
        if(archives.IsAvailable && ArchivePathPolicy.IsSupportedArchive(file.Name + file.Extension))
        {
            await navigation.OpenArchiveAsync(file.FullPath, token);
            return false;
        }
        if(!ExplorerSelectionService.CanOpenFile(file)) return false;

        bool insideArchive = ArchiveStorageProvider.IsArchive(file.Location);
        bool opened = await OpenFileAsync(file, CaptureCatalog(file, flatFiles), false, token);
        return opened && !insideArchive;
    }

    internal static MediaCatalogSelection? CaptureCatalog(IFileItem file, IEnumerable<IFileItem>? flatFiles) =>
        flatFiles is null ? DeviceMediaService.CaptureFolder(file)
            : new MediaCatalogSelection(file.FullPath, flatFiles.Select(item => item.FullPath).ToArray());

    internal Task OpenWithAsync(IFileItem file, CancellationToken token) =>
        OpenFileAsync(file, null, true, token);

    internal Task<bool> OpenMarkdownCopyAsync(IFileItem file, CancellationToken token) =>
        imports?.OpenFileAsync(file, token) ?? Task.FromResult(false);

    private async Task<bool> OpenFileAsync(IFileItem file, MediaCatalogSelection? catalog, bool openWith,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string name = file.Name;
        WorkspaceFileOpenResult result;
        try
        {
            result = openWith ? await workspace.OpenWithAsync(file.FullPath, token)
                : await workspace.OpenAsync(file.FullPath, catalog, token);
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            result = WorkspaceFileOpenResult.Fail(
                LocalizationManager.Format("Explorer.FileOpenFailed", name, Environment.NewLine, ex.Message));
        }

        token.ThrowIfCancellationRequested();
        if(result.Cancelled) return false;
        if(!result.Success)
            await ShowErrorAsync(result.Error, name);
        return result.Success;
    }

    internal Task OpenFolderWithAsync(string path, string verb, CancellationToken token) =>
        ReportLaunchAsync(launcher.OpenFolderWith(path, verb), token);

    internal Task RevealAsync(ISystemItem item, CancellationToken token) =>
        ReportLaunchAsync(launcher.RevealInExplorer(item.FullPath), token);

    private Task ReportLaunchAsync(LaunchResult result, CancellationToken token) =>
        result.Success || token.IsCancellationRequested ? Task.CompletedTask : ShowErrorAsync(result.Error, result.Target);

    private Task ShowErrorAsync(string? error, string name) =>
        messages.ShowMessage(LocalizationManager.GetString("Explorer.FileOpenError"),
            string.IsNullOrWhiteSpace(error) ? LocalizationManager.Format("Explorer.OpenFileDefaultFailed", name) : error);
}
