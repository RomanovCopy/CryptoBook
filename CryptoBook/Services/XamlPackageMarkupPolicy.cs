using System.Collections.Frozen;
using System.IO.Packaging;
using System.Xml;
using System.Xml.Linq;

namespace CryptoBook.Services;

internal static class XamlPackageMarkupPolicy
{
    private const int MaximumDepth = 64;
    private const int MaximumElements = 250_000;
    private const string PresentationNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string LegacyNamespace = "clr-namespace:CryptoBook.Services;assembly=CryptoBook";
    internal static readonly XNamespace Presentation = PresentationNamespace;
    internal static readonly XName LegacyParagraph = XName.Get("ParagraphService", LegacyNamespace);

    private static readonly FrozenSet<string> Elements = Names("""
        Section Paragraph Span Run Bold Italic Underline Hyperlink LineBreak
        List ListItem Table TableColumn TableRowGroup TableRow TableCell
        Figure Floater InlineUIContainer BlockUIContainer Image BitmapImage
        SolidColorBrush LinearGradientBrush RadialGradientBrush GradientStop ImageBrush
        TranslateTransform ScaleTransform RotateTransform SkewTransform MatrixTransform TransformGroup
        TextDecorationCollection TextDecoration Pen DashStyle
        """);

    // У этих свойств WPF ожидает скалярные значения, а не объекты из разметки.
    private static readonly FrozenSet<string> Attributes = Names("""
        Name Tag Text ToolTip FontSize FontStyle FontWeight FontStretch FlowDirection Language
        TextDecorations TextIndent TextAlignment LineHeight LineStackingStrategy IsHyphenationEnabled
        KeepTogether KeepWithNext MinOrphanLines MinWidowLines BreakColumnBefore BreakPageBefore
        BaselineAlignment Margin Padding BorderThickness CellSpacing ColumnSpan RowSpan MarkerStyle
        MarkerOffset StartIndex Width Height MinWidth MinHeight MaxWidth MaxHeight
        HorizontalAlignment VerticalAlignment HorizontalAnchor VerticalAnchor HorizontalOffset VerticalOffset
        WrapDirection CanDelayPlacement Stretch StretchDirection CacheOption SnapsToDevicePixels
        Opacity AlignmentX AlignmentY TileMode Viewbox ViewboxUnits Viewport ViewportUnits
        StartPoint EndPoint Center GradientOrigin RadiusX RadiusY Offset SpreadMethod MappingMode
        ColorInterpolationMode Angle CenterX CenterY ScaleX ScaleY AngleX AngleY X Y Matrix RenderTransformOrigin
        Location PenOffset PenOffsetUnit PenThicknessUnit Thickness StartLineCap EndLineCap DashCap
        LineJoin MiterLimit Dashes NumberSubstitution.CultureSource NumberSubstitution.Substitution
        NumberSubstitution.CultureOverride TextOptions.TextFormattingMode TextOptions.TextRenderingMode
        TextOptions.TextHintingMode
        """);

    private static readonly FrozenSet<string> PropertyElements = Names("""
        Blocks Inlines ListItems Columns RowGroups Rows Cells Child Text ToolTip Tag
        Foreground Background BorderBrush Source ImageSource GradientStops Transform RelativeTransform
        RenderTransform Children TextDecorations Pen Brush DashStyle
        """);
    private static readonly FrozenSet<string> TextElements = Names("""
        Paragraph Span Run Bold Italic Underline Hyperlink Run.Text Image.ToolTip
        """);

