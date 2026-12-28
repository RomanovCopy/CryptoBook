using CryptoBook.DTO;
using CryptoBook.Interfaces;

using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media.Imaging;

using WpfImage = System.Windows.Controls.Image;

namespace CryptoBook.Services
{
    /// <summary>
    /// Создаёт компактный снимок логической структуры FlowDocument.
    /// В обычном режиме узлы чистого форматирования пропускаются, но их
    /// структурно значимые потомки поднимаются к ближайшему видимому предку.
    /// </summary>
    public sealed class FlowDocumentStructureBuilder:
        IFlowDocumentStructureBuilder
    {
        private const int PreviewLength = 64;
        private const string BookmarkNamePrefix = "Bookmark_";
        private const string BookmarkMetadataPrefix = "CryptoBook.Bookmark:";
        private const string CaretAnchorText = "\u200B";
        private const string MoveAnchorText = "\u2060";

        public DocumentStructureNode Build(
            FlowDocument document,
            bool includeTextElements)
        {
            ArgumentNullException.ThrowIfNull(document);
            document.VerifyAccess();

            IReadOnlyList<DocumentStructureNode> children = BuildChildren(
                document,
                "FlowDocument",
                includeTextElements);
            return new DocumentStructureNode(
                document,
                "FlowDocument",
                nameof(FlowDocument),
                document.Blocks.Count.ToString(CultureInfo.CurrentCulture),
                "\uE8FD",
                canDelete: false,
                children);
        }

        public bool TryRefreshParagraph(
            DocumentStructureNode node,
            bool includeTextElements)
        {
            ArgumentNullException.ThrowIfNull(node);
            node.Source.VerifyAccess();
            if(node.Source is not Paragraph paragraph ||
               paragraph.Inlines.FirstInline is not Run { NextInline: null } run ||
               IsCaretAnchor(run))
                return false;

            if(includeTextElements)
            {
                if(node.Children.Count != 1 || node.Children[0].IsVisualGroup ||
                   !ReferenceEquals(node.Children[0].Source, run))
                    return false;
            }
            else if(node.Children.Count != 0)
                return false;

            string summary = CreateRunSummary(run);
            node.UpdateSummary(summary);
            if(includeTextElements)
                node.Children[0].UpdateSummary(summary);
            return true;
        }

        private static IReadOnlyList<DocumentStructureNode> BuildChildren(
            FrameworkContentElement parent,
            string parentPath,
            bool includeTextElements)
        {
            if(parent is Run or LineBreak or InlineUIContainer or BlockUIContainer)
                return [];
            if(!includeTextElements && parent is Paragraph paragraph &&
               paragraph.Inlines.FirstInline is null or Run { NextInline: null })
                return [];

            List<DocumentStructureNode>? result = null;
            Dictionary<string, int>? typeIndexes = null;
            using var children = EnumerateChildren(parent).GetEnumerator();
            bool hasChild = children.MoveNext();
            while(hasChild)
            {
                FrameworkContentElement child = children.Current;
                hasChild = children.MoveNext();
                // В компактном режиме Run и LineBreak не могут дать видимых
                // потомков и не влияют на нумерацию других типов.
                if(!includeTextElements && child is Run or LineBreak)
                    continue;

                string typeName = GetTypeName(child);
                typeIndexes ??= new(StringComparer.Ordinal);
                typeIndexes.TryGetValue(typeName, out int index);
                typeIndexes[typeName] = ++index;
                if(IsCaretAnchor(child))
                    continue;

                string path = $"{parentPath}/{typeName}[{index}]";
                if(child is Run run)
                {
                    List<Run>? group = null;
                    Run last = run;
                    while(hasChild && children.Current is Run next &&
                          !IsCaretAnchor(next) &&
                          InlineService.HaveEquivalentRunProperties(last, next))
                    {
                        group ??= [run];
                        group.Add(next);
                        last = next;
                        hasChild = children.MoveNext();
                    }

                    if(group is not null)
                        typeIndexes[typeName] += group.Count - 1;

                    (result ??= []).Add(new DocumentStructureNode(
                        run, path, typeName, CreateRunSummary(run, group),
                        GetGlyph(run), canDelete: true, [], group));
                    continue;
                }

                IReadOnlyList<DocumentStructureNode> nested = BuildChildren(
                    child, path, includeTextElements);
                if(!includeTextElements && !IsStructuralElement(child))
                {
                    if(nested.Count > 0)
                        (result ??= []).AddRange(nested);
                    continue;
                }

                bool bookmark = IsBookmark(child);
                (result ??= []).Add(new DocumentStructureNode(
                    child, path, typeName, CreateSummary(child, bookmark),
                    GetGlyph(child), child is TextElement && !bookmark, nested));
            }

            return result is null ? [] : result;
        }

        private static IEnumerable<FrameworkContentElement> EnumerateChildren(
            FrameworkContentElement source)
        {
            switch(source)
            {
                case FlowDocument document:
                    foreach(Block block in document.Blocks)
                        yield return block;
                    break;

                case Section section:
                    foreach(Block block in section.Blocks)
                        yield return block;
                    break;

                case Paragraph paragraph:
                    foreach(Inline inline in paragraph.Inlines)
                        yield return inline;
                    break;

                case System.Windows.Documents.List list:
                    foreach(ListItem item in list.ListItems)
                        yield return item;
                    break;

                case ListItem item:
                    foreach(Block block in item.Blocks)
                        yield return block;
                    break;

                case Table table:
                    foreach(TableRowGroup group in table.RowGroups)
                        yield return group;
                    break;

                case TableRowGroup group:
                    foreach(TableRow row in group.Rows)
                        yield return row;
                    break;

                case TableRow row:
                    foreach(TableCell cell in row.Cells)
                        yield return cell;
                    break;

                case TableCell cell:
                    foreach(Block block in cell.Blocks)
                        yield return block;
                    break;

                case Span span:
                    foreach(Inline inline in span.Inlines)
                        yield return inline;
                    break;

                case AnchoredBlock anchoredBlock:
                    foreach(Block block in anchoredBlock.Blocks)
                        yield return block;
                    break;
            }
        }

        private static bool IsStructuralElement(
            FrameworkContentElement source) =>
            source is Block or
            ListItem or
            TableRowGroup or
            TableRow or
            TableCell or
            Hyperlink or
            AnchoredBlock or
            InlineUIContainer;

        private static bool IsBookmark(FrameworkContentElement source) =>
            source is Span span &&
            (span.Name.StartsWith(
                 BookmarkNamePrefix,
                 StringComparison.Ordinal) ||
             span.Tag is string metadata &&
             metadata.StartsWith(
                 BookmarkMetadataPrefix,
                 StringComparison.Ordinal));

        private static bool IsCaretAnchor(FrameworkContentElement source) =>
            source is Run run &&
            run.ContentStart.GetTextRunLength(LogicalDirection.Forward) == 1 &&
            run.Text is CaretAnchorText or MoveAnchorText;

        private static string CreateSummary(
            FrameworkContentElement source,
            bool isProtectedBookmark)
        {
            if(isProtectedBookmark)
                return "[bookmark]";

            return source switch
            {
                Paragraph paragraph => CreateParagraphSummary(paragraph),
                Hyperlink hyperlink when hyperlink.NavigateUri is not null =>
                    hyperlink.NavigateUri.ToString(),
                System.Windows.Documents.List list =>
                    list.ListItems.Count.ToString(
                        CultureInfo.CurrentCulture),
                Table table => CreateTableSummary(table),
                TableRow row => row.Cells.Count.ToString(
                    CultureInfo.CurrentCulture),
                InlineUIContainer inlineContainer =>
                    CreateUiSummary(inlineContainer.Child),
                BlockUIContainer blockContainer =>
                    CreateUiSummary(blockContainer.Child),
                AnchoredBlock anchoredBlock =>
                    FlowDocumentContentInspector.FindBlockImage(anchoredBlock.Blocks) is WpfImage image
                        ? CreateUiSummary(image)
                        : string.Empty,
                _ => string.Empty
            };
        }

        private static string CreateTableSummary(Table table)
        {
            int rows = table.RowGroups.Sum(group => group.Rows.Count);
            int columns = Math.Max(
                table.Columns.Count,
                table.RowGroups
                .SelectMany(group => group.Rows)
                .Select(row => row.Cells.Count)
                .DefaultIfEmpty(0)
                .Max());
            return $"{rows} × {columns}";
        }

        private static string CreateUiSummary(UIElement? child)
        {
            if(child is not WpfImage image)
                return child?.GetType().Name ?? string.Empty;

            if(image.Source is BitmapSource bitmap &&
               bitmap.PixelWidth > 0 &&
               bitmap.PixelHeight > 0)
            {
                return $"Image {bitmap.PixelWidth} × {bitmap.PixelHeight}";
            }

            return "Image";
        }

        private static string GetGlyph(FrameworkContentElement source) =>
            source switch
            {
                FlowDocument => "\uE8FD",
                Table or TableRowGroup or TableRow or TableCell => "\uE80A",
                System.Windows.Documents.List or ListItem => "\uEA37",
                Hyperlink => "\uE71B",
                InlineUIContainer or BlockUIContainer or AnchoredBlock => "\uEB9F",
                Run or Span or LineBreak => "\uE8D2",
                _ => "\uE8A5"
            };

        private static string GetTypeName(FrameworkContentElement source) =>
            source switch
            {
                FlowDocument => nameof(FlowDocument),
                Paragraph => nameof(Paragraph),
                Section => nameof(Section),
                System.Windows.Documents.List => nameof(System.Windows.Documents.List),
                ListItem => nameof(ListItem),
                Table => nameof(Table),
                TableRowGroup => nameof(TableRowGroup),
                TableRow => nameof(TableRow),
                TableCell => nameof(TableCell),
                Hyperlink => nameof(Hyperlink),
                Figure => nameof(Figure),
                Floater => nameof(Floater),
                InlineUIContainer => nameof(InlineUIContainer),
                BlockUIContainer => nameof(BlockUIContainer),
                Run => nameof(Run),
                Span => nameof(Span),
                LineBreak => nameof(LineBreak),
                _ => source.GetType().Name
            };

        private static string CreateParagraphSummary(Paragraph paragraph)
        {
            if(paragraph.Inlines.FirstInline is Run { NextInline: null } run)
                return CreateRunSummary(run);

            // Для сложных абзацев оставляем WPF правила преобразования
            // вложенных блоков и объектов в текст. Читаем диапазон частями.
            var preview = new Preview();
            TextPointer end = paragraph.ContentEnd;
            TextPointer start = paragraph.ContentStart;
            while(start.CompareTo(end) < 0)
            {
                TextPointer next = start.GetPositionAtOffset(PreviewLength * 2) ?? end;
                if(next.CompareTo(end) > 0)
                    next = end;
                if(preview.Append(new TextRange(start, next).Text))
                    break;
                start = next;
            }

            return preview.ToString();
        }

        private static string CreateRunSummary(Run first, IReadOnlyList<Run>? group = null)
        {
            var preview = new Preview();
            var buffer = new char[PreviewLength * 2];
            for(int i = 0; i < (group?.Count ?? 1); i++)
            {
                TextPointer start = (group?[i] ?? first).ContentStart;
                int count;
                while((count = start.GetTextInRun(LogicalDirection.Forward, buffer, 0, buffer.Length)) > 0)
                {
                    if(preview.Append(buffer.AsSpan(0, count)))
                        return preview.ToString();
                    if(count < buffer.Length)
                        break;
                    start = start.GetPositionAtOffset(count);
                }
            }

            return preview.ToString();
        }

        private sealed class Preview
        {
            private readonly StringBuilder text = new(PreviewLength);
            private bool space;
            private bool truncated;

            public bool Append(ReadOnlySpan<char> value)
            {
                foreach(char character in value)
                {
                    if(char.GetUnicodeCategory(character) is UnicodeCategory.Control or UnicodeCategory.Format)
                        continue;

                    if(char.IsWhiteSpace(character))
                    {
                        space = text.Length > 0;
                        continue;
                    }

                    // Сжатый пробел и следующая буква должны поместиться
                    // вместе. Не разрезаем суррогатную пару на границе.
                    int needed = (space ? 1 : 0) + (char.IsHighSurrogate(character) ? 2 : 1);
                    if(text.Length + needed > PreviewLength)
                    {
                        truncated = true;
                        return true;
                    }

                    if(space)
                        text.Append(' ');
                    space = false;
                    text.Append(character);
                    if(text.Length == PreviewLength)
                    {
                        truncated = true;
                        return true;
                    }
                }

                return false;
            }

            public override string ToString() => text.Length == 0
                ? string.Empty
                : truncated ? $"“{text}…”" : $"“{text}”";
        }
    }
}
