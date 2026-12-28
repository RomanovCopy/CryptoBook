using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

public sealed partial class DocumentStructureTests
{
    [WpfFact]
    public void Build_PreservesPathsWhenSkippingFormattingMarkersAndGroupedRuns()
    {
        var paragraph = new Paragraph();
        paragraph.Inlines.Add(new Run("1"));
        paragraph.Inlines.Add(new Run("2"));
        paragraph.Inlines.Add(new Run("\u2060"));
        var third = new Run("3");
        paragraph.Inlines.Add(third);
        paragraph.Inlines.Add(new Bold(new Run("4")));
        var link = new Hyperlink(new Run("5"));
        paragraph.Inlines.Add(new Span(new Italic(link)));
        var document = new FlowDocument(paragraph);
        var builder = new FlowDocumentStructureBuilder();
        var compact = Assert.Single(builder.Build(document, false).Children);
        var detailed = Assert.Single(builder.Build(document, true).Children);
        Assert.Equal("“12345”", compact.Summary);
        Assert.Equal(compact.Summary, detailed.Summary);
        Assert.Equal("FlowDocument/Paragraph[1]/Span[2]/Span[1]/Hyperlink[1]",
            Assert.Single(compact.Children).Path);
        Assert.Equal(compact.Children[0].Path, FindNode(detailed, link).Path);
        Assert.Equal("FlowDocument/Paragraph[1]/Run[4]", FindNode(detailed, third).Path);
        Assert.True(detailed.Children[0].IsVisualGroup);
    }

    [WpfFact]
    public void Preview_NormalizesAcrossRunsAndStopsAtVisibleLimit()
    {
        var paragraph = new Paragraph(new Run(new string(' ', 400) + "ab\t\u200B  "));
        paragraph.Inlines.Add(new Run("\u2060\u00A0" + new string('c', 61) + new string('d', 100_000)));
        var document = new FlowDocument(paragraph);
        var builder = new FlowDocumentStructureBuilder();
        DocumentStructureNode node = Assert.Single(builder.Build(document, true).Children);
        Assert.Equal($"“ab {new string('c', 61)}…”", node.Summary);
        Assert.Equal(node.Summary, Assert.Single(node.Children).Summary);
        Assert.Equal(node.Summary, Assert.Single(builder.Build(document, false).Children).Summary);
    }

    [WpfFact]
    public void Preview_PreservesWordBoundariesAndSurrogatesAtLimit()
    {
        string prefix = new('a', 63);
        Assert.Equal($"“{prefix}”", Preview(prefix + "  "));
        Assert.Equal($"“{prefix}…”", Preview(prefix + "  b"));
        Assert.Equal($"“{prefix}…”", Preview(prefix + "🌍"));
        Assert.Equal($"“{prefix}b…”", Preview(prefix + "b"));
        Assert.Empty(Preview("\u2060\t\r\n\u200B   "));

        static string Preview(string text)
        {
            var document = new FlowDocument(new Paragraph(new Run(text)));
            return new FlowDocumentStructureBuilder().Build(document, false).Children[0].Summary;
        }
    }

    [WpfFact]
    public void Preview_PreservesWpfTextAroundEmbeddedContentAndBreaks()
    {
        var paragraph = new Paragraph(new Run("one"));
        paragraph.Inlines.Add(new LineBreak());
        paragraph.Inlines.Add(new Span(new Run("two")));
        paragraph.Inlines.Add(new InlineUIContainer(new Image()));
        paragraph.Inlines.Add(new Run("three"));
        paragraph.Inlines.Add(new Figure(new Paragraph(new Run("four"))));
        paragraph.Inlines.Add(new Run("five"));
        var document = new FlowDocument(paragraph);
        string expected = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text
            .Replace("\r", "").Replace("\n", "");
        var node = Assert.Single(new FlowDocumentStructureBuilder().Build(document, false).Children);
        Assert.Equal($"“{expected}”", node.Summary);
    }

    [WpfFact]
    public async Task Refresh_UpdatesStructureInWindow()
    {
        string? report = Environment.GetEnvironmentVariable("CRYPTOBOOK_STRUCTURE_QA_DIR");
        await MeasureRefreshAsync(32, null);
        if(!string.IsNullOrWhiteSpace(report))
        {
            Directory.CreateDirectory(report);
            await MeasureRefreshAsync(1_000, report);
            await MeasureRefreshAsync(5_000, report);
        }
    }

