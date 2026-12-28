using CryptoBook.Interfaces;

using System.Globalization;
using System.Windows.Documents;

using WpfImage = System.Windows.Controls.Image;

namespace CryptoBook.Services
{
    public sealed class FlowDocumentContentInspector:
        IDocumentContentInspector
    {
        public bool HasPrintableContent(FlowDocument document)
        {
            ArgumentNullException.ThrowIfNull(document);

            for(TextPointer? position = document.ContentStart;
                position is not null &&
                position.CompareTo(document.ContentEnd) < 0;
                position = position.GetNextContextPosition(
                    LogicalDirection.Forward))
            {
                TextPointerContext context = position.GetPointerContext(
                    LogicalDirection.Forward);
                if(context == TextPointerContext.Text &&
                   ContainsVisibleText(position.GetTextInRun(
                       LogicalDirection.Forward)))
                {
                    return true;
                }

                if(context == TextPointerContext.EmbeddedElement)
                    return true;

                if(context == TextPointerContext.ElementStart &&
                   position.GetAdjacentElement(LogicalDirection.Forward) is
                       List or Table)
                {
                    return true;
                }
            }

            return false;
        }

        internal static WpfImage? FindBlockImage(BlockCollection blocks)
        {
            foreach(Block block in blocks)
            {
                if(block is BlockUIContainer { Child: WpfImage image })
                    return image;
                if(block is Section section && FindBlockImage(section.Blocks) is { } nested)
                    return nested;
            }

            return null;
        }

        private static bool ContainsVisibleText(string text) =>
            text.Any(character =>
            {
                UnicodeCategory category = char.GetUnicodeCategory(character);
                return !char.IsWhiteSpace(character) &&
                    category is not UnicodeCategory.Control and
                    not UnicodeCategory.Format;
            });
    }
}
