using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;

using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using DataFormats = System.Windows.DataFormats;

namespace CryptoBook.Services;

/// <summary>One-way conversion for editable documents and fragments, independent of preview styling.</summary>
public sealed class MarkdownDocumentConverter(IMarkdownFlowDocumentRenderer renderer)
{
    internal FlowDocument CreateFragment(string markdown, FlowDocument target)
    {
        var fragment = renderer.Render(markdown, null);
        ApplyFormatting(fragment, target);
        return fragment;
    }

    internal async Task<FlowDocument> ConvertAsync(string markdown, string? path, FlowDocument? target,
        IProgressReporter progress, CancellationToken token)
    {
        var fragment = await renderer.RenderForImportAsync(markdown, path, progress, token);
        token.ThrowIfCancellationRequested();
        ApplyFormatting(fragment, target, token);
        return fragment;
    }

    internal static void Insert(IRichTextBoxService editor, TextRange destination, FlowDocument fragment)
    {
        using var stream = new SensitiveMemoryStream();
        var lastBlock = fragment.Blocks.LastBlock!;
        var end = lastBlock is Paragraph ? lastBlock.ContentEnd : lastBlock.ElementEnd;
        new TextRange(fragment.ContentStart, end).Save(stream, DataFormats.XamlPackage, true);
        stream.Position = 0;
        editor.BeginChange();
        try
        {
            destination.Load(stream, DataFormats.XamlPackage);
            editor.Selection.Select(destination.End, destination.End);
        }
        finally { editor.EndChange(); }
        editor.Focus();
    }

    internal static void ApplyFormatting(FlowDocument fragment, FlowDocument? target, CancellationToken token = default)
    {
        // Translucent ink tints blend with the actual paper (including images),
        // rather than baking the application theme's opaque colors into a file.
        var ink = (target?.Foreground ?? Brushes.Black).CloneCurrentValue();
        var surface = CreateTint(ink, 0.06);
        var border = CreateTint(ink, 0.32);
        var linkInk = CreateTint(ink, 0.95);
        fragment.Foreground = ink;
        // A standalone document inherits the editor's paper when attached.
        fragment.Background = target is null ? null : Brushes.Transparent;

        foreach(var element in new FlowDocumentWalker().Traverse(fragment))
        {
            token.ThrowIfCancellationRequested();
            if(element is InlineUIContainer { Child: System.Windows.Controls.Image image })
                MarkdownMathRenderer.PrepareForInsertion(image, ink);
            element.ClearValue(TextElement.ForegroundProperty);
            // A subtly softer ink keeps links readable on the same paper.
            // It also differs from the inherited foreground, so TextRange
            // preserves it instead of restoring WPF's default blue on load.
            if(element is Hyperlink)
                element.Foreground = linkInk;
            if(element is Inline)
            {
                // Inline code keeps its font; no background patch is needed.
                element.ClearValue(TextElement.BackgroundProperty);
            }
            else if(element.ReadLocalValue(TextElement.BackgroundProperty) != DependencyProperty.UnsetValue)
            {
                element.Background = surface;
            }

            if(element is Block block && block.ReadLocalValue(Block.BorderBrushProperty) != DependencyProperty.UnsetValue)
                block.BorderBrush = border;
            if(element is TableCell cell && cell.ReadLocalValue(TableCell.BorderBrushProperty) != DependencyProperty.UnsetValue)
                cell.BorderBrush = border;
        }
    }

    private static Brush CreateTint(Brush ink, double opacity)
    {
        // WPF's text serializer compares SolidColorBrush.Color, ignoring its
        // Opacity. Encode transparency in the color to preserve link overrides.
        if(ink is SolidColorBrush solid)
        {
            var color = solid.Color;
            color.A = (byte)Math.Round(color.A * solid.Opacity * opacity);
            var result = new SolidColorBrush(color);
            result.Freeze();
            return result;
        }
        var tint = ink.CloneCurrentValue();
        tint.Opacity *= opacity;
        if(tint.CanFreeze)
            tint.Freeze();
        return tint;
    }
}
