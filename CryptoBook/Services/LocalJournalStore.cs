using CryptoBook.Infrastructure;

using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using MoveEntry = CryptoBook.Services.LocalOperationJournal.MoveEntry;
using State = CryptoBook.Services.LocalOperationJournal.State;

namespace CryptoBook.Services;

/// <summary>
/// A live journal consists of a signature followed by checksummed JSON lines.
/// Only an atomic replacement with a full snapshot can publish a commit.
/// </summary>
internal sealed class LocalJournalStore
{
    // A legacy reader must fail before interpreting any part of an unfinished log as a snapshot.
    private static ReadOnlySpan<byte> Signature => "CBJ2\n"u8;
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record Entry(long Offset, string? Folder = null, MoveEntry? Move = null, int? Undo = null);
    private readonly string path;
    private readonly Func<string, FileStream> openAppend;
    private long length;
    internal bool IsSnapshot { get; private set; }
    internal List<MoveEntry> ReplayedUndos { get; } = [];
    internal bool IncompleteTail { get; private set; }
    internal bool WriteFailed { get; private set; }

    private LocalJournalStore(string path, Func<string, FileStream>? openAppend = null)
    {
        this.path = path;
        this.openAppend = openAppend ?? (file => new FileStream(file, FileMode.Open,
            FileAccess.Write, FileShare.Read, bufferSize: 1));
    }

    internal static LocalJournalStore Create(string folder, Func<string, FileStream>? openAppend)
    {
        var store = new LocalJournalStore(Path.Combine(folder, "journal.json"), openAppend);
        store.AddFolder(folder);
        return store;
    }

    internal void AddFolder(string folder) => Append(new(length, Folder: folder));
    internal void AddMove(MoveEntry move) => Append(new(length, Move: move));

    internal void Undo(State state, int index)
    {
        if(IsSnapshot)
        {
            // Leave pre-upgrade journals in their original format, including retained deletions.
            var remaining = new List<MoveEntry>(state.Moves);
            remaining.RemoveAt(index);
            SaveSnapshot(state with { Moves = remaining });
        }
        else Append(new(length, Undo: index));
        state.Moves.RemoveAt(index);
    }

    private void Append(Entry entry)
    {
        if(WriteFailed || IncompleteTail || IsSnapshot) throw InvalidJournal();
        using var stream = length == 0
            ? new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            : openAppend(path);
        WriteFailed = true;
        if(stream.Length != length) throw InvalidJournal();
        stream.Position = length;
        long start = Stopwatch.GetTimestamp();
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(entry, Options);
        ReadOnlySpan<byte> prefix = length == 0 ? Signature : default;
        byte[] frame = new byte[prefix.Length + json.Length + 2 + SHA256.HashSizeInBytes * 2];
        prefix.CopyTo(frame);
        json.CopyTo(frame, prefix.Length);
        int tab = prefix.Length + json.Length;
        frame[tab] = (byte)'\t';
        WriteChecksum(json, frame.AsSpan(tab + 1));
        frame[^1] = (byte)'\n';
        stream.Write(frame.AsSpan());
        Flush(stream, start, stream.Position - length);
        length = stream.Position;
        WriteFailed = false;
    }

    private static void Flush(FileStream stream, long start, long bytes)
    {
        long flush = Stopwatch.GetTimestamp();
        stream.Flush(flushToDisk: true);
        LocalJournalMetrics.Record(bytes, start, flush);
    }

    private static void WriteChecksum(ReadOnlySpan<byte> json, Span<byte> destination)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(json, hash);
        if(!Convert.TryToHexString(hash, destination, out _)) throw InvalidJournal();
    }

    internal void SaveSnapshot(State state)
    {
        if(WriteFailed || IncompleteTail) throw InvalidJournal();
        string temporary = path + ".new";
        using(var stream = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            long start = Stopwatch.GetTimestamp();
            JsonSerializer.Serialize(stream, state);
            Flush(stream, start, stream.Position);
            if(!IsSnapshot)
            {
                stream.Position = 0;
                State saved = JsonSerializer.Deserialize<State>(stream, Options) ?? throw InvalidJournal();
                if(saved.Id != state.Id || saved.Committed != state.Committed || saved.Deleted != state.Deleted ||
                   !saved.Folders.SequenceEqual(state.Folders) || !saved.Moves.SequenceEqual(state.Moves))
                    throw InvalidJournal();
            }
        }
        File.Move(temporary, path, overwrite: true);
        IsSnapshot = true;
    }

    internal static LocalJournalStore Open(string path, out State state)
    {
        var store = new LocalJournalStore(path);
        ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
        try
        {
            if(bytes.StartsWith(Signature)) state = store.ReadEntries(bytes);
            else
            {
                state = JsonSerializer.Deserialize<State>(bytes, Options) ?? throw InvalidJournal();
                store.IsSnapshot = true;
            }
        }
        catch(JsonException) { throw InvalidJournal(); }
        return store;
    }

    private State ReadEntries(ReadOnlySpan<byte> bytes)
    {
        var state = new State();
        Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes * 2];
        while(!bytes.IsEmpty)
        {
            ReadOnlySpan<byte> line = length == 0 ? bytes[Signature.Length..] : bytes;
            int end = line.IndexOf((byte)'\n');
            if(end < 0)
            {
                if(length == 0 || !line.StartsWith("{"u8)) throw InvalidJournal();
                IncompleteTail = true;
                break;
            }
            int tab = line[..end].IndexOf((byte)'\t');
            if(tab < 0) throw InvalidJournal();
            WriteChecksum(line[..tab], checksum);
            if(!line[(tab + 1)..end].SequenceEqual(checksum)) throw InvalidJournal();
            Entry entry = JsonSerializer.Deserialize<Entry>(line[..tab], Options) ?? throw InvalidJournal();
            if(entry.Offset != length) throw InvalidJournal();
            switch(entry)
            {
                case { Folder: { } owned, Move: null, Undo: null }:
                    if(length == 0)
                    {
                        string name = Path.GetFileName(owned);
                        if(!name.StartsWith(LocalOperationJournal.Prefix, StringComparison.Ordinal)) throw InvalidJournal();
                        state.Id = name[LocalOperationJournal.Prefix.Length..];
                    }
                    state.Folders.Add(owned);
                    break;
                case { Folder: null, Move: { } move, Undo: null } when length > 0:
                    state.Moves.Add(move);
                    break;
                case { Folder: null, Move: null, Undo: int index } when (uint)index < state.Moves.Count:
                    ReplayedUndos.Add(state.Moves[index]);
                    state.Moves.RemoveAt(index);
                    break;
                default: throw InvalidJournal();
            }
            ReadOnlySpan<byte> rest = line[(end + 1)..];
            length += bytes.Length - rest.Length;
            bytes = rest;
        }
        return state;
    }

    internal void DiscardIncompleteTail()
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        long start = Stopwatch.GetTimestamp();
        stream.SetLength(length);
        Flush(stream, start, 0);
        IncompleteTail = false;
    }

    internal static IOException InvalidJournal() => new(LocalizationManager.GetString("Explorer.InvalidJournal"));
}
