using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CryptoBook.Converters;

/// <summary>Connects a recycled row to its window's branch without changing the directory data context.</summary>
public sealed class FileExplorerTreeNodeConverter: IMultiValueConverter
{
    public static readonly DependencyProperty NodeProperty = DependencyProperty.RegisterAttached(
        "Node", typeof(ExplorerTreeState.Node), typeof(FileExplorerTreeNodeConverter));

    public static ExplorerTreeState.Node? GetNode(DependencyObject target) =>
        (ExplorerTreeState.Node?)target.GetValue(NodeProperty);

    public static void SetNode(DependencyObject target, ExplorerTreeState.Node? value) =>
        target.SetValue(NodeProperty, value);

    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [IContainerSystemItem directory, ExplorerTreeState tree] ? tree.For(directory) : null;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
