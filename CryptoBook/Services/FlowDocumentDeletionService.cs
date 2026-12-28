using CryptoBook.Interfaces;

using System.Windows;
using System.Windows.Documents;

using WpfImage = System.Windows.Controls.Image;

namespace CryptoBook.Services
{
    /// <summary>
    /// Удаляет элемент или группу соседних Run как одну правку редактора.
    /// </summary>
    public sealed class FlowDocumentDeletionService(
        IRichTextBoxService richTextBox,
        IFlowDocumentWalker documentWalker,
        IFlowDocumentContentService contentService,
        IEmbeddedImageLayoutService imageLayoutService,
        IBookmarkService bookmarkService,
        IDocumentSession documentSession)
    {
        internal bool Remove(IReadOnlyList<TextElement> elements)
        {
            FlowDocument document = richTextBox.Document;
            document.VerifyAccess();
            TextElement first = elements[0];
            DependencyObject? owner = first.Parent;
            int caretOffset = GetElementOffset(document, first);
            long revisionBefore = documentSession.Revision;

            if(elements.Count == 1 && first is Block &&
               ReferenceEquals(owner, document) && document.Blocks.Count == 1)
            {
                // ClearDocument сам открывает блок изменений и сбрасывает
                // оформление листа, выделение и параметры последующего ввода.
                richTextBox.ClearDocument();
            }
            else
            {
                richTextBox.BeginChange();
                try
                {
                    bool removed = false;
                    foreach(TextElement element in elements)
                    {
                        WpfImage? image = FindOwnedImage(element);
                        removed |= (image is not null && imageLayoutService.Remove(image)) ||
                            documentWalker.Remove(element);
                    }

                    if(!removed)
                        return false;

                    EnsureEditableOwner(owner, document);
                }
                finally
                {
                    richTextBox.EndChange();
                }
            }

            bookmarkService.RebuildIndexFromDocument(richTextBox);
            if(documentSession.Revision == revisionBefore)
                documentSession.MarkDirty();
            RestoreCaret(document, caretOffset);
            return true;
        }

        private void EnsureEditableOwner(DependencyObject? owner, FlowDocument document)
        {
            switch(owner)
            {
                case ListItem item when item.Blocks.Count == 0:
                    item.Blocks.Add(contentService.CreateParagraph());
                    break;
                case TableCell cell when cell.Blocks.Count == 0:
                    cell.Blocks.Add(contentService.CreateParagraph());
                    break;
                case Section section when section.Blocks.Count == 0:
                    section.Blocks.Add(contentService.CreateParagraph());
                    break;
                case FlowDocument when document.Blocks.Count == 0:
                    document.Blocks.Add(contentService.CreateParagraph());
                    break;
                case AnchoredBlock { Blocks.Count: 0 }:
                case System.Windows.Documents.List { ListItems.Count: 0 }:
                case TableRow { Cells.Count: 0 }:
                case TableRowGroup { Rows.Count: 0 }:
                case Table { RowGroups.Count: 0 }:
                    var element = (TextElement)owner;
                    DependencyObject? parent = element.Parent;
                    if(documentWalker.Remove(element))
                        EnsureEditableOwner(parent, document);
                    break;
            }
        }

        private void RestoreCaret(FlowDocument document, int offset)
        {
            int documentLength = document.ContentStart.GetOffsetToPosition(
                document.ContentEnd);
            int targetOffset = Math.Clamp(offset, 0, documentLength);
            TextPointer? position = document.ContentStart.GetPositionAtOffset(
                targetOffset,
                LogicalDirection.Forward);
            TextPointer insertion =
                position?.GetInsertionPosition(LogicalDirection.Forward) ??
                position?.GetInsertionPosition(LogicalDirection.Backward) ??
                document.ContentStart.GetInsertionPosition(
                    LogicalDirection.Forward) ??
                document.ContentStart;

            richTextBox.CaretPosition = insertion;
            richTextBox.Selection.Select(insertion, insertion);
            richTextBox.Focus();
            richTextBox.ScrollToCaret();
        }

        private static int GetElementOffset(
            FlowDocument document,
            TextElement element)
        {
            try
            {
                return document.ContentStart.GetOffsetToPosition(
                    element.ElementStart);
            }
            catch(InvalidOperationException)
            {
                return 0;
            }
        }

        private static WpfImage? FindOwnedImage(TextElement element) =>
            element switch
            {
                InlineUIContainer { Child: WpfImage image } => image,
                BlockUIContainer { Child: WpfImage image } => image,
                Figure figure => FlowDocumentContentInspector.FindBlockImage(figure.Blocks),
                _ => null
            };
    }
}
