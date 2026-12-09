using Microsoft.Xaml.Behaviors;

using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

using WpfTreeView = System.Windows.Controls.TreeView;

namespace CryptoBook.Behaviors;

/// <summary>
/// Keeps FileExplorer tree navigation stable when a user double-clicks a row.
/// Expansion remains available through the dedicated expander and keyboard.
/// </summary>
public sealed class FileExplorerTreeInteractionBehavior: Behavior<WpfTreeView>
{
    public static readonly DependencyProperty SelectedDirectoryProperty = DependencyProperty.Register(
        nameof(SelectedDirectory), typeof(IContainerSystemItem), typeof(FileExplorerTreeInteractionBehavior),
        new PropertyMetadata(null, (owner, _) => ((FileExplorerTreeInteractionBehavior)owner).RevealSelectedArchive()));

    public IContainerSystemItem? SelectedDirectory
    {
        get => (IContainerSystemItem?)GetValue(SelectedDirectoryProperty);
        set => SetValue(SelectedDirectoryProperty, value);
    }

    private bool adjustingArchiveVisibility;
    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.PreviewMouseLeftButtonDown +=
            PreviewMouseLeftButtonDown;
        AssociatedObject.Loaded += TreeLoaded;
        AssociatedObject.AddHandler(FrameworkElement.RequestBringIntoViewEvent,
            new RequestBringIntoViewEventHandler(BringArchiveHeaderIntoView), handledEventsToo: true);
        RevealSelectedArchive();
    }

    protected override void OnDetaching()
    {
        AssociatedObject.PreviewMouseLeftButtonDown -=
            PreviewMouseLeftButtonDown;
        AssociatedObject.Loaded -= TreeLoaded;
        AssociatedObject.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent,
            new RequestBringIntoViewEventHandler(BringArchiveHeaderIntoView));
        base.OnDetaching();
    }

    private void TreeLoaded(object sender, RoutedEventArgs args) => RevealSelectedArchive();

    private async void RevealSelectedArchive()
    {
        if(AssociatedObject is not { IsLoaded: true } tree || SelectedDirectory is not { } target ||
           !ArchiveStorageProvider.IsArchive(target.Location)) return;

        await Dispatcher.Yield(DispatcherPriority.Background);
        // A selected archive can be outside the viewport, with no TreeViewItem to raise Selected yet.
        var path = new Stack<ISystemItem>();
        for(ISystemItem? node = target; node is not null; node = node.Parent)
            path.Push(node);

        ItemsControl owner = tree;
        foreach(ISystemItem node in path)
        {
            if(!IsStillSelected(tree, target)) return;
            if(owner is TreeViewItem branch && !branch.IsExpanded)
                branch.SetCurrentValue(TreeViewItem.IsExpandedProperty, true);

            if(owner.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem container)
            {
                int index = owner.Items.IndexOf(node);
                if(index < 0) return;

                owner.ApplyTemplate();
                var presenter = FindItemsPresenter(owner);
                presenter?.ApplyTemplate();
                if(presenter is not null && VisualTreeHelper.GetChildrenCount(presenter) > 0 &&
                   VisualTreeHelper.GetChild(presenter, 0) is VirtualizingPanel panel)
                {
                    panel.BringIndexIntoViewPublic(index);
                    // Finish realizing this level before touching its virtualized child panel.
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }

                if(!IsStillSelected(tree, target) ||
                   owner.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem realized) return;
                container = realized;
            }
            owner = container;
        }
        ((TreeViewItem)owner).BringIntoView();
    }

    private bool IsStillSelected(WpfTreeView tree, IContainerSystemItem target) =>
        ReferenceEquals(AssociatedObject, tree) && tree.IsLoaded && ReferenceEquals(SelectedDirectory, target);

    private static ItemsPresenter? FindItemsPresenter(DependencyObject parent)
    {
        for(int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if(child is ItemsPresenter presenter) return presenter;
            if(child is not ItemsControl && FindItemsPresenter(child) is { } descendant) return descendant;
        }
        return null;
    }

    private void BringArchiveHeaderIntoView(object sender, RequestBringIntoViewEventArgs args)
    {
        if(adjustingArchiveVisibility || args.TargetObject is not TreeViewItem item ||
           item.DataContext is not ISystemItem data || !ArchiveStorageProvider.IsArchive(data.Location) ||
           item.Template?.FindName("Row", item) is not FrameworkElement row || row.ActualHeight <= 0)
            return;
        // Expanded items include their descendants and can be wider than the pane.
        // Scroll to the start of this row rather than the far edge of that whole subtree.
        args.Handled = true;
        adjustingArchiveVisibility = true;
        try
        {
            double width = Math.Max(1, AssociatedObject.ActualWidth - SystemParameters.VerticalScrollBarWidth);
            row.BringIntoView(new Rect(0, 0, Math.Min(row.ActualWidth, width), row.ActualHeight));
        }
        finally { adjustingArchiveVisibility = false; }
    }

    private void PreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if(!ShouldSuppressHeaderDoubleClick(
            e.OriginalSource as DependencyObject,
            e.ChangedButton,
            e.ClickCount))
        {
            return;
        }

        // TreeViewItem toggles IsExpanded on the second header click. The
        // first click has already selected and navigated to the directory,
        // so that toggle makes the freshly displayed branch disappear.
        e.Handled = true;
    }

    internal static bool ShouldSuppressHeaderDoubleClick(
        DependencyObject? source,
        MouseButton changedButton,
        int clickCount) =>
        changedButton == MouseButton.Left &&
        clickCount == 2 &&
        FindAncestor<TreeViewItem>(source) is not null &&
        FindAncestor<ToggleButton>(source) is null;

    private static T? FindAncestor<T>(DependencyObject? current)
        where T: DependencyObject
    {
        while(current is not null)
        {
            if(current is T target)
                return target;

            current = current is Visual or Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
