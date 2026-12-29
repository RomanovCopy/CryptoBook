using CryptoBook.FileTemplates;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;

using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace CryptoBook.Services
{
    /// <summary>
    /// Защищённые сеансы сохраняются под паролем CryptoBook. DPAPI используется
    /// только для обычных документов. Снимок не заменяет сохранение файла.
    /// </summary>
    public sealed class DocumentRecoveryService: IDocumentRecoveryService
    {
        private static readonly byte[] AdditionalEntropy =
            Encoding.UTF8.GetBytes("CryptoBook.DocumentRecovery.v1");
        private static readonly byte[] RecoveryMagic =
            Encoding.ASCII.GetBytes("CBRECV02");
        private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan FailureLogInterval =
            TimeSpan.FromMinutes(5);
        private const string SnapshotReplaceDetails = "Recovery.SnapshotReplace";
        private static readonly TimeSpan[] FileRetryDelays =
        [
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(150),
            TimeSpan.FromMilliseconds(300)
        ];

        private readonly IDocumentSession documentSession;
        private readonly IRichTextBoxService richTextBox;
        private readonly IFlowDocumentSaveService saveService;
        private readonly IFlowDocumentLoadService loadService;
        private readonly IFileTemplateRegistry templateRegistry;
        private readonly IMarkdownDocumentState? markdownDocument;
        private readonly IKeyProvider? keyProvider;
        private readonly PasswordProtectedBuffer? snapshotProtection;
        private readonly IEncryptionKeyRequestService? keyRequestService;
        private readonly DispatcherTimer timer;
        private readonly string recoveryFilePath;
        private readonly Action<Exception> autosaveFailureLogger;
        private readonly Func<DateTimeOffset> getUtcNow;
        private readonly Func<TimeSpan, Task> waitForSnapshotRetry;
        private readonly XamlPackageFileTemplate recoveryTemplate = new();
        private readonly SemaphoreSlim recoveryFileGate = new(1, 1);
        private readonly SemaphoreSlim deferredRestoreGate = new(1, 1);
        private readonly object saveTaskSync = new();
        private Task activeSaveTask = Task.CompletedTask;
        private bool started;
        private bool stopping;
        private bool saving;
        private bool disposed;
        private bool preserveExistingSnapshot;
        private long lastSnapshotRevision = -1;
        private long invalidationVersion;
        private DateTimeOffset? lastAutosaveFailureLoggedAt;

        public DocumentRecoveryService(
            IDocumentSession documentSession,
            IRichTextBoxService richTextBox,
            IFlowDocumentSaveService saveService,
            IFlowDocumentLoadService loadService,
            IFileTemplateRegistry templateRegistry,
            Dispatcher dispatcher,
            IMarkdownDocumentState? markdownDocument = null,
            IKeyProvider? keyProvider = null,
            IEncryptionKeyRequestService? keyRequestService = null)
            : this(
                documentSession,
                richTextBox,
                saveService,
                loadService,
                templateRegistry,
                dispatcher,
                GetDefaultRecoveryFilePath(),
                markdownDocument: markdownDocument,
                keyProvider: keyProvider,
                keyRequestService: keyRequestService)
        {
        }

        internal DocumentRecoveryService(
            IDocumentSession documentSession,
            IRichTextBoxService richTextBox,
            IFlowDocumentSaveService saveService,
            IFlowDocumentLoadService loadService,
            IFileTemplateRegistry templateRegistry,
            Dispatcher dispatcher,
            string recoveryFilePath,
            Action<Exception>? autosaveFailureLogger = null,
            Func<DateTimeOffset>? getUtcNow = null,
            IMarkdownDocumentState? markdownDocument = null,
            IKeyProvider? keyProvider = null,
            IEncryptionKeyRequestService? keyRequestService = null,
            Func<TimeSpan, Task>? waitForSnapshotRetry = null)
        {
            this.documentSession = documentSession
                ?? throw new ArgumentNullException(nameof(documentSession));
            this.richTextBox = richTextBox
                ?? throw new ArgumentNullException(nameof(richTextBox));
            this.saveService = saveService
                ?? throw new ArgumentNullException(nameof(saveService));
            this.loadService = loadService
                ?? throw new ArgumentNullException(nameof(loadService));
            this.templateRegistry = templateRegistry
                ?? throw new ArgumentNullException(nameof(templateRegistry));
            this.markdownDocument = markdownDocument;
            this.keyProvider = keyProvider;
            this.keyRequestService = keyRequestService;
            snapshotProtection = keyProvider is null ? null : new PasswordProtectedBuffer(keyProvider);
            ArgumentNullException.ThrowIfNull(dispatcher);
            ArgumentException.ThrowIfNullOrWhiteSpace(recoveryFilePath);

            this.recoveryFilePath = Path.GetFullPath(recoveryFilePath);
            this.autosaveFailureLogger =
                autosaveFailureLogger ?? WriteAutosaveFailureToLog;
            this.getUtcNow = getUtcNow ?? (() => DateTimeOffset.UtcNow);
            this.waitForSnapshotRetry = waitForSnapshotRetry ?? Task.Delay;
            DeleteStaleTemporaryFiles(this.recoveryFilePath);
            try { RestoreDeferredSnapshot(this.recoveryFilePath); }
            catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
            { LogAutosaveFailure(exception); }
            timer = new DispatcherTimer(
                SaveDelay,
                DispatcherPriority.ApplicationIdle,
                OnTimerTick,
                dispatcher);
            timer.Stop();
        }

        public bool HasSnapshot => File.Exists(recoveryFilePath);
        private string? LatestDeferredSnapshot => Directory.Exists(Path.GetDirectoryName(recoveryFilePath))
            ? Directory.EnumerateFiles(Path.GetDirectoryName(recoveryFilePath)!, Path.GetFileName(recoveryFilePath) + ".*.deferred")
                .OrderByDescending(File.GetLastWriteTimeUtc).ThenBy(path => path, StringComparer.Ordinal).FirstOrDefault()
            : null;
        public DateTimeOffset? DeferredSnapshotTime => LatestDeferredSnapshot is string path
            ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)) : null;

        public async Task<bool> RestoreDeferredSnapshotAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await deferredRestoreGate.WaitAsync(cancellationToken);
            try
            {
                string? path = LatestDeferredSnapshot;
                if(path is null) return false;
                await StopAsync();
                try
                {
                    if(!await RestoreSnapshotCoreAsync(path, cancellationToken)) return false;
                    // Retain the old copy until the recovered dirty workspace is durable again.
                    long restoredRevision = documentSession.Revision;
                    await SaveSnapshotNowAsync();
                    if(!HasSnapshot || lastSnapshotRevision != restoredRevision)
                        throw new IOException("The replacement recovery snapshot was not committed.");
                    File.Delete(path);
                    return true;
                }
                finally { if(!disposed) Start(); }
            }
            finally { deferredRestoreGate.Release(); }
        }
        private bool HasWorkspaceChanges => (documentSession as IWorkspaceDocumentSession)?.HasArchiveDocument != true &&
            (documentSession.IsDirty || (documentSession as IWorkspaceDocumentSession)?.HasInactiveChanges == true);

        public void Start()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if(started)
                return;

            stopping = false;
            started = true;
            documentSession.PropertyChanged += OnSessionPropertyChanged;
            ScheduleIfDirty();
        }

        public async Task StopAsync()
        {
            if(disposed || stopping)
                return;

            stopping = true;
            started = false;
            timer.Stop();
            documentSession.PropertyChanged -= OnSessionPropertyChanged;
            invalidationVersion++;
            lastSnapshotRevision = -1;
            await WaitForActiveSaveAsync();
        }

        public Task<bool> RestoreSnapshotAsync(CancellationToken cancellationToken = default) =>
            RestoreSnapshotCoreAsync(recoveryFilePath, cancellationToken);

        private async Task<bool> RestoreSnapshotCoreAsync(string snapshotPath,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if(!File.Exists(snapshotPath))
                return false;

            byte[] encrypted = await File.ReadAllBytesAsync(
                snapshotPath,
                cancellationToken);
            byte[] plaintext;
            if(PasswordProtectedBuffer.HasHeader(encrypted))
            {
                if(snapshotProtection is null)
                    throw new CryptographicException("Для восстановления требуется ключ CryptoBook.");
                if(keyProvider?.HasKey != true && keyRequestService?.EnsureKeyAvailable() != true)
                    return false;
                try
                {
                    plaintext = await snapshotProtection.UnprotectAsync(encrypted, cancellationToken);
                }
                catch(CryptographicException)
                {
                    keyProvider?.Clear();
                    throw;
                }
            }
            else
            {
                // Compatibility for existing DPAPI recovery copies. New protected sessions
                // never write this format; old copies cannot be retroactively protected.
                plaintext = ProtectedData.Unprotect(encrypted, AdditionalEntropy, DataProtectionScope.CurrentUser);
            }

            try
            {
                await using var binarySource = new MemoryStream(
                    plaintext,
                    writable: false);
                RecoveryMetadata? metadata = await BinarySnapshotEnvelope
                    .TryReadHeaderAsync<RecoveryMetadata>(
                        binarySource,
                        RecoveryMagic,
                        cancellationToken);
                System.Windows.Documents.FlowDocument recoveredDocument;
                WorkspaceDocumentSnapshot? inactiveDocument = null;
                if(metadata is not null)
                {
                    await using Stream documentSource =
                        BinarySnapshotEnvelope.OpenPayloadStream(binarySource);
                    var workspace = await WorkspaceSnapshotPayload.ReadAsync(documentSource, cancellationToken);
                    await using var activeSource = workspace.Active;
                    inactiveDocument = workspace.Inactive;
                    IFileTemplate contentTemplate =
                        ResolveRecoveryContentTemplate(
                            metadata.ContentTemplateId);
                    recoveredDocument = await loadService.PrepareAsync(
                        activeSource,
                        contentTemplate,
                        cancellationToken);
                }
                else
                {
                RecoveryEnvelope envelope =
                    JsonSerializer.Deserialize<RecoveryEnvelope>(plaintext)
                    ?? throw new InvalidDataException(
                        "Файл восстановления не содержит данных.");
                if(envelope.Version != 1)
                    throw new InvalidDataException(
                        "Версия файла восстановления не поддерживается.");
                byte[] documentBytes = Convert.FromBase64String(
                    envelope.Document);
                try
                {
                    await using MemoryStream source =
                        new(documentBytes, writable: false);
                    recoveredDocument = await loadService.PrepareAsync(
                        source,
                        recoveryTemplate,
                        cancellationToken);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(documentBytes);
                }

                    metadata = new RecoveryMetadata(
                        envelope.FilePath,
                        envelope.DisplayName,
                        envelope.TemplateId,
                        envelope.Revision,
                        envelope.SavedAt,
                        null);
                }

                IFileTemplate? originalTemplate =
                    templateRegistry.GetById(
                        metadata.TemplateId ?? string.Empty);
                if(!string.IsNullOrWhiteSpace(metadata.FilePath) &&
                   originalTemplate is not null)
                {
                    documentSession.Open(
                        metadata.FilePath,
                        originalTemplate,
                        recoveredDocument);
                }
                else if(documentSession is IWorkspaceDocumentSession drafts && originalTemplate is not null &&
                        !string.IsNullOrWhiteSpace(metadata.DisplayName))
                {
                    drafts.OpenUnsaved(metadata.DisplayName, originalTemplate, recoveredDocument);
                }
                else
                {
                    richTextBox.ReplaceDocument(recoveredDocument);
                    documentSession.SetDisplayName(
                        string.IsNullOrWhiteSpace(metadata.DisplayName)
                            ? "Восстановленный документ.XamlPackage"
                            : metadata.DisplayName);
                }

                if(!documentSession.IsDirty)
                    documentSession.MarkDirty();
                (documentSession as IWorkspaceDocumentSession)?.RestoreInactiveDocument(inactiveDocument);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        public async Task DeleteSnapshotAsync()
        {
            timer.Stop();
            invalidationVersion++;
            lastSnapshotRevision = -1;
            await WaitForActiveSaveAsync();

            await recoveryFileGate.WaitAsync();
            try
            {
                if(preserveExistingSnapshot)
                    return;
                await DeleteRecoveryFileWithRetryAsync();
            }
            finally
            {
                recoveryFileGate.Release();
            }
            // A saved or replaced active document may still have an unsaved neighbour.
            if((documentSession as IWorkspaceDocumentSession)?.HasInactiveChanges == true)
                ScheduleIfDirty();
        }

        public async Task DeferSnapshotAsync()
        {
            preserveExistingSnapshot = true;
            await StopAsync();
            await recoveryFileGate.WaitAsync();
            try
            {
                if(File.Exists(recoveryFilePath))
                    File.Move(recoveryFilePath, recoveryFilePath + "." + Guid.NewGuid().ToString("N") + ".deferred");
                preserveExistingSnapshot = false;
            }
            finally
            {
                recoveryFileGate.Release();
            }
        }

        private static void RestoreDeferredSnapshot(string path)
        {
            string? directory = Path.GetDirectoryName(path);
            if(File.Exists(path) || directory is null || !Directory.Exists(directory))
                return;
            string? deferred = Directory.EnumerateFiles(directory, Path.GetFileName(path) + ".*.deferred")
                .OrderBy(File.GetLastWriteTimeUtc).FirstOrDefault();
            if(deferred is not null)
                File.Move(deferred, path);
        }

        internal Task SaveSnapshotNowAsync() => GetOrStartSaveTask();

        private void OnSessionPropertyChanged(
            object? sender,
            System.ComponentModel.PropertyChangedEventArgs args)
        {
            if(args.PropertyName == nameof(IWorkspaceDocumentSession.ActivePageKey))
            {
                invalidationVersion++;
                lastSnapshotRevision = -1;
                ScheduleIfDirty();
            }
            if(args.PropertyName is nameof(IDocumentSession.IsDirty) or
               nameof(IDocumentSession.Revision) or
               nameof(IDocumentSession.SavedRevision))
                ScheduleIfDirty();
        }

        private void ScheduleIfDirty()
        {
            if(!started ||
               stopping ||
               saving ||
               !HasWorkspaceChanges ||
               documentSession.Revision == lastSnapshotRevision)
                return;

            if(!timer.IsEnabled)
                timer.Start();
        }

        private async void OnTimerTick(object? sender, EventArgs args)
        {
            timer.Stop();
            if(stopping || saving || !HasWorkspaceChanges)
                return;

            saving = true;
            try
            {
                await GetOrStartSaveTask();
                lastAutosaveFailureLoggedAt = null;
            }
            catch(Exception exception)
            {
                LogAutosaveFailure(exception);
            }
            finally
            {
                saving = false;
                if(!stopping &&
                   HasWorkspaceChanges &&
                   documentSession.Revision != lastSnapshotRevision)
                    timer.Start();
            }
        }

        private Task GetOrStartSaveTask()
        {
            // Таймер и принудительное сохранение могут сработать одновременно.
            // Все вызывающие ожидают одну общую задачу, а не пишут файл параллельно.
            lock(saveTaskSync)
            {
                if(activeSaveTask.IsCompleted)
                    activeSaveTask = SaveSnapshotAsync();
                return activeSaveTask;
            }
        }

        private async Task WaitForActiveSaveAsync()
        {
            Task saveTask;
            lock(saveTaskSync)
                saveTask = activeSaveTask;

            try
            {
                await saveTask;
            }
            catch(Exception exception)
            {
                // Очистка должна продолжиться даже после сбоя автосохранения.
                LogAutosaveFailure(exception);
            }
        }

        internal void LogAutosaveFailure(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            DateTimeOffset now = getUtcNow();
            if(lastAutosaveFailureLoggedAt is DateTimeOffset lastLoggedAt &&
               now - lastLoggedAt < FailureLogInterval)
                return;

            lastAutosaveFailureLoggedAt = now;
            try
            {
                autosaveFailureLogger(exception);
            }
            catch(Exception loggingException)
            {
                Trace.TraceError(
                    "Не удалось записать ошибку автосохранения: {0}",
                    loggingException);
            }
        }

        private async Task SaveSnapshotAsync()
        {
            // Archive passwords are distinct from the CryptoBook key. Do not leak their
            // decrypted documents into the ordinary, potentially plaintext recovery file.
            if(documentSession.FilePath?.StartsWith("archive://", StringComparison.OrdinalIgnoreCase) == true ||
                (documentSession as IWorkspaceDocumentSession)?.HasArchiveDocument == true)
                return;
            if(preserveExistingSnapshot)
                throw new IOException("Предыдущий снимок восстановления сохранён: его нельзя перезаписывать до восстановления.");
            long revision = documentSession.Revision;
            // Версия инвалидируется при остановке и удалении снимка. Она не позволяет
            // уже начатому сохранению воскресить файл восстановления после очистки.
            long snapshotInvalidationVersion = invalidationVersion;
            WorkspaceDocumentSnapshot? inactiveDocument =
                (documentSession as IWorkspaceDocumentSession)?.CaptureInactiveDocument();
            bool requiresPassword = documentSession.Template is SecureFileTemplate ||
                templateRegistry.GetById(inactiveDocument?.TemplateId ?? string.Empty) is SecureFileTemplate;
            if(requiresPassword && (snapshotProtection is null || keyProvider?.HasKey != true))
                throw new CryptographicException("Для защищённого автосохранения требуется ключ CryptoBook.");
            RecoveryMetadata metadata = new(
                documentSession.FilePath,
                documentSession.DisplayName,
                documentSession.Template?.Id,
                revision,
                DateTimeOffset.UtcNow,
                markdownDocument?.IsActive == true
                    ? "Markdown"
                    : null);
            IFileTemplate snapshotTemplate =
                markdownDocument?.IsActive == true
                    ? templateRegistry.GetById("Markdown")
                        ?? new MarkdownFileTemplate()
                    : recoveryTemplate;
            await using SensitiveMemoryStream document = new();
            await saveService.SaveToStreamAsync(
                richTextBox,
                document,
                snapshotTemplate);
            await using SensitiveMemoryStream envelope = new();
            await BinarySnapshotEnvelope.WriteHeaderAsync(
                envelope,
                RecoveryMagic,
                metadata);
            await WorkspaceSnapshotPayload.WriteAsync(envelope, document, inactiveDocument);
            byte[] serialized = envelope.ToArray();
            byte[] encrypted;
            try
            {
                encrypted = requiresPassword
                    ? await snapshotProtection!.ProtectAsync(serialized)
                    : ProtectedData.Protect(serialized, AdditionalEntropy, DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(serialized);
            }

            string? directory = Path.GetDirectoryName(recoveryFilePath);
            if(string.IsNullOrWhiteSpace(directory))
                throw new IOException(
                    "Не удалось определить каталог восстановления.");
            Directory.CreateDirectory(directory);
            string temporaryPath =
                recoveryFilePath + "." +
                Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                await using(FileStream output = new(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await output.WriteAsync(encrypted);
                    await output.FlushAsync();
                    output.Flush(flushToDisk: true);
                }

                await CommitSnapshotAsync(temporaryPath, revision, snapshotInvalidationVersion);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encrypted);
                TryDelete(temporaryPath);
            }
        }

        private async Task CommitSnapshotAsync(string temporaryPath, long revision, long snapshotInvalidationVersion)
        {
            const int AccessDenied = unchecked((int)0x80070005);
            const int SharingViolation = unchecked((int)0x80070020);
            const int LockViolation = unchecked((int)0x80070021);
            for(int attempt = 0; ; attempt++)
            {
                await recoveryFileGate.WaitAsync();
                try
                {
                    // При закрытии документа или удалении снимка повтор теряет актуальность.
                    if(disposed || snapshotInvalidationVersion != invalidationVersion || !HasWorkspaceChanges)
                        return;

                    File.Move(temporaryPath, recoveryFilePath, overwrite: true);
                    lastSnapshotRevision = revision;
                    return;
                }
                catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
                {
                    if(attempt >= FileRetryDelays.Length ||
                       exception.HResult is not (AccessDenied or SharingViolation or LockViolation))
                    {
                        exception.Data[SnapshotReplaceDetails] =
                            $"Замена снимка, HRESULT=0x{exception.HResult:X8}, попыток={attempt + 1}, " +
                            $"атрибуты файла назначения={GetSnapshotAttributes()}";
                        throw;
                    }
                }
                finally
                {
                    recoveryFileGate.Release();
                }

                await waitForSnapshotRetry(FileRetryDelays[attempt]);
            }
        }

        private string GetSnapshotAttributes()
        {
            try { return File.GetAttributes(recoveryFilePath).ToString(); }
            catch(FileNotFoundException) { return "файл отсутствует"; }
            catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
            { return "недоступны"; }
        }

        private static string GetDefaultRecoveryFilePath() =>
            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "CryptoBook",
                "Recovery",
                "current.recovery");

        private static void WriteAutosaveFailureToLog(
            Exception exception)
        {
            string logPath = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "CryptoBook",
                "Logs",
                "recovery.log");
            string? directory = Path.GetDirectoryName(logPath);
            if(string.IsNullOrWhiteSpace(directory))
                throw new IOException(
                    "Не удалось определить каталог журнала.");

            Directory.CreateDirectory(directory);
            string details = exception.Data[SnapshotReplaceDetails] is string replacement
                ? replacement + Environment.NewLine
                : string.Empty;
            File.AppendAllText(
                logPath,
                $"{DateTimeOffset.Now:O} Ошибка автосохранения:" +
                $"{Environment.NewLine}{details}{exception}" +
                $"{Environment.NewLine}{Environment.NewLine}",
                Encoding.UTF8);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if(File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }

        private async Task DeleteRecoveryFileWithRetryAsync()
        {
            for(int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Delete(recoveryFilePath);
                    return;
                }
                catch(FileNotFoundException)
                {
                    return;
                }
                catch(DirectoryNotFoundException)
                {
                    // Отсутствующий каталог означает, что очищать уже нечего.
                    return;
                }
                catch(Exception exception) when(
                    exception is IOException or UnauthorizedAccessException &&
                    attempt < FileRetryDelays.Length)
                {
                    // Краткая блокировка файла не должна мешать штатному закрытию.
                    await Task.Delay(FileRetryDelays[attempt]);
                }
            }
        }

        private static void DeleteStaleTemporaryFiles(
            string recoveryPath)
        {
            try
            {
                string? directory =
                    Path.GetDirectoryName(recoveryPath);
                if(string.IsNullOrWhiteSpace(directory) ||
                   !Directory.Exists(directory))
                    return;

                string pattern =
                    Path.GetFileName(recoveryPath) + ".*.tmp";
                foreach(string path in
                    Directory.EnumerateFiles(directory, pattern))
                    TryDelete(path);
            }
            catch
            {
            }
        }

        private IFileTemplate ResolveRecoveryContentTemplate(
            string? templateId)
        {
            if(string.IsNullOrWhiteSpace(templateId))
                return recoveryTemplate;

            return templateRegistry.GetById(templateId)
                ?? throw new InvalidDataException(
                    $"Recovery content format '{templateId}' is unavailable.");
        }

        public void Dispose()
        {
            if(disposed)
                return;

            disposed = true;
            stopping = true;
            started = false;
            timer.Stop();
            documentSession.PropertyChanged -= OnSessionPropertyChanged;
        }

        private sealed record RecoveryMetadata(
            string? FilePath,
            string DisplayName,
            string? TemplateId,
            long Revision,
            DateTimeOffset SavedAt,
            string? ContentTemplateId);

        private sealed record RecoveryEnvelope(
            int Version,
            string? FilePath,
            string DisplayName,
            string? TemplateId,
            long Revision,
            DateTimeOffset SavedAt,
            string Document);
    }
}
