using Autofac;

using CryptoBook.DTO;
using CryptoBook.FileTemplates;
using CryptoBook.Infrastructure;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Security;
using CryptoBook.Services;
using CryptoBook.Validation;

using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class MarkdownImportTests
{
    private const string Source = "# Heading\r\n\r\n**bold** and $x^2$\r\n\r\n| A | B |\r\n|---|---|\r\n| one | two |\r\n";

    [WpfFact]
    public Task ToolbarAndContextMenu_BindToTheCurrentEditor() => RunAsync(async (scope, ui) =>
    {
        FileExplorerOpenWithWindowTests.InstallWindowResources(Application.Current);
        using var ambient = AmbientScope.Push(scope);
        var page = scope.Resolve<MyPages.MarkdownEditor>();
        var menu = new MyControls.RichTextEditorContextMenu();
        var insert = scope.Resolve<IMenuContentViewModel>().InsertMarkdown;
        var item = Assert.Single(menu.Items.OfType<System.Windows.Controls.MenuItem>(), m => m.Command == insert);
        await File.WriteAllTextAsync(ui.Path, Source);
        Assert.True((await scope.Resolve<IWorkspaceFileOpenService>().OpenAsync(ui.Path)).Success);
        var window = new Window { Content = page, ShowInTaskbar = false, ShowActivated = false, Width = 560, Height = 470 };
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var toolbar = Assert.IsType<WrapPanel>(Assert.IsType<Border>(((Grid)page.Content).Children[0]).Child);
        var button = Assert.Single(toolbar.Children.OfType<Button>(), b =>
            b.Command == scope.Resolve<IMarkdownEditorViewModel>().OpenInMainEditor);
        Assert.True(button.IsVisible && button.IsEnabled);
        Assert.False(item.IsEnabled);
        await ExecuteAsync(button.Command);
        Assert.Empty(ui.Errors);
        Assert.True(item.IsEnabled);
        Assert.Equal("Home", scope.Resolve<DocumentSession>().ActivePageKey);
        window.Close();
    });

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OpenCurrent_FromPreview_SavesEditableCopyAndKeepsUnsavedSource(bool encrypted) =>
        RunAsync(async (scope, ui) =>
        {
            await File.WriteAllTextAsync(ui.Path, "# Original", Encoding.Unicode);
            byte[] original = await File.ReadAllBytesAsync(ui.Path);
            var opener = scope.Resolve<IWorkspaceFileOpenService>();
            Assert.True((await opener.OpenFromShellAsync(ui.Path)).OpenedInternally);
            var session = scope.Resolve<DocumentSession>();
            var editor = scope.Resolve<IRichTextBoxService>();
            var vm = scope.Resolve<IMarkdownEditorViewModel>();
            var insert = scope.Resolve<IMenuContentViewModel>().InsertMarkdown;
            vm.MarkdownText = Source;
            vm.ToggleView.Execute(null);
            Assert.False(insert.CanExecute(null));
            long revision = session.Revision;
            await ExecuteAsync(vm.OpenInMainEditor);
            Assert.Empty(ui.Errors);
            Assert.Equal("Home", session.ActivePageKey);
            Assert.True(insert.CanExecute(null));
            Assert.True(session.IsDirty && session.HasInactiveChanges);
            Assert.Null(session.FilePath);
            Assert.Equal("Мои заметки.XamlPackage", session.DisplayName);
            Assert.False(editor.IsReadOnly);
            Assert.Null(MarkdownDocumentMetadata.GetSource(editor.Document));
            Assert.Contains("Heading", Text(editor));
            Assert.DoesNotContain("**", Text(editor));
            var cell = Assert.Single(editor.Document.Blocks.OfType<Table>()).RowGroups[0].Rows[1].Cells[0];
            new TextRange(cell.ContentStart, cell.ContentEnd).Text = "changed";

            var picker = new DocumentSaveTargetPicker(scope.Resolve<IFileTemplateRegistry>(),
                scope.Resolve<IDocumentFormatHandlerRegistry>(), scope.Resolve<IMarkdownDocumentState>());
            var formats = picker.GetAvailableTemplates(true);
            Assert.Equal(2, formats.Count);
            var selected = formats.Single(t => encrypted ? t is SecureFileTemplate : t is XamlPackageFileTemplate);
            string output = Path.ChangeExtension(ui.Path, selected.DefaultExtension);
            var saver = scope.Resolve<ICurrentDocumentSaver>();
            Assert.False(await saver.TrySaveCurrentAsync());
            Assert.True(session.IsDirty);
            Assert.Null(session.FilePath);
            ui.SaveTarget = new DocumentSaveTarget(output, selected);
            if(encrypted) scope.Resolve<IKeyProvider>().SetKey("Test-Only-Markdown9+");
            Assert.True(await saver.TrySaveCurrentAsync(), string.Join("\n", ui.Errors));
            Assert.True(ui.FormattedCopy);
            Assert.Equal(output, session.FilePath);
            Assert.False(session.IsDirty);
            Assert.True(session.SelectPage("MarkdownEditor"));
            Assert.Equal(ui.Path, session.FilePath);
            Assert.Equal(revision, session.Revision);
            Assert.Equal(Source, vm.MarkdownText);
            Assert.True(session.IsDirty);
            Assert.Equal(original, await File.ReadAllBytesAsync(ui.Path));
            Assert.True(session.SelectPage("Home"));
            session.CloseCurrent();
            Assert.True((await opener.OpenAsync(output)).OpenedInternally);
            Assert.Equal("Home", session.ActivePageKey);
            Assert.True(session.HasInactiveChanges);
            Assert.Contains("changed", Text(editor));
            Assert.Single(editor.Document.Blocks.OfType<Table>());
            Assert.Single(new FlowDocumentWalker().Find<InlineUIContainer>(editor.Document));
            Assert.Empty(ui.Errors);
        });

    [WpfFact]
    public Task Explorer_ImportsLocalImageAndDoesNotRedirectOrdinaryOpen() => RunAsync(async (scope, ui) =>
    {
        string image = Path.Combine(Path.GetDirectoryName(ui.Path)!, "pixel.png");
        await File.WriteAllBytesAsync(image, await new ImageFileTemplate().GetInitialContentAsync(default));
        await File.WriteAllTextAsync(ui.Path, "![image](pixel.png)\n\n**local**", Encoding.Unicode);
        var explorer = scope.Resolve<IFileExplorerViewModel>();
        var item = new FileItem { FullPath = ui.Path, Name = "Мои заметки", Extension = ".MD" };
        var other = new FileItem { FullPath = image, Name = "pixel", Extension = ".png" };
        try
        {
            var command = explorer.OpenMarkdownCopyCommand;
            Assert.False(command.CanExecute(new[] { item, other }));
            Assert.False(command.CanExecute(other));
            item.IsEditing = true;
            Assert.False(command.CanExecute(item));
            item.IsEditing = false;
            explorer.SelectedItemsSnapshot = [item];
            await ExecuteAsync(command, explorer.SelectedItemsSnapshot);
            Assert.Empty(ui.Errors);
            var session = scope.Resolve<DocumentSession>();
            Assert.Equal("Home", session.ActivePageKey);
            Assert.False(session.HasMarkdownDocument);
            Assert.Null(session.FilePath);
            Assert.True(session.IsDirty);
            var editor = scope.Resolve<IRichTextBoxService>();
            Assert.Contains("local", Text(editor));
            File.Delete(image);
            var handler = scope.Resolve<IDocumentFormatHandlerRegistry>().Find(new XamlPackageFileTemplate())!;
            var loaded = new FlowDocument();
            await handler.LoadAsync(loaded, await handler.SerializeAsync(editor.Document));
            Assert.Single(new FlowDocumentWalker().Find<InlineUIContainer>(loaded));
            Assert.True((await scope.Resolve<IWorkspaceFileOpenService>().OpenAsync(ui.Path)).OpenedInternally);
            Assert.Equal("MarkdownEditor", session.ActivePageKey);
            Assert.True(session.HasInactiveChanges);
            Assert.Contains("![image]", scope.Resolve<IMarkdownDocumentState>().Text);
        }
        finally { explorer.Closed.Execute(null); }
    });

    [WpfFact]
    public Task Insert_UsesOpenSourceAndOneUndoWithoutChangingFileIdentity() => RunAsync(async (scope, ui) =>
    {
        await File.WriteAllTextAsync(ui.Path, "# On disk");
        var session = scope.Resolve<DocumentSession>();
        var editor = scope.Resolve<IRichTextBoxService>();
        var run = new Run("left right");
        var paragraph = new Paragraph(run);
        session.Open("previous.XamlPackage", new XamlPackageFileTemplate(), new FlowDocument(paragraph));
        string? home = session.FilePath;
        Assert.True((await scope.Resolve<IWorkspaceFileOpenService>().OpenAsync(ui.Path)).Success);
        scope.Resolve<IMarkdownDocumentState>().Text = Source;
        Assert.True(session.SelectPage("Home"));
        using var host = new TableEditingTests.EditorHost(editor);
        var position = run.ContentStart.GetPositionAtOffset(5)!;
        editor.Selection.Select(position, position);
        string before = Text(editor);
        await ExecuteAsync(scope.Resolve<IMenuContentViewModel>().InsertMarkdown);
        Assert.Empty(ui.Errors);
        Assert.Equal(home, session.FilePath);
        Assert.Contains("left ", Text(editor));
        Assert.Contains("right", Text(editor));
        Assert.Contains("Heading", Text(editor));
        Assert.DoesNotContain("On disk", Text(editor));
        Assert.Single(editor.Document.Blocks.OfType<Table>());
        Assert.True(editor.CanUndo);
        editor.Undo();
        Assert.Equal(before, Text(editor));
        editor.Redo();
        Assert.Contains("Heading", Text(editor));
        Assert.True(session.SelectPage("MarkdownEditor"));
        Assert.Equal(Source, scope.Resolve<IMarkdownDocumentState>().Text);
    });

    [WpfFact]
    public Task CancelOrReadFailure_PreservesBothDirtyDocuments() => RunAsync(async (scope, ui) =>
    {
        var session = scope.Resolve<DocumentSession>();
        var original = new FlowDocument(new Paragraph(new Run("Unsaved")));
        session.Open("previous.XamlPackage", new XamlPackageFileTemplate(), original);
        session.MarkDirty();
        await File.WriteAllTextAsync(ui.Path, "# Disk");
        Assert.True((await scope.Resolve<IWorkspaceFileOpenService>().OpenAsync(ui.Path)).Success);
        var vm = scope.Resolve<IMarkdownEditorViewModel>();
        vm.MarkdownText = Source;
        await ExecuteAsync(vm.OpenInMainEditor);
        Assert.Equal(1, ui.Prompts);
        Assert.Equal("MarkdownEditor", session.ActivePageKey);
        Assert.Equal(Source, vm.MarkdownText);
        Assert.True(session.IsDirty && session.HasInactiveChanges);
        ui.CancelProgress = true;
        await ExecuteAsync(vm.OpenInMainEditor);
        Assert.Equal(1, ui.Prompts);
        Assert.Empty(ui.Errors);
        ui.CancelProgress = false;
        Assert.True(session.SelectPage("Home"));
        ui.Path += ".missing.md";
        await ExecuteAsync(scope.Resolve<IMenuContentViewModel>().InsertMarkdown);
        Assert.Single(ui.Errors);
        Assert.Same(original, scope.Resolve<IRichTextBoxService>().Document);
        Assert.True(session.IsDirty && session.HasInactiveChanges);
        Assert.Contains("Unsaved", Text(scope.Resolve<IRichTextBoxService>()));
    });

    [WpfFact]
    public Task Recovery_RestoresDraftWithoutAssigningSourcePath() => RunAsync(async (scope, ui) =>
    {
        await File.WriteAllTextAsync(ui.Path, "# Disk");
        Assert.True((await scope.Resolve<IWorkspaceFileOpenService>().OpenAsync(ui.Path)).Success);
        var session = scope.Resolve<DocumentSession>();
        scope.Resolve<IMarkdownDocumentState>().Text = Source;
        await ExecuteAsync(scope.Resolve<IMarkdownEditorViewModel>().OpenInMainEditor);
        var recovery = Assert.IsType<DocumentRecoveryService>(scope.Resolve<IDocumentRecoveryService>());
        await recovery.SaveSnapshotNowAsync();
        session.Close();
        Assert.True(await recovery.RestoreSnapshotAsync());
        Assert.Null(session.FilePath);
        Assert.IsType<XamlPackageFileTemplate>(session.Template);
        Assert.True(session.IsDirty && session.HasInactiveChanges);
        Assert.Contains("Heading", Text(scope.Resolve<IRichTextBoxService>()));
        Assert.True(session.SelectPage("MarkdownEditor"));
        Assert.Equal(ui.Path, session.FilePath);
        Assert.Equal(Source, scope.Resolve<IMarkdownDocumentState>().Text);
    });

    private static string Text(IRichTextBoxService editor) =>
        new TextRange(editor.Document.ContentStart, editor.Document.ContentEnd).Text;

    private static async Task ExecuteAsync(ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter));
        await Assert.IsAssignableFrom<IAsyncCommand>(command).ExecuteAsync(parameter);
    }

    private static Task RunAsync(Func<ILifetimeScope, Dialogs, Task> test) => WpfTestApplication.RunAsync(async app =>
    {
        MemorySettingsProvider.Install();
        using var directory = new ArchiveTestDirectory();
        var ui = new Dialogs { Path = Path.Combine(directory.Path, "Мои заметки.MD") };
        using var container = new Startup().ConfigureServices(app, builder =>
        {
            builder.RegisterInstance(ui).As<IProgressDialogService>().As<IMessageService>().As<IFilePickerService>()
                .As<IDocumentSaveTargetPicker>().As<IDocumentDialogService>();
            builder.RegisterInstance(new SecureFileV2Options { KeyDerivation = new KeyDerivationParameters(1, 8192, 1, 32) });
            builder.RegisterInstance<IWindowManager>(DispatchProxy.Create<IWindowManager, FileExplorerProgressTests.PassiveProxy>());
            builder.RegisterInstance<IRecentDocumentStore>(new JsonRecentDocumentStore(Path.Combine(directory.Path, "recent.json")));
            builder.Register(context => new DocumentRecoveryService(context.Resolve<IDocumentSession>(),
                context.Resolve<IRichTextBoxService>(), context.Resolve<IFlowDocumentSaveService>(),
                context.Resolve<IFlowDocumentLoadService>(), context.Resolve<IFileTemplateRegistry>(), app.Dispatcher,
                Path.Combine(directory.Path, "test.recovery"), markdownDocument: context.Resolve<IMarkdownDocumentState>()))
                .As<IDocumentRecoveryService>().SingleInstance();
        });
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
        await test(scope, ui);
    });

    private sealed class Dialogs : IProgressDialogService, IProgressReporter, IMessageService,
        IFilePickerService, IDocumentSaveTargetPicker, IDocumentDialogService
    {
        public required string Path { get; set; }
        public List<string> Errors { get; } = [];
        public int Prompts { get; private set; }
        public bool CancelProgress { get; set; }
        public bool FormattedCopy { get; private set; }
        public DocumentSaveTarget? SaveTarget { get; set; }
        public Task<string?> PickFileAsync(string? initialDirectory, CancellationToken ct) => Task.FromResult<string?>(Path);
        public DocumentSaveTarget? Pick(string? currentFilePath, IFileTemplate? currentTemplate, bool formattedCopy = false)
        {
            FormattedCopy = formattedCopy;
            return SaveTarget;
        }
        public Task<T> RunAsync<T>(string operationName, Func<IProgressReporter, CancellationToken, Task<T>> operation)
            => operation(this, new CancellationToken(CancelProgress));
        public void Report(double? value, string? currentInfo = null) { }
        public Task<Guid> ShowMessage(string title, string message, bool isCanceled = false)
        {
            if(!isCanceled) Errors.Add(message);
            return Task.FromResult(Guid.NewGuid());
        }
        public void CloseDialog(Guid id) { }
        public bool ShowConfirmation(Guid id) => true;
        public bool ConfirmRecovery() => false;
        public UnsavedChangesChoice ConfirmCloseWithUnsavedChanges() { Prompts++; return UnsavedChangesChoice.Cancel; }
        public void ShowRecoveryError(Exception exception) => throw exception;
        public void ShowRecoveryCleanupError(Exception exception) => throw exception;
    }
}
