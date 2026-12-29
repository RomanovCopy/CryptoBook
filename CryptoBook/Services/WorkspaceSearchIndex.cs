using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;

using Microsoft.Data.Sqlite;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CryptoBook.Services;

/// <summary>In-memory FTS5 index for the active workspace.</summary>
public sealed class WorkspaceSearchIndex: IWorkspaceSearchIndex, IDisposable
{
    private const int IndexedState = 0;
    private const int OversizedState = 1;
    private const int EncryptedState = 2;
    private const int RetryState = 3;
    private const int InvalidContentState = 4;
    private const long EncryptedContainerOverheadAllowance = 2 * 1024 * 1024;
    private static readonly TimeSpan FullScanInterval = TimeSpan.FromMinutes(1);

    private readonly ISecureFileValidator secureFileValidator;
    private readonly IReadOnlyList<IDocumentTextExtractor> extractors;
    private readonly TimeProvider timeProvider;
    private readonly Func<string, IWorkspaceChangeNotification> watch;
    private static readonly Regex LegacyIndexFile = new(
        @"\A[0-9A-Fa-f]{32}\.db(?:-wal|-shm|-journal)?\z", RegexOptions.CultureInvariant);

    private readonly SemaphoreSlim gate = new(1, 1);
    private SqliteConnection? activeConnection;
    private string? activeRoot;
    private string? activeRootId;
    private IWorkspaceChangeNotification? notification;
    private WorkspaceSearchIndexUpdateOutcome? lastUpdate;
    private long lastScanTimestamp;
    private DateTime lastRootWriteTimeUtc;
    private bool legacyCleanupCompleted;
    private volatile bool disposed;

    public WorkspaceSearchIndex(
        ISecureFileValidator secureFileValidator,
        IEnumerable<IDocumentTextExtractor> extractors,
        WorkspaceContentSearchOptions options,
        TimeProvider? timeProvider = null)
        : this(secureFileValidator, extractors, options, timeProvider, WorkspaceChangeNotification.Watch)
    {
    }

    internal WorkspaceSearchIndex(
        ISecureFileValidator secureFileValidator,
        IEnumerable<IDocumentTextExtractor> extractors,
        WorkspaceContentSearchOptions options,
        TimeProvider? timeProvider,
        Func<string, IWorkspaceChangeNotification> watch)
    {
        this.secureFileValidator = secureFileValidator ??
            throw new ArgumentNullException(nameof(secureFileValidator));
        this.extractors = extractors?.ToArray() ??
            throw new ArgumentNullException(nameof(extractors));
        Options = options ?? throw new ArgumentNullException(nameof(options));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.watch = watch ?? throw new ArgumentNullException(nameof(watch));
    }

    public WorkspaceContentSearchOptions Options { get; }

    public IDocumentTextExtractor? FindExtractor(string extension) =>
        extractors.FirstOrDefault(extractor => extractor.CanExtract(extension));

    public Task<(WorkspaceSearchIndexUpdateOutcome Update, WorkspaceSearchMatches Matches)> SearchAsync(
        string workspaceRoot,
        string query,
        IProgress<WorkspaceContentSearchProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        // Метаданные дерева и SQLite (включая его Async-методы) читаются синхронно.
        // Переключаемся один раз, до первого обращения к файловой системе.
        Task.Run(() => SearchCoreAsync(workspaceRoot, query, progress, cancellationToken), cancellationToken);

    private async Task<(WorkspaceSearchIndexUpdateOutcome Update, WorkspaceSearchMatches Matches)> SearchCoreAsync(
        string workspaceRoot,
        string query,
        IProgress<WorkspaceContentSearchProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        await gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var directory = new DirectoryInfo(root);
            if(!directory.Exists)
                throw new DirectoryNotFoundException(
                    LocalizationManager.Format("Workspace.DirectoryNotFound", workspaceRoot));
            // Создание и удаление в корне могут изменить его метку раньше сигнала Windows.
            // DirectoryInfo уже получил метаданные при проверке Exists.
            DateTime rootWriteTimeUtc = directory.LastWriteTimeUtc;
            if(!legacyCleanupCompleted)
                RemoveLegacyIndexes();
            SqliteConnection connection = await GetConnectionAsync(root, cancellationToken);

            if(lastUpdate is not null && activeRootId is not null &&
               lastRootWriteTimeUtc == rootWriteTimeUtc &&
               timeProvider.GetElapsedTime(lastScanTimestamp) < FullScanInterval &&
               notification?.IsUnchanged == true)
            {
                var cached = ReadMatches(connection, query, cancellationToken);
                // Сигнал Windows мог прийти, пока SQLite искал в предыдущем снимке.
                if(notification.IsUnchanged)
                    return (lastUpdate, cached);
            }

            // Одна сверка на запрос. Изменения во время обхода учтёт следующий поиск.
            lastUpdate = null;
            notification?.Dispose();
            notification = watch(root);
            lastUpdate = await UpdateIndexAsync(connection, root, progress, cancellationToken);
            lastRootWriteTimeUtc = rootWriteTimeUtc;
            lastScanTimestamp = timeProvider.GetTimestamp();
            return (lastUpdate, ReadMatches(connection, query, cancellationToken));
        }
        finally
        {
            gate.Release();
            if(disposed)
                CloseIfIdle();
        }
    }

