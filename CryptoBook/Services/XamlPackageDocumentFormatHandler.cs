using CryptoBook.FileTemplates;
using CryptoBook.Interfaces;

using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Xml.Linq;

namespace CryptoBook.Services
{
    /// <summary>
    /// Загружает XamlPackage и совместимые текстовые представления. Перед загрузкой
    /// нормализует устаревшие прикладные типы абзацев до стандартных элементов WPF.
    /// </summary>
    public sealed class XamlPackageDocumentFormatHandler:
        TextRangeDocumentFormatHandler<XamlPackageFileTemplate>
    {
        public XamlPackageDocumentFormatHandler(IDispatcherService dispatcher)
            : base(dispatcher)
        {
        }

        protected override string DataFormat =>
            System.Windows.DataFormats.XamlPackage;
        protected override bool PreserveTextElements => false;

        public override bool CanHandle(IFileTemplate template) =>
            template is XamlPackageFileTemplate or SecureFileTemplate;

        protected override void RestoreDocumentProperties(
            System.Windows.Documents.FlowDocument document,
            ReadOnlyMemory<byte> content)
        {
            XamlPackageDocumentAppearanceCodec.Restore(document, content);
            XamlPackageBookmarkCodec.Restore(document, content);
        }

        protected override byte[] PreserveDocumentProperties(
            System.Windows.Documents.FlowDocument document,
            byte[] content) =>
            XamlPackageBookmarkCodec.Preserve(document,
                XamlPackageDocumentAppearanceCodec.Preserve(document, content));

        protected override ReadOnlyMemory<byte> PrepareLoadContent(
            ReadOnlyMemory<byte> content)
        {
            if(!IsXamlPackage(content.Span))
                return content;

            // Работаем с копией пакета: исходный массив остаётся нетронутым,
            // а при отсутствии устаревших типов возвращается без изменений.
            using var package = new MemoryStream();
            package.Write(content.Span);
            package.Position = 0;

            using(var archive = new ZipArchive(
                package,
                ZipArchiveMode.Update,
                leaveOpen: true))
            {
                ZipArchiveEntry? documentEntry =
                    archive.GetEntry("Xaml/Document.xaml");
                if(documentEntry is null)
                    return content;

                string xaml;
                using(var reader = new StreamReader(
                    documentEntry.Open(),
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true))
                {
                    xaml = reader.ReadToEnd();
                }

                if(!xaml.Contains(
                    "ParagraphService",
                    StringComparison.Ordinal))
                {
                    return content;
                }

                string normalized = NormalizeApplicationTextElements(xaml);
                documentEntry.Delete();
                ZipArchiveEntry replacement = archive.CreateEntry(
                    "Xaml/Document.xaml",
                    CompressionLevel.Optimal);
                using var writer = new StreamWriter(
                    replacement.Open(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(normalized);
            }

            return package.ToArray();
        }

        protected override void LoadContent(
            FlowDocument document,
            ReadOnlyMemory<byte> content,
            CancellationToken cancellationToken)
        {
            // Исторически документы могли сохраняться под одним расширением
            // в нескольких форматах, поэтому определяем формат по содержимому.
            if(IsXamlPackage(content.Span) || TryDecodeText(content.Span) is not string text)
            {
                base.LoadContent(document, content, cancellationToken);
                return;
            }

            ReadOnlySpan<char> trimmed = text.AsSpan().TrimStart("\uFEFF \t\r\n");
            if(trimmed.StartsWith("<", StringComparison.Ordinal))
            {
                LegacyXamlDocumentImporter.Load(document, text, cancellationToken);
                return;
            }

            string dataFormat = trimmed.StartsWith(@"{\rtf", StringComparison.OrdinalIgnoreCase)
                ? System.Windows.DataFormats.Rtf
                : System.Windows.DataFormats.Text;
            LoadTextRange(document, content, dataFormat);
        }

        private static bool IsXamlPackage(ReadOnlySpan<byte> content) =>
            content.Length >= 4 &&
            content[0] == (byte)'P' &&
            content[1] == (byte)'K' &&
            content[2] is 3 or 5 or 7 &&
            content[3] is 4 or 6 or 8;

        private static string? TryDecodeText(ReadOnlySpan<byte> content)
        {
            try
            {
                string text;
                if(content.Length >= 2 &&
                   content[0] == 0xFF &&
                   content[1] == 0xFE)
                {
                    text = Encoding.Unicode.GetString(content[2..]);
                }
                else if(content.Length >= 2 &&
                        content[0] == 0xFE &&
                        content[1] == 0xFF)
                {
                    text = Encoding.BigEndianUnicode.GetString(content[2..]);
                }
                else
                {
                    if(content.StartsWith(Encoding.UTF8.Preamble))
                        content = content[Encoding.UTF8.Preamble.Length..];
                    text = new UTF8Encoding(
                        encoderShouldEmitUTF8Identifier: false,
                        throwOnInvalidBytes: true).GetString(content);
                }

                foreach(char character in text)
                {
                    if(char.IsControl(character) &&
                       character is not '\t' and not '\r' and not '\n')
                    {
                        return null;
                    }
                }

                return text;
            }
            catch(DecoderFallbackException)
            {
                return null;
            }
        }

        private static string NormalizeApplicationTextElements(string xaml)
        {
            XDocument document = XDocument.Parse(
                xaml,
                LoadOptions.PreserveWhitespace);
            XNamespace application =
                "clr-namespace:CryptoBook.Services;assembly=CryptoBook";
            XNamespace presentation =
                "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

            foreach(XElement element in document
                .Descendants(application + "ParagraphService")
                .ToArray())
            {
                element.Name = presentation + "Paragraph";
            }

            return document.ToString(SaveOptions.DisableFormatting);
        }
    }
}
