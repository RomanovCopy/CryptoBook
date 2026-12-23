using CryptoBook.DTO;

using System.Text;

namespace CryptoBook.Services;

/// <summary>Общая ограниченная выдача для индексированных и защищённых документов.</summary>
public sealed class WorkspaceSearchMatches
{
    private readonly List<WorkspaceContentSearchResult> results = [];
    private readonly StringComparer comparer = StringComparer.CurrentCultureIgnoreCase;
    private readonly string query;
    private readonly WorkspaceContentSearchOptions options;

    internal WorkspaceSearchMatches(string query, WorkspaceContentSearchOptions options)
    {
        this.query = query;
        this.options = options;
    }

    public IReadOnlyList<WorkspaceContentSearchResult> Results => results;
    public bool IsTruncated { get; private set; }

    // До первого лишнего совпадения нужно проверить текст даже за границей выдачи.
    internal bool CanSkip(string name, string relativePath) =>
        IsTruncated && Compare(name, relativePath, results[^1]) >= 0;

    internal void AddIfMatched(
        string name,
        string path,
        string relativePath,
        ReadOnlySpan<char> text,
        bool isEncrypted,
        CancellationToken cancellationToken)
    {
        int firstMatch = text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if(firstMatch < 0)
            return;

        int position = FindInsertionIndex(name, relativePath);
        if(results.Count == options.MaxResults)
        {
            IsTruncated = true;
            if(position == results.Count)
                return;
            results.RemoveAt(results.Count - 1);
        }

        results.Insert(position, new WorkspaceContentSearchResult(
            name,
            path,
            relativePath,
            CreateSnippet(text, firstMatch, query.Length, options.SnippetLength),
            CountMatches(text, firstMatch, cancellationToken),
            isEncrypted));
    }

    private int FindInsertionIndex(string name, string relativePath)
    {
        // При равных ключах сохраняем порядок поступления, как OrderBy().ThenBy().
        int low = 0;
        int high = results.Count;
        while(low < high)
        {
            int middle = low + (high - low) / 2;
            if(Compare(name, relativePath, results[middle]) < 0)
                high = middle;
            else
                low = middle + 1;
        }
        return low;
    }

    private int Compare(string name, string relativePath, WorkspaceContentSearchResult other)
    {
        int byName = comparer.Compare(name, other.Name);
        return byName != 0 ? byName : comparer.Compare(relativePath, other.RelativePath);
    }

    private int CountMatches(ReadOnlySpan<char> text, int firstMatch, CancellationToken cancellationToken)
    {
        int count = 1;
        int offset = firstMatch + query.Length;
        while(offset <= text.Length - query.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = text[offset..].IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
            if(index < 0)
                break;

            count++;
            offset += index + query.Length;
        }
        return count;
    }

    private static string CreateSnippet(
        ReadOnlySpan<char> text,
        int matchIndex,
        int matchLength,
        int maximumLength)
    {
        int contextLength = Math.Max(0, maximumLength - matchLength);
        int start = Math.Max(0, matchIndex - contextLength / 2);
        int length = Math.Min(
            text.Length - start,
            Math.Max(matchLength, maximumLength));
        string normalized = NormalizeWhitespace(text.Slice(start, length));
        return (start > 0 ? "…" : string.Empty) +
            normalized +
            (start + length < text.Length ? "…" : string.Empty);
    }

    private static string NormalizeWhitespace(ReadOnlySpan<char> value)
    {
        var result = new StringBuilder(value.Length);
        bool previousWasWhitespace = false;
        foreach(char character in value)
        {
            if(char.IsWhiteSpace(character))
            {
                if(!previousWasWhitespace)
                    result.Append(' ');
                previousWasWhitespace = true;
            }
            else
            {
                result.Append(character);
                previousWasWhitespace = false;
            }
        }
        return result.ToString().Trim();
    }
}