    private async Task<WorkspaceSearchIndexUpdateOutcome> UpdateIndexAsync(
        SqliteConnection connection,
        string root,
        IProgress<WorkspaceContentSearchProgress>? progress,
        CancellationToken cancellationToken)
    {
        Dictionary<string, CatalogEntry> existing = await LoadCatalogAsync(
            connection,
            cancellationToken);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int processedFileCount = 0;
        int skippedDirectoryCount = 0;

        await using SqliteTransaction transaction =
            connection.BeginTransaction();
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);

        while(pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();
            string[] files;
            string[] childDirectories;
            try
            {
                files = Directory.GetFiles(directory);
                childDirectories = Directory.GetDirectories(directory);
            }
            catch(UnauthorizedAccessException)
            {
                skippedDirectoryCount++;
                continue;
            }
            catch(IOException)
            {
                skippedDirectoryCount++;
                continue;
            }

            foreach(string rawPath in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.GetFullPath(rawPath);
                string extension = Path.GetExtension(path);
                IDocumentTextExtractor? extractor = FindExtractor(extension);
                bool secureCandidate = extension.Equals(
                        ".cbook",
                        StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(
                        ".cbox",
                        StringComparison.OrdinalIgnoreCase);
                if(extractor is null && !secureCandidate)
                    continue;

                processedFileCount++;
                string relativePath = Path.GetRelativePath(root, path);
                progress?.Report(new WorkspaceContentSearchProgress(
                    processedFileCount,
                    relativePath));
                seen.Add(path);

                long modifiedTicks = 0, length = 0;
                try
                {
                    var info = new FileInfo(path);
                    modifiedTicks = info.LastWriteTimeUtc.Ticks;
                    length = info.Length;
                    if(existing.TryGetValue(path, out CatalogEntry? current) &&
                       current.State != RetryState &&
                       current.ModifiedTicks == modifiedTicks &&
                       current.Length == length)
                    {
                        continue;
                    }

                    bool encrypted = await secureFileValidator
                        .HasCryptoBookHeaderAsync(path, cancellationToken);
                    if(encrypted)
                    {
                        int state = length >
                            Options.MaxFileSizeBytes +
                            EncryptedContainerOverheadAllowance
                            ? OversizedState
                            : EncryptedState;
                        await UpsertAsync(
                            connection,
                            transaction,
                            path,
                            relativePath,
                            extension,
                            modifiedTicks,
                            length,
                            state,
                            string.Empty,
                            cancellationToken);
                        continue;
                    }

                    if(extractor is null)
                    {
                        remove.Add(path);
                        continue;
                    }

                    if(length > Options.MaxFileSizeBytes)
                    {
                        await UpsertAsync(
                            connection,
                            transaction,
                            path,
                            relativePath,
                            extension,
                            modifiedTicks,
                            length,
                            OversizedState,
                            string.Empty,
                            cancellationToken);
                        continue;
                    }

                    await using FileStream stream = new(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete,
                        81920,
                        FileOptions.Asynchronous |
                        FileOptions.SequentialScan);
                    string body = await extractor.ExtractAsync(
                        stream,
                        extension,
                        cancellationToken);
                    await UpsertAsync(
                        connection,
                        transaction,
                        path,
                        relativePath,
                        extension,
                        modifiedTicks,
                        length,
                        IndexedState,
                        body,
                        cancellationToken);
                }
                catch(OperationCanceledException)
                {
                    throw;
                }
                catch(Exception exception) when(
                    exception is UnauthorizedAccessException or
                        InvalidDataException or
                        IOException or
                        CryptographicException or
                        NotSupportedException or
                        ArgumentException or
                        System.Xml.XmlException or
                        System.Windows.Markup.XamlParseException)
                {
                    // Снятие блокировки не меняет размер и время записи. Повторяем
                    // чтение при следующей сверке, сразу убирая прежний текст из FTS.
                    int state = exception switch
                    {
                        InvalidDataException or EndOfStreamException => InvalidContentState,
                        IOException or UnauthorizedAccessException => RetryState,
                        _ => InvalidContentState
                    };
                    await UpsertAsync(
                        connection,
                        transaction,
                        path,
                        relativePath,
                        extension,
                        modifiedTicks,
                        length,
                        state,
                        string.Empty,
                        cancellationToken);
                }
            }

            foreach(string childDirectory in childDirectories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if((File.GetAttributes(childDirectory) &
                        FileAttributes.ReparsePoint) == 0)
                    {
                        pendingDirectories.Push(childDirectory);
                    }
                }
                catch(UnauthorizedAccessException)
                {
                    skippedDirectoryCount++;
                }
                catch(IOException)
                {
                    skippedDirectoryCount++;
                }
            }
        }

