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
/// Reveals the current archive in the virtualized tree and keeps a header
/// double-click from collapsing the branch the user just entered.
/// </summary>
public sealed class FileExplorerTreeInteractionBehavior: Behavior<WpfTreeView>
{
    private ItemsControl? waitingForChildren;
    private int selectionVersion;

    public static readonly DependencyProperty SelectedDirectoryProperty = DependencyProperty.Register(
        nameof(SelectedDirectory), typeof(IContainerSystemItem), typeof(FileExplorerTreeInteractionBehavior),
        new PropertyMetadata(null, (owner, _) => ((FileExplorerTreeInteractionBehavior)owner).RevealSelectedArchive()));

    public IContainerSystemItem? SelectedDirectory
    {
        get => (IContainerSystemItem?)GetValue(SelectedDirectoryProperty);
        set => SetValue(SelectedDirectoryProperty, value);
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.PreviewMouseLeftButtonDown +=
            PreviewMouseLeftButtonDown;
        AssociatedObject.SelectedItemChanged += IgnoreRemovedDriveFallback;
        AssociatedObject.Loaded += TreeLoaded;
        AssociatedObject.Unloaded += TreeUnloaded;
        AssociatedObject.IsVisibleChanged += TreeStateChanged;
        RevealSelectedArchive();
    }

    protected override void OnDetaching()
    {
        AssociatedObject.PreviewMouseLeftButtonDown -=
            PreviewMouseLeftButtonDown;
        AssociatedObject.SelectedItemChanged -= IgnoreRemovedDriveFallback;
        AssociatedObject.Loaded -= TreeLoaded;
        AssociatedObject.Unloaded -= TreeUnloaded;
        AssociatedObject.IsVisibleChanged -= TreeStateChanged;
        CancelReveal();
        base.OnDetaching();
    }

    private void IgnoreRemovedDriveFallback(object sender, RoutedPropertyChangedEventArgs<object> args)
    {
        // WPF selects the first remaining drive when the selected branch disappears.
        // Keep the unavailable path and Retry until the user chooses a destination.
        if(args.OldValue is not ISystemItem previous || args.NewValue is not IDriveItem next)
            return;
        while(previous.Parent is ISystemItem parent)
            previous = parent;
        if(previous is not IDriveItem || AssociatedObject.Items.Contains(previous))
            return;

        args.Handled = true;
        if(AssociatedObject.ItemContainerGenerator.ContainerFromItem(next) is TreeViewItem row)
            row.SetCurrentValue(TreeViewItem.IsSelectedProperty, false);
    }

    private void TreeLoaded(object sender, RoutedEventArgs args) => RevealSelectedArchive();
    private void TreeUnloaded(object sender, RoutedEventArgs args) => CancelReveal();
    private void TreeStateChanged(object sender, DependencyPropertyChangedEventArgs args) => RevealSelectedArchive();

    private void CancelReveal()
    {
        selectionVersion++;
        StopWatchingChildren();
    }

    private void StopWatchingChildren()
    {
        if(waitingForChildren is not { } owner) return;
        owner.ItemContainerGenerator.ItemsChanged -= ChildrenChanged;
        owner.ItemContainerGenerator.StatusChanged -= GenerationChanged;
        owner.DataContextChanged -= TreeStateChanged;
        owner.Unloaded -= WaitingOwnerUnloaded;
        waitingForChildren = null;
    }

    private void WatchChildren(ItemsControl owner)
    {
        waitingForChildren = owner;
        owner.ItemContainerGenerator.ItemsChanged += ChildrenChanged;
        owner.DataContextChanged += TreeStateChanged;
        owner.Unloaded += WaitingOwnerUnloaded;
    }

    private void WaitingOwnerUnloaded(object sender, RoutedEventArgs args) => RevealSelectedArchive();
    private void ChildrenChanged(object sender, ItemsChangedEventArgs args) => RevealSelectedArchive();

    private void GenerationChanged(object? sender, EventArgs args)
    {
        if(waitingForChildren?.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
            RevealSelectedArchive();
    }

    private async void RevealSelectedArchive()
    {
        CancelReveal();
        if(AssociatedObject is not { IsLoaded: true, IsVisible: true } tree || SelectedDirectory is not { } target ||
           !ArchiveStorageProvider.IsArchive(target.Location)) return;

        int version = selectionVersion;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if(version != selectionVersion) return;

        // Walk from the root again when bindings publish a missing level. A recycled
        // TreeViewItem can still be in the tree but represent a different directory.
        var path = new Stack<ISystemItem>();
        for(ISystemItem? node = target; node is not null; node = node.Parent)
            path.Push(node);

        ItemsControl owner = tree;
        foreach(ISystemItem node in path)
        {
            if(version != selectionVersion) return;
            if(owner is TreeViewItem branch && !branch.IsExpanded)
                branch.SetCurrentValue(TreeViewItem.IsExpandedProperty, true);

            if(owner.ItemContainerGenerator.ContainerFromItem(node) is TreeViewItem existing)
            {
                owner = existing;
                continue;
            }

            // Observe resets and recycling before layout runs, including while yielding.
            WatchChildren(owner);
            if(owner is TreeViewItem parent)
            {
                // A realized parent can still be outside the viewport in WPF's cache.
                BringHeaderIntoView(tree, parent);
                tree.UpdateLayout();
                if(version != selectionVersion) return;
            }

            int index = owner.Items.IndexOf(node);
            if(index < 0) return; // ItemsChanged resumes navigation when the binding publishes this child.
            BringChildIntoView(tree, owner, node, index);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if(version != selectionVersion) return;
            if(owner is TreeViewItem row && (!tree.IsAncestorOf(row) || !ReferenceEquals(row.DataContext, node.Parent)))
            {
                RevealSelectedArchive();
                return;
            }
            if(owner.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem realized)
            {
                owner.ItemContainerGenerator.StatusChanged += GenerationChanged;
                return;
            }
            StopWatchingChildren();
            owner = realized;
        }

        if(version != selectionVersion || owner is not TreeViewItem item ||
           !ReferenceEquals(item.DataContext, target) || !tree.IsAncestorOf(item)) return;
        if(!item.IsSelected)
            item.SetCurrentValue(TreeViewItem.IsSelectedProperty, true);
        BringHeaderIntoView(tree, item);
    }

    private static void BringChildIntoView(WpfTreeView tree, ItemsControl owner, ISystemItem node, int index)
    {
        owner.ApplyTemplate();
        var presenter = FindItemsPresenter(owner);
        presenter?.ApplyTemplate();
        if(presenter is null || VisualTreeHelper.GetChildrenCount(presenter) == 0 ||
           VisualTreeHelper.GetChild(presenter, 0) is not VirtualizingPanel panel) return;

        panel.BringIndexIntoViewPublic(index);
        // Keep the new row in view before layout can recycle it.
        if(owner.ItemContainerGenerator.ContainerFromItem(node) is TreeViewItem generated)
        {
            BringHeaderIntoView(tree, generated);
            tree.UpdateLayout();
        }
    }

    private static void BringHeaderIntoView(WpfTreeView tree, TreeViewItem item)
    {
        if(item.Template?.FindName("Row", item) is FrameworkElement row && row.ActualHeight > 0)
        {
            // An expanded item also contains its descendants. Reveal only the header's left edge.
            double width = Math.Max(1, tree.ActualWidth - SystemParameters.VerticalScrollBarWidth);
            row.BringIntoView(new Rect(0, 0, Math.Min(row.ActualWidth, width), row.ActualHeight));
        }
        else item.BringIntoView();
    }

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
