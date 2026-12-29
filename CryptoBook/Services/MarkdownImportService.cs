using CryptoBook.DTO;
using CryptoBook.FileTemplates;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;

using System.IO;
using System.Windows.Documents;

namespace CryptoBook.Services;

/// <summary>Prepares a formatted copy or insertion without transferring ownership of the source file.</summary>
public sealed class MarkdownImportService(
    MarkdownDocumentConverter converter,
    DocumentSession session,
    IMarkdownDocumentState markdown,
    IRichTextBoxService editor,
    IStorageFacade storage,
    IFilePickerService picker,
    IUnsavedChangesGuard guard,
    IProgressDialogService dialogs,
    IMessageService messages,
    IKeyResetService keyReset)
{
    internal bool CanInsert => !markdown.IsActive && !editor.IsReadOnly;

    internal Task<bool> OpenCurrentAsync(CancellationToken token) =>
        markdown.IsActive
            ? ImportAsync(session.DisplayName, session.FilePath, markdown.Text,
                session.Template is SecureFileTemplate, false, token)
            : Task.FromResult(false);

    internal Task<bool> OpenFileAsync(IFileItem file, CancellationToken token) =>
        ImportAsync(file.Name + file.Extension, file.Location.ToString(), null, false, false, token);

    internal Task<bool> PickAndInsertAsync(CancellationToken token) =>
        ImportAsync(string.Empty, null, null, false, true, token);

    private async Task<bool> ImportAsync(string name, string? path, string? source,
        bool protectedSource, bool insert, CancellationToken token)
    {
        if((insert && !CanInsert) || keyReset.State is KeyResetState.Resetting or KeyResetState.Restoring
            or KeyResetState.Unlocking || (keyReset.State == KeyResetState.KeyReset && keyReset.HasRetainedDocument))
            return false;

        using var pause = keyReset.Pause();
        try
        {
            token.ThrowIfCancellationRequested();
            var target = insert ? editor.Document : null;
            var destination = insert ? new TextRange(editor.Selection.End, editor.Selection.End) : null;
            long revision = session.Revision;
            FlowDocument prepared;
            using(session.HoldActiveDocument())
            {
                if(insert)
                {
                    path = await picker.PickFileAsync(null, token);
                    if(string.IsNullOrWhiteSpace(path)) return false;
                    name = Path.GetFileName(path);
                }
                StorageLocation? location = string.IsNullOrEmpty(path) ? null : storage.Resolve(path);
                if(source is null)
                {
                    if(location is null || !Path.GetExtension(name).Equals(".md", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(LocalizationManager.GetString("Markdown.InvalidSource"));
                    source = session.GetOpenMarkdown(path!, storage);
                }
                prepared = await dialogs.RunAsync(LocalizationManager.GetString("Markdown.Import"),
                    async (progress, dialogToken) =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, dialogToken);
                        string text = source ?? await ReadAsync(location!.Value, linked.Token);
                        var document = await converter.ConvertAsync(text,
                            location is { IsLocal: true } ? location.Value.ToString() : null,
                            target, progress, linked.Token);
                        linked.Token.ThrowIfCancellationRequested();
                        return document;
                    });
            }

            token.ThrowIfCancellationRequested();
            if(insert)
            {
                if(!CanInsert || editor.Document != target || session.Revision != revision)
                    return false;
                MarkdownDocumentConverter.Insert(editor, destination!, prepared);
                return true;
            }

            // Only Home can be replaced. Leave the Markdown source (including edits) parked.
            string originalPage = session.ActivePageKey;
            bool opened = false;
            try
            {
                if(session.HasHomeDocument)
                {
                    if(!session.SelectPage("Home") || !await guard.CanProceedAsync(token))
                        return false;
                }
                token.ThrowIfCancellationRequested();
                IFileTemplate format = protectedSource ? new SecureFileTemplate() : new XamlPackageFileTemplate();
                string baseName = Path.GetFileNameWithoutExtension(name);
                if(string.IsNullOrWhiteSpace(baseName)) baseName = format.SuggestedBaseName;
                session.OpenUnsaved(baseName + format.DefaultExtension, format, prepared);
                opened = true;
                return true;
            }
            finally
            {
                if(!opened) session.SelectPage(originalPage);
            }
        }
        catch(OperationCanceledException) { return false; }
        catch(Exception error)
        {
            await messages.ShowMessage(LocalizationManager.GetString("Markdown.ImportError"), error.Message);
            return false;
        }
    }

    private async Task<string> ReadAsync(StorageLocation location, CancellationToken token)
    {
        bool archive = ArchiveStorageProvider.IsArchive(location);
        if(archive && (await storage.GetMetadataAsync(location, token))?.Size > 64L * 1024 * 1024)
            throw new IOException(ArchivePathPolicy.Text("DocumentLimit"));

        await using var stream = await storage.GetProvider(location).OpenRawReadAsync(location, token);
        using var buffer = new SensitiveMemoryStream(archive ? 64 * 1024 * 1024 : int.MaxValue);
        await stream.CopyToAsync(buffer, token).ConfigureAwait(false);
        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        if(bytes.Span.StartsWith(SecureFileFormat.MagicHeader) || bytes.Span.StartsWith(SecureFileFormat.V2MagicHeader))
            throw new InvalidDataException(LocalizationManager.GetString("Markdown.InvalidSource"));
        return MarkdownTextCodec.Decode(bytes).Text;
    }
}
