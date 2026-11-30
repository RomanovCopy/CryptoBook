using CryptoBook.Infrastructure;
using CryptoBook.Security;

using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.IO.Packaging;
using System.Xml;
using System.Xml.Linq;

namespace CryptoBook.Services;

internal static class XamlPackageValidator
{
    internal const long MaximumPackageBytes = 256L * 1024 * 1024;
    internal const long MaximumDocumentBytes = 16L * 1024 * 1024;
    private const long MaximumControlBytes = 1024 * 1024;
    private const int MaximumEntries = 4096;
    private const string ContentTypesPath = "[Content_Types].xml";
    private const string PackageRelationshipsPath = "_rels/.rels";
    private const string EntryRelationship = "http://schemas.microsoft.com/wpf/2005/10/xaml/entry";
    private const string ComponentRelationship = "http://schemas.microsoft.com/wpf/2005/10/xaml/component";
    private const string XamlContentType = "application/vnd.ms-wpf.xaml+xml";

    internal static string? Validate(Stream input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            int entryCount = CheckDirectory(input);
            using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            if(archive.Entries.Count != entryCount)
                throw InvalidPackage();
            Dictionary<string, ZipArchiveEntry> entries = IndexEntries(archive, cancellationToken);

            input.Position = 0;
            using var package = Package.Open(input, FileMode.Open, FileAccess.Read);
            PackageRelationship[] relationships = package.GetRelationships().ToArray();
            if(relationships.Length != 1 || relationships[0].RelationshipType != EntryRelationship)
                throw InvalidPackage();

            Uri documentUri = ResolveTarget(relationships[0]);
            string documentPath = documentUri.OriginalString[1..];
            if(!entries.TryGetValue(documentPath, out ZipArchiveEntry? documentEntry) ||
               !Path.GetExtension(documentPath).Equals(".xaml", StringComparison.OrdinalIgnoreCase))
                throw InvalidPackage();
            PackagePart document = package.GetPart(documentUri);
            if(document.ContentType != XamlContentType)
                throw InvalidPackage();

            HashSet<string> images = ValidateResources(package, document, entries, cancellationToken);
            using Stream markup = documentEntry.Open();
            using XmlReader reader = CreateXmlReader(markup, MaximumDocumentBytes);
            return XamlPackageMarkupPolicy.Validate(reader, documentUri, images, cancellationToken)
                ? documentEntry.FullName
                : null;
        }
        catch(Exception exception) when(exception is XmlException or IOException or FormatException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw InvalidPackage();
        }
    }

    internal static byte[] NormalizeLegacyParagraphs(ReadOnlyMemory<byte> content, string documentPath)
    {
        using var copy = new SensitiveMemoryStream();
        copy.Write(content.Span);
        copy.Position = 0;
        using(var archive = new ZipArchive(copy, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry original = archive.GetEntry(documentPath)!;
            XDocument markup;
            using(var reader = CreateXmlReader(original.Open(), MaximumDocumentBytes))
                markup = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            foreach(XElement paragraph in markup.Descendants(XamlPackageMarkupPolicy.LegacyParagraph))
                paragraph.Name = XamlPackageMarkupPolicy.Presentation + "Paragraph";

            original.Delete();
            using Stream replacement = archive.CreateEntry(documentPath, CompressionLevel.Optimal).Open();
            markup.Save(replacement, SaveOptions.DisableFormatting);
        }
        return copy.ToArray();
    }

    private static int CheckDirectory(Stream input)
    {
        if(input.Length > MaximumPackageBytes)
            throw PackageTooLarge();
        const int footerBytes = 22;
        int count = (int)Math.Min(input.Length, ushort.MaxValue + footerBytes);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(count);
        try
        {
            Span<byte> tail = buffer.AsSpan(0, count);
            long start = input.Length - count;
            input.Position = start;
            input.ReadExactly(tail);
            input.Position = 0;

            // Проверяем размер каталога до того, как ZipArchive создаст объекты записей.
            for(int offset = tail.Length - footerBytes; offset >= 0; offset--)
            {
                ReadOnlySpan<byte> footer = tail.Slice(offset, footerBytes);
                if(BinaryPrimitives.ReadUInt32LittleEndian(footer) != 0x06054B50 ||
                   BinaryPrimitives.ReadUInt16LittleEndian(footer[20..]) != tail.Length - offset - footerBytes)
                    continue;

                int entries = BinaryPrimitives.ReadUInt16LittleEndian(footer[10..]);
                uint directorySize = BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]);
                uint directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]);
                if(entries > MaximumEntries || directorySize > MaximumControlBytes)
                    throw PackageTooLarge();
                if(BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]) != 0 ||
                   BinaryPrimitives.ReadUInt16LittleEndian(footer[8..]) != entries ||
                   (long)directoryOffset + directorySize != start + offset)
                    throw InvalidPackage();
                return entries;
            }
            throw InvalidPackage();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static Dictionary<string, ZipArchiveEntry> IndexEntries(
        ZipArchive archive, CancellationToken cancellationToken)
    {
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach(ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = entry.FullName;
            if((path != ContentTypesPath && !IsPartPath(path)) || !entries.TryAdd(path, entry))
                throw InvalidPackage();
            long limit = GetPartLimit(path);
            if(entry.Length > limit || entry.Length > MaximumPackageBytes - totalBytes)
                throw PackageTooLarge();
            totalBytes += entry.Length;
        }

        Span<byte> buffer = stackalloc byte[8192];
        foreach(ZipArchiveEntry entry in entries.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Длина из каталога сама по себе не доказывает объём распаковки.
            using Stream part = entry.Open();
            long remaining = entry.Length;
            while(remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = part.Read(buffer[..(int)Math.Min(remaining, buffer.Length)]);
                if(read == 0)
                    throw InvalidPackage();
                remaining -= read;
            }
            if(part.ReadByte() != -1)
                throw InvalidPackage();

            if(entry.FullName == ContentTypesPath || IsRelationshipPart(entry.FullName))
            {
                using XmlReader reader = CreateXmlReader(entry.Open(), MaximumControlBytes);
                while(reader.Read())
                    cancellationToken.ThrowIfCancellationRequested();
            }
        }
        if(!entries.ContainsKey(ContentTypesPath) || !entries.ContainsKey(PackageRelationshipsPath))
            throw InvalidPackage();
        return entries;
    }

    private static HashSet<string> ValidateResources(
        Package package, PackagePart document, Dictionary<string, ZipArchiveEntry> entries,
        CancellationToken cancellationToken)
    {
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(PackageRelationship relationship in document.GetRelationships())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(relationship.RelationshipType != ComponentRelationship)
                throw InvalidPackage();
            Uri target = ResolveTarget(relationship);
            string path = target.OriginalString[1..];
            string? contentType = GetImageContentType(path);
            if(contentType is null || !entries.ContainsKey(path) ||
               package.GetPart(target).ContentType != contentType || !images.Add(path))
                throw InvalidPackage();
        }

        string documentPath = document.Uri.OriginalString[1..];
        string relationshipPath = PackUriHelper.GetRelationshipPartUri(document.Uri).OriginalString[1..];
        foreach(string path in entries.Keys)
        {
            if(path.Equals(documentPath, StringComparison.OrdinalIgnoreCase) ||
               path.Equals(relationshipPath, StringComparison.OrdinalIgnoreCase) ||
               path is ContentTypesPath or PackageRelationshipsPath or
                   XamlPackageBookmarkCodec.EntryPath or XamlPackageDocumentAppearanceCodec.MetadataEntryPath or
                   XamlPackageDocumentAppearanceCodec.BackgroundImageEntryPath ||
               images.Contains(path))
                continue;
            throw InvalidPackage();
        }
        return images;
    }

    private static Uri ResolveTarget(PackageRelationship relationship)
    {
        Uri target = relationship.TargetUri;
        if(relationship.TargetMode != TargetMode.Internal || target.IsAbsoluteUri ||
           !IsReferencePath(target.OriginalString))
            throw InvalidPackage();
        return PackUriHelper.ResolvePartUri(relationship.SourceUri, target);
    }

    internal static bool IsReferencePath(string path) =>
        path.Length > 0 && !path.StartsWith("//", StringComparison.Ordinal) &&
        path.All(character => char.IsAsciiLetterOrDigit(character) || character is '/' or '.' or '-' or '_');

    private static bool IsPartPath(string path) =>
        IsReferencePath(path) && path.Split('/').All(segment =>
            segment.Length > 0 && !segment.EndsWith('.'));

    private static bool IsRelationshipPart(string path) =>
        Path.GetExtension(path).Equals(".rels", StringComparison.OrdinalIgnoreCase);

    private static long GetPartLimit(string path) => path switch
    {
        ContentTypesPath => MaximumControlBytes,
        XamlPackageBookmarkCodec.EntryPath => XamlPackageBookmarkCodec.MaximumMetadataLength,
        XamlPackageDocumentAppearanceCodec.MetadataEntryPath => XamlPackageDocumentAppearanceCodec.MaximumMetadataLength,
        _ when IsRelationshipPart(path) => MaximumControlBytes,
        _ when Path.GetExtension(path).Equals(".xaml", StringComparison.OrdinalIgnoreCase) => MaximumDocumentBytes,
        _ when GetImageContentType(path) is not null => XamlPackageDocumentAppearanceCodec.MaximumImageLength,
        _ => throw InvalidPackage()
    };

    private static string? GetImageContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".bmp" => "image/bmp",
        ".gif" => "image/gif",
        ".jpeg" or ".jpg" => "image/jpeg",
        ".tiff" => "image/tiff",
        _ => null
    };

    private static XmlReader CreateXmlReader(Stream input, long limit) => XmlReader.Create(input, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = limit,
        CloseInput = true
    });

    internal static InvalidDataException InvalidPackage() =>
        new(LocalizationManager.GetString("File.XamlPackageInvalid"));

    internal static InvalidDataException PackageTooLarge() =>
        new(LocalizationManager.GetString("File.XamlPackageTooLarge"));
}
