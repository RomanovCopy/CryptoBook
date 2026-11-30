using CryptoBook.Infrastructure;

using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfFontStyle = System.Windows.FontStyle;
using WpfTypography = System.Windows.Documents.Typography;

namespace CryptoBook.Services;

internal static class LegacyXamlDocumentImporter
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Application = "clr-namespace:CryptoBook.Services;assembly=CryptoBook";
    // TextRange сериализует параметры типографики даже при стандартных значениях.
    private static readonly IReadOnlyDictionary<string, DependencyProperty> TypographyProperties =
        typeof(WpfTypography).GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(field => field.FieldType == typeof(DependencyProperty))
            .Select(field => (DependencyProperty)field.GetValue(null)!)
            .ToDictionary(property => property.Name, StringComparer.Ordinal);
    private const int MaximumCharacters = 16 * 1024 * 1024;
    private const int MaximumDepth = 64;

    internal static void Load(FlowDocument document, string text, CancellationToken cancellationToken)
    {
        try
        {
            using var input = new StringReader(text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumCharacters,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            });
            XElement root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root
                ?? throw Unsupported();
            var content = ReadElement(root, 0, preserveSpace: false, cancellationToken);
            document.Blocks.Add(content switch
            {
                Block block => block,
                Inline inline => new Paragraph(inline),
                _ => throw Unsupported()
            });
        }
        catch(Exception exception) when(exception is XmlException or FormatException
            or ArgumentException or InvalidOperationException or OverflowException)
        {
            throw Unsupported();
        }
    }

    private static FrameworkContentElement ReadElement(
        XElement source, int depth, bool preserveSpace, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(depth > MaximumDepth)
            throw Unsupported();

        // Конструируем элементы только через перечисленные здесь конструкторы.
        // XML не определяет CLR-типы и не интерпретируется как разметка WPF.
        FrameworkContentElement element = source.Name == Application + "ParagraphService"
            ? new Paragraph()
            : source.Name.Namespace == Presentation
                ? CreateElement(source.Name.LocalName)
                : throw Unsupported();

        preserveSpace = (string?)source.Attribute(XNamespace.Xml + "space") switch
        {
            null => preserveSpace,
            "preserve" => true,
            "default" => false,
            _ => throw Unsupported()
        };

        foreach(XAttribute attribute in source.Attributes())
            SetAttribute(element, attribute);

        if(element is Run run)
        {
            if(source.Elements().Any() || (source.Attribute("Text") is not null && source.FirstNode is not null))
                throw Unsupported();
            if(source.Attribute("Text") is null)
                run.Text = source.Value;
            return run;
        }

        foreach(XNode node in source.Nodes())
        {
            if(node is XText text)
            {
                AddText(element, text.Value, preserveSpace);
                continue;
            }

            if(node is not XElement child)
                throw Unsupported();
            if(element is Table table && child.Name == Presentation + "Table.Columns")
            {
                ReadTableColumns(table, child, depth, preserveSpace, cancellationToken);
                continue;
            }

            AddChild(element, ReadElement(child, depth + 1, preserveSpace, cancellationToken));
        }
        return element;
    }

    private static FrameworkContentElement CreateElement(string name) => name switch
    {
        "Section" => new Section(),
        "Paragraph" => new Paragraph(),
        "Span" => new Span(),
        "Run" => new Run(),
        "Bold" => new Bold(),
        "Italic" => new Italic(),
        "Underline" => new Underline(),
        "Hyperlink" => new Hyperlink(),
        "LineBreak" => new LineBreak(),
        "List" => new List(),
        "ListItem" => new ListItem(),
        "Table" => new Table(),
        "TableColumn" => new TableColumn(),
        "TableRowGroup" => new TableRowGroup(),
        "TableRow" => new TableRow(),
        "TableCell" => new TableCell(),
        _ => throw Unsupported()
    };

    private static void AddText(FrameworkContentElement parent, string text, bool preserveSpace)
    {
        bool whitespace = string.IsNullOrWhiteSpace(text);
        if(parent is Paragraph or Span)
        {
            if(preserveSpace || !whitespace || text == " ")
                AddChild(parent, new Run(text));
        }
        else if(!whitespace)
        {
            throw Unsupported();
        }
    }

    private static void AddChild(FrameworkContentElement parent, FrameworkContentElement child)
    {
        switch(parent, child)
        {
            case (Section section, Block block): section.Blocks.Add(block); break;
            case (Paragraph paragraph, Inline inline): paragraph.Inlines.Add(inline); break;
            case (Span span, Inline inline): span.Inlines.Add(inline); break;
            case (List list, ListItem item): list.ListItems.Add(item); break;
            case (ListItem item, Block block): item.Blocks.Add(block); break;
            case (Table table, TableRowGroup group): table.RowGroups.Add(group); break;
            case (TableRowGroup group, TableRow row): group.Rows.Add(row); break;
            case (TableRow row, TableCell cell): row.Cells.Add(cell); break;
            case (TableCell cell, Block block): cell.Blocks.Add(block); break;
            default: throw Unsupported();
        }
    }

    private static void ReadTableColumns(Table table, XElement source, int depth, bool preserveSpace,
        CancellationToken cancellationToken)
    {
        if(source.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration))
            throw Unsupported();
        foreach(XNode node in source.Nodes())
        {
            if(node is XText text && string.IsNullOrWhiteSpace(text.Value))
                continue;
            if(node is not XElement column || column.Name != Presentation + "TableColumn")
                throw Unsupported();
            table.Columns.Add((TableColumn)ReadElement(column, depth + 2, preserveSpace, cancellationToken));
        }
    }

    private static void SetAttribute(FrameworkContentElement element, XAttribute attribute)
    {
        XName name = attribute.Name;
        string value = attribute.Value;
        if(attribute.IsNamespaceDeclaration || name == XNamespace.Xml + "space")
            return;
        if(name == XNamespace.Xml + "lang")
        {
            element.Language = XmlLanguage.GetLanguage(value);
            return;
        }
        if(name == Xaml + "Name")
        {
            element.Name = value;
            return;
        }
        if(name.Namespace != XNamespace.None)
            throw Unsupported();

        const string typographyPrefix = "Typography.";
        if(name.LocalName.StartsWith(typographyPrefix, StringComparison.Ordinal))
        {
            SetTypography(element, name.LocalName[typographyPrefix.Length..], value);
            return;
        }

        switch(name.LocalName, element)
        {
            case ("Name", _): element.Name = value; break;
            case ("Tag", Span): element.Tag = Literal(value); break;
            case ("Text", Run run): run.Text = Literal(value); break;
            case ("FontFamily", TextElement text): text.FontFamily = ReadFontFamily(value); break;
            case ("FontSize", TextElement text): text.FontSize = ReadNumber(value); break;
            case ("FontStyle", TextElement text):
                text.FontStyle = (WpfFontStyle)new FontStyleConverter().ConvertFromInvariantString(value)!;
                break;
            case ("FontWeight", TextElement text):
                text.FontWeight = (FontWeight)new FontWeightConverter().ConvertFromInvariantString(value)!;
                break;
            case ("FontStretch", TextElement text):
                text.FontStretch = (FontStretch)new FontStretchConverter().ConvertFromInvariantString(value)!;
                break;
            case ("Foreground", TextElement text): text.Foreground = ReadBrush(value); break;
            case ("Background", TextElement text): text.Background = ReadBrush(value); break;
            case ("FlowDirection", _):
                element.SetValue(FlowDocument.FlowDirectionProperty, ReadEnum<System.Windows.FlowDirection>(value));
                break;
            case ("BaselineAlignment", Inline inline): inline.BaselineAlignment = ReadEnum<BaselineAlignment>(value); break;
            case ("TextDecorations", Inline inline): inline.TextDecorations = ReadDecorations(value); break;
            case ("TextDecorations", Paragraph paragraph): paragraph.TextDecorations = ReadDecorations(value); break;
            case ("TextIndent", Paragraph paragraph): paragraph.TextIndent = ReadNumber(value); break;
            case ("TextAlignment", Block block): block.TextAlignment = ReadEnum<TextAlignment>(value); break;
            case ("LineHeight", Block block): block.LineHeight = ReadAutoNumber(value); break;
            case ("LineStackingStrategy", Block block): block.LineStackingStrategy = ReadEnum<LineStackingStrategy>(value); break;
            case ("IsHyphenationEnabled", Block block): block.IsHyphenationEnabled = bool.Parse(value); break;
            case ("NumberSubstitution.CultureSource", _):
                NumberSubstitution.SetCultureSource(element, ReadEnum<NumberCultureSource>(value));
                break;
            case ("NumberSubstitution.CultureOverride", _):
                NumberSubstitution.SetCultureOverride(element, CultureInfo.GetCultureInfo(value));
                break;
            case ("NumberSubstitution.Substitution", _):
                NumberSubstitution.SetSubstitution(element, ReadEnum<NumberSubstitutionMethod>(value));
                break;
            case ("Margin", Block block): block.Margin = ReadThickness(value); break;
            case ("Padding", Block block): block.Padding = ReadThickness(value); break;
            case ("BorderThickness", Block block): block.BorderThickness = ReadThickness(value); break;
            case ("BorderBrush", Block block): block.BorderBrush = ReadBrush(value); break;
            case ("NavigateUri", Hyperlink link): link.NavigateUri = ReadLink(value); break;
            case ("MarkerStyle", List list): list.MarkerStyle = ReadEnum<TextMarkerStyle>(value); break;
            case ("MarkerOffset", List list): list.MarkerOffset = ReadAutoNumber(value); break;
            case ("StartIndex", List list): list.StartIndex = ReadInteger(value); break;
            case ("CellSpacing", Table table): table.CellSpacing = ReadNumber(value); break;
            case ("Width", TableColumn column):
                column.Width = (GridLength)new GridLengthConverter().ConvertFromInvariantString(value)!;
                break;
            case ("Padding", TableCell cell): cell.Padding = ReadThickness(value); break;
            case ("BorderThickness", TableCell cell): cell.BorderThickness = ReadThickness(value); break;
            case ("BorderBrush", TableCell cell): cell.BorderBrush = ReadBrush(value); break;
            case ("ColumnSpan", TableCell cell): cell.ColumnSpan = ReadInteger(value); break;
            case ("RowSpan", TableCell cell): cell.RowSpan = ReadInteger(value); break;
            default: throw Unsupported();
        }
    }

    private static void SetTypography(FrameworkContentElement element, string name, string value)
    {
        if(!TypographyProperties.TryGetValue(name, out DependencyProperty? property))
            throw Unsupported();
        Type type = property.PropertyType;
        if(type == typeof(bool))
            element.SetValue(property, bool.Parse(value));
        else if(type == typeof(int))
            element.SetValue(property, ReadInteger(value));
        else if(type.IsEnum && Enum.TryParse(type, value, out object? option) && Enum.IsDefined(type, option))
            element.SetValue(property, option);
        else
            throw Unsupported();
    }

    private static string Literal(string value) =>
        value.StartsWith("{}", StringComparison.Ordinal) ? value[2..] : value;

    private static double ReadNumber(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
        && double.IsFinite(number) ? number : throw Unsupported();

    private static double ReadAutoNumber(string value) => value == "Auto" ? double.NaN : ReadNumber(value);

    private static int ReadInteger(string value) => int.Parse(value, CultureInfo.InvariantCulture);

    private static T ReadEnum<T>(string value) where T : struct, Enum =>
        Enum.TryParse(value, out T result) && Enum.IsDefined(result) ? result : throw Unsupported();

    private static Thickness ReadThickness(string value) =>
        (Thickness)new ThicknessConverter().ConvertFromInvariantString(value)!;

    private static WpfFontFamily ReadFontFamily(string value)
    {
        // WPF также принимает URI шрифта. Здесь разрешены только имена семейств.
        if(value.Length == 0 || !value.All(character =>
            char.IsLetterOrDigit(character) || character is ' ' or '-' or '_' or ','))
            throw Unsupported();
        return new WpfFontFamily(value);
    }

    private static SolidColorBrush ReadBrush(string value)
    {
        // ColorConverter умеет читать внешние цветовые профили. Передаём только цвет.
        bool hex = value.StartsWith('#') && value.Length is 4 or 5 or 7 or 9
            && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
        if(!hex && (value.Length == 0 || !value.All(char.IsAsciiLetter)))
            throw Unsupported();
        return new SolidColorBrush((WpfColor)WpfColorConverter.ConvertFromString(value)!);
    }

    private static TextDecorationCollection ReadDecorations(string value)
    {
        var decorations = new TextDecorationCollection();
        if(value is "" or "None")
            return decorations;

        foreach(string name in value.Split(',', StringSplitOptions.TrimEntries))
        {
            TextDecorationCollection known = name switch
            {
                "Underline" => TextDecorations.Underline,
                "Strikethrough" => TextDecorations.Strikethrough,
                "OverLine" => TextDecorations.OverLine,
                "Baseline" => TextDecorations.Baseline,
                _ => throw Unsupported()
            };
            foreach(TextDecoration decoration in known)
                decorations.Add(decoration);
        }
        return decorations;
    }

    private static Uri ReadLink(string value)
    {
        if(!Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out Uri? uri))
            throw Unsupported();
        if(uri.IsAbsoluteUri)
            return uri.Scheme is "http" or "https" or "mailto" ? uri : throw Unsupported();
        return value.IndexOfAny(['/', '\\', ':', '?', '{', '}']) < 0 ? uri : throw Unsupported();
    }

    private static InvalidDataException Unsupported() =>
        new(LocalizationManager.GetString("File.LegacyXamlUnsupported"));
}
