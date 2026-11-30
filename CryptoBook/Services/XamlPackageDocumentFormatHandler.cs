using CryptoBook.FileTemplates;
using CryptoBook.Interfaces;

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Documents;
using System.Windows.Threading;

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

        protected override Task<ReadOnlyMemory<byte>> PrepareLoadContentAsync(
            ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
            IsXamlPackage(content.Span)
                ? ValidatePackageAsync(content, normalizeLegacy: true, cancellationToken)
                : Task.FromResult(content);

        public override async Task<byte[]> SerializeAsync(
            FlowDocument document, CancellationToken cancellationToken = default)
        {
            byte[] content = await base.SerializeAsync(document, cancellationToken);
            try
            {
                // Проверяем до записи: приложение не должно сохранять пакет,
                // который затем отклонит при открытии.
                await ValidatePackageAsync(content, normalizeLegacy: false, cancellationToken);
                return content;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(content);
                throw;
            }
        }

        private static Task<ReadOnlyMemory<byte>> ValidatePackageAsync(
            ReadOnlyMemory<byte> content, bool normalizeLegacy, CancellationToken cancellationToken)
        {
            return SynchronizationContext.Current is DispatcherSynchronizationContext
                ? Task.Run(Prepare, cancellationToken)
                : Task.FromResult(Prepare());

            ReadOnlyMemory<byte> Prepare()
            {
                using MemoryStream stream = CreateReadStream(content);
                string? legacyDocumentPath = XamlPackageValidator.Validate(stream, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return !normalizeLegacy || legacyDocumentPath is null
                    ? content
                    : XamlPackageValidator.NormalizeLegacyParagraphs(content, legacyDocumentPath);
            }
        }

        protected override void LoadContent(
            FlowDocument document,
            ReadOnlyMemory<byte> content,
            CancellationToken cancellationToken)
        {
            // Исторически документы могли сохраняться под одним расширением
            // в нескольких форматах, поэтому определяем формат по содержимому.
            if(IsXamlPackage(content.Span))
            {
                base.LoadContent(document, content, cancellationToken);
                return;
            }
            if(TryDecodeText(content.Span) is not string text)
                throw XamlPackageValidator.InvalidPackage();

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
            content.StartsWith("PK\u0003\u0004"u8) ||
            content.StartsWith("PK\u0005\u0006"u8) ||
            content.StartsWith("PK\u0007\u0008"u8);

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
    }
}