    internal static bool Validate(XmlReader reader, Uri documentUri, HashSet<string> images,
        CancellationToken cancellationToken)
    {
        var parents = new string[MaximumDepth + 1];
        bool normalize = false;
        int elements = 0;
        while(reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(reader.NodeType == XmlNodeType.Element)
            {
                if(reader.Depth > MaximumDepth || ++elements > MaximumElements)
                    throw XamlPackageValidator.PackageTooLarge();

                string name = reader.LocalName;
                if(reader.NamespaceURI == LegacyNamespace && name == "ParagraphService")
                {
                    name = "Paragraph";
                    normalize = true;
                }
                else if(reader.NamespaceURI != PresentationNamespace)
                {
                    throw XamlPackageValidator.InvalidPackage();
                }

                if(reader.Depth == 0 && name is not ("Section" or "Span"))
                    throw XamlPackageValidator.InvalidPackage();
                if(!Elements.Contains(name) && !IsPropertyElement(name, parents, reader.Depth))
                    throw XamlPackageValidator.InvalidPackage();

                parents[reader.Depth] = name;
                while(reader.MoveToNextAttribute())
                    ValidateAttribute(reader, name, documentUri, images);
                reader.MoveToElement();
            }
            else if(reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace)
            {
                if(!string.IsNullOrWhiteSpace(reader.Value) &&
                   (reader.Depth == 0 || !TextElements.Contains(parents[reader.Depth - 1])))
                    throw XamlPackageValidator.InvalidPackage();
            }
        }
        if(elements == 0)
            throw XamlPackageValidator.InvalidPackage();
        return normalize;
    }

    private static bool IsPropertyElement(string name, string[] parents, int depth)
    {
        int dot = name.IndexOf('.');
        return depth > 0 && dot > 0 && name.AsSpan(0, dot).SequenceEqual(parents[depth - 1]) &&
            PropertyElements.Contains(name[(dot + 1)..]);
    }

    private static void ValidateAttribute(XmlReader reader, string element, Uri documentUri, HashSet<string> images)
    {
        const string xmlns = "http://www.w3.org/2000/xmlns/";
        const string xml = "http://www.w3.org/XML/1998/namespace";
        string name = reader.LocalName;
        string value = reader.Value;
        if(reader.NamespaceURI == xmlns || (reader.NamespaceURI == xml && name is "lang" or "space"))
            return;
        ReadOnlySpan<char> trimmed = value.AsSpan().TrimStart();
        if(trimmed.StartsWith("{") && !trimmed.StartsWith("{}"))
            throw XamlPackageValidator.InvalidPackage();
        if(trimmed.StartsWith("{}"))
            value = trimmed[2..].ToString();
        if(reader.NamespaceURI == XamlNamespace && name == "Name")
            return;
        if(reader.NamespaceURI.Length != 0)
            throw XamlPackageValidator.InvalidPackage();

        bool allowed = name switch
        {
            "Source" => element == "Image" && IsEmbeddedImage(value, documentUri, images),
            "UriSource" => element == "BitmapImage" && IsEmbeddedImage(value, documentUri, images),
            "ImageSource" => element == "ImageBrush" && IsEmbeddedImage(value, documentUri, images),
            "NavigateUri" => element == "Hyperlink" && IsDocumentLink(value),
            "TargetName" => element == "Hyperlink",
            "FontFamily" => value.Length > 0 && value.All(character =>
                char.IsLetterOrDigit(character) || character is ' ' or '-' or '_' or ',' or '.' or '(' or ')'),
            "Foreground" or "Background" or "BorderBrush" or "Color" or "Brush" => IsColor(value),
            _ => Attributes.Contains(name) || name.StartsWith("Typography.", StringComparison.Ordinal)
        };
        if(!allowed)
            throw XamlPackageValidator.InvalidPackage();
    }

    private static bool IsEmbeddedImage(string value, Uri documentUri, HashSet<string> images)
    {
        if(value.StartsWith('/') || !XamlPackageValidator.IsReferencePath(value))
            return false;
        Uri target = PackUriHelper.ResolvePartUri(documentUri, new Uri(value, UriKind.Relative));
        return images.Contains(target.OriginalString[1..]);
    }

    private static bool IsDocumentLink(string value) =>
        Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out Uri? uri) &&
        (!uri.IsAbsoluteUri || uri.Scheme is "http" or "https" or "mailto");

    private static bool IsColor(string value)
    {
        ReadOnlySpan<char> color = value.AsSpan().Trim();
        if(color.IsEmpty)
            return false;
        if(color[0] == '#')
            return color.Length is 4 or 5 or 7 or 9 && color[1..].IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
        if(color.StartsWith("sc#", StringComparison.Ordinal))
            return color[3..].IndexOfAnyExcept("0123456789eE,.-+ ") < 0;
        return value.All(char.IsAsciiLetter);
    }

    private static FrozenSet<string> Names(string names) =>
        names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.Ordinal);
}
