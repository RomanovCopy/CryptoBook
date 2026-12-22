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

        var ancestorCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        var result = new List<T>(selected.Count);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach(var (item, location) in selected.Values)
        {
            visited.Clear();
            StorageLocation? parent = storage.GetParent(location);
            bool covered = false;
            while(parent is { } ancestor)
            {
                string key = storage.GetComparisonKey(ancestor);
                if(selected.TryGetValue(key, out var entry) && (isContainer is null || isContainer(entry.Item)))
                {
                    covered = true;
                    break;
                }
                if(ancestorCache.TryGetValue(key, out covered)) break;
                if(!visited.Add(key))
                    throw new InvalidOperationException("Storage provider returned a cyclic parent chain.");
                parent = storage.GetParent(ancestor);
            }
            foreach(string key in visited)
                ancestorCache[key] = covered;
            if(!covered)
                result.Add(item);
        }
        return result.ToArray();
    }
}