    private static async Task MeasureRefreshAsync(int count, string? report)
    {
        TestContext context = CreateContext();
        var editor = context.RichTextBox;
        var panel = context.ViewModel;
        var document = new FlowDocument();
        string text = string.Concat(Enumerable.Repeat("1234567890123456789012345678 ", 6));
        for(int i = 0; i < count; i++)
            document.Blocks.Add(new Paragraph(new Run(text)));
        editor.ReplaceDocument(document);
        var builder = new FlowDocumentStructureBuilder();
        var host = CreateStructureWindow(context);
        host.Show();
        try
        {
            panel.ToggleCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var first = (Paragraph)document.Blocks.FirstBlock!;
            var run = (Run)first.Inlines.FirstInline!;
            for(int i = 0; i <= (report is null ? 0 : 7); i++)
            {
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                DocumentStructureNode root = builder.Build(document, false);
                double buildMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long buildBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                Assert.Equal(count, root.Children.Count);

                allocated = GC.GetAllocatedBytesForCurrentThread();
                start = Stopwatch.GetTimestamp();
                panel.RefreshCommand.Execute(null);
                host.UpdateLayout();
                double refreshMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long refreshBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                var last = panel.Nodes[0].Children[^1];
                start = Stopwatch.GetTimestamp();
                for(int j = 0; j < 20; j++)
                    Assert.True(panel.MoveUpCommand.CanExecute(last));
                double moveMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

                var previous = panel.Nodes[0];
                var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.Nodes.CollectionChanged += OnCollectionChanged;
                previous.Children[0].PropertyChanged += OnSummaryChanged;
                editor.CaretPosition = run.ContentStart;
                start = Stopwatch.GetTimestamp();
                editor.InsertTextAtCaret("x");
                await updated.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                double editMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                panel.Nodes.CollectionChanged -= OnCollectionChanged;
                previous.Children[0].PropertyChanged -= OnSummaryChanged;
                Assert.StartsWith("“x", panel.Nodes[0].Children[0].Summary);
                bool rebuilt = !ReferenceEquals(previous, panel.Nodes[0]);
                if(report is not null && i != 0)
                    File.AppendAllText(Path.Combine(report, "structure.jsonl"), JsonSerializer.Serialize(new
                    {
                        count, buildMs, buildBytes, refreshMs, refreshBytes, moveMs, editMs, rebuilt
                    }) + Environment.NewLine);
                Assert.False(rebuilt);
                editor.Undo();
                panel.RefreshCommand.Execute(null);
                Assert.Equal(text, run.Text);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

                void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    if(panel.Nodes.Count > 0)
                        updated.TrySetResult();
                }

                void OnSummaryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if(args.PropertyName == nameof(DocumentStructureNode.Summary))
                        updated.TrySetResult();
                }
            }
        }
        finally
        {
            panel.ToggleCommand.Execute(null);
            host.Close();
        }
    }

    private sealed class StructureWindow : Window, IDisposable
    {
        public void Dispose() => Close();
    }

    private static StructureWindow CreateStructureWindow(TestContext context)
    {
        var tree = (TreeView)XamlReader.Parse("""
            <TreeView xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      Width="280" VirtualizingStackPanel.IsVirtualizing="True"
                      VirtualizingStackPanel.VirtualizationMode="Recycling">
                <TreeView.ItemTemplate>
                    <HierarchicalDataTemplate ItemsSource="{Binding Children}">
                        <TextBlock Text="{Binding DisplayName}"/>
                    </HierarchicalDataTemplate>
                </TreeView.ItemTemplate>
                <TreeView.ItemContainerStyle>
                    <Style TargetType="TreeViewItem">
                        <Setter Property="IsExpanded" Value="{Binding IsExpanded, Mode=TwoWay}"/>
                        <Setter Property="IsSelected" Value="{Binding IsSelected, Mode=TwoWay}"/>
                    </Style>
                </TreeView.ItemContainerStyle>
            </TreeView>
            """);
        tree.ItemsSource = context.ViewModel.Nodes;
        DockPanel.SetDock(tree, Dock.Right);
        return new StructureWindow
        {
            Width = 900, Height = 480, ShowInTaskbar = false, ShowActivated = false,
            Content = new DockPanel { Children = { tree, context.RichTextBox.Service } }
        };
    }

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Typing_UpdatesOnlySingleRunParagraphAndMatchesFullBuild(bool detailed)
    {
        TestContext context = CreateContext();
        var panel = context.ViewModel;
        var editor = context.RichTextBox;
        var run = new Run("ab");
        var paragraph = new Paragraph(run);
        var document = new FlowDocument(paragraph);
        document.Blocks.Add(new Paragraph(new Run("untouched")));
        editor.ReplaceDocument(document);
        using var host = CreateStructureWindow(context);
        host.Show();
        panel.IncludeTextElements = detailed;
        panel.ToggleCommand.Execute(null);
        DocumentStructureNode root = panel.Nodes[0];
        DocumentStructureNode node = root.Children[0];
        node.IsExpanded = true;
        node.IsSelected = true;
        var changes = new List<string?>();
        node.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        editor.CaretPosition = run.ContentStart.GetPositionAtOffset(1);
        editor.InsertTextAtCaret("c");
        editor.InsertTextAtCaret("d");
        await WaitForRefreshAsync();
        Assert.Equal("acdb", run.Text);
        AssertMatchesFullBuild(context);
        Assert.Same(root, panel.Nodes[0]);
        Assert.True(node.IsExpanded);
        Assert.True(node.IsSelected);
        Assert.Equal([nameof(node.Summary), nameof(node.DisplayName)], changes);

        run.ContentStart.DeleteTextInRun(1);
        await WaitForRefreshAsync();
        Assert.Same(root, panel.Nodes[0]);
        AssertMatchesFullBuild(context);
    }

    [WpfFact]
    public async Task Refresh_FallsBackForPasteUndoRedoAndChangesInDifferentParagraphs()
    {
        TestContext context = CreateContext();
        var editor = context.RichTextBox;
        var panel = context.ViewModel;
        var first = new Run("ab");
        var second = new Run("cd");
        var document = new FlowDocument(new Paragraph(first));
        document.Blocks.Add(new Paragraph(second));
        editor.ReplaceDocument(document);
        using var host = CreateStructureWindow(context);
        host.Show();
        panel.ToggleCommand.Execute(null);

        await VerifyRebuildAsync(() =>
        {
            editor.CaretPosition = first.ContentStart;
            editor.InsertTextAtCaret("x");
            editor.CaretPosition = second.ContentStart;
            editor.InsertTextAtCaret("y");
        });
        await VerifyRebuildAsync(editor.Undo);
        await VerifyRebuildAsync(editor.Redo);
        await VerifyRebuildAsync(() =>
        {
            editor.Service.RaiseEvent(new DataObjectPastingEventArgs(
                new DataObject(DataFormats.UnicodeText, "x"), false, DataFormats.UnicodeText));
            editor.InsertTextAtCaret("x");
        });
        await VerifyRebuildAsync(() =>
        {
            editor.InsertTextAtCaret("many");
            editor.InsertTextAtCaret("z");
        });

        async Task VerifyRebuildAsync(Action change)
        {
            DocumentStructureNode root = panel.Nodes[0];
            change();
            await WaitForRefreshAsync();
            Assert.NotSame(root, panel.Nodes[0]);
            AssertMatchesFullBuild(context);
        }
    }

    [WpfFact]
    public async Task Refresh_ClosedOrReplacedDocumentDiscardsPendingEditAndIndex()
    {
        var builder = new CountingBuilder();
        TestContext context = CreateContext(builder);
        var panel = context.ViewModel;
        var editor = context.RichTextBox;
        var document = new FlowDocument(new Paragraph(new Run("first")));
        document.Blocks.Add(new Paragraph(new Run("second")));
        editor.ReplaceDocument(document);
        using var host = CreateStructureWindow(context);
        host.Show();
        editor.InsertTextAtCaret("x");
        await WaitForRefreshAsync();
        Assert.Equal(0, builder.Builds);
        panel.ToggleCommand.Execute(null);
        var last = panel.Nodes[0].Children[^1];
        Assert.True(panel.MoveUpCommand.CanExecute(last));
        editor.InsertTextAtCaret("y");
        panel.ToggleCommand.Execute(null);
        Assert.False(panel.MoveUpCommand.CanExecute(last));
        editor.InsertTextAtCaret("z");
        await WaitForRefreshAsync();
        Assert.Empty(panel.Nodes);
        Assert.Equal(1, builder.Builds);

        panel.ToggleCommand.Execute(null);
        panel.Nodes[0].Children[0].IsExpanded = true;
        editor.InsertTextAtCaret("a");
        var replacement = new FlowDocument(new Paragraph(new Run("new")));
        editor.ReplaceDocument(replacement);
        await WaitForRefreshAsync();
        Assert.Equal(3, builder.Builds);
        Assert.Equal(0, builder.Updates);
        Assert.Same(replacement, panel.Nodes[0].Source);
        Assert.False(panel.Nodes[0].Children[0].IsExpanded);
        AssertMatchesFullBuild(context);
        editor.InsertTextAtCaret("b");
        panel.Dispose();
        Assert.False(panel.IsOpen);
        Assert.Empty(panel.Nodes);
        editor.ReplaceDocument(document);
        await WaitForRefreshAsync();
        Assert.Equal(3, builder.Builds);
        Assert.Equal(0, builder.Updates);
    }

    [WpfFact]
    public async Task GroupedRuns_RebuildOnEditAndDeleteAsSingleUndoUnit()
    {
        TestContext context = CreateContext();
        var panel = context.ViewModel;
        var editor = context.RichTextBox;
        var first = new Run("ab");
        var paragraph = new Paragraph(first);
        paragraph.Inlines.Add(new Run("cd"));
        editor.ReplaceDocument(new FlowDocument(paragraph));
        using var host = CreateStructureWindow(context);
        host.Show();
        panel.IncludeTextElements = true;
        panel.ToggleCommand.Execute(null);
        DocumentStructureNode root = panel.Nodes[0];
        editor.CaretPosition = first.ContentStart.GetPositionAtOffset(1);
        editor.InsertTextAtCaret("x");
        await WaitForRefreshAsync();
        Assert.NotSame(root, panel.Nodes[0]);
        AssertMatchesFullBuild(context);
        var group = Assert.Single(panel.Nodes[0].Children[0].Children);
        Assert.True(group.IsVisualGroup);
        long revision = context.DocumentSession.Revision;
        await ((IAsyncCommand)panel.DeleteCommand).ExecuteAsync(group);
        Assert.Equal(revision + 1, context.DocumentSession.Revision);
        Assert.Empty(GetBlockText(paragraph));
        AssertMatchesFullBuild(context);
        editor.Undo();
        await WaitForRefreshAsync();
        Assert.Equal("axbcd", GetBlockText(paragraph));
        AssertMatchesFullBuild(context);
        editor.Redo();
        await WaitForRefreshAsync();
        Assert.Empty(GetBlockText(paragraph));
        AssertMatchesFullBuild(context);
        editor.InsertTextAtCaret("typed");
        Assert.Equal("typed", GetBlockText(paragraph));
    }

    [WpfFact]
    public async Task Delete_ImageRemovesAnchorsAndCellContentRemainsEditable()
    {
        TestContext context = CreateContext();
        var panel = context.ViewModel;
        var editor = context.RichTextBox;
        var figure = new Figure(new BlockUIContainer(new Image()));
        var paragraph = new Paragraph(new Run("\u200B"));
        paragraph.Inlines.Add(figure);
        paragraph.Inlines.Add(new Run("\u200B"));
        var cell = new TableCell(paragraph);
        var row = new TableRow();
        row.Cells.Add(cell);
        var group = new TableRowGroup();
        group.Rows.Add(row);
        var table = new Table();
        table.RowGroups.Add(group);
        editor.ReplaceDocument(new FlowDocument(table));
        panel.ToggleCommand.Execute(null);
        var delete = (IAsyncCommand)panel.DeleteCommand;
        await delete.ExecuteAsync(FindNode(panel.Nodes[0], figure));
        Assert.Empty(paragraph.Inlines);
        await delete.ExecuteAsync(FindNode(panel.Nodes[0], paragraph));
        var replacement = Assert.IsAssignableFrom<Paragraph>(Assert.Single(cell.Blocks));
        Assert.NotSame(paragraph, replacement);
        editor.InsertTextAtCaret("typed");
        Assert.Equal("typed", GetBlockText(replacement));
    }

    private sealed class CountingBuilder : IFlowDocumentStructureBuilder
    {
        private readonly FlowDocumentStructureBuilder builder = new();
        public int Builds { get; private set; }
        public int Updates { get; private set; }

        public DocumentStructureNode Build(FlowDocument document, bool includeTextElements)
        {
            Builds++;
            return builder.Build(document, includeTextElements);
        }

        public bool TryRefreshParagraph(DocumentStructureNode node, bool includeTextElements)
        {
            Updates++;
            return builder.TryRefreshParagraph(node, includeTextElements);
        }
    }

    private static async Task WaitForRefreshAsync()
    {
        await Task.Delay(350);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void AssertMatchesFullBuild(TestContext context)
    {
        var panel = context.ViewModel;
        var expected = new FlowDocumentStructureBuilder().Build(
            context.RichTextBox.Document, panel.IncludeTextElements);
        Assert.Equal(Flatten(expected).Select(Describe), Flatten(Assert.Single(panel.Nodes)).Select(Describe));

        static object Describe(DocumentStructureNode node) =>
            (node.Source, node.Path, node.DisplayName, node.CanDelete, node.Children.Count, node.RepresentedSources.Count);
    }
}
