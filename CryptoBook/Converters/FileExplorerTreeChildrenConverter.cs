using CryptoBook.Interfaces;

using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;

namespace CryptoBook.Converters;

/// <summary>Keeps window-owned archive folders in the tree without duplicating files in the main list.</summary>
public sealed class FileExplorerTreeChildrenConverter: IMultiValueConverter
{
    private readonly ConditionalWeakTable<IContainerSystemItem, TreeChildren> branches = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if(values.Length < 3 || values[0] is not IEnumerable directories)
            return Array.Empty<IContainerSystemItem>();
        if(values[1] is not IContainerSystemItem parent) return directories;
        var archives = values[2] as IEnumerable<IContainerSystemItem> ?? [];
        return branches.GetValue(parent, static _ => new TreeChildren())
            .Update(directories, archives.Where(directory => ReferenceEquals(directory.Parent, parent)));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private sealed class TreeChildren
    {
        private readonly CollectionContainer directories = new();
        private readonly ObservableCollection<IContainerSystemItem> archiveChildren = [];
        private readonly CompositeCollection children;

        internal TreeChildren()
        {
            children = [directories, new CollectionContainer { Collection = archiveChildren }];
        }

        internal CompositeCollection Update(IEnumerable physicalChildren, IEnumerable<IContainerSystemItem> archives)
        {
            // Replacing ItemsSource drops the realized rows while the virtualizing panel is still scrolling.
            directories.Collection = physicalChildren;
            int index = 0;
            foreach(IContainerSystemItem archive in archives)
            {
                int currentIndex = archiveChildren.IndexOf(archive);
                if(currentIndex < 0) archiveChildren.Insert(index, archive);
                else if(currentIndex != index) archiveChildren.Move(currentIndex, index);
                index++;
            }
            while(archiveChildren.Count > index)
                archiveChildren.RemoveAt(archiveChildren.Count - 1);
            return children;
        }
    }
}
