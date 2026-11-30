using CryptoBook.Interfaces;

using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Documents;

namespace CryptoBook.Services
{
    public abstract class TextRangeDocumentFormatHandler<TTemplate>:
        IDocumentFormatHandler
        where TTemplate: IFileTemplate
    {
        private readonly IDispatcherService dispatcher;

        protected TextRangeDocumentFormatHandler(
            IDispatcherService dispatcher)
        {
            this.dispatcher = dispatcher
                ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        protected abstract string DataFormat { get; }
        protected virtual bool PreserveTextElements => true;
        protected virtual Task<ReadOnlyMemory<byte>> PrepareLoadContentAsync(
            ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
            Task.FromResult(content);

        public virtual bool CanHandle(IFileTemplate template) =>
            template is TTemplate;

        public async Task LoadAsync(
            FlowDocument document,
            ReadOnlyMemory<byte> content,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(document);

            ReadOnlyMemory<byte> buffer = await PrepareLoadContentAsync(content, cancellationToken);

            await dispatcher.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                if(buffer.Length == 0)
                {
                    document.Blocks.Clear();
                    document.Blocks.Add(new Paragraph());
                    RestoreDocumentProperties(document, buffer);
                    return;
                }

                var loadedDocument = new FlowDocument();
                LoadContent(loadedDocument, buffer, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                document.Blocks.Clear();
                foreach(Block block in loadedDocument.Blocks.ToList())
                {
                    loadedDocument.Blocks.Remove(block);
                    document.Blocks.Add(block);
                }

                if(document.Blocks.Count == 0)
                    document.Blocks.Add(new Paragraph());

                RestoreDocumentProperties(document, buffer);
            });
        }

        protected virtual void LoadContent(
            FlowDocument document,
            ReadOnlyMemory<byte> content,
            CancellationToken cancellationToken) =>
            LoadTextRange(document, content, DataFormat);

        protected static void LoadTextRange(
            FlowDocument document,
            ReadOnlyMemory<byte> content,
            string dataFormat)
        {
            using MemoryStream stream = CreateReadStream(content);
            new TextRange(document.ContentStart, document.ContentEnd).Load(stream, dataFormat);
        }

        public virtual Task<byte[]> SerializeAsync(
            FlowDocument document,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(document);

            return dispatcher.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return PreserveDocumentProperties(
                    document,
                    Serialize(document));
            });
        }

        /// <summary>
        /// Восстанавливает свойства уровня FlowDocument, которые TextRange.Load
        /// не переносит вместе с содержимым документа.
        /// </summary>
        protected virtual void RestoreDocumentProperties(
            FlowDocument document,
            ReadOnlyMemory<byte> content)
        {
        }

        /// <summary>
        /// Добавляет к сериализованному содержимому свойства уровня
        /// FlowDocument, которые TextRange.Save не сохраняет самостоятельно.
        /// </summary>
        protected virtual byte[] PreserveDocumentProperties(
            FlowDocument document,
            byte[] content) =>
            content;

        private byte[] Serialize(FlowDocument document)
        {
            using var stream = new MemoryStream();
            var range = new TextRange(
                document.ContentStart,
                document.ContentEnd);
            range.Save(
                stream,
                DataFormat,
                preserveTextElements: PreserveTextElements);
            return stream.ToArray();
        }

        protected static MemoryStream CreateReadStream(
            ReadOnlyMemory<byte> content)
        {
            if(MemoryMarshal.TryGetArray(content, out ArraySegment<byte> segment))
            {
                return new MemoryStream(
                    segment.Array!,
                    segment.Offset,
                    segment.Count,
                    writable: false,
                    publiclyVisible: true);
            }

            return new MemoryStream(content.ToArray(), writable: false);
        }
    }
}