        foreach(string path in existing.Keys)
        {
            if(!seen.Contains(path))
                remove.Add(path);
        }
        foreach(string path in remove)
        {
            await DeleteAsync(
                connection,
                transaction,
                path,
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        IReadOnlyList<string> encryptedFiles = await LoadPathsByStateAsync(
            connection,
            EncryptedState,
            cancellationToken);
        int skippedFileCount = await CountSkippedAsync(
            connection,
            cancellationToken);
        return new WorkspaceSearchIndexUpdateOutcome(
            encryptedFiles,
            skippedDirectoryCount,
            skippedFileCount);
    }

    private WorkspaceSearchMatches ReadMatches(
        SqliteConnection connection,
        string query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqliteCommand command = connection.CreateCommand();
        if(query.Length >= 3 && query.EnumerateRunes().Skip(2).Any())
        {
            command.CommandText =
                """
                SELECT d.name, d.path, d.relative_path, d.body
                FROM document_fts AS f
                JOIN documents AS d ON d.id = f.rowid
                WHERE document_fts MATCH $query AND d.state = 0;
                """;
            command.Parameters.AddWithValue(
                "$query",
                $"\"{query.Replace("\"", "\"\"")}\"");
        }
        else
        {
            // FTS5-trigram не индексирует запросы короче трёх символов.
            command.CommandText =
                """
                SELECT name, path, relative_path, body
                FROM documents
                WHERE state = 0;
                """;
        }

