using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Properties;
using CryptoBook.Security;
using CryptoBook.Views;

namespace CryptoBook.Services;

/// <summary>Destination selection and replacement prompts for the explorer.</summary>
public sealed class ExplorerFileSecurityDialogs(
    IWindowManager windows,
    IFolderPickerService folders,
    ITextInputService textInput,
    IMessageService messages,
    IStorageFacade storage,
    ILocalFileSystemFacade localFiles,
    StoragePathDisplayService display)
{
    internal EncryptionTargetMode ChooseMode(ISystemItem item, bool decrypt)
    {
        Guid id = windows.CreateWindow<EncryptionModeWindow>(new Dictionary<string, object?>
        {
            ["path"] = item,
            ["decrypt"] = decrypt
        });
        windows.ShowWindowDialog(id);
        return windows.GetResult<EncryptionTargetMode>(id);
    }

    internal DecryptionOptions? ChooseExport(PreparedDecryption prepared, bool canReplace,
        IReadOnlyList<DecryptionOutputFormat> formats, DecryptionOutputFormat defaultFormat)
    {
        Guid id = windows.CreateWindow<DecryptionOptionsWindow>(new Dictionary<string, object?>
        {
            ["sourcePath"] = display.FormatPath(prepared.SourcePath),
            ["canReplaceSource"] = canReplace,
            ["originalExtension"] = prepared.OriginalExtension,
            ["availableFormats"] = formats,
            ["defaultFormat"] = defaultFormat
        });
        windows.ShowWindowDialog(id);
        return windows.GetResult<DecryptionOptions>(id);
    }

    internal Task<bool> ConfirmReplacementAsync(IReadOnlyList<ISystemItem> items, bool decrypt, CancellationToken token)
    {
        bool batch = items.Count > 1;
        bool directory = items[0] is IDirectoryItem;
        string replacement = LocalizationManager.GetString((decrypt, batch || directory) switch
        {
            (true, true) => "Explorer.DecryptedCopiesAdjective",
            (true, false) => "Explorer.DecryptedAdjective",
            (false, true) => "Explorer.EncryptedCopiesAdjective",
            (false, false) => "Explorer.EncryptedAdjective"
        });
        string warning = batch
            ? LocalizationManager.Format("Explorer.OverwriteBatchPrompt", items.Count, replacement)
            : LocalizationManager.Format(directory ? "Explorer.OverwriteDirectoryPrompt" : "Explorer.OverwriteFilePrompt",
                replacement) + Environment.NewLine + Environment.NewLine + display.FormatPath(items[0].FullPath);
        if(!decrypt)
            warning += Environment.NewLine + Environment.NewLine + LocalizationManager.GetString("Explorer.EncryptionWarning");
        return ConfirmAsync("Explorer.OverwriteTitle", warning, token);
    }

    internal Task<bool> ConfirmPlainTextReplacementAsync(string path, CancellationToken token) =>
        ConfirmAsync("DecryptionOptions.PlainTextReplaceTitle",
            LocalizationManager.Format("DecryptionOptions.PlainTextReplaceConfirmation",
                Environment.NewLine, display.FormatPath(path)), token);

    private async Task<bool> ConfirmAsync(string titleKey, string warning, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Guid id = await messages.ShowMessage(LocalizationManager.GetString(titleKey), warning, true);
        token.ThrowIfCancellationRequested();
        return messages.ShowConfirmation(id);
    }

    internal string? ParentOf(ISystemItem item) =>
        storage.GetParent(item.Location) is StorageLocation parent ? storage.Format(parent) : null;

    internal Task<string?> PickFolderAsync(ISystemItem item, CancellationToken token) =>
        folders.PickFolderAsync(ParentOf(item), token);

    internal async Task<string?> ChooseEncryptionTargetAsync(ISystemItem item, EncryptionTargetMode mode, CancellationToken token)
    {
        // The local Save dialog owns the overwrite prompt for an explicitly selected destination.
        string? path = mode switch
        {
            EncryptionTargetMode.ReplaceSource => item.FullPath,
            EncryptionTargetMode.SaveAs when item.Location.IsLocal => SaveEncryptedFile(item.FullPath),
            EncryptionTargetMode.SaveAs => await PickFileAsync(item, ".cbook", decrypt: false, token),
            _ => null
        };
        token.ThrowIfCancellationRequested();
        if(!string.IsNullOrWhiteSpace(path))
        {
            Settings.Default.EncryptionTargetMode = mode;
            Settings.Default.Save();
        }
        return path;
    }

    private string? SaveEncryptedFile(string sourcePath)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            InitialDirectory = localFiles.GetParent(sourcePath),
            FileName = localFiles.GetNameWithoutExtension(sourcePath) + "_" +
                LocalizationManager.GetString("Explorer.EncryptedSuffix"),
            DefaultExt = ".cbook",
            AddExtension = true,
            Filter = LocalizationManager.GetString("Explorer.CryptoBookFilesFilter"),
            FilterIndex = 1,
            OverwritePrompt = true,
            CheckPathExists = true,
            ValidateNames = true,
            Title = LocalizationManager.GetString("Explorer.SaveEncryptedTitle")
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    internal async Task<string?> PickFileAsync(ISystemItem item, string extension, bool decrypt, CancellationToken token)
    {
        string? directory = await PickFolderAsync(item, token);
        if(string.IsNullOrWhiteSpace(directory))
            return null;

        string title = LocalizationManager.GetString(decrypt ? "Explorer.SaveDecryptedTitle" : "Explorer.SaveEncryptedTitle");
        string suffix = LocalizationManager.GetString(decrypt ? "Explorer.DecryptedSuffix" : "Explorer.EncryptedSuffix");
        string baseName = item.Location.IsLocal ? localFiles.GetNameWithoutExtension(item.FullPath) : item.Name;
        if(!string.IsNullOrEmpty(extension) && !extension.StartsWith('.'))
            extension = "." + extension;
        string suggestion = baseName + "_" + suffix + extension;
        while(true)
        {
            token.ThrowIfCancellationRequested();
            string? name = textInput.Request(title, LocalizationManager.GetString("File.Name"),
                suggestion, LocalizationManager.GetString("Common.Save"));
            token.ThrowIfCancellationRequested();
            if(name is null)
                return null;
            suggestion = name;
            if(FileNameValidation.Validate(name) is not null)
            {
                await messages.ShowMessage(title, LocalizationManager.GetString("Explorer.FileNameInvalid"));
                continue;
            }

            // Restoring the original extension can turn a different name back into the source path.
            string finalName = localFiles.ChangeExtension(name, extension);
            StorageLocation target = storage.GetChild(storage.Resolve(directory), finalName);
            if(!storage.AreEquivalent(item.Location, target))
                return storage.Format(target);
            await messages.ShowMessage(title, LocalizationManager.Format("Explorer.ItemAlreadyExists", finalName));
        }
    }

    internal Task ShowProtectedCopyResultAsync(FileOperationBatchResult result, string directory)
    {
        string message = LocalizationManager.Format("Explorer.ProtectedCopiesResult", result.CompletedCount,
            result.SkippedCount, Environment.NewLine, display.FormatPath(directory));
        if(!result.Success)
            message += Environment.NewLine + Environment.NewLine + BatchErrors(result);
        return messages.ShowMessage(LocalizationManager.GetString(result.Success
            ? "Explorer.ProtectedCopiesResultTitle" : "Explorer.EncryptionError"), message);
    }

    internal async Task ShowBatchResultAsync(FileOperationBatchResult result, bool decrypt, CancellationToken token)
    {
        if(!result.Success)
            await messages.ShowMessage(LocalizationManager.GetString(
                decrypt ? "Explorer.DecryptionError" : "Explorer.EncryptionError"), BatchErrors(result));

        if(decrypt && !token.IsCancellationRequested)
            await messages.ShowMessage(LocalizationManager.GetString("Explorer.DecryptionResultTitle"),
                LocalizationManager.Format("Explorer.DecryptionBatchResult",
                    result.Results.Sum(item => item.ProcessedFileCount), result.SkippedCount));
    }

    private static string BatchErrors(FileOperationBatchResult result) =>
        LocalizationManager.Format("Explorer.BatchOperationFailed", Environment.NewLine,
            string.Join(Environment.NewLine + Environment.NewLine,
                result.Results.Where(item => !item.Success).Select(item => item.ErrorMessage)));
}
