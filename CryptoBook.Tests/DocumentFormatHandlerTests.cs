using CryptoBook.FileTemplates;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;

using Xunit;

namespace CryptoBook.Tests;

public sealed class DocumentFormatHandlerTests
{
    [StaFact]
    public async Task XamlPackage_CreatesLoadableNonEmptyDocument()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());

        byte[] content = await new XamlPackageFileTemplate()
            .GetInitialContentAsync(CancellationToken.None);
        var document = new FlowDocument();

        await handler.LoadAsync(document, content);

        Assert.NotEmpty(content);
        Assert.NotNull(document.Blocks.FirstBlock);
    }

    [StaFact]
    public async Task Rtf_CreatesDocumentWithInitialText()
    {
        var handler = new RtfDocumentFormatHandler(CreateDispatcher());

        byte[] content = await new RichTextFileTemplate()
            .GetInitialContentAsync(CancellationToken.None);
        var document = new FlowDocument();
        await handler.LoadAsync(document, content);

        string text = new TextRange(
            document.ContentStart,
            document.ContentEnd).Text;

        Assert.NotEmpty(content);
        Assert.Contains(
            LocalizationManager.GetString("FileTemplate.NewDocument"),
            text);
    }

    [StaFact]
    public async Task XamlPackage_PreservesEmbeddedImageDimensions()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        Image loadedImage = await RoundTripImage(handler);

        Assert.Equal(120, loadedImage.Width);
        Assert.Equal(60, loadedImage.Height);
        Assert.NotNull(loadedImage.Source);
    }

    [StaFact]
    public async Task XamlPackage_PreservesDocumentBackgroundColor()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        var sourceDocument = new FlowDocument(
            new Paragraph(new Run("colored paper")))
        {
            Background = new SolidColorBrush(
                Color.FromArgb(0xCC, 0x12, 0x34, 0x56))
        };

        byte[] content = await handler.SerializeAsync(sourceDocument);
        var loadedDocument = new FlowDocument();
        await handler.LoadAsync(loadedDocument, content);

        Assert.Equal(
            Color.FromArgb(0xCC, 0x12, 0x34, 0x56),
            Assert.IsType<SolidColorBrush>(
                loadedDocument.Background).Color);
    }

    [StaFact]
    public async Task XamlPackage_EmbedsAndRestoresDocumentBackgroundImage()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        var sourceDocument = new FlowDocument(
            new Paragraph(new Run("image paper")))
        {
            Background = new ImageBrush(CreateBitmap())
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Right,
                AlignmentY = AlignmentY.Bottom,
                Opacity = 0.4,
                Viewbox = new Rect(0.2, 0.1, 0.6, 0.7),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 793.7, 1800)
            }
        };

        byte[] content = await handler.SerializeAsync(sourceDocument);
        var loadedDocument = new FlowDocument();
        await handler.LoadAsync(loadedDocument, content);

        var brush = Assert.IsType<ImageBrush>(loadedDocument.Background);
        var bitmap = Assert.IsAssignableFrom<BitmapSource>(brush.ImageSource);
        Assert.Equal(2, bitmap.PixelWidth);
        Assert.Equal(1, bitmap.PixelHeight);
        Assert.Equal(Stretch.UniformToFill, brush.Stretch);
        Assert.Equal(AlignmentX.Right, brush.AlignmentX);
        Assert.Equal(AlignmentY.Bottom, brush.AlignmentY);
        Assert.Equal(0.4, brush.Opacity, precision: 3);
        Assert.Equal(new Rect(0.2, 0.1, 0.6, 0.7), brush.Viewbox);
        Assert.Equal(BrushMappingMode.Absolute, brush.ViewportUnits);
        Assert.Equal(new Rect(0, 0, 793.7, 1800), brush.Viewport);
        var preview = new DocumentPreviewService().CreatePreview(loadedDocument);
        Assert.Equal(brush.Viewbox, Assert.IsType<ImageBrush>(preview.Background).Viewbox);
        Assert.Equal(brush.Viewport, Assert.IsType<ImageBrush>(preview.Background).Viewport);
    }

    [Fact]
    public void XamlPackage_HandlerAlsoOwnsSecureDocumentPayloads()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());

        Assert.True(handler.CanHandle(new SecureFileTemplate()));
    }

    [StaFact]
    public async Task Rtf_PreservesEmbeddedImageDimensions()
    {
        var handler = new RtfDocumentFormatHandler(CreateDispatcher());
        Image loadedImage = await RoundTripImage(handler);

        Assert.Equal(120, loadedImage.Width, precision: 1);
        Assert.Equal(60, loadedImage.Height, precision: 1);
        Assert.NotNull(loadedImage.Source);
    }

    [StaFact]
    public async Task XamlPackage_PreservesFloatingImageLayout()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        var sourceDocument = new FlowDocument();
        var image = new Image
        {
            Source = CreateBitmap(),
            Width = 120,
            Height = 60,
            Stretch = Stretch.Uniform
        };
        var figure = new Figure(new BlockUIContainer(image))
        {
            HorizontalAnchor = FigureHorizontalAnchor.ContentRight,
            VerticalAnchor = FigureVerticalAnchor.ParagraphTop,
            WrapDirection = WrapDirection.Left,
            CanDelayPlacement = false
        };
        var sourceParagraph = new Paragraph();
        sourceParagraph.Inlines.Add(new Run("до"));
        sourceParagraph.Inlines.Add(figure);
        sourceParagraph.Inlines.Add(new Run("после"));
        sourceDocument.Blocks.Add(sourceParagraph);

        byte[] content = await handler.SerializeAsync(sourceDocument);
        var loadedDocument = new FlowDocument();
        await handler.LoadAsync(loadedDocument, content);

        var paragraph =
            Assert.IsType<Paragraph>(loadedDocument.Blocks.FirstBlock);
        Figure loadedFigure = Assert.IsType<Figure>(
            paragraph.Inlines.OfType<Figure>().Single());
        var imageBlock =
            Assert.IsType<BlockUIContainer>(loadedFigure.Blocks.FirstBlock);

        Assert.IsType<Image>(imageBlock.Child);
        Assert.Equal(
            FigureHorizontalAnchor.ContentRight,
            loadedFigure.HorizontalAnchor);
        Assert.Equal(WrapDirection.Left, loadedFigure.WrapDirection);
    }

    [StaFact]
    public async Task XamlPackage_LoadsLegacyXamlPayload()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        var bold = new Bold(new Run("legacy xaml")) { Foreground = Brushes.DarkBlue };
        var sourceDocument = new FlowDocument(new Paragraph(bold)
        {
            TextAlignment = TextAlignment.Center
        });
        var list = new List(new ListItem(new Paragraph(new Run("legacy item"))))
        {
            MarkerStyle = TextMarkerStyle.Decimal
        };
        sourceDocument.Blocks.Add(list);
        var table = new Table();
        table.Columns.Add(new TableColumn { Width = new GridLength(135) });
        var group = new TableRowGroup();
        var row = new TableRow();
        row.Cells.Add(new TableCell(new Paragraph(new Run("legacy cell"))));
        group.Rows.Add(row);
        table.RowGroups.Add(group);
        sourceDocument.Blocks.Add(table);
        byte[] content;
        using(var stream = new MemoryStream())
        {
            new TextRange(
                sourceDocument.ContentStart,
                sourceDocument.ContentEnd).Save(
                    stream,
                    System.Windows.DataFormats.Xaml,
                    preserveTextElements: true);
            content = stream.ToArray();
        }
        var loadedDocument = new FlowDocument();

        await handler.LoadAsync(loadedDocument, content);

        var walker = new FlowDocumentWalker();
        var paragraphs = walker.Find<Paragraph>(loadedDocument).ToArray();
        Assert.Equal(TextAlignment.Center, paragraphs[0].TextAlignment);
        Run run = walker.Find<Run>(loadedDocument).First();
        Assert.Equal("legacy xaml", run.Text);
        Assert.Equal(FontWeights.Bold, run.FontWeight);
        Assert.Equal(Colors.DarkBlue, Assert.IsType<SolidColorBrush>(run.Foreground).Color);
        Assert.Equal(TextMarkerStyle.Decimal, Assert.Single(walker.Find<List>(loadedDocument)).MarkerStyle);
        Assert.Equal(new GridLength(135), Assert.Single(
            Assert.Single(walker.Find<Table>(loadedDocument)).Columns).Width);
        string text = new TextRange(loadedDocument.ContentStart, loadedDocument.ContentEnd).Text;
        Assert.Contains("legacy item", text);
        Assert.Contains("legacy cell", text);
    }

    [StaTheory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public async Task XamlPackage_ImportsLegacyXamlWithBomAndLiteralText(string encodingName)
    {
        const string markup = """
            <Section xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Paragraph><Run Text="{}{текст}" /></Paragraph>
            </Section>
            """;
        Encoding encoding = Encoding.GetEncoding(encodingName);
        byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes(markup)];
        var handler = new XamlPackageDocumentFormatHandler(CreateDispatcher());
        var document = new FlowDocument();

        await handler.LoadAsync(document, content);

        Assert.Equal("{текст}", Assert.Single(new FlowDocumentWalker().Find<Run>(document)).Text);
    }

    [StaTheory]
    [InlineData("", "<Paragraph><UnsupportedTextElement /></Paragraph>")]
    [InlineData("", "<Paragraph UnsupportedProperty=\"sample\">text</Paragraph>")]
    [InlineData("<!DOCTYPE Section>", "<Paragraph>text</Paragraph>")]
    public async Task XamlPackage_RejectsUnsupportedLegacyMarkup_AndKeepsCurrentContent(
        string prefix, string markup)
    {
        var handler = new XamlPackageDocumentFormatHandler(CreateDispatcher());
        var document = new FlowDocument(new Paragraph(new Run("keep current content")));
        byte[] content = Encoding.UTF8.GetBytes(prefix +
            "<Section xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
            markup + "</Section>");

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => handler.LoadAsync(document, content));

        Assert.Equal(LocalizationManager.GetString("File.LegacyXamlUnsupported"), exception.Message);
        Assert.Equal("keep current content", Assert.IsType<Run>(
            Assert.IsType<Paragraph>(document.Blocks.FirstBlock).Inlines.FirstInline).Text);
    }

    [StaTheory]
    [InlineData("external-image")]
    [InlineData("unknown-element")]
    [InlineData("duplicate-part")]
    [InlineData("external-relationship")]
    public async Task XamlPackage_RejectsInvalidPackageAndPreservesOpenDocument(string problem)
    {
        var handler = new XamlPackageDocumentFormatHandler(CreateDispatcher());
        var document = new FlowDocument(new Paragraph(new Run("keep current content")));
        byte[] content = await handler.SerializeAsync(document);
        byte[] invalid = RewritePackage(content, archive =>
        {
            switch(problem)
            {
                case "external-image":
                    ReplacePackageMarkup(archive, "Xaml/Document.xaml", root =>
                    {
                        XNamespace ns = root.Name.Namespace;
                        root.Add(new XElement(ns + "BlockUIContainer",
                            new XElement(ns + "Image",
                                new XAttribute("Source", "https://example.invalid/picture.png"))));
                    });
                    break;
                case "unknown-element":
                    ReplacePackageMarkup(archive, "Xaml/Document.xaml", root =>
                    {
                        XNamespace ns = root.Name.Namespace;
                        root.Add(new XElement(ns + "BlockUIContainer",
                            new XElement(ns + "TextBlock", "unsupported label")));
                    });
                    break;
                case "duplicate-part":
                    archive.CreateEntry("Xaml/Document.xaml");
                    break;
                case "external-relationship":
                    ReplacePackageMarkup(archive, "_rels/.rels", root =>
                    {
                        XElement relation = root.Elements().Single();
                        relation.SetAttributeValue("Target", "https://example.invalid/document.xaml");
                        relation.SetAttributeValue("TargetMode", "External");
                    });
                    break;
            }
        });

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => handler.LoadAsync(document, invalid));

        Assert.Equal(LocalizationManager.GetString("File.XamlPackageInvalid"), exception.Message);
        Assert.Equal("keep current content", Assert.IsType<Run>(
            Assert.IsType<Paragraph>(document.Blocks.FirstBlock).Inlines.FirstInline).Text);
    }

    [StaFact]
    public async Task XamlPackage_RejectsMarkupOverUncompressedLimit()
    {
        var handler = new XamlPackageDocumentFormatHandler(CreateDispatcher());
        var document = new FlowDocument(new Paragraph(new Run("current text")));
        byte[] valid = await handler.SerializeAsync(document);
        byte[] largePackage = RewritePackage(valid, archive =>
        {
            const string path = "Xaml/Document.xaml";
            archive.GetEntry(path)!.Delete();
            using Stream entry = archive.CreateEntry(path).Open();
            entry.Write("<Section xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Paragraph><Run>"u8);
            byte[] text = new byte[8192];
            Array.Fill(text, (byte)'a');
            for(long written = 0; written < XamlPackageValidator.MaximumDocumentBytes; written += text.Length)
                entry.Write(text);
            entry.Write("</Run></Paragraph></Section>"u8);
        });

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => handler.LoadAsync(document, largePackage));

        Assert.Equal(LocalizationManager.GetString("File.XamlPackageTooLarge"), exception.Message);
        Assert.Equal("current text", Assert.IsType<Run>(
            Assert.IsType<Paragraph>(document.Blocks.FirstBlock).Inlines.FirstInline).Text);
    }

    [StaFact]
    public async Task XamlPackage_InvalidBinary_DoesNotClearCurrentDocument()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        var document = new FlowDocument(
            new Paragraph(new Run("keep current content")));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            handler.LoadAsync(
                document,
                new byte[] { 0, 1, 2, 3, 4, 5 }));
        Assert.Equal(LocalizationManager.GetString("File.XamlPackageInvalid"), exception.Message);

        Assert.Contains(
            "keep current content",
            new TextRange(
                document.ContentStart,
                document.ContentEnd).Text);
    }

    [StaFact]
    public async Task XamlPackage_DoesNotPersistParagraphServiceType()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        var sourceDocument = new FlowDocument();
        sourceDocument.Blocks.Add(
            new ParagraphService
            {
                Inlines = { new Run("application paragraph") }
            });

        byte[] content = await handler.SerializeAsync(sourceDocument);
        string packageXaml = ReadPackageDocumentXaml(content);
        var loadedDocument = new FlowDocument();
        await handler.LoadAsync(loadedDocument, content);

        Assert.DoesNotContain("ParagraphService", packageXaml);
        Assert.IsType<Paragraph>(loadedDocument.Blocks.FirstBlock);
        Assert.Contains(
            "application paragraph",
            new TextRange(
                loadedDocument.ContentStart,
                loadedDocument.ContentEnd).Text);
    }

    [StaFact]
    public async Task XamlPackage_LoadsLegacyParagraphServicePackage()
    {
        var handler = new XamlPackageDocumentFormatHandler(
            CreateDispatcher());
        var legacyDocument = new FlowDocument();
        legacyDocument.Blocks.Add(
            new ParagraphService
            {
                Inlines = { new Run("legacy application paragraph") }
            });
        byte[] legacyContent;
        using(var stream = new MemoryStream())
        {
            new TextRange(
                legacyDocument.ContentStart,
                legacyDocument.ContentEnd).Save(
                    stream,
                    System.Windows.DataFormats.XamlPackage,
                    preserveTextElements: true);
            legacyContent = stream.ToArray();
        }
        Assert.Contains(
            "ParagraphService",
            ReadPackageDocumentXaml(legacyContent));
        var loadedDocument = new FlowDocument();

        await handler.LoadAsync(loadedDocument, legacyContent);

        Assert.IsType<Paragraph>(loadedDocument.Blocks.FirstBlock);
        Assert.Contains(
            "legacy application paragraph",
            new TextRange(
                loadedDocument.ContentStart,
                loadedDocument.ContentEnd).Text);
    }

    private static string ReadPackageDocumentXaml(byte[] content)
    {
        using var stream = new MemoryStream(content, writable: false);
        using var archive = new System.IO.Compression.ZipArchive(
            stream,
            System.IO.Compression.ZipArchiveMode.Read);
        var entry = archive.GetEntry("Xaml/Document.xaml")
            ?? throw new Xunit.Sdk.XunitException(
                "Xaml/Document.xaml отсутствует в пакете.");
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static byte[] RewritePackage(byte[] content, Action<ZipArchive> edit)
    {
        using var output = new MemoryStream();
        output.Write(content);
        output.Position = 0;
        using(var package = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
            edit(package);
        return output.ToArray();
    }

    private static void ReplacePackageMarkup(ZipArchive archive, string path, Action<XElement> edit)
    {
        ZipArchiveEntry original = archive.GetEntry(path)!;
        XDocument xml;
        using(var stream = original.Open())
            xml = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        edit(xml.Root!);
        original.Delete();
        using Stream replacement = archive.CreateEntry(path).Open();
        xml.Save(replacement, SaveOptions.DisableFormatting);
    }

    private static async Task<Image> RoundTripImage(
        IDocumentFormatHandler handler)
    {
        var sourceDocument = new FlowDocument();
        var paragraph = new Paragraph();
        var image = new Image
        {
            Source = CreateBitmap(),
            Width = 120,
            Height = 60,
            Stretch = Stretch.Uniform
        };
        paragraph.Inlines.Add(new InlineUIContainer(image));
        sourceDocument.Blocks.Add(paragraph);

        byte[] content = await handler.SerializeAsync(sourceDocument);
        var loadedDocument = new FlowDocument();
        await handler.LoadAsync(loadedDocument, content);

        return FindFirstImage(loadedDocument);
    }

    private static IDispatcherService CreateDispatcher() =>
        new WpfDispatcherService(Dispatcher.CurrentDispatcher);

    private static BitmapSource CreateBitmap()
    {
        const int width = 2;
        const int height = 1;
        byte[] pixels =
        [
            0, 0, 255, 255,
            0, 255, 0, 255
        ];
        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static Image FindFirstImage(FlowDocument document)
    {
        foreach(Block block in document.Blocks)
        {
            if(block is not Paragraph paragraph)
                continue;

            foreach(Inline inline in paragraph.Inlines)
            {
                if(inline is InlineUIContainer { Child: Image image })
                    return image;
            }
        }

        throw new Xunit.Sdk.XunitException(
            "В загруженном документе отсутствует изображение.");
    }
}