        var matches = new WorkspaceSearchMatches(query, Options);
        char[] buffer = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while(reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = reader.GetString(0);
            string relativePath = reader.GetString(2);
            if(matches.CanSkip(name, relativePath))
                continue;

            // SQLite владеет байтами только до следующего Read(). Декодируем сразу
            // в один буфер на запрос, чтобы не создавать строку на каждый документ.
            ReadOnlySpan<byte> body = SQLitePCL.raw.sqlite3_column_blob(reader.Handle, 3);
            if(body.Length > buffer.Length)
            {
                int required = Encoding.UTF8.GetCharCount(body);
                if(required > buffer.Length)
                    buffer = new char[Math.Max(required, buffer.Length * 2)];
            }
            int length = Encoding.UTF8.GetChars(body, buffer);
            matches.AddIfMatched(name, reader.GetString(1), relativePath,
                buffer.AsSpan(0, length), isEncrypted: false, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return matches;
    }

    private async Task<SqliteConnection> GetConnectionAsync(
        string root,
        CancellationToken cancellationToken)
    {
        // Сигнал охватывает содержимое папки. Саму папку могут заменить по тому же пути.
        string? rootId;
        try
        {
            rootId = LocalOperationJournal.Identity(root);
        }
        catch(Win32Exception)
        {
            rootId = null;
        }

        if(activeConnection is not null && rootId == activeRootId &&
           string.Equals(root, activeRoot, StringComparison.OrdinalIgnoreCase))
            return activeConnection;

        CloseWorkspace();
        var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        try
        {
            await connection.OpenAsync(cancellationToken);
            await InitializeSchemaAsync(connection, cancellationToken);
            activeConnection = connection;
            activeRoot = root;
            activeRootId = rootId;
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task InitializeSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA encoding='UTF-8';
            PRAGMA temp_store=MEMORY;
            CREATE TABLE IF NOT EXISTS documents(
                id INTEGER PRIMARY KEY,
                path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                name TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                extension TEXT NOT NULL,
                modified_ticks INTEGER NOT NULL,
                length INTEGER NOT NULL,
                state INTEGER NOT NULL,
                body TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_documents_state ON documents(state);
            CREATE VIRTUAL TABLE IF NOT EXISTS document_fts USING fts5(
                body,
                content='documents',
                content_rowid='id',
                tokenize='trigram case_sensitive 0'
            );
            CREATE TRIGGER IF NOT EXISTS documents_ai AFTER INSERT ON documents BEGIN
                INSERT INTO document_fts(rowid, body) VALUES (new.id, new.body);
            END;
            CREATE TRIGGER IF NOT EXISTS documents_ad AFTER DELETE ON documents BEGIN
                INSERT INTO document_fts(document_fts, rowid, body)
                VALUES ('delete', old.id, old.body);
            END;
            CREATE TRIGGER IF NOT EXISTS documents_au AFTER UPDATE ON documents BEGIN
                INSERT INTO document_fts(document_fts, rowid, body)
                VALUES ('delete', old.id, old.body);
                INSERT INTO document_fts(rowid, body) VALUES (new.id, new.body);
            END;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Dictionary<string, CatalogEntry>> LoadCatalogAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT path, modified_ticks, length, state FROM documents;";
        var result = new Dictionary<string, CatalogEntry>(
            StringComparer.OrdinalIgnoreCase);
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while(await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = new CatalogEntry(
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetInt32(3));
        }
        return result;
    }

    private static async Task UpsertAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string path,
        string relativePath,
        string extension,
        long modifiedTicks,
        long length,
        int state,
        string body,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO documents(
                path, name, relative_path, extension,
                modified_ticks, length, state, body)
            VALUES(
                $path, $name, $relativePath, $extension,
                $modifiedTicks, $length, $state, $body)
            ON CONFLICT(path) DO UPDATE SET
                name = excluded.name,
                relative_path = excluded.relative_path,
                extension = excluded.extension,
                modified_ticks = excluded.modified_ticks,
                length = excluded.length,
                state = excluded.state,
                body = excluded.body;
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$name", Path.GetFileName(path));
        command.Parameters.AddWithValue("$relativePath", relativePath);
        command.Parameters.AddWithValue("$extension", extension);
        command.Parameters.AddWithValue("$modifiedTicks", modifiedTicks);
        command.Parameters.AddWithValue("$length", length);
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$body", body);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task DeleteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string path,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM documents WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<IReadOnlyList<string>> LoadPathsByStateAsync(
        SqliteConnection connection,
        int state,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT path FROM documents WHERE state = $state;";
        command.Parameters.AddWithValue("$state", state);
        var result = new List<string>();
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while(await reader.ReadAsync(cancellationToken))
            result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<int> CountSkippedAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM documents WHERE state IN ($oversized, $invalid, $retry);";
        command.Parameters.AddWithValue("$oversized", OversizedState);
        command.Parameters.AddWithValue("$invalid", InvalidContentState);
        command.Parameters.AddWithValue("$retry", RetryState);
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    internal void RemoveLegacyIndexes()
    {
        string directory = Options.IndexDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CryptoBook", "Search");

        try
        {
            if(Directory.Exists(directory))
            {
                ArchivePathPolicy.EnsureNoLinks(directory);
                foreach(string path in Directory.EnumerateFiles(directory, "*.db*"))
                {
                    if(LegacyIndexFile.IsMatch(Path.GetFileName(path)) &&
                       (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    {
                        AtomicFileCommit.DeleteIfExists(path);
                    }
                }
            }

            legacyCleanupCompleted = true;
        }
        catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not remove the legacy search index: {0}", exception.Message);
        }
    }

    public void Dispose()
    {
        disposed = true;
        CloseIfIdle();
    }

    // При закрытии окна не блокируем диспетчер и не освобождаем активный SQLite reader.
    private void CloseIfIdle()
    {
        if(!gate.Wait(0))
            return;
        try
        {
            CloseWorkspace();
        }
        finally
        {
            gate.Release();
        }
    }

    private void CloseWorkspace()
    {
        lastUpdate = null;
        notification?.Dispose();
        notification = null;
        activeConnection?.Dispose();
        activeConnection = null;
    }

    private sealed record CatalogEntry(long ModifiedTicks, long Length, int State);
}
