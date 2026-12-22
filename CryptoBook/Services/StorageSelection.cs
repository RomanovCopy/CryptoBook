using CryptoBook.DTO;
using CryptoBook.Interfaces;

namespace CryptoBook.Services;

internal static class StorageSelection
{
    // Keep the first occurrence and its original path. Only providers know the parent chain.
    internal static T[] TopLevel<T>(
        IStorageFacade storage,
        IEnumerable<T> items,
        Func<T, StorageLocation> getLocation,
        Func<T, bool>? isContainer = null)
    {
        var selected = new Dictionary<string, (T Item, StorageLocation Location)>(StringComparer.Ordinal);
        foreach(T item in items)
        {
            StorageLocation location = getLocation(item);
            selected.TryAdd(storage.GetComparisonKey(location), (item, location));
        }

        if(selected.Count < 2 || (isContainer is not null && !selected.Values.Any(entry => isContainer(entry.Item))))
            return selected.Values.Select(entry => entry.Item).ToArray();

        // Memoize the exact parent returned by the provider before computing its key.
        // Selection membership and cycle detection still use provider-defined identity.
        var ancestorCache = new Dictionary<StorageLocation, bool>();
        var result = new List<T>(selected.Count);
        var visited = new Dictionary<string, StorageLocation>(StringComparer.Ordinal);
        foreach(var (item, location) in selected.Values)
        {
            visited.Clear();
            StorageLocation? parent = storage.GetParent(location);
            bool covered = false;
            while(parent is { } ancestor)
            {
                if(ancestorCache.TryGetValue(ancestor, out covered)) break;
                string key = storage.GetComparisonKey(ancestor);
                if(!visited.TryAdd(key, ancestor))
                    throw new InvalidOperationException("Storage provider returned a cyclic parent chain.");
                if(selected.TryGetValue(key, out var entry) && (isContainer is null || isContainer(entry.Item)))
                {
                    covered = true;
                    break;
                }
                parent = storage.GetParent(ancestor);
            }
            foreach(var ancestor in visited.Values)
                ancestorCache[ancestor] = covered;
            if(!covered)
                result.Add(item);
        }
        return result.ToArray();
    }
}
